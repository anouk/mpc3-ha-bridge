using System;
using System.Text;
using Crestron.SimplSharp;
using Mpc3HaBridge.Config;
using Mpc3HaBridge.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Mpc3HaBridge.Mqtt
{
    // Owns the MQTT client and translates between DeviceState and Home
    // Assistant's MQTT discovery surface.
    //
    // Topic layout (under <base>/<DeviceId>/):
    //   status                            availability ("online" | "offline")
    //   led/<name>/state                  retained LED state ON/OFF
    //   led/<name>/set                    subscribe - HA commands LED on/off
    //   volume/state                      0..100 percent (retained)
    //   volume/set                        subscribe - HA sets volume
    //   mute/state                        ON/OFF (retained)
    //   mute/set                          subscribe - HA toggles mute
    //   button/<name>/event               event "pressed" / "released" (not retained)
    //
    // HA discovery (under <DiscoveryPrefix>/, default "homeassistant"):
    //   switch/<DeviceId>/led_<name>/config       12 switches (Power + Mute + 10 btns)
    //   number/<DeviceId>/volume/config           0..100 slider
    //   switch/<DeviceId>/mute/config             mute toggle
    //   device_automation/<DeviceId>/<name>_<pressed|released>/config
    //                                              24 triggers (12 buttons * 2 edges)
    public sealed class HaBridge : IDisposable
    {
        private readonly AppSettings _settings;
        private readonly DeviceState _state;
        private readonly MqttClient _mqtt;
        private readonly string _baseTopic;          // <base>/<deviceId>
        private readonly string _availabilityTopic;
        private readonly string _discoveryPrefix;
        private readonly string _deviceId;

        public HaBridge(AppSettings settings, DeviceState state)
        {
            _settings = settings;
            _state = state;
            _deviceId = settings.DeviceId;
            _discoveryPrefix = string.IsNullOrEmpty(settings.Mqtt.DiscoveryPrefix)
                ? "homeassistant" : settings.Mqtt.DiscoveryPrefix;
            _baseTopic = TrimSlash(settings.Mqtt.BaseTopic) + "/" + _deviceId;
            _availabilityTopic = _baseTopic + "/status";

            _mqtt = new MqttClient(
                settings.Mqtt.Host,
                settings.Mqtt.Port,
                _deviceId,
                settings.Mqtt.Username,
                settings.Mqtt.Password,
                settings.Mqtt.KeepAliveSeconds,
                _availabilityTopic,
                "offline",
                true);
            _mqtt.Connected += OnMqttConnected;
            _mqtt.MessageReceived += OnMqttMessage;
        }

        public void Start()
        {
            if (!_settings.Mqtt.Enabled)
            {
                ErrorLog.Notice("[ha] mqtt disabled in settings - skipping");
                return;
            }
            if (string.IsNullOrEmpty(_settings.Mqtt.Host))
            {
                ErrorLog.Notice("[ha] mqtt host empty - skipping");
                return;
            }
            _state.LedChanged    += OnLocalLedChanged;
            _state.VolumeChanged += OnLocalVolumeChanged;
            _state.MuteChanged   += OnLocalMuteChanged;
            _state.ButtonEvent   += OnLocalButtonEvent;
            _mqtt.Start();
        }

        private void OnMqttConnected(bool up)
        {
            if (!up) return;
            try
            {
                // Subscribe to all command topics. SubAck arrives asynchronously
                // but we don't need to wait - publishes don't depend on these.
                _mqtt.Subscribe(_baseTopic + "/volume/set");
                _mqtt.Subscribe(_baseTopic + "/mute/set");
                foreach (var name in ButtonNames.All())
                    _mqtt.Subscribe(_baseTopic + "/led/" + name + "/set");

                // Mark ourselves online and publish HA discovery configs.
                // Retained so HA picks them up when its own MQTT integration
                // restarts independently of this program.
                _mqtt.PublishString(_availabilityTopic, "online", true);
                PublishDiscovery();

                // Replay current state so HA sees the truth immediately rather
                // than waiting for the next change.
                PublishAllState();
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[ha] on-connect: {0}", e.Message);
            }
        }

        private void OnMqttMessage(string topic, byte[] payload)
        {
            try
            {
                if (!topic.StartsWith(_baseTopic + "/")) return;
                var suffix = topic.Substring(_baseTopic.Length + 1);
                var bodyUtf8 = Encoding.UTF8.GetString(payload, 0, payload.Length).Trim();

                if (suffix == "volume/set")
                {
                    int level;
                    if (Parse.TryInt(bodyUtf8, out level))
                        _state.SetVolumePercent(level);
                }
                else if (suffix == "mute/set")
                {
                    _state.SetMuted(IsOn(bodyUtf8));
                }
                else if (suffix.StartsWith("led/") && suffix.EndsWith("/set"))
                {
                    var name = suffix.Substring(4, suffix.Length - 4 - 4);
                    _state.SetLed(name, IsOn(bodyUtf8));
                }
                else
                {
                    ErrorLog.Notice("[ha] ignoring unknown topic {0}", topic);
                }
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[ha] on-message {0}: {1}", topic, e.Message);
            }
        }

        // ---- outbound state ----

        private void OnLocalLedChanged(string name, bool on)
        {
            _mqtt.PublishString(_baseTopic + "/led/" + name + "/state", on ? "ON" : "OFF", true);
        }

        private void OnLocalVolumeChanged(int percent)
        {
            _mqtt.PublishString(_baseTopic + "/volume/state", percent.ToString(), true);
        }

        private void OnLocalMuteChanged(bool muted)
        {
            _mqtt.PublishString(_baseTopic + "/mute/state", muted ? "ON" : "OFF", true);
        }

        private void OnLocalButtonEvent(string name, bool pressed)
        {
            // Not retained - these are one-shot events. HA's device automation
            // triggers fire on matching payload.
            _mqtt.PublishString(
                _baseTopic + "/button/" + name + "/event",
                pressed ? "pressed" : "released",
                false);
        }

        private void PublishAllState()
        {
            var snap = _state.CaptureSnapshot();
            foreach (var kv in snap.Leds)
                _mqtt.PublishString(_baseTopic + "/led/" + kv.Key + "/state", kv.Value ? "ON" : "OFF", true);
            _mqtt.PublishString(_baseTopic + "/volume/state", snap.VolumePercent.ToString(), true);
            _mqtt.PublishString(_baseTopic + "/mute/state", snap.Muted ? "ON" : "OFF", true);
        }

        // ---- HA discovery ----

        private void PublishDiscovery()
        {
            var device = BuildDeviceBlock();

            foreach (var name in ButtonNames.All())
                PublishLedSwitchDiscovery(name, device);

            PublishVolumeDiscovery(device);
            PublishMuteDiscovery(device);

            foreach (var name in ButtonNames.All())
            {
                PublishButtonTriggerDiscovery(name, "pressed",  device);
                PublishButtonTriggerDiscovery(name, "released", device);
            }
        }

        private JObject BuildDeviceBlock()
        {
            return new JObject(
                new JProperty("identifiers", new JArray(_deviceId)),
                new JProperty("name", _settings.FriendlyName),
                new JProperty("manufacturer", "Crestron"),
                new JProperty("model", "MPC3-302"),
                new JProperty("sw_version", "Mpc3HaBridge 0.1.0"));
        }

        private void PublishLedSwitchDiscovery(string name, JObject device)
        {
            // Friendly label: "Power LED", "Mute LED", "Button 1 LED", ...
            string label;
            if (name == ButtonNames.Power)     label = "Power LED";
            else if (name == ButtonNames.Mute) label = "Mute LED";
            else
            {
                // Strip "btn" prefix and trim leading zero for the label.
                var n = name.StartsWith("btn") ? name.Substring(3).TrimStart('0') : name;
                label = "Button " + n + " LED";
            }

            var cfg = new JObject(
                new JProperty("name", label),
                new JProperty("unique_id", _deviceId + "_led_" + name),
                new JProperty("object_id", _deviceId + "_led_" + name),
                new JProperty("state_topic",   _baseTopic + "/led/" + name + "/state"),
                new JProperty("command_topic", _baseTopic + "/led/" + name + "/set"),
                new JProperty("payload_on",  "ON"),
                new JProperty("payload_off", "OFF"),
                new JProperty("optimistic", false),
                new JProperty("availability_topic", _availabilityTopic),
                new JProperty("device", device));
            var topic = _discoveryPrefix + "/switch/" + _deviceId + "/led_" + name + "/config";
            _mqtt.PublishString(topic, cfg.ToString(Formatting.None), true);
        }

        private void PublishVolumeDiscovery(JObject device)
        {
            var cfg = new JObject(
                new JProperty("name", "Volume"),
                new JProperty("unique_id", _deviceId + "_volume"),
                new JProperty("object_id", _deviceId + "_volume"),
                new JProperty("state_topic",   _baseTopic + "/volume/state"),
                new JProperty("command_topic", _baseTopic + "/volume/set"),
                new JProperty("min", 0),
                new JProperty("max", 100),
                new JProperty("step", 1),
                new JProperty("unit_of_measurement", "%"),
                new JProperty("mode", "slider"),
                new JProperty("availability_topic", _availabilityTopic),
                new JProperty("device", device));
            var topic = _discoveryPrefix + "/number/" + _deviceId + "/volume/config";
            _mqtt.PublishString(topic, cfg.ToString(Formatting.None), true);
        }

        private void PublishMuteDiscovery(JObject device)
        {
            var cfg = new JObject(
                new JProperty("name", "Mute"),
                new JProperty("unique_id", _deviceId + "_mute"),
                new JProperty("object_id", _deviceId + "_mute"),
                new JProperty("state_topic",   _baseTopic + "/mute/state"),
                new JProperty("command_topic", _baseTopic + "/mute/set"),
                new JProperty("payload_on",  "ON"),
                new JProperty("payload_off", "OFF"),
                new JProperty("availability_topic", _availabilityTopic),
                new JProperty("device", device));
            var topic = _discoveryPrefix + "/switch/" + _deviceId + "/mute/config";
            _mqtt.PublishString(topic, cfg.ToString(Formatting.None), true);
        }

        private void PublishButtonTriggerDiscovery(string name, string edge, JObject device)
        {
            // HA device_automation trigger - shows up under the device card in
            // HA's UI and is selectable in the automation editor as
            // "When <button> is <pressed|released>".
            // subtype is required and distinguishes triggers for the same type.
            var cfg = new JObject(
                new JProperty("automation_type", "trigger"),
                new JProperty("topic", _baseTopic + "/button/" + name + "/event"),
                new JProperty("type", "button_short_" + (edge == "pressed" ? "press" : "release")),
                new JProperty("subtype", name),
                new JProperty("payload", edge),
                new JProperty("device", device));
            var topic = _discoveryPrefix + "/device_automation/" + _deviceId + "/" + name + "_" + edge + "/config";
            _mqtt.PublishString(topic, cfg.ToString(Formatting.None), true);
        }

        // ---- utils ----

        private static bool IsOn(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim();
            return string.Equals(s, "ON", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string TrimSlash(string s)
        {
            if (string.IsNullOrEmpty(s)) return "mpc3";
            return s.TrimEnd('/');
        }

        public void Dispose()
        {
            try
            {
                if (_mqtt != null)
                {
                    // Best-effort offline marker before tearing down.
                    _mqtt.PublishString(_availabilityTopic, "offline", true);
                    _mqtt.Dispose();
                }
            }
            catch { }
            _state.LedChanged    -= OnLocalLedChanged;
            _state.VolumeChanged -= OnLocalVolumeChanged;
            _state.MuteChanged   -= OnLocalMuteChanged;
            _state.ButtonEvent   -= OnLocalButtonEvent;
        }
    }
}
