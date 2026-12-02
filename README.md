# AR Robot Battle

A mixed-reality robot battle for **Meta Quest 3**. Two players stand around a real arena, each
wearing a Quest 3, and drive a real **ESP32/Arduino robot** with their Touch controllers. Through
passthrough they see the same virtual game layered on the physical arena. In the planned game,
coins spawn on the floor and after 2 minutes the robot with the most coins wins.

> **Status: technical foundation, code complete (F0–F4).** It covers connecting to the robots,
> driving them from the Quest, tracking them with the passthrough camera, fusing that with the
> robots' own odometry, and colocated two-headset multiplayer. None of it has run on real headsets
> or robots yet. The game itself comes next. See the [milestones](#project-status).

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
  5. [Build the robots](#5-build-the-robots)
  6. [Flash the firmware](#6-flash-the-firmware)
  7. [Bench-test each robot from the PC](#7-bench-test-each-robot-from-the-pc)
  8. [Set up the Unity project](#8-set-up-the-unity-project)
  9. [Create the dev scene](#9-create-the-dev-scene)
  10. [Test in the Unity Editor](#10-test-in-the-unity-editor)
  11. [Build and run on the Quest 3](#11-build-and-run-on-the-quest-3)
  12. [Set up robot tracking](#12-set-up-robot-tracking)
  13. [Play with two headsets](#13-play-with-two-headsets)
- [Controls](#controls)
- [Running the tests](#running-the-tests)
- [Troubleshooting](#troubleshooting)
- [Further documentation](#further-documentation)

---

## How it works

```
        Quest 3 (one per player)                                  Robot (ESP32 + TB6612)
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

- **Connection:** robots join the arena Wi‑Fi and broadcast a beacon once a second. The Quest app
  finds them, **claims** one with a random per-launch token, then streams drive commands at 50 Hz
  straight to its robot. The robot sends telemetry back (motor outputs, encoders, battery, state).
  The full byte format is in [docs/PROTOCOL.md](docs/PROTOCOL.md).
- **Safety is built into the robot:**
  - The motors only turn while the robot is claimed, enabled, and receiving fresh drive commands.
  - If drive commands stop for 250 ms, the motors stop.
  - If the enable heartbeat stops for 1 s, the robot disables itself.
  - If its owner goes silent for 2 s, the robot frees itself for someone else to claim.
  - Any device can send a broadcast **E‑STOP**.
- **Driving:** the Quest controllers are read with Unity's Input System, with a dead zone, an
  exponential curve and haptic feedback. The robot mixes throttle and steering into left/right
  wheel speeds.
- **Tracking:** each robot carries a printed AprilTag on top, and the arena has one on the floor.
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
  - **Shared arena:** the host anchors the arena at the floor marker with a Meta **shared spatial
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
│  ├─ Robots/                    RobotProtocol, RobotDiscovery, RobotLink, RobotDriver, RobotStatusHud
│  ├─ Tracking/                  PassthroughTagTracker, AprilTagDetector, TagGeometry, ArenaFrame,
│  │                             RobotTracker, RobotFusionFilter, RobotOdometry(Feeder),
│  │                             RobotHologram, TrackingDebugHud
│  ├─ Networking/                ArenaSession, SessionDiscovery, NetworkedRobot, NetSessionState,
│  │                             ArenaAnchorSync
│  ├─ Editor/                    project setup, "Add Robot Driver" / "Add Tracking" / "Add Multiplayer"
│  │                             menus, tag export, net smoke-test build
│  └─ Tests/                     EditMode tests (protocol, simulator, tracking, networking) and
│                                NetSmoke (headless two-process multiplayer test scene)
├─ Packages/, ProjectSettings/   Unity 6000.3.29f1, URP, Meta XR SDK 209 (Core + MRUK), OpenXR,
│                                Input System, NGO, AprilTag (jp.keijiro.apriltag)
├─ firmware/robot/               PlatformIO project for the ESP32 robots
├─ tools/
│  ├─ arrb/                      Python protocol, robot simulator, client
│  ├─ robot_sim.py               run 1–2 simulated robots on the PC
│  ├─ drive_test.py              drive a robot from the PC keyboard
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
| [Python](https://www.python.org/downloads/) | 3.9+ (standard library only, incl. tkinter) | Simulator, drive tool, tests |
| [PlatformIO](https://platformio.org/install) | VS Code extension or `pip install platformio` | Building and flashing the firmware |
| [Meta Horizon app](https://www.meta.com/help/quest/articles/headsets-and-accessories/meta-quest-app/) (phone) | — | Turning on Developer Mode on the headset |
| Git | — | Getting the code |

**Hardware**

| Item | Qty | Notes |
|---|---|---|
| Meta Quest 3 (or 3S) + Touch controllers | 1–2 | One per player. Developer Mode on. |
| USB‑C cable | 1 | PC ↔ Quest for building, PC ↔ ESP32 for flashing |
| Wi‑Fi router | 1 | **Dedicated** to the arena (see step 3) |
| Arduino Nano ESP32 (or ESP32 DevKit) | 1 per robot | |
| TB6612FNG motor driver | 1 per robot | |
| N20 gear motors **with encoders** + wheels, caster | 2 per robot | Encoders are optional, but needed later for tracking fusion |
| Battery: 2S LiPo or 2×18650 (+ holder) | 1 per robot | Plus a resistor divider (e.g. 100k/100k) for battery sensing (optional) |
| Chassis with a flat top plate | 1 per robot | The tracking marker goes on top (F2) |

### 2. Get the code

```powershell
git clone <this repository's URL>
```

```powershell
cd AR_Robot_Battle
```

### 3. Set up the network

All devices talk over UDP on one local network: both Quests, both robots, and the PC while you are
developing.

- Use a **dedicated router**. School, office and venue Wi‑Fi usually blocks device-to-device
  traffic ("client isolation"), and then nothing works.
- The ESP32 only supports **2.4 GHz**. Make sure the router has a 2.4 GHz network; the Quests can
  use 5 GHz on the same router.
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
and "Blue" with id 2 on port 4212.

### 5. Build the robots

Wire each robot as below for the **Arduino Nano ESP32**. The pins are defined in
[firmware/robot/include/config.h](firmware/robot/include/config.h), which also has a pin map for a
generic ESP32 DevKit.

| TB6612 / sensor | Nano ESP32 |
|---|---|
| PWMA / AIN1 / AIN2 (left motor) | D5 / D6 / D7 |
| PWMB / BIN1 / BIN2 (right motor) | D10 / D8 / D9 |
| STBY | D4 |
| Left encoder A / B | D2 / D3 |
| Right encoder A / B | D11 / D12 |
| Battery divider midpoint | A0 |
| TB6612 VM | Battery + |
| TB6612 VCC | 3V3 |
| GND | Common ground: battery, ESP32 and driver |

Power the ESP32 from the battery through a regulator or its VIN pin, within the board's rated
input voltage. If you don't fit encoders or a battery divider, set `ENC_*` or `BATTERY_PIN` to `-1`
in `config.h`.

The onboard RGB LED shows the robot's state:

| LED | Meaning |
|---|---|
| Fast white blink | No Wi‑Fi |
| Slow blink in robot colour | Connected, free to claim |
| Short pulse every second | Claimed, motors disabled |
| Solid | Enabled and driving |

### 6. Flash the firmware

1. Create the Wi‑Fi secrets file. It is git-ignored, so it never gets committed:

   ```powershell
   copy firmware\robot\include\secrets.h.example firmware\robot\include\secrets.h
   ```

   Edit `secrets.h` and set `WIFI_SSID` and `WIFI_PASSWORD` for the arena router's 2.4 GHz network.

2. Plug in the first robot over USB and flash it as **Red** (robot id 1):

   ```powershell
   cd firmware/robot
   ```

   ```powershell
   pio run -e red -t upload
   ```

3. Plug in the second robot and flash it as **Blue** (robot id 2):

   ```powershell
   pio run -e blue -t upload
   ```

4. Check the serial output. The robot prints its IP address once it joins the Wi‑Fi:

   ```powershell
   pio device monitor -b 115200
   ```

If you're using a generic ESP32 DevKit, change `board = arduino_nano_esp32` to `board = esp32dev`
in [platformio.ini](firmware/robot/platformio.ini).

### 7. Bench-test each robot from the PC

Put the robot **on a stand with its wheels off the ground**, then:

```powershell
python tools/drive_test.py --robot 1
```

1. **Discovery:** the tool should print `Found robot 1 'Red' at <ip>` and claim it. The LED
   switches to a short pulse.
   - If the robot isn't found, connect to its IP directly with
     `python tools/drive_test.py --ip <robot-ip> --robot 1`.
2. **Direction:** press **E**, then **W**. Both wheels should turn forward.
   - If a wheel spins backwards, set `INVERT_LEFT` or `INVERT_RIGHT` to `1` in `config.h` and
     re-flash.
3. **Steering:** **D** should turn right and **A** left.
4. **Encoders:** while driving forward, the `enc L/R` telemetry values should count up. If one
   counts down, set `INVERT_ENC_L` or `INVERT_ENC_R`.
5. **Dead band:** if the wheels don't move at low speeds, raise `MOTOR_MIN_DUTY` (try 60).
6. **Failsafe:** close the window while driving. The wheels must stop within about a quarter of a
   second.
7. **E‑STOP:** press **Space** while driving. All robots must stop.

Repeat with `--robot 2` for the blue robot.

### 8. Set up the Unity project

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
   | **Scheme** | `Triggers` (default) or `Arcade` |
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
6. Press **A** to enable the motors and drive with the triggers.

For two players, install the same build on both headsets. Each player claims a different robot:
the first free one by default, or click the left stick to switch.

> Without the multiplayer setup in step 13, each player drives their own robot independently.

### 12. Set up robot tracking

The headset finds the robots by looking for printed **AprilTag** markers through its passthrough
camera. Design and tuning details are in [docs/TRACKING.md](docs/TRACKING.md).

1. **Print the tags** in [docs/tags/](docs/tags):

   | File | Tag | Black square |
   |---|---|---|
   | `tag0_120mm.svg` | Arena marker | 120 mm |
   | `tag1_70mm.svg` | Robot 1 (Red) | 70 mm |
   | `tag2_70mm.svg` | Robot 2 (Blue) | 70 mm |

   - Open each file in a browser and print at **100 % / actual size** on **matte** paper. Check
     the 100 mm ruler on the page, then measure the black square.
   - To change the sizes, edit `DefaultTags` in `Assets/Game/Editor/TrackingMenu.cs`, then run
     **AR Robot Battle → Tracking → Export Printable Tags (SVG)**. Also update the sizes on
     `RobotTracker`.
2. **Mount them:**
   - **Arena marker:** tape it **flat on the floor** of the arena, e.g. in the centre. Its FRONT
     arrow becomes the arena's forward direction.
   - **Robot tags:** tape each one **flat on top of its robot**, centred, with the FRONT arrow
     pointing to the robot's front. Leave the white margin visible.
   - Measure each robot tag's **height above the floor**. You'll enter it in step 4.
3. **OVRManager** (on the Camera Rig object in your dev scene):
   - Set **Tracking Origin Type = Floor Level**.
   - Under *Permission Requests On Startup*, tick **Passthrough Camera Access**.
   - Then run **Meta → Tools → Project Setup Tool → Fix All** again. It adds the
     `horizonos.permission.HEADSET_CAMERA` permission.
4. **AR Robot Battle → Add Tracking To Scene**. This adds:
   - the passthrough camera component (left camera, 1280×960, 30 fps)
   - an `Arena` object
   - a `Tracking` object (tag detector + robot tracker)
   - a debug text panel on the right controller

   On **Tracking → RobotTracker → Robots**, for each robot:
   - set **Tag Height** to the height you measured;
   - set **Odometry → Ticks Per Meter** to your encoder's counts per metre of travel. See
     [Odometry calibration](docs/TRACKING.md#odometry-calibration).

   `Tracking` also gets a `RobotOdometryFeeder`, which passes your robot's encoder and gyro
   telemetry to the tracker. Older scenes: run the menu item again to add it.
5. **Build and run** (or press Play over Quest Link; the camera API works over Link too). Allow
   the camera permission when the headset asks.
6. **Calibrate the arena:**
   1. Stand where you'll play, look at the arena marker and hold still for about a second. The
      debug panel shows `calibrating n/30`.
   2. When it's done, the arena outline and a forward arrow appear on the floor.
   3. To recalibrate, click the **right thumbstick** (or press **C** in the Editor).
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
   - `NetworkManager` + `ArenaSession` (auto host/join over the LAN)
   - `NetSession` (session state + shared arena anchor)
   - `NetRobot_1` and `NetRobot_2`
   - Meta anchor-sharing support (enabled in the project config)
   - the scene, added to the build list
2. **Save the scene**, run **Meta → Tools → Project Setup Tool → Fix All**, then build and install
   the **same build on both headsets**.
3. On **each headset**, turn on **Settings → Privacy & Safety → Device Permissions → Enhanced
   Spatial Services**. Anchor sharing needs it. Put both headsets on the **same Wi‑Fi as the
   robots**.
4. **Start the first headset.** After about 3 s without finding a session it becomes the **host**.
   Look at the arena marker to calibrate. The debug panel shows `Session: Hosting`, then `arena
   anchor shared`.
5. **Start the second headset.** It joins automatically (`Session: Connected to host`), loads the
   shared anchor (`Alignment: SharedAnchor`), and the arena outline appears in the same place as on
   the host.
   - If the anchor can't be loaded, it falls back to calibrating from the arena marker (`Alignment:
     Marker`). Look at the marker.
   - The *marker check* line should stay within a couple of centimetres.
6. **Robots:** each player is **granted a different robot by the host**. A robot another player
   owns is skipped. Press **A** to enable yours. Both players see both robots' holograms; when you
   can't see a robot yourself, the host's pose is shown.

---

## Controls

| Quest 3 | Keyboard / gamepad | Action |
|---|---|---|
| Right trigger | W / ↑ / right trigger | Forward |
| Left trigger | S / ↓ / left trigger | Reverse |
| Left thumbstick X | A / D / ← / → / left stick | Steer |
| **A** or **X** | E / gamepad South | Enable / disable motors |
| **B** or **Y** | Space / gamepad East | **E‑STOP every robot** |
| Left thumbstick click | Tab / Select | Release and switch to the next robot |
| Right thumbstick click | C | Recalibrate the arena (look at the arena marker) |
| — | H / J / L (Editor) | Multiplayer: host / join / leave the session |

- **Arcade** scheme (set in the inspector): left stick Y is throttle and right stick X is steering.
- Taking the headset off or opening the system menu disables the robot. Press **A** again to
  re-enable it.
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
| The robot's LED blinks white fast | It's not on Wi‑Fi: check `secrets.h`, that the network is 2.4 GHz, and the signal strength. |
| `Claim refused` / status says *Refused* | Another app owns the robot. Close it, or wait 2 s after it stops sending. Click the left stick to try the next robot. |
| The robot is claimed but won't move | Motors are disabled until you press **A** / **E**. If the status says **FAILSAFE**, drive commands aren't arriving (Wi‑Fi problem). |
| The Quest app never finds robots | Add the `CHANGE_WIFI_MULTICAST_STATE` permission (step 8.6), check the Quest is on the same Wi‑Fi, or set **Manual Address** on the `RobotDriver`. |
| The Editor finds the simulator but the Quest doesn't | Windows firewall: allow `python.exe` on private networks. Also check that the PC's network profile is *Private*. |
| Wheel spins the wrong way or steering is mirrored | `INVERT_LEFT` / `INVERT_RIGHT` in `config.h`, then re-flash. |
| Robot only moves at high speeds | Raise `MOTOR_MIN_DUTY` in `config.h`. |
| Brown-outs or resets when the motors start | Use a battery that can supply the current, add a capacitor across VM/GND, and keep the ESP32 on a regulated supply. |
| Status label shows squares or no text | Import TMP Essentials (**Window → TextMeshPro → Import TMP Essential Resources**). |
| Pink materials | **AR Robot Battle → Setup → Apply Quest Project Settings** (assigns the URP asset). |
| Tracking panel says *Waiting for camera* | The camera permission wasn't granted, or setup is incomplete. Tick **Passthrough Camera Access** on OVRManager, run **Fix All**, reinstall, and accept the permission prompt. In the Editor, Quest Link must be active. |
| Camera runs but `tags 0`, even when looking at a tag | Move closer (under about 2 m) and improve the lighting. Make sure the print isn't glossy and the white margin is visible. For range, lower **Quad Decimate** to 1.5 on `PassthroughTagTracker`. If tags *never* decode, toggle **Flip Vertically** on `PassthroughTagTracker`. |
| Arena never finishes calibrating | Hold your head still and keep the whole arena marker in view. The console says if the samples are too noisy. |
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
- [firmware/robot/README.md](firmware/robot/README.md): firmware wiring and bring-up checklist.
