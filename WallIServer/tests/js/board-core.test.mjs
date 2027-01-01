// Unit tests for wwwroot/js/board-core.js — run: node --test tests/js/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const core = require('../../src/WallIServer/wwwroot/js/board-core.js');
const box = { x: 100, y: 40, w: 80, h: 40, rotation: 0 };
const clock = {
  type: 'clock', name: 'Clock', defaultWidth: 296, defaultHeight: 248,
  ownSettings: [{ name: 'style', kind: 'choice' }, { name: 'city', kind: 'place' }],
};

test('moveBox snaps to 8 px, or to whole pixels', () => {
  assert.deepEqual(core.moveBox(box, 7, 7, true), { x: 104, y: 48 });
  assert.deepEqual(core.moveBox(box, 7.4, -0.6, false), { x: 107, y: 39 });
});

test('moveBox keeps a part of the box on the panel', () => {
  assert.deepEqual(core.moveBox(box, -5000, -5000, false), { x: -72, y: -32 });
  assert.deepEqual(core.moveBox(box, 5000, 5000, true), { x: 784, y: 264 });
});

test('moveBox keeps the limit for boxes larger than the panel', () => {
  assert.deepEqual(core.moveBox({ x: 0, y: 0, w: 2000, h: 2000 }, -9999, 0, false), { x: -1992, y: 0 });
});

test('resizeBox moves only the dragged edges', () => {
  assert.deepEqual(core.resizeBox(box, 'se', 8, 16, {}), { x: 100, y: 40, w: 88, h: 56 });
  assert.deepEqual(core.resizeBox(box, 'nw', 10, 10, {}), { x: 110, y: 50, w: 70, h: 30 });
  assert.deepEqual(core.resizeBox(box, 'e', 8, 99, {}), { x: 100, y: 40, w: 88, h: 40 });
});

test('resizeBox snaps the dragged edge to the grid', () => {
  assert.deepEqual(core.resizeBox(box, 'e', 1, 0, { snap: true }), { x: 100, y: 40, w: 84, h: 40 }); // right edge 184
  assert.deepEqual(core.resizeBox(box, 'w', -1, 0, { snap: true }), { x: 96, y: 40, w: 84, h: 40 });
});

test('resizeBox stops at 8 and 2000 px without moving the opposite edge', () => {
  assert.deepEqual(core.resizeBox(box, 'nw', 500, 500, {}), { x: 172, y: 72, w: 8, h: 8 });
  assert.deepEqual(core.resizeBox(box, 'e', 9000, 0, {}), { x: 100, y: 40, w: 2000, h: 40 });
});

test('resizeBox can keep the proportions', () => {
  assert.deepEqual(core.resizeBox(box, 'se', 80, 0, { ratio: true }), { x: 100, y: 40, w: 160, h: 80 });
  assert.deepEqual(core.resizeBox(box, 'nw', -80, 0, { ratio: true }), { x: 20, y: 0, w: 160, h: 80 });
  const small = core.resizeBox(box, 'se', -500, -500, { ratio: true });
  assert.deepEqual([small.w, small.h], [16, 8]);
});

test('resizeBox works in the turned directions of a rotated box', () => {
  // Turned by 90°: the "right" edge points down, so dragging down makes it wider; the other end stays put.
  const turned = { ...box, rotation: 90 };
  const r = core.resizeBox(turned, 'e', 0, 20, { snap: true });
  assert.deepEqual([r.w, r.h], [100, 40]);
  const topBefore = box.y + box.h / 2 - box.w / 2, topAfter = r.y + r.h / 2 - r.w / 2;
  assert.equal(topAfter, topBefore);
  assert.equal(r.x + r.w / 2, box.x + box.w / 2);
});

test('new components are valid and centred where asked', () => {
  const t = core.newParameter({ name: 'time', value: '12:35' }, { x: 396, y: 136 });
  assert.equal(t.type, 'text');
  assert.equal(t.text, '{time}');
  assert.equal(t.smooth, false); // stays fast to refresh
  assert.equal(core.newText('Hi', { x: 396, y: 136 }).smooth, true);
  assert.ok(Math.abs(t.x + t.w / 2 - 396) <= 8 && Math.abs(t.y + t.h / 2 - 136) <= 8);
  assert.ok(t.x % 8 === 0 && t.w % 8 === 0);
  const p = core.newPicture({ id: 'a'.repeat(16), width: 1600, height: 800 }, { x: 396, y: 136 });
  assert.deepEqual([p.w, p.h, p.pictureId], [544, 272, 'a'.repeat(16)]);
  const tiny = core.newPicture({ id: 'b', width: 3, height: 2 }, { x: 10, y: 10 });
  assert.deepEqual([tiny.w, tiny.h], [8, 8]);
  assert.equal(core.newBox({ x: 100, y: 100 }).text, '');
});

