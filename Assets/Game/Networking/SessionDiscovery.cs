using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using ARRB.Robots;

namespace ARRB.Networking
{
    /// <summary>
    /// LAN session beacon: "ARRBSESSION|ver|name|gamePort|players". The host's IP is the packet's source address.
    /// Uses the same Wi-Fi the robots are on, works on Quest and in the Editor (no platform services needed).
    /// </summary>
    public struct SessionBeacon
    {
        public const string Prefix = "ARRBSESSION";
        public const int Version = 1;
        public const int DefaultPort = 4212;

        public string Name;
        public ushort GamePort;
        public int Players;

        public string Format() => $"{Prefix}|{Version}|{Sanitize(Name)}|{GamePort}|{Players}";

        public static bool TryParse(string s, out SessionBeacon b)
        {
            b = default;
            if (string.IsNullOrEmpty(s)) return false;
            var p = s.Split('|');
            if (p.Length != 5 || p[0] != Prefix) return false;
            if (!int.TryParse(p[1], out int v) || v != Version) return false;
            if (!ushort.TryParse(p[3], out ushort port) || port == 0) return false;
            if (!int.TryParse(p[4], out int players) || players < 0) return false;
            b = new SessionBeacon { Name = p[2], GamePort = port, Players = players };
            return true;
        }

        static string Sanitize(string s) => string.IsNullOrEmpty(s) ? "ARRB" : s.Replace("|", "/");
    }

    public sealed class DiscoveredSession
    {
        public SessionBeacon Beacon;
        public IPAddress Address;
        public double LastSeen;
        public override string ToString() => $"{Beacon.Name} @ {Address}:{Beacon.GamePort} ({Beacon.Players} players)";
    }

    /// <summary>Host side: broadcasts the session beacon once a second on a background thread.</summary>
    public sealed class SessionAdvertiser : IDisposable
    {
        readonly int _port;
        readonly Thread _thread;
        volatile bool _running = true;
        public volatile int Players;
        readonly string _name;
        readonly ushort _gamePort;

        public SessionAdvertiser(string name, ushort gamePort, int discoveryPort = SessionBeacon.DefaultPort)
        {
            _name = name;
            _gamePort = gamePort;
            _port = discoveryPort;
            _thread = new Thread(Run) { IsBackground = true, Name = "ARRB.SessionAdvertiser" };
            _thread.Start();
        }

        void Run()
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            var targets = new[] { new IPEndPoint(IPAddress.Broadcast, _port), new IPEndPoint(IPAddress.Loopback, _port) };
            while (_running)
            {
                var data = Encoding.ASCII.GetBytes(new SessionBeacon { Name = _name, GamePort = _gamePort, Players = Players }.Format());
                foreach (var t in targets)
                {
                    try { s.SendTo(data, t); } catch (SocketException) { /* no network yet */ }
                }
                for (int i = 0; i < 10 && _running; i++) Thread.Sleep(100);
            }
        }

        public void Dispose()
        {
            _running = false;
            _thread.Join(500);
        }
    }

    /// <summary>Client side: collects session beacons on a background thread.</summary>
    public sealed class SessionBrowser : IDisposable
    {
        readonly Dictionary<string, DiscoveredSession> _sessions = new Dictionary<string, DiscoveredSession>();
        readonly object _lock = new object();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Socket _socket;
        readonly Thread _thread;
        volatile bool _running = true;

        public SessionBrowser(int discoveryPort = SessionBeacon.DefaultPort)
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.EnableBroadcast = true;
            _socket.ReceiveTimeout = 250;
            _socket.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
            AndroidMulticastLock.Acquire();
            _thread = new Thread(Run) { IsBackground = true, Name = "ARRB.SessionBrowser" };
            _thread.Start();
        }

        void Run()
        {
            var buf = new byte[256];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                int n;
                try { n = _socket.ReceiveFrom(buf, ref from); }
                catch (SocketException) { continue; }
                catch (ObjectDisposedException) { return; }
                if (!SessionBeacon.TryParse(Encoding.ASCII.GetString(buf, 0, n), out var b)) continue;
                var ip = ((IPEndPoint)from).Address;
                var key = $"{ip}:{b.GamePort}";
                lock (_lock)
                {
                    _sessions[key] = new DiscoveredSession { Beacon = b, Address = ip, LastSeen = _clock.Elapsed.TotalSeconds };
                }
            }
        }

        /// <summary>Sessions seen in the last <paramref name="maxAgeSeconds"/>. Loopback entries are dropped when the same session is also seen on the LAN.</summary>
        public List<DiscoveredSession> Snapshot(double maxAgeSeconds = 3.0)
        {
            double now = _clock.Elapsed.TotalSeconds;
            var list = new List<DiscoveredSession>();
            lock (_lock)
            {
                foreach (var s in _sessions.Values)
                    if (now - s.LastSeen <= maxAgeSeconds) list.Add(s);
            }
            bool hasLan = list.Exists(s => !IPAddress.IsLoopback(s.Address));
            if (hasLan) list.RemoveAll(s => IPAddress.IsLoopback(s.Address));
            return list;
        }

        public void Dispose()
        {
            _running = false;
            try { _socket.Close(); } catch { /* ignore */ }
            _thread.Join(500);
            AndroidMulticastLock.Release();
        }
    }
}
