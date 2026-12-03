"""The robot side of the ARRB protocol (docs/PROTOCOL.md), shared by every robot implementation:

* ``SimRobot`` (arrb.sim)        — simulated robot for tests and development;
* ``EpuckRobot`` (arrb.epuck)    — bridge to a real e-puck over Bluetooth;
* firmware/robot (ESP32, C++)     — the original DIY robot; keep its behaviour in sync with this file.

It implements discovery beacons, claim/lease ownership, Drive/Control handling, the safety rules
(drive timeout -> motors stop, control heartbeat timeout -> disabled, lease expiry -> unowned, broadcast
e-stop) and the arcade mix + ramp. Subclasses only decide what to do with the motor outputs
(``_apply_outputs``) and what odometry to report (``_odometry``).
"""
from __future__ import annotations

import socket
import threading
import time
from typing import Iterable, List, Optional, Tuple

from . import protocol as p

Addr = Tuple[str, int]


def now_ms() -> int:
    return int(time.monotonic() * 1000)


class ProtocolRobot:
    STEP_MS = 10          # motor update period
    TELEMETRY_MS = 33
    BEACON_MS = 1000
    LOG_PREFIX = "robot"

    def __init__(self, robot_id: int = 1, name: str = "Red", color_hex: str = "FF3030",
                 cmd_port: int = p.DEFAULT_CMD_PORT, bind_host: str = "0.0.0.0",
                 beacon_port=p.BEACON_PORT,
                 beacon_targets: Optional[Iterable[str]] = ("<broadcast>", "127.0.0.1"),
                 fw_version: str = "0.1.0", verbose: bool = False):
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

        self._stop = threading.Event()
        self._thread: Optional[threading.Thread] = None
        self._t0 = now_ms()

    # ------------------------------------------------------------ hooks for subclasses
    def _apply_outputs(self, now: int, dt: float) -> None:
        """Called every STEP_MS after self.out_l / self.out_r (-100..100) were updated."""

    def _odometry(self) -> Tuple[int, int, int, bool, bool, int]:
        """(enc_left, enc_right, yaw_centi_deg_ccw, imu_valid, has_encoders, battery_mv)."""
        return 0, 0, 0, False, False, 0

    def is_available(self) -> bool:
        """False hides the robot (no beacons), e.g. while a bridged robot isn't connected."""
        return True

    def _on_stopped(self) -> None:
        """Called once when the robot service stops (e.g. send a final stop to real hardware)."""

    # ------------------------------------------------------------ lifecycle
    def start(self) -> "ProtocolRobot":
        self._thread = threading.Thread(target=self._run, name=f"{self.LOG_PREFIX}{self.robot_id}", daemon=True)
        self._thread.start()
        return self

    def stop(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=1.0)
        self.out_l = self.out_r = 0.0
        self._on_stopped()
        self.sock.close()

    def __enter__(self):
        return self.start()

    def __exit__(self, *exc):
        self.stop()

    # ------------------------------------------------------------ main loop
    def _run(self) -> None:
        last_step = now_ms()
        last_telem = 0
        last_beacon = -10_000
        while not self._stop.is_set():
            self._drain()
            now = now_ms()
            if now - last_step >= self.STEP_MS:
                self._step(now, (now - last_step) / 1000.0)
                last_step = now
            if self.owner_token and self.owner_addr and now - last_telem >= self.TELEMETRY_MS:
                self._send_telemetry(now)
                last_telem = now
            if now - last_beacon >= self.BEACON_MS:
                if self.is_available():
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
            self.handle(data, addr, now_ms())

    # ------------------------------------------------------------ protocol
    def _log(self, msg: str) -> None:
        if self.verbose:
            print(f"[{self.LOG_PREFIX} {self.name}#{self.robot_id}] {msg}", flush=True)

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
            if not self.is_available():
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
        return (self.owner_token != 0 and self.enabled and self.is_available()
                and now - self.last_drive_ms <= p.DRIVE_TIMEOUT_MS)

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
        self._apply_outputs(now, dt)

    def state_bits(self, now: int) -> int:
        _, _, _, imu, enc, _ = self._odometry()
        bits = (p.ST_IMU_VALID if imu else 0) | (p.ST_HAS_ENCODERS if enc else 0)
        fresh = now - self.last_drive_ms <= p.DRIVE_TIMEOUT_MS
        if self.enabled:
            bits |= p.ST_ENABLED
            if not fresh:
                bits |= p.ST_FAILSAFE
        if fresh:
            bits |= p.ST_DRIVE_FRESH
        return bits

    def _send_telemetry(self, now: int) -> None:
        enc_l, enc_r, yaw_centi, _, _, battery = self._odometry()
        self.tx_seq += 1
        t = p.Telemetry(
            robot_id=self.robot_id, seq=self.tx_seq, owner_token=self.owner_token,
            last_drive_seq=self.last_drive_seq, robot_millis=now - self._t0,
            enc_left=_i32(enc_l), enc_right=_i32(enc_r), yaw_centi_deg=yaw_centi, battery_mv=battery,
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


def _i32(v: int) -> int:
    """Wrap to int32 like the firmware's counters."""
    v = int(v) & 0xFFFFFFFF
    return v - 0x1_0000_0000 if v >= 0x8000_0000 else v
