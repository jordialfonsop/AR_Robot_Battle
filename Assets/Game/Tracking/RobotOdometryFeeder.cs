using System.Collections.Generic;
using ARRB.Robots;
using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Feeds the telemetry of the robot this headset drives (encoders + IMU yaw) into the <see cref="RobotTracker"/>
    /// as odometry. In multiplayer the tracker forwards it to the host, which fuses every robot's odometry with
    /// every headset's camera fixes. Put it next to the RobotTracker; it finds the RobotDriver itself.
    /// </summary>
    public sealed class RobotOdometryFeeder : MonoBehaviour
    {
        [SerializeField] RobotDriver driver;
        [SerializeField] RobotTracker tracker;

        public int SamplesFed { get; private set; }
        public int RobotReboots => _integrator?.Reboots ?? 0;

        RobotLink _link;
        RobotOdometryIntegrator _integrator;
        readonly List<(RobotTelemetry telemetry, double receivedAt)> _buffer = new List<(RobotTelemetry, double)>();

        void Awake()
        {
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
            if (tracker == null) tracker = GetComponent<RobotTracker>();
            if (tracker == null) tracker = FindFirstObjectByType<RobotTracker>();
        }

        void Update()
        {
            if (driver == null || tracker == null) return;
            var link = driver.Link;
            if (link != _link)
            {
                // New robot or new link: start a new odometry epoch (receivers re-baseline).
                _link = link;
                _integrator = null;
                if (link != null)
                {
                    var cfg = tracker.TryGetOdometryConfig(link.RobotId, out var c) ? c : OdometryConfig.Default;
                    _integrator = new RobotOdometryIntegrator(cfg);
                }
            }
            if (_link == null || _integrator == null) return;

            _buffer.Clear();
            _link.DrainTelemetry(_buffer);
            foreach (var (t, at) in _buffer)
            {
                if (!_integrator.TryAdd(t, at, out var sample)) continue;
                tracker.IngestLocalOdometry(_link.RobotId, sample);
                SamplesFed++;
            }
        }
    }
}
