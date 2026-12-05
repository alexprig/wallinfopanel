# Fast black/white refresh — design

*Date: 2026-11-24. Status: draft for review. Touches WallIServer (API), WallISetup (firmware) and `docs/protocol.md`.*

## 1. Intent

Some parts of the panel should change often (text, numbers, small graphs, parts of pictures) without the slow 4-grey redraw. Today every update — even an 8×1 px change — ends in a full 4-grey refresh: ~4 s, the whole screen flashes black/white several times, and it costs the most energy of the cycle.

The panel's controller has a **black/white partial refresh** (~0.45–0.8 s, no flashing, only changed pixels move). It can't draw greys. So: when an update only changes pixels between black and white, the device uses the fast refresh; otherwise it keeps the 4-grey refresh.

All content is rendered on the server. The device only receives image bytes, as today.

## 2. Goals, non-goals, anti-goals

**Goals**
- Server marks an update as fast-eligible automatically, from the pixels; no per-device configuration.
- Upload API can produce pure black/white content (`bw=true`) so changes qualify.
- Firmware performs the fast partial refresh for eligible updates and a full 4-grey refresh periodically to clear ghosting.
- Any number of separate changed areas in one update (e.g. clock top-left and graph bottom-right).
- Old firmware keeps working unchanged against the new server.

**Non-goals**
- Faster wake-ups. The device still checks once per `X-Interval` (min 180 s). "Fast" is the refresh, not the latency.
- Named zones (option 2 in the brainstorm) — can be layered on later.
- Grey content in fast updates.
- Multiple rectangles per HTTP response. The existing single bounding box is kept (see §4.3).

**Anti-goals** (would make this a failure even if it works)
- Grey parts of the picture that weren't changed fade, smear or get damaged by fast refreshes.
- Permanent ghosting because full refreshes stop happening.
- A device that ends up showing something different from what the server thinks it shows (ETag drift).

## 3. Approaches considered

| | Approach | Trade-off | Decision |
|-|----------|-----------|----------|
| 1 | **Server decides per pixel**: every changed pixel goes black↔white → `X-Refresh: fast` | No config, works for any content; the server must diff levels (cheap) | **Chosen** |
| 2 | Named fast zones per device, uploads addressed by zone name | Nicer for integrators; needs zone admin UI + API; restricts where fast content can be | Later, on top of 1 |
| 3 | Device decides from the pixels | More flash reads and logic on the ESP8266; server/admin can't tell which refresh a change gets | Rejected |

## 4. Design

### 4.1 Eligibility rule (server)

Given the base image the device has (`X-Base`, i.e. a stored version matching `If-None-Match`) and the current image, unpacked to levels:

> **Fast-eligible** ⇔ at least one pixel differs, **and** for every differing pixel both the old and the new level are in {0 = black, 3 = white}.

Unchanged pixels may be any level — they keep whatever grey they have.

Implemented directly on the packed planes (no unpack needed): a pixel is black/white iff its plane-0 bit equals its plane-1 bit. For each byte: `diff = (a0^b0) | (a1^b1)`, `greyA = a0^a1`, `greyB = b0^b1`; eligible iff `diff & (greyA | greyB)` is 0 for every byte and `diff` is non-zero somewhere.

### 4.2 Protocol changes (`docs/protocol.md`, stays v1-compatible)

New response header on **200 region** responses only:

| Header | Value | Meaning |
|--------|-------|---------|
| `X-Refresh` | `fast` | Every changed pixel inside the region goes black↔white relative to `X-Base`. Device **may** use the black/white partial refresh. Absent = full 4-grey refresh, as today |

Rules:
- `X-Refresh: fast` is only ever sent together with `X-Region` + `X-Base` (a full-image response has no known on-screen base, so it is never fast).
- When the update is fast-eligible the server **always** sends a region, ignoring the 60 % `RegionMaxRatio` limit (a region body is never larger than the full image). Reason: the device needs to know which bytes changed to rebuild the "old" picture (§4.5). Non-eligible updates keep the 60 % rule.
- Old firmware ignores the unknown header and does its normal full refresh — correct, just slower.

