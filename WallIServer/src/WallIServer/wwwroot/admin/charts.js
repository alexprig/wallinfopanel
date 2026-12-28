// WalliCharts — charts of what a panel reported, for the board editor and the device cards.
(() => {
  'use strict';

  const { el, api, problemText } = WalliApi;
  const C = WalliChartCore;
  const RANGES = [[1, '24 hours'], [7, '7 days'], [30, '30 days']];
  const DAY_MS = 86400000;
  const RETRY_MS = 10000;              // editor updates come with every keystroke
  const HEIGHT = 110, LEFT = 38, RIGHT = 6, TOP = 8, BOTTOM = 18;

  function svg(tag, attributes, ...children) {
    const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, value);
    node.append(...children);
    return node;
  }

  const dateText = (time) => new Date(time).toLocaleDateString([], { day: 'numeric', month: 'short' });
  const clockText = (time) => new Date(time).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });

  /**
   * A group of charts that share a range. `update()` sets any of: `names` (parameters), `intervalSeconds`,
   * `lowBattMv` and `version`; the history is loaded again when `version` or the range changes.
   */
  function create({ deviceId, names = [] }) {
    const state = { names, intervalSeconds: 900, lowBattMv: null, version: null };
    let days = 7, history = null, error = '', loadedKey = null, latestLoad = 0, failedAt = 0, width = 0;

    const plots = el('div', { className: 'chart-plots' });
    const ranges = RANGES.map(([value, label]) => {
      const button = el('button', { type: 'button', className: 'btn btn-small btn-ghost', textContent: label, onclick: () => { days = value; refresh(); } });
      button.dataset.days = value;
      return button;
    });
    const rangeRow = el('div', { className: 'chart-ranges' }, ...ranges);
    rangeRow.setAttribute('role', 'group');
    rangeRow.setAttribute('aria-label', 'Time range of the charts');
    const node = el('div', { className: 'charts' }, plots, rangeRow);

    async function load(key) {
      const number = ++latestLoad;
      loadedKey = key;
      plots.classList.add('loading');            // the old charts stay until the new ones are there
      let entries = null, problem = '';
      try {
        const res = await api(`/api/devices/${encodeURIComponent(deviceId)}/history?days=${days}`);
        if (res.ok) entries = await res.json();
        else problem = await problemText(res);
      } catch (e) { problem = e.message; }
      if (number !== latestLoad) return;         // a newer request is on its way
      failedAt = entries ? 0 : Date.now();
      history = entries && { entries, days, to: Math.max(Date.now(), ...entries.slice(-1).map((e) => Date.parse(e.time))) };
      error = problem;
      plots.classList.remove('loading');
      draw();
    }

    function refresh() {
      node.hidden = state.names.length === 0;
      for (const button of ranges) button.setAttribute('aria-pressed', String(Number(button.dataset.days) === days));
      if (node.hidden) return;
      const key = `${days}/${state.version}`;
      if (key !== loadedKey || (failedAt && Date.now() - failedAt > RETRY_MS)) load(key);
      draw();
    }

    function draw() {
      width = Math.floor(plots.clientWidth);
      if (width <= 0) return;                    // not visible yet; the observer calls again
      plots.replaceChildren(...state.names.map((name) => chart(name, history, error, state, width)));
    }

    new ResizeObserver(() => {
      if (Math.floor(plots.clientWidth) !== width) draw();
    }).observe(plots);

    refresh();
    return {
      node,
      update(changes) {
        const before = JSON.stringify(state);
        Object.assign(state, changes);
        if (failedAt || JSON.stringify(state) !== before) refresh();
      },
    };
  }

  function chart(name, history, error, { intervalSeconds, lowBattMv }, width) {
    const title = C.CHARTS[name].title;
    const readout = el('span', { className: 'chart-value' });
    const figure = el('figure', { className: 'chart' }, el('figcaption', {}, el('span', { textContent: title }), readout));
    const say = (text) => { figure.append(el('p', { className: 'hint chart-empty', textContent: text })); return figure; };
    if (error) return say(`The history can't be loaded: ${error}`);
    if (!history) return say('Loading…');

    const { entries, days, to } = history, from = to - days * DAY_MS;
    const plotWidth = Math.max(40, width - LEFT - RIGHT), plotHeight = HEIGHT - TOP - BOTTOM;
    const lines = C.lines(entries, name, { from, to, points: Math.floor(plotWidth / 2), intervalSeconds });
    const points = lines.flat();
    if (points.length === 0) return say('No data yet');

    const { min, max } = C.scale(name, points.map((p) => p.value), lowBattMv);
    const x = (time) => LEFT + (time - from) / (to - from) * plotWidth;
    const y = (value) => TOP + (max - value) / (max - min) * plotHeight;
    const newest = entries.findLast((e) => C.CHARTS[name].value(e) != null);
    const newestText = C.format(name, C.CHARTS[name].value(newest));
    readout.textContent = newestText;

    const text = (content, at) => svg('text', { class: 'chart-label', ...at }, content);
    const digits = name === 'board.voltage' ? 1 : 0;
    const root = svg('svg', { width, height: HEIGHT, viewBox: `0 0 ${width} ${HEIGHT}`, role: 'img', tabindex: 0 });
    for (const value of [max, (min + max) / 2, min]) {
      const line = y(value);
      root.append(svg('line', { class: 'chart-grid', x1: LEFT, x2: LEFT + plotWidth, y1: line, y2: line }));
      if (value === max || value === min) root.append(text(value.toFixed(digits), { x: LEFT - 6, y: line + 4, 'text-anchor': 'end' }));
    }
    const label = days === 1 ? clockText : dateText;
    root.append(text(label(from), { x: LEFT, y: HEIGHT - 4 }), text(label(to), { x: LEFT + plotWidth, y: HEIGHT - 4, 'text-anchor': 'end' }));

    let description = `${title}, last ${days === 1 ? '24 hours' : `${days} days`}: now ${newestText}, `
      + `lowest ${C.format(name, Math.min(...points.map((p) => p.value)))}, highest ${C.format(name, Math.max(...points.map((p) => p.value)))}.`;
    if (name === 'board.voltage' && lowBattMv) {
      const line = y(lowBattMv / 1000), limit = `low battery ${C.format(name, lowBattMv / 1000)}`;
      root.append(svg('line', { class: 'chart-limit', x1: LEFT, x2: LEFT + plotWidth, y1: line, y2: line }),
        text(limit, { x: LEFT + 4, y: line - 4 }));
      description += ` Limit: ${limit}.`;
    }
    root.setAttribute('aria-label', description);

    for (const line of lines) {
      root.append(line.length === 1
        ? svg('circle', { class: 'chart-dot', cx: x(line[0].time), cy: y(line[0].value), r: 2 })
        : svg('polyline', { class: 'chart-line', points: line.map((p) => `${x(p.time).toFixed(1)},${y(p.value).toFixed(1)}`).join(' ') }));
    }

    // The nearest point follows the pointer or the arrow keys; its value and time replace the newest value.
    const cross = svg('line', { class: 'chart-cross', y1: TOP, y2: TOP + plotHeight });
    const dot = svg('circle', { class: 'chart-dot chart-marker', r: 4 });
    const marker = svg('g', { visibility: 'hidden' }, cross, dot);
    root.append(marker);
    let shown = -1;
    const show = (index) => {
      shown = index;
      marker.setAttribute('visibility', index < 0 ? 'hidden' : 'visible');
      if (index < 0) { readout.textContent = newestText; return; }
      const point = points[index], px = x(point.time);
      cross.setAttribute('x1', px);
      cross.setAttribute('x2', px);
      dot.setAttribute('cx', px);
      dot.setAttribute('cy', y(point.value));
      readout.replaceChildren(el('span', { className: 'chart-when', textContent: `${dateText(point.time)} ${clockText(point.time)} ` }), C.format(name, point.value));
    };
    root.addEventListener('pointermove', (e) => {
      const time = from + (e.clientX - root.getBoundingClientRect().left - LEFT) / plotWidth * (to - from);
      let nearest = 0;
      points.forEach((p, i) => { if (Math.abs(p.time - time) < Math.abs(points[nearest].time - time)) nearest = i; });
      show(nearest);
    });
    root.addEventListener('pointerleave', () => show(-1));
    root.addEventListener('blur', () => show(-1));
    root.addEventListener('keydown', (e) => {
      const by = { ArrowLeft: -1, ArrowRight: 1 }[e.key];
      if (!by) return;
      e.preventDefault();
      e.stopPropagation();                       // in the editor the arrow keys move the selection
      show(shown < 0 ? points.length - 1 : Math.min(points.length - 1, Math.max(0, shown + by)));
    });
    figure.append(root);
    return figure;
  }

  window.WalliCharts = { create };
})();
