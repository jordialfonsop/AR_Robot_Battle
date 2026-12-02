"""ARRB robot link protocol v1 — byte-level spec in docs/PROTOCOL.md.

Keep in sync with firmware/robot/src/protocol.h and
Assets/Game/Robots/RobotProtocol.cs.
"""
from __future__ import annotations

import struct
from dataclasses import dataclass
from typing import Optional, Tuple, Union

MAGIC = 0xAB
VERSION = 1

T_DRIVE = 0x01
T_CONTROL = 0x02
T_CLAIM = 0x03
T_RELEASE = 0x04
T_TELEMETRY = 0x10
T_CLAIM_ACK = 0x11

ROBOT_ALL = 0xFF

DEFAULT_CMD_PORT = 4210
BEACON_PORT = 4211

ST_ENABLED = 1 << 0
ST_DRIVE_FRESH = 1 << 1
ST_FAILSAFE = 1 << 2
ST_IMU_VALID = 1 << 3
ST_HAS_ENCODERS = 1 << 4

DRIVE_TIMEOUT_MS = 250
CONTROL_TIMEOUT_MS = 1000
LEASE_MS = 2000
RAMP_PCT_PER_S = 400.0

_HDR = struct.Struct("<BBBBH")                 # 6
_DRIVE = struct.Struct("<BBBBHIbbB")           # 13
_CONTROL = struct.Struct("<BBBBHIBBBBB")       # 15
_CLAIM = struct.Struct("<BBBBHI")              # 10 (Claim and Release)
_CLAIM_ACK = struct.Struct("<BBBBHIBBI")       # 16
_TELEMETRY = struct.Struct("<BBBBHIHIiihHBBbb")  # 32

assert (_HDR.size, _DRIVE.size, _CONTROL.size, _CLAIM.size, _CLAIM_ACK.size, _TELEMETRY.size) == (
    6, 13, 15, 10, 16, 32)


def _clamp(v: int, lo: int, hi: int) -> int:
    return lo if v < lo else hi if v > hi else v


def seq_newer(a: int, b: int) -> bool:
    """True if 16-bit sequence number `a` is newer than `b` (wrap-aware)."""
    d = (a - b) & 0xFFFF
    return d != 0 and d < 0x8000


@dataclass
class Drive:
    robot_id: int
    seq: int
    token: int
    throttle: int
    steer: int
    flags: int = 0

    def pack(self) -> bytes:
        return _DRIVE.pack(MAGIC, VERSION, T_DRIVE, self.robot_id, self.seq & 0xFFFF, self.token,
                           _clamp(self.throttle, -100, 100), _clamp(self.steer, -100, 100), self.flags & 0xFF)


@dataclass
class Control:
    robot_id: int
    seq: int
    token: int
    enable: bool
    speed_cap_pct: int = 100
    r: int = 255
    g: int = 255
    b: int = 255

    def pack(self) -> bytes:
        return _CONTROL.pack(MAGIC, VERSION, T_CONTROL, self.robot_id, self.seq & 0xFFFF, self.token,
                             1 if self.enable else 0, _clamp(self.speed_cap_pct, 0, 100),
                             self.r & 0xFF, self.g & 0xFF, self.b & 0xFF)


@dataclass
class Claim:
    robot_id: int
    seq: int
    token: int
    release: bool = False

    def pack(self) -> bytes:
        return _CLAIM.pack(MAGIC, VERSION, T_RELEASE if self.release else T_CLAIM, self.robot_id,
                           self.seq & 0xFFFF, self.token)


@dataclass
class ClaimAck:
    robot_id: int
    seq: int
    token: int
    granted: bool
    owner_token: int

    def pack(self) -> bytes:
        return _CLAIM_ACK.pack(MAGIC, VERSION, T_CLAIM_ACK, self.robot_id, self.seq & 0xFFFF, self.token,
                               1 if self.granted else 0, 0, self.owner_token)


