"""Protocol + robot behaviour tests against the simulator.

    python -m unittest discover -s tools/tests -v
"""
from __future__ import annotations

import socket
import sys
import time
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from arrb import protocol as p  # noqa: E402
from arrb.client import Discovery, RobotLink  # noqa: E402
from arrb.sim import SimRobot  # noqa: E402


def free_udp_port() -> int:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def wait_until(pred, timeout=2.0, step=0.01) -> bool:
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if pred():
            return True
        time.sleep(step)
    return pred()


class ProtocolTests(unittest.TestCase):
    def test_round_trip(self):
        pkts = [
            p.Drive(1, 65535, 0xDEADBEEF, -100, 100, 3),
            p.Control(2, 7, 0x12345678, True, 55, 1, 2, 3),
            p.Claim(1, 9, 42), p.Claim(1, 10, 42, release=True),
            p.ClaimAck(1, 11, 42, True, 42),
            p.Telemetry(1, 12, 42, 300, 123456, -5000, 6000, -17999, 7400, 0x1F, 80, -100, 100),
        ]
        sizes = [13, 15, 10, 10, 16, 32]
        for pkt, size in zip(pkts, sizes):
            data = pkt.pack()
            self.assertEqual(len(data), size, type(pkt).__name__)
            self.assertEqual(p.parse(data), pkt)

    def test_rejects_garbage(self):
        good = p.Drive(1, 1, 1, 0, 0).pack()
        self.assertIsNone(p.parse(b""))
        self.assertIsNone(p.parse(good[:-1]))
        self.assertIsNone(p.parse(bytes([0x00]) + good[1:]))   # bad magic
        self.assertIsNone(p.parse(good[:1] + bytes([2]) + good[2:]))  # bad version

    def test_clamps(self):
        d = p.parse(p.Drive(1, 1, 1, 500, -500).pack())
        self.assertEqual((d.throttle, d.steer), (100, -100))

    def test_seq_wrap(self):
        self.assertTrue(p.seq_newer(1, 0))
        self.assertTrue(p.seq_newer(0, 65535))
        self.assertTrue(p.seq_newer(5, 65530))
        self.assertFalse(p.seq_newer(65530, 5))
        self.assertFalse(p.seq_newer(5, 5))

    def test_beacon(self):
        b = p.Beacon(2, "Blue", "3070FF", 4212, "0.1.0", 0xABCDEF01)
        self.assertEqual(b.pack(), b"ARRB|1|2|Blue|3070FF|4212|0.1.0|ABCDEF01")
        self.assertEqual(p.parse_beacon(b.pack()), b)
        self.assertIsNone(p.parse_beacon(b"ARRB|2|1|x|x|1|x|0"))
        self.assertIsNone(p.parse_beacon(b"hello"))

    def test_mix(self):
        self.assertEqual(p.mix(100, 0, 100), (100, 100))
        self.assertEqual(p.mix(0, 100, 100), (100, -100))
        self.assertEqual(p.mix(100, 100, 100), (100, 0))  # scaled to fit
        self.assertEqual(p.mix(100, 0, 50), (50, 50))


