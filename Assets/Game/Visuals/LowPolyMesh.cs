using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Visuals
{
    /// <summary>
    /// Builds flat-shaded, vertex-coloured low-poly meshes from simple parts (boxes, prisms, domes, cones).
    /// Every triangle gets its own vertices and face normal, which gives the faceted cartoon look with the
    /// ARRB/ToonVertexColor shader. Faces are wound automatically so their normal points away from the part's
    /// centre (outward).
    /// </summary>
    public sealed class LowPolyMesh
    {
        readonly List<Vector3> _v = new List<Vector3>();
        readonly List<Vector3> _n = new List<Vector3>();
        readonly List<Color32> _c = new List<Color32>();
        readonly List<int> _t = new List<int>();

        public int VertexCount => _v.Count;

        /// <summary>Adds a triangle facing away from <paramref name="inside"/>.</summary>
        public void Tri(Vector3 a, Vector3 b, Vector3 c, Color32 col, Vector3 inside)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            if (n.sqrMagnitude < 1e-14f) return;
            if (Vector3.Dot(n, (a + b + c) / 3f - inside) < 0) { (b, c) = (c, b); n = -n; }
            n /= Mathf.Sqrt(n.sqrMagnitude);   // not Normalize(): it zeroes vectors shorter than 1e-5 (small triangles)
            int i = _v.Count;
            _v.Add(a); _v.Add(b); _v.Add(c);
            _n.Add(n); _n.Add(n); _n.Add(n);
            _c.Add(col); _c.Add(col); _c.Add(col);
            _t.Add(i); _t.Add(i + 1); _t.Add(i + 2);
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 col, Vector3 inside)
        {
            Tri(a, b, c, col, inside);
            Tri(a, c, d, col, inside);
        }

        public void Box(Vector3 center, Vector3 size, Color32 col, Quaternion rot)
        {
            Vector3 h = size * 0.5f;
            Vector3 P(float x, float y, float z) => center + rot * new Vector3(x * h.x, y * h.y, z * h.z);
            Vector3[] p =
            {
                P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1),
                P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1),
            };
            Quad(p[0], p[1], p[2], p[3], col, center);
            Quad(p[4], p[5], p[6], p[7], col, center);
            Quad(p[0], p[1], p[5], p[4], col, center);
            Quad(p[3], p[2], p[6], p[7], col, center);
            Quad(p[0], p[3], p[7], p[4], col, center);
            Quad(p[1], p[2], p[6], p[5], col, center);
        }

        public void Box(Vector3 center, Vector3 size, Color32 col) => Box(center, size, col, Quaternion.identity);

        /// <summary>A box whose top is narrower than its bottom (wedge / tapered body).</summary>
        public void TaperedBox(Vector3 center, Vector3 bottomSize, Vector2 topSize, float height, Color32 col)
        {
            float bx = bottomSize.x * 0.5f, bz = bottomSize.z * 0.5f, tx = topSize.x * 0.5f, tz = topSize.y * 0.5f;
            float y0 = -height * 0.5f, y1 = height * 0.5f;
            Vector3 P(float x, float y, float z) => center + new Vector3(x, y, z);
            Vector3[] p =
            {
                P(-bx, y0, -bz), P(bx, y0, -bz), P(bx, y0, bz), P(-bx, y0, bz),
                P(-tx, y1, -tz), P(tx, y1, -tz), P(tx, y1, tz), P(-tx, y1, tz),
            };
            Quad(p[0], p[1], p[2], p[3], col, center);
            Quad(p[4], p[5], p[6], p[7], col, center);
            Quad(p[0], p[1], p[5], p[4], col, center);
            Quad(p[1], p[2], p[6], p[5], col, center);
            Quad(p[2], p[3], p[7], p[6], col, center);
            Quad(p[3], p[0], p[4], p[7], col, center);
        }

        /// <summary>N-sided prism (low-poly cylinder) along <paramref name="rot"/> * up.</summary>
        public void Prism(Vector3 center, Quaternion rot, float radius, float length, int sides, Color32 side, Color32 cap)
        {
            Vector3 axis = rot * Vector3.up * (length * 0.5f);
            var ring = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float a = (i + 0.5f) * Mathf.PI * 2f / sides;
                ring[i] = rot * new Vector3(Mathf.Cos(a) * radius, 0, Mathf.Sin(a) * radius);
            }
            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;
                Quad(center + ring[i] - axis, center + ring[j] - axis, center + ring[j] + axis, center + ring[i] + axis, side, center);
                Tri(center + axis, center + ring[i] + axis, center + ring[j] + axis, cap, center);
                Tri(center - axis, center + ring[i] - axis, center + ring[j] - axis, cap, center);
            }
        }

        /// <summary>
        /// Low-poly torus (ring tube) in the local XY plane of <paramref name="rot"/>, around local Z. Segment i spans
        /// angles i..i+1 of <paramref name="majorSegments"/>, measured clockwise from local +Y (12 o'clock) as seen
        /// from local -Z; <paramref name="colorOf"/> picks each segment's colour (grips, markers...).
        /// </summary>
        public void Torus(Vector3 center, Quaternion rot, float majorRadius, float minorRadius, int majorSegments,
            int minorSegments, System.Func<int, Color32> colorOf)
        {
            Vector3 P(int i, int j)
            {
                float a = i * Mathf.PI * 2f / majorSegments;              // clockwise from +Y, seen from -Z
                float b = j * Mathf.PI * 2f / minorSegments;
                Vector3 radial = new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0f);
                Vector3 p = radial * (majorRadius + Mathf.Cos(b) * minorRadius) + Vector3.forward * (Mathf.Sin(b) * minorRadius);
                return center + rot * p;
            }
            for (int i = 0; i < majorSegments; i++)
            {
                float mid = (i + 0.5f) * Mathf.PI * 2f / majorSegments;
                Vector3 tubeCenter = center + rot * (new Vector3(Mathf.Sin(mid), Mathf.Cos(mid), 0f) * majorRadius);
                var col = colorOf(i);
                for (int j = 0; j < minorSegments; j++)
                    Quad(P(i, j), P(i + 1, j), P(i + 1, j + 1), P(i, j + 1), col, tubeCenter);
            }
        }

        /// <summary>Low-poly half sphere on a flat base (y up), optionally squashed in Y.</summary>
        public void Dome(Vector3 center, float radius, int segments, int rings, Color32 col, float yScale = 1f, bool bottomCap = true)
        {
            Vector3 P(int ring, int seg)
            {
                float phi = ring * Mathf.PI * 0.5f / rings;
                float th = seg * Mathf.PI * 2f / segments;
                float r = Mathf.Cos(phi) * radius;
                return center + new Vector3(Mathf.Cos(th) * r, Mathf.Sin(phi) * radius * yScale, Mathf.Sin(th) * r);
            }
            Vector3 inside = center + Vector3.up * (0.01f * radius * Mathf.Sign(yScale));
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < segments; s++)
                {
                    int s1 = (s + 1) % segments;
                    if (r == rings - 1) Tri(P(r, s), P(r, s1), P(rings, 0), col, inside);
                    else Quad(P(r, s), P(r, s1), P(r + 1, s1), P(r + 1, s), col, inside);
                }
            if (!bottomCap) return;
            Vector3 above = center + Vector3.up * radius * Mathf.Sign(yScale);
            for (int s = 0; s < segments; s++) Tri(center, P(0, s), P(0, (s + 1) % segments), col, above);
        }

        /// <summary>Low-poly ball (two domes).</summary>
        public void Ball(Vector3 center, float radius, int segments, Color32 col)
        {
            Dome(center, radius, segments, 2, col, 1f, false);
            Dome(center, radius, segments, 2, col, -1f, false);
        }

        /// <summary>Cone (or truncated cone when <paramref name="topRadius"/> > 0) standing on y = base.</summary>
        public void Cone(Vector3 baseCenter, float radius, float height, int sides, Color32 col, float topRadius = 0f)
        {
            Vector3 center = baseCenter + Vector3.up * height * 0.5f;
            for (int i = 0; i < sides; i++)
            {
                float a0 = i * Mathf.PI * 2f / sides, a1 = (i + 1) * Mathf.PI * 2f / sides;
                Vector3 b0 = baseCenter + new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * radius;
                Vector3 b1 = baseCenter + new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * radius;
                Vector3 top = baseCenter + Vector3.up * height;
                if (topRadius <= 0f) Tri(b0, b1, top, col, center);
                else
                {
                    Vector3 t0 = top + new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * topRadius;
                    Vector3 t1 = top + new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * topRadius;
                    Quad(b0, b1, t1, t0, col, center);
                    Tri(top, t0, t1, col, center);
                }
                Tri(baseCenter, b0, b1, col, center);
            }
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh { name = name };
            if (_v.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            m.SetVertices(_v);
            m.SetNormals(_n);
            m.SetColors(_c);
            m.SetTriangles(_t, 0);
            m.RecalculateBounds();
            return m;
        }

        public static Color32 Hex(uint rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
    }
}
