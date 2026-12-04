using ARRB.Robots;
using ARRB.Tracking;
using ARRB.UI;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    public class GameFlowTests
    {
        // ------------------------------------------------------------ gear lever
        [Test]
        public void LeverGatesHaveHysteresis()
        {
            Assert.AreEqual(Gear.Neutral, GearShifter.GearForAngle(0f, Gear.Neutral));
            Assert.AreEqual(Gear.Drive, GearShifter.GearForAngle(GearShifter.GateAngle, Gear.Neutral), "forward = D");
            Assert.AreEqual(Gear.Reverse, GearShifter.GearForAngle(-GearShifter.GateAngle, Gear.Neutral), "back = R");
            // Just past halfway back towards N: still in gear (no chatter at the boundary).
            float halfway = GearShifter.GateAngle * 0.45f;
            Assert.AreEqual(Gear.Drive, GearShifter.GearForAngle(halfway, Gear.Drive));
            Assert.AreEqual(Gear.Neutral, GearShifter.GearForAngle(halfway, Gear.Neutral));
            // Straight from D to R in one sweep.
            Assert.AreEqual(Gear.Reverse, GearShifter.GearForAngle(-GearShifter.GateAngle, Gear.Drive));
            Assert.AreEqual(Gear.Drive, GearShifter.GearForAngle(90f, Gear.Neutral), "clamped");
        }

        [Test]
        public void GearsGiveThrottle()
        {
            Assert.AreEqual(1f, GearShifter.ThrottleFor(Gear.Drive));
            Assert.AreEqual(0f, GearShifter.ThrottleFor(Gear.Neutral));
            Assert.AreEqual(-0.5f, GearShifter.ThrottleFor(Gear.Reverse, 0.5f));
        }

        [Test]
        public void LeverBuildsAndClicksIntoGates()
        {
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            var g = new GearShifter(mat);
            try
            {
                int changes = 0;
                g.Changed += _ => changes++;
                Assert.AreEqual(Gear.Neutral, g.Current);
                // A hand pushing the knob forward selects D; pulling it back towards the driver, R.
                g.Grab();
                Vector3 pivot = g.Root.position;
                g.Hold(pivot + new Vector3(0, 0.09f, 0.05f));
                Assert.AreEqual(Gear.Drive, g.Current);
                g.Release();
                for (int i = 0; i < 30; i++) g.Tick(0.02f);
                Assert.AreEqual(Gear.Drive, g.Current, "stays in gear when let go");
                g.Grab();
                g.Hold(pivot + new Vector3(0, 0.09f, -0.05f));
                g.Release();
                Assert.AreEqual(Gear.Reverse, g.Current);
                g.Set(Gear.Neutral, feedback: false);
                Assert.AreEqual(3, changes);
                Assert.IsTrue(g.InReach(g.KnobPosition));
            }
            finally
            {
                g.Dispose();
                Object.DestroyImmediate(mat);
            }
        }

        // ------------------------------------------------------------ match start
        [Test]
        public void MatchStartsWhenEveryoneIsReady()
        {
            Assert.AreEqual(MatchPhase.Lobby, MatchRules.Next(MatchPhase.Lobby, 2, 1, 0, 0));
            Assert.AreEqual(MatchPhase.Countdown, MatchRules.Next(MatchPhase.Lobby, 2, 2, 0, 0));
            Assert.AreEqual(MatchPhase.Lobby, MatchRules.Next(MatchPhase.Lobby, 0, 0, 0, 0), "nobody there");
            Assert.AreEqual(MatchPhase.Countdown, MatchRules.Next(MatchPhase.Countdown, 2, 2, 9.9, 10));
            Assert.AreEqual(MatchPhase.Racing, MatchRules.Next(MatchPhase.Countdown, 2, 2, 10, 10));
            Assert.AreEqual(MatchPhase.Lobby, MatchRules.Next(MatchPhase.Countdown, 2, 1, 5, 10), "someone un-readied");
            Assert.AreEqual(MatchPhase.Lobby, MatchRules.Next(MatchPhase.Countdown, 3, 2, 5, 10), "a new player joined");
            Assert.AreEqual(MatchPhase.Racing, MatchRules.Next(MatchPhase.Racing, 2, 0, 50, 10), "racing until the host stops it");
        }

        [Test]
        public void CountdownBeats()
        {
            Assert.AreEqual(4, CountdownView.BeatFor(3.4));   // READY?
            Assert.AreEqual(3, CountdownView.BeatFor(2.9));
            Assert.AreEqual(1, CountdownView.BeatFor(0.2));
            Assert.AreEqual(0, CountdownView.BeatFor(0));     // GO!
            Assert.AreEqual(0, CountdownView.BeatFor(-0.5));
        }

        // ------------------------------------------------------------ arena
        [Test]
        public void SurfaceNearOrBelowTheFloorGoesOnTheFloor()
        {
            Assert.AreEqual(0f, ArenaFrame.GuardSurface(-0.05f, 0f, 0.08f), "below the floor");
            Assert.AreEqual(0f, ArenaFrame.GuardSurface(0.03f, 0f, 0.08f), "a few cm above: the floor");
            Assert.AreEqual(0.74f, ArenaFrame.GuardSurface(0.74f, 0f, 0.08f), "a table stays a table");
            Assert.AreEqual(1.2f, ArenaFrame.GuardSurface(1.15f, 1.2f, 0.08f), "floor not at 0");
        }

        static TagPlaneSolution MarkerAt(Vector3 onSurface, float yaw, Vector3 cam, float planeY)
        {
            // The same marker solved on a reference plane: points scale linearly from the camera.
            float k = (cam.y - planeY) / (cam.y - onSurface.y);
            return new TagPlaneSolution
            {
                Center = cam + (onSurface - cam) * k, PlaneY = planeY, EstimatedPlaneY = onSurface.y,
                YawDegrees = yaw, Forward = TagGeometry.ForwardFromYaw(yaw), SizeRatio = 1f, Squareness = 1f,
            };
        }

        [Test]
        public void ArenaFollowsAMovedMarker()
        {
            var go = new GameObject("Arena");
            try
            {
                var arena = go.AddComponent<ArenaFrame>();
                arena.Apply(new ArenaCalibrationResult { Origin = new Vector3(0, 0.7f, 1f), YawDegrees = 0f, SurfaceY = 0.7f, Samples = 30 });
                var cam = new Vector3(0, 1.6f, 0);
                // Noise-sized offsets don't move it.
                for (int i = 0; i < 6; i++) arena.AddLiveSample(MarkerAt(new Vector3(0.005f, 0.7f, 1f), 0.5f, cam, 0.6f), cam);
                for (int i = 0; i < 10; i++) arena.StepLive(0.02f);
                Assert.IsFalse(arena.IsFollowingMarker);
                Assert.AreEqual(0f, arena.transform.position.x, 1e-4f);

                // Moved 20 cm and turned 30°: the arena glides after it.
                for (int i = 0; i < 6; i++) arena.AddLiveSample(MarkerAt(new Vector3(0.2f, 0.7f, 1f), 30f, cam, 0.6f), cam);
                for (int i = 0; i < 60; i++) arena.StepLive(0.02f);
                Assert.IsTrue(arena.IsFollowingMarker);
                Assert.AreEqual(0.2f, arena.transform.position.x, 0.005f);
                Assert.AreEqual(30f, arena.transform.eulerAngles.y, 0.5f);
                Assert.AreEqual(0.7f, arena.SurfaceY, 0.005f);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void HandPlacedArenaIgnoresTheMarker()
        {
            var go = new GameObject("Arena");
            try
            {
                var arena = go.AddComponent<ArenaFrame>();
                arena.Apply(new ArenaCalibrationResult { Origin = new Vector3(0, 0f, 1f), SurfaceY = 0f, Samples = 0 });
                var cam = new Vector3(0, 1.6f, 0);
                for (int i = 0; i < 6; i++) arena.AddLiveSample(MarkerAt(new Vector3(0.5f, 0f, 1f), 0f, cam, -0.1f), cam);
                for (int i = 0; i < 30; i++) arena.StepLive(0.02f);
                Assert.AreEqual(0f, arena.transform.position.x, 1e-4f);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void StandInArenaGivesWayToTheMarker()
        {
            var go = new GameObject("Arena");
            try
            {
                var arena = go.AddComponent<ArenaFrame>();
                arena.PlaceProvisional(new Vector3(0, 0f, 1.2f), 0f);
                Assert.IsTrue(arena.IsCalibrated, "karts can drive on the stand-in");
                Assert.IsTrue(arena.IsProvisional);
                Assert.IsTrue(arena.IsCalibrating, "still looking for the marker");

                var cam = new Vector3(0, 1.6f, 0);
                for (int i = 0; i < arena.SamplesNeeded; i++)
                    arena.AddCalibrationSample(MarkerAt(new Vector3(0.4f, 0f, 1f), 10f, cam, -0.1f), cam);
                Assert.IsFalse(arena.IsProvisional);
                Assert.IsFalse(arena.IsCalibrating);
                Assert.AreEqual(0.4f, arena.transform.position.x, 0.005f);
                Assert.AreEqual(10f, arena.transform.eulerAngles.y, 0.5f);
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ------------------------------------------------------------ ignition key
        [Test]
        public void KeyClicksOverWithHysteresis()
        {
            float on = IgnitionKey.OnAngle;
            Assert.IsFalse(IgnitionKey.OnForAngle(0f, false));
            Assert.IsFalse(IgnitionKey.OnForAngle(on * 0.5f, false), "not past the click yet");
            Assert.IsTrue(IgnitionKey.OnForAngle(on, false));
            Assert.IsTrue(IgnitionKey.OnForAngle(on * 0.5f, true), "stays on until well back");
            Assert.IsFalse(IgnitionKey.OnForAngle(on * 0.2f, true));
        }

        [Test]
        public void WristTwistIsMeasuredAboutTheKey()
        {
            var axis = Vector3.forward;   // pointing away from the driver
            // Clockwise as the driver sees it = a negative turn about +Z in Unity.
            Assert.AreEqual(40f, IgnitionKey.TwistDegrees(Quaternion.identity, Quaternion.AngleAxis(-40f, axis), axis), 0.01f);
            Assert.AreEqual(-25f, IgnitionKey.TwistDegrees(Quaternion.identity, Quaternion.AngleAxis(25f, axis), axis), 0.01f);
            // Swinging the hand around without twisting it doesn't turn the key.
            Assert.AreEqual(0f, IgnitionKey.TwistDegrees(Quaternion.identity, Quaternion.AngleAxis(30f, Vector3.up), axis), 0.01f);
            // Relative to the grab pose, whatever it was.
            var grab = Quaternion.Euler(20f, 70f, -10f);
            Assert.AreEqual(50f, IgnitionKey.TwistDegrees(grab, Quaternion.AngleAxis(-50f, axis) * grab, axis), 0.01f);
        }

        [Test]
        public void KeyTurnsOnAndOffByHand()
        {
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            var key = new IgnitionKey(mat);
            try
            {
                int turns = 0;
                bool last = false;
                key.Turned += on => { turns++; last = on; };
                Vector3 axis = key.Root.forward;
                var grab = Quaternion.Euler(0, 0, 15f);
                key.Grab(grab);
                key.Hold(Quaternion.AngleAxis(-30f, axis) * grab);
                Assert.IsFalse(key.On, "half a turn isn't enough");
                key.Hold(Quaternion.AngleAxis(-IgnitionKey.OnAngle, axis) * grab);
                Assert.IsTrue(key.On);
                Assert.AreEqual(1, turns);
                Assert.IsTrue(last);
                key.Release();
                for (int i = 0; i < 30; i++) key.Tick(0.02f);
                Assert.IsTrue(key.On, "stays on when let go");

                key.Grab(grab);
                key.Hold(Quaternion.AngleAxis(IgnitionKey.OnAngle, axis) * grab);
                key.Release();
                Assert.IsFalse(key.On);
                Assert.AreEqual(2, turns);

                key.Set(true);   // the game turning it (e.g. synced state): no hand event
                Assert.IsTrue(key.On);
                Assert.AreEqual(2, turns);
                Assert.IsTrue(key.InReach(key.HeadPosition));
            }
            finally
            {
                key.Dispose();
                Object.DestroyImmediate(mat);
            }
        }
    }
}
