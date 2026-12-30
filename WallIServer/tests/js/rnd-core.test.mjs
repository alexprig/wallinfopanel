// Unit tests for wwwroot/js/rnd-core.js — run: node --test tests/js/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const core = require('../../src/WallIServer/wwwroot/js/rnd-core.js');

const region = (x, y, w, h) => core.normalizeRegion({ x, y, w, h });

test('normalizeRegion keeps a region that fits the 8-px grid', () => {
  assert.deepEqual(region('80', '10', '160', '64'), { region: { x: 80, y: 10, w: 160, h: 64 }, error: null });
  assert.deepEqual(region(0, 0, 792, 272).region, { x: 0, y: 0, w: 792, h: 272 });
});

test('normalizeRegion grows x and width to the grid, so the wanted pixels stay covered', () => {
  assert.deepEqual(region(83, 5, 10, 1).region, { x: 80, y: 5, w: 16, h: 1 });
  assert.deepEqual(region(785, 0, 7, 9).region, { x: 784, y: 0, w: 8, h: 9 });
});

test('normalizeRegion explains values it cannot use', () => {
  for (const bad of [['', 0, 8, 8], [' ', 0, 8, 8], [1.5, 0, 8, 8], ['a', 0, 8, 8], [-8, 0, 8, 8], [0, 0, 0, 8], [0, 0, 8, 0]]) {
    const r = region(...bad);
    assert.equal(r.region, null, JSON.stringify(bad));
    assert.match(r.error, /whole numbers/);
  }
  assert.match(region(700, 0, 100, 8).error, /792×272/);
  assert.match(region(0, 270, 8, 3).error, /792×272/);
});

test('presets are valid and already on the grid', () => {
  for (const [name, preset] of Object.entries(core.PRESETS)) assert.deepEqual(core.normalizeRegion(preset).region, preset, name);
  const seam = core.PRESETS.seam;
  assert.ok(seam.x < 392 && seam.x + seam.w > 400);
});

test('parsePulse accepts 1-15', () => {
  assert.equal(core.parsePulse('1'), 1);
  assert.equal(core.parsePulse('15'), 15);
  for (const bad of ['', '0', '16', '2.5', 'x']) assert.equal(core.parsePulse(bad), null);
});

test('notes suggest cleaning after 5 no-flash updates and mention a short pause', () => {
  assert.deepEqual(core.notes(4, 180), []);
  assert.deepEqual(core.notes(0, null), []);
  assert.match(core.notes(5, 200)[0], /Clean screen/);
  assert.match(core.notes(1, 12)[0], /12 s .*180 s/);
  assert.equal(core.notes(9, 3).length, 2);
});
