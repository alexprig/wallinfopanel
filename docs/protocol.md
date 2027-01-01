# WallInfoPanel — Protocol v2 (device ↔ server, setup page ↔ device)

*Date: 2026-12-27. v2 replaces v1 without compatibility: update server and firmware together. This is the authoritative contract between **WallISetup** (ESP8266 firmware) and **WallIServer** (.NET API + setup page). Both implementations must follow it exactly.*

---

## 1. Image format `gray2`

| Property | Value |
|----------|-------|
| Size | 792 × 272 px, landscape, row 0 = top, column 0 = left |
| Levels | 4: **0 = black, 1 = dark grey, 2 = light grey, 3 = white** |
| Encoding | Two **bit planes**. Each plane is 1 bit/pixel, **99 bytes per row**, 272 rows, row-major, **MSB = leftmost pixel** of the byte |
| Plane size | 99 × 272 = **26,928 B** |
| Plane 0 | **bit 0** (LSB) of each pixel value. Goes to controller RAM `0x24` (master half) / `0xA4` (slave half) |
| Plane 1 | **bit 1** (MSB) of each pixel value. Goes to controller RAM `0x26` / `0xA6` |
| Full image body | plane 0 ‖ plane 1 = **53,856 B** |

The mapping comes from the Waveshare reference driver (`EPD_5in79_4GrayDisplay`): white = `11`, light grey = `10`, dark grey = `01`, black = `00`. RAM `0x24` gets the low bit, `0x26` the high bit.

**Example:** a white pixel (3 = `11`) is 1 in both planes. A black pixel (0) is 0 in both. Light grey (2 = `10`) is 0 in plane 0 and 1 in plane 1.

### 1.1 Regions
A region is a rectangle `x,y,w,h` with:
- `x % 8 == 0`, `w % 8 == 0`, `w ≥ 8`, `h ≥ 1`
- `x + w ≤ 792`, `y + h ≤ 272`

A response holds 1 to 8 regions. They never overlap and are listed by `x`, then `y`.

**Body:** plane 0, then plane 1. In each plane, the rows from top to bottom. In each row, the bytes of every region that covers it, in list order (so left to right). The length is the sum of **`2 · h · w/8`**.

This is the order of the full image, so the panel can copy its old image into a new file from start to end and replace the region bytes on the way, without seeking. One region of `0,0,792,272` is exactly the full image body.

---

## 2. Update endpoint (device → server)

```
GET /api/panel/{deviceId}
```
`deviceId` matches `^[a-z0-9-]{1,32}$`. The device's configured `url` is the full URL of this endpoint, e.g. `http://192.168.1.10:5080/api/panel/livingroom`.

### 2.1 Request headers

| Header | Required | Value |
|--------|----------|-------|
| `Authorization` | yes | `Bearer <token>` |
| `If-None-Match` | no | The ETag of the image the device currently shows, **byte-for-byte as received** (including quotes). Omitted on an initialisation run, when no valid image is stored, or on the retry after rejected regions |
| `X-Fw` | yes | Firmware version, e.g. `0.3.0` |
| `X-Batt-mV` | yes | Battery voltage in mV (integer) |
| `X-Rssi` | yes | Wi-Fi RSSI in dBm (integer) |
| `X-Name` | no | The panel's configured `name` (§3.1), percent-encoded UTF-8: everything but `A-Z a-z 0-9 - . _ ~` as `%XX`. Since firmware 0.3.0 |
| `X-Ssid` | no | The Wi-Fi network, encoded like `X-Name`. Since firmware 0.3.0 |
| `X-Ip` | no | The panel's own IPv4 address. Since firmware 0.3.0 |
| `X-Fast-Count` | yes | Fast refreshes since the last normal one (0 after a normal refresh). Without it the server never asks for a fast refresh |
| `X-Max-Fast` | no | The panel's `maxFast` (§3.1): fast refreshes in a row before a full one. Since firmware 0.4.0 |
| `X-Boot` | yes | `init` (power-on / reset / after setup) or `timer` (deep-sleep wake) |
| `X-Last-Error` | no | Error name (§4) of the previous failed cycle |
| `User-Agent` | yes | `WallISetup/<fw>` |

### 2.2 Responses

