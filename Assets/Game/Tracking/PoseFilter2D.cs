using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Alpha-beta filter for a robot's 2D pose (position on the arena floor + yaw), with outlier gating
    /// and short-horizon prediction to hide camera/detection latency. Times are in seconds.
    /// </summary>
    public sealed class PoseFilter2D
    {
        public float PositionAlpha = 0.65f;
        public float PositionBeta = 0.15f;
        public float YawAlpha = 0.6f;
        public float YawBeta = 0.1f;
        /// <summary>Measurements further than this from the prediction are treated as outliers.</summary>
        public float GateMeters = 0.25f;
        public float GateDegrees = 60f;
        /// <summary>After this many consecutive outliers the filter re-initialises on the new measurement.</summary>
        public int OutliersBeforeReset = 3;
        public float MaxSpeed = 2.5f;          // m/s
        public float MaxYawRate = 720f;        // deg/s
        public float MaxPredictSeconds = 0.25f;

        public bool Initialized { get; private set; }
        public double LastTime { get; private set; }
        public Vector2 Position { get; private set; }
        public Vector2 Velocity { get; private set; }
        public float YawDegrees { get; private set; }
        public float YawRate { get; private set; }
        public int ConsecutiveOutliers { get; private set; }

        public void Reset()
        {
            Initialized = false;
            Velocity = Vector2.zero;
            YawRate = 0;
            ConsecutiveOutliers = 0;
        }

        /// <returns>false if the measurement was rejected as an outlier.</returns>
        public bool Update(Vector2 position, float yawDegrees, double time)
        {
            if (!Initialized)
            {
                Init(position, yawDegrees, time);
                return true;
            }

            float dt = (float)(time - LastTime);
            if (dt < -0.05f)
                return false;            // much older than what we already have
            dt = Mathf.Max(dt, 1e-3f);

            Vector2 predPos = Position + Velocity * dt;
            float predYaw = YawDegrees + YawRate * dt;
            Vector2 r = position - predPos;
            float ry = TagGeometry.WrapDegrees(yawDegrees - predYaw);

            if (r.magnitude > GateMeters + MaxSpeed * dt || Mathf.Abs(ry) > GateDegrees + MaxYawRate * dt)
            {
                if (++ConsecutiveOutliers >= OutliersBeforeReset)
                {
                    Init(position, yawDegrees, time);
                    return true;
                }
                return false;
            }
            ConsecutiveOutliers = 0;

            Position = predPos + PositionAlpha * r;
            Velocity = Vector2.ClampMagnitude(Velocity + (PositionBeta / dt) * r, MaxSpeed);
            YawDegrees = TagGeometry.WrapDegrees(predYaw + YawAlpha * ry);
            YawRate = Mathf.Clamp(YawRate + (YawBeta / dt) * ry, -MaxYawRate, MaxYawRate);
            LastTime = time;
            return true;
        }

        public void Predict(double time, out Vector2 position, out float yawDegrees)
        {
            float dt = Mathf.Clamp((float)(time - LastTime), 0f, MaxPredictSeconds);
            position = Position + Velocity * dt;
            yawDegrees = TagGeometry.WrapDegrees(YawDegrees + YawRate * dt);
        }

        void Init(Vector2 position, float yawDegrees, double time)
        {
            Initialized = true;
            Position = position;
            YawDegrees = TagGeometry.WrapDegrees(yawDegrees);
            Velocity = Vector2.zero;
            YawRate = 0;
            LastTime = time;
            ConsecutiveOutliers = 0;
        }
    }
}
