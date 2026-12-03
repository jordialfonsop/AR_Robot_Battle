# Robot Link Protocol (v1)

UDP over the local Wi‑Fi network between Quest headsets (or PC tools) and the robots.
Implementations — keep all three in sync when changing anything here:

| Side | File |
|---|---|
| e-puck bridge (the project's robots) | `tools/arrb/robot_base.py` (robot side) + `tools/arrb/epuck.py` |
| Python tools / simulator | `tools/arrb/protocol.py`, `tools/arrb/robot_base.py`, `tools/arrb/sim.py` |
| DIY robot firmware (ESP32, optional) | `firmware/robot/src/protocol.h`, `firmware/robot/src/main.cpp` |
| Unity app | `Assets/Game/Robots/RobotProtocol.cs` |

## Ports

| Port | Direction | Use |
|---|---|---|
| **4210** (default, per robot) | app → robot | Commands. The robot replies from this port. The real port is announced in the beacon so several simulated robots can share one PC. |
| **4211** | robot → broadcast | Discovery beacon, 1 Hz. |

## Discovery beacon

ASCII, `|`-separated, broadcast to the subnet (and to `127.0.0.1` by the simulator):

```
ARRB|<protoVer>|<robotId>|<name>|<colorHex>|<cmdPort>|<fwVersion>|<ownerTokenHex>
ARRB|1|1|Red|FF3030|4210|0.1.0|00000000
```

`ownerTokenHex` is `00000000` when nobody owns the robot. The robot's IP is the beacon's source address.

## Binary packets

Little-endian, packed. Every packet starts with the same 6-byte header:

| Offset | Type | Field |
|---|---|---|
| 0 | u8 | `magic` = `0xAB` |
| 1 | u8 | `version` = `1` |
| 2 | u8 | `type` |
| 3 | u8 | `robotId` (1–254; `0xFF` = all robots, Control/e‑stop only) |
| 4 | u16 | `seq` — per sender and type, wraps at 65535 |

Robots ignore packets with the wrong magic/version/length or a `robotId` that isn't theirs (or `0xFF`).

### `0x03 Claim` — app → robot (10 bytes)

| Off | Type | Field |
|---|---|---|
| 6 | u32 | `token` — random non-zero value the app picks once per launch |

Granted when the robot is unowned, already owned by `token`, or the current owner's **lease has expired** (no packet from the owner for **2000 ms**). The robot answers with `ClaimAck`. Re-sending Claim is harmless; apps send it ~2 Hz until granted.

### `0x04 Release` — app → robot (10 bytes)

Same layout as Claim. If `token` is the owner, the robot becomes unowned and **disabled**.

### `0x01 Drive` — owner → robot, 50 Hz (13 bytes)

| Off | Type | Field |
|---|---|---|
| 6 | u32 | `token` (must equal the owner) |
| 10 | i8 | `throttle` −100…100 (forward +) |
| 11 | i8 | `steer` −100…100 (right +) |
| 12 | u8 | `flags` — bit0 boost (reserved), bit1 horn (reserved) |

Out-of-order packets (older `seq`, using wrap-aware comparison) are dropped.

### `0x02 Control` — owner → robot, on change + ≥ 5 Hz heartbeat (15 bytes)

| Off | Type | Field |
|---|---|---|
| 6 | u32 | `token` (must equal the owner — see e‑stop below) |
| 10 | u8 | `enable` 0/1 |
| 11 | u8 | `speedCapPct` 0…100 |
| 12 | u8 | `r` (status LED colour) |
| 13 | u8 | `g` |
| 14 | u8 | `b` |

**E‑stop:** a Control packet with `robotId = 0xFF` and `enable = 0` is accepted from **anyone** and disables every robot that receives it, regardless of token.

> In milestone F3 the host headset becomes the authority for Control (enable / speed cap) via a host token. Until then the owner sends its own Control heartbeat.

### `0x11 ClaimAck` — robot → requester (16 bytes)

| Off | Type | Field |
|---|---|---|
| 6 | u32 | `token` — the token that asked |
| 10 | u8 | `granted` 0/1 |
| 11 | u8 | reserved |
| 12 | u32 | `ownerToken` — current owner after processing (0 = none) |

### `0x10 Telemetry` — robot → owner, 30 Hz (32 bytes)

Sent to the address (IP:port) the owner's most recent packet came from. Nothing is sent while unowned.

| Off | Type | Field |
|---|---|---|
| 6 | u32 | `ownerToken` |
| 10 | u16 | `lastDriveSeq` |
| 12 | u32 | `robotMillis` |
| 16 | i32 | `encLeft` — cumulative ticks, forward positive (wraps at int32) |
| 20 | i32 | `encRight` |
| 24 | i16 | `yawCentiDeg` — gyro-integrated heading since boot ×100, **counter-clockwise positive** seen from above, wrapped to (−180°, 180°]. Only changes are meaningful. 0 if no IMU (`IMU_VALID` clear). |
| 26 | u16 | `batteryMv` (0 if not measured) |
| 28 | u8 | `state` bits — see below |
| 29 | u8 | `speedCapPct` |
| 30 | i8 | `leftOut` — motor output actually applied, −100…100 |
| 31 | i8 | `rightOut` |

`state` bits: 0 `ENABLED`, 1 `DRIVE_FRESH` (a Drive arrived within the timeout), 2 `FAILSAFE` (enabled but Drive timed out → motors stopped), 3 `IMU_VALID`, 4 `HAS_ENCODERS`.

## Robot behaviour

| Rule | Value |
|---|---|
| Boot state | unowned, **disabled**, speed cap 100 % |
| Drive timeout → motors to 0 (stays enabled, `FAILSAFE` set) | **250 ms** |
| Control heartbeat timeout → disabled | **1000 ms** |
| Owner lease (no packet from owner) → unowned + disabled | **2000 ms** |
| Mixing | `left = t + s`, `right = t − s`; if either exceeds ±100 both are scaled down to fit; then × `speedCapPct / 100` |
| Ramp | output changes by at most 400 %/s (full reverse→forward in 0.5 s) |

Motors only ever turn when **owned AND enabled AND Drive fresh**.
