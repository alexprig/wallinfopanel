# Widgets, and Weather as the first one: design

**Status:** approach and design agreed on 2026-12-28. Items marked *(my call)* were filled in while writing.

## Why

A board can hold texts, parameters and pictures. Widgets are ready-made blocks that fetch their own data. Weather is the first; the base should make the next ones cheap to add.

## Goals

- A widget has **shared settings** (one set per widget) and **own settings** (one set per copy on a board).
- Weather looks like the weather column of `samples/make_dashboard.html`, at about 290 × 246 px.
- The user ticks the parts to show, and they fill the box.
- The panel never waits for the internet. The firmware and the panel protocol don't change.

**Not included:** other widgets, plug-ins loaded at run time, weather alerts, translated names, several weather providers.

**It has failed if** a weather outage stops a board from updating, or labels become too small to read.

## Settings

| Shared by all Weather widgets | Default |
|---|---|
| Default place, found by city search | none |
| Temperature: °C, °F | °C |
| Wind: km/h, m/s, mph, kn | km/h |
| Pressure: hPa, mmHg, inHg | hPa |
| Fetch every: 15, 30, 60, 180 min | 30 |

| Of each placed copy | Default |
|---|---|
| Place | the shared default |
| Parts: Now, Details, Next 12 hours, Forecast | all |
| Background: none or one of the 4 greys | white |

A new copy is 296 × 248 px.

## What it shows

- **Now:** icon, temperature, description, feels like, today's high and low.
- **Details:** wind speed and direction, humidity, pressure, UV (today's maximum).
- **Next 12 hours:** temperature line, with bars for the chance of rain.
- **Forecast:** the next 4 days with icon, high and low.

Hours and days follow the **place's** time zone, not the panel's *(my call)*.

## Filling the box *(my call)*

- Parts keep their order and are stacked in one or more columns, whichever gives the largest text. A wide, low box therefore shows them side by side.
- Text never goes below 90 % of the sample's size. If the parts don't fit, the last one is left out, then the next. The editor says so next to the parts.
- If only "Now" is left and still doesn't fit, it shows just the icon and temperature. Any other single part shrinks to fit.

## Data

- **Open-Meteo**: no key, free for non-commercial use, credit required. The credit is in the shared settings dialog.
- It receives the coordinates rounded to 2 decimals (about 1 km), and the text typed into the city search. The server makes both calls, not the browser.
- The server fetches in the background, only for places that are on a board, and keeps the last answer on disk so a restart loses nothing.
- The panel's request only reads what is stored. The editor's preview may wait up to 5 s for a new place.

| Situation | Shown |
|---|---|
| No place chosen | "Choose a place" |
| No weather yet, or older than 6 h | "No data" |
| Older than two fetch intervals, or than one interval plus 1 hour, whichever comes first | the last weather, with "as of 14:30" at the bottom |

## Known limit

Weather uses grey, so the panel does its normal, flashing refresh when it changes. The weather never wakes the panel; it appears at the next regular update.

## Approaches

1. **A server module per widget (chosen).** Each has its settings list, data and drawing. The editor builds its forms from the list, so a new widget needs little or no editor work.
2. **A web page rendered to an image.** Easy styling, but needs a browser on the server, and results vary between versions.
3. **Weather as parameters in ordinary texts.** Nothing new to draw, but no chart or icons, and the user would have to lay out some 40 pieces.
