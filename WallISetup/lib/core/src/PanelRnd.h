#pragma once
// Test pictures and waveforms for the R&D tests of the setup page.
// Design: docs/specs/2026-12-30-panel-rnd-design.md

#include <stddef.h>
#include <stdint.h>

#include "Gray2.h"

namespace walli {
namespace rnd {

enum class Fill : uint8_t { Black, White, Invert, Checker, Text, Greys };
enum class Method : uint8_t { Grey4, Normal, Quick, NoFlash };

// Names used by the serial protocol. Return false for an unknown name or nullptr.
bool parseFill(const char* name, Fill& out);
bool parseMethod(const char* name, Method& out);

constexpr uint8_t kMinPulse = 1;
constexpr uint8_t kMaxPulse = 15;
constexpr uint8_t kDefaultPulse = 3;

// Replaces 8 pixels (both planes) at image byte column `bx`, row `y`, inside region `r`.
//  - `p0`/`p1` hold the picture before the test, which Invert needs (greys count as black or white there).
//  - `ink` holds the text pixels, 0 = black; only Text uses it.
//  - `mono` shows greys as dots, for the black/white methods.
void fillByte(Fill fill, const gray2::Region& r, uint16_t bx, uint16_t y, uint8_t ink, bool mono, uint8_t& p0,
              uint8_t& p1);

// "Old" bits for the no-flash refresh, which drives only pixels whose old and new bits differ. A grey pixel
// that becomes black or white gets the opposite of its new bit, so it is always driven.
inline uint8_t fastOldByte(uint8_t old0, uint8_t old1, uint8_t new0, uint8_t new1) {
  const uint8_t force = uint8_t((old0 ^ old1) & ~(new0 ^ new1));
  return uint8_t((old1 & ~force) | (~new1 & force));
}

// Waveform size, laid out like epd579_lut.h.
constexpr size_t kLutBytes = 233;

// Waveform that darkens white pixels: light grey for `pulse` frames, dark grey for twice as many, black
// for at least 12. White isn't driven. Trailing timing and voltages come from `base`, the 4-grey waveform.
// Returns false, without touching `out`, when `pulse` is out of range.
bool greyRegionLut(uint8_t pulse, const uint8_t base[kLutBytes], uint8_t out[kLutBytes]);

}  // namespace rnd
}  // namespace walli
