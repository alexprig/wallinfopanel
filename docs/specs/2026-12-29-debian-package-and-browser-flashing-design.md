# Debian package and browser flashing: design

**Status:** approved on 2026-12-29, with the dashboard as the default picture and 127.0.0.1 as the default address. Items marked *(my call)* were filled in while designing.

**Why:** install WallIServer on a Linux machine without the .NET SDK, put the firmware on a new panel without PlatformIO, and see a picture on it right after setup instead of a white screen.

**Not included:** Docker, Fedora/Arch packages, an apt repository, 32-bit ARM, HTTPS in the server, updating panels over Wi-Fi, changes to the firmware or the panel protocol.

**It has failed if** an upgrade loses devices or boards, an installed server accepts a publicly known admin key, a package contains someone's data, or installing firmware on a configured panel erases its settings.

## What the user does

**Server:**

```bash
sudo apt install ./walliserver_0.4.0_amd64.deb
```

The service starts at once and after every boot. The installer prints the address, how to open the server to panels, and the command that shows the admin password.

**New panel:**

1. Turn the setup switch ON and plug the panel into the computer that runs the browser.
2. Open the Setup page in desktop Chrome or Edge, on `localhost`. If the server is another machine, first run `ssh -L 5080:localhost:5080 user@server`.
3. Click **Install firmware 0.4.0**, pick the CH340 port and confirm. A progress bar runs.
4. The panel restarts, and the page connects to it by itself. Continue with Wi-Fi and the server address as today.

## Approaches

**Package**

1. **`.deb` (picked).** One command to install, starts at boot, clean upgrades. Only for Debian and its relatives.
2. Docker image: suits a NAS, but without host networking the Setup page may suggest the container's address.
3. Archive with a script: any systemd distro, but install, upgrade and removal logic is ours to maintain.

**Flashing**

1. **`esptool-js` in the existing page (picked).** One connection flow, our own texts. Version 0.8.1 (Apache-2.0) has an ESP8266 target, and its `bundle.js` contains the ESP8266 flasher stub, so it needs no internet.
2. ESP Web Tools: ready-made button, but its own dialog and a second connection flow.
3. `esptool` on the server: the panel would have to be plugged into the server.

## Package

| Topic | Decision |
|---|---|
| Name, architectures | `walliserver`, `amd64` and `arm64` |
| Supported systems | Debian 12 and 13, Ubuntu 22.04 and 24.04, 64-bit Raspberry Pi OS on the same Debian versions *(my call)* |
| Contents | Self-contained publish in `/usr/lib/walliserver`, with the firmware in `wwwroot/firmware` |
| Dependencies | What .NET needs from the system: ICU, OpenSSL 3, `tzdata`, `ca-certificates`. Alternatives cover the different library names of the supported systems |
| Service | `walliserver.service`, own system user `walliserver`, restarts on failure, can write only to its data folder |
| Data | `/var/lib/walliserver`, mode 0750 |
| Settings | `/etc/walliserver/walliserver.env`: listen address, port and admin password (see below). Readable by root and the service only |
| Admin password | The existing admin key, there is no second secret. Random, at least 32 characters, created on first install only. Never printed to the install log; the installer shows `sudo cat /etc/walliserver/walliserver.env` |
| Upgrade | Keeps settings and data, restarts the service |
| `apt remove` / `apt purge` | Remove keeps settings and data. Purge deletes both, as Debian packages usually do *(my call)* |
| Firewall | Not touched. The README names the port to open |

### Settings file

```sh
# After a change: sudo systemctl restart walliserver

# Address to listen on. 127.0.0.1 = this machine only: panels can't reach the server.
# 0.0.0.0 = all networks. Set this, or one address of this machine, to connect panels.
WALLISERVER_ADDRESS=127.0.0.1
WALLISERVER_PORT=5080

# Admin password: what the admin page asks for ("admin key"). At least 8 characters.
WallIServer__AdminApiKey=<random, created at installation>
```

- **The default is 127.0.0.1**, so a fresh installation is not reachable from the network. The admin and Setup pages work on the machine itself and through the SSH tunnel. Before the first panel can update, the address must be changed; the installer's closing message and the README say so.
- **The Setup page warns** when the server listens only on 127.0.0.1, instead of suggesting a LAN address that wouldn't work *(my call)*. `/api/server-info` tells it.
- **Development keeps 0.0.0.0** from `appsettings.json` *(my call)*.
- **Address and port** are joined into the server's existing listen setting by the service definition, so the server needs no new setting.
- **The password** keeps the server's own setting name *(my call)*: the server reads it from the environment directly, and it never appears in the process list.
- **Ports below 1024**, such as 80, work too *(my call)*.
- **Changing the address or port** doesn't update panels: they keep the server URL they were set up with. The file and the README say so.
- **With one specific LAN address,** the SSH tunnel must point to that address: `ssh -L 5080:<address>:<port> user@server`. The command on the Setup page uses the address and port the page was opened with.
- **A wrong value** stops the service from starting; the reason is in `journalctl -u walliserver`. The server checks the address itself: Kestrel would take a mistyped one for "all networks" and a mistyped port for 80. Other failures are retried without limit, such as a network address that isn't there yet after a power cut.

