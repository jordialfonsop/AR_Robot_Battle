using ARRB.Audio;
using ARRB.UI;
using ARRB.Visuals;
using TMPro;
using UnityEngine;

namespace ARRB.Robots
{
    public enum Gear { Reverse = -1, Neutral = 0, Drive = 1 }

    /// <summary>
    /// The automatic gear lever beside the steering wheel: it replaces the triggers as the throttle.
    /// <list type="bullet">
    /// <item><b>D</b> (lever pushed forward) = drive, <b>N</b> (middle) = stop, <b>R</b> (pulled back towards
    /// you) = reverse. The robot runs at the gear's speed, so you only steer.</item>
    /// <item>Squeeze the grip with a hand near the knob and push or pull. It clicks into each gate with a
    /// clunk and a buzz; let go and it stays in the gear you picked.</item>
    /// <item>A chunky low-poly console: violet box, slot with R / N / D (the active gear lights up yellow), dark
    /// boot and a pink ball knob.</item>
    /// </list>
    /// Owned by <see cref="SteeringWheel"/>, which places it beside the wheel and hands it the controllers.
    /// </summary>
    public sealed class GearShifter
    {
        /// <summary>Lever angle at each gate (degrees about the console's X; + tips the knob away from you, into D).</summary>
        public const float GateAngle = 22f;
        const float MaxAngle = 28f;
        const float LeverLength = 0.085f;
        const float GrabRadius = 0.075f;

        public readonly Transform Root;
        public Gear Current { get; private set; } = Gear.Neutral;
        public bool IsHeld { get; private set; }
        /// <summary>Raised when the gear changes (sound and haptics are already handled).</summary>
        public event System.Action<Gear> Changed;

        readonly Transform _lever, _knob;
        readonly TextMeshPro[] _labels = new TextMeshPro[3];
        static readonly Gear[] Order = { Gear.Drive, Gear.Neutral, Gear.Reverse };   // front to back, as the labels
        float _angle;

        public GearShifter(Material material)
        {
            Root = new GameObject("GearShifter").transform;

            // Console: a rounded violet box with a dark slot and the gate letters on top.
            var console = new LowPolyMesh();
            const float w = 0.09f, h = 0.045f, d = 0.16f;
            console.TaperedBox(new Vector3(0, -h * 0.5f, 0), new Vector3(w, 0, d), new Vector2(w * 0.86f, d * 0.92f), h, UiPalette.Edge);
            console.Box(new Vector3(0, 0.0015f, 0), new Vector3(w * 0.8f, 0.003f, d * 0.86f), UiPalette.Panel);
            console.Box(new Vector3(0.012f, 0.0035f, 0), new Vector3(0.012f, 0.002f, GateAngleToZ(GateAngle) * 2f + 0.02f), UiPalette.Ink);
            for (int g = -1; g <= 1; g++)   // little notches at each gate
                console.Box(new Vector3(0.012f, 0.0042f, GateAngleToZ(g * GateAngle)), new Vector3(0.02f, 0.0012f, 0.003f), UiPalette.Lavender);
            Part("Console", Root, console.ToMesh("ShifterConsole"), material);

            string[] letters = { "D", "N", "R" };
            for (int i = 0; i < 3; i++)
            {
                var t = UiKit.Label(Root, "Gate" + letters[i], 0.32f, UiPalette.Lavender, TextAlignmentOptions.Center,
                    new Vector2(0.03f, 0.03f), 0.2f);
                t.text = letters[i];
                t.transform.localPosition = new Vector3(-0.022f, 0.0045f, GateAngleToZ((1 - i) * GateAngle));
                t.transform.localRotation = Quaternion.Euler(90f, 0, 0);   // lying flat, readable from the driver's seat
                _labels[i] = t;
            }

            // Lever: rubber boot, shaft, pink ball knob with a yellow cap.
            _lever = new GameObject("Lever").transform;
            _lever.SetParent(Root, false);
            _lever.localPosition = new Vector3(0.012f, 0.003f, 0);
            var lever = new LowPolyMesh();
            lever.Dome(Vector3.zero, 0.02f, 10, 2, UiPalette.Ink, 0.6f);
            lever.Prism(new Vector3(0, LeverLength * 0.5f, 0), Quaternion.identity, 0.0055f, LeverLength, 8, UiPalette.Shade(UiPalette.Lavender, 0.55f), UiPalette.Ink);
            lever.Ball(new Vector3(0, LeverLength + 0.012f, 0), 0.021f, 12, UiPalette.Pink);
            lever.Dome(new Vector3(0, LeverLength + 0.026f, 0), 0.011f, 10, 2, UiPalette.Yellow, 0.5f);
            Part("LeverMesh", _lever, lever.ToMesh("ShifterLever"), material);
            _knob = new GameObject("Knob").transform;
            _knob.SetParent(_lever, false);
            _knob.localPosition = new Vector3(0, LeverLength + 0.012f, 0);

            UpdateLabels();
            _lever.localRotation = Quaternion.identity;
        }

