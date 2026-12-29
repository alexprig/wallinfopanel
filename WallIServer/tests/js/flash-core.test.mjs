// Unit tests for wwwroot/js/flash-core.js — run: node --test tests/js/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const core = require('../../src/WallIServer/wwwroot/js/flash-core.js');

const BYTES = Uint8Array.from([0xe9, 2, 2, 0x40, 1, 2, 3, 4]);
const sha256 = (bytes) => createHash('sha256').update(bytes).digest('hex');
const manifestOf = (bytes) => ({
  version: '0.4.0', chip: 'ESP8266', file: 'walli-nodemcuv2.bin', size: bytes.length, sha256: sha256(bytes),
});

/** A serial port that can be unplugged. */
const fakePort = () => new EventTarget();

/** An esptool-js double that records the calls. `on` replaces single steps, e.g. to fail. */
function fakeLib({ chip = 'ESP8266', flash = '4MB', on = {} } = {}) {
  const calls = [];
  const step = async (name, ...args) => { calls.push([name, ...args]); return on[name]?.(...args); };
  class Transport {
    constructor(port) { this.port = port; }
    disconnect() { return step('disconnect'); }
  }
  class ESPLoader {
    constructor(options) { calls.push(['new', options.baudrate]); this.chip = { CHIP_NAME: chip }; }
    main() { return step('main'); }
    async detectFlashSize() { await step('detectFlashSize'); return flash; }
    writeFlash(options) { return step('writeFlash', options); }
    after(mode) { return step('after', mode); }
  }
  return { lib: { Transport, ESPLoader }, calls, names: () => calls.map((c) => c[0]) };
}

const failing = (name, message = 'boom') => () => { throw Object.assign(new Error(message), { name }); };
const install = (fake, extra = {}) => core.install({ lib: fake.lib, port: fakePort(), bytes: BYTES, ...extra });

test('parseManifest accepts what stage-firmware.sh writes', () => {
  assert.deepEqual(core.parseManifest(manifestOf(BYTES)), manifestOf(BYTES));
});

test('parseManifest refuses anything incomplete or odd', () => {
  const good = manifestOf(BYTES);
  for (const bad of [null, 'x', {}, { ...good, version: '' }, { ...good, chip: 'ESP32' }, { ...good, file: '../x.bin' },
    { ...good, file: undefined }, { ...good, size: 0 }, { ...good, size: '8' }, { ...good, size: 3 * 1024 * 1024 + 1 },
    { ...good, sha256: 'abc' }]) {
    assert.equal(core.parseManifest(bad), null, JSON.stringify(bad));
  }
});

test('verifyImage accepts the right file only', async () => {
  await core.verifyImage(manifestOf(BYTES), BYTES);
  const changed = BYTES.with(5, 9);
  const noFirmware = BYTES.with(0, 0x3c); // an HTML error page, say
  for (const [manifest, bytes] of [
    [manifestOf(BYTES), BYTES.slice(0, 7)], [manifestOf(BYTES), changed], [manifestOf(noFirmware), noFirmware]]) {
    await assert.rejects(core.verifyImage(manifest, bytes), { stage: 'download' });
  }
});

test('install checks the panel, writes the image at 0 without erasing the rest, and restarts it', async () => {
  const fake = fakeLib({ on: { writeFlash: (o) => { o.reportProgress(0, 4, 8); o.reportProgress(0, 8, 8); } } });
  const progress = [];
  await install(fake, { onProgress: (p) => progress.push(p) });

  assert.deepEqual(fake.names(), ['new', 'main', 'detectFlashSize', 'writeFlash', 'after', 'disconnect']);
  assert.equal(fake.calls[0][1], 115200);
  const { reportProgress, ...options } = fake.calls[3][1];
  assert.deepEqual(options, {
    fileArray: [{ data: BYTES, address: 0 }],
    flashMode: 'keep', flashFreq: 'keep', flashSize: 'keep', eraseAll: false, compress: true,
  });
  assert.equal(fake.calls[4][1], 'hard_reset');
  assert.deepEqual(progress, [50, 100]);
});