## Server changes

- **No key in `appsettings.json`.** Then the server refuses to start without one, as the README already says. The development key stays only in `appsettings.Development.json`, with the value the README and `WallIServer.http` use.
- **`Properties/launchSettings.json`** makes `dotnet run` use Development. Without it `dotnet run` runs as Production and would stop working once the key is gone.
- **`data/` is excluded from publishing.** Today a publish copies its JSON files. The package also leaves out `appsettings.Development.json`.

## Default board

Today a new device has an empty board, so after setup the panel is plain white and looks broken.

- **A new device starts with a board** that holds one picture filling the panel (792 × 272). It is an ordinary board: change or replace it in the editor.
- **Picture:** `samples/dashboard.png`, 792 × 272. It shows what the panel can do; its time, weather and events are made up and don't update. `samples/moon_girl.png` was the alternative.
- **It ships inside the server**, so it is there in development too. Adding a device puts it in the picture library, where it is stored once however many devices use it.
- **Only when a device is added.** Existing devices never change, and a board saved empty stays empty.
- **If the picture can't be stored,** the device is still created, with an empty board, and the reason is logged.
- `protocol.md` says that a new device has an empty, white board; that text changes. What the panel and the server exchange doesn't.

## Firmware on the Setup page

- **Files:** `/firmware/walli-nodemcuv2.bin` and `/firmware/manifest.json` (`version`, `chip`, `size`, `sha256`). They are build output, ignored by git. Both are public, like the page itself.
- **Without them** (a development checkout) the button is hidden and a line says how to create them *(my call)*.
- **`esptool-js` 0.8.1** is copied into `wwwroot` with its licence and loaded only when the button is clicked.
- **The button** works with or without a connection. An open connection is closed first and its port reused.
- **Before writing:** the download must match `sha256`, the chip must be an ESP8266, and its flash must be 4 MB. Otherwise nothing is written.
- **Writing:** at offset 0, 115200 baud (faster failed on this board), image header unchanged, then verified. The chip is never fully erased: settings and the stored image are in the last 1 MB and stay.
- **Afterwards** the page resets the panel, reopens the same port without asking again, and connects. The first start can take much longer than a normal one (it formats the storage and draws the setup screen), so the page waits for up to 60 s *(my call)* and says so. It shows an error if the reported version isn't the installed one.

| Problem | What the page says |
|---|---|
| Panel doesn't enter flashing mode | Check that the setup switch is ON. Hold FLASH, press RST, release FLASH, try again |
| Port is in use | Close other serial programs |
| Cable unplugged or write failed | The panel has no working firmware now. Plug it in and install again; it can't be bricked this way |
| Page isn't on `localhost` or HTTPS | The `ssh -L` command with this server's address filled in, instead of the general note shown today |

While writing, the other buttons are disabled and leaving the page asks for confirmation.

## Building and releasing

- **CI:** the firmware job hands its binary to a new package job, which builds both `.deb` files with `dpkg-deb`. Every pull request gets them as artifacts.
- **Release:** pushing a tag such as `v0.4.0` attaches both files to a GitHub release. The tag sets the package version; the firmware keeps its own from `platformio.ini` *(my call)*. Builds without a tag get a version that sorts below the next release.

## Tests

- **Package, in CI on real amd64 and arm64 machines:** install, the service answers, the admin API rejects the old public key and accepts the generated one, a board preview renders. A changed address, port and password take effect after a restart. Reinstall keeps key and data; remove keeps them; purge deletes them. No `data` files or development settings inside.
- **Each supported system:** at least installs and starts in a container.
- **Default board:** a new device gets the picture, two devices share one copy, an existing device without a board stays white, a board saved empty stays empty.
- **Page logic:** manifest checks and error texts with `node --test`, like the other page logic.
- **By hand, on a real panel, before the first release:** a panel without our firmware, a configured panel that must keep its settings, and a cable pulled during writing.

## Documentation

Root README, `WallIServer/README.md`, `WallISetup/README.md` and `firmware-design.md` (which lists browser flashing as "optional later"): installing, the admin key, the SSH tunnel, moving an existing `data` folder to the new server, and serial port access when the browser itself runs on Linux (`dialout` group).

## Left to the builder

Script layout, service hardening details, exact dependency lists, page styling within the current look.
