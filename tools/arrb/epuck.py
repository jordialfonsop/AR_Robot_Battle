"""e-puck (version 1) support: talk to the robot's ASCII *sercom* / BTcom protocol over Bluetooth serial,
and expose it on the network as an ARRB robot (docs/PROTOCOL.md) so the Quest app drives it like any other.

The e-puck runs GCtronic's firmware; with the selector on the sercom position it accepts text commands
terminated by CR and answers with the lower-case letter, e.g.

    D,<left>,<right>   set wheel speeds in steps/s (-1000..1000)        -> "d"
    Q                  read wheel positions in steps (16-bit, wrapping)  -> "q,<left>,<right>"
    B,<0|1>            body LED (green)                                  -> "b"
    F,<0|1>            front LED                                         -> "f"
    S                  stop motors, LEDs off                             -> "s"
    V                  firmware version                                  -> "v,<text>"

The e-puck keeps its last commanded speed forever, so all safety lives here: the bridge stops the wheels
when drive commands stop (250 ms), when the driver disconnects, on e-stop, on Bluetooth errors and on exit.
"""
from __future__ import annotations

import math
import threading
import time
from typing import Optional, Protocol, Tuple

from .robot_base import ProtocolRobot

STEPS_PER_REV = 1000
WHEEL_DIAMETER_M = 0.041
WHEEL_BASE_M = 0.053
STEPS_PER_M = STEPS_PER_REV / (math.pi * WHEEL_DIAMETER_M)   # ~7764
MAX_STEPS_PER_S = 1000


class Transport(Protocol):
    """What we need from a serial port (pyserial's Serial fits)."""

    def write(self, data: bytes) -> int: ...
    def readline(self) -> bytes: ...
    def reset_input_buffer(self) -> None: ...
    def close(self) -> None: ...


def unwrap16(previous: int, current: int) -> int:
    """Signed difference between two 16-bit wrapping counters."""
    return ((current - previous + 0x8000) & 0xFFFF) - 0x8000


def parse_positions(line: str) -> Optional[Tuple[int, int]]:
    """'q,123,-45' -> (123, -45)."""
    parts = line.strip().split(",")
    if len(parts) != 3 or parts[0].lower() != "q":
        return None
    try:
        return int(parts[1]), int(parts[2])
    except ValueError:
        return None


