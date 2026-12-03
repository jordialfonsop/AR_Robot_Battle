# e-puck (version 1) setup

The project uses **e-puck v1** robots (GCtronic / EPFL). The e-puck talks over **Bluetooth Classic**
(serial port profile) using GCtronic's text **sercom** protocol. It has no Wi-Fi, and the Quest app speaks
the project's UDP protocol ([PROTOCOL.md](PROTOCOL.md)). The two are connected by a **bridge** on a
laptop:

```
 Quest 3 ──Wi-Fi (UDP, docs/PROTOCOL.md)──► laptop: tools/epuck_bridge.py ──Bluetooth serial (sercom)──► e-puck
          ◄───── telemetry: wheel steps ────                                ◄──────── "q,<l>,<r>" ─────────
```

For the Quest app, the drive tool and the tests, a bridged e-puck is just "robot 1" or "robot 2",
exactly like the simulator or the original ESP32 robots.

## e-puck facts the project relies on

| | e-puck v1 | Where it's used |
|---|---|---|
| Wheels | 2 stepper motors, **1000 steps per turn**, 41 mm diameter, **53 mm** axle | odometry: **7764 steps/m** (`RobotTracker → Robots → Odometry`) |
| Top speed | 1000 steps/s = **12.9 cm/s** | bridge `--max-speed`, virtual robots |
| Body | 74 mm diameter, about 5 cm tall | footprint 3.7 cm, tag height 5.5 cm |
| Gyro | none; heading comes from the wheels (steppers barely slip) | odometry `PreferImu` is ignored |
| Failsafe | **none**: the e-puck keeps its last speed | the bridge stops the wheels itself (below) |

## Safety

The e-puck firmware has no watchdog, so the bridge enforces the same rules as the original robot
firmware. It sends `D,0,0` (stop):

- when the driver's commands stop for **250 ms** (app frozen, Wi-Fi lost);
- when the driver stops sending its enable heartbeat for 1 s, or releases the robot;
- on a broadcast **E-STOP** (B/Y on the controllers, Space in `drive_test.py`);
- when the bridge exits (Ctrl+C) or its Bluetooth link fails.

**If the laptop itself crashes or loses power, the e-puck keeps its last speed.** Keep the arena walled,
and keep the e-puck's power switch within reach.

The green **body LED** is on while the robot is enabled (motors allowed).

## 1. Prepare each e-puck

1. **Firmware and selector:** the robot must run GCtronic's standard firmware with the **selector on the
   sercom / BTcom position**. That's position 3 ("advanced sercom") on the standard e-puck firmware.
   Check your robot's documentation if it runs a different firmware.
   `tools/epuck_bridge.py --probe` (step 3) confirms it: the robot answers with its version.
2. **Charge** the battery and switch the robot on.
3. **Tag:**
   - Print [`docs/tags/ARRB_tags_A4.pdf`](tags/ARRB_tags_A4.pdf) at **100 % / "Actual size"**.
     Page 1 has tag 1 (Red) and tag 2 (Blue), each twice, on 8 × 8 cm cut-out cards. Page 2 is the
     arena floor marker.
   - Cut out a card, glue it on stiff card, and fix it **flat on top of the e-puck**, with the grey
     arrow toward the robot's front (the side the camera faces).
   - Measure the height of the card above the floor and set **Tag Height** on `RobotTracker → Robots` if
     it isn't 5.5 cm.

## 2. Pair it with the laptop (Windows)

1. Find the robot's 4-digit number on its sticker, e.g. `1234`. Its Bluetooth name is **`e-puck_1234`**
   and its PIN is that number.
2. **Settings → Bluetooth & devices → Add device → Bluetooth**, pick `e-puck_1234`, and enter the PIN.
3. Find its serial port:
   1. **Settings → Bluetooth & devices → Devices → More Bluetooth settings → COM Ports**.
   2. Note the **Outgoing** port for `e-puck_1234`, e.g. `COM7`.

On Linux, use `bluetoothctl` to pair and `sudo rfcomm bind 0 <MAC>` to get `/dev/rfcomm0`.

## 3. Check the link

```powershell
pip install -r tools/requirements.txt
```

```powershell
python tools/epuck_bridge.py --probe COM7
```

The first connection can take a few seconds. Expected output:

```
version: v,Version 1.2.2 ... GCtronic
wheels : q,0,0
```

To make the wheels turn briefly (forward, back, spin), put the **robot on a stand** and run:

```powershell
python tools/epuck_bridge.py --probe COM7 --spin
```

## 4. Run the bridge

On the laptop that is on the **demo router** (not eduroam):

```powershell
python tools/epuck_bridge.py --robot 1=COM7 --robot 2=COM9
```

- It prints a status line per robot every second: Bluetooth round-trip time, owner, enabled, motor
  output, step counters.
- A robot only appears on the network (beacon) while its Bluetooth link works.
- Allow Python through the Windows firewall on **private** networks.
- **Test from the laptop:** `python tools/drive_test.py --robot 1`, press **E**, then **W/A/S/D**.
- **Test from the Quest:** **Host a game** in the menu; the robot driver finds and claims a free e-puck.

## Bench test checklist

1. **Direction:** drive forward from `drive_test.py` (**W**). Both wheels turn forward and the `steps`
   counters go up.
2. **Steering:** **D** turns right (the left wheel goes faster).
3. **Failsafe:** close `drive_test.py` while driving. The wheels stop within about a quarter of a second.
4. **E‑STOP:** **Space** stops every robot.
5. **Odometry:** drive about 50 cm straight. The tracking panel's odometry and the camera should
   agree within a few cm. If they don't, check *Ticks Per Meter* (7764).

## Network

All Quests and the bridge laptop must be on the **same router or hotspot**. The laptop reaches the
e-pucks over Bluetooth, so the robots don't use Wi-Fi at all. eduroam isn't suitable: it isolates
clients and puts them on different subnets. See [MULTIPLAYER.md](MULTIPLAYER.md).

Bluetooth range is about 10 m. Keep the laptop near the arena.

## Without e-pucks

- `python tools/robot_sim.py --robots 2` simulates two e-pucks (same speed, axle and step counters).
- In the Quest app, **Robots: VIRTUAL** (host menu) simulates them inside the session.
