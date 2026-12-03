# Robot tracking (milestones F2 + F4)

How the Quest app finds the physical robots and the arena, fuses camera sightings with the robots'
own odometry, and how to tune it.

## Pipeline

```
PassthroughCameraAccess (left RGB camera, 1280x960 @ 30 fps)
   │  GPU texture + camera pose at exposure time (exact, from Meta's API)
   ▼
AsyncGPUReadback (R8) → grayscale, flipped to y-down             PassthroughTagTracker
   ▼
AprilTag tagStandard41h12, native, worker thread                 AprilTagDetector / AprilTagWorker
   │  id + 4 corner pixels per tag
   ▼
corner pixels → world rays (PassthroughCameraAccess.ViewportPointToRay with the captured pose)
   ▼  TagSighting
intersect the 4 rays with the tag's horizontal plane             TagGeometry.SolveOnHorizontalPlane
   │  tag 0 → arena calibration          tags 1, 2 → robots
   ▼                                      ▼
ArenaFrame (origin, yaw, surface height)   tag → robot centre/heading → arena frame ─┐ camera fix
                                                                                    ▼
robot telemetry (encoders, IMU yaw) → RobotOdometryIntegrator → odometry ──► RobotFusionFilter (EKF)
   (RobotLink, RobotOdometryFeeder)                                                 ▼
                                   RobotTracker.TryGetRobot(id) → TrackedRobotState  →  RobotHologram
```

In multiplayer, every headset sends its camera fixes and the odometry of the robot it drives to the
host, which runs the fusion for all robots ([MULTIPLAYER.md](MULTIPLAYER.md)).

### Why ray–plane instead of full 6-DoF tag pose

Robots drive on a flat play surface (floor, table...) and each tag is taped **flat** at a known height above it. Intersecting the four
corner rays with that plane gives position and heading directly. A full perspective solve on a
small tag is much noisier, especially in distance and tilt. As a bonus, the tag's apparent size on
the plane is a quality check:
- If the measured size doesn't match the printed size, the tag height is wrong, the tag is tilted,
  or the detection is bad, and the sighting is rejected (`maxSizeError`).
