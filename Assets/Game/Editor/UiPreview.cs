using System;
using System.Collections.Generic;
using System.IO;
using ARRB.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ARRB.EditorTools
{
    /// <summary>
    /// Renders the title screen and menu pages to PNGs (without a headset), roughly as seen from the headset:
    /// a 75° camera at eye height over a neutral "room" colour standing in for passthrough.
    /// Output: Builds/UiPreview (or the ARRB_PREVIEW_DIR environment variable).
    /// </summary>
    static class UiPreview
    {
        [MenuItem("AR Robot Battle/UI/Render Previews")]
        public static void Render()
        {
            string dir = Environment.GetEnvironmentVariable("ARRB_PREVIEW_DIR");
            if (string.IsNullOrEmpty(dir)) dir = "Builds/UiPreview";
            Directory.CreateDirectory(dir);
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var toon = AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Materials/ARRB_Toon.mat");

            var light = new GameObject("Light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.1f;
            light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            var cam = new GameObject("Camera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color32(0x74, 0x6E, 0x68, 255);   // a neutral living-room grey-beige
            cam.fieldOfView = 75f;
            cam.nearClipPlane = 0.02f;

            // Title.
            var titleRoot = new GameObject("TitleRoot").transform;
            titleRoot.position = new Vector3(0, -0.1f, 0.9f);
            var titleGo = new GameObject("TitleScreen");
            titleGo.transform.SetParent(titleRoot, false);
            titleGo.transform.localPosition = new Vector3(0f, 0.06f, 0.3f);
            titleGo.transform.localScale = Vector3.one * 0.6f;
            var title = titleGo.AddComponent<TitleScreen>();
            title.SetMaterial(toon);
            title.Show(true);
            title.Snap();
            Capture(cam, Path.Combine(dir, "title.png"));
            UnityEngine.Object.DestroyImmediate(titleRoot.gameObject);

            // Menu pages.
            var pages = new List<(string file, string title, string status, MenuRow[] rows, int sel)>
            {
                ("menu_main.png", "Menu", "Not in a game  ·  <color=#FF8A3D>Arena not set yet</color>", new[]
                {
                    R("Play solo", "One headset, virtual karts on your arena.", UiPalette.Yellow),
                    R("Host a game", "Start a game that other headsets on this Wi-Fi can join.", UiPalette.Pink),
                    R("Join a game", "Find games on this Wi-Fi.", UiPalette.Cyan),
                    R("Arena", "Where the arena goes, and how big it is.", UiPalette.Mint),
                    R("Settings", "Sound and real-world occlusion.", UiPalette.Lavender),
                }, 0),
                ("menu_settings.png", "Settings", "Hosting · 2 players · real robots  ·  Arena 1.2 × 0.8 m", new[]
                {
                    R("Sound", "Music and effects, effects only, or muted.", UiPalette.Yellow, "music + sfx"),
                    R("Occlusion", "Real-world occlusion: real objects and your hands hide the karts behind them.", UiPalette.Cyan, "on"),
                    R("Back", "", UiPalette.Lavender),
                }, 1),
                ("menu_paused.png", "Paused", "3 players · virtual robots  ·  Arena 2.0 × 1.5 m", new[]
                {
                    R("Resume", "Back to the race.", UiPalette.Mint),
                    R("Settings", "Sound and real-world occlusion.", UiPalette.Lavender),
                    R("Developer", "Developer tools (hold the right stick click to hide).", UiPalette.Orange),
                    new MenuRow { Label = "Leave game", Description = "Leave this game and go back to the menu.", Accent = UiPalette.Pink, Danger = true },
                }, 3),
            };
            foreach (var p in pages)
            {
                var root = new GameObject("MenuRoot").transform;
                root.position = new Vector3(0, -0.1f, 0.9f);
                var viewGo = new GameObject("MenuView");
                viewGo.transform.SetParent(root, false);
                viewGo.transform.localScale = Vector3.one * 0.9f;
                var view = viewGo.AddComponent<MenuView>();
                view.SetMaterial(toon);
                view.Show(true);
                view.Render(p.title, p.status, p.rows, p.sel);
                view.Snap();
                Capture(cam, Path.Combine(dir, p.file));
                UnityEngine.Object.DestroyImmediate(root.gameObject);
            }
            // Drive badge, as seen when looking down a little towards the wheel.
            var hudGo = new GameObject("DriveHud");
            hudGo.transform.position = new Vector3(0, -0.05f, 0.5f);
            hudGo.transform.rotation = Quaternion.Euler(12f, 0, 0);
            var hud = hudGo.AddComponent<DriveHud>();
            hud.SetMaterial(toon);
            hud.ShowPreview($"<b>Blaze</b> ready · press <color={UiPalette.YellowHex}><b>A</b></color> to start the motors",
                new Color32(0xFF, 0x4F, 0x8B, 255));
            Capture(cam, Path.Combine(dir, "drive_hud.png"));
            UnityEngine.Object.DestroyImmediate(hudGo);

            RenderControllers(cam, toon, dir);

            // Race countdown: "3" and "GO!".
            foreach (var (beat, file) in new[] { (3, "countdown_3.png"), (0, "countdown_go.png") })
            {
                var cdGo = new GameObject("Countdown");
                cdGo.transform.SetPositionAndRotation(new Vector3(0, -0.02f, 0.85f), Quaternion.identity);
                var cd = cdGo.AddComponent<CountdownView>();
                cd.Init(toon);
                cd.ShowPreview(beat);
                Capture(cam, Path.Combine(dir, file));
                UnityEngine.Object.DestroyImmediate(cdGo);
            }

            Debug.Log($"[ARRB] UI previews written to {Path.GetFullPath(dir)}");
        }

        /// <summary>The steering wheel held by both cartoon controllers, and a fit check against Meta's Touch Plus model.</summary>
        static void RenderControllers(Camera cam, Material toon, string dir)
        {
            var mat = new Material(toon);
            mat.SetFloat("_OcclusionStrength", 0f);

            // Wheel at its driving position, a controller on each grip, triggers half pulled, grips squeezed.
            var wheelRoot = new GameObject("WheelRoot").transform;
            wheelRoot.SetPositionAndRotation(new Vector3(0, -0.2f, 0.42f), Quaternion.Euler(30f, 0, 0));
            var wheel = UiKit.MeshObject(wheelRoot, "Wheel", ARRB.Robots.SteeringWheel.BuildMesh(UiPalette.Pink), mat);
            var models = new List<ARRB.Robots.ControllerModel>();
            foreach (bool left in new[] { true, false })
            {
                var c = new ARRB.Robots.ControllerModel(left, mat);
                c.Root.SetParent(wheelRoot, false);
                // Fist around the rim at 9 / 3 o'clock: the handle runs along the rim, the head on top.
                c.Root.localPosition = new Vector3(left ? -0.172f : 0.172f, 0.045f, -0.03f);
                c.Root.localRotation = Quaternion.Euler(-43f, 0f, left ? 8f : -8f);
                c.Snap();
                c.Animate(0.6f, 1f, Vector2.zero, false, false, false);
                models.Add(c);
            }
            // The gear lever beside it, in D, as SteeringWheel places it (offset in the level frame).
            var shifter = new ARRB.Robots.GearShifter(mat);
            shifter.Root.SetParent(wheelRoot, false);
            shifter.Root.localPosition = Quaternion.Euler(-30f, 0, 0) * new Vector3(0.30f, -0.12f, 0.03f);
            shifter.Root.localRotation = Quaternion.Euler(-30f, 0, 0);
            shifter.Set(ARRB.Robots.Gear.Drive, feedback: false);
            for (int i = 0; i < 20; i++) shifter.Tick(0.05f);
            // The ignition on the other side, turned on.
            var ignition = new ARRB.Robots.IgnitionKey(mat);
            ignition.Root.SetParent(wheelRoot, false);
            ignition.Root.localPosition = Quaternion.Euler(-30f, 0, 0) * new Vector3(-0.29f, -0.05f, 0.06f);
            ignition.Root.localRotation = Quaternion.Euler(-30f, 0, 0) * Quaternion.Euler(25f, -25f, 0);
            ignition.Set(true);
            for (int i = 0; i < 20; i++) ignition.Tick(0.05f);
            float fov0 = cam.fieldOfView;
            cam.fieldOfView = fov0 * 1.35f;   // wide enough for the key and the lever
            Capture(cam, Path.Combine(dir, "wheel_controllers.png"));
            cam.fieldOfView = fov0;
            shifter.Dispose();
            ignition.Dispose();

            foreach (var c in models) c.Dispose();
            UnityEngine.Object.DestroyImmediate(wheelRoot.gameObject);
            models.Clear();

            // Close-up of the ignition, off and on.
            foreach (var (on, file) in new[] { (false, "ignition_off.png"), (true, "ignition_on.png"), (false, "ignition_hint.png") })
            {
                var k = new ARRB.Robots.IgnitionKey(mat);
                k.Root.SetPositionAndRotation(new Vector3(0, -0.01f, 0.26f), Quaternion.Euler(20f, 0, 0));
                k.Set(on);
                k.Hint = file == "ignition_hint.png";
                for (int i = 0; i < 20; i++) k.Tick(0.05f);
                Capture(cam, Path.Combine(dir, file));
                k.Dispose();
            }

            // Close-up of the lever from the driver's seat, one shot per gear.
            foreach (var (gear, file) in new[] { (ARRB.Robots.Gear.Reverse, "shifter_r.png"), (ARRB.Robots.Gear.Drive, "shifter_d.png") })
            {
                var s = new ARRB.Robots.GearShifter(mat);
                s.Root.SetPositionAndRotation(new Vector3(0, -0.11f, 0.26f), Quaternion.Euler(0, -20f, 0));
                s.Set(gear, feedback: false);
                for (int i = 0; i < 20; i++) s.Tick(0.05f);
                Capture(cam, Path.Combine(dir, file));
                s.Dispose();
            }

            // Fit: Meta's model | ours | both at the same pose (Meta's parts poking out = ours doesn't cover them).
            var meta = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Packages/com.meta.xr.sdk.core/Meshes/MetaQuestTouchPlus/MetaQuestTouchPlus_Right.fbx");
            float fov = cam.fieldOfView;
            cam.fieldOfView = 36f;
            var fit = new GameObject("Fit").transform;
            var views = new[] { Quaternion.Euler(0, -90f, 0), Quaternion.Euler(35f, 200f, 0) };
            for (int row = 0; row < views.Length; row++)
                for (int col = 0; col < 3; col++)
                {
                    var pos = new Vector3((col - 1) * 0.105f, row == 0 ? 0.06f : -0.07f, 0.45f);
                    if (col != 1 && meta != null)
                    {
                        var m = (GameObject)UnityEngine.Object.Instantiate(meta, fit);
                        m.transform.SetPositionAndRotation(pos, views[row]);
                    }
                    if (col != 0)
                    {
                        var c = new ARRB.Robots.ControllerModel(false, mat);
                        c.Root.SetParent(fit, false);
                        c.Root.SetPositionAndRotation(pos, views[row]);
                        c.Snap();
                        models.Add(c);
                    }
                }
            Capture(cam, Path.Combine(dir, "controller_fit.png"));
            cam.fieldOfView = fov;
            foreach (var c in models) c.Dispose();
            UnityEngine.Object.DestroyImmediate(fit.gameObject);
            UnityEngine.Object.DestroyImmediate(mat);
        }

        static MenuRow R(string label, string desc, Color32 accent, string value = null) =>
            new MenuRow { Label = label, Description = desc, Accent = accent, Value = value };

        static void Capture(Camera cam, string path)
        {
            const int w = 1440, h = 1080;
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();   // warm-up (async shader compilation)
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            cam.targetTexture = null;
            File.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
            rt.Release();
            UnityEngine.Object.DestroyImmediate(rt);
        }
    }
}
