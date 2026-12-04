using System;
using System.Collections.Generic;
using System.Text;
using ARRB.Networking;
using ARRB.Robots;
using ARRB.Tracking;
using UnityEngine;

namespace ARRB.Audio
{
    /// <summary>Every one-shot sound of the game. Clip files are the snake_case names (UiMove -> ui_move.wav).</summary>
    public enum Sfx
    {
        UiMove, UiSelect, UiBack, UiOpen, UiClose,
        WheelGrab, WheelRelease, WheelLock,
        MotorsOn, MotorsOff, EStop, RobotConnected, RobotLost, Denied, NextRobot, Failsafe,
        ArenaCalibrated, ArenaProblem,
        SessionStart, PlayerJoin, PlayerLeave,
        KartBump, KartSpawn, TrackingLost, TrackingFound,
        CountdownTick, CountdownGo, GearShift, KeyOn, KeyOff,
    }

    public enum SoundMode { MusicAndEffects, EffectsOnly, Muted }

    /// <summary>
    /// Plays the game's sound effects and music. All audio is synthesised offline by
    /// tools/audio/make_game_audio.py into Resources/ARRB (Sfx/*.wav, Music/*.ogg).
    /// <list type="bullet">
    /// <item>Static <see cref="Play"/> / <see cref="PlayAt"/> for one-shots (no-ops when there is no GameAudio).</item>
    /// <item>Music: a relaxed loop while in the menu or not driving, the racing loop while driving; crossfades
    /// between them and resumes each where it left off.</item>
    /// <item>Listens for arena calibration, calibration problems and players joining or leaving by itself.</item>
    /// <item>Sound mode (music + effects / effects only / muted) is saved between sessions.</item>
    /// </list>
    /// </summary>
    public sealed class GameAudio : MonoBehaviour
    {
        public const string ResourceRoot = "ARRB/";

        [SerializeField] ArenaFrame arena;
        [SerializeField] ArenaSession session;
        [SerializeField] RobotDriver driver;
        [Range(0, 1)] [SerializeField] float musicVolume = 0.3f;
        [Range(0, 1)] [SerializeField] float effectsVolume = 0.9f;
        [SerializeField] float crossfadeSeconds = 1.5f;
        [SerializeField] int voices2D = 8, voices3D = 12;

        public static GameAudio Instance { get; private set; }
        /// <summary>Multiplier for every sound effect (0 when muted). Looping kart sounds use it too.</summary>
        public static float EffectsGain => Instance != null ? Instance.CurrentEffectsGain : 0f;

        public SoundMode Mode { get; private set; } = SoundMode.MusicAndEffects;
        float CurrentEffectsGain => Mode == SoundMode.Muted ? 0f : effectsVolume;

        const string ModeKey = "arrb.sound.mode";
        static readonly Dictionary<string, AudioClip> Clips = new Dictionary<string, AudioClip>();
        static readonly string[] SfxFiles = BuildFileNames();

        readonly List<AudioSource> _2d = new List<AudioSource>();
        readonly List<AudioSource> _3d = new List<AudioSource>();
        int _next2d, _next3d;
        readonly float[] _lastPlayed = new float[SfxFiles.Length];

        AudioSource _menuMusic, _driveMusic;
        bool _wasActive;
        int _lastPlayers = -1;
        string _lastProblem;

        // ------------------------------------------------------------ static API
        /// <summary>A 2D (head-locked) one-shot: menu, wheel and status sounds.</summary>
        public static void Play(Sfx s, float volume = 1f, float pitch = 1f)
        {
            if (Instance != null) Instance.PlayInternal(s, null, volume, pitch);
        }

        /// <summary>A one-shot at a point in the room (karts, the arena).</summary>
        public static void PlayAt(Sfx s, Vector3 position, float volume = 1f, float pitch = 1f)
        {
            if (Instance != null) Instance.PlayInternal(s, position, volume, pitch);
        }

        public static string FileName(Sfx s) => SfxFiles[(int)s];

        /// <summary>Loads (and caches) a clip from Resources/ARRB, e.g. "Sfx/ui_move" or "Music/music_menu".</summary>
        public static AudioClip LoadClip(string path)
        {
            if (Clips.TryGetValue(path, out var c) && c != null) return c;
            c = Resources.Load<AudioClip>(ResourceRoot + path);
            if (c == null) Debug.LogWarning($"[ARRB] Missing audio clip Resources/{ResourceRoot}{path}");
            Clips[path] = c;
            return c;
        }

        public static AudioClip Clip(Sfx s) => LoadClip("Sfx/" + FileName(s));

        /// <summary>"UiMove" -> "ui_move", "EStop" -> "estop".</summary>
        public static string ToSnake(string name)
        {
            var sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0 && char.IsLower(name[i - 1])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        static string[] BuildFileNames()
        {
            var values = (Sfx[])Enum.GetValues(typeof(Sfx));
            var names = new string[values.Length];
            foreach (var v in values) names[(int)v] = ToSnake(v.ToString());
            return names;
        }

        // ------------------------------------------------------------ settings
        public void CycleMode() => SetMode((SoundMode)(((int)Mode + 1) % 3));

        public void SetMode(SoundMode mode)
        {
            Mode = mode;
            PlayerPrefs.SetInt(ModeKey, (int)mode);
            PlayerPrefs.Save();
        }

        public string Status => Mode switch
        {
            SoundMode.MusicAndEffects => "music + sfx",
            SoundMode.EffectsOnly => "sfx only",
            _ => "muted",
        };

        // ------------------------------------------------------------ lifecycle
        void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            Instance = this;
            Mode = (SoundMode)Mathf.Clamp(PlayerPrefs.GetInt(ModeKey, 0), 0, 2);
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            if (session == null) session = FindFirstObjectByType<ArenaSession>();
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();

            for (int i = 0; i < voices2D; i++) _2d.Add(NewSource("Sfx2D", 0f));
            for (int i = 0; i < voices3D; i++) _3d.Add(NewSource("Sfx3D", 1f));
            _menuMusic = NewMusic("MusicMenu", "Music/music_menu");
            _driveMusic = NewMusic("MusicDrive", "Music/music_drive");
            if (arena != null) arena.Calibrated += OnArenaCalibrated;
        }

