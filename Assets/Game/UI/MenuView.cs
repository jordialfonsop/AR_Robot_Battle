using System.Collections.Generic;
using ARRB.Visuals;
using TMPro;
using UnityEngine;

namespace ARRB.UI
{
    /// <summary>One menu button: label, optional value on the right, a one-line description for the selected row.</summary>
    public struct MenuRow
    {
        public string Label, Value, Description;
        public Color32 Accent;
        public bool Danger;
    }

    /// <summary>
    /// Draws a menu page as a chunky low-poly panel: bevelled violet slab on a pink offset plate, a yellow tab with
    /// the page title, a status line, pill buttons (the selected one turns yellow and pops forward, with a bobbing
    /// arrow), a description of the selected button and controller hints. Logic lives in <see cref="MainMenu"/>;
    /// this only renders. Animations run on unscaled time.
    /// </summary>
    public sealed class MenuView : MonoBehaviour
    {
        public const float Width = 0.6f;
        const float RowH = 0.052f, RowGap = 0.012f, Top = 0.098f, Bottom = 0.13f, Depth = 0.02f;

        [SerializeField] Material toonMaterial;

        sealed class Row
        {
            public Transform Root, PillT;
            public MeshFilter Pill;
            public MeshRenderer Bullet;
            public TextMeshPro Label, Value;
            public float Pop;
            public string LastLabel, LastValue;
            public int LastStyle = -1;
        }

        Material _mat;
        Transform _body, _panelT, _plateT, _tab, _arrow, _footer;
        MeshFilter _panel, _plate;
        TextMeshPro _title, _wordmark, _status, _desc;
        Mesh _pillIdle, _pillSelected, _pillDanger, _pillDangerSelected;
        readonly Dictionary<Color32, Mesh> _bullets = new Dictionary<Color32, Mesh>();
        readonly List<Row> _rows = new List<Row>();
        int _builtRows = -1;
        float _height;
        float _show, _showTarget, _arrowY;
        bool _built;

        public bool Visible => _showTarget > 0f;
        /// <summary>Fully hidden (closing animation finished).</summary>
        public bool Hidden => _showTarget <= 0f && _show <= 0f;

        public void SetMaterial(Material toon) => toonMaterial = toon;

        void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            _mat = UiKit.UiMaterial(toonMaterial);
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);

            _plate = UiKit.MeshObject(_body, "OffsetPlate", null, _mat).GetComponent<MeshFilter>();
            _plateT = _plate.transform;
            _panel = UiKit.MeshObject(_body, "Panel", null, _mat).GetComponent<MeshFilter>();
            _panelT = _panel.transform;

            _tab = new GameObject("TitleTab").transform;
            _tab.SetParent(_body, false);
            UiKit.MeshObject(_tab, "Tab", UiKit.SlabMesh("Tab", new Vector2(0.25f, 0.05f), 0.014f, 0.016f, 2,
                UiPalette.Yellow, UiPalette.Shade(UiPalette.Yellow, 1.1f), UiPalette.Shade(UiPalette.Yellow, 0.62f)), _mat);
            _title = UiKit.Label(_tab, "Title", 0.3f, UiPalette.Ink, TextAlignmentOptions.Center, new Vector2(0.24f, 0.05f), 0f, true, 6f);
            _title.transform.localPosition = new Vector3(0, -0.002f, -0.009f);

            _wordmark = UiKit.Label(_body, "Wordmark", 0.19f, UiPalette.Cream, TextAlignmentOptions.Right, new Vector2(0.3f, 0.03f), 0.2f, true, 3f);
            _wordmark.text = $"<color={UiPalette.PinkHex}>AR</color> <color={UiPalette.YellowHex}>ROBOT</color> <color={UiPalette.CyanHex}>BATTLE</color>";
            _status = UiKit.Label(_body, "Status", 0.19f, UiPalette.Lavender, TextAlignmentOptions.Left, new Vector2(Width - 0.07f, 0.03f), 0.15f);
            _status.enableAutoSizing = true;          // long lines shrink to fit the panel
            _status.fontSizeMin = 0.12f;
            _status.fontSizeMax = 0.19f;
            _desc = UiKit.Label(_body, "Description", 0.2f, UiPalette.Lavender, TextAlignmentOptions.TopLeft, new Vector2(Width - 0.07f, 0.05f), 0.15f);
            _desc.textWrappingMode = TextWrappingModes.Normal;
            _desc.fontStyle = FontStyles.Italic;

            var arrowMesh = new LowPolyMesh();
            UiKit.Arrow(arrowMesh, Vector3.zero, 0.03f, 0.012f, UiPalette.Yellow, UiPalette.Shade(UiPalette.Yellow, 0.6f));
            _arrow = UiKit.MeshObject(_body, "Pointer", arrowMesh.ToMesh("Pointer"), _mat).transform;

