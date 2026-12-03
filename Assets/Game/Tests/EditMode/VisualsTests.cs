using ARRB.Visuals;
using NUnit.Framework;
using UnityEngine;

namespace ARRB.Tests
{
    public class VisualsTests
    {
        static void AssertValid(Mesh m)
        {
            var v = m.vertices;
            var n = m.normals;
            var c = m.colors32;
            var t = m.triangles;
            Assert.Greater(t.Length, 0);
            Assert.AreEqual(v.Length, n.Length);
            Assert.AreEqual(v.Length, c.Length);
            foreach (int i in t) Assert.Less(i, v.Length);
            foreach (var p in v) Assert.IsFalse(float.IsNaN(p.x + p.y + p.z));
            // Winding matches the stored face normal (so faces aren't culled from the outside).
            for (int i = 0; i < t.Length; i += 3)
            {
                var face = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                Assert.Greater(Vector3.Dot(face, n[t[i]]), 0f, $"triangle {i / 3} winding");
            }
        }

        [Test]
        public void BoxFacesPointOutward()
        {
            var b = new LowPolyMesh();
            b.Box(new Vector3(1, 2, 3), new Vector3(0.2f, 0.4f, 0.6f), Color.red);
            var m = b.ToMesh("box");
            AssertValid(m);
            Assert.AreEqual(36, m.vertexCount, "6 faces x 2 triangles x 3 vertices (flat shading)");
            var v = m.vertices; var n = m.normals;
            for (int i = 0; i < v.Length; i++)
                Assert.Greater(Vector3.Dot(n[i], v[i] - new Vector3(1, 2, 3)), 0f, "normal points away from the centre");
        }

        [Test]
        public void PrismDomeAndConeAreValid()
        {
            var b = new LowPolyMesh();
            b.Prism(Vector3.zero, Quaternion.Euler(0, 0, 90), 0.02f, 0.01f, 8, Color.black, Color.yellow);
            b.Dome(Vector3.up, 0.02f, 8, 3, Color.cyan, 0.85f);
            b.Cone(Vector3.right, 0.02f, 0.03f, 8, Color.red, 0.01f);
            b.Ball(Vector3.left, 0.01f, 6, Color.white);
            AssertValid(b.ToMesh("parts"));
        }

        [Test]
        public void VehicleHasBodyAndFourSpinningWheels()
        {
            var mat = new Material(Shader.Find("Hidden/InternalErrorShader"));
            var rig = VehicleFactory.Build("Kart", new Color(1f, 0.2f, 0.2f), 0.0426f, mat);
            try
            {
                Assert.AreEqual(4, rig.Wheels.Length);
                Assert.AreEqual(5, rig.Renderers.Length, "body + 4 wheels");
                Assert.AreEqual(0.018f * 0.0426f / VehicleFactory.DesignRadius, rig.WheelRadius, 1e-5f);
                AssertValid(VehicleFactory.BodyMesh(Color.blue));
                AssertValid(VehicleFactory.WheelMesh());
                // Bigger than an e-puck (74 mm) so it covers the real robot.
                var bounds = rig.Body.GetComponent<MeshFilter>().sharedMesh.bounds;
                Assert.Greater(bounds.size.z * rig.Body.localScale.z, 0.074f);
            }
            finally
            {
                Object.DestroyImmediate(rig.Root);
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void ArenaDecorFollowsArenaSize()
        {
            var small = ArenaDecor.BuildMesh(new Vector2(1f, 1f), 0.025f, 0.012f, 0.08f);
            var big = ArenaDecor.BuildMesh(new Vector2(2f, 1.5f), 0.025f, 0.012f, 0.08f);
            AssertValid(small);
            Assert.AreEqual(1f + 2 * 0.025f + 0.06f, small.bounds.size.x, 0.02f, "curbs + cones just outside the play area");
            Assert.Greater(big.vertexCount, small.vertexCount);
        }

        [Test]
        public void TorusIsValidAndRound()
        {
            var b = new LowPolyMesh();
            b.Torus(Vector3.zero, Quaternion.identity, 0.17f, 0.02f, 24, 6, i => i == 0 ? Color.yellow : Color.blue);
            var m = b.ToMesh("torus");
            AssertValid(m);
            Assert.AreEqual(0.38f, m.bounds.size.x, 0.005f);
            Assert.AreEqual(2f * 0.02f * Mathf.Sin(60f * Mathf.Deg2Rad), m.bounds.size.z, 0.001f);   // hexagonal tube
        }

        [Test]
        public void SteeringWheelMeshHasRimHubAndColumn()
        {
            var m = ARRB.Robots.SteeringWheel.BuildMesh(new Color32(255, 60, 90, 255));
            AssertValid(m);
            Assert.AreEqual(2 * (ARRB.Robots.SteeringWheel.DesignRadius + 0.021f), m.bounds.size.x, 0.005f);
            Assert.Greater(m.bounds.max.z, 0.1f, "steering column goes away from the driver");
            // The hub's team colour is in there.
            bool hasHub = false;
            foreach (var c in m.colors32) if (c.r == 255 && c.g == 60 && c.b == 90) { hasHub = true; break; }
            Assert.IsTrue(hasHub);
        }

        [Test]
        public void HugeArenaDecorStaysCheap()
        {
            var huge = ArenaDecor.BuildMesh(new Vector2(100f, 60f), 0.025f, 0.012f, 0.08f);
            AssertValid(huge);
            Assert.Less(huge.vertexCount, 30000, "curb segments are capped per edge");
            Assert.AreEqual(100f, huge.bounds.size.x, 0.2f);
        }
    }
}
