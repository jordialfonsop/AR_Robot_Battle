using System;
using ARRB.Robots;

namespace ARRB.Tracking
{
    /// <summary>
    /// Cumulative odometry of one robot: total signed distance driven and total heading change, at a time on
    /// <see cref="TrackingClock"/>. Cumulative (not incremental) so a lost network packet loses nothing: the
    /// receiver differences consecutive samples. <see cref="Epoch"/> changes when the totals restart
    /// (robot reboot, a new link/owner), and receivers then re-baseline instead of computing a bogus jump.
    /// </summary>
    public struct OdometrySample
    {
        public double Time;
        public double Distance;    // metres, forward positive
        public double YawDegrees;  // Unity convention: clockwise positive seen from above
        public bool HasImu;        // heading change came from the gyro (more trustworthy than encoders)
        public int Epoch;
    }

    [Serializable]
    public struct OdometryConfig
    {
        public float TicksPerMeter;
        public float WheelBase;
        public bool PreferImu;

        /// <summary>e-puck v1: 1000 steps per wheel turn, 41 mm wheels, 53 mm axle, no gyro.</summary>
        public static OdometryConfig Epuck => new OdometryConfig { TicksPerMeter = 7764f, WheelBase = 0.053f, PreferImu = false };
        /// <summary>The original DIY ESP32 robot (N20 encoders, MPU-6050).</summary>
        public static OdometryConfig DiyRobot => new OdometryConfig { TicksPerMeter = 3370f, WheelBase = 0.10f, PreferImu = true };
        public static OdometryConfig Default => Epuck;
    }

    /// <summary>
    /// Owner side: turns the robot's telemetry stream (encoder ticks, IMU yaw, robot clock) into
    /// <see cref="OdometrySample"/>s on this device's clock. Handles robot reboots, duplicate/old packets,
    /// int32 encoder wrap, yaw wrap at ±180° and clock offset estimation.
    /// </summary>
    public sealed class RobotOdometryIntegrator
    {
        /// <summary>Allowed robot/headset clock drift for the min-offset clock sync.</summary>
        const double DriftPerSecond = 1e-4;
        /// <summary>A telemetry gap longer than this (robot millis) re-baselines (no huge jump across a dropout).</summary>
        const uint MaxGapMillis = 2000;

        public OdometryConfig Config;
        public int Epoch { get; private set; }
        public int Reboots { get; private set; }

        bool _has;
        uint _lastMillis;
        int _lastEncL, _lastEncR;
        short _lastYawCenti;
        double _distance, _yaw;
        double _offset = double.PositiveInfinity;
        double _offsetAt;

        public RobotOdometryIntegrator(OdometryConfig config, int? epoch = null)
        {
            Config = config;
            Epoch = epoch ?? new Random().Next(1, int.MaxValue);
        }

        public bool TryAdd(in RobotTelemetry t, double receivedAt, out OdometrySample sample)
        {
            sample = default;
            bool hasEnc = (t.State & RobotStateBits.HasEncoders) != 0;
            bool hasImu = (t.State & RobotStateBits.ImuValid) != 0;
            if (!hasEnc && !hasImu) return false;

            if (_has && t.RobotMillis == _lastMillis) return false;                 // duplicate
            bool restart = !_has || t.RobotMillis < _lastMillis || t.RobotMillis - _lastMillis > MaxGapMillis;
            if (restart)
            {
                if (_has && t.RobotMillis < _lastMillis) { Reboots++; Epoch++; }   // counters restarted on the robot
                _has = true;
                _lastMillis = t.RobotMillis;
                _lastEncL = t.EncLeft;
                _lastEncR = t.EncRight;
                _lastYawCenti = t.YawCentiDeg;
                _offset = double.PositiveInfinity;
                UpdateOffset(t.RobotMillis, receivedAt);
                sample = Make(t.RobotMillis, hasImu && Config.PreferImu);
                return true;
            }

            UpdateOffset(t.RobotMillis, receivedAt);

            float tpm = Config.TicksPerMeter > 0 ? Config.TicksPerMeter : 1f;
            double dL = hasEnc ? unchecked(t.EncLeft - _lastEncL) / (double)tpm : 0;
            double dR = hasEnc ? unchecked(t.EncRight - _lastEncR) / (double)tpm : 0;
            double d = 0.5 * (dL + dR);

            double dYawCcwDeg;
            bool useImu = hasImu && Config.PreferImu;
            if (useImu || !hasEnc)
            {
                int diff = t.YawCentiDeg - _lastYawCenti;     // wrap-aware: yaw is reported in (-180°, 180°]
                if (diff > 18000) diff -= 36000;
                else if (diff < -18000) diff += 36000;
                dYawCcwDeg = diff / 100.0;
            }
            else
            {
                dYawCcwDeg = (dR - dL) / Math.Max(1e-3, Config.WheelBase) * (180.0 / Math.PI);
            }

            _distance += d;
            _yaw -= dYawCcwDeg;   // robot reports counter-clockwise positive; Unity yaw is clockwise positive
            _lastMillis = t.RobotMillis;
            _lastEncL = t.EncLeft;
            _lastEncR = t.EncRight;
            _lastYawCenti = t.YawCentiDeg;
            sample = Make(t.RobotMillis, useImu);
            return true;
        }

        OdometrySample Make(uint millis, bool imu) => new OdometrySample
        {
            Time = millis / 1000.0 + _offset,
            Distance = _distance,
            YawDegrees = _yaw,
            HasImu = imu,
            Epoch = Epoch,
        };

        /// <summary>
        /// Robot→local clock offset as the minimum observed (receive time − robot time): the sample with the least
        /// network delay. Slowly relaxed so clock drift can't freeze it.
        /// </summary>
        void UpdateOffset(uint millis, double receivedAt)
        {
            double candidate = receivedAt - millis / 1000.0;
            if (double.IsPositiveInfinity(_offset)) { _offset = candidate; _offsetAt = receivedAt; return; }
            double relaxed = _offset + DriftPerSecond * Math.Max(0, receivedAt - _offsetAt);
            if (candidate < relaxed) { _offset = candidate; _offsetAt = receivedAt; }
            else { _offset = relaxed; _offsetAt = receivedAt; }
        }
    }

    /// <summary>Receiver side: differences consecutive cumulative samples of one robot.</summary>
    public struct OdometryDelta
    {
        public double Time, Distance, YawDegrees;
        public bool HasImu;
    }

    public sealed class OdometryDifferencer
    {
        const double MaxStepMeters = 0.5, MaxStepDegrees = 120, MaxStepSeconds = 1.0;

        bool _has;
        OdometrySample _last;

        public void Reset() => _has = false;

        /// <returns>true with a delta when the sample continues the previous one.</returns>
        public bool TryAdd(in OdometrySample s, out OdometryDelta delta)
        {
            delta = default;
            if (!_has || s.Epoch != _last.Epoch)
            {
                _has = true;
                _last = s;
                return false;
            }
            if (s.Time <= _last.Time) return false;
            double d = s.Distance - _last.Distance, dy = s.YawDegrees - _last.YawDegrees, dt = s.Time - _last.Time;
            var prev = _last;
            _last = s;
            if (Math.Abs(d) > MaxStepMeters || Math.Abs(dy) > MaxStepDegrees || dt > MaxStepSeconds) return false;
            delta = new OdometryDelta { Time = s.Time, Distance = d, YawDegrees = dy, HasImu = s.HasImu && prev.HasImu };
            return true;
        }
    }
}
