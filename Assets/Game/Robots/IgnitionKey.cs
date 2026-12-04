using ARRB.Audio;
using ARRB.UI;
using ARRB.Visuals;
using TMPro;
using UnityEngine;

namespace ARRB.Robots
{
    /// <summary>
    /// The ignition beside the steering wheel: it replaces the A button for starting your kart.
    /// <list type="bullet">
    /// <item>Squeeze the grip with a hand on the key and twist your wrist clockwise, like starting a car: past
    /// halfway it clicks to <b>ON</b> with a starter crank and a rev. Twist it back to <b>OFF</b> to switch off.</item>
    /// <item>In the lobby ON means "I'm ready"; during the race it turns the motors on and off
    /// (<see cref="RobotDriver"/> decides; it can also put the key back, e.g. after an e-stop).</item>
    /// <item>A chunky violet dash pod with a dark bezel, OFF / ON marks (the active one lights up), a yellow key
    /// and a pink key fob that swings as you turn it.</item>
    /// <item>While the game waits for you to turn it (<see cref="Hint"/>), it calls for attention: a pulsing yellow
    /// ring around the barrel, a pink arrow nudging clockwise and a bouncing "TURN!".</item>
    /// </list>
    /// The key's axis is the root's +Z (pointing away from the driver into the dash); the dash face looks along -Z.
    /// Owned by <see cref="SteeringWheel"/>, which places it and hands it the controllers.
    /// </summary>
    public sealed class IgnitionKey
    {
        /// <summary>Key angle (degrees clockwise as the driver sees it) in the ON position.</summary>
        public const float OnAngle = 70f;
        const float OnEnter = OnAngle * 0.65f, OffEnter = OnAngle * 0.3f, MaxAngle = OnAngle + 12f;
        const float GrabRadius = 0.07f;

        public readonly Transform Root;
        public bool On { get; private set; }
        public bool IsHeld { get; private set; }
        /// <summary>Raised when a hand turns the key (not when the game sets it with <see cref="Set"/>).</summary>
        public event System.Action<bool> Turned;
        /// <summary>Show the "turn me" hint (hidden anyway while a hand holds the key).</summary>
        public bool Hint { get; set; }
        /// <summary>Current key angle (degrees clockwise as the driver sees it).</summary>
        public float Angle => _angle;

        readonly Transform _key, _head, _fob, _hole;
        readonly TextMeshPro _offLabel, _onLabel, _hintLabel;
        readonly Transform _hint, _ring, _arrow;
        readonly MeshRenderer[] _hintRenderers;
        readonly MaterialPropertyBlock _hintBlock = new MaterialPropertyBlock();
        float _hintShow;
        static readonly int TintId = Shader.PropertyToID("_Tint");
        float _angle, _grabAngle, _swing, _swingVel, _lastAngle;
        Quaternion _grabRot;

        static readonly Color32 Metal = UiPalette.Shade(UiPalette.Lavender, 0.75f);

