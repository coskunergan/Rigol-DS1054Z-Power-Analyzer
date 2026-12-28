using System;
using System.Collections.Generic;
using System.Linq;

namespace RigolPower
{
    public struct Phasor
    {
        public double Re, Im;
        public Phasor(double re, double im) { Re = re; Im = im; }
        /// <summary>One harmonic of a channel, order counted from 1, with its rms value as length.</summary>
        public static Phasor Of(SignalResult s, int order) { double a = s.Phases[order - 1], r = s.Harmonics[order - 1]; return new Phasor(r * Math.Cos(a), r * Math.Sin(a)); }
        public static Phasor operator +(Phasor a, Phasor b) { return new Phasor(a.Re + b.Re, a.Im + b.Im); }
        public static Phasor operator -(Phasor a, Phasor b) { return new Phasor(a.Re - b.Re, a.Im - b.Im); }
        public static Phasor operator *(Phasor a, double f) { return new Phasor(a.Re * f, a.Im * f); }
        public Phasor Turn(double degrees) { double c = Math.Cos(degrees * Math.PI / 180), s = Math.Sin(degrees * Math.PI / 180); return new Phasor(Re * c - Im * s, Re * s + Im * c); }
        public double Size { get { return Math.Sqrt(Re * Re + Im * Im); } }
        /// <summary>Angle by which this one leads the other, -180 to 180 degrees.</summary>
        public double Before(Phasor other) { return Math.Atan2(Im * other.Re - Re * other.Im, Re * other.Re + Im * other.Im) * 180 / Math.PI; }
    }

    /// <summary>Input and one output, recorded at the same moment.</summary>
    public sealed class EfficiencyResult
    {
        public PowerResult In, Out;
        public static EfficiencyResult Analyze(Wave[] w)
        {
            PowerMath.Window a = PowerMath.FindWindow(w[0], w[1]), b = PowerMath.FindWindow(w[2], w[3]);
            // The direct current side carries the ripple of the other one, so it is averaged over the same whole periods.
            if (a.Period > 0 && b.Period <= 0) b = new PowerMath.Window { Start = a.Start, Length = a.Length }; else if (b.Period > 0 && a.Period <= 0) a = new PowerMath.Window { Start = b.Start, Length = b.Length };
            return new EfficiencyResult { In = PowerMath.Analyze(w[0], w[1], a), Out = PowerMath.Analyze(w[2], w[3], b) };
        }
    }
    /// <summary>Total of several outputs that were measured one after the other, each together with the input.</summary>
    public sealed class EfficiencyTotal
    {
        public readonly double In = Double.NaN, Out = Double.NaN, Loss = Double.NaN, Percent = Double.NaN, Drift;
        public EfficiencyTotal(IEnumerable<EfficiencyResult> outputs)
        {
            EfficiencyResult[] all = outputs.Where(o => o != null).ToArray(); if (all.Length == 0) return; In = all.Average(o => o.In.P); Out = all.Sum(o => o.Out.P); Loss = In - Out; if (In > 0) { Percent = Out / In * 100; Drift = (all.Max(o => o.In.P) - all.Min(o => o.In.P)) / In * 100; }
        }
    }

    /// <summary>
    /// Three wires, two wattmeters: voltages R-T and S-T, currents R and S. The third voltage and current follow from
    /// Kirchhoff's laws, so they are exact for any waveform and any load as long as no neutral carries current.
    /// </summary>
    public sealed class ThreePhaseResult
    {
        public static readonly string[] Lines = { "RS", "ST", "TR" }, Phases = { "R", "S", "T" };
        public PowerResult First, Second; // both wattmeters
        public readonly double[] V = new double[3], I = new double[3], ThdV = { Double.NaN, Double.NaN, Double.NaN }, ThdI = { Double.NaN, Double.NaN, Double.NaN }, Phi = { Double.NaN, Double.NaN, Double.NaN };
        public double P, S, Q = Double.NaN, PF = Double.NaN, Angle = Double.NaN, UnbalanceV = Double.NaN, UnbalanceI = Double.NaN;
        public bool Reversed, Vectors;
        public readonly Phasor[] Star = new Phasor[3], Current = new Phasor[3]; // basic waves; voltages against the virtual star point
        public Trace[] Traces; public Blocks[] Blocks; public double TopV, TopI; // three voltages, three currents, whole record
        public double CosPhi { get { return Math.Cos(Angle * Math.PI / 180); } }

