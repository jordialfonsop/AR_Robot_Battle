# Robot tracking (milestone F2)

How the Quest app finds the physical robots and the arena, and how to tune it.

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
ArenaFrame (origin, yaw, floor height)   tag → robot centre/heading → arena frame → PoseFilter2D
                                          ▼
                                   RobotTracker.TryGetRobot(id) → TrackedRobotState  →  RobotHologram
```

### Why ray–plane instead of full 6-DoF tag pose

Robots drive on the floor and each tag is taped **flat** at a known height. Intersecting the four
corner rays with that plane gives position and heading directly. A full perspective solve on a
small tag is much noisier, especially in distance and tilt. As a bonus, the tag's apparent size on
the plane is a quality check:
- If the measured size doesn't match the printed size, the tag height is wrong, the tag is tilted,
  or the detection is bad, and the sighting is rejected (`maxSizeError`).
- The same relation, `points scale linearly with (cameraY − planeY)`, gives a closed-form estimate
  of the plane height. Arena calibration uses it to correct the floor height.

### Coordinate frames

| Frame | Definition |
|---|---|
| World | Unity world of the headset session. Use a **Floor Level** tracking origin, so y = 0 is roughly the floor. |
| Arena | `ArenaFrame` transform. The origin is the arena marker's centre, on the floor. +Z is the marker's printed top edge ("FRONT" arrow); +X is to its right. Robot poses are `(x, z)` in metres and yaw in degrees, where 0 = +Z and positive is clockwise seen from above. |
| Tag corners | AprilTag order: 0 bottom-left, 1 bottom-right, 2 top-right, 3 top-left of the printed tag. Tag forward = top edge. |

Everything downstream (holograms now, multiplayer and gameplay later) uses arena coordinates. When
the arena is re-anchored, for example with a shared spatial anchor in F3, nothing else changes.

## Physical setup

1. **Print the tags** in [`docs/tags/`](tags), or regenerate them with **AR Robot Battle → Tracking
   → Export Printable Tags (SVG)**:
   - Print them at **100 % / actual size**.
   - Check the 100 mm ruler on the page and measure the black square: 120 mm for the arena marker,
     70 mm for each robot tag.
   - Use matte paper. Glossy paper and laminate cause glare that kills detection.
2. **Arena marker (tag 0):** tape it flat on the floor, e.g. in the arena centre. Its FRONT arrow
   defines the arena's forward direction.
3. **Robot tags (1 = Red, 2 = Blue):** tape each one flat on top of its robot, centred, with the
   FRONT arrow pointing to the robot's front.
   - Measure the height of the tag above the floor and set **Tag Height** for that robot on
     `RobotTracker` (default 0.08 m).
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
   forward arrow appear on the floor.
2. Look at a robot: a ring and heading arrow in the robot's colour appear around it and follow it
   as you drive. The HUD shows its arena position, yaw, speed and size error.
3. To **recalibrate**, click the **right thumbstick** (or press **C** in the Editor).

Tag outlines in the HUD view are **green** when a sighting is accepted and **orange** when it is
rejected by the quality gates (size/squareness). A hologram turns **grey** when its robot hasn't
been seen for 0.5 s.

## Tuning

| Setting | Where | Effect |
|---|---|---|
| Quad Decimate | `PassthroughTagTracker → Detector` | 2 = fast (default). Set to 1–1.5 for longer range at more CPU cost. |
| Min Decision Margin / Max Hamming | same | Raise the margin or lower Hamming to cut false positives. |
| Tag Height / Tag Size / Tag Offset | `RobotTracker → Robots` | Must match the physical robot. A wrong height shows up as a large *size err* on the HUD. |
| Max Size Error / Max Squareness | `RobotTracker` | Quality gates. Loosen them if good sightings are rejected (orange outlines). |
| Lost After Seconds | `RobotTracker` | When a robot counts as lost. |
| Samples Needed / Max Position / Yaw Spread | `ArenaFrame` | Calibration strictness. |
| Assumed Floor Y / Max Floor Correction | `ArenaFrame` | Starting floor height and how far calibration may correct it. |

## Verified so far

- EditMode tests (run them in the Test Runner) cover:
  - the ray–plane math
  - the floor-height estimate
  - the filter
  - arena calibration
  - the native detector's corner order
  - **end-to-end:** tags rendered into a synthetic 1280×960 camera image 1.6–1.9 m away are
    detected, and their poses are recovered within 5 mm and 2°.
- **Not yet verified on a headset:**
  - real detection range and frame rate on the Quest 3 CPU
  - camera readback orientation (`flipVertically`)
  - latency

  Check these first using the debug HUD.

## Next (F4)

The current filter only uses camera sightings. F4 fuses wheel odometry and IMU yaw from robot
telemetry, plus sightings from both headsets, so tracking survives occlusion.
