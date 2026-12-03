# AR Robot Battle — Game & Technical Plan

Two players wearing Meta Quest 3 headsets stand around a physical arena. Each drives a
real Arduino robot with their Touch controllers. Virtual coins spawn on the arena floor
(seen in mixed reality through passthrough). A robot collects a coin by driving over it.
After **2 minutes**, the robot with the most coins wins.

> **Current focus: the technical foundation only.** Work is limited to
> **(a)** robot connection, **(b)** driving robots with Quest 3 controllers,
> **(c)** tracking the robots, and **(d)** netcode/colocation so both headsets share
> the same view. The game itself (§1 — coins, timer, scoring, match flow) is
> designed below but **deferred**; see the foundation milestones in §7.

---

## 1. Game design

### 1.1 Match flow

```
Lobby ─► Setup ─► Ready check ─► Countdown (3‑2‑1) ─► Match (120 s) ─► Results ─► Rematch / Lobby
```

| Phase | What happens |
|---|---|
| **Lobby** | Host headset creates a session; the second headset discovers and joins it (colocation, §3). |
| **Setup** | Host calibrates the arena (looks at the arena marker). Each player pairs with a robot (§2.4). Robots appear with a virtual "hologram" outline when tracking is locked (§4). |
| **Ready check** | Both players press **A/X**. The match only starts if both robots are connected, tracked, and inside the arena. |
| **Countdown** | Robots are hard-locked (motors disabled by host) for 3 s. |
| **Match** | 120 s timer. Coins spawn, robots drive, host awards coins. |
| **Results** | Robots disabled. Scoreboard floats above the arena. Tie → 15 s "sudden death": first coin wins. |

### 1.2 Coin rules (initial tuning — expect to iterate)

- Max **5 coins** on the field at once. A new coin spawns every **2–4 s** until the cap is reached.
- Spawn position: random point inside the arena, at least **25 cm** from each robot, **20 cm** from other coins, **10 cm** from walls.
- **Collect** when the robot's 2D footprint overlaps the coin (distance between centres < robot radius + coin radius).
- Normal coin = 1 point. In the **last 30 s** some coins spawn as **gold coins = 3 points** to keep the end of the match tense.
- Coins despawn after 15 s if not collected (prevents camping-free corners).

### 1.3 Arena

- Suggested size: **1.5 m × 1.5 m** on the floor (scale with robot size/speed), with a low physical border (5–8 cm high) so robots can't drive off.
- One printed **arena marker** (AprilTag) taped at a known spot (e.g. centre or a corner) defines the arena's origin and orientation.
- Plain, matte, non-reflective floor mat helps marker detection.

### 1.4 Optional extras (after the core loop works)

- **Boost** (grip button): 2 s of +40 % speed, 10 s cooldown.
- **Virtual hazards** (oil slicks, slow zones): the host scales a robot's speed cap down while it is inside one — this is how the virtual world pushes back on the physical robot (§4.6).
- **Bump steal**: an IMU acceleration spike while robots are close → the hit robot drops a coin.

---

## 2. Robots and how they connect to the app

### 2.1 Hardware (per robot)

> **Update:** the project now uses **e-puck v1** robots. They have Bluetooth only, so a laptop bridge
> (`tools/epuck_bridge.py`) presents them on the network with this same protocol; see
> [EPUCK.md](EPUCK.md). The DIY ESP32 robot below remains a supported alternative.

| Part | Suggestion | Why |
|---|---|---|
| MCU | **Arduino Nano ESP32** (or any ESP32 board / Arduino UNO R4 WiFi) | Built-in Wi‑Fi + BLE, programmable from the Arduino IDE / PlatformIO |
| Motor driver | TB6612FNG (or DRV8833) | Small, efficient, 2 DC motors |
| Drive | 2 × N20 gear motors **with encoders**, caster wheel | Encoders give odometry for tracking fusion (§4.4) |
| IMU | BNO085 or MPU‑6050 | Yaw for odometry, bump detection |
| Power | 2S LiPo or 2 × 18650 + buck converter | Stable voltage under motor load |
| Status LED | WS2812 RGB | Shows robot colour / connection state |
| Top plate | Flat, rigid, **AprilTag ~8–10 cm** printed matte | Tracked by the headsets (§4) |

