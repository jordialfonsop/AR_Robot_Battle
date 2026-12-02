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
        [Tooltip("Height of the tag surface above the floor (top plate height), metres.")]
        public float TagHeight = 0.08f;
        [Tooltip("Edge of the tag's black border square, metres (as printed).")]
        public float TagSize = 0.07f;
        [Tooltip("Tag centre relative to the robot centre, in the robot frame (x right, y forward), metres.")]
        public Vector2 TagOffset = Vector2.zero;
        [Tooltip("Added to the tag yaw to get the robot heading (0 if the tag's top edge faces the robot's front).")]
        public float YawOffsetDegrees;
        [Tooltip("Robot footprint radius for visuals and (later) collision with virtual objects.")]
        public float FootprintRadius = 0.08f;
    }

    /// <summary>Snapshot of one robot's tracked pose, predicted to the time it was queried.</summary>
    public struct TrackedRobotState
    {
        public int RobotId;
        public bool HasPose;          // seen at least once since the last arena calibration
        public bool IsTracked;        // seen recently enough to trust
        public Vector2 ArenaPosition; // metres, arena frame (x right, y = arena +Z)
        public float ArenaYaw;        // degrees, 0 = arena +Z
        public Vector2 ArenaVelocity;
        public Vector3 WorldPosition; // on the floor
        public float WorldYaw;
        public float SecondsSinceSeen;
        public float LastSizeError;   // |measured / known tag size - 1| of the last sighting
        public int Sightings;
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
        [SerializeField] float arenaTagSize = 0.12f;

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
        [SerializeField] float lostAfterSeconds = 0.5f;

        [Header("Holograms")]
        [SerializeField] bool showHolograms = true;
        [SerializeField] Material lineMaterial;

        public ArenaFrame Arena { get => arena; set => arena = value; }
        public IReadOnlyList<RobotTagBinding> Bindings => robots;
        public int ArenaTagId => arenaTagId;

        /// <summary>Latest solved quad per tag id (debug drawing): world corners + time.</summary>
        public IReadOnlyDictionary<int, (TagPlaneSolution solution, double time, bool accepted)> LastSolutions => _lastSolutions;

        public int RejectedSightings { get; private set; }

        sealed class RobotState
        {
            public RobotTagBinding Binding;
            public readonly PoseFilter2D Filter = new PoseFilter2D();
            public double LastSeen = double.NegativeInfinity;
            public float LastSizeError;
            public int Sightings;
            public RobotHologram Hologram;
        }

        readonly Dictionary<int, RobotState> _byTag = new Dictionary<int, RobotState>();
        readonly Dictionary<int, RobotState> _byRobot = new Dictionary<int, RobotState>();
        readonly Dictionary<int, (TagPlaneSolution, double, bool)> _lastSolutions = new Dictionary<int, (TagPlaneSolution, double, bool)>();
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
                    if (TagGeometry.SolveOnHorizontalPlane(s.R0, s.R1, s.R2, s.R3, arena.FloorY, arenaTagSize, out var a))
                    {
                        bool ok = a.Squareness <= maxSquareness;
                        _lastSolutions[s.TagId] = (a, s.CaptureTime, ok);
                        if (ok) arena.AddCalibrationSample(a, s.CameraPosition);
                    }
                    continue;
                }

                if (!_byTag.TryGetValue(s.TagId, out var st)) continue;
                SyncArenaVersion();
                var b = st.Binding;
                float planeY = arena.FloorY + b.TagHeight;
                if (!TagGeometry.SolveOnHorizontalPlane(s.R0, s.R1, s.R2, s.R3, planeY, b.TagSize, out var sol)) continue;

                float sizeErr = Mathf.Abs(sol.SizeRatio - 1f);
                bool accepted = sizeErr <= maxSizeError && sol.Squareness <= maxSquareness;
                _lastSolutions[s.TagId] = (sol, s.CaptureTime, accepted);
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

                Vector2 arenaPos = arena.WorldToArena(robotWorld);
                float arenaYaw = arena.WorldYawToArena(worldYaw);
                if (st.Filter.Update(arenaPos, arenaYaw, s.CaptureTime))
                {
                    st.LastSeen = s.CaptureTime;
                    st.LastSizeError = sizeErr;
                    st.Sightings++;
                }
                else RejectedSightings++;
            }
        }

        public bool TryGetRobot(int robotId, out TrackedRobotState state)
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
            state.LastSizeError = st.LastSizeError;
            state.SecondsSinceSeen = st.Filter.Initialized ? (float)(now - st.LastSeen) : float.PositiveInfinity;
            state.IsTracked = state.HasPose && state.SecondsSinceSeen <= lostAfterSeconds;
            if (!state.HasPose) return true;

            st.Filter.Predict(now, out var pos, out var yaw);
            state.ArenaPosition = pos;
            state.ArenaYaw = yaw;
            state.ArenaVelocity = st.Filter.Velocity;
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
}
