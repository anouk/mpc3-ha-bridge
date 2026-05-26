using System;
using System.Collections.Generic;
using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.DeviceSupport;
using Mpc3WebPanel.State;

namespace Mpc3WebPanel.Hardware
{
    // Drives the MPC3-302's physical LEDs + bargraph from PanelState, and
    // (if the slot ever cooperates) reports physical button presses back
    // into PanelState.
    //
    // Output works regardless of the slot-registration bug documented for
    // this hardware - we know LED writes via Feedback.State light the
    // physical LEDs. Input is currently silent because OnButtonStateChange
    // never fires on this MPC3-302; we attach the handler anyway so a
    // future firmware fix is picked up without code changes.
    public sealed class PanelDriver : IDisposable
    {
        private readonly CrestronControlSystem _cs;
        private readonly PanelState _state;
        private MPC3x30xTouchscreen _panel;

        private readonly Dictionary<object, string>     _buttonToName   = new Dictionary<object, string>();
        private readonly Dictionary<string, Feedback>   _nameToFeedback = new Dictionary<string, Feedback>();

        // Input polling. Crestron's event router never delivers
        // OnButtonStateChange / OnPanelStateChange on this hardware (slot
        // registration bug). The Button.State / Volume.UShortValue
        // properties may still reflect live hardware state though, since
        // they're queryable rather than event-driven. We poll those on a
        // timer and synthesize the press / rotary events ourselves.
        private CTimer _inputPoll;
        private readonly Dictionary<string, bool> _lastPressed = new Dictionary<string, bool>();
        private ushort _lastVolumeRaw;
        private bool _warnedPoll;
        private bool _diagFirstPollLogged;
        private long _lastDiagDumpTicks;

        public PanelDriver(CrestronControlSystem cs, PanelState state)
        {
            _cs = cs;
            _state = state;
        }

        public void Initialize()
        {
            var slot = _cs.MPC3x30xTouchscreenSlot;
            if (slot == null)
            {
                ErrorLog.Error("[panel] MPC3x30xTouchscreenSlot is null - is this actually running on an MPC3-301/302?");
                return;
            }
            _panel = slot;

            BindButtons();
            BindFeedbacks();
            _panel.ButtonStateChange += OnButtonStateChange;
            _panel.PanelStateChange  += OnPanelStateChange;

            _state.LedChanged    += OnLedRequested;
            _state.VolumeChanged += OnVolumeRequested;

            // Push current PanelState out to the hardware so a freshly-loaded
            // program shows the right LEDs / bargraph without waiting for an event.
            foreach (var name in ButtonNames.All())
                ApplyLed(name, _state.GetLed(name));
            ApplyVolume(_state.GetVolumePercent());

            StartInputPoll();
            ErrorLog.Notice("[panel] driver initialized");
        }

        // Crestron CTimer requires (callback, userObj, dueMs, periodMs). 50ms
        // is responsive enough to feel instant and cheap enough (12 button
        // reads + 1 ushort read per tick) that the processor doesn't notice.
        private void StartInputPoll()
        {
            foreach (var name in ButtonNames.All()) _lastPressed[name] = false;
            try { _lastVolumeRaw = _panel.Volume.UShortValue; } catch { _lastVolumeRaw = 0; }
            _inputPoll = new CTimer(PollInputs, null, 200, 50);
            ErrorLog.Notice("[panel] input polling started (50ms)");
        }

