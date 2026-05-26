# Deploying mpc3-ha-bridge to an MPC3-302

End-to-end recipe for getting `Mpc3HaBridge.cpz` running on a Crestron
MPC3-302 (or MPC3-301 — same touchscreen slot, same code). Tested
against firmware `MPC3-302 v1.8001.0296 (Dec 05 2024)`.

If you already have the .cpz (e.g. the one in this archive's
`prebuilt/` folder), skip to **[Deploy](#deploy)**.

## TL;DR

```powershell
# 1. Build (~5s on a warm DTE)
.\tools\Build-Cpz.ps1

# 2. Deploy (~10s upload + 15s startup)
$env:MPC_PASS = 'your-admin-password'
.\tools\Deploy-Cpz.ps1 -Target 192.168.1.150 -Slot 1

# 3. Open the settings UI
start https://192.168.1.150/cws/api/ui
```

`Build-Cpz.ps1` + `Deploy-Cpz.ps1` are the two halves. `Build-And-Deploy.ps1`
chains them for the inner dev loop.

## Prerequisites — build host

If you only deploy the prebuilt .cpz, skip this section.

| Component | Version | Why |
| --- | --- | --- |
| Visual Studio 2008 Professional + SP1 | 9.0.30729.1 | The SIMPL# Pro plugin only plugs into VS 2008 |
| .NET Compact Framework 3.5 SDK | 3.5.7283.00 | Reference assemblies the build links against |
| Crestron SIMPL# Pro VS plugin | 2.0.58.0 | Owns the post-build `.cpz` packaging step |

**You must build inside VS 2008 (or via its DTE COM automation, which
`Build-Cpz.ps1` does for you). Headless `msbuild` produces a `.dll` but
no `.cpz` because the plugin's MSBuild targets only register inside a
live IDE process. The `.dll` alone will not load on the processor.**

Confirm the plugin is registered:

1. Open `crestron\Mpc3HaBridge.sln` in VS 2008.
2. Right-click the project → Properties. There should be a tab labeled
   **SIMPL# Pro**. If not, rerun the SIMPL# Pro installer.

`Build-Cpz.ps1` will fail with a COM error if VS 2008 isn't installed or
the plugin didn't register.

## Prerequisites — deploy host

| Component | Why |
| --- | --- |
| PuTTY (plink.exe + pscp.exe) | SSH + SCP to the processor |
| Windows OpenSSH (`ssh-keyscan`) | Auto-trust the processor's host key |

PuTTY: install from putty.org and add `C:\Program Files\PuTTY` to PATH,
or let the script find it at the default location.

OpenSSH ships with Windows 10/11 by default. Verify with:

```powershell
ssh-keyscan -V
```

## Processor prerequisites

- **MPC3-302 or MPC3-301** reachable on the LAN.
- **Slot 1 free** (or substitute your slot via `-Slot N`).
- The processor's **admin SSH password** — used by the deploy script to
  scp the .cpz and run `progload`.

This bridge runs *as the processor's main program* (occupies a program
slot). If you already have something in slot 1 you want to keep, deploy
to a different slot.

## Build

```powershell
# From the repo root:
.\tools\Build-Cpz.ps1
```

Expected output:

```
Launching VS 2008 DTE...
Opening solution: ...\crestron\Mpc3HaBridge.sln
Building (Release)...
Build succeeded in 3.6s
Quitting DTE...

PRODUCED:  ...\crestron\Mpc3HaBridge\bin\Release\Mpc3HaBridge.cpz
Size:      2945.0 KB
Modified:  ...
```

If `WARNING: no .cpz produced` appears, open the .sln in VS 2008 by
hand and try **Build > Rebuild Solution**. The IDE will report what the
plugin choked on; common causes:

- The csproj's `<HintPath>` lines point at SDK paths that don't exist
  on this machine.
- The Crestron SDK has been upgraded since you cloned, and the bound
  assembly versions in the csproj are now wrong. Reinstall the SDK or
  let VS auto-fix the references.

## Deploy

```powershell
$env:MPC_PASS = 'your-admin-password'    # or pass -Password explicitly
.\tools\Deploy-Cpz.ps1 -Target 192.168.1.150 -Slot 1
```

What it does, in order:

1. **`ssh-keyscan`** the processor and compute its ECDSA host-key SHA-256
   fingerprint. This is passed to plink via `-hostkey` so plink never
   needs the cached PuTTY registry trust entry.
2. **`pscp`** uploads `Mpc3HaBridge.cpz` to `/Program01/`.
3. **`plink progload -P:01`** tells the processor to extract the .cpz
   and start the program.
4. Sleeps 15s, then reads the processor's `err` log and prints any of
   our `[mpc3] / [rest] / [ha] / [settings]` entries plus the
   **Program 1 Started** marker.

Expected tail:

```
  [settings] \SIMPL\app01\appsettings.json not found - using defaults
  [mpc3] initialized: 10 programmable buttons + Power + Mute + volume
  [ha] mqtt host empty - skipping
  [rest] registered at /cws/api/
  **Program 1 Started**

[deploy] done.
         UI:    https://192.168.1.150/cws/api/ui
         State: https://192.168.1.150/cws/api/state
```

## First-time configuration

The bridge boots with safe defaults — no MQTT (so HA discovery is off),
REST on `/cws/api/`, volume starts at 50%. Open
**`https://192.168.1.150/cws/api/ui`** in a browser:

1. The processor's web tier serves `/cws/*` behind HTTP Basic auth.
   Your browser will prompt for the same admin credentials you used to
   deploy. Most browsers cache this for the session.
