using ARRB.Robots;
using Unity.Netcode;
using UnityEngine;

namespace ARRB.Networking
{
    /// <summary>
    /// One player's driving rig on the wire (~170 bytes, sent unreliably ~20 times a second). Every pose is in the
    /// <b>arena frame</b>, the frame every headset shares through the arena marker / the host's spatial anchor, so the
    /// receiver can put it where the player really stands even though each headset has its own tracking origin.
    /// </summary>
    public struct PlayerRigState : INetworkSerializeByMemcpy
    {
        [System.Flags]
        public enum Bits : ushort
        {
            WheelShown = 1, KeyOn = 2, Swap = 4,
            LeftValid = 8, RightValid = 16, LeftHolding = 32, RightHolding = 64,
        }

        public ulong Sender;
        public uint Sequence;
        public Bits Flags;
        public sbyte Gear, RobotId;
        public Vector3 BasePos, LeftPos, RightPos;
        public Quaternion BaseRot, LeftRot, RightRot;
        public float Show, WheelAngle, LeverAngle, KeyAngle;
        public byte LeftTrigger, LeftGrip, RightTrigger, RightGrip;

        bool Has(Bits b) => (Flags & b) != 0;

        /// <summary>World-space snapshot -> arena-frame state (<paramref name="arena"/> = this headset's arena transform).</summary>
        public static PlayerRigState FromWorld(in SteeringWheel.RigSnapshot s, Transform arena)
        {
            var inv = Quaternion.Inverse(arena.rotation);
            var st = new PlayerRigState
            {
                Gear = (sbyte)s.Gear,
                RobotId = (sbyte)Mathf.Clamp(s.RobotId, -1, 127),
                BasePos = arena.InverseTransformPoint(s.BasePos),
                BaseRot = inv * s.BaseRot,
                LeftPos = arena.InverseTransformPoint(s.LeftPos),
                LeftRot = inv * s.LeftRot,
                RightPos = arena.InverseTransformPoint(s.RightPos),
                RightRot = inv * s.RightRot,
                Show = s.Show,
                WheelAngle = s.WheelAngle,
                LeverAngle = s.LeverAngle,
                KeyAngle = s.KeyAngle,
                LeftTrigger = Byte(s.LeftTrigger), LeftGrip = Byte(s.LeftGrip),
                RightTrigger = Byte(s.RightTrigger), RightGrip = Byte(s.RightGrip),
            };
            if (s.WheelShown) st.Flags |= Bits.WheelShown;
            if (s.KeyOn) st.Flags |= Bits.KeyOn;
            if (s.Swap) st.Flags |= Bits.Swap;
            if (s.LeftValid) st.Flags |= Bits.LeftValid;
            if (s.RightValid) st.Flags |= Bits.RightValid;
            if (s.LeftHolding) st.Flags |= Bits.LeftHolding;
            if (s.RightHolding) st.Flags |= Bits.RightHolding;
            return st;
        }

        /// <summary>Arena-frame state -> world-space snapshot on this headset.</summary>
        public SteeringWheel.RigSnapshot ToWorld(Transform arena)
        {
            var rot = arena.rotation;
            return new SteeringWheel.RigSnapshot
            {
                WheelShown = Has(Bits.WheelShown),
                KeyOn = Has(Bits.KeyOn),
                Swap = Has(Bits.Swap),
                LeftValid = Has(Bits.LeftValid),
                RightValid = Has(Bits.RightValid),
                LeftHolding = Has(Bits.LeftHolding),
                RightHolding = Has(Bits.RightHolding),
                Gear = (Gear)Gear,
                RobotId = RobotId,
                BasePos = arena.TransformPoint(BasePos),
                BaseRot = Norm(rot * BaseRot),
                LeftPos = arena.TransformPoint(LeftPos),
                LeftRot = Norm(rot * LeftRot),
                RightPos = arena.TransformPoint(RightPos),
                RightRot = Norm(rot * RightRot),
                Show = Show,
                WheelAngle = WheelAngle,
                LeverAngle = LeverAngle,
                KeyAngle = KeyAngle,
                LeftTrigger = LeftTrigger / 255f, LeftGrip = LeftGrip / 255f,
                RightTrigger = RightTrigger / 255f, RightGrip = RightGrip / 255f,
            };
        }

        static byte Byte(float v) => (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);

        static Quaternion Norm(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m < 1e-6f ? Quaternion.identity : new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }
    }
}
