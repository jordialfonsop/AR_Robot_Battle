using ARRB.Audio;
using ARRB.Robots;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

namespace ARRB.UI
{
    /// <summary>
    /// The race start: a big chunky "READY?", 3, 2, 1, GO! floating in front of you on a spinning star badge.
    /// Each number pops in with a beep; GO! is mint, bigger, with a fanfare and a buzz on both controllers.
    /// Driven by the match state (<see cref="Match"/>), so every headset counts down together on the shared clock.
    /// Created by <see cref="DriveHud"/>.
    /// </summary>
    public sealed class CountdownView : MonoBehaviour
    {
        [SerializeField] float distance = 0.85f, below = 0.02f;

        Material _mat;
        Transform _body, _star, _plate;
        TextMeshPro _text, _shadow;
        int _shown = int.MinValue;   // 4 = READY?, 3..1, 0 = GO!, MinValue = nothing
        float _pop, _show;
        bool _sawCountdown, _placed;

        public void Init(Material toon)
        {
            if (_body != null) return;
            _mat = UiKit.UiMaterial(toon);
            _body = new GameObject("Countdown").transform;
            _body.SetParent(transform, false);
            var star = new ARRB.Visuals.LowPolyMesh();
            UiKit.Star(star, Vector3.zero, 0.2f, 0.16f, 16, 0.02f, UiPalette.Edge, UiPalette.Shade(UiPalette.Edge, 0.6f));
            _star = UiKit.MeshObject(_body, "Star", star.ToMesh("CountdownStar"), _mat).transform;
            var plate = new ARRB.Visuals.LowPolyMesh();
            UiKit.Star(plate, Vector3.zero, 0.21f, 0.17f, 16, 0.015f, UiPalette.Pink, UiPalette.Shade(UiPalette.Pink, 0.6f));
            _plate = UiKit.MeshObject(_body, "Plate", plate.ToMesh("CountdownPlate"), _mat).transform;
            _plate.localPosition = new Vector3(0.012f, -0.012f, 0.015f);
            // Comic drop shadow: a dark copy of the text just behind and down-right (a TMP underlay this far
            // out gets clipped to the glyph quads at these sizes).
            _shadow = UiKit.Label(_body, "Shadow", 2.2f, UiPalette.Ink, TextAlignmentOptions.Center, new Vector2(0.5f, 0.3f), 0.25f, true, 2f);
            _shadow.transform.localPosition = new Vector3(0.009f, -0.016f, -0.02f);
            _text = UiKit.Label(_body, "Number", 2.2f, UiPalette.Yellow, TextAlignmentOptions.Center, new Vector2(0.5f, 0.3f), 0.25f, true, 2f);
            _text.transform.localPosition = new Vector3(0, -0.005f, -0.025f);
            _body.gameObject.SetActive(false);
        }

        void OnDestroy() => UiKit.Release(_mat);

        /// <summary>Which beat to show for this many seconds to GO: 4 = READY?, 3..1, 0 = GO!.</summary>
        public static int BeatFor(double secondsToGo) =>
            secondsToGo > MatchRules.CountdownSeconds ? 4 : secondsToGo > 0 ? Mathf.CeilToInt((float)secondsToGo) : 0;

        /// <summary>Shows a beat directly (Editor previews).</summary>
        public void ShowPreview(int beat)
        {
            _shown = int.MinValue;
            Show(beat, sound: false);
            _show = 1f;
            _pop = 0f;
            _body.gameObject.SetActive(true);
            Pose();
        }

        void LateUpdate()
        {
            if (_body == null) return;
            float dt = Time.unscaledDeltaTime;
            int beat = int.MinValue;
            if (Match.TryGetActive(out var m))
            {
                double t = m.SecondsToGo;
                if (m.Phase == MatchPhase.Countdown) { _sawCountdown = true; beat = BeatFor(t); }
                else if (m.Phase == MatchPhase.Racing && _sawCountdown)
                {
                    if (t > -1.1) beat = 0;          // GO! stays up for a second
                    else _sawCountdown = false;
                }
                else _sawCountdown = false;          // lobby (or joined mid-race: no GO for you)
            }
            else _sawCountdown = false;

            if (beat != int.MinValue && beat != _shown) Show(beat, sound: true);
            if (beat == int.MinValue) _shown = int.MinValue;

            _show = Mathf.MoveTowards(_show, beat != int.MinValue ? 1f : 0f, dt / 0.2f);
            _pop = Mathf.MoveTowards(_pop, 0f, dt / 0.35f);
            _body.gameObject.SetActive(_show > 0f);
            if (_show <= 0f) { _placed = false; return; }
            Pose();
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head != null) Follow(head, dt);
        }

        void Show(int beat, bool sound)
        {
            _shown = beat;
            _pop = 1f;
            bool go = beat == 0;
            _text.text = beat >= 4 ? "READY?" : go ? "GO!" : beat.ToString();
            _text.fontSize = beat >= 4 ? 1.4f : go ? 3.2f : 4.2f;
            _shadow.text = _text.text;
            _shadow.fontSize = _text.fontSize;
            _text.color = go ? (Color)UiPalette.Mint : beat >= 4 ? UiPalette.Cream : UiPalette.Yellow;
            if (!sound) return;
            if (go)
            {
                GameAudio.Play(Sfx.CountdownGo);
                foreach (var d in InputSystem.devices)
                    if (d is XRControllerWithRumble r) r.SendImpulse(0.8f, 0.25f);
            }
            else if (beat <= 3) GameAudio.Play(Sfx.CountdownTick);
        }

        void Pose()
        {
            float s = UiKit.EaseOutBack(_show) * (1f + Mathf.Sin(_pop * Mathf.PI) * 0.25f) * (_shown == 0 ? 1.2f : 1f);
            _body.localScale = Vector3.one * Mathf.Max(0.001f, s);
            float spin = Time.unscaledTime * 40f;
            _star.localRotation = Quaternion.Euler(0, 0, spin);
            _plate.localRotation = Quaternion.Euler(0, 0, -spin * 0.6f);
        }

        void Follow(Transform head, float dt)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) return;
            fwd.Normalize();
            Vector3 target = head.position + fwd * distance + Vector3.down * below;
            Quaternion rot = Quaternion.LookRotation(fwd);
            if (!_placed) { transform.SetPositionAndRotation(target, rot); _placed = true; return; }
            float k = 1f - Mathf.Exp(-dt * 4f);
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, target, k), Quaternion.Slerp(transform.rotation, rot, k));
        }
    }
}
