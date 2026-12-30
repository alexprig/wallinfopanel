#pragma once
// R&D tests of the setup page: test pictures shown with different refresh methods.
// Command: docs/protocol.md §3, design: docs/specs/2026-12-30-panel-rnd-design.md

#include <Arduino.h>
#include <ArduinoJson.h>

namespace paneltest {

struct Result {
  const char* err = nullptr;    // error code of the serial protocol, nullptr = success
  const char* msg = nullptr;
  const char* field = nullptr;
  uint32_t ms = 0;              // the whole test
  uint32_t refreshMs = 0;       // only while the panel was drawing
  uint8_t noFlash = 0;          // no-flash updates since the last full refresh
};

Result run(JsonObjectConst req);

// Call after anything else redrew the panel with a full refresh. `known`: it shows storage::kImagePath.
void pictureChanged(bool known);

}  // namespace paneltest
