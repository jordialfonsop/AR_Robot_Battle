using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

namespace ARRB.Robots
{
    public enum DriveScheme
    {
        /// <summary>Right trigger = forward, left trigger = reverse, left stick X = steer.</summary>
        Triggers,
        /// <summary>Left stick Y = throttle, right stick X = steer.</summary>
        Arcade,
    }

    /// <summary>
    /// Finds a robot, claims it and drives it with the Quest 3 Touch controllers
    /// (keyboard / gamepad also work, for testing in the Editor against tools/robot_sim.py).
    ///
    /// Controls (Quest):  A or X = enable / disable motors · B or Y = E-STOP all robots
    ///                    left stick click = switch to the next robot
    /// Keyboard:          W/S throttle · A/D steer · E enable · Space E-STOP · Tab next robot
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RobotDriver : MonoBehaviour
    {
        [Header("Robot selection")]
        [Tooltip("Robot id to claim. 0 = first free robot found.")]
        [SerializeField] int preferredRobotId;
        [Tooltip("Skip discovery and connect to this IP (e.g. 192.168.1.50). Leave empty to use beacons.")]
        [SerializeField] string manualAddress = "";
        [SerializeField] int manualPort = RobotProtocol.DefaultCmdPort;
        [SerializeField] int beaconPort = RobotProtocol.BeaconPort;

        [Header("Driving")]
        [SerializeField] DriveScheme scheme = DriveScheme.Triggers;
        [SerializeField, Range(0f, 0.5f)] float deadzone = 0.12f;
        [Tooltip("0 = linear, 1 = fully cubic (finer control near centre).")]
        [SerializeField, Range(0f, 1f)] float expo = 0.4f;
        [SerializeField, Range(0f, 1f)] float steerScale = 0.7f;
        [SerializeField, Range(0, 100)] int speedCapPct = 100;

        [Header("Feedback")]
        [SerializeField] bool haptics = true;

        public RobotLink Link { get; private set; }
        public DiscoveredRobot CurrentRobot { get; private set; }
        public float Throttle { get; private set; }
        public float Steer { get; private set; }
        public string StatusText { get; private set; } = "";
        public IReadOnlyList<DiscoveredRobot> KnownRobots => _known;

        RobotDiscovery _discovery;
        List<DiscoveredRobot> _known = new List<DiscoveredRobot>();
        readonly uint _token = RobotLink.NewToken();
        RobotLinkState _lastState = RobotLinkState.Released;
        bool _lastFailsafe;
        int _skipRobotId = -1;
        int _awaitingGrant = -1;
        float _nextDiscoveryPoll;

        InputAction _forward, _reverse, _steer, _arcadeThrottle, _arcadeSteer, _kbThrottle, _kbSteer;
        InputAction _toggleEnable, _estop, _nextRobot;

        /// <summary>Change the robot-beacon port before the component is enabled (tests, several apps on one PC).</summary>
        public void SetBeaconPort(int port) => beaconPort = port;

        // ------------------------------------------------------------ lifecycle
        void Awake() => CreateActions();

        void OnEnable()
        {
            foreach (var a in AllActions()) a.Enable();
            if (string.IsNullOrWhiteSpace(manualAddress))
            {
                _discovery = new RobotDiscovery(beaconPort);
                try { _discovery.Start(); }
                catch (System.Exception e)
                {
                    Debug.LogError($"[ARRB] Robot discovery could not start on UDP {beaconPort}: {e.Message}");
                }
            }
        }

        void OnDisable()
        {
            foreach (var a in AllActions()) a.Disable();
            DropLink();
            _discovery?.Dispose();
            _discovery = null;
        }

        void OnDestroy()
        {
            foreach (var a in AllActions()) a.Dispose();
        }

        // Headset taken off / system menu opened: stop the robot immediately.
        void OnApplicationPause(bool paused) { if (paused) SafeStop(); }
        void OnApplicationFocus(bool focused) { if (!focused) SafeStop(); }

        void SafeStop()
        {
            if (Link == null) return;
            Link.SetDrive(0, 0);
            Link.Enabled = false;
        }

        // ------------------------------------------------------------ main loop
        void Update()
        {
            if (Time.unscaledTime >= _nextDiscoveryPoll && _discovery != null)
            {
                _known = _discovery.Snapshot();
                _nextDiscoveryPoll = Time.unscaledTime + 0.25f;
            }

            _awaitingGrant = -1;
            if (Link == null) TryConnect();
            bool sessionAllowsMotors = ApplyClaimGate();

            if (_nextRobot.WasPressedThisFrame()) SwitchToNextRobot();
            if (_estop.WasPressedThisFrame()) EStop();

            if (Link != null)
            {
                if (_toggleEnable.WasPressedThisFrame())
                {
                    if (Link.State == RobotLinkState.Owned && sessionAllowsMotors)
                    {
                        Link.Enabled = !Link.Enabled;
                        Pulse(Link.Enabled ? 0.6f : 0.3f, Link.Enabled ? 0.12f : 0.06f);
                    }
                    else Pulse(0.2f, 0.03f);
                }

                ReadDriveInput(out float throttle, out float steer);
                Throttle = throttle;
                Steer = steer;
                Link.SpeedCapPct = RobotClaimGate.TryGetActive(out var g)
                    ? Mathf.Min(speedCapPct, g.SpeedCapPct(Link.RobotId))
                    : speedCapPct;
                Link.SetDrive(throttle, steer);
                WatchLinkEvents();
            }

            StatusText = BuildStatus();
        }

        // ------------------------------------------------------------ multiplayer arbitration
        /// <summary>
        /// In a multiplayer session the host decides who owns which robot. Returns false while the session
        /// doesn't let this player run the motors (not granted yet, or frozen by the host).
        /// </summary>
        bool ApplyClaimGate()
        {
            if (Link == null || !RobotClaimGate.TryGetActive(out var gate)) return true;

            switch (gate.Query(Link.RobotId))
            {
                case RobotClaimDecision.Denied:
                    Debug.Log($"[ARRB] Robot {Link.RobotId} belongs to another player; releasing it.");
                    _skipRobotId = Link.RobotId;
                    DropLink(releaseGate: false);
                    Pulse(0.8f, 0.2f);
                    return false;
                case RobotClaimDecision.Pending:
                    gate.Request(Link.RobotId);
                    _awaitingGrant = Link.RobotId;
                    Link.Enabled = false;
                    return false;
            }
            if (!gate.MotorsAllowed(Link.RobotId))
            {
                Link.Enabled = false;
                return false;
            }
            return true;
        }

        /// <summary>With a session active, only start a link once the host has granted the robot.</summary>
        bool GateAllowsStart(byte robotId)
        {
            if (!RobotClaimGate.TryGetActive(out var gate)) return true;
            switch (gate.Query(robotId))
            {
                case RobotClaimDecision.Granted: return true;
                case RobotClaimDecision.Pending:
                    gate.Request(robotId);
                    _awaitingGrant = robotId;
                    return false;
                default: return false;
            }
        }

        static bool OwnedByOtherPlayer(byte robotId) =>
            RobotClaimGate.TryGetActive(out var gate) && gate.Query(robotId) == RobotClaimDecision.Denied;

        // ------------------------------------------------------------ robot selection
        void TryConnect()
        {
            if (!string.IsNullOrWhiteSpace(manualAddress))
            {
                if (!IPAddress.TryParse(manualAddress.Trim(), out var ip)) return;
                byte id = (byte)(preferredRobotId > 0 ? preferredRobotId : 1);
                if (GateAllowsStart(id)) StartLink(id, new IPEndPoint(ip, manualPort), null);
                return;
            }

            DiscoveredRobot pick = null;
            foreach (var r in _known)
            {
                if (OwnedByOtherPlayer(r.Beacon.RobotId)) continue;
                if (preferredRobotId > 0)
                {
                    if (r.Beacon.RobotId == preferredRobotId) { pick = r; break; }
                    continue;
                }
                if (r.Beacon.RobotId == _skipRobotId) continue;
                if (r.IsFree || r.Beacon.OwnerToken == _token) { pick = r; break; }
            }
            if (pick == null && _skipRobotId >= 0 && preferredRobotId == 0)
                _skipRobotId = -1;  // nothing else is free: allow the skipped one again next poll
            if (pick != null && GateAllowsStart(pick.Beacon.RobotId))
                StartLink(pick.Beacon.RobotId, pick.CommandEndPoint, pick);
        }

        void StartLink(byte robotId, IPEndPoint ep, DiscoveredRobot info)
        {
            CurrentRobot = info;
            Link = new RobotLink(robotId, ep, _token);
            if (info != null && TryParseHex(info.Beacon.ColorHex, out var c)) Link.SetLed(c.r, c.g, c.b);
            Link.Start();
            _lastState = Link.State;
            Debug.Log($"[ARRB] Claiming robot {robotId} at {ep}");
        }

        void DropLink(bool releaseGate = true)
        {
            if (Link == null) return;
            if (releaseGate && RobotClaimGate.TryGetActive(out var gate)) gate.Release(Link.RobotId);
            Link.SetDrive(0, 0);
            Link.Enabled = false;
            Link.Dispose();
            Link = null;
            CurrentRobot = null;
        }

        void SwitchToNextRobot()
        {
            if (!string.IsNullOrWhiteSpace(manualAddress)) return;
            int current = Link != null ? Link.RobotId : -1;
            DropLink();
            preferredRobotId = 0;
            _skipRobotId = current;
            Pulse(0.3f, 0.05f);
        }

        void EStop()
        {
            if (Link != null) Link.SendEstop();
            else
            {
                // No link yet: still broadcast an e-stop to every robot.
                using var tmp = new RobotLink(1, new IPEndPoint(IPAddress.Broadcast, RobotProtocol.DefaultCmdPort), _token);
                tmp.SendEstop();
            }
            Pulse(1f, 0.4f);
            Debug.LogWarning("[ARRB] E-STOP sent");
        }

        // ------------------------------------------------------------ input
        void ReadDriveInput(out float throttle, out float steer)
        {
            float t, s;
            if (scheme == DriveScheme.Triggers)
            {
                t = _forward.ReadValue<float>() - _reverse.ReadValue<float>();
                s = _steer.ReadValue<float>();
            }
            else
            {
                t = _arcadeThrottle.ReadValue<float>();
                s = _arcadeSteer.ReadValue<float>();
            }
            t = Shape(t) + _kbThrottle.ReadValue<float>() * 0.6f;
            s = Shape(s) + _kbSteer.ReadValue<float>() * 0.6f;
            throttle = Mathf.Clamp(t, -1f, 1f);
            steer = Mathf.Clamp(s * steerScale, -1f, 1f);
        }

        float Shape(float x)
        {
            float a = Mathf.Abs(x);
            if (a < deadzone) return 0f;
            a = (a - deadzone) / (1f - deadzone);
            a = (1f - expo) * a + expo * a * a * a;
            return Mathf.Sign(x) * Mathf.Clamp01(a);
        }

        void CreateActions()
        {
            _forward = new InputAction("Forward", InputActionType.Value, expectedControlType: "Axis");
            _forward.AddBinding("<XRController>{RightHand}/trigger");
            _forward.AddBinding("<Gamepad>/rightTrigger");

            _reverse = new InputAction("Reverse", InputActionType.Value, expectedControlType: "Axis");
            _reverse.AddBinding("<XRController>{LeftHand}/trigger");
            _reverse.AddBinding("<Gamepad>/leftTrigger");

            _steer = new InputAction("Steer", InputActionType.Value, expectedControlType: "Axis");
            _steer.AddBinding("<XRController>{LeftHand}/thumbstick/x");
            _steer.AddBinding("<Gamepad>/leftStick/x");

            _arcadeThrottle = new InputAction("ArcadeThrottle", InputActionType.Value, expectedControlType: "Axis");
            _arcadeThrottle.AddBinding("<XRController>{LeftHand}/thumbstick/y");
            _arcadeThrottle.AddBinding("<Gamepad>/leftStick/y");

            _arcadeSteer = new InputAction("ArcadeSteer", InputActionType.Value, expectedControlType: "Axis");
            _arcadeSteer.AddBinding("<XRController>{RightHand}/thumbstick/x");
            _arcadeSteer.AddBinding("<Gamepad>/rightStick/x");

            _kbThrottle = new InputAction("KeyboardThrottle", InputActionType.Value, expectedControlType: "Axis");
            _kbThrottle.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/s").With("Positive", "<Keyboard>/w");
            _kbThrottle.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/downArrow").With("Positive", "<Keyboard>/upArrow");

            _kbSteer = new InputAction("KeyboardSteer", InputActionType.Value, expectedControlType: "Axis");
            _kbSteer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/a").With("Positive", "<Keyboard>/d");
            _kbSteer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/leftArrow").With("Positive", "<Keyboard>/rightArrow");

            _toggleEnable = new InputAction("ToggleEnable", InputActionType.Button);
            _toggleEnable.AddBinding("<XRController>{RightHand}/primaryButton");
            _toggleEnable.AddBinding("<XRController>{LeftHand}/primaryButton");
            _toggleEnable.AddBinding("<Keyboard>/e");
            _toggleEnable.AddBinding("<Gamepad>/buttonSouth");

            _estop = new InputAction("EStop", InputActionType.Button);
            _estop.AddBinding("<XRController>{RightHand}/secondaryButton");
            _estop.AddBinding("<XRController>{LeftHand}/secondaryButton");
            _estop.AddBinding("<Keyboard>/space");
            _estop.AddBinding("<Gamepad>/buttonEast");

            _nextRobot = new InputAction("NextRobot", InputActionType.Button);
            _nextRobot.AddBinding("<XRController>{LeftHand}/thumbstickClicked");
            _nextRobot.AddBinding("<Keyboard>/tab");
            _nextRobot.AddBinding("<Gamepad>/select");
        }

        IEnumerable<InputAction> AllActions()
        {
            yield return _forward; yield return _reverse; yield return _steer;
            yield return _arcadeThrottle; yield return _arcadeSteer;
            yield return _kbThrottle; yield return _kbSteer;
            yield return _toggleEnable; yield return _estop; yield return _nextRobot;
        }

        // ------------------------------------------------------------ feedback
        void WatchLinkEvents()
        {
            var st = Link.State;
            if (st != _lastState)
            {
                Debug.Log($"[ARRB] Robot {Link.RobotId}: {_lastState} -> {st}");
                if (st == RobotLinkState.Owned) Pulse(0.5f, 0.15f);
                else if (st == RobotLinkState.Lost) Pulse(1f, 0.3f);
                _lastState = st;
            }
            bool failsafe = Link.TryGetTelemetry(out var t, out _) && t.Failsafe;
            if (failsafe && !_lastFailsafe) Pulse(0.8f, 0.1f);
            _lastFailsafe = failsafe;
        }

        void Pulse(float amplitude, float duration)
        {
            if (!haptics) return;
            foreach (var d in InputSystem.devices)
                if (d is XRControllerWithRumble rumble)
                    rumble.SendImpulse(amplitude, duration);
        }

        string BuildStatus()
        {
            var sb = new StringBuilder(256);
            if (Link == null)
            {
                if (_awaitingGrant >= 0) sb.Append($"Waiting for the host to grant robot #{_awaitingGrant}...");
                else sb.Append(_discovery == null && string.IsNullOrWhiteSpace(manualAddress)
                    ? "Discovery not running"
                    : $"Searching for robots... ({_known.Count} seen)");
                foreach (var r in _known)
                {
                    string owner = OwnedByOtherPlayer(r.Beacon.RobotId) ? "other player" : r.IsFree ? "free" : "owned";
                    sb.Append($"\n  #{r.Beacon.RobotId} {r.Beacon.Name} {owner}");
                }
                return sb.ToString();
            }

            string name = CurrentRobot != null ? CurrentRobot.Beacon.Name : $"#{Link.RobotId}";
            sb.Append($"<b>{name}</b>  {Link.State}");
            if (_awaitingGrant == Link.RobotId) sb.Append("  <color=#FFAA00>waiting for host</color>");
            if (Link.TryGetTelemetry(out var t, out double age))
            {
                string motor = !t.Enabled ? "<color=#AAAAAA>DISABLED (press A)</color>"
                    : t.Failsafe ? "<color=#FF8800>FAILSAFE</color>"
                    : "<color=#44FF44>ENABLED</color>";
                sb.Append($"  {motor}");
                sb.Append($"\nout L {t.LeftOut,4} R {t.RightOut,4}   cap {t.SpeedCapPct}%");
                sb.Append($"\nenc {t.EncLeft} / {t.EncRight}   yaw {t.YawDegrees:F1}");
                if (t.BatteryMv > 0) sb.Append($"   bat {t.BatteryMv / 1000f:F2} V");
                sb.Append($"\nlink {age * 1000:F0} ms   pkts {Link.TelemetryCount}");
            }
            else if (Link.State == RobotLinkState.Refused)
            {
                sb.Append("\nOwned by another player. Click left stick for next robot.");
            }
            sb.Append($"\ncmd thr {Throttle:+0.00;-0.00} steer {Steer:+0.00;-0.00}");
            return sb.ToString();
        }

        static bool TryParseHex(string hex, out Color32 c)
        {
            c = new Color32(255, 255, 255, 255);
            if (string.IsNullOrEmpty(hex) || hex.Length != 6) return false;
            if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
            c = new Color32((byte)(v >> 16), (byte)(v >> 8), (byte)v, 255);
            return true;
        }
    }
}
