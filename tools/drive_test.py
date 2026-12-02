"""Drive a robot (real or simulated) from the PC keyboard.

    python tools/drive_test.py                  # discover, pick the first robot, open the drive window
    python tools/drive_test.py --robot 2        # pick robot id 2
    python tools/drive_test.py --ip 192.168.1.50 --robot 1
    python tools/drive_test.py --demo           # headless: claim, enable, short drive pattern, release

Window keys:  W/S or Up/Down = throttle   A/D or Left/Right = steer   Shift = full speed
              E = enable/disable          Space = E-STOP (all robots)  Esc = release & quit
"""
from __future__ import annotations

import argparse
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from arrb import protocol as p  # noqa: E402
from arrb.client import Discovery, RobotLink  # noqa: E402


def connect(args) -> RobotLink:
    if args.ip:
        robot_id = args.robot or 1
        addr = (args.ip, args.port)
        print(f"Using robot {robot_id} at {addr[0]}:{addr[1]}")
    else:
        print("Waiting for robot beacons...")
        disc = Discovery(args.beacon_port).start()
        info = disc.wait_for(args.robot, timeout=5.0)
        disc.stop()
        if info is None:
            sys.exit("No robot found. Is it on the same network? (Or run tools/robot_sim.py)")
        robot_id, addr = info.robot_id, info.addr
        owner = "free" if info.owner_token == 0 else f"owned by {info.owner_token:08X}"
        print(f"Found robot {robot_id} '{info.name}' at {addr[0]}:{addr[1]} fw={info.fw_version} ({owner})")

    link = RobotLink(robot_id, addr).start()
    if not link.claim(timeout=3.0):
        link.close(release=False)
        sys.exit("Claim refused or timed out (someone else owns it?)")
    print(f"Claimed with token {link.token:08X}")
    return link


def fmt_telemetry(link: RobotLink) -> str:
    t = link.telemetry
    if t is None:
        return "no telemetry"
    age = (time.monotonic() - link.telemetry_time) * 1000
    flags = []
    if t.state & p.ST_ENABLED:
        flags.append("ENABLED")
    if t.state & p.ST_FAILSAFE:
        flags.append("FAILSAFE")
    if t.state & p.ST_DRIVE_FRESH:
        flags.append("drive")
    return (f"{' '.join(flags) or 'disabled'} | out L={t.left_out:+4d} R={t.right_out:+4d} | "
            f"enc L={t.enc_left} R={t.enc_right} | yaw={t.yaw_centi_deg / 100:+.1f} | "
            f"bat={t.battery_mv} mV | age={age:.0f} ms")


def run_demo(link: RobotLink) -> None:
    link.enabled = True
    steps = [("forward", 60, 0, 1.0), ("turn right", 0, 50, 0.8), ("reverse", -40, 0, 0.6), ("stop", 0, 0, 0.5)]
    for name, thr, st, dur in steps:
        link.set_drive(thr, st)
        print(f"-> {name}")
        end = time.monotonic() + dur
        while time.monotonic() < end:
            time.sleep(0.25)
            print("   " + fmt_telemetry(link))
    link.enabled = False
    time.sleep(0.2)
    print("final: " + fmt_telemetry(link))
    print(f"telemetry packets received: {link.telemetry_count}")


def run_window(link: RobotLink) -> None:
    import tkinter as tk

    root = tk.Tk()
    root.title(f"ARRB drive test — robot {link.robot_id}")
    status = tk.StringVar(value="")
    help_text = ("W/S Up/Down throttle · A/D Left/Right steer · Shift full speed\n"
                 "E enable/disable · Space E-STOP · Esc quit")
    tk.Label(root, text=help_text, justify="left", font=("Consolas", 10)).pack(padx=12, pady=(12, 4), anchor="w")
    tk.Label(root, textvariable=status, justify="left", font=("Consolas", 11), width=95, anchor="w").pack(
        padx=12, pady=(4, 12))

    held = set()

    def key_name(e) -> str:
        return e.keysym.lower()

    def on_press(e):
        k = key_name(e)
        if k == "e":
            link.enabled = not link.enabled
        elif k == "space":
            link.send_estop()
        elif k == "escape":
            root.destroy()
            return
        held.add(k)

    def on_release(e):
        held.discard(key_name(e))

    def tick():
        fast = "shift_l" in held or "shift_r" in held
        mag = 100 if fast else 50
        thr = (mag if ({"w", "up"} & held) else 0) - (mag if ({"s", "down"} & held) else 0)
        st = (mag if ({"d", "right"} & held) else 0) - (mag if ({"a", "left"} & held) else 0)
        link.set_drive(thr, st)
        own = "claimed" if link.claimed else "NOT OWNED"
        status.set(f"[{own}] cmd thr={thr:+4d} steer={st:+4d} enable={link.enabled}\n{fmt_telemetry(link)}")
        root.after(20, tick)

    root.bind("<KeyPress>", on_press)
    root.bind("<KeyRelease>", on_release)
    root.after(20, tick)
    root.mainloop()


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--robot", type=int, help="robot id (default: first discovered / 1)")
    ap.add_argument("--ip", help="skip discovery and use this IP")
    ap.add_argument("--port", type=int, default=p.DEFAULT_CMD_PORT, help="command port when using --ip")
    ap.add_argument("--beacon-port", type=int, default=p.BEACON_PORT)
    ap.add_argument("--demo", action="store_true", help="headless drive pattern instead of the window")
    args = ap.parse_args()

    link = connect(args)
    try:
        if args.demo:
            run_demo(link)
        else:
            run_window(link)
    finally:
        link.close(release=True)
        print("Released.")


if __name__ == "__main__":
    main()
