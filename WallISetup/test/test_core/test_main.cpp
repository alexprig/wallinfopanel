// Host-side unit tests for the hardware-independent core (pio test -e native).

#include <unity.h>

#include <ArduinoJson.h>
#include <string.h>

#include "Config.h"
#include "Errors.h"
#include "Gray2.h"
#include "PanelRnd.h"
#include "Params.h"
#include "BootMode.h"

using namespace walli;

void setUp() {}
void tearDown() {}

// ------------------------------------------------------------------ gray2

static void test_geometry_constants() {
  TEST_ASSERT_EQUAL_UINT32(99, gray2::kRowBytes);
  TEST_ASSERT_EQUAL_UINT32(26928, gray2::kPlaneBytes);
  TEST_ASSERT_EQUAL_UINT32(53856, gray2::kImageBytes);
  // Slave half ends exactly at the last row byte.
  TEST_ASSERT_EQUAL_UINT32(gray2::kRowBytes, gray2::kSlaveFirstByte + gray2::kHalfBytes);
}

static void test_pack_byte_levels() {
  uint8_t p0, p1;
  const uint8_t white[8] = {3, 3, 3, 3, 3, 3, 3, 3};
  gray2::packByte(white, p0, p1);
  TEST_ASSERT_EQUAL_HEX8(0xFF, p0);
  TEST_ASSERT_EQUAL_HEX8(0xFF, p1);

  // Leftmost pixel light grey (2 = 0b10) -> only plane 1, bit 7.
  const uint8_t lightFirst[8] = {2, 0, 0, 0, 0, 0, 0, 0};
  gray2::packByte(lightFirst, p0, p1);
  TEST_ASSERT_EQUAL_HEX8(0x00, p0);
  TEST_ASSERT_EQUAL_HEX8(0x80, p1);

  // Rightmost pixel dark grey (1 = 0b01) -> only plane 0, bit 0.
  const uint8_t darkLast[8] = {0, 0, 0, 0, 0, 0, 0, 1};
  gray2::packByte(darkLast, p0, p1);
  TEST_ASSERT_EQUAL_HEX8(0x01, p0);
  TEST_ASSERT_EQUAL_HEX8(0x00, p1);
}

static void test_parse_region_valid() {
  gray2::Region r;
  TEST_ASSERT_TRUE(gray2::parseRegion("8,10,64,20", r));
  TEST_ASSERT_EQUAL_UINT16(8, r.x);
  TEST_ASSERT_EQUAL_UINT16(10, r.y);
  TEST_ASSERT_EQUAL_UINT16(64, r.w);
  TEST_ASSERT_EQUAL_UINT16(20, r.h);
  TEST_ASSERT_TRUE(gray2::parseRegion(" 0 , 0 , 792 , 272 ", r));
  TEST_ASSERT_TRUE(gray2::parseRegion("784,271,8,1", r));  // last byte column, last row
}

static void test_parse_region_invalid() {
  gray2::Region r;
  TEST_ASSERT_FALSE(gray2::parseRegion("4,0,8,1", r));      // x not on 8-px grid
  TEST_ASSERT_FALSE(gray2::parseRegion("0,0,12,1", r));     // w not multiple of 8
  TEST_ASSERT_FALSE(gray2::parseRegion("0,0,0,1", r));      // empty
  TEST_ASSERT_FALSE(gray2::parseRegion("0,0,8,0", r));      // empty
  TEST_ASSERT_FALSE(gray2::parseRegion("792,0,8,1", r));    // outside
  TEST_ASSERT_FALSE(gray2::parseRegion("0,200,8,73", r));   // y+h > 272
  TEST_ASSERT_FALSE(gray2::parseRegion("0,0,8", r));        // missing field
  TEST_ASSERT_FALSE(gray2::parseRegion("0,0,8,1,5", r));    // extra field
  TEST_ASSERT_FALSE(gray2::parseRegion("a,0,8,1", r));
  TEST_ASSERT_FALSE(gray2::parseRegion("-8,0,8,1", r));
  TEST_ASSERT_FALSE(gray2::parseRegion("", r));
  TEST_ASSERT_FALSE(gray2::parseRegion(nullptr, r));
}

static void test_region_body() {
  gray2::Region r;
  TEST_ASSERT_TRUE(gray2::parseRegion("16,2,24,3", r));
  TEST_ASSERT_EQUAL_UINT32(2 * 3 * 3, gray2::regionBodyBytes(r));

  TEST_ASSERT_TRUE(gray2::parseRegion("0,0,792,272", r));
  TEST_ASSERT_EQUAL_UINT32(gray2::kImageBytes, gray2::regionBodyBytes(r));
}

