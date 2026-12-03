using System.Collections.Generic;
using UnityEngine;

namespace ARRB.Robots
{
    /// <summary>State of a simulated robot as shown to its driver.</summary>
    public struct VirtualRobotStatus
    {
        public bool Enabled;
        public bool Failsafe;
        public int LeftOut, RightOut;   // -100..100
    }

    /// <summary>
    /// Bridge between <see cref="RobotDriver"/> and simulated robots (installed by the multiplayer session when the
    /// host turns "virtual robots" on). Driving input goes through the network to the host, which runs the
    /// simulation, so controls and netcode can be tested without hardware.
    /// </summary>
    public interface IVirtualRobots
    {
        bool IsActive { get; }
        IReadOnlyList<byte> RobotIds { get; }
        /// <summary>Owner -> host. Rate-limited by the implementation; safe to call every frame.</summary>
        void Drive(byte robotId, float throttle, float steer, bool enabled, int speedCapPct);
        bool TryGetStatus(byte robotId, out VirtualRobotStatus status);
        void EstopAll();
    }

    public static class VirtualRobotsBridge
    {
        public static IVirtualRobots Current;
        public static bool IsActive => Current != null && Current.IsActive;
    }

    /// <summary>While a menu owns the controllers, driving input is ignored.</summary>
    public static class InputFocus
    {
        public static bool MenuOpen;
        /// <summary>Frame the menu closed: the button press that closed it must not also reach the game.</summary>
        public static int MenuClosedFrame = -1;
        public static bool BlocksGameInput => MenuOpen || Time.frameCount == MenuClosedFrame;

        public static void SetMenuOpen(bool open)
        {
            if (MenuOpen && !open) MenuClosedFrame = Time.frameCount;
            MenuOpen = open;
        }
    }

    /// <summary>
    /// Simulated e-puck with the same behaviour as a real robot behind the bridge (docs/PROTOCOL.md):
    /// arcade mix, speed cap, 400 %/s ramp, motors stop 250 ms after the last drive command, and the robot
    /// disables itself 1 s after the last command. Kinematics like tools/arrb/sim.py; kept inside the arena.
    /// Pose in arena coordinates: metres, yaw degrees (0 = +Z, clockwise positive).
    /// </summary>
    public sealed class VirtualRobotModel
    {
        public const double DriveTimeout = 0.25, ControlTimeout = 1.0;
        public const float RampPctPerS = 400f;

        public readonly byte RobotId;
        // e-puck v1: 1000 steps/s max = 12.9 cm/s, 53 mm axle, 74 mm body
        public float MaxSpeed = 0.129f;    // m/s at 100 %
        public float WheelBase = 0.053f;
        public float Radius = 0.037f;

        public Vector2 Position;
        public float YawDegrees;
        public bool Enabled { get; private set; }
        public bool Failsafe { get; private set; }
        public float LeftOut { get; private set; }
        public float RightOut { get; private set; }
        /// <summary>Cumulative odometry (like the robot's encoders + gyro): distance and clockwise yaw.</summary>
        public double Distance { get; private set; }
        public double YawTotal { get; private set; }

        float _throttle, _steer;
        int _cap = 100;
        double _lastCommand = double.NegativeInfinity;

        public VirtualRobotModel(byte robotId) { RobotId = robotId; }

        public void Command(double now, float throttle, float steer, bool enable, int speedCapPct)
        {
            _throttle = Mathf.Clamp(throttle, -1f, 1f) * 100f;
            _steer = Mathf.Clamp(steer, -1f, 1f) * 100f;
            _cap = Mathf.Clamp(speedCapPct, 0, 100);
            Enabled = enable;
            _lastCommand = now;
        }

        public void Estop()
        {
            Enabled = false;
            LeftOut = RightOut = 0;
        }

        public void Place(Vector2 position, float yawDegrees)
        {
            Position = position;
            YawDegrees = yawDegrees;
            LeftOut = RightOut = 0;
        }

        /// <param name="arenaHalfSize">Half the arena size (x, z); the robot centre stays Radius inside it.</param>
        public void Step(double now, float dt, Vector2 arenaHalfSize)
        {
            if (Enabled && now - _lastCommand > ControlTimeout) Enabled = false;
            bool fresh = now - _lastCommand <= DriveTimeout;
            Failsafe = Enabled && !fresh;

            if (!Enabled || !fresh)
            {
                LeftOut = RightOut = 0;
            }
            else
            {
                float l = _throttle + _steer, r = _throttle - _steer;
                float m = Mathf.Max(Mathf.Abs(l), Mathf.Abs(r));
                if (m > 100f) { l *= 100f / m; r *= 100f / m; }
                float k = _cap / 100f;
                float step = RampPctPerS * dt;
                LeftOut += Mathf.Clamp(l * k - LeftOut, -step, step);
                RightOut += Mathf.Clamp(r * k - RightOut, -step, step);
            }

            float vl = LeftOut / 100f * MaxSpeed, vr = RightOut / 100f * MaxSpeed;
            float v = 0.5f * (vl + vr);
            float wDeg = (vl - vr) / WheelBase * Mathf.Rad2Deg;      // left faster -> turns right (clockwise)
            float mid = (YawDegrees + 0.5f * wDeg * dt) * Mathf.Deg2Rad;
            Position += new Vector2(Mathf.Sin(mid), Mathf.Cos(mid)) * (v * dt);
            YawDegrees = WrapDegrees(YawDegrees + wDeg * dt);
            Distance += v * dt;
            YawTotal += wDeg * dt;

            Vector2 lim = new Vector2(Mathf.Max(0, arenaHalfSize.x - Radius), Mathf.Max(0, arenaHalfSize.y - Radius));
            Position = new Vector2(Mathf.Clamp(Position.x, -lim.x, lim.x), Mathf.Clamp(Position.y, -lim.y, lim.y));
        }

        /// <summary>Pushes two overlapping robots apart (equal share).</summary>
        public static void Separate(VirtualRobotModel a, VirtualRobotModel b)
        {
            Vector2 d = b.Position - a.Position;
            float min = a.Radius + b.Radius, dist = d.magnitude;
            if (dist >= min) return;
            Vector2 n = dist > 1e-5f ? d / dist : Vector2.right;
            float push = 0.5f * (min - dist);
            a.Position -= n * push;
            b.Position += n * push;
        }

        static float WrapDegrees(float a)
        {
            a %= 360f;
            if (a > 180f) a -= 360f;
            else if (a <= -180f) a += 360f;
            return a;
        }
    }
}
