using System;
using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Tracking
{
    public enum TrackingMode
    {
        /// <summary>Never seen (since the last arena calibration).</summary>
        None,
        /// <summary>A camera fix arrived recently.</summary>
        Camera,
        /// <summary>No recent camera fix, but odometry keeps the pose accurate (occlusion).</summary>
        DeadReckoning,
        /// <summary>Too long without a fix, or the uncertainty grew too large.</summary>
        Lost,
    }

    /// <summary>
    /// Pose filter for one robot in the arena frame: an extended Kalman filter on (x, z, yaw) where
    /// <b>odometry</b> (encoders + IMU heading) drives the prediction and <b>camera fixes</b> from any headset
    /// correct it.
    ///
    /// Camera fixes arrive late (exposure → detection → network) and, from two headsets, out of order. The filter
    /// therefore keeps a short time-ordered log of events: a fix older than the newest event rewinds to the
    /// window's base state and replays every event in capture-time order, so each measurement is applied at the
    /// moment it was taken. Without odometry it degrades to a camera-only filter with a fix-derived velocity.
    /// Yaw: degrees, Unity convention (0 = +Z, clockwise positive seen from above).
    /// </summary>
    public sealed class RobotFusionFilter
    {
        // ---- measurement noise
        public float CameraPosStd = 0.01f;           // m
        public float CameraYawStdDeg = 3f;
        // ---- odometry noise
        public float DistNoiseFraction = 0.05f;      // of distance driven
        public float YawNoiseFractionImu = 0.03f;    // of turned angle, gyro
        public float YawNoiseFractionEnc = 0.15f;    // of turned angle, encoders (wheel slip)
        public float SlipYawDegPerMeter = 4f;        // extra heading noise per metre driven
        // ---- process noise without odometry (camera-only robots)
        public float MaxSpeed = 1.0f;                // m/s
        public float MaxYawRateDeg = 360f;
        // ---- robustness
        public float WindowSeconds = 1.5f;
        public float GateChi2 = 16.3f;               // 3 dof, 99.9 %
        public int OutliersBeforeReset = 3;
        // ---- modes
        public float CameraFreshSeconds = 0.3f;
        public float OdometryFreshSeconds = 0.4f;
        public float MaxDeadReckonSeconds = 6f;
        public float MaxDeadReckonStd = 0.15f;       // m
        public float MaxPredictSeconds = 0.25f;

        struct State
        {
            public double T, X, Z, Th;               // Th in radians (clockwise positive)
            public double P00, P01, P02, P11, P12, P22;
            public double LastOdo;                   // time of the last odometry applied
        }

        struct Event
        {
            public double T;
            public bool IsFix;
            public double D, DTh;                    // odometry: metres, radians
            public bool Imu;
            public double X, Z, Th, RPos, RTh;       // fix
        }

        readonly List<Event> _events = new List<Event>();
        State _base, _cur;
        bool _init;
        int _outliers;
        Vector2 _fixVel;
        double _lastFixT = double.NegativeInfinity, _lastOdoT = double.NegativeInfinity;
        double _prevFixT; Vector2 _prevFixPos; bool _hasPrevFix;

        public bool Initialized => _init;
        public double LastFixTime => _lastFixT;
        public double LastOdometryTime => _lastOdoT;
        public int AcceptedFixes { get; private set; }
        public int RejectedFixes { get; private set; }
        public int Resets { get; private set; }

        public void Reset()
        {
            _init = false;
            _events.Clear();
            _outliers = 0;
            _hasPrevFix = false;
            _fixVel = Vector2.zero;
            _lastFixT = _lastOdoT = double.NegativeInfinity;
        }

        // ------------------------------------------------------------ inputs
        /// <param name="distance">metres driven since the previous odometry sample (signed)</param>
        /// <param name="yawDeltaDegrees">heading change, clockwise positive</param>
        public void AddOdometry(double time, double distance, double yawDeltaDegrees, bool fromImu)
        {
            _lastOdoT = Math.Max(_lastOdoT, time);
            if (!_init) return;                       // nothing to integrate onto yet
            if (time < _base.T) return;               // older than the replay window
            Insert(new Event { T = time, D = distance, DTh = yawDeltaDegrees * Mathf.Deg2Rad, Imu = fromImu });
        }

        /// <returns>false if the fix was rejected as an outlier (or is too old).</returns>
        public bool AddFix(double time, Vector2 position, float yawDegrees, float posStd = -1, float yawStdDeg = -1)
        {
            double rPos = posStd > 0 ? posStd : CameraPosStd;
            double rTh = (yawStdDeg > 0 ? yawStdDeg : CameraYawStdDeg) * Mathf.Deg2Rad;
            var ev = new Event { T = time, IsFix = true, X = position.x, Z = position.y, Th = yawDegrees * Mathf.Deg2Rad, RPos = rPos, RTh = rTh };

            if (!_init)
            {
                InitFrom(ev);
                return true;
            }
            if (time < _base.T) return false;

            // Gate against the state predicted to the fix time.
            var at = StateAt(time);
            if (Mahalanobis2(at, ev) > GateChi2)
            {
                RejectedFixes++;
                if (++_outliers >= OutliersBeforeReset)
                {
                    Resets++;                          // robot was moved by hand / filter diverged: start over
                    InitFrom(ev);
                    return true;
                }
                return false;
            }
            _outliers = 0;
            AcceptedFixes++;
            UpdateFixVelocity(time, position);
            _lastFixT = Math.Max(_lastFixT, time);
            Insert(ev);
            return true;
        }

        // ------------------------------------------------------------ outputs
        public bool TryGetPose(double now, out Vector2 position, out float yawDegrees, out Vector2 velocity,
            out float posStd, out float yawStdDeg)
        {
            position = default; yawDegrees = 0; velocity = default; posStd = yawStdDeg = float.PositiveInfinity;
            if (!_init) return false;

            var s = _cur;
            double dt = Math.Max(0, Math.Min(now - s.T, MaxPredictSeconds));
            bool odoFresh = now - _lastOdoT <= OdometryFreshSeconds;
            double yawRate = 0;
            velocity = odoFresh ? OdometryVelocity(out yawRate) : _fixVel;
            double th = s.Th + yawRate * dt;
            position = new Vector2((float)(s.X + velocity.x * dt), (float)(s.Z + velocity.y * dt));
            yawDegrees = TagGeometry.WrapDegrees((float)(th * Mathf.Rad2Deg));
            posStd = (float)Math.Sqrt(Math.Max(s.P00, s.P11));
            yawStdDeg = (float)(Math.Sqrt(s.P22) * Mathf.Rad2Deg);
            return true;
        }

        public TrackingMode GetMode(double now)
        {
            if (!_init) return TrackingMode.None;
            if (now - _lastFixT <= CameraFreshSeconds) return TrackingMode.Camera;
            bool odoFresh = now - _lastOdoT <= OdometryFreshSeconds;
            double posStd = Math.Sqrt(Math.Max(_cur.P00, _cur.P11));
            if (odoFresh && now - _lastFixT <= MaxDeadReckonSeconds && posStd <= MaxDeadReckonStd)
                return TrackingMode.DeadReckoning;
            return TrackingMode.Lost;
        }

        // ------------------------------------------------------------ internals
        void InitFrom(in Event fix)
        {
            _events.Clear();
            _base = new State
            {
                T = fix.T, X = fix.X, Z = fix.Z, Th = fix.Th,
                P00 = fix.RPos * fix.RPos, P11 = fix.RPos * fix.RPos, P22 = fix.RTh * fix.RTh,
                LastOdo = double.NegativeInfinity,
            };
            _cur = _base;
            _init = true;
            _outliers = 0;
            _hasPrevFix = false;
            _fixVel = Vector2.zero;
            _lastFixT = fix.T;
            UpdateFixVelocity(fix.T, new Vector2((float)fix.X, (float)fix.Z));
        }

        void Insert(in Event ev)
        {
            int i = _events.Count;
            while (i > 0 && _events[i - 1].T > ev.T) i--;
            _events.Insert(i, ev);

            if (i == _events.Count - 1 && ev.T >= _cur.T)
                Apply(ref _cur, ev);                  // in order: incremental
            else
                Replay();                             // late event: rewind and replay in time order

            // Fold events that left the replay window into the base state.
            double horizon = _events[_events.Count - 1].T - WindowSeconds;
            int fold = 0;
            while (fold < _events.Count - 1 && _events[fold].T < horizon) Apply(ref _base, _events[fold++]);
            if (fold > 0) _events.RemoveRange(0, fold);
        }

        void Replay()
        {
            _cur = _base;
            foreach (var e in _events) Apply(ref _cur, e);
        }

        State StateAt(double t)
        {
            // State predicted to time t from everything up to t (does not modify the filter).
            var s = _base;
            foreach (var e in _events)
            {
                if (e.T > t) break;
                Apply(ref s, e);
            }
            Advance(ref s, t);
            return s;
        }

        void Apply(ref State s, in Event e)
        {
            Advance(ref s, e.T);
            if (e.IsFix) Correct(ref s, e);
            else Predict(ref s, e);
        }

        /// <summary>Time-based process noise for the gap since the last event (large without odometry).</summary>
        void Advance(ref State s, double t)
        {
            double dt = t - s.T;
            if (dt <= 0) return;
            s.T = t;
            bool odometryCovers = t - s.LastOdo <= OdometryFreshSeconds;
            if (odometryCovers)
            {
                double q = 0.01 * 0.01 * dt;          // small drift between odometry samples
                s.P00 += q; s.P11 += q; s.P22 += (2 * Mathf.Deg2Rad) * (2 * Mathf.Deg2Rad) * dt;
            }
            else
            {
                double qp = MaxSpeed * dt; qp *= qp;  // could have moved this far
                double qy = MaxYawRateDeg * Mathf.Deg2Rad * dt; qy *= qy;
                s.P00 += qp; s.P11 += qp; s.P22 += qy;
            }
        }

        void Predict(ref State s, in Event e)
        {
            double thm = s.Th + 0.5 * e.DTh;
            double sin = Math.Sin(thm), cos = Math.Cos(thm);
            s.X += e.D * sin;
            s.Z += e.D * cos;
            s.Th += e.DTh;
            s.LastOdo = e.T;

            // P = F P F^T + Q, F = [[1,0,d cos],[0,1,-d sin],[0,0,1]]
            double a = e.D * cos, b = -e.D * sin;
            double p00 = s.P00 + 2 * a * s.P02 + a * a * s.P22;
            double p01 = s.P01 + a * s.P12 + b * s.P02 + a * b * s.P22;
            double p02 = s.P02 + a * s.P22;
            double p11 = s.P11 + 2 * b * s.P12 + b * b * s.P22;
            double p12 = s.P12 + b * s.P22;

            double sd = DistNoiseFraction * Math.Abs(e.D) + 0.0005;
            double sth = (e.Imu ? YawNoiseFractionImu : YawNoiseFractionEnc) * Math.Abs(e.DTh)
                         + SlipYawDegPerMeter * Mathf.Deg2Rad * Math.Abs(e.D) + 0.1 * Mathf.Deg2Rad;
            s.P00 = p00 + sd * sd; s.P01 = p01; s.P02 = p02;
            s.P11 = p11 + sd * sd; s.P12 = p12;
            s.P22 += sth * sth;
        }

        void Correct(ref State s, in Event e)
        {
            // H = I. S = P + R, K = P S^-1.
            double y0 = e.X - s.X, y1 = e.Z - s.Z, y2 = WrapRad(e.Th - s.Th);
            double r0 = e.RPos * e.RPos, r2 = e.RTh * e.RTh;
            if (!Invert(s.P00 + r0, s.P01, s.P02, s.P11 + r0, s.P12, s.P22 + r2, out var si)) return;

            // K = P * Sinv (3x3, P symmetric, Sinv symmetric)
            double[] P = { s.P00, s.P01, s.P02, s.P01, s.P11, s.P12, s.P02, s.P12, s.P22 };
            double[] S = { si[0], si[1], si[2], si[1], si[3], si[4], si[2], si[4], si[5] };
            var K = new double[9];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    K[r * 3 + c] = P[r * 3] * S[c] + P[r * 3 + 1] * S[3 + c] + P[r * 3 + 2] * S[6 + c];

            s.X += K[0] * y0 + K[1] * y1 + K[2] * y2;
            s.Z += K[3] * y0 + K[4] * y1 + K[5] * y2;
            s.Th = WrapRad(s.Th + K[6] * y0 + K[7] * y1 + K[8] * y2);

            // P = (I - K) P
            var N = new double[9];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    N[r * 3 + c] = P[r * 3 + c] - (K[r * 3] * P[c] + K[r * 3 + 1] * P[3 + c] + K[r * 3 + 2] * P[6 + c]);
            s.P00 = N[0]; s.P01 = 0.5 * (N[1] + N[3]); s.P02 = 0.5 * (N[2] + N[6]);
            s.P11 = N[4]; s.P12 = 0.5 * (N[5] + N[7]); s.P22 = N[8];
        }

        double Mahalanobis2(in State s, in Event e)
        {
            double y0 = e.X - s.X, y1 = e.Z - s.Z, y2 = WrapRad(e.Th - s.Th);
            double r0 = e.RPos * e.RPos, r2 = e.RTh * e.RTh;
            if (!Invert(s.P00 + r0, s.P01, s.P02, s.P11 + r0, s.P12, s.P22 + r2, out var si)) return 0;
            return y0 * (si[0] * y0 + si[1] * y1 + si[2] * y2)
                 + y1 * (si[1] * y0 + si[3] * y1 + si[4] * y2)
                 + y2 * (si[2] * y0 + si[4] * y1 + si[5] * y2);
        }

        /// <summary>Inverse of a symmetric 3x3 [a b c; b d e; c e f], returned as (00,01,02,11,12,22).</summary>
        static bool Invert(double a, double b, double c, double d, double e, double f, out double[] inv)
        {
            double A = d * f - e * e, B = c * e - b * f, C = b * e - c * d;
            double det = a * A + b * B + c * C;
            inv = null;
            if (Math.Abs(det) < 1e-18) return false;
            double k = 1.0 / det;
            inv = new[] { A * k, B * k, C * k, (a * f - c * c) * k, (b * c - a * e) * k, (a * d - b * b) * k };
            return true;
        }

        static double WrapRad(double a)
        {
            a %= 2 * Math.PI;
            if (a > Math.PI) a -= 2 * Math.PI;
            else if (a <= -Math.PI) a += 2 * Math.PI;
            return a;
        }

        Vector2 OdometryVelocity(out double yawRate)
        {
            // Mean velocity over the most recent odometry (≈ last 0.25 s), in arena coordinates.
            double t1 = double.NegativeInfinity, t0 = double.PositiveInfinity, dist = 0, dth = 0;
            double th = _cur.Th;
            for (int i = _events.Count - 1; i >= 0; i--)
            {
                var e = _events[i];
                if (e.IsFix) continue;
                if (double.IsNegativeInfinity(t1)) t1 = e.T;
                if (t1 - e.T > 0.25) break;
                t0 = e.T;
                dist += e.D;
                dth += e.DTh;
            }
            yawRate = 0;
            if (double.IsNegativeInfinity(t1) || t1 - t0 < 1e-3) return Vector2.zero;
            double span = t1 - t0;
            double v = dist / span;
            yawRate = dth / span;
            return new Vector2((float)(v * Math.Sin(th)), (float)(v * Math.Cos(th)));
        }

        void UpdateFixVelocity(double t, Vector2 p)
        {
            if (_hasPrevFix)
            {
                double dt = t - _prevFixT;
                if (dt > 0.02 && dt < 0.5)
                {
                    var v = (p - _prevFixPos) / (float)dt;
                    _fixVel = Vector2.Lerp(_fixVel, Vector2.ClampMagnitude(v, MaxSpeed), 0.3f);
                }
                else if (dt >= 0.5) _fixVel = Vector2.zero;
                if (dt <= 0.02) return;              // keep the older reference for a meaningful baseline
            }
            _hasPrevFix = true;
            _prevFixT = t;
            _prevFixPos = p;
        }
    }
}
