# Board parameters, with history and charts: design

**Status:** approved on 2026-12-28. Items marked *(my call)* were filled in while writing.

## Why

The panel should report facts about itself with every request, so a board can show them and the board editor can show how battery and signal developed.

## Goals

- The panel sends its name, battery, IP address, Wi-Fi network, signal and firmware with every request.
- The server stores each value with the time of the request that brought it.
- Texts on a board can show the latest values, like `{time}` and `{date}`.
- The server keeps 30 days of values per device, and the board editor draws battery, voltage and signal charts from them, below the properties of the selected parameter. The device cards on the admin page show battery and signal charts.

**Not included:** alerts, charts on the panel itself, exporting the history, parameters from other sources, estimating the remaining battery time.

**It has failed if** a problem with the history stops a panel from updating, or a changing value wakes the panel more often.

## Parameters

| In a text | Example | Source |
|---|---|---|
| `{board.name}` | `wallpanel-3fa2` | new: the name saved on the panel, not the one on the admin page |
| `{board.battery}` | `70%` | worked out from the voltage |
| `{board.voltage}` | `3.92 V` | already sent |
| `{board.ip}` | `192.168.1.42` | new: the panel's own address |
| `{board.wifi}` | `Home` | new: network name |
| `{board.signal}` | `-61 dBm` | already sent |
| `{board.firmware}` | `0.3.0` | already sent |
| `{board.updated}` | `28.12. 22:03` | server time of the last request, in the device's time zone; takes a format like `{time}` |

- They appear in the board editor's parameter list with their latest values.
- The panel's image uses the values of the request being answered. The editor's preview uses the last stored ones.
- A value that was never reported shows `—`.
- None of them wakes the panel early.

**Battery percentage** *(my call)*: read from a curve for a normal Li-ion cell, 4.2 V = 100 % and 3.0 V = 0 %, rounded to 5 % so that small voltage changes don't redraw the board. A reading below 1 V means no battery is wired; battery and voltage are then not reported. LiFePO4 is not supported.

## What the panel sends

Three new request headers: `X-Name`, `X-Ip` and `X-Ssid`. Name and network can hold non-English letters, so both are percent-encoded UTF-8 *(my call)*. The firmware becomes 0.3.0.

- All three are optional for the server. Panels with older firmware keep working and show `—` for the new values.
- The server checks length and content, and treats an unusable value as missing.
- The panel talks plain HTTP, so name and network name are readable on the local network, as the token already is.

## Storage

- **Latest values:** in the device's file, each with its own time. A value missing from a request keeps its older value and time.
- **History:** one line per accepted request, holding the time, the reported values and the sleep the server asked for (so the charts can tell a night pause from missed updates), in one file per device and UTC day. Files older than 30 days are deleted. At the default 15 minutes that is about 2,900 lines per device.
- Requests with a wrong token are never recorded. Deleting a device deletes its history.
- If the history can't be written, the server logs it and answers the panel normally. A damaged line is skipped when reading.
- `GET /api/devices/{id}/history?days=1…30` returns the entries, oldest first, behind the admin key.

## Charts in the board editor

Selecting a text that contains `{board.battery}`, `{board.voltage}` or `{board.signal}` shows that parameter's chart in the column on the right, below the text's properties (position, size, colour, buttons):

```
 Text   [ {board.battery}    ]
 Size, Align, Colour, X, Y …
 [Duplicate] [Delete]
 ───────────────────────────
 Battery                 70%
 100 ┤▔▔╲▁▁▁
     │      ╲▁▁▁╲▁▁
   0 ┤
     └──────────────────────
     22 Dec           28 Dec
 [24 hours] [7 days] [30 days]
```

- A text with several of these parameters gets one chart for each, in the order of the text. The charts follow while the text is edited.
- The other parameters are not numbers and get no chart *(my call)*.
- 7 days is selected at first. The choice applies to all charts in the editor until the page is reloaded.
- The voltage chart has a dashed line at the device's low-battery limit.
- Pointing at a chart shows the value and the time. Times are in the browser's time zone.
- The line breaks where the panel missed updates, instead of joining over the gap. A night pause is not a missed update.
- Long ranges are averaged to fit the width, about 240 px.
- Without values the chart says "No data yet".
- If the history can't be loaded, the chart says so and the editor keeps working.
- The page draws the charts itself, without a chart library, in its light and dark colours.

## Charts on the device cards

Each device's card on the admin page shows the battery and signal charts below the board picture, with the same ranges and rules as in the editor.

- The battery chart shows the percentage, as in the editor *(my call)*. The voltage chart is only in the editor.
- The range is chosen per card.
- The charts reload with the rest of the page, every 30 seconds.

## Known limit

The signal changes on almost every request, so a board with `{board.signal}` redraws on almost every wake, and at least every sixth redraw flashes. The battery values change far less often.

## Tests

- **Server:** each value stored with its time; missing values keep the old one; unusable values; older firmware; percentages; values of the current request in the image; history written, pruned and read; a history failure doesn't stop the update; wrong token not recorded.
- **Firmware:** encoding of names, on the host. The rest needs a run on the real panel.
- **Editor and cards:** which charts a text gets, averaging and gaps.

## Approaches

1. **One header per value, daily history files (chosen).** Fits how the panel already reports and how the server already stores. A new parameter needs a small change on both sides.
2. **One JSON header with all values, stored as sent.** New parameters would need no server change, but the server couldn't check or format them, and the existing headers would have to be kept anyway for older firmware.
3. **A database for the history.** Better for long periods and complex queries, but a new dependency for a few thousand lines per device.
