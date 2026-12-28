# Board parameters Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The panel reports its name, battery, address, network, signal and firmware with every request; boards can show them, and the admin pages chart 30 days of battery and signal.

**Architecture:** The panel endpoint parses the headers into `ReportedValues`, merges them into the device record (one time per value) and appends one line to a daily history file. A second `IParameterSource` turns the record into `{board.*}` parameters. One browser module computes chart lines, another draws them in the editor and on the cards.

**Tech Stack:** .NET 10, xUnit, plain browser JavaScript with `node --test`, ESP8266 Arduino with Unity host tests. No new dependencies.

**Spec:** `docs/superpowers/specs/2026-12-28-board-parameters-design.md`

## Global Constraints

- New headers `X-Name`, `X-Ip`, `X-Ssid` are optional; name and network are percent-encoded UTF-8, 1–32 bytes decoded.
- Firmware version `0.3.0`.
- History: 30 days, one file per device and UTC day. A failure to write it never fails the panel's request.
- Battery below 1000 mV = not reported. Percentage: Li-ion, 4.2 V = 100, 3.0 V = 0, rounded to 5.
- Never-reported values show `—`. No `board.*` parameter has a `NextChange`.
- Work on `feature/board-parameters`. Commit only when the user asks.

## Review Focus

- A name or network with emoji, `+`, `%` or invalid UTF-8: shown as typed, or treated as missing; never a failed update. (Tasks 1, 3)
- A name containing `{time}`: shown literally. (Task 2)
- A format that asks for millions of digits, `{board.signal:D99999999}`: `—`, no memory spike. (Task 2)
- A history line cut off by a power loss: only that line is lost, not the next one. (Task 1)
- The editor's text changes while a chart is loading: the chart follows the current text. (Task 4)

---

### Task 1: Store the values and the history

**Files:** Create `Storage/ReportedValues.cs`, `Storage/HistoryStore.cs`; modify `Storage/DeviceRecord.cs`, `Storage/DeviceStore.cs`, `Endpoints/PanelEndpoint.cs`, `Endpoints/AdminEndpoints.cs`, `Program.cs`. Test: `BoardParameterTests.cs`.

**Interfaces, produces:**
- `record Reported<T>(T Value, DateTimeOffset At)`
- `record ReportedValues { string? Name; int? BattMv; string? Ip; string? Ssid; int? Rssi; string? Firmware; static ReportedValues Parse(IHeaderDictionary) }`
- `class LatestValues` with the same properties as `Reported<…>?`, and `void Update(ReportedValues, DateTimeOffset)`; `DeviceRecord.Latest`
- `static class Battery { static int Percent(int mv) }`
- `record HistoryEntry(DateTimeOffset Time, ReportedValues Values, int? SleepSeconds)`
- `HistoryStore.AppendAsync(string id, HistoryEntry, CancellationToken)`, `ReadAsync(string id, DateTimeOffset since, CancellationToken)`
- `GET /api/devices/{id}/history?days=1…30` (default 7) → `[{time, name, battMv, battery, ip, ssid, rssi, firmware, sleepSeconds}]`, oldest first; 400 for other days, 404 for an unknown device

- [x] Tests: values stored with their time; a missing value keeps the old value and time; unusable values ignored (signal outside −120…−1, battery < 1000, bad IP, bad encoding, control characters, > 32 bytes); older firmware; `Percent` 4200→100, 3920→70, 3000→0, 4300→100; history appended, pruned after 30 days, cut-off line skipped; wrong token not recorded; an unwritable history folder still answers 200; device deletion removes it; `days` 0 and 31 → 400
- [x] Run them, see them fail; implement; run them, see them pass

Each history line is written as newline + JSON, so a cut-off line can't swallow the next one. Files are pruned when a new day's file is started.

### Task 2: Show the latest values on boards

**Files:** Modify `Boards/Parameters.cs`, `Boards/BoardService.cs`, `Endpoints/BoardEndpoints.cs`, `Program.cs`. Test: `BoardParameterTests.cs`.

**Interfaces, produces:** `IParameterSource.Get(DateTimeOffset now, TimeZoneInfo timeZone, DeviceRecord? device)`; `ParameterCatalog.Get(now, timeZone, device = null)`; `class BoardParameters : IParameterSource`; `ParameterType` gains `Text`, `Number`, `DateTime`; `Parameter.Value` becomes `object?`, null = never reported.

- [x] Tests: all eight defaults as in the spec's table; `—` before the first report; the image of a request shows that request's values; `{time}` in a name stays literal; `D99999999` → `—`; `NextChange` null; `/api/parameters` without a device lists only the clock
- [x] Run them, see them fail; implement; run them, see them pass

### Task 3: Send the values from the firmware

**Files:** Modify `lib/core/src/Params.{h,cpp}`, `src/Net.{h,cpp}`, `src/Cycle.cpp`, `platformio.ini`. Test: `test/test_core/test_main.cpp`.

**Interfaces, produces:** `void percentEncode(const char* text, char* out, size_t size)`: keeps `A–Z a–z 0–9 - . _ ~`, writes the other bytes as `%XX`, never cuts an escape in half, always ends with a terminator.

- [x] Tests: plain name unchanged; `Küche +1` → `K%C3%BCche%20%2B1`; `%` → `%25`; a small buffer is not overrun and holds no half escape
- [x] Run them, see them fail; implement; run them, see them pass; build `nodemcuv2`

### Task 4: Charts

**Files:** Create `wwwroot/js/chart-core.js`, `wwwroot/admin/charts.js`, `wwwroot/admin/charts.css`; modify `board.js`, `board.html`, `admin.js`, `index.html`. Test: `tests/js/chart-core.test.mjs`.

**Interfaces, produces:**
- `WalliChartCore.chartsIn(text) → string[]`: `board.battery`, `board.voltage`, `board.signal` in text order, once each, ignoring case
- `WalliChartCore.lines(entries, name, { from, to, points, intervalSeconds }) → [{time, value}][]`: breaks after a missing value, or when the next request is later than the asked sleep plus two intervals (the page's existing "overdue" rule); averages to at most `points`
- `WalliChartCore.scale(name, values, lowBattMv) → {min, max}`: battery 0–100, the others fit the data
- `WalliCharts.create({ deviceId, names }) → { node, update({ names, intervalSeconds, lowBattMv }), reload() }`

- [x] Tests for the three core functions, including a night pause (no break), three missed updates (break) and averaging that doesn't join a gap
- [x] Run them, see them fail; implement; run them, see them pass
- [x] Editor: one instance below the properties, so the range survives a new selection. Cards: one per card, reloaded only when the panel has reported since
- [x] Look at both pages with sample data, light and dark

### Task 5: Documentation and final check

- [x] `docs/protocol.md` §2.1, §2.4, §5, §5.2; both server and main README
- [x] All tests on all three parts, firmware build, a read through the whole change
