// AR Robot Battle — robot firmware.
//
// Speaks the ARRB UDP protocol (docs/PROTOCOL.md): beacon, claim/lease, Drive,
// Control heartbeat, Telemetry. Behaviour mirrors tools/arrb/sim.py, which has
// automated tests — keep the two in sync.
//
// Safety: motors only turn while OWNED && ENABLED && a Drive arrived < 250 ms ago.

#include <Arduino.h>
#include <WiFi.h>
#include <WiFiUdp.h>
#include <math.h>
#include <Wire.h>
#include "soc/gpio_reg.h"

#include "config.h"
#include "protocol.h"

#if __has_include("secrets.h")
#include "secrets.h"
#else
#error "Copy include/secrets.h.example to include/secrets.h and set your Wi-Fi credentials"
#endif

using namespace arrb;

// ---------------------------------------------------------------- state
static WiFiUDP udp;

static uint32_t ownerToken = 0;
static IPAddress ownerIp;
static uint16_t ownerPort = 0;
static uint32_t lastOwnerMs = 0;
static uint32_t lastDriveMs = 0;
static uint32_t lastControlMs = 0;
static bool driveEverReceived = false;

static bool enabled = false;
static bool haveDriveSeq = false;
static uint16_t lastDriveSeq = 0;
static int8_t cmdThrottle = 0;
static int8_t cmdSteer = 0;
static uint8_t speedCap = 100;
static uint8_t ledR = ROBOT_COLOR_R, ledG = ROBOT_COLOR_G, ledB = ROBOT_COLOR_B;

static float outL = 0.f, outR = 0.f;  // applied motor outputs, -100..100
static uint16_t txSeq = 0;

static volatile int32_t encL = 0, encR = 0;
static const bool hasEncoders = (ENC_L_A >= 0) && (ENC_R_A >= 0);

// ---------------------------------------------------------------- encoders
// The ISRs read the GPIO input registers directly: digitalRead() (and the Nano
// ESP32 pin remap table) may live in flash, which is unsafe in an IRAM ISR.
#ifdef BOARD_HAS_PIN_REMAP
#define TO_GPIO(p) digitalPinToGPIONumber(p)
#else
#define TO_GPIO(p) (p)
#endif

static uint8_t gpioEncLB = 0, gpioEncRB = 0;

static inline bool IRAM_ATTR fastRead(uint8_t gpio) {
  return gpio < 32 ? (REG_READ(GPIO_IN_REG) >> gpio) & 1u : (REG_READ(GPIO_IN1_REG) >> (gpio - 32)) & 1u;
}

void IRAM_ATTR isrEncL() {
  bool b = fastRead(gpioEncLB);
  encL += (b ^ INVERT_ENC_L) ? -1 : 1;
}
void IRAM_ATTR isrEncR() {
  bool b = fastRead(gpioEncRB);
  encR += (b ^ INVERT_ENC_R) ? -1 : 1;
}

// ---------------------------------------------------------------- IMU (gyro yaw)
// Integrates the gyro Z rate into a heading, counter-clockwise positive seen from above (docs/PROTOCOL.md).
// Only the change in yaw is used by the app, so absolute drift doesn't matter much; the bias is calibrated
// at boot and slowly re-estimated whenever the motors are stopped.
static bool imuOk = false;
static float yawDeg = 0.f;
static float gyroBiasDps = 0.f;
static uint32_t lastImuUs = 0;
static constexpr float GYRO_LSB_PER_DPS = 65.5f;   // +-500 dps full scale

static bool imuWrite(uint8_t reg, uint8_t val) {
  Wire.beginTransmission(IMU_I2C_ADDR);
  Wire.write(reg);
  Wire.write(val);
  return Wire.endTransmission() == 0;
}

static bool imuReadGyroZ(int16_t& raw) {
  Wire.beginTransmission(IMU_I2C_ADDR);
  Wire.write(0x47);                                 // GYRO_ZOUT_H
  if (Wire.endTransmission(false) != 0) return false;
  if (Wire.requestFrom((int)IMU_I2C_ADDR, 2) != 2) return false;
  raw = (int16_t)((Wire.read() << 8) | Wire.read());
  return true;
}

