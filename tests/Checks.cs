using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RigolPower;

/// <summary>Usage: Checks.exe outputFolder [scopeAddress | live recordedStream]. Exit code is the number of failures.</summary>
internal static partial class Checks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags); // 2 = as composed on screen
    private static bool unseen; // the tests run on a hidden desktop
    private static int failures;
    private static string output;

    [STAThread]
    private static int Main(string[] args)
    {
        output = args[0]; Directory.CreateDirectory(output); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        // DoEvents without Application.Run would drop the UI context, and awaits would then resume on worker threads.
        WindowsFormsSynchronizationContext.AutoInstall = false; SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        if (args.Length > 1 && args[1] == "curves") { Run("long records: quick curves", LongCurves); return Finish(); }
        if (args.Length > 1 && args[1] == "calm") { Run("long records: quick curves", LongCurves); Run("errors: short in the status line", ShortErrors); Run("slow and breaking link: window stays alive", SlowLink); return Finish(); }
        if (args.Length > 1 && args[1] == "harmonics") { Run("harmonics: limits", Limits); Run("harmonics: page", HarmonicForm); return Finish(); }
        if (args.Length > 2 && args[1] == "emi") { Run("real scope: screen and emission", () => RealEmission(args[2])); return Finish(); }
        if (args.Length > 1 && args[1] == "demoemi") { Run("emission: demo examples and wiring", EmissionExamples); return Finish(); }
        if (args.Length > 1 && args[1] == "emi") { Run("emission: numbers", EmissionNumbers); return Finish(); }
        if (args.Length > 2 && args[1] == "fft") { Run("real scope: spectrum", () => RealFft(args[2])); return Finish(); }
        if (args.Length > 1 && args[1] == "fft") { Run("spectrum: numbers", FftNumbers); Run("spectrum: page", FftForm); return Finish(); }
        if (args.Length > 2 && args[1] == "quad") { Run("real scope: four channels", () => RealQuad(args[2])); return Finish(); }
        if (args.Length > 1 && args[1] == "quad") { Run("efficiency: numbers", EfficiencyNumbers); Run("three phases: numbers", ThreePhaseNumbers); Run("efficiency and three phases: pages", QuadForm); return Finish(); }
        if (args.Length > 1 && args[1] == "files") { Run("warnings: units, workbook, text file", Warned); Run("files: round trip and damage", FileRoundTrip); Run("files: pages, opening, report", FileForm); return Finish(); }
        if (args.Length > 1 && args[1] == "power") { Run("power: numbers", PowerNumbers); Run("power: demo signals and auto setup", DemoAuto); Run("power: page", PowerForm); return Finish(); }
        if (args.Length > 3 && args[1] == "generator") { Run("real scope: known signals", () => RealGenerator(args[2], args[3])); return Finish(); }
        if (args.Length > 2 && args[1] == "window") { Run("real scope: window", () => RealWindow(args[2])); return Finish(); }
        if (args.Length > 2 && args[1] == "long") { Run("real scope: long records", () => RealLong(args[2])); return Finish(); }
        if (args.Length > 2) { Run("live screen: stand-in scope", () => LiveOffline(args[2])); return Finish(); }
        if (args.Length > 1) { Run("real scope: read", () => RealScope(args[1])); Run("real scope: form", () => RealForm(args[1])); Run("real scope: live screen", () => RealLive(args[1])); Run("real scope: power", () => RealPower(args[1])); return Finish(); }
        Run("preferences: defaults and persistence", Preferences); Run("light theme: contrast", Palette); Run("address box", Address); Run("title: model of the scope", Title); Run("identity", Identity); Run("units", UnitText);
        Run("demo: state and depth options", Demo);
        Run("tcp: split replies, timeout, wrong device", Tcp); Run("vxi-11: pieces, several questions, silence", Vxi); Run("vxi-11: room for one link", OneLink); Run("lost link: several tries", Retry); Run("long records: quick curves", LongCurves); Run("errors: short in the status line", ShortErrors); Run("slow and breaking link: window stays alive", SlowLink); Run("form: demo, theme, language, memory", FormFlow);
        return Finish();
    }
    private static int Finish() { Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED"); return failures; }
    private static void Run(string name, Action test)
    {
        Stopwatch clock = Stopwatch.StartNew();
        try { test(); Console.WriteLine("ok    " + name + "  " + clock.ElapsedMilliseconds + " ms"); }
        catch (Exception error) { failures++; Console.WriteLine("FAIL  " + name + ": " + error); }
    }
    private static void Equal<T>(T expected, T actual, string what) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception(what + ": expected " + expected + ", got " + actual); }
    private static void True(bool value, string what) { if (!value) throw new Exception(what); }
    private static TError Throws<TError>(Action action) where TError : Exception { try { action(); } catch (TError error) { return error; } throw new Exception("expected " + typeof(TError).Name); }
    private static string TempFile() { return Path.Combine(output, "prefs-" + Guid.NewGuid().ToString("N") + ".ini"); }

    private sealed class PaintCount : NativeWindow { public int Paints; public PaintCount(Control c) { AssignHandle(c.Handle); } protected override void WndProc(ref Message m) { if (m.Msg == 0xF || m.Msg == 0x14) Paints++; base.WndProc(ref m); } }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    private static void MouseOver(Control c, string what)
    {
        PaintCount count = new PaintCount(c); for (int k = 0; k < 20; k++) { PostMessage(c.Handle, 0x200, IntPtr.Zero, new IntPtr((8 << 16) | (10 + k * 4))); Application.DoEvents(); } int seen = count.Paints; count.ReleaseHandle(); Console.WriteLine("      20 mouse moves over " + what + ": " + seen + " repaints"); True(seen <= 4, what + " flickers under the pointer");
    }
    private static double Light(Color c) { return new[] { c.R * 0.2126, c.G * 0.7152, c.B * 0.0722 }.Zip(new[] { c.R, c.G, c.B }, (w, v) => v == 0 ? 0 : w / v * (v <= 10 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4))).Sum(); }
    private static double Contrast(Color a, Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
    private static void Address()
    {
        using (MainForm form = new MainForm(new UserPreferences(TempFile()), a => { throw new IOException("unreachable"); }))
        {
            form.Show(); form.Activate(); Application.DoEvents(); AddressBox host = Field<AddressBox>(form, "host"); TextBox edit = Field<TextBox>(host, "edit"); Equal("192.168.1.35", host.Text, "address"); edit.Focus(); MouseOver(edit, "the address"); MouseOver(host, "its frame"); MouseOver(Field<ComboBox>(Field<PowerPage>(form, "power"), "timeDiv"), "a choice box");
            PostMessage(edit.Handle, 0x201, new IntPtr(1), new IntPtr((8 << 16) | 30)); PostMessage(edit.Handle, 0x202, IntPtr.Zero, new IntPtr((8 << 16) | 30)); Application.DoEvents(); Equal(host.Text.Length, edit.SelectionLength, "first click marks the address"); foreach (char c in "10.0.0.7") PostMessage(edit.Handle, 0x102, new IntPtr(c), IntPtr.Zero); Application.DoEvents(); Equal("10.0.0.7", host.Text, "typed over it"); Shot(form, "a1-typing");
            PostMessage(edit.Handle, 0x201, new IntPtr(1), new IntPtr((8 << 16) | 30)); PostMessage(edit.Handle, 0x202, IntPtr.Zero, new IntPtr((8 << 16) | 30)); Application.DoEvents(); Equal(0, edit.SelectionLength, "second click places the caret");
            ThemeMenu list = Field<ThemeMenu>(host, "list"); PostMessage(host.Handle, 0x201, new IntPtr(1), new IntPtr((12 << 16) | (host.Width - 10))); Application.DoEvents(); True(list.Visible, "list opens"); Equal("192.168.1.35,Demo Skop", String.Join(",", list.Items.Cast<ToolStripItem>().Select(i => i.Text)), "list"); using (Bitmap picture = new Bitmap(list.Width, list.Height)) { list.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size)); picture.Save(Path.Combine(output, "a2-list.png"), ImageFormat.Png); } list.Items[1].PerformClick(); list.Close(); Equal("Demo Skop", host.Text, "chosen");
            host.Text = "10.0.0.7"; edit.Focus(); PostMessage(edit.Handle, 0x100, new IntPtr(0x0D), IntPtr.Zero); Pump(() => Field<ThemeLabel>(form, "status").Text.EndsWith("Bağlantı kurulamadı: Skoptan veri alınamadı."), 3000, "Enter connects"); form.Close();
        }
    }
    private static void Title()
    {
        DemoTransport other = new DemoTransport(); Field<Dictionary<string, string>>(other, "values")["*IDN"] = "RIGOL TECHNOLOGIES,MSO5074,MS5A1,01.03";
        using (MainForm form = new MainForm(new UserPreferences(TempFile()), a => other))
        {
            form.Show(); Application.DoEvents(); True(form.Text.StartsWith("Rigol Power Analyzer V"), "no model while not connected: " + form.Text); Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ScopeClient>(form, "scope") != null && !Field<bool>(form, "busy"), 5000, "connect"); True(form.Text.StartsWith("Rigol MSO5074 Power Analyzer V"), "model of the scope: " + form.Text); Shot(form, "t1-title");
            string asked = null; PowerPage page = Field<PowerPage>(form, "power"); page.AskPath = (string name, string filter, string extension, ref int choice) => { asked = name; return null; }; int pick = 1; page.Ask(new PowerResult { Device = "MSO5074  MS5A1" }, "Excel|*.xlsx", "xlsx", ref pick, ""); True(asked.StartsWith("MSO5074_"), "file name: " + asked);
            Field<Button>(form, "disconnect").PerformClick(); True(form.Text.StartsWith("Rigol Power Analyzer V"), "model gone after disconnecting: " + form.Text); form.Close();
        }
        Equal("DHO1104_DEMO_", ScopeClient.FilePrefix("DHO1104 DEMO"), "demo file name"); Equal("Rigol_", ScopeClient.FilePrefix(null), "no model");
    }
    private static void Palette()
    {
        try
        {
            UiTheme.Dark = false; Dictionary<string, Color> ink = new Dictionary<string, Color> { { "text", UiTheme.Ink }, { "muted", UiTheme.Muted }, { "blue", UiTheme.Blue }, { "orange", UiTheme.Orange }, { "red", UiTheme.Red }, { "green", UiTheme.Green } }; for (int c = 1; c <= 4; c++) ink["CH" + c] = UiTheme.Channel(c);
            foreach (KeyValuePair<string, Color> pair in ink) { double worst = new[] { UiTheme.Panel, UiTheme.Window, UiTheme.Field }.Min(b => Contrast(pair.Value, b)); Console.WriteLine("      light " + pair.Key + " " + worst.ToString("0.0")); True(worst >= 6, "light theme, " + pair.Key + " is hard to read: " + worst); } True(Contrast(UiTheme.DisabledInk, UiTheme.Disabled) >= 4, "greyed out text"); foreach (Color fill in new[] { UiTheme.Success, UiTheme.Danger, UiTheme.Accent, UiTheme.Warning }) True(Contrast(Color.White, fill) >= 5, "white on a button " + fill);
        }
        finally { UiTheme.Dark = true; } Equal(Color.FromArgb(0x93, 0xA4, 0xB9).ToArgb(), UiTheme.Muted.ToArgb(), "dark theme untouched"); Equal(Color.FromArgb(24, 145, 92).ToArgb(), UiTheme.Success.ToArgb(), "dark theme untouched"); Equal(Color.FromArgb(255, 224, 0).ToArgb(), UiTheme.Channel(1).ToArgb(), "dark theme untouched");
    }

    private static void Preferences()
    {
        string file = TempFile(); UserPreferences first = new UserPreferences(file);
        True(first.Dark, "dark by default"); True(!first.English, "Turkish by default"); Equal(1000000L, first.SinglePoints, "single points");
        Equal(ChannelRole.Voltage, first.GetRole(1), "CH1"); Equal(ChannelRole.Current, first.GetRole(2), "CH2");
        first.Dark = false; first.English = true; first.Host = "10.0.0.7"; first.SetRole(1, ChannelRole.Current); first.Save(); first.Save();
        UserPreferences second = new UserPreferences(file);
        True(!second.Dark && second.English, "theme and language kept"); Equal("10.0.0.7", second.Host, "host"); Equal(ChannelRole.Current, second.GetRole(1), "role");
    }
    private static void Identity()
    {
        ScopeIdentity id = ScopeIdentity.Parse("RIGOL TECHNOLOGIES,HDO1104,HDO1B0,00.02.14"); Equal("HDO1104", id.Model, "model"); Equal(4, id.ChannelCount, "channels");
        ScopeIdentity hdo = ScopeIdentity.Parse("RIGOL TECHNOLOGIES,HDO1204,X,00.02.14"); Equal("50000000,25000000,10000000,10000000", String.Join(",", new[] { 1, 2, 3, 4 }.Select(n => hdo.DepthOptions(n).Last())), "largest depth of an HDO1204 by channels");
        Equal(2, ScopeIdentity.Parse("RIGOL TECHNOLOGIES,DHO1072,X,1").ChannelCount, "two channels"); Throws<InvalidOperationException>(() => ScopeIdentity.Parse("UNI-T,UTL8211+,1,2"));
    }
    private static void UnitText()
    {
        I18n.SetLanguage(false); Equal("10 ms", Units.Format(0.01, "s"), "ms"); Equal("1 V", Units.Format(1, "V"), "one"); Equal("1 kV", Units.Format(1000, "V"), "kilo");
        Equal("-2,71 V", Units.Format(-2.710096, "V"), "negative"); Equal("0 A", Units.Format(0, "A"), "zero"); Equal("10 MSa/s", Units.Format(1e7, "Sa/s"), "rate");
    }
    private static void Demo()
    {
        using (ScopeClient client = new ScopeClient(new DemoTransport()))
        {
            ScopeState state = client.ReadState(); Equal(4, state.EnabledCount, "enabled"); Equal("A", state.Channels[1].Unit, "unit"); Equal(1000000L, state.Depth, "depth");
            Equal("100000,1000000,10000000,25000000", String.Join(",", client.Identity.DepthOptions(4)), "four channels"); Equal(100000000L, client.Identity.DepthOptions(1).Last(), "one channel"); Equal(50000000L, client.Identity.DepthOptions(2).Last(), "two channels");
        }
    }
    private static void Tcp()
    {
        TcpListener server = new TcpListener(IPAddress.Loopback, 0); server.Start(); int port = ((IPEndPoint)server.LocalEndpoint).Port;
        Task.Run(() => Serve(server));
        using (ScopeClient client = new ScopeClient(new TcpTransport("127.0.0.1", port, 1000, 500)))
        {
            Equal("DHO1104", client.Identity.Model, "split reply"); Equal(1.5, client.QueryNumber("NUMBER?"), "number");
            Throws<IOException>(() => client.Query("SILENT?"));
            Throws<InvalidOperationException>(() => client.Query("NUMBER?")); // a late reply must never answer another question
        }
        server.Stop(); Throws<SocketException>(() => new TcpTransport("127.0.0.1", port, 5000, 500));
    }
    private static void Serve(TcpListener server)
    {
        using (TcpClient peer = server.AcceptTcpClient())
        using (StreamReader reader = new StreamReader(peer.GetStream(), Encoding.ASCII))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string[] parts = line == "*IDN?" ? new[] { "VOLT\n20", "M\nRIGOL TECH", "NOLOGIES,DHO1104,S", ",1\n" } : line == "NUMBER?" ? new[] { "1.5E+00\n" } : new string[0];
                foreach (string part in parts) { byte[] data = Encoding.ASCII.GetBytes(part); peer.GetStream().Write(data, 0, data.Length); Thread.Sleep(20); }
            }
        }
    }

    private static T Field<T>(object owner, string name) { for (Type t = owner.GetType(); t != null; t = t.BaseType) { FieldInfo f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic); if (f != null) return (T)f.GetValue(owner); } throw new MissingFieldException(name); }
    private static void Pump(Func<bool> done, int timeout, string what) { Stopwatch clock = Stopwatch.StartNew(); while (!done()) { if (clock.ElapsedMilliseconds > timeout) throw new TimeoutException(what); Block(Application.DoEvents); Thread.Sleep(5); } }
    private static double longestBlock;
    private static void Block(Action work) { Stopwatch clock = Stopwatch.StartNew(); work(); longestBlock = Math.Max(longestBlock, clock.Elapsed.TotalMilliseconds); }
    private static void Shot(Form form, string name) { Application.DoEvents(); using (Bitmap image = new Bitmap(form.Width, form.Height)) { using (Graphics g = Graphics.FromImage(image)) { IntPtr dc = g.GetHdc(); try { True(PrintWindow(form.Handle, dc, 2), "capture"); } finally { g.ReleaseHdc(dc); } } image.Save(Path.Combine(output, name + ".png"), ImageFormat.Png); } }
    private static IEnumerable<Control> All(Control root) { return root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(All(c))); }

    private static Rectangle[] Places(Form form) { return All(form).OfType<ThemeLabel>().Select(l => l.Bounds).ToArray(); }

    private static void FormFlow()
    {
        string file = TempFile();
        using (MainForm form = new MainForm(new UserPreferences(file), a => { throw new IOException("unreachable"); }))
        {
            form.Show(); Application.DoEvents(); Equal(new Size(1100, 728), form.Size, "first size"); form.Size = new Size(900, 500); Equal(new Size(1100, 728), form.Size, "smallest size");
            foreach (Control c in All(form)) if (c is ButtonBase) foreach (string word in c.Text.Split(' ')) True(word.Length == 0 || !Char.IsLower(word[0]), "every word of a caption starts with a capital: " + c.Text); Shot(form, "1-dark-tr-disconnected"); Rectangle[] places = Places(form);
            foreach (Card card in All(form).OfType<Card>()) True(card.Right <= card.Parent.ClientSize.Width && card.Bottom <= card.Parent.ClientSize.Height, "card cut off at the smallest window: " + card.Bounds);
            Field<Button>(form, "connect").PerformClick(); Pump(() => Field<ThemeLabel>(form, "status").Text.EndsWith("Bağlantı kurulamadı: Skoptan veri alınamadı.") && !Field<bool>(form, "busy"), 3000, "failed connect");
            True(Field<Button>(form, "connect").Enabled, "can retry"); ThemeLabel line = Field<ThemeLabel>(form, "status");
            True(line.Text.StartsWith("Bağlanmadı  |  ") && line.ForeColor == UiTheme.Red && form.Text.EndsWith("- Bağlanmadı"), "disconnected state: " + form.Text + " / " + line.Text); Shot(form, "1-dark-tr-failed");
            Field<AddressBox>(form, "host").Text = "Demo Skop"; Field<Button>(form, "connect").PerformClick();
            Pump(() => Field<ComboBox>(Field<DevicePage>(form, "device"), "single").Items.Count == 4 && !Field<bool>(form, "busy"), 1000, "demo connect");
            Shot(form, "2-dark-tr-demo"); True(form.Text.EndsWith("Bağlandı [DEMO]"), "title when connected: " + form.Text);
            Color[] turkish = SwitchPixels(form); Field<ComboBox>(form, "LanguagePicker").SelectedIndex = 1; True(BecomesTrue(() => !turkish.SequenceEqual(SwitchPixels(form))), "switch keeps the old language");
            Shot(form, "2-dark-en-demo"); Field<ComboBox>(form, "LanguagePicker").SelectedIndex = 0; True(BecomesTrue(() => turkish.SequenceEqual(SwitchPixels(form))), "switch returns to Turkish"); True(places.SequenceEqual(Places(form)), "labels moved when their text changed");
            Field<ComboBox>(Field<DevicePage>(form, "device"), "single").SelectedIndex = 2; Field<ThemeSwitch>(form, "ThemeToggle").Checked = false; Field<ComboBox>(form, "LanguagePicker").SelectedIndex = 1;
            Field<Button>(form, "logToggle").PerformClick(); Shot(form, "3-light-en-demo"); Field<Button>(form, "logClose").PerformClick(); True(!Field<Card>(form, "logCard").Visible, "log closes with its own button"); Field<Button>(form, "logToggle").PerformClick(); True(Field<Card>(form, "logCard").Visible, "log opens again");
            foreach (Control control in All(form)) if (!(control is TextBoxBase) && control.Text.IndexOfAny("çğışöüÇĞİŞÖÜ".ToCharArray()) >= 0) throw new Exception("untranslated: " + control.Text);
            Equal(UiTheme.Green, line.ForeColor, "connected is green"); HelpFlow(form); ResizeAndSwitch(form, places);
            Field<Button[]>(form, "tabs")[1].PerformClick(); VideoView view = Field<VideoView>(Field<LivePage>(form, "live"), "view"); Equal(new Size(864, 540), view.Size, "scope picture fills the smallest window exactly");
            foreach (int side in new[] { 1, 2, 3, 4, 5, 6, 7, 8 })
            {
                int[] rect = { 100, 100, 100 + 1400, 100 + 1000 }; IntPtr memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16); System.Runtime.InteropServices.Marshal.Copy(rect, 0, memory, 4); SendMessage(form.Handle, 0x214, new IntPtr(side), memory);
                int[] got = new int[4]; System.Runtime.InteropServices.Marshal.Copy(memory, got, 0, 4); System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); form.Size = new Size(got[2] - got[0], got[3] - got[1]); Application.DoEvents();
                True(Math.Abs(view.Width - view.Height * 1.6) <= 2, "window keeps the picture shape, edge " + side + ": " + view.Size); True((side == 1 || side == 4 || side == 7 ? got[2] == rect[2] : got[0] == rect[0]) && (side == 3 || side == 4 || side == 5 ? got[3] == rect[3] : got[1] == rect[1]), "opposite edge stays, edge " + side);
            }
            form.Size = form.MinimumSize;
            Field<Button[]>(form, "tabs")[3].PerformClick(); Shot(form, "4-light-en-placeholder");
            Pump(() => !Field<bool>(form, "polling"), 3000, "idle"); form.Close();
        }
        UserPreferences kept = new UserPreferences(file); True(!kept.Dark && kept.English, "theme and language remembered"); Equal(1000000L, kept.SinglePoints, "always starts with 1M points"); File.AppendAllText(file, "SinglePoints=25000000\r\n"); kept = new UserPreferences(file); Equal(1000000L, kept.SinglePoints, "a choice stored by an earlier version is ignored"); kept.Save(); True(!File.ReadAllText(file).Contains("SinglePoints"), "and removed");
        I18n.SetLanguage(false);
    }

    // Every tab has its own wiring; the same button or a tab ends the help.
    private static void HelpFlow(Form form)
    {
        Button button = Field<Button>(form, "helpButton"); HelpPage help = Field<HelpPage>(form, "help"); Button[] tabs = Field<Button[]>(form, "tabs"); Control[] pages = Field<Control[]>(form, "pages"); HelpText text = Field<HelpText>(help, "text"); ComboBox language = Field<ComboBox>(form, "LanguagePicker"); ThemeSwitch theme = Field<ThemeSwitch>(form, "ThemeToggle"); bool dark = theme.Checked; int before = language.SelectedIndex; Field<Card>(form, "logCard").Visible = false;
        foreach (string sentence in HelpText.Sentences) True(I18n.Knows(sentence), "untranslated: " + sentence);
        foreach (int english in new[] { 0, 1 })
        {
            language.SelectedIndex = english; theme.Checked = english == 0; for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].PerformClick(); button.PerformClick(); Application.DoEvents(); True(help.Visible && pages.All(p => !p.Visible) && (int)help.Kind == i, "help of tab " + i); Shot(form, "help-" + (english == 1 ? "en" : "tr") + i); True(text.TextEnd > 0 && text.TextEnd <= text.Height, "help text fits, tab " + i + ": " + text.TextEnd + " of " + text.Height); foreach (string word in button.Text.Split((char)32)) True(Char.IsUpper(word[0]), "capital: " + button.Text);
                if (i % 2 == 0) button.PerformClick(); else tabs[i].PerformClick(); True(!help.Visible && pages[i].Visible, "page is back, tab " + i);
            }
        }
        foreach (int i in new[] { 0, 4 })
        {
            tabs[i].PerformClick(); button.PerformClick(); Rectangle area = form.RectangleToClient(help.RectangleToScreen(help.ClientRectangle)); Func<string> seen = () => { using (Bitmap whole = Capture(form)) using (Bitmap part = whole.Clone(area, PixelFormat.Format32bppArgb)) using (MemoryStream memory = new MemoryStream()) { part.Save(memory, ImageFormat.Bmp); return Convert.ToBase64String(System.Security.Cryptography.SHA1.Create().ComputeHash(memory.ToArray())); } };
            language.SelectedIndex = 1; form.Refresh(); string english = seen(); language.SelectedIndex = 0; string turkish = seen(); form.Refresh(); True(turkish != english && turkish == seen(), "open help follows the language to Turkish, tab " + i); language.SelectedIndex = 1; Equal(english, seen(), "open help follows the language to English, tab " + i); button.PerformClick();
        }
        Size small = form.Size; tabs[4].PerformClick(); button.PerformClick(); form.Size = new Size(1700, 1000); Shot(form, "help-large"); for (int i = 1; i < tabs.Length; i++) { tabs[i].PerformClick(); Equal(pages[i].Parent.ClientSize, pages[i].Size, "size of page " + i + " opened later"); } form.Size = small; for (int i = 1; i < tabs.Length; i++) { tabs[i].PerformClick(); Equal(pages[i].Parent.ClientSize, pages[i].Size, "size of page " + i + " in the small window"); } tabs[0].PerformClick(); language.SelectedIndex = before; theme.Checked = dark; Field<Card>(form, "logCard").Visible = true; Application.DoEvents();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    // Drags the window through many sizes, then compares the screen with a complete repaint. Any difference is a leftover.
    private static void NoTraces(Form form)
    {
        Size small = form.Size;
        foreach (int width in new[] { 0, 7 }) foreach (bool grow in new[] { true, false })
        {
            for (int i = 0; i <= 12; i++) { int step = grow ? i : 12 - i; form.Size = new Size(small.Width + step * width, small.Height + step * 5); Application.DoEvents(); }
            using (Bitmap seen = Capture(form))
            {
                form.Refresh(); Application.DoEvents();
                // On a busy computer the picture after Refresh can reach the screen late, so only that one is taken again.
                for (int attempt = 0; ; attempt++) using (Bitmap clean = Capture(form))
                {
                    int different = 0; Rectangle where = Rectangle.Empty; for (int y = 0; y < seen.Height; y++) for (int x = 0; x < seen.Width; x++) if (!((x < 12 || x >= seen.Width - 12) && (y < 12 || y >= seen.Height - 12)) && seen.GetPixel(x, y) != clean.GetPixel(x, y)) { where = different++ == 0 ? new Rectangle(x, y, 1, 1) : Rectangle.Union(where, new Rectangle(x, y, 1, 1)); } // the round window corners show the desktop
                    if (different > 0 && attempt < 5) { Thread.Sleep(100); Application.DoEvents(); continue; } if (different > 0) { seen.Save(Path.Combine(output, "traces.png"), ImageFormat.Png); clean.Save(Path.Combine(output, "traces-clean.png"), ImageFormat.Png); } Equal(0, different, "leftover pixels at " + where + " after " + (grow ? "growing" : "shrinking")); break;
                }
            }
        }
    }
    // Reads the real screen. PrintWindow makes the window draw itself again and so hides missing repaints.
    private static Bitmap Capture(Form form)
    {
        for (int attempt = 0; !OnTop(form); attempt++)
        {
            True(attempt < 20, "test window is covered, screen cannot be read"); form.TopMost = false; form.TopMost = true; form.Activate(); Application.DoEvents(); Thread.Sleep(50);
        }
        for (int i = 0; i < 4; i++) { Application.DoEvents(); DwmFlush(); } // waits until Windows has really put the window on screen
        Bitmap image = new Bitmap(form.Width, form.Height); using (Graphics g = Graphics.FromImage(image)) try { g.CopyFromScreen(form.Location, Point.Empty, form.Size); } catch (System.ComponentModel.Win32Exception) { if (!unseen) Console.WriteLine("      NOT TESTED on this desktop: missing repaints, it has no screen to read"); unseen = true; IntPtr dc = g.GetHdc(); try { True(PrintWindow(form.Handle, dc, 2), "capture"); } finally { g.ReleaseHdc(dc); } } return image;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    // Never read pixels that belong to somebody else's window.
    private static bool OnTop(Form form)
    {
        for (int x = 0; x < 5; x++) for (int y = 0; y < 5; y++)
            if (GetAncestor(WindowFromPoint(new Point(form.Left + 3 + x * (form.Width - 7) / 4, form.Top + 3 + y * (form.Height - 7) / 4)), 2) != form.Handle) return false;
        return true;
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmFlush();
    private static bool BecomesTrue(Func<bool> test) { Stopwatch clock = Stopwatch.StartNew(); while (!test()) if (clock.ElapsedMilliseconds > 1500) return false; return true; }
    private static Color[] SwitchPixels(Form form)
    {
        ThemeSwitch toggle = Field<ThemeSwitch>(form, "ThemeToggle"); Rectangle area = form.RectangleToClient(toggle.RectangleToScreen(toggle.ClientRectangle));
        using (Bitmap image = Capture(form)) return Enumerable.Range(0, area.Width * area.Height).Select(i => image.GetPixel(area.X + i % area.Width, area.Y + i / area.Width)).ToArray();
    }
    // Follows Windows: the deepest control is asked first, and "transparent" passes the question to its parent.
    private static int HitTest(Form form, int x, int y)
    {
        Control target = form; Control child; while ((child = target.GetChildAtPoint(target.PointToClient(new Point(x, y)), GetChildAtPointSkip.Invisible)) != null) target = child;
        IntPtr at = new IntPtr((y << 16) | (x & 0xffff));
        for (; target != null; target = target.Parent) { int hit = SendMessage(target.Handle, 0x84, IntPtr.Zero, at).ToInt32(); if (hit != -1) return hit; }
        return 0;
    }
    private static void ResizeAndSwitch(Form form, Rectangle[] places)
    {
        Size small = form.Size; List<double> steps = new List<double>();
        for (int i = 0; i < 40; i++) { Stopwatch clock = Stopwatch.StartNew(); form.Size = new Size(small.Width + (i % 20) * 20, small.Height + (i % 20) * 10); form.Update(); Application.DoEvents(); steps.Add(clock.Elapsed.TotalMilliseconds); }
        steps.Sort(); Console.WriteLine("      resize step median " + steps[20].ToString("0.0") + " ms, slowest " + steps[39].ToString("0.0") + " ms"); True(steps[20] < 60, "resizing is slow"); // about 10-15 ms alone, 166 ms with the old nested tables; the scope suite runs at the same time
        ThemeLabel status = Field<ThemeLabel>(form, "status"); True(places.SequenceEqual(Places(form)), "controls moved while resizing"); Control bar = Field<Button>(form, "connect").Parent; form.Size = new Size(1700, 900); Equal(bar.Parent.ClientSize.Width - 10, bar.Right, "connection bar reaches the right edge");
        Shot(form, "6-large"); form.Size = small; Application.DoEvents();
        NoTraces(form); ThemeSwitch theme = Field<ThemeSwitch>(form, "ThemeToggle"); theme.Checked = !theme.Checked; NoTraces(form); theme.Checked = !theme.Checked;
        Rectangle w = form.RectangleToScreen(form.ClientRectangle);
        Equal(17, HitTest(form, w.Right - 2, w.Bottom - 2), "corner"); Equal(17, HitTest(form, w.Right - 20, w.Bottom - 20), "inner corner"); Equal(11, HitTest(form, w.Right - 6, w.Top + 300), "right edge");
        Equal(15, HitTest(form, w.Left + 400, w.Bottom - 6), "bottom edge"); Equal(10, HitTest(form, w.Left + 6, w.Top + 300), "left edge"); Equal(12, HitTest(form, w.Left + 400, w.Top + 2), "top edge");
        Control box = Field<AddressBox>(form, "host"); Point corner = form.PointToClient(box.PointToScreen(Point.Empty));
        using (Bitmap image = Capture(form)) for (int x = 4; x < box.Width - 30; x++) foreach (int y in new[] { 4, box.Height - 5 }) if (x > 7) Equal(UiTheme.Field.ToArgb(), image.GetPixel(corner.X + x, corner.Y + y).ToArgb(), "address box background at " + x + "," + y);
        ThemeSwitch toggle = Field<ThemeSwitch>(form, "ThemeToggle"); bool english = I18n.English;
        using (Font small8 = new Font("Segoe UI", 8, FontStyle.Bold))
            foreach (bool language in new[] { false, true }) for (int side = 0; side < 2; side++) { I18n.SetLanguage(language); toggle.Checked = !toggle.Checked; True(TextRenderer.MeasureText(toggle.StateText, small8, Size.Empty, TextFormatFlags.NoPadding).Width <= toggle.Width - 25, "switch text too long: " + toggle.StateText); }
        I18n.SetLanguage(english);
        foreach (int x in new[] { 3, toggle.Width / 2, toggle.Width / 2, toggle.Width - 3 }) // the repeated middle click arrives as a double click
        {
            bool before = toggle.Checked; IntPtr at = new IntPtr((10 << 16) | x); SendMessage(toggle.Handle, 0x201, new IntPtr(1), at); SendMessage(toggle.Handle, 0x202, IntPtr.Zero, at); True(before != toggle.Checked, "switch ignored a click at " + x);
            SendMessage(toggle.Handle, 0x203, new IntPtr(1), at); SendMessage(toggle.Handle, 0x202, IntPtr.Zero, at); True(before == toggle.Checked, "switch ignored the second quick click at " + x);
        }
    }

    private static void RealScope(string address)
    {
        using (ScopeClient client = new ScopeClient(VxiTransport.Open(address, 3000, 3000)))
        {
            Stopwatch clock = Stopwatch.StartNew(); ScopeState before = client.ReadState(); Console.WriteLine("      state in " + clock.ElapsedMilliseconds + " ms, trigger " + before.Trigger + ", channels on " + before.EnabledCount);
        }
    }
    private static void RealForm(string address)
    {
        UserPreferences settings = new UserPreferences(TempFile()); settings.Host = address;
        using (MainForm form = new MainForm(settings, a => VxiTransport.Open(a, 3000, 3000)))
        {
            form.Show(); Application.DoEvents(); List<long> times = new List<long>(); Random random = new Random(1);
            // Disconnect at arbitrary moments, also in the middle of a poll, and reconnect without any pause.
            Field<System.Windows.Forms.Timer>(form, "poll").Interval = 50;
            for (int i = 0; i < 25; i++)
            {
                Stopwatch clock = Stopwatch.StartNew(); if (i == 1) longestBlock = 0; Block(Field<Button>(form, "connect").PerformClick);
                Pump(() => !Field<bool>(form, "busy"), 8000, "connect " + i); times.Add(clock.ElapsedMilliseconds);
                True(Field<ScopeClient>(form, "scope") != null, "cycle " + i + ": " + Field<ThemeLabel>(form, "status").Text);
                long stay = random.Next(0, 300); clock.Restart(); Pump(() => clock.ElapsedMilliseconds > stay, 1000, "stay");
                Block(Field<Button>(form, "disconnect").PerformClick); True(Field<ScopeClient>(form, "scope") == null, "disconnected at once");
            }
            times.Sort(); Console.WriteLine("      25 connect cycles: median " + times[12] + " ms, slowest " + times[24] + " ms"); // Connect time follows the network; the window itself must never hang while waiting for it.
            Console.WriteLine("      longest window block " + longestBlock.ToString("0") + " ms"); True(times[24] < 4000, "slow connect"); True(longestBlock < 700, "window froze"); // about 60 ms alone; the other suites run at the same time
            Field<Button>(form, "connect").PerformClick(); Pump(() => !Field<bool>(form, "busy"), 8000, "final connect"); ScopeClient steady = Field<ScopeClient>(form, "scope"); int replies = 0; steady.Traffic += (sent, text) => { if (!sent) replies++; };
            Stopwatch hold = Stopwatch.StartNew(); Pump(() => hold.ElapsedMilliseconds > 10000, 11000, "hold"); True(steady == Field<ScopeClient>(form, "scope"), "link held without renewal"); Console.WriteLine("      held 10 s, " + replies + " replies"); Shot(form, "5-real-scope");
            Pump(() => !Field<bool>(form, "polling"), 3000, "idle"); form.Close();
        }
    }
}