static void test_parse_regions_valid() {
  gray2::RegionList list;
  TEST_ASSERT_TRUE(gray2::parseRegions("8,200,24,10;696,5,24,10", list));
  TEST_ASSERT_EQUAL_UINT8(2, list.count);
  TEST_ASSERT_EQUAL_UINT16(696, list.items[1].x);
  TEST_ASSERT_EQUAL_UINT32(2 * (3 * 10 + 3 * 10), gray2::regionsBodyBytes(list));
  // Same column, one above the other; touching is not overlapping.
  TEST_ASSERT_TRUE(gray2::parseRegions("0,0,8,10;0,10,8,10;8,0,8,20", list));
  TEST_ASSERT_EQUAL_UINT8(3, list.count);
  TEST_ASSERT_TRUE(gray2::parseRegions("0,0,8,1;8,0,8,1;16,0,8,1;24,0,8,1;32,0,8,1;40,0,8,1;48,0,8,1;56,0,8,1", list));
  TEST_ASSERT_EQUAL_UINT8(8, list.count);
}

static void test_parse_regions_invalid() {
  gray2::RegionList list;
  TEST_ASSERT_FALSE(gray2::parseRegions("", list));
  TEST_ASSERT_FALSE(gray2::parseRegions(nullptr, list));
  TEST_ASSERT_FALSE(gray2::parseRegions("0,0,8,1;", list));
  TEST_ASSERT_FALSE(gray2::parseRegions(";0,0,8,1", list));
  TEST_ASSERT_FALSE(gray2::parseRegions("0,0,8,1,8,0,8,1", list));
  TEST_ASSERT_FALSE(gray2::parseRegions("0,0,8,1;4,0,8,1", list));      // second one off the grid
  TEST_ASSERT_FALSE(gray2::parseRegions("0,0,16,10;8,9,8,5", list));    // overlap
  TEST_ASSERT_FALSE(gray2::parseRegions("8,0,8,1;0,0,8,1", list));      // not left to right
  TEST_ASSERT_FALSE(gray2::parseRegions(
      "0,0,8,1;8,0,8,1;16,0,8,1;24,0,8,1;32,0,8,1;40,0,8,1;48,0,8,1;56,0,8,1;64,0,8,1", list));  // 9
}

static uint8_t oldByte(uint32_t i) { return uint8_t(i * 31 + 7); }
static uint8_t newByte(uint32_t i) { return uint8_t(i * 17 + 101); }

// Builds a body the way protocol.md §1.1 describes it and patches a whole image with it.
static void test_patch_rows_rebuilds_the_image() {
  gray2::RegionList list;
  TEST_ASSERT_TRUE(gray2::parseRegions("8,3,16,4;400,0,392,5;784,100,8,172", list));

  static uint8_t body[gray2::kImageBytes];
  uint32_t n = 0;
  for (uint8_t plane = 0; plane < 2; ++plane)
    for (uint16_t y = 0; y < gray2::kHeight; ++y)
      for (uint8_t k = 0; k < list.count; ++k) {
        const gray2::Region& r = list.items[k];
        if (y < r.y || y >= r.y + r.h) continue;
        for (uint16_t b = 0; b < r.w / 8; ++b) body[n++] = newByte(gray2::rowOffset(plane, y) + r.x / 8 + b);
      }
  TEST_ASSERT_EQUAL_UINT32(gray2::regionsBodyBytes(list), n);

  uint32_t used = 0;
  auto read = [&](uint8_t* dst, size_t len) {
    if (used + len > n) return false;
    memcpy(dst, body + used, len);
    used += uint32_t(len);
    return true;
  };
  for (uint8_t plane = 0; plane < 2; ++plane)
    for (uint16_t y = 0; y < gray2::kHeight; ++y) {
      uint8_t row[gray2::kRowBytes];
      const uint32_t at = gray2::rowOffset(plane, y);
      for (uint16_t b = 0; b < gray2::kRowBytes; ++b) row[b] = oldByte(at + b);
      TEST_ASSERT_TRUE(gray2::patchRow(row, y, list, read));
      for (uint16_t b = 0; b < gray2::kRowBytes; ++b) {
        bool inside = false;
        for (uint8_t k = 0; k < list.count; ++k) {
          const gray2::Region& r = list.items[k];
          inside |= y >= r.y && y < r.y + r.h && b >= r.x / 8 && b < (r.x + r.w) / 8;
        }
        TEST_ASSERT_EQUAL_UINT8(inside ? newByte(at + b) : oldByte(at + b), row[b]);
      }
    }
  TEST_ASSERT_EQUAL_UINT32(n, used);
}