test('newWidget has the default size and no settings of its own', () => {
  assert.deepEqual(core.newWidget(clock, { x: 396, y: 136 }),
    { type: 'widget', x: 248, y: 16, w: 296, h: 248, widget: 'clock', background: 3, dither: false, settings: {} });
});

test('newWidget stays on the panel wherever it is dropped', () => {
  const at = (x, y) => { const c = core.newWidget(clock, { x, y }); return [c.x, c.y]; };
  assert.deepEqual(at(0, 0), [0, 0]);
  assert.deepEqual(at(792, 272), [496, 24]);
  const huge = core.newWidget({ ...clock, defaultWidth: 1000, defaultHeight: 400 }, { x: 792, y: 272 });
  assert.deepEqual([huge.x, huge.y, huge.w, huge.h], [0, 0, 1000, 400]);
});

test('duplicate is moved by 16 px and shares nothing with the original', () => {
  const original = { ...core.newWidget(clock, { x: 396, y: 136 }), settings: { city: { name: 'Berlin' }, parts: ['a'] } };
  const before = structuredClone(original);
  const copy = core.duplicate(original);
  assert.deepEqual(copy, { ...before, x: before.x + 16, y: before.y + 16 });
  copy.settings.city.name = 'Rome';
  copy.settings.parts.push('b');
  assert.deepEqual(original, before);
});

test('reorder moves one place and stops at the ends', () => {
  assert.deepEqual(core.reorder(['a', 'b', 'c'], 0, 1), ['b', 'a', 'c']);
  assert.deepEqual(core.reorder(['a', 'b', 'c'], 2, 1), ['a', 'b', 'c']);
  assert.deepEqual(core.reorder(['a', 'b', 'c'], 0, -1), ['a', 'b', 'c']);
});

test('splitErrors sorts server errors by component', () => {
  assert.deepEqual(core.splitErrors({ 'components[2].w': ['too small'], 'components[2].h': ['x'], components: ['too many'] }),
    { general: ['too many'], byIndex: { 2: { w: 'too small', h: 'x' } } });
  assert.deepEqual(core.splitErrors({ 'components[0]': ['null'] }), { general: ['null'], byIndex: {} });
});

test('splitErrors keeps the path of a widget setting', () => {
  assert.deepEqual(core.splitErrors({ 'components[2].settings.place': ['no such place'], 'components[2].w': ['too small'] }),
    { general: [], byIndex: { 2: { 'settings.place': 'no such place', w: 'too small' } } });
});

test('describe names a component', () => {
  assert.equal(core.describe({ type: 'text', text: '{time}\nnow' }, {}), '{time} now');
  assert.equal(core.describe({ type: 'text', text: ' ' }, {}), 'Box');
  assert.equal(core.describe({ type: 'image', pictureId: 'p' }, { p: { name: 'cat.png' } }), 'cat.png');
  assert.equal(core.describe({ type: 'image', pictureId: 'x' }, {}), 'Missing picture');
});

test('describe names a widget, with its own place if it has one', () => {
  const widget = (settings) => ({ type: 'widget', widget: 'clock', settings });
  assert.equal(core.describe(widget({}), {}, { clock }), 'Clock');
  assert.equal(core.describe(widget({ style: 'round', city: null }), {}, { clock }), 'Clock');
  assert.equal(core.describe(widget({ city: { name: 'Berlin', latitude: 52.52, longitude: 13.41 } }), {}, { clock }), 'Clock · Berlin');
  assert.equal(core.describe(widget({}), {}, {}), 'Unknown widget');
});

test('History undoes, redoes, and drops the redo branch after a new change', () => {
  const h = new core.History('a');
  assert.equal(h.undo(), null);
  h.push('b'); h.push('b'); h.push('c');
  assert.equal(h.undo(), 'b');
  assert.equal(h.undo(), 'a');
  assert.equal(h.canUndo, false);
  assert.equal(h.redo(), 'b');
  h.push('d');
  assert.equal(h.canRedo, false);
  assert.equal(h.undo(), 'b');
});
