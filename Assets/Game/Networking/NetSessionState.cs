using ARRB.Robots;
using ARRB.Tracking;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>
    /// Session-wide state (in-scene NetworkObject), owned by the host:
    /// player count, whether robots are real or simulated, and the arena size. Also frees robots when their
    /// player leaves.
    ///
    /// It also runs the start of the game (<see cref="IMatch"/>, rules in <see cref="MatchRules"/>): players press
    /// Ready in the lobby; when all of them are, a 3-2-1 countdown runs on the shared clock and every robot's
    /// motors are held off until GO. The host can send everyone back to the lobby.
    ///
    /// And it carries every player's driving rig to the others (<see cref="RemoteRigs"/>): wheel, lever, key and
    /// controllers, in the shared arena frame.
    /// </summary>
    public sealed class NetSessionState : NetworkBehaviour, IMatch
    {
        [SerializeField] ArenaFrame arena;

        public readonly NetworkVariable<int> Players = new NetworkVariable<int>();
        /// <summary>true = the host simulates the robots (no hardware needed).</summary>
        public readonly NetworkVariable<bool> VirtualMode = new NetworkVariable<bool>();
        public readonly NetworkVariable<Vector2> ArenaSize = new NetworkVariable<Vector2>(new Vector2(1f, 1f));
        public readonly NetworkVariable<byte> MatchPhaseNet = new NetworkVariable<byte>((byte)MatchPhase.Lobby);
        /// <summary>Server time of GO.</summary>
        public readonly NetworkVariable<double> CountdownEnd = new NetworkVariable<double>();
        /// <summary>Client ids that pressed Ready.</summary>
        public NetworkList<ulong> ReadyClients;

        public static NetSessionState Instance { get; private set; }

        /// <summary>Another player's rig arrived (any client; relayed by the host).</summary>
        public event System.Action<PlayerRigState> RigReceived;
        RemoteRigs _remoteRigs;

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            ReadyClients = new NetworkList<ulong>();
        }

        // ------------------------------------------------------------ match (IMatch)
        public bool IsActive => IsSpawned;
        public MatchPhase Phase => (MatchPhase)MatchPhaseNet.Value;
        public bool LocalReady => IsSpawned && ReadyClients.Contains(NetworkManager.LocalClientId);
        public int PlayerCount => Players.Value;
        public int ReadyCount => IsSpawned ? ReadyClients.Count : 0;
        public double SecondsToGo => IsSpawned ? CountdownEnd.Value - NetworkManager.ServerTime.Time : 0;

        public void SetLocalReady(bool ready)
        {
            if (IsSpawned) SetReadyRpc(ready);
        }

        [Rpc(SendTo.Server)]
        void SetReadyRpc(bool ready, RpcParams rpcParams = default)
        {
            ulong id = rpcParams.Receive.SenderClientId;
            bool has = ReadyClients.Contains(id);
            if (ready && !has) ReadyClients.Add(id);
            else if (!ready && has) ReadyClients.Remove(id);
            Debug.Log($"[ARRB] Player {id} is {(ready ? "ready" : "not ready")} ({ReadyCount}/{Players.Value})");
        }

        // ------------------------------------------------------------ player rigs
        /// <summary>Sends this player's rig to everyone else (unreliable: the next one replaces a lost one).</summary>
        public void SendRig(in PlayerRigState state)
        {
            if (!IsSpawned) return;
            if (IsServer && NetworkManager.ConnectedClientsIds.Count < 2) return;   // alone in the game: nobody to tell
            RigRpc(state);
        }

        [Rpc(SendTo.NotMe, Delivery = RpcDelivery.Unreliable)]
        void RigRpc(PlayerRigState state) => RigReceived?.Invoke(state);

        /// <summary>Host only: everyone back to the lobby (robots stop until the next countdown).</summary>
        public void ResetToLobby()
        {
            if (!IsServer) return;
            ReadyClients.Clear();
            MatchPhaseNet.Value = (byte)MatchPhase.Lobby;
            Debug.Log("[ARRB] Back to the lobby");
        }

        void Update()
        {
            if (!IsSpawned || !IsServer) return;
            int players = 0, ready = 0;
            foreach (var c in NetworkManager.ConnectedClientsIds)
            {
                players++;
                if (ReadyClients.Contains(c)) ready++;
            }
            double now = NetworkManager.ServerTime.Time;
            var phase = (MatchPhase)MatchPhaseNet.Value;
            var next = MatchRules.Next(phase, players, ready, now, CountdownEnd.Value);
            if (next != phase)
            {
                if (next == MatchPhase.Countdown) CountdownEnd.Value = now + MatchRules.CountdownSeconds + 0.5;   // + "ready?" beat
                MatchPhaseNet.Value = (byte)next;
                Debug.Log($"[ARRB] Match: {phase} -> {next} ({ready}/{players} ready)");
            }
            // Robots only run while racing.
            bool allowed = next == MatchPhase.Racing;
            foreach (var r in NetworkedRobot.Spawned.Values)
                if (r.IsSpawned && r.MotorsAllowed.Value != allowed) r.MotorsAllowed.Value = allowed;
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            Match.Current = this;
            _remoteRigs = new GameObject("RemoteRigs").AddComponent<RemoteRigs>();
            _remoteRigs.Init(this, arena);
            VirtualRobotsBridge.Current = new NetworkVirtualRobots();
            if (IsServer)
            {
                NetworkManager.OnClientConnectedCallback += OnConnected;
                NetworkManager.OnClientDisconnectCallback += OnDisconnected;
                Players.Value = NetworkManager.ConnectedClientsIds.Count;
                if (arena != null) ArenaSize.Value = arena.Size;
            }
            else
            {
                ArenaSize.OnValueChanged += OnArenaSizeChanged;
                OnArenaSizeChanged(default, ArenaSize.Value);
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            if (_remoteRigs != null) Destroy(_remoteRigs.gameObject);
            _remoteRigs = null;
            if (ReferenceEquals(Match.Current, this)) Match.Current = null;
            if (VirtualRobotsBridge.Current is NetworkVirtualRobots) VirtualRobotsBridge.Current = null;
            ArenaSize.OnValueChanged -= OnArenaSizeChanged;
            if (!IsServer || NetworkManager == null) return;
            NetworkManager.OnClientConnectedCallback -= OnConnected;
            NetworkManager.OnClientDisconnectCallback -= OnDisconnected;
        }

        void OnArenaSizeChanged(Vector2 previous, Vector2 size)
        {
            if (arena != null && size.x > 0 && size.y > 0) arena.SetSize(size);
        }

        /// <summary>Host only.</summary>
        public void SetVirtualMode(bool on)
        {
            if (!IsServer) return;
            VirtualMode.Value = on;
            Debug.Log($"[ARRB] Robots: {(on ? "virtual (simulated by the host)" : "real")}");
        }

        /// <summary>Host only: share the arena size with every player.</summary>
        public void SetArenaSize(Vector2 size)
        {
            if (IsServer) ArenaSize.Value = size;
        }

        void OnConnected(ulong id) => Players.Value = NetworkManager.ConnectedClientsIds.Count;

        void OnDisconnected(ulong id)
        {
            foreach (var r in NetworkedRobot.Spawned.Values) r.ServerReleaseIfOwnedBy(id);
            if (ReadyClients.Contains(id)) ReadyClients.Remove(id);
            // ConnectedClientsIds may still contain the leaving client during this callback.
            int n = 0;
            foreach (var c in NetworkManager.ConnectedClientsIds) if (c != id) n++;
            Players.Value = n;
            Debug.Log($"[ARRB] Player {id} left; their robots are free again.");
        }
    }
}