static void test_patch_row_reports_a_short_body() {
  gray2::RegionList list;
  TEST_ASSERT_TRUE(gray2::parseRegions("0,5,8,1", list));
  uint8_t row[gray2::kRowBytes] = {0};
  auto fail = [](uint8_t*, size_t) { return false; };
  TEST_ASSERT_TRUE(gray2::patchRow(row, 4, list, fail));  // not covered: nothing to read
  TEST_ASSERT_FALSE(gray2::patchRow(row, 5, list, fail));
}

static void test_one_time_interval() {
  TEST_ASSERT_EQUAL_UINT32(900, sleepAfterCycle(900, 0, 0));
  TEST_ASSERT_EQUAL_UINT32(28800, sleepAfterCycle(900, 28800, 0));
  TEST_ASSERT_EQUAL_UINT32(180, sleepAfterCycle(900, 5, 0));
  TEST_ASSERT_EQUAL_UINT32(nextSleepSeconds(900, 1), sleepAfterCycle(900, 28800, 1));  // after an error: retry soon
}

// ------------------------------------------------------------------ params

static void test_parse_uint() {
  uint32_t v = 0;
  TEST_ASSERT_TRUE(parseUInt("900", v));
  TEST_ASSERT_EQUAL_UINT32(900, v);
  TEST_ASSERT_TRUE(parseUInt(" 4294967295 ", v));
  TEST_ASSERT_EQUAL_UINT32(4294967295u, v);
  TEST_ASSERT_FALSE(parseUInt("4294967296", v));
  TEST_ASSERT_FALSE(parseUInt("-1", v));
  TEST_ASSERT_FALSE(parseUInt("12a", v));
  TEST_ASSERT_FALSE(parseUInt("", v));
  TEST_ASSERT_FALSE(parseUInt(nullptr, v));
}

static void test_clamp_interval() {
  TEST_ASSERT_EQUAL_UINT32(180, clampInterval(0));
  TEST_ASSERT_EQUAL_UINT32(180, clampInterval(60));
  TEST_ASSERT_EQUAL_UINT32(900, clampInterval(900));
  TEST_ASSERT_EQUAL_UINT32(86400, clampInterval(100000));
}

static void test_backoff() {
  TEST_ASSERT_EQUAL_UINT32(900, nextSleepSeconds(900, 0));
  TEST_ASSERT_EQUAL_UINT32(300, nextSleepSeconds(900, 1));
  TEST_ASSERT_EQUAL_UINT32(600, nextSleepSeconds(900, 2));
  TEST_ASSERT_EQUAL_UINT32(900, nextSleepSeconds(900, 3));   // capped by interval
  TEST_ASSERT_EQUAL_UINT32(76800, nextSleepSeconds(86400, 9));
  TEST_ASSERT_EQUAL_UINT32(76800, nextSleepSeconds(86400, 200));  // shift capped, no overflow
  TEST_ASSERT_EQUAL_UINT32(180, nextSleepSeconds(180, 1));
}

static void test_plan_sleep() {
  SleepPlan p = planSleep(900);
  TEST_ASSERT_EQUAL_UINT32(900, p.chunkS);
  TEST_ASSERT_EQUAL_UINT32(0, p.remainingS);
  p = planSleep(36000);
  TEST_ASSERT_EQUAL_UINT32(10800, p.chunkS);
  TEST_ASSERT_EQUAL_UINT32(25200, p.remainingS);
  p = planSleep(10800);
  TEST_ASSERT_EQUAL_UINT32(10800, p.chunkS);
  TEST_ASSERT_EQUAL_UINT32(0, p.remainingS);
}

static void test_url_valid() {
  TEST_ASSERT_TRUE(updateUrlValid("http://192.168.1.10:5080/api/panel/livingroom"));
  TEST_ASSERT_TRUE(updateUrlValid("http://server/api/panel/a"));
  TEST_ASSERT_FALSE(updateUrlValid("https://server/api/panel/a"));
  TEST_ASSERT_FALSE(updateUrlValid("http://"));
  TEST_ASSERT_FALSE(updateUrlValid("http:///x"));
  TEST_ASSERT_FALSE(updateUrlValid("http://a b/"));
  TEST_ASSERT_FALSE(updateUrlValid("http://h/\xC3\xA9"));  // same result whether char is signed or not
  char longUrl[200];
  memset(longUrl, 'a', sizeof longUrl);
  memcpy(longUrl, "http://", 7);
  longUrl[161] = '\0';
  TEST_ASSERT_FALSE(updateUrlValid(longUrl));
  longUrl[160] = '\0';
  TEST_ASSERT_TRUE(updateUrlValid(longUrl));
}

