using System;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.CrestronThread;
using Mpc3HaBridge.Config;
using Mpc3HaBridge.Hardware;
using Mpc3HaBridge.Mqtt;
using Mpc3HaBridge.Rest;
using Mpc3HaBridge.State;

namespace Mpc3HaBridge
{
    public class ControlSystem : CrestronControlSystem
    {
        private AppSettings _settings;
        private DeviceState _state;
        private Mpc3Wrapper _hw;
        private HaBridge _ha;
        private RestApi _rest;

        public ControlSystem()
            : base()
        {
            try
            {
                Thread.MaxNumberOfUserThreads = 20;
                CrestronEnvironment.ProgramStatusEventHandler += OnProgramStatus;
                CrestronEnvironment.EthernetEventHandler      += OnEthernetEvent;
            }
            catch (Exception e)
            {
                ErrorLog.Error("ControlSystem ctor: {0}", e.Message);
            }
        }

        public override void InitializeSystem()
        {
            try
            {
                CrestronConsole.PrintLine("=== mpc3-ha-bridge starting ===");

                _settings = AppSettings.LoadOrDefault();
                _state = new DeviceState();
                _state.SetVolumePercent(_settings.Volume.DefaultLevel);

                CrestronConsole.PrintLine(
                    "Settings: device={0} mqtt={1}:{2} base={3} rest={4} (/cws/{5})",
                    _settings.DeviceId,
                    _settings.Mqtt.Enabled ? _settings.Mqtt.Host : "(disabled)",
                    _settings.Mqtt.Port,
                    _settings.Mqtt.BaseTopic,
                    _settings.Rest.Enabled ? "on" : "off",
                    _settings.Rest.RoutePrefix);

                // Order matters: hardware must observe state changes pushed
                // by HaBridge/RestApi, so wire the hardware first. Subsequent
                // start-up publishes will then drive the LEDs/volume to match
                // any retained state HA already had.
                _hw = new Mpc3Wrapper(this, _state);
                _hw.Initialize();

                _ha = new HaBridge(_settings, _state);
                _ha.Start();

                _rest = new RestApi(_settings, _state);
                _rest.Start();

                RegisterConsoleCommands();
                CrestronConsole.PrintLine("=== mpc3-ha-bridge ready ===");
            }
            catch (Exception e)
            {
                ErrorLog.Error("InitializeSystem: {0}", e.Message);
            }
        }

        // Console helpers so a hand-on-keyboard SSH session can exercise the
        // same surface HA gets, without needing curl or an MQTT client. Try
        // 'mpc help' from the processor's console.
        private void RegisterConsoleCommands()
        {
            try
            {
                CrestronConsole.AddNewConsoleCommand(
                    OnMpcConsole,
                    "mpc",
                    "Bridge controls. Try 'mpc help'.",
                    ConsoleAccessLevelEnum.AccessOperator);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[console] register: {0}", e.Message);
            }
        }

        private void OnMpcConsole(string argString)
        {
            try
            {
                var parts = (argString ?? "").Trim().Split(' ');
                var cmd = parts.Length > 0 ? parts[0].ToLower() : "";

                if (cmd == "state")
                {
                    var snap = _state.CaptureSnapshot();
                    CrestronConsole.ConsoleCommandResponse(
                        "volume={0} muted={1}\r\n", snap.VolumePercent, snap.Muted);
                    foreach (var kv in snap.Leds)
                        CrestronConsole.ConsoleCommandResponse("led {0,-8} = {1}\r\n", kv.Key, kv.Value ? "ON" : "off");
                }
                else if (cmd == "led" && parts.Length >= 3)
                {
                    _state.SetLed(parts[1], IsOn(parts[2]));
                    CrestronConsole.ConsoleCommandResponse("led {0} -> {1}\r\n", parts[1], _state.GetLed(parts[1]));
                }
                else if (cmd == "vol" && parts.Length >= 2)
                {
                    int v;
                    if (Parse.TryInt(parts[1], out v))
                    {
                        _state.SetVolumePercent(v);
                        CrestronConsole.ConsoleCommandResponse("volume -> {0}\r\n", _state.GetVolumePercent());
                    }
                }
                else if (cmd == "mute" && parts.Length >= 2)
                {
                    _state.SetMuted(IsOn(parts[1]));
                    CrestronConsole.ConsoleCommandResponse("mute -> {0}\r\n", _state.GetMuted());
                }
                else
                {
                    CrestronConsole.ConsoleCommandResponse(
                        "usage:\r\n" +
                        "  mpc state                  - dump current state\r\n" +
                        "  mpc led <name> on|off      - set LED (power/mute/btn01..btn10)\r\n" +
                        "  mpc vol <0..100>           - set volume percent\r\n" +
                        "  mpc mute on|off            - set mute\r\n");
                }
            }
            catch (Exception e)
            {
                CrestronConsole.ConsoleCommandResponse("error: {0}\r\n", e.Message);
            }
        }

        private static bool IsOn(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim().ToLower();
            return s == "on" || s == "1" || s == "true";
        }

        private void OnProgramStatus(eProgramStatusEventType type)
        {
            if (type == eProgramStatusEventType.Stopping)
            {
                CrestronConsole.PrintLine("=== mpc3-ha-bridge stopping ===");
                try { if (_rest != null) _rest.Dispose(); } catch { }
                try { if (_ha != null)   _ha.Dispose();   } catch { }
                try { if (_hw != null)   _hw.Dispose();   } catch { }
            }
        }

        private void OnEthernetEvent(EthernetEventArgs args)
        {
            CrestronConsole.PrintLine(
                "[eth] adapter={0} event={1}",
                args.EthernetAdapter,
                args.EthernetEventType);
        }
    }
}
