using ARRB.Robots;
using ARRB.Tracking;
using TMPro;
using UnityEngine;

namespace ARRB.UI
{
    /// <summary>
    /// The player-facing driving badge: a small chunky pill floating above the steering wheel that says what
    /// you need to know, in plain words: looking for a robot, waiting for the host, "turn the key to start",
    /// connection lost... It flashes "GO!" when the motors start and then gets out of the way.
    /// In a game's lobby it asks you to turn the key when ready and counts who is; it also owns the race countdown
    /// (<see cref="CountdownView"/>). Hidden while the menu is open. Follows the head lazily, like the wheel.
    /// </summary>
    public sealed class DriveHud : MonoBehaviour
    {
        [SerializeField] RobotDriver driver;
        [SerializeField] RobotTracker tracker;
        [SerializeField] Material toonMaterial;
        [SerializeField] float forward = 0.5f, below = 0.13f, followAngle = 40f;

        const float H = 0.055f;
        float _width = -1f;
        MeshFilter _pill, _plate;

        Material _mat;
        Transform _body;
        MeshRenderer _dot;
        TextMeshPro _text;
        float _show, _goTimer, _pop;
        RobotDriver.DriveState _last = (RobotDriver.DriveState)(-1);
        bool _placed, _following;
        Color32 _dotColor;

        void Awake()
        {
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
            if (tracker == null) tracker = FindFirstObjectByType<RobotTracker>();
            EnsureBuilt();
            if (Application.isPlaying)
            {
                var cd = new GameObject("RaceCountdown").AddComponent<CountdownView>();
                cd.Init(toonMaterial);
            }
        }

        public void SetMaterial(Material toon) => toonMaterial = toon;

        /// <summary>Shows a fixed message (Editor previews).</summary>
        public void ShowPreview(string msg, Color32 accent)
        {
            EnsureBuilt();
            _text.text = msg;
            Fit();
            SetDot(accent);
            _body.localScale = Vector3.one;
            _body.gameObject.SetActive(true);
        }

        void EnsureBuilt()
        {
            if (_body != null) return;
            _mat = UiKit.UiMaterial(toonMaterial);
            _body = new GameObject("Badge").transform;
            _body.SetParent(transform, false);
            _plate = UiKit.MeshObject(_body, "Plate", null, _mat).GetComponent<MeshFilter>();
            _plate.transform.localPosition = new Vector3(0.007f, -0.007f, 0.01f);
            _pill = UiKit.MeshObject(_body, "Pill", null, _mat).GetComponent<MeshFilter>();
            _dot = UiKit.MeshObject(_body, "Dot", null, _mat);
            _text = UiKit.Label(_body, "Text", 0.19f, UiPalette.Cream, TextAlignmentOptions.Center, new Vector2(0.6f, H), 0.2f, false, 1f);
            _text.transform.localPosition = new Vector3(0.015f, 0, -0.011f);
            Fit();
            _body.localScale = Vector3.one * 0.001f;
        }

        void OnDestroy()
        {
            UiKit.Release(_mat);
        }

        void LateUpdate()
        {
            float dt = Time.unscaledDeltaTime;
            var head = Camera.main != null ? Camera.main.transform : null;
            bool want = driver != null && head != null && !InputFocus.MenuOpen;
            string msg = null;
            Color32 accent = UiPalette.Cyan;
            if (want)
            {
                var st = driver.State;
                if (st != _last)
                {
                    // (In a game the countdown already shouts GO!)
                    if (st == RobotDriver.DriveState.Driving && _last != (RobotDriver.DriveState)(-1) && !Match.TryGetActive(out _))
                        _goTimer = 1.4f;
                    _last = st;
                    _pop = 1f;
                }
                string name = RobotName(out var teamColor);
                accent = teamColor;
                if (Match.TryGetActive(out var match) && match.Phase != MatchPhase.Racing)
                {
                    msg = LobbyMessage(match, out accent);
                    st = (RobotDriver.DriveState)(-2);   // skip the robot messages below
                }
                switch (st)
                {
                    case RobotDriver.DriveState.Searching:
                        msg = "Looking for a robot" + Dots(); accent = UiPalette.Cyan; break;
                    case RobotDriver.DriveState.WaitingForHost:
                        msg = "Waiting for the host" + Dots(); accent = UiPalette.Lavender; break;
                    case RobotDriver.DriveState.Connecting:
                        msg = $"Connecting to <b>{name}</b>" + Dots(); break;
                    case RobotDriver.DriveState.Taken:
                        msg = $"<b>{name}</b> is taken · <color={UiPalette.YellowHex}>click L-stick</color> for another"; accent = UiPalette.Orange; break;
                    case RobotDriver.DriveState.Lost:
                        msg = $"<color={UiPalette.OrangeHex}>Lost <b>{name}</b></color> · reconnecting" + Dots(); accent = UiPalette.Orange; break;
                    case RobotDriver.DriveState.SafetyStop:
                        msg = $"<color={UiPalette.OrangeHex}>Safety stop</color> · <b>{name}</b> stopped itself"; accent = UiPalette.Orange; break;
                    case RobotDriver.DriveState.MotorsOff:
                        msg = $"<b>{name}</b> ready · <color={UiPalette.YellowHex}><b>turn the key</b></color> to start the motors"; break;
                    case RobotDriver.DriveState.Driving:
                        if (_goTimer > 0f) msg = $"<color={UiPalette.MintHex}><b>GO!</b></color>  <b>{name}</b> is yours";
                        else if (SteeringWheel.CurrentGear == Gear.Neutral && !SteeringWheel.ShifterHeld)
                            msg = $"In neutral · grab the lever and push it forward to <color={UiPalette.YellowHex}><b>D</b></color> to drive";
                        break;
                }
            }
            _goTimer -= dt;
            if (msg != null && _text.text != msg) { _text.text = msg; Fit(); }
            SetDot(accent);

            _show = Mathf.MoveTowards(_show, msg != null ? 1f : 0f, dt / 0.25f);
            _pop = Mathf.MoveTowards(_pop, 0f, dt * 3f);
            float s = UiKit.EaseOutBack(_show) * (1f + Mathf.Sin(_pop * Mathf.PI) * 0.08f);
            _body.localScale = Vector3.one * Mathf.Max(0.001f, s);
            _body.gameObject.SetActive(_show > 0f);
            _dot.transform.localRotation = Quaternion.Euler(0, 0, Time.unscaledTime * 90f);
            if (head != null && _show > 0f) Follow(head);
        }

