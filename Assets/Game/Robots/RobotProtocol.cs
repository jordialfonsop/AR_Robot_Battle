// ARRB robot link protocol v1 — byte-level spec in docs/PROTOCOL.md.
// Keep in sync with firmware/robot/src/protocol.h and tools/arrb/protocol.py.
using System;
using System.Globalization;

namespace ARRB.Robots
{
    [Flags]
    public enum RobotStateBits : byte
    {
        None = 0,
        Enabled = 1 << 0,
        DriveFresh = 1 << 1,
        Failsafe = 1 << 2,
        ImuValid = 1 << 3,
        HasEncoders = 1 << 4,
    }

    public struct RobotTelemetry
    {
        public byte RobotId;
        public ushort Seq;
        public uint OwnerToken;
        public ushort LastDriveSeq;
        public uint RobotMillis;
        public int EncLeft;
        public int EncRight;
        public short YawCentiDeg;
        public ushort BatteryMv;
        public RobotStateBits State;
        public byte SpeedCapPct;
        public sbyte LeftOut;
        public sbyte RightOut;

        public bool Enabled => (State & RobotStateBits.Enabled) != 0;
        public bool Failsafe => (State & RobotStateBits.Failsafe) != 0;
        public float YawDegrees => YawCentiDeg / 100f;
    }

    public struct RobotClaimAck
    {
        public byte RobotId;
        public uint Token;
        public bool Granted;
        public uint OwnerToken;
    }

    public struct RobotBeacon
    {
        public byte RobotId;
        public string Name;
        public string ColorHex;
        public int CmdPort;
        public string FwVersion;
        public uint OwnerToken;
    }

    public static class RobotProtocol
    {
        public const byte Magic = 0xAB;
        public const byte Version = 1;
        public const byte RobotAll = 0xFF;

        public const byte TypeDrive = 0x01;
        public const byte TypeControl = 0x02;
        public const byte TypeClaim = 0x03;
        public const byte TypeRelease = 0x04;
        public const byte TypeTelemetry = 0x10;
        public const byte TypeClaimAck = 0x11;

        public const int DefaultCmdPort = 4210;
        public const int BeaconPort = 4211;

        public const int HeaderLen = 6;
        public const int LenDrive = 13;
        public const int LenControl = 15;
        public const int LenClaim = 10;
        public const int LenClaimAck = 16;
        public const int LenTelemetry = 32;

        public const int DriveTimeoutMs = 250;
        public const int ControlTimeoutMs = 1000;
        public const int LeaseMs = 2000;

