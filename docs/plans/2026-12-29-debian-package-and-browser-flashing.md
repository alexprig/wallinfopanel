# Debian package and browser flashing: implementation plan

**Goal:** install WallIServer with one `.deb`, and put the firmware on a new panel from the Setup page.

**Architecture:** a self-contained publish is packed with `dpkg-deb`, together with the firmware binary from the PlatformIO build. The Setup page flashes that binary with a vendored `esptool-js`. The server itself changes little: no built-in admin key, a default board, and one more field in `/api/server-info`.

**Tech stack:** .NET 10, plain JS, `esptool-js` 0.8.1, systemd, `dpkg-deb`, GitHub Actions.

**Spec:** `docs/specs/2026-12-29-debian-package-and-browser-flashing-design.md`

## Constraints

- Package `walliserver`, `amd64` and `arm64`; Debian 12/13, Ubuntu 22.04/24.04.
- Packaged default address `127.0.0.1`, port `5080`. Development keeps `0.0.0.0:5080`.
- Firmware is written at offset 0, 115200 baud, header unchanged, never a full erase.
- No firmware or panel protocol change. The page must work without internet.
- Warnings are errors in .NET. Work on a branch; commit only when the user asks, never push a tag.

## Review focus

1. A password with `$`, `#`, a space or a quote in the env file: works when single-quoted; the file's comment says so (task 6).
2. An upgrade where the user deleted a line from the env file: the default applies, the service starts (task 6).
3. A brand-new panel that needs 20–40 s for its first start: no error (task 5).
4. USB unplugged during writing: a clear message within seconds, and the button works again (tasks 4, 5).
5. An old firmware file in the browser cache after a server upgrade: the new one is written (task 5).

## Tasks

Paths are relative to the repository root; `S/` = `WallIServer/src/WallIServer/`, `T/` = `WallIServer/tests/`.
.NET tests: `cd WallIServer && dotnet test`. JS tests: `cd WallIServer && node --test tests/js/*.test.mjs`. In each task, write the tests first and see them fail.

### Task 1: No built-in key, no data in a publish

**Files:** modify `S/appsettings.json`, `S/appsettings.Development.json`, `S/WallIServer.csproj`; create `S/Properties/launchSettings.json`, `T/WallIServer.Tests/ShippedSettingsTests.cs`.

- [x] Tests: `appsettings.json` of the project has no `WallIServer:AdminApiKey`; starting the app with that key set to `""` throws `OptionsValidationException`.
- [x] Remove `AdminApiKey` from `appsettings.json`. Set it to `dev-admin-key-change-me` in `appsettings.Development.json`, the value the README and `WallIServer.http` use.
- [x] `launchSettings.json`: one profile `WallIServer`, `commandName: Project`, `ASPNETCORE_ENVIRONMENT=Development`, no browser launch.
- [x] csproj: remove `data/**` from `Content` and `None`.
- [x] Check: `dotnet run` answers on 5080 and accepts the development key. In a scratch copy with a dummy `data/devices/x/device.json`, the publish output has no `data` folder.

### Task 2: Default board

**Files:** create `S/Boards/DefaultBoard.cs`, `T/WallIServer.Tests/DefaultBoardTests.cs`; modify `S/WallIServer.csproj`, `S/Program.cs`, `S/Endpoints/AdminEndpoints.cs`, `T/WallIServer.Tests/TestApp.cs`, `T/WallIServer.Tests/BoardApiTests.cs`, `docs/protocol.md`.

**Produces:** `DefaultBoard.CreateAsync(DateTimeOffset now, CancellationToken ct) : Task<Board>`, a singleton. It adds the picture to the `PictureStore` and returns the board.

- [x] Embed `samples/dashboard.png` straight from `samples/` as resource `default-board.png`; no second copy in the repository.
- [x] Tests, through the API:
  - A new device's board has one `image` component: `x 0, y 0, w 792, h 272`, `fit contain`, `dither false`. Its `board.png` isn't all white.
  - Two new devices use the same `pictureId`, and the library has 1 picture.
  - A device folder with `device.json` but no `board.json` still gets an empty board.
  - A board saved with no components stays empty after reading it again.
  - When the picture can't be stored (the `pictures` folder replaced by a file), creating a device still returns 201 and its board is empty.
