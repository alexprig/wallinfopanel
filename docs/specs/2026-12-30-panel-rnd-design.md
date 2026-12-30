# Panel R&D tests on the setup page — design

*Date: 2026-12-30. Status: approved in conversation. Touches the setup page, WallISetup (firmware 0.5.0) and `docs/protocol.md`.*

## 1. Intent

Find out what the panel can really do: update any region (black/white, grey) and the whole screen with different methods, from buttons on the setup page next to **Tools**. The result is judged by eye; the page adds the times.

**Goals:** any region on the 8-px grid; black/white and grey regions; four whole-screen methods on the same pictures; an adjustable grey pulse.
**Non-goals:** using the new methods for normal updates; pictures sent by the user; saving settings or results.
**Anti-goals:** a test that leaves the panel under voltage, or a panel that later shows a test picture as if it were current.

## 2. Approaches

| Approach | Trade-off | Decision |
|---|---|---|
| **The panel draws the test pictures** | Needs new firmware. No Wi-Fi, exact timing | **Chosen** |
| The page sends pictures over USB | Any picture, but ≥ 5 s per picture at 115200 and needs a binary transfer | Rejected |
| The server makes them | Reuses the update path, but mixes network problems into the results | Rejected |

Grey regions: adjustable strength (**chosen**), one fixed recipe, or none.

## 3. What the user sees

An **R&D** card below Tools:
- **Region:** X, Y, W, H with presets Small, Half, Centre seam. X and W grow to the 8-px grid. Fill: Black, White, Invert, Checkerboard, Text, Greys. Grey pulse strength 1–15. Buttons **Draw base picture** (text and all four greys, so damage outside the region shows) and **Update region**.
- **Whole screen:** picture Text, Checkerboard, Greys, Black, White; buttons **4-grey**, **Normal B/W**, **Quick B/W**, **No-flash B/W**. Black/white methods show greys as dots.
- **Clean screen:** black, then white, with the normal refresh.
- Last run: method, region, times, no-flash updates since the last full refresh. From 5 on, the page suggests cleaning. It also says when the previous refresh was less than 180 s ago (Waveshare's minimum); it doesn't block.
- Disabled, with a note, when the firmware has no R&D support.

## 4. Panel methods

| Method | How | Source |
|---|---|---|
| 4-grey | existing | Waveshare |
| Normal B/W | built-in waveform, `0x22 F7` | Waveshare, GxEPD2 |
| Quick B/W | same, with the temperature set to 100 °C, `0x22 C7` | Waveshare |
| No-flash B/W, B/W region | existing partial refresh, `0x22 FF`: only pixels that differ are driven | GxEPD2 |
| Grey region | see below | **own experiment** |

A pixel that was grey and becomes black or white is always driven: its "old" bit is set to the opposite of the new one. Otherwise light grey → white would look unchanged to the controller.

**Grey region:** two no-flash passes make the region black, then white (an even start). A third pass uses a custom waveform in which level 3 (white, and everything outside the region) isn't driven, light grey is driven dark for *s* frames, dark grey for 2*s*, black for max(3*s*, 12). *s* is the strength. Voltages and frame rate are those of the 4-grey waveform.

The direction of the pulse is inferred, not documented: the SSD1683 datasheet couldn't be downloaded. In Waveshare's 4-grey waveforms for the 5.79" and 4.2" panels, black ends with voltage code `10` and white with `01`.

## 5. Safety
- The firmware rejects a strength outside 1–15 and an invalid region.
- The panel sleeps and loses power after every test, also after a failure.
- Tests forget the stored picture's ETag, so the next normal update loads the real picture.
- After a failed refresh the picture on the panel is unknown: region and no-flash tests then ask for a base picture first.

## 6. To verify on the panel
Everything new here: Normal and Quick, the grey region's direction, strength, evenness and ghosting, and the seam at x ≈ 392–400.
