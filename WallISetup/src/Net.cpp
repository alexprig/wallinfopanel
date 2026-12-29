#include "Net.h"

#include <ESP8266HTTPClient.h>
#include <ESP8266WiFi.h>
#include <Gray2.h>
#include <LittleFS.h>
#include <Params.h>

#include "Log.h"
#include "Storage.h"

using namespace walli;

namespace net {

namespace {

constexpr uint32_t kHttpTimeoutMs = 10000;
constexpr uint32_t kBodyIdleTimeoutMs = 8000;

Err mapStatus(int8_t st) {
  switch (st) {
    case WL_CONNECTED:
      return Err::Ok;
    case WL_NO_SSID_AVAIL:
      return Err::WifiNotFound;
    case WL_WRONG_PASSWORD:
    case WL_CONNECT_FAILED:
      return Err::WifiAuth;
    default:  // timeout (-1), idle, disconnected
      return Err::NoIp;
  }
}

bool readExact(WiFiClient& s, uint8_t* buf, size_t n) {
  size_t got = 0;
  uint32_t last = millis();
  while (got < n) {
    const int avail = s.available();
    if (avail > 0) {
      const size_t want = n - got < size_t(avail) ? n - got : size_t(avail);
      const int k = s.read(buf + got, want);
      if (k > 0) {
        got += size_t(k);
        last = millis();
        continue;
      }
    }
    if (!s.connected() && s.available() <= 0) return false;
    if (millis() - last > kBodyIdleTimeoutMs) return false;
    delay(1);
  }
  return true;
}

// Writes the whole body to `out`.
bool receiveFull(WiFiClient& s, File& out) {
  static uint8_t buf[1024];
  uint32_t remaining = gray2::kImageBytes;
  while (remaining > 0) {
    const size_t n = remaining < sizeof buf ? remaining : sizeof buf;
    if (!readExact(s, buf, n) || out.write(buf, n) != n) return false;
    remaining -= n;
  }
  return true;
}

// Copies the stored image to `out` and replaces the regions on the way. Nothing seeks: after a seek
// LittleFS would copy the rest of the file for every row written.
bool receiveRegions(WiFiClient& s, const gray2::RegionList& regions, File& out) {
  File old = LittleFS.open(storage::kImagePath, "r");
  if (!old) return false;
  uint8_t row[gray2::kRowBytes];
  bool ok = true;
  for (uint8_t plane = 0; plane < 2 && ok; ++plane) {
    for (uint16_t y = 0; y < gray2::kHeight && ok; ++y) {
      ok = old.read(row, sizeof row) == int(sizeof row) &&
           gray2::patchRow(row, y, regions, [&](uint8_t* dst, size_t len) { return readExact(s, dst, len); }) &&
           out.write(row, sizeof row) == sizeof row;
      if ((y & 0x1F) == 0) yield();
    }
  }
  old.close();
  return ok;
}

// Receives the new image into the temp file. `regions` is null for a full image.
bool receiveImage(WiFiClient& s, const gray2::RegionList* regions) {
  File out = LittleFS.open(storage::kImageTmp, "w");
  if (!out) return false;
  bool ok = regions ? receiveRegions(s, *regions, out) : receiveFull(s, out);
  out.close();
  if (!ok) LittleFS.remove(storage::kImageTmp);
  return ok;
}

}  // namespace

Err connect(const Config& cfg, RtcState& rtc, uint32_t timeoutMs) {
  WiFi.persistent(false);  // never write credentials to the SDK flash area
  WiFi.forceSleepWake();
  delay(1);
  WiFi.mode(WIFI_STA);
  WiFi.hostname(cfg.name);
  if (cfg.ip[0]) {
    IPAddress ip, gw, mask, dns;
    ip.fromString(cfg.ip);
    gw.fromString(cfg.gw);
    mask.fromString(cfg.mask);
    if (!(cfg.dns[0] && dns.fromString(cfg.dns))) dns = gw;
    WiFi.config(ip, gw, mask, dns);
  }
  const char* pass = cfg.pass[0] ? cfg.pass : nullptr;

  int8_t st = -1;
  if (rtc.wifiValid) {
    WiFi.begin(cfg.ssid, pass, rtc.channel, rtc.bssid, true);
    st = WiFi.waitForConnectResult(timeoutMs);
    LOGF("Wi-Fi fast connect: %d\n", st);
    if (st != WL_CONNECTED) {
      rtc.wifiValid = 0;
      WiFi.disconnect();
    }
  }
  if (st != WL_CONNECTED) {
    WiFi.begin(cfg.ssid, pass);
    st = WiFi.waitForConnectResult(timeoutMs);
    LOGF("Wi-Fi connect: %d\n", st);
  }
  const Err err = mapStatus(st);
  if (err == Err::Ok) {
    rtc.channel = uint8_t(WiFi.channel());
    memcpy(rtc.bssid, WiFi.BSSID(), 6);
    rtc.wifiValid = 1;
    LOGF("Wi-Fi ok: %s rssi %d ch %u\n", WiFi.localIP().toString().c_str(), WiFi.RSSI(), rtc.channel);
  }
  return err;
}

void off() {
  WiFi.disconnect(true);
  WiFi.mode(WIFI_OFF);
  WiFi.forceSleepBegin();
  delay(1);
}

Err update(const UpdateRequest& req, UpdateResponse& res) {
  res = UpdateResponse();
  WiFiClient client;
  HTTPClient http;
  http.setTimeout(kHttpTimeoutMs);
  http.setReuse(false);
  http.useHTTP10(true);  // forces a plain Content-Length body (no chunked transfer encoding)
  if (!http.begin(client, req.url)) return Err::BadResponse;

  http.setUserAgent(String("WallISetup/") + FW_VERSION);
  http.addHeader("Authorization", String("Bearer ") + req.token);
  if (req.etag.length()) http.addHeader("If-None-Match", req.etag);
  http.addHeader("X-Fw", FW_VERSION);
  http.addHeader("X-Batt-mV", String(req.battMv));
  http.addHeader("X-Rssi", String(req.rssi));
  char encoded[kMaxEncodedLen + 1];
  percentEncode(req.name, encoded, sizeof encoded);
  http.addHeader("X-Name", encoded);
  percentEncode(req.ssid, encoded, sizeof encoded);
  http.addHeader("X-Ssid", encoded);
  http.addHeader("X-Ip", WiFi.localIP().toString());
  http.addHeader("X-Boot", req.bootInit ? "init" : "timer");
  http.addHeader("X-Fast-Count", String(req.fastCount));
  http.addHeader("X-Max-Fast", String(req.maxFast));
  if (req.lastErr != Err::Ok) http.addHeader("X-Last-Error", errName(req.lastErr));

  const char* keys[] = {"ETag",       "X-Format",        "X-Regions",     "X-Base", "X-Refresh",
                        "X-Interval", "X-Next-Interval", "X-Low-Batt-mV", "X-Url"};
  http.collectHeaders(keys, sizeof keys / sizeof keys[0]);

  const int code = http.GET();
  res.http = code;
  LOGF("HTTP GET %s -> %d\n", req.url, code);
  if (code < 0) {
    http.end();
    return Err::ServerUnreachable;
  }

  if (code == 200 || code == 304) {
    uint32_t v;
    if (parseUInt(http.header("X-Interval").c_str(), v)) res.interval = clampInterval(v);
    if (parseUInt(http.header("X-Next-Interval").c_str(), v)) res.nextInterval = clampInterval(v);
    if (parseUInt(http.header("X-Low-Batt-mV").c_str(), v) && lowBattValid(v)) res.lowBattMv = v;
    const String url = http.header("X-Url");
    if (url.length() && updateUrlValid(url.c_str())) res.url = url;
    res.etag = http.header("ETag");
  }

  Err err = Err::Ok;
  if (code == 304) {
    res.cleanUp = http.header("X-Refresh") == "full";
  } else if (code == 401 || code == 403) {
    err = Err::AuthRejected;
  } else if (code != 200) {
    err = Err::BadResponse;
  } else if (http.header("X-Format") != "gray2" || res.etag.length() == 0 || res.etag.length() > 64) {
    err = Err::BadResponse;
  } else {
    const String regionText = http.header("X-Regions");
    gray2::RegionList regions;
    const bool isRegion = regionText.length() > 0;
    if (isRegion && !gray2::parseRegions(regionText.c_str(), regions)) {
      err = Err::BadResponse;
    } else if (isRegion && (http.header("X-Base") != req.etag || req.etag.length() == 0 || !storage::imageFileComplete())) {
      res.retryWithoutEtag = true;  // regions for an image we don't have
      err = Err::BadResponse;
    } else {
      const uint32_t expected = isRegion ? gray2::regionsBodyBytes(regions) : gray2::kImageBytes;
      const bool fast = isRegion && http.header("X-Refresh") == "fast";
      if (http.getSize() == int(expected) && receiveImage(http.getStream(), isRegion ? &regions : nullptr) &&
          storage::commitImage(fast)) {
        res.changed = true;
        res.region = isRegion;
        res.fast = fast;
        res.bytes = expected;
      } else {
        err = Err::BadResponse;
      }
    }
  }
  http.end();
  return err;
}

}  // namespace net