- [x] `AdminEndpoints.CreateAsync`: after validation, take `PictureStore.LockReferencesAsync` **before** the device lock (the order its comment demands). After the 409 check, build the board, save it, then save the device. A failure to build or save the board is logged and doesn't stop the creation.
- [x] `TestApp.CreateDeviceAsync(string id, object? extra = null, bool defaultBoard = false)`: unless `defaultBoard`, it saves an empty board afterwards, so the existing tests keep their white start. `Board_StartsEmpty_AndIsSaved` becomes `Board_IsSaved`.
- [x] `docs/protocol.md` §2 ("A new device has an empty, white board") and the summary of `GetBoard`: a new device starts with a default picture; without a saved board it is white.

### Task 3: Say when panels can't reach the server

**Files:** modify `S/Endpoints/ServerInfoEndpoint.cs`, `S/wwwroot/js/walli-core.js`, `S/wwwroot/setup/index.html`, `S/wwwroot/setup/setup.js`, `T/WallIServer.Tests/ServerInfoTests.cs`, `T/js/walli-core.test.mjs`, `docs/protocol.md`.

**Produces:** `/api/server-info` gets `localOnly: bool`. `ServerInfoEndpoint.IsLocalOnly(IEnumerable<string> urls) : bool`. In `WalliCore`: `tunnelCommand(hostname, port) : string`.

- [x] Tests for `IsLocalOnly`: true for `http://127.0.0.1:5080`, `http://localhost:5080`, `http://[::1]:5080`; false for `http://0.0.0.0:5080`, `http://[::]:5080`, `http://*:5080`, `http://192.168.1.5:80`, for a mix with one non-loopback address, and for an empty list.
- [x] Endpoint: uses the bound addresses, or the configured `Kestrel:Endpoints:Http:Url` when there are none. With `localOnly`, `addresses` is empty.
- [x] Tests for `tunnelCommand`: `('192.168.1.5', 5080)` → `ssh -L 5080:192.168.1.5:5080 user@192.168.1.5`; `('nas', 80)` → `ssh -L 5080:nas:80 user@nas`; `('[fd00::5]', 5080)` → `ssh -L 5080:[fd00::5]:5080 user@fd00::5`. The local port is always 5080, since low ports need root.
- [x] `defaultAddress` returns `''` when `info.localOnly`.
- [x] Page, `localOnly`: a warning at **Server**: "This server only accepts connections from its own machine, so panels can't reach it. Set WALLISERVER_ADDRESS in /etc/walliserver/walliserver.env and restart the service."
- [x] Page, `!window.isSecureContext`: the banner shows the `tunnelCommand` for `location` and then `http://localhost:5080/setup/`. In a secure context without Web Serial it asks for desktop Chrome or Edge only.
- [x] Check both notes in a browser: through `127.0.0.1` with a loopback-only server, and through the LAN address.

### Task 4: Firmware files and the flashing logic

