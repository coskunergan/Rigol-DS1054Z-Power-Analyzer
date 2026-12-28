using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;
using RigolPower;

internal static partial class Checks
{
    private const string WindowsText = "Aktarma bağlantısından veriler okunamadı: Bağlanılan uygun olarak belli bir süre içinde yanıt vermediğinden veya kurulan bağlanılan ana bilgisayar yanıt vermediğinden bir bağlantı kurulamadı.\r\nParametre adı: buffer";
    // Drawing, zooming and moving a record of 25 million points must not stop the window, and must show the same curve.
    private static void LongCurves()
    {
        const int All = 25000000; Random random = new Random(3); Wave v = Volts(1e8, All, 0.01, k => 0.005 * Math.Sin(2 * Math.PI * 50e-8 * k) + (k % 1300000 == 7 ? 0.004 : 0)), i = Volts(1e8, All, 0.01, k => 0.003 * Math.Sin(2 * Math.PI * 50e-8 * k - 0.5)); i.Channel = 2; i.Unit = "A"; PowerResult r = PowerMath.Analyze(v, i);
        for (int t = 0; t < 40; t++) { double count = t == 0 ? All : Math.Pow(10, 3.4 + 4 * random.NextDouble()), from = t == 0 ? 0 : random.NextDouble() * (All - count); if (count > All) continue; RigolPower.Trace a = PowerMath.Slice(k => v[k] * i[k], All, from, count, 700), b = PowerMath.Slice(k => v[k] * i[k], All, from, count, 700, r.PowerBlocks); True(a.Low.SequenceEqual(b.Low) && a.High.SequenceEqual(b.High), "same curve from " + from + " for " + count); }
        using (Form form = new Form { ClientSize = new Size(1500, 700) }) using (WaveView view = new WaveView { Dock = DockStyle.Fill })
        {
            form.Controls.Add(view); form.Show(); view.Result = r; view.Refresh(); double most = 0, sum = 0; int n = 0; Action draw = () => { Stopwatch clock = Stopwatch.StartNew(); view.Refresh(); double one = clock.Elapsed.TotalMilliseconds; most = Math.Max(most, one); sum += one; n++; };
            for (int k = 0; k < 12; k++) { view.Zoom(1.5, 0.3); draw(); } for (int k = 0; k < 14; k++) { view.Zoom(1 / 1.5, 0.6); draw(); }
            Console.WriteLine("      25M points: drawn in " + (sum / n).ToString("0") + " ms, slowest " + most.ToString("0") + " ms"); True(sum / n < 120 && most < 300, "drawing is quick");
        }
    }
    private static void ShortErrors()
    {
        string kept = Failure.Folder; Failure.Folder = Path.Combine(output, "errors"); if (Directory.Exists(Failure.Folder)) Directory.Delete(Failure.Folder, true);
        Func<int, Exception> disk = code => new IOException(WindowsText, unchecked((int)0x80070000) | code);
        List<Exception> all = new List<Exception> { new ScopeBusyException(), new TimeoutException(WindowsText), new IOException(WindowsText), new IOException(WindowsText, new SocketException(10060)), new UnauthorizedAccessException(WindowsText), new OutOfMemoryException(WindowsText), new FileNotFoundException(WindowsText), new DirectoryNotFoundException(WindowsText), new PathTooLongException(WindowsText), new FormatException(WindowsText), new InvalidOperationException(WindowsText), new NullReferenceException(WindowsText), new AggregateException(new TimeoutException(WindowsText)), disk(32), disk(112), disk(19), disk(5) };
        all.AddRange(new[] { 10054, 10061, 10051, 10065, 11001, 10049 }.Select(c => (Exception)new SocketException(c)));
        string[] heads = { "Bağlantı kurulamadı:", "Bağlantı kayboldu:", "Ölçüm durdu:", "Kaydedilemedi:", "Açılamadı:", "Canlı görüntü alınamadı:", "Fare komutu gönderilemedi:", "Ekran görüntüsü alınamadı:", "Kayıt başlatılamadı:", "Hesaplanamadı:", "Arama yapılamadı:" };
        using (MainForm form = new MainForm(new UserPreferences(TempFile()), Cable.Open))
        {
            form.Show(); form.Size = form.MinimumSize; Application.DoEvents(); ThemeLabel line = Field<ThemeLabel>(form, "status"); int widest = 0;
            foreach (bool english in new[] { false, true })
            {
                I18n.SetLanguage(english); foreach (string head in heads) True(I18n.Knows(head), "translated: " + head);
                foreach (Exception error in all)
                {
                    string text = Failure.Short(error), detail = Failure.Detail(error); True(text.Length > 5 && text.Length <= Failure.Longest && text.IndexOf('\n') < 0 && I18n.Own(text), error.GetType().Name + " says: " + text); True(detail.Length > text.Length && detail.IndexOf('\n') < 0, "log has the rest: " + detail);
                    foreach (string head in heads) widest = Math.Max(widest, TextRenderer.MeasureText(I18n.T("Bağlanmadı") + "  |  " + I18n.T(head) + " " + text, line.Font).Width);
                }
            }
            I18n.SetLanguage(false); Console.WriteLine("      widest message " + widest + " of " + line.Width + " px"); True(widest < line.Width, "fits the smallest window");
            Equal("Dosya başka bir programda açık.", Failure.Short(disk(32)), "file in use"); Equal("Disk dolu.", Failure.Short(disk(112)), "disk full"); Equal("", Failure.Detail(new IOException("Skop bağlantıyı kapattı.")), "nothing said twice");
            form.Report(new InvalidOperationException(WindowsText)); Equal("Beklenmeyen hata, ayrıntı günlükte.", line.Text, "unexpected error"); True(Field<TextBoxBase>(form, "log").Text.Contains("Aktarma") && File.ReadAllText(Path.Combine(Failure.Folder, "error.log")).Contains("Aktarma"), "kept in the log and in a file"); form.Close();
        }
        Failure.Folder = kept;
    }

