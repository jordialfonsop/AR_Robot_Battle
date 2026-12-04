using System.Collections.Generic;
using ARRB.Audio;
using ARRB.Robots;
using ARRB.Tracking;
using TMPro;
using UnityEngine;

namespace ARRB.Visuals
{
    /// <summary>
    /// Draws a cartoony low-poly kart (<see cref="VehicleFactory"/>) at every robot's pose — simulated robots
    /// (virtual mode) and real e-pucks seen by the cameras alike — with spinning wheels, a body that leans into
    /// turns and pitches when accelerating, dust puffs, and a floating name tag. Uses the same pose source as
    /// everything else (<see cref="RobotTracker"/>), so on clients it shows exactly what the netcode delivers.
    /// The kart turns grey when tracking is lost and slightly faded while odometry alone carries the robot.
    /// Sounds: an electric-motor loop whose pitch follows the speed, tyre squeal in fast turns, a cartoon "bonk"
    /// when a kart is stopped while still driving forward (wall or another robot), a pop when it appears, and a
    /// blip when the cameras lose or find a real robot (<see cref="GameAudio"/>).
    /// </summary>
    public sealed class RobotVehicles : MonoBehaviour
    {
        [SerializeField] RobotTracker tracker;
        [SerializeField] Material toonMaterial;
        [Tooltip("Also draw the kart over real robots tracked by the cameras (not only in virtual mode).")]
        [SerializeField] bool showOverTrackedRobots = true;
        [SerializeField] bool showNameTags = true;
        [Tooltip("Kart size relative to the robot footprint (slightly bigger than the e-puck so it covers it).")]
        [SerializeField] float sizeScale = 1.15f;
        [SerializeField] RobotDriver driver;
        [Tooltip("Engine loudness while standing still / at full speed (0-1).")]
        [SerializeField] float engineIdle = 0.07f, engineFull = 0.5f;

        static readonly int TintId = Shader.PropertyToID("_Tint");
        static readonly int DesatId = Shader.PropertyToID("_Desaturate");
        static readonly int RobotsId = Shader.PropertyToID("_ARRB_Robots");
        readonly Vector4[] _realRobots = new Vector4[4];   // for ARRBOcclusion.hlsl: a real robot never hides its kart

        sealed class Vehicle
        {
            public VehicleRig Rig;
            public TextMeshPro Tag;
            public bool HasLast;
            public Vector2 LastPos;
            public float LastYaw, Speed, YawRate, Accel, Pitch, Roll, Bob, PuffTimer;
            public float SlowSpeed, BumpCooldown, Squash, BodyScale;
            public AudioSource Engine, Skid;
            public TrackingMode LastMode;
            public float[] WheelAngle = new float[4];
            public MaterialPropertyBlock Block = new MaterialPropertyBlock();
        }

        sealed class Puff
        {
            public Transform T;
            public float Age, Life, Size;
            public Vector3 Drift;
        }

        readonly Dictionary<int, Vehicle> _vehicles = new Dictionary<int, Vehicle>();
        readonly List<Puff> _puffs = new List<Puff>();
        Transform _puffRoot;

        void Awake()
        {
            if (tracker == null) tracker = FindFirstObjectByType<RobotTracker>();
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
        }

        void LateUpdate()
        {
            UpdatePuffs(Time.deltaTime);
            var arena = tracker != null ? tracker.Arena : null;
            bool virt = VirtualRobotsBridge.IsActive;
            bool show = toonMaterial != null && arena != null && (virt || showOverTrackedRobots);
            System.Array.Clear(_realRobots, 0, _realRobots.Length);
            int real = 0;
            foreach (var b in tracker != null ? tracker.Bindings : (IReadOnlyList<RobotTagBinding>)new RobotTagBinding[0])
            {
                tracker.TryGetRobot(b.RobotId, out var s);
                if (!virt && arena != null && s.HasPose && s.Mode != TrackingMode.Lost && real < _realRobots.Length)
                {
                    Vector3 w = arena.ArenaToWorld(s.ArenaPosition);
                    _realRobots[real++] = new Vector4(w.x, w.y, w.z, b.FootprintRadius * 1.6f);
                }
                bool visible = show && s.HasPose && (virt || s.Mode != TrackingMode.None);
                if (!_vehicles.TryGetValue(b.RobotId, out var v))
                {
                    if (!visible) continue;
                    _vehicles[b.RobotId] = v = Create(b);
                }
                if (!visible) { v.Rig.Root.SetActive(false); v.HasLast = false; continue; }
                bool appeared = !v.Rig.Root.activeSelf || !v.HasLast;
                if (!v.Rig.Root.activeSelf) v.Rig.Root.SetActive(true);
                if (v.Rig.Root.transform.parent != arena.transform) v.Rig.Root.transform.SetParent(arena.transform, false);
                Animate(v, b, s, Mathf.Max(Time.deltaTime, 1e-3f));
                UpdateSound(v, b, s, virt, appeared, Mathf.Max(Time.deltaTime, 1e-3f));
            }
            Shader.SetGlobalVectorArray(RobotsId, _realRobots);
        }