Give the two robots distinct colours (red / blue) and distinct tag IDs.

### 2.2 Transport: Wi‑Fi UDP (recommended)

All devices (2 Quests + 2 robots) join **one dedicated Wi‑Fi router** (venue/school Wi‑Fi often blocks device-to-device traffic). Use 5 GHz for the headsets if possible; ESP32 is 2.4 GHz only, which is fine.

Why UDP over Wi‑Fi instead of Bluetooth:

- Unity on Quest can use plain C# `UdpClient` — no Android Java plugin needed.
- Any device can talk to any robot: the player's headset sends drive commands, and the **host** can also send authoritative commands (enable/disable, speed cap) to both robots.
- Robots can stream telemetry (encoders, IMU, battery) back to the host for tracking fusion.

*Alternative:* BLE (each headset connects directly to its robot via an Android BLE plugin). Lower setup complexity at the venue, but the host can only reach the other robot through the other headset. Keep it as a fallback.

### 2.3 Protocol

The full byte-level spec lives in **[PROTOCOL.md](PROTOCOL.md)**. Summary:

- **Beacon** (robot → broadcast, port 4211, 1 Hz): ASCII `ARRB|ver|id|name|color|cmdPort|fw|owner`.
- **Claim / Release / ClaimAck**: an app claims a robot with a random per-launch token; the robot keeps a 2 s lease so a crashed app frees it automatically.
- **Drive** (owner → robot, 50 Hz): throttle, steer, flags.
- **Control** (owner now, host from F3; ≥ 5 Hz heartbeat): enable, speed cap, LED colour. Broadcast `enable = 0` is an e‑stop for all robots.
- **Telemetry** (robot → owner, 30 Hz): encoders, IMU yaw, battery, applied motor outputs, state bits.

### 2.4 Pairing

1. Robots boot, join Wi‑Fi, broadcast the discovery beacon.
2. Each headset shows a list of discovered robots (colour-coded, with "free / owned" state from the beacon).
3. The player picks a robot; the app sends `Claim` until `ClaimAck` grants it. The robot itself guarantees one owner at a time (token + lease).
4. From F3 the host also arbitrates claims over the network so both headsets show who owns which robot, and takes over `Control` (enable / speed cap).

### 2.5 Firmware safety (non‑negotiable)

- **Failsafe:** if no valid `DriveCmd` for **250 ms**, or no `GameCmd` heartbeat for **1 s**, stop the motors.
- Motors only run while `state == ENABLED`. The host disables both robots outside the Match phase.
- Ramp limiting on motor PWM to avoid brown-outs and wheel slip.
- Ignore packets with old `seq` (UDP can reorder).

### 2.6 Driving with Quest 3 controllers

Read input with Unity's Input System / Meta XR SDK (`OVRInput` or XR Interaction Toolkit actions).

| Control | Action |
|---|---|
| **Right trigger** | Forward throttle (analog) |
| **Left trigger** | Reverse / brake |
| **Left thumbstick X** | Steering |
| *(alt scheme)* Left stick Y + Right stick X | "Arcade" layout, selectable in settings |
| **Grip** | Boost (if enabled) |
| **A / X** | Ready / horn |
| **Menu** | Pause menu (host only can pause the match) |

Processing in the app before sending:

1. Dead zone (~0.1) and expo curve on throttle and steer for fine control.
2. Mix to differential drive on the **robot** (send throttle/steer, robot computes `left = t + s`, `right = t − s`, clamped) so the firmware can apply the host's speed cap.
3. Send at fixed 50 Hz from a dedicated thread/coroutine, not tied to frame rate.
4. **Haptics:** short pulse on coin pickup, long rumble on bump, tick pattern in the last 10 s.

Drive commands go **directly from the player's headset to their robot** — never round-tripping through the host — for the lowest possible control latency.

---

## 3. Multiplayer: both players see the same match

### 3.1 Stack

- **Unity 6** + **Meta XR SDK** (Core, Interaction, **MR Utility Kit**), URP, OpenXR/Meta provider.
- **Netcode for GameObjects (NGO)** + Unity Transport, **host-client** topology over the local network.
- **Meta Colocation Discovery** to find nearby sessions without typing IPs, and **Shared Spatial Anchors** (group sharing) to agree on where the arena is in the real room.

