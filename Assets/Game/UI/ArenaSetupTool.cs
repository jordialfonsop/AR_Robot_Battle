using System;
using ARRB.Audio;
using ARRB.Networking;
using ARRB.Tracking;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARRB.UI
{
    /// <summary>
    /// Lets the host place the play area by hand, on any flat surface (floor, table...), without the marker:
    ///   right trigger (hold) = drag the arena · right stick X = rotate
    ///   right grip (hold) + touch the surface = set the surface height and centre - only if no marker set it:
    ///   once the arena marker has measured the surface, its height is fixed (move, rotate and resize only)
    ///   left stick X / Y = width / depth · A = confirm · B = cancel
    /// Keyboard (Editor): I/J/K/L move · U/O rotate · [ ] width · - = depth · Enter confirm · Backspace cancel.
    /// Starts from the current arena (or the headset's floor 1.2 m ahead).
    /// Confirming applies the pose to the <see cref="ArenaFrame"/> (which the host then shares as a spatial anchor)
    /// and the size to every player through <see cref="NetSessionState"/>.
    /// </summary>
    public sealed class ArenaSetupTool : MonoBehaviour
    {
        [SerializeField] ArenaFrame arena;
        [SerializeField] Material lineMaterial;
        [SerializeField] TMP_Text label;
        [SerializeField] Color color = new Color(1f, 0.85f, 0.2f, 0.9f);
        [Tooltip("Sanity limits only: resizing is proportional, so any size in between is quick to reach.")]
        [SerializeField] Vector2 minSize = new Vector2(0.1f, 0.1f);
        [SerializeField] Vector2 maxSize = new Vector2(100f, 100f);
        [Tooltip("Full stick doubles (or halves) the size this many times per second.")]
        [SerializeField] float resizeDoublingsPerSecond = 1f;
        [Tooltip("Height of the controller's tracked point above the surface when it rests on it (Touch Plus lying flat).")]
        [SerializeField] float controllerRestHeight = 0.03f;

        public bool IsActive { get; private set; }
        public event Action Finished;

        Vector3 _center;
        float _yaw;
        Vector2 _size;
        Vector3 _grabOffset;
        bool _dragging;
        LineRenderer _rect, _arrow, _ray;
        Transform _rayOrigin;
        InputAction _grab, _touch, _rotate, _width, _depth, _confirm, _cancel, _kbMove, _kbRotate, _kbWidth, _kbDepth;
        bool _heightLocked;
        bool _touching;
        Vector3 _touchLowest;

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            _grab = Button("<XRController>{RightHand}/trigger", "<Keyboard>/g");
            _touch = Button("<XRController>{RightHand}/gripPressed");
            _confirm = Button("<XRController>{RightHand}/primaryButton", "<Keyboard>/enter");
            _cancel = Button("<XRController>{RightHand}/secondaryButton", "<Keyboard>/backspace");
            _rotate = Axis("<XRController>{RightHand}/thumbstick/x");
            _width = Axis("<XRController>{LeftHand}/thumbstick/x");
            _depth = Axis("<XRController>{LeftHand}/thumbstick/y");
            _kbMove = new InputAction("KbMove", InputActionType.Value);
            _kbMove.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/i").With("Down", "<Keyboard>/k")
                .With("Left", "<Keyboard>/j").With("Right", "<Keyboard>/l");
            _kbRotate = KbAxis("<Keyboard>/u", "<Keyboard>/o");
            _kbWidth = KbAxis("<Keyboard>/leftBracket", "<Keyboard>/rightBracket");
            _kbDepth = KbAxis("<Keyboard>/minus", "<Keyboard>/equals");
            BuildVisuals();
            SetVisible(false);
        }

        void OnDestroy()
        {
            foreach (var a in Actions()) a?.Dispose();
        }

        System.Collections.Generic.IEnumerable<InputAction> Actions()
        {
            yield return _grab; yield return _rotate; yield return _width; yield return _depth; yield return _confirm;
            yield return _cancel; yield return _kbMove; yield return _kbRotate; yield return _kbWidth; yield return _kbDepth;
            yield return _touch;
        }

        static InputAction Button(params string[] bindings)
        {
            var a = new InputAction(type: InputActionType.Button);
            foreach (var b in bindings) a.AddBinding(b);
            return a;
        }

        static InputAction Axis(string binding)
        {
            var a = new InputAction(type: InputActionType.Value, expectedControlType: "Axis");
            a.AddBinding(binding);
            return a;
        }

        static InputAction KbAxis(string negative, string positive)
        {
            var a = new InputAction(type: InputActionType.Value, expectedControlType: "Axis");
            a.AddCompositeBinding("1DAxis").With("Negative", negative).With("Positive", positive);
            return a;
        }

        // ------------------------------------------------------------ lifecycle
        public void Begin()
        {
            if (arena == null) return;
            _surfaceY = arena.SurfaceY;
            _heightLocked = arena.SurfaceFromMarker;
            _touching = false;
            if (arena.IsCalibrated)
            {
                _center = arena.transform.position;
                _yaw = arena.transform.eulerAngles.y;
            }
            else
            {
                var head = Camera.main != null ? Camera.main.transform : transform;
                Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                fwd.Normalize();
                _center = head.position + fwd * 1.2f;
                _yaw = TagGeometry.YawFromForward(fwd);
            }
            _center.y = _surfaceY;
            _size = arena.Size;
            _rayOrigin = FindRayOrigin();
            foreach (var a in Actions()) a.Enable();
            IsActive = true;
            _dragging = false;
            _beganFrame = Time.frameCount;
            SetVisible(true);
        }

        int _beganFrame;
        /// <summary>Frame the tool closed (the menu ignores that frame's button press).</summary>
        public int EndedFrame { get; private set; } = -1;

        float _surfaceY;

        void End(bool confirm)
        {
            if (confirm)
            {
                arena.SetSize(_size);
                arena.Apply(new ArenaCalibrationResult
                {
                    Origin = new Vector3(_center.x, _surfaceY, _center.z), YawDegrees = _yaw, SurfaceY = _surfaceY, Samples = 0,
                    SurfaceFromMarker = _heightLocked,
                });
                var session = NetSessionState.Instance;
                if (session != null && session.IsSpawned && session.IsServer) session.SetArenaSize(_size);
                Debug.Log($"[ARRB] Arena set by hand: centre {_center}, yaw {_yaw:F0}, size {_size.x:F2} x {_size.y:F2} m");
            }
            if (!confirm) GameAudio.Play(Sfx.UiBack);   // (confirming calibrates the arena, which has its own sound)
            foreach (var a in Actions()) a.Disable();
            IsActive = false;
            EndedFrame = Time.frameCount;
            SetVisible(false);
            Finished?.Invoke();
        }

        void Update()
        {
            if (!IsActive || Time.frameCount == _beganFrame) return;
            if (_confirm.WasPressedThisFrame()) { End(true); return; }
            if (_cancel.WasPressedThisFrame()) { End(false); return; }

            float dt = Time.unscaledDeltaTime;
            Ray ray = PointerRay();
            bool hasHit = TagGeometry.IntersectHorizontal(ray, _surfaceY, out var hit, out _) && Vector3.Distance(ray.origin, hit) < 8f;

            // Grip: touch the play surface with the controller. While held, the lowest point the controller reaches
            // becomes the surface height and the arena centre - tap a table, the floor, anything flat.
            if (_touch.WasPressedThisFrame() && _rayOrigin != null && !_heightLocked)
            {
                _touching = true;
                _touchLowest = _rayOrigin.position;
                GameAudio.Play(Sfx.WheelLock);
            }
            if (_touching && _rayOrigin != null)
            {
                if (_rayOrigin.position.y < _touchLowest.y) _touchLowest = _rayOrigin.position;
                _surfaceY = _touchLowest.y - controllerRestHeight;
                _center = new Vector3(_touchLowest.x, _surfaceY, _touchLowest.z);
                hasHit = TagGeometry.IntersectHorizontal(ray, _surfaceY, out hit, out _) && Vector3.Distance(ray.origin, hit) < 8f;
            }
            if (_touch.WasReleasedThisFrame()) _touching = false;

            if (_grab.WasPressedThisFrame() && hasHit) { _dragging = true; _grabOffset = _center - hit; }
            if (_grab.WasReleasedThisFrame()) _dragging = false;
            if (_dragging && hasHit) _center = hit + _grabOffset;

            var mv = _kbMove.ReadValue<Vector2>();
            _center += new Vector3(mv.x, 0, mv.y) * (0.5f * dt);
            _yaw += (Dz(_rotate.ReadValue<float>()) + _kbRotate.ReadValue<float>()) * 90f * dt;
            // Proportional resizing (squared stick for fine control): 10 cm or 20 m, both are a few seconds away.
            float wx = Dz(_width.ReadValue<float>()), wy = Dz(_depth.ReadValue<float>());
            float rate = resizeDoublingsPerSecond * Mathf.Log(2f) * dt;
            _size.x *= Mathf.Exp((wx * Mathf.Abs(wx) + _kbWidth.ReadValue<float>()) * rate);
            _size.y *= Mathf.Exp((wy * Mathf.Abs(wy) + _kbDepth.ReadValue<float>()) * rate);
            _size = Vector2.Max(minSize, Vector2.Min(maxSize, _size));
            _yaw = TagGeometry.WrapDegrees(_yaw);

            DrawPreview(ray, hasHit ? hit : ray.origin + ray.direction * 2f);
        }

        static float Dz(float v) => Mathf.Abs(v) < 0.2f ? 0f : v;

        // ------------------------------------------------------------ pointer
        Transform FindRayOrigin()
        {
            foreach (var n in new[] { "RightControllerAnchor", "RightHandAnchor" })
            {
                var go = GameObject.Find(n);
                if (go != null) return go.transform;
            }
            return Camera.main != null ? Camera.main.transform : null;
        }

        Ray PointerRay()
        {
            if (_rayOrigin == null) _rayOrigin = FindRayOrigin();
            return _rayOrigin != null ? new Ray(_rayOrigin.position, _rayOrigin.forward) : new Ray(Vector3.up, Vector3.down);
        }

        // ------------------------------------------------------------ visuals
        void BuildVisuals()
        {
            if (lineMaterial == null) return;
            _rect = LineShapes.Create(transform, "ArenaPreview", lineMaterial, color, 0.012f, true, worldSpace: true);
            _rect.positionCount = 4;
            _arrow = LineShapes.Create(transform, "ArenaFront", lineMaterial, color, 0.01f, false, worldSpace: true);
            _arrow.positionCount = 5;
            _ray = LineShapes.Create(transform, "Pointer", lineMaterial, new Color(1f, 1f, 1f, 0.6f), 0.004f, false, worldSpace: true);
            _ray.positionCount = 2;
        }

        void SetVisible(bool on)
        {
            foreach (var lr in new[] { _rect, _arrow, _ray }) if (lr != null) lr.enabled = on;
            if (label != null) label.gameObject.SetActive(on);
        }

        void DrawPreview(Ray ray, Vector3 pointerEnd)
        {
            var rot = Quaternion.Euler(0, _yaw, 0);
            Vector3 P(float x, float z) => _center + rot * new Vector3(x, 0.003f, z);
            float hx = _size.x * 0.5f, hz = _size.y * 0.5f;
            if (_rect != null)
            {
                _rect.SetPosition(0, P(-hx, -hz)); _rect.SetPosition(1, P(hx, -hz));
                _rect.SetPosition(2, P(hx, hz)); _rect.SetPosition(3, P(-hx, hz));
                LineShapes.SetColor(_rect, _dragging ? Color.white : color);
            }
            if (_arrow != null)
            {
                float a = Mathf.Min(0.25f, hz * 0.5f), head = a * 0.25f;
                _arrow.SetPosition(0, P(0, 0)); _arrow.SetPosition(1, P(0, a));
                _arrow.SetPosition(2, P(-head, a - head)); _arrow.SetPosition(3, P(0, a)); _arrow.SetPosition(4, P(head, a - head));
            }
            if (_ray != null)
            {
                _ray.SetPosition(0, ray.origin);
                _ray.SetPosition(1, pointerEnd);
            }
            if (label != null)
            {
                var cam = Camera.main != null ? Camera.main.transform : null;
                label.transform.position = P(0, hz) + Vector3.up * 0.25f;
                if (cam != null) label.transform.rotation = Quaternion.LookRotation(label.transform.position - cam.position);
                string height = _heightLocked ? "Height set by the marker"
                    : _touching ? $"<color={UiPalette.YellowHex}>Touch the surface with the controller...</color>"
                    : "No marker yet: grip + touch the surface to set its height";
                static string K(string key) => $"<color={UiPalette.YellowHex}>{key}</color>";
                label.text = $"<size=130%><color={UiPalette.YellowHex}>ARENA</color>  {_size.x:0.00} × {_size.y:0.00} m</size>\n" +
                             $"<color={UiPalette.LavenderHex}>{height}</color>\n" +
                             $"{K("Trigger")} drag   {K("R-stick")} turn   {K("L-stick")} size\n{K("A")} confirm   {K("B")} cancel";
            }
        }
    }
}
