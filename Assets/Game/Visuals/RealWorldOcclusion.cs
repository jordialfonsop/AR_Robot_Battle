using ARRB.Tracking;
using Meta.XR.EnvironmentDepth;
using UnityEngine;

namespace ARRB.Visuals
{
    /// <summary>
    /// Real-world occlusion: the Quest 3 Depth API (<see cref="EnvironmentDepthManager"/>) gives a live depth map of
    /// the room, and the game's shaders (ARRB/ToonVertexColor, ARRB/UnlitOccluded) fade out wherever a real object
    /// - a hand, a box on the arena, the other player - is in front of them (ARRBOcclusion.hlsl does the depth test,
    /// ignoring the arena surface itself and the real robots under their karts).
    /// Needs a Quest 3 / 3S and the scene permission (requested at startup); on anything else the visuals simply
    /// draw on top as before. Toggle from the main menu.
    /// </summary>
    public sealed class RealWorldOcclusion : MonoBehaviour
    {
        [SerializeField] EnvironmentDepthManager depthManager;
        [SerializeField] bool occlusionOn = true;
        [Tooltip("Hard = raw depth map, which ARRBOcclusion.hlsl filters itself (Soft only adds unused preprocessing).")]
        [SerializeField] OcclusionShadersMode mode = OcclusionShadersMode.HardOcclusion;
        [SerializeField] ArenaFrame arena;
        [Tooltip("A real point must be this much closer than the virtual one before it starts hiding it (metres).")]
        [SerializeField] float tolerance = 0.02f;
        [Tooltip("Hiding fades in over this depth difference (metres): smooth, stable edges.")]
        [SerializeField] float softness = 0.03f;
        [Tooltip("Real points up to this high above the arena surface count as the surface (depth noise and a few cm of " +
                 "error in the arena height), metres.")]
        [SerializeField] float surfaceMargin = 0.05f;
        [Tooltip("The depth map's noise grows with distance: tolerance, fade and surface margin grow by this much per metre.")]
        [SerializeField] float noisePerMetre = 0.02f;

        static readonly int SurfaceYId = Shader.PropertyToID("_ARRB_SurfaceY");
        static readonly int SurfaceValidId = Shader.PropertyToID("_ARRB_SurfaceValid");
        static readonly int SurfaceMarginId = Shader.PropertyToID("_ARRB_SurfaceMargin");
        static readonly int ToleranceId = Shader.PropertyToID("_ARRB_OccTolerance");
        static readonly int SoftnessId = Shader.PropertyToID("_ARRB_OccSoftness");
        static readonly int NoiseId = Shader.PropertyToID("_ARRB_OccNoisePerMetre");

        public static RealWorldOcclusion Instance { get; private set; }

        public bool IsSupported => EnvironmentDepthManager.IsSupported;
        public bool IsDepthAvailable => depthManager != null && depthManager.IsDepthAvailable;
        public bool On => occlusionOn;

        bool _loggedAvailable;

        public string Status =>
            !IsSupported ? "not supported on this device"
            : depthManager == null ? "no depth manager"
            : !occlusionOn ? "off"
            : IsDepthAvailable ? "on"
            : "waiting for depth (scene permission?)";

        void Awake()
        {
            Instance = this;
            if (depthManager == null) depthManager = FindFirstObjectByType<EnvironmentDepthManager>(FindObjectsInactive.Include);
            if (arena == null) arena = FindFirstObjectByType<ArenaFrame>();
            if (depthManager != null && !IsSupported)
            {
                // Avoid the manager's error spam on devices without the Depth API (Quest 2, Editor without Link).
                depthManager.enabled = false;
                Debug.Log("[ARRB] Real-world occlusion: Depth API not supported here; visuals draw on top.");
            }
            Apply();
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            bool hasArena = arena != null && arena.IsCalibrated;
            Shader.SetGlobalFloat(SurfaceValidId, hasArena ? 1f : 0f);
            Shader.SetGlobalFloat(SurfaceYId, hasArena ? arena.SurfaceY : -1000f);
            Shader.SetGlobalFloat(SurfaceMarginId, surfaceMargin);
            Shader.SetGlobalFloat(ToleranceId, tolerance);
            Shader.SetGlobalFloat(SoftnessId, softness);
            Shader.SetGlobalFloat(NoiseId, noisePerMetre);

            if (!_loggedAvailable && IsDepthAvailable)
            {
                _loggedAvailable = true;
                Debug.Log($"[ARRB] Real-world occlusion: depth available, {Status}");
            }
        }

        public void SetOn(bool on)
        {
            occlusionOn = on;
            Apply();
        }

        void Apply()
        {
            if (depthManager == null) return;
            depthManager.OcclusionShadersMode = occlusionOn ? mode : OcclusionShadersMode.None;
            if (!occlusionOn)
            {
                // The manager only touches the keywords while depth is available: make sure they're off.
                Shader.DisableKeyword(EnvironmentDepthManager.HardOcclusionKeyword);
                Shader.DisableKeyword(EnvironmentDepthManager.SoftOcclusionKeyword);
            }
        }
    }
}
