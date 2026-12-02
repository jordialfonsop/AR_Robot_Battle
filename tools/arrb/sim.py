"""Simulated robot that speaks the ARRB protocol exactly like the ESP32 firmware.

Lets you develop and test the Quest app and PC tools without hardware.
The behaviour (claim/lease, failsafes, mixing, ramp) mirrors
firmware/robot/src/main.cpp — keep them in sync.

It also integrates a differential-drive model so encoder ticks and yaw look
like a real robot (useful later for tracking/fusion work).
"""
from __future__ import annotations

import math
import socket
import threading
import time
from typing import Iterable, List, Optional, Tuple

from . import protocol as p

Addr = Tuple[str, int]


def _now_ms() -> int:
    return int(time.monotonic() * 1000)


class SimRobot:
    # Physical model (roughly an N20-motor robot)
    MAX_WHEEL_SPEED_MPS = 0.5
    WHEEL_BASE_M = 0.10
    TICKS_PER_M = 3370.0  # ~360 ticks/rev, 34 mm wheels

    def __init__(self, robot_id: int = 1, name: str = "Red", color_hex: str = "FF3030",
                 cmd_port: int = p.DEFAULT_CMD_PORT, bind_host: str = "0.0.0.0",
                 beacon_port=p.BEACON_PORT,
                 beacon_targets: Optional[Iterable[str]] = ("<broadcast>", "127.0.0.1"),
                 fw_version: str = "sim-0.1.0", verbose: bool = False):
        self.robot_id = robot_id
        self.name = name
        self.color_hex = color_hex
        self.fw_version = fw_version
        # one port or several (several local listeners, e.g. two app instances on one PC)
        self.beacon_ports = [beacon_port] if isinstance(beacon_port, int) else list(beacon_port)
        self.beacon_targets: List[str] = list(beacon_targets or [])
        self.verbose = verbose

        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        self.sock.bind((bind_host, cmd_port))
        self.sock.settimeout(0.002)
        self.cmd_port = self.sock.getsockname()[1]

        # --- protocol state (mirrors firmware)
        self.owner_token = 0
        self.owner_addr: Optional[Addr] = None
        self.last_owner_ms = 0
        self.last_drive_ms = -10_000
        self.last_control_ms = -10_000
        self.enabled = False
        self.have_drive_seq = False
        self.last_drive_seq = 0
        self.cmd_throttle = 0
        self.cmd_steer = 0
        self.speed_cap = 100
        self.led = (255, 255, 255)
        self.out_l = 0.0
        self.out_r = 0.0
        self.tx_seq = 0

        # --- physical state
        self.enc_l = 0.0
        self.enc_r = 0.0
        self.x = 0.0
        self.y = 0.0
        self.yaw = 0.0  # radians, CCW positive

        self._stop = threading.Event()
        self._thread: Optional[threading.Thread] = None
        self._t0 = _now_ms()

    # ------------------------------------------------------------ lifecycle
    def start(self) -> "SimRobot":
        self._thread = threading.Thread(target=self._run, name=f"SimRobot{self.robot_id}", daemon=True)
        self._thread.start()
        return self

    def stop(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=1.0)
        self.sock.close()

    def __enter__(self):
        return self.start()

    def __exit__(self, *exc):
        self.stop()

    # ------------------------------------------------------------ main loop
    def _run(self) -> None:
        last_step = _now_ms()
        last_telem = 0
        last_beacon = -10_000
        while not self._stop.is_set():
            self._drain()
            now = _now_ms()
            if now - last_step >= 10:
                self._step(now, (now - last_step) / 1000.0)
                last_step = now
            if self.owner_token and self.owner_addr and now - last_telem >= 33:
                self._send_telemetry(now)
                last_telem = now
            if now - last_beacon >= 1000:
                self._send_beacon()
                last_beacon = now

    def _drain(self) -> None:
        while True:
            try:
                data, addr = self.sock.recvfrom(256)
            except socket.timeout:
                return
            except (ConnectionResetError, OSError):
                # Windows reports ICMP "port unreachable" as an error on the next recv.
                if self._stop.is_set():
                    return
                continue
            self.handle(data, addr, _now_ms())

    # ------------------------------------------------------------ protocol
    def _log(self, msg: str) -> None:
        if self.verbose:
            print(f"[sim {self.name}#{self.robot_id}] {msg}", flush=True)

    def _set_owner(self, token: int, addr: Optional[Addr], now: int) -> None:
        if token != self.owner_token:
            self.enabled = False
            self.have_drive_seq = False
            self.cmd_throttle = self.cmd_steer = 0
            self.speed_cap = 100
            self._log(f"owner {self.owner_token:08X} -> {token:08X}")
        self.owner_token = token
        self.owner_addr = addr
        self.last_owner_ms = now

    def handle(self, data: bytes, addr: Addr, now: int) -> None:
        pkt = p.parse(data)
        if pkt is None or pkt.robot_id not in (self.robot_id, p.ROBOT_ALL):
            return

        if isinstance(pkt, p.Claim) and pkt.robot_id == self.robot_id and pkt.token != 0:
            if pkt.release:
                if pkt.token == self.owner_token:
                    self._set_owner(0, None, now)
                return
            lease_expired = self.owner_token != 0 and now - self.last_owner_ms > p.LEASE_MS
            granted = self.owner_token in (0, pkt.token) or lease_expired
            if granted:
                self._set_owner(pkt.token, addr, now)
            self.tx_seq += 1
            ack = p.ClaimAck(self.robot_id, self.tx_seq, pkt.token, granted, self.owner_token)
            self._send(ack.pack(), addr)

        elif isinstance(pkt, p.Drive) and pkt.robot_id == self.robot_id:
            if pkt.token == 0 or pkt.token != self.owner_token:
                return
            self.owner_addr, self.last_owner_ms = addr, now
            if self.have_drive_seq and not p.seq_newer(pkt.seq, self.last_drive_seq):
                return  # stale / duplicate
            self.have_drive_seq = True
            self.last_drive_seq = pkt.seq
            self.cmd_throttle = max(-100, min(100, pkt.throttle))
            self.cmd_steer = max(-100, min(100, pkt.steer))
            self.last_drive_ms = now

        elif isinstance(pkt, p.Control):
            if pkt.robot_id == p.ROBOT_ALL:
                if not pkt.enable:
                    if self.enabled:
                        self._log("E-STOP")
                    self.enabled = False
                return
            if pkt.token == 0 or pkt.token != self.owner_token:
                return
            self.owner_addr, self.last_owner_ms = addr, now
            if pkt.enable != self.enabled:
                self._log("enabled" if pkt.enable else "disabled")
            self.enabled = pkt.enable
            self.speed_cap = min(100, pkt.speed_cap_pct)
            self.led = (pkt.r, pkt.g, pkt.b)
            self.last_control_ms = now

    def _motors_allowed(self, now: int) -> bool:
        return (self.owner_token != 0 and self.enabled and now - self.last_drive_ms <= p.DRIVE_TIMEOUT_MS)

    def _step(self, now: int, dt: float) -> None:
        # Timeouts
        if self.owner_token and now - self.last_owner_ms > p.LEASE_MS:
            self._log("lease expired")
            self._set_owner(0, None, now)
        if self.enabled and now - self.last_control_ms > p.CONTROL_TIMEOUT_MS:
            self._log("control heartbeat lost -> disabled")
            self.enabled = False

        # Outputs: snap to 0 when not allowed, otherwise ramp toward the mixed target.
        if not self._motors_allowed(now):
            self.out_l = self.out_r = 0.0
        else:
            tl, tr = p.mix(self.cmd_throttle, self.cmd_steer, self.speed_cap)
            step = p.RAMP_PCT_PER_S * dt
            self.out_l += max(-step, min(step, tl - self.out_l))
            self.out_r += max(-step, min(step, tr - self.out_r))

        # Differential-drive kinematics
        vl = self.out_l / 100.0 * self.MAX_WHEEL_SPEED_MPS
        vr = self.out_r / 100.0 * self.MAX_WHEEL_SPEED_MPS
        v = (vl + vr) / 2.0
        w = (vr - vl) / self.WHEEL_BASE_M
        self.x += v * math.cos(self.yaw) * dt
        self.y += v * math.sin(self.yaw) * dt
        self.yaw = (self.yaw + w * dt + math.pi) % (2 * math.pi) - math.pi
        self.enc_l += vl * dt * self.TICKS_PER_M
        self.enc_r += vr * dt * self.TICKS_PER_M

    def state_bits(self, now: int) -> int:
        bits = p.ST_IMU_VALID | p.ST_HAS_ENCODERS
        fresh = now - self.last_drive_ms <= p.DRIVE_TIMEOUT_MS
        if self.enabled:
            bits |= p.ST_ENABLED
            if not fresh:
                bits |= p.ST_FAILSAFE
        if fresh:
            bits |= p.ST_DRIVE_FRESH
        return bits

    def _send_telemetry(self, now: int) -> None:
        self.tx_seq += 1
        t = p.Telemetry(
            robot_id=self.robot_id, seq=self.tx_seq, owner_token=self.owner_token,
            last_drive_seq=self.last_drive_seq, robot_millis=now - self._t0,
            enc_left=int(self.enc_l), enc_right=int(self.enc_r),
            yaw_centi_deg=int(round(math.degrees(self.yaw) * 100)), battery_mv=7400,
            state=self.state_bits(now), speed_cap_pct=self.speed_cap,
            left_out=int(round(self.out_l)), right_out=int(round(self.out_r)))
        self._send(t.pack(), self.owner_addr)

    def _send_beacon(self) -> None:
        b = p.Beacon(self.robot_id, self.name, self.color_hex, self.cmd_port, self.fw_version, self.owner_token)
        for host in self.beacon_targets:
            for port in self.beacon_ports:
                self._send(b.pack(), (host, port))

    def _send(self, data: bytes, addr: Optional[Addr]) -> None:
        if addr is None:
            return
        try:
            self.sock.sendto(data, addr)
        except OSError:
            pass  # unreachable broadcast / interface down: ignore like the firmware does