New request header from the device (telemetry only):

| Header | Required | Value |
|--------|----------|-------|
| `X-Fast-Count` | no | Number of fast refreshes since the last full refresh (0 … 255) |

Stored in telemetry and shown in admin; the server does not act on it.

### 4.3 Why one bounding box is enough

The partial refresh drives only pixels whose old and new values differ; everything else in the window is left alone. So the device always refreshes the **whole screen** in partial mode, and the size/number of changed areas only affects how many bytes go over Wi-Fi. Two far-apart areas give one big bounding box — more bytes (max 53,856 B, same as a full image), same visible result.

### 4.4 Upload API (`POST /api/devices/{id}/image`)

New query parameter:

| Param | Values | Default | Effect |
|-------|--------|---------|--------|
| `bw` | `true` / `false` | `false` | Quantise to **black and white only** (levels 0 and 3). `dither` still applies: `true` = 2-level Floyd–Steinberg (good for graphs/photos), `false` = threshold at 50 % luminance (crisp text) |

Works for both full renders and `x`,`y` pastes. With a paste only the pasted rectangle is re-quantised (existing behaviour), so a b/w paste onto a grey picture leaves the greys outside the paste untouched.

**Transparency in pastes** *(my call)*: pixels of the pasted image with **alpha = 0 keep the level underneath exactly** — they are not re-quantised (this applies with and without `bw`). Semi-transparent pixels are composited over the current image and quantised as today. This makes "text with a transparent background over a grey picture" work: only the glyph pixels change, and if those are b/w the update stays fast-eligible.

Response gets one new field:

| Field | Value |
|-------|-------|
| `refresh` | `"fast"` / `"full"` / `"none"` — what a device that currently shows the **previous** image would get (eligibility of previous → new; `"none"` if unchanged or no previous image) |

