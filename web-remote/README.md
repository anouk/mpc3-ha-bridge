# mpc3-ha-bridge / web-remote

A read-mirror + soft-remote for the **MPC3 Living Room** panel.

Static HTML page that talks to Mosquitto over WebSockets. It shows the panel's
**LED state** (Power, Mute, Btn1–10) and **volume bargraph** live, and lets
you press any button from the browser. Button clicks publish synthetic
press/release events on the bridge's normal MQTT topics, so the existing HA
automations fire exactly as if the physical button had been pressed.

> Why this exists: the MPC3-302's slot-registration bug means physical button
> presses never reach the bridge (`OnButtonStateChange` is silent). The LEDs
> still work as outputs. This page closes the input gap without needing
> Crestron Toolbox, firmware upgrades, or a working bridge process — it
> talks to the broker directly. See
> [`memory/mpc3_slot_registration_bug.md`](../../../.claude/projects/C--Users-Miah-source-repos-mpc3-ha-bridge/memory/mpc3_slot_registration_bug.md).

## Files

| File | Purpose |
|---|---|
| `index.html` | Schematic mockup of the MPC3-302 (Power, Mute, 10 buttons, bargraph) |
| `style.css`  | Panel styling |
| `app.js`     | MQTT subscribe + publish, button → press/release pair |
| `config.example.js` | Template. **Copy to `config.js`** and edit. `config.js` is gitignored. |
| `.gitignore` | Keeps `config.js` (credentials) out of git |

## Setup

```sh
cp config.example.js config.js
# edit config.js: set password (and brokerUrl if not ha.local)
```

The page expects Mosquitto's WebSocket listener on port **1884** (the Home
Assistant Mosquitto add-on enables this by default — `1884/tcp: 1884` is in
the add-on's network map). If you put the page behind TLS, switch to
`wss://...:8884/`.

## Serving the page

Pick one — all just need to deliver three static files over HTTP.

### A0. Windows standalone (this workstation, app-mode window)

The fastest way to use it right now. A PowerShell launcher starts a local
HTTP server, then opens Edge in `--app` mode so it looks and feels like a
native window (no tabs, no address bar, own taskbar icon, isolated Edge
profile under `%LOCALAPPDATA%\MPC3WebRemote`).

```powershell
.\Start-WebRemote.ps1               # launch
.\Start-WebRemote.ps1 -InstallShortcut   # add Start Menu + Desktop shortcuts
.\Start-WebRemote.ps1 -NoLaunch     # server only, no Edge window
.\Start-WebRemote.ps1 -Port 9000    # different port
```

Close the Edge app window → the server stops automatically.

Requirements: Python 3 in PATH (used as the static file server) and
Microsoft Edge. Both are present on this box.

### A. Home Assistant's `/local/` (zero-extra-service)

```sh
ssh root@ha.local
mkdir -p /config/www/mpc3-remote
# copy index.html, style.css, app.js, config.js into that folder
```

Then open: `http://homeassistant.local:8123/local/mpc3-remote/`
(requires an HA login session — fine on devices already signed in to HA).

### B. systemd `python -m http.server` (no HA auth gate)

```sh
ssh root@ha.local
mkdir -p /share/mpc3-remote && cd /share/mpc3-remote
# copy files in
python3 -m http.server 8765 --bind 0.0.0.0
# (wrap in a systemd unit for persistence)
```

Open: `http://ha.local:8765/`

### C. Local file (dev only)

Open `index.html` directly from disk. MQTT.js will still connect to
`ws://ha.local:1884/` as long as your workstation is on the LAN. Some browsers
will block mixed-content WebSockets from `file://`; if that bites, use option A
or B.

## Topics

The page only touches topics under `cfg.baseTopic` (default
`mpc3/mpc3-living-room`):

| Direction | Topic | Notes |
|---|---|---|
| sub | `<base>/led/+/state` | ON / OFF, retained — mirrors physical LEDs |
| sub | `<base>/volume/state` | 0–100, retained |
| sub | `<base>/mute/state` | ON / OFF, retained |
| sub | `<base>/status` | online / offline (LWT). Shown in header; greyed UI when offline |
| pub | `<base>/button/<name>/event` | `pressed` then `released` (~80 ms apart). HA device triggers listen here. |
| pub | `<base>/volume/set` | 0–100, for the Vol– / Vol+ buttons |

`<name>` is one of: `power`, `mute`, `btn01` … `btn10`.

## Security notes

- The browser holds the broker username and password verbatim in `config.js`.
  Treat this page as **LAN-only**. Do not expose it to the public internet.
- If you need a more isolated identity than `mpc3-living-room`, add a
  dedicated user (e.g. `mpc3-web-remote`) to the Mosquitto add-on `logins:`
  list and use that in `config.js`. The broker doesn't enforce per-topic ACLs
  by default, so this is identity hygiene, not access control.
- The page's client ID is randomized (`mpc3-web-<rand>`), so it won't kick
  the bridge off the broker.

## Known limits

- "Live" LED mirroring depends on the bridge process being **online** —
  it's the bridge that publishes the LED state topics in response to HA
  pushing to `.../led/<name>/set`. When the bridge is offline (status: offline),
  the page shows the last retained state, dimmed, with an `offline` indicator.
  Button presses from the page still work because HA's device triggers
  subscribe directly to `<base>/button/<name>/event` — the bridge isn't in
  that path.
- The labels for Btn5–Btn10 are blank by default because those buttons are
  currently unmapped on the AVR. Edit `buttonLabels` in `config.js` once
  they're wired.
