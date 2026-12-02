using TMPro;
using UnityEngine;

namespace ARRB.Robots
{
    /// <summary>Shows <see cref="RobotDriver.StatusText"/> on a world-space TextMeshPro label.</summary>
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
            if (driver != null) _text.text = driver.StatusText;
        }
    }
}