        Vehicle Create(RobotTagBinding b)
        {
            var v = new Vehicle { Rig = VehicleFactory.Build($"Kart_{b.Name}", b.Color, b.FootprintRadius * sizeScale, toonMaterial) };
            if (showNameTags)
            {
                var tagGo = new GameObject("NameTag");
                tagGo.transform.SetParent(v.Rig.Root.transform, false);
                v.Tag = tagGo.AddComponent<TextMeshPro>();
                v.Tag.fontSize = 0.22f;
                v.Tag.fontStyle = FontStyles.Bold;
                v.Tag.alignment = TextAlignmentOptions.Center;
                v.Tag.textWrappingMode = TextWrappingModes.NoWrap;
                v.Tag.rectTransform.sizeDelta = new Vector2(0.3f, 0.05f);
                v.Tag.outlineWidth = 0.25f;
                v.Tag.outlineColor = new Color32(20, 16, 40, 255);
                v.Tag.color = Color.Lerp(b.Color, Color.white, 0.25f);
            }
            v.Engine = LoopSource(v.Rig.Root, "kart_engine");
            v.Skid = LoopSource(v.Rig.Root, "kart_skid");
            return v;
        }

        void Animate(Vehicle v, RobotTagBinding b, in TrackedRobotState s, float dt)
        {
            var root = v.Rig.Root.transform;
            root.localPosition = new Vector3(s.ArenaPosition.x, 0, s.ArenaPosition.y);
            root.localRotation = Quaternion.Euler(0, s.ArenaYaw, 0);

            // Motion from the pose stream (works for every pose source).
            Vector3 fwd = TagGeometry.ForwardFromYaw(s.ArenaYaw);
            float speed = 0, yawRate = 0;
            if (v.HasLast)
            {
                Vector2 d = (s.ArenaPosition - v.LastPos) / dt;
                speed = Vector2.Dot(d, new Vector2(fwd.x, fwd.z));
                yawRate = TagGeometry.WrapDegrees(s.ArenaYaw - v.LastYaw) / dt;
            }
            v.HasLast = true;
            v.LastPos = s.ArenaPosition;
            v.LastYaw = s.ArenaYaw;
            float k = 1f - Mathf.Exp(-dt * 12f);
            float prevSpeed = v.Speed;
            v.Speed = Mathf.Lerp(v.Speed, Mathf.Clamp(speed, -1f, 1f), k);
            v.YawRate = Mathf.Lerp(v.YawRate, Mathf.Clamp(yawRate, -720f, 720f), k);
            v.Accel = Mathf.Lerp(v.Accel, (v.Speed - prevSpeed) / dt, k);

            // Wheels: left side faster when turning right (clockwise yaw).
            float omega = v.YawRate * Mathf.Deg2Rad;
            for (int i = 0; i < 4; i++)
            {
                bool left = i % 2 == 0;
                float ws = v.Speed + (left ? 1f : -1f) * omega * v.Rig.HalfTrack;
                v.WheelAngle[i] = (v.WheelAngle[i] + ws / v.Rig.WheelRadius * Mathf.Rad2Deg * dt) % 360f;
                v.Rig.Wheels[i].localRotation = Quaternion.Euler(v.WheelAngle[i], 0, 0);
            }

            // Cartoon body: nose up when accelerating, lean out of turns, a little bounce while moving.
            float targetPitch = Mathf.Clamp(-v.Accel * 25f, -10f, 10f);
            float targetRoll = Mathf.Clamp(v.YawRate * v.Speed * 0.9f, -12f, 12f);
            v.Pitch = Mathf.Lerp(v.Pitch, targetPitch, k);
            v.Roll = Mathf.Lerp(v.Roll, targetRoll, k);
            float moving = Mathf.Clamp01(Mathf.Abs(v.Speed) / 0.05f + Mathf.Abs(v.YawRate) / 90f);
            v.Bob += dt * 22f;
            float bob = Mathf.Sin(v.Bob) * 0.0012f * moving;
            v.Rig.Body.localPosition = new Vector3(0, bob, 0);
            v.Rig.Body.localRotation = Quaternion.Euler(v.Pitch, 0, v.Roll);
            // Bump squash (set by UpdateSound): a quick cartoon wobble.
            v.Squash = Mathf.MoveTowards(v.Squash, 0f, dt * 4f);
            float sq = Mathf.Sin(v.Squash * 18f) * v.Squash * 0.18f;
            if (v.BodyScale == 0f) v.BodyScale = v.Rig.Body.localScale.y;
            v.Rig.Body.localScale = new Vector3(1f + sq, 1f - sq, 1f + sq) * v.BodyScale;

            // Lost / odometry-only: fade the colours.
            float desat = s.Mode == TrackingMode.Lost ? 0.85f : s.Mode == TrackingMode.DeadReckoning ? 0.35f : 0f;
            v.Block.SetFloat(DesatId, desat);
            v.Block.SetColor(TintId, s.Mode == TrackingMode.Lost ? new Color(0.8f, 0.8f, 0.8f) : Color.white);
            foreach (var r in v.Rig.Renderers) r.SetPropertyBlock(v.Block);

            // Dust puffs behind the rear wheels.
            if (Mathf.Abs(v.Speed) > 0.035f && s.Mode != TrackingMode.Lost)
            {
                v.PuffTimer -= dt;
                if (v.PuffTimer <= 0)
                {
                    v.PuffTimer = Mathf.Lerp(0.14f, 0.06f, Mathf.Clamp01(Mathf.Abs(v.Speed) / 0.13f));
                    foreach (var p in v.Rig.RearWheelLocal)
                        SpawnPuff(root.TransformPoint(p), v.Rig.WheelRadius * 0.9f);
                }
            }

            if (v.Tag != null)
            {
                var cam = Camera.main != null ? Camera.main.transform : null;
                v.Tag.transform.position = root.position + Vector3.up * (v.Rig.Height + 0.03f);
                if (cam != null) v.Tag.transform.rotation = Quaternion.LookRotation(v.Tag.transform.position - cam.position);
                string you = RobotClaimGate.TryGetActive(out var gate) && gate.Query((byte)b.RobotId) == RobotClaimDecision.Granted ? "  <size=70%>YOU</size>" : "";
                string state = s.Mode == TrackingMode.Lost ? "  <size=70%>?</size>" : "";
                v.Tag.text = $"{b.Name.ToUpperInvariant()}{you}{state}";
            }
        }

