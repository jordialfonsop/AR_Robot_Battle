using System.Globalization;
using System.IO;
using System.Text;
using ARRB.Tracking;
using Meta.XR;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace ARRB.EditorTools
{
    static class TrackingMenu
    {
        const string LineMaterialPath = "Assets/Game/Tracking/Materials/ARRB_Line.mat";

        // ------------------------------------------------------------ scene setup
        [MenuItem("AR Robot Battle/Add Tracking To Scene")]
        static void AddTracking()
        {
            var existing = Object.FindFirstObjectByType<RobotTracker>();
            if (existing != null)
            {
                // Scenes made before F4: add the odometry feeder if it's missing.
                if (existing.GetComponent<RobotOdometryFeeder>() == null)
                {
                    var f = Undo.AddComponent<RobotOdometryFeeder>(existing.gameObject);
                    SetRef(f, "tracker", existing);
                    Debug.Log("[ARRB] Added RobotOdometryFeeder to the existing tracking.");
                }
                else Debug.Log("[ARRB] Scene already has tracking.");
                Selection.activeObject = existing;
                return;
            }
            var mat = GetOrCreateLineMaterial();

            // Passthrough camera (left RGB camera, 1280x960, 30 fps is plenty for detection).
            var pca = Object.FindFirstObjectByType<PassthroughCameraAccess>();
            if (pca == null)
            {
                var camGo = new GameObject("PassthroughCameraAccess");
                Undo.RegisterCreatedObjectUndo(camGo, "Add Tracking");
                pca = camGo.AddComponent<PassthroughCameraAccess>();
                pca.CameraPosition = PassthroughCameraAccess.CameraPositionType.Left;
                pca.RequestedResolution = new Vector2Int(1280, 960);
                var so = new SerializedObject(pca);
                var fps = so.FindProperty("_maxFramerate");
                if (fps != null) fps.intValue = 30;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            var arenaGo = new GameObject("Arena");
            Undo.RegisterCreatedObjectUndo(arenaGo, "Add Tracking");
            var arena = arenaGo.AddComponent<ArenaFrame>();
            SetRef(arena, "lineMaterial", mat);

            var trackingGo = new GameObject("Tracking");
            Undo.RegisterCreatedObjectUndo(trackingGo, "Add Tracking");
            var tagTracker = trackingGo.AddComponent<PassthroughTagTracker>();
            SetRef(tagTracker, "cameraAccess", pca);
            var robotTracker = trackingGo.AddComponent<RobotTracker>();
            SetRef(robotTracker, "tagTracker", tagTracker);
            SetRef(robotTracker, "arena", arena);
            SetRef(robotTracker, "lineMaterial", mat);
            var feeder = trackingGo.AddComponent<RobotOdometryFeeder>();
            SetRef(feeder, "tracker", robotTracker);
            var robotDriver = Object.FindFirstObjectByType<ARRB.Robots.RobotDriver>();
            if (robotDriver != null) SetRef(feeder, "driver", robotDriver);

            // Debug panel: on the right controller if a Meta rig is present, else in front of the camera.
            var hudGo = new GameObject("TrackingDebugHud");
            Undo.RegisterCreatedObjectUndo(hudGo, "Add Tracking");
            Transform parent = null;
            Vector3 pos = new Vector3(0.25f, -0.1f, 0.7f);
            Quaternion rot = Quaternion.identity;
            foreach (var n in new[] { "RightControllerAnchor", "RightHandAnchor" })
            {
                var go = GameObject.Find(n);
                if (go == null) continue;
                parent = go.transform;
                pos = new Vector3(0f, 0.08f, 0.05f);
                rot = Quaternion.Euler(45f, 0f, 0f);
                break;
            }
            if (parent == null && Camera.main != null) parent = Camera.main.transform;
            if (parent != null) hudGo.transform.SetParent(parent, false);
            hudGo.transform.localPosition = pos;
            hudGo.transform.localRotation = rot;
            var text = hudGo.AddComponent<TextMeshPro>();
            text.fontSize = 0.18f;
            text.rectTransform.sizeDelta = new Vector2(0.36f, 0.2f);
            text.alignment = TextAlignmentOptions.TopLeft;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.richText = true;
            var hud = hudGo.AddComponent<TrackingDebugHud>();
            SetRef(hud, "text", text);
            SetRef(hud, "tagTracker", tagTracker);
            SetRef(hud, "robotTracker", robotTracker);
            SetRef(hud, "lineMaterial", mat);

            Selection.activeObject = trackingGo;
            Debug.Log("[ARRB] Tracking added. Print the tags (AR Robot Battle > Tracking > Export Printable Tags) " +
                      "and set the OVRManager tracking origin to Floor Level.");
        }

        static void SetRef(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        public static Material GetOrCreateLineMaterial()
        {
            // Unlit, alpha-blended, vertex colours (LineRenderer colours), hidden behind real objects (Depth API).
            var shader = Shader.Find("ARRB/UnlitOccluded");
            if (shader == null) throw new System.Exception("Shader ARRB/UnlitOccluded not found");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(LineMaterialPath);
            if (mat != null)
            {
                if (mat.shader != shader) { mat.shader = shader; EditorUtility.SetDirty(mat); AssetDatabase.SaveAssets(); }
                return mat;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(LineMaterialPath));
            mat = new Material(shader) { name = "ARRB_Line" };
            AssetDatabase.CreateAsset(mat, LineMaterialPath);
            AssetDatabase.SaveAssets();
            return mat;
        }

        // ------------------------------------------------------------ printable tags
        public struct TagSpec
        {
            public int Id;
            public string Label;
            public float BorderMm;
            public TagSpec(int id, string label, float borderMm) { Id = id; Label = label; BorderMm = borderMm; }
        }

        public static readonly TagSpec[] DefaultTags =
        {
            new TagSpec(0, "Arena marker - tape flat on the play surface (floor, table...), arrow = arena forward (+Z)", 100f),
            new TagSpec(1, "e-puck 1 (Red) - glue on a card flat on top of the robot, arrow = robot front", 40f),
            new TagSpec(2, "e-puck 2 (Blue) - glue on a card flat on top of the robot, arrow = robot front", 40f),
        };

        [MenuItem("AR Robot Battle/Tracking/Export Printable Tags (SVG)")]
        static void ExportTagsMenu()
        {
            string dir = EditorUtility.SaveFolderPanel("Export printable AprilTags", Path.GetFullPath("docs/tags"), "");
            if (string.IsNullOrEmpty(dir)) return;
            ExportTags(dir);
            EditorUtility.RevealInFinder(dir);
        }

        /// <summary>Batch mode: -executeMethod ARRB.EditorTools.TrackingMenu.ExportTagsBatch (writes docs/tags).</summary>
        public static void ExportTagsBatch() => ExportTags(Path.GetFullPath("docs/tags"));

        public static void ExportTags(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (var spec in DefaultTags)
            {
                string path = Path.Combine(dir, $"tag{spec.Id}_{spec.BorderMm:0}mm.svg");
                File.WriteAllText(path, TagSvg(spec));
                Debug.Log("[ARRB] Wrote " + path);
            }
        }

        /// <summary>A4 page, real millimetre units: print at 100 % ("actual size"), then check the 100 mm ruler.</summary>
        public static string TagSvg(TagSpec spec)
        {
            var bits = AprilTagDetector.RenderTag(spec.Id, out int cells, out int borderCells);
            float cell = spec.BorderMm / borderCells;
            float total = cells * cell;
            const float pageW = 210f, pageH = 297f;
            float x0 = (pageW - total) * 0.5f, y0 = 60f;
            var ci = CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("0.###", ci);

            var sb = new StringBuilder();
            sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{F(pageW)}mm\" height=\"{F(pageH)}mm\" viewBox=\"0 0 {F(pageW)} {F(pageH)}\">");
            sb.AppendLine($"<rect width=\"{F(pageW)}\" height=\"{F(pageH)}\" fill=\"white\"/>");
            sb.AppendLine($"<text x=\"{F(pageW / 2)}\" y=\"18\" font-family=\"Arial\" font-size=\"7\" text-anchor=\"middle\">AR Robot Battle - AprilTag tagStandard41h12 #{spec.Id}</text>");
            sb.AppendLine($"<text x=\"{F(pageW / 2)}\" y=\"27\" font-family=\"Arial\" font-size=\"4\" text-anchor=\"middle\">{Escape(spec.Label)}</text>");
            sb.AppendLine($"<text x=\"{F(pageW / 2)}\" y=\"34\" font-family=\"Arial\" font-size=\"3.5\" text-anchor=\"middle\">Print at 100% (actual size). The black square must measure {F(spec.BorderMm)} mm. Leave the white margin.</text>");

            // "front" arrow above the tag's top edge
            float ax = pageW / 2, ay = y0 - 6f;
            sb.AppendLine($"<path d=\"M {F(ax - 6)} {F(ay + 4)} L {F(ax)} {F(ay - 4)} L {F(ax + 6)} {F(ay + 4)} Z\" fill=\"black\"/>");
            sb.AppendLine($"<text x=\"{F(ax + 9)}\" y=\"{F(ay + 2)}\" font-family=\"Arial\" font-size=\"4\">FRONT</text>");

            // tag cells
            sb.AppendLine($"<g shape-rendering=\"crispEdges\">");
            for (int r = 0; r < cells; r++)
            for (int c = 0; c < cells; c++)
                if (bits[r, c] < 128)
                    sb.AppendLine($"<rect x=\"{F(x0 + c * cell)}\" y=\"{F(y0 + r * cell)}\" width=\"{F(cell + 0.02f)}\" height=\"{F(cell + 0.02f)}\" fill=\"black\"/>");
            sb.AppendLine("</g>");
            // light cut line with a one-cell white margin
            sb.AppendLine($"<rect x=\"{F(x0 - cell)}\" y=\"{F(y0 - cell)}\" width=\"{F(total + 2 * cell)}\" height=\"{F(total + 2 * cell)}\" fill=\"none\" stroke=\"#bbbbbb\" stroke-width=\"0.2\" stroke-dasharray=\"2 2\"/>");

            // 100 mm ruler to verify print scale
            float ry = y0 + total + 25f, rx = (pageW - 100f) * 0.5f;
            sb.AppendLine($"<line x1=\"{F(rx)}\" y1=\"{F(ry)}\" x2=\"{F(rx + 100)}\" y2=\"{F(ry)}\" stroke=\"black\" stroke-width=\"0.4\"/>");
            for (int i = 0; i <= 10; i++)
                sb.AppendLine($"<line x1=\"{F(rx + i * 10)}\" y1=\"{F(ry - (i % 5 == 0 ? 4 : 2))}\" x2=\"{F(rx + i * 10)}\" y2=\"{F(ry)}\" stroke=\"black\" stroke-width=\"0.3\"/>");
            sb.AppendLine($"<text x=\"{F(pageW / 2)}\" y=\"{F(ry + 6)}\" font-family=\"Arial\" font-size=\"3.5\" text-anchor=\"middle\">this line must measure 100 mm</text>");
            sb.AppendLine("</svg>");
            return sb.ToString();
        }

        static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
