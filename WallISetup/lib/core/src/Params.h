#pragma once
// Server parameter headers, sleep planning and retry backoff — docs/protocol.md §2.3.

#include <stddef.h>
#include <stdint.h>

namespace walli {

constexpr uint32_t kMinIntervalS = 180;     // Waveshare: refresh interval >= 180 s
constexpr uint32_t kMaxIntervalS = 86400;
constexpr uint32_t kDefaultIntervalS = 900;
constexpr uint32_t kMaxSleepChunkS = 10800; // ESP8266 deep sleep limit is ~3.5 h; use 3 h chunks
constexpr uint32_t kBackoffBaseS = 300;
constexpr size_t kMaxUrlLen = 160;          // bytes, without the terminator

// Strict unsigned decimal parse (digits only, optional surrounding spaces, no overflow).
bool parseUInt(const char* text, uint32_t& out);

uint32_t clampInterval(uint32_t seconds);

bool lowBattValid(uint32_t mv);        // 2800 … 4200
bool battScaleValid(uint32_t mv);      // 1000 … 15000
bool maxFastValid(uint32_t count);      // 1 … 50
bool updateUrlValid(const char* url);  // "http://…", ≤ kMaxUrlLen, host present, visible ASCII only

// True if every character is visible ASCII (0x21…0x7E): no spaces, control or non-ASCII bytes.
bool visibleAscii(const char* text);

constexpr size_t kMaxEncodedLen = 3 * 32;   // a name or SSID (32 bytes) with every byte encoded

// Percent-encodes everything but A-Z a-z 0-9 - . _ ~, for text in a request header. Text that doesn't
// fit into `size` bytes (with the terminator) is cut, never in the middle of an escape.
void percentEncode(const char* text, char* out, size_t size);

// Sleep after a cycle: the interval on success, exponential backoff on failures
// (300 s, 600 s, 1200 s, … capped by the interval, never below 180 s).
uint32_t nextSleepSeconds(uint32_t intervalS, uint8_t consecutiveFailures);

// Sleep after a cycle with an optional one-time interval from the server (0 = none). It counts only
// after a successful cycle; after an error the normal retry delays apply.
uint32_t sleepAfterCycle(uint32_t intervalS, uint32_t oneTimeS, uint8_t consecutiveFailures);

struct SleepPlan {
  uint32_t chunkS;      // sleep now
  uint32_t remainingS;  // still to sleep after this chunk (wake without Wi-Fi)
};

SleepPlan planSleep(uint32_t totalS, uint32_t maxChunkS = kMaxSleepChunkS);

// Battery voltage from a raw A0 reading (0…1023) and the configured full-scale voltage.
uint32_t batteryMilliVolts(uint32_t raw, uint32_t fullScaleMv);

}  // namespace walli