static void test_percent_encode() {
  char out[kMaxEncodedLen + 1];
  percentEncode("wallpanel-3fa2", out, sizeof out);
  TEST_ASSERT_EQUAL_STRING("wallpanel-3fa2", out);
  percentEncode("K\xC3\xBC" "che +1", out, sizeof out);
  TEST_ASSERT_EQUAL_STRING("K%C3%BCche%20%2B1", out);
  percentEncode("100%\r\n", out, sizeof out);  // no line break may reach a header
  TEST_ASSERT_EQUAL_STRING("100%25%0D%0A", out);
  percentEncode("", out, sizeof out);
  TEST_ASSERT_EQUAL_STRING("", out);

  char longest[kMaxNameLen + 1];
  memset(longest, 0xFF, kMaxNameLen);
  longest[kMaxNameLen] = '\0';
  percentEncode(longest, out, sizeof out);
  TEST_ASSERT_EQUAL_UINT32(kMaxEncodedLen, strlen(out));
}

static void test_percent_encode_small_buffer() {
  char out[8];
  memset(out, 'x', sizeof out);
  percentEncode("ab  ", out, 7);  // room for 6 characters: no half escape
  TEST_ASSERT_EQUAL_STRING("ab%20", out);
  TEST_ASSERT_EQUAL_CHAR('x', out[7]);
}

static void test_battery_mv() {
  TEST_ASSERT_EQUAL_UINT32(4200, batteryMilliVolts(1023, 4200));
  TEST_ASSERT_EQUAL_UINT32(0, batteryMilliVolts(0, 4200));
  TEST_ASSERT_EQUAL_UINT32(2100, batteryMilliVolts(511, 4200) + 2);  // rounding: 2098
  TEST_ASSERT_EQUAL_UINT32(4200, batteryMilliVolts(5000, 4200));     // clamped raw
}

// ------------------------------------------------------------------ errors

static void test_error_names() {
  TEST_ASSERT_EQUAL_STRING("wifi_auth", errName(Err::WifiAuth));
  TEST_ASSERT_EQUAL_UINT8(4, errBlinks(Err::WifiAuth));
  TEST_ASSERT_EQUAL_UINT8(0, errBlinks(Err::Ok));
  Err e;
  TEST_ASSERT_TRUE(errFromName("display", e));
  TEST_ASSERT_TRUE(e == Err::Display);
  TEST_ASSERT_FALSE(errFromName("nope", e));
}

// ------------------------------------------------------------------ config

static Config validConfig() {
  Config c;
  strcpy(c.name, "livingroom");
  strcpy(c.ssid, "Home");
  strcpy(c.pass, "secret123");
  strcpy(c.url, "http://192.168.1.10:5080/api/panel/livingroom");
  strcpy(c.token, "tok");
  return c;
}

static void test_ipv4() {
  TEST_ASSERT_TRUE(ipv4Valid("192.168.1.50"));
  TEST_ASSERT_TRUE(ipv4Valid("0.0.0.0"));
  TEST_ASSERT_FALSE(ipv4Valid("256.1.1.1"));
  TEST_ASSERT_FALSE(ipv4Valid("1.1.1"));
  TEST_ASSERT_FALSE(ipv4Valid("1.1.1.1.1"));
  TEST_ASSERT_FALSE(ipv4Valid("01.1.1.1"));
  TEST_ASSERT_FALSE(ipv4Valid(""));
}

static void test_validate_ok_and_rules() {
  ConfigError err;
  Config c = validConfig();
  TEST_ASSERT_TRUE(validateConfig(c, err));

  c = validConfig();
  c.pass[0] = '\0';  // open network allowed
  TEST_ASSERT_TRUE(validateConfig(c, err));

  c = validConfig();
  strcpy(c.pass, "short");
  TEST_ASSERT_FALSE(validateConfig(c, err));
  TEST_ASSERT_EQUAL_STRING("wifi.pass", err.field);

  c = validConfig();
  c.ssid[0] = '\0';
  TEST_ASSERT_FALSE(validateConfig(c, err));
  TEST_ASSERT_EQUAL_STRING("wifi.ssid", err.field);

  c = validConfig();
  c.interval = 179;
  TEST_ASSERT_FALSE(validateConfig(c, err));
  TEST_ASSERT_EQUAL_STRING("interval", err.field);

  c = validConfig();
  strcpy(c.ip, "192.168.1.50");  // static IP without gateway
  TEST_ASSERT_FALSE(validateConfig(c, err));
  TEST_ASSERT_EQUAL_STRING("net.gw", err.field);

  strcpy(c.gw, "192.168.1.1");
  strcpy(c.mask, "255.255.255.0");
  TEST_ASSERT_TRUE(validateConfig(c, err));  // dns optional
}

