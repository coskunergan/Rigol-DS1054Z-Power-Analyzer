using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using RigolPower;

/// <summary>
/// Known signals from an MHS-5200A generator: its CH1 on scope CH1 (voltage), its CH2 on scope CH2 (current).
/// The program is compared with theory, with the scope's own rms values and with the scope's own CH1 x CH2.
/// </summary>
internal static partial class Checks
{
    private sealed class Generator : IDisposable
    {
        private static readonly string[] Kept = { "1y", "1a", "1f", "1w", "1d", "1o", "2y", "2a", "2f", "2w", "2d", "2o", "ab", "bb", "3b", "2b", "1p", "1b" };
        private readonly SerialPort port; private readonly Dictionary<string, int> before = new Dictionary<string, int>();
        public Generator(string name)
        {
            port = new SerialPort(name, 57600, Parity.None, 8, StopBits.One) { NewLine = "\n", ReadTimeout = 2500, WriteTimeout = 2500 }; port.Open();
            string id = Ask(":r0c"); if (!id.StartsWith(":r0c52")) { port.Dispose(); throw new Exception("not an MHS-5200: " + id); } foreach (string k in Kept) before[k] = Read(k);
        }
        private string Ask(string command) { port.Write(command + "\n"); return port.ReadLine().Trim(); }
        public int Read(string key) { string reply = Ask(":r" + key); return Int32.Parse(reply.Substring(key.Length + 2)); }
        private readonly Dictionary<string, int> sent = new Dictionary<string, int>();
        public void Set(string key, int value) { int old; if (sent.TryGetValue(key, out old) && old == value) return; sent[key] = value; string reply = Ask(":s" + key + value); if (reply != "ok") throw new Exception("generator: " + key + value + " -> " + reply); }
        /// <summary>Volts peak to peak, offset in percent of half the height.</summary>
        public void Signal(int channel, int wave, double hz, double volts, int offset, double duty) { Set(channel + "w", wave); Set(channel + "f", (int)Math.Round(hz * 100)); Set(channel + "a", (int)Math.Round(volts * 100)); Set(channel + "o", offset + 120); Set(channel + "d", (int)(duty * 10)); }
        public void Dispose()
        {
            try { sent.Clear(); foreach (string k in Kept) Set(k, before[k]); foreach (string k in Kept) { int now = Read(k); if (now != before[k]) { failures++; Console.WriteLine("      GENERATOR NOT RESTORED " + k + ": " + before[k] + " -> " + now); } } Console.WriteLine("      generator: settings put back"); }
            finally { port.Dispose(); }
        }
    }
    private sealed class Bench { public string Name; public int V, I, OffsetV, OffsetI, Phase; public double F = 50, FI, Duty = 50; }

    private static double Shape(int wave, double x, double duty) { x -= Math.Floor(x); return wave == 0 ? Math.Sin(2 * Math.PI * x) : wave == 1 ? (x < duty / 100 ? 1 : -1) : x < 0.5 ? 4 * x - 1 : 3 - 4 * x; } // the triangle of the generator starts at its lowest point
    private static double TheoryThd(int wave, double duty)
    {
        const int N = 20000; double first = 0, rest = 0; for (int h = 1; h <= PowerMath.ThdOrders; h++) { double re = 0, im = 0; for (int k = 0; k < N; k++) { double x = (k + 0.5) / N, y = Shape(wave, x, duty); re += y * Math.Cos(2 * Math.PI * h * x); im += y * Math.Sin(2 * Math.PI * h * x); } double p = re * re + im * im; if (h == 1) first = p; else rest += p; } return Math.Sqrt(rest / first) * 100;
    }