        public IgnitionKey(Material material)
        {
            Root = new GameObject("IgnitionKey").transform;
            var axisZ = Quaternion.Euler(90f, 0, 0);   // prisms along +Z
            var axisX = Quaternion.Euler(0, 0, 90f);   // prisms along X

            // Dash pod: a violet block whose face (z = 0) looks at the driver, an inset plate, the bezel and barrel.
            var pod = new LowPolyMesh();
            pod.Box(new Vector3(0, 0, 0.022f), new Vector3(0.14f, 0.12f, 0.044f), UiPalette.Edge);
            pod.Box(new Vector3(0, 0, -0.001f), new Vector3(0.126f, 0.106f, 0.002f), UiPalette.Panel);
            pod.Prism(new Vector3(0, 0, -0.007f), axisZ, 0.026f, 0.012f, 12, UiPalette.Ink, UiPalette.Shade(UiPalette.Ink, 1.6f));
            pod.Prism(new Vector3(0, 0, -0.0135f), axisZ, 0.018f, 0.002f, 12, Metal, UiPalette.Lavender);
            // Tick marks at OFF and ON.
            foreach (float a in new[] { 0f, OnAngle })
            {
                Vector3 dir = Clock(a);
                pod.Box(dir * 0.031f + new Vector3(0, 0, -0.003f), new Vector3(0.004f, 0.004f, 0.002f), UiPalette.Lavender);
            }
            Part("Pod", Root, pod.ToMesh("IgnitionPod"), material);

            _offLabel = Mark("OFF", Clock(0f) * 0.05f);
            _onLabel = Mark("ON", Clock(OnAngle) * 0.052f);

            // The key: turns about +Z. Blade stub in the barrel, a tall yellow bow you pinch, a dark hole for the ring.
            _key = new GameObject("Key").transform;
            _key.SetParent(Root, false);
            _key.localPosition = new Vector3(0, 0, -0.0145f);
            var key = new LowPolyMesh();
            key.Box(new Vector3(0, 0, -0.001f), new Vector3(0.004f, 0.02f, 0.002f), UiPalette.Ink);     // keyway
            key.Box(new Vector3(0, 0, -0.007f), new Vector3(0.005f, 0.012f, 0.012f), Metal);            // blade
            key.Box(new Vector3(0, 0.004f, -0.022f), new Vector3(0.009f, 0.03f, 0.022f), UiPalette.Yellow);
            key.Prism(new Vector3(0, 0.014f, -0.03f), axisX, 0.019f, 0.009f, 10, UiPalette.Yellow, UiPalette.Shade(UiPalette.Yellow, 0.85f));
            key.Prism(new Vector3(0, 0.022f, -0.034f), axisX, 0.005f, 0.0095f, 8, UiPalette.Ink, UiPalette.Ink);
            Part("KeyMesh", _key, key.ToMesh("IgnitionKey"), material);
            _head = new GameObject("Head").transform;
            _head.SetParent(_key, false);
            _head.localPosition = new Vector3(0, 0.012f, -0.03f);
            _hole = new GameObject("Hole").transform;
            _hole.SetParent(_key, false);
            _hole.localPosition = new Vector3(0, 0.022f, -0.034f);

            // Fob: a little ring and a pink tag hanging from the key's hole; it swings when the key turns.
            _fob = new GameObject("Fob").transform;
            _fob.SetParent(Root, false);
            var fob = new LowPolyMesh();
            fob.Ball(Vector3.zero, 0.0045f, 8, UiPalette.Lavender);
            fob.Box(new Vector3(0, -0.009f, 0), new Vector3(0.002f, 0.012f, 0.002f), Metal);
            fob.Box(new Vector3(0, -0.026f, 0), new Vector3(0.007f, 0.024f, 0.018f), UiPalette.Pink);
            fob.Box(new Vector3(0, -0.026f, 0), new Vector3(0.0075f, 0.006f, 0.006f), UiPalette.Yellow);
            Part("FobMesh", _fob, fob.ToMesh("IgnitionFob"), material);

            // "Turn me" hint: a ring around the barrel, a curved arrow showing the twist, and a label.
            _hint = new GameObject("Hint").transform;
            _hint.SetParent(Root, false);
            _hint.localPosition = new Vector3(0, 0, -0.012f);
            var ring = new LowPolyMesh();
            ring.Torus(Vector3.zero, Quaternion.identity, 0.034f, 0.0035f, 20, 6, _ => UiPalette.Yellow);
            _ring = PartT("Ring", _hint, ring.ToMesh("IgnitionHintRing"), material);
            _arrow = PartT("Arrow", _hint, ArrowMesh(), material);
            _hintRenderers = _hint.GetComponentsInChildren<MeshRenderer>(true);
            _hintLabel = UiKit.Label(_hint, "Turn", 0.42f, UiPalette.Yellow, TextAlignmentOptions.Center, new Vector2(0.1f, 0.03f), 0.25f, true, 2f);
            _hintLabel.text = "TURN!";
            _hintLabel.transform.localPosition = new Vector3(0, 0.08f, -0.004f);
            _hint.gameObject.SetActive(false);

            UpdateLabels();
            Pose(0f);
        }

