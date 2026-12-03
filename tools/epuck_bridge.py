"""Bridge e-puck robots (version 1, Bluetooth) to the AR Robot Battle network.

Each e-puck is paired with this computer over Bluetooth and opened as a serial (COM) port; the bridge
then announces it on the network as robot 1, 2, ... exactly like the original Wi-Fi robots, so the Quest
app, the drive tool and the tests work unchanged. Run it on a laptop connected to the demo router.

    python tools/epuck_bridge.py --robot 1=COM7 --robot 2=COM9
    python tools/epuck_bridge.py --probe COM7          # check the link: version + wheel counters
    python tools/epuck_bridge.py --probe COM7 --spin   # also turn the wheels briefly (robot on a stand!)

Requires pyserial:  pip install -r tools/requirements.txt
Setup (pairing, selector position, finding the COM port): docs/EPUCK.md
"""
from __future__ import annotations

import argparse
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from arrb import protocol as p  # noqa: E402
from arrb.epuck import EpuckRobot, EpuckSercom, MAX_STEPS_PER_S  # noqa: E402

PRESETS = {1: ("Red", "FF3030"), 2: ("Blue", "3070FF"), 3: ("Green", "30C050"), 4: ("Yellow", "F0C020")}


def open_port(port: str):
    try:
        import serial  # pyserial
    except ImportError:
        sys.exit("pyserial is missing: pip install -r tools/requirements.txt")
    print(f"opening {port} (a Bluetooth serial port can take a few seconds to connect)...", flush=True)
    return serial.Serial(port, 115200, timeout=0.4, write_timeout=1.0)


def probe(port: str, spin: bool) -> None:
    s = EpuckSercom(open_port(port), verbose=True)
    v = s.command("V")
    if v is None:
        sys.exit("No answer. Is the selector on the sercom position and the robot switched on? See docs/EPUCK.md")
    print("version:", v)
    print("wheels :", s.command("Q"))
    if spin:
        for speeds in ("D,300,300", "D,-300,-300", "D,300,-300", "D,0,0"):
            print(speeds, "->", s.command(speeds))
            time.sleep(1.0 if speeds != "D,0,0" else 0)
        print("wheels :", s.command("Q"))
    s.command("D,0,0")
    s.t.close()


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--robot", action="append", default=[], metavar="ID=PORT",
                    help="robot id and its Bluetooth serial port, e.g. 1=COM7 (repeat for more robots)")
    ap.add_argument("--probe", metavar="PORT", help="test one e-puck's link and exit")
    ap.add_argument("--spin", action="store_true", help="with --probe: turn the wheels briefly")
    ap.add_argument("--max-speed", type=int, default=MAX_STEPS_PER_S,
                    help=f"steps/s at full throttle (max {MAX_STEPS_PER_S} = 12.9 cm/s)")
    ap.add_argument("--port-base", type=int, default=p.DEFAULT_CMD_PORT, help="UDP command port of robot 1 (+2 per robot)")
    ap.add_argument("--beacon-port", type=int, nargs="+", default=[p.BEACON_PORT])
    ap.add_argument("-q", "--quiet", action="store_true")
    args = ap.parse_args()

    if args.probe:
        probe(args.probe, args.spin)
        return
    if not args.robot:
        ap.error("give at least one --robot ID=PORT (or --probe PORT)")

    robots = []
    try:
        for i, spec in enumerate(args.robot):
            rid_s, _, port = spec.partition("=")
            rid = int(rid_s)
            name, color = PRESETS.get(rid, (f"Robot{rid}", "FFFFFF"))
            sercom = EpuckSercom(open_port(port), verbose=not args.quiet).start()
            robot = EpuckRobot(sercom, rid, name, color, cmd_port=args.port_base + 2 * i,
                               beacon_port=args.beacon_port, max_steps=args.max_speed, verbose=not args.quiet).start()
            robots.append(robot)
            print(f"robot {rid} '{name}' on {port} -> UDP {robot.cmd_port}")

        while True:
            time.sleep(1.0)
            if args.quiet:
                continue
            parts = []
            for r in robots:
                s = r.sercom
                l, rr, _ = s.positions
                owner = f"{r.owner_token:08X}" if r.owner_token else "free"
                link = f"BT ok {s.rtt_ms:4.0f} ms" if s.connected else "BT DOWN"
                parts.append(f"{r.name}: {link} owner={owner} en={int(r.enabled)} "
                             f"out L{r.out_l:+4.0f} R{r.out_r:+4.0f} steps {l}/{rr} err {s.errors}")
            print(" | ".join(parts), flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        for r in robots:
            r.stop()          # stops the wheels and closes the port
        print("stopped all e-pucks")


if __name__ == "__main__":
    main()