Admin UI: a "Black & white (fast refresh)" checkbox next to the existing dither option, and the upload result shows `refresh`. *(Builder's call on exact placement.)*

### 4.5 Firmware

**Receiving a fast region.** Today `receiveRegion` overwrites the region bytes of `/img.g2` in place. For a fast region it must first keep the **old plane-1 bytes of the region** (h · w/8 bytes, ≤ 26,928) in `/img.prev`, because the refresh needs the old picture. Only plane 1 is needed: inside the region every changed pixel is b/w (both bits equal), and unchanged pixels are identical in old and new.

**Writing controller RAM for the fast refresh** (whole screen, same windows / entry mode / master-slave byte-49 split as the current 4-grey path):
- `0x24` / `0xA4` (new) ← plane 1 of `/img.g2`
- `0x26` / `0xA6` (old) ← plane 1 of `/img.g2`, with the region rows replaced by `/img.prev`

Using plane 1 (the high bit) for both maps white→1, light grey→1, dark grey→0, black→0. For unchanged pixels old == new, so the partial waveform doesn't drive them and the greys stay.

**Command sequence** (from GxEPD2 `GxEPD2_579_GDEY0579T93`, which runs this panel at 0.45 s, cross-checked with Waveshare `EPD_5in79_Init_Partial` / `TurnOnDisplay_Partial`):
1. power on, reset, wait idle, `0x12` (SW reset), wait idle
2. windows + entry mode exactly as in `init4Gray` (master `0x11 0x01`, slave `0x91 0x00`, …) — no custom LUT, the OTP partial waveform is used
3. write the four RAMs above
4. `0x3C 0x80` (border), `0x21 0x00 0x10` (normal RAM use, cascade), `0x22 0xFF`, `0x20`, ≥ 200 µs, wait busy (timeout ~3 s)
5. `0x10 0x01` deep sleep, power off — as today

**When to use it** (pure function in `lib/core`, unit-tested on native):

```
useFast = response has X-Refresh: fast
          && fastCount < kMaxFastRefreshes (5)
          && not an init run
```
- fast refresh done → `fastCount++`
- 4-grey refresh done → `fastCount = 0`
- `fastCount` lives in `RtcState` (spare `pad` byte). Power loss resets it to 0, but a power-on is an init run, which always fetches the full image and does a 4-grey refresh, so that's consistent.
- When the server says fast but `fastCount` is at the limit, the device does a normal 4-grey refresh of the new image (it has the full image in flash after applying the region).
- **Idle clean-up** *(my call)*: if nothing changes for a while after fast refreshes, ghosting would otherwise stay until the next change. So on a **304** with `fastCount > 0`, the device counts idle cycles (`fastIdle`, second spare RTC byte); when `fastIdle` reaches **4** (~1 h at the default 900 s interval), it redraws `/img.g2` with a 4-grey refresh and resets both counters. Any redraw resets `fastIdle`. Cost: at most one extra 4-grey refresh per burst of fast updates.

**Failure handling** — unchanged contract: on a display error the ETag isn't stored, so the next cycle fetches a full image. `/img.prev` is deleted after each fast refresh attempt (success or not).

`test_update` (setup page) is unchanged *(my call)*: it stays an init-style run (full image, 4-grey refresh), so it can't exercise the fast path — that's tested in RUN mode (e.g. the `nodemcuv2_debug` bench build). No new field.

### 4.6 Server telemetry and admin

- `LastResponse` gains the value `region_fast`.
- `X-Fast-Count` is recorded and shown in the device details.

### 4.7 Keeping the device's base image *(my call)*

The server keeps the 8 newest versions per device. If an integrator uploads more than 8 times between two polls (e.g. a clock pushed every minute, device polling every 15 min), the version the device shows is evicted, the server can't diff against it, and every update falls back to a full image + 4-grey refresh — the feature would silently never apply.

Fix: the record stores **`LastServedETag`** — the ETag of the last 200 response (full or region) sent to the device. Pruning in `AddVersionAsync` never deletes that version (it is skipped; the cap can be exceeded by one). If the device didn't actually apply that response (e.g. display error), it sends a different/no `If-None-Match` and gets a full image as today, so nothing breaks.

## 5. Constraints

- ESP8266: ~40 KB free heap with Wi-Fi → stream from flash row by row (as `writeImage` does), never hold a plane in RAM. All SPI writes go through the 4-byte-aligned bounce buffer (`spiWriteAligned`).
- LittleFS: 1 MB; `/img.prev` adds ≤ 27 KB transiently.
- Waveshare: ≥ 180 s between refreshes (already enforced by `X-Interval` clamp), full refresh after ~5 partials (§4.5), panel must be put to deep sleep / powered off after each refresh (unchanged).
- Protocol must stay backwards compatible with firmware 0.1.0.
- Tests: .NET (xUnit) for quantiser, eligibility, endpoint headers, upload `bw`/`refresh`; native Unity tests for the `lib/core` decision and RAM-row merge helpers. The display sequence itself can only be verified on hardware.

## 6. Risks / to verify on hardware

1. **Grey preservation** — the main assumption is that the OTP partial waveform leaves same-value pixels undriven so dark/light greys survive. If greys visibly drift after a fast refresh, fallback: make eligibility stricter (whole image b/w) — a one-line server change.
2. **Ghosting** — 5 fast refreshes between full ones is Waveshare's guidance; may need tuning.
3. **Temperature** — `0x22 0xFF` loads the temperature and the OTP LUT itself, so no explicit temperature handling is planned.

## 7. Left to the builder

- Exact names, file layout and test structure.
- Admin UI placement of the checkbox and the `refresh` / `X-Fast-Count` display.
- Firmware version bump (`0.2.0` suggested).
- Whether the eligibility check lives in `Gray2Regions` or its own class.
