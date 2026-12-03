using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Tracking diagnostics:
    /// - a text panel: camera/detector rates, latency, every tag seen in the last second with its verdict
    ///   (accepted, or why it was rejected), arena, robots and session;
    /// - an outline on every detected tag, placed with the tag's full 3D pose so it sits on the real tag in both
    ///   eyes whatever its orientation. Green = used for tracking, orange = detected but rejected
    ///   (e.g. a tag on an upright screen: tags must lie flat);
    /// - a one-line summary in the log every few seconds (readable with adb logcat).
    /// The panel and outlines only show in developer mode (<see cref="ARRB.UI.DebugPanels"/>); the log always runs.
    /// </summary>
    public sealed class TrackingDebugHud : MonoBehaviour
    {
        [SerializeField] TMP_Text text;
        [SerializeField] PassthroughTagTracker tagTracker;
        [SerializeField] RobotTracker robotTracker;
        [SerializeField] bool drawTagOutlines = true;
        [SerializeField] Material lineMaterial;
        [SerializeField] float outlineSeconds = 0.3f;
        [SerializeField] float logEverySeconds = 5f;

        struct Seen
        {
            public double Time;
            public float PixelSize, Margin;
            public Vector3[] Corners;
            public bool HasCorners;
        }

        readonly Dictionary<int, Seen> _seen = new Dictionary<int, Seen>();
        readonly Dictionary<int, LineRenderer> _outlines = new Dictionary<int, LineRenderer>();
        readonly StringBuilder _sb = new StringBuilder(1024);
        readonly Vector3[] _tmpCorners = new Vector3[4];
        Transform _outlineRoot;
        float _nextLog;
        double _lastProcessed = double.NegativeInfinity;

        void Awake()
        {
            if (text == null) text = GetComponent<TMP_Text>();
            if (tagTracker == null) tagTracker = FindFirstObjectByType<PassthroughTagTracker>();
            if (robotTracker == null) robotTracker = FindFirstObjectByType<RobotTracker>();
            _outlineRoot = new GameObject("TagOutlines").transform;
        }

        void OnDestroy()
        {
            if (_outlineRoot != null) Destroy(_outlineRoot.gameObject);
        }

        void LateUpdate()
        {
            CollectSightings();
            bool on = ARRB.UI.DebugPanels.IsOn;
            if (text != null)
            {
                if (text.enabled != on) text.enabled = on;
                if (on) text.text = BuildText(rich: true);
            }
            if (_outlineRoot != null && _outlineRoot.gameObject.activeSelf != on) _outlineRoot.gameObject.SetActive(on);
            if (on && drawTagOutlines && lineMaterial != null) DrawOutlines();
            if (Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + logEverySeconds;
                Debug.Log("[ARRB] diag: " + BuildText(rich: false).Replace('\n', '|'));
            }
        }

        void CollectSightings()
        {
            if (tagTracker == null) return;
            foreach (var s in tagTracker.LastSightings)
            {
                if (s.CaptureTime <= _lastProcessed && _seen.ContainsKey(s.TagId)) continue;
                var seen = new Seen { Time = s.CaptureTime, PixelSize = s.PixelSize, Margin = s.DecisionMargin };
                if (robotTracker != null && robotTracker.TryGetTagInfo(s.TagId, out float size, out _) &&
                    TagGeometry.TrySolveTagPose(s.R0, s.R1, s.R2, s.R3, size, _tmpCorners))
                {
                    seen.Corners = (Vector3[])_tmpCorners.Clone();
                    seen.HasCorners = true;
                }
                _seen[s.TagId] = seen;
            }
            foreach (var s in tagTracker.LastSightings)
                if (s.CaptureTime > _lastProcessed) _lastProcessed = s.CaptureTime;
        }

        string BuildText(bool rich)
        {
            string B(string s) => rich ? $"<b>{s}</b>" : s;
            string C(string color, string s) => rich ? $"<color={color}>{s}</color>" : s;
            double now = TrackingClock.Now;
            _sb.Clear();

            if (tagTracker != null)
            {
                _sb.Append($"{B("Camera")} {tagTracker.Status} {tagTracker.Resolution.x}x{tagTracker.Resolution.y}  " +
                           $"{tagTracker.ProcessedFps:F0} fps  {tagTracker.LastDetectMs:F0} ms  latency {tagTracker.LastLatencyMs:F0} ms\n");
                int recent = 0;
                foreach (var kv in _seen)
                {
                    if (now - kv.Value.Time > 1.0) continue;
                    recent++;
                    string label = robotTracker != null && robotTracker.TryGetTagInfo(kv.Key, out _, out var l) ? l : "unknown";
                    string verdict = robotTracker != null ? robotTracker.GetTagVerdict(kv.Key) : "";
                    string color = verdict.StartsWith("rejected") ? "#FF9900" : "#44FF44";
                    _sb.Append($"  tag {kv.Key} ({label}) {kv.Value.PixelSize:F0}px: {C(color, verdict)}\n");
                }
                if (recent == 0) _sb.Append("  no tags in view\n");
            }

            if (robotTracker != null && robotTracker.Arena != null)
            {
                var a = robotTracker.Arena;
                string size = $"{a.Size.x:F2} x {a.Size.y:F2} m";
                if (a.IsCalibrating)
                    _sb.Append($"{B("Arena")} {C("#FFAA00", $"calibrating {a.SampleCount}/{a.SamplesNeeded}")} - look at tag {robotTracker.ArenaTagId} lying flat where you'll play (or set it up from the menu)" +
                               (a.CalibrationProblem != null ? $"\n  {C("#FF6644", "last try: " + a.CalibrationProblem)}" : "") + "\n");
                else if (a.IsCalibrated)
                    _sb.Append($"{B("Arena")} {C("#44FF44", "OK")} {size}  surface {a.SurfaceY:F3} m{(a.IsFollowingAnchor ? "  anchored" : "")}\n");
                else
                    _sb.Append($"{B("Arena")} not set (menu > Arena, or look at the marker)\n");

                foreach (var b in robotTracker.Bindings)
                {
                    robotTracker.TryGetRobot(b.RobotId, out var r);
                    if (!r.HasPose) { _sb.Append($"{B(b.Name)}: no pose yet\n"); continue; }
                    string state = r.Mode switch
                    {
                        TrackingMode.Camera => C("#44FF44", "camera"),
                        TrackingMode.DeadReckoning => C("#88CCFF", $"odometry {r.SecondsSinceSeen:F1}s"),
                        _ => C("#AAAAAA", $"lost {r.SecondsSinceSeen:F1}s"),
                    };
                    if (r.FromRemote) state += " (host)";
                    _sb.Append($"{B(b.Name)} {state} x {r.ArenaPosition.x:+0.00;-0.00} z {r.ArenaPosition.y:+0.00;-0.00} " +
                               $"yaw {r.ArenaYaw:+0;-0}  ±{r.PositionStd * 100f:F1} cm  odo {(r.HasOdometry ? r.OdometrySamples.ToString() : "-")}\n");
                }
                if (a.IsCalibrated && TrackingClock.Now - robotTracker.ArenaMarkerCheckTime < 1.0)
                    _sb.Append($"marker check: {robotTracker.ArenaMarkerOffset.magnitude * 100f:F1} cm, " +
                               $"{Mathf.Abs(robotTracker.ArenaMarkerYawError):F1} deg\n");
            }

            AppendSession(B);
            var occ = ARRB.Visuals.RealWorldOcclusion.Instance;
            var rq = ARRB.Visuals.RenderQuality.Instance;
            if (rq != null) _sb.Append($"{B("Resolution")} {rq.Status}\n");
            if (occ != null) _sb.Append($"{B("Occlusion")} {occ.Status}\n");
            return _sb.ToString();
        }

        void AppendSession(System.Func<string, string> bold)
        {
            if (_session == null) _session = FindFirstObjectByType<ARRB.Networking.ArenaSession>();
            if (_anchorSync == null) _anchorSync = FindFirstObjectByType<ARRB.Networking.ArenaAnchorSync>();
            if (_session == null) return;
            _sb.Append($"{bold("Session")} {_session.Status}\n");
            if (_anchorSync != null && _anchorSync.IsSpawned)
                _sb.Append($"{bold("Alignment")} {_anchorSync.Alignment}: {_anchorSync.Status}\n");
            foreach (var r in ARRB.Networking.NetworkedRobot.Spawned.Values)
            {
                ulong owner = r.Owner.Value;
                string who = owner == ARRB.Networking.RobotOwnership.None ? "free"
                    : owner == r.NetworkManager.LocalClientId ? "you" : $"player {owner}";
                _sb.Append($"  robot {r.RobotId}: {who}{(r.MotorsAllowed.Value ? "" : " (frozen)")}" +
                           $"  obs {r.ObservationsSent}/{r.ObservationsReceived}  odo {r.OdometrySent}/{r.OdometryReceived}\n");
            }
        }

        ARRB.Networking.ArenaSession _session;
        ARRB.Networking.ArenaAnchorSync _anchorSync;

        void DrawOutlines()
        {
            double now = TrackingClock.Now;
            foreach (var kv in _seen)
            {
                if (!_outlines.TryGetValue(kv.Key, out var lr))
                {
                    lr = LineShapes.Create(_outlineRoot, $"Tag{kv.Key}", lineMaterial, Color.green, 0.003f, true, worldSpace: true);
                    lr.positionCount = 4;
                    _outlines[kv.Key] = lr;
                }
                bool show = kv.Value.HasCorners && now - kv.Value.Time <= outlineSeconds;
                lr.enabled = show;
                if (!show) continue;
                for (int i = 0; i < 4; i++) lr.SetPosition(i, kv.Value.Corners[i]);
                bool rejected = robotTracker != null && robotTracker.GetTagVerdict(kv.Key).StartsWith("rejected");
                LineShapes.SetColor(lr, rejected ? new Color(1f, 0.55f, 0f) : Color.green);
            }
        }
    }
}
