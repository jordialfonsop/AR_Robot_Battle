using System.Collections.Generic;
using ARRB.Tracking;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    static class TrackingTestUtil
    {
        /// <summary>A camera 1.3 m above the floor, 0.7 m behind the arena centre, looking down 55° (like a standing player).</summary>
        public static PinholeCamera PlayerCamera(int w = 1280, int h = 960, float hfov = 80f) =>
            PinholeCamera.FromFov(w, h, hfov, new Pose(new Vector3(0f, 1.3f, -0.7f), Quaternion.Euler(55f, 0f, 0f)));

        /// <summary>World corners of a horizontal tag (AprilTag order BL, BR, TR, TL of the printed tag).</summary>
        public static Vector3[] Corners(Vector3 center, float yawDeg, float size)
        {
            Vector3 f = TagGeometry.ForwardFromYaw(yawDeg), r = new Vector3(f.z, 0, -f.x);
            float h = size * 0.5f;
            return new[] { center - r * h - f * h, center + r * h - f * h, center + r * h + f * h, center - r * h + f * h };
        }

        public static Ray[] Rays(in PinholeCamera cam, Vector3[] corners)
        {
            var rays = new Ray[4];
            for (int i = 0; i < 4; i++) rays[i] = cam.PixelToRay(cam.Project(corners[i]));
            return rays;
        }
    }

    public class TagGeometryTests
    {
        [Test]
        public void SolvesPositionAndYawOnKnownPlane()
        {
            var cam = TrackingTestUtil.PlayerCamera();
            var center = new Vector3(0.21f, 0.08f, 0.35f);
            var rays = TrackingTestUtil.Rays(cam, TrackingTestUtil.Corners(center, 30f, 0.06f));

            Assert.IsTrue(TagGeometry.SolveOnHorizontalPlane(rays[0], rays[1], rays[2], rays[3], 0.08f, 0.06f, out var s));
            Assert.Less(Vector3.Distance(s.Center, center), 0.001f);
            Assert.AreEqual(30f, s.YawDegrees, 0.1f);
            Assert.AreEqual(1f, s.SizeRatio, 0.005f);
            Assert.Less(s.Squareness, 1.01f);
        }

        [Test]
        public void EstimatesPlaneHeightFromKnownSize()
        {
            var cam = TrackingTestUtil.PlayerCamera();
            var rays = TrackingTestUtil.Rays(cam, TrackingTestUtil.Corners(new Vector3(-0.3f, 0.08f, 0.1f), -120f, 0.06f));
            // Solve on the wrong plane (floor): the size is off, but the estimate recovers the true height.
            Assert.IsTrue(TagGeometry.SolveOnHorizontalPlane(rays[0], rays[1], rays[2], rays[3], 0f, 0.06f, out var s));
            Assert.Greater(s.SizeRatio, 1.03f);
            Assert.AreEqual(0.08f, s.EstimatedPlaneY, 0.001f);
            Assert.AreEqual(-120f, s.YawDegrees, 0.1f);
        }

        [Test]
        public void RejectsRaysPointingAwayFromPlane()
        {
            var up = new Ray(Vector3.up, Vector3.up);
            Assert.IsFalse(TagGeometry.SolveOnHorizontalPlane(up, up, up, up, 0f, 0.06f, out _));
        }

        [Test]
        public void YawConventions()
        {
            Assert.AreEqual(0f, TagGeometry.YawFromForward(Vector3.forward), 1e-4f);
            Assert.AreEqual(90f, TagGeometry.YawFromForward(Vector3.right), 1e-4f);
            Assert.AreEqual(170f, TagGeometry.WrapDegrees(-190f), 1e-4f);
            Assert.AreEqual(-170f, TagGeometry.WrapDegrees(190f), 1e-4f);
        }
    }

    public class PoseFilterTests
    {
        [Test]
        public void TracksConstantVelocityAndPredicts()
        {
            var f = new PoseFilter2D();
            var v = new Vector2(0.3f, -0.1f);
            for (int i = 0; i <= 60; i++)
            {
                double t = i / 30.0;
                f.Update(v * (float)t, 10f + 20f * (float)t, t);
            }
            Assert.Less((f.Velocity - v).magnitude, 0.02f);
            f.Predict(2.1, out var p, out var yaw);
            Assert.Less((p - v * 2.1f).magnitude, 0.01f);
            Assert.AreEqual(10f + 20f * 2.1f, yaw, 1.5f);
        }

        [Test]
        public void IgnoresSingleOutlierButResetsOnPersistentJump()
        {
            var f = new PoseFilter2D();
            for (int i = 0; i < 10; i++) f.Update(Vector2.zero, 0, i / 30.0);
            Assert.IsFalse(f.Update(new Vector2(1f, 0), 0, 10 / 30.0));
            Assert.Less(f.Position.magnitude, 0.01f);
            f.Update(new Vector2(1f, 0), 0, 11 / 30.0);
            f.Update(new Vector2(1f, 0), 0, 12 / 30.0);   // third in a row -> re-initialise (robot was moved by hand)
            Assert.Less((f.Position - new Vector2(1f, 0)).magnitude, 0.01f);
        }

        [Test]
        public void YawWrapsAcross180()
        {
            var f = new PoseFilter2D();
            for (int i = 0; i < 30; i++) f.Update(Vector2.zero, TagGeometry.WrapDegrees(170f + i * 2f), i / 30.0);
            Assert.AreEqual(TagGeometry.WrapDegrees(170f + 29 * 2f), f.YawDegrees, 2f);
        }
    }

    public class ArenaCalibratorTests
    {
        [Test]
        public void AveragesSamplesAndCorrectsFloorHeight()
        {
            // True floor at y = 0.03 (guardian floor slightly off); we assume 0.
            const float trueFloor = 0.03f;
            var cal = new ArenaCalibrator();
            var rng = new System.Random(1);
            var trueCenter = new Vector3(0.1f, trueFloor, 0.4f);
            for (int i = 0; i < 30; i++)
            {
                var cam = TrackingTestUtil.PlayerCamera();
                cam.Pose.position += new Vector3((float)rng.NextDouble() * 0.2f - 0.1f, 0, (float)rng.NextDouble() * 0.1f);
                var rays = TrackingTestUtil.Rays(cam, TrackingTestUtil.Corners(trueCenter, 15f, 0.12f));
                Assert.IsTrue(TagGeometry.SolveOnHorizontalPlane(rays[0], rays[1], rays[2], rays[3], 0f, 0.12f, out var s));
                cal.Add(s, cam.Pose.position);
            }
            Assert.IsTrue(cal.TryCompute(0f, 0.2f, out var r));
            Assert.AreEqual(trueFloor, r.FloorY, 0.002f);
            Assert.Less(Vector3.Distance(r.Origin, trueCenter), 0.002f);
            Assert.AreEqual(15f, r.YawDegrees, 0.2f);
            Assert.Less(r.PositionSpread, 0.002f);
        }

        [Test]
        public void IgnoresImplausibleFloorEstimate()
        {
            var cal = new ArenaCalibrator();
            var cam = TrackingTestUtil.PlayerCamera();
            // Tag printed at the wrong size: the size-based floor estimate is way off and must be ignored.
            var rays = TrackingTestUtil.Rays(cam, TrackingTestUtil.Corners(new Vector3(0, 0, 0.3f), 0f, 0.20f));
            TagGeometry.SolveOnHorizontalPlane(rays[0], rays[1], rays[2], rays[3], 0f, 0.12f, out var s);
            cal.Add(s, cam.Pose.position);
            Assert.IsTrue(cal.TryCompute(0f, 0.2f, out var r));
            Assert.AreEqual(0f, r.FloorY, 1e-5f);
        }
    }

    public class AprilTagTests
    {
        [Test]
        public void RendersTagStandard41h12()
        {
            var bmp = AprilTagDetector.RenderTag(1, out int cells, out int border);
            Assert.AreEqual(9, cells);
            Assert.AreEqual(5, border);
            Assert.AreEqual(9, bmp.GetLength(0));
            Assert.AreNotEqual(AprilTagDetector.RenderTag(2, out _, out _), bmp);
        }

        static byte[] UprightImage(int id, int w, int h, int pxPerCell, int ox, int oy, int quarterTurns = 0)
        {
            var bmp = AprilTagDetector.RenderTag(id, out int cells, out _);
            var img = new byte[w * h];
            for (int i = 0; i < img.Length; i++) img[i] = 230;
            for (int r = 0; r < cells; r++)
            for (int c = 0; c < cells; c++)
            {
                // rotate the bitmap clockwise by quarterTurns
                int rr = r, cc = c;
                for (int k = 0; k < quarterTurns; k++) { int t = rr; rr = cc; cc = cells - 1 - t; }
                byte v = bmp[r, c] < 128 ? (byte)15 : (byte)240;
                for (int y = 0; y < pxPerCell; y++)
                for (int x = 0; x < pxPerCell; x++)
                    img[(oy + rr * pxPerCell + y) * w + ox + cc * pxPerCell + x] = v;
            }
            return img;
        }

        [Test]
        public void DetectsUprightTagWithExpectedCornerOrder()
        {
            const int w = 320, h = 240;
            var img = UprightImage(1, w, h, 12, 100, 60);
            using var det = new AprilTagDetector(w, h, AprilTagSettings.Default);
            var results = new List<RawTagDetection>();
            det.Detect(img, results);

            Assert.AreEqual(1, results.Count, "tag not detected");
            var d = results[0];
            Assert.AreEqual(1, d.Id);
            Assert.AreEqual(0, d.Hamming);
            // Printed top (row 0) is up in the image: corners 2,3 (top) have smaller y than 0,1 (bottom),
            // and 1,2 (right) have larger x than 0,3 (left).
            Assert.Less(d.C2.y, d.C1.y);
            Assert.Less(d.C3.y, d.C0.y);
            Assert.Greater(d.C1.x, d.C0.x);
            Assert.Greater(d.C2.x, d.C3.x);
            // Border square = 5 cells = 60 px.
            Assert.AreEqual(60f, Vector2.Distance(d.C0, d.C1), 2f);
        }

        [Test]
        public void CornerOrderFollowsTagRotation()
        {
            const int w = 320, h = 240;
            var img = UprightImage(2, w, h, 12, 100, 60, quarterTurns: 1);   // printed top now points right
            using var det = new AprilTagDetector(w, h, AprilTagSettings.Default);
            var results = new List<RawTagDetection>();
            det.Detect(img, results);
            Assert.AreEqual(1, results.Count);
            var d = results[0];
            Assert.AreEqual(2, d.Id);
            Vector2 up = (d.C2 + d.C3) - (d.C0 + d.C1);   // towards printed top
            Assert.Greater(up.x, 0f);
            Assert.Less(Mathf.Abs(up.y), Mathf.Abs(up.x) * 0.05f);
        }

        [Test]
        public void IgnoresImageWithoutTags()
        {
            var img = new byte[320 * 240];
            for (int i = 0; i < img.Length; i++) img[i] = (byte)(i * 7 % 256);
            using var det = new AprilTagDetector(320, 240, AprilTagSettings.Default);
            var results = new List<RawTagDetection>();
            det.Detect(img, results);
            Assert.AreEqual(0, results.Count);
        }
    }

    /// <summary>Whole chain: synthetic camera image → AprilTag → rays → plane solve → robot pose.</summary>
    public class TrackingEndToEndTests
    {
        [Test]
        public void RecoversRobotAndArenaPosesFromRenderedImage()
        {
            var cam = TrackingTestUtil.PlayerCamera(1280, 960, 80f);
            var tags = new[]
            {
                new SyntheticTagRenderer.PlacedTag { Id = 0, Center = new Vector3(0f, 0f, 0.15f), YawDegrees = 5f, BorderSize = 0.12f },
                new SyntheticTagRenderer.PlacedTag { Id = 1, Center = new Vector3(-0.35f, 0.08f, 0.45f), YawDegrees = 40f, BorderSize = 0.07f },
                new SyntheticTagRenderer.PlacedTag { Id = 2, Center = new Vector3(0.4f, 0.08f, 0.6f), YawDegrees = -150f, BorderSize = 0.07f },
            };
            var img = new SyntheticTagRenderer().Render(cam, tags);

            using var det = new AprilTagDetector(cam.Width, cam.Height, AprilTagSettings.Default);
            var found = new List<RawTagDetection>();
            det.Detect(img, found);
            Assert.AreEqual(3, found.Count, "expected all three tags");

            foreach (var d in found)
            {
                var truth = System.Array.Find(tags, t => t.Id == d.Id);
                Ray r0 = cam.PixelToRay(d.C0), r1 = cam.PixelToRay(d.C1), r2 = cam.PixelToRay(d.C2), r3 = cam.PixelToRay(d.C3);
                Assert.IsTrue(TagGeometry.SolveOnHorizontalPlane(r0, r1, r2, r3, truth.Center.y, truth.BorderSize, out var s));
                float posErr = Vector3.Distance(s.Center, truth.Center);
                float yawErr = Mathf.Abs(TagGeometry.WrapDegrees(s.YawDegrees - truth.YawDegrees));
                Assert.Less(posErr, 0.005f, $"tag {d.Id} position error {posErr * 1000f:F1} mm");
                Assert.Less(yawErr, 2f, $"tag {d.Id} yaw error {yawErr:F2}°");
                Assert.AreEqual(1f, s.SizeRatio, 0.05f, $"tag {d.Id} size ratio");
            }
        }

        [Test]
        public void RobotTrackerPipelineMatchesGroundTruth()
        {
            // Same chain as the runtime: sightings -> RobotTracker with an ArenaFrame calibrated from tag 0.
            var cam = TrackingTestUtil.PlayerCamera(1280, 960, 80f);
            var tags = new[]
            {
                new SyntheticTagRenderer.PlacedTag { Id = 0, Center = new Vector3(0.05f, 0f, 0.2f), YawDegrees = 90f, BorderSize = 0.12f },
                new SyntheticTagRenderer.PlacedTag { Id = 1, Center = new Vector3(0.3f, 0.08f, 0.5f), YawDegrees = 0f, BorderSize = 0.07f },
            };
            var img = new SyntheticTagRenderer().Render(cam, tags);
            using var det = new AprilTagDetector(cam.Width, cam.Height, AprilTagSettings.Default);
            var found = new List<RawTagDetection>();
            det.Detect(img, found);

            var sightings = new List<TagSighting>();
            foreach (var d in found)
                sightings.Add(new TagSighting
                {
                    TagId = d.Id, R0 = cam.PixelToRay(d.C0), R1 = cam.PixelToRay(d.C1), R2 = cam.PixelToRay(d.C2),
                    R3 = cam.PixelToRay(d.C3), CameraPosition = cam.Pose.position, CaptureTime = TrackingClock.Now,
                });

            var arenaGo = new GameObject("Arena");
            var trackerGo = new GameObject("Tracker");
            try
            {
                // Edit mode: Awake/OnEnable don't run, so wire things up explicitly.
                var arena = arenaGo.AddComponent<ArenaFrame>();
                var tracker = trackerGo.AddComponent<RobotTracker>();
                tracker.Arena = arena;
                arena.BeginCalibration();

                for (int i = 0; i < arena.SamplesNeeded; i++) tracker.Ingest(sightings);
                Assert.IsTrue(arena.IsCalibrated, "arena did not calibrate");
                Assert.AreEqual(90f, arenaGo.transform.eulerAngles.y, 1f);

                tracker.Ingest(sightings);
                Assert.IsTrue(tracker.TryGetRobot(1, out var r));
                Assert.IsTrue(r.IsTracked);
                // Robot at world (0.3, z 0.5); arena origin (0.05, 0.2) rotated +90°: arena x = -(dz), arena z = dx.
                var expected = new Vector2(-(0.5f - 0.2f), 0.3f - 0.05f);
                Assert.Less((r.ArenaPosition - expected).magnitude, 0.006f, $"arena pos {r.ArenaPosition} vs {expected}");
                Assert.AreEqual(-90f, r.ArenaYaw, 2f);
            }
            finally
            {
                Object.DestroyImmediate(trackerGo);
                Object.DestroyImmediate(arenaGo);
            }
        }
    }
}
