using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ARRB.Visuals
{
    /// <summary>
    /// Sharpness: renders the eye buffers at the highest resolution the headset can keep at full frame rate.
    /// In XR, URP's Render Scale sets the eye-texture resolution; 2.0 (URP's maximum) is twice the recommended
    /// resolution per axis. Starts at the maximum and, if frames are being dropped, steps down 0.25 at a time
    /// (logged). Also turns foveated rendering off (it blurs the edges of the view). Choose a level by hand from
    /// the main menu (that disables the automatic step-down).
    /// The passthrough video itself is composited by the headset and isn't affected.
    /// </summary>
    public sealed class RenderQuality : MonoBehaviour
    {
        public static readonly float[] Levels = { 1f, 1.25f, 1.5f, 1.75f, 2f };

        [SerializeField, Range(0, 4)] int startLevel = 4;
        [Tooltip("Step down when the average frame time exceeds the display's frame time by this factor.")]
        [SerializeField] float slowFrameFactor = 1.2f;
        [SerializeField] float warmupSeconds = 5f;
        [SerializeField] float windowSeconds = 2f;

        public static RenderQuality Instance { get; private set; }
        public int Level { get; private set; }
        public bool Auto { get; private set; } = true;
        public float Scale => Levels[Level];

        float _since, _windowTime;
        int _windowFrames, _slowWindows;

        public string Status => $"{Scale:0.##}x{(Level == Levels.Length - 1 ? " (max)" : "")}{(Auto ? " auto" : "")}" +
                                $"  {_lastFps:F0} fps";
        float _lastFps;

        void Awake()
        {
            Instance = this;
            Level = Mathf.Clamp(startLevel, 0, Levels.Length - 1);
            Apply();
#if !UNITY_EDITOR
            OVRManager.foveatedRenderingLevel = OVRManager.FoveatedRenderingLevel.Off;
            OVRManager.useDynamicFoveatedRendering = false;
#endif
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
#if UNITY_EDITOR
            // Runtime changes to the URP asset are saved in the Editor: put the original back.
            if (_originalScale > 0 && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
                urp.renderScale = _originalScale;
#endif
        }

        float _originalScale = -1f;

        /// <summary>Menu: next level (wraps), manual from now on.</summary>
        public void CycleLevel()
        {
            Auto = false;
            Level = (Level + 1) % Levels.Length;
            Apply();
        }

        void Apply()
        {
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                if (_originalScale < 0) _originalScale = urp.renderScale;
                urp.renderScale = Scale;
                Debug.Log($"[ARRB] Render scale {Scale:0.##}x{(Auto ? " (auto)" : "")}");
            }
            _since = 0;
            _slowWindows = 0;
            _windowTime = 0;
            _windowFrames = 0;
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _since += dt;
            if (_since < warmupSeconds) return;
            _windowTime += dt;
            _windowFrames++;
            if (_windowTime < windowSeconds) return;

            float avg = _windowTime / _windowFrames;
            _lastFps = 1f / avg;
            _windowTime = 0;
            _windowFrames = 0;
            if (!Auto || Level == 0) return;

            float hz = OVRManager.display != null ? OVRManager.display.displayFrequency : 0f;
            if (hz < 30f) return;   // no XR display (Editor), or the headset is idle
            _slowWindows = avg > slowFrameFactor / hz ? _slowWindows + 1 : 0;
            if (_slowWindows >= 2)
            {
                Debug.Log($"[ARRB] {Scale:0.##}x render scale drops frames ({_lastFps:F0} fps on a {hz:F0} Hz display): stepping down");
                Level--;
                Apply();
            }
        }
    }
}
