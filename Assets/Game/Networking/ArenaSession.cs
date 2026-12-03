using System.Collections.Generic;
using ARRB.Robots;
using ARRB.Tracking;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARRB.Networking
{
    public enum SessionRole
    {
        /// <summary>Look for a session for a few seconds; join it if found, otherwise host one.</summary>
        Auto,
        Host,
        Client,
        Offline,
        /// <summary>Do nothing until told: the main menu calls StartHost / StartBrowsing / Join / Leave.</summary>
        Menu,
    }

    /// <summary>
    /// Starts and maintains the multiplayer session (Netcode for GameObjects over the local network).
    /// Put it on the NetworkManager object. With <see cref="SessionRole.Auto"/> the first headset to start
    /// hosts and the next ones join automatically; clients rediscover and rejoin if the host goes away.
    /// Editor keys: H = host, J = join, L = leave.
    /// </summary>
    [RequireComponent(typeof(NetworkManager))]
    public sealed class ArenaSession : MonoBehaviour
    {
        [SerializeField] SessionRole role = SessionRole.Auto;
        [SerializeField] string sessionName = "ARRB";
        [SerializeField] ushort gamePort = 7777;
        [SerializeField] int discoveryPort = SessionBeacon.DefaultPort;
        [Tooltip("Auto role: how long to look for an existing session before hosting.")]
        [SerializeField] float autoDiscoverSeconds = 3f;
        [SerializeField] float connectTimeoutSeconds = 10f;

        enum Phase { Idle, Discovering, Browsing, Hosting, Connecting, Connected, Restarting }

        public string Status { get; private set; } = "Idle";
        public SessionRole ActiveRole { get; private set; } = SessionRole.Offline;
        public bool IsActive => _phase == Phase.Hosting || _phase == Phase.Connected;
        public bool IsHost => _phase == Phase.Hosting;
        public bool IsBusy => _phase == Phase.Connecting || _phase == Phase.Discovering || _phase == Phase.Restarting;
        public bool IsBrowsing => _phase == Phase.Browsing;

        /// <summary>Sessions found while browsing (menu "Join a game").</summary>
        public List<DiscoveredSession> Sessions => _browser != null ? _browser.Snapshot() : new List<DiscoveredSession>();
        public int PlayerCount => _nm != null && _nm.IsServer ? _nm.ConnectedClientsIds.Count : _lastPlayers;

        NetworkManager _nm;
        UnityTransport _transport;
        SessionBrowser _browser;
        SessionAdvertiser _advertiser;
        Phase _phase = Phase.Idle;
        float _phaseUntil;
        int _lastPlayers;
        string _failedHost;
        float _failedHostUntil;
        InputAction _hostKey, _joinKey, _leaveKey;

        void Awake()
        {
            _nm = GetComponent<NetworkManager>();
            _transport = GetComponent<UnityTransport>();
            if (_transport == null) _transport = gameObject.AddComponent<UnityTransport>();
            if (_nm.NetworkConfig.NetworkTransport == null) _nm.NetworkConfig.NetworkTransport = _transport;

            _hostKey = new InputAction("Host", binding: "<Keyboard>/h");
            _joinKey = new InputAction("Join", binding: "<Keyboard>/j");
            _leaveKey = new InputAction("Leave", binding: "<Keyboard>/l");
        }

        void OnEnable()
        {
            _hostKey.Enable(); _joinKey.Enable(); _leaveKey.Enable();
            _nm.OnClientConnectedCallback += OnClientConnected;
            _nm.OnClientDisconnectCallback += OnClientDisconnected;
        }

        void OnDisable()
        {
            _hostKey.Disable(); _joinKey.Disable(); _leaveKey.Disable();
            if (_nm != null)
            {
                _nm.OnClientConnectedCallback -= OnClientConnected;
                _nm.OnClientDisconnectCallback -= OnClientDisconnected;
            }
        }

        void Start()
        {
            if (role == SessionRole.Offline) { Status = "Offline"; return; }
            if (role == SessionRole.Menu) { Status = "Not in a game"; return; }
            if (role == SessionRole.Host) StartHost();
            else BeginDiscovery(role == SessionRole.Client ? float.PositiveInfinity : autoDiscoverSeconds);
        }

        void OnDestroy()
        {
            StopThreads();
            if (RobotClaimGate.Current is NetworkClaimGate) RobotClaimGate.Current = null;
            foreach (var a in new[] { _hostKey, _joinKey, _leaveKey }) a?.Dispose();
        }

        void OnApplicationQuit() => Leave();

        // ------------------------------------------------------------ public controls
        /// <summary>Override the inspector settings before Start (e.g. from command-line arguments).</summary>
        public void Configure(SessionRole newRole, string newSessionName = null)
        {
            role = newRole;
            if (!string.IsNullOrEmpty(newSessionName)) sessionName = newSessionName;
        }

        public void StartHost()
        {
            if (!ReadyToStart()) return;
            StopThreads();
            _transport.SetConnectionData("0.0.0.0", gamePort, "0.0.0.0");
            if (!_nm.StartHost())
            {
                Status = $"Could not host on UDP {gamePort}";
                Restart(3f);
                return;
            }
            _advertiser = new SessionAdvertiser(sessionName, gamePort, discoveryPort);
            ActiveRole = SessionRole.Host;
            _phase = Phase.Hosting;
            RobotClaimGate.Current = new NetworkClaimGate();
            Status = $"Hosting '{sessionName}' on port {gamePort}";
            Debug.Log("[ARRB] " + Status);
        }

        public void Join(DiscoveredSession s)
        {
            if (!ReadyToStart()) return;
            StopThreads();
            _transport.SetConnectionData(s.Address.ToString(), s.Beacon.GamePort);
            if (!_nm.StartClient())
            {
                Status = "Could not start client";
                Restart(3f);
                return;
            }
            ActiveRole = SessionRole.Client;
            _phase = Phase.Connecting;
            _phaseUntil = Time.unscaledTime + connectTimeoutSeconds;
            _failedHost = s.Address + ":" + s.Beacon.GamePort;
            Status = $"Connecting to {s}";
            Debug.Log("[ARRB] " + Status);
        }

        /// <summary>Listen for sessions without joining (menu shows <see cref="Sessions"/>).</summary>
        public void StartBrowsing()
        {
            if (IsActive || _phase == Phase.Connecting) return;
            StopThreads();
            try { _browser = new SessionBrowser(discoveryPort); }
            catch (System.Exception e)
            {
                Status = "Can't look for games: " + e.Message;
                return;
            }
            _phase = Phase.Browsing;
            Status = "Looking for games...";
        }

        public void Leave()
        {
            StopThreads();
            if (_nm != null && (_nm.IsListening || _nm.IsClient)) _nm.Shutdown();
            if (RobotClaimGate.Current is NetworkClaimGate) RobotClaimGate.Current = null;
            ActiveRole = SessionRole.Offline;
            _phase = Phase.Idle;
            Status = role == SessionRole.Menu ? "Not in a game" : "Offline";
        }

        // ------------------------------------------------------------ state machine
        void Update()
        {
            if (_hostKey.WasPressedThisFrame()) { Leave(); _phase = Phase.Restarting; _pendingRole = SessionRole.Host; _phaseUntil = Time.unscaledTime + 0.5f; }
            if (_joinKey.WasPressedThisFrame()) { Leave(); _phase = Phase.Restarting; _pendingRole = SessionRole.Client; _phaseUntil = Time.unscaledTime + 0.5f; }
            if (_leaveKey.WasPressedThisFrame()) Leave();

            switch (_phase)
            {
                case Phase.Discovering:
                {
                    var sessions = _browser?.Snapshot() ?? new List<DiscoveredSession>();
                    DiscoveredSession pick = null;
                    foreach (var s in sessions)
                    {
                        string key = s.Address + ":" + s.Beacon.GamePort;
                        if (key == _failedHost && Time.unscaledTime < _failedHostUntil) continue;
                        pick = s;
                        break;
                    }
                    if (pick != null) Join(pick);
                    else if (Time.unscaledTime >= _phaseUntil) StartHost();
                    else Status = float.IsPositiveInfinity(_phaseUntil)
                        ? "Looking for a session..."
                        : $"Looking for a session... (hosting in {_phaseUntil - Time.unscaledTime:F0}s)";
                    break;
                }
                case Phase.Browsing:
                {
                    int n = _browser != null ? _browser.Snapshot().Count : 0;
                    Status = n == 0 ? "Looking for games..." : $"Found {n} game(s)";
                    break;
                }
                case Phase.Hosting:
                    if (_advertiser != null) _advertiser.Players = _nm.ConnectedClientsIds.Count;
                    Status = $"Hosting '{sessionName}' - {_nm.ConnectedClientsIds.Count} player(s)";
                    if (!_nm.IsListening) Restart(2f);
                    break;
                case Phase.Connecting:
                    if (_nm.IsConnectedClient) { _phase = Phase.Connected; RobotClaimGate.Current = new NetworkClaimGate(); }
                    else if (Time.unscaledTime > _phaseUntil)
                    {
                        Status = "Connection timed out";
                        _failedHostUntil = Time.unscaledTime + 10f;
                        Restart(1f);
                    }
                    break;
                case Phase.Connected:
                    if (!_nm.IsConnectedClient) { Status = "Disconnected from host"; Restart(2f); }
                    else Status = $"Connected to host - player {_nm.LocalClientId}";
                    break;
                case Phase.Restarting:
                    if (Time.unscaledTime >= _phaseUntil && ReadyToStart())
                    {
                        var r = _pendingRole;
                        _pendingRole = role;
                        if (r == SessionRole.Host) StartHost();
                        else if (r != SessionRole.Offline)
                            BeginDiscovery(r == SessionRole.Client ? float.PositiveInfinity : autoDiscoverSeconds);
                    }
                    break;
            }
        }

        SessionRole _pendingRole = SessionRole.Auto;

        void BeginDiscovery(float seconds)
        {
            StopThreads();
            try { _browser = new SessionBrowser(discoveryPort); }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[ARRB] Session discovery unavailable ({e.Message}); hosting instead.");
                StartHost();
                return;
            }
            _phase = Phase.Discovering;
            _phaseUntil = Time.unscaledTime + seconds;
            Status = "Looking for a session...";
        }

        void Restart(float delay)
        {
            if (_nm.IsListening || _nm.IsClient) _nm.Shutdown();
            StopThreads();
            if (RobotClaimGate.Current is NetworkClaimGate) RobotClaimGate.Current = null;
            ActiveRole = SessionRole.Offline;
            if (role == SessionRole.Menu)
            {
                // Menu-driven: go back to the menu instead of auto-rejoining.
                _phase = Phase.Idle;
                Status = Status + " - open the menu to host or join";
                return;
            }
            _phase = Phase.Restarting;
            _pendingRole = role == SessionRole.Offline ? SessionRole.Auto : role;
            _phaseUntil = Time.unscaledTime + delay;
        }

        bool ReadyToStart() => !_nm.ShutdownInProgress && !_nm.IsListening && !_nm.IsClient;

        void StopThreads()
        {
            _browser?.Dispose();
            _browser = null;
            _advertiser?.Dispose();
            _advertiser = null;
        }

        void OnClientConnected(ulong id)
        {
            if (_nm.IsServer) Debug.Log($"[ARRB] Player {id} joined");
        }

        void OnClientDisconnected(ulong id)
        {
            if (_nm.IsServer) Debug.Log($"[ARRB] Player {id} left");
        }
    }

    /// <summary>Time conversions between this device's tracking clock and the shared Netcode server time.</summary>
    public static class NetClock
    {
        public static bool Available => NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        public static double ServerNow => Available ? NetworkManager.Singleton.ServerTime.Time : TrackingClock.Now;
        public static double TrackingToServer(double trackingTime) => ServerNow - (TrackingClock.Now - trackingTime);
        public static double ServerToTracking(double serverTime) => TrackingClock.Now - (ServerNow - serverTime);
    }
}
