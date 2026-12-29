// Unit tests for wwwroot/js/walli-core.js — run: node --test tests/js/
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const core = require('../../src/WallIServer/wwwroot/js/walli-core.js');

const DEVICE_ID_ERROR = 'Device ID: lowercase letters, digits and - only (max 32).';

test('isValidDeviceId follows ^[a-z0-9-]{1,32}$', () => {
  assert.equal(core.isValidDeviceId('livingroom'), true);
  assert.equal(core.isValidDeviceId('living-room-2'), true);
  assert.equal(core.isValidDeviceId('LivingRoom'), false);
  assert.equal(core.isValidDeviceId(''), false);
  assert.equal(core.isValidDeviceId('a'.repeat(33)), false);
  assert.equal(core.isValidDeviceId('a_b'), false);
});

test('buildUpdateUrl builds http://address:port/api/panel/id', () => {
  assert.deepEqual(core.buildUpdateUrl({ address: '192.168.1.112', port: 5080, deviceId: 'livingroom' }),
    { url: 'http://192.168.1.112:5080/api/panel/livingroom', error: null });
  assert.equal(core.buildUpdateUrl({ address: ' h ', port: '80', deviceId: 'x' }).url, 'http://h:80/api/panel/x');
});

test('buildUpdateUrl reports errors and returns no url', () => {
  const cases = [
    [{ address: '', port: 5080, deviceId: 'a' }, 'Address is required.'],
    [{ address: 'h', port: 0, deviceId: 'a' }, 'Port must be 1-65535.'],
    [{ address: 'h', port: 70000, deviceId: 'a' }, 'Port must be 1-65535.'],
    [{ address: 'h', port: 'abc', deviceId: 'a' }, 'Port must be 1-65535.'],
    [{ address: 'h', port: 5080, deviceId: 'Bad' }, DEVICE_ID_ERROR],
    [{ address: 'a'.repeat(150), port: 5080, deviceId: 'a' }, 'URL is longer than 160 characters.'],
  ];
  for (const [input, error] of cases) {
    assert.deepEqual(core.buildUpdateUrl(input), { url: null, error }, JSON.stringify(input));
  }
});

test('parseUpdateUrl splits a matching URL; no port means 80', () => {
  assert.deepEqual(core.parseUpdateUrl('http://192.168.1.112:5080/api/panel/livingroom'),
    { address: '192.168.1.112', port: 5080, deviceId: 'livingroom' });
  assert.deepEqual(core.parseUpdateUrl('http://server/api/panel/a'), { address: 'server', port: 80, deviceId: 'a' });
});

test('parseUpdateUrl returns null for URLs that do not match the pattern', () => {
  for (const u of ['https://h:5080/api/panel/a', 'http://h:5080/api/panel/Bad', 'http://h:5080/api/panel/a/extra',
    'http://h:5080/other/a', '', null]) {
    assert.equal(core.parseUpdateUrl(u), null, String(u));
  }
});

test('build(parse(url)) round-trips', () => {
  const u = 'http://10.0.0.5:5080/api/panel/kitchen';
  assert.equal(core.buildUpdateUrl(core.parseUpdateUrl(u)).url, u);
});

test('defaultAddress prefers the server LAN address and never suggests localhost', () => {
  assert.equal(core.defaultAddress({ addresses: ['192.168.1.112'] }, 'localhost'), '192.168.1.112');
  assert.equal(core.defaultAddress({ addresses: [] }, 'localhost'), '');
  assert.equal(core.defaultAddress(null, '127.0.0.1'), '');
  assert.equal(core.defaultAddress(null, 'walli.lan'), 'walli.lan');
});

test('relativeTime', () => {
  const now = Date.parse('2026-11-21T12:00:00Z');
  const ago = (s) => new Date(now - s * 1000).toISOString();
  assert.equal(core.relativeTime(null, 0), 'never');
  assert.equal(core.relativeTime(ago(30), now), 'just now');
  assert.equal(core.relativeTime(ago(5 * 60), now), '5 min ago');
  assert.equal(core.relativeTime(ago(3 * 3600), now), '3 h ago');
  assert.equal(core.relativeTime(ago(2 * 86400), now), '2 d ago');
});

// ---- final review fixes

const ADDRESS_ERROR = 'Address: IP or host name only (no http://, port or path).';

test('buildUpdateUrl rejects addresses that are not a plain IPv4 or host name', () => {
  for (const address of ['http://192.168.1.10', '192.168.1.10:5080', '192.168.1.10/x', 'my host', 'fe80::1', '-bad.lan', 'bad-.lan', 'a..b']) {
    assert.deepEqual(core.buildUpdateUrl({ address, port: 5080, deviceId: 'a' }), { url: null, error: ADDRESS_ERROR }, address);
  }
  for (const address of ['192.168.1.10', 'walli-server', 'walli.lan', 'Server-2.home.arpa']) {
    assert.equal(core.buildUpdateUrl({ address, port: 5080, deviceId: 'a' }).error, null, address);
  }
});