        /// <summary>A pink arc around the key, clockwise from 11 to 2 o'clock, with an arrowhead at the end.</summary>
        static Mesh ArrowMesh()
        {
            var m = new LowPolyMesh();
            const float r = 0.064f, a0 = -40f, a1 = 50f, step = 10f;
            float chord = 2f * r * Mathf.Sin(step * 0.5f * Mathf.Deg2Rad) * 1.15f;
            for (float a = a0; a < a1 - 0.1f; a += step)
            {
                float mid = a + step * 0.5f;
                m.Box(Clock(mid) * r, new Vector3(chord, 0.008f, 0.004f), UiPalette.Pink, Quaternion.Euler(0, 0, -mid));
            }
            Vector3 tip = Clock(a1 + 16f) * r, inner = Clock(a1) * (r - 0.013f), outer = Clock(a1) * (r + 0.013f);
            var front = new Vector3(0, 0, -0.002f);
            m.Tri(tip + front, inner + front, outer + front, UiPalette.Pink, front + Vector3.forward * 0.01f + Clock(a1) * r);
            m.Tri(tip - front, inner - front, outer - front, UiPalette.Pink, -front - Vector3.forward * 0.01f + Clock(a1) * r);
            m.Quad(inner + front, outer + front, outer - front, inner - front, UiPalette.Shade(UiPalette.Pink, 0.7f), tip);
            return m.ToMesh("IgnitionHintArrow");
        }

        static Transform PartT(string name, Transform parent, Mesh mesh, Material mat)
        {
            Part(name, parent, mesh, mat);
            return parent.Find(name);
        }

        /// <summary>Unit direction on the dash face at a clock angle (degrees clockwise from 12 o'clock, as the driver sees it).</summary>
        static Vector3 Clock(float degrees) =>
            new Vector3(Mathf.Sin(degrees * Mathf.Deg2Rad), Mathf.Cos(degrees * Mathf.Deg2Rad), 0f);

        TextMeshPro Mark(string text, Vector3 pos)
        {
            var t = UiKit.Label(Root, "Mark" + text, 0.2f, UiPalette.Lavender, TextAlignmentOptions.Center, new Vector2(0.04f, 0.02f), 0.2f, true);
            t.text = text;
            t.transform.localPosition = pos + new Vector3(0, 0, -0.003f);
            return t;
        }

