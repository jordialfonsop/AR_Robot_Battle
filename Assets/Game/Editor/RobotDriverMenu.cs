using ARRB.Robots;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace ARRB.EditorTools
{
    static class RobotDriverMenu
    {
        /// <summary>
        /// Adds a RobotDriver and a small status label. The label attaches to the left controller
        /// anchor of a Meta camera rig if one is in the scene, otherwise floats in front of the camera.
        /// </summary>
        [MenuItem("AR Robot Battle/Add Robot Driver To Scene")]
        static void AddRobotDriver()
        {
            var existing = Object.FindFirstObjectByType<RobotDriver>();
            if (existing != null)
            {
                Selection.activeObject = existing;
                Debug.Log("[ARRB] Scene already has a RobotDriver.");
                return;
            }

            var driverGo = new GameObject("RobotDriver");
            Undo.RegisterCreatedObjectUndo(driverGo, "Add Robot Driver");
            var driver = driverGo.AddComponent<RobotDriver>();

            Transform parent = null;
            Vector3 localPos = new Vector3(0f, -0.15f, 0.6f);
            Quaternion localRot = Quaternion.identity;
            foreach (var name in new[] { "LeftControllerAnchor", "LeftHandAnchor" })
            {
                var go = GameObject.Find(name);
                if (go != null)
                {
                    parent = go.transform;
                    localPos = new Vector3(0f, 0.06f, 0.04f);
                    localRot = Quaternion.Euler(45f, 0f, 0f);
                    break;
                }
            }
            if (parent == null && Camera.main != null) parent = Camera.main.transform;

            var hudGo = new GameObject("RobotStatusHud");
            Undo.RegisterCreatedObjectUndo(hudGo, "Add Robot HUD");
            if (parent != null) hudGo.transform.SetParent(parent, false);
            hudGo.transform.localPosition = localPos;
            hudGo.transform.localRotation = localRot;

            var text = hudGo.AddComponent<TextMeshPro>();
            text.fontSize = 0.25f;
            text.rectTransform.sizeDelta = new Vector2(0.3f, 0.15f);
            text.alignment = TextAlignmentOptions.TopLeft;
            text.enableWordWrapping = false;
            text.richText = true;
            text.text = "Robot status";

            var hud = hudGo.AddComponent<RobotStatusHud>();
            var so = new SerializedObject(hud);
            so.FindProperty("driver").objectReferenceValue = driver;
            so.ApplyModifiedPropertiesWithoutUndo();

            Selection.activeObject = driverGo;
        }
    }
}
