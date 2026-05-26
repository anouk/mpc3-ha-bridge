using System;
using Crestron.SimplSharp;
using Crestron.SimplSharpPro;
using Crestron.SimplSharpPro.CrestronThread;
using Mpc3WebPanel.Config;
using Mpc3WebPanel.Hardware;
using Mpc3WebPanel.Http;
using Mpc3WebPanel.State;

namespace Mpc3WebPanel
{
    public class ControlSystem : CrestronControlSystem
    {
        // Port chosen so we don't collide with Crestron's own admin HTTP
        // server (port 80 / 443) on the MPC3.
        private const int HttpPort = 8080;

        private PanelState _state;
        private PanelDriver _hw;
        private PanelConfig _config;
        private MicroHttpServer _http;

        public ControlSystem()
            : base()
        {
            try
            {
                Thread.MaxNumberOfUserThreads = 30;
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
                CrestronConsole.PrintLine("=== mpc3-web-panel starting ===");

                _state = new PanelState();
                _config = PanelConfig.LoadOrDefault();
                _hw = new PanelDriver(this, _state);
                _hw.Initialize();

                _http = new MicroHttpServer(_state, _config, HttpPort);
                _http.Start();

                RegisterConsoleCommands();
                CrestronConsole.PrintLine("=== mpc3-web-panel ready (http on :{0}) ===", HttpPort);
            }
            catch (Exception e)
            {
                ErrorLog.Error("InitializeSystem: {0}", e.Message);
            }
        }

        private void RegisterConsoleCommands()
        {
            try
            {
                CrestronConsole.AddNewConsoleCommand(
                    OnConsole,
                    "panel",
                    "Web panel controls. Try 'panel help'.",
                    ConsoleAccessLevelEnum.AccessOperator);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[console] register: {0}", e.Message);
            }
        }

        private void OnConsole(string argString)
        {
            try
            {
                var parts = (argString ?? "").Trim().Split(' ');
                var cmd = parts.Length > 0 ? parts[0].ToLower() : "";

                if (cmd == "state")
                {
                    CrestronConsole.ConsoleCommandResponse("{0}\r\n", _state.ToJson());
                }
                else if (cmd == "press" && parts.Length >= 2)
                {
                    _state.OnButtonPress(parts[1]);
                    CrestronConsole.ConsoleCommandResponse("pressed {0}\r\n", parts[1]);
                }
                else if (cmd == "vol" && parts.Length >= 2)
                {
                    int v;
                    if (Numbers.TryInt(parts[1], out v))
                    {
                        _state.SetVolumePercent(v);
                        CrestronConsole.ConsoleCommandResponse("volume -> {0}\r\n", _state.GetVolumePercent());
                    }
                }
                else if (cmd == "mute" && parts.Length >= 2)
                {
                    _state.SetMuted(parts[1] == "on" || parts[1] == "1");
                    CrestronConsole.ConsoleCommandResponse("mute -> {0}\r\n", _state.GetMuted());
                }
                else
                {
                    CrestronConsole.ConsoleCommandResponse(
                        "usage:\r\n" +
                        "  panel state                - dump current state JSON\r\n" +
                        "  panel press <name>         - simulate a press (power/mute/btn01..btn10)\r\n" +
                        "  panel vol <0..100>         - set volume\r\n" +
                        "  panel mute on|off          - set mute\r\n");
                }
            }
            catch (Exception e)
            {
                CrestronConsole.ConsoleCommandResponse("error: {0}\r\n", e.Message);
            }
        }

        private void OnProgramStatus(eProgramStatusEventType type)
        {
            if (type == eProgramStatusEventType.Stopping)
            {
                CrestronConsole.PrintLine("=== mpc3-web-panel stopping ===");
                try { if (_http != null) _http.Dispose(); } catch { }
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
