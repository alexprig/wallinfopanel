#include "Epd579.h"

#include <Gray2.h>
#include <LittleFS.h>
#include <PanelRnd.h>
#include <SPI.h>

#include "Log.h"
#include "epd579_lut.h"
#include "pins.h"

using namespace walli;

namespace {
constexpr uint32_t kSpiHz = 4000000;
constexpr uint32_t kBusyTimeoutMs = 15000;   // 4-grey refresh takes ~3.5-4 s
constexpr uint32_t kFastBusyTimeoutMs = 3000; // fast refresh takes ~0.5 s
constexpr uint32_t kInitBusyTimeoutMs = 3000;
constexpr uint16_t kBusySettleMs = 20;       // Waveshare uses 200 ms; 20 ms saves energy, raise if flaky
constexpr uint8_t kSpiPins[] = {14, 13};     // SCK, MOSI

const SPISettings kSpi(kSpiHz, MSBFIRST, SPI_MODE0);

// ESP8266 SPI.writeBytes() reads its source as 32-bit words, so the pointer MUST be 4-byte
// aligned — an unaligned one (e.g. row + 49 for the slave half) raises Exception 9.
// Every SPI data write goes through this helper, which copies via an aligned bounce buffer.
void spiWriteAligned(const uint8_t* data, size_t len) {
  alignas(4) uint8_t chunk[64];  // writeBytes() moves at most 64 bytes per FIFO load anyway
  while (len > 0) {
    const size_t n = len < sizeof chunk ? len : sizeof chunk;
    memcpy(chunk, data, n);
    SPI.writeBytes(chunk, n);
    data += n;
    len -= n;
  }
}

// Idle state while the panel is unpowered. DC (GPIO0) is a boot strap pin that must read
// HIGH at the next deep-sleep wake, so it is released to the board's pull-up instead of
// being driven LOW. CS (GPIO15) LOW matches its boot strap requirement.
void allLinesLow() {
  for (uint8_t p : {PIN_EPD_CS, PIN_EPD_RST, kSpiPins[0], kSpiPins[1]}) {
    pinMode(p, OUTPUT);
    digitalWrite(p, LOW);
  }
  pinMode(PIN_EPD_DC, INPUT);
}

bool readRow(File& f, uint8_t plane, uint16_t y, uint8_t* row) {
  return f.seek(gray2::rowOffset(plane, y), SeekSet) && f.read(row, gray2::kRowBytes) == gray2::kRowBytes;
}
}  // namespace

void Epd579::powerOn() {
  pinMode(PIN_EPD_BUSY, INPUT);
  pinMode(PIN_EPD_PWR, OUTPUT);
  digitalWrite(PIN_EPD_PWR, HIGH);
  delay(10);
  pinMode(PIN_EPD_CS, OUTPUT);
  digitalWrite(PIN_EPD_CS, HIGH);
  pinMode(PIN_EPD_DC, OUTPUT);
  digitalWrite(PIN_EPD_DC, HIGH);
  pinMode(PIN_EPD_RST, OUTPUT);
  digitalWrite(PIN_EPD_RST, HIGH);
  SPI.begin();
}

void Epd579::powerOff() {
  SPI.end();
  allLinesLow();
  pinMode(PIN_EPD_PWR, OUTPUT);
  digitalWrite(PIN_EPD_PWR, LOW);
}

void Epd579::reset() {
  digitalWrite(PIN_EPD_RST, HIGH);
  delay(20);
  digitalWrite(PIN_EPD_RST, LOW);
  delay(2);
  digitalWrite(PIN_EPD_RST, HIGH);
  delay(20);
}

bool Epd579::waitIdle(uint32_t timeoutMs) {
  const uint32_t start = millis();
  while (digitalRead(PIN_EPD_BUSY) == HIGH) {  // HIGH = busy
    if (millis() - start > timeoutMs) {
      LOGF("EPD busy timeout after %lu ms\n", static_cast<unsigned long>(timeoutMs));
      return false;
    }
    delay(10);
  }
  delay(kBusySettleMs);
  return true;
}

void Epd579::command(uint8_t cmd) {
  SPI.beginTransaction(kSpi);
  digitalWrite(PIN_EPD_DC, LOW);
  digitalWrite(PIN_EPD_CS, LOW);
  SPI.transfer(cmd);
  digitalWrite(PIN_EPD_CS, HIGH);
  SPI.endTransaction();
}

