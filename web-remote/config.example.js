// Copy this file to config.js and edit. config.js is gitignored.
// Browser holds these creds in source — LAN-only deployment only.

window.MPC3_CONFIG = {
  // MQTT-over-WebSocket URL. Mosquitto HA add-on default WS port is 1884.
  // Use wss:// + 8884 if you put the page behind TLS.
  brokerUrl: "ws://ha.local:1884/",

  // MQTT credentials. The bridge's user works fine here.
  username: "mpc3-living-room",
  password: "REPLACE_ME",

  // Base topic. The bridge publishes/subscribes under <base>/<deviceId>/...
  // Discovery configs in the broker today use "mpc3/mpc3-living-room".
  baseTopic: "mpc3/mpc3-living-room",

  // Friendly labels for the 10 numbered buttons. Shown under the number.
  // Match the HA automations: btn01-04 are the source selectors today;
  // btn05-10 are unwired (labels still display for orientation).
  buttonLabels: {
    btn01: "AppleTV",
    btn02: "TiVo",
    btn03: "Xbox",
    btn04: "Switch",
    btn05: "",
    btn06: "",
    btn07: "",
    btn08: "",
    btn09: "",
    btn10: "",
  },

  // Optional: a short press-release window so HA's MQTT device trigger
  // (which only fires on the "pressed" payload) gets a clean edge.
  pressHoldMs: 80,
};
