using System.Collections.Generic;
using ARRB.Visuals;
using TMPro;
using UnityEngine;

namespace ARRB.UI
{
    /// <summary>
    /// Title screen, floating in your room (the real room is the backdrop): the game logo as a chunky sticker:
    /// bouncing letters on a slowly turning star badge with a pink offset plate. Below it a kart spins on a
    /// podium, changing team colour every lap, and confetti drifts around. "PRESS (A) TO START" pulses at the
    /// bottom. <see cref="MainMenu"/> shows it at launch and moves on to the menu when A is pressed.
    /// </summary>
    public sealed class TitleScreen : MonoBehaviour
    {
        [SerializeField] Material toonMaterial;

        static readonly Color32[] TeamColors =
        {
            LowPolyMesh.Hex(0xFF4F8B), LowPolyMesh.Hex(0x3FA9FF), LowPolyMesh.Hex(0xFFD23F), LowPolyMesh.Hex(0x7CFF8A),
        };

        sealed class Confetto
        {
            public Transform T;
            public Vector3 Pos, Spin;
            public float Speed, Sway, Phase;
        }

        Material _uiMat, _kartMat;
        Transform _body, _badge, _plate, _kartPivot, _promptRoot, _glyph;
        TextMeshPro _robot, _battle, _ar, _tagline, _press, _start;
        VehicleRig _kart;
        int _kartColor;
        float _kartAngle = 35f;
        readonly List<Confetto> _confetti = new List<Confetto>();
        float _show, _showTarget;
        bool _built;

        public bool Visible => _showTarget > 0f;
        public bool Hidden => _showTarget <= 0f && _show <= 0f;

        public void SetMaterial(Material toon) => toonMaterial = toon;

        void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            _uiMat = UiKit.UiMaterial(toonMaterial);
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);

