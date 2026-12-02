using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ARRB.Robots
{
    public sealed class DiscoveredRobot
    {
        public RobotBeacon Beacon;
        public IPAddress Address;
        public double LastSeenSeconds;  // Stopwatch time

        public IPEndPoint CommandEndPoint => new IPEndPoint(Address, Beacon.CmdPort);
        public bool IsFree => Beacon.OwnerToken == 0;
        public override string ToString() => $"#{Beacon.RobotId} {Beacon.Name} @ {Address}:{Beacon.CmdPort}";
    }

    /// <summary>
    /// Listens for robot beacons (UDP broadcast, port 4211) on a background thread.
    /// Thread-safe; call <see cref="Snapshot"/> from the main thread.
    /// </summary>
    public sealed class RobotDiscovery : IDisposable
    {
        public const double DefaultMaxAgeSeconds = 3.0;

        readonly int _port;
        readonly Dictionary<byte, DiscoveredRobot> _robots = new Dictionary<byte, DiscoveredRobot>();
        readonly object _lock = new object();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        Socket _socket;
        Thread _thread;
        volatile bool _running;

        public string LastError { get; private set; }

        public RobotDiscovery(int port = RobotProtocol.BeaconPort) { _port = port; }

        public void Start()
        {
            if (_running) return;
            AndroidMulticastLock.Acquire();
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.EnableBroadcast = true;
            _socket.Bind(new IPEndPoint(IPAddress.Any, _port));
            _socket.ReceiveTimeout = 250;
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "ARRB.Discovery" };
            _thread.Start();
        }

        void Run()
        {
            var buf = new byte[256];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                int n;
                try
                {
                    n = _socket.ReceiveFrom(buf, ref from);
                }
                catch (SocketException e)
                {
                    if (e.SocketErrorCode != SocketError.TimedOut && _running) LastError = e.Message;
                    continue;
                }
                catch (ObjectDisposedException) { return; }

                if (!RobotProtocol.TryParseBeacon(Encoding.ASCII.GetString(buf, 0, n), out var beacon)) continue;
                var ip = ((IPEndPoint)from).Address;
                lock (_lock)
                {
                    _robots[beacon.RobotId] = new DiscoveredRobot
                    {
                        Beacon = beacon, Address = ip, LastSeenSeconds = _clock.Elapsed.TotalSeconds,
                    };
                }
            }
        }

        /// <summary>Robots seen within <paramref name="maxAgeSeconds"/>, ordered by id.</summary>
        public List<DiscoveredRobot> Snapshot(double maxAgeSeconds = DefaultMaxAgeSeconds)
        {
            double now = _clock.Elapsed.TotalSeconds;
            var list = new List<DiscoveredRobot>();
            lock (_lock)
            {
                foreach (var r in _robots.Values)
                    if (now - r.LastSeenSeconds <= maxAgeSeconds) list.Add(r);
            }
            list.Sort((a, b) => a.Beacon.RobotId.CompareTo(b.Beacon.RobotId));
            return list;
        }

        public void Dispose()
        {
            _running = false;
            try { _socket?.Close(); } catch { /* ignore */ }
            _thread?.Join(500);
            AndroidMulticastLock.Release();
        }
    }

    /// <summary>
    /// Android filters broadcast/multicast packets unless the app holds a Wi-Fi MulticastLock.
    /// Needs android.permission.CHANGE_WIFI_MULTICAST_STATE in the manifest (see docs/UNITY_SETUP.md).
    /// </summary>
    static class AndroidMulticastLock
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        static UnityEngine.AndroidJavaObject _lock;
        static int _refs;
#endif

        public static void Acquire()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_refs++ > 0) return;
            try
            {
                using var player = new UnityEngine.AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<UnityEngine.AndroidJavaObject>("currentActivity");
                using var wifi = activity.Call<UnityEngine.AndroidJavaObject>("getSystemService", "wifi");
                _lock = wifi.Call<UnityEngine.AndroidJavaObject>("createMulticastLock", "arrb-discovery");
                _lock.Call("setReferenceCounted", false);
                _lock.Call("acquire");
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[ARRB] MulticastLock unavailable, robot discovery may not work: {e.Message}");
            }
#endif
        }

        public static void Release()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (--_refs > 0 || _lock == null) return;
            try { _lock.Call("release"); } catch { /* ignore */ }
            _lock.Dispose();
            _lock = null;
#endif
        }
    }
}