        static void Part(string name, Transform parent, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        // ------------------------------------------------------------ rules (also unit-tested)
        /// <summary>ON or OFF for a key angle, with hysteresis: it clicks over only well past halfway.</summary>
        public static bool OnForAngle(float angle, bool on) => on ? angle > OffEnter : angle > OnEnter;

        /// <summary>
        /// How far (degrees, clockwise as the driver sees it) a hand has twisted about the key's axis since
        /// <paramref name="from"/>. <paramref name="axis"/> points away from the driver.
        /// </summary>
        public static float TwistDegrees(Quaternion from, Quaternion to, Vector3 axis)
        {
            var d = to * Quaternion.Inverse(from);
            if (d.w < 0f) d = new Quaternion(-d.x, -d.y, -d.z, -d.w);   // shortest way round
            float along = Vector3.Dot(new Vector3(d.x, d.y, d.z), axis.normalized);
            // Unity is left-handed: a positive turn about an axis is anticlockwise when looking along it.
            return -2f * Mathf.Atan2(along, d.w) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------ interaction
        public Vector3 HeadPosition => _head.position;

        public bool InReach(Vector3 world, float extra = 0f) =>
            Root.gameObject.activeInHierarchy && Vector3.Distance(world, _head.position) < GrabRadius + extra;

        public void Grab(Quaternion hand)
        {
            IsHeld = true;
            _grabRot = hand;
            _grabAngle = GateFor(On);
        }

        /// <summary>While held: the key turns with the wrist's twist and clicks between OFF and ON.</summary>
        public void Hold(Quaternion hand)
        {
            float a = Mathf.Clamp(_grabAngle + TwistDegrees(_grabRot, hand, Root.forward), -6f, MaxAngle);
            bool on = OnForAngle(a, On);
            if (on != On) Turn(on, byHand: true);
            _angle = Mathf.Lerp(a, GateFor(On), 0.3f);   // follows the wrist but feels the detent
        }

        public void Release() => IsHeld = false;

        /// <summary>Puts the key in a position without a hand (the game's state changed). Quiet unless asked.</summary>
        public void Set(bool on, bool feedback = false)
        {
            if (on == On) return;
            On = on;
            UpdateLabels();
            if (feedback) GameAudio.Play(on ? Sfx.KeyOn : Sfx.KeyOff);
        }

        void Turn(bool on, bool byHand)
        {
            On = on;
            UpdateLabels();
            GameAudio.Play(on ? Sfx.KeyOn : Sfx.KeyOff);
            if (byHand) Turned?.Invoke(on);
        }

        static float GateFor(bool on) => on ? OnAngle : 0f;

        /// <summary>Springs into the gate when let go; poses the key and swings the fob.</summary>
        public void Tick(float dt)
        {
            if (!IsHeld) _angle = Mathf.MoveTowards(_angle, GateFor(On), dt * 300f);
            Pose(dt);
            TickHint(dt);
        }

        /// <summary>Shows a remote player's key as they hold it (no sound, no events).</summary>
        public void ShowRemote(bool on, float angle, float dt)
        {
            Set(on);
            _angle = angle;
            Pose(dt);
            Hint = false;
            TickHint(dt);
        }

        void TickHint(float dt)
        {
            bool want = Hint && !IsHeld && !On;
            _hintShow = Mathf.MoveTowards(_hintShow, want ? 1f : 0f, dt / (want ? 0.25f : 0.12f));
            bool active = _hintShow > 0f;
            if (_hint.gameObject.activeSelf != active) _hint.gameObject.SetActive(active);
            if (!active) return;
            float t = Time.unscaledTime;
            float pulse = 0.5f + 0.5f * Mathf.Sin(t * 7f);
            _hint.localScale = Vector3.one * Mathf.Max(0.001f, UiKit.EaseOutBack(_hintShow));
            _ring.localScale = Vector3.one * (1f + 0.18f * pulse);
            // The arrow sweeps clockwise and snaps back, like the twist you should make.
            float sweep = Mathf.Repeat(t * 1.1f, 1f);
            _arrow.localRotation = Quaternion.Euler(0, 0, -UiKit.EaseOutBack(Mathf.Clamp01(sweep * 1.4f)) * 18f);
            _hintLabel.transform.localPosition = new Vector3(0, 0.08f + Mathf.Abs(Mathf.Sin(t * 5f)) * 0.008f, -0.004f);
            float glow = 1f + 0.6f * pulse;
            _hintBlock.SetColor(TintId, new Color(glow, glow, glow, 1f));
            foreach (var r in _hintRenderers) r.SetPropertyBlock(_hintBlock);
        }

        void Pose(float dt)
        {
            _key.localRotation = Quaternion.Euler(0, 0, -_angle);   // clockwise as the driver sees it
            // Fob: a damped pendulum hanging from the hole; turning the key kicks it.
            if (dt > 0f)
            {
                float kick = (_angle - _lastAngle) * 0.5f;
                _swingVel += (-120f * _swing - 6f * _swingVel) * dt - kick / Mathf.Max(dt, 1e-3f) * 0.02f;
                _swing = Mathf.Clamp(_swing + _swingVel * dt, -50f, 50f);
            }
            _lastAngle = _angle;
            _fob.localPosition = Root.InverseTransformPoint(_hole.position);
            // Hang straight down in the world, then swing in the dash plane.
            Vector3 downLocal = Root.InverseTransformDirection(Vector3.down);
            Vector3 hang = Vector3.ProjectOnPlane(downLocal, Vector3.forward);
            if (hang.sqrMagnitude < 1e-4f) hang = Vector3.down;
            float hangAngle = Vector3.SignedAngle(Vector3.down, hang, Vector3.forward);
            _fob.localRotation = Quaternion.Euler(0, 0, hangAngle + _swing);
        }

        void UpdateLabels()
        {
            _offLabel.color = On ? (Color)UiPalette.Lavender : UiPalette.Yellow;
            _onLabel.color = On ? (Color)UiPalette.Mint : UiPalette.Lavender;
            _offLabel.transform.localScale = Vector3.one * (On ? 1f : 1.2f);
            _onLabel.transform.localScale = Vector3.one * (On ? 1.25f : 1f);
        }

        public void Dispose()
        {
            if (Root == null) return;
            foreach (var f in Root.GetComponentsInChildren<MeshFilter>(true)) UiKit.Release(f.sharedMesh);
            UiKit.Release(Root.gameObject);
        }
    }
}