        private void PollInputs(object _ignored)
        {
            if (_panel == null) return;
            try
            {
                // ---- One-shot diagnostic on first poll ----
                // Log the runtime type of every dictionary key + whether the
                // cast to Crestron.SimplSharpPro.DeviceSupport.Button succeeds.
                // If the cast returns null universally, the polling loop has
                // been silently skipping every button.
                if (!_diagFirstPollLogged)
                {
                    _diagFirstPollLogged = true;
                    foreach (var kv in _buttonToName)
                    {
                        string typeName = "<null>";
                        bool isButton = false;
                        string stateStr = "?";
                        try
                        {
                            if (kv.Key != null) typeName = kv.Key.GetType().FullName;
                            var b = kv.Key as Button;
                            isButton = (b != null);
                            if (isButton) stateStr = b.State.ToString();
                        }
                        catch (Exception e) { stateStr = "err:" + e.Message; }
                        ErrorLog.Notice("[poll-diag] {0} type={1} asButton={2} state={3}",
                            kv.Value, typeName, isButton, stateStr);
                    }
                    try
                    {
                        ErrorLog.Notice("[poll-diag] Volume type={0} raw={1}",
                            _panel.Volume.GetType().FullName, _panel.Volume.UShortValue);
                    }
                    catch (Exception e) { ErrorLog.Notice("[poll-diag] Volume err: {0}", e.Message); }
                }

                // ---- Periodic state dump every ~3 seconds (unconditional) ----
                long nowTicks = CrestronEnvironment.TickCount;
                if (nowTicks - _lastDiagDumpTicks > 3000)
                {
                    _lastDiagDumpTicks = nowTicks;
                    var sb = new StringBuilder(256);
                    sb.Append("[poll-dump] ");
                    foreach (var kv in _buttonToName)
                    {
                        sb.Append(kv.Value).Append('=');
                        var b = kv.Key as Button;
                        if (b == null) { sb.Append("?"); }
                        else
                        {
                            try { sb.Append(b.State == eButtonState.Pressed ? "P" : "r"); }
                            catch { sb.Append("E"); }
                        }
                        sb.Append(' ');
                    }
                    try { sb.Append("vol=").Append(_panel.Volume.UShortValue); }
                    catch { sb.Append("vol=err"); }
                    ErrorLog.Notice(sb.ToString());
                }

                // ---- Original change detection ----
                foreach (var kv in _buttonToName)
                {
                    var btn = kv.Key as Button;
                    if (btn == null) continue;
                    bool nowPressed;
                    try { nowPressed = (btn.State == eButtonState.Pressed); }
                    catch { continue; }

                    bool wasPressed;
                    _lastPressed.TryGetValue(kv.Value, out wasPressed);

                    if (nowPressed != wasPressed)
                    {
                        _lastPressed[kv.Value] = nowPressed;
                        if (nowPressed)
                        {
                            ErrorLog.Notice("[panel-poll] {0} pressed", kv.Value);
                            _state.OnButtonPress(kv.Value);
                        }
                    }
                }

                // Rotary: read the raw 0..65535 sig; only react when it
                // crosses a 1% bucket to avoid bouncing on encoder jitter.
                ushort raw;
                try { raw = _panel.Volume.UShortValue; } catch { return; }
                if (raw != _lastVolumeRaw)
                {
                    int oldPct = (_lastVolumeRaw * 100) / 65535;
                    int newPct = (raw * 100) / 65535;
                    _lastVolumeRaw = raw;
                    if (newPct != oldPct)
                    {
                        ErrorLog.Notice("[panel-poll] volume {0}% -> {1}%", oldPct, newPct);
                        _state.SetVolumePercent(newPct);
                    }
                }
            }
            catch (Exception e)
            {
                if (!_warnedPoll)
                {
                    ErrorLog.Warn("[panel-poll] read threw (suppressing further): {0}", e.Message);
                    _warnedPoll = true;
                }
            }
        }

        private void BindButtons()
        {
            _buttonToName[_panel.Power] = ButtonNames.Power;
            _buttonToName[_panel.Mute]  = ButtonNames.Mute;
            _buttonToName[_panel.Button1]  = ButtonNames.Programmable(1);
            _buttonToName[_panel.Button2]  = ButtonNames.Programmable(2);
            _buttonToName[_panel.Button3]  = ButtonNames.Programmable(3);
            _buttonToName[_panel.Button4]  = ButtonNames.Programmable(4);
            _buttonToName[_panel.Button5]  = ButtonNames.Programmable(5);
            _buttonToName[_panel.Button6]  = ButtonNames.Programmable(6);
            _buttonToName[_panel.Button7]  = ButtonNames.Programmable(7);
            _buttonToName[_panel.Button8]  = ButtonNames.Programmable(8);
            _buttonToName[_panel.Button9]  = ButtonNames.Programmable(9);
            _buttonToName[_panel.Button10] = ButtonNames.Programmable(10);
        }

