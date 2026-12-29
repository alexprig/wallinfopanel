// WalliApi — admin key form and server calls shared by the admin pages (device list, board editor).
// The page must contain the #key-gate form.
(() => {
  'use strict';

  const KEY_STORAGE = 'walli.adminKey';

  const $ = (sel, root = document) => root.querySelector(sel);
  const el = (tag, props = {}, ...children) => {
    const node = Object.assign(document.createElement(tag), props);
    for (const c of children) node.append(c ?? '');
    return node;
  };

  // ------------------------------------------------------------------ admin key

  let memoryKey = null;                // private mode: the key lives in memory only
  let keyWaiters = [];
  let onLockChange = () => {};
  const storage = {
    get() { try { return sessionStorage.getItem(KEY_STORAGE); } catch { return null; } },
    set(v) { try { sessionStorage.setItem(KEY_STORAGE, v); } catch { /* memory only */ } memoryKey = v; },
    clear() { try { sessionStorage.removeItem(KEY_STORAGE); } catch { /* ignore */ } memoryKey = null; },
  };
  const currentKey = () => storage.get() ?? memoryKey;

  /** Shows the key form and resolves with the key the user enters. */
  function promptKey(message) {
    $('#key-gate').hidden = false;
    onLockChange(true);
    $('#key-error').textContent = message ?? '';
    $('#key-input').value = '';
    $('#key-input').focus();
    return new Promise((resolve) => keyWaiters.push(resolve));
  }

  $('#key-form').addEventListener('submit', (e) => {
    e.preventDefault();
    const key = $('#key-input').value.trim();
    if (!key) return;
    if (!/^[ -~]+$/.test(key)) { // can't be sent in a header, and the server allows no such key
      $('#key-error').textContent = 'The key has only plain ASCII characters, no accented letters.';
      return;
    }
    storage.set(key);
    $('#key-gate').hidden = true;
    onLockChange(false);
    const waiters = keyWaiters;
    keyWaiters = [];
    for (const w of waiters) w(key);
  });

  /** Makes sure there is a key. `onChange(locked)` is called now and whenever the form appears or goes. */
  async function unlock(onChange) {
    onLockChange = onChange;
    if (currentKey()) onChange(false);
    else await promptKey();
  }

  /** Forgets the key and asks for it again. */
  function lock(message) {
    storage.clear();
    return promptKey(message);
  }

  // ------------------------------------------------------------------ server calls

  /**
   * fetch() with the admin key. Every 401 clears the key and asks again; the retry waits for the
   * user's input, so this never becomes an automatic request loop.
   */
  async function api(path, options = {}) {
    let key = currentKey() ?? await promptKey();
    for (;;) {
      const headers = new Headers(options.headers ?? {});
      headers.set('X-Api-Key', key);
      const res = await fetch(path, { ...options, headers, cache: 'no-store' });
      if (res.status !== 401) return res;
      storage.clear();
      key = await promptKey('That key was rejected by the server. Try again.');
    }
  }

  const sendJson = (method, path, body, options = {}) =>
    api(path, { ...options, method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });

  /** ProblemDetails `errors`; other problems go to the key `_form`. */
  async function errorsFrom(res) {
    try {
      const p = await res.json();
      return p.errors ?? { _form: [p.detail ?? p.title ?? `HTTP ${res.status}`] };
    } catch { return { _form: [`HTTP ${res.status}`] }; }
  }

  const problemText = async (res) => Object.values(await errorsFrom(res)).flat().join(' ');

  // A file dropped in the wrong place must not make the browser open it and leave the page.
  for (const type of ['dragover', 'drop']) {
    document.addEventListener(type, (e) => { if (e.dataTransfer?.types?.includes('Files')) e.preventDefault(); });
  }

  window.WalliApi = { $, el, unlock, lock, isUnlocked: () => currentKey() !== null, api, sendJson, errorsFrom, problemText };
})();
