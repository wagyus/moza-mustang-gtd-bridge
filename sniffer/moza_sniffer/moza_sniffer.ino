// MOZA wheel bus sniffer — ESP32-S3 or classic ESP32 (WROOM-32), Arduino core 3.x
//
// LISTEN-ONLY. Taps up to two data lines of the wheel's RJ11 (6P4C) cable while the
// hub keeps powering the wheel. Nothing is ever transmitted to the wheel.
//
// Wiring (MOZA RJ11 cable: red=GND, green=12V, black=3.3V hub->wheel, yellow=wheel->hub):
//   red    (GND)     -> ESP32 GND            (required, common ground)
//   black  (line A)  -> 1k resistor -> GPIO4 on ESP32-S3 / GPIO16 on classic ESP32-WROOM-32
//   yellow (line B)  -> 1k resistor -> GPIO5 on ESP32-S3 / GPIO17 on classic ESP32-WROOM-32
//   green  (12 V)    -> NOT CONNECTED, ever
//   Board settings for classic ESP32: "ESP32 Dev Module"; Serial Monitor at 921600 baud.
//   If a data line idles at 5 V, use a divider instead (e.g. 2.2k top / 3.3k bottom).
//   ESP32-S3 pins are 3.3 V ONLY. Never connect a power pin to a GPIO.
//   If the two lines mirror each other (differential / RS-485), use a MAX3485
//   module instead and feed its RO output to GPIO4.
//
// Board settings: "ESP32S3 Dev Module", USB CDC On Boot: Enabled.
// Open Serial Monitor (any baud), line ending "Newline". Commands:
//   s           idle-level check + auto baud scan on both lines, then sniff
//   i           idle-level check only
//   A115200     sniff line A at 115200 (append 'i' for inverted, e.g. A115200i)
//   B115200     same for line B
//   d           toggle "only show changed frames" (default on)
//   r           toggle raw hex mode (for non-MOZA framing)
//   h           help

#include <Arduino.h>

#if CONFIG_IDF_TARGET_ESP32S3
static const int PIN_A = 4;        // line A input
static const int PIN_B = 5;        // line B input
static const int TXPIN_A = 6;      // dummy TX pins: leave UNCONNECTED (only set so the
static const int TXPIN_B = 7;      // UART never falls back to a default pin)
static const uint32_t MON_BAUD = 115200;   // native USB: monitor baud does not matter
#else  // classic ESP32 (ESP32-WROOM-32 dev board)
static const int PIN_A = 16;       // line A input
static const int PIN_B = 17;       // line B input
static const int TXPIN_A = 25;     // dummy TX pins: leave UNCONNECTED
static const int TXPIN_B = 26;
static const uint32_t MON_BAUD = 921600;   // set Serial Monitor to 921600
#endif

HardwareSerial UA(1);
HardwareSerial UB(2);

static const uint32_t BAUDS[] = {9600, 19200, 38400, 57600, 115200, 230400, 250000,
                                 460800, 500000, 921600, 1000000, 1500000, 2000000, 3000000};
static const size_t NBAUDS = sizeof(BAUDS) / sizeof(BAUDS[0]);

// Defined up here so the Arduino IDE's auto-generated prototypes can see it
struct Best { uint32_t baud; bool inv; uint32_t valid; };

bool rawMode = false;
bool dedupe = true;
bool activeA = false, activeB = false;

