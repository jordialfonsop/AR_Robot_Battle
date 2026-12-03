using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARRB.Tracking
{
    /// <summary>
    /// The arena coordinate frame. This GameObject's transform IS the arena origin: it sits on the play surface
    /// (floor, table, ... wherever the arena marker lies) at the marker's centre, with +Z pointing to the marker's
    /// printed top edge. Its height is <see cref="SurfaceY"/>: robots drive on it and everything is drawn on it. Robot poses are
    /// expressed in this frame (x, z in metres, yaw in degrees), so they stay valid when the frame is later
    /// re-anchored (shared spatial anchor in milestone F3).
    ///
    /// Calibration: look at the arena marker lying flat on the play surface; after enough consistent samples the
    /// frame snaps to it, including its height (measured from the marker's printed size).
    /// Recalibrate with the right thumbstick click (Quest) or C (keyboard).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ArenaFrame : MonoBehaviour
    {
        [Header("Calibration")]
        [Tooltip("Surface height before any arena is set (marker or by hand): the headset's floor, 0 with a " +
                 "Floor Level tracking origin. Only a starting guess; the marker measures the real surface.")]
        [SerializeField] float defaultSurfaceY;
        [SerializeField] bool calibrateOnStart = true;
        [SerializeField, Range(5, 120)] int samplesNeeded = 30;
        [Tooltip("Restart calibration if the samples disagree by more than this (metres / degrees).")]
        [SerializeField] float maxPositionSpread = 0.02f;
        [SerializeField] float maxYawSpread = 3f;

        [Header("Visuals")]
        [Tooltip("Play area, metres. 1 x 1 m suits e-pucks (12.9 cm/s).")]
        [SerializeField] Vector2 arenaSize = new Vector2(1f, 1f);
        [SerializeField] bool showArena = true;
        [SerializeField] Material lineMaterial;
        [SerializeField] Color lineColor = new Color(0.3f, 0.9f, 1f, 0.8f);

        public bool IsCalibrated { get; private set; }
        public bool IsCalibrating { get; private set; }
        public int SampleCount => _calibrator.Count;
        public int SamplesNeeded => samplesNeeded;
        /// <summary>Height of the play surface in world space (floor, table...).</summary>
        public float SurfaceY { get; private set; }
        /// <summary>The surface height was measured from the arena marker: hand setup may move/resize, not re-height.</summary>
        public bool SurfaceFromMarker { get; private set; }
        /// <summary>Why the last calibration attempt was rejected (null if it wasn't).</summary>
        public string CalibrationProblem { get; private set; }
        public ArenaCalibrationResult LastCalibration { get; private set; }
        /// <summary>Increments every time the arena pose changes; consumers reset state derived from old coordinates.</summary>
        public int CalibrationVersion { get; private set; }
        /// <summary>True while the arena pose is driven by a spatial anchor (see <see cref="FollowAnchor"/>).</summary>
        public bool IsFollowingAnchor => _anchor != null;

        Transform _anchor;
        public Vector2 Size => arenaSize;

        /// <summary>Raised when a calibration completes (arena coordinates changed).</summary>
        public event Action Calibrated;

        readonly ArenaCalibrator _calibrator = new ArenaCalibrator();
        InputAction _recalibrate;
        float _recalibratePressedAt = -1f;
        GameObject _visuals;

        /// <summary>A click shorter than this recalibrates; longer holds belong to developer mode (ARRB.UI.DebugPanels).</summary>
        const float ShortClickSeconds = 0.4f;

        void Awake()
        {
            SurfaceY = defaultSurfaceY;
            _recalibrate = new InputAction("RecalibrateArena", InputActionType.Button);
            _recalibrate.AddBinding("<XRController>{RightHand}/thumbstickClicked");
            _recalibrate.AddBinding("<Keyboard>/c");
            if (calibrateOnStart) BeginCalibration();
        }

        void OnEnable() => _recalibrate.Enable();
        void OnDisable() => _recalibrate.Disable();
        void OnDestroy() => _recalibrate.Dispose();

        void Update()
        {
            if (_recalibrate != null)
            {
                // Fires on release of a short click, so holding the stick (developer mode) never recalibrates.
                if (_recalibrate.WasPressedThisFrame()) _recalibratePressedAt = Time.unscaledTime;
                if (_recalibrate.WasReleasedThisFrame() && _recalibratePressedAt >= 0f)
                {
                    bool shortClick = Time.unscaledTime - _recalibratePressedAt < ShortClickSeconds;
                    _recalibratePressedAt = -1f;
                    if (shortClick && !ARRB.Robots.InputFocus.BlocksGameInput) BeginCalibration();
                }
            }
            if (_anchor != null) SnapToAnchor();
        }

        /// <summary>Start (re)calibrating from the arena marker. Stops following any anchor.</summary>
        public void BeginCalibration()
        {
            _calibrator.Clear();
            CalibrationProblem = null;
            IsCalibrating = true;
            _anchor = null;
        }

        /// <summary>
        /// Make the arena follow a spatial anchor placed at the arena origin (on the surface, +Z forward). The headset keeps
        /// correcting the anchor's pose, so the arena stays put as tracking drifts; with a shared anchor every
        /// headset gets the same physical frame.
        /// </summary>
        public void FollowAnchor(Transform anchor)
        {
            _anchor = anchor;
            IsCalibrating = false;
            SnapToAnchor();
            IsCalibrated = true;
            CalibrationVersion++;
            BuildVisuals();
            Calibrated?.Invoke();
        }

        void SnapToAnchor()
        {
            var p = _anchor.position;
            float yaw = _anchor.eulerAngles.y;   // keep the arena level even if the anchor is slightly tilted
            transform.SetPositionAndRotation(p, Quaternion.Euler(0, yaw, 0));
            SurfaceY = p.y;
        }

        /// <summary>Feed an arena-marker sighting solved on any plane below the camera. Ignored unless calibrating.</summary>
        public void AddCalibrationSample(in TagPlaneSolution solution, Vector3 cameraPosition)
        {
            if (!IsCalibrating) return;
            _calibrator.Add(solution, cameraPosition);
            if (_calibrator.Count < samplesNeeded) return;

            if (!_calibrator.TryCompute(out var r, out var problem))
            {
                CalibrationProblem = problem;
                Debug.LogWarning($"[ARRB] Arena calibration rejected: {problem}. Retrying.");
                _calibrator.Clear();
                return;
            }
            if (r.PositionSpread > maxPositionSpread || r.YawSpread > maxYawSpread)
            {
                CalibrationProblem = "too noisy: hold still and keep the marker in view";
                Debug.LogWarning($"[ARRB] Arena calibration too noisy (pos {r.PositionSpread * 100f:F1} cm, " +
                                 $"yaw {r.YawSpread:F1}°). Hold still and keep the marker in view; retrying.");
                _calibrator.Clear();
                return;
            }
            Apply(r);
        }

        /// <summary>Changes the arena size (metres, x = width, y = depth) and redraws its outline.</summary>
        public void SetSize(Vector2 size)
        {
            size = new Vector2(Mathf.Max(0.1f, size.x), Mathf.Max(0.1f, size.y));
            if (size == arenaSize) return;
            arenaSize = size;
            if (IsCalibrated) BuildVisuals();
        }

        /// <summary>Sets the arena pose directly (marker calibration, or placed by hand in the arena setup).</summary>
        public void Apply(ArenaCalibrationResult r)
        {
            _anchor = null;   // a new pose replaces any anchor we were following (the host re-shares a new one)
            transform.SetPositionAndRotation(r.Origin, Quaternion.Euler(0, r.YawDegrees, 0));
            SurfaceY = r.SurfaceY;
            SurfaceFromMarker = r.SurfaceFromMarker || r.Samples > 0;
            CalibrationProblem = null;
            LastCalibration = r;
            IsCalibrated = true;
            IsCalibrating = false;
            CalibrationVersion++;
            BuildVisuals();
            float head = Camera.main != null ? Camera.main.transform.position.y : float.NaN;
            Debug.Log($"[ARRB] Arena {(r.Samples > 0 ? "calibrated from the marker" : "set")}: origin {r.Origin}, yaw {r.YawDegrees:F1}°, " +
                      $"surface at {r.SurfaceY:F3} m ({head - r.SurfaceY:F2} m below your eyes), " +
                      $"spread {r.PositionSpread * 1000f:F1} mm / {r.YawSpread:F2}° from {r.Samples} samples");
            Calibrated?.Invoke();
        }

        // ------------------------------------------------------------ conversions
        public Vector2 WorldToArena(Vector3 world)
        {
            var local = transform.InverseTransformPoint(world);
            return new Vector2(local.x, local.z);
        }

        public Vector3 ArenaToWorld(Vector2 arena, float heightAboveSurface = 0f)
        {
            var w = transform.TransformPoint(new Vector3(arena.x, 0, arena.y));
            w.y = SurfaceY + heightAboveSurface;
            return w;
        }

        public float WorldYawToArena(float worldYaw) => TagGeometry.WrapDegrees(worldYaw - transform.eulerAngles.y);
        public float ArenaYawToWorld(float arenaYaw) => TagGeometry.WrapDegrees(arenaYaw + transform.eulerAngles.y);

        public bool Contains(Vector2 arenaPos) =>
            Mathf.Abs(arenaPos.x) <= arenaSize.x * 0.5f && Mathf.Abs(arenaPos.y) <= arenaSize.y * 0.5f;

        // ------------------------------------------------------------ visuals
        void BuildVisuals()
        {
            if (!showArena || lineMaterial == null) return;
            if (_visuals != null) Destroy(_visuals);
            _visuals = new GameObject("ArenaVisuals");
            _visuals.transform.SetParent(transform, false);
            var bounds = LineShapes.Create(_visuals.transform, "Bounds", lineMaterial, lineColor, 0.01f, true);
            LineShapes.SetRect(bounds, arenaSize, 0.002f);
            var axis = LineShapes.Create(_visuals.transform, "Forward", lineMaterial, lineColor, 0.008f, false);
            LineShapes.SetArrow(axis, 0.2f, 0.04f, 0.002f);
        }
    }
}