            // Star badge + offset plate (they turn slowly in opposite directions).
            var plate = new LowPolyMesh();
            UiKit.Star(plate, Vector3.zero, 0.52f, 0.45f, 20, 0.016f, UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 0.6f));
            _plate = UiKit.MeshObject(_body, "BadgePlate", plate.ToMesh("BadgePlate"), _uiMat).transform;
            _plate.localPosition = new Vector3(0.025f, -0.025f, 0.03f);
            var badge = new LowPolyMesh();
            UiKit.Star(badge, Vector3.zero, 0.5f, 0.43f, 20, 0.024f, UiPalette.Edge, UiPalette.Shade(UiPalette.Edge, 0.55f));
            UiKit.RoundedSlab(badge, new Vector3(0, 0, -0.008f), new Vector2(0.88f, 0.5f), 0.012f, 0.08f, 3,
                UiPalette.Panel, UiPalette.Shade(UiPalette.Edge, 1.1f), UiPalette.Shade(UiPalette.Panel, 0.6f));
            _badge = UiKit.MeshObject(_body, "Badge", badge.ToMesh("Badge"), _uiMat).transform;

            // Logo lettering.
            _robot = Logo("ROBOT", UiPalette.Yellow, 1.85f, new Vector3(0, 0.1f, -0.03f));
            _battle = Logo("BATTLE", UiPalette.Cyan, 1.85f, new Vector3(0, -0.06f, -0.03f));
            var arChip = new GameObject("ARChip").transform;
            arChip.SetParent(_body, false);
            arChip.localPosition = new Vector3(-0.33f, 0.24f, -0.045f);
            arChip.localRotation = Quaternion.Euler(0, 0, 12f);
            UiKit.MeshObject(arChip, "Chip", UiKit.SlabMesh("ARChip", new Vector2(0.15f, 0.095f), 0.018f, 0.025f, 2,
                UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 1.12f), UiPalette.Shade(UiPalette.Pink, 0.6f)), _uiMat);
            _ar = UiKit.Label(arChip, "AR", 0.75f, UiPalette.Cream, TextAlignmentOptions.Center, new Vector2(0.15f, 0.095f), 0.25f, true, 2f);
            _ar.text = "AR";
            _ar.transform.localPosition = new Vector3(0, 0, -0.01f);
            _tagline = UiKit.Label(_body, "Tagline", 0.32f, UiPalette.Lavender, TextAlignmentOptions.Center, new Vector2(0.8f, 0.04f), 0.25f, true, 8f);
            _tagline.text = "real robots · virtual mayhem";
            _tagline.transform.localPosition = new Vector3(0, -0.185f, -0.03f);

            // Podium with a spinning kart.
            _kartPivot = new GameObject("Turntable").transform;
            _kartPivot.SetParent(_body, false);
            _kartPivot.localPosition = new Vector3(0.43f, -0.36f, -0.08f);
            var podium = new LowPolyMesh();
            podium.Prism(new Vector3(0, -0.012f, 0), Quaternion.identity, 0.11f, 0.024f, 10, UiKit.Lin(UiPalette.Pink), UiKit.Lin(UiPalette.Yellow));
            podium.Prism(new Vector3(0, -0.034f, 0), Quaternion.identity, 0.125f, 0.02f, 10, UiKit.Lin(UiPalette.Edge), UiKit.Lin(UiPalette.Edge));
            UiKit.MeshObject(_kartPivot, "Podium", podium.ToMesh("Podium"), _uiMat);
            _kartMat = new Material(toonMaterial) { name = "ARRB_TitleKart (instance)" };
            if (_kartMat.HasProperty("_OcclusionStrength")) _kartMat.SetFloat("_OcclusionStrength", 0f);
            BuildKart();

            // Prompt.
            _promptRoot = new GameObject("Prompt").transform;
            _promptRoot.SetParent(_body, false);
            _promptRoot.localPosition = new Vector3(0, -0.62f, -0.02f);
            _press = UiKit.Label(_promptRoot, "Press", 0.42f, UiPalette.Cream, TextAlignmentOptions.Right, new Vector2(0.2f, 0.05f), 0.25f, true, 6f);
            _press.text = "press";
            _press.rectTransform.pivot = new Vector2(1, 0.5f);
            _press.transform.localPosition = new Vector3(-0.045f, 0, 0);
            _glyph = UiKit.ButtonGlyph(_promptRoot, "GlyphA", "A", UiPalette.Yellow, _uiMat, 0.04f);
            _start = UiKit.Label(_promptRoot, "ToStart", 0.42f, UiPalette.Cream, TextAlignmentOptions.Left, new Vector2(0.3f, 0.05f), 0.25f, true, 6f);
            _start.text = "to start";
            _start.rectTransform.pivot = new Vector2(0, 0.5f);
            _start.transform.localPosition = new Vector3(0.045f, 0, 0);

            // Confetti: little faceted diamonds in the palette, drifting down around the logo.
            var rnd = new System.Random(7);
            Color32[] cols = { UiPalette.Yellow, UiPalette.Pink, UiPalette.Cyan, UiPalette.Mint, UiPalette.Lavender };
            for (int i = 0; i < 26; i++)
            {
                var m = new LowPolyMesh();
                float s = 0.01f + (float)rnd.NextDouble() * 0.012f;
                UiKit.Star(m, Vector3.zero, s, s * 0.45f, i % 2 == 0 ? 4 : 3, s * 0.4f, cols[i % cols.Length], UiPalette.Shade(cols[i % cols.Length], 0.65f));
                var c = new Confetto
                {
                    T = UiKit.MeshObject(_body, "Confetto", m.ToMesh("Confetto"), _uiMat).transform,
                    Pos = new Vector3(Rand(rnd, -0.75f, 0.75f), Rand(rnd, -0.6f, 0.6f), Rand(rnd, -0.12f, 0.05f)),
                    Spin = new Vector3(Rand(rnd, -90, 90), Rand(rnd, -120, 120), Rand(rnd, -200, 200)),
                    Speed = Rand(rnd, 0.025f, 0.06f), Sway = Rand(rnd, 0.01f, 0.03f), Phase = Rand(rnd, 0, 6.28f),
                };
                if (Mathf.Abs(c.Pos.x) < 0.52f && Mathf.Abs(c.Pos.y) < 0.52f) c.Pos.x = Mathf.Sign(c.Pos.x + 0.001f) * Rand(rnd, 0.55f, 0.78f);
                _confetti.Add(c);
            }
            _body.localScale = Vector3.one * 0.001f;
        }

        static float Rand(System.Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);

        TextMeshPro Logo(string text, Color32 color, float size, Vector3 pos)
        {
            var t = UiKit.Label(_body, text, size, color, TextAlignmentOptions.Center, new Vector2(0.7f, 0.16f), 0.3f, true, 2f);
            t.text = text;
            t.transform.localPosition = pos;
            UiKit.Underlay(t, UiPalette.Ink, 0.9f, -0.9f, 0.3f);
            return t;
        }

        void BuildKart()
        {
            if (_kart != null) UiKit.Release(_kart.Root);
            _kart = VehicleFactory.Build("TitleKart", TeamColors[_kartColor % TeamColors.Length], 0.085f, _kartMat);
            _kart.Root.transform.SetParent(_kartPivot, false);
            foreach (var r in _kart.Renderers) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        // ------------------------------------------------------------ public API
        public void Show(bool on)
        {
            EnsureBuilt();
            _showTarget = on ? 1f : 0f;
            if (on) gameObject.SetActive(true);
        }

        public void Snap()
        {
            _show = _showTarget;
            Animate(0f);
        }

        void Update() => Animate(Time.unscaledDeltaTime);

        void Animate(float dt)
        {
            if (!_built) return;
            _show = Mathf.MoveTowards(_show, _showTarget, dt / 0.35f);
            if (_show <= 0f && _showTarget <= 0f) { gameObject.SetActive(false); return; }
            float t = Time.unscaledTime;
            float s = _showTarget > 0f ? UiKit.EaseOutBack(_show) : 1f - UiKit.EaseInBack(1f - _show);
            _body.localScale = Vector3.one * Mathf.Max(0.001f, s);
            _body.localPosition = new Vector3(0, Mathf.Sin(t * 1.6f) * 0.006f + (1f - s) * 0.08f, 0);

            _badge.localRotation = Quaternion.Euler(0, 0, Mathf.Sin(t * 0.5f) * 4f + t * 3f);
            _plate.localRotation = Quaternion.Euler(0, 0, -t * 5f);

            Wave(_robot, t, 0f);
            Wave(_battle, t, 1.4f);
            _ar.transform.parent.localRotation = Quaternion.Euler(0, 0, 12f + Mathf.Sin(t * 2.2f) * 5f);

            // Kart on the turntable; a new team colour every lap.
            float prev = _kartAngle;
            _kartAngle += dt * 55f;
            if (Mathf.Floor(_kartAngle / 360f) > Mathf.Floor(prev / 360f)) { _kartColor++; BuildKart(); }
            _kartPivot.localRotation = Quaternion.Euler(-12f, _kartAngle, 0);
            if (_kart != null)
            {
                _kart.Body.localPosition = new Vector3(0, Mathf.Abs(Mathf.Sin(t * 7f)) * 0.004f, 0);
                foreach (var w in _kart.Wheels) w.localRotation = Quaternion.Euler(t * 360f, 0, 0);
            }

            // Prompt pulse: 0.5..1 alpha over 1.6 s, the A chip breathes.
            float pulse = 0.75f + 0.25f * Mathf.Sin(t * Mathf.PI * 2f / 1.6f);
            _press.alpha = _start.alpha = pulse;
            _glyph.localScale = Vector3.one * (0.92f + 0.12f * pulse);

            foreach (var c in _confetti)
            {
                c.Pos.y -= c.Speed * dt;
                if (c.Pos.y < -0.66f) c.Pos.y = 0.66f;
                c.T.localPosition = c.Pos + new Vector3(Mathf.Sin(t * 1.7f + c.Phase) * c.Sway, 0, 0);
                c.T.localRotation = Quaternion.Euler(c.Spin * t);
            }
        }

        /// <summary>Letters bob in a wave (TextMeshPro vertex animation).</summary>
        static void Wave(TMP_Text text, float t, float phase)
        {
            text.ForceMeshUpdate();
            var info = text.textInfo;
            for (int i = 0; i < info.characterCount; i++)
            {
                var ch = info.characterInfo[i];
                if (!ch.isVisible) continue;
                var verts = info.meshInfo[ch.materialReferenceIndex].vertices;
                float dy = Mathf.Sin(t * 3.2f + i * 0.55f + phase) * 0.007f;
                float rot = Mathf.Sin(t * 2.1f + i * 0.9f + phase) * 3f;
                Vector3 mid = (verts[ch.vertexIndex] + verts[ch.vertexIndex + 2]) * 0.5f;
                var q = Quaternion.Euler(0, 0, rot);
                for (int k = 0; k < 4; k++)
                {
                    int vi = ch.vertexIndex + k;
                    verts[vi] = mid + q * (verts[vi] - mid) + new Vector3(0, dy, 0);
                }
            }
            text.UpdateVertexData(TMP_VertexDataUpdateFlags.Vertices);
        }

        void OnDestroy()
        {
            UiKit.Release(_uiMat);
            UiKit.Release(_kartMat);
        }
    }
}
