// Unit tests for wwwroot/js/chart-core.js — run: node --test tests/js/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const C = require('../../src/WallIServer/wwwroot/js/chart-core.js');

const MIN = 60_000, T0 = Date.UTC(2026, 11, 28);
/** An entry `minutes` after T0. */
const at = (minutes, values = {}) => ({ time: new Date(T0 + minutes * MIN).toISOString(), rssi: -60, sleepSeconds: 900, ...values });
const lines = (entries, options = {}) =>
  C.lines(entries, 'board.signal', { from: T0, to: T0 + 1440 * MIN, points: 1440, intervalSeconds: 900, ...options });

test('chartsIn finds the measured parameters in text order, once each', () => {
  assert.deepEqual(C.chartsIn('{board.signal} {Board.Battery:0} {board.signal} {board.name} {time}'), ['board.signal', 'board.battery']);
  assert.deepEqual(C.chartsIn('board.battery {board.battery'), []);
  assert.deepEqual(C.chartsIn(''), []);
});

test('lines joins requests that came in time', () => {
  assert.deepEqual(lines([at(0), at(15, { rssi: -62 })]).map((l) => l.map((p) => p.value)), [[-60, -62]]);
});

test('lines breaks after missed updates, not over a night pause', () => {
  assert.equal(lines([at(0), at(45)]).length, 1);                        // asked for 15 min, two intervals allowed
  assert.equal(lines([at(0), at(46)]).length, 2);
  assert.equal(lines([at(0, { sleepSeconds: 28800 }), at(480)]).length, 1);
});

test('lines breaks where the value is missing', () => {
  assert.equal(lines([at(0), at(15, { rssi: null }), at(30)]).length, 2);
  assert.deepEqual(lines([at(0, { rssi: null })]), []);
});

test('lines averages long ranges without joining a gap', () => {
  const entries = [at(0, { rssi: -50 }), at(15, { rssi: -70 }), at(500, { rssi: -80 })];
  assert.deepEqual(lines(entries, { points: 1 }), [
    [{ time: T0 + 7.5 * MIN, value: -60 }],
    [{ time: T0 + 500 * MIN, value: -80 }],
  ]);
});

test('lines leaves out entries before the range', () => {
  assert.equal(lines([at(-15), at(0)])[0].length, 1);
});

test('lines reads each parameter', () => {
  const entry = [at(0, { battMv: 3920, battery: 70 })];
  const value = (name) => C.lines(entry, name, { from: T0, to: T0 + MIN, points: 10, intervalSeconds: 900 })[0][0].value;
  assert.equal(value('board.battery'), 70);
  assert.equal(value('board.voltage'), 3.92);
});

test('scale: battery is 0 to 100, the others fit their values', () => {
  assert.deepEqual(C.scale('board.battery', [70]), { min: 0, max: 100 });
  assert.deepEqual(C.scale('board.voltage', [3.92, 4.11], 3300), { min: 3.2, max: 4.2 });
  assert.deepEqual(C.scale('board.signal', [-61, -58]), { min: -70, max: -50 });
  assert.deepEqual(C.scale('board.signal', [-60]), { min: -70, max: -50 });
});

test('format writes values like the board does', () => {
  assert.equal(C.format('board.battery', 69.6), '70%');
  assert.equal(C.format('board.voltage', 3.918), '3.92 V');
  assert.equal(C.format('board.signal', -60.7), '-61 dBm');
});
