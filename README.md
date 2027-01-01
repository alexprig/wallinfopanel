# WallInfoPanel

A battery-powered 5.79" 4-grey e-paper wall panel (Waveshare 792×272 + NodeMCU V3 / ESP8266). It pulls its picture and settings from a small .NET server over Wi-Fi.

![WallInfoPanel desk case showing a sample dashboard (Fusion render)](docs/images/device-dashboard.png)

| Folder | What |
|--------|------|
| [`WallISetup/`](WallISetup/) | ESP8266 firmware (C++, VS Code + PlatformIO). SETUP mode over USB, RUN mode with deep sleep |
| [`WallIServer/`](WallIServer/) | .NET 10 server: device API, admin API (boards of texts, parameters, pictures and widgets such as [Open-Meteo](https://open-meteo.com/) weather, which gets the place's coordinates rounded to about 1 km, and shared iCal calendars; drawn in 4 greys), the Web Serial **setup page** at `/setup/` (installs the firmware and configures the panel) and the **admin page** at `/admin/` (devices, status, settings, board editor) |
| [`packaging/`](packaging/) | Builds and tests the Debian package |
| [`docs/protocol.md`](docs/protocol.md) | **The contract** between both: gray2 format, regions, HTTP headers, serial setup protocol |
| [`docs/firmware-design.md`](docs/firmware-design.md) | Modes, setup switch, LED codes, memory plan |
| [`docs/hardware-spec.md`](docs/hardware-spec.md) | Components, feasibility, energy budget, battery choice, wiring |
| [`hw/`](hw/) | Photos of the hardware |
| [`3d-modeling/`](3d-modeling/) | 3D-printed desk case: Fusion model, print-ready STLs, print and assembly guide |
| [`samples/`](samples/) | Sample picture for the panel and the script that generates it |

## Installation

For Debian 12 and 13, Ubuntu 22.04 and 24.04, and 64-bit Raspberry Pi OS based on them.

1. Download the `.deb` for your machine from the [releases](https://github.com/alexprig/wallinfopanel/releases) (`arm64` for a Raspberry Pi, `amd64` for a PC) and install it:

   ```bash
   sudo apt install ./walliserver_*.deb
   ```

2. At first only the machine itself can reach the server. To let panels connect, set `WALLISERVER_ADDRESS=0.0.0.0` in `/etc/walliserver/walliserver.env`, then:

   ```bash
   sudo systemctl restart walliserver
   ```

3. The admin password is in the same file. You can change it there.
4. Browsers allow USB access only on `localhost`. When the server is another machine, run this on the computer the panel is plugged into, and keep it running:

   ```bash
   ssh -L 5080:localhost:5080 user@server
   ```

5. Open `http://localhost:5080/admin/`, click **Add device** and copy its token.
6. Turn the panel's setup switch **ON**, plug it in, and open `http://localhost:5080/setup/` in Chrome or Edge on a desktop. Click **Install firmware**.

   If the browser runs on Linux, first run `sudo usermod -aG dialout $USER` and log in again, or it can't open the port.
7. Enter Wi-Fi, server address, device ID and token, click **Save**, and turn the setup switch **OFF**. The panel shows a sample dashboard until you edit its board.

Settings, upgrades and removal: [WallIServer/README.md](WallIServer/README.md#installed-server).

**From source:**

```bash
cd WallIServer && dotnet run --project src/WallIServer          # server on http://0.0.0.0:5080, setup page /setup/
```

```bash
cd WallISetup && pio run -t upload                                 # flash the panel
```

## Board parameters

The panel reports facts about itself with every request. Put them in any text on a board; the editor lists them under **Parameters**.

| Parameter | Example |
|-----------|---------|
| `{board.name}` | `wallpanel-3fa2`, the name set on the setup page |
| `{board.battery}`, `{board.voltage}` | `70%`, `3.92 V`. The percentage is for a Li-ion cell |
| `{board.ip}`, `{board.wifi}`, `{board.signal}` | `192.168.1.42`, `Home`, `-61 dBm` |
| `{board.firmware}` | `0.3.0` |
| `{board.updated}` | `28.12. 22:03`, the last request |

- **Charts** of the last 24 hours, 7 or 30 days are on each device's card, and in the editor below the properties of a text with battery, voltage or signal.
- **`—`** means the panel hasn't reported it: no battery is wired, or its firmware is older than 0.3.0.
- The signal changes with almost every update, so a board that shows it is redrawn almost every time. That costs battery.

## Widgets

Widgets are ready-made blocks for a board.

| Widget | Shows |
|--------|-------|
| [Weather](#weather) | Current weather, details, the next 12 hours and a 4-day forecast for a place |
| [Calendar](#calendar) | Today's events with the next one highlighted, and the next days, from shared calendars |
| [Antenna signal strength](#antenna-signal-strength) | The Wi-Fi signal, or another number, as a Wi-Fi fan or 5 bars |

**To add one:** open the admin page at `/admin/`, click **Edit board** on a device, then click the widget under **Widgets** or drag it onto the board. Select it to change its settings on the right, and **Save**. The panel shows it after its next update. A board can hold several copies, each with its own settings.

The server fetches weather and calendars in the background, so the panel never waits for it.

**Dither instead of grey** (every widget) draws black and white dots in place of grey, so the panel doesn't flash when the widget changes. Useful for Weather, which is drawn in grey. Texts get hard edges.

### Weather

<img src="docs/images/widget-weather.png" width="312" alt="Weather widget with the current weather, details, a 12-hour chart and a 4-day forecast">

1. Click **⚙** next to **Weather** to set what all Weather widgets share: the default place, the units, and how often to update.
2. Select the widget on the board to give it another place, or to choose its parts.

| Setting | Of | What it does |
|---------|----|--------------|
| Default place | all | Used by every widget without its own place. Search by city name |
| Temperature, Wind, Pressure | all | Units: °C or °F; km/h, m/s, mph or kn; hPa, mmHg or inHg |
| Update every | all | 15 or 30 minutes, 1, 2, 3 or 4 hours. The widget, including its 12-hour chart, changes only then and at midnight |
| Place | this one | Another place than the default |
| Parts | this one | Now, Details, Next 12 hours, Forecast. They fill the box; the last ones are left out when it is too small |

- **"Choose a place":** neither the widget nor the shared settings have one.
- **"as of 14:30":** the weather couldn't be fetched lately. After 6 hours it says **"No data"**.
- The data comes from [Open-Meteo.com](https://open-meteo.com/), free for non-commercial use. It gets the place's coordinates, rounded to about 1 km.

### Calendar

<img src="docs/images/widget-calendar.png" width="280" alt="Calendar widget with a passed event, the highlighted next event, later events and the next days">

1. Get the calendar's link:
   - **Google, private calendar:** in Google Calendar on a computer, **Settings** → the calendar → **Integrate calendar** → **Secret address in iCal format**.
   - **Google, public calendar:** its normal link (`…?cid=…`) works too.
   - **Others:** the iCal address of the shared calendar. It starts with `https://` or `webcal://` and often ends in `.ics`.
2. Paste it under **Calendar links**. **+ Add link** adds more, up to 10; their events are shown together.

| Setting | What it does |
|---------|--------------|
| Calendar links | The calendars to show |
| Time format | 24 or 12 hours |
| Show the time until the next event | "in 2:18" in the highlighted row |
| Show passed events | Today's earlier events, where there is space left |
| Show the next days | Events of the next 14 days, where there is space left |
| Strike out passed events | A line through them |

- The panel also wakes shortly after an event starts or ends, and after midnight. In between, the time until the next event can lag by one update interval.
- Changes appear without flashing on a white or black background. After several of them the panel does a normal refresh to clear faint traces.
- **"1 calendar missing"** or **"No data":** a link can't be loaded. Select the widget; the reason is below the link.
- Changes in a calendar take up to 15 minutes to reach the server, or longer if the provider updates its iCal address slowly.
- Emoji, and scripts the font lacks such as Hebrew, are left out of titles.
- **Keep secret addresses secret:** anyone who has one can read the calendar. The server stores it with the board and never logs it.

### Antenna signal strength

<img src="docs/images/widget-signal.png" width="152" alt="Antenna signal strength widget as a Wi-Fi fan and as 5 bars">

| Setting | What it does |
|---------|--------------|
| Value | The parameter to show, such as `board.signal` or `board.battery` |
| Min value, Max value | Where the symbol is empty and where it is full. Both can be negative. Min above max turns the scale around |
| Type | Vertical: a Wi-Fi fan with 4 steps. Horizontal: 5 bars, like on a phone |
| Foreground, Background | Black and white change without flashing, greys only with **Dither instead of grey** |

- **A line through the symbol:** the panel hasn't reported this value.
- It is only redrawn when a step changes, so it costs less battery than the signal as text.
- Make it at least 32 px wide and high; below that, empty and filled parts look alike.