// ---- MOZA frame parser: 7E len grp dev payload[len] chk ; chk = sum(all prior bytes) + 0x0D
struct Parser {
  char tag;
  uint8_t buf[300];
  size_t n = 0;
  uint32_t valid = 0, bad = 0, rawCount = 0;
  explicit Parser(char t) : tag(t) {}
  void reset() { n = 0; valid = 0; bad = 0; }
  void clear() { n = 0; }
  void resync() {
    for (size_t i = 1; i < n; i++) {
      if (buf[i] == 0x7E) { memmove(buf, buf + i, n - i); n -= i; return; }
    }
    n = 0;
  }
  // true when buf[0..n) holds a complete, checksum-valid frame
  bool feed(uint8_t b) {
    if (n == 0 && b != 0x7E) return false;
    if (n >= sizeof(buf)) n = 0;
    buf[n++] = b;
    if (n < 2) return false;
    size_t total = (size_t)buf[1] + 5;
    if (total > sizeof(buf)) { resync(); return false; }
    if (n < total) return false;
    uint8_t sum = 0x0D;
    for (size_t i = 0; i < total - 1; i++) sum += buf[i];
    if (sum == buf[total - 1]) { valid++; return true; }
    bad++;
    resync();
    return false;
  }
};

Parser PA('A'), PB('B');

// ---- change detection, keyed by line + group + device + first payload byte
struct Seen { bool used; char tag; uint8_t grp, dev, cmd; uint32_t hash; };
Seen seen[128];

bool changed(char tag, const uint8_t* f, size_t total) {
  uint8_t grp = f[2], dev = f[3], cmd = total > 5 ? f[4] : 0;
  uint32_t h = 2166136261u;
  for (size_t i = 4; i < total - 1; i++) { h ^= f[i]; h *= 16777619u; }
  for (auto& s : seen) {
    if (s.used && s.tag == tag && s.grp == grp && s.dev == dev && s.cmd == cmd) {
      if (s.hash == h) return false;
      s.hash = h;
      return true;
    }
  }
  for (auto& s : seen) {
    if (!s.used) { s = {true, tag, grp, dev, cmd, h}; return true; }
  }
  return true;
}

void printFrame(char tag, const uint8_t* f, size_t total) {
  Serial.printf("[%c %8lu] grp=%02X dev=%02X |", tag, (unsigned long)millis(), f[2], f[3]);
  for (size_t i = 4; i < total - 1; i++) Serial.printf(" %02X", f[i]);
  if (f[2] == 0x0E && total > 6) {  // text log frames
    Serial.print("  \"");
    for (size_t i = 5; i < total - 1; i++) { char c = (char)f[i]; if (c >= 32 && c < 127) Serial.print(c); }
    Serial.print('"');
  }
  Serial.println();
}

void idleCheck(int pin, char tag) {
  pinMode(pin, INPUT);
  uint32_t hi = 0, total = 0, edges = 0;
  int last = digitalRead(pin);
  uint32_t t0 = micros();
  while (micros() - t0 < 300000) {
    int v = digitalRead(pin);
    hi += v; total++;
    if (v != last) { edges++; last = v; }
  }
  Serial.printf("Line %c (GPIO%d): high %.1f%% of the time, %lu edges in 300 ms%s\n", tag, pin,
                100.0 * hi / total, (unsigned long)edges,
                edges == 0 ? "  (no activity: wrong pin, or idle)" : "");
}

void startLine(HardwareSerial& U, int pin, uint32_t baud, bool inv) {
  U.end();
  U.setRxBufferSize(4096);
  U.begin(baud, SERIAL_8N1, pin, (pin == PIN_A) ? TXPIN_A : TXPIN_B, inv);
}

Best scanLine(HardwareSerial& U, int pin, Parser& P) {
  Best best{0, false, 0};
  Serial.printf("Scanning line %c...\n", P.tag);
  for (size_t k = 0; k < NBAUDS; k++) {
    for (int inv = 0; inv < 2; inv++) {
      startLine(U, pin, BAUDS[k], inv);
      delay(20);
      while (U.available()) U.read();
      P.reset();
      uint32_t bytes = 0, t0 = millis();
      while (millis() - t0 < 500) {
        while (U.available()) { bytes++; if (P.feed(U.read())) P.clear(); }
      }
      if (bytes || P.valid)
        Serial.printf("  %c %7lu%s: %5lu bytes, %3lu good frames, %3lu bad\n", P.tag,
                      (unsigned long)BAUDS[k], inv ? " inv" : "    ", (unsigned long)bytes,
                      (unsigned long)P.valid, (unsigned long)P.bad);
      if (P.valid > best.valid) best = {BAUDS[k], (bool)inv, P.valid};
    }
  }
  U.end();
  return best;
}

