"""Two-process multiplayer smoke test.

Runs two simulated robots plus two headless copies of the NetSmoke Windows player (one host, one client) on
this PC, then checks:
  * the client joined the host's session (LAN discovery + Netcode),
  * each player ended up driving a *different* robot, granted by the host,
  * the client received the host's replicated pose of robot 1 (and it matches the ground truth),
  * the host received the client's camera observations of robot 2.

Build the player first (Unity, batch mode):
  Unity.exe -batchmode -quit -projectPath . -buildTarget Win64 \
      -executeMethod ARRB.EditorTools.NetSmokeBuild.Build -arrbBuildDir <dir>
Then:
  python tools/net_smoke.py <dir>/NetSmoke.exe
"""
from __future__ import annotations

import json
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from arrb.sim import SimRobot  # noqa: E402

HOST_BEACON_PORT, CLIENT_BEACON_PORT = 47311, 47312
SECONDS = 25


def run(exe: Path) -> int:
    out = exe.parent
    sims = [
        SimRobot(1, "Red", "FF3030", cmd_port=47320, beacon_port=[HOST_BEACON_PORT, CLIENT_BEACON_PORT],
                 beacon_targets=["127.0.0.1"]).start(),
        SimRobot(2, "Blue", "3070FF", cmd_port=47322, beacon_port=[HOST_BEACON_PORT, CLIENT_BEACON_PORT],
                 beacon_targets=["127.0.0.1"]).start(),
    ]
    procs = []
    try:
        for role, port, delay in (("host", HOST_BEACON_PORT, 0), ("client", CLIENT_BEACON_PORT, 3)):
            time.sleep(delay)
            for f in (f"{role}.json", f"{role}.final.json", f"{role}.log", f"{role}_player.log"):
                (out / f).unlink(missing_ok=True)
            procs.append(subprocess.Popen([
                str(exe), "-batchmode", "-nographics", "-logFile", str(out / f"{role}_player.log"),
                "-arrbRole", role, "-arrbSeconds", str(SECONDS if role == "host" else SECONDS - 5),
                "-arrbOut", str(out / f"{role}.json"), "-arrbBeaconPort", str(port),
            ]))
        for p in procs:
            p.wait(timeout=SECONDS + 60)
    finally:
        for p in procs:
            if p.poll() is None:
                p.kill()
        for s in sims:
            s.stop()

    results = {}
    for role in ("host", "client"):
        f = out / f"{role}.json"
        if not f.exists():
            print(f"FAIL: no result from {role}; see {out / (role + '_player.log')}")
            return 1
        results[role] = json.loads(f.read_text())
        print(f"{role}: {results[role]}")
        log = out / f"{role}.log"
        if log.exists():
            print("".join(f"   {line}" for line in log.read_text().splitlines(True)[-4:]))

    h, c = results["host"], results["client"]
    hf_path = out / "host.final.json"
    hf = json.loads(hf_path.read_text()) if hf_path.exists() else {}
    print(f"host (after client left): {hf}")
    checks = [
        ("both connected", h["connected"] and c["connected"]),
        ("host saw 2 players", h["players"] == 2),
        ("host drives a robot it owns on the network", h["driverRobot"] > 0 and h["driverRobotNetOwnedByMe"] == 1
         and h["linkState"] == "Owned"),
        ("client drives a robot it owns on the network", c["driverRobot"] > 0 and c["driverRobotNetOwnedByMe"] == 1
         and c["linkState"] == "Owned"),
        ("players drive different robots", h["driverRobot"] != c["driverRobot"]),
        ("ownership agrees on both sides", h["owner1"] == c["owner1"] and h["owner2"] == c["owner2"]),
        ("client received host pose of robot 1", c["remotePoseSamples"] > 100),
        ("replicated pose is accurate (mean < 5 cm)", 0 <= c["remotePoseErrMean"] < 0.05),
        ("host received client observations", h["remoteObservations"] > 50),
        ("host fused robot 2 at the client's position",
         h["robot2Tracked"] and abs(h["robot2Pos"][0] + 0.2) < 0.01 and abs(h["robot2Pos"][1] - 0.25) < 0.01),
        ("host freed the client's robot when it left",
         hf.get("players") == 1 and hf.get(f"owner{c['driverRobot']}") == -1),
    ]
    ok = True
    for name, passed in checks:
        print(("PASS  " if passed else "FAIL  ") + name)
        ok &= bool(passed)
    return 0 if ok else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(run(Path(sys.argv[1]).resolve()))
