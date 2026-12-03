using System.IO;
using ARRB.Networking;
using ARRB.Robots;
using ARRB.Tracking;
using ARRB.UI;
using ARRB.Visuals;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ARRB.EditorTools
{
    static class MainMenuSetup
    {
        const string MaterialsDir = "Assets/Game/Materials";
        const string ToonMat = MaterialsDir + "/ARRB_Toon.mat";

        /// <summary>
        /// Adds the main menu (host / join / robots real-virtual / arena setup), the arena setup tool, virtual robot
        /// bodies and a light to the open scene, and switches the session to menu-driven. Run after
        /// "Add Robot Driver", "Add Tracking" and "Add Multiplayer".
        /// </summary>
        [MenuItem("AR Robot Battle/Add Main Menu To Scene")]
        public static void AddMainMenu()
        {
            var lineMat = TrackingMenu.GetOrCreateLineMaterial();
            var toonMat = GetOrCreateMaterial(ToonMat, "ARRB/ToonVertexColor", Color.white);

            var arena = Object.FindFirstObjectByType<ArenaFrame>();
            var session = Object.FindFirstObjectByType<ArenaSession>();
            var tracker = Object.FindFirstObjectByType<RobotTracker>();
            var driver = Object.FindFirstObjectByType<RobotDriver>();
            if (arena == null || session == null || tracker == null)
            {
                Debug.LogError("[ARRB] Run 'Add Tracking To Scene' and 'Add Multiplayer To Scene' first.");
                return;
            }

            // Menu-driven session (host/join from the menu instead of auto-hosting).
            var sso = new SerializedObject(session);
            sso.FindProperty("role").intValue = (int)SessionRole.Menu;
            sso.ApplyModifiedPropertiesWithoutUndo();

            // Virtual robots: simulation on the session object, bodies next to the tracker.
            var sessionState = Object.FindFirstObjectByType<NetSessionState>();
            if (sessionState != null && sessionState.GetComponent<VirtualRobotSimulator>() == null)
            {
                var sim = Undo.AddComponent<VirtualRobotSimulator>(sessionState.gameObject);
                Set(sim, "tracker", tracker);
                Set(sim, "arena", arena);
            }
            // Cartoony karts over every robot (virtual or tracked) and race-track dressing for the arena.
            if (tracker.GetComponent<RobotVehicles>() == null)
            {
                var vehicles = Undo.AddComponent<RobotVehicles>(tracker.gameObject);
                Set(vehicles, "tracker", tracker);
                Set(vehicles, "toonMaterial", toonMat);
            }
            // Real-world occlusion (Quest 3 Depth API): hands and objects in front of the visuals hide them.
            if (Object.FindFirstObjectByType<RealWorldOcclusion>() == null)
            {
                var rig = Object.FindFirstObjectByType<OVRManager>();
                var host = rig != null ? rig.gameObject : new GameObject("RealWorldOcclusion");
                var depth = host.GetComponent<Meta.XR.EnvironmentDepth.EnvironmentDepthManager>();
                if (depth == null) depth = Undo.AddComponent<Meta.XR.EnvironmentDepth.EnvironmentDepthManager>(host);
                var occ = Undo.AddComponent<RealWorldOcclusion>(host);
                Set(occ, "depthManager", depth);
            }
            // Grab-to-steer wheel in front of the driver.
            if (driver != null && Object.FindFirstObjectByType<SteeringWheel>() == null)
            {
                var wheel = Undo.AddComponent<SteeringWheel>(driver.gameObject);
                Set(wheel, "driver", driver);
                Set(wheel, "tracker", tracker);
                Set(wheel, "toonMaterial", toonMat);
            }
            // Sharpest eye buffers the headset can hold at full frame rate.
            if (Object.FindFirstObjectByType<RenderQuality>() == null)
            {
                var rig = Object.FindFirstObjectByType<OVRManager>();
                Undo.AddComponent<RenderQuality>(rig != null ? rig.gameObject : new GameObject("RenderQuality"));
            }
            // Sound effects and music.
            if (Object.FindFirstObjectByType<ARRB.Audio.GameAudio>() == null)
            {
                var audioGo = new GameObject("GameAudio");
                Undo.RegisterCreatedObjectUndo(audioGo, "Add Main Menu");
                var audio = audioGo.AddComponent<ARRB.Audio.GameAudio>();
                Set(audio, "arena", arena);
                Set(audio, "session", session);
                if (driver != null) Set(audio, "driver", driver);
            }
            if (arena.GetComponent<ArenaDecor>() == null)
            {
                var decor = Undo.AddComponent<ArenaDecor>(arena.gameObject);
                Set(decor, "arena", arena);
                Set(decor, "toonMaterial", toonMat);
            }

            // Arena setup tool with its floating label.
            var setupGo = new GameObject("ArenaSetupTool");
            Undo.RegisterCreatedObjectUndo(setupGo, "Add Main Menu");
            var label = UiKit.Label(setupGo.transform, "ArenaSetupLabel", 0.3f, UiPalette.Cream, TextAlignmentOptions.Center,
                new Vector2(0.9f, 0.2f), 0.2f);
            var tool = setupGo.AddComponent<ArenaSetupTool>();
            Set(tool, "arena", arena);
            Set(tool, "lineMaterial", lineMat);
            Set(tool, "label", label);

            // Front end: title screen + menu panels (procedural low-poly UI, built at runtime from the toon material).
            var menuGo = new GameObject("MainMenu");
            Undo.RegisterCreatedObjectUndo(menuGo, "Add Main Menu");
            var viewGo = new GameObject("MenuView");
            viewGo.transform.SetParent(menuGo.transform, false);
            viewGo.transform.localScale = Vector3.one * 0.9f;
            var view = viewGo.AddComponent<MenuView>();
            Set(view, "toonMaterial", toonMat);
            var titleGo = new GameObject("TitleScreen");
            titleGo.transform.SetParent(menuGo.transform, false);
            titleGo.transform.localPosition = new Vector3(0f, 0.06f, 0.3f);
            titleGo.transform.localScale = Vector3.one * 0.6f;
            var titleScreen = titleGo.AddComponent<TitleScreen>();
            Set(titleScreen, "toonMaterial", toonMat);
            var menu = menuGo.AddComponent<MainMenu>();
            Set(menu, "view", view);
            Set(menu, "title", titleScreen);
            Set(menu, "session", session);
            Set(menu, "arenaSetup", tool);
            Set(menu, "arena", arena);
            if (driver != null) Set(menu, "driver", driver);
            // Developer mode (hold the right thumbstick click): shows the diagnostic panels on the controllers.
            menuGo.AddComponent<DebugPanels>();

            // Player-facing driving badge (what to do next: press A to start the motors, waiting for host...).
            var hudGo = new GameObject("DriveHud");
            Undo.RegisterCreatedObjectUndo(hudGo, "Add Main Menu");
            var hud = hudGo.AddComponent<DriveHud>();
            if (driver != null) Set(hud, "driver", driver);
            Set(hud, "tracker", tracker);
            Set(hud, "toonMaterial", toonMat);

            // The virtual robots are lit; passthrough scenes have no light by default.
            if (Object.FindFirstObjectByType<Light>() == null)
            {
                var lightGo = new GameObject("Directional Light");
                Undo.RegisterCreatedObjectUndo(lightGo, "Add Main Menu");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.1f;
                light.shadows = LightShadows.None;
                lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            }

            EditorSceneManager.MarkSceneDirty(menuGo.scene);
            Selection.activeObject = menuGo;
            Debug.Log("[ARRB] Main menu added (session is now menu-driven).");
        }

        static Material GetOrCreateMaterial(string path, string shaderName, Color color)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            Directory.CreateDirectory(MaterialsDir);
            var shader = Shader.Find(shaderName);
            if (shader == null) throw new System.Exception("Shader not found: " + shaderName);
            mat = new Material(shader);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color")) mat.color = color;
            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();
            return mat;
        }

        static void Set(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
