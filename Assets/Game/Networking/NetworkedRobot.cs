using System.Collections.Generic;
using ARRB.Robots;
using ARRB.Tracking;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>Robot pose as replicated by the host (arena frame).</summary>
    public struct RobotPoseNet : INetworkSerializeByMemcpy
    {
        public float X, Z, Yaw, VelX, VelZ;
        public double ServerTime;     // when this pose was valid (server clock)
        public float SecondsSinceSeen;
        public float PositionStd;
        public byte HasPose, Tracked, Mode, HasOdometry;
    }

    /// <summary>Simulated robot state shown to its driver (virtual robots mode).</summary>
    public struct VirtualStateNet : INetworkSerializeByMemcpy
    {
        public byte Enabled, Failsafe;
        public sbyte LeftOut, RightOut;
    }

    /// <summary>Pure ownership rule (unit-tested): who may take a robot.</summary>
    public static class RobotOwnership
    {
        public const ulong None = ulong.MaxValue;

        public static bool CanClaim(ulong currentOwner, ulong requester, bool ownerConnected) =>
            currentOwner == None || currentOwner == requester || !ownerConnected;
    }

    /// <summary>
    /// One per physical robot (in-scene NetworkObject). Host-authoritative:
    /// - ownership: which player may drive it (players ask with <see cref="Request"/>);
    /// - motors allowed / speed cap: lets the host freeze robots (game phases later);
    /// - pose: the host's fused pose, replicated to everyone;
    /// - observations: clients send what their own camera sees so the host can fuse it.
    /// </summary>
    public sealed class NetworkedRobot : NetworkBehaviour
    {
        [SerializeField] byte robotId = 1;
        [Tooltip("Host pose broadcast rate.")]
        [SerializeField] float poseSendHz = 20f;

        public static readonly Dictionary<byte, NetworkedRobot> Spawned = new Dictionary<byte, NetworkedRobot>();

        public byte RobotId => robotId;

        public readonly NetworkVariable<ulong> Owner = new NetworkVariable<ulong>(RobotOwnership.None);
        public readonly NetworkVariable<bool> MotorsAllowed = new NetworkVariable<bool>(true);
        public readonly NetworkVariable<byte> SpeedCapPct = new NetworkVariable<byte>(100);
        public readonly NetworkVariable<RobotPoseNet> Pose = new NetworkVariable<RobotPoseNet>();
        public readonly NetworkVariable<VirtualStateNet> VirtualState = new NetworkVariable<VirtualStateNet>();

        float _nextVirtualSend;

        public int ObservationsReceived { get; private set; }
        public int ObservationsSent { get; private set; }
        public int OdometrySent { get; private set; }
        public int OdometryReceived { get; private set; }

        RobotTracker _tracker;
        float _nextPoseSend;
        float _lastRequestTime = -10f;

        public override void OnNetworkSpawn()
        {
            Spawned[robotId] = this;
            _tracker = FindFirstObjectByType<RobotTracker>();
            if (_tracker != null)
            {
                _tracker.Observed += OnLocalObservation;
                _tracker.LocalOdometry += OnLocalOdometry;
                _tracker.RegisterRemotePose(robotId, TryGetRemotePose);
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Spawned.TryGetValue(robotId, out var r) && r == this) Spawned.Remove(robotId);
            if (_tracker != null)
            {
                _tracker.Observed -= OnLocalObservation;
                _tracker.LocalOdometry -= OnLocalOdometry;
                _tracker.RegisterRemotePose(robotId, null);
            }
        }

        // ------------------------------------------------------------ ownership
        public void Request()
        {
            if (!IsSpawned || Time.unscaledTime - _lastRequestTime < 0.5f) return;
            _lastRequestTime = Time.unscaledTime;
            RequestOwnershipRpc();
        }

        public void Release()
        {
            if (IsSpawned && Owner.Value == NetworkManager.LocalClientId) ReleaseOwnershipRpc();
        }

        [Rpc(SendTo.Server)]
        void RequestOwnershipRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            ulong owner = Owner.Value;
            bool ownerConnected = owner != RobotOwnership.None && NetworkManager.ConnectedClients.ContainsKey(owner);
            if (RobotOwnership.CanClaim(owner, sender, ownerConnected) && owner != sender)
            {
                Owner.Value = sender;
                Debug.Log($"[ARRB] Robot {robotId} -> player {sender}");
            }
        }

        [Rpc(SendTo.Server)]
        void ReleaseOwnershipRpc(RpcParams rpcParams = default)
        {
            if (Owner.Value == rpcParams.Receive.SenderClientId) Owner.Value = RobotOwnership.None;
        }

        /// <summary>Server: free robots owned by a player who left.</summary>
        public void ServerReleaseIfOwnedBy(ulong clientId)
        {
            if (IsServer && Owner.Value == clientId) Owner.Value = RobotOwnership.None;
        }

        // ------------------------------------------------------------ pose replication
        void Update()
        {
            if (!IsSpawned || !IsServer || _tracker == null) return;
            if (Time.unscaledTime < _nextPoseSend) return;
            _nextPoseSend = Time.unscaledTime + 1f / Mathf.Max(1f, poseSendHz);

            _tracker.TryGetRobot(robotId, out var s, includeRemote: false);
            Pose.Value = new RobotPoseNet
            {
                X = s.ArenaPosition.x, Z = s.ArenaPosition.y, Yaw = s.ArenaYaw,
                VelX = s.ArenaVelocity.x, VelZ = s.ArenaVelocity.y,
                ServerTime = NetClock.ServerNow,
                SecondsSinceSeen = s.HasPose ? Mathf.Min(s.SecondsSinceSeen, 999f) : 999f,
                PositionStd = s.HasPose ? Mathf.Min(s.PositionStd, 99f) : 99f,
                HasPose = (byte)(s.HasPose ? 1 : 0),
                Tracked = (byte)(s.IsTracked ? 1 : 0),
                Mode = (byte)s.Mode,
                HasOdometry = (byte)(s.HasOdometry ? 1 : 0),
            };
        }

        /// <summary>Clients: the host's pose, predicted to now. Arena fields only.</summary>
        bool TryGetRemotePose(out TrackedRobotState state)
        {
            state = default;
            if (!IsSpawned || IsServer) return false;
            var p = Pose.Value;
            if (p.HasPose == 0) return false;
            float age = (float)(NetClock.ServerNow - p.ServerTime);
            float dt = Mathf.Clamp(age, 0f, 0.25f);
            state.RobotId = robotId;
            state.HasPose = true;
            state.SecondsSinceSeen = p.SecondsSinceSeen + Mathf.Max(0f, age);
            state.IsTracked = p.Tracked != 0 && age < 1f;
            state.Mode = age < 1f ? (TrackingMode)p.Mode : TrackingMode.Lost;
            state.PositionStd = p.PositionStd;
            state.HasOdometry = p.HasOdometry != 0;
            state.ArenaVelocity = new Vector2(p.VelX, p.VelZ);
            state.ArenaPosition = new Vector2(p.X, p.Z) + state.ArenaVelocity * dt;
            state.ArenaYaw = p.Yaw;
            return true;
        }

        // ------------------------------------------------------------ observations (client -> host)
        void OnLocalObservation(RobotObservation o)
        {
            if (!IsSpawned || IsServer || o.RobotId != robotId) return;
            var arena = _tracker.Arena;
            if (arena == null || !arena.IsCalibrated) return;   // our arena frame isn't aligned yet
            ObservationsSent++;
            SubmitObservationRpc(o.ArenaPosition, o.ArenaYaw, NetClock.TrackingToServer(o.CaptureTime), o.SizeError);
        }

        // ------------------------------------------------------------ virtual robots (owner -> host simulation)
        /// <summary>Owner: send drive input for the simulated robot (30 Hz, unreliable; the sim has the firmware's failsafes).</summary>
        public void SendVirtualDrive(float throttle, float steer, bool enabled, int speedCapPct)
        {
            if (!IsSpawned || Time.unscaledTime < _nextVirtualSend) return;
            _nextVirtualSend = Time.unscaledTime + 1f / 30f;
            VirtualDriveRpc((sbyte)Mathf.RoundToInt(Mathf.Clamp(throttle, -1f, 1f) * 100f),
                (sbyte)Mathf.RoundToInt(Mathf.Clamp(steer, -1f, 1f) * 100f), enabled, (byte)Mathf.Clamp(speedCapPct, 0, 100));
        }

        public void SendVirtualEstop()
        {
            if (IsSpawned) VirtualEstopRpc();
        }

        [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable)]
        void VirtualDriveRpc(sbyte throttle, sbyte steer, bool enabled, byte speedCap, RpcParams rpcParams = default)
        {
            if (rpcParams.Receive.SenderClientId != Owner.Value) return;   // only the robot's owner drives it
            bool allowed = MotorsAllowed.Value;
            VirtualRobotSimulator.Instance?.Command(robotId, throttle / 100f, steer / 100f, enabled && allowed,
                Mathf.Min(speedCap, SpeedCapPct.Value));
        }

        [Rpc(SendTo.Server)]
        void VirtualEstopRpc() => VirtualRobotSimulator.Instance?.EstopAll();

        /// <summary>Server: publish the simulated robot's motor state for its driver's status panel.</summary>
        public void PublishVirtualState(ARRB.Robots.VirtualRobotModel m)
        {
            var v = new VirtualStateNet
            {
                Enabled = (byte)(m.Enabled ? 1 : 0), Failsafe = (byte)(m.Failsafe ? 1 : 0),
                LeftOut = (sbyte)Mathf.RoundToInt(m.LeftOut), RightOut = (sbyte)Mathf.RoundToInt(m.RightOut),
            };
            var cur = VirtualState.Value;
            if (cur.Enabled != v.Enabled || cur.Failsafe != v.Failsafe || cur.LeftOut != v.LeftOut || cur.RightOut != v.RightOut)
                VirtualState.Value = v;
        }

        // ------------------------------------------------------------ odometry (owner client -> host)
        // Cumulative values, so dropped unreliable packets lose nothing; the host differences them.
        void OnLocalOdometry(int id, OdometrySample s)
        {
            if (!IsSpawned || IsServer || id != robotId) return;
            OdometrySent++;
            SubmitOdometryRpc(NetClock.TrackingToServer(s.Time), s.Distance, s.YawDegrees, s.HasImu, s.Epoch);
        }

        [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable)]
        void SubmitOdometryRpc(double serverTime, double distance, double yawDegrees, bool hasImu, int epoch)
        {
            if (_tracker == null) return;
            OdometryReceived++;
            _tracker.IngestRemoteOdometry(robotId, new OdometrySample
            {
                Time = NetClock.ServerToTracking(serverTime), Distance = distance, YawDegrees = yawDegrees,
                HasImu = hasImu, Epoch = epoch,
            });
        }

        [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable)]
        void SubmitObservationRpc(Vector2 arenaPos, float arenaYaw, double captureServerTime, float sizeError)
        {
            if (_tracker == null) return;
            ObservationsReceived++;
            _tracker.IngestArenaObservation(robotId, arenaPos, arenaYaw, NetClock.ServerToTracking(captureServerTime), sizeError);
        }
    }

    /// <summary><see cref="IRobotClaimGate"/> backed by <see cref="NetworkedRobot"/> ownership.</summary>
    public sealed class NetworkClaimGate : IRobotClaimGate
    {
        static readonly HashSet<byte> WarnedUnknown = new HashSet<byte>();

        public bool IsActive
        {
            get
            {
                var nm = NetworkManager.Singleton;
                return nm != null && (nm.IsServer || nm.IsConnectedClient);
            }
        }

        static ulong Me => NetworkManager.Singleton.LocalClientId;

        public RobotClaimDecision Query(byte robotId)
        {
            if (!NetworkedRobot.Spawned.TryGetValue(robotId, out var r))
            {
                if (WarnedUnknown.Add(robotId))
                    Debug.LogWarning($"[ARRB] No NetworkedRobot for robot {robotId}: claiming it without arbitration.");
                return RobotClaimDecision.Granted;
            }
            ulong owner = r.Owner.Value;
            if (owner == Me) return RobotClaimDecision.Granted;
            if (owner == RobotOwnership.None) return RobotClaimDecision.Pending;
            return RobotClaimDecision.Denied;
        }

        public void Request(byte robotId)
        {
            if (NetworkedRobot.Spawned.TryGetValue(robotId, out var r)) r.Request();
        }

        public void Release(byte robotId)
        {
            if (NetworkedRobot.Spawned.TryGetValue(robotId, out var r)) r.Release();
        }

        public bool MotorsAllowed(byte robotId) =>
            !NetworkedRobot.Spawned.TryGetValue(robotId, out var r) || r.MotorsAllowed.Value;

        public int SpeedCapPct(byte robotId) =>
            NetworkedRobot.Spawned.TryGetValue(robotId, out var r) ? r.SpeedCapPct.Value : 100;
    }
}
