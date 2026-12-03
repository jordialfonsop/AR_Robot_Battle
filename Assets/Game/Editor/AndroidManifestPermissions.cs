using System.IO;
using System.Xml;
using UnityEditor.Android;
using UnityEngine;

namespace ARRB.EditorTools
{
    /// <summary>
    /// Adds the Android permissions this app needs on top of what Unity and the Meta SDK generate:
    /// CHANGE_WIFI_MULTICAST_STATE lets the app hold a Wi-Fi multicast lock so it receives the robots' and the
    /// session's UDP broadcast beacons. Runs after the Gradle project is generated, so no hand-edited manifest
    /// is needed.
    /// </summary>
    public sealed class AndroidManifestPermissions : IPostGenerateGradleAndroidProject
    {
        static readonly string[] Permissions =
        {
            "android.permission.INTERNET",
            "android.permission.ACCESS_WIFI_STATE",
            "android.permission.CHANGE_WIFI_MULTICAST_STATE",
            "horizonos.permission.HEADSET_CAMERA",   // Passthrough Camera Access (robot tracking)
        };

        public int callbackOrder => 1000;   // after Meta's manifest processing

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            // `path` is the unityLibrary module; the launcher manifest merges it.
            string manifest = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifest)) { Debug.LogWarning("[ARRB] Manifest not found: " + manifest); return; }

            var doc = new XmlDocument();
            doc.Load(manifest);
            const string android = "http://schemas.android.com/apk/res/android";
            var root = doc.DocumentElement;
            int added = 0;
            foreach (var perm in Permissions)
            {
                bool exists = false;
                foreach (XmlNode n in root.SelectNodes("uses-permission"))
                    if (n.Attributes?["android:name"]?.Value == perm) exists = true;
                if (exists) continue;
                var el = doc.CreateElement("uses-permission");
                el.SetAttribute("name", android, perm);
                root.PrependChild(el);
                added++;
            }
            if (added > 0)
            {
                doc.Save(manifest);
                Debug.Log($"[ARRB] Added {added} permission(s) to {manifest}");
            }
        }
    }
}