static void test_apply_json_merges_and_keeps_secrets() {
  Config c = validConfig();
  JsonDocument doc;
  deserializeJson(doc, R"({"interval":1800,"wifi":{"ssid":"Other","pass":"***"},"token":""})");
  ConfigError err;
  TEST_ASSERT_TRUE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_UINT32(1800, c.interval);
  TEST_ASSERT_EQUAL_STRING("Other", c.ssid);
  TEST_ASSERT_EQUAL_STRING("secret123", c.pass);  // "***" keeps
  TEST_ASSERT_EQUAL_STRING("tok", c.token);       // "" keeps
}

static void test_max_fast() {
  Config c = validConfig();
  TEST_ASSERT_EQUAL_UINT8(5, c.maxFast);  // also for a file written by older firmware
  ConfigError err;
  JsonDocument doc;
  deserializeJson(doc, R"({"maxFast":50})");
  TEST_ASSERT_TRUE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_UINT8(50, c.maxFast);
  JsonDocument out;
  configToJson(c, out.to<JsonObject>(), true);
  TEST_ASSERT_EQUAL_INT(50, out["maxFast"].as<int>());

  for (const char* bad : {R"({"maxFast":0})", R"({"maxFast":51})", R"({"maxFast":261})"}) {  // 261 = 5 in 8 bits
    deserializeJson(doc, bad);
    TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
    TEST_ASSERT_EQUAL_STRING("maxFast", err.field);
    TEST_ASSERT_EQUAL_UINT8(50, c.maxFast);
  }
}

static void test_apply_json_rejects_without_partial_change() {
  Config c = validConfig();
  JsonDocument doc;
  deserializeJson(doc, R"({"interval":60,"name":"changed"})");
  ConfigError err;
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("interval", err.field);
  TEST_ASSERT_EQUAL_STRING("livingroom", c.name);  // untouched on failure
  TEST_ASSERT_EQUAL_UINT32(900, c.interval);
}

static void test_apply_json_type_errors() {
  Config c = validConfig();
  ConfigError err;
  JsonDocument doc;
  deserializeJson(doc, R"({"interval":"900"})");
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("interval", err.field);

  deserializeJson(doc, R"({"wifi":"Home"})");
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("wifi", err.field);

  deserializeJson(doc, R"({"name":"0123456789012345678901234567890123"})");  // 34 chars
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("name", err.field);
}

static void test_to_json_masks_secrets() {
  Config c = validConfig();
  JsonDocument doc;
  configToJson(c, doc.to<JsonObject>(), false);
  TEST_ASSERT_EQUAL_STRING("***", doc["wifi"]["pass"]);
  TEST_ASSERT_EQUAL_STRING("***", doc["token"]);
  TEST_ASSERT_TRUE(doc["pendingUrl"].isNull());

  c.pass[0] = '\0';
  JsonDocument doc2;
  configToJson(c, doc2.to<JsonObject>(), false);
  TEST_ASSERT_EQUAL_STRING("", doc2["wifi"]["pass"]);
}

static void test_to_json_copies_strings() {
  // The document must not point into the Config: `get` serialises it after a temporary is gone.
  Config c = validConfig();
  strcpy(c.ip, "192.168.1.50");
  JsonDocument doc;
  configToJson(c, doc.to<JsonObject>(), true);
  memset(static_cast<void*>(&c), 'x', sizeof c);
  TEST_ASSERT_EQUAL_STRING("livingroom", doc["name"]);
  TEST_ASSERT_EQUAL_STRING("Home", doc["wifi"]["ssid"]);
  TEST_ASSERT_EQUAL_STRING("secret123", doc["wifi"]["pass"]);
  TEST_ASSERT_EQUAL_STRING("192.168.1.50", doc["net"]["ip"]);
  TEST_ASSERT_EQUAL_STRING("", doc["net"]["gw"]);
  TEST_ASSERT_EQUAL_STRING("http://192.168.1.10:5080/api/panel/livingroom", doc["url"]);
  TEST_ASSERT_EQUAL_STRING("tok", doc["token"]);
  TEST_ASSERT_EQUAL_STRING("", doc["pendingUrl"]);
}