**Files:** create `packaging/stage-firmware.sh`, `S/wwwroot/lib/esptool-js/bundle.js` and `LICENSE` (from the npm package 0.8.1, unchanged, checked against the registry's integrity value), `S/wwwroot/js/flash-core.js`, `T/js/flash-core.test.mjs`; modify `WallIServer/.gitignore` (`src/WallIServer/wwwroot/firmware/`).

**Produces:**
- `packaging/stage-firmware.sh <firmware.bin> <destination folder>`: writes `walli-nodemcuv2.bin` and `manifest.json` = `{"version","chip":"ESP8266","file":"walli-nodemcuv2.bin","size","sha256"}`. The version is `FW_VERSION` from `WallISetup/platformio.ini`. Works on macOS and Linux.
- `FlashCore` (browser global and CommonJS, like `WalliCore`):
  - `parseManifest(json) : manifest | null`
  - `verifyImage(manifest, bytes) : Promise<void>`
  - `install({ lib, port, bytes, onProgress, log }) : Promise<void>`, `onProgress(percent)`
  - `class FlashError extends Error { stage }`, `stage` = `download | port | bootloader | chip | write`
  - `errorText(error) : string`

- [x] Tests with a fake `lib` (`Transport`, `ESPLoader`):
  - `parseManifest`: null for a missing field, another chip, a `file` with `/`, a size over 3 MB, a `sha256` that isn't 64 hex digits.
  - `verifyImage`: throws stage `download` for a wrong size, a wrong hash, or a first byte other than `0xE9`.
  - `install`, good case: `main()`, chip and flash size checked, then one `writeFlash` with `address 0`, `flashMode/flashFreq/flashSize 'keep'`, `eraseAll false`, `compress true`; then `after('hard_reset')` and `transport.disconnect()`. Baud rate 115200.
  - Chip other than ESP8266, or flash other than `4MB`: stage `chip`, `writeFlash` never called.
  - `main()` fails: stage `bootloader`. `writeFlash` fails: stage `write`. An `InvalidStateError` or `NetworkError` on opening: stage `port`.
  - Every failure still calls `transport.disconnect()`, and a failing `disconnect` doesn't hide the first error.
  - `navigator.serial`-style unplugging: when the port fires `disconnect` during `writeFlash`, `install` rejects with stage `write` without waiting for the library's timeout.
- [x] `errorText`: the texts of the spec's table, one per stage. Only `write` says that the panel has no working firmware.
- [x] Check: `packaging/stage-firmware.sh WallISetup/.pio/build/nodemcuv2/firmware.bin <scratch folder>`; `parseManifest` and `verifyImage` accept its output. The real `bundle.js` loads in Node and exports `Transport` and `ESPLoader`.

### Task 5: Install firmware on the Setup page

**Files:** modify `S/wwwroot/setup/index.html`, `setup.css`, `setup.js`.

**Consumes:** `FlashCore` and the files of task 4.

- [x] A **Firmware** card above **Configuration**: **Install firmware {version}**, a progress bar, and a note to turn the setup switch ON. Without a valid manifest: no button, but "No firmware on this server. Build it with `pio run`, then run `packaging/stage-firmware.sh`."
- [x] `connect(port?, { readyTimeoutMs = READY_TIMEOUT_MS })`: with a port it skips the picker. The button's own click handler keeps calling it without arguments.
- [x] Click: confirm dialog ("Installs firmware {version}. Wi-Fi and other settings stay."), then the port of the open link (closed first) or the picker. Then: download with `?v={sha256}` and `cache: 'no-store'`, `verifyImage`, load `/lib/esptool-js/bundle.js` with `import()`, `install`.
- [x] Afterwards `connect(port, { readyTimeoutMs: 60000 })` with the status "Starting the panel. The first start can take up to a minute…". If `info.fw` isn't the manifest's version: an error naming both.
- [x] While installing: all other buttons are disabled and `beforeunload` asks for confirmation. Both end in a `finally`. The page's own `disconnect` listener doesn't overwrite the installer's error.
- [x] Check in Chrome with a stubbed `navigator.serial`: button and dialog, no manifest, a cancelled picker, a failure of each stage, the button working again afterwards, light and dark, narrow window.

### Task 6: The package

**Files:** create `packaging/build-deb.sh`, `packaging/debian/{control.in,postinst,prerm,postrm}`, `packaging/debian/walliserver.service`, `packaging/debian/walliserver.env`, `packaging/test-package.sh`; modify `.gitignore` (`/dist/`).

**Produces:** `packaging/build-deb.sh <amd64|arm64> <version> <firmware folder>` → `dist/walliserver_<version>_<arch>.deb`. Needs the .NET SDK and `dpkg-deb`.

- [x] **Build:** publish self-contained for `linux-x64`/`linux-arm64` into a temporary folder, delete `appsettings.Development.json`, copy the firmware folder to `wwwroot/firmware`, build with `dpkg-deb --root-owner-group`. It fails when the firmware is missing or a `data` folder is in the output.
- [x] **Dependencies:** `libc6, libgcc-s1, libstdc++6, libicu76 | libicu74 | libicu72 | libicu70, libssl3t64 | libssl3, tzdata, ca-certificates, adduser`.
- [x] **Unit:**
  - `ExecStart=/usr/lib/walliserver/WallIServer --Kestrel:Endpoints:Http:Url=http://${WALLISERVER_ADDRESS}:${WALLISERVER_PORT}`
  - `WorkingDirectory=/usr/lib/walliserver` (the server finds `appsettings.json` and `wwwroot` there)
  - `Environment=` with the default address and port and `WallIServer__DataDirectory=/var/lib/walliserver`, before `EnvironmentFile=/etc/walliserver/walliserver.env`, so a deleted line falls back to its default
  - `User=walliserver`, `StateDirectory=walliserver`, `StateDirectoryMode=0750`, `AmbientCapabilities=CAP_NET_BIND_SERVICE`, `ProtectSystem=strict`, `ProtectHome=yes`, `PrivateTmp=yes`, `NoNewPrivileges=yes`
  - `Restart=on-failure`, `RestartSec=5`, no start limit; a wrong setting exits with 78, which `RestartPreventExitStatus=78` makes final
- [x] **Env file:** the spec's text, plus: IPv6 addresses in brackets; put a password with special characters in single quotes. It ships as a template in `/usr/share/walliserver/`; `postinst` creates the real one only when it doesn't exist, mode 0640 `root:walliserver`, with 48 hex digits from `/dev/urandom` as the password.
- [x] **postinst:** creates the user; enables and starts the service on first install, only restarts a running one on upgrade; skips systemd where it isn't running. Closing message on first install: the address, how to set `WALLISERVER_ADDRESS` for panels, `sudo cat /etc/walliserver/walliserver.env`. Never the password.
- [x] **prerm/postrm:** stop on remove; on purge delete `/etc/walliserver`, `/var/lib/walliserver` and the user.
- [x] **`test-package.sh <old.deb> <new.deb>`** refuses to run unless `CI=true`, because it purges. It checks:
  - Installed: active, enabled, `/setup/` and the firmware manifest answer on `127.0.0.1:5080`, nothing listens on other addresses, the server doesn't run as root, `dev-admin-key-change-me` gets 401, the generated password gets 200, a new device's `board.png` is a PNG. The password isn't in the installer's output, and the env file isn't readable by other users.
  - Address `0.0.0.0`, port `80` and the password `'a b$c#d"e'` work after a restart. With the port line deleted, 5080 is back.
  - Port `abc`: the service ends up failed, not restarting.
  - Upgrade to the new version: env file unchanged, device still there, service running.
  - Remove: env file and data still there. Purge: both gone.
- [x] `shellcheck` on all scripts.

### Task 7: CI and releases

**Files:** modify `.github/workflows/ci.yml`; create `packaging/test-container.sh`.

- [x] `firmware` job: runs `stage-firmware.sh` and uploads the result as an artifact.
- [x] `package` job (needs `server` and `firmware`): builds both architectures and uploads them. Version: a tag `v1.2.3` gives `1.2.3`; everything else gives `0.0.0~ci<run number>`. It also builds a second, lower version as the "old" package for the upgrade test.
- [x] `package-test` job: `test-package.sh` on an amd64 and an arm64 Ubuntu runner.
- [x] `package-systems` job: `test-container.sh` in `debian:12`, `debian:13`, `ubuntu:22.04` and `ubuntu:24.04`: `apt install`, then start the server as `walliserver` with the unit's settings; `/setup/` and a `board.png` answer.
- [x] `release` job, only for tags matching `v<number>.<number>.<number>`, after all others: `contents: write` for this job only; creates the GitHub release with both `.deb` files. Add `tags: ['v*']` to the push trigger.
- [x] Check with `actionlint`. The jobs themselves are proven by the first pull request.

### Task 8: Documentation and the real panel

**Files:** modify `README.md`, `WallIServer/README.md`, `WallISetup/README.md`, `docs/firmware-design.md`.

- [x] Root README: install the `.deb`, set the address, open the pages through the tunnel, install the firmware, add a panel.
- [x] `WallIServer/README.md`: the env file, moving an existing `data` folder (stop the service, copy to `/var/lib/walliserver`, `chown -R walliserver:walliserver`), what remove and purge do, building the package, firmware for a development checkout, that changing the address or port doesn't update panels, `dialout` for a browser on Linux.
- [x] `WallISetup/README.md` and `firmware-design.md`: flashing from the browser is available; no longer "optional later".
- [x] On a real panel (2026-12-29): installed firmware 0.4.0 over 0.4.0 from the Setup page; the panel then got its picture from the server with its token and settings.
- [ ] Not tested on hardware: the cable pulled during writing (skipped by the user; covered by unit tests with a simulated port), a panel that never had our firmware, FLASH + RST when the automatic reset fails.
- [ ] The `.deb` on a real Linux machine with a panel updating from it.
- [x] All .NET and JS tests, and the firmware's native tests.