static void imuInit() {
#if IMU_ENABLED
  Wire.begin();
  Wire.setClock(400000);
  Wire.beginTransmission(IMU_I2C_ADDR);
  Wire.write(0x75);                                 // WHO_AM_I
  if (Wire.endTransmission(false) != 0 || Wire.requestFrom((int)IMU_I2C_ADDR, 1) != 1) {
    Serial.println("IMU: not found (odometry will use encoders only)");
    return;
  }
  uint8_t who = Wire.read();
  if (who != 0x68 && who != 0x70 && who != 0x71 && who != 0x73) {
    Serial.printf("IMU: unexpected WHO_AM_I 0x%02X\n", who);
    return;
  }
  imuWrite(0x6B, 0x00);                             // wake up, internal clock
  delay(50);
  imuWrite(0x1A, 0x03);                             // DLPF ~44 Hz
  imuWrite(0x1B, 0x08);                             // gyro +-500 dps
  delay(50);

  // Bias: average while the robot stands still after power-on.
  long sum = 0;
  int n = 0;
  for (int i = 0; i < 300; i++) {
    int16_t raw;
    if (imuReadGyroZ(raw)) { sum += raw; n++; }
    delay(3);
  }
  if (n < 200) {
    Serial.println("IMU: read errors during calibration; disabled");
    return;
  }
  gyroBiasDps = (sum / (float)n) / GYRO_LSB_PER_DPS;
  imuOk = true;
  lastImuUs = micros();
  Serial.printf("IMU: 0x%02X ok, gyro Z bias %.3f dps\n", who, gyroBiasDps);
#endif
}

static void imuUpdate(bool motorsStopped) {
  if (!imuOk) return;
  uint32_t now = micros();
  if (now - lastImuUs < IMU_PERIOD_US) return;
  float dt = (now - lastImuUs) * 1e-6f;
  lastImuUs = now;
  int16_t raw;
  if (!imuReadGyroZ(raw)) return;
  float rate = raw / GYRO_LSB_PER_DPS - gyroBiasDps;
  if (motorsStopped && fabsf(rate) < 1.0f) {
    gyroBiasDps += 0.002f * rate;                   // slow bias tracking while standing still
    rate = 0.f;
  }
  yawDeg += IMU_YAW_SIGN * rate * dt;
  if (yawDeg > 180.f) yawDeg -= 360.f;
  else if (yawDeg <= -180.f) yawDeg += 360.f;
}

// ---------------------------------------------------------------- motors
static void writeMotor(int pwmPin, int in1, int in2, float pct, bool invert) {
  if (invert) pct = -pct;
  float mag = fabsf(pct);
  if (mag < 0.5f) {  // coast
    digitalWrite(in1, LOW);
    digitalWrite(in2, LOW);
    analogWrite(pwmPin, 0);
    return;
  }
  int duty = MOTOR_MIN_DUTY + (int)lroundf(mag * (255 - MOTOR_MIN_DUTY) / 100.f);
  if (duty > 255) duty = 255;
  digitalWrite(in1, pct > 0 ? HIGH : LOW);
  digitalWrite(in2, pct > 0 ? LOW : HIGH);
  analogWrite(pwmPin, duty);
}

static void applyMotors() {
  writeMotor(PIN_PWMA, PIN_AIN1, PIN_AIN2, outL, INVERT_LEFT);
  writeMotor(PIN_PWMB, PIN_BIN1, PIN_BIN2, outR, INVERT_RIGHT);
}

static void stopMotorsNow() {
  outL = outR = 0.f;
  applyMotors();
}

// Arcade mix (same as protocol.mix in Python).
static void mix(float t, float s, float cap, float& l, float& r) {
  l = t + s;
  r = t - s;
  float m = fmaxf(fabsf(l), fabsf(r));
  if (m > 100.f) { l *= 100.f / m; r *= 100.f / m; }
  float k = constrain(cap, 0.f, 100.f) / 100.f;
  l *= k;
  r *= k;
}