class EpuckSercom:
    """Background thread that keeps an e-puck's wheel speeds up to date and polls its step counters.

    Speed changes are sent first (lowest latency); positions are polled at ``poll_hz`` otherwise.
    Thread-safe: call ``set_speed`` from anywhere, read ``positions`` / ``connected``.
    """

    KEEPALIVE_S = 0.5      # resend the current speed this often (recovers from a lost write)

    def __init__(self, transport: Transport, poll_hz: float = 20.0, verbose: bool = False):
        self.t = transport
        self.poll_period = 1.0 / poll_hz
        self.verbose = verbose
        self.connected = False
        self.version = ""
        self.errors = 0
        self._fails = 0
        self.rtt_ms = 0.0
        self.commands_sent = 0
        self._target = (0, 0)
        self._sent: Optional[Tuple[int, int]] = None
        self._sent_at = 0.0
        self._last_poll = 0.0
        self._pos16: Optional[Tuple[int, int]] = None
        self._pos = [0, 0]                  # unwrapped, cumulative steps
        self._pos_time = 0.0
        self._lock = threading.Lock()
        self._io_lock = threading.Lock()
        self._stop = threading.Event()
        self._thread: Optional[threading.Thread] = None

    # ------------------------------------------------------------ public
    def start(self) -> "EpuckSercom":
        self._thread = threading.Thread(target=self._run, name="EpuckSercom", daemon=True)
        self._thread.start()
        return self

    def set_speed(self, left: int, right: int) -> None:
        left = max(-MAX_STEPS_PER_S, min(MAX_STEPS_PER_S, int(left)))
        right = max(-MAX_STEPS_PER_S, min(MAX_STEPS_PER_S, int(right)))
        with self._lock:
            self._target = (left, right)

    @property
    def positions(self) -> Tuple[int, int, float]:
        """(left_steps, right_steps, time of the reading) — cumulative, no 16-bit wrap."""
        with self._lock:
            return self._pos[0], self._pos[1], self._pos_time

    def command(self, cmd: str) -> Optional[str]:
        """Send one command and return its reply line (None on timeout)."""
        with self._io_lock:
            try:
                self.t.reset_input_buffer()
                start = time.monotonic()
                self.t.write((cmd + "\r").encode("ascii"))
                self.commands_sent += 1
                # Skip anything that isn't the answer to this command (stale lines, echoes).
                want = cmd[0].lower()
                for _ in range(4):
                    raw = self.t.readline()
                    if not raw:
                        break
                    line = raw.decode("ascii", "replace").strip()
                    if line[:1].lower() == want:
                        self.rtt_ms = (time.monotonic() - start) * 1000
                        self.connected = True
                        self._fails = 0
                        return line
                self.errors += 1
                self._fails += 1
                if self._fails >= 3:
                    self.connected = False      # robot switched off / out of range
                return None
            except Exception as e:  # serial errors on Bluetooth drop-outs
                self.errors += 1
                self.connected = False
                if self.verbose:
                    print(f"[e-puck] serial error: {e}", flush=True)
                return None

    def stop_now(self) -> None:
        """Stop the wheels immediately (used on exit and e-stop)."""
        with self._lock:
            self._target = (0, 0)
        for _ in range(2):
            if self.command("D,0,0") is not None:
                break
        self._sent, self._sent_at = (0, 0), time.monotonic()

    def close(self) -> None:
        self._stop.set()
        if self._thread:
            self._thread.join(timeout=2.0)
        self.stop_now()
        try:
            self.t.close()
        except Exception:
            pass

    # ------------------------------------------------------------ worker
    def _run(self) -> None:
        reply = self.command("V")
        if reply:
            self.version = reply[2:] if reply.startswith("v,") else reply
        self.command("D,0,0")
        self._sent = (0, 0)
        while not self._stop.is_set():
            now = time.monotonic()
            with self._lock:
                target = self._target
            if target != self._sent or now - self._sent_at >= self.KEEPALIVE_S:
                if self.command(f"D,{target[0]},{target[1]}") is not None:
                    self._sent, self._sent_at = target, now
                else:
                    self._sent = None                # retry next loop
                continue
            if now - self._last_poll >= self.poll_period:
                self._last_poll = now
                self._poll()
                continue
            time.sleep(0.003)

    def _poll(self) -> None:
        line = self.command("Q")
        pos = parse_positions(line) if line else None
        if pos is None:
            return
        with self._lock:
            if self._pos16 is not None:
                self._pos[0] += unwrap16(self._pos16[0], pos[0])
                self._pos[1] += unwrap16(self._pos16[1], pos[1])
            self._pos16 = pos
            self._pos_time = time.monotonic()


class EpuckRobot(ProtocolRobot):
    """An e-puck on the network: ARRB protocol in, sercom out. Motor outputs (-100..100 %) map to
    ``max_steps`` steps/s; telemetry reports the wheel step counters as encoders (the app's odometry uses
    STEPS_PER_M and WHEEL_BASE_M). The e-puck v1 has no gyro, so heading comes from the wheels."""

    LOG_PREFIX = "e-puck"

    def __init__(self, sercom: EpuckSercom, *args, max_steps: int = MAX_STEPS_PER_S,
                 fw_version: str = "epuck-bridge-1", **kwargs):
        super().__init__(*args, fw_version=fw_version, **kwargs)
        self.sercom = sercom
        self.max_steps = max(1, min(MAX_STEPS_PER_S, max_steps))
        self._was_enabled = None

    def is_available(self) -> bool:
        return self.sercom.connected

    def _apply_outputs(self, now: int, dt: float) -> None:
        self.sercom.set_speed(round(self.out_l / 100.0 * self.max_steps),
                              round(self.out_r / 100.0 * self.max_steps))
        if self.enabled != self._was_enabled:      # green body LED = motors enabled
            self._was_enabled = self.enabled
            threading.Thread(target=self.sercom.command, args=(f"B,{1 if self.enabled else 0}",), daemon=True).start()

    def _odometry(self):
        left, right, _ = self.sercom.positions
        return left, right, 0, False, True, 0

    def _on_stopped(self) -> None:
        self.sercom.stop_now()
