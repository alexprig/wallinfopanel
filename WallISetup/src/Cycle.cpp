#include "Cycle.h"

#include <ESP8266WiFi.h>
#include <Params.h>
#include <string.h>

#include "Epd579.h"
#include "Log.h"
#include "Net.h"
#include "Storage.h"

using namespace walli;

namespace cycle 
{
  
  namespace 
  {

    void applyParams(Config& cfg, const net::UpdateResponse& res, bool& changed) {
      if (res.interval && res.interval != cfg.interval) {
        cfg.interval = res.interval;
        changed = true;
      }
      if (res.lowBattMv && res.lowBattMv != cfg.lowBattMv) {
        cfg.lowBattMv = uint16_t(res.lowBattMv);
        changed = true;
      }
      if (res.url.length() && strcmp(res.url.c_str(), cfg.url) != 0 && strcmp(res.url.c_str(), cfg.pendingUrl) != 0 &&
          res.url.length() < sizeof cfg.pendingUrl) {
        strcpy(cfg.pendingUrl, res.url.c_str());  // tried on the next cycle (protocol.md §2.3)
        changed = true;
      }
    }

    // Shows the new image, or redraws the stored one to remove the traces of fast refreshes. The ETag is
    // stored only when the panel really shows the image, so after a failure the next update is a full one.
    void redraw(const net::UpdateResponse& res, RtcState& rtc, Result& result) {
      const String etag = res.changed ? res.etag : storage::imageEtag();
      if (!storage::invalidateImage()) {
        result.err = Err::Display;
        return;
      }

      bool fast = res.fast;
      if (fast) {
        Epd579 epd;
        fast = epd.showFast(storage::kImagePath, storage::kImagePrev);
        storage::removePreviousImage();
        if (fast && rtc.fastCount < 255) ++rtc.fastCount;
      }
      bool ok = fast;
      if (!ok) {  // normal refresh, also when the fast one failed
        ok = showStoredImage() == Err::Ok;
        if (ok) rtc.fastCount = 0;
      }
      if (!ok) {
        result.err = Err::Display;
        return;
      }
      storage::setImageEtag(etag);
      result.redrawn = true;
      result.fast = fast;
      result.region = res.region;
      result.bytes = res.bytes;
    }

  }  // namespace

  uint32_t readBatteryMv(uint32_t fullScaleMv) 
  {
    uint32_t sum = 0;
    for (int i = 0; i < 8; ++i) {
      sum += analogRead(A0);
      delay(1);
    }
    return batteryMilliVolts(sum / 8, fullScaleMv);
  }

  Err showStoredImage() 
  {
    Epd579 epd;
    return epd.showFile(storage::kImagePath) ? Err::Ok : Err::Display;
  }

  Result run(Config& cfg, RtcState& rtc, bool bootInit, uint32_t battMv, bool& cfgChanged) 
  {
    Result result;
    const uint32_t t0 = millis();

    result.err = net::connect(cfg, rtc);
    if (result.err != Err::Ok) {
      net::off();
      result.ms = millis() - t0;
      return result;
    }
    result.rssi = WiFi.RSSI();

    const bool usingPending = cfg.pendingUrl[0] != '\0';
    net::UpdateRequest req;
    req.url = usingPending ? cfg.pendingUrl : cfg.url;
    req.token = cfg.token;
    req.name = cfg.name;
    req.ssid = cfg.ssid;
    req.etag = (!bootInit && storage::imageValid()) ? storage::imageEtag() : String();
    req.bootInit = bootInit;
    req.battMv = battMv;
    req.rssi = result.rssi;
    req.lastErr = static_cast<Err>(rtc.lastErr);
    req.fastCount = rtc.fastCount;
    req.maxFast = cfg.maxFast;

    net::UpdateResponse res;
    result.err = net::update(req, res);
    if (res.retryWithoutEtag) {
      LOGF("regions for another image, retrying for a full image\n");
      req.etag = String();
      result.err = net::update(req, res);
    }
    result.http = res.http;
    net::off();  // radio off before the 4 s panel refresh

    if (usingPending) {
      if (result.err == Err::Ok) strcpy(cfg.url, cfg.pendingUrl);  // new URL confirmed
      cfg.pendingUrl[0] = '\0';                                       // either way: drop pending
      cfgChanged = true;
    }
    if (result.err == Err::Ok) {
      applyParams(cfg, res, cfgChanged);
      result.nextIntervalS = res.nextInterval;
      if (res.changed || res.cleanUp) redraw(res, rtc, result);
    }
    result.ms = millis() - t0;
    LOGF("cycle: %s http=%d bytes=%lu region=%d redrawn=%d fast=%d %lu ms\n", errName(result.err), result.http,
        static_cast<unsigned long>(result.bytes), result.region, result.redrawn, result.fast,
        static_cast<unsigned long>(result.ms));
    LOGF("free stack %lu B, heap %lu B (lowest stack since boot)\n", static_cast<unsigned long>(ESP.getFreeContStack()),
        static_cast<unsigned long>(ESP.getFreeHeap()));
    return result;
  }

}  // namespace cycle
