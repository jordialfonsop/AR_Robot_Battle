"""e-puck bridge tests against an emulated e-puck (no hardware, no pyserial needed).

    python -m unittest discover -s tools/tests -v
"""
from __future__ import annotations

import queue
import sys
import threading
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from arrb import protocol as p  # noqa: E402
from arrb.client import RobotLink  # noqa: E402
from arrb.epuck import (EpuckRobot, EpuckSercom, STEPS_PER_M, parse_positions,  # noqa: E402
                        unwrap16)


class FakeEpuck:
    """Emulates the e-puck's ASCII sercom over a serial-like interface. Wheel counters are 16-bit and wrap."""

    def __init__(self, start_pos=(0, 0), latency=0.002):
        self.speed = (0, 0)
        self.pos = [float(start_pos[0]), float(start_pos[1])]
        self.body_led = 0
        self.latency = latency
        self.powered = True
        self.log = []
        self._replies: "queue.Queue[bytes]" = queue.Queue()
        self._lock = threading.Lock()
        self._t = time.monotonic()

    def _advance(self):
        now = time.monotonic()
        dt = now - self._t
        self._t = now
        self.pos[0] += self.speed[0] * dt
        self.pos[1] += self.speed[1] * dt

    # --- serial-like API
    def write(self, data: bytes) -> int:
        cmd = data.decode().strip()
        with self._lock:
            self._advance()
            self.log.append(cmd)
            if not self.powered:
                return len(data)
            parts = cmd.split(",")
            c = parts[0].upper()
            if c == "D":
                self.speed = (int(parts[1]), int(parts[2]))
                reply = "d"
            elif c == "Q":
                w = lambda v: ((int(v) + 0x8000) & 0xFFFF) - 0x8000   # noqa: E731
                reply = f"q,{w(self.pos[0])},{w(self.pos[1])}"
            elif c == "B":
                self.body_led = int(parts[1])
                reply = "b"
            elif c == "S":
                self.speed = (0, 0)
                reply = "s"
            elif c == "V":
                reply = "v,Version 1.2.2 August 2008 GCtronic"
            else:
                reply = "z,Command not found"
            self._replies.put((reply + "\r\n").encode())
        return len(data)

    def readline(self) -> bytes:
        try:
            line = self._replies.get(timeout=0.15)
        except queue.Empty:
            return b""
        time.sleep(self.latency)
        return line

    def reset_input_buffer(self) -> None:
        while not self._replies.empty():
            self._replies.get_nowait()

    def close(self) -> None:
        pass

    def speeds_sent(self):
        with self._lock:
            return [tuple(int(x) for x in c.split(",")[1:]) for c in self.log if c.startswith("D,")]


def wait_until(pred, timeout=2.0):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if pred():
            return True
        time.sleep(0.01)
    return pred()


class SercomTests(unittest.TestCase):
    def test_parse_and_unwrap(self):
        self.assertEqual(parse_positions("q,123,-45\r\n"), (123, -45))
        self.assertIsNone(parse_positions("d"))
        self.assertEqual(unwrap16(32760, -32766), 10)      # forward across the wrap
        self.assertEqual(unwrap16(-32766, 32760), -10)     # backward across the wrap
        self.assertEqual(unwrap16(100, 50), -50)

    def test_counters_survive_16bit_wrap(self):
        fake = FakeEpuck(start_pos=(32000, -32000))
        s = EpuckSercom(fake, poll_hz=50).start()
        try:
            self.assertTrue(wait_until(lambda: s.connected))
            s.set_speed(1000, -1000)
            time.sleep(1.5)                                  # 1500 steps: both counters wrap
            s.set_speed(0, 0)
            time.sleep(0.1)
            left, right, _ = s.positions
            self.assertAlmostEqual(left, 1500, delta=150)
            self.assertAlmostEqual(right, -1500, delta=150)
            self.assertIn("Version", s.version)
        finally:
            s.close()

    def test_speed_is_clamped_and_stop_sent_on_close(self):
        fake = FakeEpuck()
        s = EpuckSercom(fake).start()
        self.assertTrue(wait_until(lambda: s.connected))
        s.set_speed(5000, -5000)
        self.assertTrue(wait_until(lambda: fake.speed == (1000, -1000)))
        s.close()
        self.assertEqual(fake.speed, (0, 0))

    def test_detects_robot_switched_off(self):
        fake = FakeEpuck()
        s = EpuckSercom(fake).start()
        try:
            self.assertTrue(wait_until(lambda: s.connected))
            fake.powered = False
            self.assertTrue(wait_until(lambda: not s.connected, 3.0))
        finally:
            s.close()


