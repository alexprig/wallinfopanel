// RndCore — pure logic of the setup page's R&D tests (no DOM access).
// Works as a classic browser script (window.RndCore) and as a CommonJS module (node --test).
(function (root, factory) {
  'use strict';
  const core = factory();
  if (typeof module === 'object' && module.exports) module.exports = core;
  else root.RndCore = core;
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  const WIDTH = 792;
  const HEIGHT = 272;
  const GRID = 8;                  // the controller addresses 8 pixels at a time
  const MAX_PULSE = 15;            // firmware limit
  const MAX_NO_FLASH = 5;          // Waveshare: a full refresh after about 5 partial ones
  const MIN_PAUSE_S = 180;         // Waveshare: shortest time between refreshes

  const PRESETS = {
    small: { x: 80, y: 40, w: 160, h: 64 },
    half: { x: 0, y: 0, w: 392, h: 272 },
    seam: { x: 336, y: 72, w: 120, h: 128 },   // across both controllers (x ≈ 392–400)
  };

  const toInt = (v) => {
    const text = String(v ?? '').trim();
    return /^\d+$/.test(text) ? Number(text) : NaN;
  };

  /** Whole numbers inside the screen, with x and width grown to the 8-px grid. */
  function normalizeRegion(input) {
    const [x, y, w, h] = [input.x, input.y, input.w, input.h].map(toInt);
    if (![x, y, w, h].every(Number.isInteger) || w < 1 || h < 1) {
      return { region: null, error: 'Region: enter whole numbers, with width and height of at least 1.' };
    }
    if (x + w > WIDTH || y + h > HEIGHT) {
      return { region: null, error: `The region must fit on the ${WIDTH}×${HEIGHT} screen.` };
    }
    const left = Math.floor(x / GRID) * GRID;
    const right = Math.ceil((x + w) / GRID) * GRID;
    return { region: { x: left, y, w: right - left, h }, error: null };
  }

  /** Grey pulse strength 1–15, else null. */
  function parsePulse(value) {
    const n = toInt(value);
    return n >= 1 && n <= MAX_PULSE ? n : null;
  }

  /** Advice after a test. `pauseS`: seconds between the previous refresh and this one, null for the first. */
  function notes(noFlash, pauseS) {
    const list = [];
    if (noFlash >= MAX_NO_FLASH) {
      list.push(`${noFlash} no-flash updates since the last full refresh: use Clean screen to remove ghosting.`);
    }
    if (pauseS !== null && pauseS < MIN_PAUSE_S) {
      list.push(`Started ${Math.round(pauseS)} s after the previous refresh; Waveshare advises at least ${MIN_PAUSE_S} s.`);
    }
    return list;
  }

  return { PRESETS, normalizeRegion, parsePulse, notes };
});
