#pragma once
// Wi-Fi connect (with RTC fast-connect cache) and the HTTP update call — docs/protocol.md §2.

#include <Arduino.h>
#include <Config.h>
#include <Errors.h>

#include "Rtc.h"

namespace net {

walli::Err connect(const walli::Config& cfg, RtcState& rtc, uint32_t timeoutMs = 10000);
void off();

struct UpdateRequest {
  const char* url;
  const char* token;
  const char* name;       // the panel's name, sent as X-Name
  const char* ssid;       // sent as X-Ssid
  String etag;            // sent as If-None-Match when non-empty
  bool bootInit;
  uint32_t battMv;
  int32_t rssi;
  walli::Err lastErr;     // sent as X-Last-Error when not Ok
  uint8_t fastCount;      // sent as X-Fast-Count
  uint8_t maxFast;        // sent as X-Max-Fast
};

struct UpdateResponse {
  int http = 0;
  bool changed = false;   // there is a new image file → redraw needed
  bool region = false;
  bool fast = false;      // changed, and the fast refresh is allowed; the old image is in kImagePrev
  bool cleanUp = false;   // not changed, but redraw the stored image with the normal refresh
  uint32_t bytes = 0;
  String etag;
  // Parameter headers; 0 / empty = not sent by the server.
  uint32_t interval = 0;
  uint32_t nextInterval = 0;      // for the next sleep only
  uint32_t lowBattMv = 0;
  String url;
  bool retryWithoutEtag = false;  // regions don't belong to the stored image
};

// Performs one GET. On 200 the new image (the full body, or the stored image with the regions replaced)
// is written to a temp file from start to end and swapped in only when complete, so a broken download
// changes nothing. The swap clears the stored ETag; the caller stores the new one after a successful redraw.
walli::Err update(const UpdateRequest& req, UpdateResponse& res);

}  // namespace net
