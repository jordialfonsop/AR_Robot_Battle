using System.IO;
using System.Text;
using ARRB.Networking;
using ARRB.Robots;
using ARRB.Tracking;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Tests.NetSmoke
{
    /// <summary>
    /// Drives a headless two-process multiplayer smoke test (see Assets/Game/Editor/NetSmokeBuild.cs and
    /// tools/net_smoke.py). Command line: -arrbRole host|client -arrbSeconds 25 -arrbOut result.json
    ///
    /// Both processes use an identity arena frame (as if both saw the same marker). The host injects a moving
    /// robot 1 into its tracker; the client injects synthetic camera sightings of robot 2, which must reach the
    /// host as observations. Both run a RobotDriver against simulated robots, so robot ownership arbitration
    /// over the session is exercised too.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class NetSmokeDriver : MonoBehaviour
    {
        [SerializeField] ArenaSession session;
        [SerializeField] ArenaFrame arena;
        [SerializeField] RobotTracker tracker;
        [SerializeField] RobotDriver driver;

        string _role = "host", _out = "net_smoke.json";
        float _seconds = 25f;
        float _checkpoint = -1f;
        float _start, _nextLog, _nextSighting;
        int _remotePoseSamples;
        float _remotePoseErrSum, _remotePoseErrMax;
        int _remoteFromRemote;
        readonly StringBuilder _log = new StringBuilder();

        void Awake()
        {
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-arrbRole") _role = args[i + 1];
                if (args[i] == "-arrbSeconds") float.TryParse(args[i + 1], out _seconds);
                if (args[i] == "-arrbOut") _out = args[i + 1];
                if (args[i] == "-arrbCheckpoint") float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out _checkpoint);
                if (args[i] == "-arrbBeaconPort" && int.TryParse(args[i + 1], out int bp)) driver.SetBeaconPort(bp);
            }
            Application.targetFrameRate = 60;
            Application.runInBackground = true;
            session.Configure(_role == "host" ? SessionRole.Host : SessionRole.Client, "SmokeTest");
            if (_checkpoint <= 0) _checkpoint = _seconds * 0.8f;
            // The host injects synthetic camera fixes of a *moving* robot 1 while the simulated robot 1 stands
            // still: its own odometry would contradict them. Clients keep their feeder (odometry forwarding is tested).
            if (_role == "host")
            {
                var feeder = FindFirstObjectByType<RobotOdometryFeeder>();
                if (feeder != null) feeder.enabled = false;
            }
            Log($"role={_role} seconds={_seconds}");
        }

        void Start()
        {
            _start = Time.realtimeSinceStartup;
            arena.Apply(new ArenaCalibrationResult { Origin = Vector3.zero, YawDegrees = 0, SurfaceY = 0, Samples = 1 });
        }

        static Vector2 Robot1At(double serverTime)
        {
            float a = (float)(serverTime * Mathf.PI * 2 / 6.0);   // 0.31 m/s around a 0.3 m circle
            return new Vector2(Mathf.Cos(a) * 0.3f, Mathf.Sin(a) * 0.3f);
        }

        void Update()
        {
            float t = Time.realtimeSinceStartup - _start;
            var nm = NetworkManager.Singleton;
            bool connected = nm != null && (nm.IsServer || nm.IsConnectedClient);

            if (_role == "host" && connected)
            {
                // Pretend the host's camera sees robot 1 moving on a circle (time base = server time).
                var p = Robot1At(NetClock.ServerNow);
                tracker.IngestArenaObservation(1, p, 0f, TrackingClock.Now, 0f);
            }

            if (_role == "client" && connected)
            {
                if (Time.realtimeSinceStartup >= _nextSighting)
                {
                    _nextSighting = Time.realtimeSinceStartup + 0.05f;
                    InjectRobot2Sighting(new Vector3(-0.2f, 0.055f, 0.25f), 30f);
                }
                if (tracker.TryGetRobot(1, out var s) && s.HasPose && s.FromRemote)
                {
                    float err = (s.ArenaPosition - Robot1At(NetClock.ServerNow)).magnitude;
                    _remotePoseSamples++;
                    _remotePoseErrSum += err;
                    _remotePoseErrMax = Mathf.Max(_remotePoseErrMax, err);
                    _remoteFromRemote++;
                }
            }

            if (Time.realtimeSinceStartup >= _nextLog)
            {
                _nextLog = Time.realtimeSinceStartup + 1f;
                Log($"t={t:F1} {session.Status} | driver: {Oneline(driver.StatusText)} | {Owners()}");
            }

            // The test script can also ask for a snapshot / the end through trigger files (robust to start-up times).
            if (Time.frameCount % 15 == 0)
            {
                if (File.Exists(_out + ".snap")) { File.Delete(_out + ".snap"); WriteResult(_out); _checkpointDone = true; }
                if (File.Exists(_out + ".stop")) { File.Delete(_out + ".stop"); Finish(); return; }
            }
            if (!_checkpointDone && t >= _checkpoint) { _checkpointDone = true; WriteResult(_out); }
            if (t >= _seconds) Finish();
        }

        void InjectRobot2Sighting(Vector3 center, float yaw)
        {
            var cam = PinholeCamera.FromFov(1280, 960, 80f, new Pose(new Vector3(0f, 1.3f, -0.7f), Quaternion.Euler(55f, 0f, 0f)));
            Vector3 f = TagGeometry.ForwardFromYaw(yaw), r = new Vector3(f.z, 0, -f.x);
            float h = 0.02f;   // half of the 40 mm e-puck tag
            Vector3[] c = { center - r * h - f * h, center + r * h - f * h, center + r * h + f * h, center - r * h + f * h };
            var s = new TagSighting
            {
                TagId = 2,
                R0 = cam.PixelToRay(cam.Project(c[0])), R1 = cam.PixelToRay(cam.Project(c[1])),
                R2 = cam.PixelToRay(cam.Project(c[2])), R3 = cam.PixelToRay(cam.Project(c[3])),
                CameraPosition = cam.Pose.position, CaptureTime = TrackingClock.Now,
            };
            tracker.Ingest(new[] { s });
        }

        static string Oneline(string s) => (s ?? "").Replace('\n', ' ');

        static string Owners()
        {
            var sb = new StringBuilder();
            foreach (var r in NetworkedRobot.Spawned.Values)
                sb.Append($"r{r.RobotId}:owner={(r.Owner.Value == RobotOwnership.None ? "-" : r.Owner.Value.ToString())} ");
            return sb.ToString();
        }

        void Log(string line)
        {
            Debug.Log("[NetSmoke] " + line);
            _log.AppendLine(line);
        }

        bool _finished, _checkpointDone;

        void Finish()
        {
            if (_finished) return;
            _finished = true;
            // Final state (e.g. after the other process has left) goes to a second file.
            WriteResult(Path.ChangeExtension(_out, ".final.json"));
            File.WriteAllText(Path.ChangeExtension(_out, ".log"), _log.ToString());
            session.Leave();
            Application.Quit(0);
        }

        void WriteResult(string path)
        {
            var nm = NetworkManager.Singleton;
            ulong me = nm != null ? nm.LocalClientId : ulong.MaxValue;
            int driverRobot = driver.Link != null ? driver.Link.RobotId : -1;
            string linkState = driver.Link != null ? driver.Link.State.ToString() : "none";
            ulong owner1 = NetworkedRobot.Spawned.TryGetValue(1, out var n1) ? n1.Owner.Value : RobotOwnership.None;
            ulong owner2 = NetworkedRobot.Spawned.TryGetValue(2, out var n2) ? n2.Owner.Value : RobotOwnership.None;
            int netOwned = driverRobot > 0 && NetworkedRobot.Spawned.TryGetValue((byte)driverRobot, out var nd) && nd.Owner.Value == me ? 1 : 0;
            tracker.TryGetRobot(2, out var r2, includeRemote: false);

            var json = new StringBuilder();
            json.Append('{');
            json.Append($"\"role\":\"{_role}\",");
            json.Append($"\"connected\":{(nm != null && (nm.IsServer || nm.IsConnectedClient) ? "true" : "false")},");
            json.Append($"\"clientId\":{(me == ulong.MaxValue ? -1 : (long)me)},");
            json.Append($"\"players\":{(NetSessionState.Instance != null ? NetSessionState.Instance.Players.Value : 0)},");
            json.Append($"\"driverRobot\":{driverRobot},");
            json.Append($"\"linkState\":\"{linkState}\",");
            json.Append($"\"driverRobotNetOwnedByMe\":{netOwned},");
            json.Append($"\"owner1\":{(owner1 == RobotOwnership.None ? -1 : (long)owner1)},");
            json.Append($"\"owner2\":{(owner2 == RobotOwnership.None ? -1 : (long)owner2)},");
            json.Append($"\"remoteObservations\":{tracker.RemoteObservations},");
            int odoSent = 0, odoRecv = 0;
            foreach (var nr in NetworkedRobot.Spawned.Values) { odoSent += nr.OdometrySent; odoRecv += nr.OdometryReceived; }
            json.Append($"\"odometrySent\":{odoSent},");
            json.Append($"\"odometryReceived\":{odoRecv},");
            json.Append($"\"robot2Mode\":\"{r2.Mode}\",");
            json.Append($"\"robot2HasOdometry\":{(r2.HasOdometry ? "true" : "false")},");
            json.Append($"\"robot2Tracked\":{(r2.IsTracked ? "true" : "false")},");
            json.Append(System.FormattableString.Invariant($"\"robot2Pos\":[{r2.ArenaPosition.x:F4},{r2.ArenaPosition.y:F4}],"));
            json.Append($"\"remotePoseSamples\":{_remotePoseSamples},");
            json.Append(System.FormattableString.Invariant($"\"remotePoseErrMean\":{(_remotePoseSamples > 0 ? _remotePoseErrSum / _remotePoseSamples : -1):F4},"));
            json.Append(System.FormattableString.Invariant($"\"remotePoseErrMax\":{_remotePoseErrMax:F4}"));
            json.Append('}');
            File.WriteAllText(path, json.ToString());
            Debug.Log("[NetSmoke] RESULT " + path + " " + json);
        }
    }
}
