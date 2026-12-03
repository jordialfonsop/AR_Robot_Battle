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
    /// </summary>
    public sealed class NetSessionState : NetworkBehaviour
    {
        [SerializeField] ArenaFrame arena;

        public readonly NetworkVariable<int> Players = new NetworkVariable<int>();
        /// <summary>true = the host simulates the robots (no hardware needed).</summary>
        public readonly NetworkVariable<bool> VirtualMode = new NetworkVariable<bool>();
        public readonly NetworkVariable<Vector2> ArenaSize = new NetworkVariable<Vector2>(new Vector2(1f, 1f));

        public static NetSessionState Instance { get; private set; }

        void Awake()
        {
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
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
            // ConnectedClientsIds may still contain the leaving client during this callback.
            int n = 0;
            foreach (var c in NetworkManager.ConnectedClientsIds) if (c != id) n++;
            Players.Value = n;
            Debug.Log($"[ARRB] Player {id} left; their robots are free again.");
        }
    }
}