void runScan() {
  activeA = activeB = false;
  UA.end(); UB.end();
  idleCheck(PIN_A, 'A');
  idleCheck(PIN_B, 'B');
  Best a = scanLine(UA, PIN_A, PA);
  Best b = scanLine(UB, PIN_B, PB);
  for (auto& s : seen) s.used = false;
  if (a.valid) { startLine(UA, PIN_A, a.baud, a.inv); activeA = true; }
  if (b.valid) { startLine(UB, PIN_B, b.baud, b.inv); activeB = true; }
  PA.reset(); PB.reset();
  Serial.printf("Result: A=%s  B=%s\n",
                a.valid ? (String(a.baud) + (a.inv ? " inv" : "")).c_str() : "no MOZA frames",
                b.valid ? (String(b.baud) + (b.inv ? " inv" : "")).c_str() : "no MOZA frames");
  if (activeA || activeB) Serial.println("Sniffing. Press wheel buttons one at a time.");
  else Serial.println("No MOZA framing found. Try 'r' raw mode with a manual baud, e.g. A115200.");
}

void pump(HardwareSerial& U, Parser& P, bool active) {
  if (!active) return;
  while (U.available()) {
    uint8_t b = U.read();
    if (rawMode) {
      Serial.printf("%02X ", b);
      if (++P.rawCount % 32 == 0) Serial.printf(" <%c\n", P.tag);
      continue;
    }
    if (P.feed(b)) {
      if (!dedupe || P.buf[2] == 0x0E || changed(P.tag, P.buf, P.n)) printFrame(P.tag, P.buf, P.n);
      P.clear();
    }
  }
}

void help() {
  Serial.println(F("MOZA wheel sniffer (listen-only). Commands: s=scan  i=idle check  "
                   "A<baud>[i] / B<baud>[i]=manual  d=toggle changed-only  r=toggle raw  h=help"));
}

void handleCommand(String cmd) {
  cmd.trim();
  if (cmd.length() == 0) return;
  char c0 = cmd[0];
  if ((c0 == 'A' || c0 == 'a' || c0 == 'B' || c0 == 'b') && cmd.length() > 1 && isDigit(cmd[1])) {
    bool inv = cmd.endsWith("i");
    uint32_t baud = (uint32_t)cmd.substring(1).toInt();
    bool lineA = (c0 == 'A' || c0 == 'a');
    if (lineA) { startLine(UA, PIN_A, baud, inv); activeA = true; PA.reset(); }
    else       { startLine(UB, PIN_B, baud, inv); activeB = true; PB.reset(); }
    Serial.printf("Line %c sniffing at %lu%s\n", lineA ? 'A' : 'B', (unsigned long)baud, inv ? " inverted" : "");
  } else if (cmd == "s") runScan();
  else if (cmd == "i") { activeA = activeB = false; UA.end(); UB.end(); idleCheck(PIN_A, 'A'); idleCheck(PIN_B, 'B'); }
  else if (cmd == "d") { dedupe = !dedupe; for (auto& s : seen) s.used = false; Serial.printf("changed-only: %s\n", dedupe ? "on" : "off"); }
  else if (cmd == "r") { rawMode = !rawMode; Serial.printf("raw mode: %s\n", rawMode ? "on" : "off"); }
  else help();
}

String line;

void setup() {
  Serial.begin(MON_BAUD);
  uint32_t t0 = millis();
  while (!Serial && millis() - t0 < 3000) delay(10);
  help();
}

void loop() {
  while (Serial.available()) {
    char c = (char)Serial.read();
    if (c == '\n' || c == '\r') { handleCommand(line); line = ""; }
    else if (line.length() < 32) line += c;
  }
  pump(UA, PA, activeA);
  pump(UB, PB, activeB);
}
