using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace RigolPower
{
    /// <summary>Chooses vertical scales, time base and trigger for the measured channels. Probe ratio and unit stay as set on the scope.</summary>
    public sealed class AutoSetup
    {
        private const double UsedDivisions = 7, SlowestTimeBase = 0.2;
        private readonly ScopeSession session;
        private readonly int[] channels;
        private readonly CancellationToken stop;
        private readonly Action<string> report;
        /// <summary>Channels on which nothing but noise was found; their scale is put back.</summary>
        public readonly List<int> Silent = new List<int>();
        public double Frequency = Double.NaN;

        public AutoSetup(ScopeSession owner, int[] measured, CancellationToken token, Action<string> progress) { session = owner; channels = measured; stop = token; report = progress; }
        private void Send(string command, double value) { session.Client.Send(command + " " + value.ToString("0.############", CultureInfo.InvariantCulture)); }
        /// <summary>Smallest 1-2-5 step that is not below the value.</summary>
        public static double StepUp(double value)
        {
            double unit = Math.Pow(10, Math.Floor(Math.Log10(value) + 1e-9)); foreach (double f in new[] { 1.0, 2, 5 }) if (f * unit >= value * (1 - 1e-6)) return f * unit; return 10 * unit;
        }

        public void Run()
        {
            session.Client.Send(":TIMebase:MODE MAIN"); foreach (int c in channels) session.Client.Send(":CHANnel" + c + ":DISPlay 1"); Send(":TIMebase:MAIN:OFFSet", 0); Send(":TIMebase:MAIN:SCALe", 0.01); session.SetDepth(100000);
            report("Ölçekler ayarlanıyor…"); Wave[] waves = FitScales(); report("Frekans aranıyor…"); double f = FindFrequency(waves);
            if (f > 0)
            {
                Frequency = f; SetTimeBase(TimeBase(f)); report("Ölçekler ayarlanıyor…"); waves = FitScales(); // a slow or fast signal shows its full height only now
            }
            else SetTimeBase(0.01);
            Wave first = waves.FirstOrDefault(w => !Silent.Contains(w.Channel)); if (first == null) return;
            ushort low, high; first.Limits(out low, out high); session.Client.Send(":TRIGger:MODE EDGE\n:TRIGger:EDGE:SOURce CHANnel" + first.Channel + "\n:TRIGger:EDGE:SLOPe POSitive"); session.LeaveAutomatic(); Send(":TRIGger:EDGE:LEVel", ((low + high) / 2.0 - first.Zero) * first.Step);
        }
        /// <summary>At least ten periods on the screen, fewer when that would take longer than half a second.</summary>
        public static double TimeBase(double f) { double ten = StepUp(0.97 / f); /* 49.9 Hz is mains as well */ return ten <= 0.05 ? Math.Max(ten, 1e-7) : Math.Min(SlowestTimeBase, Math.Max(0.05, StepUp(0.25 / f))); }
        private void SetTimeBase(double scale) { Send(":TIMebase:MAIN:SCALe", scale); }
        private Wave[] Capture() { return session.Capture(channels, stop, null); }

        private Wave[] FitScales()
        {
            Dictionary<int, double> original = channels.ToDictionary(c => c, c => session.Client.QueryNumber(":CHANnel" + c + ":SCALe?")); Wave[] waves = null; HashSet<int> fixedAtLimit = new HashSet<int>();
            for (int pass = 0; pass < 12; pass++)
            {
                waves = Capture(); bool done = true;
                foreach (Wave w in waves)
                {
                    if (Silent.Contains(w.Channel) || fixedAtLimit.Contains(w.Channel)) continue; string name = ":CHANnel" + w.Channel; ushort low, high; w.Limits(out low, out high); double target, offset = 0;
                    if (low == 0 || high == UInt16.MaxValue) target = StepUp(w.Scale * 4);
                    else
                    {
                        // Zero stays in view: the values are measured from it, and the picture remains readable.
                        double bottom = Math.Min(0, (low - w.Zero) * w.Step), top = Math.Max(0, (high - w.Zero) * w.Step); target = StepUp(Math.Max((top - bottom) / UsedDivisions, w.Scale / 20)); offset = -(top + bottom) / 2; if (Math.Abs(offset) < 0.5 * target) offset = 0; else offset = Math.Round(offset / target * 2) / 2 * target;
                    }
                    double now = session.Client.QueryNumber(name + ":OFFSet?"); if (Math.Abs(target / w.Scale - 1) < 0.01 && Math.Abs(now - offset) < 0.05 * target) continue;
                    done = false; Send(name + ":SCALe", target); Send(name + ":OFFSet", offset); double got = session.Client.QueryNumber(name + ":SCALe?");
                    if (Math.Abs(got / w.Scale - 1) < 0.01 && Math.Abs(got / target - 1) > 0.01)
                    {
                        // The scope goes no further. Less than one division there is only noise.
                        if (target < got && high - low < Wave.CodesPerDiv) { Silent.Add(w.Channel); Send(name + ":SCALe", original[w.Channel]); Send(name + ":OFFSet", 0); } else fixedAtLimit.Add(w.Channel);
                    }
                }
                if (done) break;
            }
            return waves;
        }

        // A wave above half the sample rate shows up at a wrong, low frequency. It gives itself away by moving when the
        // sample rate changes, so every candidate is measured a second time.
        private double FindFrequency(Wave[] waves)
        {
            double found = Period(waves); if (found > 0) { double again = Measure(TimeBase(found)); if (again > 0 && Math.Abs(again / found - 1) < 0.02) return again; }
            foreach (double scale in new[] { 1e-6, 1e-4, SlowestTimeBase })
            {
                double f = Measure(scale); if (f <= 0) continue; double again = Measure(TimeBase(f)); if (again > 0 && Math.Abs(again / f - 1) < 0.05) return again;
            }
            return 0;
        }
        private double Measure(double scale) { SetTimeBase(scale); return Period(Capture()); }
        private double Period(Wave[] waves)
        {
            foreach (Wave w in waves) { if (Silent.Contains(w.Channel)) continue; double p = PowerMath.FindPeriod(w); if (p > 0 && w.Codes.Length / p >= 1.5) return 1 / (p * w.Interval); } return 0;
        }
    }
}