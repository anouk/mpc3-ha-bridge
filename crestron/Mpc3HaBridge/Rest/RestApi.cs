using System;
using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronIO;
using Crestron.SimplSharp.WebScripting;
using Crestron.SimplSharpPro;
using Mpc3HaBridge.Config;
using Mpc3HaBridge.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Mpc3HaBridge.Rest
{
    // Exposes a small REST surface backed by the processor's built-in CWS web
    // server. Endpoints live at http://<processor-ip>/cws/<RoutePrefix>/...
    //
    //   GET  /state                  -> full snapshot (volume, mute, leds, recent events)
    //   GET  /buttons                -> recent button events (last 20)
    //   POST /led/{name}             -> body or ?on=true|false ; toggles LED
    //   POST /volume                 -> body or ?level=0..100  ; sets volume
    //   POST /volume/mute            -> body or ?on=true|false ; sets mute
    //   GET  /ui                     -> settings web page (HTML)
    //   GET  /settings               -> current settings as JSON (password redacted)
    //   POST /settings               -> persist new settings to /user/appsettings.json
    //   POST /restart                -> trigger progreset on this program slot
    //
    // All POSTs accept either:
    //   - a JSON body, e.g.  {"on": true}    or   {"level": 75}
    //   - a query string,    ?on=true        or   ?level=75
    // Whichever is more convenient to curl - both code paths feel "right".
    public sealed class RestApi : IDisposable
    {
        private readonly AppSettings _settings;
        private readonly DeviceState _state;
        private HttpCwsServer _server;

        public RestApi(AppSettings settings, DeviceState state)
        {
            _settings = settings;
            _state = state;
        }

        public void Start()
        {
            if (!_settings.Rest.Enabled)
            {
                ErrorLog.Notice("[rest] disabled in settings - skipping");
                return;
            }
            try
            {
                // HttpCwsServer wants the prefix with a leading slash (e.g. "/api").
                // The HttpCwsRoute URL patterns are siblings of that prefix and must
                // NOT have a leading slash. Mixing these up makes CWS 500 every request.
                var prefix = _settings.Rest.RoutePrefix.TrimStart('/');
                _server = new HttpCwsServer("/" + prefix);
                var router = new RequestRouter(this);
                // The server's HttpRequestHandler is the fallback for paths
                // that do NOT match any registered route. Matched routes need
                // their own HttpRequestHandler - without one, CWS returns its
                // generic 500 page even though our route matched.
                _server.HttpRequestHandler = router;

                _server.Routes.Add(new HttpCwsRoute("state")       { Name = "state",    RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("buttons")     { Name = "buttons",  RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("led/{name}")  { Name = "led",      RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("volume")      { Name = "volume",   RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("volume/mute") { Name = "mute",     RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("ui")          { Name = "ui",       RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("settings")    { Name = "settings", RouteHandler = router });
                _server.Routes.Add(new HttpCwsRoute("restart")     { Name = "restart",  RouteHandler = router });

                _server.Register();
                ErrorLog.Notice("[rest] registered at /cws/{0}/", prefix);
            }
            catch (Exception e)
            {
                ErrorLog.Error("[rest] start failed: {0}", e.Message);
            }
        }

        private sealed class RequestRouter : IHttpCwsHandler
        {
            private readonly RestApi _api;
            public RequestRouter(RestApi api) { _api = api; }

            public void ProcessRequest(HttpCwsContext ctx)
            {
                try { _api.Handle(ctx); }
                catch (Exception e)
                {
                    ErrorLog.Warn("[rest] handler: {0}", e.Message);
                    SendJson(ctx, 500, new JObject(new JProperty("error", e.Message)));
                }
            }
        }

        private void Handle(HttpCwsContext ctx)
        {
            var routeName = ctx.Request.RouteData != null ? ctx.Request.RouteData.Route.Name : "";
            var method = ctx.Request.HttpMethod;

            switch (routeName)
            {
                case "state":    HandleGetState(ctx, method); return;
                case "buttons":  HandleGetButtons(ctx, method); return;
                case "led":      HandlePostLed(ctx, method); return;
                case "volume":   HandlePostVolume(ctx, method); return;
                case "mute":     HandlePostMute(ctx, method); return;
                case "ui":       HandleGetUi(ctx, method); return;
                case "settings": HandleSettings(ctx, method); return;
                case "restart":  HandleRestart(ctx, method); return;
                default:         SendJson(ctx, 404, new JObject(new JProperty("error", "no such route"))); return;
            }
        }

        // ---- settings UI + management ----

        private void HandleGetUi(HttpCwsContext ctx, string method)
        {
            if (method != "GET") { SendJson(ctx, 405, ErrJson("method not allowed")); return; }
            try
            {
                var bytes = Encoding.UTF8.GetBytes(SettingsUi.Html);
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.AppendHeader("Cache-Control", "no-store");
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[rest] ui: {0}", e.Message);
            }
        }

        private void HandleSettings(HttpCwsContext ctx, string method)
        {
            if (method == "GET")
            {
                // Redact the password before shipping settings to the browser.
                // We work on a JObject copy so the original AppSettings.Mqtt.Password
                // stays untouched.
                var jo = JObject.FromObject(_settings);
                if (jo["Mqtt"] != null && jo["Mqtt"]["Password"] != null)
                    jo["Mqtt"]["Password"] = "";
                SendRaw(ctx, 200, "application/json", jo.ToString(Formatting.None));
                return;
            }
            if (method != "POST" && method != "PUT")
            { SendJson(ctx, 405, ErrJson("method not allowed")); return; }

            try
            {
                var body = ReadBody(ctx);
                if (string.IsNullOrEmpty(body))
                { SendJson(ctx, 400, ErrJson("empty body")); return; }

                var incoming = JsonConvert.DeserializeObject<AppSettings>(body);
                if (incoming == null)
                { SendJson(ctx, 400, ErrJson("invalid settings json")); return; }

                // Empty password means "keep current" - so the UI doesn't have
                // to round-trip the existing password back to us. Anything
                // non-empty overwrites.
                if (incoming.Mqtt != null && string.IsNullOrEmpty(incoming.Mqtt.Password))
                    incoming.Mqtt.Password = _settings.Mqtt.Password;

                // Light validation - bail early with a useful message rather
                // than writing nonsense to disk.
                if (string.IsNullOrEmpty(incoming.DeviceId))
                { SendJson(ctx, 400, ErrJson("DeviceId is required")); return; }
                if (incoming.Mqtt.Port < 1 || incoming.Mqtt.Port > 65535)
                { SendJson(ctx, 400, ErrJson("MQTT port out of range")); return; }
                if (incoming.Volume.DefaultLevel < 0 || incoming.Volume.DefaultLevel > 100)
                { SendJson(ctx, 400, ErrJson("Volume.DefaultLevel must be 0..100")); return; }

                // Mutate the live settings object so a subsequent GET reflects
                // what we just wrote. (MQTT/REST plumbing doesn't reread these
                // until program restart - the UI surfaces that limitation.)
                CopyInto(_settings, incoming);
                _settings.Save();

                SendJson(ctx, 200,
                    new JObject(new JProperty("saved", true),
                                new JProperty("restart_required", true)));
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[rest] settings save: {0}", e.Message);
                SendJson(ctx, 500, ErrJson(e.Message));
            }
        }

        private static void CopyInto(AppSettings dst, AppSettings src)
        {
            dst.DeviceId     = src.DeviceId;
            dst.FriendlyName = src.FriendlyName;
            dst.Mqtt.Enabled          = src.Mqtt.Enabled;
            dst.Mqtt.Host             = src.Mqtt.Host;
            dst.Mqtt.Port             = src.Mqtt.Port;
            dst.Mqtt.Username         = src.Mqtt.Username;
            dst.Mqtt.Password         = src.Mqtt.Password;
            dst.Mqtt.BaseTopic        = src.Mqtt.BaseTopic;
            dst.Mqtt.DiscoveryPrefix  = src.Mqtt.DiscoveryPrefix;
            dst.Mqtt.KeepAliveSeconds = src.Mqtt.KeepAliveSeconds;
            dst.Rest.Enabled     = src.Rest.Enabled;
            dst.Rest.RoutePrefix = src.Rest.RoutePrefix;
            dst.Volume.DefaultLevel = src.Volume.DefaultLevel;
        }

        private void HandleRestart(HttpCwsContext ctx, string method)
        {
            if (method != "POST" && method != "PUT")
            { SendJson(ctx, 405, ErrJson("method not allowed")); return; }
            // Reply first, then kick off the reset on a timer so the response
            // gets flushed before the program slot dies. progreset terminates
            // this process, so anything after this point is best-effort.
            SendJson(ctx, 200, new JObject(new JProperty("restarting", true)));
            new CTimer(_ => InvokeProgReset(), null, 750);
        }

        private static void InvokeProgReset()
        {
            try
            {
                var slot = InitialParametersClass.ApplicationNumber;
                string response = string.Empty;
                CrestronConsole.SendControlSystemCommand("progreset -P:" + slot, ref response);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[rest] progreset failed: {0}", e.Message);
            }
        }

        private void HandleGetState(HttpCwsContext ctx, string method)
        {
            if (method != "GET") { SendJson(ctx, 405, ErrJson("method not allowed")); return; }
            var snap = _state.CaptureSnapshot();
            SendJson(ctx, 200, JObject.FromObject(snap));
        }

        private void HandleGetButtons(HttpCwsContext ctx, string method)
        {
            if (method != "GET") { SendJson(ctx, 405, ErrJson("method not allowed")); return; }
            var snap = _state.CaptureSnapshot();
            var arr = new JArray();
            foreach (var ev in snap.RecentEvents) arr.Add(JObject.FromObject(ev));
            SendJson(ctx, 200, new JObject(new JProperty("events", arr)));
        }

        private void HandlePostLed(HttpCwsContext ctx, string method)
        {
            if (method != "POST" && method != "PUT")
            { SendJson(ctx, 405, ErrJson("use POST")); return; }
            var name = ctx.Request.RouteData.Values["name"] as string;
            if (string.IsNullOrEmpty(name))
            { SendJson(ctx, 400, ErrJson("missing name")); return; }
            bool on;
            if (!TryReadBool(ctx, "on", out on))
            { SendJson(ctx, 400, ErrJson("missing 'on' (bool)")); return; }
            _state.SetLed(name, on);
            SendJson(ctx, 200, new JObject(new JProperty("led", name), new JProperty("on", on)));
        }

        private void HandlePostVolume(HttpCwsContext ctx, string method)
        {
            if (method != "POST" && method != "PUT")
            { SendJson(ctx, 405, ErrJson("use POST")); return; }
            int level;
            if (!TryReadInt(ctx, "level", out level))
            { SendJson(ctx, 400, ErrJson("missing 'level' (0..100)")); return; }
            _state.SetVolumePercent(level);
            SendJson(ctx, 200, new JObject(new JProperty("volume", _state.GetVolumePercent())));
        }

        private void HandlePostMute(HttpCwsContext ctx, string method)
        {
            if (method != "POST" && method != "PUT")
            { SendJson(ctx, 405, ErrJson("use POST")); return; }
            bool on;
            if (!TryReadBool(ctx, "on", out on))
            { SendJson(ctx, 400, ErrJson("missing 'on' (bool)")); return; }
            _state.SetMuted(on);
            SendJson(ctx, 200, new JObject(new JProperty("muted", on)));
        }

        // ---- io helpers ----

        // Try query-string first (?on=true / ?level=75), then JSON body.
        // Both work so the user can curl with whatever feels natural.
        private static bool TryReadBool(HttpCwsContext ctx, string key, out bool value)
        {
            var q = ctx.Request.QueryString[key];
            if (!string.IsNullOrEmpty(q))
            {
                return TryParseBool(q, out value);
            }
            var body = ReadBody(ctx);
            if (!string.IsNullOrEmpty(body))
            {
                try
                {
                    var jo = JObject.Parse(body);
                    var token = jo[key];
                    if (token != null)
                    {
                        if (token.Type == JTokenType.Boolean) { value = (bool)token; return true; }
                        return TryParseBool(token.ToString(), out value);
                    }
                }
                catch { }
            }
            value = false;
            return false;
        }

        private static bool TryReadInt(HttpCwsContext ctx, string key, out int value)
        {
            var q = ctx.Request.QueryString[key];
            if (!string.IsNullOrEmpty(q) && Parse.TryInt(q, out value)) return true;
            var body = ReadBody(ctx);
            if (!string.IsNullOrEmpty(body))
            {
                try
                {
                    var jo = JObject.Parse(body);
                    var token = jo[key];
                    if (token != null && Parse.TryInt(token.ToString(), out value)) return true;
                }
                catch { }
            }
            value = 0;
            return false;
        }

        private static bool TryParseBool(string s, out bool value)
        {
            if (string.IsNullOrEmpty(s)) { value = false; return false; }
            s = s.Trim();
            if (s.Equals("true",  StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("on",  StringComparison.OrdinalIgnoreCase))
            { value = true; return true; }
            if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0" || s.Equals("off", StringComparison.OrdinalIgnoreCase))
            { value = false; return true; }
            value = false;
            return false;
        }

        private static string ReadBody(HttpCwsContext ctx)
        {
            try
            {
                if (ctx.Request.InputStream == null) return null;
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }

        private static void SendJson(HttpCwsContext ctx, int status, JObject body)
        {
            SendRaw(ctx, status, "application/json", body.ToString(Formatting.None));
        }

        private static void SendRaw(HttpCwsContext ctx, int status, string contentType, string body)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = contentType;
                ctx.Response.AppendHeader("Cache-Control", "no-store");
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[rest] response: {0}", e.Message);
            }
        }

        private static JObject ErrJson(string msg)
        {
            return new JObject(new JProperty("error", msg));
        }

        public void Dispose()
        {
            try
            {
                if (_server != null)
                {
                    _server.Unregister();
                    _server = null;
                }
            }
            catch { }
        }
    }
}