            _footer = new GameObject("Footer").transform;
            _footer.SetParent(_body, false);
            float x = -Width * 0.5f + 0.05f;
            x = Hint("A", UiPalette.Yellow, "Select", x);
            x = Hint("B", UiPalette.Pink, "Back", x);
            var stick = UiKit.Label(_footer, "StickHint", 0.17f, UiPalette.Lavender, TextAlignmentOptions.Left, new Vector2(0.2f, 0.03f), 0.12f);
            stick.text = "Stick  choose";
            stick.rectTransform.pivot = new Vector2(0, 0.5f);
            stick.transform.localPosition = new Vector3(x, 0, -0.012f);

            float pw = Width - 0.07f;
            _pillIdle = Pill(pw, UiPalette.PanelLight, UiPalette.Edge);
            _pillSelected = Pill(pw, UiPalette.Yellow, UiPalette.Shade(UiPalette.Yellow, 1.12f));
            _pillDanger = Pill(pw, UiPalette.Mix(UiPalette.PanelLight, UiPalette.Pink, 0.35f), UiPalette.Pink);
            _pillDangerSelected = Pill(pw, UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 1.12f));
            _body.localScale = Vector3.one * 0.001f;
        }

        float Hint(string letter, Color32 chip, string text, float x)
        {
            var g = UiKit.ButtonGlyph(_footer, "Glyph" + letter, letter, chip, _mat, 0.024f);
            g.localPosition = new Vector3(x + 0.012f, 0, -0.012f);
            var t = UiKit.Label(_footer, "Hint" + letter, 0.17f, UiPalette.Lavender, TextAlignmentOptions.Left, new Vector2(0.1f, 0.03f), 0.12f);
            t.text = text;
            t.rectTransform.pivot = new Vector2(0, 0.5f);
            t.transform.localPosition = new Vector3(x + 0.032f, 0, -0.012f);
            return x + 0.032f + t.preferredWidth + 0.03f;
        }

        static Mesh Pill(float w, Color32 face, Color32 bevel) =>
            UiKit.SlabMesh("Pill", new Vector2(w, RowH), 0.012f, RowH * 0.42f, 2, face, bevel, UiPalette.Shade(face, 0.55f));

        Mesh Bullet(Color32 c)
        {
            if (_bullets.TryGetValue(c, out var m)) return m;
            var b = new LowPolyMesh();
            UiKit.Star(b, Vector3.zero, 0.012f, 0.012f * 0.62f, 4, 0.006f, c, UiPalette.Shade(c, 0.6f));
            return _bullets[c] = b.ToMesh("Bullet");
        }

        void Layout(int rows)
        {
            if (rows == _builtRows) return;
            _builtRows = rows;
            _height = Top + rows * RowH + Mathf.Max(0, rows - 1) * RowGap + Bottom;
            var size = new Vector2(Width, _height);
            UiKit.Release(_panel.sharedMesh);
            UiKit.Release(_plate.sharedMesh);
            _panel.sharedMesh = UiKit.SlabMesh("MenuPanel", size, Depth, 0.04f, 3, UiPalette.Panel, UiPalette.Edge, UiPalette.Shade(UiPalette.Edge, 0.7f));
            _plate.sharedMesh = UiKit.SlabMesh("MenuPlate", size, Depth * 0.8f, 0.04f, 3, UiPalette.Pink, UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 0.7f));
            _plateT.localPosition = new Vector3(0.016f, -0.016f, 0.014f);

            float top = _height * 0.5f;
            _tab.localPosition = new Vector3(-Width * 0.5f + 0.16f, top, -0.014f);
            _wordmark.transform.localPosition = new Vector3(Width * 0.5f - 0.18f, top - 0.032f, -0.012f);
            _status.transform.localPosition = new Vector3(0, top - 0.064f, -0.012f);
            _desc.transform.localPosition = new Vector3(0, -top + 0.093f, -0.012f);
            _footer.localPosition = new Vector3(0, -top + 0.03f, 0);

            while (_rows.Count < rows) _rows.Add(NewRow(_rows.Count));
            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].Root.gameObject.SetActive(i < rows);
                _rows[i].Root.localPosition = new Vector3(0, RowY(i), -0.016f);
            }
        }

        float RowY(int i) => _height * 0.5f - Top - RowH * 0.5f - i * (RowH + RowGap);

        Row NewRow(int i)
        {
            var r = new Row { Root = new GameObject($"Row{i}").transform };
            r.Root.SetParent(_body, false);
            r.Pill = UiKit.MeshObject(r.Root, "Pill", _pillIdle, _mat).GetComponent<MeshFilter>();
            r.PillT = r.Pill.transform;
            r.Bullet = UiKit.MeshObject(r.Root, "Bullet", null, _mat);
            r.Bullet.transform.localPosition = new Vector3(-Width * 0.5f + 0.06f, 0, -0.012f);
            r.Label = UiKit.Label(r.Root, "Label", 0.29f, UiPalette.Cream, TextAlignmentOptions.Left, new Vector2(Width * 0.56f, RowH), 0.2f, true, 2f);
            r.Label.overflowMode = TextOverflowModes.Ellipsis;
            r.Label.rectTransform.pivot = new Vector2(0, 0.5f);
            r.Label.transform.localPosition = new Vector3(-Width * 0.5f + 0.085f, -0.001f, -0.013f);
            r.Value = UiKit.Label(r.Root, "Value", 0.24f, UiPalette.Cyan, TextAlignmentOptions.Right, new Vector2(Width * 0.3f, RowH), 0.2f, true, 1f);
            r.Value.rectTransform.pivot = new Vector2(1, 0.5f);
            r.Value.overflowMode = TextOverflowModes.Ellipsis;
            r.Value.transform.localPosition = new Vector3(Width * 0.5f - 0.06f, -0.001f, -0.013f);
            return r;
        }

        // ------------------------------------------------------------ public API
        public void Show(bool on)
        {
            EnsureBuilt();
            _showTarget = on ? 1f : 0f;
            if (on) gameObject.SetActive(true);
        }

        /// <summary>Snaps the open/close animation to its end state (previews and tests).</summary>
        public void Snap()
        {
            _show = _showTarget;
            for (int i = 0; i < _rows.Count; i++) _rows[i].Pop = i == _selected ? 1f : 0f;
            if (_selected >= 0 && _selected < _builtRows) _arrowY = RowY(_selected);
            Animate(0f);
        }

        public void Render(string pageTitle, string status, IReadOnlyList<MenuRow> rows, int selected)
        {
            EnsureBuilt();
            Layout(rows.Count);
            SetText(_title, pageTitle);
            SetText(_status, status);
            SetText(_desc, selected >= 0 && selected < rows.Count ? rows[selected].Description ?? "" : "");
            for (int i = 0; i < rows.Count; i++)
            {
                var r = _rows[i];
                var row = rows[i];
                bool sel = i == selected;
                int style = (sel ? 1 : 0) + (row.Danger ? 2 : 0);
                if (style != r.LastStyle)
                {
                    r.LastStyle = style;
                    r.Pill.sharedMesh = row.Danger ? (sel ? _pillDangerSelected : _pillDanger) : (sel ? _pillSelected : _pillIdle);
                    r.Label.color = sel ? (Color)UiPalette.Ink : UiPalette.Cream;
                    UiKit.SetOutline(r.Label, sel ? 0f : 0.2f);
                    r.Value.color = sel ? (Color)UiPalette.Ink : UiPalette.Cyan;
                    UiKit.SetOutline(r.Value, sel ? 0f : 0.2f);
                }
                var accent = row.Accent.a == 0 ? UiPalette.Cyan : row.Accent;
                r.Bullet.GetComponent<MeshFilter>().sharedMesh = Bullet(sel ? UiPalette.Ink : accent);
                if (r.LastLabel != row.Label) { r.LastLabel = row.Label; r.Label.text = row.Label; }
                string v = row.Value ?? "";
                if (r.LastValue != v) { r.LastValue = v; r.Value.text = v; }
            }
            _selected = selected;
        }

        int _selected = -1;

        static void SetText(TMP_Text t, string s)
        {
            s ??= "";
            if (t.text != s) t.text = s;
        }

        void Update() => Animate(Time.unscaledDeltaTime);

        void Animate(float dt)
        {
            if (!_built) return;
            float speed = 1f / 0.28f;
            _show = Mathf.MoveTowards(_show, _showTarget, dt * speed);
            float s = _showTarget > 0f ? Mathf.LerpUnclamped(0.55f, 1f, UiKit.EaseOutBack(_show)) : Mathf.Lerp(0.55f, 1f, 1f - UiKit.EaseInBack(1f - _show));
            if (_show <= 0f && _showTarget <= 0f) { gameObject.SetActive(false); return; }
            float t = Time.unscaledTime;
            _body.localScale = Vector3.one * Mathf.Max(0.001f, s);
            _body.localPosition = new Vector3(0, Mathf.Sin(t * 2.4f) * 0.003f, 0);            // gentle idle float
            _body.localRotation = Quaternion.Euler(0, 0, Mathf.Sin(t * 1.3f) * 0.4f);

            for (int i = 0; i < _rows.Count; i++)
            {
                var r = _rows[i];
                if (!r.Root.gameObject.activeSelf) continue;
                r.Pop = Mathf.MoveTowards(r.Pop, i == _selected ? 1f : 0f, dt * 7f);
                float pop = UiKit.EaseOutBack(r.Pop);
                r.Root.localPosition = new Vector3(0, RowY(i), -0.016f - 0.01f * pop);
                r.Root.localScale = new Vector3(1f + 0.03f * pop, 1f + 0.06f * pop, 1f);
                r.Bullet.transform.localRotation = Quaternion.Euler(0, 0, (i == _selected ? t * 120f : 0f));
            }
            if (_selected >= 0 && _selected < _builtRows)
            {
                _arrowY = Mathf.Lerp(_arrowY, RowY(_selected), 1f - Mathf.Exp(-dt * 18f));
                _arrow.gameObject.SetActive(true);
                _arrow.localPosition = new Vector3(-Width * 0.5f - 0.03f + Mathf.Sin(t * 6f) * 0.006f, _arrowY, -0.02f);
            }
            else _arrow.gameObject.SetActive(false);
        }

        void OnDestroy()
        {
            UiKit.Release(_mat);
        }
    }
}