        /// <summary>Sizes the pill to its message (meshes rebuilt in 2 cm steps).</summary>
        void Fit()
        {
            float w = Mathf.Clamp(_text.GetPreferredValues(_text.text).x + 0.075f, 0.16f, 0.7f);
            w = Mathf.Ceil(w / 0.02f) * 0.02f;
            if (Mathf.Approximately(w, _width)) return;
            _width = w;
            UiKit.Release(_pill.sharedMesh);
            UiKit.Release(_plate.sharedMesh);
            _pill.sharedMesh = UiKit.SlabMesh("BadgePill", new Vector2(w, H), 0.016f, H * 0.45f, 2,
                UiPalette.Panel, UiPalette.Edge, UiPalette.Shade(UiPalette.Edge, 0.6f));
            _plate.sharedMesh = UiKit.SlabMesh("BadgePlate", new Vector2(w, H), 0.012f, H * 0.45f, 2,
                UiPalette.Pink, UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 0.6f));
            _text.rectTransform.sizeDelta = new Vector2(w - 0.06f, H);
            _dot.transform.localPosition = new Vector3(-w * 0.5f + 0.028f, 0, -0.01f);
        }

        void SetDot(Color32 accent)
        {
            if (_dotColor.Equals(accent) && _dot.GetComponent<MeshFilter>().sharedMesh != null) return;
            _dotColor = accent;
            var m = new ARRB.Visuals.LowPolyMesh();
            UiKit.Star(m, Vector3.zero, 0.014f, 0.014f, 8, 0.008f, accent, UiPalette.Shade(accent, 0.6f));
            var mf = _dot.GetComponent<MeshFilter>();
            UiKit.Release(mf.sharedMesh);
            mf.sharedMesh = m.ToMesh("Dot");
        }

        static string LobbyMessage(IMatch m, out Color32 accent)
        {
            int players = Mathf.Max(1, m.PlayerCount), ready = Mathf.Min(m.ReadyCount, players);
            if (m.Phase == MatchPhase.Countdown) { accent = UiPalette.Mint; return null; }   // the countdown says it all
            if (!m.LocalReady)
            {
                accent = UiPalette.Yellow;
                return $"<color={UiPalette.YellowHex}><b>Turn the key</b></color> when you're ready" +
                       (players > 1 ? $" · {ready}/{players} ready" : "");
            }
            accent = UiPalette.Mint;
            int waiting = players - ready;
            return $"<color={UiPalette.MintHex}><b>Ready!</b></color> Waiting for {waiting} more player{(waiting == 1 ? "" : "s")}" + Dots();
        }

        string RobotName(out Color32 color)
        {
            color = UiPalette.Cyan;
            if (driver == null || !driver.HasRobot) return "the robot";
            if (tracker != null)
                foreach (var b in tracker.Bindings)
                    if (b.RobotId == driver.RobotId) { color = b.Color; return b.Name; }
            return $"Robot {driver.RobotId}";
        }

        static string Dots() => new string('.', 1 + (int)(Time.unscaledTime * 2f) % 3);

        void Follow(Transform head)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) return;
            fwd.Normalize();
            Vector3 target = head.position + fwd * forward + Vector3.down * below;
            Quaternion rot = Quaternion.LookRotation(fwd) * Quaternion.Euler(12f, 0, 0);
            if (!_placed) { transform.SetPositionAndRotation(target, rot); _placed = true; return; }
            Vector3 to = Vector3.ProjectOnPlane(transform.position - head.position, Vector3.up);
            float angle = to.sqrMagnitude > 1e-4f ? Vector3.Angle(fwd, to) : 180f;
            float drift = Vector3.Distance(transform.position, target);
            if (!_following && (angle > followAngle || drift > 0.3f)) _following = true;
            if (_following)
            {
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 5f);
                transform.SetPositionAndRotation(Vector3.Lerp(transform.position, target, k), Quaternion.Slerp(transform.rotation, rot, k));
                if (drift < 0.01f) _following = false;
            }
        }
    }
}
