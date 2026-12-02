# Colocated multiplayer (milestone F3)

Two (or more) Quest 3 headsets in the same room share one session. They agree on where the arena
is, agree on who drives which robot, and see each robot in the same physical place.

## Overview

```
          Host headset                                           Client headset
 ┌───────────────────────────────┐   LAN beacon (UDP 4212)  ┌───────────────────────────────┐
 │ ArenaSession  ── advertise ───┼─────────────────────────►│ ArenaSession  (auto-join)     │
 │ NetworkManager (host) ◄───────┼──── Netcode (UDP 7777) ──┼─► NetworkManager (client)     │
 │                               │                          │                               │
 │ ArenaAnchorSync               │  anchor UUID + group     │ ArenaAnchorSync               │
 │  marker → spatial anchor ─────┼── (Meta cloud share) ───►│  load + localize → ArenaFrame │
 │                               │                          │                               │
 │ NetworkedRobot × N            │  Owner / MotorsAllowed   │ RobotDriver waits for a grant │
 │  ownership (host decides) ◄───┼── Request / Release RPC ─┤  (IRobotClaimGate)            │
 │  RobotTracker (fusion) ◄──────┼── camera observations ───┤  RobotTracker.Observed        │
 │  fused pose ──────────────────┼── Pose NetworkVariable ─►│  hologram (own sighting first,│
 │                               │                          │  host pose otherwise)         │
 └───────────────────────────────┘                          └───────────────────────────────┘
        both headsets + both robots on the same Wi-Fi
```

### Finding each other: `ArenaSession`

- **Auto role** (default): listen for a session beacon for 3 s. Join the first one found;
  otherwise become the host and start broadcasting `ARRBSESSION|1|<name>|7777|<players>` on UDP
  4212.
- The first headset to start therefore hosts, and the others join. If the host disappears, clients
  go back to looking for a session.
- This uses the same Wi‑Fi as the robots, so there are no platform services, accounts or internet
  requirements for the session itself.
- In the Editor: **H** = host, **J** = join, **L** = leave. You can also set *Role* to
  Host/Client/Offline in the inspector.

### Shared arena frame: `ArenaAnchorSync`

Every headset has its own tracking origin, so the arena must be expressed in a frame they share.

1. **Host:** once its `ArenaFrame` is calibrated from the floor marker, it creates an
   `OVRSpatialAnchor` at the arena origin, saves it, and **shares it to a random group UUID** (Meta
   group-based sharing; no Meta user IDs needed). It then publishes the group and anchor UUIDs
   through a NetworkVariable. The host's arena follows the anchor from then on.
2. **Client:** loads the shared anchors for that group, localizes the arena anchor and makes its
   `ArenaFrame` follow it.
3. **Fallback:** until the anchor arrives, or if anything fails (no network, Editor without a
   headset, anchor not found), each headset calibrates from the **floor marker** itself. Because
   the marker is the same physical object, that also gives a shared frame. It just needs a look at
   the marker, and it doesn't correct drift.
4. **Verification:** whenever a headset sees the marker after calibration, the debug panel shows a
   *marker check*: where the marker lands in the current arena frame. It should be within a couple
   of centimetres of zero.

The debug panel's *Alignment* line shows `SharedAnchor`, `Marker` or `None`, plus the anchor status.

### Who drives which robot: `NetworkedRobot` + `IRobotClaimGate`

- Each robot has an in-scene `NetworkedRobot` with a host-authoritative `Owner`.
- In a session, `RobotDriver` asks the host before claiming a robot (`Request` RPC). It only
  connects once granted, and skips robots other players own.
- If ownership is revoked, it releases the robot. When a player leaves, the host frees their robots.
- The host can also set `MotorsAllowed` and `SpeedCapPct` per robot (for game phases later).
  Drivers enforce them locally.
- Offline (no session) `RobotDriver` behaves exactly as before. The robot firmware's own
  claim/lease still guarantees a single owner at the robot level.

### Robot poses

- Each headset runs its own `PassthroughTagTracker` + `RobotTracker`.
- **Clients** send every accepted robot sighting to the host (`SubmitObservationRpc`, unreliable,
  in arena coordinates, timestamped in Netcode server time).
