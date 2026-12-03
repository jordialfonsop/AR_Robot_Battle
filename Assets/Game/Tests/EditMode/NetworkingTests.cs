using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using ARRB.Networking;
using ARRB.Tracking;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ARRB.Tests
{
    public class SessionDiscoveryTests
    {
        [Test]
        public void BeaconRoundTrip()
        {
            var b = new SessionBeacon { Name = "Arena|1", GamePort = 7777, Players = 2 };
            string s = b.Format();
            Assert.AreEqual("ARRBSESSION|1|Arena/1|7777|2", s);
            Assert.IsTrue(SessionBeacon.TryParse(s, out var p));
            Assert.AreEqual("Arena/1", p.Name);
            Assert.AreEqual(7777, p.GamePort);
            Assert.AreEqual(2, p.Players);
        }

        [Test]
        public void BeaconRejectsGarbage()
        {
            Assert.IsFalse(SessionBeacon.TryParse("ARRB|1|1|Red|FF3030|4210|0.1.0|00000000", out _));  // robot beacon
            Assert.IsFalse(SessionBeacon.TryParse("ARRBSESSION|2|x|7777|0", out _));                   // other version
            Assert.IsFalse(SessionBeacon.TryParse("ARRBSESSION|1|x|0|0", out _));                      // bad port
            Assert.IsFalse(SessionBeacon.TryParse("", out _));
        }

        [Test]
        public void BrowserFindsAdvertisedSessionOverLoopback()
        {
            const int port = 47212;
            using var browser = new SessionBrowser(port);
            using var advertiser = new SessionAdvertiser("TestArena", 7788, port);
            var sw = Stopwatch.StartNew();
            List<DiscoveredSession> found = null;
            while (sw.Elapsed.TotalSeconds < 3)
            {
                found = browser.Snapshot();
                if (found.Exists(s => s.Beacon.Name == "TestArena")) break;
                Thread.Sleep(50);
            }
            var hit = found?.Find(s => s.Beacon.Name == "TestArena");
            Assert.IsNotNull(hit, "session beacon not received");
            Assert.AreEqual(7788, hit.Beacon.GamePort);
        }
    }

    public class OwnershipTests
    {
        [Test]
        public void ClaimRules()
        {
            const ulong none = RobotOwnership.None;
            Assert.IsTrue(RobotOwnership.CanClaim(none, 1, false), "free robot");
            Assert.IsTrue(RobotOwnership.CanClaim(1, 1, true), "already mine");
            Assert.IsFalse(RobotOwnership.CanClaim(0, 1, true), "owned by a connected player");
            Assert.IsTrue(RobotOwnership.CanClaim(0, 1, false), "owner disconnected");
        }

        [Test]
        public void NetGuidRoundTrip()
        {
            var g = Guid.NewGuid();
            var n = NetGuid.From(g);
            Assert.AreEqual(g, n.ToGuid());
            Assert.IsFalse(n.IsEmpty);
            Assert.IsTrue(default(NetGuid).IsEmpty);
            Assert.AreEqual(Guid.Empty, default(NetGuid).ToGuid());
        }
    }

    public class SharedArenaTests
    {
        GameObject _arenaGo, _anchorGo, _trackerGo;
        ArenaFrame _arena;
        RobotTracker _tracker;

        [SetUp]
        public void SetUp()
        {
            _arenaGo = new GameObject("Arena");
            _arena = _arenaGo.AddComponent<ArenaFrame>();
            _anchorGo = new GameObject("Anchor");
            _trackerGo = new GameObject("Tracker");
            _tracker = _trackerGo.AddComponent<RobotTracker>();
            _tracker.Arena = _arena;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_trackerGo);
            Object.DestroyImmediate(_anchorGo);
            Object.DestroyImmediate(_arenaGo);
        }

        [Test]
        public void FollowAnchorUsesAnchorPoseLevelled()
        {
            _anchorGo.transform.SetPositionAndRotation(new Vector3(1f, 0.02f, 2f), Quaternion.Euler(3f, 30f, -2f));
            int v = _arena.CalibrationVersion;
            _arena.FollowAnchor(_anchorGo.transform);

            Assert.IsTrue(_arena.IsCalibrated);
            Assert.IsTrue(_arena.IsFollowingAnchor);
            Assert.AreEqual(v + 1, _arena.CalibrationVersion);
            Assert.AreEqual(0.02f, _arena.SurfaceY, 1e-5f);
            Assert.AreEqual(30f, _arenaGo.transform.eulerAngles.y, 0.01f);
            Assert.AreEqual(0f, _arenaGo.transform.eulerAngles.x, 0.01f);

            // A point 0.5 m in front of the anchor is arena (0, 0.5).
            var w = _anchorGo.transform.position + Quaternion.Euler(0, 30f, 0) * new Vector3(0, 0, 0.5f);
            var a = _arena.WorldToArena(w);
            Assert.AreEqual(0f, a.x, 1e-4f);
            Assert.AreEqual(0.5f, a.y, 1e-4f);

            _arena.BeginCalibration();
            Assert.IsFalse(_arena.IsFollowingAnchor, "recalibrating detaches from the anchor");
        }

        [Test]
        public void HostFusesObservationsFromOtherHeadsets()
        {
            _arena.FollowAnchor(_anchorGo.transform);
            double t = TrackingClock.Now;
            for (int i = 0; i < 5; i++)
                _tracker.IngestArenaObservation(2, new Vector2(0.3f, -0.2f), 45f, t - 0.1 + i * 0.02, 0.02f);

            Assert.IsTrue(_tracker.TryGetRobot(2, out var s, includeRemote: false));
            Assert.IsTrue(s.IsTracked);
            Assert.IsFalse(s.FromRemote);
            Assert.Less((s.ArenaPosition - new Vector2(0.3f, -0.2f)).magnitude, 0.01f);
            Assert.AreEqual(45f, s.ArenaYaw, 1f);
            Assert.AreEqual(5, _tracker.RemoteObservations);
        }

        [Test]
        public void ClientFallsBackToRemotePoseWhenItDoesNotSeeTheRobot()
        {
            _arena.FollowAnchor(_anchorGo.transform);
            _tracker.RegisterRemotePose(1, (out TrackedRobotState st) =>
            {
                st = new TrackedRobotState { HasPose = true, IsTracked = true, ArenaPosition = new Vector2(-0.4f, 0.1f), ArenaYaw = 90f };
                return true;
            });

            Assert.IsTrue(_tracker.TryGetRobot(1, out var s));
            Assert.IsTrue(s.FromRemote);
            Assert.IsTrue(s.IsTracked);
            Assert.AreEqual(new Vector2(-0.4f, 0.1f), s.ArenaPosition);
            Assert.Less(Vector3.Distance(s.WorldPosition, _arena.ArenaToWorld(new Vector2(-0.4f, 0.1f))), 1e-4f);

            // Own sighting wins over the remote pose.
            _tracker.IngestArenaObservation(1, new Vector2(0.2f, 0.2f), 0f, TrackingClock.Now, 0f);
            Assert.IsTrue(_tracker.TryGetRobot(1, out var own));
            Assert.IsFalse(own.FromRemote);

            _tracker.RegisterRemotePose(1, null);
        }

        [Test]
        public void LocalSightingsRaiseObservedEvent()
        {
            var cam = TrackingTestUtil.PlayerCamera();
            var rays = TrackingTestUtil.Rays(cam, TrackingTestUtil.Corners(new Vector3(0.1f, 0.055f, 0.3f), 20f, 0.04f));
            var sightings = new List<TagSighting>
            {
                new TagSighting { TagId = 1, R0 = rays[0], R1 = rays[1], R2 = rays[2], R3 = rays[3], CaptureTime = TrackingClock.Now },
            };
            var got = new List<RobotObservation>();
            _tracker.Observed += got.Add;
            _tracker.Ingest(sightings);
            _tracker.Observed -= got.Add;

            Assert.AreEqual(1, got.Count);
            Assert.AreEqual(1, got[0].RobotId);
            Assert.Less((got[0].ArenaPosition - new Vector2(0.1f, 0.3f)).magnitude, 0.002f);
            Assert.AreEqual(20f, got[0].ArenaYaw, 0.2f);
        }
    }
}
