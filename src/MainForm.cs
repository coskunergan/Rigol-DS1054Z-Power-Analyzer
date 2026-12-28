using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace RigolPower
{
    public sealed class MainForm : WindowFrame
    {
        public const string AuthorUrl = "https://www.firatdeveci.com";
        /// <summary>Carries the model the connected scope reports, or no model at all.</summary>
        public static string ProgramTitle(string model) { model = (model ?? "").Replace("DEMO", "").Trim(); return "Rigol " + (model.Length > 0 ? model + " " : "") + "Power Analyzer V0.1"; }
        private const int MaxLogLength = 400000;
        private static readonly string[] TabNames = { "Cihaz", "Canlı Ekran", "Güç Kalitesi", "Harmonikler", "Verim", "3-Faz Güç", "FFT" };
        private static readonly int[] TabPlaces = { 0, 1, 2, 3, 5, 6, 4 }; // the spectrum stands beside the harmonics

        private readonly UserPreferences preferences;
        private readonly Func<string, IScopeTransport> open;
        private readonly DevicePage device;
        private readonly LivePage live;
        private readonly PowerPage power;
        private readonly HarmonicPage harmonics;
        private readonly FftPage fft;
        private readonly QuadPage efficiency, phases;
        private readonly AddressBox host = new AddressBox { Size = new Size(190, 30) };
        private readonly ActionButton connect = Action(ActionGlyph.Connect, ButtonRole.Success, 108), disconnect = Action(ActionGlyph.Disconnect, ButtonRole.Danger, 140),
            search = Action(ActionGlyph.Search, ButtonRole.Accent, 126), cancel = Action(ActionGlyph.Cancel, ButtonRole.Warning, 86),
            openFile = Action(ActionGlyph.Folder, ButtonRole.Normal, 82), saveFile = Action(ActionGlyph.Save, ButtonRole.Normal, 86), pdf = Action(ActionGlyph.Document, ButtonRole.Normal, 120);
        /// <summary>Asks for a saved measurement; null when the user gives up.</summary>
        public Func<string> AskOpen;
        private readonly UiButton[] tabs = new UiButton[TabNames.Length];
        private readonly Control[] pages = new Control[TabNames.Length];
        private readonly Panel pageHost; private readonly HelpPage help; private bool helping; private int tab;
        private readonly ActionButton helpButton = Action(ActionGlyph.Help, ButtonRole.Normal, 168);
        private readonly ThemeLabel status = new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) };
        private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9) };
        private readonly CheckBox raw = new SwitchBox { Size = new Size(130, 26) };
        private readonly UiButton logToggle = new UiButton { Text = "☰" };
        private readonly CaptionButton logClose = new CaptionButton { Kind = CaptionKind.Close, Cursor = Cursors.Hand };
        private readonly Card logCard;
        private readonly ToolTip hints = new ToolTip();
        private readonly Timer poll = new Timer { Interval = 1500 }, notice = new Timer();
        private ScopeClient scope;
        private ScopeState scopeState;
        private CancellationTokenSource searching;
        private const int Retries = 6;
        private int retryPause = 1000; // milliseconds, grows with every try
        private bool busy, polling, closeWhenIdle;
        private int operation;
        private Task closing = Task.FromResult(0); // the scope serves one link at a time, so a new one waits for this
        private string scopeAddress = "";
        private volatile bool showRaw;

        public MainForm() : this(UserPreferences.LoadDefault(), address => VxiTransport.Open(address, 3000, 3000)) { }
        public MainForm(UserPreferences settings, Func<string, IScopeTransport> transport)
        {
            preferences = settings; open = transport; UiTheme.Dark = settings.Dark; I18n.SetLanguage(settings.English);
            ThemeToggle.Checked = settings.Dark; LanguagePicker.SelectedIndex = settings.English ? 1 : 0;
            AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96); Font = new Font("Segoe UI", 10);
            ClientSize = new Size(1100, 662); MinimumSize = new Size(1100, 728); StartPosition = FormStartPosition.CenterScreen; Text = ProgramTitle(null);
            using (Stream stream = Asset("app.ico")) Icon = new Icon(stream);
            device = new DevicePage(settings); live = new LivePage(settings); power = new PowerPage(settings); harmonics = new HarmonicPage(settings, power); fft = new FftPage(settings, power); efficiency = new EfficiencyPage(settings, power); phases = new ThreePhasePage(settings, power);
            help = new HelpPage(kind => kind == Wiring.Efficiency ? efficiency.Channels : kind == Wiring.ThreePhase ? phases.Channels : kind == Wiring.Spectrum || kind == Wiring.Emission ? new[] { fft.Channel } : power.Channels) { Visible = false };

            // Fixed places that fit the minimum window. Only the page area, the log and the status line follow the window edge.
            Control bar = BuildConnection(), strip = BuildTabs(), footer = BuildFooter(); logCard = BuildLog();
            bar.Bounds = new Rectangle(12, 4, 1076, 58); bar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right; strip.Bounds = new Rectangle(12, 68, 1076, 34); strip.Anchor = bar.Anchor;
            pageHost = new Panel { Bounds = new Rectangle(12, 110, 1076, 474), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom };
            Panel area = new EdgePanel { Size = new Size(1098, 626) }; // design size inside the 1 px window edge, so that anchors are measured from it
            for (int i = 0; i < pages.Length; i++) { pages[i] = i == 0 ? device : i == 1 ? live : i == 2 ? power : i == 3 ? harmonics : i == 4 ? efficiency : i == 5 ? phases : (Control)fft; pages[i].Bounds = new Rectangle(0, 0, 1076, i >= 1 ? 474 : 456); pages[i].Visible = i == 0; pageHost.Controls.Add(pages[i]); }
            help.Bounds = new Rectangle(0, 0, 1076, 474); pageHost.Controls.Add(help); pageHost.SizeChanged += (s, e) => FitPage(); // picture and waveform grow with the window
            logCard.Bounds = new Rectangle(708, 110, 380, 474); logCard.Anchor = AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom; logCard.Visible = false;
            footer.Bounds = new Rectangle(12, 590, 1058, 28); // leaves the corner free for the size grip
            SizeGrip grip = new SizeGrip { Location = new Point(1098 - SizeGrip.Side, 626 - SizeGrip.Side), Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            SizeChanged += (s, e) => grip.Visible = WindowState != FormWindowState.Maximized; footer.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            area.Controls.AddRange(new Control[] { logCard, bar, strip, pageHost, footer, grip }); area.Dock = DockStyle.Fill; ContentHost.Controls.Add(area);

            connect.Click += async (s, e) => await ConnectAsync();
            disconnect.Click += async (s, e) => { if (busy) return; if (power.Working) { busy = true; UpdateButtons(); await power.StopAsync(); End(); if (closeWhenIdle || scope == null) return; } Drop(); SetStatus(I18n.T("Bağlantı kesildi.")); };
            search.Click += async (s, e) => await SearchAsync();
            cancel.Click += (s, e) => { if (searching != null) searching.Cancel(); };
            openFile.Click += async (s, e) => await OpenMeasurement(); saveFile.Click += async (s, e) => await SaveMeasurement(); pdf.Click += async (s, e) => await SaveReport(); AskOpen = AskUser;
            power.Updated += (s, e) => UpdateFiles(); efficiency.ResultChanged += (s, e) => UpdateFiles(); phases.ResultChanged += (s, e) => UpdateFiles(); fft.ResultChanged += (s, e) => UpdateFiles(); fft.WiringWanted += (s, e) => { ShowPage(6, true); help.Kind = Wiring.Emission; };
            host.KeyDown += async (s, e) => { if (e.KeyCode == Keys.Enter && connect.Enabled) { e.SuppressKeyPress = true; await ConnectAsync(); } };
            live.ReadScreen = () => { ScopeClient client = scope; if (client == null) throw new InvalidOperationException(I18n.T("Skop bağlantısı kapalı.")); return client.ReadScreen(); };
            live.Notice += (text, tone, detail) => { AddLog(Join(text, detail)); ShowNotice(text, tone); };
            power.Notice += (text, tone, detail) => { AddLog(Join(text, detail)); ShowNotice(text, tone); }; harmonics.PreferencesChanged += (s, e) => StorePreferences(); fft.PreferencesChanged += (s, e) => StorePreferences(); efficiency.PreferencesChanged += (s, e) => StorePreferences(); phases.PreferencesChanged += (s, e) => StorePreferences(); power.PreferencesChanged += (s, e) => { device.RefreshTexts(); StorePreferences(); };
            notice.Tick += (s, e) => { if (scope != null) ShowConnected(); else SetStatus(""); };
            device.PreferencesChanged += (s, e) => { power.RefreshChannels(); StorePreferences(); };
            ThemeToggle.CheckedChanged += (s, e) => { preferences.Dark = ThemeToggle.Checked; ApplyAppearance(); StorePreferences(); };
            LanguagePicker.SelectedIndexChanged += (s, e) => { preferences.English = LanguagePicker.SelectedIndex == 1; ApplyLanguage(); StorePreferences(); };
            poll.Tick += async (s, e) => await PollAsync();
            Shown += (s, e) => ApplyAppearance();
            FormClosing += OnClosing;
            FormClosed += (s, e) => { Hide(); Drop(); live.Shutdown(); closing.Wait(2000); poll.Dispose(); notice.Dispose(); hints.Dispose(); };
            ApplyLanguage(); ApplyAppearance(); SelectTab(0); UpdateButtons(); ActiveControl = connect; AddLog(I18n.T("Program hazır."));
        }

        // While the live screen is shown, dragging the window edge keeps the shape of the scope's screen.
        private const int AroundWidth = 236, AroundHeight = 188; // window minus picture
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct Edges { public int Left, Top, Right, Bottom; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x214 && live != null && live.Active)
            {
                Edges r = (Edges)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Edges)); int side = m.WParam.ToInt32(); // 1 left, 2 right, 3 top, 6 bottom, corners in between
                double shape = live.Shape, scale = DeviceDpi / 96.0, w = r.Right - r.Left - AroundWidth * scale, h = r.Bottom - r.Top - AroundHeight * scale;
                if (side == 3 || side == 6) w = h * shape; else if (side > 2) w = Math.Max(w, h * shape);
                w = Math.Max(w, MinimumSize.Width - AroundWidth * scale); int width = (int)Math.Round(w + AroundWidth * scale), height = Math.Max(MinimumSize.Height, (int)Math.Round(w / shape + AroundHeight * scale));
                if (side == 1 || side == 4 || side == 7) r.Left = r.Right - width; else r.Right = r.Left + width;
                if (side == 3 || side == 4 || side == 5) r.Top = r.Bottom - height; else r.Bottom = r.Top + height;
                System.Runtime.InteropServices.Marshal.StructureToPtr(r, m.LParam, false); m.Result = new IntPtr(1); return;
            }
            base.WndProc(ref m);
        }
        private static ActionButton Action(ActionGlyph glyph, ButtonRole role, int width) { return new ActionButton { Glyph = glyph, Role = role, Size = new Size(width, 34), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        private static Stream Asset(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream("RigolPower.Assets." + name); }

        private Control BuildConnection()
        {
            Card card = new Card { Size = new Size(1076, 58) }; int x = 14;
            foreach (Control control in new Control[] { host, I18n.Bind(connect, "Bağlan"), I18n.Bind(disconnect, "Bağlantı Kes"), I18n.Bind(search, "Skop Ara"), I18n.Bind(cancel, "İptal"), I18n.Bind(openFile, "Aç"), I18n.Bind(saveFile, "Kaydet"), I18n.Bind(pdf, "PDF Rapor") })
            { control.Location = new Point(x, control == host ? 14 : 12); x += control.Width + (control == host ? 12 : control == openFile || control == saveFile ? 5 : 8); card.Controls.Add(control); }
            PictureBox logo = new PictureBox { Bounds = new Rectangle(1016, 5, 48, 48), Anchor = AnchorStyles.Top | AnchorStyles.Right, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand, AccessibleName = "Fırat Deveci" };
            using (Stream stream = Asset("logo.png")) using (Image image = Image.FromStream(stream)) logo.Image = new Bitmap(image, 48, 48);
            logo.Click += (s, e) => { try { Process.Start(AuthorUrl); } catch (Win32Exception error) { AddLog(I18n.T("Web sitesi açılamadı:") + " " + error.Message); } };
            hints.SetToolTip(logo, "Fırat Deveci"); card.Controls.Add(logo); return card;
        }
        private Control BuildTabs()
        {
            Panel row = new Panel { Size = new Size(1076, 34) }; helpButton.Location = new Point(1076 - helpButton.Width, 0); helpButton.Anchor = AnchorStyles.Top | AnchorStyles.Right; helpButton.Click += (s, e) => ShowPage(tab, !helping); row.Controls.Add(helpButton);
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i; tabs[i] = I18n.Bind(new UiButton { Role = ButtonRole.Tab, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), TabIndex = TabPlaces[i], Bounds = new Rectangle(TabPlaces[i] * 129, 0, 127, 34) }, TabNames[i]);
                tabs[i].Click += (s, e) => SelectTab(index); row.Controls.Add(tabs[i]);
            }
            return row;
        }
        private Card BuildLog()
        {
            Card card = new Card { Size = new Size(380, 480) };
            ThemeLabel title = I18n.Bind(new ThemeLabel { Bounds = new Rectangle(14, 8, 80, 26), Font = new Font("Segoe UI Semibold", 11) }, "Günlük");
            I18n.Bind(raw, "Ham Veri").Location = new Point(110, 8); raw.CheckedChanged += (s, e) => showRaw = raw.Checked;
            UiButton clear = I18n.Bind(new UiButton { Bounds = new Rectangle(248, 7, 84, 28) }, "Temizle"); clear.Click += (s, e) => log.Clear();
            logClose.Bounds = new Rectangle(340, 7, 30, 28); logClose.Click += (s, e) => logCard.Visible = false;
            log.Bounds = new Rectangle(10, 42, 360, 428); log.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            card.Controls.AddRange(new Control[] { title, raw, clear, logClose, log }); return card;
        }
        private Control BuildFooter()
        {
            Panel row = new Panel { Size = new Size(1058, 28) }; status.Bounds = new Rectangle(4, 0, 1000, 28);
            logToggle.Bounds = new Rectangle(1018, 0, 40, 28); logToggle.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            logToggle.Click += (s, e) => logCard.Visible = !logCard.Visible;
            row.Controls.Add(status); row.Controls.Add(logToggle); return row;
        }
        private void SelectTab(int index) { ShowPage(index, false); }
        /// <summary>Only the page that is seen follows the window; resizing the hidden ones as well made every step twice as slow.</summary>
        private void FitPage() { Control shown = helping ? help : pages[tab]; if (shown != device) shown.Size = pageHost.ClientSize; }
        /// <summary>The help takes the place of the page it belongs to; another tab or the same button ends it.</summary>
        private void ShowPage(int index, bool withHelp)
        {
            tab = index; helping = withHelp; help.Kind = (Wiring)index; FitPage(); for (int i = 0; i < pages.Length; i++) { pages[i].Visible = i == index && !withHelp; tabs[i].Selected = i == index; } help.Visible = withHelp; live.Active = index == 1 && !withHelp;
            helpButton.Role = withHelp ? ButtonRole.Accent : ButtonRole.Normal; I18n.Bind(helpButton, withHelp ? "Yardımı Kapat" : index == 6 ? "FFT Yardımı" : "Bağlantı Yardımı"); helpButton.Invalidate(); UpdateFiles();
        }

        private void ApplyAppearance() { UiTheme.Dark = preferences.Dark; UiTheme.Apply(ContentHost); ApplyFrameTheme(); LanguagePicker.BackColor = UiTheme.Field; LanguagePicker.ForeColor = UiTheme.Ink; Invalidate(true); }
        private void ApplyLanguage()
        {
            I18n.SetLanguage(preferences.English); I18n.Apply(this); device.RefreshTexts(); live.RefreshTexts(); power.RefreshTexts(); harmonics.RefreshTexts(); fft.RefreshTexts(); efficiency.RefreshTexts(); phases.RefreshTexts(); help.Invalidate(true); // it draws its own translated text
            bool demo = scope == null ? IsDemo(host.Text) : scope.Identity.Model.EndsWith("DEMO"); string address = host.Text.Length == 0 ? preferences.Host : host.Text;
            host.Items.Clear(); if (!IsDemo(preferences.Host)) host.Items.Add(preferences.Host); host.Items.Add(I18n.T("Demo Skop"));
            host.Text = demo || IsDemo(address) ? I18n.T("Demo Skop") : address; host.AccessibleName = I18n.T("Skop Adresi");
            hints.SetToolTip(host, I18n.T("Skop Adresi")); hints.SetToolTip(logToggle, I18n.T("Günlüğü Aç/Kapat")); hints.SetToolTip(logClose, I18n.T("Günlüğü Kapat")); hints.SetToolTip(openFile, I18n.T("Kayıtlı Ölçümü Aç")); hints.SetToolTip(saveFile, I18n.T("Ölçümü Sonra Açmak İçin Kaydet")); hints.SetToolTip(pdf, I18n.T("Ölçümü PDF Rapor Olarak Kaydet")); logClose.AccessibleName = I18n.T("Günlüğü Kapat");
            if (scope != null) ShowConnected(); else SetStatus(""); ThemeToggle.Invalidate(); // it draws its own translated text
        }
        private static bool IsDemo(string address) { return address == "Demo Skop" || address == "Demo Scope"; }
        private void StorePreferences()
        {
            try { preferences.Save(); }
            catch (IOException error) { AddLog(I18n.T("Ayarlar kaydedilemedi:") + " " + error.Message); }
            catch (UnauthorizedAccessException error) { AddLog(I18n.T("Ayarlar kaydedilemedi:") + " " + error.Message); }
        }
        /// <summary>Status line and title bar always tell whether a scope is connected; the detail explains why it is not.</summary>
        private void SetStatus(string detail)
        {
            notice.Stop(); bool connected = scope != null; string state = I18n.T(connected ? "Bağlandı" : "Bağlanmadı");
            status.TonedLength = connected ? state.Length : 0; status.Tone = connected ? Tone.Success : Tone.Danger; status.Text = detail.Length == 0 ? state : state + "  |  " + detail;
            Text = ProgramTitle(connected ? scope.Identity.Model : null) + " - " + state + (connected && scope.Identity.Model.EndsWith("DEMO") ? " [DEMO]" : "");
        }
        /// <summary>Short message in the status line; the connection details return by themselves.</summary>
        private void ShowNotice(string text, Tone tone) { status.TonedLength = 0; status.Tone = tone; status.Text = text; notice.Stop(); notice.Interval = tone == Tone.Danger ? 12000 : 5000; notice.Start(); }
        private void ShowConnected()
        {
            ScopeIdentity id = scope.Identity; SetStatus(id.Model + "  |  " + id.Serial + "  |  " + id.Version + (IsDemo(scopeAddress) ? "" : "  |  " + scopeAddress));
        }
        private static string Join(string text, string detail) { return detail.Length == 0 ? text : text + (text.EndsWith(".") ? "  " : ": ") + detail; }
        /// <summary>For errors nobody expected: the program goes on and tells so in one line.</summary>
        internal void Report(Exception error) { Failure.Keep(error); if (IsDisposed || !IsHandleCreated) return; AddLog(error.ToString()); ShowNotice(I18n.T("Beklenmeyen hata, ayrıntı günlükte."), Tone.Danger); }
        private void AddLog(string text)
        {
            if (log.TextLength > MaxLogLength) log.Text = log.Text.Substring(MaxLogLength / 2);
            log.AppendText(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text + Environment.NewLine);
        }
        private void OnTraffic(bool sent, string text)
        {
            if (!showRaw || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => AddLog((sent ? "TX  " : "RX  ") + text))); } catch (InvalidOperationException) { } // window is closing
        }
        private void UpdateButtons()
        {
            bool connected = scope != null, idle = !busy;
            connect.Enabled = search.Enabled = host.Enabled = !connected && idle; disconnect.Enabled = connected && idle; cancel.Enabled = searching != null; UpdateFiles();
        }

        // ----- files: they belong to the measurement of the page that is open -----
        private QuadPage Quad { get { return tab == 4 ? efficiency : tab == 5 ? phases : null; } }
        private bool HasResult { get { return Quad != null ? Quad.HasResult : tab == 6 ? fft.HasResult : (tab == 2 || tab == 3) && power.Last != null; } }
        private PowerResult Latest { get { return Quad != null ? Quad.Latest : tab == 6 ? fft.Latest : power.Last; } }
        private void UpdateFiles() { bool idle = !busy && !power.Working && !power.Saving; openFile.Enabled = idle; saveFile.Enabled = pdf.Enabled = idle && HasResult; }
        private string AskUser()
        {
            using (OpenFileDialog dialog = new OpenFileDialog { Filter = I18n.T("Ölçüm Kaydı") + "|*." + SavedMeasurement.Extension, InitialDirectory = Directory.Exists(preferences.SaveFolder) ? preferences.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }) return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
        }
        private string AskFile(string kind, string ending)
        {
            int choice = 1; string file = power.Ask(Latest, I18n.T(kind) + "|*." + ending, ending, ref choice, (Quad != null ? Quad.Title : tab == 6 ? "FFT" : I18n.T("Güç Kalitesi")).Replace((char)32, (char)95)); return file == null || file.EndsWith("." + ending, StringComparison.OrdinalIgnoreCase) ? file : file + "." + ending;
        }
        // Progress is only written when it has moved by a step that can be seen.
        private Action<double> Progress(string text) { int shown = -1; return part => { int now = (int)(part * 20) * 5; if (now == shown) return; shown = now; try { BeginInvoke(new Action(() => { if (power.Saving) ShowNotice(I18n.T(text) + "…  % " + now, Tone.Accent); })); } catch (InvalidOperationException) { } }; }
        private async Task SaveMeasurement()
        {
            if (!saveFile.Enabled) return; SavedMeasurement m = Quad != null ? Quad.Pack() : tab == 6 ? fft.Pack() : power.Pack(); string file = AskFile("Ölçüm Kaydı", SavedMeasurement.Extension); if (file == null) return; Action<double> progress = Progress("Kaydediliyor"); Done(file, await power.Background(() => m.Save(file, progress), false));
        }
        private async Task SaveReport()
        {
            if (!pdf.Enabled) return; Report report = Quad != null ? Quad.MakeReport() : tab == 6 ? fft.MakeReport() : power.MakeReport(); if (Quad == null && tab != 6) harmonics.AddTo(report); string file = AskFile("PDF Belgesi", "pdf"); if (file == null) return; Done(file, await power.Background(() => report.Save(file), false));
        }
        private void Done(string file, Exception failure) { if (IsDisposed) return; if (failure == null) power.Saved(file); else power.Fail("Kaydedilemedi:", failure); }
        /// <summary>Works without a scope; the page that belongs to the measurement comes to the front.</summary>
        private async Task OpenMeasurement()
        {
            if (!openFile.Enabled) return; string file = AskOpen(); if (file == null) return; Action show = null; int page = 2; Action<double> progress = Progress("Açılıyor");
            Exception failure = await power.Background(() => { SavedMeasurement m = SavedMeasurement.Load(file, progress); page = m.Kind == SavedMeasurement.Efficiency ? 4 : m.Kind == SavedMeasurement.ThreePhase ? 5 : m.Kind == SavedMeasurement.Spectrum ? 6 : 2; show = page == 4 ? efficiency.Open(m) : page == 5 ? phases.Open(m) : page == 6 ? fft.Open(m) : power.Open(m); }, true); if (IsDisposed) return;
            if (failure != null) { power.Fail("Açılamadı:", failure); return; } show(); if (page != 2 || tab != 3 && tab != 6) SelectTab(page); preferences.SaveFolder = Path.GetDirectoryName(file); StorePreferences(); power.Say("✓  " + I18n.T("Açıldı") + "  ·  " + Path.GetFileName(file), Tone.Success, "");
        }

        // Buttons are only greyed out for work that takes noticeable time; quick steps would just make them flash.
        private async void Begin(string text)
        {
            busy = true; int current = ++operation; await Task.Delay(250);
            if (busy && current == operation && !IsDisposed) { UpdateButtons(); SetStatus(text); }
        }
        private void End() { busy = false; UpdateButtons(); CloseIfPending(); }
        private void CloseIfPending() { if (closeWhenIdle && !busy) BeginInvoke(new Action(Close)); }
        // Closing waits for running scope work, so that a depth check always gets to restore the scope's setting.
        private async void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!busy && (power.Working || power.Saving)) { e.Cancel = true; if (closeWhenIdle) return; closeWhenIdle = true; ShowNotice(I18n.T("Kapatılıyor…"), Tone.Accent); notice.Stop(); await power.StopAsync(); if (!busy) BeginInvoke(new Action(Close)); return; } // the scope gets its settings back first
            if (!busy) return;
            e.Cancel = true; closeWhenIdle = true; if (searching != null) searching.Cancel(); ShowNotice(I18n.T("Kapatılıyor…"), Tone.Accent); notice.Stop();
        }

        private async Task ConnectAsync()
        {
            if (busy || scope != null) return;
            string address = host.Text.Trim(); if (address.Length == 0) { SetStatus(I18n.T("IP adresi girin.")); return; }
            bool demo = IsDemo(address); Begin(I18n.T("Bağlanılıyor…")); Exception failure = null;
            try
            {
                ScopeClient client = await Task.Run(() => { closing.Wait(); return Link(address); });
                client.Traffic += OnTraffic; scope = client; scopeAddress = address;
                scopeState = await Task.Run(() => client.ReadState());
                UseDemo(demo); device.ShowScope(client.Identity, scopeState); ShowConnected(); AddLog(I18n.T("Bağlandı") + ": " + client.Identity.Model + " (" + address + ")"); live.Model = client.Identity.Model; live.SetScope(address, demo); power.SetScope(client, demo); power.ShowState(client.Identity, scopeState);
                preferences.Host = demo ? "Demo Skop" : address; StorePreferences(); poll.Start();
            }
            catch (Exception error) { failure = error; }
            if (failure != null) { Drop(); string text = I18n.T("Bağlantı kurulamadı:") + " " + Failure.Short(failure); SetStatus(text); AddLog(Join(text, Failure.Detail(failure))); }
            End();
        }
        // The demo scope has fixed channel roles; the choice for the real scope comes back afterwards.
        private void UseDemo(bool demo) { if (preferences.Demo == demo) return; preferences.Demo = demo; device.RefreshTexts(); power.RefreshChannels(); }
        private ScopeClient Link(string address) { return new ScopeClient(IsDemo(address) ? new DemoTransport() : open(address)); }

        private async Task SearchAsync()
        {
            if (busy || scope != null) return;
            searching = new CancellationTokenSource(); Begin(I18n.T("Ağda skop aranıyor…")); string message;
            try
            {
                string[] found = await ScopeFinder.FindAsync(searching.Token);
                if (found.Length == 0) message = I18n.T("Ağda skop bulunamadı.");
                else { host.Items.Clear(); host.Items.AddRange(found); host.Items.Add(I18n.T("Demo Skop")); host.Text = found[0]; message = I18n.T("Skop bulundu:") + " " + String.Join(", ", found); }
            }
            catch (OperationCanceledException) { message = I18n.T("Arama iptal edildi."); }
            catch (Exception error) { message = I18n.T("Arama yapılamadı:") + " " + Failure.Short(error); AddLog(Failure.Detail(error)); }
            searching.Dispose(); searching = null; SetStatus(message); AddLog(message); End();
        }

        private async Task PollAsync()
        {
            if (scope == null || busy || polling || closeWhenIdle || live.IsPressed || power.Working) return; // the scope follows a drag better without other work
            polling = true; try { await PollAsync(scope); } finally { polling = false; power.Waiting = false; }
        }
        private async Task PollAsync(ScopeClient client)
        {
            ScopeState next = null; Exception failure = null;
            try { next = await Task.Run(() => client.ReadState()); }
            catch (Exception error) { failure = error; }
            if (failure != null && client == scope && !busy)
            {
                // The first try is quiet: a single lost reply should not bother anybody. After that the pauses grow, because
                // a scope that restarts or a network that comes back needs some time. Disconnecting ends it at any moment.
                ScopeClient fresh = null; string address = scopeAddress, reason = Join(Failure.Short(failure), Failure.Detail(failure)); power.Waiting = true;
                for (int attempt = 1; attempt <= Retries && fresh == null && client == scope && !closeWhenIdle; attempt++)
                {
                    if (attempt > 1)
                    {
                        string text = String.Format(I18n.T("Bağlantı koptu, yeniden deneniyor ({0}/{1})…"), attempt, Retries); if (attempt == 2) AddLog(text + " " + reason); ShowNotice(text, Tone.Warning); notice.Stop();
                        await Task.Delay(retryPause * (attempt - 1)); if (client != scope || closeWhenIdle) break;
                    }
                    try { fresh = await Task.Run(() => { client.Dispose(); return Link(address); }); }
                    catch (Exception error) { failure = error; }
                }
                power.Waiting = false;
                if (client != scope) { if (fresh != null) { ScopeClient late = fresh; closing = Task.Run(() => late.Dispose()); } }
                else if (fresh != null) { client.Traffic -= OnTraffic; fresh.Traffic += OnTraffic; scope = fresh; power.SetScope(fresh, IsDemo(scopeAddress)); ShowConnected(); AddLog(I18n.T("Bağlantı yenilendi:") + " " + reason); }
                else Lose(failure);
            }
            else if (failure == null && client == scope) { scopeState = next; device.ShowScope(client.Identity, next); power.ShowState(client.Identity, next); }
        }

        private void Lose(Exception reason) { Drop(); string text = I18n.T("Bağlantı kayboldu:") + " " + Failure.Short(reason); SetStatus(text); AddLog(Join(text, Failure.Detail(reason))); }
        private void Drop()
        {
            poll.Stop(); ScopeClient old = scope; scope = null; scopeState = null; live.SetScope(null, false); power.SetScope(null, false);
            if (old != null) { old.Traffic -= OnTraffic; closing = Task.Run(() => old.Dispose()); }
            if (!IsDisposed) { UseDemo(false); device.ShowScope(null, null); UpdateButtons(); }
        }
    }
}
