"""PC-side robot link: discovery, claim, 50 Hz drive loop, control heartbeat, telemetry.

Same behaviour as the Unity RobotLink — useful for bench tests and as a reference.
"""
from __future__ import annotations

import random
import socket
import threading
import time
from dataclasses import dataclass, field
from typing import Dict, Optional, Tuple

from . import protocol as p

Addr = Tuple[str, int]


@dataclass
class RobotInfo:
    robot_id: int
    name: str
    color_hex: str
    ip: str
    cmd_port: int
    fw_version: str
    owner_token: int
    last_seen: float = field(default_factory=time.monotonic)

    @property
    def addr(self) -> Addr:
        return (self.ip, self.cmd_port)


class Discovery:
    """Listens for robot beacons."""

    def __init__(self, port: int = p.BEACON_PORT):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.sock.bind(("0.0.0.0", port))
        self.sock.settimeout(0.2)
        self.robots: Dict[int, RobotInfo] = {}
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._thread = threading.Thread(target=self._run, name="Discovery", daemon=True)

    def start(self) -> "Discovery":
        self._thread.start()
        return self

    def stop(self) -> None:
        self._stop.set()
        self._thread.join(timeout=1.0)
        self.sock.close()

    def _run(self) -> None:
        while not self._stop.is_set():
            try:
                data, (ip, _port) = self.sock.recvfrom(256)
            except socket.timeout:
                continue
            except OSError:
                continue
            b = p.parse_beacon(data)
            if b is None:
                continue
            with self._lock:
                self.robots[b.robot_id] = RobotInfo(b.robot_id, b.name, b.color_hex, ip, b.cmd_port,
                                                    b.fw_version, b.owner_token)

    def snapshot(self, max_age_s: float = 3.0) -> Dict[int, RobotInfo]:
        now = time.monotonic()
        with self._lock:
            return {k: v for k, v in self.robots.items() if now - v.last_seen <= max_age_s}

    def wait_for(self, robot_id: Optional[int] = None, timeout: float = 5.0) -> Optional[RobotInfo]:
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            snap = self.snapshot()
            if robot_id is None and snap:
                return sorted(snap.values(), key=lambda r: r.robot_id)[0]
            if robot_id in snap:
                return snap[robot_id]
            time.sleep(0.05)
        return None


class RobotLink:
    """Owns one robot: claims it, then streams Drive at 50 Hz and Control at 10 Hz."""

    DRIVE_HZ = 50
    CONTROL_HZ = 10

    def __init__(self, robot_id: int, addr: Addr, token: Optional[int] = None):
        self.robot_id = robot_id
        self.addr = addr
        self.token = token or random.randint(1, 0xFFFFFFFF)
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("0.0.0.0", 0))
        self.sock.settimeout(0.05)

        self.claimed = False
        self.enabled = False
        self.speed_cap_pct = 100
        self.led = (255, 255, 255)
        self.throttle = 0
        self.steer = 0
        self.send_drive = True      # tests can pause the stream to exercise failsafes
        self.send_control = True
        self.telemetry: Optional[p.Telemetry] = None
        self.telemetry_time = 0.0
        self.telemetry_count = 0

        self._seq = 0
        self._ack = threading.Event()
        self._last_ack: Optional[p.ClaimAck] = None
        self._stop = threading.Event()
        self._rx = threading.Thread(target=self._rx_loop, name="RobotLinkRx", daemon=True)
        self._tx = threading.Thread(target=self._tx_loop, name="RobotLinkTx", daemon=True)

    # ------------------------------------------------------------ lifecycle
    def start(self) -> "RobotLink":
        self._rx.start()
        self._tx.start()
        return self

    def close(self, release: bool = True) -> None:
        if release and self.claimed:
            self.release()
        self._stop.set()
        self._tx.join(timeout=1.0)
        self._rx.join(timeout=1.0)
        self.sock.close()

    # ------------------------------------------------------------ commands
    def _next_seq(self) -> int:
        self._seq = (self._seq + 1) & 0xFFFF
        return self._seq

    def _send(self, data: bytes) -> None:
        try:
            self.sock.sendto(data, self.addr)
        except OSError:
            pass

    def claim(self, timeout: float = 2.0) -> bool:
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            self._ack.clear()
            self._send(p.Claim(self.robot_id, self._next_seq(), self.token).pack())
            if self._ack.wait(0.25) and self._last_ack and self._last_ack.token == self.token:
                if self._last_ack.granted:
                    self.claimed = True
                    return True
        return False

    def release(self) -> None:
        self.claimed = False
        self.enabled = False
        for _ in range(3):  # UDP: send a few times
            self._send(p.Claim(self.robot_id, self._next_seq(), self.token, release=True).pack())

    def set_drive(self, throttle: float, steer: float) -> None:
        self.throttle = int(max(-100, min(100, round(throttle))))
        self.steer = int(max(-100, min(100, round(steer))))

    def send_estop(self, broadcast_addr: str = "255.255.255.255") -> None:
        """E-stop every robot on the subnet (and this one directly)."""
        pkt = p.estop_packet(self._next_seq())
        self._send(pkt)
        try:
            self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
            self.sock.sendto(pkt, (broadcast_addr, self.addr[1]))
        except OSError:
            pass
        self.enabled = False

    # ------------------------------------------------------------ threads
    def _tx_loop(self) -> None:
        period = 1.0 / self.DRIVE_HZ
        control_every = max(1, self.DRIVE_HZ // self.CONTROL_HZ)
        n = 0
        next_t = time.monotonic()
        while not self._stop.is_set():
            if self.claimed:
                if self.send_drive:
                    self._send(p.Drive(self.robot_id, self._next_seq(), self.token,
                                       self.throttle, self.steer).pack())
                if self.send_control and n % control_every == 0:
                    r, g, b = self.led
                    self._send(p.Control(self.robot_id, self._next_seq(), self.token, self.enabled,
                                         self.speed_cap_pct, r, g, b).pack())
                n += 1
            next_t += period
            delay = next_t - time.monotonic()
            if delay > 0:
                time.sleep(delay)
            else:
                next_t = time.monotonic()

    def _rx_loop(self) -> None:
        while not self._stop.is_set():
            try:
                data, _ = self.sock.recvfrom(256)
            except socket.timeout:
                continue
            except OSError:
                continue  # incl. Windows ConnectionResetError
            pkt = p.parse(data)
            if pkt is None or pkt.robot_id != self.robot_id:
                continue
            if isinstance(pkt, p.ClaimAck):
                self._last_ack = pkt
                self._ack.set()
            elif isinstance(pkt, p.Telemetry):
                self.telemetry = pkt
                self.telemetry_time = time.monotonic()
                self.telemetry_count += 1
                if pkt.owner_token != self.token:
                    self.claimed = False  # lost ownership (lease expired / released)
