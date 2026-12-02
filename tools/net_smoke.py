"""Multi-process multiplayer smoke test: one host, two clients one after the other.

Runs two simulated robots plus headless copies of the NetSmoke Windows player on this PC:
  1. host starts and begins hosting;
  2. client A joins, gets a robot, sends camera sightings + robot odometry, then leaves;
  3. client B joins (a replacement / reconnecting player) and must be granted the robot A left;
     while B is connected the host takes its snapshot;
  4. B leaves, then the host stops.
Steps are driven by events (log lines, result files, process exits), not fixed delays, so slow Unity
start-ups don't break it.

Checks: session join; every player drives a different robot granted by the host; both sides agree on
ownership; replicated pose accuracy; client observations and robot odometry reach the host and are fused;
a leaving player's robot is freed and re-granted to the next player.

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


def wait_for(pred, timeout: float, what: str) -> None:
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if pred():
            return
        time.sleep(0.2)
    raise TimeoutError(what)


def run(exe: Path) -> int:
    out = exe.parent
    t0 = time.monotonic()

    def log(msg: str) -> None:
        print(f"[{time.monotonic() - t0:5.1f}s] {msg}", flush=True)

    def start(name: str, role: str, seconds: float, checkpoint: float, port: int) -> subprocess.Popen:
        for f in (f"{name}.json", f"{name}.final.json", f"{name}.log", f"{name}_player.log",
                  f"{name}.json.snap", f"{name}.json.stop"):
            (out / f).unlink(missing_ok=True)
        log(f"starting {name}")
        return subprocess.Popen([
            str(exe), "-batchmode", "-nographics", "-logFile", str(out / f"{name}_player.log"),
            "-arrbRole", role, "-arrbSeconds", str(seconds), "-arrbCheckpoint", str(checkpoint),
            "-arrbOut", str(out / f"{name}.json"), "-arrbBeaconPort", str(port),
        ])

    def player_log_has(name: str, text: str) -> bool:
        f = out / f"{name}_player.log"
        return f.exists() and text in f.read_text(errors="ignore")

    sims = [
        SimRobot(1, "Red", "FF3030", cmd_port=47320, beacon_port=[HOST_BEACON_PORT, CLIENT_BEACON_PORT],
                 beacon_targets=["127.0.0.1"]).start(),
        SimRobot(2, "Blue", "3070FF", cmd_port=47322, beacon_port=[HOST_BEACON_PORT, CLIENT_BEACON_PORT],
                 beacon_targets=["127.0.0.1"]).start(),
    ]
    procs = []
    try:
        host = start("host", "host", 300, 9999, HOST_BEACON_PORT)
        procs.append(host)
        wait_for(lambda: player_log_has("host", "Hosting 'SmokeTest'"), 90, "host never started hosting")
        log("host is hosting")

        a = start("clientA", "client", 16, 12, CLIENT_BEACON_PORT)
        procs.append(a)
        a.wait(timeout=90)
        log("client A finished")

        b = start("clientB", "client", 16, 12, CLIENT_BEACON_PORT)
        procs.append(b)
        wait_for(lambda: (out / "clientB.json").exists(), 90, "client B never wrote its snapshot")
        (out / "host.json.snap").write_text("")
        wait_for(lambda: (out / "host.json").exists(), 15, "host never wrote its snapshot")
        log("host snapshot taken while client B is connected")
        b.wait(timeout=60)
        log("client B finished")

        time.sleep(3)
        (out / "host.json.stop").write_text("")
        host.wait(timeout=30)
        log("host finished")
    except TimeoutError as e:
        print(f"FAIL: timeout: {e}")
        return 1
    finally:
        for p in procs:
            if p.poll() is None:
                p.kill()
        for s in sims:
            s.stop()

    r = {}
    for name in ("host", "clientA", "clientB"):
        f = out / f"{name}.json"
        if not f.exists():
            print(f"FAIL: no result from {name}; see {out / (name + '_player.log')}")
            return 1
        r[name] = json.loads(f.read_text())
        final = out / f"{name}.final.json"
        r[name + "_final"] = json.loads(final.read_text()) if final.exists() else {}
        print(f"{name}: {r[name]}")
    h, a, b, hf = r["host"], r["clientA"], r["clientB"], r["host_final"]
    print(f"host after everyone left: {hf}")

    def owns_driven_robot(x):
        return x["driverRobot"] > 0 and x["driverRobotNetOwnedByMe"] == 1 and x["linkState"] == "Owned"

    checks = [
        ("clients connected", a["connected"] and b["connected"]),
        ("host drives a robot it owns on the network", owns_driven_robot(h)),
        ("client A drives a robot it owns on the network", owns_driven_robot(a)),
        ("host and client A drive different robots", h["driverRobot"] != a["driverRobot"]),
        ("ownership agrees (host vs client B)", h["owner1"] == b["owner1"] and h["owner2"] == b["owner2"]),
        ("client A received host pose of robot 1", a["remotePoseSamples"] > 100),
        ("replicated pose is accurate (mean < 5 cm)", 0 <= a["remotePoseErrMean"] < 0.05),
        ("host received client observations", h["remoteObservations"] > 50),
        ("clients forwarded their robot's odometry", a["odometrySent"] > 100 and b["odometrySent"] > 100),
        ("host received odometry", h["odometryReceived"] > 200),
        ("host fuses robot 2 (camera + odometry)",
         h["robot2Tracked"] and h["robot2HasOdometry"] and h["robot2Mode"] == "Camera"
         and abs(h["robot2Pos"][0] + 0.2) < 0.01 and abs(h["robot2Pos"][1] - 0.25) < 0.01),
        ("client B (late joiner) was granted the robot client A left",
         owns_driven_robot(b) and b["driverRobot"] == a["driverRobot"]),
        ("host freed the robot after client B left",
         hf.get("players") == 1 and hf.get(f"owner{b['driverRobot']}") == -1),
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