static void test_token_characters() {
  ConfigError err;
  for (const char* bad : {"abc\n", "abc\r\nX-Evil: 1", "a b", " abc", "abc\x7F", "\xC3\xA9"}) {
    Config c = validConfig();
    strcpy(c.token, bad);
    TEST_ASSERT_FALSE(validateConfig(c, err));
    TEST_ASSERT_EQUAL_STRING("token", err.field);
  }
  Config c = validConfig();
  strcpy(c.token, "Az09-._~+/=!");
  TEST_ASSERT_TRUE(validateConfig(c, err));
}

static void test_apply_json_rejects_embedded_nul() {
  Config c = validConfig();
  ConfigError err;
  JsonDocument doc;
  deserializeJson(doc, R"({"name":"abc\u0000def"})");
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("name", err.field);

  deserializeJson(doc, R"({"token":"\u0000def"})");  // must not count as empty = keep
  TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
  TEST_ASSERT_EQUAL_STRING("token", err.field);
}

static void test_apply_json_length_limits() {
  static const struct { const char* key; size_t max; const char* msg; } kCases[] = {
      {"name", 32, "too long (max 32 bytes)"},
      {"token", 64, "too long (max 64 bytes)"},
  };
  for (const auto& t : kCases) {
    char text[80];
    memset(text, 'a', sizeof text);
    Config c = validConfig();
    ConfigError err;
    JsonDocument doc;
    text[t.max] = '\0';
    doc[t.key] = static_cast<const char*>(text);
    TEST_ASSERT_TRUE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
    text[t.max] = 'a';
    text[t.max + 1] = '\0';
    doc[t.key] = static_cast<const char*>(text);
    TEST_ASSERT_FALSE(applyConfigJson(doc.as<JsonObjectConst>(), c, err));
    TEST_ASSERT_EQUAL_STRING(t.key, err.field);
    TEST_ASSERT_EQUAL_STRING(t.msg, err.msg);
  }
}

static void test_storage_round_trip() {
  Config c = validConfig();
  strcpy(c.pendingUrl, "http://new-server/api/panel/livingroom");
  c.pass[0] = '\0';  // empty secret must survive storage
  JsonDocument doc;
  configToJson(c, doc.to<JsonObject>(), true);

  Config loaded;
  ConfigError err;
  TEST_ASSERT_TRUE(applyConfigJson(doc.as<JsonObjectConst>(), loaded, err, true));
  TEST_ASSERT_EQUAL_STRING(c.token, loaded.token);
  TEST_ASSERT_EQUAL_STRING("", loaded.pass);
  TEST_ASSERT_EQUAL_STRING(c.pendingUrl, loaded.pendingUrl);
}

static void test_default_name() {
  Config c;
  const uint8_t mac[6] = {0x5C, 0xCF, 0x7F, 0x12, 0xAB, 0x0C};
  applyDefaultName(c, mac);
  TEST_ASSERT_EQUAL_STRING("wallpanel-ab0c", c.name);
  applyDefaultName(c, mac);  // idempotent, does not overwrite
  TEST_ASSERT_EQUAL_STRING("wallpanel-ab0c", c.name);
}


// ------------------------------------------------------------------ boot mode

static void test_boot_mode_setup_only_on_a_fresh_start_with_switch_on() {
  // Power-on / RST with the CH340 switch ON (RX HIGH) -> SETUP.
  TEST_ASSERT_TRUE(decideBootMode(true, true, false) == BootMode::Setup);
  // CH340 OFF (RX LOW) -> RUN.
  TEST_ASSERT_TRUE(decideBootMode(true, false, false) == BootMode::Run);
}

static void test_boot_mode_switch_also_decides_on_deep_sleep_wakes() {
  // RST pressed during deep sleep is reported as a deep-sleep wake: the switch must still win.
  TEST_ASSERT_TRUE(decideBootMode(false, true, false) == BootMode::Setup);
  TEST_ASSERT_TRUE(decideBootMode(false, false, false) == BootMode::Run);
}

static void test_boot_mode_forced_run_build() {
  TEST_ASSERT_TRUE(decideBootMode(true, true, true) == BootMode::Run);
}

// ------------------------------------------------------------------ panel R&D tests