    /// <summary>A demo scope that takes its time for every answer and breaks when told to, in the words of Windows.</summary>
    private sealed class Lazy : IScopeTransport
    {
        public static volatile int Delay; public static volatile bool Out; public static volatile string BreakAt; public static volatile string Refuse; private readonly DemoTransport demo = new DemoTransport(); private bool dead;
        public static IScopeTransport Open(string address) { Thread.Sleep(Delay); if (Out) throw new TimeoutException(WindowsText); return new Lazy(); }
        private void Test() { Thread.Sleep(Delay); dead |= Out; if (dead) throw new IOException(WindowsText, new SocketException(10060)); }
        public void Send(string c) { string at = BreakAt, no = Refuse; if (at != null && c.Contains(at)) { BreakAt = null; dead = true; } if (no != null && c.Contains(no)) { Refuse = null; throw new TimeoutException(WindowsText); } Test(); demo.Send(c); }
        public string ReadLine() { Test(); return demo.ReadLine(); } public byte[] ReadBlock() { Test(); return demo.ReadBlock(); } public void DiscardPending() { } public int ReadTimeout { set { } } public void Dispose() { Thread.Sleep(Delay); }
    }
    private static void SlowLink()
    {
        Lazy.Out = false; Lazy.BreakAt = Lazy.Refuse = null; Lazy.Delay = 60; List<string> said = new List<string>(), every = new List<string>(); double worst = 0; Action<string> step = what => { worst = Math.Max(worst, longestBlock); Console.WriteLine("      " + what + ": longest window block " + longestBlock.ToString("0") + " ms"); True(longestBlock < 500, "window froze: " + what); longestBlock = 0; };
        using (MainForm form = new MainForm(new UserPreferences(TempFile()), Lazy.Open))
        {
            form.Show(); Application.DoEvents(); ThemeLabel line = Field<ThemeLabel>(form, "status"); line.TextChanged += (s, e) => { said.Add(line.Text); every.Add(line.Text); }; PowerPage page = Field<PowerPage>(form, "power"); Button single = Field<Button>(page, "single"), connectButton = Field<Button>(form, "connect"), disconnect = Field<Button>(form, "disconnect"); Button[] tabs = Field<Button[]>(form, "tabs");
            typeof(MainForm).GetField("retryPause", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(form, 60); Field<System.Windows.Forms.Timer>(form, "poll").Interval = 100; Func<bool> quiet = () => !Field<bool>(form, "busy") && !page.Working;
            Action connect = () => { Block(connectButton.PerformClick); Pump(() => Field<ScopeClient>(form, "scope") != null && quiet(), 30000, "connect"); Block(tabs[2].PerformClick); }; longestBlock = 0; connect(); step("connecting");
            foreach (Button tab in tabs) { Block(tab.PerformClick); Stopwatch look = Stopwatch.StartNew(); Pump(() => look.ElapsedMilliseconds > 250, 2000, "look"); } Block(tabs[2].PerformClick); step("walking through the pages");
            PowerResult old = page.Last; Block(single.PerformClick); Pump(() => page.Last != old && quiet(), 60000, "record"); step("measuring");
            Block(single.PerformClick); Stopwatch some = Stopwatch.StartNew(); Pump(() => some.ElapsedMilliseconds > 400, 2000, "a while"); Block(single.PerformClick); Pump(quiet, 30000, "stop"); step("stopping");
            // The link breaks while a record is being read: the measurement ends, the link comes back, the next record works.
            foreach (string at in new[] { ":SINGle", ":WAVeform:DATA?", ":WAVeform:PREamble?" })
            {
                said.Clear(); Lazy.BreakAt = at; Block(single.PerformClick); Pump(quiet, 60000, "end after " + at); True(Lazy.BreakAt == null, at + " was sent"); True(said.Any(x => x.StartsWith("Ölçüm durdu:")), "says so: " + String.Join(" / ", said)); Pump(() => page.Ready && !Field<bool>(form, "polling") && line.Text.StartsWith("Bağlandı"), 60000, "link back");
                old = page.Last; Block(single.PerformClick); Pump(() => page.Last != old && quiet(), 60000, "record afterwards"); step("break at " + at);
            }
            // A setting the scope refuses in an unexpected way must not keep the next measurement waiting for ever.
            ComboBox mode = Field<ComboBox>(page, "mode"); Lazy.Refuse = ":ACQuire:TYPE"; System.Reflection.MethodInfo tell = typeof(PowerPage).GetMethod("Tell", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); tell.Invoke(page, new object[] { ":ACQuire:TYPE NORMal" });
            Pump(() => Lazy.Refuse == null, 5000, "refused"); old = page.Last; Pump(() => page.Ready, 30000, "ready"); Block(single.PerformClick); Pump(quiet, 30000, "the measurement ends"); // the first one may find the link broken
            if (page.Last == old) { Pump(() => page.Ready && !Field<bool>(form, "polling") && line.Text.StartsWith("Bağlandı"), 60000, "link back"); Block(single.PerformClick); Pump(() => page.Last != old && quiet(), 60000, "record after a refused setting"); } step("refused setting");
            Lazy.Out = true; Pump(() => Field<ScopeClient>(form, "scope") == null, 60000, "gives up"); step("scope gone"); Block(connectButton.PerformClick); Pump(quiet, 30000, "no scope"); True(line.Text.Contains("Bağlantı kurulamadı: Skop yanıt vermedi."), "reason: " + line.Text); step("connecting without a scope");
            Lazy.Out = false; connect(); Block(disconnect.PerformClick); Pump(() => quiet() && Field<ScopeClient>(form, "scope") == null, 30000, "disconnected"); connect(); step("off and on");
            string longest = every.OrderByDescending(x => x.Length).First(); Console.WriteLine("      longest line: " + longest); True(longest.Length <= 100 && every.All(x => !x.Contains("Aktarma")), "short lines: " + longest);
            Lazy.Delay = 200; Block(single.PerformClick); some.Restart(); Pump(() => some.ElapsedMilliseconds > 500, 2000, "a while"); some.Restart(); Block(form.Close); Equal("Kapatılıyor…", line.Text, "closing is announced"); Pump(() => form.IsDisposed || !form.Visible, 30000, "closing while measuring"); Console.WriteLine("      closed in " + some.ElapsedMilliseconds + " ms"); Lazy.Delay = 0;
        }
    }
}
