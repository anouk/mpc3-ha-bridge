using System;
using System.Collections.Generic;
using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronSockets;
using Mpc3WebPanel.Config;
using Mpc3WebPanel.State;
using Mpc3WebPanel.Web;
using Newtonsoft.Json.Linq;
// Crestron's sandbox bans System.Threading event primitives (ManualResetEvent,
// AutoResetEvent, WaitHandle, etc.) and System.IO.Stream. We don't use them
// here. For thread coordination we follow the established bridge pattern:
// volatile state + polling via CrestronEnvironment.Sleep.
using CresThread = Crestron.SimplSharpPro.CrestronThread.Thread;

namespace Mpc3WebPanel.Http
{
    // Tiny HTTP/1.1 server tailored for this app's needs:
    //
    //   GET  /                    -> index.html
    //   GET  /app.js              -> app.js
    //   GET  /style.css           -> style.css
    //   GET  /api/state           -> {"leds":...,"volume":..,"muted":..}
    //   GET  /api/events          -> text/event-stream (Server-Sent Events)
    //   POST /api/press           -> body is button name (text/plain)
    //   POST /api/volume          -> body is "0".."100" (text/plain)
    //   POST /api/mute            -> body is on/off/1/0/true/false
    //
    // Built on Crestron.SimplSharp.CrestronSockets.TCPServer. One handler
    // thread per accepted connection so SSE clients can sit blocked on
    // state-change waits without starving short request handlers.
    //
    // Deliberately does NOT use Crestron's CWS / WebScripting host. CWS
    // has shown to crash this firmware (see memory: mpc3-ha-bridge-rest-crash);
    // a raw socket listener avoids that codepath entirely.
    public sealed class MicroHttpServer : IDisposable
    {
        private readonly PanelState _state;
        private readonly PanelConfig _config;
        private readonly int _port;
        private TCPServer _server;

        // Crestron sandbox forbids ManualResetEvent/WaitHandle, so cooperative
        // shutdown is a volatile bool that handler threads poll.
        private volatile bool _stopping;

        // Monotonic counter incremented on every PanelState change. SSE workers
        // remember the last version they emitted; when this advances past that
        // marker the worker grabs a snapshot, sends it, and updates its marker.
        // Polling beats event waits here because event-wait primitives are
        // sandbox-banned.
        private long _stateVersion;
        private readonly object _versionLock = new object();

        public MicroHttpServer(PanelState state, PanelConfig config, int port)
        {
            _state = state;
            _config = config;
            _port = port;
        }

        public void Start()
        {
            _state.LedChanged    += OnAnyStateChange;
            _state.VolumeChanged += OnVolumeChange;
            _state.MuteChanged   += OnMuteChange;

            // 10 simultaneous clients is plenty: one or two SSE peers + a few
            // short asset requests. Listen on all interfaces by default.
            _server = new TCPServer("0.0.0.0", _port, 4096, EthernetAdapterType.EthernetUnknownAdapter, 10);
            var err = _server.WaitForConnectionAsync(OnClientConnected);
            if (err != SocketErrorCodes.SOCKET_OK && err != SocketErrorCodes.SOCKET_OPERATION_PENDING)
            {
                ErrorLog.Error("[http] failed to start on :{0}: {1}", _port, err);
                return;
            }
            ErrorLog.Notice("[http] listening on :{0}", _port);
        }

        private void OnAnyStateChange(string name, bool on) { BumpVersion(); }
        private void OnVolumeChange(int v)                  { BumpVersion(); }
        private void OnMuteChange(bool m)                   { BumpVersion(); }

        private void BumpVersion()
        {
            lock (_versionLock) { _stateVersion++; }
        }

        private long CurrentVersion()
        {
            lock (_versionLock) { return _stateVersion; }
        }

        private void OnClientConnected(TCPServer server, uint clientIndex)
        {
            // Re-arm accept for the next inbound connection right away.
            try { server.WaitForConnectionAsync(OnClientConnected); } catch { }

            if (clientIndex == 0) return; // Crestron uses 0 for "no client".

            // Hand the connection off to a worker thread so we don't block
            // the accept callback on a slow client. Crestron's Thread
            // delegate signature is (object state) -> object; the value we
            // return is ignored.
            try
            {
                new CresThread(state =>
                {
                    uint idx = (uint)state;
                    HandleClient(idx);
                    return null;
                }, clientIndex);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[http] thread spawn for client {0}: {1}", clientIndex, e.Message);
                try { _server.Disconnect(clientIndex); } catch { }
            }
        }

