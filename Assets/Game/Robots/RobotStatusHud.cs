using TMPro;
using UnityEngine;

namespace ARRB.Robots
{
    /// <summary>
    /// Developer panel: shows <see cref="RobotDriver.StatusText"/> (link, telemetry, encoders) on a world-space label
    /// on the left controller. Hidden unless developer mode is on (<see cref="ARRB.UI.DebugPanels"/>).
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    public sealed class RobotStatusHud : MonoBehaviour
    {
        [SerializeField] RobotDriver driver;
        TMP_Text _text;

        void Awake()
        {
            _text = GetComponent<TMP_Text>();
            if (driver == null) driver = FindFirstObjectByType<RobotDriver>();
        }

        void LateUpdate()
        {
            bool on = ARRB.UI.DebugPanels.IsOn;
            if (_text.enabled != on) _text.enabled = on;
            if (on && driver != null) _text.text = driver.StatusText;
        }
    }
}
