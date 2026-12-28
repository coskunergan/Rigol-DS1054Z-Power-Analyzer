using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RigolPower
{
    /// <summary>Amplitude spectrum of one channel: rms value per line, line k at k * Step hertz. Line 0 is the direct part.</summary>
    public sealed class Spectrum
    {
        public PowerResult Result; public Wave Wave; public float[] Rms; public Blocks Blocks; public double Step; public int Size, Window, Averages;
        /// <summary>Strongest line, and a level that nine tenths of the lines exceed; both for the scale.</summary>
        public double Strongest, Floor;
        /// <summary>Lines that stand clearly above the noise around them, by frequency; and the strongest of them, to be visited one after the other.</summary>
        public int[] Peaks, Tour;
        public double Top { get { return (Rms.Length - 1) * Step; } }
        public bool Current { get { return Wave.Unit == "A"; } }
        /// <summary>Strongest line in a part of the spectrum without the direct part, or -1. A real top is preferred to the slope of one outside.</summary>
        public int Peak(double from, double to)
        {
            int a = Math.Max(1, (int)Math.Ceiling(from / Step - 1e-6)), b = Math.Min(Rms.Length - 1, (int)Math.Floor(to / Step + 1e-6)), best = -1, any = -1;
            for (int k = a; k <= b; k++) { float x = Rms[k]; if (any < 0 || x > Rms[any]) any = k; if ((best < 0 || x > Rms[best]) && (k == 1 || x >= Rms[k - 1]) && (k == Rms.Length - 1 || x >= Rms[k + 1])) best = k; } return best >= 0 ? best : any;
        }
        /// <summary>Frequency of a top, finer than the lines: the balance point of the power that the window spreads around it. Without a window the two highest lines tell it.</summary>
        public double Fine(int k)
        {
            if (k < 1 || k >= Rms.Length - 1) return k * Step; double sum = 0, turn = 0; if (Window == 0) { bool up = Rms[k + 1] > Rms[k - 1]; double side = up ? Rms[k + 1] : Rms[k - 1]; return (k + (up ? 1 : -1) * side / Math.Max(1e-30, Rms[k] + side)) * Step; }
            int reach = Math.Min(FftMath.Reach(Window), Math.Min(k - 1, Rms.Length - 1 - k)); for (int d = -reach; d <= reach; d++) { double p = (double)Rms[k + d] * Rms[k + d]; sum += p; turn += d * p; } return (k + (sum > 0 ? Math.Max(-0.6, Math.Min(0.6, turn / sum)) : 0)) * Step;
        }
    }

    public enum LevelUnit { Rms, DBV, DBm, DBuV }

    public static class FftMath
    {
        public const int Smallest = 1024, Largest = 1 << 22;
        public const double Ohms = 50; // reference of dBm
        private const long MostSamples = 1 << 24; // for the average; keeps the longest records below about a second
        public static readonly string[] Windows = { "Dikdörtgen", "Hann", "Hamming", "Blackman-Harris", "Flat Top" };
        private static readonly double[][] Terms = { new[] { 1.0 }, new[] { 0.5, 0.5 }, new[] { 0.54, 0.46 }, new[] { 0.35875, 0.48829, 0.14128, 0.01168 }, new[] { 0.21557895, 0.41663158, 0.277263158, 0.083578947, 0.006947368 } };

        /// <summary>Lines on each side that belong to a tone.</summary>
        internal static int Reach(int window) { return Terms[window].Length; }
        /// <summary>Points really used: a power of two that the record can fill. Zero asks for as many as possible.</summary>
        public static int SizeFor(int samples, int wanted) { int most = 1; while (most * 2L <= Math.Min(samples, Largest)) most *= 2; return wanted > 0 ? Math.Min(wanted, most) : most; }

        /// <summary>
        /// Every line shows the rms value of a sine at that frequency, whatever the window. When the record is longer than the
        /// FFT, pieces that overlap by half are averaged as power: the noise becomes steady and nothing of the record is ignored.
        /// </summary>
        public static Spectrum Calculate(PowerResult result, Wave w, int wanted, int window, CancellationToken stop)
        {
            int n = w.Codes.Length, size = SizeFor(n, wanted), half = size / 2; if (size < 16) return null; int pieces = (int)Math.Min((n - size) / half + 1, Math.Max(1, MostSamples / size));
            double sum = 0; for (int k = 0; k < n; k++) sum += w.Codes[k]; double mean = sum / n; // taken out first, otherwise the window spreads it over its neighbours
            double[] weight = new double[size], cos, sin; double[] terms = Terms[window]; PowerMath.Turns(size, out cos, out sin);
            Parallel.For(0, size, k => { double x = terms[0], sign = -1; for (int t = 1; t < terms.Length; t++, sign = -sign) { int at = (int)((long)k * t % size); x += sign * terms[t] * (at < half ? cos[at] : -cos[at - half]); } weight[k] = x; }); double gain = weight.Sum();
            // Two real pieces go through one complex FFT, one of them as the imaginary part; the sum of their powers comes out directly.
            double[] power = new double[half + 1]; ParallelOptions options = new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = size > 1 << 19 ? 2 : Environment.ProcessorCount };
            Parallel.For(0, (pieces + 1) / 2, options, () => new[] { new double[size], new double[size], new double[half + 1] }, (pair, loop, own) =>
            {
                double[] re = own[0], im = own[1], add = own[2]; Action<double[], int> fill = (to, piece) => { if (piece >= pieces) { Array.Clear(to, 0, size); return; } int from = pieces == 1 ? 0 : (int)((long)piece * (n - size) / (pieces - 1)); for (int k = 0; k < size; k++) to[k] = (w.Codes[from + k] - mean) * weight[k]; };
                fill(re, 2 * pair); fill(im, 2 * pair + 1); PowerMath.Fft(re, im, cos, sin); for (int k = 0; k <= half; k++) { int m = (size - k) & (size - 1); add[k] += (re[k] * re[k] + im[k] * im[k] + re[m] * re[m] + im[m] * im[m]) / 2; } return own;
            }, own => { lock (power) for (int k = 0; k <= half; k++) power[k] += own[2][k]; });
            stop.ThrowIfCancellationRequested(); double scale = 1 / (pieces * gain * gain), level = (mean - w.Zero) * w.Step; Spectrum s = new Spectrum { Result = result, Wave = w, Size = size, Window = window, Averages = pieces, Step = 1 / (size * w.Interval), Rms = new float[half + 1] };
            for (int k = 0; k <= half; k++) s.Rms[k] = (float)(Math.Sqrt(power[k] * scale * (k == 0 || k == half ? 1 : 2)) * w.Step); double rest = s.Rms[0]; s.Rms[0] = (float)Math.Sqrt(level * level + (double)s.Rms[0] * s.Rms[0]);
            int skip = Math.Max(1, half / 8192); float[] some = Enumerable.Range(0, half / skip).Select(k => s.Rms[1 + k * skip]).OrderBy(x => x).ToArray(); s.Floor = some[some.Length / 10]; s.Strongest = s.Rms.Max(); FindPeaks(s, rest); s.Blocks = new Blocks(k => s.Rms[k], s.Rms.Length); return s;
        }

        // The level that three tenths of the lines stay below: tones do not move it, even when there are many.
        private static float Low(float[] rms, int from, int to) { int skip = Math.Max(1, (to - from) / 1024); float[] some = Enumerable.Range(0, (to - from + skip - 1) / skip).Select(k => rms[from + k * skip]).OrderBy(x => x).ToArray(); return some[some.Length * 3 / 10]; }
        private const int MostPeaks = 2000, LongestTour = 50; private const double TourDepth = 1e-3; // 60 dB below the strongest
        /// <summary>
        /// The noise is not the same everywhere, so every line is compared with its own neighbourhood: blocks that grow with the
        /// frequency. The limit is the height that the noise itself does not reach among millions of lines; averages lower it.
        /// </summary>
        private static void FindPeaks(Spectrum s, double direct)
        {
            float[] rms = s.Rms; int n = rms.Length, reach = Reach(s.Window) + 1; double factor = 1.4 + 5.6 / Math.Sqrt(s.Averages); System.Collections.Generic.List<int> found = new System.Collections.Generic.List<int>();
            for (int from = 1; from < n;)
            {
                int wide = Math.Max(16, from / 2), to = n - from < 2 * wide ? n : from + wide, end = Math.Min(n, Math.Max(to, from + 128)); double limit = factor * Math.Max(Low(rms, from, to), Low(rms, from, end)); // a few lines alone would be a poor sample of the noise
                for (int k = from; k < to; k++) { float x = rms[k]; if (!(x > limit) || k <= reach && x < 2 * direct) continue; /* what is left of the direct part spreads as well */ bool top = true; for (int d = 1; d <= reach && top; d++) { float a = k - d < 1 ? 0 : rms[k - d], b = k + d >= n ? 0 : rms[k + d]; top = x > a && x >= b && (d < reach || x > 2 * Math.Max(a, b)); } if (top) found.Add(k); } from = to;
            }
            // A strong tone that wavers has a foot that falls with the distance; small tops on it are not tones of their own.
            const int Foot = 20; const double Slope = 10; int[] all = found.ToArray(); s.Peaks = all.Where((k, i) => { for (int j = i - 1; j >= 0 && k - all[j] <= Foot; j--) if (rms[all[j]] > Slope * (k - all[j]) * rms[k]) return false; for (int j = i + 1; j < all.Length && all[j] - k <= Foot; j++) if (rms[all[j]] > Slope * (all[j] - k) * rms[k]) return false; return true; }).OrderByDescending(k => rms[k]).Take(MostPeaks).OrderBy(k => k).ToArray();
            double least = s.Peaks.Length == 0 ? 0 : s.Peaks.Max(k => rms[k]) * TourDepth; s.Tour = s.Peaks.Where(k => rms[k] >= least).OrderByDescending(k => rms[k]).Take(LongestTour).OrderBy(k => k).ToArray();
        }

        // ----- levels and texts -----
        /// <summary>dBV for a voltage, dBA for a current; dBm is the power that voltage or current would give in 50 ohms.</summary>
        public static double Level(double rms, LevelUnit unit, bool current)
        {
            if (unit == LevelUnit.Rms) return rms; double db = 20 * Math.Log10(Math.Max(rms, 1e-12)); return unit == LevelUnit.DBV ? db : unit == LevelUnit.DBuV ? db + 120 : db + 10 * Math.Log10((current ? Ohms : 1 / Ohms) * 1000);
        }
        public static string UnitName(LevelUnit unit, bool current) { return unit == LevelUnit.DBm ? "dBm" : unit == LevelUnit.DBuV ? (current ? "dBµA" : "dBµV") : unit == LevelUnit.DBV ? (current ? "dBA" : "dBV") : current ? "Arms" : "Vrms"; }
        public static string LevelText(double rms, LevelUnit unit, bool current) { return unit == LevelUnit.Rms ? Units.Four(rms, UnitName(unit, current)) : Level(rms, unit, current).ToString("0.00", I18n.Culture) + " " + UnitName(unit, current); }
        /// <summary>A frequency with as many digits as a given step needs, so that a small span far up stays readable.</summary>
        public static string FrequencyText(double hertz, double step)
        {
            double size = Math.Max(Math.Abs(hertz), step); if (!(size > 0)) return "0 Hz"; int p = Math.Max(-1, Math.Min(3, (int)Math.Floor(Math.Log10(size * 1.0000001) / 3))); double unit = Math.Pow(1000, p); int digits = Math.Max(0, Math.Min(9, (int)Math.Ceiling(-Math.Log10(step / unit) - 1e-9)));
            double shown = Math.Round(hertz / unit, digits); if (shown == 0) return "0 Hz"; if (Math.Abs(shown) >= 1000 && p < 3) return FrequencyText(shown * unit, step); /* 999,999 has become 1000 */ return shown.ToString(digits == 0 ? "0" : "0." + new string('#', digits), I18n.Culture) + " " + new[] { "m", "", "k", "M", "G" }[p + 1] + "Hz";
        }
        /// <summary>Only the number, for a field that has its unit beside it.</summary>
        public static string NumberText(double hertz, double step, double unit) { int digits = Math.Max(0, Math.Min(9, (int)Math.Ceiling(-Math.Log10(Math.Max(step, 1e-6) / unit) - 1e-9))); double shown = Math.Round(hertz / unit, digits); return shown == 0 ? "0" : shown.ToString(digits == 0 ? "0" : "0." + new string((char)35, digits), I18n.Culture); }
        /// <summary>Reads "50", "1,5k", "2.5 MHz". Between groups of three digits without a prefix a foreign decimal sign is a thousands sign: 500.000 is half a million in Turkish.</summary>
        public static bool TryFrequency(string text, out double hertz)
        {
            hertz = 0; string s = (text ?? "").Replace(" ", "").Replace("\u00A0", ""); if (s.EndsWith("Hz", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 2); double factor = 1; if (s.Length == 0) return false;
            int at = "mkKMgG".IndexOf(s[s.Length - 1]); if (at >= 0) { factor = new[] { 1e-3, 1e3, 1e3, 1e6, 1e9, 1e9 }[at]; s = s.Substring(0, s.Length - 1); }
            int comma = s.LastIndexOf(','), dot = s.LastIndexOf('.'); char point = comma > dot ? ',' : '.', other = point == ',' ? '.' : ','; string[] parts = s.Split(point); bool groups = parts.Length > 1 && parts[0].Length >= 1 && parts[0].Length <= 3 && parts.Skip(1).All(p => p.Length == 3);
            if (comma >= 0 && dot >= 0) { s = s.Replace(other.ToString(), ""); if (parts.Length > 2) return false; }
            else if (parts.Length > 2) { if (!groups) return false; s = s.Replace(point.ToString(), ""); }
            else if (groups && at < 0 && parts[0] != "0" && I18n.Culture.NumberFormat.NumberDecimalSeparator[0] != point) s = s.Replace(point.ToString(), "");
            double value; if (!Double.TryParse(s.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return false; hertz = value * factor; return true;
        }
    }
}
