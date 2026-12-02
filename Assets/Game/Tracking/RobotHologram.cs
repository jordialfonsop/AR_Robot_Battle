using UnityEngine;

namespace ARRB.Tracking
{
    /// <summary>
    /// Virtual outline drawn on the floor around a tracked robot: footprint ring + heading arrow in the robot's
    /// colour. Solid while a camera sees the robot, translucent while it's carried by odometry alone
    /// (occluded), grey when lost, hidden when never seen. Lives under the <see cref="ArenaFrame"/> and is
    /// positioned in arena coordinates.
    /// </summary>
    public sealed class RobotHologram : MonoBehaviour
    {
        const float LineLift = 0.004f;   // avoid z-fighting with the real floor

        LineRenderer _ring, _arrow;
        Color _color;

        public static RobotHologram Create(Transform arenaRoot, RobotTagBinding binding, Material material)
        {
            var go = new GameObject($"Hologram_{binding.Name}");
            go.transform.SetParent(arenaRoot, false);
            var h = go.AddComponent<RobotHologram>();
            h._color = binding.Color;
            h._ring = LineShapes.Create(go.transform, "Footprint", material, binding.Color, 0.008f, true);
            LineShapes.SetCircle(h._ring, binding.FootprintRadius, 48, LineLift);
            h._arrow = LineShapes.Create(go.transform, "Heading", material, binding.Color, 0.008f, false);
            LineShapes.SetArrow(h._arrow, binding.FootprintRadius * 1.6f, binding.FootprintRadius * 0.35f, LineLift);
            go.SetActive(false);
            return h;
        }

        public void Show(in TrackedRobotState s)
        {
            if (!s.HasPose)
            {
                if (gameObject.activeSelf) gameObject.SetActive(false);
                return;
            }
            if (!gameObject.activeSelf) gameObject.SetActive(true);

            transform.localPosition = new Vector3(s.ArenaPosition.x, 0, s.ArenaPosition.y);
            transform.localRotation = Quaternion.Euler(0, s.ArenaYaw, 0);

            Color c;
            switch (s.Mode)
            {
                case TrackingMode.Camera: c = _color; break;
                case TrackingMode.DeadReckoning: c = new Color(_color.r, _color.g, _color.b, 0.5f); break;
                default: c = s.IsTracked ? _color : new Color(0.6f, 0.6f, 0.6f, 0.5f); break;
            }
            LineShapes.SetColor(_ring, c);
            LineShapes.SetColor(_arrow, c);
        }
    }
}