void Epd579::data(uint8_t value) { data(&value, 1); }

void Epd579::data(const uint8_t* buf, size_t len) {
  SPI.beginTransaction(kSpi);
  digitalWrite(PIN_EPD_DC, HIGH);
  digitalWrite(PIN_EPD_CS, LOW);
  spiWriteAligned(buf, len);
  digitalWrite(PIN_EPD_CS, HIGH);
  SPI.endTransaction();
}

void Epd579::commandWithData(uint8_t cmd, std::initializer_list<uint8_t> bytes) {
  command(cmd);
  for (uint8_t b : bytes) data(b);
}

bool Epd579::begin() {
  reset();
  if (!waitIdle(kInitBusyTimeoutMs)) return false;
  command(0x12);  // software reset / power on
  return waitIdle(kInitBusyTimeoutMs);
}

bool Epd579::setWindows() {
  // Master controller (left half): X increment, Y decrement; RAM window 400 x 272.
  commandWithData(0x11, {0x01});
  commandWithData(0x44, {0x00, 0x31});
  commandWithData(0x45, {0x0F, 0x01, 0x00, 0x00});
  commandWithData(0x4E, {0x00});
  commandWithData(0x4F, {0x0F, 0x01});
  if (!waitIdle(kInitBusyTimeoutMs)) return false;

  // Slave controller (right half, mirrored X).
  commandWithData(0x91, {0x00});
  commandWithData(0xC4, {0x31, 0x00});
  commandWithData(0xC5, {0x0F, 0x01, 0x00, 0x00});
  commandWithData(0xCE, {0x31});
  commandWithData(0xCF, {0x0F, 0x01});
  return true;
}

void Epd579::loadLut(const uint8_t* lut) {
  command(0x32);
  data(lut, 227);
  commandWithData(0x3F, {lut[227]});
  commandWithData(0x03, {lut[228]});
  commandWithData(0x04, {lut[229], lut[230], lut[231]});
  commandWithData(0x2C, {lut[232]});
}

bool Epd579::init4Gray() {
  if (!begin()) return false;
  commandWithData(0x0C, {0x8B, 0x9C, 0xA6, 0x0F});  // booster soft start
  commandWithData(0x3C, {0x81});                    // border waveform
  if (!waitIdle(kInitBusyTimeoutMs)) return false;

  if (!setWindows()) return false;

  loadLut(EPD579_LUT_4GRAY);
  return true;
}

bool Epd579::writeHalf(uint8_t cmd, uint8_t firstByte, const RowSource& source) {
  uint8_t row[gray2::kRowBytes];
  command(cmd);
  SPI.beginTransaction(kSpi);
  digitalWrite(PIN_EPD_DC, HIGH);
  digitalWrite(PIN_EPD_CS, LOW);
  bool ok = true;
  for (uint16_t y = 0; y < gray2::kHeight && ok; ++y) {
    ok = source(y, row);
    if (ok) spiWriteAligned(row + firstByte, gray2::kHalfBytes);  // +49 is unaligned
    if ((y & 0x1F) == 0) yield();
  }
  digitalWrite(PIN_EPD_CS, HIGH);
  SPI.endTransaction();
  if (!ok) LOGF("EPD: image file read failed\n");
  return ok;
}

bool Epd579::writeRam(uint8_t cmd, const RowSource& source) {
  return writeHalf(cmd, 0, source) && writeHalf(cmd | 0x80, gray2::kSlaveFirstByte, source);
}

bool Epd579::writePlane(File& f, uint8_t cmd, uint8_t plane, uint8_t firstByte) {
  return writeHalf(cmd, firstByte, [&](uint16_t y, uint8_t* row) { return readRow(f, plane, y, row); });
}

bool Epd579::writeImage(File& f) {
  // Plane 0 (bit 0) -> 0x24/0xA4, plane 1 (bit 1) -> 0x26/0xA6 (docs/protocol.md §1).
  return writePlane(f, 0x24, 0, 0) && writePlane(f, 0x26, 1, 0) &&
         writePlane(f, 0xA4, 0, gray2::kSlaveFirstByte) && writePlane(f, 0xA6, 1, gray2::kSlaveFirstByte);
}

