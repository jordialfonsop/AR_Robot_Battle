using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>Small helpers to draw debug/hologram shapes with LineRenderers (no mesh assets needed).</summary>
    public static class LineShapes
    {
        public static LineRenderer Create(Transform parent, string name, Material material, Color color, float width,
            bool loop, bool worldSpace = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = material;
            lr.useWorldSpace = worldSpace;
            lr.loop = loop;
            lr.widthMultiplier = width;
            lr.numCapVertices = 2;
            lr.numCornerVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            SetColor(lr, color);
            return lr;
        }

        public static void SetColor(LineRenderer lr, Color c)
        {
            lr.startColor = c;
            lr.endColor = c;
        }

        /// <summary>Horizontal circle in the renderer's local XZ plane.</summary>
        public static void SetCircle(LineRenderer lr, float radius, int segments = 48, float y = 0f)
        {
            lr.positionCount = segments;
            for (int i = 0; i < segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                lr.SetPosition(i, new Vector3(Mathf.Sin(a) * radius, y, Mathf.Cos(a) * radius));
            }
        }

        /// <summary>Arrow along local +Z.</summary>
        public static void SetArrow(LineRenderer lr, float length, float headSize, float y = 0f)
        {
            lr.loop = false;
            lr.positionCount = 5;
            lr.SetPosition(0, new Vector3(0, y, 0));
            lr.SetPosition(1, new Vector3(0, y, length));
            lr.SetPosition(2, new Vector3(-headSize, y, length - headSize));
            lr.SetPosition(3, new Vector3(0, y, length));
            lr.SetPosition(4, new Vector3(headSize, y, length - headSize));
        }

        /// <summary>Axis-aligned rectangle centred on the local origin in the XZ plane.</summary>
        public static void SetRect(LineRenderer lr, Vector2 size, float y = 0f)
        {
            lr.loop = true;
            lr.positionCount = 4;
            float hx = size.x * 0.5f, hz = size.y * 0.5f;
            lr.SetPosition(0, new Vector3(-hx, y, -hz));
            lr.SetPosition(1, new Vector3(hx, y, -hz));
            lr.SetPosition(2, new Vector3(hx, y, hz));
            lr.SetPosition(3, new Vector3(-hx, y, hz));
        }
    }
}
