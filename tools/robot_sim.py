"""Run one or more simulated robots on this PC.

    python tools/robot_sim.py              # one robot: id 1 "Red" on UDP 4210
    python tools/robot_sim.py --robots 2   # plus id 2 "Blue" on UDP 4212

The Quest app (on device, same Wi-Fi) and the Unity Editor both discover them
through the normal broadcast beacon. Ctrl+C to quit.
"""
from __future__ import annotations

import argparse
import math
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from arrb import protocol as p  # noqa: E402
from arrb.sim import SimRobot  # noqa: E402

PRESETS = [(1, "Red", "FF3030"), (2, "Blue", "3070FF")]


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--robots", type=int, default=1, choices=[1, 2])
    ap.add_argument("--port", type=int, default=p.DEFAULT_CMD_PORT, help="command port of robot 1 (+2 per robot)")
    ap.add_argument("--beacon-port", type=int, nargs="+", default=[p.BEACON_PORT],
                    help="beacon destination port(s); several for multiple apps on one PC")
    ap.add_argument("--local-only", action="store_true", help="send beacons only to 127.0.0.1")
    ap.add_argument("--geometry", choices=["epuck", "diy"], default="epuck",
                    help="robot to simulate: e-puck v1 (default) or the DIY ESP32 robot")
    ap.add_argument("-q", "--quiet", action="store_true")
    args = ap.parse_args()

    targets = ["127.0.0.1"] if args.local_only else ["<broadcast>", "127.0.0.1"]
    sims = []
    for i in range(args.robots):
        rid, name, color = PRESETS[i]
        sims.append(SimRobot(rid, name, color, cmd_port=args.port + 2 * i, beacon_port=args.beacon_port,
                             beacon_targets=targets, geometry=args.geometry,
                             verbose=not args.quiet).start())
        print(f"sim robot {rid} '{name}' listening on UDP {args.port + 2 * i}")

    try:
        while True:
            time.sleep(0.5)
            if args.quiet:
                continue
            line = []
            for s in sims:
                owner = f"{s.owner_token:08X}" if s.owner_token else "free"
                line.append(f"{s.name}: owner={owner} en={int(s.enabled)} L={s.out_l:+5.0f} R={s.out_r:+5.0f} "
                            f"pos=({s.x:+.2f},{s.y:+.2f}) yaw={math.degrees(s.yaw):+6.1f}")
            print(" | ".join(line), flush=True)
    except KeyboardInterrupt:
        pass
    finally:
        for s in sims:
            s.stop()


if __name__ == "__main__":
    main()