        // ------------------------------------------------------------ sound
        static AudioSource LoopSource(GameObject root, string clip)
        {
            var a = GameAudio.Configure(root.AddComponent<AudioSource>(), 1f);
            a.clip = GameAudio.LoadClip("Sfx/" + clip);
            a.loop = true;
            a.volume = 0f;
            a.playOnAwake = true;   // restarts by itself when the kart is shown again
            if (a.clip != null)
            {
                a.timeSamples = Random.Range(0, a.clip.samples);   // karts don't drone in unison
                a.Play();
            }
            return a;
        }

        /// <summary>
        /// Commanded forward drive of a robot in -1..1, or NaN when unknown (other players' real robots).
        /// Virtual robots report their motor outputs to every headset; for our own robot we know the throttle.
        /// </summary>
        float Commanded(int robotId, bool virt)
        {
            if (virt && VirtualRobotsBridge.Current != null && VirtualRobotsBridge.Current.TryGetStatus((byte)robotId, out var st))
                return st.Enabled ? (st.LeftOut + st.RightOut) / 200f : 0f;
            if (driver != null && driver.HasRobot && driver.RobotId == robotId) return driver.Throttle;
            return float.NaN;
        }

        void UpdateSound(Vehicle v, RobotTagBinding b, in TrackedRobotState s, bool virt, bool appeared, float dt)
        {
            var pos = v.Rig.Root.transform.position;
            float gain = GameAudio.EffectsGain;
            bool lost = s.Mode == TrackingMode.Lost;

            if (appeared) GameAudio.PlayAt(Sfx.KartSpawn, pos, 0.8f, Random.Range(0.92f, 1.08f));
            if (!virt && !appeared && s.Mode != v.LastMode)
            {
                if (s.Mode == TrackingMode.Lost) GameAudio.PlayAt(Sfx.TrackingLost, pos);
                else if (v.LastMode == TrackingMode.Lost) GameAudio.PlayAt(Sfx.TrackingFound, pos);
            }
            v.LastMode = s.Mode;

            // Engine: pitch and loudness follow how hard the kart is moving.
            float motion = Mathf.Clamp01(Mathf.Abs(v.Speed) / 0.11f + Mathf.Abs(v.YawRate) / 360f);
            float k = 1f - Mathf.Exp(-dt * 8f);
            if (v.Engine != null)
            {
                v.Engine.volume = Mathf.Lerp(v.Engine.volume, lost ? 0f : gain * Mathf.Lerp(engineIdle, engineFull, motion), k);
                v.Engine.pitch = Mathf.Lerp(v.Engine.pitch, 0.8f + 0.75f * motion, k);
            }
            // Tyre squeal: turning fast while moving.
            float skid = Mathf.Clamp01((Mathf.Abs(v.YawRate) - 140f) / 260f) * Mathf.Clamp01((Mathf.Abs(v.Speed) - 0.02f) / 0.05f);
            if (v.Skid != null)
            {
                v.Skid.volume = Mathf.Lerp(v.Skid.volume, lost ? 0f : gain * 0.45f * skid, k);
                v.Skid.pitch = 0.9f + 0.25f * skid;
            }

            // Bump: it was moving, suddenly isn't, yet its motors still push the same way.
            v.SlowSpeed = Mathf.Lerp(v.SlowSpeed, v.Speed, 1f - Mathf.Exp(-dt * 5f));
            v.BumpCooldown -= dt;
            float cmd = Commanded(b.RobotId, virt);
            if (v.BumpCooldown <= 0f && !lost && !float.IsNaN(cmd) && Mathf.Abs(cmd) > 0.3f && cmd * v.SlowSpeed > 0f
                && Mathf.Abs(v.SlowSpeed) > 0.045f && Mathf.Abs(v.Speed) < 0.35f * Mathf.Abs(v.SlowSpeed))
            {
                float hit = Mathf.Clamp01(Mathf.Abs(v.SlowSpeed) / 0.1f);
                GameAudio.PlayAt(Sfx.KartBump, pos, 0.5f + 0.5f * hit, Random.Range(0.9f, 1.1f));
                v.Squash = 0.35f + 0.25f * hit;
                v.BumpCooldown = 0.6f;
                v.SlowSpeed = v.Speed;
            }
        }

