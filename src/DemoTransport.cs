using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace RigolPower
{
    /// <summary>Simulated four channel scope so the program can be used without hardware. It behaves as measured on the real one.</summary>
    public sealed class DemoTransport : IScopeTransport
    {
        /// <summary>Selected with ":DEMO:SIGNal n". CH1/CH2 carry the signal, CH3/CH4 a 36 V direct current output. The motor uses all four: V R-T, I R, V S-T, I S.</summary>
        public static readonly string[] Signals = { "SMPS Adaptör", "Omik Yük", "Motor", "PWM İnverter", "AC 2 Hz", "AC 100 kHz", "DC 48 V", "3-Faz Motor" };
        public const int ThreePhase = 7;
        /// <summary>What a LISN gives to the scope, for the limits of the FFT page. Their numbers follow those of the signals above.</summary>
        public static readonly string[] Emissions = { "Filtreli Adaptör  ·  Hepsinden GEÇER", "LED Sürücü  ·  Hepsinden GEÇER", "Motor Sürücü  ·  Yalnız Class A GEÇER", "Filtresiz Adaptör  ·  KALIR" };
        public static readonly int FirstEmission = Signals.Length;
        private static readonly double[] Switching = { 65e3, 45e3, 16e3, 65e3 }; // Hz
        private static readonly string[] EmissionScales = { "1.000000E-02", "2.000000E-02", "2.000000E-01", "5.000000E-01" };
        private static readonly Lazy<float[]>[] Periods = { new Lazy<float[]>(() => Period(0)), new Lazy<float[]>(() => Period(1)), new Lazy<float[]>(() => Period(2)), new Lazy<float[]>(() => Period(3)) };
        private const int PeriodPoints = 65536;
        // One switching period, summed from its harmonics up to 30 MHz. Each has a chosen distance to the limit, so the result is known beforehand.
        private static float[] Period(int kind)
        {
            double[] sum = new double[PeriodPoints], first = { 72, 86, 100, 105 }, apart = { -16, -14, -15, 18 }, bump = { 4, 4, 3, 2 }, middle = { 12e6, 3e6, 8e6, 6e6 };
            for (int n = 1; n * Switching[kind] <= Detected.Highest; n++)
            {
                double f = n * Switching[kind], near = Math.Log(f / middle[kind]) / 0.25, level = f < Detected.Middle ? first[kind] - 12 * Math.Log(n, 2) : Emission.LimitAt(kind == 2 ? 1 : 2, 0, f) + apart[kind] + bump[kind] * Math.Exp(-near * near) + 2 * Math.Sin(n * 12.9898);
                double peak = Math.Sqrt(2) * 1e-6 * Math.Pow(10, level / 20), chance = Math.Sin(n * 78.233) * 43758.5453, phase = 2 * Math.PI * (chance - Math.Floor(chance)), turn = 2 * Math.PI * n / PeriodPoints, c = Math.Cos(turn), s = Math.Sin(turn), x = peak * Math.Cos(phase), y = peak * Math.Sin(phase);
                for (int k = 0; k < PeriodPoints; k++) { sum[k] += y; double next = x * c - y * s; y = x * s + y * c; x = next; }
            }
            return Array.ConvertAll(sum, v => (float)v);
        }
        // The emission swells with the mains voltage, a hundred times a second. That keeps the average about 7 dB below the quasi-peak.
        private static double Emitted(int kind, double t)
        {
            double turns = Switching[kind] * t, at = (turns - Math.Floor(turns)) * PeriodPoints, mains = Math.Sin(2 * Math.PI * 50 * t); int k = (int)at; float[] period = Periods[kind].Value; double low = period[k % PeriodPoints]; mains *= mains;
            return (low + (period[(k + 1) % PeriodPoints] - low) * (at - k)) * (0.1 + 0.9 * mains * mains);
        }
        // About 92 % of the input power of each signal at 36 V.
        private static readonly double[] OutputAmps = { 12.84, 19.11, 14.43, 13.89, 2.71, 1.92, 3.68, 0 };
        private const double CodesPerDiv = 7500, Middle = 32768;
        private readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<object> replies = new Queue<object>();
        private readonly HashSet<double> depths = new HashSet<double> { 1e3, 1e4, 1e5, 1e6, 1e7, 2.5e7, 5e7 };
        private readonly Random random = new Random();
        private readonly Stopwatch since = new Stopwatch();
        private string sweep = "AUTO"; // the real scope shows "SING" until the record is complete
        private bool single;
        private double begin; // signal time of the first sample
        private int errors;
        private string steady = "HRES"; // mode outside the roll mode, which comes back when that is left
        private bool Rolling { get { return !single && values[":TIMebase:ROLL"] == "1" && Number(":TIMebase:MAIN:SCALe") >= 0.05; } }

        public DemoTransport()
        {
            values["*IDN"] = "RIGOL TECHNOLOGIES,DHO1104 DEMO,DEMO0001,00.00.00"; values[":DEMO:SIGNal"] = "0";
            values[":ACQuire:MDEPth"] = "1.000E+06"; values[":ACQuire:TYPE"] = "HRES";
            values[":TIMebase:MAIN:SCALe"] = "2.000000E-2"; values[":TIMebase:ROLL"] = "1"; values[":TRIGger:SWEep"] = "AUTO"; values[":WAVeform:SOURce"] = "CHAN1"; values[":WAVeform:MODE"] = "NORM"; values[":WAVeform:FORMat"] = "BYTE";
            string[] probes = { "100", "10", "10", "10" };
            for (int i = 0; i < 4; i++)
            {
                string p = ":CHANnel" + (i + 1) + ":";
                values[p + "DISPlay"] = "1"; values[p + "PROBe"] = probes[i];
                values[p + "UNITs"] = i % 2 == 0 ? "VOLT" : "AMP"; values[p + "OFFSet"] = "0.000000E+00";
                values[p + "COUPling"] = "DC"; values[p + "BWLimit"] = i % 2 == 0 ? "OFF" : "20M"; values[p + "INVert"] = "0";
            }
            Wire(false);
        }

        // The four inputs all show the output of the LISN, without a probe.
        private void WireEmission(int kind) { for (int i = 1; i <= 4; i++) { values[":CHANnel" + i + ":SCALe"] = EmissionScales[kind]; values[":CHANnel" + i + ":OFFSet"] = "0.000000E+00"; values[":CHANnel" + i + ":PROBe"] = "1"; } }
        private void WireSignal(int signal, int was)
        {
            if (signal >= FirstEmission) { if (signal != was) WireEmission(signal - FirstEmission); return; } if (was < FirstEmission && (signal == ThreePhase) == (was == ThreePhase)) return;
            Wire(signal == ThreePhase); if (was >= FirstEmission) for (int i = 1; i <= 4; i++) values[":CHANnel" + i + ":PROBe"] = i == 1 ? "100" : "10";
        }
        private void Wire(bool motor) { string[] scales = motor ? new[] { "2.000000E+02", "5.000000E+00", "2.000000E+02", "5.000000E+00" } : new[] { "1.000000E+02", "2.000000E+00", "2.000000E+01", "5.000000E+00" }; for (int i = 0; i < 4; i++) { values[":CHANnel" + (i + 1) + ":SCALe"] = scales[i]; values[":CHANnel" + (i + 1) + ":OFFSet"] = "0.000000E+00"; } }
        private double Number(string key) { return Double.Parse(values[key], NumberStyles.Float, CultureInfo.InvariantCulture); }
        private static string Text(double value) { return value.ToString("0.000000E+00", CultureInfo.InvariantCulture); }
        public void Send(string commands) { foreach (string command in commands.Split('\n')) Execute(command); }
        private void Execute(string command)
        {
            if (command.Equals(":WAVeform:DATA?", StringComparison.OrdinalIgnoreCase)) { replies.Enqueue(Samples()); return; }
            if (command.EndsWith("?")) { replies.Enqueue(Answer(command.TrimEnd('?'))); return; }
            if (command == ":SINGle") { if (Status() != "WAIT") sweep = values[":TRIGger:SWEep"]; values[":TRIGger:SWEep"] = "SING"; single = true; begin = random.NextDouble() * 1000; since.Restart(); return; }
            if (command == ":RUN") { single = false; since.Reset(); return; }
            if (command == ":STOP") { if (!single) begin = random.NextDouble() * 1000; single = true; since.Reset(); return; }
            int space = command.IndexOf(' '); if (space < 0) return;
            string key = command.Substring(0, space), value = command.Substring(space + 1).Trim();
            if (key.Equals(":ACQuire:MDEPth", StringComparison.OrdinalIgnoreCase))
            {
                double points = Double.Parse(value, CultureInfo.InvariantCulture);
                if (value.IndexOf('E') < 0 && depths.Contains(points)) values[key] = points.ToString("0.000E+00", CultureInfo.InvariantCulture); else errors++;
            }
            else if (key.StartsWith(":CHANnel", StringComparison.OrdinalIgnoreCase) && key.EndsWith(":SCALe", StringComparison.OrdinalIgnoreCase))
            {
                double scale = Math.Max(1e-3, Math.Min(1000, Double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture))); string offset = key.Substring(0, 9) + ":OFFSet";
                values[offset] = Text(Number(offset) * scale / Number(key)); values[key] = Text(scale); // the trace keeps its place on the screen
            }
            else if (key.Equals(":DEMO:SIGNal", StringComparison.OrdinalIgnoreCase)) { int was = (int)Number(key); values[key] = value; WireSignal((int)Number(key), was); }
            else if (key.Equals(":ACQuire:TYPE", StringComparison.OrdinalIgnoreCase)) { values[key] = value; if (!Rolling) steady = value; }
            else if (key.Equals(":TIMebase:ROLL", StringComparison.OrdinalIgnoreCase)) { bool rolled = Rolling; values[key] = value; if (rolled && !Rolling) values[":ACQuire:TYPE"] = steady; }
            else { values[key] = value; if (key.Equals(":WAVeform:MODE", StringComparison.OrdinalIgnoreCase)) { values[":WAVeform:STARt"] = "1"; values[":WAVeform:STOP"] = Number(":ACQuire:MDEPth").ToString("0", CultureInfo.InvariantCulture); } }
        }

        private string Status()
        {
            if (!single) return "TD";
            if (since.IsRunning && since.Elapsed.TotalSeconds < 0.05 + Math.Min(0.5, 10 * Number(":TIMebase:MAIN:SCALe"))) return "WAIT";
            if (since.IsRunning) { since.Reset(); values[":TRIGger:SWEep"] = sweep; } return "STOP";
        }
        private double Interval { get { return Math.Max(5e-10, 10 * Number(":TIMebase:MAIN:SCALe") / Number(":ACQuire:MDEPth")); } }
        private int Source { get { string s = values[":WAVeform:SOURce"]; return s[s.Length - 1] - '0'; } }

        private string Answer(string key)
        {
            if (key.Equals(":SYSTem:ERRor", StringComparison.OrdinalIgnoreCase)) return errors-- > 0 ? "-222,\"Data out of range\"" : NoError();
            if (key.Equals(":ACQuire:SRATe", StringComparison.OrdinalIgnoreCase)) return Text(1 / Interval);
            if (key.Equals(":TRIGger:STATus", StringComparison.OrdinalIgnoreCase)) return Status();
            if (key.Equals(":WAVeform:PREamble", StringComparison.OrdinalIgnoreCase))
            {
                string channel = ":CHANnel" + Source; double step = Number(channel + ":SCALe") / CodesPerDiv, depth = Number(":ACQuire:MDEPth");
                return String.Join(",", "1", "2", (Number(":WAVeform:STOP") - Number(":WAVeform:STARt") + 1).ToString("0", CultureInfo.InvariantCulture), "1", Text(Interval), Text(-depth * Interval / 2), "0.000000", Text(step), Math.Round(Number(channel + ":OFFSet") / step).ToString("0", CultureInfo.InvariantCulture), "32768");
            }
            string value; return values.TryGetValue(key, out value) ? value : "";
        }
        private string NoError() { errors = 0; return "0,\"No error\""; }

        private byte[] Samples()
        {
            int channel = Source; long first = (long)Number(":WAVeform:STARt") - 1, count = (long)Number(":WAVeform:STOP") - first; int signal = (int)Number(":DEMO:SIGNal");
            double dt = Interval, step = Number(":CHANnel" + channel + ":SCALe") / CodesPerDiv, zero = Middle + Math.Round(Number(":CHANnel" + channel + ":OFFSet") / step); byte[] data = new byte[count * 2];
            int[] on = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(new[] { 1, 2, 3, 4 }, c => values[":CHANnel" + c + ":DISPlay"] == "1")); int from = ScopeSession.IsSafe(on) ? channel : Math.Max(1, Array.IndexOf(on, channel) + 1); // the real scope mixes them up as well
            for (long i = 0; i < count; i++)
            {
                double code = zero + Value(signal, from, begin + (first + i) * dt) / step + (random.NextDouble() + random.NextDouble() - 1) * 150; ushort word = (ushort)Math.Max(0, Math.Min(65535, Math.Round(code)));
                data[i * 2] = (byte)word; data[i * 2 + 1] = (byte)(word >> 8);
            }
            return data;
        }
        private static double Triangle(double turns) { double x = turns - Math.Floor(turns); return x < 0.5 ? 4 * x - 1 : 3 - 4 * x; }
        /// <summary>The noiseless signal in volts or amperes.</summary>
        public static double Value(int signal, int channel, double t)
        {
            if (signal >= FirstEmission) return Emitted(signal - FirstEmission, t);
            if (signal == ThreePhase) // 400 V between the lines, 6 A, 32 degrees behind
            {
                double w = 2 * Math.PI * 50 * t, third = 2 * Math.PI / 3, late = 32 * Math.PI / 180, line = 400 * Math.Sqrt(2), amps = 6 * Math.Sqrt(2);
                return channel == 1 ? line * Math.Sin(w - Math.PI / 6) : channel == 2 ? amps * Math.Sin(w - late) + 0.04 * amps * Math.Sin(5 * (w - late)) : channel == 3 ? line * Math.Sin(w - Math.PI / 2) : amps * Math.Sin(w - third - late) + 0.04 * amps * Math.Sin(5 * (w - third - late));
            }
            if (channel == 3) return 36 + 0.15 * Math.Sin(2 * Math.PI * 100 * t); if (channel == 4) return OutputAmps[signal] * (1 + 0.003 * Math.Sin(2 * Math.PI * 100 * t));
            double a = 2 * Math.PI * (signal == 4 ? 2 : signal == 5 ? 100000 : 50) * t; bool voltage = channel == 1; double degree = Math.PI / 180;
            switch (signal)
            {
                case 1: return (voltage ? 325 : 4.6) * Math.Sin(a);
                case 2: return voltage ? 325 * Math.Sin(a) : 4.2426 * Math.Sin(a - 35 * degree);
                case 3: double carrier = Triangle(5000 * t); return voltage ? (0.8 * Math.Sin(a) > carrier ? 300 : -300) : 5 * Math.Sin(a - 25 * degree) + 0.2 * carrier;
                case 4: return voltage ? 100 * Math.Sin(a) : 3 * Math.Sin(a - 45 * degree);
                case 5: return voltage ? 100 * Math.Sin(a) : 3 * Math.Sin(a - 60 * degree);
                case 6: return voltage ? 48 + 0.3 * Math.Sin(2 * a) : 3 + 0.1 * Math.Sin(2 * a);
                default:
                    if (voltage) return 325 * Math.Sin(a) + 6.5 * Math.Sin(3 * a) + 4.9 * Math.Sin(5 * a);
                    double s = Math.Sin(a); return Math.Sign(s) * 6 * Math.Max(0, (Math.Abs(s) - 0.8) / 0.2); // the capacitor is charged near the peaks only
            }
        }
        public string ReadLine() { if (replies.Count == 0) throw new IOException("No reply"); return (string)replies.Dequeue(); }
        public byte[] ReadBlock() { if (replies.Count == 0) throw new IOException("No reply"); return (byte[])replies.Dequeue(); }
        public void DiscardPending() { }
        public int ReadTimeout { set { } }
        public void Dispose() { }
    }
}