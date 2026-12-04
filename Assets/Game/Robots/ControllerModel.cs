using ARRB.UI;
using ARRB.Visuals;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARRB.Robots
{
    /// <summary>
    /// A cartoony low-poly Quest Touch controller drawn over the real one, so you can see your hands on the
    /// steering wheel (the wheel is drawn on top of the room and would otherwise hide them).
    /// <list type="bullet">
    /// <item>Laid out like Meta's Touch Plus model in controller-anchor space (head with the buttons on top, handle
    /// going down and back at about 43°), so it sits on the real controller when parented to the controller anchor.</item>
    /// <item>Cream body, violet face, pink A/X and grip, cyan B/Y, yellow thumbstick and trigger.</item>
    /// <item>The trigger, grip, thumbstick and buttons move with your fingers.</item>
    /// <item>Pops in and out (scale), brightens while it holds the wheel.</item>
    /// </list>
    /// Owned by <see cref="SteeringWheel"/>, which decides when it shows.
    /// </summary>
    public sealed class ControllerModel
    {
        public readonly Transform Root;
        public readonly bool Left;
        /// <summary>0 hidden .. 1 fully shown.</summary>
        public float Shown => _show;

        static readonly int TintId = Shader.PropertyToID("_Tint");

        // Layout (right controller, metres, controller-anchor space; the left one mirrors X).
        static readonly Vector3 HeadCenter = new Vector3(-0.006f, 0.003f, 0.003f);
        static readonly Quaternion HeadTilt = Quaternion.Euler(-9f, 0f, 0f);
        const float FaceY = 0.008f;                                                 // top of the face, head space
        static readonly Vector3 HandleTop = new Vector3(-0.008f, -0.004f, -0.006f);
        static readonly Quaternion HandleTilt = Quaternion.Euler(43f, 0f, 0f);      // local up = along the handle
        const float HandleLength = 0.08f;

        static readonly Color32 Body = UiPalette.Cream;
        static readonly Color32 BodyShade = LowPolyMesh.Hex(0xE6DDF5);
        static readonly Color32 Face = UiPalette.Edge;

        readonly Transform _scaler, _trigger, _grip, _stick, _primary, _secondary, _system;
        readonly Vector3 _gripRest, _primaryRest, _secondaryRest, _systemRest;
        readonly MeshRenderer[] _renderers;
        readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        readonly InputAction _triggerIn, _gripIn, _stickIn, _primaryIn, _secondaryIn, _systemIn;
        float _show, _glow = 1f;

        public ControllerModel(bool left, Material material, float scale = 1.08f)
        {
            Left = left;
            float sx = left ? -1f : 1f;
            Vector3 V(Vector3 p) => new Vector3(p.x * sx, p.y, p.z);

            Root = new GameObject(left ? "VirtualController_L" : "VirtualController_R").transform;
            _scaler = new GameObject("Model").transform;
            _scaler.SetParent(Root, false);
            _scaler.localScale = Vector3.one * scale;

            // Body: head + handle.
            var body = new LowPolyMesh();
            Loft(body, V(HeadCenter), HeadTilt, 14,
                new[] { -0.015f, 0.004f, FaceY },
                new[] { new Vector2(0.026f, 0.027f), new Vector2(0.031f, 0.030f), new Vector2(0.027f, 0.026f) },
                new[] { Body, BodyShade }, Body, Face);
            Loft(body, V(HandleTop) - HandleTilt * Vector3.up * HandleLength, HandleTilt, 10,
                new[] { -0.008f, 0f, 0.008f, 0.05f, HandleLength },
                new[] { new Vector2(0.011f, 0.013f), new Vector2(0.016f, 0.019f), new Vector2(0.017f, 0.020f),
                        new Vector2(0.018f, 0.021f), new Vector2(0.018f, 0.021f) },
                new[] { BodyShade, UiPalette.Pink, Body, Body }, UiPalette.Lavender, Body);
            // The rounded "nose" under the front of the head, where the trigger sits and the handle starts.
            Loft(body, V(new Vector3(-0.008f, -0.034f, 0.006f)), Quaternion.identity, 12,
                new[] { 0f, 0.016f, 0.03f },
                new[] { new Vector2(0.014f, 0.016f), new Vector2(0.02f, 0.022f), new Vector2(0.024f, 0.025f) },
                new[] { Body, Body }, Body, Body);
            Part("Body", _scaler, body.ToMesh("ControllerBody"), material);

            Transform head = new GameObject("Head").transform;
            head.SetParent(_scaler, false);
            head.localPosition = V(HeadCenter);
            head.localRotation = HeadTilt;
            Vector3 OnFace(Vector3 rightSpace)
            {
                var l = Quaternion.Inverse(HeadTilt) * (V(rightSpace) - V(HeadCenter));
                l.y = FaceY;
                return l;
            }

            // Thumbstick: shaft + yellow cap; the transform tilts with the stick.
            var stick = new LowPolyMesh();
            stick.Prism(new Vector3(0, 0.003f, 0), Quaternion.identity, 0.0028f, 0.006f, 6, UiPalette.Ink, UiPalette.Ink);
            stick.Prism(new Vector3(0, 0.0075f, 0), Quaternion.identity, 0.0088f, 0.0035f, 10,
                UiPalette.Shade(UiPalette.Yellow, 0.8f), UiPalette.Yellow);
            _stick = Part("Thumbstick", head, stick.ToMesh("ControllerStick"), material);
            _stick.localPosition = OnFace(new Vector3(0.006f, 0f, 0.0089f));

            // Face buttons: A/X (pink) and B/Y (cyan); the small system/menu button.
            _primary = Part(left ? "ButtonX" : "ButtonA", head, Button(0.0056f, UiPalette.Pink), material);
            _primary.localPosition = _primaryRest = OnFace(new Vector3(-0.0049f, 0f, -0.0097f));
            _secondary = Part(left ? "ButtonY" : "ButtonB", head, Button(0.0056f, UiPalette.Cyan), material);
            _secondary.localPosition = _secondaryRest = OnFace(new Vector3(-0.0154f, 0f, 0.0028f));
            _system = Part(left ? "ButtonMenu" : "ButtonSystem", head, Button(0.0036f, UiPalette.Lavender), material);
            _system.localPosition = _systemRest = OnFace(new Vector3(0.0114f, 0f, -0.0109f));

            // Index trigger under the front of the head: a curved yellow paddle that swings back when pulled.
            var trig = new LowPolyMesh();
            trig.Box(new Vector3(0, -0.007f, 0.006f), new Vector3(0.013f, 0.013f, 0.008f), UiPalette.Yellow);
            trig.Box(new Vector3(0, -0.017f, 0.004f), new Vector3(0.012f, 0.012f, 0.0075f), UiPalette.Yellow, Quaternion.Euler(22f, 0, 0));
            _trigger = Part("Trigger", _scaler, trig.ToMesh("ControllerTrigger"), material);
            _trigger.localPosition = V(new Vector3(-0.0157f, -0.0014f, 0.0243f));

            // Grip button on the front-inner side of the handle (middle finger): pink like the wheel's grips.
            var grip = new LowPolyMesh();
            grip.Box(Vector3.zero, new Vector3(0.012f, 0.03f, 0.008f), UiPalette.Pink);
            _grip = Part("Grip", _scaler, grip.ToMesh("ControllerGrip"), material);
            Vector3 front = HandleTilt * Vector3.forward;
            Vector3 onHandle = HandleTop - HandleTilt * Vector3.up * 0.03f + front * 0.018f + new Vector3(-0.008f, 0, 0);
            _grip.localPosition = _gripRest = V(onHandle);
            _grip.localRotation = HandleTilt;

            _renderers = Root.GetComponentsInChildren<MeshRenderer>();
            Root.localScale = Vector3.one * 0.001f;
            Root.gameObject.SetActive(false);

            string hand = left ? "{LeftHand}" : "{RightHand}";
            _triggerIn = Axis($"<XRController>{hand}/trigger");
            _gripIn = Axis($"<XRController>{hand}/grip");
            _stickIn = new InputAction(type: InputActionType.Value, expectedControlType: "Vector2");
            _stickIn.AddBinding($"<XRController>{hand}/thumbstick");
            _stickIn.AddBinding($"<XRController>{hand}/primary2DAxis");
            _primaryIn = Axis($"<XRController>{hand}/primaryButton");
            _secondaryIn = Axis($"<XRController>{hand}/secondaryButton");
            _systemIn = left ? Axis($"<XRController>{hand}/menuButton") : null;
            foreach (var a in Actions()) a?.Enable();
        }

        InputAction[] Actions() => new[] { _triggerIn, _gripIn, _stickIn, _primaryIn, _secondaryIn, _systemIn };

        static InputAction Axis(string binding)
        {
            var a = new InputAction(type: InputActionType.Value, expectedControlType: "Axis");
            a.AddBinding(binding);
            return a;
        }

        static Mesh Button(float radius, Color32 col)
        {
            var m = new LowPolyMesh();
            m.Prism(new Vector3(0, 0.0012f, 0), Quaternion.identity, radius, 0.004f, 10, UiPalette.Shade(col, 0.75f), col);
            return m.ToMesh("ControllerButton");
        }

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

        /// <summary>
        /// Rings of ellipses stacked along <paramref name="frame"/>'s up axis (at heights <paramref name="heights"/> from
        /// <paramref name="origin"/>), joined by quads; capped at both ends.
        /// </summary>
        static void Loft(LowPolyMesh m, Vector3 origin, Quaternion frame, int sides, float[] heights, Vector2[] radii,
            Color32[] bandColors, Color32 startCap, Color32 endCap)
        {
            int n = heights.Length;
            var rings = new Vector3[n][];
            for (int r = 0; r < n; r++)
            {
                rings[r] = new Vector3[sides];
                for (int i = 0; i < sides; i++)
                {
                    float a = (i + 0.5f) * Mathf.PI * 2f / sides;
                    rings[r][i] = origin + frame * new Vector3(Mathf.Cos(a) * radii[r].x, heights[r], Mathf.Sin(a) * radii[r].y);
                }
            }
            Vector3 axis = frame * Vector3.up;
            for (int r = 0; r < n - 1; r++)
            {
                var col = bandColors[Mathf.Min(r, bandColors.Length - 1)];
                Vector3 inside = origin + axis * ((heights[r] + heights[r + 1]) * 0.5f);
                for (int i = 0; i < sides; i++)
                {
                    int j = (i + 1) % sides;
                    m.Quad(rings[r][i], rings[r][j], rings[r + 1][j], rings[r + 1][i], col, inside);
                }
            }
            Vector3 c0 = origin + axis * heights[0], c1 = origin + axis * heights[n - 1];
            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;
                m.Tri(c0, rings[0][i], rings[0][j], startCap, c0 + axis * 0.01f);
                m.Tri(c1, rings[n - 1][i], rings[n - 1][j], endCap, c1 - axis * 0.01f);
            }
        }

        /// <summary>Rides on the real controller: parented to its tracking anchor.</summary>
        public void Attach(Transform anchor)
        {
            if (anchor == null || Root.parent == anchor) return;
            Root.SetParent(anchor, false);
            Root.localPosition = Vector3.zero;
            Root.localRotation = Quaternion.identity;
        }

        /// <summary>Animates showing/hiding, the glow while holding and the moving parts.</summary>
        public void Tick(bool want, bool holding, float dt)
        {
            if (!TickShow(want, dt)) return;
            Animate(_triggerIn.ReadValue<float>(), _gripIn.ReadValue<float>(), _stickIn.ReadValue<Vector2>(),
                _primaryIn.ReadValue<float>() > 0.5f, _secondaryIn.ReadValue<float>() > 0.5f,
                _systemIn != null && _systemIn.ReadValue<float>() > 0.5f);
            TickGlow(holding, dt);
        }

        /// <summary>Another player's controller: same show/hide and glow, fingers from the values they sent.</summary>
        public void TickRemote(bool want, bool holding, float dt, float trigger, float grip)
        {
            if (!TickShow(want, dt)) return;
            Animate(trigger, grip, Vector2.zero, false, false, false);
            TickGlow(holding, dt);
        }

        bool TickShow(bool want, float dt)
        {
            _show = Mathf.MoveTowards(_show, want ? 1f : 0f, dt / (want ? 0.22f : 0.15f));
            bool active = _show > 0f;
            if (Root.gameObject.activeSelf != active) Root.gameObject.SetActive(active);
            if (!active) return false;
            Root.localScale = Vector3.one * Mathf.Max(0.001f, want ? UiKit.EaseOutBack(_show) : _show);
            return true;
        }

        void TickGlow(bool holding, float dt)
        {
            float glow = holding ? 1.2f : 1f;
            _glow = Mathf.MoveTowards(_glow, glow, dt * 3f);
            _block.SetColor(TintId, new Color(_glow, _glow, _glow, 1f));
            foreach (var r in _renderers) r.SetPropertyBlock(_block);
        }

        /// <summary>Poses the moving parts (also used by the Editor previews).</summary>
        public void Animate(float trigger, float grip, Vector2 stick, bool primary, bool secondary, bool system)
        {
            _trigger.localRotation = Quaternion.Euler(Mathf.Clamp01(trigger) * 22f, 0, 0);
            _grip.localPosition = _gripRest - _grip.localRotation * Vector3.forward * (Mathf.Clamp01(grip) * 0.003f);
            _stick.localRotation = Quaternion.Euler(stick.y * 18f, 0, -stick.x * 18f);
            _primary.localPosition = _primaryRest + Vector3.down * (primary ? 0.002f : 0f);
            _secondary.localPosition = _secondaryRest + Vector3.down * (secondary ? 0.002f : 0f);
            _system.localPosition = _systemRest + Vector3.down * (system ? 0.0015f : 0f);
        }

        /// <summary>Shows it at once (Editor previews).</summary>
        public void Snap()
        {
            _show = 1f;
            Root.gameObject.SetActive(true);
            Root.localScale = Vector3.one;
        }

        public void Dispose()
        {
            foreach (var a in Actions()) a?.Dispose();
            if (Root == null) return;
            foreach (var f in Root.GetComponentsInChildren<MeshFilter>()) UiKit.Release(f.sharedMesh);
            UiKit.Release(Root.gameObject);
        }
    }
}