test('parseUpdateUrl accepts exactly the hosts that buildUpdateUrl accepts', () => {
  assert.equal(core.parseUpdateUrl('http://my%20host:5080/api/panel/a'), null);
  assert.equal(core.parseUpdateUrl('http://-bad:5080/api/panel/a'), null);
  assert.deepEqual(core.parseUpdateUrl('http://walli.lan:5080/api/panel/a'), { address: 'walli.lan', port: 5080, deviceId: 'a' });
});

test('storedUrlWarning names the stored URL when it does not match the pattern', () => {
  assert.equal(core.storedUrlWarning(''), null);
  assert.equal(core.storedUrlWarning(null), null);
  assert.equal(core.storedUrlWarning('http://10.0.0.5:5080/api/panel/kitchen'), null);
  assert.equal(core.storedUrlWarning('https://old.example/api/panel/kitchen'),
    'The panel\'s saved URL "https://old.example/api/panel/kitchen" doesn\'t match http://address:port/api/panel/id — saving will replace it.');
});

test('isStale allows for the interval the server last gave the panel (night pause)', () => {
  const now = Date.parse('2026-11-22T03:00:00Z');
  const iso = (msAgo) => new Date(now - msAgo).toISOString();
  // 5 h ago, but the server told it to sleep 9 h (night pause): healthy.
  assert.equal(core.isStale(iso(5 * 3600e3), 9 * 3600, 900, now), false);
  // Overdue: last interval 900 s, seen 50 min ago (> 900 + 2 x 900 = 45 min).
  assert.equal(core.isStale(iso(50 * 60e3), 900, 900, now), true);
  // No last interval known: fall back to 3 x interval.
  assert.equal(core.isStale(iso(40 * 60e3), null, 900, now), false);
  assert.equal(core.isStale(iso(46 * 60e3), null, 900, now), true);
  // Never seen.
  assert.equal(core.isStale(null, null, 900, now), true);
});

test('describeRefresh says how the panel redraws, and why it is a full refresh', () => {
  const text = (lastResponse, fullReason, fastCount) => core.describeRefresh({ lastResponse, fullReason, fastCount });
  assert.equal(text('regions_fast', null, 2), 'Fast');
  assert.equal(text('regions', 'limit', 5), 'Full: 5 fast refreshes before it');
  assert.equal(text('regions', 'limit', 1), 'Full: 1 fast refresh before it');
  assert.equal(text('full', 'grey', 1), 'Full: grey pixels changed');
  assert.equal(text('full', 'no_image', 0), 'Full: panel had no known image');
  assert.equal(text('regions', 'no_count', null), 'Full: firmware without fast refresh');
  assert.equal(text('cleanup', null, 3), 'Full: clean-up after fast refreshes');
  assert.equal(text('not_modified', null, 0), 'None: no change');
  // Saved by an older server, without a reason.
  assert.equal(text('regions', null, 5), 'Full');
  assert.equal(core.describeRefresh({}), '—');
  assert.equal(core.describeRefresh(null), '—');
});

test('a server for its own machine only: no address, unless the page came through a reverse proxy', () => {
  const info = { addresses: [], port: 5080, localOnly: true };
  assert.equal(core.defaultAddress(info, 'localhost'), '');
  assert.equal(core.isBehindProxy(info, 'localhost'), false);
  assert.equal(core.defaultAddress(info, 'panel.lan'), 'panel.lan');
  assert.equal(core.isBehindProxy(info, 'panel.lan'), true);
  assert.equal(core.isBehindProxy({ ...info, localOnly: false }, 'panel.lan'), false);
  assert.equal(core.isBehindProxy(null, 'panel.lan'), false);
});

test('defaultPort is the server\'s own; the one in the page address when that is unknown or belongs to a proxy', () => {
  const at = (hostname, port, protocol = 'http:') => ({ hostname, port, protocol });
  const info = { addresses: ['192.168.1.112'], port: 5092, localOnly: false };
  assert.equal(core.defaultPort(info, at('localhost', '5080')), 5092); // through the SSH tunnel
  assert.equal(core.defaultPort(null, at('192.168.1.112', '5091')), 5091);
  assert.equal(core.defaultPort({}, at('nas', '')), 80);
  assert.equal(core.defaultPort({ port: 5080, localOnly: true }, at('panel.lan', '8080')), 8080);
  assert.equal(core.defaultPort({ port: 5080, localOnly: true }, at('localhost', '5080')), 5080);
  assert.equal(core.defaultPort(null, at('panel.lan', '8443', 'https:')), 80); // panels speak plain HTTP only
});

test('tunnelCommand leads to the address the page was opened with, from a local port that needs no root', () => {
  assert.equal(core.tunnelCommand('192.168.1.5', 5080), 'ssh -L 5080:192.168.1.5:5080 user@192.168.1.5');
  assert.equal(core.tunnelCommand('nas', 80), 'ssh -L 5080:nas:80 user@nas');
  assert.equal(core.tunnelCommand('nas', ''), 'ssh -L 5080:nas:80 user@nas'); // location.port of a default port
  assert.equal(core.tunnelCommand('[fd00::5]', 5080), 'ssh -L 5080:[fd00::5]:5080 user@fd00::5');
});
