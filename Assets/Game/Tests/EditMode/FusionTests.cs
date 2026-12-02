using System;
using System.Collections.Generic;
using ARRB.Robots;
using ARRB.Tracking;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    /// <summary>
    /// Drives a simulated robot around a circle and feeds a <see cref="RobotFusionFilter"/> with realistic
    /// odometry (scale error, gyro noise, small latency) and camera fixes (noise, larger latency, optional
    /// occlusion), delivered in arrival order like the real app.
    /// </summary>
    sealed class FusionHarness
    {
        public double X, Z, Th;                     // truth; Th clockwise radians
        public double Speed = 0.3, Radius = 0.4;    // m/s, m
        public double OdoScaleError = 0.03;         // 3 % encoder scale error
        public double GyroNoiseDeg = 0.2;           // per sample
        public double FixNoise = 0.006, FixYawNoiseDeg = 1.5;
        public double OdoLatency = 0.01;
        public double[] FixLatencies = { 0.07 };   // one entry per headset
        public Func<double, bool> Occluded = _ => false;
        public bool SendOdometry = true;

        readonly System.Random _rng = new System.Random(7);
        readonly List<(double deliver, Action act)> _pending = new List<(double, Action)>();

        double Gauss() => Math.Sqrt(-2 * Math.Log(1 - _rng.NextDouble())) * Math.Cos(2 * Math.PI * _rng.NextDouble());

        public Vector2 TruthPos => new Vector2((float)X, (float)Z);
        public float TruthYawDeg => TagGeometry.WrapDegrees((float)(Th * Mathf.Rad2Deg));

        /// <summary>Runs until <paramref name="until"/>; <paramref name="probe"/> is called every 10 ms with the current time.</summary>
        public void Run(RobotFusionFilter f, double from, double until, Action<double> probe = null)
        {
            const double dt = 0.001;
            double odoDist = 0, odoYaw = 0, lastOdo = from, nextFix = from + 0.005, nextProbe = from;
            double[] nextFixPerSource = new double[FixLatencies.Length];
            for (int i = 0; i < nextFixPerSource.Length; i++) nextFixPerSource[i] = from + 0.005 + i * 0.011;

            for (double t = from; t < until; t += dt)
            {
                double w = Speed / Radius;
                double thm = Th + 0.5 * w * dt;
                X += Speed * dt * Math.Sin(thm);
                Z += Speed * dt * Math.Cos(thm);
                Th += w * dt;
                odoDist += Speed * dt;
                odoYaw += w * dt;

                if (SendOdometry && t - lastOdo >= 1.0 / 30)
                {
                    double d = odoDist * (1 + OdoScaleError);
                    double dy = odoYaw * Mathf.Rad2Deg + GyroNoiseDeg * Gauss();
                    double ts = t;
                    _pending.Add((t + OdoLatency, () => f.AddOdometry(ts, d, dy, true)));
                    odoDist = odoYaw = 0;
                    lastOdo = t;
                }

                for (int s = 0; s < FixLatencies.Length; s++)
                {
                    if (t < nextFixPerSource[s]) continue;
                    nextFixPerSource[s] += 1.0 / 30;
                    if (Occluded(t)) continue;
                    var p = new Vector2((float)(X + FixNoise * Gauss()), (float)(Z + FixNoise * Gauss()));
                    float yaw = TagGeometry.WrapDegrees((float)(Th * Mathf.Rad2Deg + FixYawNoiseDeg * Gauss()));
                    double ts = t;
                    _pending.Add((t + FixLatencies[s], () => f.AddFix(ts, p, yaw)));
                }

                // Deliver everything that has "arrived" by now, in arrival order.
                _pending.Sort((a, b) => a.deliver.CompareTo(b.deliver));
                while (_pending.Count > 0 && _pending[0].deliver <= t)
                {
                    var a = _pending[0].act;
                    _pending.RemoveAt(0);
                    a();
                }

                if (probe != null && t >= nextProbe) { probe(t); nextProbe += 0.01; }
            }
        }

        public float PosError(RobotFusionFilter f, double now)
        {
            f.TryGetPose(now, out var p, out _, out _, out _, out _);
            return (p - TruthPos).magnitude;
        }
    }

    public class FusionFilterTests
    {
        [Test]
        public void TracksMovingRobotWithOdometryAndDelayedFixes()
        {
            var h = new FusionHarness();
            var f = new RobotFusionFilter();
            float sum = 0; int n = 0; float max = 0;
            h.Run(f, 0, 6, t =>
            {
                if (t < 1) return;
                float e = h.PosError(f, t);
                sum += e; n++; max = Mathf.Max(max, e);
            });
            TestContext.Out.WriteLine($"[metrics] moving robot, odometry + fixes 70 ms late: mean {sum / n * 100:F2} cm, max {max * 100:F2} cm");
            Assert.Less(sum / n, 0.012f, "mean error");
            Assert.Less(max, 0.04f, "max error");
            Assert.AreEqual(TrackingMode.Camera, f.GetMode(6));
            Assert.AreEqual(0, f.Resets);
        }

        [Test]
        public void DeadReckonsThroughOcclusionAndBeatsCameraOnly()
        {
            // Visible 0-3 s, occluded 3-5 s, visible again 5-6 s.
            Func<double, bool> occluded = t => t >= 3 && t < 5;

            var fused = new RobotFusionFilter();
            var h1 = new FusionHarness { Occluded = occluded };
            float fusedErrAt5 = 0; TrackingMode modeAt4 = TrackingMode.None;
            h1.Run(fused, 0, 6, t =>
            {
                if (Math.Abs(t - 4) < 0.005) modeAt4 = fused.GetMode(t);
                if (Math.Abs(t - 4.99) < 0.005) fusedErrAt5 = h1.PosError(fused, t);
            });

            var cameraOnly = new RobotFusionFilter();
            var h2 = new FusionHarness { Occluded = occluded, SendOdometry = false };
            float camErrAt5 = 0; TrackingMode camModeAt4 = TrackingMode.None;
            h2.Run(cameraOnly, 0, 6, t =>
            {
                if (Math.Abs(t - 4) < 0.005) camModeAt4 = cameraOnly.GetMode(t);
                if (Math.Abs(t - 4.99) < 0.005) camErrAt5 = h2.PosError(cameraOnly, t);
            });

            TestContext.Out.WriteLine($"[metrics] after 2 s occlusion: fused {fusedErrAt5 * 100:F1} cm, camera-only {camErrAt5 * 100:F1} cm, " +
                                      $"fused after re-acquire {h1.PosError(fused, 6) * 100:F1} cm");
            Assert.AreEqual(TrackingMode.DeadReckoning, modeAt4, "odometry should carry the robot while occluded");
            Assert.AreEqual(TrackingMode.Lost, camModeAt4, "camera-only has nothing to go on");
            Assert.Less(fusedErrAt5, 0.08f, $"after 2 s of occlusion: {fusedErrAt5 * 100:F1} cm");
            Assert.Greater(camErrAt5, fusedErrAt5 * 3f, $"camera-only {camErrAt5 * 100:F1} cm vs fused {fusedErrAt5 * 100:F1} cm");
            Assert.Less(h1.PosError(fused, 6), 0.02f, "re-converges once visible again");
            Assert.AreEqual(TrackingMode.Camera, fused.GetMode(6));
        }

        [Test]
        public void OutOfOrderFixesFromTwoHeadsetsAreHandled()
        {
            // Two headsets with very different latencies: fixes regularly arrive out of capture order.
            var h = new FusionHarness { FixLatencies = new[] { 0.05, 0.16 } };
            var f = new RobotFusionFilter();
            float sum = 0; int n = 0;
            h.Run(f, 0, 6, t =>
            {
                if (t < 1) return;
                sum += h.PosError(f, t); n++;
            });
            Assert.Less(sum / n, 0.012f);
            Assert.AreEqual(0, f.Resets);
            Assert.Less(f.RejectedFixes, 3);
        }

        [Test]
        public void LateFixGivesSameResultAsInOrder()
        {
            var a = new RobotFusionFilter();
            var b = new RobotFusionFilter();
            var rng = new System.Random(3);
            var fixes = new List<(double t, Vector2 p, float yaw)>();
            for (int i = 0; i < 30; i++)
                fixes.Add((i / 30.0, new Vector2(0.01f * i + (float)rng.NextDouble() * 0.004f, 0.2f), 90f));

            // a: odometry and fixes interleaved in time order. b: all odometry first, then the fixes late.
            foreach (var (t, p, y) in fixes) { a.AddFix(t, p, y); if (t > 0) a.AddOdometry(t + 0.001, 0.01, 0, true); }
            b.AddFix(fixes[0].t, fixes[0].p, fixes[0].yaw);
            foreach (var (t, _, _) in fixes) if (t > 0) b.AddOdometry(t + 0.001, 0.01, 0, true);
            for (int i = 1; i < fixes.Count; i++) b.AddFix(fixes[i].t, fixes[i].p, fixes[i].yaw);

            a.TryGetPose(1.0, out var pa, out var ya, out _, out _, out _);
            b.TryGetPose(1.0, out var pb, out var yb, out _, out _, out _);
            Assert.Less((pa - pb).magnitude, 1e-4f);
            Assert.AreEqual(ya, yb, 0.01f);
        }

        [Test]
        public void RobotMovedByHandIsReacquired()
        {
            var h = new FusionHarness();
            var f = new RobotFusionFilter();
            h.Run(f, 0, 2);
            // Teleport the robot 1 m away: the first fixes are rejected, then the filter re-initialises.
            h.X += 1.0;
            h.Run(f, 2, 3);
            Assert.AreEqual(1, f.Resets);
            Assert.Less(h.PosError(f, 3), 0.03f);
        }

        [Test]
        public void CameraOnlyStillTracksMovingRobot()
        {
            var h = new FusionHarness { SendOdometry = false };
            var f = new RobotFusionFilter();
            float sum = 0; int n = 0;
            h.Run(f, 0, 5, t =>
            {
                if (t < 1) return;
                sum += h.PosError(f, t); n++;
            });
            TestContext.Out.WriteLine($"[metrics] camera only, moving robot: mean {sum / n * 100:F2} cm");
            Assert.Less(sum / n, 0.025f, $"mean {sum / n * 100:F1} cm");
        }
    }

    public class OdometryTests
    {
        static RobotTelemetry Tel(uint millis, int encL, int encR, float yawCcwDeg, bool enc = true, bool imu = true)
        {
            var st = RobotStateBits.Enabled;
            if (enc) st |= RobotStateBits.HasEncoders;
            if (imu) st |= RobotStateBits.ImuValid;
            return new RobotTelemetry
            {
                RobotMillis = millis, EncLeft = encL, EncRight = encR,
                YawCentiDeg = (short)Mathf.RoundToInt(TagGeometry.WrapDegrees(yawCcwDeg) * 100), State = st,
            };
        }

        static OdometryConfig Cfg(bool imu = true) => new OdometryConfig { TicksPerMeter = 1000, WheelBase = 0.1f, PreferImu = imu };

        [Test]
        public void IntegratesDistanceAndConvertsYawToClockwise()
        {
            var o = new RobotOdometryIntegrator(Cfg(), epoch: 5);
            Assert.IsTrue(o.TryAdd(Tel(1000, 0, 0, 0), 10.0, out var s0));
            Assert.AreEqual(0, s0.Distance, 1e-9);
            Assert.IsTrue(o.TryAdd(Tel(1033, 300, 300, 0), 10.035, out _));
            Assert.IsTrue(o.TryAdd(Tel(1066, 500, 700, 30), 10.068, out var s2));   // turned left 30°
            Assert.AreEqual(0.6, s2.Distance, 1e-6);
            Assert.AreEqual(-30, s2.YawDegrees, 0.01, "CCW +30 from the robot is -30 in Unity's clockwise yaw");
            Assert.IsTrue(s2.HasImu);
            Assert.AreEqual(5, s2.Epoch);
        }

        [Test]
        public void EncoderHeadingWhenNoImu()
        {
            var o = new RobotOdometryIntegrator(Cfg(imu: false));
            o.TryAdd(Tel(0, 0, 0, 0, imu: false), 0, out _);
            o.TryAdd(Tel(33, -50, 50, 0, imu: false), 0.033, out var s);   // spin left in place
            Assert.AreEqual(0, s.Distance, 1e-9);
            // dTheta = (dR - dL) / b = 0.1 m / 0.1 m = 1 rad CCW -> -57.3° clockwise
            Assert.AreEqual(-57.2958, s.YawDegrees, 0.01);
            Assert.IsFalse(s.HasImu);
        }

        [Test]
        public void HandlesYawWrapEncoderWrapAndDuplicates()
        {
            var o = new RobotOdometryIntegrator(Cfg());
            o.TryAdd(Tel(0, int.MaxValue - 100, int.MaxValue - 100, 179), 0, out _);
            Assert.IsTrue(o.TryAdd(Tel(33, unchecked(int.MaxValue + 100), unchecked(int.MaxValue + 100), -179), 0.033, out var s));
            Assert.AreEqual(0.2, s.Distance, 1e-6, "int32 encoder wrap");
            Assert.AreEqual(-2, s.YawDegrees, 0.01, "+179 -> -179 is +2° CCW, not -358°");
            Assert.IsFalse(o.TryAdd(Tel(33, 0, 0, 0), 0.034, out _), "duplicate packet ignored");
        }

        [Test]
        public void RobotRebootStartsNewEpoch()
        {
            var o = new RobotOdometryIntegrator(Cfg(), epoch: 1);
            o.TryAdd(Tel(50000, 0, 0, 0), 1, out _);
            o.TryAdd(Tel(50033, 100, 100, 0), 1.033, out var before);
            o.TryAdd(Tel(200, 0, 0, 0), 2, out var after);   // robot rebooted: millis went backwards
            Assert.AreEqual(1, o.Reboots);
            Assert.AreNotEqual(before.Epoch, after.Epoch);

            var d = new OdometryDifferencer();
            Assert.IsFalse(d.TryAdd(before, out _));
            Assert.IsFalse(d.TryAdd(after, out _), "new epoch re-baselines instead of producing a jump");
        }

        [Test]
        public void ClockOffsetUsesLeastDelayedPacket()
        {
            var o = new RobotOdometryIntegrator(Cfg());
            // Robot clock = local clock - 100 s; network delay varies between 2 and 40 ms.
            double[] delays = { 0.040, 0.012, 0.002, 0.030, 0.025 };
            OdometrySample s = default;
            for (int i = 0; i < delays.Length; i++)
            {
                uint millis = (uint)(1000 + i * 33);
                o.TryAdd(Tel(millis, i * 10, i * 10, 0), millis / 1000.0 + 100 + delays[i], out s);
            }
            double trueLocal = (1000 + 4 * 33) / 1000.0 + 100;
            Assert.AreEqual(trueLocal + 0.002, s.Time, 0.0005, "offset locks onto the 2 ms packet");
        }

        [Test]
        public void DifferencerProducesDeltasAndRejectsJumps()
        {
            var d = new OdometryDifferencer();
            Assert.IsFalse(d.TryAdd(new OdometrySample { Time = 1, Distance = 2, YawDegrees = 10, Epoch = 1 }, out _));
            Assert.IsTrue(d.TryAdd(new OdometrySample { Time = 1.033, Distance = 2.01, YawDegrees = 12, Epoch = 1, HasImu = true }, out var a));
            Assert.AreEqual(0.01, a.Distance, 1e-9);
            Assert.AreEqual(2, a.YawDegrees, 1e-9);
            Assert.IsFalse(d.TryAdd(new OdometrySample { Time = 1.02, Distance = 2.02, Epoch = 1 }, out _), "older sample");
            Assert.IsFalse(d.TryAdd(new OdometrySample { Time = 1.1, Distance = 5, Epoch = 1 }, out _), "implausible jump");
        }
    }
}
