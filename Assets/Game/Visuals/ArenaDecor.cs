using ARRB.Tracking;
using UnityEngine;

namespace ARRB.Visuals
{
    /// <summary>
    /// Low-poly race-track dressing for the arena: red/white curbs along the edges, chunky traffic cones at the
    /// corners and a small start mark in the middle. Rebuilt whenever the arena is (re)placed or resized; hidden
    /// until the arena exists. Lives under the <see cref="ArenaFrame"/> so it moves with it.
    /// </summary>
    public sealed class ArenaDecor : MonoBehaviour
    {
        [SerializeField] ArenaFrame arena;
        [SerializeField] Material toonMaterial;
        [SerializeField] float curbWidth = 0.025f;
        [SerializeField] float curbHeight = 0.012f;
        [SerializeField] float curbSegment = 0.08f;

        static readonly Color32 Red = LowPolyMesh.Hex(0xFF3B5C);
        static readonly Color32 White = LowPolyMesh.Hex(0xFFFFFF);
        static readonly Color32 Orange = LowPolyMesh.Hex(0xFF8A1F);
        static readonly Color32 Yellow = LowPolyMesh.Hex(0xFFD23F);
        static readonly Color32 Base = LowPolyMesh.Hex(0x3D3B66);

        GameObject _root;
        int _version = -1;
        Vector2 _size;

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
        }

        void LateUpdate()
        {
            if (arena == null || toonMaterial == null) return;
            bool show = arena.IsCalibrated;
            if (_root != null && _root.activeSelf != show) _root.SetActive(show);
            if (!show) return;
            if (_root == null || arena.CalibrationVersion != _version || arena.Size != _size) Rebuild();
        }

        void Rebuild()
        {
            _version = arena.CalibrationVersion;
            _size = arena.Size;
            if (_root == null)
            {
                _root = new GameObject("ArenaDecor");
                _root.AddComponent<MeshFilter>();
                var mr = _root.AddComponent<MeshRenderer>();
                mr.sharedMaterial = toonMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            _root.transform.SetParent(arena.transform, false);
            var mf = _root.GetComponent<MeshFilter>();
            if (mf.sharedMesh != null) Destroy(mf.sharedMesh);
            mf.sharedMesh = BuildMesh(_size, curbWidth, curbHeight, curbSegment);
        }

        /// <summary>Arena dressing in arena-local coordinates (floor at y = 0, centre at the origin).</summary>
        public static Mesh BuildMesh(Vector2 size, float width, float height, float segment)
        {
            var m = new LowPolyMesh();
            float hx = size.x * 0.5f, hz = size.y * 0.5f;
            // Curbs sit just outside the play area so they don't eat into it.
            Edge(m, new Vector3(-hx - width, 0, -hz - width * 0.5f), new Vector3(hx + width, 0, -hz - width * 0.5f), width, height, segment);
            Edge(m, new Vector3(-hx - width, 0, hz + width * 0.5f), new Vector3(hx + width, 0, hz + width * 0.5f), width, height, segment);
            Edge(m, new Vector3(-hx - width * 0.5f, 0, -hz), new Vector3(-hx - width * 0.5f, 0, hz), width, height, segment);
            Edge(m, new Vector3(hx + width * 0.5f, 0, -hz), new Vector3(hx + width * 0.5f, 0, hz), width, height, segment);

            foreach (var c in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) })
                TrafficCone(m, new Vector3(c.x * (hx + width), 0, c.y * (hz + width)));

            // Start mark: flat yellow octagon with a forward chevron.
            m.Prism(new Vector3(0, 0.0015f, 0), Quaternion.identity, 0.04f, 0.003f, 8, Yellow, Yellow);
            m.TaperedBox(new Vector3(0, 0.004f, 0.012f), new Vector3(0.03f, 0, 0.02f), new Vector2(0.004f, 0.02f), 0.002f, White);
            return m.ToMesh("ArenaDecor");
        }

        static void Edge(LowPolyMesh m, Vector3 a, Vector3 b, float width, float height, float segment)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            // Alternate red/white every `segment` metres, but cap the count so huge arenas stay cheap.
            int n = Mathf.Clamp(Mathf.RoundToInt(len / segment), 1, 160);
            Vector3 dir = d / len;
            var rot = Quaternion.LookRotation(dir, Vector3.up);
            for (int i = 0; i < n; i++)
            {
                Vector3 c = a + dir * ((i + 0.5f) * len / n) + Vector3.up * height * 0.5f;
                m.Box(c, new Vector3(width, height, len / n * 0.98f), i % 2 == 0 ? Red : White, rot);
            }
        }

        static void TrafficCone(LowPolyMesh m, Vector3 p)
        {
            m.Box(p + Vector3.up * 0.003f, new Vector3(0.06f, 0.006f, 0.06f), Base);
            m.Cone(p + Vector3.up * 0.006f, 0.022f, 0.03f, 8, Orange, 0.0135f);
            m.Cone(p + Vector3.up * 0.036f, 0.0135f, 0.016f, 8, White, 0.009f);
            m.Cone(p + Vector3.up * 0.052f, 0.009f, 0.024f, 8, Orange);
        }
    }
}
