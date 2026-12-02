namespace ARRB.Robots
{
    public enum RobotClaimDecision
    {
        /// <summary>This player may drive the robot.</summary>
        Granted,
        /// <summary>Nobody has it yet, or our request is in flight: ask and wait.</summary>
        Pending,
        /// <summary>Another player owns it.</summary>
        Denied,
    }

    /// <summary>
    /// Optional arbiter between players for who may claim which robot, and whether motors may run.
    /// Without one (single player / offline) <see cref="RobotDriver"/> claims robots directly.
    /// The multiplayer session installs one in <see cref="RobotClaimGate.Current"/> (host-authoritative).
    /// </summary>
    public interface IRobotClaimGate
    {
        bool IsActive { get; }
        RobotClaimDecision Query(byte robotId);
        /// <summary>Ask for the robot. Idempotent; safe to call every frame.</summary>
        void Request(byte robotId);
        void Release(byte robotId);
        /// <summary>The session (e.g. the host between rounds) can freeze robots.</summary>
        bool MotorsAllowed(byte robotId);
        int SpeedCapPct(byte robotId);
    }

    public static class RobotClaimGate
    {
        public static IRobotClaimGate Current;

        public static bool TryGetActive(out IRobotClaimGate gate)
        {
            gate = Current;
            return gate != null && gate.IsActive;
        }
    }
}
