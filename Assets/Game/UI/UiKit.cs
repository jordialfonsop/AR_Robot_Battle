using ARRB.Visuals;
using TMPro;
using UnityEngine;

namespace ARRB.UI
{
    /// <summary>
    /// The game's UI palette: one source for every menu, HUD and title colour (the same violet / pink / yellow /
    /// cyan family as the karts and the arena). Rich-text hex strings mirror the Color32 values.
    /// </summary>
    public static class UiPalette
    {
        public static readonly Color32 Ink = LowPolyMesh.Hex(0x1B1440);        // darkest: outlines, text on light
        public static readonly Color32 Panel = LowPolyMesh.Hex(0x2B1C66);      // panel face
        public static readonly Color32 PanelLight = LowPolyMesh.Hex(0x3D2B8A); // idle buttons
        public static readonly Color32 Edge = LowPolyMesh.Hex(0x5B3FD6);       // bevels and sides
        public static readonly Color32 Pink = LowPolyMesh.Hex(0xFF4F8B);       // offset plates, "back" accents
        public static readonly Color32 Yellow = LowPolyMesh.Hex(0xFFD23F);     // selection, headline
        public static readonly Color32 Cyan = LowPolyMesh.Hex(0x7FE7FF);       // values, info
        public static readonly Color32 Mint = LowPolyMesh.Hex(0x7CFF8A);       // on / ready / go
        public static readonly Color32 Orange = LowPolyMesh.Hex(0xFF8A3D);     // warnings
        public static readonly Color32 Lavender = LowPolyMesh.Hex(0xC9C3FF);   // secondary text
        public static readonly Color32 Cream = LowPolyMesh.Hex(0xFFF8E7);      // primary text

        public const string InkHex = "#1B1440", PinkHex = "#FF4F8B", YellowHex = "#FFD23F", CyanHex = "#7FE7FF",
            MintHex = "#7CFF8A", OrangeHex = "#FF8A3D", LavenderHex = "#C9C3FF", CreamHex = "#FFF8E7";

        public static Color32 Shade(Color32 c, float k) =>
            new Color32((byte)Mathf.Clamp(c.r * k, 0, 255), (byte)Mathf.Clamp(c.g * k, 0, 255), (byte)Mathf.Clamp(c.b * k, 0, 255), c.a);

        public static Color32 Mix(Color32 a, Color32 b, float t) => Color32.Lerp(a, b, t);
    }

    /// <summary>
    /// Building blocks for the chunky low-poly UI: bevelled rounded slabs (panels, buttons, chips), stars and
    /// arrows as flat-shaded meshes, the UI material and styled TextMeshPro labels. UI faces the viewer along
    /// local -Z (like TextMeshPro text), so a panel whose +Z points away from the head reads correctly.
    /// </summary>
    public static class UiKit
    {
        /// <summary>
        /// Rounded rectangle slab: a flat front face, a bevel ring and sides. Corners are low-poly
        /// (<paramref name="cornerSegments"/> facets each). Front face at z = center.z - depth/2.
        /// </summary>
        /// <summary>
        /// Vertex colours are not colour-space converted by Unity: in a Linear project they'd show washed out.
        /// UI meshes convert the sRGB palette values first so panels match the palette (and the text) exactly.
        /// </summary>
        public static Color32 Lin(Color32 c) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? (Color32)((Color)c).linear : c;

        public static void RoundedSlab(LowPolyMesh m, Vector3 center, Vector2 size, float depth, float radius,
            int cornerSegments, Color32 face, Color32 bevel, Color32 side, float bevelSize = -1f)
        {
            face = Lin(face); bevel = Lin(bevel); side = Lin(side);
            radius = Mathf.Clamp(radius, 0.0005f, Mathf.Min(size.x, size.y) * 0.5f);
            if (bevelSize < 0) bevelSize = Mathf.Min(depth * 0.45f, radius * 0.6f);
            var outer = Outline(size, radius, cornerSegments, 0f);
            var inner = Outline(size, radius, cornerSegments, bevelSize);
            float zf = center.z - depth * 0.5f, zb = center.z + depth * 0.5f;
            Vector3 inside = center;
            Vector3 P(Vector2 p, float z) => new Vector3(center.x + p.x, center.y + p.y, z);
            int n = outer.Length;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                // front face (fan), facing -Z
                m.Tri(P(Vector2.zero, zf), P(inner[i], zf), P(inner[j], zf), face, center + Vector3.forward * depth);
                // bevel: inner front ring -> outer ring slightly back
                m.Quad(P(inner[i], zf), P(inner[j], zf), P(outer[j], zf + bevelSize), P(outer[i], zf + bevelSize), bevel, inside);
                // sides
                m.Quad(P(outer[i], zf + bevelSize), P(outer[j], zf + bevelSize), P(outer[j], zb), P(outer[i], zb), side, inside);
                // back
                m.Tri(P(Vector2.zero, zb), P(outer[i], zb), P(outer[j], zb), side, center - Vector3.forward * depth);
            }
        }