        private void HandleClient(uint clientIndex)
        {
            try
            {
                var req = ReadRequest(clientIndex);
                if (req == null)
                {
                    SafeDisconnect(clientIndex);
                    return;
                }

                if (req.Method == "GET")        HandleGet(clientIndex, req);
                else if (req.Method == "POST")  HandlePost(clientIndex, req);
                else
                {
                    WriteSimple(clientIndex, 405, "text/plain", "method not allowed");
                    SafeDisconnect(clientIndex);
                }
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[http] handler for {0}: {1}", clientIndex, e.Message);
                SafeDisconnect(clientIndex);
            }
        }

        // ---------------- GET ----------------
        private void HandleGet(uint clientIndex, HttpRequest req)
        {
            switch (req.Path)
            {
                case "/":
                case "/index.html":
                    WriteBytes(clientIndex, 200, "text/html; charset=utf-8", Assets.IndexHtmlBytes, true);
                    SafeDisconnect(clientIndex);
                    return;
                case "/app.js":
                    WriteBytes(clientIndex, 200, "application/javascript; charset=utf-8", Assets.AppJsBytes, true);
                    SafeDisconnect(clientIndex);
                    return;
                case "/style.css":
                    WriteBytes(clientIndex, 200, "text/css; charset=utf-8", Assets.StyleCssBytes, true);
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/state":
                    var json = _state.ToJson();
                    var bytes = Encoding.UTF8.GetBytes(json);
                    WriteBytes(clientIndex, 200, "application/json; charset=utf-8", bytes, false);
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/config":
                    var cjson = _config.ToWireJson();
                    var cbytes = Encoding.UTF8.GetBytes(cjson);
                    WriteBytes(clientIndex, 200, "application/json; charset=utf-8", cbytes, false);
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/events":
                    HandleSse(clientIndex);
                    return; // stays open until peer drops
                default:
                    WriteSimple(clientIndex, 404, "text/plain", "not found");
                    SafeDisconnect(clientIndex);
                    return;
            }
        }

        // ---------------- SSE ----------------
        private void HandleSse(uint clientIndex)
        {
            try
            {
                // SSE preamble. Disable proxy buffering for good measure.
                var hdr = "HTTP/1.1 200 OK\r\n" +
                          "Content-Type: text/event-stream\r\n" +
                          "Cache-Control: no-cache, no-transform\r\n" +
                          "Connection: keep-alive\r\n" +
                          "X-Accel-Buffering: no\r\n" +
                          "\r\n" +
                          ": connected\n\n";
                if (!SendRaw(clientIndex, Encoding.UTF8.GetBytes(hdr))) return;

                // Emit the initial snapshot immediately so the page paints fast.
                long lastSentVersion = CurrentVersion() - 1; // force one send
                long lastHeartbeat = Now();

                while (!_stopping)
                {
                    long ver = CurrentVersion();
                    long now = Now();
                    bool sentSomething = false;

                    if (ver != lastSentVersion)
                    {
                        var frame = "event: state\ndata: " + _state.ToJson() + "\n\n";
                        if (!SendRaw(clientIndex, Encoding.UTF8.GetBytes(frame))) return;
                        lastSentVersion = ver;
                        lastHeartbeat = now;
                        sentSomething = true;
                    }

                    if (!sentSomething && (now - lastHeartbeat) > 20000)
                    {
                        if (!SendRaw(clientIndex, Encoding.UTF8.GetBytes(": ping\n\n"))) return;
                        lastHeartbeat = now;
                    }

                    CrestronEnvironment.Sleep(50);
                }
            }
            finally
            {
                SafeDisconnect(clientIndex);
            }
        }

        private static long Now()
        {
            // CrestronEnvironment.TickCount when available; falls back to Environment.TickCount.
            try { return CrestronEnvironment.TickCount; } catch { return Environment.TickCount; }
        }

