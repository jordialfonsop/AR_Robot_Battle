using ARRB.Robots;
using ARRB.Tracking;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    public class TagPoseTests
    {
        static Ray[] RaysFor(PinholeCamera cam, Vector3[] corners)
        {
            var r = new Ray[4];
            for (int i = 0; i < 4; i++) r[i] = cam.PixelToRay(cam.Project(corners[i]));
            return r;
        }

        static Vector3[] TagCorners(Vector3 center, Quaternion rot, float size)
        {
            float h = size * 0.5f;
            // tag plane: local x right, local y = printed "up"; AprilTag order BL, BR, TR, TL
            return new[]
            {
                center + rot * new Vector3(-h, -h, 0), center + rot * new Vector3(h, -h, 0),
                center + rot * new Vector3(h, h, 0), center + rot * new Vector3(-h, h, 0),
            };
        }

        [TestCase(0f, 0f)]      // upright, facing the camera (a tag on a screen)
        [TestCase(35f, 20f)]    // tilted
        [TestCase(90f, 0f)]     // lying flat on a table
        public void RecoversTagCornersInAnyOrientation(float pitch, float yaw)
        {
            var cam = PinholeCamera.FromFov(1280, 960, 80f, new Pose(new Vector3(0, 1.4f, 0), Quaternion.Euler(25f, 0, 0)));
            var center = new Vector3(0.1f, 0.85f, 0.9f);
            // Rotation that turns the tag to face back toward the camera (normal -Z), then pitch/yaw.
            var rot = Quaternion.Euler(0, yaw, 0) * Quaternion.Euler(pitch, 0, 0) * Quaternion.LookRotation(Vector3.back);
            var truth = TagCorners(center, rot, 0.07f);
            var rays = RaysFor(cam, truth);
            var got = new Vector3[4];
            Assert.IsTrue(TagGeometry.TrySolveTagPose(rays[0], rays[1], rays[2], rays[3], 0.07f, got));
            for (int i = 0; i < 4; i++)
                Assert.Less(Vector3.Distance(got[i], truth[i]), 0.002f, $"corner {i}: {got[i]} vs {truth[i]}");
        }
    }

    public class VirtualRobotModelTests
    {
        static readonly Vector2 BigArena = new Vector2(5, 5);

        static void Run(VirtualRobotModel m, ref double t, float seconds, float throttle, float steer, bool enable = true,
            bool sendCommands = true)
        {
            const float dt = 0.01f;
            for (float s = 0; s < seconds; s += dt)
            {
                if (sendCommands) m.Command(t, throttle, steer, enable, 100);
                t += dt;
                m.Step(t, dt, BigArena);
            }
        }

        [Test]
        public void DrivesForwardAlongItsHeading()
        {
            var m = new VirtualRobotModel(1);
            m.Place(Vector2.zero, 90f);   // facing arena +X
            double t = 0;
            Run(m, ref t, 1f, 1f, 0f);
            // e-puck: ramp to 100 % takes 0.25 s, then 0.129 m/s: ~0.113 m in 1 s.
            Assert.AreEqual(0.113f, m.Position.x, 0.008f);
            Assert.AreEqual(0f, m.Position.y, 0.001f);
            Assert.AreEqual(100f, m.LeftOut, 0.01f);
            Assert.AreEqual(m.Position.x, (float)m.Distance, 0.001f);
        }

        [Test]
        public void SteerRightTurnsClockwise()
        {
            var m = new VirtualRobotModel(1);
            double t = 0;
            Run(m, ref t, 0.5f, 0f, 0.5f);
            Assert.Greater(m.YawDegrees, 10f, "steer right = clockwise = yaw increases");
            Assert.Greater(m.YawTotal, 10.0);
        }

        [Test]
        public void StopsWithoutCommandsAndDisablesAfterOneSecond()
        {
            var m = new VirtualRobotModel(1);
            double t = 0;
            Run(m, ref t, 0.5f, 1f, 0f);
            Assert.Greater(m.LeftOut, 50f);
            Run(m, ref t, 0.3f, 0, 0, sendCommands: false);       // > 250 ms without a drive command
            Assert.AreEqual(0f, m.LeftOut);
            Assert.IsTrue(m.Enabled && m.Failsafe, "drive timeout: motors off, still enabled");
            Run(m, ref t, 0.8f, 0, 0, sendCommands: false);       // > 1 s total
            Assert.IsFalse(m.Enabled, "heartbeat lost: disabled");
        }

        [Test]
        public void DisabledRobotDoesNotMove()
        {
            var m = new VirtualRobotModel(1);
            double t = 0;
            Run(m, ref t, 1f, 1f, 0f, enable: false);
            Assert.AreEqual(Vector2.zero, m.Position);
        }

        [Test]
        public void StaysInsideTheArena()
        {
            var m = new VirtualRobotModel(1);
            m.Place(Vector2.zero, 0f);
            double t = 0;
            const float dt = 0.01f;
            for (int i = 0; i < 400; i++) { m.Command(t, 1, 0, true, 100); t += dt; m.Step(t, dt, new Vector2(0.5f, 0.5f)); }
            Assert.AreEqual(0.5f - m.Radius, m.Position.y, 1e-4f);
        }

        [Test]
        public void RobotsDoNotOverlap()
        {
            var a = new VirtualRobotModel(1);
            var b = new VirtualRobotModel(2);
            a.Place(new Vector2(0, 0), 0);
            b.Place(new Vector2(0.05f, 0), 0);
            VirtualRobotModel.Separate(a, b);
            Assert.AreEqual(a.Radius + b.Radius, Vector2.Distance(a.Position, b.Position), 1e-4f);
        }
    }
}
