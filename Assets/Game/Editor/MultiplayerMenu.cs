using System.Collections.Generic;
using System.Linq;
using ARRB.Networking;
using ARRB.Tracking;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ARRB.EditorTools
{
    static class MultiplayerMenu
    {
        /// <summary>
        /// Adds the colocated multiplayer setup to the open scene:
        /// NetworkManager + UnityTransport + ArenaSession (auto host/join over the LAN), a NetSession object
        /// (session state + shared arena anchor) and one NetworkedRobot per robot binding.
        /// Also enables Meta anchor + shared-anchor support (manifest permissions) in the OVR project config.
        /// </summary>
        [MenuItem("AR Robot Battle/Add Multiplayer To Scene")]
        static void AddMultiplayer()
        {
            if (Object.FindFirstObjectByType<NetworkManager>() != null)
            {
                Debug.Log("[ARRB] Scene already has a NetworkManager.");
                Selection.activeObject = Object.FindFirstObjectByType<NetworkManager>();
                return;
            }

            var nmGo = new GameObject("NetworkManager");
            Undo.RegisterCreatedObjectUndo(nmGo, "Add Multiplayer");
            var nm = nmGo.AddComponent<NetworkManager>();
            var utp = nmGo.AddComponent<UnityTransport>();
            if (nm.NetworkConfig == null) nm.NetworkConfig = new NetworkConfig();
            nm.NetworkConfig.NetworkTransport = utp;
            nm.NetworkConfig.EnableSceneManagement = true;
            nmGo.AddComponent<ArenaSession>();
            EditorUtility.SetDirty(nm);

            var sessionGo = new GameObject("NetSession");
            Undo.RegisterCreatedObjectUndo(sessionGo, "Add Multiplayer");
            sessionGo.AddComponent<NetworkObject>();
            sessionGo.AddComponent<NetSessionState>();
            sessionGo.AddComponent<VirtualRobotSimulator>();
            var sync = sessionGo.AddComponent<ArenaAnchorSync>();
            var arena = Object.FindFirstObjectByType<ArenaFrame>();
            if (arena != null) SetRef(sync, "arena", arena);
            else Debug.LogWarning("[ARRB] No ArenaFrame in the scene: run 'Add Tracking To Scene' too.");

            var ids = RobotIds();
            foreach (int id in ids)
            {
                var go = new GameObject($"NetRobot_{id}");
                Undo.RegisterCreatedObjectUndo(go, "Add Multiplayer");
                go.AddComponent<NetworkObject>();
                var nr = go.AddComponent<NetworkedRobot>();
                var so = new SerializedObject(nr);
                so.FindProperty("robotId").intValue = id;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            EnableAnchorSharing();
            AddSceneToBuild();
            EditorSceneManager.MarkSceneDirty(nmGo.scene);
            Selection.activeObject = nmGo;
            Debug.Log($"[ARRB] Multiplayer added (robots {string.Join(", ", ids)}). Save the scene; it must be in the build list on every headset.");
        }

        static List<int> RobotIds()
        {
            var tracker = Object.FindFirstObjectByType<RobotTracker>();
            if (tracker != null && tracker.Bindings.Count > 0) return tracker.Bindings.Select(b => b.RobotId).Distinct().ToList();
            return new List<int> { 1, 2 };
        }

        static void SetRef(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            so.FindProperty(field).objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        [MenuItem("AR Robot Battle/Setup/Enable Shared Spatial Anchors")]
        static void EnableAnchorSharing()
        {
            var cfg = OVRProjectConfig.CachedProjectConfig;
            cfg.anchorSupport = OVRProjectConfig.AnchorSupport.Enabled;
            cfg.sharedAnchorSupport = OVRProjectConfig.FeatureSupport.Supported;
            OVRProjectConfig.CommitProjectConfig(cfg);
            Debug.Log("[ARRB] OVR project config: Anchor Support enabled, Shared Spatial Anchors supported.");
        }

        static void AddSceneToBuild()
        {
            var path = EditorSceneManager.GetActiveScene().path;
            if (string.IsNullOrEmpty(path)) return;   // unsaved scene; the user adds it after saving
            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.Any(s => s.path == path)) return;
            scenes.Insert(0, new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
