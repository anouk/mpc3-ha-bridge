using System.Collections.Generic;
using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronIO;
using Newtonsoft.Json;

namespace Mpc3WebPanel.Config
{
    // Persisted UI customization for the web panel:
    //   - PanelTitle: shown in the page header
    //   - Labels:   per-button friendly text rendered under the number
    //
    // Stored as JSON at <app-dir>/webpanel-config.json. We re-use the
    // bridge's pattern (CrestronIO file APIs + Newtonsoft) — both are
    // sandbox-allowed because Mpc3HaBridge already builds on them.
    public sealed class PanelConfig
    {
        [JsonProperty("title")]
        public string PanelTitle = "MPC3 Panel";

        // Keyed by button name: "power", "mute", "btn01".."btn10".
        // Missing keys are treated as empty (no label).
        [JsonProperty("labels")]
        public Dictionary<string, string> Labels = new Dictionary<string, string>();

        public static string ResolvePath()
        {
            // /User/ persists across `progload`; the slot-extracted dir
            // (/SIMPL/app01/) is wiped clean every time a new .cpz is
            // unzipped, which would lose user-saved labels on every deploy.
            // /User/ stays untouched between updates.
            return @"\User\mpc3-webpanel-config.json";
        }

        public static PanelConfig LoadOrDefault()
        {
            var path = ResolvePath();
            try
            {
                if (File.Exists(path))
                {
                    using (var r = new StreamReader(path, Encoding.UTF8))
                    {
                        var json = r.ReadToEnd();
                        var loaded = JsonConvert.DeserializeObject<PanelConfig>(json);
                        if (loaded != null)
                        {
                            if (loaded.Labels == null) loaded.Labels = new Dictionary<string, string>();
                            if (string.IsNullOrEmpty(loaded.PanelTitle)) loaded.PanelTitle = "MPC3 Panel";
                            return loaded;
                        }
                    }
                }
                else
                {
                    ErrorLog.Notice("[config] {0} not present - using defaults", path);
                }
            }
            catch (System.Exception e)
            {
                ErrorLog.Warn("[config] load failed: {0} - using defaults", e.Message);
            }
            return new PanelConfig();
        }

        // Atomic-ish save: write to a sibling .tmp then swap in. Crestron
        // CF doesn't have File.Replace, so a power-cut between Delete +
        // Copy could lose the file - the .tmp survives at least.
        public void Save()
        {
            var path = ResolvePath();
            var tmp = path + ".tmp";
            var json = JsonConvert.SerializeObject(this, Formatting.Indented);
            using (var w = new StreamWriter(tmp, false, Encoding.UTF8))
            {
                w.Write(json);
                w.Flush();
            }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            File.Copy(tmp, path);
            try { File.Delete(tmp); } catch { }
            ErrorLog.Notice("[config] saved to {0}", path);
        }

        // Hand-roll a small JSON projection so the web UI can request the
        // config without us needing a full JSON parser on the client. Same
        // shape as the persisted file but always defines every button name
        // so the client doesn't have to guess.
        public string ToWireJson()
        {
            var names = new string[] {
                "power", "mute",
                "btn01", "btn02", "btn03", "btn04", "btn05",
                "btn06", "btn07", "btn08", "btn09", "btn10",
            };
            var sb = new StringBuilder(256);
            sb.Append("{\"title\":").Append(JsonEscape(PanelTitle));
            sb.Append(",\"labels\":{");
            bool first = true;
            foreach (var n in names)
            {
                if (!first) sb.Append(',');
                first = false;
                string v;
                if (Labels == null || !Labels.TryGetValue(n, out v)) v = "";
                sb.Append('"').Append(n).Append("\":").Append(JsonEscape(v));
            }
            sb.Append("}}");
            return sb.ToString();
        }

        private static string JsonEscape(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
