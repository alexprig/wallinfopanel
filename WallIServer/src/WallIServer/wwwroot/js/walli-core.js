// WalliCore — pure logic shared by the setup and admin pages (no DOM access).
// Works as a classic browser script (window.WalliCore) and as a CommonJS module (node --test).
(function (root, factory) {
  'use strict';
  const core = factory();
  if (typeof module === 'object' && module.exports) module.exports = core;
  else root.WalliCore = core;
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  const DEVICE_ID_RE = /^[a-z0-9-]{1,32}$/;
  const MAX_URL = 160;                         // firmware limit (protocol.md §3.1)
  const URL_RE = /^http:\/\/([^/:\s]+)(?::(\d{1,5}))?\/api\/panel\/([^/\s]+)$/;
  // Plain IPv4 or DNS host name: labels of letters/digits/hyphens, no leading/trailing hyphen.
  const LABEL = '[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?';
  const HOST_RE = new RegExp(`^(?=.{1,253}$)${LABEL}(?:\\.${LABEL})*$`);
  const isValidHost = (h) => typeof h === 'string' && HOST_RE.test(h);

  const isValidDeviceId = (id) => typeof id === 'string' && DEVICE_ID_RE.test(id);

  /** http://<address>:<port>/api/panel/<deviceId>; always plain HTTP, port always written. */
  function buildUpdateUrl({ address, port, deviceId }) {
    const host = String(address ?? '').trim();
    if (!host) return { url: null, error: 'Address is required.' };
    if (!isValidHost(host)) return { url: null, error: 'Address: IP or host name only (no http://, port or path).' };
    const p = Number(String(port ?? '').trim());
    if (!Number.isInteger(p) || p < 1 || p > 65535) return { url: null, error: 'Port must be 1-65535.' };
    if (!isValidDeviceId(deviceId)) return { url: null, error: 'Device ID: lowercase letters, digits and - only (max 32).' };
    const url = `http://${host}:${p}/api/panel/${deviceId}`;
    if (url.length > MAX_URL) return { url: null, error: 'URL is longer than 160 characters.' };
    return { url, error: null };
  }

  /** Splits a stored update URL; null when it doesn't match http://host[:port]/api/panel/<id>. */
  function parseUpdateUrl(url) {
    if (typeof url !== 'string') return null;
    const m = URL_RE.exec(url.trim());
    if (!m || !isValidHost(m[1]) || !isValidDeviceId(m[3])) return null;
    const port = m[2] === undefined ? 80 : Number(m[2]);
    if (port < 1 || port > 65535) return null;
    return { address: m[1], port, deviceId: m[3] };
  }

  /** Warning naming a stored URL that doesn't match the pattern; null when it matches or is empty. */
  function storedUrlWarning(url) {
    if (!url || parseUpdateUrl(url)) return null;
    return `The panel's saved URL "${url}" doesn't match http://address:port/api/panel/id — saving will replace it.`;
  }

  /**
   * Overdue = no contact within the interval the server last gave the panel (longer during the
   * night pause) plus two normal intervals. Without that value: 3 × interval.
   */
  function isStale(lastSeenIso, lastIntervalS, intervalS, nowMs) {
    if (!lastSeenIso) return true;
    const allowedS = (lastIntervalS ?? intervalS) + 2 * intervalS;
    return nowMs - Date.parse(lastSeenIso) > allowedS * 1000;
  }

  /** First LAN address reported by the server; else the page host unless it is a loopback name. */
  function defaultAddress(info, locationHostname) {
    const first = info && Array.isArray(info.addresses) ? info.addresses[0] : undefined;
    if (first) return first;
    const h = String(locationHostname ?? '').trim();
    if (!h || h === 'localhost' || h === '::1' || h === '[::1]' || h.startsWith('127.')) return '';
    return h;
  }

  /** 'never', 'just now', 'N min ago', 'N h ago', 'N d ago'. */
  function relativeTime(iso, nowMs) {
    if (!iso) return 'never';
    const s = Math.max(0, Math.floor((nowMs - Date.parse(iso)) / 1000));
    if (s < 60) return 'just now';
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    return `${Math.floor(s / 86400)} d ago`;
  }

  /** How the panel redraws after its last contact, from the device's telemetry. */
  function describeRefresh(telemetry) {
    const { lastResponse, fullReason, fastCount } = telemetry ?? {};
    switch (lastResponse) {
      case 'regions_fast': return 'Fast';
      case 'not_modified': return 'None: no change';
      case 'cleanup': return 'Full: clean-up after fast refreshes';
      case 'regions':
      case 'full': break;
      default: return lastResponse || '—';
    }
    const reason = {
      limit: `${fastCount} fast refresh${fastCount === 1 ? '' : 'es'} before it`,
      grey: 'grey pixels changed',
      no_image: 'panel had no known image',
      no_count: 'firmware without fast refresh',
    }[fullReason];
    return reason ? `Full: ${reason}` : 'Full';
  }

  return {
    isValidDeviceId, buildUpdateUrl, parseUpdateUrl, storedUrlWarning, isStale, defaultAddress,
    relativeTime, describeRefresh,
  };
});