### 3.2 Colocation (shared coordinate frame)

The two headsets each have their own tracking origin, so "position (1, 0, 2)" means different physical places on each headset. We fix that with one shared arena frame:

1. **Host** looks at the arena marker. The app detects it (§4.2) and creates a **spatial anchor** at the marker pose, aligned to the floor plane.
2. Host advertises the session via Colocation Discovery (payload: session name + host IP/port) and **shares the anchor** with the colocation group.
3. **Guest** discovers the session, loads the shared anchor, and connects to the host over NGO.
4. Both headsets parent an `ArenaRoot` GameObject to the anchor.
5. **Every networked position is expressed in ArenaRoot-local coordinates** (2D: x, z, yaw on the floor plane).
6. Verification step: the guest also detects the arena marker and compares it to the shared anchor; if the error is > 3 cm / 3°, show a "recalibrate" prompt.

(Fallback if anchor sharing fails: each headset independently anchors to the arena marker. Less robust to drift, but needs no cloud/anchor services.)

### 3.3 Authority model — the host decides

| Owned by host (server-authoritative) | Owned by each client |
|---|---|
| Match state & timer | Controller input → its own robot (direct UDP) |
| Coin spawning, despawning, values | Its own marker detections (sent to host) |
| Coin collection decisions & scores | Local rendering / effects |
| Fused robot poses (§4.4) | |
| Robot enable/disable & speed caps | |

### 3.4 Networked state

```
MatchManager (NetworkBehaviour)
  NetworkVariable<MatchPhase> phase
  NetworkVariable<double>     matchEndServerTime   // NetworkManager.ServerTime based
  NetworkVariable<int>        scoreRed, scoreBlue
  NetworkVariable<ulong>      ownerOfRed, ownerOfBlue

Coin (NetworkObject, spawned by host)
  NetworkVariable<Vector2> arenaPos
  NetworkVariable<byte>    value       // 1 or 3
  → on collect: host despawns + ClientRpc "CoinCollected(coinId, robotId)" for VFX/SFX

RobotState (NetworkBehaviour, one per robot)
  arena pose (x, z, yaw) + velocity + confidence, sent at 30 Hz, unreliable channel
  clients interpolate ~60–100 ms behind
```

- The countdown and timer are derived from `matchEndServerTime` so both headsets show the same seconds even if a packet is late.
- Clients send marker observations to the host via `ServerRpc` (unreliable, 30 Hz): `(robotId, arenaPose, cameraTimestamp, confidence)`.

### 3.5 Rendering the robots on each headset

- **Gameplay** (collection, scoring) always uses the host's fused pose.
- **Visual overlay** (the hologram outline, name tag, coin counter floating above the robot) uses that headset's **own freshest local detection** when available, falling back to the networked pose. This keeps the overlay glued to the physical robot without network lag, while game decisions stay consistent.

### 3.6 Disconnects

- Guest drops → host pauses the match, disables both robots, waits 30 s for rejoin (the guest reloads the anchor and reconnects).
- Host drops → match aborted (host migration is not worth the complexity here). Robots stop on their own via the heartbeat failsafe.
- Robot drops (no telemetry for 1 s) → match paused for that robot, "reconnecting" banner.

---

## 4. Tracking the robots and interacting with the virtual world

### 4.1 Approach

Each robot carries an **AprilTag** on its top plate. Headsets detect the tags using the **Quest 3 Passthrough Camera API** (camera frames available to the app with the `horizonos.permission.HEADSET_CAMERA` permission; requires a recent Horizon OS). Detections are converted into arena coordinates and fused with the robot's own odometry on the host.

### 4.2 Detection pipeline (on each headset)

```
Passthrough camera frame (+ timestamp)
   │  grayscale, downscale if needed
   ▼
AprilTag / ArUco detector  (native AprilTag lib for Android arm64, or OpenCV for Unity)
   │  tag ID + corners
   ▼
solvePnP with camera intrinsics + known tag size  → tag pose in camera space
   │
   │  camera-to-head extrinsics (from the camera API)
   │  + headset pose AT THE FRAME TIMESTAMP (keep a ~0.5 s pose history buffer)
   ▼
tag pose in world space → transform into ArenaRoot space
   │
   ▼
project onto floor plane: (x, z, yaw) + confidence (tag size in pixels, reprojection error, angle)
```

