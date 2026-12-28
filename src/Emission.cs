using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RigolPower
{
    /// <summary>
    /// What the quasi-peak and the average detector of an EMI receiver would show between 9 kHz and 30 MHz, computed from the
    /// record. A line of the normal FFT must not be compared with a limit: its bandwidth differs from the one of CISPR 16,
    /// which is 200 Hz below 150 kHz and 9 kHz above.
    /// </summary>
    public sealed class Detected
    {
        public const double Lowest = 9e3, Middle = 150e3, Highest = 30e6;
        private const int Levels = 864, MostFrames = 60000; // a count of frames has to fit into 16 bits
        /// <summary>Rms values as the receiver is calibrated: a steady sine gives the same with both detectors.</summary>
        public float[] QuasiPeak, Average; public double[] Frequency;
        public double Length; public bool WithLow, LowDone, HighDone;

        public static Detected Calculate(Wave w, bool low, CancellationToken stop)
        {
            ushort[] codes = w.Codes; int n = codes.Length; double rate = 1 / w.Interval, all = 0; for (int k = 0; k < n; k++) all += codes[k]; double mean = n == 0 ? 0 : all / n;
            Detected found = new Detected { Length = n * w.Interval, WithLow = low }; List<double> f = new List<double>(); List<float> q = new List<float>(), a = new List<float>();
            if (low)
            {
                int every = Math.Max(1, (int)(rate / 1.5e6)); double[] slow = Reduce(codes, (long)Math.Round(mean), every); double lines = Math.PI / rate;
                Receive((to, at, weight) => { for (int k = 0; k < to.Length; k++) to[k] = slow[at + k] * weight[k]; }, slow.Length, rate / every, w.Step, Lowest, Middle, 200, 45e-3, 500e-3, x => every == 1 ? 1 : Math.Pow(Math.Sin(lines * x * every) / (every * Math.Sin(lines * x)), 4), f, q, a, stop);
                found.LowDone = f.Count > 0 && f[f.Count - 1] > Middle - 500;
            }
            Receive((to, at, weight) => { for (int k = 0; k < to.Length; k++) to[k] = (codes[at + k] - mean) * weight[k]; }, n, rate, w.Step, Middle, Highest, 9e3, 1e-3, 160e-3, x => 1, f, q, a, stop);
            found.HighDone = f.Count > 0 && f[f.Count - 1] > Highest - 5e3; found.Frequency = f.ToArray(); found.QuasiPeak = q.ToArray(); found.Average = a.ToArray(); return found;
        }

        // Fewer samples for the narrow filter: four running means one after the other. What would fold into the range is 77 dB
        // down, and the loss inside the range is known and taken back. The sums may overflow, their differences are still right.
        private static double[] Reduce(ushort[] codes, long zero, int every)
        {
            double[] slow = new double[Math.Max(0, codes.Length / every - 4)]; double gain = Math.Pow(every, 4); long a = 0, b = 0, c = 0, d = 0, pa = 0, pb = 0, pc = 0, pd = 0; int phase = 0, at = -4;
            unchecked { for (int k = 0; k < codes.Length; k++) { a += codes[k] - zero; b += a; c += b; d += c; if (++phase < every) continue; phase = 0; long x = d - pa; pa = d; long y = x - pb; pb = x; long z = y - pc; pc = y; long v = z - pd; pd = z; if (at >= 0 && at < slow.Length) slow[at] = v / gain; at++; } }
            return slow;
        }

        // The first bits of a floating point number are a logarithmic scale already: sixteen steps for each doubling of the power, at most 0.26 dB.
        private static int LevelOf(double power) { return (int)(BitConverter.DoubleToInt64Bits(power) >> 48); }
        private static void Add(double power, int line, int lowest, double[] sum, ushort[] count) { sum[line] += Math.Sqrt(power); count[line * Levels + Math.Max(0, Math.Min(Levels - 1, LevelOf(power) - lowest))]++; }
        private static void Receive(Action<double[], int, double[]> fill, int n, double rate, double unit, double lowest, double highest, double band, double charge, double discharge, Func<double, double> loss, List<double> f, List<float> quasi, List<float> average, CancellationToken stop)
        {
            double sigma = Math.Sqrt(2 * Math.Log(2)) / (Math.PI * band); int size = 16; while (size < rate * 3.6 / band) size *= 2; double step = rate / size; int first = (int)Math.Ceiling(lowest / step), lines = Math.Min(size / 2 - 1, (int)Math.Floor(highest / step - 1e-9)) - first + 1; if (n < size || lines < 2) return;
            // A Gaussian window is the filter; the FFT is moved in steps shorter than the filter remembers, so that no burst is missed.
            double[] weight = Enumerable.Range(0, size).Select(k => { double t = (k - size / 2) / rate / sigma; return Math.Exp(-t * t / 2); }).ToArray(), cos, sin; PowerMath.Turns(size, out cos, out sin);
            int hop = Math.Max(1, (int)(0.6 * sigma * rate)), frames = Math.Min(MostFrames, (n - size) / hop + 1), workers = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
            double scale = Math.Sqrt(2) / weight.Sum() * unit, square = scale * scale; int lowest_ = LevelOf(65536 * unit * 65536 * unit) - Levels; double[] sums = new double[lines]; ushort[] counts = new ushort[lines * Levels];
            Parallel.For(0, workers, new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = workers }, worker =>
            {
                double[] re = new double[size], im = new double[size], sum = new double[lines]; ushort[] count = new ushort[lines * Levels];
                for (int frame = 2 * worker; frame < frames; frame += 2 * workers)
                {
                    stop.ThrowIfCancellationRequested(); bool two = frame + 1 < frames; fill(re, frame * hop, weight); if (two) fill(im, (frame + 1) * hop, weight); else Array.Clear(im, 0, size);
                    PowerMath.Fft(re, im, cos, sin); // two real pieces at once, taken apart again by their symmetry
                    for (int line = 0; line < lines; line++) { int k = first + line, m = size - k; double x = (re[k] + re[m]) / 2, y = (im[k] - im[m]) / 2; Add((x * x + y * y) * square, line, lowest_, sum, count); if (two) { x = (im[k] + im[m]) / 2; y = (re[m] - re[k]) / 2; Add((x * x + y * y) * square, line, lowest_, sum, count); } }
                }
                lock (sums) { for (int k = 0; k < lines; k++) sums[k] += sum[k]; for (int k = 0; k < counts.Length; k++) counts[k] += count[k]; }
            });
            // The record is taken as repeating. The detector rests where it gains as much above its value as it loses all the time.
            double[] steps = Enumerable.Range(0, Levels).Select(k => Math.Sqrt(BitConverter.Int64BitsToDouble((long)(k + lowest_) << 48 | 1L << 47))).ToArray();
            for (int line = 0; line < lines; line++)
            {
                double value = 0, sum = 0, part = 0, hertz = (first + line) * step, back = 1 / loss(hertz); for (int k = Levels - 1; k >= 0 && steps[k] > value; k--) { int c = counts[line * Levels + k]; if (c == 0) continue; sum += c * steps[k] / frames; part += (double)c / frames; value = sum / charge / (part / charge + 1 / discharge); }
                f.Add(hertz); quasi.Add((float)(value * (1 + charge / discharge) * back)); average.Add((float)(sums[line] / frames * back));
            }
        }
    }

    /// <summary>Both detectors against the limits of a standard for the mains connection. Detector 0 is quasi-peak, 1 is average.</summary>
    public sealed class Emission
    {
        /// <summary>0 is no standard.</summary>
        public static readonly string[] Names = { "Kapalı", "EN 55032 Class A", "EN 55032 Class B", "EN 55015 (9 kHz)" };
        public static readonly string[] Detectors = { "QP", "AV" };
        private static readonly double[] Corners = { 9e3, 50e3, 150e3, 500e3, 5e6, 30e6 };
        /// <summary>Limit in dBµV, or NaN where the standard has none; where two ranges meet the lower one counts.</summary>
        public static double LimitAt(int standard, int detector, double f)
        {
            if (f < From(standard) || f > Detected.Highest || detector == 1 && f < Detected.Middle) return Double.NaN; if (f < 50e3) return 110; if (f < 150e3) return 90 - 10 * Math.Log(f / 50e3) / Math.Log(3);
            if (standard == 1) return (f < 500e3 ? 79 : 73) - (detector == 1 ? 13 : 0); return (f < 500e3 ? 66 - 10 * Math.Log(f / 150e3) / Math.Log(500e3 / 150e3) : f <= 5e6 ? 56 : 60) - (detector == 1 ? 10 : 0);
        }
        public static double From(int standard) { return standard == 3 ? Detected.Lowest : Detected.Middle; }
        /// <summary>The limit as a line; it is straight between its corners when the frequency axis is logarithmic.</summary>
        public static List<KeyValuePair<double, double>> LimitLine(int standard, int detector)
        {
            List<KeyValuePair<double, double>> line = new List<KeyValuePair<double, double>>(); for (int k = 0; k + 1 < Corners.Length; k++) foreach (double f in new[] { Corners[k] * (1 + 1e-9), Corners[k + 1] * (1 - 1e-9) }) { double limit = LimitAt(standard, detector, f); if (!Double.IsNaN(limit)) line.Add(new KeyValuePair<double, double>(f, limit)); } return line;
        }

        public readonly int Standard; public readonly Detected Source; public readonly double[] Frequency;
        /// <summary>For each detector dBµV, and decibels above the limit (NaN without a limit).</summary>
        public readonly float[][] Values, Over; public readonly int[] Worst = { -1, -1 }; public readonly bool Noisy;
        /// <summary>The places closest to a limit or above it, the worst first.</summary>
        public readonly List<int> Points = new List<int>();
        public Emission(Detected source, int standard)
        {
            Source = source; Standard = standard; Frequency = source.Frequency; Values = new[] { source.QuasiPeak, source.Average }.Select(x => x.Select(v => (float)(20 * Math.Log10(Math.Max(v, 1e-12) / 1e-6))).ToArray()).ToArray();
            Over = Values.Select((x, d) => x.Select((v, k) => (float)(v - LimitAt(standard, d, Frequency[k]))).ToArray()).ToArray(); int n = Frequency.Length;
            for (int d = 0; d < 2; d++) for (int k = 0; k < n; k++) if (!Single.IsNaN(Over[d][k]) && (Worst[d] < 0 || Over[d][k] > Over[d][Worst[d]])) Worst[d] = k;
            float[] all = Over[0].Where(x => !Single.IsNaN(x)).OrderBy(x => x).ToArray(); Noisy = all.Length > 0 && all[all.Length * 3 / 10] > -6;
            float[] score = Enumerable.Range(0, n).Select(k => Score(k)).ToArray(); foreach (int k in Enumerable.Range(0, n).Where(k => score[k] > -20 && (k == 0 || score[k] >= score[k - 1]) && (k == n - 1 || score[k] > score[k + 1])).OrderByDescending(k => score[k])) { if (Points.All(p => Math.Abs(Math.Log(Frequency[p] / Frequency[k])) > 0.08)) Points.Add(k); if (Points.Count == 10) break; }
        }
        /// <summary>The larger excess of both detectors.</summary>
        public float Score(int k) { float q = Over[0][k], a = Over[1][k]; return Single.IsNaN(q) ? Single.IsNaN(a) ? Single.NegativeInfinity : a : Single.IsNaN(a) ? q : Math.Max(q, a); }
        public bool Ready { get { return Worst[0] >= 0; } }
        public bool Failed(int detector) { return Worst[detector] >= 0 && Over[detector][Worst[detector]] >= 0; }
        /// <summary>One turn of a 50 Hz mains, in seconds with a little room for rounding. Many devices disturb only near the crest; a shorter record can miss that moment and would pass wrongly.</summary>
        public const double ShortestRecord = 0.0199;
        /// <summary>The record is long enough and the whole range of the limit was seen.</summary>
        public bool Complete(int detector) { return Source.Length >= ShortestRecord && Source.HighDone && (detector == 1 || Standard != 3 || Source.LowDone); }
        /// <summary>Key of the text for the result.</summary>
        public string Result(int detector) { return Worst[detector] < 0 ? "—" : Failed(detector) ? "KALDI" : Complete(detector) ? "GEÇTİ" : "EKSİK"; }
        public static string Signed(float decibels) { return Single.IsNaN(decibels) ? "—" : decibels.ToString("+0.0;-0.0;0.0", I18n.Culture); }
        public string FrequencyText(int k) { return k < 0 ? "—" : FftMath.FrequencyText(Frequency[k], Frequency[k] < 1e6 ? 100 : 1e4); }
        /// <summary>Cells of one place: frequency, then level and excess for both detectors.</summary>
        public string[] Row(int k) { return new[] { FrequencyText(k) }.Concat(Enumerable.Range(0, 2).SelectMany(d => new[] { Single.IsNaN(Over[d][k]) ? "—" : Values[d][k].ToString("0.0", I18n.Culture), Signed(Over[d][k]) })).ToArray(); }
    }
}