        // ---------------- POST ----------------
        private void HandlePost(uint clientIndex, HttpRequest req)
        {
            var body = (req.Body ?? "").Trim();
            switch (req.Path)
            {
                case "/api/press":
                    if (string.IsNullOrEmpty(body))
                    {
                        WriteSimple(clientIndex, 400, "text/plain", "missing button name");
                    }
                    else
                    {
                        _state.OnButtonPress(body);
                        WriteSimple(clientIndex, 200, "text/plain", "ok");
                    }
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/volume":
                    int v;
                    if (!Numbers.TryInt(body, out v))
                    {
                        WriteSimple(clientIndex, 400, "text/plain", "expected integer 0..100");
                    }
                    else
                    {
                        _state.SetVolumePercent(v);
                        WriteSimple(clientIndex, 200, "text/plain", "ok");
                    }
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/mute":
                    bool muted = body == "1"
                              || body.Equals("true", StringComparison.OrdinalIgnoreCase)
                              || body.Equals("on", StringComparison.OrdinalIgnoreCase);
                    _state.SetMuted(muted);
                    WriteSimple(clientIndex, 200, "text/plain", "ok");
                    SafeDisconnect(clientIndex);
                    return;
                case "/api/config":
                    HandleConfigPost(clientIndex, body);
                    SafeDisconnect(clientIndex);
                    return;
                default:
                    WriteSimple(clientIndex, 404, "text/plain", "not found");
                    SafeDisconnect(clientIndex);
                    return;
            }
        }

        // ---------------- Config writer ----------------
        // Accepts the same JSON shape that GET /api/config returns:
        //   {"title":"...","labels":{"power":"...","btn01":"...",...}}
        // Any fields the client omits keep their current value.
        private void HandleConfigPost(uint clientIndex, string body)
        {
            if (string.IsNullOrEmpty(body))
            {
                WriteSimple(clientIndex, 400, "text/plain", "empty body");
                return;
            }
            try
            {
                var obj = JObject.Parse(body);
                var title = obj["title"];
                if (title != null && title.Type == JTokenType.String)
                {
                    var t = (string)title;
                    if (!string.IsNullOrEmpty(t)) _config.PanelTitle = t;
                }
                var labels = obj["labels"] as JObject;
                if (labels != null)
                {
                    if (_config.Labels == null) _config.Labels = new Dictionary<string, string>();
                    foreach (var p in labels.Properties())
                    {
                        if (p.Value == null || p.Value.Type == JTokenType.Null)
                            _config.Labels.Remove(p.Name);
                        else
                            _config.Labels[p.Name] = (string)p.Value ?? "";
                    }
                }
                _config.Save();
                // Bump version so any open SSE clients learn that something
                // they care about (labels) changed — handler will resend.
                BumpVersion();
                WriteSimple(clientIndex, 200, "application/json; charset=utf-8", _config.ToWireJson());
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[http] config post: {0}", e.Message);
                WriteSimple(clientIndex, 400, "text/plain", "invalid json: " + e.Message);
            }
        }

        // ---------------- Request parsing ----------------
        private HttpRequest ReadRequest(uint clientIndex)
        {
            // Pull bytes until we see the end of headers (CRLF CRLF). Then if
            // a Content-Length is present, read the body.
            var sb = new StringBuilder(512);
            int headerEnd = -1;
            int deadline = 4000; // 4s to receive the headers
            long start = Now();

            while (headerEnd < 0)
            {
                if (Now() - start > deadline) return null;
                int n;
                try { n = _server.ReceiveData(clientIndex); } catch { return null; }
                if (n <= 0) return null;
                var buf = _server.GetIncomingDataBufferForSpecificClient(clientIndex);
                if (buf == null) buf = _server.IncomingDataBuffer; // older SDK fallback
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                headerEnd = IndexOfCrlfCrlf(sb);
                if (sb.Length > 16384) return null; // header bomb guard
            }

            var raw = sb.ToString();
            var headerPart = raw.Substring(0, headerEnd);
            var rest = raw.Substring(headerEnd + 4);

            var req = ParseHeaders(headerPart);
            if (req == null) return null;

            int contentLength = 0;
            string clStr;
            if (req.Headers.TryGetValue("content-length", out clStr))
            {
                Numbers.TryInt(clStr.Trim(), out contentLength);
            }

            if (contentLength <= 0)
            {
                req.Body = string.Empty;
                return req;
            }

            // We might already have some / all of the body.
            var bodyBuf = new StringBuilder(contentLength);
            bodyBuf.Append(rest);
            while (bodyBuf.Length < contentLength)
            {
                if (Now() - start > deadline + 4000) return null;
                int n;
                try { n = _server.ReceiveData(clientIndex); } catch { return null; }
                if (n <= 0) return null;
                var buf2 = _server.GetIncomingDataBufferForSpecificClient(clientIndex);
                if (buf2 == null) buf2 = _server.IncomingDataBuffer;
                bodyBuf.Append(Encoding.UTF8.GetString(buf2, 0, n));
            }

            req.Body = bodyBuf.ToString();
            if (req.Body.Length > contentLength) req.Body = req.Body.Substring(0, contentLength);
            return req;
        }

