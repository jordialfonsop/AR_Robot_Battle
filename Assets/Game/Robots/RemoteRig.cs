using ARRB.UI;
using ARRB.Visuals;
using UnityEngine;

namespace ARRB.Robots
{
    /// <summary>
    /// Another player's driving rig, drawn where they really are: their steering wheel (hub in their kart's colour),
    /// gear lever, ignition key and both cartoon controllers, all moving as they drive. Fed world-space
    /// <see cref="SteeringWheel.RigSnapshot"/>s (the session converts them from the shared arena frame) and glides
    /// between updates. Drawn on top of the room like your own wheel.
    /// </summary>
    public sealed class RemoteRig
    {
        public readonly Transform Root;
        readonly Transform _base, _wheel, _leftAnchor, _rightAnchor;
        readonly MeshFilter _wheelFilter;
        readonly GearShifter _shifter;
        readonly IgnitionKey _key;
        readonly ControllerModel _leftModel, _rightModel;
        SteeringWheel.RigSnapshot _shown, _target;
        bool _hasTarget, _snapped, _swap;
        Color32 _hub;
        int _hubRobot = int.MinValue;

        /// <summary>Glide rate towards the latest update (1/s): smooth at ~20 updates a second, little lag.</summary>
        const float FollowRate = 18f;

        public RemoteRig(string name, Material material)
        {
            Root = new GameObject("RemoteRig " + name).transform;
            _base = new GameObject("Wheel base").transform;
            _base.SetParent(Root, false);
            _wheel = new GameObject("Wheel").transform;
            _wheel.SetParent(_base, false);
            _wheel.localScale = Vector3.one * SteeringWheel.WheelScale;
            _wheelFilter = _wheel.gameObject.AddComponent<MeshFilter>();
            var r = _wheel.gameObject.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _hub = LowPolyMesh.Hex(0x7FE7FF);
            _wheelFilter.sharedMesh = SteeringWheel.BuildMesh(_hub);

            _shifter = new GearShifter(material);
            _shifter.Root.SetParent(_base, false);
            _key = new IgnitionKey(material);
            _key.Root.SetParent(_base, false);
            SteeringWheel.LayoutParts(_shifter.Root, _key.Root, false);
            _base.gameObject.SetActive(false);

            _leftAnchor = new GameObject("Left hand").transform;
            _leftAnchor.SetParent(Root, false);
            _rightAnchor = new GameObject("Right hand").transform;
            _rightAnchor.SetParent(Root, false);
            _leftModel = new ControllerModel(true, material);
            _leftModel.Attach(_leftAnchor);
            _rightModel = new ControllerModel(false, material);
            _rightModel.Attach(_rightAnchor);
        }

        /// <summary>The newest state from the network (world space).</summary>
        public void SetTarget(in SteeringWheel.RigSnapshot s)
        {
            _target = s;
            if (!_hasTarget) { _shown = s; _snapped = false; }
            _hasTarget = true;
        }

        /// <summary>The kart colour for the hub (by robot id).</summary>
        public void SetHub(int robotId, Color32 color)
        {
            if (robotId == _hubRobot) return;
            _hubRobot = robotId;
            _hub = color;
            var old = _wheelFilter.sharedMesh;
            _wheelFilter.sharedMesh = SteeringWheel.BuildMesh(color);
            UiKit.Release(old);
        }

        public int RobotId => _target.RobotId;

        /// <summary>Glides towards the latest state and poses everything. <paramref name="visible"/> false fades it all out.</summary>
        public void Tick(float dt, bool visible)
        {
            if (!_hasTarget) visible = false;
            float k = _snapped ? 1f - Mathf.Exp(-dt * FollowRate) : 1f;
            _snapped = true;
            var t = _target;
            _shown.BasePos = Vector3.Lerp(_shown.BasePos, t.BasePos, k);
            _shown.BaseRot = Quaternion.Slerp(_shown.BaseRot, t.BaseRot, k);
            _shown.Show = Mathf.Lerp(_shown.Show, visible && t.WheelShown ? t.Show : 0f, k);
            _shown.WheelAngle = Mathf.Lerp(_shown.WheelAngle, t.WheelAngle, k);
            _shown.LeverAngle = Mathf.Lerp(_shown.LeverAngle, t.LeverAngle, k);
            _shown.KeyAngle = Mathf.Lerp(_shown.KeyAngle, t.KeyAngle, k);
            _shown.LeftPos = Vector3.Lerp(_shown.LeftPos, t.LeftPos, k);
            _shown.LeftRot = Quaternion.Slerp(_shown.LeftRot, t.LeftRot, k);
            _shown.RightPos = Vector3.Lerp(_shown.RightPos, t.RightPos, k);
            _shown.RightRot = Quaternion.Slerp(_shown.RightRot, t.RightRot, k);
            _shown.LeftTrigger = Mathf.Lerp(_shown.LeftTrigger, t.LeftTrigger, k);
            _shown.LeftGrip = Mathf.Lerp(_shown.LeftGrip, t.LeftGrip, k);
            _shown.RightTrigger = Mathf.Lerp(_shown.RightTrigger, t.RightTrigger, k);
            _shown.RightGrip = Mathf.Lerp(_shown.RightGrip, t.RightGrip, k);

            // Wheel, lever and key.
            bool baseOn = _shown.Show > 0.01f;
            if (_base.gameObject.activeSelf != baseOn) _base.gameObject.SetActive(baseOn);
            if (baseOn)
            {
                if (t.Swap != _swap) { _swap = t.Swap; SteeringWheel.LayoutParts(_shifter.Root, _key.Root, _swap); }
                _base.SetPositionAndRotation(_shown.BasePos, _shown.BaseRot);
                _base.localScale = Vector3.one * _shown.Show;
                _wheel.localRotation = Quaternion.Euler(0, 0, -_shown.WheelAngle);
                _shifter.ShowRemote(t.Gear, _shown.LeverAngle);
                _key.ShowRemote(t.KeyOn, _shown.KeyAngle, dt);
            }

            // Controllers, where their real ones are.
            _leftAnchor.SetPositionAndRotation(_shown.LeftPos, _shown.LeftRot);
            _rightAnchor.SetPositionAndRotation(_shown.RightPos, _shown.RightRot);
            _leftModel.TickRemote(visible && t.LeftValid, t.LeftHolding, dt, _shown.LeftTrigger, _shown.LeftGrip);
            _rightModel.TickRemote(visible && t.RightValid, t.RightHolding, dt, _shown.RightTrigger, _shown.RightGrip);
        }

        public void Dispose()
        {
            _shifter.Dispose();
            _key.Dispose();
            _leftModel.Dispose();
            _rightModel.Dispose();
            UiKit.Release(_wheelFilter.sharedMesh);
            UiKit.Release(Root.gameObject);
        }
    }
}
