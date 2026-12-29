# Antenna signal strength widget: implementation plan

**Goal:** a `signal` widget that shows a numeric parameter as a Wi-Fi fan or 5 bars.

**Spec:** `docs/superpowers/specs/2026-12-29-signal-widget-design.md`

**Constraints:** hard edges only; no firmware or protocol change; commit only when the user asks.

**Review focus:** value never reported; Min above or equal to Max; a parameter that isn't a number or no longer exists; half-typed numbers in the editor; very small and very wide boxes.

## Tasks

- [x] **Settings:** `SettingKind.Number` (finite, −1e9 … 1e9) and `SettingKind.Parameter` (a parameter name, ≤ 64 characters) in `Widgets/WidgetSetting.cs`. Tests in `WidgetTests.cs`.
- [x] **Values:** `WidgetContext.Parameters`, filled by `Boards/BoardService.cs`.
- [x] **Widget:** `Widgets/Signal/SignalWidget.cs` (settings, `SignalScale.Filled(value, min, max, parts)`) and `SignalDrawing.cs`; registered in `Program.cs`. Tests in `SignalWidgetTests.cs`, through the API, on the drawn pixels.
- [x] **Editor:** inputs for both kinds in `wwwroot/admin/widgets.js`; `board.js` passes the parameters.
- [x] **Docs:** `docs/protocol.md`, `README.md`, `WallIServer/README.md`.
- [x] **Check:** all tests, and the widget in the real editor.
