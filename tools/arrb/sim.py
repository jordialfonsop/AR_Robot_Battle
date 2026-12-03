"""Simulated robot that speaks the ARRB protocol exactly like a real robot.

Lets you develop and test the Quest app and PC tools without hardware. The protocol behaviour
(claim/lease, failsafes, mixing, ramp) lives in arrb.robot_base and is shared with the e-puck bridge.

This class adds a differential-drive model so encoder ticks and yaw look like a real robot.
The default geometry is the e-puck's (the robot used by the project); pass ``geometry="diy"`` for the
original ESP32 robot.
"""
from __future__ import annotations

import math
from typing import Tuple

from .robot_base import ProtocolRobot, now_ms  # noqa: F401  (now_ms re-exported for tests)

GEOMETRIES = {
    # e-puck v1: 1000 steps/rev, 41 mm wheels, 53 mm axle; bridge default max speed 1000 steps/s
    "epuck": dict(max_wheel_speed=1000 / (1000 / (math.pi * 0.041)), wheel_base=0.053,
                  ticks_per_m=1000 / (math.pi * 0.041), imu=False),
    # DIY ESP32 robot: N20 motors, ~360 ticks/rev, 34 mm wheels, MPU-6050
    "diy": dict(max_wheel_speed=0.5, wheel_base=0.10, ticks_per_m=3370.0, imu=True),
}


class SimRobot(ProtocolRobot):
    LOG_PREFIX = "sim"

    def __init__(self, *args, geometry: str = "epuck", fw_version: str = "sim-0.2.0", **kwargs):
        super().__init__(*args, fw_version=fw_version, **kwargs)
        g = GEOMETRIES[geometry]
        self.MAX_WHEEL_SPEED_MPS = g["max_wheel_speed"]
        self.WHEEL_BASE_M = g["wheel_base"]
        self.TICKS_PER_M = g["ticks_per_m"]
        self.has_imu = g["imu"]

        # --- physical state
        self.enc_l = 0.0
        self.enc_r = 0.0
        self.x = 0.0
        self.y = 0.0
        self.yaw = 0.0  # radians, CCW positive

    def _apply_outputs(self, now: int, dt: float) -> None:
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

    def _odometry(self) -> Tuple[int, int, int, bool, bool, int]:
        yaw = int(round(math.degrees(self.yaw) * 100)) if self.has_imu else 0
        return int(self.enc_l), int(self.enc_r), yaw, self.has_imu, True, 7400 if self.has_imu else 0
