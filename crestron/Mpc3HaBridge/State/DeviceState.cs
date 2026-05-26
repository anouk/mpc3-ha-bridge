using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Mpc3HaBridge.State
{
    // Logical button identifiers. Names align with what HA sees on the wire
    // (event_type values, switch object_ids). Renaming is a breaking change
    // for any HA automation already pointing at this device.
    //
    // The MPC3-302 has 12 lit, addressable buttons: Power + Mute + 10
    // programmable buttons (the rotary is read separately as a volume delta).
    public static class ButtonNames
    {
        public const string Power = "power";
        public const string Mute  = "mute";

        // Returns "btn01".."btn10" for the ten programmable buttons.
        public static string Programmable(int index1Based)
        {
            // Two-digit zero-pad keeps HA entity ids sortable.
            return index1Based < 10 ? "btn0" + index1Based : "btn" + index1Based;
        }

        // All 12 names in stable order - used to emit MQTT discovery configs
        // and to seed the in-memory LED state map.
        public static IEnumerable<string> All()
        {
            yield return Power;
            yield return Mute;
            for (int i = 1; i <= 10; i++) yield return Programmable(i);
        }
    }

    // Snapshot of every observable the bridge tracks. Serialized as-is for
    // GET /api/state, and individual fields back the per-entity MQTT state
    // topics. Thread safety: every mutating call goes through DeviceState's
    // own lock; readers grab a Snapshot() copy.
    public sealed class DeviceState
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, bool> _leds = new Dictionary<string, bool>();
        private int _volumePercent;
        private bool _muted;
        private readonly Queue<ButtonEventRecord> _recentEvents = new Queue<ButtonEventRecord>();
        private const int MaxRecentEvents = 20;

        public event Action<string, bool> LedChanged;          // (name, on)
        public event Action<int> VolumeChanged;                 // 0..100
        public event Action<bool> MuteChanged;                  // muted
        public event Action<string, bool> ButtonEvent;          // (name, pressed)

        public DeviceState()
        {
            foreach (var name in ButtonNames.All())
                _leds[name] = false;
            _volumePercent = 50;
            _muted = false;
        }

        public bool GetLed(string name)
        {
            lock (_lock)
            {
                bool v;
                return _leds.TryGetValue(name, out v) && v;
            }
        }

        public void SetLed(string name, bool on)
        {
            bool changed;
            lock (_lock)
            {
                bool current;
                changed = !_leds.TryGetValue(name, out current) || current != on;
                _leds[name] = on;
            }
            if (changed)
            {
                var h = LedChanged;
                if (h != null) h(name, on);
            }
        }

        public int GetVolumePercent()
        {
            lock (_lock) { return _volumePercent; }
        }

        public void SetVolumePercent(int v)
        {
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            bool changed;
            lock (_lock)
            {
                changed = (_volumePercent != v);
                _volumePercent = v;
            }
            if (changed)
            {
                var h = VolumeChanged;
                if (h != null) h(v);
            }
        }

        public bool GetMuted()
        {
            lock (_lock) { return _muted; }
        }

        public void SetMuted(bool muted)
        {
            bool changed;
            lock (_lock)
            {
                changed = (_muted != muted);
                _muted = muted;
            }
            if (changed)
            {
                var h = MuteChanged;
                if (h != null) h(muted);
            }
        }

        // Record a button press/release. We surface the event to listeners
        // (MQTT/REST) immediately and ring-buffer the last MaxRecentEvents so
        // GET /api/buttons can return recent activity without a poll subscription.
        public void RecordButtonEvent(string name, bool pressed)
        {
            lock (_lock)
            {
                _recentEvents.Enqueue(new ButtonEventRecord
                {
                    Name = name,
                    Pressed = pressed,
                    AtUtc = DateTime.UtcNow,
                });
                while (_recentEvents.Count > MaxRecentEvents) _recentEvents.Dequeue();
            }
            var h = ButtonEvent;
            if (h != null) h(name, pressed);
        }

        public Snapshot CaptureSnapshot()
        {
            lock (_lock)
            {
                var ledCopy = new Dictionary<string, bool>(_leds);
                var eventsCopy = _recentEvents.ToArray();
                return new Snapshot
                {
                    Leds = ledCopy,
                    VolumePercent = _volumePercent,
                    Muted = _muted,
                    RecentEvents = eventsCopy,
                };
            }
        }
    }

    public sealed class Snapshot
    {
        [JsonProperty("leds")]
        public Dictionary<string, bool> Leds;

        [JsonProperty("volume")]
        public int VolumePercent;

        [JsonProperty("muted")]
        public bool Muted;

        [JsonProperty("recent_events")]
        public ButtonEventRecord[] RecentEvents;
    }

    public sealed class ButtonEventRecord
    {
        [JsonProperty("name")]
        public string Name;

        [JsonProperty("pressed")]
        public bool Pressed;

        [JsonProperty("at_utc")]
        public DateTime AtUtc;
    }
}