    private static void RealGenerator(string address, string portName)
    {
        List<Bench> all = new List<Bench>(); foreach (int phase in new[] { 0, 30, 60, 90, 180, 300 }) all.Add(new Bench { Name = "sine 50 Hz " + phase, Phase = phase });
        all.Add(new Bench { Name = "current square", I = 1 }); all.Add(new Bench { Name = "current triangle", I = 2, Phase = 90 }); all.Add(new Bench { Name = "current square 25%", I = 1, Duty = 25 }); all.Add(new Bench { Name = "square x square 90", V = 1, I = 1, Phase = 90 });
        all.Add(new Bench { Name = "with direct part", OffsetV = 100, OffsetI = 100, Phase = 60 }); all.Add(new Bench { Name = "current 150 Hz", FI = 150 });
        foreach (double f in new[] { 10.0, 400, 1000, 100000 }) all.Add(new Bench { Name = "sine " + f + " Hz 60", F = f, Phase = 60 });
        using (Generator generator = new Generator(portName))
        {
            string[] own; using (ScopeClient first = new ScopeClient(VxiTransport.Open(address, 3000, 3000))) own = first.QueryAll(Changed.Select(k => k + "?").ToArray());
            int failed = 0; try { GeneratorForm(generator, address); } catch (Exception error) { failed = 1; Console.WriteLine("      WINDOW: " + error); }
            Known(generator, address, own, all); if (failed > 0) throw new Exception("window");
        }
    }
    private static readonly string[] Changed = { ":TIMebase:MAIN:SCALe", ":TIMebase:MAIN:OFFSet", ":TRIGger:MODE", ":TRIGger:EDGE:SOURce", ":TRIGger:EDGE:SLOPe", ":TIMebase:ROLL", ":CHANnel1:SCALe", ":CHANnel1:OFFSet", ":CHANnel2:SCALe", ":CHANnel2:OFFSet", ":MATH1:OPERator", ":MATH1:SOURce1", ":MATH1:SOURce2", ":MATH1:SCALe", ":MATH1:OFFSet", ":MATH1:DISPlay", ":TRIGger:SWEep", ":TRIGger:EDGE:LEVel", ":ACQuire:TYPE" };