        static Vector2[] Outline(Vector2 size, float radius, int seg, float inset)
        {
            seg = Mathf.Max(1, seg);
            float r = Mathf.Max(0.0002f, radius - inset);
            float hx = size.x * 0.5f - radius, hy = size.y * 0.5f - radius;
            var pts = new Vector2[4 * (seg + 1)];
            int k = 0;
            Vector2[] centers = { new Vector2(hx, hy), new Vector2(-hx, hy), new Vector2(-hx, -hy), new Vector2(hx, -hy) };
            for (int c = 0; c < 4; c++)
                for (int s = 0; s <= seg; s++)
                {
                    float a = (c * 90f + s * 90f / seg) * Mathf.Deg2Rad;
                    pts[k++] = centers[c] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
                }
            return pts;
        }

        /// <summary>A flat star (sticker badge) with depth, facing -Z.</summary>
        public static void Star(LowPolyMesh m, Vector3 center, float outerRadius, float innerRadius, int points, float depth,
            Color32 face, Color32 side, float rotationDeg = 0f)
        {
            var faceAlt = Lin(UiPalette.Shade(face, 0.88f));
            face = Lin(face); side = Lin(side);
            int n = points * 2;
            var ring = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                float a = (rotationDeg + 90f + i * 180f / points) * Mathf.Deg2Rad;
                float r = i % 2 == 0 ? outerRadius : innerRadius;
                ring[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r;
            }
            float zf = center.z - depth * 0.5f, zb = center.z + depth * 0.5f;
            Vector3 P(Vector2 p, float z) => new Vector3(center.x + p.x, center.y + p.y, z);
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                // alternate face shades per point: a faceted, cut-paper look
                var f = i % 2 == 0 ? face : faceAlt;
                m.Tri(P(Vector2.zero, zf), P(ring[i], zf), P(ring[j], zf), f, center + Vector3.forward * depth);
                m.Quad(P(ring[i], zf), P(ring[j], zf), P(ring[j], zb), P(ring[i], zb), side, center);
                m.Tri(P(Vector2.zero, zb), P(ring[i], zb), P(ring[j], zb), side, center - Vector3.forward * depth);
            }
        }

        /// <summary>A chunky arrow head pointing +X (selection pointer).</summary>
        public static void Arrow(LowPolyMesh m, Vector3 center, float size, float depth, Color32 face, Color32 side)
        {
            face = Lin(face); side = Lin(side);
            Vector2[] tri = { new Vector2(size * 0.6f, 0), new Vector2(-size * 0.4f, size * 0.55f), new Vector2(-size * 0.4f, -size * 0.55f) };
            float zf = center.z - depth * 0.5f, zb = center.z + depth * 0.5f;
            Vector3 P(Vector2 p, float z) => new Vector3(center.x + p.x, center.y + p.y, z);
            m.Tri(P(tri[0], zf), P(tri[1], zf), P(tri[2], zf), face, center + Vector3.forward * depth);
            m.Tri(P(tri[0], zb), P(tri[1], zb), P(tri[2], zb), side, center - Vector3.forward * depth);
            for (int i = 0; i < 3; i++)
            {
                int j = (i + 1) % 3;
                m.Quad(P(tri[i], zf), P(tri[j], zf), P(tri[j], zb), P(tri[i], zb), side, center);
            }
        }

        /// <summary>
        /// Flat-coloured, always-visible material for UI meshes: the toon material with full ambient, no light
        /// bands, no rim and no real-world occlusion, so vertex colours show exactly as authored.
        /// </summary>
        public static Material UiMaterial(Material toon)
        {
            if (toon == null) return null;
            var m = new Material(toon) { name = "ARRB_UI (instance)" };
            if (m.HasProperty("_Ambient")) m.SetColor("_Ambient", Color.white);
            if (m.HasProperty("_LightStrength")) m.SetFloat("_LightStrength", 0f);
            if (m.HasProperty("_RimColor")) m.SetColor("_RimColor", new Color(1, 1, 1, 0));
            if (m.HasProperty("_OcclusionStrength")) m.SetFloat("_OcclusionStrength", 0f);
            if (m.HasProperty("_Tint")) m.SetColor("_Tint", Color.white);
            return m;
        }

        public static MeshRenderer MeshObject(Transform parent, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r;
        }

        public static Mesh SlabMesh(string name, Vector2 size, float depth, float radius, int seg, Color32 face, Color32 bevel, Color32 side)
        {
            var m = new LowPolyMesh();
            RoundedSlab(m, Vector3.zero, size, depth, radius, seg, face, bevel, side);
            return m.ToMesh(name);
        }

        /// <summary>A styled label: bold, with a dark outline so it reads against passthrough.</summary>
        public static TextMeshPro Label(Transform parent, string name, float fontSize, Color32 color,
            TextAlignmentOptions align, Vector2 box, float outline = 0.18f, bool upper = false, float spacing = 0f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshPro>();
            t.fontSize = fontSize;
            t.color = color;
            t.alignment = align;
            t.rectTransform.sizeDelta = box;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
            t.richText = true;
            t.fontStyle = FontStyles.Bold | (upper ? FontStyles.UpperCase : 0);
            t.characterSpacing = spacing;
            if (outline > 0f)
            {
                // Set on our own material instance: TMP's outlineWidth property calls renderer.material,
                // which leaks materials (and logs an error) in edit mode.
                var m = OwnMaterial(t);
                m.EnableKeyword("OUTLINE_ON");
                m.SetFloat("_OutlineWidth", outline);
                m.SetColor("_OutlineColor", UiPalette.Ink);
                t.fontSharedMaterial = m;   // re-assign so TMP recomputes the glyph padding
            }
            return t;
        }

        /// <summary>Changes a label's outline thickness (0 = none) without TMP's renderer.material path.</summary>
        public static void SetOutline(TMP_Text t, float width)
        {
            var m = OwnMaterial(t);
            if (width > 0f) m.EnableKeyword("OUTLINE_ON"); else m.DisableKeyword("OUTLINE_ON");
            m.SetFloat("_OutlineWidth", width);
            m.SetColor("_OutlineColor", UiPalette.Ink);
            t.fontSharedMaterial = m;
        }

        /// <summary>The label's own font material, creating it the first time (never the font asset's shared one).</summary>
        static Material OwnMaterial(TMP_Text t)
        {
            var shared = t.fontSharedMaterial;
            if (shared != null && t.font != null && shared != t.font.material) return shared;
            var m = new Material(shared != null ? shared : t.font.material) { name = t.name + " (UI text)" };
            t.fontSharedMaterial = m;
            return m;
        }

        /// <summary>Drop shadow under a label (comic offset look). Creates a material instance for this label.</summary>
        public static void Underlay(TMP_Text t, Color32 color, float offsetX, float offsetY, float dilate = 0.3f)
        {
            var m = OwnMaterial(t);
            m.EnableKeyword("UNDERLAY_ON");
            m.SetColor("_UnderlayColor", color);
            m.SetFloat("_UnderlayOffsetX", offsetX);
            m.SetFloat("_UnderlayOffsetY", offsetY);
            m.SetFloat("_UnderlayDilate", dilate);
            m.SetFloat("_UnderlaySoftness", 0f);
            t.fontSharedMaterial = m;
        }

        /// <summary>Destroy that also works in edit mode (previews, tests).</summary>
        public static void Release(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
        }

        // ------------------------------------------------------------ easing (unscaled time everywhere)
        public static float EaseOutBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3) + c1 * Mathf.Pow(t - 1f, 2);
        }

        public static float EaseInBack(float t)
        {
            t = Mathf.Clamp01(t);
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return c3 * t * t * t - c1 * t * t;
        }

        /// <summary>A controller "button" glyph: a round chip with a letter (A, B, menu...).</summary>
        public static Transform ButtonGlyph(Transform parent, string name, string letter, Color32 chip, Material mat, float size = 0.026f)
        {
            var root = new GameObject(name).transform;
            root.SetParent(parent, false);
            MeshObject(root, "Chip", SlabMesh("GlyphChip", new Vector2(size, size), size * 0.3f, size * 0.5f, 3, chip,
                UiPalette.Shade(chip, 1.12f), UiPalette.Shade(chip, 0.6f)), mat);
            var t = Label(root, "Letter", size * 9f, UiPalette.Ink, TextAlignmentOptions.Center, new Vector2(size, size), 0f);
            t.text = letter;
            t.transform.localPosition = new Vector3(0, 0, -size * 0.2f);
            return root;
        }
    }
}
