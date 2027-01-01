// WalliBoard — pure logic of the board editor (no DOM access).
// Works as a classic browser script (window.WalliBoard) and as a CommonJS module (node --test).
(function (root, factory) {
  'use strict';
  const core = factory();
  if (typeof module === 'object' && module.exports) module.exports = core;
  else root.WalliBoard = core;
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  const PANEL_W = 792, PANEL_H = 272;
  const GRID = 8;
  const MIN_SIDE = 8, MAX_SIDE = 2000;   // protocol.md §5.2
  const MAX_COMPONENTS = 50;

  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
  const round = (v) => Math.round(v) + 0; // "+ 0" turns -0 into 0
  const snapTo = (v, snap) => (snap ? round(v / GRID) * GRID + 0 : round(v));

  /** New position after dragging by dx, dy. At least 8 px stay on the panel, so nothing gets lost. */
  function moveBox(start, dx, dy, snap) {
    return {
      x: clamp(snapTo(start.x + dx, snap), MIN_SIDE - start.w, PANEL_W - MIN_SIDE),
      y: clamp(snapTo(start.y + dy, snap), MIN_SIDE - start.h, PANEL_H - MIN_SIDE),
    };
  }

  /**
   * New box after dragging a handle ('n', 'se', …) by dx, dy. The opposite edge or corner stays in place,
   * also when the box is rotated. Options: snap (ignored while rotated), ratio (corners keep proportions).
   */
  function resizeBox(start, handle, dx, dy, { snap = false, ratio = false } = {}) {
    const angle = ((start.rotation ?? 0) * Math.PI) / 180;
    const cos = Math.cos(angle), sin = Math.sin(angle);
    const localX = dx * cos + dy * sin, localY = -dx * sin + dy * cos;
    const onGrid = snap && angle === 0;
    const signX = handle.includes('e') ? 1 : handle.includes('w') ? -1 : 0;
    const signY = handle.includes('s') ? 1 : handle.includes('n') ? -1 : 0;

    const size = (length, near, sign, delta) => {
      if (!sign) return length;
      const edge = snapTo((sign > 0 ? near + length : near) + delta, onGrid);
      return clamp(sign > 0 ? edge - near : near + length - edge, MIN_SIDE, MAX_SIDE);
    };
    let w = size(start.w, start.x, signX, localX);
    let h = size(start.h, start.y, signY, localY);
    if (ratio && signX && signY) {
      const scale = clamp(Math.max(w / start.w, h / start.h),
        MIN_SIDE / Math.min(start.w, start.h), MAX_SIDE / Math.max(start.w, start.h));
      w = round(start.w * scale);
      h = round(start.h * scale);
    }

    // The centre moves by half the growth, along the box's own axes.
    const growX = (signX * (w - start.w)) / 2, growY = (signY * (h - start.h)) / 2;
    const centreX = start.x + start.w / 2 + growX * cos - growY * sin;
    const centreY = start.y + start.h / 2 + growX * sin + growY * cos;
    return { x: round(centreX - w / 2), y: round(centreY - h / 2), w, h };
  }

  /** Box of about w × h around a point, on the grid. */
  function place(w, h, at) {
    const box = { w: clamp(snapTo(w, true), MIN_SIDE, MAX_SIDE), h: clamp(snapTo(h, true), MIN_SIDE, MAX_SIDE) };
    return { ...moveBox({ x: at.x - box.w / 2, y: at.y - box.h / 2, ...box }, 0, 0, true), ...box };
  }

  function newText(text, at, sample = text) {
    const size = 32;
    return {
      type: 'text', ...place(Math.min(PANEL_W, sample.length * size * 0.62 + 16), size * 1.5, at),
      text, size, bold: false, smooth: true, align: 'left', level: 0, background: 3,
    };
  }

  /** Sharp edges, because it changes often: only black and white pixels refresh without flashing. */
  const newParameter = (parameter, at) => ({ ...newText(`{${parameter.name}}`, at, parameter.value), smooth: false });

  const newBox = (at) => ({ ...newText('', at), ...place(120, 80, at), background: 0 });

  /** The whole picture, shrunk to the panel if needed. */
  function newPicture(picture, at) {
    const scale = Math.min(1, PANEL_W / picture.width, PANEL_H / picture.height);
    const w = clamp(round(picture.width * scale), MIN_SIDE, MAX_SIDE), h = clamp(round(picture.height * scale), MIN_SIDE, MAX_SIDE);
    return {
      type: 'image', ...moveBox({ x: at.x - w / 2, y: at.y - h / 2, w, h }, 0, 0, true), w, h,
      pictureId: picture.id, fit: 'contain', rotation: 0, dither: true,
    };
  }

  /** A copy of a widget, completely on the panel if it fits. All its settings have their defaults. */
  function newWidget(widget, at) {
    const box = place(widget.defaultWidth, widget.defaultHeight, at);
    return {
      type: 'widget', ...box,
      x: clamp(box.x, 0, Math.max(0, PANEL_W - box.w)), y: clamp(box.y, 0, Math.max(0, PANEL_H - box.h)),
      widget: widget.type, background: 3, dither: false, settings: {},
    };
  }

  /** Independent copy, a little lower and further right. */
  const duplicate = (component) => ({ ...structuredClone(component), ...moveBox(component, 16, 16, false) });

  /** Copy of the list with one item moved by a place; the same order when it's already at the end. */
  function reorder(list, index, by) {
    const result = [...list], to = index + by;
    if (to < 0 || to >= list.length) return result;
    [result[index], result[to]] = [result[to], result[index]];
    return result;
  }

  /** Server errors ("components[2].w": […]) → { general: […], byIndex: { 2: { w: '…' } } }. Widget settings: "settings.place". */
  function splitErrors(errors) {
    const result = { general: [], byIndex: {} };
    for (const [key, messages] of Object.entries(errors)) {
      const text = [].concat(messages).join(' ');
      const m = /^components\[(\d+)\]\.(\w+(?:\.\w+)*)$/.exec(key);
      if (m) (result.byIndex[m[1]] ??= {})[m[2]] = text;
      else result.general.push(text);
    }
    return result;
  }

  /** Short name for the list of components. A widget is named with its own place, if it has one. */
  function describe(component, picturesById, widgetsByType) {
    if (component.type === 'widget') {
      const widget = widgetsByType[component.widget];
      if (!widget) return 'Unknown widget';
      const setting = widget.ownSettings.find((s) => s.kind === 'place' && component.settings[s.name]);
      return setting ? `${widget.name} · ${component.settings[setting.name].name}` : widget.name;
    }
    if (component.type === 'image') return picturesById[component.pictureId]?.name ?? 'Missing picture';
    return component.text.replace(/\s+/g, ' ').trim() || 'Box';
  }

  /** Undo/redo over immutable states (JSON strings). */
  class History {
    constructor(state) { this.states = [state]; this.at = 0; }
    get canUndo() { return this.at > 0; }
    get canRedo() { return this.at < this.states.length - 1; }
    push(state) {
      if (state === this.states[this.at]) return;
      this.states.splice(this.at + 1, Infinity, state);
      if (this.states.length > 100) this.states.shift();
      this.at = this.states.length - 1;
    }
    undo() { return this.canUndo ? this.states[--this.at] : null; }
    redo() { return this.canRedo ? this.states[++this.at] : null; }
  }

  return {
    PANEL_W, PANEL_H, GRID, MIN_SIDE, MAX_SIDE, MAX_COMPONENTS,
    moveBox, resizeBox, newText, newParameter, newBox, newPicture, newWidget, duplicate, reorder, splitErrors, describe, History,
  };
});