static void test_rnd_names() {
  rnd::Fill f;
  TEST_ASSERT_TRUE(rnd::parseFill("greys", f) && f == rnd::Fill::Greys);
  TEST_ASSERT_TRUE(rnd::parseFill("invert", f) && f == rnd::Fill::Invert);
  TEST_ASSERT_FALSE(rnd::parseFill("pink", f));
  TEST_ASSERT_FALSE(rnd::parseFill(nullptr, f));
  rnd::Method m;
  TEST_ASSERT_TRUE(rnd::parseMethod("noflash", m) && m == rnd::Method::NoFlash);
  TEST_ASSERT_TRUE(rnd::parseMethod("grey4", m) && m == rnd::Method::Grey4);
  TEST_ASSERT_FALSE(rnd::parseMethod("", m));
}

static void checkFill(rnd::Fill fill, const gray2::Region& r, uint16_t bx, uint16_t y, bool mono, uint8_t want0,
                      uint8_t want1) {
  uint8_t p0 = 0x0F, p1 = 0x33;  // levels 0 0 2 2 1 1 3 3
  rnd::fillByte(fill, r, bx, y, 0xA5, mono, p0, p1);
  TEST_ASSERT_EQUAL_HEX8(want0, p0);
  TEST_ASSERT_EQUAL_HEX8(want1, p1);
}

static void test_rnd_fill_black_white() {
  const gray2::Region r{80, 10, 64, 40};
  checkFill(rnd::Fill::Black, r, 10, 10, false, 0x00, 0x00);
  checkFill(rnd::Fill::White, r, 10, 10, false, 0xFF, 0xFF);
  checkFill(rnd::Fill::Text, r, 10, 10, false, 0xA5, 0xA5);
  checkFill(rnd::Fill::Invert, r, 10, 10, false, 0xCC, 0xCC);  // light grey counts as white, dark as black
  // Checkerboard of 8x8 px, starting black in the region's corner.
  checkFill(rnd::Fill::Checker, r, 10, 10, false, 0x00, 0x00);
  checkFill(rnd::Fill::Checker, r, 11, 10, false, 0xFF, 0xFF);
  checkFill(rnd::Fill::Checker, r, 10, 18, false, 0xFF, 0xFF);
}

static void test_rnd_fill_greys() {
  const gray2::Region wide{80, 10, 64, 40};  // four bars of 16 px
  checkFill(rnd::Fill::Greys, wide, 10, 10, false, 0x00, 0x00);
  checkFill(rnd::Fill::Greys, wide, 12, 10, false, 0xFF, 0x00);
  checkFill(rnd::Fill::Greys, wide, 14, 10, false, 0x00, 0xFF);
  checkFill(rnd::Fill::Greys, wide, 17, 49, false, 0xFF, 0xFF);
  const gray2::Region narrow{80, 10, 8, 40};  // too narrow for bars side by side: stacked
  checkFill(rnd::Fill::Greys, narrow, 10, 10, false, 0x00, 0x00);
  checkFill(rnd::Fill::Greys, narrow, 10, 20, false, 0xFF, 0x00);
  checkFill(rnd::Fill::Greys, narrow, 10, 49, false, 0xFF, 0xFF);
}

static void test_rnd_greys_as_dots() {
  const gray2::Region r{0, 0, 32, 8};
  checkFill(rnd::Fill::Greys, r, 1, 0, true, 0x00, 0x00);  // dark: 1 of 4 pixels white
  checkFill(rnd::Fill::Greys, r, 1, 1, true, 0x55, 0x55);
  checkFill(rnd::Fill::Greys, r, 2, 0, true, 0xFF, 0xFF);  // light: 3 of 4
  checkFill(rnd::Fill::Greys, r, 2, 1, true, 0xAA, 0xAA);
}

static void test_rnd_fast_old_drives_greys_that_become_black_or_white() {
  // Old levels 0 1 2 3 0 1 2 3 (plane 0 = 0x55, plane 1 = 0x33) -> white: all but white are driven.
  TEST_ASSERT_EQUAL_HEX8(0x11, rnd::fastOldByte(0x55, 0x33, 0xFF, 0xFF));
  // -> black: all but black are driven.
  TEST_ASSERT_EQUAL_HEX8(0x77, rnd::fastOldByte(0x55, 0x33, 0x00, 0x00));
  // Unchanged: old equals the new plane 1, so nothing is driven and greys stay.
  TEST_ASSERT_EQUAL_HEX8(0x33, rnd::fastOldByte(0x55, 0x33, 0x55, 0x33));
}

