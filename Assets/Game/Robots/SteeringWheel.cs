using ARRB.Audio;
using ARRB.Tracking;
using ARRB.Visuals;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace ARRB.Robots
{
    /// <summary>
    /// A cartoony low-poly steering wheel floating in front of you while you drive. Reach out, squeeze the grip
    /// on either or both controllers near the rim, and turn it like a real wheel: the hands' angle around the hub
    /// turns it, up to the lock (90°), which is full steering. Let go and it springs back to the centre.
    ///
    /// The wheel sits about 45 cm ahead and 30 cm below your eyes, tilted like a car's, and glides back in front of
    /// you if you turn or walk away (never while you hold it). It shows only while you have a robot and the menu is
    /// closed. Its hub takes your robot's team colour. It is never hidden by real-world occlusion (your own hands
    /// would otherwise cut it). While nobody holds it, the thumbstick still steers (<see cref="RobotDriver"/>).
    ///
    /// Because the wheel is drawn over the room, it would hide your real controllers. So a cartoon copy of each
    /// controller (<see cref="ControllerModel"/>) appears on it when it comes near the wheel or holds it.
    ///
    /// To its right stands the gear lever (<see cref="GearShifter"/>): grab it with a grip and push it to D, N or R.
    /// It is the throttle; the wheel only steers. To its left is the ignition (<see cref="IgnitionKey"/>): twist the
    /// key to start your kart (ready in the lobby, motors on in the race). <see cref="SwapSides"/> mirrors the two
    /// (Settings > Controls).
    /// </summary>
    public sealed class SteeringWheel : MonoBehaviour
    {
        [SerializeField] RobotDriver driver;
        [SerializeField] RobotTracker tracker;
        [SerializeField] Material toonMaterial;

        [Header("Placement")]
        [SerializeField] float forward = 0.45f;
        [SerializeField] float below = 0.30f;
        [SerializeField, Range(0f, 60f)] float tilt = 30f;
        [SerializeField] float followAngle = 45f;

        [Header("Feel")]
        [Tooltip("Wheel angle (degrees) that gives full steering; the wheel stops there.")]
        [SerializeField] float lockDegrees = 90f;
        [SerializeField] float radius = 0.17f;
        [Tooltip("How far from the rim (metres) a grip still grabs it.")]
        [SerializeField] float grabReach = 0.09f;
        [SerializeField] float returnStiffness = 140f;
        [SerializeField] float returnDamping = 15f;

        [Header("Gear lever")]
        [Tooltip("Where the lever stands, from the wheel's centre: right, up, forward (metres, level with the floor).")]
        [SerializeField] Vector3 shifterOffset = new Vector3(0.30f, -0.12f, 0.03f);

        [Header("Ignition key")]
        [Tooltip("Where the key's dash pod sits, from the wheel's centre: right (negative = left), up, forward (metres).")]
        [SerializeField] Vector3 keyOffset = new Vector3(-0.29f, -0.05f, 0.06f);
        [Tooltip("The pod's face tips up by this much and turns towards you by this much (degrees).")]
        [SerializeField] Vector2 keyFacing = new Vector2(25f, 25f);

        [Header("Virtual controllers")]
        [Tooltip("Show cartoon controllers over the real ones when they come this close to the grab zone (metres).")]
        [SerializeField] float controllerShowReach = 0.12f;
        [Tooltip("Show them the whole time the wheel is up, not just near it.")]
        [SerializeField] bool controllersAlways = false;
        [SerializeField] float controllerScale = 1.08f;

        public const float DesignRadius = 0.17f;

        /// <summary>True while at least one hand holds the wheel.</summary>
        public static bool IsHeld => _instance != null && _instance.isActiveAndEnabled && _instance._held > 0;
        /// <summary>-1 (full left) .. +1 (full right).</summary>
        public static float Steer => _instance != null ? _instance._steer : 0f;
        /// <summary>The gear lever's position (Neutral while the wheel is hidden).</summary>
        public static Gear CurrentGear => _instance != null && _instance._shifter != null ? _instance._shifter.Current : Gear.Neutral;
        /// <summary>True while a hand holds the gear lever.</summary>
        public static bool ShifterHeld => _instance != null && _instance._shifter != null && _instance._shifter.IsHeld;

        /// <summary>True while the ignition key is turned to ON.</summary>
        public static bool KeyOn => _instance != null && _instance._key != null && _instance._key.On;
        /// <summary>True while a hand holds the ignition key.</summary>
        public static bool KeyHeld => _instance != null && _instance._key != null && _instance._key.IsHeld;

        /// <summary>
        /// Everything another headset needs to draw this player's driving rig: the wheel's pose and turn, the lever,
        /// the key and both controllers (world space; the session converts it to arena coordinates and back).
        /// </summary>
        public struct RigSnapshot
        {
            public bool WheelShown;
            public Vector3 BasePos;
            public Quaternion BaseRot;
            public float Show, WheelAngle, LeverAngle, KeyAngle;
            public Gear Gear;
            public bool KeyOn, Swap;
            public int RobotId;
            public bool LeftValid, RightValid, LeftHolding, RightHolding;
            public Vector3 LeftPos, RightPos;
            public Quaternion LeftRot, RightRot;
            public float LeftTrigger, LeftGrip, RightTrigger, RightGrip;
        }

        /// <summary>This player's rig right now. False when there's no wheel component.</summary>
        public static bool TryGetSnapshot(out RigSnapshot s)
        {
            s = default;
            var w = _instance;
            if (w == null || w._base == null) return false;
            s.WheelShown = w._base.gameObject.activeSelf;
            s.BasePos = w._base.position;
            s.BaseRot = w._base.rotation;
            s.Show = w._base.gameObject.activeSelf ? w._base.localScale.x : 0f;
            s.WheelAngle = w._angle;
            s.Gear = w._shifter.Current;
            s.LeverAngle = w._shifter.Angle;
            s.KeyOn = w._key.On;
            s.KeyAngle = w._key.Angle;
            s.Swap = SwapSides;
            s.RobotId = w.driver != null ? w.driver.RobotId : -1;
            w.FillHand(w._left, out s.LeftValid, out s.LeftPos, out s.LeftRot, out s.LeftTrigger, out s.LeftGrip, out s.LeftHolding);
            w.FillHand(w._right, out s.RightValid, out s.RightPos, out s.RightRot, out s.RightTrigger, out s.RightGrip, out s.RightHolding);
            return true;
        }

        void FillHand(Hand h, out bool valid, out Vector3 pos, out Quaternion rot, out float trigger, out float grip, out bool holding)
        {
            var device = h.Node == XRNode.LeftHand ? UnityEngine.InputSystem.XR.XRController.leftHand : UnityEngine.InputSystem.XR.XRController.rightHand;
            valid = h.Anchor != null && device != null && device.added;
            pos = valid ? h.Anchor.position : Vector3.zero;
            rot = valid ? h.Anchor.rotation : Quaternion.identity;
            trigger = h.Trigger.ReadValue<float>();
            grip = h.GripValue.ReadValue<float>();
            holding = h.Holding || h.OnShifter || h.OnKey;
        }

        /// <summary>The always-on-top material the rig is drawn with (remote players' rigs share it).</summary>
        public static Material RigMaterial => _instance != null ? _instance._material : null;
        /// <summary>Wheel mesh scale (rim radius over the design radius).</summary>
        public static float WheelScale => _instance != null ? _instance.radius / DesignRadius : 1f;

        /// <summary>Places a lever and a key on a wheel base the way this game lays them out (also for remote rigs).</summary>
        public static void LayoutParts(Transform shifterRoot, Transform keyRoot, bool swap)
        {
            var w = _instance;
            float tilt = w != null ? w.tilt : 30f;
            Vector3 lever = w != null ? w.shifterOffset : new Vector3(0.30f, -0.12f, 0.03f);
            Vector3 key = w != null ? w.keyOffset : new Vector3(-0.29f, -0.05f, 0.06f);
            Vector2 facing = w != null ? w.keyFacing : new Vector2(25f, 25f);
            if (swap) { lever.x = -lever.x; key.x = -key.x; }
            var untilt = Quaternion.Euler(-tilt, 0, 0);   // the base is tilted with the wheel; offsets are level
            shifterRoot.localPosition = untilt * lever;
            shifterRoot.localRotation = untilt;
            // The pod's face looks back at the driver: tipped up, and turned in towards the middle.
            keyRoot.localPosition = untilt * key;
            keyRoot.localRotation = untilt * Quaternion.Euler(facing.x, key.x < 0f ? -facing.y : facing.y, 0f);
        }

        /// <summary>Set by the driver while the game waits for the key to be turned: the key flashes a "turn me" hint.</summary>
        public static bool KeyHint
        {
            set { if (_instance != null && _instance._key != null) _instance._key.Hint = value; }
        }

        /// <summary>Returns true once for each turn of the key by hand, with the position it was turned to.</summary>
        public static bool ConsumeKeyTurn(out bool on)
        {
            on = false;
            if (_instance == null || !_instance._pendingKey.HasValue) return false;
            on = _instance._pendingKey.Value;
            _instance._pendingKey = null;
            return true;
        }

        /// <summary>Puts the key where the game says the engine is (quietly; e.g. after an e-stop or back to the lobby).</summary>
        public static void SetKey(bool on, bool feedback = false)
        {
            if (_instance != null && _instance._key != null && !_instance._key.IsHeld) _instance._key.Set(on, feedback);
        }

        const string SwapPref = "ARRB.Controls.SwapSides";
        /// <summary>Key on the right and lever on the left instead of the other way round. Remembered.</summary>
        public static bool SwapSides
        {
            get => PlayerPrefs.GetInt(SwapPref, 0) == 1;
            set
            {
                PlayerPrefs.SetInt(SwapPref, value ? 1 : 0);
                PlayerPrefs.Save();
                if (_instance != null) _instance.ApplyLayout();
            }
        }

        /// <summary>Selects a gear without the lever (keyboard in the Editor).</summary>
        public static void SetGear(Gear g)
        {
            if (_instance != null && _instance._shifter != null && _instance._base.gameObject.activeSelf) _instance._shifter.Set(g);
        }

        static SteeringWheel _instance;

        static readonly int TintId = Shader.PropertyToID("_Tint");
        static readonly int OcclusionStrengthId = Shader.PropertyToID("_OcclusionStrength");

        sealed class Hand
        {
            public XRNode Node;
            public string[] AnchorNames;
            public Transform Anchor;
            public InputAction Grip, Trigger, GripValue;
            public bool Holding;
            public bool OnShifter;
            public bool OnKey;
            public float LastAngle;
            public ControllerModel Model;
        }

        Hand _left, _right;
        GearShifter _shifter;
        IgnitionKey _key;
        bool? _pendingKey;
        Transform _base, _wheel;
        MeshRenderer _renderer;
        MeshFilter _filter;
        Material _material;
        MaterialPropertyBlock _block;
        float _angle, _velocity, _steer, _show;
        int _held;
        bool _placed, _following, _atLock;
        int _hubRobot = -2;

        void Awake()
        {
            _instance = this;
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
            if (tracker == null) tracker = FindFirstObjectByType<RobotTracker>();
            _left = MakeHand(XRNode.LeftHand, "{LeftHand}", "LeftControllerAnchor", "LeftHandAnchor");
            _right = MakeHand(XRNode.RightHand, "{RightHand}", "RightControllerAnchor", "RightHandAnchor");
            _block = new MaterialPropertyBlock();
            Build();
            _shifter = new GearShifter(_material);
            _shifter.Root.SetParent(_base, false);
            _key = new IgnitionKey(_material);
            _key.Root.SetParent(_base, false);
            _key.Turned += on =>
            {
                _pendingKey = on;
                if (_left.OnKey) Haptic(_left.Node, on ? 0.7f : 0.4f, on ? 0.12f : 0.05f);
                if (_right.OnKey) Haptic(_right.Node, on ? 0.7f : 0.4f, on ? 0.12f : 0.05f);
            };
            ApplyLayout();
            _shifter.Changed += _ =>
            {
                if (_left.OnShifter) Haptic(_left.Node, 0.45f, 0.04f);
                if (_right.OnShifter) Haptic(_right.Node, 0.45f, 0.04f);
            };
            _left.Model = new ControllerModel(true, _material, controllerScale);
            _right.Model = new ControllerModel(false, _material, controllerScale);
        }

        /// <summary>Lever right and key left, or mirrored (<see cref="SwapSides"/>). Offsets are in the level frame.</summary>
        void ApplyLayout()
        {
            if (_shifter != null && _key != null) LayoutParts(_shifter.Root, _key.Root, SwapSides);
        }

        static Hand MakeHand(XRNode node, string usage, params string[] anchors)
        {
            var grip = new InputAction(type: InputActionType.Button);
            grip.AddBinding($"<XRController>{usage}/gripPressed");
            var trigger = new InputAction(type: InputActionType.Value, expectedControlType: "Axis");
            trigger.AddBinding($"<XRController>{usage}/trigger");
            var gripValue = new InputAction(type: InputActionType.Value, expectedControlType: "Axis");
            gripValue.AddBinding($"<XRController>{usage}/grip");
            return new Hand { Node = node, AnchorNames = anchors, Grip = grip, Trigger = trigger, GripValue = gripValue };
        }

        void OnEnable()
        {
            foreach (var h in new[] { _left, _right }) { h.Grip.Enable(); h.Trigger.Enable(); h.GripValue.Enable(); }
        }

        void OnDisable()
        {
            foreach (var h in new[] { _left, _right }) { h.Grip.Disable(); h.Trigger.Disable(); h.GripValue.Disable(); }
            Release(_left);
            Release(_right);
        }

        void OnDestroy()
        {
            if (_instance == this) _instance = null;
            foreach (var h in new[] { _left, _right }) { h.Grip.Dispose(); h.Trigger.Dispose(); h.GripValue.Dispose(); }
            _left.Model?.Dispose();
            _right.Model?.Dispose();
            _shifter?.Dispose();
            _key?.Dispose();
            if (_material != null) Destroy(_material);
            if (_base != null) Destroy(_base.gameObject);
        }

        void Build()
        {
            _base = new GameObject("SteeringWheel").transform;
            _wheel = new GameObject("Wheel").transform;
            _wheel.SetParent(_base, false);
            _filter = _wheel.gameObject.AddComponent<MeshFilter>();
            _renderer = _wheel.gameObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (toonMaterial != null)
            {
                _material = new Material(toonMaterial) { name = "SteeringWheel (always on top of the room)" };
                _material.SetFloat(OcclusionStrengthId, 0f);
                _renderer.sharedMaterial = _material;
            }
            float s = radius / DesignRadius;
            _wheel.localScale = Vector3.one * s;
            _filter.sharedMesh = BuildMesh(LowPolyMesh.Hex(0x7FE7FF));
            _base.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------ mesh
        static readonly Color32 Rim = LowPolyMesh.Hex(0x5B3FD6);
        static readonly Color32 GripCol = LowPolyMesh.Hex(0xFF4F8B);
        static readonly Color32 Marker = LowPolyMesh.Hex(0xFFD23F);
        static readonly Color32 Spoke = LowPolyMesh.Hex(0xC9C3FF);
        static readonly Color32 Dark = LowPolyMesh.Hex(0x2A2650);

        /// <summary>
        /// Wheel in design units (rim radius 0.17 m) in the local XY plane, facing the driver at local -Z, 12 o'clock
        /// at +Y: violet rim with pink grips at 9 and 3 o'clock and a yellow top marker, three spokes, a hub in the
        /// team colour with a yellow horn cap, and a short steering column going away from the driver.
        /// </summary>
        public static Mesh BuildMesh(Color32 hub)
        {
            var m = new LowPolyMesh();
            const int segments = 24;
            m.Torus(Vector3.zero, Quaternion.identity, DesignRadius, 0.021f, segments, 6, i =>
            {
                float deg = (i + 0.5f) * 360f / segments;
                if (deg < 15f || deg > 345f) return Marker;                         // 12 o'clock
                if (Mathf.Abs(deg - 90f) < 35f || Mathf.Abs(deg - 270f) < 35f) return GripCol;
                return Rim;
            });
            // Spokes: 3, 9 and 6 o'clock.
            float len = DesignRadius - 0.045f;
            m.Box(new Vector3(0.045f + len * 0.5f, 0, 0.004f), new Vector3(len, 0.026f, 0.014f), Spoke);
            m.Box(new Vector3(-0.045f - len * 0.5f, 0, 0.004f), new Vector3(len, 0.026f, 0.014f), Spoke);
            m.Box(new Vector3(0, -0.045f - len * 0.5f, 0.004f), new Vector3(0.026f, len, 0.014f), Spoke);
            // Hub (team colour) with a horn cap facing the driver, and the steering column behind.
            var axisZ = Quaternion.Euler(90f, 0, 0);
            m.Prism(new Vector3(0, 0, 0.004f), axisZ, 0.052f, 0.034f, 8, hub, hub);
            m.Prism(new Vector3(0, 0, -0.016f), axisZ, 0.030f, 0.012f, 8, Marker, Marker);
            m.Prism(new Vector3(0, 0, 0.07f), axisZ, 0.018f, 0.11f, 6, Dark, Dark);
            return m.ToMesh("SteeringWheel");
        }

        // ------------------------------------------------------------ update
        void LateUpdate()
        {
            float dt = Mathf.Max(Time.unscaledDeltaTime, 1e-4f);
            FindAnchor(_left);
            FindAnchor(_right);
            bool want = driver != null && driver.HasRobot && !InputFocus.BlocksGameInput && Camera.main != null;
            _show = Mathf.MoveTowards(_show, want ? 1f : 0f, dt * 5f);
            if (_show <= 0f)
            {
                if (_base.gameObject.activeSelf)
                {
                    _base.gameObject.SetActive(false);
                    Release(_left);
                    Release(_right);
                    _shifter.Set(Gear.Neutral, feedback: false);   // never come back still in gear
                    _placed = false;
                }
                _angle = _velocity = _steer = 0f;
                TickControllers(false, dt);
                return;
            }
            if (!_base.gameObject.activeSelf) _base.gameObject.SetActive(true);

            Follow(Camera.main.transform);
            UpdateHand(_left);
            UpdateHand(_right);
            _held = (_left.Holding ? 1 : 0) + (_right.Holding ? 1 : 0);

            if (_held == 0)
            {
                // Spring back to the centre (slightly underdamped: a cartoon wobble).
                _velocity += (-returnStiffness * _angle - returnDamping * _velocity) * dt;
                _angle += _velocity * dt;
            }
            else _velocity = 0f;
            _angle = Mathf.Clamp(_angle, -lockDegrees, lockDegrees);
            bool atLock = _held > 0 && Mathf.Abs(_angle) >= lockDegrees - 0.5f;
            if (atLock && !_atLock) { Haptic(0.35f, 0.06f); GameAudio.Play(Sfx.WheelLock, 0.8f); }
            _atLock = atLock;
            _steer = Mathf.Clamp(_angle / lockDegrees, -1f, 1f);

            // Clockwise (to the right) as the driver sees it = negative rotation about the wheel's Z.
            _wheel.localRotation = Quaternion.Euler(0, 0, -_angle);
            float pop = 1f + Mathf.Sin(_show * Mathf.PI) * 0.12f;                    // pop in / out
            _base.localScale = Vector3.one * Mathf.Max(0.001f, _show * pop);

            _shifter.Tick(dt);
            _key.Tick(dt);
            UpdateLook();
            TickControllers(want, dt);
        }

        void TickControllers(bool wheelUp, float dt)
        {
            TickController(_left, UnityEngine.InputSystem.XR.XRController.leftHand, wheelUp, dt);
            TickController(_right, UnityEngine.InputSystem.XR.XRController.rightHand, wheelUp, dt);
        }

        void TickController(Hand h, UnityEngine.InputSystem.XR.XRController device, bool wheelUp, float dt)
        {
            if (h.Model == null) return;
            if (h.Anchor != null) h.Model.Attach(h.Anchor);
            bool want = wheelUp && h.Anchor != null && device != null && device.added
                        && (h.Holding || h.OnShifter || h.OnKey || controllersAlways || NearRim(h, controllerShowReach)
                            || _shifter.InReach(h.Anchor.position, controllerShowReach * 0.6f)
                            || _key.InReach(h.Anchor.position, controllerShowReach * 0.6f));
            h.Model.Tick(want, h.Holding || h.OnShifter || h.OnKey, dt);
        }

        void Follow(Transform head)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(head.up, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) return;
            fwd.Normalize();
            Vector3 targetPos = head.position + fwd * forward + Vector3.down * below;
            Quaternion targetRot = Quaternion.LookRotation(fwd) * Quaternion.Euler(tilt, 0, 0);
            if (!_placed) { _base.SetPositionAndRotation(targetPos, targetRot); _placed = true; return; }
            if (_held > 0) { _following = false; return; }   // never move it out of your hands

            Vector3 toWheel = Vector3.ProjectOnPlane(_base.position - head.position, Vector3.up);
            float angle = toWheel.sqrMagnitude > 1e-4f ? Vector3.Angle(fwd, toWheel) : 180f;
            float drift = Vector3.Distance(_base.position, targetPos);
            if (!_following && (angle > followAngle || drift > 0.25f)) _following = true;
            if (_following)
            {
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 5f);
                _base.SetPositionAndRotation(Vector3.Lerp(_base.position, targetPos, k), Quaternion.Slerp(_base.rotation, targetRot, k));
                if (drift < 0.01f) _following = false;
            }
        }

        float _nextAnchorSearch;

        void FindAnchor(Hand h)
        {
            if (h.Anchor != null || Time.unscaledTime < _nextAnchorSearch) return;
            foreach (var n in h.AnchorNames)
            {
                var go = GameObject.Find(n);
                if (go != null) { h.Anchor = go.transform; return; }
            }
            if (h == _right) _nextAnchorSearch = Time.unscaledTime + 1f;   // not in this scene: don't search every frame
        }

        void UpdateHand(Hand h)
        {
            if (h.Anchor == null) return;

            var other = h == _left ? _right : _left;

            // The ignition key: grabbed when the grip closes on it; the wrist's twist turns it.
            if (!h.Holding && !h.OnShifter && !h.OnKey && h.Grip.WasPressedThisFrame() && _key.InReach(h.Anchor.position)
                && !other.OnKey)
            {
                h.OnKey = true;
                _key.Grab(h.Anchor.rotation);
                Haptic(h.Node, 0.35f, 0.03f);
            }
            if (h.OnKey)
            {
                if (!h.Grip.IsPressed()) { Release(h); return; }
                _key.Hold(h.Anchor.rotation);
                return;
            }

            // The gear lever: grabbed when the grip closes near its knob, held until the grip opens.
            if (!h.Holding && !h.OnShifter && h.Grip.WasPressedThisFrame() && _shifter.InReach(h.Anchor.position)
                && !other.OnShifter)
            {
                h.OnShifter = true;
                _shifter.Grab();
                Haptic(h.Node, 0.4f, 0.04f);
                GameAudio.Play(Sfx.WheelGrab, 0.8f, 1.15f);
            }
            if (h.OnShifter)
            {
                if (!h.Grip.IsPressed()) { Release(h); return; }
                _shifter.Hold(h.Anchor.position);
                return;
            }

            // Hand position in the (non-rotating) wheel frame, scaled to metres.
            Vector3 p = _base.InverseTransformPoint(h.Anchor.position) * _base.lossyScale.x;
            float r = new Vector2(p.x, p.y).magnitude;
            float handAngle = Mathf.Atan2(p.x, p.y) * Mathf.Rad2Deg;                // clockwise from 12 o'clock
            bool inReach = Mathf.Abs(p.z) < 0.12f && r > radius * 0.35f && r < radius + grabReach;

            if (!h.Holding && h.Grip.WasPressedThisFrame() && inReach)
            {
                h.Holding = true;
                h.LastAngle = handAngle;
                Haptic(h.Node, 0.5f, 0.05f);
                GameAudio.Play(Sfx.WheelGrab, 1f, Random.Range(0.95f, 1.05f));
            }
            if (h.Holding && (!h.Grip.IsPressed() || r > radius + 0.25f || Mathf.Abs(p.z) > 0.3f))
            {
                Release(h);
                return;
            }
            if (!h.Holding) return;

            // Two hands: each contributes half of its turn, so the wheel follows their average.
            float delta = Mathf.DeltaAngle(h.LastAngle, handAngle);
            h.LastAngle = handAngle;
            if (r > radius * 0.2f) _angle += delta / Mathf.Max(1, (_left.Holding ? 1 : 0) + (_right.Holding ? 1 : 0));
        }

        void Release(Hand h)
        {
            if (h != null && h.OnKey)
            {
                h.OnKey = false;
                _key?.Release();
                Haptic(h.Node, 0.2f, 0.03f);
            }
            if (h != null && h.OnShifter)
            {
                h.OnShifter = false;
                _shifter?.Release();
                Haptic(h.Node, 0.2f, 0.03f);
            }
            if (h == null || !h.Holding) return;
            h.Holding = false;
            Haptic(h.Node, 0.2f, 0.03f);
            if (isActiveAndEnabled) GameAudio.Play(Sfx.WheelRelease);
        }

        void UpdateLook()
        {
            if (_renderer == null) return;
            // Hub takes the team colour of the robot you drive.
            int robot = driver != null ? driver.RobotId : -1;
            if (robot != _hubRobot)
            {
                _hubRobot = robot;
                Color32 hub = LowPolyMesh.Hex(0x7FE7FF);
                if (tracker != null)
                    foreach (var b in tracker.Bindings)
                        if (b.RobotId == robot) { hub = b.Color; break; }
                var old = _filter.sharedMesh;
                _filter.sharedMesh = BuildMesh(hub);
                if (old != null) Destroy(old);
            }
            // Brighten while held, a little when a hand is close enough to grab.
            bool near = NearRim(_left, 0f) || NearRim(_right, 0f);
            float glow = _held > 0 ? 1.25f : near ? 1.12f : 1f;
            _block.SetColor(TintId, new Color(glow, glow, glow, 1f));
            _renderer.SetPropertyBlock(_block);
        }

        /// <summary>Within grab range of the rim, widened by <paramref name="extra"/> metres in every direction.</summary>
        bool NearRim(Hand h, float extra)
        {
            if (h.Anchor == null || !_base.gameObject.activeSelf) return false;
            Vector3 p = _base.InverseTransformPoint(h.Anchor.position) * _base.lossyScale.x;
            float r = new Vector2(p.x, p.y).magnitude;
            return Mathf.Abs(p.z) < 0.12f + extra && r > radius * 0.35f - extra && r < radius + grabReach + extra;
        }

        void Haptic(float amplitude, float duration)
        {
            if (_left.Holding) Haptic(_left.Node, amplitude, duration);
            if (_right.Holding) Haptic(_right.Node, amplitude, duration);
        }

        static void Haptic(XRNode node, float amplitude, float duration)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid) device.SendHapticImpulse(0u, amplitude, duration);
        }
    }
}
