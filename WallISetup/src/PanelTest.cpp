#include "PanelTest.h"

#include <Adafruit_GFX.h>
#include <Fonts/FreeSans12pt7b.h>
#include <Fonts/FreeSansBold18pt7b.h>
#include <LittleFS.h>
#include <PanelRnd.h>

#include "Epd579.h"
#include "Storage.h"

using namespace walli;
using rnd::Fill;
using rnd::Method;

namespace paneltest {

namespace {
constexpr uint16_t kStripRows = 16;
constexpr gray2::Region kScreen{0, 0, gray2::kWidth, gray2::kHeight};
constexpr gray2::Region kBaseText{0, 0, gray2::kWidth, 136};
constexpr gray2::Region kBaseGreys{0, 136, gray2::kWidth, 136};

bool g_known = false;   // the panel shows storage::kImagePath
uint8_t g_noFlash = 0;

struct Layer {
  Fill fill;
  gray2::Region region;
};

Result failure(const char* err, const char* msg, const char* field = nullptr) {
  Result r;
  r.err = err;
  r.msg = msg;
  r.field = field;
  return r;
}

Result storageFailure() { return failure("storage", "could not write the test picture to flash"); }

// Text that fills the region; the caller keeps only the pixels inside it.
void drawText(GFXcanvas1& g, const gray2::Region& r, int16_t y0) {
  g.fillScreen(1);  // 1 = no ink
  g.setTextColor(0);
  g.setTextWrap(false);
  const int16_t top = int16_t(r.y) - y0;
  const int16_t left = int16_t(r.x) + 6;
  g.setFont(&FreeSansBold18pt7b);
  g.setCursor(left, top + 32);
  g.print("Panel 12:34");
  g.setFont(&FreeSans12pt7b);
  for (int16_t y = 60; y < int16_t(r.h); y += 28) {
    if (top + y < -8 || top + y > kStripRows + 24) continue;  // not in this strip
    g.setCursor(left, top + y);
    g.print("The quick brown fox jumps over the lazy dog 0123456789");
  }
}

// Writes the stored picture with the layers drawn over it to kImageTmp.
bool render(const Layer* layers, size_t count, bool mono) {
  GFXcanvas1 canvas(gray2::kWidth, kStripRows);
  if (canvas.getBuffer() == nullptr) return false;
  File old = LittleFS.open(storage::kImagePath, "r");
  const bool haveOld = old && old.size() == gray2::kImageBytes;
  File out = LittleFS.open(storage::kImageTmp, "w");
  if (!out) return false;

  uint8_t rows[2][gray2::kRowBytes];
  bool ok = true;
  // The file holds plane 0, then plane 1, so everything is drawn twice.
  for (uint8_t plane = 0; plane < 2 && ok; ++plane) {
    int32_t strip = -1;
    const Layer* stripLayer = nullptr;
    for (uint16_t y = 0; y < gray2::kHeight && ok; ++y) {
      for (uint8_t p = 0; p < 2; ++p) {
        memset(rows[p], 0xFF, gray2::kRowBytes);
        if (haveOld) {
          ok = ok && old.seek(gray2::rowOffset(p, y), SeekSet) &&
               old.read(rows[p], gray2::kRowBytes) == gray2::kRowBytes;
        }
      }
      for (size_t i = 0; i < count; ++i) {
        const Layer& layer = layers[i];
        if (!gray2::regionCoversRow(layer.region, y)) continue;
        if (layer.fill == Fill::Text && (strip != y / kStripRows || stripLayer != &layer)) {
          strip = y / kStripRows;
          stripLayer = &layer;
          drawText(canvas, layer.region, int16_t(strip * kStripRows));
        }
        const uint8_t* ink = canvas.getBuffer() + (y % kStripRows) * gray2::kRowBytes;
        const uint16_t first = layer.region.x / 8;
        for (uint16_t bx = first; bx < first + layer.region.w / 8; ++bx) {
          rnd::fillByte(layer.fill, layer.region, bx, y, ink[bx], mono, rows[0][bx], rows[1][bx]);
        }
      }
      ok = ok && out.write(rows[plane], gray2::kRowBytes) == gray2::kRowBytes;
      if ((y & 0x0F) == 0) yield();
    }
  }
  old.close();
  out.close();
  return ok;
}

// Makes the rendered picture the stored one. The picture on the panel is unknown until the refresh succeeds.
bool commit(bool keepPrevious) {
  g_known = false;
  return storage::commitImage(keepPrevious);
}

Result finish(bool shown, bool fullRefresh, uint32_t t0, uint32_t refreshMs) {
  storage::removePreviousImage();
  g_known = shown;
  if (!shown) return failure("display", "the panel did not finish the refresh");
  if (fullRefresh) g_noFlash = 0;
  else if (g_noFlash < 255) ++g_noFlash;
  Result r;
  r.ms = millis() - t0;
  r.refreshMs = refreshMs;
  r.noFlash = g_noFlash;
  return r;
}

Result showScreen(const Layer* layers, size_t count, Method method) {
  const uint32_t t0 = millis();
  const bool noFlash = method == Method::NoFlash;
  if (!render(layers, count, method != Method::Grey4) || !commit(noFlash)) return storageFailure();
  Epd579 epd;
  uint32_t refreshMs = 0;
  bool ok = false;
  switch (method) {
    case Method::Grey4: ok = epd.showFile(storage::kImagePath, &refreshMs); break;
    case Method::Normal: ok = epd.showMono(storage::kImagePath, false, refreshMs); break;
    case Method::Quick: ok = epd.showMono(storage::kImagePath, true, refreshMs); break;
    case Method::NoFlash: ok = epd.showFastFromGrey(storage::kImagePath, storage::kImagePrev, refreshMs); break;
  }
  return finish(ok, !noFlash, t0, refreshMs);
}

Result showRegion(const Layer& layer, uint8_t pulse) {
  const uint32_t t0 = millis();
  if (!render(&layer, 1, false) || !commit(true)) return storageFailure();
  Epd579 epd;
  uint32_t refreshMs = 0;
  const bool ok = layer.fill == Fill::Greys
                      ? epd.showGreyRegion(storage::kImagePath, layer.region, pulse, refreshMs)
                      : epd.showFastFromGrey(storage::kImagePath, storage::kImagePrev, refreshMs);
  return finish(ok, false, t0, refreshMs);
}

Result clean() {
  const uint32_t t0 = millis();
  uint32_t refreshMs = 0;
  Result r;
  for (Fill fill : {Fill::Black, Fill::White}) {
    const Layer layer{fill, kScreen};
    r = showScreen(&layer, 1, Method::Normal);
    if (r.err) return r;
    refreshMs += r.refreshMs;
  }
  r.ms = millis() - t0;
  r.refreshMs = refreshMs;
  return r;
}

bool knownPicture() { return g_known && storage::imageFileComplete(); }

Result needBase() { return failure("no_base", "draw the base picture first"); }
}  // namespace

void pictureChanged(bool known) {
  g_known = known;
  if (known) g_noFlash = 0;
}

Result run(JsonObjectConst req) {
  const char* op = req["op"] | "";
  if (!strcmp(op, "clean")) return clean();
  if (!strcmp(op, "base")) {
    const Layer layers[] = {{Fill::Text, kBaseText}, {Fill::Greys, kBaseGreys}};
    return showScreen(layers, 2, Method::Grey4);
  }

  Layer layer{Fill::Black, kScreen};
  const bool region = !strcmp(op, "region");
  if (!region && strcmp(op, "screen")) return failure("invalid", "unknown test", "op");
  if (!rnd::parseFill(req["fill"], layer.fill)) return failure("invalid", "unknown fill", "fill");

  if (region) {
    layer.region = {req["x"] | uint16_t(0xFFFF), req["y"] | uint16_t(0xFFFF), req["w"] | uint16_t(0),
                    req["h"] | uint16_t(0)};
    if (!gray2::regionValid(layer.region)) {
      return failure("invalid", "x and w must be multiples of 8 and the region inside 792x272", "region");
    }
    const int pulse = req["pulse"] | int(rnd::kDefaultPulse);
    if (pulse < rnd::kMinPulse || pulse > rnd::kMaxPulse) return failure("invalid", "must be 1-15", "pulse");
    if (!knownPicture()) return needBase();
    return showRegion(layer, uint8_t(pulse));
  }

  Method method;
  if (!rnd::parseMethod(req["method"], method)) return failure("invalid", "unknown method", "method");
  if ((method == Method::NoFlash || layer.fill == Fill::Invert) && !knownPicture()) return needBase();
  return showScreen(&layer, 1, method);
}

}  // namespace paneltest
