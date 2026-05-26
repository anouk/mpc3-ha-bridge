using System;
using System.Collections.Generic;
using System.Text;

namespace Mpc3WebPanel.State
{
    // Crestron's .NET CF 3.5 build is missing int.TryParse. Same workaround
    // as Mpc3HaBridge.State.Parse.TryInt, narrowed to what we need locally.
    internal static class Numbers
    {
        public static bool TryInt(string s, out int value)
        {
            try { value = int.Parse(s); return true; }
            catch { value = 0; return false; }
        }
    }

    // Logical button identifiers. Match HA's wire identifiers (deliberate
    // overlap with Mpc3HaBridge naming so both apps stay interchangeable).
    public static class ButtonNames
    {
        public const string Power = "power";
        public const string Mute  = "mute";

        public static string Programmable(int index1Based)
        {
            return index1Based < 10 ? "btn0" + index1Based : "btn" + index1Based;
        }

        public static IEnumerable<string> All()
        {
            yield return Power;
            yield return Mute;
            for (int i = 1; i <= 10; i++) yield return Programmable(i);
        }
    }

    // Single source of truth for LED + bargraph + mute state. The hardware
    // driver and HTTP server both attach to its events; whichever one mutates
    // state, the others observe it.
    public sealed class PanelState
    {
        private readonly object _lock = new object();
        private readonly Dictionary<string, bool> _leds = new Dictionary<string, bool>();
        private int _volumePercent;
        private bool _muted;

        // (name, on) — Power/Mute/btn01..btn10 LED transitions.
        public event Action<string, bool> LedChanged;
        // 0..100 — fires after any volume change.
        public event Action<int> VolumeChanged;
        // muted state changes — also drives the Mute LED via SetMuted.
        public event Action<bool> MuteChanged;

        public PanelState()
        {
            foreach (var name in ButtonNames.All()) _leds[name] = false;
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
            if (v < 0) v = 0; if (v > 100) v = 100;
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
                SetLed(ButtonNames.Mute, muted);
                var h = MuteChanged;
                if (h != null) h(muted);
            }
        }

        // Interpret a "button pressed" event at the application level. For the
        // MVP this is just a toggle. Source-button radio behavior (btn01..04
        // exclusive) gets layered on later.
        public void OnButtonPress(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (name == ButtonNames.Mute) { SetMuted(!GetMuted()); return; }
            // Toggle the LED so the press is visible.
            SetLed(name, !GetLed(name));
        }

        // Hand-rolled JSON serializer for the snapshot. Keeps us off
        // SimplSharpNewtonsoft so the assembly stays tiny and dependency-free.
        // Shape:  {"leds":{"power":false,...},"volume":50,"muted":false}
        public string ToJson()
        {
            var sb = new StringBuilder(256);
            lock (_lock)
            {
                sb.Append("{\"leds\":{");
                bool first = true;
                foreach (var name in ButtonNames.All())
                {
                    if (!first) sb.Append(',');
                    first = false;
                    bool v;
                    bool on = _leds.TryGetValue(name, out v) && v;
                    sb.Append('"').Append(name).Append("\":").Append(on ? "true" : "false");
                }
                sb.Append("},\"volume\":").Append(_volumePercent);
                sb.Append(",\"muted\":").Append(_muted ? "true" : "false");
                sb.Append('}');
            }
            return sb.ToString();
        }
    }
}