| Status | Headers | Body | Device action |
|--------|---------|------|---------------|
| **200, full image** | `ETag`, `X-Format: gray2`, `X-Refresh: full`, `Content-Type: application/octet-stream`, `Content-Length: 53856`, parameter headers | 53,856 B | Replace the stored image, store the ETag, redraw |
| **200, regions** | as above plus `X-Regions: x,y,w,h;…` and `X-Base: <etag>`; `X-Refresh: fast` or `full`; `Content-Length` = sum of `2·h·w/8` | §1.1 | Apply **only if** `X-Base` equals the device's stored ETag **and** a valid stored image exists. Otherwise discard and **retry once in the same wake without `If-None-Match`**. After applying: store the new ETag, redraw as `X-Refresh` says |
| **304 Not Modified** | `ETag`, parameter headers | none | Apply the parameters, no redraw |
| **304, clean-up** | as above plus `X-Refresh: full` | none | Apply the parameters and redraw the stored image with the normal refresh |
| **401** | `WWW-Authenticate: Bearer` | ProblemDetails | Wrong token **or unknown device id**. Both look identical, so ids can't be discovered without a token. Error `auth_rejected` |
| other | — | — | Error `bad_response` (`server_unreachable` on a connect failure or timeout) |

A `200` with an `X-Format` other than `gray2`, a missing or wrong `Content-Length`, an invalid `X-Regions`, or a short body → error `bad_response`. The previously shown image stays.

**`X-Refresh`:** `full` is the normal 4-grey refresh. `fast` is the black/white refresh without flashing; it leaves grey pixels alone and needs the old image as well as the new one. A device that can't do the fast refresh (for example because the old image is gone) uses the normal one.

### 2.3 Parameter headers (on 200 and 304)

| Header | Meaning | Device rule |
|--------|---------|-------------|
| `X-Interval` | The device's regular interval in seconds | Clamp to **180 … 86400**, persist if changed |
| `X-Next-Interval` | Optional. Seconds until the next wake, **this time only** (night pause, a new date, a calendar event, or set by the admin) | Clamp to **180 … 86400**, use for the next sleep instead of `X-Interval`, never persist |
| `X-Low-Batt-mV` | Low-battery threshold for the LED warning on init runs | Accept 2800 … 4200, persist if changed |
| `X-Url` | Move the device to a new update URL | Must start with `http://`, be ≤ 160 bytes and contain visible ASCII only. Stored as *pending*: the next cycle tries it. On success it becomes `url`; on failure the device falls back to the old `url` and drops the pending one |

### 2.4 Server rules
- **Image:** every request draws the device's board (§5.2) with the current parameter values. A new device starts with a board that shows a sample picture; without a saved board the panel is white.
- **ETag:** `"` + the first 16 hex chars of SHA-256(full image body) + `"`.
- **What to send:** the server keeps the last **8 image versions** per device, keyed by ETag, and compares the new image with the one named in `If-None-Match`.
  - Identical: **304**.
  - Known version: the differing pixels are grouped into up to 8 **regions**. They are sent if together they are ≤ 0.6 · 53856 B, or if the update is fast. Otherwise the **full image**.
  - Unknown or missing `If-None-Match`: the **full image**.
- **Fast refresh:** `X-Refresh: fast` if every differing pixel is black or white in both images and `X-Fast-Count` is below the limit: the admin's `maxFastRefreshes` (§5), else `X-Max-Fast` (1 … 50), else **5**. The admin's value stays on the server; the panel isn't told.
- **Clean-up:** after **4** polls in a row without a change while `X-Fast-Count` > 0, the 304 carries `X-Refresh: full`.
- **Next interval:** `X-Next-Interval` is sent when the next wake differs from the regular interval. In this order:
  1. The value set by the admin (`nextIntervalSeconds`), for one sleep. It is sent again on a retry in the same wake, and after a wake that reported `X-Last-Error`.
  2. If something on the board changes before the regular wake, the wake moves to 60 s after that change: midnight for `{date}`; the next start or end of an event, or midnight, for a `calendar` widget. `{time}` and the time until the next event never shorten the interval.
  3. The night pause: each device has an optional `nightStart`/`nightEnd` (`HH:mm`) and a `timeZone` (IANA, e.g. `Europe/Berlin`). If that wake falls inside the night, the seconds until `nightEnd` (local time), capped at 86400.