@dataclass
class Telemetry:
    robot_id: int
    seq: int
    owner_token: int
    last_drive_seq: int
    robot_millis: int
    enc_left: int
    enc_right: int
    yaw_centi_deg: int
    battery_mv: int
    state: int
    speed_cap_pct: int
    left_out: int
    right_out: int

    def pack(self) -> bytes:
        return _TELEMETRY.pack(MAGIC, VERSION, T_TELEMETRY, self.robot_id, self.seq & 0xFFFF, self.owner_token,
                               self.last_drive_seq & 0xFFFF, self.robot_millis & 0xFFFFFFFF,
                               self.enc_left, self.enc_right, self.yaw_centi_deg, self.battery_mv,
                               self.state, self.speed_cap_pct, self.left_out, self.right_out)

    @property
    def enabled(self) -> bool:
        return bool(self.state & ST_ENABLED)

    @property
    def failsafe(self) -> bool:
        return bool(self.state & ST_FAILSAFE)


Packet = Union[Drive, Control, Claim, ClaimAck, Telemetry]


def parse(buf: bytes) -> Optional[Packet]:
    """Parse one datagram. Returns None for anything malformed or unknown."""
    if len(buf) < _HDR.size:
        return None
    magic, version, ptype, robot_id, seq = _HDR.unpack_from(buf)
    if magic != MAGIC or version != VERSION:
        return None
    n = len(buf)
    if ptype == T_DRIVE and n == _DRIVE.size:
        f = _DRIVE.unpack(buf)
        return Drive(robot_id, seq, f[5], f[6], f[7], f[8])
    if ptype == T_CONTROL and n == _CONTROL.size:
        f = _CONTROL.unpack(buf)
        return Control(robot_id, seq, f[5], f[6] != 0, f[7], f[8], f[9], f[10])
    if ptype in (T_CLAIM, T_RELEASE) and n == _CLAIM.size:
        f = _CLAIM.unpack(buf)
        return Claim(robot_id, seq, f[5], release=(ptype == T_RELEASE))
    if ptype == T_CLAIM_ACK and n == _CLAIM_ACK.size:
        f = _CLAIM_ACK.unpack(buf)
        return ClaimAck(robot_id, seq, f[5], f[6] != 0, f[8])
    if ptype == T_TELEMETRY and n == _TELEMETRY.size:
        f = _TELEMETRY.unpack(buf)
        return Telemetry(robot_id, seq, *f[5:])
    return None


# ---------------------------------------------------------------- beacon

@dataclass
class Beacon:
    robot_id: int
    name: str
    color_hex: str
    cmd_port: int
    fw_version: str
    owner_token: int

    def pack(self) -> bytes:
        return (f"ARRB|{VERSION}|{self.robot_id}|{self.name}|{self.color_hex}|{self.cmd_port}|"
                f"{self.fw_version}|{self.owner_token:08X}").encode("ascii")


def parse_beacon(buf: bytes) -> Optional[Beacon]:
    try:
        parts = buf.decode("ascii").split("|")
        if len(parts) != 8 or parts[0] != "ARRB" or int(parts[1]) != VERSION:
            return None
        return Beacon(int(parts[2]), parts[3], parts[4], int(parts[5]), parts[6], int(parts[7], 16))
    except (UnicodeDecodeError, ValueError):
        return None


def estop_packet(seq: int = 0) -> bytes:
    """Broadcast e-stop: disables every robot that receives it."""
    return Control(ROBOT_ALL, seq, 0, enable=False, speed_cap_pct=0, r=0, g=0, b=0).pack()


def mix(throttle: float, steer: float, speed_cap_pct: float) -> Tuple[float, float]:
    """Arcade mix used by the robot: returns (left, right) in -100..100."""
    left, right = throttle + steer, throttle - steer
    m = max(abs(left), abs(right))
    if m > 100.0:
        left, right = left * 100.0 / m, right * 100.0 / m
    k = max(0.0, min(100.0, speed_cap_pct)) / 100.0
    return left * k, right * k