// ---------------------------------------------------------------- LED
static void setLed(uint8_t r, uint8_t g, uint8_t b) {
#if HAS_RGB_LED
  // Onboard RGB is on/off per channel; threshold the colour.
  auto lvl = [](uint8_t v) { return (v > 96) ^ LED_ACTIVE_LOW ? HIGH : LOW; };
  digitalWrite(PIN_LED_R, lvl(r));
  digitalWrite(PIN_LED_G, lvl(g));
  digitalWrite(PIN_LED_B, lvl(b));
#else
  digitalWrite(PIN_LED, (r | g | b) ? HIGH : LOW);
#endif
}

static void updateLed(uint32_t now) {
  if (WiFi.status() != WL_CONNECTED) {            // fast white blink: no Wi-Fi
    bool on = (now / 100) % 2;
    setLed(on * 255, on * 255, on * 255);
  } else if (ownerToken == 0) {                    // slow blink in robot colour: free
    bool on = (now / 500) % 2;
    setLed(on * ROBOT_COLOR_R, on * ROBOT_COLOR_G, on * ROBOT_COLOR_B);
  } else if (!enabled) {                           // short pulse: owned, disabled
    bool on = (now % 1000) < 100;
    setLed(on * ledR, on * ledG, on * ledB);
  } else {                                         // solid: driving
    setLed(ledR, ledG, ledB);
  }
}

// ---------------------------------------------------------------- networking
static void send(const uint8_t* buf, size_t len, const IPAddress& ip, uint16_t port) {
  udp.beginPacket(ip, port);
  udp.write(buf, len);
  udp.endPacket();
}

static void setOwner(uint32_t token, const IPAddress& ip, uint16_t port, uint32_t now) {
  if (token != ownerToken) {
    enabled = false;
    haveDriveSeq = false;
    cmdThrottle = cmdSteer = 0;
    speedCap = 100;
    ledR = ROBOT_COLOR_R; ledG = ROBOT_COLOR_G; ledB = ROBOT_COLOR_B;
    stopMotorsNow();
    Serial.printf("owner %08lX -> %08lX\n", (unsigned long)ownerToken, (unsigned long)token);
  }
  ownerToken = token;
  ownerIp = ip;
  ownerPort = port;
  lastOwnerMs = now;
}

static void handlePacket(const uint8_t* b, size_t len, const IPAddress& ip, uint16_t port, uint32_t now) {
  if (len < HEADER_LEN || b[0] != MAGIC || b[1] != VERSION) return;
  const uint8_t type = b[2];
  const uint8_t id = b[3];
  const uint16_t seq = rdU16(b + 4);
  if (id != ROBOT_ID && id != ROBOT_ALL) return;

  switch (type) {
    case T_CLAIM:
    case T_RELEASE: {
      if (len != LEN_CLAIM || id != ROBOT_ID) return;
      uint32_t token = rdU32(b + 6);
      if (token == 0) return;
      if (type == T_RELEASE) {
        if (token == ownerToken) setOwner(0, IPAddress(), 0, now);
        return;
      }
      bool leaseExpired = ownerToken != 0 && (now - lastOwnerMs) > LEASE_MS;
      bool granted = ownerToken == 0 || ownerToken == token || leaseExpired;
      if (granted) setOwner(token, ip, port, now);
      uint8_t ack[LEN_CLAIM_ACK];
      writeHeader(ack, T_CLAIM_ACK, ROBOT_ID, ++txSeq);
      wrU32(ack + 6, token);
      ack[10] = granted ? 1 : 0;
      ack[11] = 0;
      wrU32(ack + 12, ownerToken);
      send(ack, sizeof ack, ip, port);
      break;
    }

    case T_DRIVE: {
      if (len != LEN_DRIVE || id != ROBOT_ID) return;
      uint32_t token = rdU32(b + 6);
      if (token == 0 || token != ownerToken) return;
      ownerIp = ip; ownerPort = port; lastOwnerMs = now;
      if (haveDriveSeq && !seqNewer(seq, lastDriveSeq)) return;  // stale / duplicate
      haveDriveSeq = true;
      lastDriveSeq = seq;
      cmdThrottle = constrain((int8_t)b[10], -100, 100);
      cmdSteer = constrain((int8_t)b[11], -100, 100);
      // b[12] flags: reserved (boost / horn)
      lastDriveMs = now;
      driveEverReceived = true;
      break;
    }

    case T_CONTROL: {
      if (len != LEN_CONTROL) return;
      bool en = b[10] != 0;
      if (id == ROBOT_ALL) {               // broadcast: only e-stop is honoured, from anyone
        if (!en) {
          if (enabled) Serial.println("E-STOP");
          enabled = false;
          stopMotorsNow();
        }
        return;
      }
      uint32_t token = rdU32(b + 6);
      if (token == 0 || token != ownerToken) return;
      ownerIp = ip; ownerPort = port; lastOwnerMs = now;
      if (en != enabled) Serial.println(en ? "enabled" : "disabled");
      enabled = en;
      speedCap = b[11] > 100 ? 100 : b[11];
      ledR = b[12]; ledG = b[13]; ledB = b[14];
      lastControlMs = now;
      if (!enabled) stopMotorsNow();
      break;
    }

    default:
      break;
  }
}

