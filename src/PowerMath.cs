using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace RigolPower
{
    public sealed class SignalResult
    {
        public Wave Wave;
        public double Rms, Mean, Max, Min, Thd = Double.NaN, Phase; // phase of the fundamental as a sine at the window start, radians
        public double[] Harmonics = new double[0], Phases = new double[0]; // rms values, and radians like Phase; index 0 is the fundamental
        public bool Alternating, Clipped, Small;
        public double Peak { get { return Math.Max(Math.Abs(Max), Math.Abs(Min)); } }
        public double Crest { get { return Rms > 0 ? Peak / Rms : Double.NaN; } }
        public double Fundamental { get { return Harmonics.Length > 0 ? Harmonics[0] : Double.NaN; } }
    }
    /// <summary>Lowest and highest value per column, ready to be drawn. With X (0 to 1) these are single points instead of columns.</summary>
    public sealed class Trace { public float[] Low, High, X; }
    /// <summary>Lowest and highest value of every 256 samples, prepared together with a result. Without them each picture of a record of 25 million points stopped the window for half a second.</summary>
    public sealed class Blocks
    {
        public const int Size = 256; public readonly float[] Low, High;
        public Blocks(Func<int, double> value, int total)
        {
            int n = total / Size; Low = new float[n]; High = new float[n]; const int Part = 64; // a task per block would cost more than the block
            Parallel.For(0, (n + Part - 1) / Part, p => { for (int b = p * Part; b < Math.Min(n, (p + 1) * Part); b++) { double low = Double.MaxValue, high = Double.MinValue; for (int k = b * Size; k < (b + 1) * Size; k++) { double x = value(k); if (x < low) low = x; if (x > high) high = x; } Low[b] = (float)low; High[b] = (float)high; } });
        }
    }

    public sealed class PowerResult
    {
        public SignalResult Voltage, Current;
        public double Frequency = Double.NaN, Interval, P = Double.NaN, S = Double.NaN, Q = Double.NaN, PF = Double.NaN, Phi = Double.NaN; // phi in degrees, positive when the current lags
        public int Cycles, Points, First, Count; // the values belong to Count samples from First on: whole periods
        public double Screen; // seconds on the screen of the scope
        public string Mode = ""; // acquisition mode of the scope
        public DateTime Taken = DateTime.Now;
        public string Device = ""; // model and serial number
        public bool Demo, Opened; // origin of the record; it stays with the result after the scope is gone. Opened: read from a file
        /// <summary>The whole record; gives the vertical scale, which stays while zooming.</summary>
        public Trace VoltageTrace, CurrentTrace, PowerTrace, ApparentTrace; public Blocks VoltageBlocks, CurrentBlocks, PowerBlocks;
        public bool Alternating { get { return Cycles > 0; } }
        public double CosPhi { get { return Double.IsNaN(Phi) ? Double.NaN : Math.Cos(Phi * Math.PI / 180); } }
    }

    /// <summary>
    /// All values come from the samples on the PC, over whole periods. The basic frequency is unknown and may be anything
    /// from a fraction of a hertz to megahertz, so it is searched in the spectrum and then refined.
    /// </summary>
    public static class PowerMath
    {
        public const int HarmonicCount = 100, ThdOrders = 50, Columns = 2000;
        private const int LongestHarmonicWindow = 2000000;

        /// <summary>The whole periods used for the calculation, in samples. Period is 0 for direct current.</summary>
        public sealed class Window { public double Start, Length, Period; public int Cycles; }
        /// <summary>The first channel with a basic wave gives the period.</summary>
        public static Window FindWindow(params Wave[] waves)
        {
            Wave[] all = waves.Where(w => w != null).ToArray(); Window found = new Window { Length = all[0].Codes.Length }; double total = found.Length, period = 0, phase; Wave reference = null; foreach (Wave w in all) if (period == 0) { period = FindPeriod(w); reference = w; } if (period <= 0) return found;
            // Begin at a rising zero crossing of the basic wave, so that the picture stands still.
            HarmonicRms(reference, 0, Math.Min(Math.Floor(total / period + 1e-6) * period, total), period, 1, out phase); found.Start = Mod(-phase / (2 * Math.PI), 1) * period; if (total - found.Start < period) found.Start = 0;
            found.Period = period; found.Cycles = (int)Math.Floor((total - found.Start) / period + 1e-6); found.Length = Math.Min(found.Cycles * period, total - found.Start); return found;
        }
        /// <summary>Mean product of two channels over a window.</summary>
        public static double Product(Wave a, Wave b, Window window) { return Average(a, b, window.Start, window.Length); }

        public static PowerResult Analyze(Wave v, Wave i, Window shared = null)
        {
            if (v == null && i == null) throw new ArgumentException("no signal"); Wave any = v ?? i;
            if (v != null && i != null && v.Codes.Length != i.Codes.Length) throw new ArgumentException("records differ in length");
            Window window = shared ?? FindWindow(v, i); double start = window.Start, length = window.Length, period = window.Period; PowerResult result = new PowerResult { Interval = any.Interval, Points = any.Codes.Length, Cycles = window.Cycles }; if (period > 0) result.Frequency = 1 / (period * any.Interval);
            Parallel.Invoke(() => { if (v != null) result.Voltage = Signal(v, start, length, period); }, () => { if (i != null) result.Current = Signal(i, start, length, period); });
            if (v != null && i != null)
            {
                result.P = Average(v, i, start, length); result.S = result.Voltage.Rms * result.Current.Rms; result.PF = result.S > 0 ? result.P / result.S : Double.NaN;
                if (result.Voltage.Alternating && result.Current.Alternating)
                {
                    result.Phi = (Mod((result.Voltage.Phase - result.Current.Phase) / (2 * Math.PI) + 0.5, 1) - 0.5) * 360;
                    result.Q = Math.Sqrt(Math.Max(0, result.S * result.S - result.P * result.P)) * (result.Phi < -0.5 ? -1 : 1); // around zero the sign would be noise
                }
            }
            int all = any.Codes.Length; result.First = (int)Math.Ceiling(start); result.Count = Math.Min((int)Math.Ceiling(length), all - result.First); result.Screen = any.Span > 0 ? any.Span : all * any.Interval;
            if (v != null) result.VoltageTrace = Slice(k => v[k], all, 0, all, Columns, result.VoltageBlocks = new Blocks(k => v[k], all)); if (i != null) result.CurrentTrace = Slice(k => i[k], all, 0, all, Columns, result.CurrentBlocks = new Blocks(k => i[k], all)); if (v != null && i != null) { result.PowerTrace = Slice(k => v[k] * i[k], all, 0, all, Columns, result.PowerBlocks = new Blocks(k => v[k] * i[k], all)); result.ApparentTrace = Apparent(v, i, 0, all, period); }
            return result;
        }
        private static double Mod(double x, double m) { double r = x % m; return r < 0 ? r + m : r; }

        private static SignalResult Signal(Wave w, double start, double length, double period)
        {
            SignalResult s = new SignalResult { Wave = w }; int a = (int)Math.Ceiling(start), n = Math.Min((int)Math.Ceiling(length), w.Codes.Length - a); double part = 1 - (n - Math.Min(length, n)), sum = 0, squares = 0; ushort low = UInt16.MaxValue, high = 0;
            for (int k = 0; k < n; k++) { ushort code = w.Codes[a + k]; if (code < low) low = code; if (code > high) high = code; double x = code - w.Zero, weight = k == n - 1 ? part : 1; sum += x * weight; squares += x * x * weight; }
            double total = n - 1 + part; s.Mean = sum / total * w.Step; s.Rms = Math.Sqrt(squares / total) * w.Step; s.Min = (low - w.Zero) * w.Step; s.Max = (high - w.Zero) * w.Step;
            s.Clipped = low == 0 || high == UInt16.MaxValue; s.Small = high - low < Wave.CodesPerDiv && Math.Max(Math.Abs(low - w.Zero), Math.Abs(high - w.Zero)) < Wave.CodesPerDiv;
            if (period <= 0) return s;
            int most = (int)Math.Min(HarmonicCount, Math.Floor(period / 2 - 1e-6)); if (most < 1) return s;
            double window = length > LongestHarmonicWindow ? Math.Max(1, Math.Floor(LongestHarmonicWindow / period)) * period : length; double[] rms = new double[most], phases = new double[most];
            Parallel.For(0, most, h => { rms[h] = HarmonicRms(w, start, window, period, h + 1, out phases[h]); });
            // A channel without a basic wave (noise, plain direct current) has neither phase nor distortion.
            double alternating = Math.Sqrt(Math.Max(0, s.Rms * s.Rms - s.Mean * s.Mean)); s.Phase = phases[0]; s.Harmonics = rms; s.Phases = phases;
            s.Alternating = rms[0] > 0.05 * alternating && rms[0] > 0.02 * Math.Abs(s.Mean) && rms[0] > 0.004 * Wave.CodesPerDiv * w.Step;
            if (s.Alternating) s.Thd = Math.Sqrt(rms.Take(ThdOrders).Skip(1).Sum(x => x * x)) / rms[0] * 100; return s;
        }
        private static double Average(Wave v, Wave i, double start, double length)
        {
            int a = (int)Math.Ceiling(start), n = Math.Min((int)Math.Ceiling(length), v.Codes.Length - a); double part = 1 - (n - Math.Min(length, n)), sum = 0;
            for (int k = 0; k < n; k++) sum += (v.Codes[a + k] - v.Zero) * (i.Codes[a + k] - i.Zero) * (k == n - 1 ? part : 1);
            return sum / (n - 1 + part) * v.Step * i.Step;
        }
        /// <summary>Rms value of one harmonic over a window of whole periods; phase is that of a sine at the window start.</summary>
        private static double HarmonicRms(Wave w, double start, double length, double period, int order, out double phase)
        {
            int a = (int)Math.Ceiling(start), n = Math.Min((int)Math.Ceiling(length), w.Codes.Length - a); double part = 1 - (n - Math.Min(length, n)), step = 2 * Math.PI * order / period;
            double turnC = Math.Cos(step), turnS = Math.Sin(step), re = 0, im = 0;
            for (int block = 0; block < n; block += 4096)
            {
                double angle = step * (a - start + block), c = Math.Cos(angle), s = Math.Sin(angle); int end = Math.Min(n, block + 4096); // fresh angle per block keeps rounding errors away
                for (int k = block; k < end; k++) { double x = (w.Codes[a + k] - w.Zero) * (k == n - 1 ? part : 1); re += x * c; im += x * s; double next = c * turnC - s * turnS; s = s * turnC + c * turnS; c = next; }
            }
            phase = Math.Atan2(re, im); return Math.Sqrt(2 * (re * re + im * im)) / (n - 1 + part) * w.Step;
        }
        /// <summary>
        /// Apparent power has no value for a single moment. The curve is Vrms x Irms of the whole periods around each moment,
        /// so it stays level with a steady load and follows a changing one.
        /// </summary>
        private static Trace Apparent(Wave v, Wave i, int first, int count, double period)
        {
            int n = v.Codes.Length, width = period > 0 ? (int)Math.Min(n, Math.Round(Math.Max(1, Math.Ceiling(1000 / period)) * period)) : n, columns = Math.Min(Columns, count), at = -1; double vv = 0, ii = 0; Trace t = new Trace { Low = new float[columns], High = new float[columns] };
            for (int c = 0; c < columns; c++)
            {
                int from = Math.Max(0, Math.Min(n - width, first + (int)((c + 0.5) * count / columns) - width / 2));
                if (at < 0) { for (int k = from; k < from + width; k++) { double x = v.Codes[k] - v.Zero, y = i.Codes[k] - i.Zero; vv += x * x; ii += y * y; } at = from; }
                for (; at < from; at++) { double x = v.Codes[at] - v.Zero, y = i.Codes[at] - i.Zero, x2 = v.Codes[at + width] - v.Zero, y2 = i.Codes[at + width] - i.Zero; vv += x2 * x2 - x * x; ii += y2 * y2 - y * y; }
                t.Low[c] = t.High[c] = (float)(Math.Sqrt(Math.Max(0, vv) / width) * v.Step * Math.Sqrt(Math.Max(0, ii) / width) * i.Step);
            }
            return t;
        }
        /// <summary>The part of a record from a sample on, as columns, or as points when there are fewer samples than columns. The blocks of the same curve only make it faster.</summary>
        public static Trace Slice(Func<int, double> value, int total, double from, double count, int columns, Blocks blocks = null)
        {
            if (count < columns)
            {
                int a = Math.Max(0, (int)Math.Floor(from)), n = Math.Max(1, Math.Min(total - 1, (int)Math.Ceiling(from + count)) - a + 1); Trace t = new Trace { Low = new float[n], High = null, X = new float[n] };
                for (int k = 0; k < n; k++) { t.Low[k] = (float)value(a + k); t.X[k] = (float)((a + k - from) / count); } t.High = t.Low; return t;
            }
            Trace wide = new Trace { Low = new float[columns], High = new float[columns] };
            Parallel.For(0, columns, c =>
            {
                int a = Math.Max(0, Math.Min(total - 1, (int)Math.Floor(from + count * c / columns))), b = Math.Max(a + 1, Math.Min(total, (int)Math.Floor(from + count * (c + 1) / columns))); double low = Double.MaxValue, high = Double.MinValue;
                for (int k = a; k < b; k++)
                {
                    if (blocks != null && k % Blocks.Size == 0 && k + Blocks.Size <= b) { int n = k / Blocks.Size; if (blocks.Low[n] < low) low = blocks.Low[n]; if (blocks.High[n] > high) high = blocks.High[n]; k += Blocks.Size - 1; continue; }
                    double x = value(k); if (x < low) low = x; if (x > high) high = x;
                }
                wide.Low[c] = (float)low; wide.High[c] = (float)high;
            });
            return wide;
        }

        /// <summary>Period of the basic wave in samples, or 0 for direct current, noise, or less than one whole period.</summary>
        public static double FindPeriod(Wave w)
        {
            int group = 1; while (w.Codes.Length / group > 1 << 20) group++; int n = w.Codes.Length / group; if (n < 16) return 0;
            double[] x = new double[n]; Parallel.For(0, n, k => { double sum = 0; for (int j = 0; j < group; j++) sum += w.Codes[k * group + j]; x[k] = sum / group - w.Zero; });
            int size = 1; while (size < n) size <<= 1; double[] re = new double[size], im = new double[size]; double weight = 0, mean = 0, plain = x.Average(), power = 0;
            for (int k = 0; k < n; k++) { double h = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (k + 0.5) / n); re[k] = h; weight += h; mean += h * x[k]; power += (x[k] - plain) * (x[k] - plain); }
            mean /= weight; power /= n; for (int k = 0; k < n; k++) re[k] *= x[k] - mean; Fft(re, im);
            double[] level = new double[size / 2]; double best = 0; int from = 1; // the direct part is gone, so even a single period has its own top 
            for (int k = 0; k < level.Length; k++) level[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]) * 2 / weight; for (int k = from; k < level.Length; k++) best = Math.Max(best, level[k]);
            // The lowest strong line is the basic wave. The strongest one can be the carrier of an inverter.
            int peak = -1; for (int k = from; k < level.Length - 1 && peak < 0; k++) if (level[k] >= 0.25 * best && level[k] >= level[k - 1] && level[k] >= level[k + 1]) peak = k;
            if (peak < 0) return 0; double rms2 = level[peak] * level[peak] / 2; // compared with the whole alternating part, then with the direct part, then with one division
            if (rms2 < 0.03 * power || rms2 < 0.01 * mean * mean || Math.Sqrt(rms2) < 0.004 * Wave.CodesPerDiv) return 0;
            double bins = peak, l = Math.Log(level[peak - 1] + 1e-12), m = Math.Log(level[peak] + 1e-12), r = Math.Log(level[peak + 1] + 1e-12), curve = l - 2 * m + r; if (curve < 0) bins += 0.5 * (l - r) / curve;
            double cycles = bins * n / size; if (cycles < 40) cycles = Refine(x, cycles); // few periods: lines blur into each other
            if (cycles < 0.999) return 0; double period = (double)n * group / cycles;
            // The basic wave of the second half must continue that of the first; a drift between them shows the remaining error.
            for (int pass = 0; pass < 2 && cycles >= 4; pass++)
            {
                double count = Math.Floor(w.Codes.Length / period / 2), half = count * period, a = 0, b = 0; Parallel.Invoke(() => HarmonicRms(w, 0, half, period, 1, out a), () => HarmonicRms(w, half, half, period, 1, out b));
                period /= 1 + (Mod((b - a) / (2 * Math.PI) + 0.5, 1) - 0.5) / count;
            }
            return period;
        }
        // Fits direct part, basic wave and harmonics to the record; the best frequency leaves the smallest rest. A plain sine
        // comes first: with harmonics, a short record fits almost any frequency.
        private static double Refine(double[] x, double cycles)
        {
            int m = Math.Min(2048, x.Length); double[] y = new double[m]; double group = (double)x.Length / m;
            for (int k = 0; k < m; k++) { int a = (int)(k * group), b = Math.Max(a + 1, (int)((k + 1) * group)); double sum = 0; for (int j = a; j < b; j++) sum += x[j]; y[k] = sum / (b - a); }
            double coarse = Best(y, Math.Max(0.6, cycles - 0.8), Math.Max(1.2, cycles) + 0.8, 1), reach = coarse < 2 ? 0.03 * coarse : 0.15; int most = (int)(m / coarse / 4);
            return Best(y, coarse - reach, coarse + reach, Math.Max(1, Math.Min(coarse < 1.9 ? 1 : 7, most)));
        }
        private static double Best(double[] y, double low, double high, int harmonics)
        {
            const int Steps = 40; double[] rest = new double[Steps + 1]; Parallel.For(0, Steps + 1, k => rest[k] = Rest(y, low + (high - low) * k / Steps, harmonics));
            int at = Array.IndexOf(rest, rest.Min()); double left = low + (high - low) * Math.Max(0, at - 1) / Steps, right = low + (high - low) * Math.Min(Steps, at + 1) / Steps, g = (Math.Sqrt(5) - 1) / 2;
            double c = right - g * (right - left), d = left + g * (right - left), rc = Rest(y, c, harmonics), rd = Rest(y, d, harmonics);
            while (right - left > 1e-6 * high) { if (rc < rd) { right = d; d = c; rd = rc; c = right - g * (right - left); rc = Rest(y, c, harmonics); } else { left = c; c = d; rc = rd; d = left + g * (right - left); rd = Rest(y, d, harmonics); } }
            return (left + right) / 2;
        }
        private static double Rest(double[] y, double cycles, int harmonics)
        {
            int size = 2 * harmonics + 1; double[,] a = new double[size, size + 1]; double[] row = new double[size + 1]; double total = 0, step = 2 * Math.PI * cycles / y.Length;
            for (int k = 0; k < y.Length; k++)
            {
                double c1 = Math.Cos(step * (k + 0.5)), s1 = Math.Sin(step * (k + 0.5)), c = 1, s = 0; row[0] = 1; for (int h = 0; h < harmonics; h++) { double n = c * c1 - s * s1; s = s * c1 + c * s1; c = n; row[1 + 2 * h] = c; row[2 + 2 * h] = s; }
                row[size] = y[k]; total += y[k] * y[k]; for (int i = 0; i < size; i++) for (int j = i; j <= size; j++) a[i, j] += row[i] * row[j];
            }
            for (int i = 0; i < size; i++) { a[i, i] *= 1 + 1e-9; for (int j = 0; j < i; j++) a[i, j] = a[j, i]; } double[] right = new double[size]; for (int i = 0; i < size; i++) right[i] = a[i, size];
            for (int i = 0; i < size; i++) for (int j = i + 1; j < size; j++) { double f = a[j, i] / a[i, i]; for (int k = i; k <= size; k++) a[j, k] -= f * a[i, k]; }
            double[] z = new double[size]; for (int i = size - 1; i >= 0; i--) { double sum = a[i, size]; for (int j = i + 1; j < size; j++) sum -= a[i, j] * z[j]; z[i] = sum / a[i, i]; total -= z[i] * right[i]; } return total;
        }
        internal static void Turns(int n, out double[] cos, out double[] sin) { double[] c = new double[n / 2], s = new double[n / 2]; Parallel.For(0, n / 2, i => { c[i] = Math.Cos(2 * Math.PI * i / n); s[i] = -Math.Sin(2 * Math.PI * i / n); }); cos = c; sin = s; }
        private static void Fft(double[] re, double[] im) { double[] cos, sin; Turns(re.Length, out cos, out sin); Fft(re, im, cos, sin); }
        internal static void Fft(double[] re, double[] im, double[] cos, double[] sin)
        {
            int n = re.Length; for (int i = 1, j = 0; i < n; i++) { int bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit; if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; } }
            for (int half = 1; half < n; half <<= 1) { int skip = n / (2 * half); for (int i = 0; i < n; i += 2 * half) for (int k = 0; k < half; k++) { int p = i + k, q = p + half; double c = cos[k * skip], s = sin[k * skip], a = re[q] * c - im[q] * s, b = re[q] * s + im[q] * c; re[q] = re[p] - a; im[q] = im[p] - b; re[p] += a; im[p] += b; } }
        }
    }
}