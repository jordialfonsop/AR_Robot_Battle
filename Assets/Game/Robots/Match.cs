namespace ARRB.Robots
{
    /// <summary>Where a game is: everyone getting ready, the 3-2-1 countdown, or racing.</summary>
    public enum MatchPhase : byte { Lobby = 0, Countdown = 1, Racing = 2 }

    /// <summary>
    /// The game's start sequence as the driver and the HUD see it. Implemented by the networked session state
    /// (host-authoritative); null outside a game.
    /// </summary>
    public interface IMatch
    {
        bool IsActive { get; }
        MatchPhase Phase { get; }
        bool LocalReady { get; }
        int ReadyCount { get; }
        int PlayerCount { get; }
        /// <summary>Seconds until GO (negative after it), on the shared session clock.</summary>
        double SecondsToGo { get; }
        void SetLocalReady(bool ready);
    }

    public static class Match
    {
        public static IMatch Current;

        public static bool TryGetActive(out IMatch match)
        {
            match = Current;
            return match != null && match.IsActive;
        }
    }

    /// <summary>
    /// The start rules (host side, pure so they can be unit-tested):
    /// <list type="bullet">
    /// <item>Lobby: once every connected player is ready, the countdown starts.</item>
    /// <item>Countdown: if anyone un-readies (or a new player arrives not ready), back to the lobby; at zero, GO.</item>
    /// <item>Racing: stays until the host sends everyone back to the lobby.</item>
    /// </list>
    /// </summary>
    public static class MatchRules
    {
        /// <summary>3, 2, 1, GO.</summary>
        public const float CountdownSeconds = 3f;

        public static MatchPhase Next(MatchPhase phase, int players, int ready, double now, double countdownEnd)
        {
            bool allReady = players > 0 && ready >= players;
            switch (phase)
            {
                case MatchPhase.Lobby: return allReady ? MatchPhase.Countdown : MatchPhase.Lobby;
                case MatchPhase.Countdown:
                    if (!allReady) return MatchPhase.Lobby;
                    return now >= countdownEnd ? MatchPhase.Racing : MatchPhase.Countdown;
                default: return MatchPhase.Racing;
            }
        }
    }
}
