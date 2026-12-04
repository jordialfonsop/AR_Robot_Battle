using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Tracking
{
    [Serializable]
    public sealed class RobotTagBinding
    {
        public int RobotId = 1;
        public int TagId = 1;
        public string Name = "Red";
        public Color Color = new Color(1f, 0.19f, 0.19f);
        [Tooltip("Height of the tag surface above the play surface, metres (e-puck v1 with a tag card on top: ~5.5 cm).")]
        public float TagHeight = 0.055f;
        [Tooltip("Edge of the tag's black border square, metres (as printed). 40 mm fits on an e-puck.")]
        public float TagSize = 0.04f;
        [Tooltip("Tag centre relative to the robot centre, in the robot frame (x right, y forward), metres.")]
        public Vector2 TagOffset = Vector2.zero;
        [Tooltip("Added to the tag yaw to get the robot heading (0 if the tag's top edge faces the robot's front).")]
        public float YawOffsetDegrees;
        [Tooltip("Robot footprint radius for visuals and (later) collision with virtual objects. e-puck: 3.7 cm.")]
        public float FootprintRadius = 0.037f;
        [Tooltip("Wheel odometry: encoder ticks per metre, wheel base (m), and whether to trust the IMU for heading.")]
        public OdometryConfig Odometry = OdometryConfig.Default;
    }

    /// <summary>Snapshot of one robot's tracked pose, predicted to the time it was queried.</summary>
    public struct TrackedRobotState
    {
        public int RobotId;
        public bool HasPose;          // seen at least once since the last arena calibration
        public bool IsTracked;        // Camera or DeadReckoning: trustworthy right now
        public TrackingMode Mode;
        public float PositionStd;     // metres, 1 sigma
        public float YawStdDeg;
        public bool HasOdometry;      // odometry is arriving for this robot
        public int OdometrySamples;
        public Vector2 ArenaPosition; // metres, arena frame (x right, y = arena +Z)
        public float ArenaYaw;        // degrees, 0 = arena +Z
        public Vector2 ArenaVelocity;
        public Vector3 WorldPosition; // on the play surface
        public float WorldYaw;
        public float SecondsSinceSeen;
        public float LastSizeError;   // |measured / known tag size - 1| of the last sighting
        public int Sightings;
        public bool FromRemote;       // pose comes from another headset (multiplayer host), not this camera
    }

    /// <summary>
    /// Turns tag sightings into robot poses in the arena frame, and calibrates the arena from its marker.
    /// Feed it from <see cref="PassthroughTagTracker"/> (wired automatically) or any other source via <see cref="Ingest"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RobotTracker : MonoBehaviour
    {
        [SerializeField] PassthroughTagTracker tagTracker;
        [SerializeField] ArenaFrame arena;

        [Header("Arena marker")]
        [SerializeField] int arenaTagId;
        [Tooltip("Edge of the arena marker's black border square, metres (as printed).")]
        [SerializeField] float arenaTagSize = 0.10f;   // 100 mm: the largest that fits A4 (tag is 1.8x the square)

        [Header("Robots")]
        [SerializeField] List<RobotTagBinding> robots = new List<RobotTagBinding>
        {
            new RobotTagBinding { RobotId = 1, TagId = 1, Name = "Red", Color = new Color(1f, 0.19f, 0.19f) },
            new RobotTagBinding { RobotId = 2, TagId = 2, Name = "Blue", Color = new Color(0.19f, 0.44f, 1f) },
        };

        [Header("Quality gates")]
        [Tooltip("Reject sightings whose size on the expected plane is off by more than this fraction (wrong tag height, tilted tag, misdetection).")]
        [SerializeField, Range(0.05f, 1f)] float maxSizeError = 0.3f;
        [Tooltip("Reject sightings whose corner quad is far from square (longest / shortest edge).")]
        [SerializeField, Range(1.05f, 3f)] float maxSquareness = 1.6f;
        [Tooltip("Reject arena-marker sightings tilted more than this (degrees): the marker must lie flat.")]
        [SerializeField, Range(5f, 45f)] float maxMarkerTilt = 25f;
        [Tooltip("How long odometry alone may carry a robot that no camera sees.")]
        [SerializeField] float maxDeadReckonSeconds = 6f;

        [Header("Holograms")]
        [SerializeField] bool showHolograms = true;
        [SerializeField] Material lineMaterial;

        public ArenaFrame Arena { get => arena; set => arena = value; }
        public IReadOnlyList<RobotTagBinding> Bindings => robots;
        public int ArenaTagId => arenaTagId;

        /// <summary>Latest solved quad per tag id (debug drawing): world corners + time.</summary>
        public IReadOnlyDictionary<int, (TagPlaneSolution solution, double time, bool accepted)> LastSolutions => _lastSolutions;

        public int RejectedSightings { get; private set; }
        public int RemoteObservations { get; private set; }

        /// <summary>Raised for every accepted robot sighting from this headset's camera (before filtering).</summary>
        public event System.Action<RobotObservation> Observed;
        /// <summary>Raised for odometry from a robot this device is connected to (multiplayer forwards it to the host).</summary>
        public event System.Action<int, OdometrySample> LocalOdometry;

        /// <summary>Arena-marker check while not calibrating: marker position/yaw in the current arena frame (~0 when aligned).</summary>
        public Vector2 ArenaMarkerOffset { get; private set; }
        public float ArenaMarkerYawError { get; private set; }
        public double ArenaMarkerCheckTime { get; private set; } = double.NegativeInfinity;

        sealed class RobotState
        {
            public RobotTagBinding Binding;
            public readonly RobotFusionFilter Filter = new RobotFusionFilter();
            public readonly OdometryDifferencer Odometry = new OdometryDifferencer();
            public float LastSizeError;
            public int Sightings;
            public int OdometrySamples;
            public RobotHologram Hologram;
        }

        readonly Dictionary<int, RobotState> _byTag = new Dictionary<int, RobotState>();
        readonly Dictionary<int, RobotState> _byRobot = new Dictionary<int, RobotState>();
        readonly Dictionary<int, (TagPlaneSolution, double, bool)> _lastSolutions = new Dictionary<int, (TagPlaneSolution, double, bool)>();
        readonly Dictionary<int, RemotePoseProvider> _remote = new Dictionary<int, RemotePoseProvider>();
        readonly Dictionary<int, string> _lastVerdict = new Dictionary<int, string>();

        /// <summary>Why the latest sighting of a tag was used or not (HUD / diagnostics).</summary>
        public string GetTagVerdict(int tagId) => _lastVerdict.TryGetValue(tagId, out var v) ? v : "unknown tag id";

        /// <summary>Printed size and a display name for a known tag id (arena marker or robot).</summary>
        public bool TryGetTagInfo(int tagId, out float size, out string label)
        {
            if (tagId == arenaTagId) { size = arenaTagSize; label = "arena"; return true; }
            foreach (var b in robots)
                if (b.TagId == tagId) { size = b.TagSize; label = b.Name; return true; }
            size = 0; label = null;
            return false;
        }
        bool _initialized;
        int _arenaVersion = -1;

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            if (tagTracker == null) tagTracker = FindFirstObjectByType<PassthroughTagTracker>();
            EnsureInitialized();
        }

        // Lazy so the tracker also works when driven directly (tests, Edit mode) without Awake.
        void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            foreach (var b in robots)
            {
                var st = new RobotState { Binding = b };
                st.Filter.MaxDeadReckonSeconds = maxDeadReckonSeconds;
                _byTag[b.TagId] = st;
                _byRobot[b.RobotId] = st;
            }
        }

        void OnEnable()
        {
            if (tagTracker != null) tagTracker.SightingsReady += Ingest;
        }

        void OnDisable()
        {
            if (tagTracker != null) tagTracker.SightingsReady -= Ingest;
        }

        void SyncArenaVersion()
        {
            if (arena.CalibrationVersion == _arenaVersion) return;
            _arenaVersion = arena.CalibrationVersion;
            // Arena coordinates changed: old filter states are meaningless.
            foreach (var st in _byRobot.Values)
            {
                st.Filter.Reset();
                st.Odometry.Reset();
                st.Sightings = 0;
            }
        }

        public void Ingest(IReadOnlyList<TagSighting> sightings)
        {
            if (arena == null) return;
            EnsureInitialized();
            foreach (var s in sightings)
            {
                if (s.TagId == arenaTagId)
                {
                    // The marker defines the surface: solve it on a reference plane below the camera (any will do,
                    // the calibrator measures the real height from the marker's size). Used to calibrate, then to
                    // keep following the marker live when it is moved.
                    float markerPlaneY = s.CameraPosition.y - 1f;
                    if (TagGeometry.SolveOnHorizontalPlane(s.R0, s.R1, s.R2, s.R3, markerPlaneY, arenaTagSize, out var a))
                    {
                        bool flat = !TagGeometry.TryGetTilt(s.R0, s.R1, s.R2, s.R3, arenaTagSize, out float tilt)
                                    || tilt <= maxMarkerTilt;
                        bool ok = a.Squareness <= maxSquareness && flat;
                        _lastSolutions[s.TagId] = (a, s.CaptureTime, ok);
                        _lastVerdict[s.TagId] = ok ? (arena.IsCalibrating ? "calibrating" : "arena marker")
                            : !flat ? $"rejected: tilted {tilt:F0}° - lay the marker flat on the play surface"
                            : $"rejected: not square ({a.Squareness:F1}) - lay the marker flat on the play surface";
                        if (!ok) continue;
                        if (arena.IsCalibrating) arena.AddCalibrationSample(a, s.CameraPosition);
                        else if (arena.IsCalibrated)
                        {
                            arena.AddLiveSample(a, s.CameraPosition);
                            // Verification: where does the marker land in the current arena frame? ~0 when aligned.
                            float k = (s.CameraPosition.y - arena.SurfaceY) / Mathf.Max(1e-4f, s.CameraPosition.y - a.PlaneY);
                            ArenaMarkerOffset = arena.WorldToArena(s.CameraPosition + (a.Center - s.CameraPosition) * k);
                            ArenaMarkerYawError = arena.WorldYawToArena(a.YawDegrees);
                            ArenaMarkerCheckTime = s.CaptureTime;
                        }
                    }
                    continue;
                }

                if (!_byTag.TryGetValue(s.TagId, out var st)) continue;
                SyncArenaVersion();
                var b = st.Binding;
                float planeY = arena.SurfaceY + b.TagHeight;
                if (!TagGeometry.SolveOnHorizontalPlane(s.R0, s.R1, s.R2, s.R3, planeY, b.TagSize, out var sol)) continue;

                float sizeErr = Mathf.Abs(sol.SizeRatio - 1f);
                bool accepted = sizeErr <= maxSizeError && sol.Squareness <= maxSquareness;
                _lastSolutions[s.TagId] = (sol, s.CaptureTime, accepted);
                _lastVerdict[s.TagId] = accepted ? "accepted"
                    : sizeErr > maxSizeError
                        ? $"rejected: size x{sol.SizeRatio:F1} on its plane (tag not flat at {b.TagHeight * 100:F0} cm?)"
                        : $"rejected: not square ({sol.Squareness:F1}) - tag not flat?";
                if (!accepted)
                {
                    RejectedSightings++;
                    continue;
                }

                // Tag pose -> robot centre and heading.
                float worldYaw = TagGeometry.WrapDegrees(sol.YawDegrees + b.YawOffsetDegrees);
                Vector3 fwd = TagGeometry.ForwardFromYaw(worldYaw);
                Vector3 right = new Vector3(fwd.z, 0, -fwd.x);
                Vector3 robotWorld = sol.Center - right * b.TagOffset.x - fwd * b.TagOffset.y;

                var obs = new RobotObservation
                {
                    RobotId = b.RobotId,
                    ArenaPosition = arena.WorldToArena(robotWorld),
                    ArenaYaw = arena.WorldYawToArena(worldYaw),
                    CaptureTime = s.CaptureTime,
                    SizeError = sizeErr,
                };
                ApplyMeasurement(st, obs);
                Observed?.Invoke(obs);
            }
        }

        /// <summary>
        /// Adds a robot measurement that is already in arena coordinates, e.g. from another headset's camera
        /// (multiplayer host fusing every player's sightings). <paramref name="captureTime"/> is on this device's
        /// <see cref="TrackingClock"/>.
        /// </summary>
        public void IngestArenaObservation(int robotId, Vector2 arenaPosition, float arenaYaw, double captureTime, float sizeError)
        {
            if (arena == null) return;
            EnsureInitialized();
            SyncArenaVersion();
            if (!_byRobot.TryGetValue(robotId, out var st)) return;
            RemoteObservations++;
            ApplyMeasurement(st, new RobotObservation
            {
                RobotId = robotId, ArenaPosition = arenaPosition, ArenaYaw = arenaYaw,
                CaptureTime = captureTime, SizeError = sizeError,
            });
        }

        void ApplyMeasurement(RobotState st, in RobotObservation o)
        {
            // Sightings whose size doesn't quite match are probably less precise: widen their noise.
            float posStd = 0.008f + 0.04f * o.SizeError;
            if (st.Filter.AddFix(o.CaptureTime, o.ArenaPosition, o.ArenaYaw, posStd))
            {
                st.LastSizeError = o.SizeError;
                st.Sightings++;
            }
            else RejectedSightings++;
        }

        // ------------------------------------------------------------ odometry
        /// <summary>Odometry from a robot this device talks to directly (its <c>RobotLink</c> telemetry).</summary>
        public void IngestLocalOdometry(int robotId, in OdometrySample sample)
        {
            IngestOdometry(robotId, sample);
            LocalOdometry?.Invoke(robotId, sample);
        }

        /// <summary>Odometry forwarded by another headset (multiplayer host). Time is on this device's clock.</summary>
        public void IngestRemoteOdometry(int robotId, in OdometrySample sample) => IngestOdometry(robotId, sample);

        void IngestOdometry(int robotId, in OdometrySample sample)
        {
            if (arena == null) return;
            EnsureInitialized();
            SyncArenaVersion();
            if (!_byRobot.TryGetValue(robotId, out var st)) return;
            if (!st.Odometry.TryAdd(sample, out var d)) return;
            st.OdometrySamples++;
            st.Filter.AddOdometry(d.Time, d.Distance, d.YawDegrees, d.HasImu);
        }

        public bool TryGetOdometryConfig(int robotId, out OdometryConfig config)
        {
            EnsureInitialized();
            config = default;
            if (!_byRobot.TryGetValue(robotId, out var st)) return false;
            config = st.Binding.Odometry;
            return true;
        }

        /// <summary>
        /// Registers a fallback pose source for a robot (multiplayer: the host's replicated pose). Used when this
        /// headset doesn't currently see the robot itself. Pass null to remove. The provider fills arena fields only.
        /// </summary>
        public void RegisterRemotePose(int robotId, RemotePoseProvider provider)
        {
            if (provider == null) _remote.Remove(robotId);
            else _remote[robotId] = provider;
        }

        /// <summary>
        /// Best available pose: this headset's own tracking when it sees the robot, otherwise (if
        /// <paramref name="includeRemote"/>) the remote/host pose.
        /// </summary>
        public bool TryGetRobot(int robotId, out TrackedRobotState state, bool includeRemote = true)
        {
            state = default;
            if (arena == null) return false;
            EnsureInitialized();
            SyncArenaVersion();
            if (!_byRobot.TryGetValue(robotId, out var st)) return false;
            double now = TrackingClock.Now;
            state.RobotId = robotId;
            state.HasPose = st.Filter.Initialized;
            state.Sightings = st.Sightings;
            state.OdometrySamples = st.OdometrySamples;
            state.LastSizeError = st.LastSizeError;
            state.HasOdometry = now - st.Filter.LastOdometryTime <= 0.5;
            state.Mode = st.Filter.GetMode(now);
            state.SecondsSinceSeen = st.Filter.Initialized ? (float)(now - st.Filter.LastFixTime) : float.PositiveInfinity;
            state.IsTracked = state.Mode == TrackingMode.Camera || state.Mode == TrackingMode.DeadReckoning;

            if (!state.IsTracked && includeRemote && _remote.TryGetValue(robotId, out var provider) &&
                provider(out var remote) && remote.HasPose && (remote.IsTracked || !state.HasPose))
            {
                remote.RobotId = robotId;
                remote.FromRemote = true;
                remote.WorldPosition = arena.ArenaToWorld(remote.ArenaPosition);
                remote.WorldYaw = arena.ArenaYawToWorld(remote.ArenaYaw);
                state = remote;
                return true;
            }

            if (!state.HasPose) return true;
            st.Filter.TryGetPose(now, out var pos, out var yaw, out var vel, out var posStd, out var yawStd);
            state.ArenaPosition = pos;
            state.ArenaYaw = yaw;
            state.ArenaVelocity = vel;
            state.PositionStd = posStd;
            state.YawStdDeg = yawStd;
            state.WorldPosition = arena.ArenaToWorld(pos);
            state.WorldYaw = arena.ArenaYawToWorld(yaw);
            return true;
        }

        void LateUpdate()
        {
            if (!showHolograms || lineMaterial == null || arena == null) return;
            foreach (var st in _byRobot.Values)
            {
                if (st.Hologram == null)
                    st.Hologram = RobotHologram.Create(arena.transform, st.Binding, lineMaterial);
                TryGetRobot(st.Binding.RobotId, out var state);
                st.Hologram.Show(state);
            }
        }
    }

    /// <summary>One accepted robot measurement in arena coordinates.</summary>
    public struct RobotObservation
    {
        public int RobotId;
        public Vector2 ArenaPosition;
        public float ArenaYaw;
        public double CaptureTime;
        public float SizeError;
    }

    public delegate bool RemotePoseProvider(out TrackedRobotState state);
}