- **Telemetry:** store last-seen time, firmware, battery, RSSI, boot type and last error from the request headers.
- **Board parameters:** name, battery, IP address, network, signal and firmware are also kept one by one, each with the time of the request that brought it. A value that is missing or unusable (battery outside 1000 … 15000 mV, signal outside −120 … −1 dBm, a name or network that isn't 1 … 32 bytes of printable UTF-8) keeps the older one.
- **History:** every accepted request adds a line to `devices/{id}/history/{yyyy-MM-dd}.jsonl` (UTC days, kept for 30 days). If that fails, the panel is answered normally.

---

## 3. Setup serial protocol (setup page ↔ device)

- **Link:** USB serial 115200 8N1 through the CH340G, with **one JSON object per line** (`\n`). Lines that aren't JSON (ROM boot noise at 74880 baud) are ignored by both sides.
- **Request:** `{"id":<int>,"cmd":"<name>", ...}`
- **Response:** `{"id":<same>,"ok":true, ...}` or `{"id":<same>,"ok":false,"err":"<code>","msg":"<text>"[,"field":"<key>"]}`
- **Events** (no `id`): `{"evt":"ready","fw":"0.3.0","mode":"setup"}` once the device is ready to receive commands, and `{"evt":"log","msg":"..."}`.
- Maximum line length: 1024 bytes.

| `cmd` | Extra request fields | Success response fields |
|-------|----------------------|-------------------------|
| `info` | — | `fw`, `mac`, `chip` (`"ESP8266"`), `flash` (bytes), `heap` (bytes), `batt_mV`, `hasImage` (bool), `etag` (string, may be empty), `rnd` (`true` when the firmware has the `rnd` command) |
| `get` | — | `cfg`: the configuration object (§3.1), with secrets replaced by `"***"` when set or `""` when unset |
| `set` | `cfg`: full or partial configuration object | — . A secret field that is absent, empty or `"***"` keeps its stored value. Validation errors: `err:"invalid"`, `field`, `msg` |
| `scan` | — | `nets`: `[{"ssid","rssi","ch","enc"}]`, sorted by RSSI, duplicates removed |
| `test_wifi` | — | `ip`, `rssi`, `ms`. Failure: `err` = error name (§4) |
| `test_update` | — | `http` (status code), `bytes`, `region` (bool), `interval`, `ms`. Runs one complete update cycle (fetch + store + redraw). Failure: `err` = error name |
| `test_display` | — | `ms`. Draws a test pattern (4 grey bars + text) |
| `rnd` | `op` and its fields (§3.2) | `ms` (whole test), `refreshMs` (only while the panel was drawing), `noFlash` (no-flash updates since the last full refresh). Since firmware 0.5.0 |
| `factory_reset` | `confirm: true` | — . Erases the configuration and the stored image |
| `reboot` | — | — . The device answers, then restarts |
| `run` | — | `interval`. The device answers, runs one update cycle (like an init run, with LED result code), then deep-sleeps. The next boot follows the switches: with the setup (CH340) switch still ON it comes back in setup mode. Fails with `no_config` when nothing is saved. Not on the setup page: the switch is the way to leave setup |

### 3.1 Configuration object
Dotted keys mean **nested objects**: `{"name":…, "wifi":{"ssid":…,"pass":…}, "net":{"ip":…,"gw":…,"mask":…,"dns":…}, "url":…, "token":…, "interval":…, "lowBatt_mV":…, "battScale_mV":…, "maxFast":…}`.

**Known limitation (v1):** an empty secret means "keep", so a stored Wi-Fi password can only be removed (switching to an open network) with `factory_reset`.


String limits are in **bytes** (UTF-8), so non-ASCII letters count as 2 or more. A string containing `\u0000` is rejected.

| Key | Type | Rule | Default |
|-----|------|------|---------|
| `name` | string | 1–32 bytes | `wallpanel-<last 4 hex of MAC>` |
| `wifi.ssid` | string | 1–32 bytes, **required** | — |
| `wifi.pass` | string, secret | empty (open network) or 8–63 bytes | — |
| `net.ip`, `net.gw`, `net.mask`, `net.dns` | string | dotted IPv4. Either all four empty (DHCP) or `ip`, `gw`, `mask` valid (`dns` optional, defaults to `gw`) | all empty |
| `url` | string | starts with `http://`, ≤ 160 bytes, visible ASCII only (no spaces), **required** | — |
| `token` | string, secret | 1–64 bytes, visible ASCII only (no spaces or line breaks), **required** | — |
| `interval` | int | 180 … 86400 s | 900 |
| `lowBatt_mV` | int | 2800 … 4200 | 3300 |
| `battScale_mV` | int | 1000 … 15000. Battery mV that reads as 1023 on A0 (depends on the divider) | 4200 |
| `maxFast` | int | 1 … 50. Fast refreshes in a row before a full one; the server can override it. Since firmware 0.4.0 | 5 |

### 3.2 R&D tests (`rnd`)
The panel draws a test picture itself and shows it with the chosen refresh method. Afterwards it forgets the stored image's ETag, so the next update loads the real picture. Design: [`specs/2026-12-30-panel-rnd-design.md`](specs/2026-12-30-panel-rnd-design.md).

| `op` | Fields | What |
|------|--------|------|
| `base` | — | Text and the four grey levels, 4-grey refresh |
| `region` | `fill`, `x`, `y`, `w`, `h`, `pulse` | Changes only this region (§1.1 rules: `x` and `w` are multiples of 8). `greys` uses the experimental grey waveform with `pulse` 1 … 15 (default 3); other fills use the no-flash refresh |
| `screen` | `fill`, `method` | Whole screen |
| `clean` | — | Black, then white, normal refresh |

`fill`: `black`, `white`, `invert`, `checker`, `text`, `greys`. `method`: `grey4`, `normal`, `quick`, `noflash`; the last three show greys as dots.
Errors: `invalid` with `field`, `no_base` (the picture on the panel is unknown: run `base` first), `storage`, `display`.

---

## 4. Error names and LED codes

| LED blinks | Name | Meaning |
|------------|------|---------|
| solid 3 s | `ok` | Success |
| 2 | `no_config` | Missing or invalid configuration |
| 3 | `wifi_not_found` | SSID not found |
| 4 | `wifi_auth` | Wi-Fi password rejected |
| 5 | `no_ip` | Connected but no IP (DHCP / static IP problem) or connect timeout |
| 6 | `server_unreachable` | DNS failure, connection refused, timeout |
| 7 | `auth_rejected` | HTTP 401 / 403 |
| 8 | `bad_response` | Any other HTTP status or malformed response |
| 9 | `display` | E-paper BUSY timeout |
| 3 fast double-blinks before the code | `low_battery` | Battery below `lowBatt_mV` (init runs only) |

---

## 5. Admin API (server only)

All admin endpoints require the header `X-Api-Key: <WallIServer:AdminApiKey>`.

| Method | Path | Body / query | Response |
|--------|------|--------------|----------|
| GET | `/api/devices` | — | list of devices (without token) with telemetry |
| POST | `/api/devices` | JSON `{id, name?, intervalSeconds?, nextIntervalSeconds?, nightStart?, nightEnd?, timeZone?, lowBattMv?, maxFastRefreshes?, pendingUrl?}`. Defaults: name = id, interval 900, timeZone `UTC`, lowBattMv 3300. 409 if the id exists | **201** `{device, token}`. The token is shown only once |
| GET | `/api/devices/{id}` | — | device + telemetry + current ETag |
| PUT | `/api/devices/{id}` | JSON with the same fields as POST (except `id`). **Partial update**; `""` clears `nightStart`, `nightEnd`, `pendingUrl`; `nextIntervalSeconds: 0` cancels it; `maxFastRefreshes: 0` removes it, so that the panel's setting counts | updated device |
| DELETE | `/api/devices/{id}` | — | 204 |
| GET | `/api/devices/{id}/history` | `days` (1 … 30, default 7) | what the panel reported, oldest first: `[{time, name, battMv, battery, ip, ssid, rssi, firmware, sleepSeconds}]`. `battery` is in percent; `null` = not reported. 400 for other `days` |
| POST | `/api/devices/{id}/token` | — | `{token}` (rotates it; the old token stops working) |
| GET | `/api/devices/{id}/board` | — | the board (§5.2) |
| PUT | `/api/devices/{id}/board` | board JSON | the saved board. 400 names the field, e.g. `components[2].w` |
| POST | `/api/devices/{id}/board/preview` | board JSON | PNG of that board; nothing is saved |
| GET | `/api/devices/{id}/board.png` | — | PNG of the saved board, drawn now |
| GET | `/api/pictures` | — | the picture library: `[{id, name, width, height, createdAt}]`, newest first |
| POST | `/api/pictures` | multipart field `file` (PNG/JPEG/BMP/GIF/WebP, ≤ 20 MB) | **201** picture. Stored as PNG, at most 1600 px on the longer side. The same content gets the same id |
| GET | `/api/pictures/{id}` | — | PNG |
| DELETE | `/api/pictures/{id}` | — | 204. **409** while a board uses it |
| GET | `/api/parameters` | `device` (optional id, for its time zone and its `board.*` values) | `[{name, type, value, defaultFormat}]`; `type` is `time`, `date`, `dateTime`, `number` or `text` |
| GET | `/api/widgets` | — | `[{type, name, defaultWidth, defaultHeight, credit, creditUrl, sharedSettings, ownSettings, shared}]`: the widgets, their settings (`{name, label, kind, default, options, hint}`; `kind` is `choice`, `flags`, `place`, `toggle`, `links`, `number` or `parameter`) and the current shared values |
| PUT | `/api/widgets/{type}/settings` | JSON with the widget's shared settings; those left out get their defaults | all shared settings. 400 names the setting, 404 for an unknown widget |
| POST | `/api/widgets/{type}/problems` | JSON with the own settings of a copy | `[{setting, index, message}]`: entries that can't be loaded, such as calendar links, and why. May take up to 5 s. 400 and 404 as above |
| GET | `/api/places` | `query` (2 … 100 characters) | `[{name, region, latitude, longitude}]` from the place search. 400 for a query outside 2 … 100 characters, 502 if the search can't be reached |
| GET | `/api/server-info` | — (**no key**, public) | `{addresses: string[], port: number, localOnly: bool}`: the server's private (RFC 1918) LAN IPv4 addresses and listening port. `localOnly`: it listens on loopback only, so panels can't reach it; `addresses` is empty then. Never reports public/VPN addresses |

### 5.1 Server behaviour notes
- **Night window** is `[nightStart, nightEnd)` in the device's time zone. It may cross midnight. `nightStart == nightEnd` is rejected. Across DST changes the first `nightEnd` at or after the wake time is used.
- **`X-Url`** is sent while the device's `pendingUrl` is set (`http://…`, at most 160 characters, no spaces or non-ASCII characters). The server clears it when a request arrives at exactly that URL, or when the admin sets it to `""`.
- **Missing telemetry headers** are accepted; whatever is present is recorded.
- **Behind a reverse proxy:** make sure custom headers on `304` responses (`X-Interval`, `X-Refresh`) are passed through.

### 5.2 Boards
```json
{ "components": [
  { "type": "text", "x": 16, "y": 16, "w": 240, "h": 80, "text": "{time:HH:mm}", "size": 60 },
  { "type": "image", "x": 400, "y": 0, "w": 392, "h": 272, "pictureId": "0123456789abcdef", "fit": "cover" }
] }
```
Up to 50 components, drawn in order, the last on top. `x`, `y` −2000 … 2000; `w`, `h` 8 … 2000, all in pixels. Parts outside the panel are cut off.

| Type | Field | Rule | Default |
|------|-------|------|---------|
| `text` | `text` | ≤ 200 characters, may contain line breaks. Empty = a filled box | `""` |
| | `size` | 8 … 272 px | 24 |
| | `bold` | true / false | false |
| | `smooth` | true / false. Soft edges in grey. Changes to such a text use the normal refresh, so turn it off for texts that change often | true |
| | `align` | `left`, `center`, `right` | `left` |
| | `level` | text level, 0 (black) … 3 (white) | 0 |
| | `background` | box level 0 … 3, or `null` for none | 3 |
| `image` | `pictureId` | a picture in the library | required |
| | `fit` | `contain`, `cover`, `stretch` | `contain` |
| | `rotation` | 0 … 359° clockwise, around the box centre | 0 |
| | `dither` | true / false | true |
| `widget` | `widget` | a widget from `/api/widgets`, e.g. `weather` | required |
| | `background` | box level 0 … 3, or `null` for none | 3 |
| | `dither` | true / false. Patterns of black and white dots instead of grey and hard instead of soft edges, so that changes use the fast refresh. Without a `background`, the pixels below must be black and white too | false |
| | `settings` | the widget's own settings for this copy; those left out have their defaults | `{}` |

**Parameters** in texts: `{name}` or `{name:format}`. Available: `time` (default `HH:mm`) and `date` (default `dd.MM.yyyy`), in the device's time zone, with .NET format strings and English names. An unknown parameter, a value that was never reported or an unusable format shows `—`. A missing picture shows an empty frame, and so does an unknown or failing widget. Picture pixels less than half opaque are left out; the others are drawn in their own colour.

What the panel reported about itself. None of these wakes the panel early.

| Parameter | Shows | Default format |
|-----------|-------|----------------|
| `board.name` | the name configured on the panel | text, no formats |
| `board.battery` | charge of a Li-ion cell (3.0 V = 0, 4.2 V = 100), in steps of 5 | `0'%'` |
| `board.voltage` | battery voltage | `0.00' V'` |
| `board.ip`, `board.wifi`, `board.firmware` | IP address, network, firmware version | text, no formats |
| `board.signal` | Wi-Fi signal | `0' dBm'` |
| `board.updated` | time of the last request, in the device's time zone | `dd.MM. HH:mm` |

**Weather** (`weather`, 296 × 248 by default). A place is `null` or `{name, latitude, longitude}`.

| Settings | Name | Values | Default |
|----------|------|--------|---------|
| shared | `place` | default place | `null` |
| shared | `temperature` | `c`, `f` | `c` |
| shared | `wind` | `kmh`, `ms`, `mph`, `kn` | `kmh` |
| shared | `pressure` | `hpa`, `mmhg`, `inhg` | `hpa` |
| shared | `refreshMinutes` | `"15"`, `"30"`, `"60"`, `"120"`, `"180"`, `"240"` (strings) | `"30"` |
| own | `place` | `null` = the shared default | `null` |
| own | `parts` | list of `now`, `details`, `hours`, `forecast`, at least one. Parts that don't fit are left out, the last one first | all |

The server fetches the weather in the background for the places on the boards; a panel request never waits for it, and new weather doesn't wake the panel. The hours start at the one of the last fetch, so between fetches the widget changes only at midnight (or when the weather gets old). The box says "Choose a place" without a place and "No data" without weather from the last 6 h. Weather older than two fetch intervals, or than one interval plus 1 hour if that is sooner, is marked "as of HH:mm" (time of the place).

**Calendar** (`calendar`, 264 × 248 by default). Today's events in the device's time zone, the next one white on black, and below them those of the next days. No shared settings.

| Settings | Name | Values | Default |
|----------|------|--------|---------|
| own | `link` | list of up to 10 iCal addresses (`https`, `http` or `webcal`, ≤ 1000 characters each) or web page links of public Google calendars (`…?cid=`, `…/embed?src=`). A single one can be a plain string | `[]` |
| own | `clock` | `"24"`, `"12"` (strings) | `"24"` |
| own | `showCountdown` | true / false. Time until the next event, "in 2:18" | true |
| own | `showPassed` | true / false. Passed events, where there is space left | true |
| own | `showUpcoming` | true / false. Events that start in the next 14 days, where there is space left | true |
| own | `strikePassed` | true / false | true |

Everything is drawn in black and white, the titles of passed events dithered, so changes use the fast refresh (on a white or black `background`).

The server fetches the calendars on the boards every 15 minutes in the background; a panel request never waits for it. The box says "Choose a calendar" without a link and "No data" without a copy from the last 24 h; if only some of several calendars lack one, the header says "1 calendar missing". An event that is in several calendars is shown once. Times in a time zone the server doesn't know are read as local. Damaged events and those repeating extremely often (such as every second or minute) are left out, and so are characters the font lacks, such as emoji.

**Antenna signal strength** (`signal`, 64 × 64 by default). A numeric parameter as a symbol that is filled in steps. No shared settings.

| Settings | Name | Values | Default |
|----------|------|--------|---------|
| own | `value` | name of a parameter, ≤ 64 characters | `"board.signal"` |
| own | `min`, `max` | numbers from −10⁹ to 10⁹. `min` above `max` turns the scale around | `-90`, `-50` |
| own | `type` | `vertical` (a dot and 3 arcs), `horizontal` (5 bars) | `vertical` |
| own | `foreground` | `"0"` (black) … `"3"` (white) (strings) | `"0"` |

Nothing is filled at `min` or below, everything at `max` or above; in between it rounds up. The other parts are outlines. A line through the symbol means that there is no value: never reported, unknown or not a number. "Min = max" is shown when the two are equal. There are no soft edges, so black and white changes use the fast refresh.
