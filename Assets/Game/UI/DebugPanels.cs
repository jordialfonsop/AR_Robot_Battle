using ARRB.Audio;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;

namespace ARRB.UI
{
    /// <summary>
    /// Developer mode: the diagnostic panels on the controllers (robot link status on the left hand, tracking
    /// on the right hand, tag outlines) and the menu's Developer page stay hidden until you
    /// <b>hold the right thumbstick click for one second</b> (F1 in the Editor). Do it again to hide them.
    /// </summary>
    public sealed class DebugPanels : MonoBehaviour
    {
        [SerializeField] float holdSeconds = 1f;

        public static bool IsOn { get; private set; }

        InputAction _hold, _key;
        float _heldFor;
        bool _fired;

        void Awake()
        {
            IsOn = false;
            _hold = new InputAction("DebugHold", InputActionType.Button, "<XRController>{RightHand}/thumbstickClicked");
            _key = new InputAction("DebugKey", InputActionType.Button, "<Keyboard>/f1");
        }

        void OnEnable() { _hold.Enable(); _key.Enable(); }
        void OnDisable() { _hold.Disable(); _key.Disable(); }
        void OnDestroy() { _hold.Dispose(); _key.Dispose(); }

        void Update()
        {
            if (_key.WasPressedThisFrame()) Toggle();
            if (_hold.IsPressed())
            {
                _heldFor += Time.unscaledDeltaTime;
                if (!_fired && _heldFor >= holdSeconds) { _fired = true; Toggle(); }
            }
            else { _heldFor = 0f; _fired = false; }
        }

        public static void Set(bool on)
        {
            IsOn = on;
            Debug.Log($"[ARRB] Developer panels {(on ? "shown" : "hidden")}");
        }

        void Toggle()
        {
            Set(!IsOn);
            GameAudio.Play(IsOn ? Sfx.UiOpen : Sfx.UiClose, 0.7f);
            foreach (var d in InputSystem.devices)
                if (d is XRControllerWithRumble rumble) rumble.SendImpulse(IsOn ? 0.6f : 0.3f, 0.08f);
        }
    }
}
