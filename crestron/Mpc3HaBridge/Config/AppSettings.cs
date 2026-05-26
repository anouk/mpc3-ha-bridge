using System.Text;
using Crestron.SimplSharp;
using Crestron.SimplSharp.CrestronIO;
using Newtonsoft.Json;

namespace Mpc3HaBridge.Config
{
    // Loaded from /user/appsettings.json on the processor.
    // If missing or unreadable, falls back to safe defaults so the program still
    // boots and at least exposes buttons via console; admin can SCP a real file
    // and reboot the program slot to apply.
    public sealed class AppSettings
    {
        [JsonProperty("DeviceId")]
        public string DeviceId = "mpc3-302";

        [JsonProperty("FriendlyName")]
        public string FriendlyName = "MPC3 Controller";

        [JsonProperty("Mqtt")]
        public MqttSettings Mqtt = new MqttSettings();

        [JsonProperty("Rest")]
        public RestSettings Rest = new RestSettings();

        [JsonProperty("Volume")]
        public VolumeSettings Volume = new VolumeSettings();

        public static string ResolvePath()
        {
            var dir = Directory.GetApplicationDirectory();
            return Path.Combine(dir.Contains("/user") ? "/user" : dir, "appsettings.json");
        }

        public static AppSettings LoadOrDefault()
        {
            var path = ResolvePath();

            try
            {
                if (File.Exists(path))
                {
                    using (var reader = new StreamReader(path, Encoding.UTF8))
                    {
                        var json = reader.ReadToEnd();
                        var loaded = JsonConvert.DeserializeObject<AppSettings>(json);
                        if (loaded != null) return loaded;
                    }
                }
                else
                {
                    ErrorLog.Warn("[settings] {0} not found - using defaults", path);
                }
            }
            catch (System.Exception e)
            {
                ErrorLog.Warn("[settings] load failed: {0} - using defaults", e.Message);
            }
            return new AppSettings();
        }

        // Atomic-ish save: write the new content to a sibling .tmp file and
        // then File.Copy/replace. The Crestron filesystem doesn't support
        // File.Replace, so a power-cut between Delete + Move would lose the
        // file. The .tmp survives a partial write at least.
        public void Save()
        {
            var path = ResolvePath();
            var tmp = path + ".tmp";
            var json = JsonConvert.SerializeObject(this, Formatting.Indented);
            using (var writer = new StreamWriter(tmp, false, Encoding.UTF8))
            {
                writer.Write(json);
                writer.Flush();
            }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            File.Copy(tmp, path);
            try { File.Delete(tmp); } catch { }
            ErrorLog.Notice("[settings] saved to {0}", path);
        }
    }

    public sealed class MqttSettings
    {
        [JsonProperty("Enabled")]
        public bool Enabled = true;

        [JsonProperty("Host")]
        public string Host = "";

        [JsonProperty("Port")]
        public int Port = 1883;

        [JsonProperty("Username")]
        public string Username = "";

        [JsonProperty("Password")]
        public string Password = "";

        // All MQTT topics for this device live under <BaseTopic>/<DeviceId>/...
        [JsonProperty("BaseTopic")]
        public string BaseTopic = "mpc3";

        // HA's MQTT discovery prefix. "homeassistant" is the default; only
        // change it if you've overridden discovery_prefix in HA's config.
        [JsonProperty("DiscoveryPrefix")]
        public string DiscoveryPrefix = "homeassistant";

        [JsonProperty("KeepAliveSeconds")]
        public int KeepAliveSeconds = 30;
    }

    public sealed class RestSettings
    {
        [JsonProperty("Enabled")]
        public bool Enabled = true;

        // Crestron CWS routes are registered relative to the processor's
        // built-in web server, served at http://<processor-ip>/cws/<RoutePrefix>/...
        [JsonProperty("RoutePrefix")]
        public string RoutePrefix = "api";
    }

    public sealed class VolumeSettings
    {
        // 0..100 from the user's perspective. Internally the MPC3 volume sig is
        // a 0..65535 ushort - DeviceState handles the conversion.
        [JsonProperty("DefaultLevel")]
        public int DefaultLevel = 50;
    }
}
