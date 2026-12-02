using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Tracking diagnostics: a text panel (camera/detector rates, latency, arena and robot state) and
    /// optional outlines of every detected tag drawn in the world, so you can see how well the virtual
    /// quads line up with the printed tags. Green = accepted, orange = rejected by the quality gates.
    /// </summary>
    public sealed class TrackingDebugHud : MonoBehaviour
    {
        [SerializeField] TMP_Text text;
        [SerializeField] PassthroughTagTracker tagTracker;
        [SerializeField] RobotTracker robotTracker;
        [SerializeField] bool drawTagOutlines = true;
        [SerializeField] Material lineMaterial;
        [SerializeField] float outlineSeconds = 0.3f;

        readonly Dictionary<int, LineRenderer> _outlines = new Dictionary<int, LineRenderer>();
        readonly StringBuilder _sb = new StringBuilder(512);
        Transform _outlineRoot;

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
            if (text != null) text.text = BuildText();
            if (drawTagOutlines && lineMaterial != null && robotTracker != null) DrawOutlines();
        }

        string BuildText()
        {
            _sb.Clear();
            if (tagTracker != null)
            {
                _sb.Append($"<b>Camera</b> {tagTracker.Status} {tagTracker.Resolution.x}x{tagTracker.Resolution.y}\n");
                _sb.Append($"detect {tagTracker.ProcessedFps:F0} fps  {tagTracker.LastDetectMs:F0} ms  " +
                           $"latency {tagTracker.LastLatencyMs:F0} ms  tags {tagTracker.LastTagCount}\n");
                foreach (var s in tagTracker.LastSightings)
                    _sb.Append($"  tag {s.TagId}: {s.PixelSize:F0}px  margin {s.DecisionMargin:F0}  ham {s.Hamming}\n");
            }

            if (robotTracker != null && robotTracker.Arena != null)
            {
                var a = robotTracker.Arena;
                if (a.IsCalibrating)
                    _sb.Append($"<b>Arena</b> <color=#FFAA00>calibrating {a.SampleCount}/{a.SamplesNeeded}</color> " +
                               $"- look at tag {robotTracker.ArenaTagId}\n");
                else if (a.IsCalibrated)
                    _sb.Append($"<b>Arena</b> <color=#44FF44>OK</color> floor {a.FloorY:F3} m  " +
                               $"spread {a.LastCalibration.PositionSpread * 1000f:F0} mm  (R-stick click / C = redo)\n");
                else
                    _sb.Append("<b>Arena</b> not calibrated (R-stick click / C)\n");

                foreach (var b in robotTracker.Bindings)
                {
                    robotTracker.TryGetRobot(b.RobotId, out var r);
                    if (!r.HasPose) { _sb.Append($"<b>{b.Name}</b> (tag {b.TagId}) not seen\n"); continue; }
                    string state = r.Mode switch
                    {
                        TrackingMode.Camera => "<color=#44FF44>camera</color>",
                        TrackingMode.DeadReckoning => $"<color=#88CCFF>odometry {r.SecondsSinceSeen:F1}s</color>",
                        _ => $"<color=#AAAAAA>lost {r.SecondsSinceSeen:F1}s</color>",
                    };
                    if (r.FromRemote) state += " (host)";
                    _sb.Append($"<b>{b.Name}</b> {state} x {r.ArenaPosition.x:+0.000;-0.000} z {r.ArenaPosition.y:+0.000;-0.000} " +
                               $"yaw {r.ArenaYaw:+0;-0}°  ±{r.PositionStd * 100f:F1} cm  v {r.ArenaVelocity.magnitude:F2} m/s" +
                               $"  odo {(r.HasOdometry ? r.OdometrySamples.ToString() : "-")}  size err {r.LastSizeError * 100f:F0}%\n");
                }
                _sb.Append($"rejected sightings: {robotTracker.RejectedSightings}");
                if (robotTracker.RemoteObservations > 0) _sb.Append($"  from other headsets: {robotTracker.RemoteObservations}");
                _sb.Append('\n');
                if (a.IsCalibrated && TrackingClock.Now - robotTracker.ArenaMarkerCheckTime < 1.0)
                    _sb.Append($"marker check: {robotTracker.ArenaMarkerOffset.magnitude * 100f:F1} cm, " +
                               $"{Mathf.Abs(robotTracker.ArenaMarkerYawError):F1}°\n");
            }

            AppendSession();
            return _sb.ToString();
        }

        void AppendSession()
        {
            if (_session == null) _session = FindFirstObjectByType<ARRB.Networking.ArenaSession>();
            if (_anchorSync == null) _anchorSync = FindFirstObjectByType<ARRB.Networking.ArenaAnchorSync>();
            if (_session == null) return;
            _sb.Append($"<b>Session</b> {_session.Status}\n");
            if (_anchorSync != null && _anchorSync.IsSpawned)
                _sb.Append($"<b>Alignment</b> {_anchorSync.Alignment}: {_anchorSync.Status}\n");
            foreach (var r in ARRB.Networking.NetworkedRobot.Spawned.Values)
            {
                ulong owner = r.Owner.Value;
                string who = owner == ARRB.Networking.RobotOwnership.None ? "free"
                    : owner == r.NetworkManager.LocalClientId ? "you" : $"player {owner}";
                _sb.Append($"  robot {r.RobotId}: {who}{(r.MotorsAllowed.Value ? "" : " (frozen)")}" +
                           $"  obs sent {r.ObservationsSent} / recv {r.ObservationsReceived}" +
                           $"  odo sent {r.OdometrySent} / recv {r.OdometryReceived}\n");
            }
        }

        ARRB.Networking.ArenaSession _session;
        ARRB.Networking.ArenaAnchorSync _anchorSync;

        void DrawOutlines()
        {
            double now = TrackingClock.Now;
            foreach (var kv in robotTracker.LastSolutions)
            {
                var (sol, time, accepted) = kv.Value;
                if (!_outlines.TryGetValue(kv.Key, out var lr))
                {
                    lr = LineShapes.Create(_outlineRoot, $"Tag{kv.Key}", lineMaterial, Color.green, 0.003f, true, worldSpace: true);
                    lr.positionCount = 4;
                    _outlines[kv.Key] = lr;
                }
                bool fresh = now - time <= outlineSeconds;
                lr.enabled = fresh;
                if (!fresh) continue;
                lr.SetPosition(0, sol.C0);
                lr.SetPosition(1, sol.C1);
                lr.SetPosition(2, sol.C2);
                lr.SetPosition(3, sol.C3);
                LineShapes.SetColor(lr, accepted ? Color.green : new Color(1f, 0.55f, 0f));
            }
        }
    }
}
