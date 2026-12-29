// FlashCore — installs the firmware on a panel with esptool-js (no DOM access).
// Works as a classic browser script (window.FlashCore) and as a CommonJS module (node --test).
(function (root, factory) {
  'use strict';
  const core = factory();
  if (typeof module === 'object' && module.exports) module.exports = core;
  else root.FlashCore = core;
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  const CHIP = 'ESP8266';
  const FLASH_SIZE = '4MB';                   // the firmware's flash layout (platformio.ini)
  const MAX_SIZE = 3 * 1024 * 1024;           // above it are the settings and the stored image
  const BAUD = 115200;                        // 460800 dropped packets on this board
  const IMAGE_MAGIC = 0xe9;

  /**
   * An installation that failed. `stage`: 'download', 'port', 'bootloader', 'chip', 'write' or 'restart'.
   * `unplugged`: the USB cable was pulled.
   */
  class FlashError extends Error {
    constructor(stage, message, unplugged = false) {
      super(message);
      this.name = 'FlashError';
      this.stage = stage;
      this.unplugged = unplugged;
    }
  }

  /** The manifest written by packaging/stage-firmware.sh, or null when it can't be used. */
  function parseManifest(json) {
    if (!json || typeof json !== 'object') return null;
    const { version, chip, file, size, sha256 } = json;
    const ok = typeof version === 'string' && version !== '' && chip === CHIP
      && /^[\w-]+\.bin$/.test(file ?? '')
      && Number.isInteger(size) && size > 0 && size <= MAX_SIZE
      && /^[0-9a-f]{64}$/.test(sha256 ?? '');
    return ok ? { version, chip, file, size, sha256 } : null;
  }

  /** Throws unless the bytes are the firmware the manifest describes. */
  async function verifyImage(manifest, bytes) {
    if (bytes.length !== manifest.size) throw new FlashError('download', `${bytes.length} instead of ${manifest.size} bytes`);
    if (bytes[0] !== IMAGE_MAGIC) throw new FlashError('download', 'not a firmware file');
    const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
    const hex = Array.from(hash, (b) => b.toString(16).padStart(2, '0')).join('');
    if (hex !== manifest.sha256) throw new FlashError('download', 'wrong checksum');
  }

  /**
   * Writes the firmware and restarts the panel. The port must be closed; it is closed again afterwards.
   * Settings and the stored image stay: they lie behind the firmware and are not erased.
   * @throws {FlashError}
   */
  async function install({ lib, port, bytes, onProgress = () => {}, log = () => {}, disconnectTimeoutMs = 3000 }) {
    let stage = 'bootloader';
    let onUnplug;
    const unplugged = new Promise((_, reject) => {
      onUnplug = () => reject(new FlashError(['write', 'restart'].includes(stage) ? stage : 'port', 'USB device unplugged', true));
    });
    port.addEventListener('disconnect', onUnplug);

    const transport = new lib.Transport(port);
    const run = async () => {
      const terminal = { clean() {}, write() {}, writeLine: (line) => log(line) };
      const loader = new lib.ESPLoader({ transport, baudrate: BAUD, terminal });
      await loader.main();

      stage = 'chip';
      try {
        const chip = loader.chip.CHIP_NAME;
        if (chip !== CHIP) throw new FlashError(stage, `found ${chip}, expected ${CHIP}`);
        const size = await loader.detectFlashSize();
        if (size !== FLASH_SIZE) throw new FlashError(stage, `found ${size || 'unknown'} flash, expected ${FLASH_SIZE}`);
      } catch (e) {
        // Out of flashing mode, back to what is installed.
        await loader.after('hard_reset').catch((late) => log(`Restarting failed: ${late.message}`));
        throw e;
      }

      stage = 'write';
      await loader.writeFlash({ // also reads the checksum back
        fileArray: [{ data: bytes, address: 0 }],
        flashMode: 'keep', flashFreq: 'keep', flashSize: 'keep', eraseAll: false, compress: true,
        reportProgress: (_file, written, total) => onProgress(Math.floor((written / total) * 100)),
      });

      stage = 'restart';
      await loader.after('hard_reset');
    };

    try {
      // The library notices an unplugged cable only after its own timeouts.
      await Promise.race([run(), unplugged]);
    } catch (e) {
      if (e instanceof FlashError) throw e;
      const portFailed = stage === 'bootloader' && ['InvalidStateError', 'NetworkError'].includes(e?.name);
      throw new FlashError(portFailed ? 'port' : stage, e?.message ?? String(e));
    } finally {
      port.removeEventListener('disconnect', onUnplug);
      let timer;
      const giveUp = new Promise((resolve) => { timer = setTimeout(resolve, disconnectTimeoutMs); });
      try { await Promise.race([transport.disconnect(), giveUp]); } catch (e) { log(`Closing the port failed: ${e.message}`); }
      clearTimeout(timer);
    }
  }

  /** What went wrong and what to do, as plain text. */
  function errorText(error) {
    if (!(error instanceof FlashError)) return error?.message ?? String(error);
    if (error.unplugged && error.stage === 'port') return 'The panel was unplugged. Nothing was written. Plug it in and try again.';
    const text = {
      download: 'The firmware could not be loaded from the server. Nothing was written. Reload the page and try again.',
      port: 'The port could not be opened. Close every other program that uses it, such as a serial monitor, and try again. On Linux, your user must be in the dialout group.',
      bootloader: 'The panel did not enter flashing mode. Check that the setup switch is ON. Then hold FLASH, press RST, release FLASH, and try again.',
      chip: 'This is not the expected board. Nothing was written.',
      write: 'Writing failed, so the panel has no working firmware now. That can be repaired: plug it in and install again.',
      restart: 'The firmware is installed, but the panel did not restart. Press RST, then click Connect.',
    }[error.stage];
    return error.message ? `${text} (${error.message})` : text;
  }

  return { FlashError, parseManifest, verifyImage, install, errorText };
});