bool Epd579::refresh() {
  commandWithData(0x22, {0xCF});  // display update control: 4-grey
  command(0x20);                  // master activation
  delay(1);                       // >= 200 us before polling BUSY
  return waitIdle(kBusyTimeoutMs);
}

void Epd579::sleep() {
  commandWithData(0x10, {0x01});  // deep sleep mode 1
  delay(5);
}

bool Epd579::showFile(const char* path, uint32_t* refreshMs) {
  File f = LittleFS.open(path, "r");
  if (!f || f.size() != gray2::kImageBytes) {
    LOGF("EPD: %s missing or wrong size\n", path);
    return false;
  }
  [[maybe_unused]] const uint32_t t0 = millis();
  powerOn();
  bool ok = init4Gray() && writeImage(f);
  const uint32_t refreshStart = millis();
  ok = ok && refresh();
  if (refreshMs) *refreshMs = millis() - refreshStart;
  f.close();
  if (ok) sleep();
  powerOff();
  LOGF("EPD: show %s %s in %lu ms\n", path, ok ? "ok" : "FAILED", static_cast<unsigned long>(millis() - t0));
  return ok;
}

bool Epd579::showFast(const char* newPath, const char* oldPath) {
  File now = LittleFS.open(newPath, "r");
  File old = LittleFS.open(oldPath, "r");
  if (!now || !old || now.size() != gray2::kImageBytes || old.size() != gray2::kImageBytes) {
    LOGF("EPD: %s or %s missing or wrong size\n", newPath, oldPath);
    return false;
  }
  [[maybe_unused]] const uint32_t t0 = millis();
  powerOn();
  bool ok = begin() && setWindows();
  if (ok) {
    commandWithData(0x18, {0x80});  // built-in temperature sensor: it selects the built-in waveform
    // RAM 0x24 = new, 0x26 = old. Plane 1 alone is right for both: black and white have equal bits in
    // both planes, and an unchanged grey has the same bit in the old and the new image.
    ok = writePlane(now, 0x24, 1, 0) && writePlane(old, 0x26, 1, 0) &&
         writePlane(now, 0xA4, 1, gray2::kSlaveFirstByte) && writePlane(old, 0xA6, 1, gray2::kSlaveFirstByte);
  }
  now.close();
  old.close();
  if (ok) {
    commandWithData(0x3C, {0x80});        // border: leave it alone
    commandWithData(0x21, {0x00, 0x10});  // use both RAMs as they are, two controllers
    commandWithData(0x22, {0xFF});        // partial update with the built-in waveform
    command(0x20);                        // master activation
    delay(1);                             // >= 200 us before polling BUSY
    ok = waitIdle(kFastBusyTimeoutMs);
  }
  if (ok) sleep();
  powerOff();
  LOGF("EPD: fast %s in %lu ms\n", ok ? "ok" : "FAILED", static_cast<unsigned long>(millis() - t0));
  return ok;
}

// ------------------------------------------------------------------ R&D tests

bool Epd579::activate(uint8_t mode, uint32_t timeoutMs, uint32_t& refreshMs) {
  commandWithData(0x22, {mode});
  command(0x20);  // master activation
  const uint32_t t0 = millis();
  delay(1);       // >= 200 us before polling BUSY
  const bool ok = waitIdle(timeoutMs);
  refreshMs += millis() - t0;
  return ok;
}

bool Epd579::finish(bool ok) {
  if (ok) sleep();
  powerOff();
  return ok;
}

bool Epd579::showMono(const char* path, bool quick, uint32_t& refreshMs) {
  refreshMs = 0;
  File f = LittleFS.open(path, "r");
  if (!f || f.size() != gray2::kImageBytes) return false;
  powerOn();
  bool ok = begin();
  if (ok) commandWithData(0x18, {0x80});  // built-in temperature sensor
  if (ok && quick) {
    // Waveshare's fast mode: at a pretended 100 degrees C the controller picks a shorter waveform.
    uint32_t loadMs = 0;
    ok = activate(0xB1, kInitBusyTimeoutMs, loadMs);
    if (ok) {
      commandWithData(0x1A, {0x64, 0x00});
      ok = activate(0x91, kInitBusyTimeoutMs, loadMs);
    }
  }
  const RowSource image = [&](uint16_t y, uint8_t* row) { return readRow(f, 1, y, row); };
  ok = ok && setWindows() && writeRam(0x24, image) && writeRam(0x26, image);
  if (ok) {
    commandWithData(0x21, {0x40, 0x10});  // ignore the old picture, two controllers
    ok = activate(quick ? 0xC7 : 0xF7, kBusyTimeoutMs, refreshMs);
  }
  return finish(ok);
}

