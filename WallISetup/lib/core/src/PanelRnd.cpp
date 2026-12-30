#include "PanelRnd.h"

#include <string.h>

namespace walli {
namespace rnd {

namespace {
constexpr uint8_t kCell = 8;           // checkerboard cell, px
constexpr size_t kLutBlock = 42;       // 6 groups of 7 bytes: repeat, phases A-D, two more repeats
constexpr size_t kLutTrailer = 224;    // frame rate, XON, voltages
constexpr uint8_t kDarken = 0x80;      // voltage code 10, the one black ends with in the 4-grey waveform
constexpr uint8_t kMinBlackFrames = 12;

template <typename T, size_t N>
bool parseName(const char* name, const char* const (&names)[N], T& out) {
  if (name == nullptr) return false;
  for (size_t i = 0; i < N; ++i) {
    if (strcmp(name, names[i]) == 0) {
      out = static_cast<T>(i);
      return true;
    }
  }
  return false;
}

// Four grey bars: side by side, or stacked when the region is too narrow for that.
uint8_t greyLevel(const gray2::Region& r, uint16_t bx, uint16_t y) {
  const uint16_t bytes = r.w / 8;
  return bytes >= 4 ? uint8_t((bx - r.x / 8) * 4 / bytes) : uint8_t(uint32_t(y - r.y) * 4 / r.h);
}
}  // namespace

bool parseFill(const char* name, Fill& out) {
  static const char* const kNames[] = {"black", "white", "invert", "checker", "text", "greys"};
  return parseName(name, kNames, out);
}

bool parseMethod(const char* name, Method& out) {
  static const char* const kNames[] = {"grey4", "normal", "quick", "noflash"};
  return parseName(name, kNames, out);
}

void fillByte(Fill fill, const gray2::Region& r, uint16_t bx, uint16_t y, uint8_t ink, bool mono, uint8_t& p0,
              uint8_t& p1) {
  uint8_t bits = 0x00;
  switch (fill) {
    case Fill::Black: break;
    case Fill::White: bits = 0xFF; break;
    case Fill::Invert: bits = uint8_t(~p1); break;
    case Fill::Checker: bits = ((bx - r.x / 8 + (y - r.y) / kCell) & 1) ? 0xFF : 0x00; break;
    case Fill::Text: bits = ink; break;
    case Fill::Greys: {
      const uint8_t level = greyLevel(r, bx, y);
      if (!mono) {
        p0 = (level & 1) ? 0xFF : 0x00;
        p1 = (level & 2) ? 0xFF : 0x00;
        return;
      }
      static const uint8_t kDots[4][2] = {{0x00, 0x00}, {0x00, 0x55}, {0xFF, 0xAA}, {0xFF, 0xFF}};
      bits = kDots[level][y & 1];
      break;
    }
  }
  p0 = p1 = bits;
}

bool greyRegionLut(uint8_t pulse, const uint8_t base[kLutBytes], uint8_t out[kLutBytes]) {
  if (pulse < kMinPulse || pulse > kMaxPulse) return false;
  const uint8_t black = 3 * pulse > kMinBlackFrames ? uint8_t(3 * pulse) : kMinBlackFrames;
  // One group: phase A darkens all three levels, B dark grey and black, C only black.
  const uint8_t phases[3] = {pulse, pulse, uint8_t(black - 2 * pulse)};
  memset(out, 0, kLutTrailer);
  for (uint8_t level = 0; level < 4; ++level) {
    uint8_t* group = out + (level + 1) * kLutBlock;  // block 0 is VCOM
    group[0] = 1;
    group[5] = 1;
    for (uint8_t i = 0; i < 3; ++i) group[1 + i] = uint8_t(phases[i] | (level + i < 3 ? kDarken : 0));
  }
  memcpy(out + kLutTrailer, base + kLutTrailer, kLutBytes - kLutTrailer);
  return true;
}

}  // namespace rnd
}  // namespace walli
