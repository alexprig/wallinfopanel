# WallIServer

Update server and setup page for the WallInfoPanel ESP8266 e-paper panel (792 × 272, 4 grey levels).

- **Device endpoint** `GET /api/panel/{deviceId}`: draws the device's board and serves it as `gray2` (full image, the changed regions, or 304) plus parameter headers (`X-Interval`, a one-time `X-Next-Interval`, `X-Low-Batt-mV`, `X-Url`).
- **Admin API** `/api/devices`, `/api/pictures`, `/api/parameters`: manage devices, their boards (texts, parameters, pictures and widgets) and the picture library, with PNG previews. Needs `X-Api-Key`.
- **Widgets**: blocks on a board: `weather`, `calendar` (today's and the next days' events of shared iCal links) and `signal` (a numeric parameter as signal strength). [Short manuals](../README.md#widgets). [Weather data by Open-Meteo.com](https://open-meteo.com/) (free for non-commercial use); the coordinates of the chosen places, rounded to about 1 km, and the text of a place search are sent there. A calendar link can give access to a private calendar: it is kept in the board and never logged.
- **Setup page** `/setup/`: installs the firmware on a panel and configures it over USB with Web Serial. Needs no admin key.
- **Admin page** `/admin/`: device list with status (last seen, battery, Wi-Fi signal, firmware, last error), editable settings, add device, new token, delete, a preview of each board and the board editor. Asks for the admin key once per browser tab.
- **Server info** `GET /api/server-info`: the server's private LAN IPv4 addresses and port, and whether only its own machine can connect (public; used by the setup page to suggest the update URL).

The contract is [`../docs/protocol.md`](../docs/protocol.md) (image format §1, device endpoint §2, serial protocol §3, error names §4, admin API §5).

## Requirements

- .NET SDK 10 (`global.json` pins 10.0.403 with `latestFeature` roll-forward)
- Images are processed with SkiaSharp. Native assets for macOS/Windows come with `SkiaSharp`; Linux (x64/arm64, including Raspberry Pi OS 64-bit) uses `SkiaSharp.NativeAssets.Linux.NoDependencies`.

## Run

```sh
cd src/WallIServer
dotnet run                 # Development: admin key "dev-admin-key-change-me", listens on http://0.0.0.0:5080
```

Production-style run (or install the [Debian package](#installed-server)):

```sh
dotnet publish src/WallIServer -c Release -o out
cd out && WallIServer__AdminApiKey='a-long-random-secret' ./WallIServer   # it looks for its pages in the current folder
```

Then open `http://localhost:5080/setup/`. The panel reaches the server through its LAN address, e.g. `http://192.168.1.10:5080/api/panel/livingroom`, so allow port 5080 through the firewall.

## Installed server

The Debian package ([installation](../README.md#installation)) runs the server as the service `walliserver`, under its own user.

| What | Where |
|------|-------|
| Settings | `/etc/walliserver/walliserver.env` |
| Devices, boards, pictures | `/var/lib/walliserver` |
| Program | `/usr/lib/walliserver` |
| Log | `journalctl -u walliserver` |

| Setting | Default | Meaning |
|---------|---------|---------|
| `WALLISERVER_ADDRESS` | `127.0.0.1` | IP address to listen on. `127.0.0.1` = this machine only, so panels can't connect. `0.0.0.0` = all networks |
| `WALLISERVER_PORT` | `5080` | Port. Ports below 1024 work too |
| `WallIServer__AdminApiKey` | random | Admin password (the admin key), at least 8 characters, plain ASCII, no space at the start or end. Use single quotes around spaces or special characters, double quotes if it contains an apostrophe. Without this line the server doesn't start |

After a change: `sudo systemctl restart walliserver`. With a wrong address or port the server doesn't start; the log says why.

- **Panels keep the address and port they were set up with.** After changing them, set the panels up again, or give them the new URL first (`pendingUrl`, below).
- **A single LAN address** instead of `0.0.0.0`: the SSH tunnel must lead to it too, `ssh -L 5080:<address>:<port> user@server`. The setup page shows the command when you open it through that address.
- **Firewall:** the package doesn't change it. Open the port if you use one.
- **Upgrade:** install the new `.deb`. Settings and data stay.
- **`apt remove`** keeps settings and data. **`apt purge` deletes both**, with all devices, boards and pictures.
- **Move data from a development checkout:** stop the service, copy the content of `src/WallIServer/data` to `/var/lib/walliserver`, run `sudo chown -R walliserver:walliserver /var/lib/walliserver`, and start it again.

## Configuration

`appsettings.json`, section `WallIServer` (override with environment variables such as `WallIServer__AdminApiKey`):

| Key | Default | Meaning |
|-----|---------|---------|
| `AdminApiKey` | — (**required**, at least 8 chars; the app refuses to start without it) | Value of the `X-Api-Key` header for the admin API. A dev value is only in `appsettings.Development.json` |
| `DataDirectory` | `./data` | Storage root, relative to the content root (`src/WallIServer` with `dotnet run`) |
| `MaxVersionsPerDevice` | `8` | Image versions kept per device for region updates |
| `RegionMaxRatio` | `0.6` | Regions are sent only if together they are `≤ ratio · 53856` bytes. Fast updates ignore it |

The listen address is `Kestrel:Endpoints:Http:Url` (`http://0.0.0.0:5080`). Override it with `Kestrel__Endpoints__Http__Url=http://0.0.0.0:8080`. It needs a port, and the host must be an IP address, `localhost` or `*`; the server refuses anything else, which Kestrel would take for "all networks".

### Storage layout

```
data/devices/{id}/device.json          settings, telemetry, SHA-256 hash of the token, current ETag, version list
data/devices/{id}/board.json           what the device shows
data/devices/{id}/history/{day}.jsonl  what the panel reported with each request, 30 days
data/devices/{id}/versions/{etag}.g2   last N gray2 bodies (53,856 B each), oldest pruned
data/pictures/{id}.png, {id}.json      picture library, shared by all devices
data/widgets/{type}.json               shared settings of a widget
data/widgets/weather/{lat}_{lon}.json  last weather of a place
data/widgets/calendar/{hash}.json     last events of a calendar link
```

Every write goes to a temp file first and is then renamed into place. Requests for the same device are serialised by a per-device lock. Back up the `data` folder to keep devices, boards and pictures.

## Register a device and set up its board

```sh
B=http://localhost:5080
K='X-Api-Key: dev-admin-key-change-me'

# 1. Create the device. The token appears only in this response.
curl -s -X POST $B/api/devices -H "$K" -H 'Content-Type: application/json' \
  -d '{"id":"livingroom","name":"Living room","intervalSeconds":900,"nightStart":"23:00","nightEnd":"06:00","timeZone":"Europe/Berlin","lowBattMv":3300}'
# → 201 {"device":{...},"token":"GJWPObuPv76..."}

# 2. Add a picture to the library
curl -s -X POST $B/api/pictures -H "$K" -F file=@photo.jpg
# → 201 {"id":"0123456789abcdef","name":"photo.jpg","width":1600,"height":1067,...}

# 3. Save the board: a text with parameters and the picture (all fields: protocol.md §5.2)
curl -s -X PUT $B/api/devices/livingroom/board -H "$K" -H 'Content-Type: application/json' -d '{"components":[
  {"type":"text","x":16,"y":16,"w":360,"h":80,"text":"Updated at {time}","size":36},
  {"type":"image","x":400,"y":0,"w":392,"h":272,"pictureId":"0123456789abcdef","fit":"cover"}]}'

# 4. Look at what the panel will show
curl -s -H "$K" -o preview.png $B/api/devices/livingroom/board.png

# Other admin calls
curl -s -H "$K" $B/api/devices                          # list with telemetry
curl -s -H "$K" $B/api/devices/livingroom               # one device
curl -s -X PUT $B/api/devices/livingroom -H "$K" -H 'Content-Type: application/json' -d '{"intervalSeconds":1800}'
curl -s -X POST -H "$K" $B/api/devices/livingroom/token # rotate the token (old one stops working)
curl -s -X DELETE -H "$K" $B/api/devices/livingroom     # 204
```

`PUT` is a partial update: omitted fields stay as they are, and `""` clears `nightStart`/`nightEnd`/`pendingUrl`. Validation errors come back as `400` ProblemDetails with an `errors` object. Rules: `id` `^[a-z0-9-]{1,32}$`, `intervalSeconds` 180–86400, `lowBattMv` 2800–4200, `maxFastRefreshes` 1–50 (0 = use the panel's setting), `nightStart`/`nightEnd` `HH:mm` and set together, `timeZone` an IANA id known to the OS (at most 64 characters, default `UTC`), `name` 1–64 characters without control characters.

**Next update sooner or later, once:** `PUT` `{"nextIntervalSeconds":180}`. The panel gets it at its next update and uses it for one sleep; `0` cancels it.

**Moving a device to another URL:** set `pendingUrl` (`http://…`, ≤ 160 chars, no spaces or non-ASCII characters) with `PUT`. The server then sends it as `X-Url` on every update, until a request arrives at exactly that URL on this server, or until you clear it with `"pendingUrl":""`.

### Simulate the panel

```sh
TOKEN=...   # from step 1
curl -s -D - -o img.g2 -H "Authorization: Bearer $TOKEN" \
  -H 'X-Fw: 0.1.0' -H 'X-Batt-mV: 3950' -H 'X-Rssi: -58' -H 'X-Boot: init' -H 'X-Fast-Count: 0' -A 'WallISetup/0.1.0' \
  $B/api/panel/livingroom
# 200, ETag, X-Format: gray2, X-Interval, X-Low-Batt-mV, Content-Length: 53856

curl -s -D - -o /dev/null -H "Authorization: Bearer $TOKEN" -H 'If-None-Match: "e29dfc7910449de3"' $B/api/panel/livingroom
# 304 if that is still current; 200 + X-Regions/X-Base + a short body if it is an older stored version
```

## Set up a panel (setup page)

1. Slide the panel's setup switch to **SETUP** and plug it into USB.
2. Open **`http://localhost:5080/setup/`** in Chrome or Edge on a desktop. Web Serial needs a secure context: `localhost` or HTTPS. On a plain-HTTP LAN address the page shows the SSH command that makes it available on `localhost`.
3. **New panel, or new firmware:** click **Install firmware** and pick "USB-SERIAL CH340". It takes about a minute, then the page connects by itself; continue with step 5. The settings on the panel stay. If the panel doesn't enter flashing mode, hold **FLASH**, press **RST**, release **FLASH** and try again.
4. Click **Connect** and pick "USB-SERIAL CH340". The page waits for the panel's `ready` event, then reads `info` and `get`.
5. Fill in the fields. **Scan Wi-Fi** fills the SSID list. Under **Server**, enter **Address** (defaults to this server's LAN IP), **Port** (defaults to this server's, or the one in the page's address) and **Device ID**; the page shows the resulting `http://<address>:<port>/api/panel/<id>` and saves it. Paste the token from the admin page (**Add device** / **New token**). Fields showing "unchanged" (Wi-Fi password, token) keep their stored value unless you type something.
6. Click **Save**. Then **Test Wi-Fi** / **Test update** if you like. Tests use the *saved* settings.
7. Slide the switch back to **RUN**. The panel restarts and reports the result on its LED.

**R&D** (firmware 0.5.0 or newer) tries what the panel can do: update one region or the whole screen with different refresh methods, on test pictures. Start with **Draw base picture**. The next normal update brings the real picture back.

The log console shows the raw serial lines. Secrets are masked in the log.

**Browser on Linux:** your user needs access to serial ports, on Debian and Ubuntu with `sudo usermod -aG dialout $USER` and a new login.

## Manage devices (admin page)

Open **`http://localhost:5080/admin/`** and enter the admin key (`WallIServer:AdminApiKey`). It is kept in `sessionStorage` for that tab only.

- **+ Add device**: id, name, interval, night pause, time zone, low-battery level. Its board starts with a sample dashboard picture. The token is shown once, with a copy button.
- Each card shows the status from the panel's last contact and refreshes every 30 s. "Last seen" turns red after 3 missed intervals.
- "Last refresh" says whether the panel redraws fast or fully, and why. **Fast refreshes before a full one** overrides the panel's own setting; blank uses it.
- **New token** invalidates the old one immediately; **Delete** asks you to type the device id.

### Board editor

**Edit board** on a device card opens the editor. The server draws the preview, so it is exactly what the panel will show.

- **Add** (left): click a text, box, parameter, [widget](../README.md#widgets) or picture to put it in the middle, or drag it onto the board. An image file dropped on the board is uploaded and placed.
- **Board** (middle): drag to move, drag the handles to resize. Arrow keys move by 1 px, with Shift by 8. Delete removes. The list below shows what lies on top; use it to reach something that is covered.
- **Settings** (right): text with parameters such as `{date:dddd}`, size, alignment, colours and **Smooth edges** (nicer, but the panel flashes when that text changes; off for parameters added from the list); for pictures fit, rotation, dithering and **Fill the panel**; for widgets their own settings and **Dither instead of grey** (no flashing).
- **Save** (⌘S / Ctrl+S) stores the board; the panel shows it after its next update. **Undo** and **Redo** go back up to 100 steps.

Pictures are shared by all devices. ✕ on a picture deletes it from the library, unless a board uses it.

## Development

```sh
dotnet build            # warnings are errors
dotnet test             # xUnit v3 on Microsoft.Testing.Platform (see global.json)
node --test tests/js/   # page logic: URL builder, board editor
```

- **Firmware on the setup page** of a checkout: run `pio run` in `WallISetup/`, then `packaging/stage-firmware.sh WallISetup/.pio/build/nodemcuv2/firmware.bin WallIServer/src/WallIServer/wwwroot/firmware` in the repository root. Without it the page says that there is no firmware.
- **Debian package:** `packaging/build-deb.sh arm64 0.4.0 <firmware folder>` on a machine with `dpkg-deb`. CI builds and tests both architectures for every pull request; pushing a tag such as `v0.4.0` publishes them as a GitHub release.
- In Development the OpenAPI document is at `/openapi/v1.json`.
- `WallIServer.http` has sample requests for the VS Code REST Client and Rider/Visual Studio.

Project layout:

```
src/WallIServer/
  Boards/      board model, validation, parameters, renderer, embedded font
  Imaging/     gray2 packing, Floyd–Steinberg quantiser, picture decoding, regions, PNG preview, ETag
  Storage/     file-based device and picture stores (atomic writes, per-device locks)
  Scheduling/  night pause and one-time interval
  Security/    token hashing, constant-time compares, admin key filter
  Endpoints/   device endpoint and admin API
  wwwroot/setup/  setup page (plain HTML/CSS/JS, Web Serial)
  wwwroot/admin/  admin page (device list, settings) and board editor
  wwwroot/js/  pure page logic, also loaded by node --test
  wwwroot/lib/ esptool-js, for installing the firmware
tests/WallIServer.Tests/
tests/js/
```