// Same sequence as showFast.
bool Epd579::noFlashPass(const RowSource& now, const RowSource& old, uint32_t& refreshMs) {
  if (!begin() || !setWindows()) return false;
  commandWithData(0x18, {0x80});
  if (!writeRam(0x24, now) || !writeRam(0x26, old)) return false;
  commandWithData(0x3C, {0x80});
  commandWithData(0x21, {0x00, 0x10});
  return activate(0xFF, kFastBusyTimeoutMs, refreshMs);
}

bool Epd579::showFastFromGrey(const char* newPath, const char* oldPath, uint32_t& refreshMs) {
  refreshMs = 0;
  File now = LittleFS.open(newPath, "r");
  File old = LittleFS.open(oldPath, "r");
  if (!now || !old || now.size() != gray2::kImageBytes || old.size() != gray2::kImageBytes) return false;
  powerOn();
  const RowSource newRow = [&](uint16_t y, uint8_t* row) { return readRow(now, 1, y, row); };
  const RowSource oldRow = [&](uint16_t y, uint8_t* row) {
    uint8_t old0[gray2::kRowBytes], new0[gray2::kRowBytes], new1[gray2::kRowBytes];
    if (!readRow(old, 0, y, old0) || !readRow(old, 1, y, row) || !readRow(now, 0, y, new0) ||
        !readRow(now, 1, y, new1)) {
      return false;
    }
    for (uint8_t i = 0; i < gray2::kRowBytes; ++i) row[i] = rnd::fastOldByte(old0[i], row[i], new0[i], new1[i]);
    return true;
  };
  return finish(noFlashPass(newRow, oldRow, refreshMs));
}

bool Epd579::showGreyRegion(const char* path, const gray2::Region& region, uint8_t pulse, uint32_t& refreshMs) {
  refreshMs = 0;
  uint8_t lut[rnd::kLutBytes];
  File f = LittleFS.open(path, "r");
  if (!f || f.size() != gray2::kImageBytes || !rnd::greyRegionLut(pulse, EPD579_LUT_4GRAY, lut)) return false;

  // The picture with the region filled with `value`: equal bytes in both RAMs outside it, so only the
  // region is driven.
  const auto filled = [&](uint8_t value) -> RowSource {
    return [&f, &region, value](uint16_t y, uint8_t* row) {
      if (!readRow(f, 1, y, row)) return false;
      if (gray2::regionCoversRow(region, y)) memset(row + region.x / 8, value, region.w / 8);
      return true;
    };
  };
  // The region's levels, with white (= not driven) everywhere else.
  const auto levels = [&](uint8_t plane) -> RowSource {
    return [&f, &region, plane](uint16_t y, uint8_t* row) {
      if (!gray2::regionCoversRow(region, y)) {
        memset(row, 0xFF, gray2::kRowBytes);
        return true;
      }
      if (!readRow(f, plane, y, row)) return false;
      const uint8_t first = region.x / 8, end = first + region.w / 8;
      memset(row, 0xFF, first);
      memset(row + end, 0xFF, gray2::kRowBytes - end);
      return true;
    };
  };

  powerOn();
  bool ok = noFlashPass(filled(0x00), filled(0xFF), refreshMs) &&  // all black, then all white: an even start
            noFlashPass(filled(0xFF), filled(0x00), refreshMs) && begin();
  if (ok) {
    commandWithData(0x0C, {0x8B, 0x9C, 0xA6, 0x0F});  // booster soft start, as for 4-grey
    commandWithData(0x3C, {0x80});                    // border: leave it alone
    ok = waitIdle(kInitBusyTimeoutMs) && setWindows();
  }
  if (ok) {
    loadLut(lut);
    ok = writeRam(0x24, levels(0)) && writeRam(0x26, levels(1)) && activate(0xCF, kBusyTimeoutMs, refreshMs);
  }
  return finish(ok);
}
