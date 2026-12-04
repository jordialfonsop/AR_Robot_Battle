using ARRB.Networking;
using ARRB.Robots;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    public class RemoteRigTests
    {
        static SteeringWheel.RigSnapshot Sample(Vector3 basePos, Quaternion baseRot)
        {
            return new SteeringWheel.RigSnapshot
            {
                WheelShown = true, Show = 1f, BasePos = basePos, BaseRot = baseRot, WheelAngle = -35f,
                Gear = Gear.Drive, LeverAngle = GearShifter.GateAngle, KeyOn = true, KeyAngle = IgnitionKey.OnAngle,
                Swap = true, RobotId = 2,
                LeftValid = true, LeftPos = basePos + new Vector3(-0.17f, 0.05f, 0f), LeftRot = Quaternion.Euler(-40f, 10f, 5f),
                RightValid = true, RightPos = basePos + new Vector3(0.3f, -0.1f, 0.03f), RightRot = Quaternion.Euler(10f, -20f, 0f),
                LeftHolding = true, LeftTrigger = 0.5f, LeftGrip = 1f, RightTrigger = 0f, RightGrip = 0.2f,
            };
        }

        [Test]
        public void RigLandsInTheSameSpotOnTheOtherHeadset()
        {
            // The same physical arena, seen by two headsets with different tracking origins.
            var a = new GameObject("Arena on headset A").transform;
            var b = new GameObject("Arena on headset B").transform;
            try
            {
                a.SetPositionAndRotation(new Vector3(0.5f, 0f, 1.5f), Quaternion.Euler(0, 20f, 0));
                b.SetPositionAndRotation(new Vector3(-3f, 0.1f, 4f), Quaternion.Euler(0, 200f, 0));
                var mine = Sample(a.TransformPoint(new Vector3(0.2f, 0.85f, -0.6f)), a.rotation * Quaternion.Euler(30f, 180f, 0));

                var wire = PlayerRigState.FromWorld(mine, a);
                var theirs = wire.ToWorld(b);

                // Same place relative to the arena (= relative to the marker) on both headsets.
                AssertNear(a.InverseTransformPoint(mine.BasePos), b.InverseTransformPoint(theirs.BasePos));
                AssertNear(a.InverseTransformPoint(mine.LeftPos), b.InverseTransformPoint(theirs.LeftPos));
                AssertNear(a.InverseTransformPoint(mine.RightPos), b.InverseTransformPoint(theirs.RightPos));
                Assert.Less(Quaternion.Angle(Quaternion.Inverse(a.rotation) * mine.BaseRot, Quaternion.Inverse(b.rotation) * theirs.BaseRot), 0.01f);
                Assert.Less(Quaternion.Angle(Quaternion.Inverse(a.rotation) * mine.RightRot, Quaternion.Inverse(b.rotation) * theirs.RightRot), 0.01f);

                // And everything else survives the trip.
                Assert.IsTrue(theirs.WheelShown && theirs.KeyOn && theirs.Swap && theirs.LeftValid && theirs.RightValid);
                Assert.IsTrue(theirs.LeftHolding);
                Assert.IsFalse(theirs.RightHolding);
                Assert.AreEqual(Gear.Drive, theirs.Gear);
                Assert.AreEqual(2, theirs.RobotId);
                Assert.AreEqual(-35f, theirs.WheelAngle, 1e-4f);
                Assert.AreEqual(0.5f, theirs.LeftTrigger, 0.01f);
                Assert.AreEqual(1f, theirs.LeftGrip, 0.01f);
            }
            finally
            {
                Object.DestroyImmediate(a.gameObject);
                Object.DestroyImmediate(b.gameObject);
            }
        }

        [Test]
        public void RigStateFitsInOnePacket()
        {
            // Sent unreliably: it must fit comfortably in one datagram.
            Assert.Less(System.Runtime.InteropServices.Marshal.SizeOf<PlayerRigState>(), 256);
        }

        [Test]
        public void RemoteRigFollowsTheUpdates()
        {
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            var rig = new RemoteRig("test", mat);
            try
            {
                var s = Sample(new Vector3(1f, 0.9f, 2f), Quaternion.Euler(30f, 0, 0));
                rig.SetTarget(s);
                rig.Tick(0.02f, true);
                var wheelBase = rig.Root.Find("Wheel base");
                Assert.IsTrue(wheelBase.gameObject.activeSelf);
                Assert.Less(Vector3.Distance(s.BasePos, wheelBase.position), 1e-4f, "first update: right there");

                s.BasePos += new Vector3(0.1f, 0, 0);
                rig.SetTarget(s);
                rig.Tick(0.02f, true);
                float x = wheelBase.position.x;
                Assert.Greater(x, 1f);
                Assert.Less(x, 1.1f, "glides, doesn't jump");
                for (int i = 0; i < 60; i++) rig.Tick(0.02f, true);
                Assert.AreEqual(1.1f, wheelBase.position.x, 1e-3f);

                for (int i = 0; i < 60; i++) rig.Tick(0.02f, false);
                Assert.IsFalse(wheelBase.gameObject.activeSelf, "fades out when the player goes quiet");
            }
            finally
            {
                rig.Dispose();
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void KeyFlashesUntilTurned()
        {
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            var key = new IgnitionKey(mat);
            try
            {
                var hint = key.Root.Find("Hint");
                key.Hint = true;
                for (int i = 0; i < 20; i++) key.Tick(0.02f);
                Assert.IsTrue(hint.gameObject.activeSelf);
                key.Set(true);   // turned: nothing left to ask for
                for (int i = 0; i < 20; i++) key.Tick(0.02f);
                Assert.IsFalse(hint.gameObject.activeSelf);
            }
            finally
            {
                key.Dispose();
                Object.DestroyImmediate(mat);
            }
        }

        static void AssertNear(Vector3 expected, Vector3 actual) =>
            Assert.Less(Vector3.Distance(expected, actual), 1e-4f, $"expected {expected}, got {actual}");
    }
}
