#pragma once
// Device configuration — docs/protocol.md §3.1.

#include <ArduinoJson.h>
#include <stddef.h>
#include <stdint.h>

#include "Params.h"

namespace walli {

// Maximum string lengths in bytes (UTF-8), without the terminator. The URL limit is kMaxUrlLen.
constexpr size_t kMaxNameLen = 32;
constexpr size_t kMaxSsidLen = 32;
constexpr size_t kMinPassLen = 8;  // or empty = open network
constexpr size_t kMaxPassLen = 63;
constexpr size_t kMaxIpv4Len = 15;
constexpr size_t kMaxTokenLen = 64;

struct Config {
  char name[kMaxNameLen + 1] = "";
  char ssid[kMaxSsidLen + 1] = "";
  char pass[kMaxPassLen + 1] = "";
  char ip[kMaxIpv4Len + 1] = "";
  char gw[kMaxIpv4Len + 1] = "";
  char mask[kMaxIpv4Len + 1] = "";
  char dns[kMaxIpv4Len + 1] = "";
  char url[kMaxUrlLen + 1] = "";
  char pendingUrl[kMaxUrlLen + 1] = "";  // internal: URL announced by X-Url, not yet confirmed
  char token[kMaxTokenLen + 1] = "";
  uint32_t interval = 900;
  uint16_t lowBattMv = 3300;
  uint16_t battScaleMv = 4200;
  uint8_t maxFast = 5;  // fast refreshes in a row before a full one; the server decides with it
};

struct ConfigError {
  const char* field = nullptr;  // protocol key, e.g. "wifi.pass"
  char msg[80] = "";            // human-readable rule
};

// Check every rule of protocol.md §3.1. Returns false and fills `err` on the first violation.
bool validateConfig(const Config& cfg, ConfigError& err);

// Merge a (full or partial) configuration object into a copy of `cfg`, validate, and on
// success replace `cfg`. Secret fields that are absent, empty or "***" keep their value.
// `includeInternal` also accepts internal keys (pendingUrl) — used when loading from flash.
bool applyConfigJson(JsonObjectConst in, Config& cfg, ConfigError& err, bool includeInternal = false);

// Serialise. `forStorage` writes secrets and internal keys in clear text; otherwise secrets
// are replaced by "***" (set) or "" (unset), as the `get` command requires.
// All strings are copied into the document, so `cfg` may be a temporary.
void configToJson(const Config& cfg, JsonObject out, bool forStorage);

// Dotted IPv4 check, e.g. "192.168.1.50".
bool ipv4Valid(const char* text);

// Sets the default name "wallpanel-<last 4 hex of MAC>" if the name is empty.
void applyDefaultName(Config& cfg, const uint8_t mac[6]);

}  // namespace walli
