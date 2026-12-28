using System;
using System.Collections.Generic;

namespace RigolPower
{
    public enum LimitState { None, Ignored, Pass, Fail }

    /// <summary>Measured harmonics compared with the limits of a standard. Limits are rms amperes; index 0 is the fundamental.</summary>
    public sealed class HarmonicCheck
    {
        public double[] Limits = new double[0];
        public LimitState[] States = new LimitState[0];
        public bool? Passed; // null: no statement possible
        public int WorstOrder;
        public double WorstRatio; // measured / limit
        public readonly List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Pre-compliance only: a standard also prescribes supply, test setup and duration.
    /// Class A, B and D and the 0.6 % / 5 mA rule follow IEC 61000-3-2; class C uses 27 % for the third harmonic since amendment 1
    /// of 2020, and 30 % x power factor in the older text with amendment 14.
    /// </summary>
    public static class HarmonicLimits
    {
        public static readonly string[] Standards = { "Yok", "IEC 61000-3-2", "AM 14" };
        public static readonly string[] FullNames = { "", "IEC 61000-3-2", "EN 61000-3-2 AM 14" };
        private static readonly string[] Iec = { "A", "B", "C", "D" };
        public static string[] Classes(int standard) { return standard == 0 ? new[] { "—" } : Iec; }
        private const int LastIec = 40;

        private static double ClassA(int n)
        {
            if (n % 2 == 1) return n == 3 ? 2.30 : n == 5 ? 1.14 : n == 7 ? 0.77 : n == 9 ? 0.40 : n == 11 ? 0.33 : n == 13 ? 0.21 : 2.25 / n;
            return n == 2 ? 1.08 : n == 4 ? 0.43 : n == 6 ? 0.30 : 1.84 / n;
        }
        /// <summary>NaN where the standard has no limit. Fundamental in amperes rms, power in watts.</summary>
        public static double Limit(int standard, int kind, int n, double fundamental, double power, double factor)
        {
            if (n < 2 || standard == 0 || n > LastIec) return Double.NaN; if (kind == 0) return ClassA(n); if (kind == 1) return 1.5 * ClassA(n);
            if (kind == 2) { double percent = n == 2 ? 2 : n % 2 == 0 ? Double.NaN : n == 3 ? (standard == 1 ? 27 : 30 * factor) : n == 5 ? 10 : n == 7 ? 7 : n == 9 ? 5 : 3; return percent / 100 * fundamental; }
            if (n % 2 == 0) return Double.NaN; double perWatt = n == 3 ? 3.4 : n == 5 ? 1.9 : n == 7 ? 1.0 : n == 9 ? 0.5 : n == 11 ? 0.35 : 3.85 / n; return Math.Min(perWatt / 1000 * power, ClassA(n));
        }

        public static HarmonicCheck Check(PowerResult r, SignalResult s, int standard, int kind)
        {
            HarmonicCheck c = new HarmonicCheck(); int count = s == null ? 0 : s.Harmonics.Length; c.Limits = new double[count]; c.States = new LimitState[count]; for (int k = 0; k < count; k++) c.Limits[k] = Double.NaN;
            if (s == null || !s.Alternating || standard == 0) return c; if (s != r.Current) { c.Notes.Add(I18n.T("Sınırlar yalnız akım içindir, sinyal olarak akımı seçin.")); return c; }
            // A channel in volts would be compared with amperes and could pass by mistake.
            if (s.Wave.Unit != "A") { c.Notes.Add(String.Format(I18n.T("CH{0} birimi A değil, skopta A yapın"), s.Wave.Channel)); return c; }
            double power = Math.Abs(r.P); bool powerKind = kind == 3 || kind == 2 && standard == 2; if (r.Voltage != null && r.Voltage.Wave.Unit != "V") { power = Double.NaN; c.Notes.Add(String.Format(I18n.T("CH{0} birimi V değil, skopta V yapın"), r.Voltage.Wave.Channel)); if (powerKind) return c; }
            if (powerKind && Double.IsNaN(power)) { c.Notes.Add(I18n.T("Bu sınıfın sınırları güce bağlı, gerilim kanalını da seçin.")); return c; }
            if (kind == 2 && power <= 25) { c.Notes.Add(I18n.T("25 W ve altı aydınlatmanın kuralları farklıdır, burada denetlenmez.")); return c; }
            double ignored = Math.Max(0.006 * s.Rms, 0.005); int needed = 0; bool failed = false;
            for (int n = 2; n <= PowerMath.HarmonicCount; n++)
            {
                double limit = Limit(standard, kind, n, s.Fundamental, power, Math.Abs(r.PF)); if (Double.IsNaN(limit)) continue; needed = n; if (n > count) continue;
                double value = s.Harmonics[n - 1]; c.Limits[n - 1] = limit; c.States[n - 1] = value < ignored ? LimitState.Ignored : value <= limit ? LimitState.Pass : LimitState.Fail; if (value < ignored) continue;
                if (value > limit) failed = true; double ratio = limit > 0 ? value / limit : Double.PositiveInfinity; if (ratio > c.WorstRatio) { c.WorstRatio = ratio; c.WorstOrder = n; }
            }
            if (failed) c.Passed = false; else if (needed <= count) c.Passed = true; else c.Notes.Add(String.Format(I18n.T("Örnekleme az, yalnız {0}. harmoniğe kadar ölçüldü."), count));
            if (s.Clipped) { c.Passed = null; c.Notes.Add(String.Format(I18n.T("CH{0} ekrandan taşıyor, değerler yanlış"), s.Wave.Channel)); }
            if (kind != 2 && power < 75) c.Notes.Add(I18n.T("Güç 75 W altında: standart bu güçte sınır koymaz, sonuç bilgi içindir."));
            if (kind == 3 && power > 600) c.Notes.Add(I18n.T("600 W üstü D sınıfına girmez, A sınıfını seçin.")); if (s.Rms > 16) c.Notes.Add(I18n.T("16 A üstü bu standardın dışındadır."));
            if (Math.Abs(r.Frequency / 50 - 1) > 0.02 && Math.Abs(r.Frequency / 60 - 1) > 0.02) c.Notes.Add(I18n.T("Standart 50/60 Hz şebeke içindir."));
            return c;
        }
        /// <summary>Angle of a harmonic in degrees, as a sine that starts with the fundamental of the voltage (or its own without a voltage).</summary>
        public static double Angle(PowerResult r, SignalResult s, int n)
        {
            if (n > s.Phases.Length || s.Harmonics[n - 1] < 0.001 * s.Fundamental) return Double.NaN; SignalResult zero = r.Voltage != null && r.Voltage.Alternating ? r.Voltage : s;
            double turns = (s.Phases[n - 1] - n * zero.Phase) / (2 * Math.PI) + 0.5; double angle = (turns - Math.Floor(turns) - 0.5) * 360; return angle < -179.95 ? angle + 360 : angle; // half a turn has one name
        }
    }
}