class BridgeTests(unittest.TestCase):
    """The bridged e-puck must behave on the network exactly like the other robots."""

    def setUp(self):
        self.fake = FakeEpuck()
        self.sercom = EpuckSercom(self.fake, poll_hz=30).start()
        self.assertTrue(wait_until(lambda: self.sercom.connected))
        self.robot = EpuckRobot(self.sercom, 1, "Red", "FF3030", cmd_port=0, bind_host="127.0.0.1",
                                beacon_targets=[]).start()
        self.link = RobotLink(1, ("127.0.0.1", self.robot.cmd_port)).start()

    def tearDown(self):
        self.link.close(release=False)
        self.robot.stop()
        self.sercom.close()

    def test_claim_enable_drive_maps_to_wheel_speeds(self):
        self.assertTrue(self.link.claim())
        self.link.enabled = True
        self.link.set_drive(100, 0)
        self.assertTrue(wait_until(lambda: self.fake.speed == (1000, 1000), 2.0), self.fake.speed)
        self.assertEqual(self.fake.body_led, 1, "green body LED shows the robot is enabled")
        # steer right -> left wheel faster
        self.link.set_drive(50, 50)
        self.assertTrue(wait_until(lambda: self.fake.speed[0] > self.fake.speed[1] + 500, 2.0), self.fake.speed)

    def test_telemetry_reports_wheel_steps_as_encoders(self):
        self.assertTrue(self.link.claim())
        self.link.enabled = True
        self.link.set_drive(60, 0)
        time.sleep(1.0)
        t = self.link.telemetry
        self.assertIsNotNone(t)
        self.assertTrue(t.state & p.ST_HAS_ENCODERS)
        self.assertFalse(t.state & p.ST_IMU_VALID, "e-puck v1 has no gyro")
        self.assertGreater(t.enc_left, 300)
        self.assertAlmostEqual(t.enc_left, t.enc_right, delta=40)
        # sanity: 600 steps/s for ~1 s is ~7.7 cm
        self.assertLess(t.enc_left / STEPS_PER_M, 0.1)

    def test_wheels_stop_when_drive_commands_stop(self):
        self.assertTrue(self.link.claim())
        self.link.enabled = True
        self.link.set_drive(80, 0)
        self.assertTrue(wait_until(lambda: self.fake.speed[0] > 0, 2.0))
        self.link.send_drive = False          # app frozen / Wi-Fi gone
        t0 = time.monotonic()
        self.assertTrue(wait_until(lambda: self.fake.speed == (0, 0), 1.0))
        self.assertLess(time.monotonic() - t0, 0.6)

    def test_estop_stops_wheels(self):
        self.assertTrue(self.link.claim())
        self.link.enabled = True
        self.link.set_drive(80, 0)
        self.assertTrue(wait_until(lambda: self.fake.speed[0] > 0, 2.0))
        self.link.send_control = False
        import socket
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.sendto(p.estop_packet(), ("127.0.0.1", self.robot.cmd_port))
        s.close()
        self.assertTrue(wait_until(lambda: self.fake.speed == (0, 0), 1.0))

    def test_robot_not_claimable_while_bluetooth_is_down(self):
        self.fake.powered = False
        self.assertTrue(wait_until(lambda: not self.sercom.connected, 3.0))
        self.assertFalse(self.link.claim(timeout=0.6))


if __name__ == "__main__":
    unittest.main()