- The same relation, `points scale linearly with (cameraY − planeY)`, gives a closed-form estimate
  of the plane height. Arena calibration uses it to *measure* the play surface: each marker sighting is solved
  on a reference plane 1 m below the camera, and the marker's known size gives its true height (exact for a
  flat tag). The median over 30 sightings is the surface. Nothing is assumed about the headset's floor.
  Sightings tilted more than 25° (from the tag's full 3D pose) are rejected, as is a surface less than
  15 cm below the headset.

### Coordinate frames

| Frame | Definition |
|---|---|
| World | Unity world of the headset session. Use a **Floor Level** tracking origin, so y = 0 is roughly the floor. |
| Arena | `ArenaFrame` transform. The origin is the arena marker's centre, on the play surface (`ArenaFrame.SurfaceY`). +Z is the marker's printed top edge ("FRONT" arrow); +X is to its right. Robot poses are `(x, z)` in metres and yaw in degrees, where 0 = +Z and positive is clockwise seen from above. |
| Tag corners | AprilTag order: 0 bottom-left, 1 bottom-right, 2 top-right, 3 top-left of the printed tag. Tag forward = top edge. |

Everything downstream (holograms now, multiplayer and gameplay later) uses arena coordinates. When
the arena is re-anchored, for example with a shared spatial anchor in F3, nothing else changes.

## Physical setup

1. **Print the tags:** [`docs/tags/ARRB_tags_A4.pdf`](tags/ARRB_tags_A4.pdf) (A4; or the single SVGs in
   [`docs/tags/`](tags)). Regenerate with **AR Robot Battle → Tracking → Export Printable Tag Sheet (A4 PDF)**:
   - Print them at **100 % / actual size**.
   - Check the 100 mm ruler on the page and measure the black square: 100 mm for the arena marker,
     40 mm for each e-puck tag. The arena marker is 100 mm because the whole tag is 1.8 × its black
     square, and 120 mm (216 mm overall) wouldn't fit across A4.
   - Use matte paper. Glossy paper and laminate cause glare that kills detection.
2. **Arena marker (tag 0):** tape it flat on the play surface (floor, table...), e.g. in the arena centre. Its FRONT arrow
   defines the arena's forward direction.
3. **Robot tags (1 = Red, 2 = Blue):** glue each on a stiff ~8 × 8 cm card and fix it flat on top of
   its e-puck, centred, with the FRONT arrow pointing to the robot's front.
   - Measure the height of the tag above the play surface and set **Tag Height** for that robot on
     `RobotTracker` (default 0.055 m).
   - If the tag can't be centred, set **Tag Offset**.
4. **Lighting:** an evenly lit room. The passthrough cameras struggle in dim light, where motion
   blur increases.

## Unity setup

1. **OVRManager** (on the Camera Rig):
   - Set **Tracking Origin Type = Floor Level**.
   - Under *Permission Requests On Startup*, tick **Passthrough Camera Access**.
   - Make sure **Passthrough Support** is enabled.
2. Run **Meta → Tools → Project Setup Tool → Fix All**. It adds the
   `horizonos.permission.HEADSET_CAMERA` manifest permission needed by the camera API.
3. **AR Robot Battle → Add Tracking To Scene**. This creates:
   - `PassthroughCameraAccess`: left camera, 1280×960, 30 fps.
   - `Arena`: an `ArenaFrame` that draws the arena bounds once calibrated.
   - `Tracking`: `PassthroughTagTracker` + `RobotTracker`, which draws robot holograms.
   - `TrackingDebugHud`: a text panel on the right controller, plus live tag outlines.
4. Build to the Quest, or press Play over **Quest Link**. The camera API also works over Link,
   which is handy for tuning.

## Using it

1. Start the app and look at the arena marker from where you'll stand. Keep your head fairly still
   for about a second; the HUD shows `calibrating n/30`. When it's done, the arena bounds and a
   forward arrow appear on the play surface.
2. Look at a robot: a ring and heading arrow in the robot's colour appear around it and follow it
   as you drive. The HUD shows its arena position, yaw, speed and size error.
3. To **recalibrate**, click the **right thumbstick** (or press **C** in the Editor).

Tag outlines in the HUD view are **green** when a sighting is accepted and **orange** when it is
rejected by the quality gates (size/squareness).

Hologram appearance:

| Hologram | HUD state | Meaning |
|---|---|---|
| Solid | `camera` | Seen by a camera in the last 0.3 s. |
| **Translucent** | `odometry` | No camera sees it, so the robot's own odometry is carrying it (occlusion). This lasts up to 6 s, or until the uncertainty passes 15 cm. |
| **Grey** | `lost` | No fresh fix or odometry. |

## Sensor fusion (F4)

`RobotFusionFilter` is an extended Kalman filter on the robot's arena pose (x, z, yaw):

- **Prediction comes from odometry.** The robot's telemetry gives wheel-encoder ticks and an
  integrated gyro heading. `RobotOdometryIntegrator` turns them into distance driven and heading
  change on this device's clock:
  - It syncs the robot clock to this device using the least-delayed packet.
  - It handles int32 encoder wrap, yaw wrap at ±180°, duplicate packets and robot reboots. A reboot
    starts a new *epoch*, so receivers re-baseline instead of seeing a jump.
  - Heading comes from the gyro when available (more reliable than encoders, which suffer wheel
    slip), otherwise from the encoder difference.
- **Correction comes from camera fixes, from any headset.** Fixes arrive 50–150 ms after capture,
  and with two headsets not even in order. The filter keeps a 1.5 s log of events. A fix older than
  the newest event rewinds to the start of the window and replays everything in capture order, so
  each measurement is applied exactly when it was taken.
- **Robustness:**
  - Fixes are gated by Mahalanobis distance. Three consecutive outliers (e.g. a robot picked up and
    moved by hand) re-initialise the filter on the new position.
  - Robots without odometry still work: the filter then follows the camera with a fix-derived
    velocity.

Measured in the EditMode tests (simulated robot on a 0.4 m circle at 0.3 m/s, 3 % encoder scale
error, gyro noise, fixes arriving 70 ms late):

| Scenario | Position error |
|---|---|
| Odometry + camera fixes | 0.84 cm mean, 1.48 cm max |
| Camera only | 1.30 cm mean |
| After 2 s with no camera view | 3.0 cm with fusion, vs 51.6 cm camera-only |
| Back in view | 1.2 cm again |

### Odometry calibration

Set these per robot on `RobotTracker → Robots → Odometry`:

| Setting | Default | How to get it |
|---|---|---|
| Ticks Per Meter | **7764** (e-puck) | Steps per wheel revolution ÷ (π × wheel diameter): e-puck 1000 / (π × 0.041) ≈ 7764. (DIY robot: N20 with a 7‑pulse encoder and 1:100 gearbox on 34 mm wheels ≈ 6550.) |
| Wheel Base | **0.053 m** (e-puck) | Distance between the wheel contact points. Used for heading when there's no gyro, which is always the case on the e-puck v1. Its steppers barely slip, so the heading is good. |
| Prefer IMU | on | Use the gyro for heading when the robot reports one. |

A wrong *Ticks Per Meter* shows up as the hologram running ahead of or behind the robot during
occlusion. The camera corrects it as soon as the robot is visible again.

## Tuning

| Setting | Where | Effect |
|---|---|---|
| Quad Decimate | `PassthroughTagTracker → Detector` | 2 = fast (default). Set to 1–1.5 for longer range at more CPU cost. |
| Min Decision Margin / Max Hamming | same | Raise the margin or lower Hamming to cut false positives. |
| Tag Height / Tag Size / Tag Offset | `RobotTracker → Robots` | Must match the physical robot. A wrong height shows up as a large *size err* on the HUD. |
| Max Size Error / Max Squareness | `RobotTracker` | Quality gates. Loosen them if good sightings are rejected (orange outlines). |
| Max Dead Reckon Seconds | `RobotTracker` | How long odometry alone may carry an unseen robot (default 6 s). |
| Odometry | `RobotTracker → Robots` | Ticks per metre, wheel base, IMU. See [Odometry calibration](#odometry-calibration). |
| Samples Needed / Max Position / Yaw Spread | `ArenaFrame` | Calibration strictness. |
| Default Surface Y | `ArenaFrame` | Surface height before any arena is set (the headset floor). Only a starting guess. |
| Max Marker Tilt | `RobotTracker` | Arena-marker sightings tilted more than this are rejected (25°). |

## Verified so far

- EditMode tests (run them in the Test Runner) cover:
  - the ray–plane math
  - the surface-height estimate
  - arena calibration
  - the fusion filter: odometry + delayed fixes, occlusion, out-of-order fixes from two headsets,
    hand-moved robots, camera-only robots
  - odometry conversion: reboots, encoder/yaw wrap, clock sync
  - the native detector's corner order
  - **end-to-end:** tags rendered into a synthetic 1280×960 camera image 1.6–1.9 m away are
    detected, and their poses are recovered within 5 mm and 2°.
- **Not yet verified on a headset:**
  - real detection range and frame rate on the Quest 3 CPU
  - camera readback orientation (`flipVertically`)
  - latency
  - real robot odometry: encoder scale, gyro sign and bias

  Check these first using the debug HUD.