Notes:
- Run detection on a background thread; target ≥ 15–30 Hz. Use the frame's timestamp, not "now", to avoid the overlay lagging behind head movement.
- Also check whether Meta's built-in MRUK marker/QR trackables meet the needed update rate and accuracy before writing a custom detector — use them if they do.
- Use tag family `tag36h11`; IDs: 0 = arena marker, 1 = red robot, 2 = blue robot.
- Print tags matte; glare kills detection.

### 4.3 Calibration tool (dev build)

A debug scene that shows: detected tag outlines, raw vs fused pose, detection rate, latency, and error vs a ruler on the floor. This is the single most useful tool in the project — build it early.

### 4.4 Sensor fusion on the host

Camera tracking alone drops out when a tag is occluded (a hand, the other robot, a steep viewing angle) or blurred. So the host runs a small **Kalman / complementary filter per robot**:

- **Predict** at 30–60 Hz from robot telemetry: wheel encoder odometry + IMU yaw.
- **Correct** with marker observations from **both** headsets (two viewpoints → far fewer occlusions), weighted by confidence and corrected for timestamp age.
- Output pose + confidence. If confidence drops too low for > 0.5 s, mark the robot "tracking lost": show a warning outline and **suspend coin collection for that robot** (don't award coins on guesswork).

### 4.5 Virtual ← physical: collecting coins

On the host every tick:

```
for each robot with good confidence:
    for each coin:
        if distance2D(robot.pos, coin.pos) < robotRadius + coinRadius:
            candidates.add(robot, coin)
resolve: if two robots claim the same coin this tick → the closer one wins
award points, despawn coin, broadcast CoinCollected
```

- Use a short dwell or small hysteresis (e.g. 1–2 ticks overlap) to avoid awarding from a single noisy pose spike.
- Robot footprint is a circle in arena space; the radius is a tunable per-robot constant.

### 4.6 Physical ← virtual: the world pushing back

Virtual objects can't physically block a real robot, so the host influences robots through `GameCmd`:

- **Arena boundary:** if a robot's fused pose leaves the virtual play area, cap speed to 30 % (the physical border is the real stop).
- **Hazards / slow zones:** lower `speedCapPct` while inside.
- **Match phases:** `DISABLED` outside the match; robots physically freeze when time runs out.
- **Feedback:** LEDs change colour on pickup; controller haptics; spatial audio from the coin's position.

### 4.7 Plan B: overhead tracking camera

If headset-based tracking proves too unreliable, mount a webcam above the arena connected to a laptop (or a Raspberry Pi) running AprilTag detection, and stream robot poses to the host over UDP. It sees both robots at once from a fixed viewpoint and is very robust; the only extra step is aligning its frame with ArenaRoot via the arena marker (which it also sees). The rest of the architecture stays the same — the host just gets observations from a third source.

---

## 5. System overview

```mermaid
flowchart LR
  subgraph QH[Quest 3 — Host]
    HIn[Controller input] --> HTx[UDP DriveCmd 50 Hz]
    HCam[Passthrough camera] --> HDet[Tag detection]
    HDet --> Fuse[Pose fusion]
    Fuse --> Game[Match / coins / scores]
    Game --> GCmd[UDP GameCmd]
  end
  subgraph QG[Quest 3 — Guest]
    GIn[Controller input] --> GTx[UDP DriveCmd 50 Hz]
    GCam[Passthrough camera] --> GDet[Tag detection]
  end
  RR[Red robot - ESP32]
  RB[Blue robot - ESP32]
  HTx --> RR
  GTx --> RB
  GCmd --> RR
  GCmd --> RB
  RR -- Telemetry --> Fuse
  RB -- Telemetry --> Fuse
  GDet -- ServerRpc observations --> Fuse
  Game -- NGO state sync --> QG
  QH <-. Shared spatial anchor .-> QG
```

---

## 6. Repository layout

```
AR_Robot_Battle/          repo root = Unity 6 project (Quest 3 app)
├─ Assets/Game/
│  ├─ Robots/              UDP robot link, discovery, controller → Drive, telemetry
│  ├─ Tracking/            camera access, tag detection, pose history, fusion   (F2)
│  ├─ Networking/          colocation, anchors, NGO bootstrap                   (F3)
│  ├─ Match/               MatchManager, CoinSpawner, scoring                   (game, later)
│  └─ UI/                  pairing panel, HUD
├─ Packages/, ProjectSettings/
├─ firmware/robot/         PlatformIO project (ESP32, Arduino framework)
├─ tools/
│  ├─ arrb/                Python protocol, robot simulator, client
│  ├─ robot_sim.py         run simulated robots on the PC
│  ├─ drive_test.py        drive a robot from the PC keyboard
│  └─ tests/               protocol + robot behaviour tests
└─ docs/                   this plan, protocol spec
```

---

## 7. Milestones

Each milestone ends with something you can demo; don't start the next until the current one works.

### 7.1 Foundation (current focus)

| # | Milestone | Done when | Status |
|---|---|---|---|
| **F0** | **Robot link & bring-up** | Wire protocol fixed ([PROTOCOL.md](PROTOCOL.md)). Robot (or the Python robot simulator) drives from `tools/drive_test.py`; claim/lease, drive failsafe and enable heartbeat all behave; telemetry streams. | In progress |
| **F1** | **Drive from Quest** | Quest app discovers robots, claims one, drives it with the Touch controllers at 50 Hz with haptics; works against the simulator in the Editor and a real robot on device. | In progress |
| **F2** | **Tracking (single headset)** | Passthrough Camera API → AprilTag detection → robot pose in arena space. Hologram outline stays on the physical robot while driving; < 3 cm error; ≥ 15 Hz. Calibration/debug scene. See [TRACKING.md](TRACKING.md). | Code done, synthetic tests pass; needs on-device check |
| **F3** | **Colocation & netcode** | Two headsets: colocation discovery, shared spatial anchor at the arena marker, NGO host/client. Robot ownership arbitrated by host; both headsets see both robots' poses in the same physical place. See [MULTIPLAYER.md](MULTIPLAYER.md). | Code done; unit + two-process smoke tests pass; needs two-headset check |
| **F4** | **Fusion & robustness** | Host fuses odometry (encoders + IMU) with marker observations from both headsets; tracking survives occlusion; disconnect/reconnect handling for headsets and robots. | Code done; fusion + reconnect tests pass; needs real robots |

### 7.2 Game (deferred)

| # | Milestone | Done when |
|---|---|---|
| **G1** | **Single-headset game** | Coins spawn, robot collects them, 2‑min timer, results screen. |
| **G2** | **Multiplayer game** | Both players see the same coins, timer and scores; host-authoritative collection. |
| **G3** | **Polish** | VFX, spatial audio, gold coins, boost, lobby UX, playtest tuning. |

---

## 8. Risks & mitigations

| Risk | Mitigation |
|---|---|
| Camera access limits (OS version, permission, resolution/frame rate) | Validate the Passthrough Camera API with a tag-detection spike **first** (M2 spike can run in parallel with M0). Plan B: overhead camera (§4.7). |
| Tag occlusion / motion blur | Large matte tags, both headsets contribute, odometry fusion, suspend scoring when lost. |
| Wi‑Fi latency spikes / interference | Dedicated router, UDP with seq numbers, 50 Hz resend (no retransmits), firmware failsafe. |
| Anchor sharing fails or drifts | Re-anchor to arena marker; verification check in Setup; per-headset marker fallback. |
| Players stepping into the arena | Arena sized so players stand outside it; passthrough always on; warn if a headset enters the arena bounds. |
| Battery sag changes robot speed mid‑match | Closed-loop wheel speed using encoders; show battery in lobby; refuse to start below a threshold. |
| Two robots claim a coin at once | Host resolves by distance in the same tick. |

---

## 9. Key open decisions

1. **Arena size and robot speed** — determines tag size, coin spacing and how hard tracking is.
2. **Headset tracking vs. overhead camera** — decide after the M2 tracking spike.
3. **Dedicated host** — a headset as host is simplest; a laptop host frees headset CPU for detection and makes a spectator view easy (it could also run Plan B tracking).
