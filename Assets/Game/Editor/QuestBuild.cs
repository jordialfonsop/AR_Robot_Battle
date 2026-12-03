using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

namespace ARRB.EditorTools
{
    /// <summary>
    /// One-click Quest 3 setup and build, also usable in batch mode:
    ///   1. -executeMethod ARRB.EditorTools.QuestBuild.Setup   (XR plug-in, Meta settings, dev scene)
    ///   2. -executeMethod ARRB.EditorTools.QuestBuild.Build   (APK -> Builds/Android/ARRobotBattle.apk)
    /// Two runs so the editor reloads in between (new packages/settings/assets).
    /// </summary>
    public static class QuestBuild
    {
        public const string ScenePath = "Assets/Game/Scenes/ArenaDev.unity";
        public const string ApkPath = "Builds/Android/ARRobotBattle.apk";

        static readonly string[] OpenXRFeatureTypes =
        {
            "MetaQuestFeature",                      // Unity: Meta Quest support (Android)
            "MetaXRFeature",                         // Meta XR SDK on OpenXR
            "MetaXRSpatialEntityFeature",            // spatial anchors (shared arena)
            "MetaQuestTouchPlusControllerProfile",   // Quest 3 controllers
            "OculusTouchControllerProfile",
            "AROcclusionFeature",                    // Unity OpenXR: Meta - Depth API (real-world occlusion)
            "ARSessionFeature",                      //   ... required alongside it
            "OpenXRCompositionLayersFeature",        //   ... its Composition Layers dependency needs this enabled
        };

        // ------------------------------------------------------------ setup
        [MenuItem("AR Robot Battle/Quest/1. Set Up Project + Dev Scene")]
        public static void Setup()
        {
            // TMP Essentials must be fully imported before any text is created; ImportPackage completes
            // asynchronously, so continue from its completion callback.
            if (!TmpEssentialsPresent())
            {
                var pkg = Directory.GetFiles(Path.GetFullPath("Library/PackageCache"), "TMP Essential Resources.unitypackage",
                    SearchOption.AllDirectories).FirstOrDefault();
                if (pkg == null) { Debug.LogError("[ARRB] TMP Essential Resources package not found"); ExitIfBatch(1); return; }
                AssetDatabase.importPackageCompleted += OnTmpImported;
                AssetDatabase.importPackageFailed += OnTmpImportFailed;
                AssetDatabase.ImportPackage(pkg, false);
                Debug.Log("[ARRB] Importing TMP Essential Resources...");
                return;
            }
            SetupRest();
        }

        static bool TmpEssentialsPresent() =>
            AssetDatabase.FindAssets("t:TMP_Settings", new[] { "Assets" }).Length > 0;

        static void OnTmpImported(string name)
        {
            AssetDatabase.importPackageCompleted -= OnTmpImported;
            AssetDatabase.importPackageFailed -= OnTmpImportFailed;
            AssetDatabase.Refresh();
            Debug.Log($"[ARRB] Imported {name}");
            // Let the editor finish loading the new assets before using them.
            EditorApplication.delayCall += SetupRest;
        }

        static void OnTmpImportFailed(string name, string error)
        {
            AssetDatabase.importPackageCompleted -= OnTmpImported;
            AssetDatabase.importPackageFailed -= OnTmpImportFailed;
            Debug.LogError($"[ARRB] Importing {name} failed: {error}");
            ExitIfBatch(1);
        }

        static void SetupRest()
        {
            try
            {
                ProjectBootstrap.Run();
                SetupXRPlugin();
                SetupOpenXRFeatures();
                SetupMetaProjectConfig();
                RunMetaFixAll();
                CreateDevScene();
                Debug.Log("[ARRB] Quest setup done. Next: AR Robot Battle > Quest > 2. Build APK.");
                ExitIfBatch(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                ExitIfBatch(1);
            }
        }

        static void SetupXRPlugin()
        {
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget))
            {
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                Directory.CreateDirectory("Assets/XR");
                AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }
            var group = BuildTargetGroup.Android;
            if (!perTarget.HasSettingsForBuildTarget(group)) perTarget.CreateDefaultSettingsForBuildTarget(group);
            if (!perTarget.HasManagerSettingsForBuildTarget(group)) perTarget.CreateDefaultManagerSettingsForBuildTarget(group);
            var settings = perTarget.SettingsForBuildTarget(group);
            settings.InitManagerOnStart = true;
            var manager = perTarget.ManagerSettingsForBuildTarget(group);

            const string openXRLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";
            if (!manager.activeLoaders.Any(l => l != null && l.GetType().FullName == openXRLoader))
            {
                bool ok = XRPackageMetadataStore.AssignLoader(manager, openXRLoader, group);
                Debug.Log($"[ARRB] Assign OpenXR loader for Android: {ok}");
            }
            // The legacy Oculus XR plug-in must not be active alongside OpenXR.
            foreach (var l in manager.activeLoaders.ToList())
                if (l != null && l.GetType().FullName == "Unity.XR.Oculus.OculusLoader")
                    XRPackageMetadataStore.RemoveLoader(manager, l.GetType().FullName, group);
            EditorUtility.SetDirty(settings);
            EditorUtility.SetDirty(manager);
            EditorUtility.SetDirty(perTarget);
            AssetDatabase.SaveAssets();
        }