static uint16_t readBatteryMv() {
#if BATTERY_PIN >= 0
  return (uint16_t)(analogReadMilliVolts(BATTERY_PIN) * BATTERY_DIVIDER);
#else
  return 0;
#endif
}

static bool driveFresh(uint32_t now) {
  return driveEverReceived && (now - lastDriveMs) <= DRIVE_TIMEOUT_MS;
}

static void sendTelemetry(uint32_t now) {
  uint8_t t[LEN_TELEMETRY];
  writeHeader(t, T_TELEMETRY, ROBOT_ID, ++txSeq);
  wrU32(t + 6, ownerToken);
  wrU16(t + 10, lastDriveSeq);
  wrU32(t + 12, now);
  noInterrupts();
  int32_t l = encL, r = encR;
  interrupts();
  wrU32(t + 16, (uint32_t)l);
  wrU32(t + 20, (uint32_t)r);
  wrU16(t + 24, (uint16_t)(int16_t)lroundf(imuOk ? yawDeg * 100.f : 0.f));   // CCW positive, (-180, 180]
  wrU16(t + 26, readBatteryMv());
  bool fresh = driveFresh(now);
  uint8_t st = 0;
  if (hasEncoders) st |= ST_HAS_ENCODERS;
  if (imuOk) st |= ST_IMU_VALID;
  if (enabled) { st |= ST_ENABLED; if (!fresh) st |= ST_FAILSAFE; }
  if (fresh) st |= ST_DRIVE_FRESH;
  t[28] = st;
  t[29] = speedCap;
  t[30] = (uint8_t)(int8_t)lroundf(outL);
  t[31] = (uint8_t)(int8_t)lroundf(outR);
  send(t, sizeof t, ownerIp, ownerPort);
}

static void sendBeacon() {
  char msg[96];
  int n = snprintf(msg, sizeof msg, "ARRB|%u|%u|%s|%s|%u|%s|%08lX", (unsigned)VERSION, (unsigned)ROBOT_ID,
                   ROBOT_NAME, ROBOT_COLOR_HEX, (unsigned)CMD_PORT, FW_VERSION, (unsigned long)ownerToken);
  send((const uint8_t*)msg, n, WiFi.broadcastIP(), BEACON_PORT);
}

