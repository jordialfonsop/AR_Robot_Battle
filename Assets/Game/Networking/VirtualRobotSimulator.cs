using System.Collections.Generic;
using System.Linq;
using ARRB.Robots;
using ARRB.Tracking;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>
    /// Host-side simulation of the robots when the session is in "virtual robots" mode. Players' drive commands
    /// arrive over the network (<see cref="NetworkedRobot"/>); the simulated poses are fed into the host's
    /// <see cref="RobotTracker"/> as camera fixes + odometry, so everything downstream — fusion, pose replication,
    /// holograms, the virtual robot bodies on every headset — runs exactly as with real robots.
    /// Lives on the NetSession object.
    /// </summary>
    public sealed class VirtualRobotSimulator : MonoBehaviour
    {
        [SerializeField] RobotTracker tracker;
        [SerializeField] ArenaFrame arena;
        [SerializeField] float fixHz = 30f;

        public static VirtualRobotSimulator Instance { get; private set; }
        public IReadOnlyDictionary<byte, VirtualRobotModel> Models => _models;

        readonly Dictionary<byte, VirtualRobotModel> _models = new Dictionary<byte, VirtualRobotModel>();
        bool _active;
        float _nextFix;
        int _epoch;

        void Awake()
        {
            Instance = this;
            if (tracker == null) tracker = FindFirstObjectByType<RobotTracker>();
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        static bool ShouldRun()
        {
            var nm = NetworkManager.Singleton;
            var s = NetSessionState.Instance;
            return nm != null && nm.IsServer && s != null && s.IsSpawned && s.VirtualMode.Value;
        }

        void Update()
        {
            bool run = ShouldRun() && arena != null && tracker != null;
            if (!run)
            {
                if (_active) { _models.Clear(); _active = false; }
                return;
            }
            if (!_active)
            {
                EnsureArena();
                Spawn();
                _active = true;
            }

            double now = TrackingClock.Now;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            Vector2 half = arena.Size * 0.5f;
            foreach (var m in _models.Values) m.Step(now, dt, half);
            var list = _models.Values.ToList();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                    VirtualRobotModel.Separate(list[i], list[j]);

            bool sendFix = Time.unscaledTime >= _nextFix;
            if (sendFix) _nextFix = Time.unscaledTime + 1f / fixHz;
            foreach (var m in _models.Values)
            {
                tracker.IngestRemoteOdometry(m.RobotId, new OdometrySample
                {
                    Time = now, Distance = m.Distance, YawDegrees = m.YawTotal, HasImu = true, Epoch = _epoch,
                });
                if (sendFix) tracker.IngestArenaObservation(m.RobotId, m.Position, m.YawDegrees, now, 0f);
                if (NetworkedRobot.Spawned.TryGetValue(m.RobotId, out var nr)) nr.PublishVirtualState(m);
            }
        }

        /// <summary>Without a calibrated arena, put one on the headset floor 1.2 m in front of the host (move it with Arena > Place by hand).</summary>
        void EnsureArena()
        {
            if (arena.IsCalibrated) return;
            var head = Camera.main != null ? Camera.main.transform : null;
            Vector3 pos = head != null ? head.position : Vector3.zero;
            Vector3 fwd = head != null ? Vector3.ProjectOnPlane(head.forward, Vector3.up) : Vector3.forward;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 origin = pos + fwd * 1.2f;
            origin.y = arena.SurfaceY;
            arena.Apply(new ArenaCalibrationResult
            {
                Origin = origin, YawDegrees = TagGeometry.YawFromForward(fwd), SurfaceY = arena.SurfaceY, Samples = 0,
            });
            Debug.Log("[ARRB] Virtual robots: placed a default arena 1.2 m in front of you (menu > Arena > Place by hand to change it).");
        }

        void Spawn()
        {
            _models.Clear();
            _epoch = Random.Range(1, int.MaxValue);
            var ids = NetworkedRobot.Spawned.Keys.OrderBy(k => k).ToList();
            float z = -Mathf.Min(0.3f, arena.Size.y * 0.25f);
            for (int i = 0; i < ids.Count; i++)
            {
                var m = new VirtualRobotModel(ids[i]);
                m.Place(new Vector2((i - (ids.Count - 1) * 0.5f) * 0.35f, z), 0f);
                _models[ids[i]] = m;
            }
            Debug.Log($"[ARRB] Virtual robots spawned: {string.Join(", ", ids)}");
        }

        public void Command(byte robotId, float throttle, float steer, bool enable, int speedCapPct)
        {
            if (_models.TryGetValue(robotId, out var m)) m.Command(TrackingClock.Now, throttle, steer, enable, speedCapPct);
        }

        public void EstopAll()
        {
            foreach (var m in _models.Values) m.Estop();
            Debug.LogWarning("[ARRB] Virtual E-STOP");
        }
    }

    /// <summary><see cref="IVirtualRobots"/> over the session (drive commands go to the host).</summary>
    public sealed class NetworkVirtualRobots : IVirtualRobots
    {
        readonly List<byte> _ids = new List<byte>();

        public bool IsActive
        {
            get
            {
                var s = NetSessionState.Instance;
                return s != null && s.IsSpawned && s.VirtualMode.Value;
            }
        }

        public IReadOnlyList<byte> RobotIds
        {
            get
            {
                _ids.Clear();
                _ids.AddRange(NetworkedRobot.Spawned.Keys.OrderBy(k => k));
                return _ids;
            }
        }

        public void Drive(byte robotId, float throttle, float steer, bool enabled, int speedCapPct)
        {
            if (NetworkedRobot.Spawned.TryGetValue(robotId, out var r)) r.SendVirtualDrive(throttle, steer, enabled, speedCapPct);
        }

        public bool TryGetStatus(byte robotId, out VirtualRobotStatus status)
        {
            status = default;
            if (!NetworkedRobot.Spawned.TryGetValue(robotId, out var r)) return false;
            var v = r.VirtualState.Value;
            status = new VirtualRobotStatus { Enabled = v.Enabled != 0, Failsafe = v.Failsafe != 0, LeftOut = v.LeftOut, RightOut = v.RightOut };
            return true;
        }

        public void EstopAll()
        {
            foreach (var r in NetworkedRobot.Spawned.Values) { r.SendVirtualEstop(); break; }
        }
    }
}
