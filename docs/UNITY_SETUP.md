# Unity project setup (Quest 3)

The Unity project lives at the repo root (Unity **6000.3.29f1**, URP, Meta XR SDK 209, OpenXR,
Unity OpenXR: Meta 2.5.1 (for the Depth API), Input System, Netcode for GameObjects).

`AR Robot Battle → Quest → 1. Set Up Project + Dev Scene` does all of the settings below in one go, including
the Depth API (real-world occlusion):
- OpenXR features **Meta Quest: Occlusion**, **Meta Quest: Session** and **Composition Layers Support**
- Scene support **Required** (`USE_SCENE` permission), requested at startup
- Quest 3 / 3S target devices
- an `EnvironmentDepthManager` + `RealWorldOcclusion` on the camera rig

The manual steps are kept here for reference.

## 1. First open

1. Open the repo folder in Unity Hub with **6000.3.29f1**, Android build target.
2. If settings weren't applied yet: **AR Robot Battle → Setup → Apply Quest Project Settings**
   (URP asset, IL2CPP/ARM64, Vulkan, Linear, min API 32, Internet permission, Input System = Both).
   Restart the Editor if it asks (input handling change).
3. **Edit → Project Settings → XR Plug-in Management → Android**: tick **OpenXR**, then under
   OpenXR enable the **Meta Quest** feature group (Meta Quest Support, Meta Quest Touch Plus
   controller profile).
4. **Meta → Tools → Project Setup Tool → Fix All** (Android tab), until it's clean.
5. When TextMeshPro asks, **Import TMP Essentials**.

### Android manifest: broadcast discovery

Robot discovery uses UDP broadcast. Android drops broadcast packets unless the app holds a Wi‑Fi
multicast lock, which needs a permission:

1. **Meta → Tools → Update AndroidManifest.xml** (creates `Assets/Plugins/Android/AndroidManifest.xml`).
2. Add inside `<manifest>`:

   ```xml
   <uses-permission android:name="android.permission.CHANGE_WIFI_MULTICAST_STATE" />
   ```

If discovery still fails on a given network, set **Manual Address** on the `RobotDriver` to the
robot's IP (printed on its serial monitor) — that skips discovery entirely.

## 2. Dev scene (milestone F1)

1. New scene. Add Meta **Building Blocks**: **Camera Rig** and **Passthrough**.
2. **AR Robot Battle → Add Robot Driver To Scene**. This adds a `RobotDriver` and a status label
   (on the left controller if the rig is in the scene).
3. Build & Run to the Quest, or press Play in the Editor (see below).

### Controls

| Quest 3 | Keyboard (Editor) | Action |
|---|---|---|
| Right trigger | W / ↑ | Forward |
| Left trigger | S / ↓ | Reverse |
| Left stick X | A / D, ← / → | Steer |
| A or X | E | Enable / disable motors |
| B or Y | Space | **E‑STOP all robots** |
| Left stick click | Tab | Release and switch to the next robot |

The **Arcade** scheme (inspector) uses left stick Y for throttle and right stick X for steering.
Taking the headset off or opening the system menu disables the robot.

## 3. Testing without a robot

```
python tools/robot_sim.py --robots 2
```

Press Play in the Editor: the driver discovers the simulated robot, claims it, and the keyboard
drives it (the simulator prints motor outputs and pose). It works on the Quest too, as long as the
PC and headset are on the same Wi‑Fi (allow Python through the Windows firewall for UDP).

### Automated tests

- Python: `python -m unittest discover -s tools/tests -v`
- Unity EditMode (**Window → General → Test Runner**): protocol tests always run; the simulator
  end-to-end tests run when `ARRB_SIM_PORT` / `ARRB_SIM_BEACON_PORT` are set and
  `python tools/robot_sim.py --port 47210 --beacon-port 47211 --local-only` is running.
