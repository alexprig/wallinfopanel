#include "Params.h"

#include <string.h>

namespace walli {

bool parseUInt(const char* text, uint32_t& out) {
  if (text == nullptr) return false;
  const char* p = text;
  while (*p == ' ') ++p;
  if (*p < '0' || *p > '9') return false;
  uint64_t v = 0;
  while (*p >= '0' && *p <= '9') {
    v = v * 10 + uint64_t(*p - '0');
    if (v > 0xFFFFFFFFull) return false;
    ++p;
  }
  while (*p == ' ') ++p;
  if (*p != '\0') return false;
  out = uint32_t(v);
  return true;
}

uint32_t clampInterval(uint32_t seconds) {
  if (seconds < kMinIntervalS) return kMinIntervalS;
  if (seconds > kMaxIntervalS) return kMaxIntervalS;
  return seconds;
}

bool maxFastValid(uint32_t count) { return count >= 1 && count <= 50; }
bool lowBattValid(uint32_t mv) { return mv >= 2800 && mv <= 4200; }

bool battScaleValid(uint32_t mv) { return mv >= 1000 && mv <= 15000; }

bool visibleAscii(const char* text) {
  for (const char* p = text; *p != '\0'; ++p) {
    const uint8_t c = uint8_t(*p);  // plain char is unsigned on the ESP8266 but signed on most hosts
    if (c <= ' ' || c >= 0x7F) return false;
  }
  return true;
}

bool updateUrlValid(const char* url) {
  if (url == nullptr) return false;
  const size_t len = strlen(url);
  if (len > kMaxUrlLen) return false;
  if (strncmp(url, "http://", 7) != 0) return false;
  if (len == 7) return false;                    // no host
  const char c = url[7];
  if (c == '/' || c == ':') return false;
  return visibleAscii(url);
}

void percentEncode(const char* text, char* out, size_t size) {
  static const char kHex[] = "0123456789ABCDEF";
  if (size == 0) return;
  size_t n = 0;
  for (const char* p = text; *p != '\0'; ++p) {
    const uint8_t c = uint8_t(*p);
    const bool plain = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' ||
                       c == '.' || c == '_' || c == '~';
    if (n + (plain ? 1 : 3) >= size) break;
    if (plain) {
      out[n++] = char(c);
    } else {
      out[n++] = '%';
      out[n++] = kHex[c >> 4];
      out[n++] = kHex[c & 0x0F];
    }
  }
  out[n] = '\0';
}

uint32_t nextSleepSeconds(uint32_t intervalS, uint8_t consecutiveFailures) {
  const uint32_t interval = clampInterval(intervalS);
  if (consecutiveFailures == 0) return interval;
  const uint8_t shift = consecutiveFailures - 1 > 8 ? 8 : consecutiveFailures - 1;
  const uint32_t backoff = kBackoffBaseS << shift;
  return clampInterval(backoff < interval ? backoff : interval);
}

uint32_t sleepAfterCycle(uint32_t intervalS, uint32_t oneTimeS, uint8_t consecutiveFailures) {
  if (consecutiveFailures == 0 && oneTimeS != 0) return clampInterval(oneTimeS);
  return nextSleepSeconds(intervalS, consecutiveFailures);
}

SleepPlan planSleep(uint32_t totalS, uint32_t maxChunkS) {
  if (maxChunkS == 0) maxChunkS = 1;
  SleepPlan plan;
  plan.chunkS = totalS < maxChunkS ? totalS : maxChunkS;
  plan.remainingS = totalS - plan.chunkS;
  return plan;
}

uint32_t batteryMilliVolts(uint32_t raw, uint32_t fullScaleMv) {
  if (raw > 1023) raw = 1023;
  return (raw * fullScaleMv + 511) / 1023;
}

}  // namespace walli
