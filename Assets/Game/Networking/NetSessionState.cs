using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>
    /// Session-wide host bookkeeping (in-scene NetworkObject): frees robots when their player leaves and
    /// exposes the number of connected players to everyone.
    /// </summary>
    public sealed class NetSessionState : NetworkBehaviour
    {
        public readonly NetworkVariable<int> Players = new NetworkVariable<int>();

        public static NetSessionState Instance { get; private set; }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            if (!IsServer) return;
            NetworkManager.OnClientConnectedCallback += OnConnected;
            NetworkManager.OnClientDisconnectCallback += OnDisconnected;
            Players.Value = NetworkManager.ConnectedClientsIds.Count;
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            if (!IsServer || NetworkManager == null) return;
            NetworkManager.OnClientConnectedCallback -= OnConnected;
            NetworkManager.OnClientDisconnectCallback -= OnDisconnected;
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