        public Func<int, double> At(int curve)
        {
            Wave rt = First.Voltage.Wave, st = Second.Voltage.Wave, r = First.Current.Wave, s = Second.Current.Wave;
            switch (curve) { case 0: return k => rt[k] - st[k]; case 1: return k => st[k]; case 2: return k => -rt[k]; case 3: return k => r[k]; case 4: return k => s[k]; default: return k => -r[k] - s[k]; }
        }
        private static double Unbalance(Phasor[] x, out bool reversed)
        {
            double plus = (x[0] + x[1].Turn(120) + x[2].Turn(240)).Size, minus = (x[0] + x[1].Turn(240) + x[2].Turn(120)).Size; reversed = minus > plus; return Math.Max(plus, minus) > 0 ? Math.Min(plus, minus) / Math.Max(plus, minus) * 100 : Double.NaN;
        }
        private static double Thd(Func<int, double> size, int most) { double sum = 0; for (int h = 2; h <= Math.Min(most, PowerMath.ThdOrders); h++) sum += size(h) * size(h); return Math.Sqrt(sum) / size(1) * 100; }

        /// <summary>Waves in the order V R-T, I R, V S-T, I S.</summary>
        public static ThreePhaseResult Analyze(Wave[] w)
        {
            PowerMath.Window window = PowerMath.FindWindow(w[0], w[2], w[1], w[3]); PowerResult a = PowerMath.Analyze(w[0], w[1], window), b = PowerMath.Analyze(w[2], w[3], window); ThreePhaseResult t = new ThreePhaseResult { First = a, Second = b, P = a.P + b.P };
            SignalResult rt = a.Voltage, st = b.Voltage, r = a.Current, s = b.Current; double vv = PowerMath.Product(w[0], w[2], window), ii = PowerMath.Product(w[1], w[3], window);
            t.V[0] = Math.Sqrt(Math.Max(0, rt.Rms * rt.Rms + st.Rms * st.Rms - 2 * vv)); t.V[1] = st.Rms; t.V[2] = rt.Rms; t.I[0] = r.Rms; t.I[1] = s.Rms; t.I[2] = Math.Sqrt(Math.Max(0, r.Rms * r.Rms + s.Rms * s.Rms + 2 * ii));
            t.S = Math.Sqrt(t.V.Sum(x => x * x) * t.I.Sum(x => x * x) / 3); t.PF = t.S > 0 ? t.P / t.S : Double.NaN; // effective values of IEEE 1459; with equal phases the same as √3·V·I
            t.Blocks = Enumerable.Range(0, 6).Select(k => new Blocks(t.At(k), a.Points)).ToArray(); t.Traces = Enumerable.Range(0, 6).Select(k => PowerMath.Slice(t.At(k), a.Points, 0, a.Points, PowerMath.Columns, t.Blocks[k])).ToArray(); Func<int, double> top = from => Enumerable.Range(from, 3).Max(k => Math.Max(t.Traces[k].High.Max(), -t.Traces[k].Low.Min())); t.TopV = top(0); t.TopI = top(3);
            if (window.Period <= 0 || rt.Harmonics.Length == 0) return t;
            Phasor vrt = Phasor.Of(rt, 1), vst = Phasor.Of(st, 1), ir = Phasor.Of(r, 1), si = Phasor.Of(s, 1); Phasor zero = new Phasor(); int most = rt.Harmonics.Length;
            t.Star[0] = (vrt * 2 - vst) * (1 / 3.0); t.Star[1] = (vst * 2 - vrt) * (1 / 3.0); t.Star[2] = (vrt + vst) * (-1 / 3.0); t.Current[0] = ir; t.Current[1] = si; t.Current[2] = zero - ir - si;
            bool voltages = rt.Alternating && st.Alternating, currents = r.Alternating || s.Alternating, unused; if (!voltages) return t;
            t.UnbalanceV = Unbalance(new[] { vrt - vst, vst, zero - vrt }, out t.Reversed); t.ThdV[0] = Thd(h => (Phasor.Of(rt, h) - Phasor.Of(st, h)).Size, most); t.ThdV[1] = st.Thd; t.ThdV[2] = rt.Thd; if (!currents) return t;
            t.Vectors = true; t.UnbalanceI = Unbalance(t.Current, out unused); double least = 0.02 * t.Current.Max(x => x.Size), p = 0, q = 0; Func<int, double>[] sizes = { h => Phasor.Of(r, h).Size, h => Phasor.Of(s, h).Size, h => (Phasor.Of(r, h) + Phasor.Of(s, h)).Size };
            for (int k = 0; k < 3; k++)
            {
                if (t.Current[k].Size > least) { t.ThdI[k] = Thd(sizes[k], most); t.Phi[k] = t.Star[k].Before(t.Current[k]); }
                p += t.Star[k].Re * t.Current[k].Re + t.Star[k].Im * t.Current[k].Im; q += t.Star[k].Im * t.Current[k].Re - t.Star[k].Re * t.Current[k].Im;
            }
            t.Angle = Math.Atan2(q, p) * 180 / Math.PI; t.Q = Math.Sqrt(Math.Max(0, t.S * t.S - t.P * t.P)) * (t.Angle < -0.5 ? -1 : 1); return t;
        }
    }
}