- **Odometry:** the player driving a robot also forwards that robot's odometry to the host
  (`SubmitOdometryRpc`).
  - It's sent as *cumulative* distance and heading, so a dropped unreliable packet loses nothing:
    the host differences consecutive samples.
  - An epoch number changes when the totals restart (robot reboot, a new owner), so the host
    re-baselines instead of seeing a jump.
- The **host** runs one fusion filter per robot ([TRACKING.md](TRACKING.md#sensor-fusion-f4)),
  combining every headset's camera fixes with the robot's odometry. It publishes the result at
  20 Hz in `NetworkedRobot.Pose`, including the tracking mode (camera / odometry / lost) and the
  uncertainty.
- **Hologram source:** a headset uses its own sighting when it currently sees the robot, so the
  overlay stays glued to it with no network lag. Otherwise it uses the host's pose, predicted
  forward to now. `TrackedRobotState.FromRemote` says which one is in use.

## Setup

1. In the dev scene, after **Add Tracking To Scene**, run **AR Robot Battle → Add Multiplayer To
   Scene**. This:
   - adds `NetworkManager` + `UnityTransport` + `ArenaSession`
   - adds `NetSession` (session state + `ArenaAnchorSync`)
   - adds `NetRobot_1` and `NetRobot_2`
   - enables Anchor Support and Shared Spatial Anchors in the OVR project config (manifest
     permissions)
   - adds the scene to the build list
2. **Save the scene.** Netcode needs the in-scene objects' IDs, which are generated on save. Every
   headset must run the same build.
3. **Headsets:**
   - Turn on **Settings → Privacy & Safety → Device Permissions → Enhanced Spatial Services** on
     each headset (needed for anchor sharing).
   - Accept the spatial data permission prompt.
   - All headsets must be on the same Wi‑Fi as the robots.
4. Start the app on the first headset. It becomes host after about 3 s. Look at the arena marker
   to calibrate.
5. Start the app on the second headset. It joins, loads the shared anchor and shows *Alignment:
   SharedAnchor*. Each player is granted a different robot.

## Testing without headsets

- **Two players in the Editor:** **Window → Multiplayer → Multiplayer Play Mode** (package
  included).
  1. Enable one virtual player.
  2. Press Play: the main Editor hosts and the virtual player joins.
  3. Run `python tools/robot_sim.py --robots 2` so each player can claim a simulated robot.
  - There's no camera in the Editor, so arena alignment stays *None* and only the session and
    robot ownership can be exercised.
- **Automated two-process test:** a headless Windows build of a test scene, run as host + client
  with two simulated robots:

  ```powershell
  & "C:\Program Files\Unity\Hub\Editor\6000.3.29f1\Editor\Unity.exe" -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod ARRB.EditorTools.NetSmokeBuild.Build -arrbBuildDir Builds/NetSmoke
  ```

  ```powershell
  python tools/net_smoke.py Builds/NetSmoke/NetSmoke.exe
  ```

  It runs one host and two clients, one after the other: client A joins and leaves, then client B
  joins as a replacement. Steps are driven by events, not fixed delays. It checks all of the
  following:
  - session join
  - each player owning a different robot (granted by the host)
  - both sides agreeing on ownership
  - replicated pose accuracy
  - client sightings and robot odometry reaching the host and being fused
  - a leaving player's robot being freed and re-granted to the next player
  - robots being freed again when the last client leaves

  Re-open the project with the Android target afterwards.

## Verified so far

- **EditMode tests:**
  - beacon format
  - LAN discovery over loopback
  - ownership rule
  - Guid packing
  - anchor-following arena math
  - host fusion of remote observations
  - client fallback to remote poses
  - the `Observed` event
- **Smoke test (Windows, loopback; host + two clients in turn):** all 13 checks pass.
  - The replicated pose of a robot moving at 0.31 m/s is accurate to 3–7 mm on average.
  - The host receives about 3000 client sightings and about 600 odometry samples, and fuses robot 2
    in *camera* mode with odometry.
- **Not yet verified on headsets:**
  - Meta anchor sharing and localization
  - session discovery on a real Wi‑Fi network
  - two players driving physical robots

## Not done yet

- The host as the robots' `Control` authority at the firmware level (enable / speed cap sent from
  the host rather than relayed through the owner). It needs a firmware protocol change and is
  planned with the game milestones.
- Fusing odometry on the clients' own display (clients show their own camera sightings, or the
  host's fused pose).
