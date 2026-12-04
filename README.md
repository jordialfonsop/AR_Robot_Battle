# AR Robot Battle

A mixed-reality robot battle for **Meta Quest 3**. Two players stand around a real arena, each
wearing a Quest 3, and drive a real **e-puck robot** (version 1) with their Touch controllers. Through
passthrough they see the same virtual game layered on the physical arena. In the planned game,
coins spawn on the floor and after 2 minutes the robot with the most coins wins.

> **Status: technical foundation, code complete (F0–F4).** It covers connecting to the robots,
> driving them from the Quest, tracking them with the passthrough camera, fusing that with the
> robots' own odometry, and colocated two-headset multiplayer. It runs on a Quest 3, but hasn't driven
> a real e-puck yet; virtual robots let you test driving and multiplayer without them. The game itself
> comes next. See the [milestones](#project-status).

---

## Contents

- [How it works](#how-it-works)
- [Project status](#project-status)
- [Repository layout](#repository-layout)
- [Setup guide](#setup-guide)
  1. [What you need](#1-what-you-need)
  2. [Get the code](#2-get-the-code)
  3. [Set up the network](#3-set-up-the-network)
  4. [Try it without hardware (simulator)](#4-try-it-without-hardware-simulator)
  5. [Prepare the e-pucks](#5-prepare-the-e-pucks)
  6. [Pair the e-pucks with the laptop](#6-pair-the-e-pucks-with-the-laptop)
  7. [Run the bridge and bench-test](#7-run-the-bridge-and-bench-test)
  8. [Set up the Unity project](#8-set-up-the-unity-project)
  9. [Create the dev scene](#9-create-the-dev-scene)
  10. [Test in the Unity Editor](#10-test-in-the-unity-editor)
  11. [Build and run on the Quest 3](#11-build-and-run-on-the-quest-3)
  12. [Set up robot tracking](#12-set-up-robot-tracking)
  13. [Play with two headsets](#13-play-with-two-headsets)
  14. [Main menu, arena setup and virtual robots](#14-main-menu-arena-setup-and-virtual-robots)
- [Controls](#controls)
- [Running the tests](#running-the-tests)
- [Troubleshooting](#troubleshooting)
- [Further documentation](#further-documentation)

---

## How it works

```
        Quest 3 (one per player)                        laptop: e-puck bridge ──Bluetooth──► e-puck
 ┌──────────────────────────────────┐                     ┌──────────────────────────────┐
 │ Touch controllers                │                     │                              │
 │        │                         │  Claim / Drive 50 Hz│                              │
 │        ▼                         │  Control 10 Hz      │  claim + lease, failsafes    │
 │  RobotDriver ──► RobotLink ──────┼────────────────────►│  motor mixing + ramp         │
 │        ▲             ▲           │                     │                              │
 │  status label        └───────────┼◄────────────────────│  telemetry: outputs,         │
 │                                  │  Telemetry 30 Hz    │  encoders, battery           │
 │  RobotDiscovery ◄────────────────┼◄────────────────────│  beacon                      │
 └──────────────────────────────────┘  Beacon 1 Hz        └──────────────────────────────┘
                     all devices on one Wi-Fi network, UDP
```

The e-puck v1 talks only Bluetooth, so a **bridge** on a laptop (`tools/epuck_bridge.py`) pairs with
each e-puck and presents it on the network as a robot speaking the project's UDP protocol. The safety
rules below run in the bridge (the e-puck itself has no failsafe). Details: [docs/EPUCK.md](docs/EPUCK.md).

- **Connection:** each robot (through the bridge) broadcasts a beacon on the arena Wi‑Fi once a second. The Quest app
  finds them, **claims** one with a random per-launch token, then streams drive commands at 50 Hz
  straight to its robot. The robot sends telemetry back (motor outputs, encoders, battery, state).
  The full byte format is in [docs/PROTOCOL.md](docs/PROTOCOL.md).
- **Safety is built into the robot side** (the e-puck bridge, or the firmware of a DIY robot):
  - The motors only turn while the robot is claimed, enabled, and receiving fresh drive commands.
  - If drive commands stop for 250 ms, the motors stop.
  - If the enable heartbeat stops for 1 s, the robot disables itself.
  - If its owner goes silent for 2 s, the robot frees itself for someone else to claim.
  - Any device can send a broadcast **E‑STOP**.
- **Driving:** the Quest controllers are read with Unity's Input System, with a dead zone, an
  exponential curve and haptic feedback. The robot mixes throttle and steering into left/right
  wheel speeds.
- **Tracking:** each robot carries a printed AprilTag on top, and the arena has one lying flat on the play surface (floor, table...).
  The app reads the Quest 3 passthrough camera, detects the tags with the native AprilTag library
  on a worker thread, and intersects each tag's corner rays with the plane it sits on. That gives
  every robot a position and heading in **arena coordinates**, and a coloured hologram ring follows
  each physical robot.
- **Sensor fusion:** each robot reports its wheel encoders and gyro heading. A Kalman filter
  combines that odometry with the camera fixes, which arrive late and from several headsets. The
  robots stay tracked while no camera sees them (the hologram turns translucent) and are
  re-acquired when they're picked up and moved. Details: [docs/TRACKING.md](docs/TRACKING.md).
- **Multiplayer:**
  - **Joining:** the first headset to start hosts a Netcode for GameObjects session; the others
    find it on the LAN and join automatically.
  - **Shared arena:** the host anchors the arena at the arena marker with a Meta **shared spatial
    anchor**, so every headset uses the same physical frame. If anchor sharing fails, each headset
    calibrates from the marker itself.
  - **Robot ownership:** the host decides who drives which robot.
  - **Poses:** clients send their tag sightings and their robot's odometry to the host, which fuses
    them and replicates every robot's pose to everyone.
  - Details: [docs/MULTIPLAYER.md](docs/MULTIPLAYER.md).

The full design is in [docs/GAME_PLAN.md](docs/GAME_PLAN.md).

## Project status

| # | Milestone | Status |
|---|---|---|
| F0 | Robot link & bring-up: protocol, firmware, simulator, PC drive tool | Code done, tested against the simulator. **Not yet tested on real hardware.** |
| F1 | Drive from Quest: discovery, claim, controller driving, haptics, status label | Code done, Unity tests pass against the simulator. **Not yet run on a Quest.** |
| F2 | Tracking: passthrough camera → AprilTag → robot pose in arena space | Code done; tests pass, including end-to-end detection on synthetic camera images. **Not yet run on a Quest.** |
| F3 | Colocation & netcode: two headsets, shared anchor, NGO host/client | Code done; unit tests and a two-process host/client smoke test pass. **Not yet run on two headsets** (anchor sharing untested). |
| F4 | Fusion & robustness: odometry + both headsets' observations, reconnects | Code done; fusion tests and a host + 2-client reconnect smoke test pass. **Not yet run with real robots** (odometry calibration, IMU). |
| G1–G3 | The coin game (spawning, scoring, 2‑min timer, polish) | Deferred |

## Repository layout

```
AR_Robot_Battle/                 repo root = Unity project
├─ Assets/Game/
│  ├─ Robots/                    RobotProtocol, RobotDiscovery, RobotLink, RobotDriver, RobotStatusHud,
│  │                             SteeringWheel, ControllerModel (cartoon controllers on the wheel),
│  │                             GearShifter (D/N/R lever), IgnitionKey, RemoteRig, Match (lobby → countdown → racing rules)
│  ├─ Tracking/                  PassthroughTagTracker, AprilTagDetector, TagGeometry, ArenaFrame,
│  │                             RobotTracker, RobotFusionFilter, RobotOdometry(Feeder),
│  │                             RobotHologram, TrackingDebugHud
│  ├─ Networking/                ArenaSession, SessionDiscovery, NetworkedRobot, NetSessionState,
│  │                             PlayerRigState + RemoteRigs (other players' wheels and controllers),
│  │                             ArenaAnchorSync, VirtualRobotSimulator
│  ├─ UI/                        MainMenu (pages + navigation), MenuView, TitleScreen, DriveHud,
│  │                             CountdownView (3‑2‑1‑GO),
│  │                             DebugPanels (developer mode), UiKit (palette, meshes, labels),
│  │                             ArenaSetupTool
│  ├─ Visuals/                   low-poly karts (VehicleFactory, RobotVehicles), ArenaDecor, LowPolyMesh,
│  │                             RealWorldOcclusion, RenderQuality
│  ├─ Audio/                     GameAudio (effects + music player); Resources/ARRB = generated clips
│  ├─ Shaders/                   ARRB/ToonVertexColor (flat toon shading, Quest stereo-safe)
│  ├─ Editor/                    project setup, "Add Robot Driver" / "Add Tracking" / "Add Multiplayer"
│  │                             menus, tag export, net smoke-test build
│  └─ Tests/                     EditMode tests (protocol, simulator, tracking, networking) and
│                                NetSmoke (headless two-process multiplayer test scene)
├─ Packages/, ProjectSettings/   Unity 6000.3.29f1, URP, Meta XR SDK 209 (Core + MRUK), OpenXR,
│                                OpenXR: Meta + AR Foundation (Depth API occlusion),
│                                Input System, NGO, AprilTag (jp.keijiro.apriltag)
├─ firmware/robot/               PlatformIO firmware for a DIY ESP32 robot (alternative to the e-puck)
├─ tools/
│  ├─ arrb/                      Python protocol, robot simulator, client
│  ├─ epuck_bridge.py            e-puck (Bluetooth) <-> network bridge
│  ├─ robot_sim.py               run 1–2 simulated robots (e-puck geometry) on the PC
│  ├─ drive_test.py              drive a robot from the PC keyboard
│  ├─ audio/                     make_game_audio.py + synth.py: generates every sound effect and the music
│  ├─ net_smoke.py               multiplayer smoke test (host + 2 clients in turn + 2 sim robots)
│  └─ tests/                     Python tests
└─ docs/                         plan, protocol, tracking, multiplayer, Unity setup notes
   └─ tags/                      printable AprilTags (SVG, A4)
```

---

## Setup guide

Follow the steps in order. Steps 4 and 10 work without any hardware. Each later step builds on a
setup the earlier steps already proved works.

### 1. What you need

**Software (PC, Windows/macOS/Linux)**

| Tool | Version | Used for |
|---|---|---|
| [Unity Hub](https://unity.com/download) + **Unity 6000.3.29f1** | with **Android Build Support** (OpenJDK + Android SDK & NDK) | The Quest app |
| [Python](https://www.python.org/downloads/) | 3.9+ (incl. tkinter) + `pip install -r tools/requirements.txt` (pyserial, for the e-puck bridge) | e-puck bridge, simulator, drive tool, tests |
| [Meta Horizon app](https://www.meta.com/help/quest/articles/headsets-and-accessories/meta-quest-app/) (phone) | — | Turning on Developer Mode on the headset |
| Git | — | Getting the code |

**Hardware**

| Item | Qty | Notes |
|---|---|---|
| Meta Quest 3 (or 3S) + Touch controllers | 1–2 | One per player. Developer Mode on. |
| USB‑C cable | 1 | PC ↔ Quest for building |
| Wi‑Fi router or phone hotspot | 1 | **Dedicated** to the arena (see step 3). Not eduroam. |
| **e-puck v1** robots | 1 per player | GCtronic standard firmware, selector on the sercom position |
| Laptop with Bluetooth | 1 | Runs the e-puck bridge; on the arena Wi‑Fi, within ~10 m of the robots |
| Small stiff cards (~8 × 8 cm) | 1 per robot | Carry the 40 mm tracking tag flat on top of each e-puck |

> Building your own Wi‑Fi robot instead? The ESP32 firmware for a DIY robot (TB6612 driver, N20 motors,
> MPU‑6050) is in [firmware/robot](firmware/robot/README.md) and speaks the same protocol, no bridge needed.

### 2. Get the code

```powershell
git clone <this repository's URL>
```

```powershell
cd AR_Robot_Battle
```

### 3. Set up the network

All devices talk over UDP on one local network: both Quests and the bridge laptop (plus the PC
while you are developing). The e-pucks themselves use Bluetooth to the laptop.

- Use a **dedicated router or a phone hotspot**. **eduroam won't work**: it isolates clients and puts
  them on different subnets (tested: the PC and the Quest couldn't even ping each other). School,
  office and venue Wi‑Fi usually do the same.
- Give the hotspot internet access if you want shared spatial anchors. Without it, the headsets align
  with the arena marker instead.
- Use UDP ports **4210** (commands to robots) and **4211** (robot discovery beacons). Robots,
  headsets and the PC must be on the same subnet so broadcasts reach everyone.
- On Windows, when Python or Unity first opens a network port, allow it on **Private networks** in
  the firewall prompt. Otherwise the Quest can't reach the simulator on your PC.

### 4. Try it without hardware (simulator)

This checks that your PC setup works, and it is the fastest way to develop.

Terminal 1, start a simulated robot. It prints its motor outputs and position twice a second:

```powershell
python tools/robot_sim.py
```

Terminal 2, drive it from the keyboard:

```powershell
python tools/drive_test.py
```

A window opens:
1. Press **E** to enable the robot.
2. Hold **W/A/S/D** to drive. Hold **Shift** for full speed.
3. **Space** is the E‑STOP and **Esc** quits.

The simulator's output should change as you drive.

Headless check (no window), which runs a short drive pattern and prints telemetry:

```powershell
python tools/drive_test.py --demo
```

Use `python tools/robot_sim.py --robots 2` to simulate both robots: "Red" with id 1 on port 4210,
and "Blue" with id 2 on port 4212. They behave like e-pucks: same top speed (12.9 cm/s), axle and wheel
step counters.

### 5. Prepare the e-pucks

Full details are in [docs/EPUCK.md](docs/EPUCK.md).

1. **Firmware and selector:** the e-pucks run GCtronic's standard firmware. Put the **selector on the
   sercom position** (3 on the standard firmware).
2. **Charge** them.
3. **Tags:**
   - Print [docs/tags/ARRB_tags_A4.pdf](docs/tags/ARRB_tags_A4.pdf) at **100 %** (page 1: e-puck
     tags; page 2: arena marker).
   - Cut out the 8 × 8 cm cards, glue each on stiff card and fix it **flat on top** of its e-puck, grey
     arrow toward the robot's front.
   - Tag 1 = Red = robot 1, tag 2 = Blue = robot 2.

### 6. Pair the e-pucks with the laptop

1. On the bridge laptop: **Settings → Bluetooth & devices → Add device → Bluetooth**.
   - Pick `e-puck_XXXX`, where XXXX is the number on the robot's sticker.
   - The PIN is that number.
2. **More Bluetooth settings → COM Ports:** note each e-puck's **Outgoing** port, e.g. `COM7`.
3. Install pyserial and check each link:

   ```powershell
   pip install -r tools/requirements.txt
   ```

   ```powershell
   python tools/epuck_bridge.py --probe COM7
   ```

   It should print the firmware version and the wheel counters. Add `--spin` to turn the wheels
   briefly, with the **robot on a stand**.

### 7. Run the bridge and bench-test

Connect the laptop to the arena router, then start the bridge with one `--robot ID=PORT` per e-puck:

```powershell
python tools/epuck_bridge.py --robot 1=COM7 --robot 2=COM9
```

It prints a line per robot every second: Bluetooth round-trip, owner, enabled, motor output and step
counters. In a second terminal, bench-test each robot:

```powershell
python tools/drive_test.py --robot 1
```

1. **Discovery:** `Found robot 1 'Red'`, then it claims it. The e-puck's green body LED turns on
   when you press **E** (enable).
2. **Direction:** **W** drives both wheels forward and the step counters go up. **D** turns right.
3. **Failsafe:** close the window while driving. The bridge stops the wheels within about a quarter
   of a second.
4. **E‑STOP:** **Space** stops every robot.

> The e-puck keeps its last speed if the *laptop* dies, because it has no watchdog of its own. Keep the
> arena walled and the robot's switch within reach.

### 8. Set up the Unity project

> **Shortcut:** steps 8 and 9 are scripted. The repo already contains the result
> (`Assets/Game/Scenes/ArenaDev.unity`), so you can go straight to the build in step 11.
>
> - **Re-run the setup:** **AR Robot Battle → Quest → 1. Set Up Project + Dev Scene**. It:
>   - imports TMP Essentials
>   - sets up the OpenXR plug-in, Meta Quest features and controller profiles
>   - runs Meta's "Fix All"
>   - builds the dev scene: camera rig + passthrough, robot driver, tracking, multiplayer
> - **Build:** **AR Robot Battle → Quest → 2. Build APK** writes `Builds/Android/ARRobotBattle.apk`.
>   A build step adds the camera, Wi‑Fi multicast and network permissions to the Android manifest.
>
> Without opening the Editor (close Unity first):
>
> ```powershell
> & "C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe" -batchmode -projectPath . -buildTarget Android -executeMethod ARRB.EditorTools.QuestBuild.Build -logFile build.log
> ```
>
> ```powershell
> adb install -r -g Builds/Android/ARRobotBattle.apk
> ```
>
> The manual steps below explain what the scripts do.

1. **Unity Hub → Add → Add project from disk** and select the repository folder. Open it with
   **6000.3.29f1**.
   - If Hub asks, switch the platform to **Android**: **File → Build Profiles → Android → Switch
     Platform**.
   - The first import downloads the packages and takes several minutes.
2. **AR Robot Battle → Setup → Apply Quest Project Settings**. This sets:
   - the URP asset
   - IL2CPP and ARM64
   - Vulkan, Linear colour space
   - minimum Android API 32 and the Internet permission
   - Input System = Both

   This has already been run once in the repo; re-running it is harmless. **Restart the Editor**
   if it says input handling changed.
3. **Edit → Project Settings → XR Plug-in Management**:
   1. On the **Android** tab, tick **OpenXR**.
   2. Under **OpenXR**, enable the **Meta Quest** feature group: *Meta Quest Support* and the
      *Meta Quest Touch Plus Controller Profile*.
4. **Meta → Tools → Project Setup Tool**, Android tab: click **Fix All** and repeat until there's
   nothing left to fix.
5. When TextMeshPro asks, click **Import TMP Essentials**. The status label needs them.
6. **Android manifest permission for robot discovery.** Android drops broadcast packets unless the
   app holds a Wi‑Fi multicast lock, which needs a permission:
   1. Run **Meta → Tools → Update AndroidManifest.xml**. This creates
      `Assets/Plugins/Android/AndroidManifest.xml`.
   2. Add this line inside the `<manifest>` element:

      ```xml
      <uses-permission android:name="android.permission.CHANGE_WIFI_MULTICAST_STATE" />
      ```

### 9. Create the dev scene

1. **File → New Scene** and save it, e.g. `Assets/Game/Scenes/RobotDriveDev.unity`.
2. Delete the default **Main Camera**.
3. **Meta → Tools → Building Blocks** and add **Camera Rig** and **Passthrough**.
4. **AR Robot Battle → Add Robot Driver To Scene**. This adds:
   - a `RobotDriver` object
   - a status label attached to the left controller (or floating in front of the camera if
     there's no rig)
5. Optional settings in the `RobotDriver` inspector:

   | Setting | Use |
   |---|---|
   | **Preferred Robot Id** | `1` = Red, `2` = Blue, `0` = first free robot |
   | **Manual Address** | Set a robot's IP to skip discovery |
   | **Scheme** | `Shifter` (default: the gear lever is the throttle), `Arcade` or `Triggers` |
   | **Dead zone, Expo, Steer Scale, Speed Cap** | Driving feel |

6. **File → Build Profiles → Android → Scene List**: add the scene.

### 10. Test in the Unity Editor

1. Start a simulated robot:

   ```powershell
   python tools/robot_sim.py
   ```

2. Press **Play**. The `RobotDriver` finds the simulated robot and claims it. The Console shows
   `[ARRB] Robot 1: Claiming -> Owned`.
3. Click the Game view so it has keyboard focus.
4. Press **E** to enable, then drive with **W/A/S/D**. The simulator's output shows the motors and
   position change.

This also works with a real robot on the same network. If you have Quest Link set up, the Touch
controllers work in Play mode too.

### 11. Build and run on the Quest 3

1. **Enable Developer Mode** on the headset:
   1. Create a developer account / organization at
      [developers.meta.com](https://developers.meta.com/horizon/).
   2. In the Meta Horizon phone app, go to **Devices → your headset → Headset settings → Developer
      Mode**.
2. Connect the Quest to the PC over USB‑C and accept **Allow USB debugging** inside the headset.
3. In Unity, open **File → Build Profiles → Android**:
   1. Pick your Quest under **Run Device**.
   2. Click **Build And Run**.
4. Connect the Quest to the **same Wi‑Fi as the robots**, start a robot (or `robot_sim.py` on the
   PC), and launch the app. It appears under **Library → Unknown Sources** if it isn't running
   already.
5. The status label on your left controller shows the robot list, then the claimed robot.
6. Turn the **ignition key** (left of the steering wheel) when you're ready. After the 3‑2‑1 countdown the
   motors start: grab the gear lever, push it forward to **D** and steer.

For two players, install the same build on both headsets. Each player claims a different robot:
the first free one by default, or click the left stick to switch.

> Without the multiplayer setup in step 13, each player drives their own robot independently.

### 12. Set up robot tracking

The headset finds the robots by looking for printed **AprilTag** markers through its passthrough
camera. Design and tuning details are in [docs/TRACKING.md](docs/TRACKING.md).

1. **Print the tags:** [docs/tags/ARRB_tags_A4.pdf](docs/tags/ARRB_tags_A4.pdf) has everything on
   two A4 pages. Page 1 has both e-puck tags (plus spares) on cut-out cards; page 2 has the arena
   marker. The single SVGs are also in [docs/tags/](docs/tags):

   | File | Tag | Black square |
   |---|---|---|
   | `tag0_100mm.svg` | Arena marker | 100 mm |
   | `tag1_40mm.svg` | e-puck 1 (Red) | 40 mm |
   | `tag2_40mm.svg` | e-puck 2 (Blue) | 40 mm |

   - Print at **100 % / "Actual size"** (no fit-to-page) on **matte** paper. Check the 100 mm
     ruler on each page, then measure the black squares.
   - To regenerate: **AR Robot Battle → Tracking → Export Printable Tag Sheet (A4 PDF)** (or
     *Export Printable Tags (SVG)*). If you change a size, update `TagSheetPdf` / `DefaultTags` and
     the sizes on `RobotTracker` together.
2. **Mount them:**
   - **Arena marker:** tape it **flat on the play surface** (the floor, a table, anything flat), e.g. in the centre.
     The arena goes exactly where the marker is, at its height. Its FRONT
     arrow becomes the arena's forward direction.
   - **Robot tags:** glue each on a stiff card and fix it **flat on top of its e-puck**, centred,
     with the FRONT arrow pointing to the robot's front. Leave the white margin visible.
   - Measure each robot tag's **height above the play surface**. The default is 5.5 cm; you'll enter it in
     step 4.
3. **OVRManager** (on the Camera Rig object in your dev scene):
   - Set **Tracking Origin Type = Floor Level**.
   - Under *Permission Requests On Startup*, tick **Passthrough Camera Access**.
   - Then run **Meta → Tools → Project Setup Tool → Fix All** again. It adds the
     `horizonos.permission.HEADSET_CAMERA` permission.
4. **AR Robot Battle → Add Tracking To Scene**. This adds:
   - the passthrough camera component (left camera, 1280×960, 30 fps)
   - an `Arena` object
   - a `Tracking` object (tag detector + robot tracker)
   - a debug text panel on the right controller (hidden until you turn on *developer mode*:
     hold the **right thumbstick click** for one second, or press **F1** in the Editor)

   On **Tracking → RobotTracker → Robots**, for each robot:
   - set **Tag Height** to the height you measured (default 0.055 m);
   - the odometry defaults are the e-puck's: **Ticks Per Meter 7764**, **Wheel Base 0.053**. See
     [Odometry calibration](docs/TRACKING.md#odometry-calibration).

   `Tracking` also gets a `RobotOdometryFeeder`, which passes the wheel step counters of your robot
   (reported by the bridge) to the tracker. Older scenes: run the menu item again to add it.
5. **Build and run** (or press Play over Quest Link; the camera API works over Link too). Allow
   the camera permission when the headset asks.
6. **Calibrate the arena** (turn on developer mode first if you want to watch the debug panel):
   1. There's nothing to start: from launch the app looks for the arena marker. Look at it and hold
      still for about a second (the debug panel shows `calibrating n/30`). If you start **Play solo** before
      that, the karts get a stand-in arena 1.2 m in front of you, and it jumps onto the marker as soon as
      the marker is measured (the menu's status line says "look at the marker to place it" until then).
   2. When it's done, the arena outline and a forward arrow appear on the play surface.
   3. To recalibrate, give the **right thumbstick** a short click (or press **C** in the Editor). Holding
      it for a second toggles developer mode instead.
   4. **Moving the marker moves the arena.** After calibration the marker keeps being tracked: slide or turn
      it more than 2 cm / 3° and the arena glides after it in real time. Once the marker has been still for
      about a second, the new pose is committed (and re‑shared with the other players as a new anchor).
      An arena you placed by hand ignores the marker until you calibrate with it again.
7. **Look at a robot:** a ring and heading arrow in its colour should sit around the physical robot
   and follow it while you drive.
   - The debug panel shows each robot's arena position, heading, speed and *size err*. A large size
     error usually means the tag height is wrong.
   - Green outlines on the tags are accepted sightings; orange outlines are rejected ones.
   - Hide the robot from the camera, e.g. with your hand: its hologram turns **translucent** but
     keeps following it on odometry, for up to 6 s. The panel shows `odometry`. When the robot is
     visible again it goes back to solid (`camera`).

### 13. Play with two headsets

Both headsets join one session, share the arena frame and see each robot in the same place. Design
details are in [docs/MULTIPLAYER.md](docs/MULTIPLAYER.md).

1. In the dev scene, run **AR Robot Battle → Add Multiplayer To Scene**. This adds:
   - `NetworkManager` + `ArenaSession` (host/join over the LAN; menu-driven once the main menu is
     added, see step 14)
   - `NetSession` (session state + shared arena anchor)
   - `NetRobot_1` and `NetRobot_2`
   - Meta anchor-sharing support (enabled in the project config)
   - the scene, added to the build list
2. **Save the scene**, run **Meta → Tools → Project Setup Tool → Fix All**, then build and install
   the **same build on both headsets**.
3. On **each headset**, turn on **Settings → Privacy & Safety → Device Permissions → Enhanced
   Spatial Services**. Anchor sharing needs it. Put both headsets on the **same Wi‑Fi as the
   robots**.
4. **First headset:** in the menu choose **Host a game → Real robots**. Then either look at the arena
   marker, or use **Arena → Place by hand**. The debug panel (developer mode) shows `Session: Hosting`,
   then `arena anchor shared`.
5. **Second headset:** choose **Join a game** and pick the host from the list (`Session: Connected
   to host`). It loads the shared anchor (`Alignment: SharedAnchor`), and the arena outline appears
   in the same place as on the host.
   - If the anchor can't be loaded, it falls back to calibrating from the arena marker (`Alignment:
     Marker`). Look at the marker.
   - The *marker check* line should stay within a couple of centimetres.
6. **Robots:** each player is **granted a different robot by the host**. A robot another player
   owns is skipped. Both players see both robots' holograms; when you can't see a robot yourself, the
   host's pose is shown.
7. **See each other's rigs:** each headset sends its steering wheel, gear lever, ignition key and controller
   poses relative to the arena (the frame the marker and the shared anchor give every headset), about 20
   times a second. The other player's rig is drawn where they really stand, moving as they drive, with the
   hub in their kart's colour. It needs the arena set on both headsets, and fades out if a player stops
   sending (left, or lost the arena).
8. **Ready up:** each player turns their **ignition key** to ON when ready (back to OFF to un-ready). The drive badge says
   who you're waiting for. Once **every** player is ready, a big **3, 2, 1, GO!** counts down on every
   headset on the shared session clock, and at GO everyone's motors start together.
   - If someone un-readies or a new player joins during the countdown, it goes back to the lobby.
   - The host can send everyone back to the lobby with **Menu → Back to lobby**.
   - Before GO the motors stay off (the host enforces this), so nobody gets a head start.

### 14. Main menu, arena setup and virtual robots

The app starts on a **title screen**: the ROBOT BATTLE logo on a spinning star badge, with a kart on a
turntable. Press **A** (or the trigger) to get to the **menu**. Both float in front of you and follow
your head lazily. Use the controllers, no pointer needed:

| Control | Action |
|---|---|
| Thumbstick up/down | Choose |
| **A** or trigger | Select |
| **B** | Back (from the top of the menu, back to the title screen) |
| Menu button (left controller) | Open / close the menu (pauses the game) |

While the menu is open, the controllers don't drive the robot.

| Menu item | Who | What it does |
|---|---|---|
| **Play solo** | anyone | One headset, no hardware: host a game with virtual robots in one step, then close the menu. |
| **Host a game** → **Real robots** / **Virtual robots** | anyone | Start a session others can join (UDP beacon on the Wi‑Fi), with the e‑pucks or with robots **simulated by the host**. |
| **Join a game** | anyone | List the games found on this Wi‑Fi and join one. |
| **Arena** → **Scan the marker** | host | Use the printed arena marker, lying flat where you'll play. |
| **Arena** → **Place by hand** | host | Place, rotate and size the play area on any flat surface, without the marker (see below). |
| **Settings** → **Sound** / **Occlusion** / **Controls** | anyone | Music and effects, effects only or muted; real‑world occlusion on or off; key left and lever right, or the other way round. |

In a game the menu becomes **Paused**: **Resume**, **Arena** (host), **Settings** and **Leave game**.
The line under the title says what's going on, e.g. `Hosting · 2 players · real robots · Arena 1.2 × 0.8 m`.

**Drive badge.** While you drive, a small pill above the steering wheel tells you what to do next, in plain
words: *Looking for a robot…*, *Waiting for the host…*, *Blaze ready · press A to start the motors*,
*Lost Blaze · reconnecting…*, *Safety stop*. It flashes **GO!** when the motors start and then gets out of
the way.

**Developer mode.** The diagnostic panels (robot link on the left controller, tracking on the right, tag
outlines) are hidden for players. **Hold the right thumbstick click for one second** (F1 in the Editor) to
show them; do it again to hide them. While it is on, the menu also has a **Developer** page:
- **Vehicles: tag tracking / virtual**: real robots located by their AprilTags, or virtual karts simulated
  by the host. In a game the host switches it live; outside a game it picks what **Play solo** starts.
- **Resolution**: the render scale.
- **Debug panels**: hide them again.

A short click of the same stick still recalibrates the arena.

**Setting up the arena** (host): a yellow rectangle appears (on the current arena, or on the headset's floor 1.2 m ahead).

| Control | Action |
|---|---|
| Hold the **right grip** and touch the surface with the right controller | **Only before any marker calibration:** put the arena on that surface, centred where you touched it. |
| Hold the **right trigger** and point | Drag the rectangle across the surface |
| **Right stick** left/right | Rotate it |
| **Left stick** | Change width (left/right) and depth (up/down). Proportional: full stick doubles or halves the size every second, so anything from 10 cm to 100 m is a few seconds away. |
| **A** | Confirm |
| **B** | Cancel |

**Where the arena goes.** The arena lies on a *play surface*, at whatever height that is: the floor,
a table, a platform.
- **With the marker:** the app measures the marker's height from its printed size, so it must print at
  exactly 100 mm and lie flat. Sightings of a tilted or held-up marker are rejected; the debug panel
  (developer mode) says why.
- **The height is fixed by the marker.** Once the marker has set the surface, **Place by hand** can move,
  rotate and resize the arena but not change its height. The label says "height set by the marker".
- **By hand, without a marker:** you touch the surface with the controller (grip).
- The Quest's own floor is only used as a starting guess before any arena is set.
- **Floor guard:** a marker on the floor that measures slightly below the headset's floor (or less than
  8 cm above it) is snapped onto the floor, so the arena and karts never sink under it and the
  passthrough occlusion stays right. The Console logs the correction.

When you confirm, the arena takes that pose and size. The size is shared with every player, and the
pose is shared as a spatial anchor, as with marker calibration.

**Virtual robots** test the controls and the netcode without any hardware:
- The host simulates one robot per `NetRobot`. The simulation uses the same rules as the firmware:
  - mixing, speed cap and ramp
  - motors stop 250 ms after the last command
  - the robot disables itself after 1 s without commands
- Robots stay inside the arena and don't overlap. If no arena is set, a stand-in is placed 1.2 m in front
  of the host until the arena marker is seen.
- Each player is granted a robot by the host and drives it with the normal controls (ignition key to get
  ready, gear lever + wheel to drive). Driving input goes through the network to the host.
- Every headset draws the robots at the host's replicated pose, so what you see is what the netcode
  delivers (see **Visuals** below).
- The left status panel (developer mode) shows `VIRTUAL ROBOTS`, your robot, its motor state and your inputs.

**Testing the controls with one headset:**
1. Choose **Play solo**. The menu closes and two virtual karts appear in your arena (or a stand-in 1.2 m in
   front of you, until you look at the marker).
2. Turn the **ignition key** to get ready; the countdown runs and your kart starts at GO. Its name tag shows **YOU**.
3. Grab the **gear lever** with one grip and push it forward to **D**, then steer with the **wheel** (or the left stick).
4. Click the left thumbstick to take over the other kart.

The simulated karts move at real e‑puck speed (max 12.9 cm/s), so what you feel matches the real robots.

**Visuals.** Every robot is drawn as a cartoony low‑poly kart in its team colour, with a glass dome,
spinning wheels and a name tag. This applies both to virtual robots and to real e‑pucks tracked by
the cameras. The kart is slightly bigger than an e‑puck, so it covers the real robot.
- The body leans into turns, pitches when accelerating and kicks up dust puffs.
- While only odometry carries a robot (no camera fix), the kart fades a little.
- When the robot's position is lost, the kart turns grey and shows **?**.
- The arena gets red/white curbs along its edges, traffic cones at the corners and a start mark in
  the middle.
- All of this uses one flat‑shaded toon shader (`ARRB/ToonVertexColor`) with procedural meshes, so
  there are no model or texture assets to import.

**Real‑world occlusion (Quest 3 / 3S).** The headset's live depth map of the room (Meta Depth API) hides
the virtual things that are behind real ones: your hand, a chair, the other player, the edge of the table.
- **Behind or in front:** a kart that drives behind a box on the arena disappears behind it. One that
  drives in front of the box stays visible. A real point hides a virtual one once it is about 2 cm closer
  (plus 2 cm per metre of distance, because the depth map gets noisier further away).
- **Ignored on purpose:** the arena surface itself (anything within 5 cm of it plus 2 cm per metre, or below
  it) and the real robots under their karts never hide anything. Without that margin the noisy real floor
  pokes "in front" of the arena floor and the arena flickers.
- **How it works:** the shader test is in `Assets/Game/Shaders/ARRBOcclusion.hlsl`. The tuning (tolerance,
  softness, surface margin, noise per metre) is on `RealWorldOcclusion`.
- **Limits:** depth is coarser than the camera image and lags fast motion a little, so very thin objects
  (fingers, cables) are fuzzy occluders.
- **Toggle:** **Settings → Occlusion** in the menu. The debug panel (developer mode) shows its state.
- It needs the **spatial data** permission (`USE_SCENE`), which is asked at first launch or granted by
  `adb install -g`.
- The menu, the HUD panels and the steering wheel are never occluded.

**Resolution.** The eye buffers render at URP's maximum render scale, **2.0×** (twice the recommended
resolution per axis), with foveated rendering off and 4× MSAA.
- If the headset can't keep full frame rate, the scale steps down by 0.25 and the log says so.
- **Developer → Resolution** in the menu (developer mode) picks a level by hand (1.0× to 2.0×). The debug
  panel shows the current scale and fps.
- The passthrough video is composited by the headset itself and isn't affected.

**Steering wheel.** While you drive, a cartoony steering wheel floats about 45 cm in front of you and
30 cm below your eyes:
- It has a violet rim, pink grips, a yellow top marker, and a hub in your kart's colour.
- **Squeeze the grip** on one or both controllers near the rim and turn it like a car wheel. 90° each way
  is full lock, where the wheel stops with a click of vibration.
- Let go and it springs back to the centre.
- The throttle is the **gear lever** beside it (below).
- It glides back in front of you if you turn or walk away, but never while you hold it. It hides while
  the menu is open.
- While nobody holds it, the left stick still steers.
- **Virtual controllers:** the wheel is drawn over the room, so it would hide your real controllers. When a
  controller comes within about 12 cm of the wheel's grab zone, a cartoon copy of it pops in on top of the real
  one: cream body, violet face, pink A/X and grip, cyan B/Y, yellow stick and trigger. Its trigger, grip, stick
  and buttons follow your fingers, and it brightens while it holds the wheel. It disappears again when you
  move away. `SteeringWheel` → *Controllers Always* keeps them on the whole time you drive.

**Ignition key.** A dash pod sits to the left of the wheel with a yellow key and a pink key fob. It replaces
the A button for starting your kart.
- Squeeze the grip with a hand on the key and **twist your wrist clockwise**, like starting a car. Past
  halfway it clicks to **ON** with a starter crank and a rev; twist it back to **OFF** to switch off.
- In the lobby, ON means *ready*. In the race it turns the motors on and off. If the motors stop for
  another reason (e‑stop, safety stop, back to the lobby) the key turns itself back to OFF.
- While the game is waiting for you to turn it (to get ready, or to start the motors), the key flashes: a
  pulsing yellow ring around the barrel, a pink arrow nudging clockwise and a bouncing **TURN!**.
- **E** does the same in the Editor.

**Gear lever.** An automatic-style shifter sits to the right of the wheel: a violet console with
**D / N / R** gates and a pink ball knob.
- Squeeze the grip with a hand near the knob and **push it forward for D** (drive), **middle for N**
  (stopped), **pull it back towards you for R** (reverse, 70 % speed). The kart runs at the gear's speed,
  so you only steer.
- It clicks into each gate with a clunk and a buzz, and the active letter lights up yellow. Let go and it
  stays in that gear.
- Hold the wheel with the other hand, or let go of the wheel and steer with the left stick.
- Hiding the wheel (menu, motors off) drops it back to **N**. Keys **1 / 2 / 3** pick R / N / D in the Editor.
- The *Triggers* scheme (inspector) brings back trigger throttle.
- **Settings → Controls** swaps the sides: lever on the left and key on the right. The choice is remembered.

**Sound and music.** All of the game's audio is original and synthesised from code by
`tools/audio/make_game_audio.py`, in the same bright, toy-like style as the visuals.
- **Music:** a relaxed, swung electric-piano loop plays in the menu ("Garage Lounge", 92 BPM). An upbeat
  kart-racer synth-pop loop plays while you drive ("Tin Can Grand Prix", 128 BPM). They crossfade, and
  each picks up where it left off.
- **Karts:** every kart has a buzzy electric-motor sound whose pitch follows its speed, and tyres that
  squeal in fast turns. It goes "bonk" with a squash wobble when it hits a wall or another robot while
  still driving. It pops when it appears, and blips when the cameras lose or find a real robot. These
  sounds come from where the kart is.
- **Feedback:** menu ticks and swooshes; the wheel's grab, release and lock clicks; motors on (power-up)
  and off (power-down); e-stop alarm; robot connected or lost; "not allowed" buzz; arena calibrated
  (sparkle) or marker problem ("uh-oh"); a fanfare when a game starts; players joining or leaving;
  the gear lever's clunk; the ignition's starter crank and rev (and spin-down when you switch off); countdown
  beeps and the GO! chord.
- **Settings → Sound** in the menu switches between *music + sfx*, *sfx only* and *muted*. The choice
  is remembered.
- **Changing the sounds:** edit the generator and run `python tools/audio/make_game_audio.py` (needs
  `numpy`, `scipy`, `soundfile`). It rewrites `Assets/Game/Audio/Resources/ARRB/`.

---

## Controls

| Quest 3 | Keyboard / gamepad | Action |
|---|---|---|
| **Grip** on the ignition key + twist clockwise / back | E / gamepad South | Lobby: ready / not ready. Race: motors on / off |
| **Grip** on the gear lever: push to **D** / pull to **R** / middle **N** | 3 / 1 / 2 (W / S nudge) | Drive / reverse / stop |
| **Grip** on the steering wheel + turn it | — | Steer (90° = full lock; springs back when released) |
| Left thumbstick X (when the wheel isn't held) | A / D / ← / → / left stick | Steer |
| **B** or **Y** | Space / gamepad East | **E‑STOP every robot** |
| Left thumbstick click | Tab / Select | Release and switch to the next robot |
| Right thumbstick click (short) | C | Recalibrate the arena (look at the arena marker) |
| Right thumbstick click, **hold 1 s** | F1 (Editor) | Developer mode: show / hide the debug panels |
| Menu button (left) | M | Open / close the main menu |
| — | H / J / L (Editor) | Multiplayer: host / join / leave the session |

- **Arcade** scheme (set in the inspector): left stick Y is throttle and right stick X is steering.
- **Triggers** scheme (set in the inspector): right trigger forward, left trigger reverse.
- Taking the headset off or opening the system menu disables the robot (the key goes back to OFF). Turn the
  key again to re-enable it.
- If the link drops, the robot also comes back disabled when the connection returns.

## Running the tests

**Python** (protocol and robot behaviour, using the simulator):

```powershell
python -m unittest discover -s tools/tests -v
```

**Unity** (**Window → General → Test Runner → EditMode → Run All**):
- The protocol tests always run. They check the C# encoding byte-for-byte against the Python
  implementation.
- The tracking tests always run. They cover the geometry, filter and arena calibration, and
  include end-to-end tests that render tags into synthetic camera images and run the real AprilTag
  detector on them.
- The end-to-end tests against the simulator run only when the simulator is running and the
  environment variables are set *before* starting Unity.

To run the end-to-end tests, start the simulator on test ports:

```powershell
python tools/robot_sim.py --port 47210 --beacon-port 47211 --local-only
```

Then, in a second PowerShell window, set the variables and start Unity from that same window:

```powershell
$env:ARRB_SIM_PORT = "47210"; $env:ARRB_SIM_BEACON_PORT = "47211"
```

**Multiplayer, two processes:** builds a headless Windows player of a test scene, then runs it as
host + client with two simulated robots.

1. Build the test player:

   ```powershell
   & "C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe" -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod ARRB.EditorTools.NetSmokeBuild.Build -arrbBuildDir Builds/NetSmoke
   ```

2. Run the test:

   ```powershell
   python tools/net_smoke.py Builds/NetSmoke/NetSmoke.exe
   ```

It runs one host and two clients, one after the other: client A joins and leaves, then client B
joins. It checks:
- session join
- each player owning a different robot
- both sides agreeing on ownership
- replicated pose accuracy
- client sightings **and robot odometry** reaching the host and being fused
- a leaving player's robot being freed and re-granted to the next player

Close Unity first: the project can't be open twice. The build switches the project to Windows, so
re-open it with Android afterwards.

**Firmware:** compile both robot builds without uploading:

```powershell
cd firmware/robot; pio run
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| `No robot found` from `drive_test.py` | Is the PC on the same subnet as the robot? Check the robot's serial monitor for its IP and use `--ip <ip>`. Allow Python through the Windows firewall. Make sure the router has no client/AP isolation. |
| `Claim refused` / status says *Refused* | Another app owns the robot. Close it, or wait 2 s after it stops sending. Click the left stick to try the next robot. |
| The robot is claimed but won't move | Motors are disabled until you turn the ignition key (**E** in the Editor), and the gear lever must be in **D** or **R**. If the status says **FAILSAFE**, drive commands aren't arriving (Wi‑Fi problem). |
| The Quest app never finds robots | Add the `CHANGE_WIFI_MULTICAST_STATE` permission (step 8.6), check the Quest is on the same Wi‑Fi, or set **Manual Address** on the `RobotDriver`. |
| The Editor finds the simulator but the Quest doesn't | Windows firewall: allow `python.exe` on private networks. Also check that the PC's network profile is *Private*. |
| `epuck_bridge.py --probe` gets no answer | Robot off or out of range, wrong COM port (use the **Outgoing** one), or the selector isn't on the sercom position. The first connection can take a few seconds. |
| Bridge shows `BT DOWN` | Bluetooth link lost: check the robot's battery and distance (~10 m). The robot disappears from the network until the link is back. |
| e-puck drives but the hologram lags or drifts while hidden | **Ticks Per Meter** must be 7764 and **Wheel Base** 0.053 on `RobotTracker → Robots → Odometry`. |
| Status label shows squares or no text | Import TMP Essentials (**Window → TextMeshPro → Import TMP Essential Resources**). |
| Pink materials | **AR Robot Battle → Setup → Apply Quest Project Settings** (assigns the URP asset). |
| Tracking panel says *Waiting for camera* | The camera permission wasn't granted, or setup is incomplete. Tick **Passthrough Camera Access** on OVRManager, run **Fix All**, reinstall, and accept the permission prompt. In the Editor, Quest Link must be active. |
| Camera runs but `tags 0`, even when looking at a tag | Move closer (under about 2 m) and improve the lighting. Make sure the print isn't glossy and the white margin is visible. For range, lower **Quad Decimate** to 1.5 on `PassthroughTagTracker`. If tags *never* decode, toggle **Flip Vertically** on `PassthroughTagTracker`. |
| A tag's outline floats in the wrong place, looks different in each eye, or is orange | The tag isn't lying flat where the tracker expects it. Tags must be **horizontal**: the arena marker flat on the play surface, robot tags on top of the robot at their **Tag Height** above that surface. A tag on an upright screen or wall is detected but projected onto the wrong plane, so it lands at the wrong depth and is rejected. |
| Arena never finishes calibrating | Hold your head still and keep the whole arena marker in view. The console says if the samples are too noisy. |
| Tag outline is orange and the panel says `rejected: size x… (tag not flat …)` | The tag is detected but isn't lying flat at the expected height (e.g. a tag on a screen). Its outline now sits on the real tag in both eyes, but it isn't used for tracking. Lay the tag flat. |
| No main menu after start | Press the left controller's menu button. |
| `Join a game` lists nothing | The other headset must be hosting, and both must be on the same Wi‑Fi subnet with no client isolation. |
| No text panels on the controllers | The TextMeshPro font is missing. Re-run **AR Robot Battle → Quest → 1. Set Up Project + Dev Scene**, which imports TMP Essentials and assigns the font, then rebuild. |
| Robot hologram is offset from the robot, or its outline is orange | **Tag Height** / **Tag Size** on `RobotTracker` don't match the physical robot (check *size err* on the panel), or the tag isn't flat. |
| Hologram points the wrong way | The tag's FRONT arrow must face the robot's front. Otherwise set **Yaw Offset Degrees**. |
| Hologram drifts ahead of or behind the robot while it's hidden | **Ticks Per Meter** is wrong. See [Odometry calibration](docs/TRACKING.md#odometry-calibration). |
| Hologram spins the wrong way while hidden | The IMU is mounted upside down: set `IMU_YAW_SIGN -1` in the firmware. Or turn off **Prefer IMU** to use the encoders. |
| Panel shows `odo -` for your robot | No odometry: the robot has no encoders or IMU, or the `RobotOdometryFeeder` is missing (re-run **Add Tracking To Scene**). |
| Both headsets host (two separate sessions) | They didn't see each other's beacon (UDP 4212). Check they're on the same Wi‑Fi and the router has no client isolation, then restart the second headset. In the Editor, press **J** to join. |
| *Alignment: Marker* instead of *SharedAnchor* | Anchor sharing failed (see the *Alignment* status). Turn on **Enhanced Spatial Services** on both headsets, accept the spatial data prompt, make sure the headsets have internet access, and run **Fix All**. Marker alignment still works; look at the arena marker. |
| *Waiting for the host to grant robot* forever | The other player owns it. Click the left stick to try another robot, or make sure the host is still running. |

## Further documentation

- [docs/GAME_PLAN.md](docs/GAME_PLAN.md): the full plan: game design, tracking, multiplayer, milestones, risks.
- [docs/PROTOCOL.md](docs/PROTOCOL.md): the robot UDP protocol, byte by byte, and the robot's
  safety rules.
- [docs/TRACKING.md](docs/TRACKING.md): the tracking pipeline, coordinate frames, physical setup,
  tuning, and what has been verified so far.
- [docs/MULTIPLAYER.md](docs/MULTIPLAYER.md): session discovery, shared arena anchor, robot
  ownership, pose fusion and replication, testing.
- [docs/UNITY_SETUP.md](docs/UNITY_SETUP.md): Unity setup notes. Step 8 above is the complete
  version.
- [docs/EPUCK.md](docs/EPUCK.md): e-puck setup: pairing, selector, bridge, safety, checks.
- [firmware/robot/README.md](firmware/robot/README.md): firmware for a DIY ESP32 robot (alternative to the e-puck).
