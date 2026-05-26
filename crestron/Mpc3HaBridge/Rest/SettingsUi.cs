namespace Mpc3HaBridge.Rest
{
    // Static HTML/CSS/JS for the settings page. Inlined as a constant so we
    // don't have to ship a separate file alongside the .lpz - one .lpz is the
    // whole deliverable.
    //
    // The page talks to its own host via fetch() against routes the RestApi
    // exposes (/settings GET+POST, /restart POST). Reload after a save: the
    // user must hit "Restart Now" or wait for a manual progreset for changes
    // to the MQTT/REST plumbing to take effect.
    internal static class SettingsUi
    {
        public const string Html = @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8""/>
<meta name=""viewport"" content=""width=device-width,initial-scale=1""/>
<title>MPC3 HA Bridge - Settings</title>
<style>
* { box-sizing: border-box; }
body { font: 14px/1.45 -apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif; margin: 0; background: #f3f4f6; color: #111827; }
.wrap { max-width: 720px; margin: 0 auto; padding: 24px 16px 80px; }
h1 { margin: 0 0 4px; font-size: 22px; }
.subtitle { color: #6b7280; margin-bottom: 24px; font-size: 13px; }
fieldset { background: #fff; border: 1px solid #e5e7eb; border-radius: 8px; padding: 16px 20px; margin: 0 0 16px; }
legend { padding: 0 8px; font-weight: 600; color: #1f2937; }
.row { display: flex; align-items: center; gap: 12px; margin: 10px 0; }
.row label { flex: 0 0 180px; color: #374151; font-weight: 500; }
.row input[type=text], .row input[type=password], .row input[type=number] {
  flex: 1; padding: 6px 10px; border: 1px solid #d1d5db; border-radius: 6px; font: inherit;
  min-width: 0;
}
.row input[type=checkbox] { width: 18px; height: 18px; }
.hint { color: #6b7280; font-size: 12px; margin: -4px 0 6px 192px; }
.actions { display: flex; gap: 12px; margin-top: 24px; }
button { font: inherit; padding: 8px 16px; border-radius: 6px; border: 1px solid #d1d5db; background: #fff; cursor: pointer; }
button:hover { background: #f9fafb; }
button.primary { background: #2563eb; color: #fff; border-color: #2563eb; }
button.primary:hover { background: #1d4ed8; }
button.danger { background: #dc2626; color: #fff; border-color: #dc2626; }
button.danger:hover { background: #b91c1c; }
.banner { padding: 10px 14px; border-radius: 6px; margin: 0 0 16px; display: none; }
.banner.show { display: block; }
.banner.ok    { background: #ecfdf5; color: #065f46; border: 1px solid #a7f3d0; }
.banner.warn  { background: #fffbeb; color: #92400e; border: 1px solid #fde68a; }
.banner.err   { background: #fef2f2; color: #991b1b; border: 1px solid #fecaca; }
.status-line { font-size: 13px; color: #6b7280; margin-top: 16px; text-align: center; }
.live { display: grid; grid-template-columns: 1fr 1fr; gap: 8px 16px; }
.live > div { display: flex; justify-content: space-between; padding: 4px 0; }
.live > div span:first-child { color: #6b7280; }
.led-grid { display: grid; grid-template-columns: repeat(auto-fill,minmax(110px,1fr)); gap: 6px; }
.led-btn { padding: 6px; border: 1px solid #d1d5db; border-radius: 6px; background: #fff; font-size: 12px; cursor: pointer; text-align: center; }
.led-btn.on { background: #fef3c7; border-color: #f59e0b; color: #92400e; }
</style>
</head>
<body>
<div class=""wrap"">
  <h1>MPC3 HA Bridge</h1>
  <div class=""subtitle"" id=""subtitle"">Loading...</div>

  <div id=""banner"" class=""banner""></div>

  <fieldset>
    <legend>Live state</legend>
    <div class=""live"">
      <div><span>Volume</span><span id=""liveVolume"">-</span></div>
      <div><span>Muted</span><span id=""liveMute"">-</span></div>
    </div>
    <div style=""margin-top:12px"">
      <div style=""margin-bottom:6px;color:#6b7280;font-size:12px"">LEDs (click to toggle)</div>
      <div class=""led-grid"" id=""ledGrid""></div>
    </div>
  </fieldset>

  <form id=""form"">
    <fieldset>
      <legend>Device</legend>
      <div class=""row""><label for=""DeviceId"">Device ID</label>
        <input type=""text"" id=""DeviceId"" /></div>
      <div class=""hint"">Used as MQTT topic prefix and HA unique_id. Don't rename after first install.</div>
      <div class=""row""><label for=""FriendlyName"">Friendly name</label>
        <input type=""text"" id=""FriendlyName"" /></div>
    </fieldset>

    <fieldset>
      <legend>MQTT</legend>
      <div class=""row""><label for=""Mqtt_Enabled"">Enabled</label>
        <input type=""checkbox"" id=""Mqtt_Enabled"" /></div>
      <div class=""row""><label for=""Mqtt_Host"">Broker host</label>
        <input type=""text"" id=""Mqtt_Host"" placeholder=""192.168.1.10""/></div>
      <div class=""row""><label for=""Mqtt_Port"">Port</label>
        <input type=""number"" id=""Mqtt_Port"" min=""1"" max=""65535""/></div>
      <div class=""row""><label for=""Mqtt_Username"">Username</label>
        <input type=""text"" id=""Mqtt_Username"" autocomplete=""off""/></div>
      <div class=""row""><label for=""Mqtt_Password"">Password</label>
        <input type=""password"" id=""Mqtt_Password"" autocomplete=""new-password""
               placeholder=""(leave blank to keep current)""/></div>
      <div class=""row""><label for=""Mqtt_BaseTopic"">Base topic</label>
        <input type=""text"" id=""Mqtt_BaseTopic""/></div>
      <div class=""row""><label for=""Mqtt_DiscoveryPrefix"">HA discovery prefix</label>
        <input type=""text"" id=""Mqtt_DiscoveryPrefix""/></div>
      <div class=""row""><label for=""Mqtt_KeepAliveSeconds"">Keep-alive (s)</label>
        <input type=""number"" id=""Mqtt_KeepAliveSeconds"" min=""5"" max=""3600""/></div>
    </fieldset>

    <fieldset>
      <legend>REST</legend>
      <div class=""row""><label for=""Rest_Enabled"">Enabled</label>
        <input type=""checkbox"" id=""Rest_Enabled"" /></div>
      <div class=""row""><label for=""Rest_RoutePrefix"">Route prefix</label>
        <input type=""text"" id=""Rest_RoutePrefix""/></div>
      <div class=""hint"">Served at /cws/&lt;prefix&gt;/ - changing this changes this page's URL too.</div>
    </fieldset>

    <fieldset>
      <legend>Volume</legend>
      <div class=""row""><label for=""Volume_DefaultLevel"">Startup level (%)</label>
        <input type=""number"" id=""Volume_DefaultLevel"" min=""0"" max=""100""/></div>
    </fieldset>

    <div class=""actions"">
      <button type=""submit"" class=""primary"" id=""saveBtn"">Save</button>
      <button type=""button"" class=""danger""  id=""restartBtn"">Restart program</button>
      <button type=""button"" id=""reloadBtn"">Reload current</button>
    </div>
  </form>

  <div class=""status-line"" id=""statusLine""></div>
</div>

<script>
'use strict';
// Same-origin REST - this page is served by the bridge itself, so '.' resolves
// to the parent route (e.g. /cws/api/ when served at /cws/api/ui).
const API = '.';

function $(id) { return document.getElementById(id); }

function banner(kind, msg) {
  const b = $('banner');
  b.className = 'banner show ' + kind;
  b.textContent = msg;
}
function clearBanner() { $('banner').className = 'banner'; }

async function getJson(path) {
  const r = await fetch(API + path);
  if (!r.ok) throw new Error(path + ' -> ' + r.status);
  return r.json();
}
async function postJson(path, body) {
  const r = await fetch(API + path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body || {})
  });
  if (!r.ok) {
    let text;
    try { text = await r.text(); } catch (e) { text = r.status; }
    throw new Error(path + ' -> ' + text);
  }
  return r.json();
}

function fillForm(s) {
  $('DeviceId').value             = s.DeviceId || '';
  $('FriendlyName').value         = s.FriendlyName || '';
  $('Mqtt_Enabled').checked       = !!(s.Mqtt && s.Mqtt.Enabled);
  $('Mqtt_Host').value            = (s.Mqtt && s.Mqtt.Host) || '';
  $('Mqtt_Port').value            = (s.Mqtt && s.Mqtt.Port) || 1883;
  $('Mqtt_Username').value        = (s.Mqtt && s.Mqtt.Username) || '';
  // Password intentionally not echoed back; server returns '' to avoid leak.
  $('Mqtt_Password').value        = '';
  $('Mqtt_BaseTopic').value       = (s.Mqtt && s.Mqtt.BaseTopic) || 'mpc3';
  $('Mqtt_DiscoveryPrefix').value = (s.Mqtt && s.Mqtt.DiscoveryPrefix) || 'homeassistant';
  $('Mqtt_KeepAliveSeconds').value= (s.Mqtt && s.Mqtt.KeepAliveSeconds) || 30;
  $('Rest_Enabled').checked       = !!(s.Rest && s.Rest.Enabled);
  $('Rest_RoutePrefix').value     = (s.Rest && s.Rest.RoutePrefix) || 'api';
  $('Volume_DefaultLevel').value  = (s.Volume && s.Volume.DefaultLevel) || 50;
  $('subtitle').textContent = (s.FriendlyName || 'MPC3') + ' - ' + (s.DeviceId || '');
}

function readForm() {
  const out = {
    DeviceId: $('DeviceId').value.trim(),
    FriendlyName: $('FriendlyName').value.trim(),
    Mqtt: {
      Enabled: $('Mqtt_Enabled').checked,
      Host: $('Mqtt_Host').value.trim(),
      Port: parseInt($('Mqtt_Port').value, 10) || 1883,
      Username: $('Mqtt_Username').value,
      // empty password -> server keeps existing
      Password: $('Mqtt_Password').value,
      BaseTopic: $('Mqtt_BaseTopic').value.trim() || 'mpc3',
      DiscoveryPrefix: $('Mqtt_DiscoveryPrefix').value.trim() || 'homeassistant',
      KeepAliveSeconds: parseInt($('Mqtt_KeepAliveSeconds').value, 10) || 30
    },
    Rest: {
      Enabled: $('Rest_Enabled').checked,
      RoutePrefix: $('Rest_RoutePrefix').value.trim() || 'api'
    },
    Volume: {
      DefaultLevel: parseInt($('Volume_DefaultLevel').value, 10) || 50
    }
  };
  return out;
}

function renderLive(snap) {
  $('liveVolume').textContent = snap.volume + '%';
  $('liveMute').textContent = snap.muted ? 'Yes' : 'No';
  const grid = $('ledGrid');
  grid.innerHTML = '';
  const order = ['power','mute'];
  for (let i=1;i<=10;i++) order.push(i<10?'btn0'+i:'btn'+i);
  for (const name of order) {
    const on = !!snap.leds[name];
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'led-btn' + (on?' on':'');
    btn.textContent = name + (on ? ' on' : '');
    btn.onclick = async () => {
      try {
        await postJson('/led/' + name, { on: !on });
        await refreshLive();
      } catch (e) {
        banner('err', 'LED toggle failed: ' + e.message);
      }
    };
    grid.appendChild(btn);
  }
}

async function refreshLive() {
  try {
    const snap = await getJson('/state');
    renderLive(snap);
  } catch (e) {
    $('liveVolume').textContent = '?';
    $('liveMute').textContent = '?';
  }
}

async function loadSettings() {
  clearBanner();
  try {
    const s = await getJson('/settings');
    fillForm(s);
    $('statusLine').textContent = 'Settings loaded from /user/appsettings.json';
  } catch (e) {
    banner('err', 'Could not load settings: ' + e.message);
  }
}

$('form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  clearBanner();
  const body = readForm();
  try {
    await postJson('/settings', body);
    banner('ok', 'Saved. Click ""Restart program"" to apply MQTT / REST changes.');
  } catch (e) {
    banner('err', 'Save failed: ' + e.message);
  }
});

$('restartBtn').addEventListener('click', async () => {
  if (!confirm('Restart the program slot now? The bridge will be offline for ~5 seconds.')) return;
  clearBanner();
  try {
    await postJson('/restart', {});
    banner('warn', 'Restart requested. This page will be unreachable briefly - reload in ~10s.');
  } catch (e) {
    banner('err', 'Restart failed: ' + e.message);
  }
});

$('reloadBtn').addEventListener('click', loadSettings);

loadSettings();
refreshLive();
setInterval(refreshLive, 3000);
</script>
</body>
</html>";
    }
}
