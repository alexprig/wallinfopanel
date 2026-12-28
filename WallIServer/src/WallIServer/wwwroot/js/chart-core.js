// WalliChartCore — turns a device's history into chart lines (no DOM access).
// Works as a classic browser script (window.WalliChartCore) and as a CommonJS module (node --test).
(function (root, factory) {
  'use strict';
  const core = factory();
  if (typeof module === 'object' && module.exports) module.exports = core;
  else root.WalliChartCore = core;
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  /** Parameters with a chart; the others aren't measurements. `step`: the scale ends on its multiples. */
  const CHARTS = {
    'board.battery': { title: 'Battery', value: (e) => e.battery, digits: 0, unit: '%' },
    'board.voltage': { title: 'Battery voltage', value: (e) => (e.battMv == null ? null : e.battMv / 1000), digits: 2, unit: ' V', step: 0.1 },
    'board.signal': { title: 'Wi-Fi signal', value: (e) => e.rssi, digits: 0, unit: ' dBm', step: 10 },
  };

  /** The parameters with a chart that a text shows, in its order. */
  function chartsIn(text) {
    const names = [...String(text).matchAll(/\{([A-Za-z][A-Za-z0-9_.]*)(?::[^{}]+)?\}/g)].map((m) => m[1].toLowerCase());
    return [...new Set(names)].filter((name) => Object.hasOwn(CHARTS, name));
  }

  /**
   * Lines of { time, value } between the times `from` and `to` (ms). A line ends where the value is missing or the
   * next request came late: after the sleep the server asked for plus two intervals, like "overdue" on the
   * device list. The range is split into `points` parts, and each line has one averaged point per part.
   */
  function lines(entries, name, { from, to, points, intervalSeconds }) {
    const result = [], partMs = Math.max(1, (to - from) / points);
    let line = null, part = null, dueBy = 0;
    for (const entry of entries) {
      const time = Date.parse(entry.time), value = CHARTS[name].value(entry);
      if (time < from || time > to) continue;
      if (value == null || time > dueBy) line = null;
      dueBy = time + ((entry.sleepSeconds ?? intervalSeconds) + 2 * intervalSeconds) * 1000;
      if (value == null) continue;
      if (!line) {
        result.push(line = []);
        part = null;
      }
      const index = Math.min(points - 1, Math.floor((time - from) / partMs));
      if (part?.index !== index) line.push(part = { index, count: 0, time: 0, value: 0 });
      part.count++;
      part.time += (time - part.time) / part.count;
      part.value += (value - part.value) / part.count;
    }
    return result.map((l) => l.map((p) => ({ time: p.time, value: p.value })));
  }

  /** The ends of the value axis. The low-battery limit always fits on the voltage chart. */
  function scale(name, values, lowBattMv) {
    const { step } = CHARTS[name];
    if (!step) return { min: 0, max: 100 };
    const all = name === 'board.voltage' && lowBattMv ? [...values, lowBattMv / 1000] : values;
    const clean = (v) => Number(v.toFixed(3));   // 3.3000000000000003
    let min = Math.floor(clean(Math.min(...all) / step)), max = Math.ceil(clean(Math.max(...all) / step));
    if (clean(Math.min(...all) / step) === min) min--;   // no value on the edge
    if (clean(Math.max(...all) / step) === max) max++;
    return { min: clean(min * step), max: clean(max * step) };
  }

  const format = (name, value) => `${value.toFixed(CHARTS[name].digits)}${CHARTS[name].unit}`;

  return { CHARTS, chartsIn, lines, scale, format };
});