    // The program as it is used: connect, Auto Setup, read the tiles.
    private static void GeneratorForm(Generator generator, string address)
    {
        generator.Signal(1, 0, 50, 5, 0, 50); generator.Signal(2, 0, 50, 2, 0, 50); generator.Set("1p", 300); generator.Set("3b", 0); generator.Set("1b", 1); UserPreferences settings = new UserPreferences(TempFile()); settings.Host = address; settings.SinglePoints = 100000;
        using (MainForm form = new MainForm(settings, a => VxiTransport.Open(a, 3000, 3000)))
        {
            form.Show(); Application.DoEvents(); PowerPage page = Field<PowerPage>(form, "power"); Field<Button>(form, "connect").PerformClick(); Pump(() => !Field<bool>(form, "busy"), 8000, "connect"); Field<Button[]>(form, "tabs")[2].PerformClick();
            Field<Button>(page, "auto").PerformClick(); Pump(() => !page.Working, 15000, "auto setup"); Field<Button>(page, "single").PerformClick(); Pump(() => !page.Working, 8000, "single shot"); Stopwatch rest = Stopwatch.StartNew(); Pump(() => rest.ElapsedMilliseconds > 1500, 2000, "poll"); Shot(form, "g2-window");
            Console.WriteLine("      window: " + String.Join(" | ", Field<ThemeLabel[]>(page, "tiles").Select(x => x.Text))); Close(60, page.Last.Phi, 1, "lagging current"); Close(6.38, page.Last.P, 0.15, "power"); form.Close(); Pump(() => form.IsDisposed, 8000, "close");
        }
    }
    // Whatever is connected now: Auto Setup, another time base chosen in the program, zoom, picture and workbook.
    private static void RealWindow(string address)
    {
        UserPreferences settings = new UserPreferences(TempFile()); settings.Host = address; settings.SinglePoints = 100000; string[] own; long depth; using (ScopeClient first = new ScopeClient(VxiTransport.Open(address, 3000, 3000))) { own = first.QueryAll(Changed.Select(k => k + "?").ToArray()); depth = first.ReadState().Depth; } File.WriteAllLines(Path.Combine(output, "scope-own.txt"), Changed.Select((k, n) => k + " " + own[n]).Concat(new[] { ":ACQuire:MDEPth " + depth }).ToArray());
        try
        {
            using (MainForm form = new MainForm(settings, a => VxiTransport.Open(a, 3000, 3000)))
            {
                form.Show(); Application.DoEvents(); PowerPage page = Field<PowerPage>(form, "power"); try {
                Field<Button>(form, "connect").PerformClick(); Pump(() => !Field<bool>(form, "busy"), 8000, "connect"); Field<Button[]>(form, "tabs")[2].PerformClick(); Field<Button>(page, "auto").PerformClick(); Pump(() => !page.Working, 15000, "auto setup");
                Action<string> show = name => { Console.WriteLine("      " + name + ": " + String.Join(" | ", Field<ThemeLabel[]>(page, "tiles").Select(x => x.Text)) + " | phi " + page.Last.Phi.ToString("0.00")); Shot(form, "w-" + name); foreach (SignalResult x in new[] { page.Last.Voltage, page.Last.Current }) if (x != null) Console.WriteLine("        CH" + x.Wave.Channel + " THD " + x.Thd.ToString("0.00") + "  harmonics % " + String.Join("  ", Enumerable.Range(1, 15).Concat(new[] { 49, 99 }).Select(h => h + ":" + (x.Harmonics[h - 1] / x.Fundamental * 100).ToString("0.00")))); }; show("auto");
                { HarmonicPage harmonics = Field<HarmonicPage>(form, "harmonics"); Field<ComboBox>(harmonics, "standard").SelectedIndex = 1; Field<ComboBox>(harmonics, "kind").SelectedIndex = 3; Field<ComboBox>(harmonics, "orders").SelectedIndex = 3; Field<Button[]>(form, "tabs")[3].PerformClick(); foreach (SignalResult x in new[] { page.Last.Voltage, page.Last.Current }) Console.WriteLine("        CH" + x.Wave.Channel + " order:%/angle " + String.Join("  ", Enumerable.Range(1, x.Harmonics.Length).Where(h => x.Harmonics[h - 1] > 0.003 * x.Fundamental).Select(h => h + ":" + (x.Harmonics[h - 1] / x.Fundamental * 100).ToString("0.00") + "/" + HarmonicLimits.Angle(page.Last, x, h).ToString("0.0")))); Shot(form, "h-real"); PowerResult was = page.Last; Field<Button>(harmonics, "single").PerformClick(); Pump(() => page.Last != was && !page.Working, 8000, "single shot from the harmonics page"); True(harmonics.Data.Result == page.Last, "harmonics follow"); Field<Button[]>(form, "tabs")[2].PerformClick(); }
                foreach (string choice in new[] { "Normal", "HighRes" }) { ComboBox mode = Field<ComboBox>(page, "mode"); PowerResult old = page.Last; if (mode.Text == choice) continue; mode.SelectedIndex = mode.Items.IndexOf(choice); page.PressSingle(); Pump(() => page.Last != old && !page.Working, 8000, "record in " + choice); Equal(choice, page.Last.Mode, "scope took the mode"); show(choice); }
                ComboBox time = Field<ComboBox>(page, "timeDiv"); foreach (string choice in new[] { "5 ms", "10 ms", "50 ms" }) { PowerResult old = page.Last; time.SelectedIndex = time.Items.IndexOf(choice); page.PressSingle(); Stopwatch clock = Stopwatch.StartNew(); Pump(() => page.Last != old && !page.Working, 12000, "graph follows " + choice); Equal(choice, Units.Format(page.Last.Screen / 10, "s"), "time base of the graph"); Close(page.Last.Screen, page.Last.Points * page.Last.Interval, page.Last.Screen * 0.01, "record fills the screen"); Console.WriteLine("      graph shows " + choice + " after " + clock.ElapsedMilliseconds + " ms"); if (choice == "10 ms") { show("10ms"); Saving(form, page); } }
                } catch (Exception error) { Console.WriteLine("      FIRST ERROR " + error + "\n      state " + Field<ThemeLabel>(page, "state").Text + ", working " + page.Working + "\n" + Field<TextBox>(form, "log").Text); Shot(form, "w-error"); form.Close(); Pump(() => form.IsDisposed, 12000, "close after an error"); throw; } // the scope serves one link, so this one has to end first
                form.Close(); Pump(() => form.IsDisposed, 8000, "close");
            }
        }
        finally
        {
            using (ScopeClient last = new ScopeClient(VxiTransport.Open(address, 3000, 3000))) { last.Send(":RUN"); Thread.Sleep(500); for (int k = 0; k < Changed.Length; k++) last.Send(Changed[k] + " " + own[k]); Thread.Sleep(300); last.Send(Changed[17] + " " + own[17]); last.Send(":ACQuire:MDEPth " + depth); Thread.Sleep(700); string[] after = last.QueryAll(Changed.Select(k => k + "?").ToArray()); for (int k = 0; k < after.Length; k++) if (after[k] != own[k]) { failures++; Console.WriteLine("      NOT RESTORED " + Changed[k] + ": " + own[k] + " -> " + after[k]); } ScopeState now = last.ReadState(); if (now.Depth != depth) failures++; Console.WriteLine("      scope afterwards: depth " + now.Depth + ", " + now.Trigger); }
        }
    }
    private static void Known(Generator generator, string address, string[] before, List<Bench> all)
    {
        string[] keep = Changed; using (ScopeClient client = new ScopeClient(VxiTransport.Open(address, 3000, 3000)))
        {
            ScopeState state = client.ReadState(); foreach (int c in new[] { 1, 2 }) if (!state.Channels[c - 1].Enabled) throw new Exception("CH" + c + " is off");
            File.WriteAllBytes(Path.Combine(output, "g0-before.png"), client.ReadScreen()); bool stopped = state.Trigger == "STOP"; double[] probe = state.Channels.Select(c => c.Probe).ToArray(); ScopeSession session = new ScopeSession(client); int bad = 0;
            try
            {
                client.Send(":MATH1:OPERator MULTiply\n:MATH1:SOURce1 CHANnel1\n:MATH1:SOURce2 CHANnel2\n:MATH1:DISPlay 1"); generator.Set("3b", 0); generator.Set("1b", 1); generator.Set("ab", 0); generator.Set("bb", 0);
                Console.WriteLine("      {0,-20}|{1,9}{2,9}{3,9} |{4,9}{5,9}{6,9} |{7,8}{8,8} |{9,8} |{10,7}{11,7} |{12,10}", "", "V gen", "V scope", "V prog", "I gen", "I scope", "I prog", "P scope", "P prog", "PF - th.", "THD I", "theory", "phi");
                foreach (Bench b in all)
                {
                    double fi = b.FI > 0 ? b.FI : b.F, av = 5, ai = 2; generator.Signal(1, b.V, b.F, av, b.OffsetV, 50); generator.Signal(2, b.I, fi, ai, b.OffsetI, b.Duty); generator.Set("1p", b.Phase); Thread.Sleep(150);
                    session.SetDepth(100000); AutoSetup setup = new AutoSetup(session, new[] { 1, 2 }, CancellationToken.None, x => { }); setup.Run(); Wave[] w = session.Capture(new[] { 1, 2 }, CancellationToken.None, null); PowerResult r = PowerMath.Analyze(w[0], w[1]);
                    double height = AutoSetup.StepUp(r.Voltage.Peak * r.Current.Peak / 3.5); client.Send(":MATH1:SCALe " + height.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)); client.Send(":MATH1:OFFSet 0"); client.Send(":TRIGger:SWEep AUTO\n:RUN"); Thread.Sleep(Math.Max(900, (int)(25000 * client.QueryNumber(":TIMebase:MAIN:SCALe?"))));
                    string[] items = client.QueryAll(new[] { ":MEASure:ITEM? VRMS,CHANnel1", ":MEASure:ITEM? VRMS,CHANnel2", ":MEASure:ITEM? VAVG,MATH1" }); double sv = ScopeClient.Number("v", items[0]), si = ScopeClient.Number("i", items[1]), sp = ScopeClient.Number("p", items[2]);
                    // Theory from ideal shapes over one second-independent common period.
                    double vv = 0, ii = 0, vi = 0; const int N = 36000; for (int k = 0; k < N; k++) { double x = (k + 0.5) / N, v = Shape(b.V, x, 50) + b.OffsetV / 100.0, i = Shape(b.I, x * fi / b.F + b.Phase / 360.0, b.Duty) + b.OffsetI / 100.0; vv += v * v; ii += i * i; vi += v * i; }
                    double tv = Math.Sqrt(vv / N) * av / 2 * probe[0], ti = Math.Sqrt(ii / N) * ai / 2 * probe[1], pf = vi / Math.Sqrt(vv * ii), thd = TheoryThd(b.I, b.Duty), phi = b.Phase > 180 ? 360 - b.Phase : -b.Phase; if (b.I == 1) phi += 1.8 * b.Duty - 90; if (b.I == 2) phi += 90; // the phase of the generator moves its CH2 ahead, seen on the scope: a leading current
                    List<string> wrong = new List<string>(); if (Math.Abs(r.Voltage.Rms / sv - 1) > 0.01) wrong.Add("V"); if (Math.Abs(r.Current.Rms / si - 1) > 0.01) wrong.Add("I"); if (Math.Abs(r.P - sp) > 0.015 * r.S) wrong.Add("P"); if (Math.Abs(r.PF - pf) > 0.015) wrong.Add("PF"); if (Math.Abs(r.Frequency / b.F - 1) > 2e-4) wrong.Add("f"); if (b.FI == 0 && Math.Abs(r.Current.Thd - thd) > 1) wrong.Add("THD"); double miss = Math.Abs(((r.Phi - phi) % 360 + 540) % 360 - 180); if (b.FI == 0 && !(miss <= 1)) wrong.Add("phi"); if (wrong.Count > 0) bad++;
                    Console.WriteLine("      {0,-20}|{1,9:0.000}{2,9:0.000}{3,9:0.000} |{4,9:0.0000}{5,9:0.0000}{6,9:0.0000} |{7,8:0.000}{8,8:0.000} |{9,8:+0.0000;-0.0000} |{10,7:0.00}{11,7:0.00} |{12,7:0.00}/{13} f {14:0.000} {15}", b.Name, tv, sv, r.Voltage.Rms, ti, si, r.Current.Rms, sp, r.P, r.PF - pf, r.Current.Thd, b.FI > 0 ? Double.NaN : thd, r.Phi, phi, r.Frequency, wrong.Count > 0 ? "<-- " + String.Join(",", wrong) : "");
                    if (b.Name == "sine 50 Hz 60") File.WriteAllBytes(Path.Combine(output, "g1-60.png"), client.ReadScreen());
                }
                // Does a longer record change the answer?
                generator.Signal(1, 0, 50, 5, 0, 50); generator.Signal(2, 1, 50, 2, 0, 50); generator.Set("1p", 60); Thread.Sleep(150); session.SetDepth(100000); new AutoSetup(session, new[] { 1, 2 }, CancellationToken.None, x => { }).Run();
                foreach (long points in new long[] { 100000, 1000000 }) { session.SetDepth(points); Stopwatch clock = Stopwatch.StartNew(); Wave[] w = session.Capture(new[] { 1, 2 }, CancellationToken.None, null); long read = clock.ElapsedMilliseconds; PowerResult r = PowerMath.Analyze(w[0], w[1]); Console.WriteLine("      {0,9} points: V {1:0.0000}  I {2:0.00000}  P {3:0.0000}  PF {4:0.00000}  THD I {5:0.000}  phi {6:0.000}  ({7} ms)", points, r.Voltage.Rms, r.Current.Rms, r.P, r.PF, r.Current.Thd, r.Phi, read); }
            }
            finally
            {
                client.Send(":RUN"); Thread.Sleep(500); for (int k = 0; k < keep.Length; k++) client.Send(keep[k] + " " + before[k]); Thread.Sleep(200); session.Restore(client); client.Send(keep[17] + " " + before[17]);
                string[] after = client.QueryAll(keep.Select(k => k + "?").ToArray()); for (int k = 0; k < keep.Length; k++) if (after[k] != before[k]) { bad++; Console.WriteLine("      NOT RESTORED " + keep[k] + ": " + before[k] + " -> " + after[k]); } Thread.Sleep(800); ScopeState now = client.ReadState(); if ((now.Trigger == "STOP") != stopped) { bad++; Console.WriteLine("      RUN/STOP differs from before"); } Console.WriteLine("      scope afterwards: depth " + now.Depth + ", " + now.Trigger); if (now.Depth != state.Depth) bad++;
            }
            if (bad > 0) throw new Exception(bad + " differences");
        }
    }
}