# Calendar Widget Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a widget that lists today's events from a shared iCal link and highlights the next one.

**Architecture:** the fetch-and-store part of Weather becomes a shared base; Calendar adds its own source on top. A calendar is reduced to plain events of a few days when it is fetched, so a panel request only reads a small file. A prepared widget can name the time it next changes, which feeds the existing one-time interval.

**Tech Stack:** .NET 10, SkiaSharp 4.155, xUnit v3, plain JS, `node --test`. New package: `Ical.Net` 5.2.4 (MIT).

**Spec:** [2026-12-28-calendar-widget-design.md](../superpowers/specs/2026-12-28-calendar-widget-design.md)

## Global Constraints

- Branch `feature/calendar-widget`. Firmware and the panel protocol (protocol.md §1–4) don't change, except the documented reasons for `X-Next-Interval`.
- Paths are relative to `WallIServer/`; `S/` = `src/WallIServer/`, `T/` = `tests/WallIServer.Tests/`.
- `dotnet test` and `node --test tests/js/*.test.mjs` pass before every commit. No test uses the internet.
- The panel request never makes or waits for an outside call.
- A calendar link is never logged and never part of a file name.
- Formatting uses `CultureInfo.InvariantCulture`.

## Review Focus

1. **One bad event** (end before start, unknown time zone): the other events are still shown (Task 2).
2. **A repeat rule that never ends** (every second since 1970): the event is skipped, the server doesn't hang (Task 2).
3. **The link opens a web page or a huge file:** the fetch fails, the board is still drawn (Task 2).
4. **Emoji and line breaks in titles:** no empty squares (Task 3).
5. **More all-day and running events than rows:** the next event is still shown (Task 3).

---

### Task 1: Shared base

**Files:** create `S/Widgets/WidgetDataCache.cs`, `S/Widgets/WidgetRefresher.cs`, `S/Widgets/WidgetCanvas.cs`; modify `IWidget.cs`, `WidgetSetting.cs`, `Boards/BoardService.cs`, `Weather/WeatherCache.cs`, `WeatherRefresher.cs`, `WeatherDrawing.cs`, `WeatherWidget.cs`; test `T/WidgetTests.cs`.

**Produces**

```csharp
public sealed record WidgetContext(JsonObject Shared, JsonObject Own, DateTimeOffset Now, TimeZoneInfo TimeZone, bool MayWait);
public sealed record PreparedWidget(WidgetDrawing Draw, DateTimeOffset? NextChange = null);
Task<PreparedWidget> IWidget.PrepareAsync(WidgetContext context, CancellationToken ct);
public enum SettingKind { Choice, Flags, Place, Toggle, Link }   // Toggle: true/false; Link: "" or an address

public interface IFetchedData { DateTimeOffset FetchedAt { get; } }
public abstract class WidgetDataCache<TQuery, TData>             // KeyOf(query), FetchDataAsync(query, ct), shownFor
public abstract class WidgetRefresher<TQuery, TData>             // QueryOf(shared, own), IntervalOf(shared)
internal static class WidgetCanvas                               // Text, Width, HorizontalLine, Rectangle, Message
```

- [ ] Tests: `Toggle_*` and `Link_*` validation (`""`, `https`, `http`, `webcal` valid; `ftp`, relative, control characters, over 1000 characters not); `Widget_GetsThePanelsTimeZone`; `NextChange_OfAWidget_MovesTheWake` (change in 5 min, interval 900 → `X-Next-Interval` 360).
- [ ] Implement; the existing weather tests pass unchanged. Commit.

### Task 2: Calendar data

**Files:** create `S/Widgets/Calendar/CalendarData.cs`, `CalendarReader.cs`, `CalendarClient.cs`, `CalendarCache.cs`, `CalendarRefresher.cs`, `CalendarSettings.cs`; test `T/CalendarDataTests.cs`.

**Produces**

```csharp
public enum CalendarClock { Utc, Local, AllDay }   // Local: the panel's own time
public sealed record CalendarEntry(string Title, DateTime Start, DateTime End, CalendarClock Clock);
public sealed record CalendarData(DateTimeOffset FetchedAt, IReadOnlyList<CalendarEntry> Events) : IFetchedData;
public interface ICalendarSource { Task<CalendarData> FetchAsync(string link, CancellationToken ct); }
internal static IReadOnlyList<CalendarEntry> CalendarReader.Read(string ics, DateTimeOffset now);  // from 2 days before to 4 days after now
```

- [ ] Tests: repeating event over a time change, exception date, moved and cancelled repeat, event running since weeks, all-day, floating time, Windows zone name, unknown zone read as local, end before start skipped, secondly rule skipped, web page refused; `webcal` fetched as `https`; more than 10 MB refused; no log line contains the link; cache file name is a hash; the refresher fetches a link of two boards once.
- [ ] Implement. Commit.

### Task 3: Day view

**Files:** create `S/Widgets/Calendar/CalendarView.cs`, `CalendarDrawing.cs`; test `T/CalendarViewTests.cs`, `T/CalendarDrawingTests.cs`.

**Produces**

```csharp
public enum RowState { Later, Passed, Next }
public sealed record CalendarRow(string Time, string Title, RowState State);
public sealed record CalendarOptions(bool TwelveHours, bool StrikePassed, bool ShowCountdown, bool ShowPassed);
public sealed record CalendarView(int EventCount, IReadOnlyList<CalendarRow> Rows, string? Countdown, DateTimeOffset NextChange);
static CalendarView CalendarView.Create(CalendarData data, CalendarOptions options, DateTimeOffset now, TimeZoneInfo zone);
static (IReadOnlyList<CalendarRow> Rows, int More) CalendarView.Fit(int capacity);
```

- [ ] View tests: next, running, passed, all-day, from yesterday, ends at midnight, same start, countdown `2:18` at 7:42:30, 12 h times, next change = nearest start, end or midnight; `Fit` order: oldest passed, then latest with "+N more", never the next.
- [ ] Drawing tests: the highlighted row has only black and white pixels; two countdowns differ only in black and white; emoji dropped; long title ends in "…"; tiny boxes don't throw.
- [ ] Implement with the sizes of `samples/make_dashboard.html`: row 23, highlight 21 with radius 4, times 12 bold, titles 13, header 11, countdown 10. Scale: box width / 252, from 1 to 1.6. Commit.

### Task 4: Widget, editor and docs

**Files:** create `S/Widgets/Calendar/CalendarWidget.cs`; modify `S/Program.cs`, `S/wwwroot/admin/widgets.js`, `board.js`, `docs/protocol.md`, `WallIServer/README.md`, `README.md`; test `T/CalendarWidgetTests.cs`, `T/TestApp.cs`.

- Type `calendar`, 264 × 248. Own settings: `link` (Link, `""`), `clock` (Choice `24`/`12`), `strikePassed`, `showCountdown`, `showPassed` (Toggles, true).
- The editor sends a link only when typing is finished, so half a link is never fetched. A widget without shared settings gets no ⚙ button.

- [ ] Tests through the API: messages, preview fetches, panel never fetches, wake after an event starts, fast refresh when only the countdown changes.
- [ ] Implement, look at it in the editor in light and dark, run everything. Commit.