        private static int IndexOfCrlfCrlf(StringBuilder sb)
        {
            int last = sb.Length - 4;
            for (int i = 0; i <= last; i++)
            {
                if (sb[i] == '\r' && sb[i + 1] == '\n' && sb[i + 2] == '\r' && sb[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        private static HttpRequest ParseHeaders(string raw)
        {
            // First line: "METHOD PATH HTTP/1.1"
            int firstNl = raw.IndexOf('\n');
            if (firstNl < 0) return null;
            var requestLine = raw.Substring(0, firstNl).TrimEnd('\r');
            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return null;

            var req = new HttpRequest
            {
                Method = parts[0].ToUpper(),
                Path = parts[1],
                Headers = new Dictionary<string, string>(),
            };

            int q = req.Path.IndexOf('?');
            if (q >= 0)
            {
                req.RawQuery = req.Path.Substring(q + 1);
                req.Path = req.Path.Substring(0, q);
            }

            var rest = raw.Substring(firstNl + 1);
            var lines = rest.Split('\n');
            foreach (var ln in lines)
            {
                var line = ln.TrimEnd('\r');
                if (line.Length == 0) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var k = line.Substring(0, colon).Trim().ToLower();
                var v = line.Substring(colon + 1).Trim();
                req.Headers[k] = v;
            }
            return req;
        }

        // ---------------- Response writers ----------------
        private void WriteSimple(uint clientIndex, int status, string contentType, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
            WriteBytes(clientIndex, status, contentType, bytes, false);
        }

        private void WriteBytes(uint clientIndex, int status, string contentType, byte[] body, bool cacheable)
        {
            try
            {
                if (body == null) body = new byte[0];
                var sb = new StringBuilder(256);
                sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(StatusText(status)).Append("\r\n");
                sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
                sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
                sb.Append("Connection: close\r\n");
                if (cacheable)
                    sb.Append("Cache-Control: public, max-age=60\r\n");
                else
                    sb.Append("Cache-Control: no-store\r\n");
                sb.Append("\r\n");
                var head = Encoding.UTF8.GetBytes(sb.ToString());

                SendRaw(clientIndex, head);
                if (body.Length > 0) SendRaw(clientIndex, body);
            }
            catch (Exception e)
            {
                ErrorLog.Warn("[http] write status={0} to {1}: {2}", status, clientIndex, e.Message);
            }
        }

        private bool SendRaw(uint clientIndex, byte[] data)
        {
            try
            {
                var err = _server.SendData(clientIndex, data, data.Length);
                return err == SocketErrorCodes.SOCKET_OK;
            }
            catch { return false; }
        }

        private void SafeDisconnect(uint clientIndex)
        {
            try { _server.Disconnect(clientIndex); } catch { }
        }

        private static string StatusText(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                case 500: return "Internal Server Error";
                default: return "Status";
            }
        }

        public void Dispose()
        {
            _stopping = true;
            try { _state.LedChanged    -= OnAnyStateChange; } catch { }
            try { _state.VolumeChanged -= OnVolumeChange;   } catch { }
            try { _state.MuteChanged   -= OnMuteChange;     } catch { }
            try { if (_server != null) _server.DisconnectAll(); } catch { }
            // TCPServer doesn't implement IDisposable on this SDK; DisconnectAll
            // is sufficient to release the bound port.
        }

        private sealed class HttpRequest
        {
            public string Method;
            public string Path;
            public string RawQuery;
            public Dictionary<string, string> Headers;
            public string Body;
        }
    }
}