        static float GateAngleToZ(float angleDeg) => Mathf.Sin(angleDeg * Mathf.Deg2Rad) * (LeverLength + 0.012f);

        static Transform Part(string name, Transform parent, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go.transform;
        }

        // ------------------------------------------------------------ rules (also unit-tested)
        /// <summary>The gear for a lever angle, with hysteresis: a gate is left only well past halfway.</summary>
        public static Gear GearForAngle(float angle, Gear current)
        {
            float a = Mathf.Clamp(angle, -MaxAngle, MaxAngle);
            const float enter = GateAngle * 0.5f;
            const float exit = GateAngle * 0.35f;
            switch (current)
            {
                case Gear.Drive: return a < exit ? (a < -enter ? Gear.Reverse : Gear.Neutral) : Gear.Drive;
                case Gear.Reverse: return a > -exit ? (a > enter ? Gear.Drive : Gear.Neutral) : Gear.Reverse;
                default: return a > enter ? Gear.Drive : a < -enter ? Gear.Reverse : Gear.Neutral;
            }
        }

        /// <summary>Throttle for a gear: D forward, R reverse (a little slower), N stopped.</summary>
        public static float ThrottleFor(Gear g, float reverseScale = 0.7f) =>
            g == Gear.Drive ? 1f : g == Gear.Reverse ? -reverseScale : 0f;

        public static float GateFor(Gear g) => g == Gear.Drive ? GateAngle : g == Gear.Reverse ? -GateAngle : 0f;

        // ------------------------------------------------------------ interaction
        public Vector3 KnobPosition => _knob.position;

        /// <summary>True when a hand at <paramref name="world"/> is close enough to grab the knob (plus <paramref name="extra"/> m).</summary>
        public bool InReach(Vector3 world, float extra = 0f) =>
            Root.gameObject.activeInHierarchy && Vector3.Distance(world, _knob.position) < GrabRadius + extra;

        public void Grab() => IsHeld = true;

        /// <summary>While held: the lever follows the hand around its pivot and clicks into gates.</summary>
        public void Hold(Vector3 handWorld)
        {
            Vector3 p = Root.InverseTransformPoint(handWorld) - _lever.localPosition;
            float hand = Mathf.Atan2(p.z, Mathf.Max(p.y, 0.02f)) * Mathf.Rad2Deg;
            hand = Mathf.Clamp(hand, -MaxAngle, MaxAngle);
            Set(GearForAngle(hand, Current));
            // The lever leans towards the hand but feels the detent.
            _angle = Mathf.Lerp(hand, GateFor(Current), 0.35f);
        }

        public void Release() => IsHeld = false;

        /// <summary>Current lever angle (degrees, + = towards D).</summary>
        public float Angle => _angle;

        /// <summary>Shows a remote player's lever (no sound, no events).</summary>
        public void ShowRemote(Gear g, float angle)
        {
            if (g != Current) { Current = g; UpdateLabels(); }
            _angle = angle;
            _lever.localRotation = Quaternion.Euler(_angle, 0, 0);
        }

        /// <summary>Selects a gear directly (keyboard, safety reset).</summary>
        public void Set(Gear g, bool feedback = true)
        {
            if (g == Current) return;
            Current = g;
            UpdateLabels();
            if (feedback) GameAudio.Play(Sfx.GearShift, 1f, g == Gear.Neutral ? 0.9f : g == Gear.Drive ? 1.05f : 0.95f);
            Changed?.Invoke(g);
        }

        /// <summary>Springs back into the gate when let go; poses the lever.</summary>
        public void Tick(float dt)
        {
            if (!IsHeld) _angle = Mathf.MoveTowards(_angle, GateFor(Current), dt * 220f);
            _lever.localRotation = Quaternion.Euler(_angle, 0, 0);
        }

        void UpdateLabels()
        {
            for (int i = 0; i < 3; i++)
            {
                bool on = Order[i] == Current;
                _labels[i].color = on ? (Color)UiPalette.Yellow : UiPalette.Lavender;
                _labels[i].transform.localScale = Vector3.one * (on ? 1.25f : 1f);
            }
        }

        public void Dispose()
        {
            if (Root == null) return;
            foreach (var f in Root.GetComponentsInChildren<MeshFilter>(true)) UiKit.Release(f.sharedMesh);
            UiKit.Release(Root.gameObject);
        }
    }
}