        static void SetupOpenXRFeatures()
        {
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
            if (settings == null) { Debug.LogWarning("[ARRB] No OpenXR settings for Android yet"); return; }
            foreach (var f in settings.GetFeatures())
            {
                if (f == null) continue;
                if (OpenXRFeatureTypes.Contains(f.GetType().Name) && !f.enabled)
                {
                    f.enabled = true;
                    EditorUtility.SetDirty(f);
                    Debug.Log($"[ARRB] Enabled OpenXR feature {f.GetType().Name}");
                }
            }
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        static void SetupMetaProjectConfig()
        {
            var cfg = OVRProjectConfig.CachedProjectConfig;
            cfg.insightPassthroughSupport = OVRProjectConfig.FeatureSupport.Required;
            cfg.anchorSupport = OVRProjectConfig.AnchorSupport.Enabled;
            cfg.sharedAnchorSupport = OVRProjectConfig.FeatureSupport.Supported;
            // Depth API (real-world occlusion): scene permission, Quest 3 / 3S only.
            cfg.sceneSupport = OVRProjectConfig.FeatureSupport.Required;
            foreach (var d in new[] { OVRProjectConfig.DeviceType.Quest3, OVRProjectConfig.DeviceType.Quest3S })
                if (!cfg.targetDeviceTypes.Contains(d)) cfg.targetDeviceTypes.Add(d);
            OVRProjectConfig.CommitProjectConfig(cfg);
        }

        /// <summary>Meta > Tools > Project Setup Tool > Fix All, a few rounds (some fixes unlock others).</summary>
        static void RunMetaFixAll()
        {
            var fix = typeof(OVRProjectSetup).GetMethod("FixTasks", BindingFlags.Static | BindingFlags.NonPublic);
            if (fix == null) { Debug.LogWarning("[ARRB] OVRProjectSetup.FixTasks not found; run Fix All manually."); return; }
            var p = fix.GetParameters();
            for (int round = 0; round < 3; round++)
            {
                var args = new object[p.Length];
                args[0] = BuildTargetGroup.Android;
                for (int i = 1; i < p.Length; i++)
                {
                    if (p[i].Name == "blocking") args[i] = true;
                    else if (p[i].ParameterType.IsEnum) args[i] = Enum.ToObject(p[i].ParameterType, 0);
                    else args[i] = p[i].HasDefaultValue ? p[i].DefaultValue : null;
                }
                fix.Invoke(null, args);
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[ARRB] Meta Project Setup Tool: Fix All applied");
        }

        static void CreateDevScene()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Camera rig with passthrough.
            var rigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                AssetDatabase.FindAssets("OVRCameraRig t:Prefab").Select(AssetDatabase.GUIDToAssetPath)
                    .First(p => p.EndsWith("/OVRCameraRig.prefab")));
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab);
            var ovr = rig.GetComponent<OVRManager>();
            ovr.trackingOriginType = OVRManager.TrackingOrigin.FloorLevel;
            ovr.isInsightPassthroughEnabled = true;
            var so = new SerializedObject(ovr);
            var req = so.FindProperty("requestPassthroughCameraAccessPermissionOnStartup");
            if (req != null) req.boolValue = true;
            var scenePerm = so.FindProperty("requestScenePermissionOnStartup");   // Depth API needs it
            if (scenePerm != null) scenePerm.boolValue = true;
            so.ApplyModifiedPropertiesWithoutUndo();

            rig.AddComponent<OVRPassthroughLayer>();   // always an underlay behind the scene

            var cam = rig.GetComponentsInChildren<Camera>(true).FirstOrDefault(c => c.name == "CenterEyeAnchor");
            if (cam != null)
            {
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0, 0, 0, 0);   // transparent: passthrough shows behind
                cam.tag = "MainCamera";
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

            // Same menus a user would click.
            foreach (var item in new[]
                     {
                         "AR Robot Battle/Add Robot Driver To Scene",
                         "AR Robot Battle/Add Tracking To Scene",
                         "AR Robot Battle/Add Multiplayer To Scene",
                         "AR Robot Battle/Add Main Menu To Scene",
                     })
            {
                if (!EditorApplication.ExecuteMenuItem(item)) throw new Exception("Menu item failed: " + item);
            }

            // Make sure every text panel has a font (a missing font renders nothing, silently).
            var font = TMPro.TMP_Settings.defaultFontAsset;
            if (font == null) throw new Exception("TMP default font missing: import TMP Essential Resources");
            foreach (var t in UnityEngine.Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (t.font != null) continue;
                t.font = font;
                EditorUtility.SetDirty(t);
                Debug.Log($"[ARRB] Assigned font {font.name} to {t.name}");
            }

            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            Debug.Log("[ARRB] Dev scene created: " + ScenePath);
        }

        // ------------------------------------------------------------ build
        [MenuItem("AR Robot Battle/Quest/2. Build APK")]
        public static void Build()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);

            // Regenerate Meta's manifest from the current settings + scene (camera, anchors, passthrough).
            EditorSceneManager.OpenScene(ScenePath);
            OVRManifestPreprocessor.GenerateManifestForSubmission();

            Directory.CreateDirectory(Path.GetDirectoryName(ApkPath));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                locationPathName = ApkPath,
                options = BuildOptions.None,
            });
            var s = report.summary;
            Debug.Log($"[ARRB] APK build: {s.result}, {s.totalErrors} errors, {s.totalSize / (1024 * 1024)} MB, " +
                      $"{s.totalTime.TotalSeconds:F0} s -> {Path.GetFullPath(ApkPath)}");
            ExitIfBatch(s.result == BuildResult.Succeeded ? 0 : 1);
        }

        static void ExitIfBatch(int code)
        {
            if (Application.isBatchMode) EditorApplication.Exit(code);
        }
    }
}
