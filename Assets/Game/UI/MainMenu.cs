using System;
using System.Collections.Generic;
using ARRB.Audio;
using ARRB.Networking;
using ARRB.Robots;
using ARRB.Tracking;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ARRB.UI
{
    /// <summary>
    /// The game's front end, driven with the controllers (no pointer needed):
    ///   thumbstick up/down = choose · A or trigger = select · B = back · ☰ (left menu button) = open/close.
    /// Keyboard (Editor): arrows, Enter, Backspace, M.
    /// Starts on the <see cref="TitleScreen"/>; A goes to the main menu (<see cref="MenuView"/>): play solo, host or
    /// join a game, arena (scan the marker or place it by hand), settings (sound, occlusion). Developer tools
    /// (real/virtual switch, resolution) only appear in developer mode (<see cref="DebugPanels"/>).
    /// While open, the controllers drive the menu instead of the robot (<see cref="InputFocus"/>).
    /// </summary>
    public sealed class MainMenu : MonoBehaviour
    {
        [SerializeField] MenuView view;
        [SerializeField] TitleScreen title;
        [SerializeField] ArenaSession session;
        [SerializeField] ArenaSetupTool arenaSetup;
        [SerializeField] ArenaFrame arena;
        [SerializeField] RobotDriver driver;
        [SerializeField] float distance = 0.9f;
        [Tooltip("Turn further than this away from the panel and it glides back in front of you.")]
        [SerializeField] float followAngle = 30f;
        [SerializeField] bool showTitleOnStart = true;

        enum Page { Title, Main, Host, Join, Arena, Settings, Developer, ArenaSetup }

        struct Item
        {
            public MenuRow Row;
            public Action Action;
        }

        public bool IsOpen { get; private set; }

        Page _page = Page.Main;
        int _selected;
        readonly List<Item> _items = new List<Item>();
        readonly List<MenuRow> _rows = new List<MenuRow>();
        InputAction _toggle, _nav, _select, _back;
        float _navRepeatAt;
        int _navDir;
        int _openedFrame;

        void Awake()
        {
            if (session == null) session = FindFirstObjectByType<ArenaSession>();
            if (arenaSetup == null) arenaSetup = FindFirstObjectByType<ArenaSetupTool>();
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
            if (view == null) view = GetComponentInChildren<MenuView>(true);
            if (title == null) title = GetComponentInChildren<TitleScreen>(true);

            _toggle = new InputAction("MenuToggle", InputActionType.Button);
            _toggle.AddBinding("<XRController>{LeftHand}/menuButton");
            _toggle.AddBinding("<Keyboard>/m");
            _nav = new InputAction("MenuNav", InputActionType.Value, expectedControlType: "Axis");
            _nav.AddBinding("<XRController>{RightHand}/thumbstick/y");
            _nav.AddBinding("<XRController>{LeftHand}/thumbstick/y");
            _nav.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/downArrow").With("Positive", "<Keyboard>/upArrow");
            _select = new InputAction("MenuSelect", InputActionType.Button);
            _select.AddBinding("<XRController>{RightHand}/primaryButton");
            _select.AddBinding("<XRController>{LeftHand}/primaryButton");
            _select.AddBinding("<XRController>{RightHand}/triggerPressed");
            _select.AddBinding("<Keyboard>/enter");
            _back = new InputAction("MenuBack", InputActionType.Button);
            _back.AddBinding("<XRController>{RightHand}/secondaryButton");
            _back.AddBinding("<XRController>{LeftHand}/secondaryButton");
            _back.AddBinding("<Keyboard>/backspace");

            if (arenaSetup != null) arenaSetup.Finished += () => { _page = Page.Main; _selected = 0; ShowViews(); };
        }

        void OnEnable() { _toggle.Enable(); _nav.Enable(); _select.Enable(); _back.Enable(); }
        void OnDisable() { _toggle.Disable(); _nav.Disable(); _select.Disable(); _back.Disable(); }
        void OnDestroy() { _toggle.Dispose(); _nav.Dispose(); _select.Dispose(); _back.Dispose(); }

        void Start()
        {
            if (showTitleOnStart) Open(Page.Title);
            else Close();
        }

        // ------------------------------------------------------------ open / close
        public void Open() => Open(Page.Main);

        void Open(Page page)
        {
            if (!IsOpen) GameAudio.Play(Sfx.UiOpen);
            IsOpen = true;
            _page = page;
            _selected = 0;
            _openedFrame = Time.frameCount;
            _openedAt = Time.unscaledTime;
            InputFocus.SetMenuOpen(true);
            _placed = false;
            _following = false;
            FollowHead(true);
            ShowViews();
        }

        public void Close()
        {
            if (arenaSetup != null && arenaSetup.IsActive) return;   // finish the arena setup first
            if (session != null && session.IsBrowsing) session.Leave();
            if (IsOpen) GameAudio.Play(Sfx.UiClose);
            IsOpen = false;
            InputFocus.SetMenuOpen(false);
            if (view != null) view.Show(false);
            if (title != null) title.Show(false);
        }

        void ShowViews()
        {
            bool open = IsOpen && _page != Page.ArenaSetup;
            if (title != null) title.Show(open && _page == Page.Title);
            if (view != null) view.Show(open && _page != Page.Title);
        }

        void GoTo(Page page)
        {
            _page = page;
            _selected = 0;
            ShowViews();
        }

        bool _placed, _following;
        float _openedAt;

        /// <summary>
        /// Keeps the menu in front of the head, "lazily": it stays put while you look around a little and glides
        /// back when you turn away, walk off or it is out of reach. Waits for a tracked head pose first — at
        /// startup the camera sits at the tracking origin (on the floor) for a few frames.
        /// </summary>
        void FollowHead(bool snap = false)
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            // (Editor/no-XR fallback: place it anyway after a moment; the follow logic corrects it later.)
            if (head == null || (!HeadIsTracked(head) && Time.unscaledTime - _openedAt < 3f)) return;
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(head.up, Vector3.up);   // looking straight down/up
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 targetPos = head.position + fwd * distance + Vector3.down * 0.1f;
            var targetRot = Quaternion.LookRotation(fwd);

            if (!_placed || snap)
            {
                transform.SetPositionAndRotation(targetPos, targetRot);
                _placed = true;
                return;
            }

            Vector3 toPanel = Vector3.ProjectOnPlane(transform.position - head.position, Vector3.up);
            float angle = toPanel.sqrMagnitude > 1e-4f ? Vector3.Angle(fwd, toPanel) : 180f;
            float dist = toPanel.magnitude;
            float dy = Mathf.Abs(transform.position.y - targetPos.y);
            if (!_following && (angle > followAngle || dist > distance * 1.6f || dist < distance * 0.5f || dy > 0.35f))
                _following = true;
            if (_following)
            {
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 6f);
                transform.SetPositionAndRotation(Vector3.Lerp(transform.position, targetPos, k),
                    Quaternion.Slerp(transform.rotation, targetRot, k));
                if ((transform.position - targetPos).sqrMagnitude < 0.02f * 0.02f) _following = false;
            }
        }

        // The XR camera is parked at the tracking origin (floor level, y = 0) until the first head pose arrives.
        static bool HeadIsTracked(Transform head) => head.localPosition.sqrMagnitude > 1e-6f;

        // ------------------------------------------------------------ update
        bool _closeWhenUp;
        bool? _virtualWhenUp;
        /// <summary>What Play solo starts: virtual karts (default) or real robots tracked by their tags (Developer page).</summary>
        bool _soloVirtual = true;

        void Update()
        {
            // A game we started from the menu is up: apply the chosen robot mode (and get out of the way for solo).
            if (_virtualWhenUp.HasValue)
            {
                var st = NetSessionState.Instance;
                if (st != null && st.IsSpawned && st.IsServer)
                {
                    st.SetVirtualMode(_virtualWhenUp.Value);
                    _virtualWhenUp = null;
                    if (_closeWhenUp) { _closeWhenUp = false; Close(); }
                }
                else if (session != null && !session.IsActive && !session.IsBusy && !session.IsHost && Time.frameCount % 30 == 0
                         && !session.Status.StartsWith("Hosting"))
                {
                    _virtualWhenUp = null;   // hosting failed: stay in the menu
                    _closeWhenUp = false;
                }
            }

            if (_toggle.WasPressedThisFrame() && _page != Page.Title)
            {
                if (IsOpen) Close(); else Open();
                return;
            }
            if (!IsOpen) return;
            FollowHead();

            if (_page == Page.ArenaSetup)
            {
                if (arenaSetup == null || !arenaSetup.IsActive) GoTo(Page.Main);
                return;   // the setup tool owns the controllers
            }

            bool ignorePress = Time.frameCount == _openedFrame || (arenaSetup != null && Time.frameCount == arenaSetup.EndedFrame);
            if (_page == Page.Title)
            {
                if (!ignorePress && _select.WasPressedThisFrame())
                {
                    GameAudio.Play(Sfx.UiSelect);
                    GoTo(Page.Main);
                }
                return;
            }

            BuildItems();
            if (_items.Count > 0) _selected = Mathf.Clamp(_selected, 0, _items.Count - 1);

            // Thumbstick navigation with auto-repeat.
            float v = _nav.ReadValue<float>();
            int dir = v > 0.6f ? -1 : v < -0.6f ? 1 : 0;
            if (dir != 0 && (dir != _navDir || Time.unscaledTime >= _navRepeatAt))
            {
                _selected = (_selected + dir + _items.Count) % Math.Max(1, _items.Count);
                _navRepeatAt = Time.unscaledTime + (dir != _navDir ? 0.45f : 0.18f);
                GameAudio.Play(Sfx.UiMove);
            }
            _navDir = dir;

            if (!ignorePress && _select.WasPressedThisFrame() && _selected < _items.Count)
            {
                GameAudio.Play(Sfx.UiSelect);
                _items[_selected].Action?.Invoke();
            }
            else if (!ignorePress && _back.WasPressedThisFrame())
            {
                GameAudio.Play(Sfx.UiBack);
                Back();
            }

            if (IsOpen && _page != Page.ArenaSetup && _page != Page.Title && view != null)
            {
                BuildItems();   // an action may have changed the page
                _rows.Clear();
                foreach (var it in _items) _rows.Add(it.Row);
                _selected = Mathf.Clamp(_selected, 0, Math.Max(0, _items.Count - 1));
                view.Render(PageTitle(), StatusLine(), _rows, _selected);
            }
        }

        void Back()
        {
            switch (_page)
            {
                case Page.Join: session?.Leave(); GoTo(Page.Main); break;
                case Page.Host: case Page.Arena: case Page.Settings: case Page.Developer: GoTo(Page.Main); break;
                default:
                    if (InGame) Close(); else GoTo(Page.Title);
                    break;
            }
        }

        bool InGame => session != null && session.IsActive;
        bool Busy => (session != null && session.IsBusy) || _virtualWhenUp.HasValue;
        bool IsHost => session != null && session.IsHost;

        // ------------------------------------------------------------ pages
        static MenuRow Row(string label, string description, Color32 accent, string value = null, bool danger = false) =>
            new MenuRow { Label = label, Description = description, Accent = accent, Value = value, Danger = danger };

        void Add(MenuRow row, Action action) => _items.Add(new Item { Row = row, Action = action });

        void AddBack() => Add(Row("Back", "", UiPalette.Lavender), Back);

        void BuildItems()
        {
            _items.Clear();
            switch (_page)
            {
                case Page.Host: BuildHost(); return;
                case Page.Join: BuildJoin(); return;
                case Page.Arena: BuildArena(); return;
                case Page.Settings: BuildSettings(); return;
                case Page.Developer: BuildDeveloper(); return;
            }

            if (Busy)
            {
                Add(Row("Cancel", "Stop connecting and go back.", UiPalette.Pink, danger: true), () =>
                {
                    _virtualWhenUp = null;
                    _closeWhenUp = false;
                    session?.Leave();
                });
                return;
            }
            if (InGame)
            {
                Add(Row("Resume", "Back to the race.", UiPalette.Mint), Close);
                var match = NetSessionState.Instance;
                if (IsHost && match != null && match.IsSpawned && match.Phase != MatchPhase.Lobby)
                    Add(Row("Back to lobby", "Stop the race: everyone's robot stops, and the next start needs everyone ready again.",
                        UiPalette.Yellow), () => { match.ResetToLobby(); Close(); });
                if (IsHost) Add(Row("Arena", "Where the arena goes, and how big it is.", UiPalette.Mint), () => GoTo(Page.Arena));
                Add(Row("Settings", "Sound, occlusion and controls.", UiPalette.Lavender), () => GoTo(Page.Settings));
                if (DebugPanels.IsOn) Add(Row("Developer", "Developer tools (hold the right stick click to hide).", UiPalette.Orange), () => GoTo(Page.Developer));
                Add(Row("Leave game", "Leave this game and go back to the menu.", UiPalette.Pink, danger: true), () => session?.Leave());
                return;
            }
            Add(Row("Play solo", _soloVirtual ? "One headset, virtual karts on your arena."
                : "One headset, real robots tracked by their tags.", UiPalette.Yellow), () =>
            {
                _virtualWhenUp = _soloVirtual;
                _closeWhenUp = true;
                session?.StartHost();
            });
            Add(Row("Host a game", "Start a game that other headsets on this Wi-Fi can join.", UiPalette.Pink), () => GoTo(Page.Host));
            Add(Row("Join a game", "Find games on this Wi-Fi.", UiPalette.Cyan), () => { session?.StartBrowsing(); GoTo(Page.Join); });
            Add(Row("Arena", "Where the arena goes, and how big it is.", UiPalette.Mint), () => GoTo(Page.Arena));
            Add(Row("Settings", "Sound, occlusion and controls.", UiPalette.Lavender), () => GoTo(Page.Settings));
            if (DebugPanels.IsOn) Add(Row("Developer", "Developer tools (hold the right stick click to hide).", UiPalette.Orange), () => GoTo(Page.Developer));
        }

        void BuildHost()
        {
            Add(Row("Real robots", "Drive the e-pucks connected through the bridge laptop.", UiPalette.Yellow), () =>
            {
                _virtualWhenUp = false;
                session?.StartHost();
                GoTo(Page.Main);
            });
            Add(Row("Virtual robots", "Simulated karts: every player drives one.", UiPalette.Cyan), () =>
            {
                _virtualWhenUp = true;
                session?.StartHost();
                GoTo(Page.Main);
            });
            AddBack();
        }

        void BuildJoin()
        {
            if (session != null)
                foreach (var s in session.Sessions)
                {
                    var target = s;
                    int n = s.Beacon.Players;
                    Add(Row(s.Beacon.Name, $"Join the game hosted at {s.Address}.", UiPalette.Cyan, $"{n} player{(n == 1 ? "" : "s")}"), () =>
                    {
                        session.Join(target);
                        GoTo(Page.Main);
                    });
                }
            AddBack();
        }

        void BuildArena()
        {
            Add(Row("Scan the marker", "Lay the marker flat where you'll play, then look at it.", UiPalette.Yellow), () =>
            {
                arena?.BeginCalibration();
                Close();
            });
            Add(Row("Place by hand", "Point, drag, turn and resize it with the controllers.", UiPalette.Mint), () =>
            {
                if (arenaSetup == null) return;
                _page = Page.ArenaSetup;
                ShowViews();
                arenaSetup.Begin();
            });
            AddBack();
        }

        void BuildSettings()
        {
            var audio = GameAudio.Instance;
            if (audio != null)
                Add(Row("Sound", "Music and effects, effects only, or muted.", UiPalette.Yellow, audio.Status), audio.CycleMode);
            var occlusion = ARRB.Visuals.RealWorldOcclusion.Instance;
            if (occlusion != null && occlusion.IsSupported)
            {
                bool on = occlusion.On;
                Add(Row("Occlusion", "Real-world occlusion: real objects and your hands hide the karts behind them.",
                    UiPalette.Cyan, on ? "on" : "off"), () => occlusion.SetOn(!on));
            }
            bool swapped = SteeringWheel.SwapSides;
            Add(Row("Controls", "Which side of the wheel the ignition key and the gear lever go.",
                UiPalette.Pink, swapped ? "lever left · key right" : "key left · lever right"),
                () => SteeringWheel.SwapSides = !swapped);
            AddBack();
        }

        void BuildDeveloper()
        {
            // Vehicles: real robots located by their tags (camera tracking), or virtual karts simulated by the host.
            var state = NetSessionState.Instance;
            bool live = state != null && state.IsSpawned;
            if (IsHost && live)
            {
                bool virt = state.VirtualMode.Value;
                Add(Row("Vehicles", "Switch this game between real robots tracked by their tags and virtual karts.",
                    UiPalette.Cyan, VehiclesText(virt)), () => state.SetVirtualMode(!virt));
            }
            else if (InGame && live)
                Add(Row("Vehicles", "Only the host can switch between tag tracking and virtual karts.",
                    UiPalette.Cyan, VehiclesText(state.VirtualMode.Value)), () => GameAudio.Play(Sfx.Denied));
            else if (!InGame)
                Add(Row("Vehicles", "What Play solo starts: real robots tracked by their tags, or virtual karts.",
                    UiPalette.Cyan, VehiclesText(_soloVirtual)), () => _soloVirtual = !_soloVirtual);
            var quality = ARRB.Visuals.RenderQuality.Instance;
            if (quality != null)
                Add(Row("Resolution", "Eye-buffer scale. Auto steps down if the frame rate drops.", UiPalette.Yellow, quality.Status), quality.CycleLevel);
            Add(Row("Debug panels", "Hold the right stick click for 1 s to show or hide them anywhere.", UiPalette.Orange,
                DebugPanels.IsOn ? "shown" : "hidden"), () => { DebugPanels.Set(!DebugPanels.IsOn); GoTo(Page.Main); });
            AddBack();
        }

        static string VehiclesText(bool virtualKarts) => virtualKarts ? "virtual" : "tag tracking";

        string PageTitle() => _page switch
        {
            Page.Host => "Host",
            Page.Join => "Join",
            Page.Arena => "Arena",
            Page.Settings => "Settings",
            Page.Developer => "Developer",
            _ => InGame ? "Paused" : "Menu",
        };

        /// <summary>One friendly line: where you are and whether the arena is ready.</summary>
        string StatusLine()
        {
            string where;
            var state = NetSessionState.Instance;
            int players = state != null && state.IsSpawned ? state.Players.Value : 0;
            string robots = state != null && state.IsSpawned ? (state.VirtualMode.Value ? "virtual robots" : "real robots") : "";
            if (_page == Page.Join && session != null && session.IsBrowsing)
                where = session.Sessions.Count == 0 ? "Looking for games on this Wi-Fi" + Dots() : "Games on this Wi-Fi";
            else if (Busy) where = "Connecting" + Dots();
            else if (IsHost) where = $"Hosting · {players} player{(players == 1 ? "" : "s")} · {robots}{PhaseText(state)}";
            else if (InGame) where = $"{players} player{(players == 1 ? "" : "s")} · {robots}{PhaseText(state)}";
            else where = "Not in a game";
            string arenaText = arena == null ? "" : arena.IsProvisional
                ? $"<color={UiPalette.YellowHex}>Arena in front of you · look at the marker to place it</color>"
                : arena.IsCalibrated
                ? $"Arena {arena.Size.x:0.0#} × {arena.Size.y:0.0#} m"
                : $"<color={UiPalette.OrangeHex}>Arena not set yet</color>";
            return arenaText.Length > 0 ? $"{where}  ·  {arenaText}" : where;
        }

        static string PhaseText(NetSessionState s)
        {
            if (s == null || !s.IsSpawned) return "";
            return s.Phase switch
            {
                MatchPhase.Lobby => $" · lobby {s.ReadyCount}/{Math.Max(1, s.PlayerCount)} ready",
                MatchPhase.Countdown => " · starting",
                _ => " · racing",
            };
        }

        static string Dots() => new string('.', 1 + (int)(Time.unscaledTime * 2f) % 3);
    }
}
