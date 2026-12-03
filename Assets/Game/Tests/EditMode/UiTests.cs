using ARRB.UI;
using ARRB.Visuals;
using NUnit.Framework;
using TMPro;
using UnityEngine;

namespace ARRB.Tests
{
    public class UiTests
    {
        static void AssertOutward(Mesh m)
        {
            var v = m.vertices;
            var n = m.normals;
            var t = m.triangles;
            Assert.Greater(t.Length, 0);
            for (int i = 0; i < t.Length; i += 3)
            {
                var face = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                Assert.Greater(Vector3.Dot(face, n[t[i]]), 0f, $"triangle {i / 3} winding");
            }
        }

        [Test]
        public void SlabFacesTheViewerAndHasTheRightSize()
        {
            var m = UiKit.SlabMesh("slab", new Vector2(0.6f, 0.4f), 0.02f, 0.04f, 3, UiPalette.Panel, UiPalette.Edge, UiPalette.Ink);
            AssertOutward(m);
            Assert.AreEqual(0.6f, m.bounds.size.x, 1e-4f);
            Assert.AreEqual(0.4f, m.bounds.size.y, 1e-4f);
            // The front face (largest area, facing the viewer along -Z) carries the face colour.
            bool frontFacing = false;
            var normals = m.normals;
            foreach (var n in normals) if (n.z < -0.99f) { frontFacing = true; break; }
            Assert.IsTrue(frontFacing);
        }

        [Test]
        public void StarAndArrowAreValid()
        {
            var b = new LowPolyMesh();
            UiKit.Star(b, Vector3.zero, 0.3f, 0.25f, 16, 0.02f, UiPalette.Edge, UiPalette.Ink);
            UiKit.Arrow(b, Vector3.right, 0.03f, 0.01f, UiPalette.Yellow, UiPalette.Ink);
            AssertOutward(b.ToMesh("parts"));
        }

        [Test]
        public void PaletteIsLinearisedForVertexColours()
        {
            var c = UiKit.Lin(UiPalette.Panel);
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) Assert.Less(c.b, UiPalette.Panel.b);
            else Assert.AreEqual(UiPalette.Panel, c);
        }

        [Test]
        public void MenuViewLaysOutOneButtonPerRow()
        {
            var go = new GameObject("MenuView");
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            try
            {
                var view = go.AddComponent<MenuView>();
                view.SetMaterial(mat);
                view.Show(true);
                var rows = new[]
                {
                    new MenuRow { Label = "Play solo", Description = "One headset", Accent = UiPalette.Yellow },
                    new MenuRow { Label = "Sound", Value = "music + sfx" },
                    new MenuRow { Label = "Leave game", Danger = true },
                };
                view.Render("Menu", "Not in a game", rows, 1);
                view.Snap();
                var labels = go.GetComponentsInChildren<TextMeshPro>();
                Assert.IsTrue(System.Array.Exists(labels, t => t.text == "Play solo"));
                Assert.IsTrue(System.Array.Exists(labels, t => t.text == "music + sfx"));
                Assert.AreEqual(3, CountActive(go.transform, "Row"));
                view.Render("Menu", "", new[] { rows[0] }, 0);
                Assert.AreEqual(1, CountActive(go.transform, "Row"), "extra rows are hidden");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void TitleScreenBuildsLogoKartAndPrompt()
        {
            var go = new GameObject("Title");
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            try
            {
                var title = go.AddComponent<TitleScreen>();
                title.SetMaterial(mat);
                title.Show(true);
                title.Snap();
                var labels = go.GetComponentsInChildren<TextMeshPro>();
                Assert.IsTrue(System.Array.Exists(labels, t => t.text == "ROBOT"));
                Assert.IsTrue(System.Array.Exists(labels, t => t.text == "BATTLE"));
                Assert.IsNotNull(go.transform.Find("Body/Turntable"), "kart turntable");
                Assert.IsTrue(title.Visible);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void ControllerModelsMirrorAndHide()
        {
            var mat = new Material(Shader.Find("ARRB/ToonVertexColor"));
            var left = new ARRB.Robots.ControllerModel(true, mat, 1f);
            var right = new ARRB.Robots.ControllerModel(false, mat, 1f);
            try
            {
                Assert.IsFalse(right.Root.gameObject.activeSelf, "hidden until wanted");
                foreach (var f in right.Root.GetComponentsInChildren<MeshFilter>(true)) AssertOutward(f.sharedMesh);
                var r = right.Root.Find("Model/Head/Thumbstick").position;
                var l = left.Root.Find("Model/Head/Thumbstick").position;
                Assert.Greater(r.x, 0f, "right stick on the outer (+X) side, as on Meta's model");
                Assert.AreEqual(-r.x, l.x, 1e-5f, "left mirrors right");
                Assert.IsNotNull(left.Root.Find("Model/Head/ButtonX"));
                Assert.IsNotNull(right.Root.Find("Model/Head/ButtonA"));

                right.Tick(true, true, 1f);
                Assert.IsTrue(right.Root.gameObject.activeSelf);
                Assert.AreEqual(1f, right.Shown, 1e-4f);
                right.Tick(false, false, 1f);
                Assert.IsFalse(right.Root.gameObject.activeSelf);
            }
            finally
            {
                left.Dispose();
                right.Dispose();
                Object.DestroyImmediate(mat);
            }
        }

        static int CountActive(Transform root, string prefix)
        {
            int n = 0;
            foreach (Transform t in root.GetComponentsInChildren<Transform>())
                if (t.name.StartsWith(prefix) && t.gameObject.activeSelf && t.parent != null && t.parent.name == "Body") n++;
            return n;
        }
    }
}
