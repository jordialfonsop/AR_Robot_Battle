using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ARRB.Robots
{
    public enum RobotLinkState
    {
        Claiming,   // sending Claim until the robot grants it
        Refused,    // robot is owned by someone else; still retrying slowly
        Owned,      // we own it and telemetry is flowing
        Lost,       // owned, but no telemetry for > 1 s (robot rebooted / out of range); re-claiming
        Released,
    }

    /// <summary>
    /// Owns one robot over UDP: claims it, streams Drive at 50 Hz and Control at 10 Hz,
    /// receives telemetry. All networking runs on one background thread so control timing
    /// does not depend on the render frame rate. Public members are safe to call from the main thread.
    /// Behaviour matches tools/arrb/client.py.
    /// </summary>
    public sealed class RobotLink : IDisposable
    {
        public const int DriveHz = 50;
        public const int ControlEveryNTicks = 5;     // 10 Hz
        public const double ClaimRetrySeconds = 0.25;
        public const double RefusedRetrySeconds = 0.5;
        public const double TelemetryLostSeconds = 1.0;

        public byte RobotId { get; }
        public IPEndPoint EndPoint { get; }
        public uint Token { get; }

        // --- commands (written by main thread, read by network thread)
        volatile int _throttle, _steer;
        volatile bool _enabled;
        volatile int _speedCapPct = 100;
        volatile int _ledRgb = 0xFFFFFF;
        volatile bool _paused;

        public bool Enabled
        {
            get => _enabled;
            set => _enabled = value && State == RobotLinkState.Owned;
        }
        public int SpeedCapPct { get => _speedCapPct; set => _speedCapPct = Math.Max(0, Math.Min(100, value)); }
        /// <summary>Stops sending Drive/Control (e.g. app paused). The robot's own failsafes then stop it.</summary>
        public bool Paused { get => _paused; set => _paused = value; }

        public void SetLed(byte r, byte g, byte b) => _ledRgb = (r << 16) | (g << 8) | b;

        /// <summary>Throttle and steer in -1..1.</summary>
        public void SetDrive(float throttle, float steer)
        {
            _throttle = (int)Math.Round(Math.Max(-1f, Math.Min(1f, throttle)) * 100f);
            _steer = (int)Math.Round(Math.Max(-1f, Math.Min(1f, steer)) * 100f);
        }

        // --- state (written by network thread)
        volatile RobotLinkState _state = RobotLinkState.Claiming;
        public RobotLinkState State => _state;
        public uint LastSeenOwner { get; private set; }
        public string LastError { get; private set; }
        public int TelemetryCount => _telemetryCount;
        public event Action<RobotLinkState> StateChanged;  // raised on the network thread

        readonly object _telemetryLock = new object();
        readonly System.Collections.Concurrent.ConcurrentQueue<(RobotTelemetry telemetry, double receivedAt)> _telemetryQueue =
            new System.Collections.Concurrent.ConcurrentQueue<(RobotTelemetry, double)>();
        const int MaxQueuedTelemetry = 256;
        RobotTelemetry _telemetry;
        double _telemetryTime = -1;
        int _telemetryCount;

        readonly Socket _socket;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Thread _thread;
        volatile bool _running;
        volatile bool _wantRelease;
        int _seq;

        public RobotLink(byte robotId, IPEndPoint endPoint, uint token)
        {
            if (token == 0) throw new ArgumentException("token must be non-zero", nameof(token));
            RobotId = robotId;
            EndPoint = endPoint;
            Token = token;
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            _socket.EnableBroadcast = true;
            DisableWindowsConnReset(_socket);
            _thread = new Thread(Run) { IsBackground = true, Name = $"ARRB.RobotLink{robotId}" };
        }

        public static uint NewToken()
        {
            var bytes = Guid.NewGuid().ToByteArray();
            uint t = BitConverter.ToUInt32(bytes, 0);
            return t == 0 ? 1u : t;
        }

        public void Start()
        {
            _running = true;
            _thread.Start();
        }

        /// <summary>
        /// Moves every telemetry packet received since the last call into <paramref name="into"/>, in arrival order,
        /// with its receive time on <see cref="ARRB.Tracking.TrackingClock"/>. Used for odometry (every sample counts).
        /// </summary>
        public int DrainTelemetry(System.Collections.Generic.List<(RobotTelemetry telemetry, double receivedAt)> into)
        {
            int n = 0;
            while (_telemetryQueue.TryDequeue(out var item)) { into.Add(item); n++; }
            return n;
        }

        public bool TryGetTelemetry(out RobotTelemetry telemetry, out double ageSeconds)
        {
            lock (_telemetryLock)
            {
                telemetry = _telemetry;
                ageSeconds = _telemetryTime < 0 ? double.PositiveInfinity : _clock.Elapsed.TotalSeconds - _telemetryTime;
                return _telemetryTime >= 0;
            }
        }

        /// <summary>Disable every robot on the subnet (and this one directly).</summary>
        public void SendEstop()
        {
            _enabled = false;
            var buf = new byte[RobotProtocol.LenControl];
            int n = RobotProtocol.EncodeEstop(buf, NextSeq());
            TrySend(buf, n, EndPoint);
            TrySend(buf, n, new IPEndPoint(IPAddress.Broadcast, EndPoint.Port));
        }

        /// <summary>Release the robot (sent a few times — UDP) and stop the link.</summary>
        public void Dispose()
        {
            _wantRelease = true;
            _running = false;
            if (_thread.IsAlive) _thread.Join(500);
            var buf = new byte[RobotProtocol.LenClaim];
            for (int i = 0; i < 3; i++)
                TrySend(buf, RobotProtocol.EncodeClaim(buf, RobotId, NextSeq(), Token, release: true), EndPoint);
            _socket.Close();
            SetState(RobotLinkState.Released);
        }

        // ------------------------------------------------------------ network thread
        void Run()
        {
            var tx = new byte[32];
            var rx = new byte[256];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            long periodTicks = Stopwatch.Frequency / DriveHz;
            long next = _clock.ElapsedTicks;
            double lastClaim = -10;
            int tick = 0;

            while (_running && !_wantRelease)
            {
                double now = _clock.Elapsed.TotalSeconds;

                // Claim / re-claim
                var st = _state;
                if (st != RobotLinkState.Owned)
                {
                    double retry = st == RobotLinkState.Refused ? RefusedRetrySeconds : ClaimRetrySeconds;
                    if (now - lastClaim >= retry)
                    {
                        lastClaim = now;
                        TrySend(tx, RobotProtocol.EncodeClaim(tx, RobotId, NextSeq(), Token), EndPoint);
                    }
                }
                else
                {
                    double tAge;
                    lock (_telemetryLock) tAge = now - _telemetryTime;
                    if (tAge > TelemetryLostSeconds)
                    {
                        _enabled = false;  // never silently re-enable after a reconnect
                        SetState(RobotLinkState.Lost);
                    }
                }

                // Drive + Control (Drive/Control only make sense while owned; Lost keeps the claim going)
                if (_state == RobotLinkState.Owned && !_paused)
                {
                    TrySend(tx, RobotProtocol.EncodeDrive(tx, RobotId, NextSeq(), Token, _throttle, _steer), EndPoint);
                    if (tick % ControlEveryNTicks == 0)
                    {
                        int rgb = _ledRgb;
                        TrySend(tx, RobotProtocol.EncodeControl(tx, RobotId, NextSeq(), Token, _enabled, _speedCapPct,
                            (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), EndPoint);
                    }
                }
                tick++;

                // Receive until the next tick is due (Poll gives finer timing than Thread.Sleep on Windows).
                next += periodTicks;
                while (true)
                {
                    long remaining = next - _clock.ElapsedTicks;
                    if (remaining <= 0) break;
                    int micros = (int)(remaining * 1_000_000L / Stopwatch.Frequency);
                    bool readable;
                    try { readable = _socket.Poll(Math.Max(micros, 0), SelectMode.SelectRead); }
                    catch (ObjectDisposedException) { return; }
                    if (!readable) break;
                    int n;
                    try { n = _socket.ReceiveFrom(rx, ref from); }
                    catch (SocketException) { continue; }  // e.g. ICMP port unreachable
                    catch (ObjectDisposedException) { return; }
                    Handle(rx, n);
                }
                if (next < _clock.ElapsedTicks - periodTicks * 5) next = _clock.ElapsedTicks;  // fell far behind
            }
        }

        void Handle(byte[] buf, int n)
        {
            switch (RobotProtocol.PeekType(buf, n))
            {
                case RobotProtocol.TypeClaimAck:
                    if (!RobotProtocol.TryDecodeClaimAck(buf, n, out var ack) || ack.RobotId != RobotId || ack.Token != Token) return;
                    LastSeenOwner = ack.OwnerToken;
                    if (ack.Granted)
                    {
                        lock (_telemetryLock) _telemetryTime = _clock.Elapsed.TotalSeconds;  // grace period
                        SetState(RobotLinkState.Owned);
                    }
                    else
                    {
                        SetState(RobotLinkState.Refused);
                    }
                    break;

                case RobotProtocol.TypeTelemetry:
                    if (!RobotProtocol.TryDecodeTelemetry(buf, n, out var t) || t.RobotId != RobotId) return;
                    lock (_telemetryLock)
                    {
                        _telemetry = t;
                        _telemetryTime = _clock.Elapsed.TotalSeconds;
                        _telemetryCount++;
                    }
                    if (t.OwnerToken == Token)
                    {
                        _telemetryQueue.Enqueue((t, ARRB.Tracking.TrackingClock.Now));
                        while (_telemetryQueue.Count > MaxQueuedTelemetry) _telemetryQueue.TryDequeue(out _);
                    }
                    LastSeenOwner = t.OwnerToken;
                    if (t.OwnerToken != Token)
                    {
                        _enabled = false;
                        SetState(RobotLinkState.Claiming);
                    }
                    else if (_state == RobotLinkState.Lost)
                    {
                        SetState(RobotLinkState.Owned);
                    }
                    break;
            }
        }

        void SetState(RobotLinkState s)
        {
            if (_state == s) return;
            _state = s;
            try { StateChanged?.Invoke(s); } catch (Exception e) { LastError = e.Message; }
        }

        ushort NextSeq() => unchecked((ushort)Interlocked.Increment(ref _seq));  // main + network thread

        void TrySend(byte[] buf, int len, EndPoint ep)
        {
            try { _socket.SendTo(buf, 0, len, SocketFlags.None, ep); }
            catch (Exception e) when (e is SocketException || e is ObjectDisposedException) { LastError = e.Message; }
        }

        /// <summary>
        /// On Windows (Editor), an ICMP "port unreachable" makes the next UDP receive throw
        /// WSAECONNRESET forever-ish. Turn that behaviour off.
        /// </summary>
        static void DisableWindowsConnReset(Socket s)
        {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            const int SIO_UDP_CONNRESET = -1744830452;
            try { s.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { /* not supported */ }
#endif
        }
    }
}