// Frames that block `lut` (0 = VCOM, then levels 0-3) spends on voltage code `vs`.
static int lutFrames(const uint8_t* w, int lut, uint8_t vs) {
  int frames = 0;
  for (int i = 1; i <= 4; ++i) {
    const uint8_t b = w[lut * 42 + i];
    if ((b >> 6) == vs) frames += b & 0x3F;
  }
  return frames;
}

static void test_rnd_grey_region_lut() {
  uint8_t base[rnd::kLutBytes], w[rnd::kLutBytes];
  for (size_t i = 0; i < sizeof base; ++i) base[i] = uint8_t(i);
  memset(w, 0xEE, sizeof w);
  TEST_ASSERT_FALSE(rnd::greyRegionLut(0, base, w));
  TEST_ASSERT_FALSE(rnd::greyRegionLut(16, base, w));
  TEST_ASSERT_EQUAL_HEX8(0xEE, w[0]);

  const int black[][2] = {{1, 12}, {4, 12}, {5, 15}, {15, 45}};
  for (const auto& c : black) {
    TEST_ASSERT_TRUE(rnd::greyRegionLut(uint8_t(c[0]), base, w));
    TEST_ASSERT_EQUAL_INT(c[1], lutFrames(w, 1, 2));
    TEST_ASSERT_EQUAL_INT(2 * c[0], lutFrames(w, 2, 2));
    TEST_ASSERT_EQUAL_INT(c[0], lutFrames(w, 3, 2));
    TEST_ASSERT_EQUAL_INT(0, lutFrames(w, 4, 2));
    for (int lut = 1; lut <= 4; ++lut) {  // never towards white, and every level lasts equally long
      TEST_ASSERT_EQUAL_INT(0, lutFrames(w, lut, 1));
      TEST_ASSERT_EQUAL_INT(0, lutFrames(w, lut, 3));
      TEST_ASSERT_EQUAL_INT(c[1], lutFrames(w, lut, 0) + lutFrames(w, lut, 2));
    }
  }
  for (int i = 0; i < 42; ++i) TEST_ASSERT_EQUAL_HEX8(0, w[i]);                             // VCOM
  for (size_t i = 224; i < rnd::kLutBytes; ++i) TEST_ASSERT_EQUAL_HEX8(base[i], w[i]);  // timing, voltages
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_geometry_constants);
  RUN_TEST(test_pack_byte_levels);
  RUN_TEST(test_parse_region_valid);
  RUN_TEST(test_parse_region_invalid);
  RUN_TEST(test_region_body);
  RUN_TEST(test_parse_regions_valid);
  RUN_TEST(test_parse_regions_invalid);
  RUN_TEST(test_patch_rows_rebuilds_the_image);
  RUN_TEST(test_patch_row_reports_a_short_body);
  RUN_TEST(test_one_time_interval);
  RUN_TEST(test_parse_uint);
  RUN_TEST(test_clamp_interval);
  RUN_TEST(test_backoff);
  RUN_TEST(test_plan_sleep);
  RUN_TEST(test_url_valid);
  RUN_TEST(test_percent_encode);
  RUN_TEST(test_percent_encode_small_buffer);
  RUN_TEST(test_battery_mv);
  RUN_TEST(test_error_names);
  RUN_TEST(test_ipv4);
  RUN_TEST(test_validate_ok_and_rules);
  RUN_TEST(test_apply_json_merges_and_keeps_secrets);
  RUN_TEST(test_max_fast);
  RUN_TEST(test_apply_json_rejects_without_partial_change);
  RUN_TEST(test_apply_json_type_errors);
  RUN_TEST(test_to_json_masks_secrets);
  RUN_TEST(test_to_json_copies_strings);
  RUN_TEST(test_token_characters);
  RUN_TEST(test_apply_json_rejects_embedded_nul);
  RUN_TEST(test_apply_json_length_limits);
  RUN_TEST(test_storage_round_trip);
  RUN_TEST(test_default_name);
  RUN_TEST(test_boot_mode_setup_only_on_a_fresh_start_with_switch_on);
  RUN_TEST(test_boot_mode_switch_also_decides_on_deep_sleep_wakes);
  RUN_TEST(test_boot_mode_forced_run_build);
  RUN_TEST(test_rnd_names);
  RUN_TEST(test_rnd_fill_black_white);
  RUN_TEST(test_rnd_fill_greys);
  RUN_TEST(test_rnd_greys_as_dots);
  RUN_TEST(test_rnd_fast_old_drives_greys_that_become_black_or_white);
  RUN_TEST(test_rnd_grey_region_lut);
  return UNITY_END();
}
