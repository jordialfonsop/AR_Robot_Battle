// ARRB robot link protocol v1 — see docs/PROTOCOL.md.
// Keep in sync with tools/arrb/protocol.py and Assets/Game/Robots/RobotProtocol.cs.
#pragma once
#include <stdint.h>
#include <stddef.h>

namespace arrb {

constexpr uint8_t MAGIC = 0xAB;
constexpr uint8_t VERSION = 1;
constexpr uint8_t ROBOT_ALL = 0xFF;

enum PacketType : uint8_t {
  T_DRIVE = 0x01,
  T_CONTROL = 0x02,
  T_CLAIM = 0x03,
  T_RELEASE = 0x04,
  T_TELEMETRY = 0x10,
  T_CLAIM_ACK = 0x11,
};

constexpr size_t HEADER_LEN = 6;
constexpr size_t LEN_DRIVE = 13;
constexpr size_t LEN_CONTROL = 15;
constexpr size_t LEN_CLAIM = 10;  // also Release
constexpr size_t LEN_CLAIM_ACK = 16;
constexpr size_t LEN_TELEMETRY = 32;

enum StateBits : uint8_t {
  ST_ENABLED = 1 << 0,
  ST_DRIVE_FRESH = 1 << 1,
  ST_FAILSAFE = 1 << 2,
  ST_IMU_VALID = 1 << 3,
  ST_HAS_ENCODERS = 1 << 4,
};

inline uint16_t rdU16(const uint8_t* p) { return uint16_t(p[0]) | (uint16_t(p[1]) << 8); }
inline uint32_t rdU32(const uint8_t* p) {
  return uint32_t(p[0]) | (uint32_t(p[1]) << 8) | (uint32_t(p[2]) << 16) | (uint32_t(p[3]) << 24);
}
inline void wrU16(uint8_t* p, uint16_t v) { p[0] = v & 0xFF; p[1] = v >> 8; }
inline void wrU32(uint8_t* p, uint32_t v) {
  p[0] = v & 0xFF; p[1] = (v >> 8) & 0xFF; p[2] = (v >> 16) & 0xFF; p[3] = v >> 24;
}

inline void writeHeader(uint8_t* b, uint8_t type, uint8_t robotId, uint16_t seq) {
  b[0] = MAGIC; b[1] = VERSION; b[2] = type; b[3] = robotId; wrU16(b + 4, seq);
}

// True if 16-bit sequence `a` is newer than `b` (wrap-aware).
inline bool seqNewer(uint16_t a, uint16_t b) {
  uint16_t d = uint16_t(a - b);
  return d != 0 && d < 0x8000;
}

}  // namespace arrb
