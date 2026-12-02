// Robot hardware configuration: pins, motor tuning, timings.
#pragma once

// ---------------------------------------------------------------- identity
// Normally set per robot by platformio.ini ([env:red] / [env:blue]).
#ifndef ROBOT_ID
#define ROBOT_ID 1
#endif
#ifndef ROBOT_NAME
#define ROBOT_NAME "Red"
#endif
#ifndef ROBOT_COLOR_HEX
#define ROBOT_COLOR_HEX "FF3030"
#endif
#ifndef ROBOT_COLOR_R
#define ROBOT_COLOR_R 255
#define ROBOT_COLOR_G 48
#define ROBOT_COLOR_B 48
#endif

#define FW_VERSION "0.1.0"
#define CMD_PORT 4210
#define BEACON_PORT 4211

// ---------------------------------------------------------------- pins
// Motor driver: TB6612FNG.  Left motor = channel A, right motor = channel B.
// Encoders: quadrature, channel A on an interrupt pin. Set ENC_*_A to -1 if not fitted.
// Battery: analog pin through a divider (set BATTERY_PIN to -1 if not wired).
#if defined(ARDUINO_NANO_ESP32)
  #define PIN_PWMA   D5
  #define PIN_AIN1   D6
  #define PIN_AIN2   D7
  #define PIN_PWMB   D10
  #define PIN_BIN1   D8
  #define PIN_BIN2   D9
  #define PIN_STBY   D4
  #define ENC_L_A    D2
  #define ENC_L_B    D3
  #define ENC_R_A    D11
  #define ENC_R_B    D12
  #define BATTERY_PIN A0
  // Onboard RGB LED (active low)
  #define HAS_RGB_LED 1
  #define PIN_LED_R  LED_RED
  #define PIN_LED_G  LED_GREEN
  #define PIN_LED_B  LED_BLUE
  #define LED_ACTIVE_LOW 1
#else  // generic ESP32 DevKit (GPIO numbers)
  #define PIN_PWMA   25
  #define PIN_AIN1   26
  #define PIN_AIN2   27
  #define PIN_PWMB   14
  #define PIN_BIN1   16    // avoid GPIO12: boot strapping pin
  #define PIN_BIN2   17
  #define PIN_STBY   33
  #define ENC_L_A    18    // avoid 34-39 for encoders: input-only, no internal pull-ups
  #define ENC_L_B    19
  #define ENC_R_A    23    // 21/22 are the default I2C pins (IMU)
  #define ENC_R_B    4
  #define BATTERY_PIN 36   // ADC1 (ADC2 can't be used while Wi-Fi is on)
  #define HAS_RGB_LED 0
  #define PIN_LED    2
#endif

// ---------------------------------------------------------------- motors
#define INVERT_LEFT   0      // flip if a wheel spins backwards
#define INVERT_RIGHT  0
#define INVERT_ENC_L  0      // flip if encoder counts down when driving forward
#define INVERT_ENC_R  0
#define MOTOR_MIN_DUTY 0     // 0..255: minimum PWM that actually turns the wheels (dead-band compensation)

// Battery divider ratio: Vbat = Vpin * BATTERY_DIVIDER  (e.g. 100k/100k -> 2.0)
#define BATTERY_DIVIDER 2.0f

// ---------------------------------------------------------------- IMU (heading for odometry)
// MPU-6050 / MPU-6500 / MPU-9250 on the board's default I2C pins (Nano ESP32: A4 SDA, A5 SCL;
// ESP32 DevKit: 21 SDA, 22 SCL). Auto-detected at boot; without one, telemetry reports no IMU.
// Mount it flat. Keep the robot still for ~1 s after power-on (gyro bias calibration).
#define IMU_ENABLED     1
#define IMU_I2C_ADDR    0x68   // 0x69 if AD0 is pulled high
#define IMU_YAW_SIGN    1      // -1 if the chip is mounted upside down (yaw must be CCW-positive)
#define IMU_PERIOD_US   5000   // 200 Hz gyro integration

// ---------------------------------------------------------------- timings (docs/PROTOCOL.md)
#define DRIVE_TIMEOUT_MS    250
#define CONTROL_TIMEOUT_MS  1000
#define LEASE_MS            2000
#define TELEMETRY_PERIOD_MS 33
#define BEACON_PERIOD_MS    1000
#define MOTOR_PERIOD_MS     10
#define RAMP_PCT_PER_S      400.0f
