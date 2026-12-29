# Antenna signal strength widget: design

**Status:** approved on 2026-12-29. Items marked *(my call)* were filled in while designing.

**Why:** see at a glance how well a panel is connected, instead of reading `-61 dBm`. The same scale works for any numeric parameter.

**Not included:** changes to the firmware or the panel protocol, thresholds per step, charts.

**It has failed if** a change of the level makes a black and white board flash, or a missing value looks like a weak signal.

## Settings (each copy has its own, none are shared)

| Setting | Values | Default |
|---|---|---|
| Value | a numeric parameter | `board.signal` |
| Min value, Max value | any number, negative or decimal | -90, -50 |
| Type | Vertical (fan), Horizontal (5 bars) | Vertical |
| Foreground | the 4 greys | black |
| Background | the one every widget has | white |

A new copy is 64 × 64 px.

## What it shows

- **Vertical:** a dot and 3 arcs, filled from the bottom up. **Horizontal:** 5 rising bars, filled from left to right.
- **Scale:** nothing is filled at Min or below, everything at Max or above; in between it rounds up. -61 dBm fills 3 of 4 or 4 of 5.
- **Inactive parts** are thin outlines (picked by the user).
- **Min above Max** turns the scale around. **Min = Max** shows a short message *(my call)*.
- **No value** (never reported, unknown or not a number): all outlines, with a line through them *(my call)*.
- The symbol keeps its proportions and is centred in the box. Hard edges only, so black on white uses the fast refresh.

## Approaches

1. **A regular widget, with new `number` and `parameter` kinds of settings (picked).** Sizing, background, form and validation exist already; later widgets can reuse the kinds.
2. A special parameter in texts: can't be sized or styled this way.
3. An own component type: duplicates what widgets do.

Inactive parts could also be light grey (the panel would flash) or hidden (no visible scale).