        void OnDestroy()
        {
            if (arena != null) arena.Calibrated -= OnArenaCalibrated;
            if (Instance == this) Instance = null;
        }

        void Start() => EnsureListener();

        AudioSource NewSource(string name, float spatial)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            return Configure(go.AddComponent<AudioSource>(), spatial);
        }

        /// <summary>Shared settings for game sounds; spatial 1 = positioned in the room.</summary>
        public static AudioSource Configure(AudioSource a, float spatial)
        {
            a.playOnAwake = false;
            a.spatialBlend = spatial;
            a.dopplerLevel = 0f;
            a.rolloffMode = AudioRolloffMode.Logarithmic;
            a.minDistance = 0.4f;   // a tabletop game: full volume within arm's reach
            a.maxDistance = 10f;
            return a;
        }

        AudioSource NewMusic(string name, string clip)
        {
            var a = NewSource(name, 0f);
            a.clip = LoadClip(clip);
            a.loop = true;
            a.volume = 0f;
            a.priority = 0;
            return a;
        }

        static void EnsureListener()
        {
            if (FindFirstObjectByType<AudioListener>() != null) return;
            var cam = Camera.main;
            if (cam != null) cam.gameObject.AddComponent<AudioListener>();
        }

        // ------------------------------------------------------------ playback
        void PlayInternal(Sfx s, Vector3? position, float volume, float pitch)
        {
            float gain = CurrentEffectsGain * volume;
            if (gain <= 0f) return;
            int i = (int)s;
            if (Time.unscaledTime - _lastPlayed[i] < 0.03f) return;   // the same sound twice in one frame burst
            _lastPlayed[i] = Time.unscaledTime;
            var clip = Clip(s);
            if (clip == null) return;
            AudioSource src;
            if (position.HasValue)
            {
                src = PickVoice(_3d, ref _next3d);
                src.transform.position = position.Value;
            }
            else src = PickVoice(_2d, ref _next2d);
            src.pitch = pitch;
            src.volume = gain;
            src.clip = clip;
            src.Play();
        }

        static AudioSource PickVoice(List<AudioSource> pool, ref int next)
        {
            for (int k = 0; k < pool.Count; k++)
            {
                var a = pool[(next + k) % pool.Count];
                if (!a.isPlaying) { next = (next + k + 1) % pool.Count; return a; }
            }
            var oldest = pool[next];     // all busy: steal round-robin
            next = (next + 1) % pool.Count;
            return oldest;
        }

        void Update()
        {
            UpdateMusic(Time.unscaledDeltaTime);
            WatchGame();
        }

        // ------------------------------------------------------------ music
        /// <summary>True while someone is at the wheel (racing music); otherwise the relaxed menu loop.</summary>
        bool Driving => driver != null && driver.HasRobot && !InputFocus.MenuOpen
                        && (!Match.TryGetActive(out var m) || m.Phase != MatchPhase.Lobby);   // lobby: still the relaxed loop

        void UpdateMusic(float dt)
        {
            float target = Mode == SoundMode.MusicAndEffects ? musicVolume : 0f;
            bool driving = Driving;
            Fade(_driveMusic, driving ? target : 0f, dt);
            Fade(_menuMusic, driving ? 0f : target, dt);
        }

        void Fade(AudioSource a, float target, float dt)
        {
            if (a == null || a.clip == null) return;
            float step = dt * Mathf.Max(musicVolume, 0.01f) / Mathf.Max(0.05f, crossfadeSeconds);
            a.volume = Mathf.MoveTowards(a.volume, target, step);
            if (a.volume > 0f && !a.isPlaying)
            {
                if (a.time > 0f) a.UnPause(); else a.Play();
            }
            else if (a.volume <= 0f && a.isPlaying) a.Pause();   // resumes where it left off
        }

        // ------------------------------------------------------------ game events
        void OnArenaCalibrated()
        {
            Vector3 at = arena != null ? arena.transform.position : Vector3.zero;
            PlayAt(Sfx.ArenaCalibrated, at);
        }

        void WatchGame()
        {
            if (arena != null)
            {
                string problem = arena.CalibrationProblem;
                if (!string.IsNullOrEmpty(problem) && problem != _lastProblem) Play(Sfx.ArenaProblem);
                _lastProblem = problem;
            }
            if (session == null) return;
            bool active = session.IsActive;
            if (active && !_wasActive) { Play(Sfx.SessionStart); _lastPlayers = -1; }
            if (!active && _wasActive) Play(Sfx.PlayerLeave);
            _wasActive = active;
            if (!active) return;
            int players = session.PlayerCount;
            if (_lastPlayers >= 0 && players > _lastPlayers) Play(Sfx.PlayerJoin);
            else if (_lastPlayers >= 0 && players < _lastPlayers) Play(Sfx.PlayerLeave);
            _lastPlayers = players;
        }
    }
}
