using System.IO;
using ARRB.Networking;
using ARRB.Robots;
using ARRB.Tests.NetSmoke;
using ARRB.Tracking;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ARRB.EditorTools
{
    /// <summary>
    /// Builds a headless Windows player for the two-process multiplayer smoke test (tools/net_smoke.py).
    /// Batch: -buildTarget Win64 -executeMethod ARRB.EditorTools.NetSmokeBuild.Build -arrbBuildDir &lt;dir&gt;
    /// </summary>
    public static class NetSmokeBuild
    {
        const string ScenePath = "Assets/Game/Tests/NetSmoke/NetSmoke.unity";

        [MenuItem("AR Robot Battle/Tests/Build Net Smoke Test (Windows)")]
        public static void BuildMenu() => Build();

        public static void Build()
        {
            string dir = "Builds/NetSmoke";
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-arrbBuildDir") dir = args[i + 1];

            CreateScene();
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                target = BuildTarget.StandaloneWindows64,
                locationPathName = Path.Combine(dir, "NetSmoke.exe"),
                options = BuildOptions.None,
            });
            Debug.Log($"[ARRB] NetSmoke build: {report.summary.result}, {report.summary.totalErrors} errors -> {dir}");
            if (Application.isBatchMode) EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var nmGo = new GameObject("NetworkManager");
            var nm = nmGo.AddComponent<NetworkManager>();
            var utp = nmGo.AddComponent<UnityTransport>();
            if (nm.NetworkConfig == null) nm.NetworkConfig = new NetworkConfig();
            nm.NetworkConfig.NetworkTransport = utp;
            nm.NetworkConfig.EnableSceneManagement = true;
            var session = nmGo.AddComponent<ArenaSession>();

            var arena = new GameObject("Arena").AddComponent<ArenaFrame>();
            var tracker = new GameObject("Tracking").AddComponent<RobotTracker>();
            Set(tracker, "arena", arena);
            var driver = new GameObject("RobotDriver").AddComponent<RobotDriver>();
            var feeder = tracker.gameObject.AddComponent<RobotOdometryFeeder>();
            Set(feeder, "tracker", tracker);
            Set(feeder, "driver", driver);

            var sessionGo = new GameObject("NetSession");
            sessionGo.AddComponent<NetworkObject>();
            sessionGo.AddComponent<NetSessionState>();
            var sync = sessionGo.AddComponent<ArenaAnchorSync>();
            Set(sync, "arena", arena);
            var so = new SerializedObject(sync);
            so.FindProperty("useSharedAnchors").boolValue = false;   // no Meta runtime in a desktop test player
            so.ApplyModifiedPropertiesWithoutUndo();

            foreach (int id in new[] { 1, 2 })
            {
                var go = new GameObject($"NetRobot_{id}");
                go.AddComponent<NetworkObject>();
                var nr = go.AddComponent<NetworkedRobot>();
                var rso = new SerializedObject(nr);
                rso.FindProperty("robotId").intValue = id;
                rso.ApplyModifiedPropertiesWithoutUndo();
            }

            var smoke = new GameObject("NetSmoke").AddComponent<NetSmokeDriver>();
            Set(smoke, "session", session);
            Set(smoke, "arena", arena);
            Set(smoke, "tracker", tracker);
            Set(smoke, "driver", driver);

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
        }

        static void Set(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