class RobotBehaviourTests(unittest.TestCase):
    def setUp(self):
        self.beacon_port = free_udp_port()
        self.sim = SimRobot(1, "Red", "FF3030", cmd_port=0, bind_host="127.0.0.1",
                            beacon_port=self.beacon_port, beacon_targets=["127.0.0.1"]).start()
        self.addr = ("127.0.0.1", self.sim.cmd_port)
        self.links = []

    def tearDown(self):
        for link in self.links:
            link.close(release=False)
        self.sim.stop()

    def link(self, **kw) -> RobotLink:
        l = RobotLink(1, self.addr, **kw).start()
        self.links.append(l)
        return l

    def test_discovery(self):
        disc = Discovery(self.beacon_port).start()
        try:
            info = disc.wait_for(1, timeout=2.5)
        finally:
            disc.stop()
        self.assertIsNotNone(info)
        self.assertEqual((info.name, info.cmd_port, info.owner_token), ("Red", self.sim.cmd_port, 0))

    def test_claim_is_exclusive(self):
        a, b = self.link(), self.link()
        self.assertTrue(a.claim())
        self.assertFalse(b.claim(timeout=0.6))
        self.assertTrue(wait_until(lambda: a.telemetry is not None and a.telemetry.owner_token == a.token))

    def test_disabled_robot_does_not_move(self):
        a = self.link()
        self.assertTrue(a.claim())
        a.set_drive(100, 0)
        time.sleep(0.4)
        self.assertEqual((self.sim.out_l, self.sim.out_r), (0.0, 0.0))
        self.assertFalse(a.telemetry.enabled)

    def test_drive_moves_and_ramps(self):
        a = self.link()
        self.assertTrue(a.claim())
        a.enabled = True
        a.speed_cap_pct = 50
        a.set_drive(100, 0)
        self.assertTrue(wait_until(lambda: self.sim.out_l > 0, 0.5))
        self.assertLess(self.sim.out_l, 50)  # still ramping, not a step
        self.assertTrue(wait_until(lambda: abs(self.sim.out_l - 50) < 1e-6, 1.0))  # capped at 50 %
        self.assertTrue(wait_until(lambda: a.telemetry.enc_left > 100 and a.telemetry.left_out == 50, 1.0))

    def test_drive_timeout_failsafe(self):
        a = self.link()
        self.assertTrue(a.claim())
        a.enabled = True
        a.set_drive(80, 0)
        self.assertTrue(wait_until(lambda: self.sim.out_l > 10, 1.0))
        a.send_drive = False                       # app freezes, Control heartbeat continues
        t0 = time.monotonic()
        self.assertTrue(wait_until(lambda: self.sim.out_l == 0, 1.0))
        self.assertLess(time.monotonic() - t0, 0.45)
        self.assertTrue(wait_until(lambda: a.telemetry.failsafe and a.telemetry.enabled, 0.5))

    def test_control_heartbeat_timeout_disables(self):
        a = self.link()
        self.assertTrue(a.claim())
        a.enabled = True
        a.set_drive(50, 0)
        self.assertTrue(wait_until(lambda: self.sim.enabled, 0.5))
        a.send_control = False
        self.assertTrue(wait_until(lambda: not self.sim.enabled, 1.6))
        self.assertEqual(self.sim.out_l, 0)

    def test_lease_expiry_lets_another_claim(self):
        a, b = self.link(), self.link()
        self.assertTrue(a.claim())
        a.send_drive = a.send_control = False      # owner goes silent
        self.assertFalse(b.claim(timeout=0.5))
        self.assertTrue(b.claim(timeout=3.0))
        self.assertEqual(self.sim.owner_token, b.token)
        self.assertFalse(self.sim.enabled)         # new owner starts disabled

    def test_release(self):
        a, b = self.link(), self.link()
        self.assertTrue(a.claim())
        a.release()
        self.assertTrue(wait_until(lambda: self.sim.owner_token == 0, 0.5))
        self.assertTrue(b.claim())

    def test_estop_from_anyone(self):
        a = self.link()
        self.assertTrue(a.claim())
        a.enabled = True
        a.set_drive(80, 0)
        self.assertTrue(wait_until(lambda: self.sim.out_l > 10, 1.0))
        a.send_control = False                     # so the owner doesn't immediately re-enable
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.sendto(p.estop_packet(), self.addr)
        s.close()
        self.assertTrue(wait_until(lambda: not self.sim.enabled and self.sim.out_l == 0, 0.5))

    def test_wrong_token_ignored(self):
        a = self.link()
        self.assertTrue(a.claim())
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.sendto(p.Control(1, 1, a.token ^ 1, True).pack(), self.addr)
        s.sendto(p.Drive(1, 1, a.token ^ 1, 100, 0).pack(), self.addr)
        s.close()
        time.sleep(0.2)
        self.assertFalse(self.sim.enabled)
        self.assertEqual(self.sim.cmd_throttle, 0)


if __name__ == "__main__":
    unittest.main()