// ---------------------------------------------------------------- setup / loop
void setup() {
  Serial.begin(115200);

  pinMode(PIN_AIN1, OUTPUT); pinMode(PIN_AIN2, OUTPUT); pinMode(PIN_PWMA, OUTPUT);
  pinMode(PIN_BIN1, OUTPUT); pinMode(PIN_BIN2, OUTPUT); pinMode(PIN_PWMB, OUTPUT);
  pinMode(PIN_STBY, OUTPUT);
  stopMotorsNow();
  digitalWrite(PIN_STBY, HIGH);

#if HAS_RGB_LED
  pinMode(PIN_LED_R, OUTPUT); pinMode(PIN_LED_G, OUTPUT); pinMode(PIN_LED_B, OUTPUT);
#else
  pinMode(PIN_LED, OUTPUT);
#endif
  setLed(0, 0, 0);

  if (hasEncoders) {
    pinMode(ENC_L_A, INPUT_PULLUP); pinMode(ENC_L_B, INPUT_PULLUP);
    pinMode(ENC_R_A, INPUT_PULLUP); pinMode(ENC_R_B, INPUT_PULLUP);
    gpioEncLB = TO_GPIO(ENC_L_B);
    gpioEncRB = TO_GPIO(ENC_R_B);
    attachInterrupt(digitalPinToInterrupt(ENC_L_A), isrEncL, RISING);
    attachInterrupt(digitalPinToInterrupt(ENC_R_A), isrEncR, RISING);
  }

  imuInit();               // before Wi-Fi: the robot must stand still for the gyro bias

  WiFi.persistent(false);  // no flash writes (keeps the IRAM encoder ISRs safe)
  WiFi.mode(WIFI_STA);
  WiFi.setSleep(false);    // modem sleep adds 50-100 ms latency spikes
  WiFi.setAutoReconnect(true);
  WiFi.begin(WIFI_SSID, WIFI_PASSWORD);
  Serial.printf("ARRB robot %u '%s' fw %s - connecting to %s\n", (unsigned)ROBOT_ID, ROBOT_NAME, FW_VERSION,
                WIFI_SSID);

  udp.begin(CMD_PORT);
}

void loop() {
  static uint32_t lastMotorMs = 0, lastTelemetryMs = 0, lastBeaconMs = 0;
  static bool wasConnected = false;
  const uint32_t now = millis();

  bool connected = WiFi.status() == WL_CONNECTED;
  if (connected != wasConnected) {
    wasConnected = connected;
    if (connected) {
      Serial.printf("Wi-Fi up: %s  (cmd port %u)\n", WiFi.localIP().toString().c_str(), (unsigned)CMD_PORT);
    } else {
      Serial.println("Wi-Fi lost -> disabled");
      enabled = false;
      stopMotorsNow();
    }
  }

  // Drain all pending packets.
  uint8_t buf[64];
  int size;
  while ((size = udp.parsePacket()) > 0) {
    int len = udp.read(buf, sizeof buf);
    if (len > 0) handlePacket(buf, (size_t)len, udp.remoteIP(), udp.remotePort(), now);
  }

  // Timeouts.
  if (ownerToken != 0 && (now - lastOwnerMs) > LEASE_MS) {
    Serial.println("lease expired");
    setOwner(0, IPAddress(), 0, now);
  }
  if (enabled && (now - lastControlMs) > CONTROL_TIMEOUT_MS) {
    Serial.println("control heartbeat lost -> disabled");
    enabled = false;
    stopMotorsNow();
  }

  // Motors at 100 Hz: snap to zero when not allowed, otherwise ramp toward the target.
  if (now - lastMotorMs >= MOTOR_PERIOD_MS) {
    float dt = (now - lastMotorMs) / 1000.f;
    lastMotorMs = now;
    bool allowed = ownerToken != 0 && enabled && driveFresh(now) && connected;
    if (!allowed) {
      outL = outR = 0.f;
    } else {
      float tl, tr;
      mix(cmdThrottle, cmdSteer, speedCap, tl, tr);
      float step = RAMP_PCT_PER_S * dt;
      outL += constrain(tl - outL, -step, step);
      outR += constrain(tr - outR, -step, step);
    }
    applyMotors();
  }

  imuUpdate(outL == 0.f && outR == 0.f);

  if (connected && ownerToken != 0 && now - lastTelemetryMs >= TELEMETRY_PERIOD_MS) {
    lastTelemetryMs = now;
    sendTelemetry(now);
  }
  if (connected && now - lastBeaconMs >= BEACON_PERIOD_MS) {
    lastBeaconMs = now;
    sendBeacon();
  }

  updateLed(now);
}
