using System.Collections.Generic;
using ARRB.Robots;
using ARRB.Tracking;
using ARRB.Visuals;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>
    /// Lets the players in a game see each other's driving rigs: every headset sends its wheel, lever, key and
    /// controller poses in the shared arena frame (<see cref="PlayerRigState"/>), and draws everyone else's where they
    /// really are (<see cref="RemoteRig"/>). Created by <see cref="NetSessionState"/> while a game is running.
    /// <list type="bullet">
    /// <item>Only while this headset's arena is set: without it there's no shared frame to place anything in.</item>
    /// <item>~20 updates a second, unreliable (a lost one is simply replaced by the next); the rig glides between them.</item>
    /// <item>A player who stops sending (left, crashed, lost the arena) fades out after a second and a half.</item>
    /// </list>
    /// </summary>
    public sealed class RemoteRigs : MonoBehaviour
    {
        public const float SendHz = 20f;
        const float StaleSeconds = 1.5f, ForgetSeconds = 15f;

        NetSessionState _session;
        ArenaFrame _arena;
        RobotTracker _tracker;
        float _nextSend;
        uint _sequence;

        sealed class Entry
        {
            public RemoteRig Rig;
            public float LastHeard;
            public uint LastSequence;
        }

        readonly Dictionary<ulong, Entry> _rigs = new Dictionary<ulong, Entry>();
        readonly List<ulong> _drop = new List<ulong>();

        /// <summary>How many other players' rigs are being drawn right now.</summary>
        public int VisibleCount { get; private set; }

        public void Init(NetSessionState session, ArenaFrame arena)
        {
            _session = session;
            _arena = arena;
            _tracker = FindFirstObjectByType<RobotTracker>();
            _session.RigReceived += OnRig;
        }

        void OnDestroy()
        {
            if (_session != null) _session.RigReceived -= OnRig;
            foreach (var e in _rigs.Values) e.Rig.Dispose();
            _rigs.Clear();
        }

        bool ArenaReady => _arena != null && _arena.IsCalibrated;

        void OnRig(PlayerRigState state)
        {
            if (_session == null || state.Sender == _session.NetworkManager.LocalClientId) return;
            if (!_rigs.TryGetValue(state.Sender, out var e))
            {
                var mat = SteeringWheel.RigMaterial;
                if (mat == null) return;   // no wheel in this scene: nothing to draw with
                e = new Entry { Rig = new RemoteRig("player " + state.Sender, mat) };
                _rigs[state.Sender] = e;
                Debug.Log($"[ARRB] Showing player {state.Sender}'s wheel and controllers");
            }
            // Unreliable: drop anything older than what we already have (a wrapped counter still compares right).
            if (e.LastHeard > 0f && (int)(state.Sequence - e.LastSequence) <= 0) return;
            e.LastSequence = state.Sequence;
            e.LastHeard = Time.unscaledTime;
            if (ArenaReady) e.Rig.SetTarget(state.ToWorld(_arena.transform));
        }

        void LateUpdate()
        {
            if (_session == null || !_session.IsSpawned) return;
            float now = Time.unscaledTime, dt = Time.unscaledDeltaTime;

            // Send ours (late in the frame, after the wheel has moved).
            if (ArenaReady && now >= _nextSend && SteeringWheel.TryGetSnapshot(out var mine))
            {
                _nextSend = now + 1f / SendHz;
                var st = PlayerRigState.FromWorld(mine, _arena.transform);
                st.Sender = _session.NetworkManager.LocalClientId;
                st.Sequence = ++_sequence;
                _session.SendRig(st);
            }

            // Draw theirs.
            int visible = 0;
            _drop.Clear();
            foreach (var kv in _rigs)
            {
                var e = kv.Value;
                float age = now - e.LastHeard;
                bool show = ArenaReady && age < StaleSeconds;
                if (show) visible++;
                e.Rig.SetHub(e.Rig.RobotId, HubColor(e.Rig.RobotId));
                e.Rig.Tick(dt, show);
                if (age > ForgetSeconds) _drop.Add(kv.Key);
            }
            foreach (var id in _drop)
            {
                _rigs[id].Rig.Dispose();
                _rigs.Remove(id);
            }
            VisibleCount = visible;
        }

        Color32 HubColor(int robotId)
        {
            if (_tracker != null)
                foreach (var b in _tracker.Bindings)
                    if (b.RobotId == robotId) return b.Color;
            return LowPolyMesh.Hex(0x7FE7FF);
        }
    }
}