        void SpawnPuff(Vector3 pos, float size)
        {
            if (_puffRoot == null) _puffRoot = new GameObject("DustPuffs").transform;
            Puff p = null;
            foreach (var q in _puffs) if (!q.T.gameObject.activeSelf) { p = q; break; }
            if (p == null)
            {
                if (_puffs.Count >= 48) return;
                var go = new GameObject("Puff");
                go.transform.SetParent(_puffRoot, false);
                go.AddComponent<MeshFilter>().sharedMesh = VehicleFactory.PuffMesh();
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = toonMaterial;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                p = new Puff { T = go.transform };
                _puffs.Add(p);
            }
            p.Age = 0;
            p.Life = Random.Range(0.35f, 0.55f);
            p.Size = size * Random.Range(0.8f, 1.2f);
            // Start tiny: the puff mesh is a 1 m ball, and UpdatePuffs has already run this frame, so a new puff
            // would otherwise be drawn once at full size (a big white sphere flashing on the kart).
            p.T.localScale = Vector3.one * p.Size * 0.01f;
            p.T.position = pos;
            p.T.gameObject.SetActive(true);
            p.Drift = new Vector3(Random.Range(-0.02f, 0.02f), Random.Range(0.02f, 0.05f), Random.Range(-0.02f, 0.02f));
        }

        void UpdatePuffs(float dt)
        {
            foreach (var p in _puffs)
            {
                if (!p.T.gameObject.activeSelf) continue;
                p.Age += dt;
                float t = p.Age / p.Life;
                if (t >= 1f) { p.T.gameObject.SetActive(false); continue; }
                p.T.position += p.Drift * dt;
                float grow = t < 0.3f ? t / 0.3f : 1f - (t - 0.3f) / 0.7f;   // pop in, then shrink away
                p.T.localScale = Vector3.one * p.Size * Mathf.Max(0.01f, grow);
            }
        }
    }
}