        // ------------------------------------------------------------ helpers
        static void WrU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        static void WrU32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }
        static ushort RdU16(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
        static uint RdU32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

        static void WriteHeader(byte[] b, byte type, byte robotId, ushort seq)
        {
            b[0] = Magic; b[1] = Version; b[2] = type; b[3] = robotId; WrU16(b, 4, seq);
        }

        static sbyte ClampPct(int v) => (sbyte)(v < -100 ? -100 : v > 100 ? 100 : v);

        /// <summary>True if 16-bit sequence <paramref name="a"/> is newer than <paramref name="b"/> (wrap-aware).</summary>
        public static bool SeqNewer(ushort a, ushort b)
        {
            ushort d = (ushort)(a - b);
            return d != 0 && d < 0x8000;
        }

        // ------------------------------------------------------------ encode (allocation-free: caller owns buffer)
        public static int EncodeDrive(byte[] buf, byte robotId, ushort seq, uint token, int throttle, int steer, byte flags = 0)
        {
            WriteHeader(buf, TypeDrive, robotId, seq);
            WrU32(buf, 6, token);
            buf[10] = (byte)ClampPct(throttle);
            buf[11] = (byte)ClampPct(steer);
            buf[12] = flags;
            return LenDrive;
        }

        public static int EncodeControl(byte[] buf, byte robotId, ushort seq, uint token, bool enable, int speedCapPct,
            byte r, byte g, byte b)
        {
            WriteHeader(buf, TypeControl, robotId, seq);
            WrU32(buf, 6, token);
            buf[10] = (byte)(enable ? 1 : 0);
            buf[11] = (byte)(speedCapPct < 0 ? 0 : speedCapPct > 100 ? 100 : speedCapPct);
            buf[12] = r; buf[13] = g; buf[14] = b;
            return LenControl;
        }

        public static int EncodeClaim(byte[] buf, byte robotId, ushort seq, uint token, bool release = false)
        {
            WriteHeader(buf, release ? TypeRelease : TypeClaim, robotId, seq);
            WrU32(buf, 6, token);
            return LenClaim;
        }

        /// <summary>Broadcast e-stop: disables every robot that receives it, from any sender.</summary>
        public static int EncodeEstop(byte[] buf, ushort seq) =>
            EncodeControl(buf, RobotAll, seq, 0, false, 0, 0, 0, 0);

        // ------------------------------------------------------------ decode
        static bool HeaderOk(byte[] b, int len, byte type, int expectedLen) =>
            len == expectedLen && b[0] == Magic && b[1] == Version && b[2] == type;

        public static byte PeekType(byte[] b, int len) =>
            len >= HeaderLen && b[0] == Magic && b[1] == Version ? b[2] : (byte)0;

        public static bool TryDecodeTelemetry(byte[] b, int len, out RobotTelemetry t)
        {
            t = default;
            if (!HeaderOk(b, len, TypeTelemetry, LenTelemetry)) return false;
            t.RobotId = b[3];
            t.Seq = RdU16(b, 4);
            t.OwnerToken = RdU32(b, 6);
            t.LastDriveSeq = RdU16(b, 10);
            t.RobotMillis = RdU32(b, 12);
            t.EncLeft = (int)RdU32(b, 16);
            t.EncRight = (int)RdU32(b, 20);
            t.YawCentiDeg = (short)RdU16(b, 24);
            t.BatteryMv = RdU16(b, 26);
            t.State = (RobotStateBits)b[28];
            t.SpeedCapPct = b[29];
            t.LeftOut = (sbyte)b[30];
            t.RightOut = (sbyte)b[31];
            return true;
        }

        public static bool TryDecodeClaimAck(byte[] b, int len, out RobotClaimAck a)
        {
            a = default;
            if (!HeaderOk(b, len, TypeClaimAck, LenClaimAck)) return false;
            a.RobotId = b[3];
            a.Token = RdU32(b, 6);
            a.Granted = b[10] != 0;
            a.OwnerToken = RdU32(b, 12);
            return true;
        }

        /// <summary>Parses "ARRB|ver|id|name|colorHex|cmdPort|fw|ownerHex".</summary>
        public static bool TryParseBeacon(string s, out RobotBeacon beacon)
        {
            beacon = default;
            if (string.IsNullOrEmpty(s)) return false;
            var p = s.Split('|');
            if (p.Length != 8 || p[0] != "ARRB") return false;
            if (!int.TryParse(p[1], out int ver) || ver != Version) return false;
            if (!byte.TryParse(p[2], out byte id)) return false;
            if (!int.TryParse(p[5], out int port) || port <= 0 || port > 65535) return false;
            if (!uint.TryParse(p[7], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint owner)) return false;
            beacon = new RobotBeacon
            {
                RobotId = id, Name = p[3], ColorHex = p[4], CmdPort = port, FwVersion = p[6], OwnerToken = owner,
            };
            return true;
        }

        /// <summary>Arcade mix as done on the robot (for previews / simulation). Inputs and outputs in -100..100.</summary>
        public static void Mix(float throttle, float steer, float speedCapPct, out float left, out float right)
        {
            left = throttle + steer;
            right = throttle - steer;
            float m = Math.Max(Math.Abs(left), Math.Abs(right));
            if (m > 100f) { left *= 100f / m; right *= 100f / m; }
            float k = Math.Max(0f, Math.Min(100f, speedCapPct)) / 100f;
            left *= k;
            right *= k;
        }
    }
}
