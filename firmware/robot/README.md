# Robot firmware for a DIY ESP32 robot (optional)

> **The project uses e-puck robots**, connected through `tools/epuck_bridge.py`; see
> [docs/EPUCK.md](../../docs/EPUCK.md). This firmware is for building your own Wi‑Fi robot instead. It
> speaks the same protocol, so the app works with either, and needs no bridge.

Speaks the UDP protocol in [docs/PROTOCOL.md](../../docs/PROTOCOL.md). Its behaviour mirrors the
Python simulator (`tools/arrb/sim.py`), which has automated tests.

## Hardware

| Part | Default |
|---|---|
| Board | Arduino Nano ESP32 (`board = esp32dev` in `platformio.ini` for a generic DevKit) |
| Motor driver | TB6612FNG — left motor on channel A, right on channel B |
| Motors | 2 × N20 gear motors with hall encoders (encoders optional) |
| Battery sense | Divider into an ADC1 pin (optional) |
| IMU | MPU‑6050 / MPU‑6500 / MPU‑9250 breakout on I²C (optional, auto-detected): gyro heading for odometry |

### Wiring — Nano ESP32 (see `include/config.h`)

| TB6612 / sensor | Nano ESP32 |
|---|---|
| PWMA / AIN1 / AIN2 | D5 / D6 / D7 |
| PWMB / BIN1 / BIN2 | D10 / D8 / D9 |
| STBY | D4 |
| Left encoder A / B | D2 / D3 |
| Right encoder A / B | D11 / D12 |
| Battery divider | A0 |
| IMU SDA / SCL | A4 / A5 (I²C), VCC 3V3, GND |
| VM | battery + (motor supply) |
| VCC, GND | 3V3, GND (common ground with the battery) |

The onboard RGB LED shows status: **fast white blink** = no Wi-Fi · **slow blink in robot colour** =
free · **short pulse** = claimed, motors disabled · **solid** = enabled.

## Build & flash

1. Install [PlatformIO](https://platformio.org/install) (VS Code extension or `pip install platformio`).
2. `copy include\secrets.h.example include\secrets.h` and set the Wi‑Fi SSID/password (2.4 GHz).
3. Flash each robot with its identity:

   ```
   pio run -e red -t upload
   pio run -e blue -t upload
   pio device monitor -b 115200
   ```

The serial monitor prints the robot's IP once Wi‑Fi is up, and whether an IMU was found.

**Keep the robot still for about a second after power-on.** The gyro bias is calibrated then, and
re-estimated whenever the motors are stopped. Mount the IMU flat. If turning left makes the
heading go the wrong way (check the yaw in `drive_test.py`), set `IMU_YAW_SIGN -1`.

> Generic ESP32 DevKit: the right encoder is on GPIO 23/4 because 21/22 are the I²C pins.

## Bring-up checklist (milestone F0)

1. Wheels off the ground. Run `python tools/drive_test.py` on a PC on the same network — it should
   find the robot by its beacon and claim it (LED → short pulse).
2. Press **E** to enable, **W** — both wheels should spin forward. If one spins backwards set
   `INVERT_LEFT` / `INVERT_RIGHT` in `config.h`. If an encoder counts down while driving forward,
   set `INVERT_ENC_L` / `INVERT_ENC_R`.
3. **A/D** should turn right/left (D = right). If swapped, swap the motor channels or the invert flags.
4. If the wheels don't move at low commands, raise `MOTOR_MIN_DUTY` (e.g. 60).
5. Failsafe: close the drive window (or kill the script) while driving — wheels must stop within ~0.25 s.
6. **Space** (E‑STOP) must stop all robots.
7. **IMU:** with the IMU fitted, `yaw` in the telemetry line increases when the robot turns
   **left** (counter-clockwise) and stays still when it stands still.
