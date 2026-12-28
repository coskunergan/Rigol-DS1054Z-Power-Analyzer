using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RigolPower
{
    public enum ChannelRole { None, Voltage, Current }

    /// <summary>Key=value settings file. Dark theme and Turkish are the first-run defaults.</summary>
    public sealed class UserPreferences
    {
        private readonly string path;
        private readonly SortedDictionary<string, string> values = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public UserPreferences(string file)
        {
            path = file;
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int split = line.IndexOf('='); if (split > 0 && !line.StartsWith("SinglePoints=", StringComparison.Ordinal)) /* written by earlier versions */ values[line.Substring(0, split)] = line.Substring(split + 1);
                }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        public static UserPreferences LoadDefault()
        {
            return new UserPreferences(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiratDeveci", "RigolPowerAnalyzer", "preferences.ini"));
        }

        private string Get(string key, string fallback) { string value; return values.TryGetValue(key, out value) && value.Length > 0 ? value : fallback; }
        private bool Get(string key, bool fallback) { bool value; return Boolean.TryParse(Get(key, ""), out value) ? value : fallback; }

        public bool Dark { get { return Get("Dark", true); } set { values["Dark"] = value.ToString(); } }
        public bool English { get { return Get("English", false); } set { values["English"] = value.ToString(); } }
        public string Host { get { return Get("Host", "192.168.1.35"); } set { values["Host"] = (value ?? "").Replace("\r", "").Replace("\n", "").Trim(); } }
        /// <summary>Folder of the last saved picture or recording; empty until the user has chosen one.</summary>
        public string SaveFolder { get { return Get("SaveFolder", ""); } set { values["SaveFolder"] = value; } }
        /// <summary>Channels of the power page: 0 is "none", -1 the first one with the matching role.</summary>
        public int VoltageChannel { get { return Demo ? demoVoltage : Channel("VoltageChannel"); } set { if (Demo) demoVoltage = value; else values["VoltageChannel"] = value.ToString(CultureInfo.InvariantCulture); } }
        public int CurrentChannel { get { return Demo ? demoCurrent : Channel("CurrentChannel"); } set { if (Demo) demoCurrent = value; else values["CurrentChannel"] = value.ToString(CultureInfo.InvariantCulture); } }
        private int demoVoltage = -1, demoCurrent = -1;
        /// <summary>Set while the demo scope is connected: its channels are wired V, I, V, I, whatever the real scope uses. Not stored.</summary>
        public bool Demo;
        /// <summary>Curve below the waveforms: 0 active, 1 apparent, 2 both.</summary>
        public int PowerCurve { get { int value; return Int32.TryParse(Get("PowerCurve", ""), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 2 ? value : 2; } set { values["PowerCurve"] = value.ToString(CultureInfo.InvariantCulture); } }
        private int Channel(string key) { int value; return Int32.TryParse(Get(key, ""), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 4 ? value : -1; }
        private int Number(string key, int fallback, int most) { int value; return Int32.TryParse(Get(key, ""), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= most ? value : fallback; }
        private void Number(string key, int value) { values[key] = value.ToString(CultureInfo.InvariantCulture); }
        /// <summary>Harmonics page: signal, standard with a class of its own, unit, axis and highest order.</summary>
        public bool HarmonicVoltage { get { return Get("HarmonicVoltage", false); } set { values["HarmonicVoltage"] = value.ToString(); } }
        public int HarmonicStandard { get { return Number("HarmonicStandard", 1, HarmonicLimits.Standards.Length - 1); } set { Number("HarmonicStandard", value); } }
        public int HarmonicClass { get { return Number("HarmonicClass" + HarmonicStandard, 0, 3); } set { Number("HarmonicClass" + HarmonicStandard, value); } }
        public bool HarmonicRms { get { return Get("HarmonicRms", false); } set { values["HarmonicRms"] = value.ToString(); } }
        public bool HarmonicStacked { get { return Get("HarmonicStacked", false); } set { values["HarmonicStacked"] = value.ToString(); } }
        public bool HarmonicLog { get { return Get("HarmonicLog", false); } set { values["HarmonicLog"] = value.ToString(); } }
        public int HarmonicOrders { get { return Number("HarmonicOrders", 40, 100); } set { Number("HarmonicOrders", value); } }
        /// <summary>FFT page: channel (0 is that of the power page), points (0 is automatic), window, unit and visible frequencies (0 to 0 is everything).</summary>
        public int FftChannel { get { return Number("FftChannel", 0, 4); } set { Number("FftChannel", value); } }
        public int FftSize { get { return Number("FftSize", 0, FftMath.Largest); } set { Number("FftSize", value); } }
        public int FftWindow { get { return Number("FftWindow", 1, FftMath.Windows.Length - 1); } set { Number("FftWindow", value); } }
        public int FftUnit { get { return Number("FftUnit", 1, 3); } set { Number("FftUnit", value); } }
        public int EmissionStandard { get { return Number("EmissionStandard", 0, Emission.Names.Length - 1); } set { Number("EmissionStandard", value); } }
        public double FftFrom { get { return Frequency("FftFrom"); } set { values["FftFrom"] = value.ToString("R", CultureInfo.InvariantCulture); } }
        public double FftTo { get { return Frequency("FftTo"); } set { values["FftTo"] = value.ToString("R", CultureInfo.InvariantCulture); } }
        private double Frequency(string key) { double value; return Double.TryParse(Get(key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0 && value < 1e12 ? value : 0; }
        private readonly Dictionary<string, int[]> demoChannels = new Dictionary<string, int[]>();
        /// <summary>The four channels of the efficiency or the three phase page. Those of the demo are not stored.</summary>
        public int[] GetChannels(string page)
        {
            int[] found; if (Demo) return demoChannels.TryGetValue(page, out found) ? (int[])found.Clone() : new[] { 1, 2, 3, 4 }; int n = 0; found = Get(page + "Channels", "").Split(',').Select(x => Int32.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : 0).ToArray(); return found.Length == 4 && found.All(c => c >= 1 && c <= 4) ? found : new[] { 1, 2, 3, 4 };
        }
        public void SetChannels(string page, int[] channels) { if (Demo) demoChannels[page] = (int[])channels.Clone(); else values[page + "Channels"] = String.Join(",", channels); }
        /// <summary>Unlike everything else this is not stored: the program always starts with 1M, long records are slow. A choice holds until the program is closed.</summary>
        public long SinglePoints = 1000000;
        public ChannelRole GetRole(int channel)
        {
            ChannelRole role; ChannelRole fallback = channel % 2 == 1 ? ChannelRole.Voltage : ChannelRole.Current; if (Demo) return fallback;
            return Enum.TryParse(Get("Role" + channel, ""), out role) && Enum.IsDefined(typeof(ChannelRole), role) ? role : fallback;
        }
        public void SetRole(int channel, ChannelRole role) { if (!Demo) values["Role" + channel] = role.ToString(); }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temporary = path + ".tmp";
            File.WriteAllLines(temporary, values.Select(v => v.Key + "=" + v.Value), new UTF8Encoding(true));
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
    }
}