2. The cert is self-signed by `MPC3-3-...crestron`. Accept the warning
   once (or import the cert into your trust store).
3. The UI shows live state and forms for every setting in
   `appsettings.json`.
4. Fill in your **MQTT broker host**, save, then click **Restart
   program**. After ~10s the bridge reconnects and HA's MQTT integration
   should discover all the entities.

Settings are persisted at `/SIMPL/app01/appsettings.json` on the
processor (NVRAM — survives reboots and reloads).

### Pre-stage settings via SFTP (optional)

If you want the bridge to come up pre-configured on first boot — useful
when rolling out to multiple processors — copy `appsettings.sample.json`
into the slot directory **before** the first `progload`:

```powershell
& pscp -batch -hostkey $hk -pw $env:MPC_PASS `
  .\crestron\Mpc3HaBridge\appsettings.sample.json `
  admin@192.168.1.150:/Program01/appsettings.json
```

Edit fields to taste (MQTT broker host, device id, friendly name) before
uploading. The bridge reads it on `InitializeSystem()`.

## Verify it works

```powershell
# Should return JSON, not a 500
curl -k -u admin:$env:MPC_PASS https://192.168.1.150/cws/api/state

# Press a button on the panel, then:
curl -k -u admin:$env:MPC_PASS https://192.168.1.150/cws/api/buttons
# → {"events":[{"name":"btn03","pressed":true,"at_utc":"..."},...]}
```

In the settings UI, click any LED button to toggle it — the physical
LED on the panel should light/extinguish immediately.

## Troubleshooting

### `https://192.168.1.150/cws/api/*` returns 500 / "The server encountered an error."

The bridge isn't actually loaded. WinCE's web server returns this
generic 500 for any unregistered `/cws/*` path. Check the program slot:

```powershell
.\tools\Deploy-Cpz.ps1 -Target ...        # redeploy
```

If `Program 1 Started` doesn't appear in the script's tail, ssh in and
read the full log: `plink admin@... err`. Look for an `App 1` Exception
near the load timestamp.

### "File or assembly name '\SIMPL\app01\Mpc3HaBridge.dll', or one of its dependencies, was not found."

The .cpz was built without the SIMPL# Pro plugin — only `msbuild` ran,
no plugin post-build packaging. Run `.\tools\Build-Cpz.ps1` (which uses
DTE). If you're already doing that and still see this, the plugin isn't
registered in VS 2008 — reinstall it.

### `progload` reports success but the program behaves like the old version

Crestron's `progload` sometimes refuses to extract over a partially
matching install. Force a clean extract:

```powershell
plink admin@... "progres -P:01"
plink admin@... "del \Program01\Mpc3HaBridge.dll"
plink admin@... "del \Program01\manifest.info"
plink admin@... "del \Program01\manifest.ser"
plink admin@... "del \Program01\ProgramInfo.config"
plink admin@... "progload -P:01"
```

(The deletes will silently fail while the program is running and the
dll is held open; the `progres` above unloads it first.)

### "PROGLOAD called while another program is starting...."

You issued `progload` too soon after the previous one. Wait ~15s and
retry. The script's `Start-Sleep 15` is usually enough, but a freshly
booted processor may need longer.

### Routes 200, UI loads, but HA doesn't discover anything

The bridge's MQTT side is off until you set a broker host. Open
`/cws/api/ui`, fill in the **MQTT > Broker host** field, save, click
**Restart program**. The bridge re-reads `appsettings.json` on restart
and publishes HA discovery topics under `homeassistant/`.

### Web auth keeps prompting

`/cws/*` is gated by the processor's WinCE web server's Basic auth. Use
the same admin credentials you used to deploy. If you need anonymous
access (e.g. for Home Assistant's REST integration), disable web auth on
the processor — but anyone on the LAN will then reach `/cws/api/*`.

```powershell
# DANGER: removes auth from the entire /cws tree
plink admin@... "webserver auth off"
```

Prefer keeping auth on and configuring HA's `rest_command` with
`username`/`password` — see the main [README.md](../README.md#rest-surface).

## What gets installed on the processor

After a successful deploy, `/Program01/` on the processor contains:

```
Mpc3HaBridge.dll                          our program assembly
Crestron.SimplSharpPro.DeviceSupport.dll  SDK runtime
SimplSharpPro.exe                         Crestron-side host
SimplSharpHelperInterface.dll
SimplSharpCWSHelperInterface.dll
SimplSharpCustomAttributesInterface.dll
SimplSharpNewtonsoft.dll
SimplSharpReflectionInterface.dll
SimplSharpSQLHelperInterface.dll
SimplSharpData.dat / .dat.der             SDK protection blob
ProgramInfo.config                        FriendlyName / EntryPoint metadata
manifest.info / manifest.ser              plugin-generated, hash table
SimplSharpPro.exe.config                  assembly binding redirects
appsettings.json                          our settings (if you pre-staged or edited via UI)
```

`progres -P:01` restarts the slot. `progreset -P:01` resets it (same as
restart but more aggressive). Both are safe — neither deletes the .cpz.

## Removing the bridge

```powershell
plink admin@... "progres -P:01"
plink admin@... "del \Program01\Mpc3HaBridge.dll"
plink admin@... "del \Program01\Mpc3HaBridge.cpz"
plink admin@... "progreset -P:01"
```

After `progreset`, the slot is empty and the next `progload` will fail
with "No LPZ/CPZ file exists in the program directory" — that's the
indicator that nothing's loaded.