test('install writes nothing to another chip or flash size', async () => {
  for (const options of [{ chip: 'ESP32' }, { flash: '1MB' }, { flash: undefined }]) {
    const fake = fakeLib({ flash: '4MB', ...options, ...('flash' in options && { flash: options.flash ?? '' }) });
    await assert.rejects(install(fake), { stage: 'chip' });
    assert.ok(!fake.names().includes('writeFlash'), JSON.stringify(options));
    assert.deepEqual(fake.names().slice(-2), ['after', 'disconnect']); // back to its own firmware
  }
});

test('a failing restart does not hide that it is the wrong board', async () => {
  await assert.rejects(install(fakeLib({ flash: '1MB', on: { after: failing('Error', 'late') } })), { stage: 'chip' });
});

test('install says at which stage it failed, and always releases the port', async () => {
  const cases = [
    ['main', 'Error', 'bootloader'], ['main', 'InvalidStateError', 'port'], ['main', 'NetworkError', 'port'],
    ['writeFlash', 'Error', 'write'], ['after', 'Error', 'restart'],
  ];
  for (const [step, name, stage] of cases) {
    const fake = fakeLib({ on: { [step]: failing(name) } });
    await assert.rejects(install(fake), { stage }, `${step} ${name}`);
    assert.equal(fake.names().at(-1), 'disconnect');
  }
});

test('a failing disconnect hides neither an error nor a success', async () => {
  await assert.rejects(install(fakeLib({ on: { writeFlash: failing('Error'), disconnect: failing('Error', 'late') } })), { stage: 'write' });
  await install(fakeLib({ on: { disconnect: failing('Error', 'late') } }));
});

test('unplugging ends the installation at once, also when the library hangs', async () => {
  for (const [step, stage] of [['main', 'port'], ['writeFlash', 'write'], ['after', 'restart']]) {
    const port = fakePort();
    const hang = () => { setTimeout(() => port.dispatchEvent(new Event('disconnect')), 5); return new Promise(() => {}); };
    const fake = fakeLib({ on: { [step]: hang, disconnect: () => new Promise(() => {}) } });
    await assert.rejects(core.install({ lib: fake.lib, port, bytes: BYTES, disconnectTimeoutMs: 5 }), { stage, unplugged: true });
  }
});

test('errorText tells what to do, and only a broken write says that the firmware is gone', () => {
  const text = (stage, extra) => core.errorText(Object.assign(new core.FlashError(stage, 'detail'), extra));
  assert.match(text('bootloader'), /setup switch is ON.*FLASH.*RST/s);
  assert.match(text('port'), /other program.*dialout/s);
  assert.match(text('restart', { unplugged: true }), /installed/);
  assert.match(text('port', { unplugged: true }), /unplugged.*Nothing was written/s);
  assert.match(text('chip'), /Nothing was written/);
  assert.match(text('download'), /Nothing was written/);
  assert.match(text('restart'), /installed.*RST/s);
  assert.match(text('write'), /no working firmware.*install again/is);
  for (const stage of ['bootloader', 'port', 'chip', 'download', 'restart']) assert.doesNotMatch(text(stage), /no working firmware/i);
  assert.equal(core.errorText(new Error('other')), 'other');
});

test('the shipped esptool-js offers what install uses, with the ESP8266 stub inside', async () => {
  const lib = await import('../../src/WallIServer/wwwroot/lib/esptool-js/bundle.js');
  for (const method of ['main', 'detectFlashSize', 'writeFlash', 'after']) assert.equal(typeof lib.ESPLoader.prototype[method], 'function');
  assert.equal(typeof lib.Transport.prototype.disconnect, 'function');
  assert.ok((await lib.getStubJsonByChipName('ESP8266')).text.length > 1000);
});