        private void BindFeedbacks()
        {
            _nameToFeedback[ButtonNames.Power] = _panel.FeedbackPower;
            _nameToFeedback[ButtonNames.Mute]  = _panel.FeedbackMute;
            _nameToFeedback[ButtonNames.Programmable(1)]  = _panel.Feedback1;
            _nameToFeedback[ButtonNames.Programmable(2)]  = _panel.Feedback2;
            _nameToFeedback[ButtonNames.Programmable(3)]  = _panel.Feedback3;
            _nameToFeedback[ButtonNames.Programmable(4)]  = _panel.Feedback4;
            _nameToFeedback[ButtonNames.Programmable(5)]  = _panel.Feedback5;
            _nameToFeedback[ButtonNames.Programmable(6)]  = _panel.Feedback6;
            _nameToFeedback[ButtonNames.Programmable(7)]  = _panel.Feedback7;
            _nameToFeedback[ButtonNames.Programmable(8)]  = _panel.Feedback8;
            _nameToFeedback[ButtonNames.Programmable(9)]  = _panel.Feedback9;
            _nameToFeedback[ButtonNames.Programmable(10)] = _panel.Feedback10;
        }

        private void OnButtonStateChange(GenericBase device, ButtonEventArgs args)
        {
            try
            {
                string name;
                if (!_buttonToName.TryGetValue(args.Button, out name)) return;
                if (args.NewButtonState != eButtonState.Pressed) return;
                _state.OnButtonPress(name);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[panel] OnButtonStateChange: {0}", e.Message);
            }
        }

        private void OnPanelStateChange(GenericBase device, BaseEventArgs args)
        {
            try
            {
                if (args.EventId == FrontPanelEventIds.VolumeEventId)
                {
                    var raw = _panel.Volume.UShortValue;
                    var pct = (raw * 100) / 65535;
                    _state.SetVolumePercent(pct);
                }
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[panel] OnPanelStateChange: {0}", e.Message);
            }
        }

        private void OnLedRequested(string name, bool on) { ApplyLed(name, on); }
        private void OnVolumeRequested(int percent)       { ApplyVolume(percent); }

        private void ApplyLed(string name, bool on)
        {
            try
            {
                Feedback fb;
                if (!_nameToFeedback.TryGetValue(name, out fb)) return;
                fb.State = on;
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[panel] ApplyLed({0}={1}): {2}", name, on, e.Message);
            }
        }

        // The MPC3-302's rotary LED ring lives on the same family of slots
        // that fail to register at startup (Slot-07/08/09 errors), which
        // leaves the volume sigs as NullSig — writes throw. We log the
        // first failure per sig and then go quiet so the error log doesn't
        // get flooded on every volume change.
        private bool _warnedVolumeFeedback;
        private bool _warnedVolumeBargraph;

        private void ApplyVolume(int percent)
        {
            if (_panel == null) return;
            if (percent < 0) percent = 0; if (percent > 100) percent = 100;
            ushort raw = (ushort)((percent * 65535) / 100);

            // Three independent attempts: whichever one the hardware actually
            // honors on this MPC3 + firmware combo wins. Wrapped individually
            // so a NullSig on one path doesn't block the others.
            try { _panel.VolumeFeedback.UShortValue = raw; }
            catch (Exception e)
            {
                if (!_warnedVolumeFeedback) { ErrorLog.Warn("[panel] VolumeFeedback NullSig (suppressing further): {0}", e.Message); _warnedVolumeFeedback = true; }
            }

            try { _panel.VolumeBargraph.UShortValue = raw; }
            catch (Exception e)
            {
                if (!_warnedVolumeBargraph) { ErrorLog.Warn("[panel] VolumeBargraph NullSig (suppressing further): {0}", e.Message); _warnedVolumeBargraph = true; }
            }

            // `_panel.Volume` is an input sig from the rotary — read-only from
            // the program's perspective, so we can't simulate a turn that way.
            // If both VolumeFeedback and VolumeBargraph are NullSig on this
            // hardware (slot reg bug), the physical ring stays dark. The web
            // UI's volume readout still works either way.
        }

        public void Dispose()
        {
            try { if (_inputPoll != null) _inputPoll.Dispose(); } catch { }
            try
            {
                if (_panel != null)
                {
                    _panel.ButtonStateChange -= OnButtonStateChange;
                    _panel.PanelStateChange  -= OnPanelStateChange;
                }
            }
            catch { }
            _state.LedChanged    -= OnLedRequested;
            _state.VolumeChanged -= OnVolumeRequested;
        }
    }
}
