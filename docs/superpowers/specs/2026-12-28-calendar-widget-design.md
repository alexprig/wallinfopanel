# Calendar widget, day view: design

**Status:** approved on 2026-12-28 ([issue 21](https://github.com/alexprig/wallinfopanel/issues/21)). Items marked *(my call)* were filled in while writing.

## Why

See at a glance what is next today, and how soon. This is the second widget and uses the base made for Weather.

## Goals

- One column with today's events from a shared calendar link, like the agenda in `samples/make_dashboard.html`.
- The next event is white text on a rounded black rectangle. This is fixed, not an option.
- The panel never waits for the internet. The firmware and the panel protocol don't change.

**Not included:** week view, password-protected calendars, a highlight color.

**It has failed if** the highlight stays on an event long after it started, or a calendar outage stops a board from updating.

## Settings, for each placed copy

| Setting | Default |
|---|---|
| Calendar links, up to 10 (iCal addresses: `https`, `http` or `webcal`) | none |
| Time format: 24h, 12h | 24h |
| Strike out passed events | on |
| Show the time until the next event | on |
| Show passed events | on |
| Show the next days | on |

There are no shared settings. The link can also be the web page link of a public Google calendar; other web pages don't work.

## What it shows

- **Header:** "TODAY" and the number of today's events, passed ones included *(my call)*.
- **Next event:** the first one that hasn't started, with "in 2:18" (hours:minutes) at the right. Events starting at the same time: only the first is highlighted *(my call)*.
- **Running event:** normal text. It is passed once it ends.
- **All-day events:** at the top, without a time, never "next".
- **Today** is the day in the panel's time zone. An event from yesterday that is still running today is included *(my call)*.
- Everything is pure black or white with hard edges, so any change can use the fast refresh in regions. The titles of passed events are dithered and bold instead of grey, their times thin (dithered, a 6 looks like an 8), and the light lines are dotted.
- **Next days** (added on 2026-12-28): where today leaves space, the events that start in the next 14 days, with "Tomorrow" or a date like "Mon 4 Jan" in front. They are never highlighted, and one that takes several days is listed once.

## Too little space

1. Passed events go first, the oldest first.
2. Then the latest events are replaced by "+2 more".
3. Long titles are cut with "…". Characters the font lacks, such as emoji, are left out *(my call)*.

## Data

- The server fetches each linked calendar in the background every 15 minutes, only for links on a board, and keeps the last copy on disk. The panel's request reads only what is stored. The editor's preview may wait up to 5 s.
- Repeating events, exceptions and time zones are handled by the Ical.Net library.
- The link can give access to a private calendar: it is never logged, and file names use its hash *(my call)*.
- Size and time of a download are limited *(my call)*.

| Situation | Shown |
|---|---|
| No link | "Choose a calendar" |
| Never fetched, or older than 24 h *(my call)* | "No data" |
| Some of several calendars can't be shown | the events of the others, and "1 calendar missing" in the header |
| Nothing today | "No events today" |

## Extra updates

The panel also wakes just after an event of today starts or ends, and after midnight, using the existing one-time interval. The night pause and the 180 s minimum still apply. The countdown never shortens the interval, so it can lag between updates.

## Approaches

1. **A server module like Weather, with Ical.Net (chosen).** Fits the widget base, and the library knows the repeat rules.
2. **The same with our own iCal reader.** No new dependency, but repeat rules and time zones are easy to get wrong.
3. **Google's or Microsoft's calendar API.** Needs sign-in and works for one provider only; the issue asks for a shared link.
