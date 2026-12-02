using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ARRB.EditorTools
{
    /// <summary>
    /// One-shot project settings for a Quest 3 mixed-reality build: URP asset, Android/IL2CPP/ARM64,
    /// Vulkan, Linear, Input System. Safe to re-run.
    /// XR plug-in + Meta OpenXR features are then finished with Meta's Project Setup Tool (docs/UNITY_SETUP.md).
    ///
    /// Batch mode:  Unity.exe -batchmode -quit -projectPath . -buildTarget Android
    ///              -executeMethod ARRB.EditorTools.ProjectBootstrap.Run
    /// </summary>
    public static class ProjectBootstrap
    {
        const string SettingsDir = "Assets/Settings";
        const string UrpAssetPath = SettingsDir + "/ARRB_URP.asset";
        const string RendererPath = SettingsDir + "/ARRB_URP_Renderer.asset";
        const string AppId = "com.ARRobotBattle.app";

        [MenuItem("AR Robot Battle/Setup/Apply Quest Project Settings")]
        public static void Run()
        {
            SetupUrp();
            SetupAndroid();
            SetupInputHandling();
            AssetDatabase.SaveAssets();
            Debug.Log("[ARRB] Project settings applied. Next: Meta > Tools > Project Setup Tool > Fix All.");
        }

        static void SetupUrp()
        {
            if (!AssetDatabase.IsValidFolder(SettingsDir)) AssetDatabase.CreateFolder("Assets", "Settings");

            var urp = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(UrpAssetPath);
            if (urp == null)
            {
                var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(renderer, RendererPath);
                urp = UniversalRenderPipelineAsset.Create(renderer);
                AssetDatabase.CreateAsset(urp, UrpAssetPath);
            }

            // Quest-friendly defaults: no HDR (passthrough + perf), 4x MSAA.
            urp.supportsHDR = false;
            urp.msaaSampleCount = 4;
            EditorUtility.SetDirty(urp);

            GraphicsSettings.defaultRenderPipeline = urp;
            int current = QualitySettings.GetQualityLevel();
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = urp;
            }
            QualitySettings.SetQualityLevel(current, false);
        }

        static void SetupAndroid()
        {
            var android = NamedBuildTarget.Android;
            PlayerSettings.SetApplicationIdentifier(android, AppId);
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
            PlayerSettings.Android.forceInternetPermission = true;  // UDP to the robots
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.companyName = "AR Robot Battle";
            PlayerSettings.productName = "AR Robot Battle";
        }

        static void SetupInputHandling()
        {
            // 2 = "Both": our code uses the Input System; some Meta samples still use the old Input Manager.
            var ps = AssetDatabase.LoadMainAssetAtPath("ProjectSettings/ProjectSettings.asset");
            if (ps == null) return;
            var so = new SerializedObject(ps);
            var prop = so.FindProperty("activeInputHandler");
            if (prop != null && prop.intValue != 2)
            {
                prop.intValue = 2;
                so.ApplyModifiedPropertiesWithoutUndo();
                Debug.Log("[ARRB] Active Input Handling set to Both (takes effect after an Editor restart).");
            }
        }

        // Used by CI / Claude to verify the project compiles: -executeMethod ARRB.EditorTools.ProjectBootstrap.Noop
        public static void Noop() => Debug.Log("[ARRB] Compile OK: " + File.Exists(UrpAssetPath));
    }
}
