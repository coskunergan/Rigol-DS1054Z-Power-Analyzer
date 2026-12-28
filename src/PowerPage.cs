using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>Power quality: values, waveforms and vectors of one voltage and one current channel.</summary>
    public sealed class PowerPage : Panel
    {
        private enum Job { Single, Auto, RestoreOnly }
        private static readonly string[] TileNames = { "V RMS", "I RMS", "P", "S", "Q", "PF", "Cos φ", "Frekans" }, Heads = { "", "Ortalama (DC)", "Tepe +", "Tepe −", "Tepe Faktörü", "THD", "Temel (RMS)" };
        private static readonly int[] Columns = { 14, 130, 254, 372, 490, 612, 716, 850 };
        private readonly UserPreferences preferences;
        private readonly ActionButton single = Button(ActionGlyph.One, ButtonRole.Accent), auto = Button(ActionGlyph.Auto, ButtonRole.Normal), excel = Button(ActionGlyph.Table, ButtonRole.Normal), zoomOut = Button(ActionGlyph.ZoomOut, ButtonRole.Normal), zoomIn = Button(ActionGlyph.ZoomIn, ButtonRole.Normal), reset = Button(ActionGlyph.Fit, ButtonRole.Normal), photo = Button(ActionGlyph.Camera, ButtonRole.Normal);
        private readonly Card side, vectors, values, details;
        private readonly List<string> modes = new List<string> { "NORM", "HRES" }; // as the scope names them
        private readonly ThemeMenu menu = new ThemeMenu();
        private Task saving = Task.FromResult(0);
        private string device = "";
        private readonly ThemeLabel state = new ThemeLabel { Font = new Font("Segoe UI", 9) }, warning = new ThemeLabel { Tone = Tone.Warning, Font = new Font("Segoe UI", 9) }, demoCaption;
        private readonly ThemeComboBox timeDiv = Box(), depth = Box(), mode = Box(), voltage = Box(), current = Box(), curve = Box(), demoSignal = Box();
        internal static readonly double[] TimeSteps = Enumerable.Range(-7, 7).SelectMany(e => new[] { 1, 2, 5 }.Select(m => Double.Parse(m + "E" + e, System.Globalization.CultureInfo.InvariantCulture))).Concat(new[] { 1.0 }).ToArray();
        private readonly List<double> times = new List<double>();
        private long[] depths = { 100000, 1000000, 10000000 };
        private readonly Stopwatch timeSet = new Stopwatch(); // answers that were on their way still carry the old time base
        private readonly Stopwatch modeSet = new Stopwatch(); private string wantedMode = "NORM"; // each start of the program begins with Normal
        private readonly ThemeLabel[] tiles = new ThemeLabel[TileNames.Length];
        private readonly ThemeLabel[,] cells = new ThemeLabel[2, Heads.Length];
        private readonly WaveView wave = new WaveView { Font = new Font("Segoe UI", 11) };
        private readonly VectorView vector = new VectorView { Font = new Font("Segoe UI", 9) };
        private readonly List<int> voltageChannels = new List<int>(), currentChannels = new List<int>();
        private ScopeClient client;
        private ScopeSession pending; // settings that could not be put back because the link broke
        private string pendingSerial = "";
        private CancellationTokenSource cancel;
        private Task work = Task.FromResult(0);
        private volatile int[] selected = { 0, 0 };
        private bool working, demo, filling, opening;
        private Job job;
        private PowerResult last;

        public event EventHandler PreferencesChanged;
        /// <summary>Short text, its tone and a detail for the log.</summary>
        public event Action<string, Tone, string> Notice;
        /// <summary>Result, state or buttons changed; the harmonics page shows the same measurement.</summary>
        public event EventHandler Updated;
        private void Announce() { EventHandler handler = Updated; if (handler != null) handler(this, EventArgs.Empty); }
        public string StateText { get { return state.Text; } }
        public Tone StateTone { get { return state.Tone; } }
        private string model = "";
        /// <summary>Voltage and current channel; 0 is "none".</summary>
        public int[] Channels { get { return (int[])selected.Clone(); } }
        public string Device { get { return device; } }
        public bool Demo { get { return demo; } }
        public bool Ready { get { return client != null && !working && !waiting; } }
        private bool waiting;
        /// <summary>The link is being renewed; nothing can be started until then.</summary>
        public bool Waiting { get { return waiting; } set { if (waiting == value) return; waiting = value; UpdateButtons(); } }
        public bool CanPress { get { return single.Enabled; } }
        public void PressSingle() { if (working) Cancel(); else Start(Job.Single); }
        public void PressAuto() { Start(Job.Auto); }
        /// <summary>A measurement for another page: its channels, and what to do with the record. Analyze runs on a worker and returns the part for the window.</summary>
        internal sealed class Request { public int[] Channels; public bool Others, All, KeepTime; /* also record the channels that are on, or every channel; those that are off are on only for the record. KeepTime: the automatic setup leaves the time base as it was */ public int DemoSignal; public Func<Wave[], string, Action> Analyze; public Action<Tone, string> Finished; }
        private Request request;
        internal void Measure(bool automatic, Request wanted) { Start(automatic ? Job.Auto : Job.Single, wanted); }
        /// <summary>Time base, depths or channels of the scope were read or changed.</summary>
        public event EventHandler SettingsChanged;
        private void Settled() { EventHandler handler = SettingsChanged; if (handler != null) handler(this, EventArgs.Empty); }
        internal long[] Depths { get { return depths; } }
        internal long Depth { get { return depths[Math.Max(0, depth.SelectedIndex)]; } }
        internal double TimeScale { get { return times.Count == 0 ? 0.01 : times[timeDiv.SelectedIndex]; } }
        internal int DemoSignal { get { return Math.Max(0, demoSignal.SelectedIndex); } }
        internal int ChannelCount { get { return client == null ? 4 : client.Identity.ChannelCount; } }
        /// <summary>Channels that are on at the scope.</summary>
        internal int[] EnabledChannels { get { return enabled; } }
        private int[] enabled = new int[0];
        /// <summary>The sampling rate the scope will take with a time base, the chosen depth and a number of channels.</summary>
        internal double RateFor(double timeScale, int channels) { ScopeIdentity id = client == null ? new ScopeIdentity() : client.Identity; return id.RateFor(Math.Min(Depth, id.DepthOptions(channels).Last()), timeScale, channels); }
        internal void ChooseDepth(long points) { int at = Array.IndexOf(depths, points); if (at >= 0 && !working) depth.SelectedIndex = at; }
        internal void ChooseTime(double seconds) { int at = times.FindIndex(t => Math.Abs(t / seconds - 1) < 1e-3); if (at >= 0 && timeDiv.Enabled) timeDiv.SelectedIndex = at; }
        public bool Connected { get { return client != null; } }
        public bool Working { get { return working; } }
        public bool Saving { get { return !saving.IsCompleted; } }
        public delegate string PathQuestion(string name, string filter, string extension, ref int choice);
        /// <summary>Asks where to save; null when the user gives up. Choice is the chosen file kind, counted from 1.</summary>
        public PathQuestion AskPath;
        /// <summary>Shows a warning; false when the user gives up.</summary>
        public Func<string, bool> Confirm;
        public PowerResult Last { get { return last; } }

        private static ActionButton Button(ActionGlyph glyph, ButtonRole role) { return new ActionButton { Glyph = glyph, Role = role, TextLeft = true, Padding = new Padding(38, 0, 0, 0), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        private static ThemeComboBox Box() { return new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9), MaxDropDownItems = 24 }; }
        private static void Add(Control parent, Control child, int x, int y, int w, int h) { child.Bounds = new Rectangle(x, y, w, h); parent.Controls.Add(child); }
        private static ThemeLabel Caption(string key) { return I18n.Bind(new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) }, key); }

        public PowerPage(UserPreferences settings)
        {
            preferences = settings; Size = new Size(1076, 474); AnchorStyles down = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom;
            side = new Card { Bounds = new Rectangle(0, 0, 200, 387) };
            Add(side, I18n.Bind(new ThemeLabel { Font = new Font("Segoe UI Semibold", 11) }, "Güç Kalitesi"), 12, 6, 176, 24); Add(side, state, 12, 29, 180, 20);
            Add(side, single, 12, 53, 176, 32); Add(side, I18n.Bind(auto, "Otomatik Ayar"), 12, 89, 176, 32);
            demoCaption = Caption("Demo"); ThemeLabel[] names = { Caption("Time/Div"), Caption("Nokta"), Caption("Mod"), Caption("Gerilim"), Caption("Akım"), Caption("Güç"), demoCaption }; ThemeComboBox[] boxes = { timeDiv, depth, mode, voltage, current, curve, demoSignal };
            for (int i = 0; i < boxes.Length; i++) { int y = i < 6 ? 126 + i * 31 : 351; boxes[i].ItemHeight = 22; Add(side, names[i], 12, y, 56, 28); Add(side, boxes[i], 68, y, 120, 28); }
            Add(side, I18n.Bind(excel, "Excel Kaydet"), 12, 314, 176, 32);
            values = new Card { Bounds = new Rectangle(212, 0, 864, 72) };
            for (int i = 0; i < tiles.Length; i++) { int x = 14 + i * 105; Add(values, Caption(TileNames[i]), x, 8, 100, 20); tiles[i] = new ThemeLabel { Font = new Font("Segoe UI", 13, FontStyle.Bold) }; Add(values, tiles[i], x - 2, 30, 105, 32); }
            tiles[0].Tone = tiles[1].Tone = Tone.Channel; tiles[2].Tone = Tone.Warning; tiles[3].Tone = Tone.Success; // the colours of the two power curves
            details = new Card { Bounds = new Rectangle(212, 82, 864, 126), Lines = new[] { 32, 63 } };
            for (int c = 1; c < Heads.Length; c++) Add(details, Caption(Heads[c]), Columns[c], 6, Columns[c + 1] - Columns[c] - 4, 24);
            for (int r = 0; r < 2; r++) for (int c = 0; c < Heads.Length; c++) { cells[r, c] = new ThemeLabel { Font = new Font("Segoe UI", 10, c == 0 ? FontStyle.Bold : FontStyle.Regular), Tone = c == 0 ? Tone.Channel : Tone.Ink }; Add(details, cells[r, c], Columns[c], 34 + r * 31, Columns[c + 1] - Columns[c] - 4, 28); }
            Add(details, warning, 14, 97, 836, 24);
            vectors = new Card { Bounds = new Rectangle(0, 366, 200, 108) }; Card waves = new Card { Bounds = new Rectangle(212, 218, 864, 256), Anchor = down | AnchorStyles.Right }; // the waveform grows with the window
            Add(vectors, vector, 8, 6, 184, 96); vector.Anchor = down; Add(waves, wave, 8, 38, 848, 212); wave.Anchor = down | AnchorStyles.Right;
            Add(waves, Caption("Tekerlek: Yatay  ·  Eksen Üzerinde: Dikey  ·  Sürükle: Kaydır"), 14, 7, 346, 28); int right = 856; ActionButton[] tools = { photo, reset, zoomIn, zoomOut }; string[] captions = { "Resim Kaydet", "Sıfırla", "Yakınlaştır", "Uzaklaştır" }; int[] widths = { 150, 90, 118, 118 };
            for (int k = 0; k < tools.Length; k++) { tools[k].Font = new Font("Segoe UI", 9, FontStyle.Bold); Add(waves, I18n.Bind(tools[k], captions[k]), right -= widths[k], 6, widths[k], 28); tools[k].Anchor = AnchorStyles.Top | AnchorStyles.Right; right -= 6; }
            Controls.AddRange(new Control[] { side, values, details, vectors, waves });

            single.Click += (s, e) => PressSingle(); auto.Click += (s, e) => PressAuto();
            timeDiv.SelectedIndexChanged += (s, e) => { if (filling) return; timeSet.Restart(); Tell(":TIMebase:MAIN:SCALe " + times[timeDiv.SelectedIndex].ToString("0.##########", System.Globalization.CultureInfo.InvariantCulture)); Settled(); };
            zoomIn.Click += (s, e) => wave.Zoom(1.6, 0.5); zoomOut.Click += (s, e) => wave.Zoom(1 / 1.6, 0.5); reset.Click += (s, e) => wave.ResetView(); wave.ViewChanged += (s, e) => UpdateTools(); excel.Click += async (s, e) => await SaveExcel(); photo.Click += (s, e) => SavePhoto(); AskPath = AskUser;
            menu.Add("Resim Kaydet", SavePhoto); ToolStripItem whole = menu.Add("Sıfırla", wave.ResetView); Point asked = Point.Empty; menu.Add("Dikey Yakınlaştır", () => wave.ScaleAt(asked, 1)); menu.Add("Dikey Uzaklaştır", () => wave.ScaleAt(asked, -1)); menu.Add("Dikey Otomatik", () => wave.ResetScaleAt(asked)); menu.Opening += (s, e) => { asked = wave.PointToClient(Cursor.Position); if (last == null) e.Cancel = true; whole.Enabled = reset.Enabled; }; wave.ContextMenuStrip = menu; Confirm = text => MessageBox.Show(FindForm(), text, I18n.T("Kayıt Excel İçin Çok Büyük"), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK;
            mode.SelectedIndexChanged += (s, e) => { if (filling) return; wantedMode = modes[mode.SelectedIndex]; timeSet.Restart(); Tell(":ACQuire:TYPE " + wantedMode); };
            depth.SelectedIndexChanged += (s, e) => { if (filling) return; preferences.SinglePoints = depths[depth.SelectedIndex]; Changed(); Settled(); };
            curve.SelectedIndexChanged += (s, e) => { if (filling) return; preferences.PowerCurve = curve.SelectedIndex; ShowCurves(); Changed(); };
            voltage.SelectedIndexChanged += (s, e) => Choose(); current.SelectedIndexChanged += (s, e) => Choose();
            demoSignal.SelectedIndexChanged += (s, e) => { if (!filling && demo) Tell(":DEMO:SIGNal " + demoSignal.SelectedIndex); };
            RefreshTexts();
        }

        /// <summary>The vector card is as high as its circle needs, less when the window is small. The demo row takes space only in the demo.</summary>
        private void Arrange()
        {
            if (vectors == null || vector.Parent == null) return; float s = DeviceDpi / 96f; int height = (demo ? demoSignal : (Control)excel).Bottom + (int)(9 * s), top = height + (int)(10 * s); side.Height = height;
            vectors.SetBounds(0, top, vectors.Width, Math.Max((int)(60 * s), Math.Min(Height - top, vectors.Width + (int)(18 * s))));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        // ----- selection -----
        private void Changed() { EventHandler handler = PreferencesChanged; if (handler != null) handler(this, EventArgs.Empty); }
        private Task told = Task.FromResult(0); // settings reach the scope in their order, and before a record that is started right after them
        private void Tell(string command) { ScopeClient target = client; if (target != null) told = told.ContinueWith(before => { try { target.Send(command); } catch (Exception) { } }, TaskScheduler.Default); } // a broken link is reported by the regular reading
        private void ShowCurves() { wave.ShowActive = preferences.PowerCurve != 1; wave.ShowApparent = preferences.PowerCurve != 0; wave.Invalidate(); }
        internal static string DepthText(long points) { return points >= 1000000 ? points / 1000000 + "M" : points / 1000 + "k"; }
        private void FillDepths()
        {
            filling = true; depth.Items.Clear(); foreach (long points in depths) depth.Items.Add(DepthText(points));
            depth.SelectedIndex = Math.Max(0, Array.FindLastIndex(depths, d => d <= preferences.SinglePoints)); filling = false; Settled(); // the wish is kept even when fewer points are possible now
        }
        private void FillTimes(double now)
        {
            bool known = TimeSteps.Any(t => Math.Abs(t / now - 1) < 1e-3); if (timeDiv.Items.Count > 0 && known && times.Count == TimeSteps.Length && Math.Abs(times[timeDiv.SelectedIndex] / now - 1) < 1e-3 && timeDiv.Text == TimeText(now)) return;
            filling = true; times.Clear(); times.AddRange(TimeSteps); if (!known) { times.Add(now); times.Sort(); } timeDiv.Items.Clear(); foreach (double t in times) timeDiv.Items.Add(TimeText(t)); timeDiv.SelectedIndex = times.FindIndex(t => Math.Abs(t / now - 1) < 1e-3); filling = false; Settled();
        }
        private static string ModeText(string type) { return type == "NORM" ? "Normal" : type == "HRES" ? "HighRes" : type == "PEAK" ? "Peak" : type == "AVER" ? "Average" : type == "ULTR" ? "UltraAcquire" : type; }
        // The user chooses between two; another mode set on the scope itself is shown as well.
        private void FillModes(string type)
        {
            List<string> wanted = new List<string> { "NORM", "HRES" }; if (!wanted.Contains(type)) wanted.Add(type); if (mode.Items.Count == wanted.Count && modes.SequenceEqual(wanted) && modes[mode.SelectedIndex] == type) return;
            filling = true; modes.Clear(); modes.AddRange(wanted); mode.Items.Clear(); foreach (string one in modes) mode.Items.Add(ModeText(one)); mode.SelectedIndex = modes.IndexOf(type); filling = false;
        }
        private static string TimeText(double t) { return Units.Format(t, "s"); }
        /// <summary>Follows time base and possible depths of the scope.</summary>
        public void ShowState(ScopeIdentity identity, ScopeState scope)
        {
            if (identity == null || scope == null) return; int[] on = scope.Channels.Where(c => c.Enabled).Select(c => c.Number).ToArray(); if (!on.SequenceEqual(enabled)) { enabled = on; Settled(); } long[] possible = identity.DepthOptions(ScopeSession.Complete(on, identity.ChannelCount).Length); /* some more may be on during a record */ if (!possible.SequenceEqual(depths)) { depths = possible; FillDepths(); }
            if (!timeDiv.DroppedDown && scope.TimeScale > 0 && (!timeSet.IsRunning || timeSet.ElapsedMilliseconds > 2000)) FillTimes(scope.TimeScale);
            if (!mode.DroppedDown && scope.AcquireType.Length > 0 && (!timeSet.IsRunning || timeSet.ElapsedMilliseconds > 2000) && (!modeSet.IsRunning || modeSet.ElapsedMilliseconds > 2000)) FillModes(scope.AcquireType);
        }
        private void Choose()
        {
            if (filling) return; preferences.VoltageChannel = voltageChannels[voltage.SelectedIndex]; preferences.CurrentChannel = currentChannels[current.SelectedIndex]; Selected(); Changed();
        }
        private void Selected() { selected = new[] { voltageChannels[voltage.SelectedIndex], currentChannels[current.SelectedIndex] }; }
        /// <summary>Offers the channels that have the matching role on the device page.</summary>
        public void RefreshChannels()
        {
            FillDepths();
            filling = true; Fill(voltage, voltageChannels, ChannelRole.Voltage, preferences.VoltageChannel); Fill(current, currentChannels, ChannelRole.Current, preferences.CurrentChannel); filling = false; Selected();
        }
        private void Fill(ComboBox box, List<int> channels, ChannelRole role, int wanted)
        {
            channels.Clear(); channels.AddRange(Enumerable.Range(1, 4).Where(c => preferences.GetRole(c) == role)); channels.Add(0); box.Items.Clear(); foreach (int c in channels) box.Items.Add(c == 0 ? I18n.T("Yok") : "CH" + c);
            int at = channels.IndexOf(wanted); box.SelectedIndex = at < 0 ? 0 : at;
        }

        public void RefreshTexts()
        {
            RefreshChannels(); filling = true; int signal = Math.Max(0, demoSignal.SelectedIndex); demoSignal.Items.Clear(); foreach (string name in DemoTransport.Signals) demoSignal.Items.Add(I18n.T(name)); demoSignal.SelectedIndex = signal;
            curve.Items.Clear(); foreach (string name in new[] { "Aktif", "Görünür", "İkisi" }) curve.Items.Add(I18n.T(name)); curve.SelectedIndex = preferences.PowerCurve; filling = false; double time = times.Count > 0 ? times[timeDiv.SelectedIndex] : 0.01; times.Clear(); FillTimes(time); FillModes(mode.Items.Count > 0 ? modes[mode.SelectedIndex] : "NORM"); ShowCurves();
            UpdateButtons(); Show(last); if (!working) Idle();
        }
        private void UpdateButtons()
        {
            bool idle = Ready; single.Glyph = working ? ActionGlyph.Stop : ActionGlyph.One; single.Role = working ? ButtonRole.Danger : ButtonRole.Accent; single.Text = I18n.T(working ? "Durdur" : "Tek Ölçüm"); single.Enabled = idle || (working && job != Job.RestoreOnly); single.Invalidate();
            Arrange(); auto.Enabled = timeDiv.Enabled = mode.Enabled = idle; depth.Enabled = voltage.Enabled = current.Enabled = demoSignal.Enabled = !working; demoSignal.Visible = demoCaption.Visible = wave.Demo = demo; wave.Message = I18n.T(client == null ? "Ölçüm için skopa bağlanın." : "Tek Ölçüm veya Otomatik Ayar'a basın."); wave.Invalidate(); Announce();
        }
        private void UpdateTools() { zoomIn.Enabled = wave.CanZoomIn; zoomOut.Enabled = wave.CanZoomOut; reset.Enabled = wave.Scaled || wave.Zoomed || wave.CanZoomOut && wave.From > 0; photo.Enabled = last != null; excel.Enabled = last != null && !Saving; }
        private void Idle() { SetState(client == null ? "Bağlanmadı" : "Hazır", Tone.Muted, ""); }
        private void SetState(string key, Tone tone, string extra) { state.Tone = tone; state.Text = (tone == Tone.Muted ? "" : "●  ") + I18n.T(key) + extra; Announce(); }

        // ----- measuring -----
        /// <summary>Null when no scope is connected. A renewed link arrives here as well.</summary>
        public void SetScope(ScopeClient scope, bool isDemo)
        {
            if (client == scope) return; if (scope == null) Cancel(); else { model = scope.Identity.Model; device = model + "  " + scope.Identity.Serial; } bool renewed = client != null; client = scope; demo = isDemo && scope != null; RefreshChannels(); timeSet.Reset();
            if (scope != null && !renewed) { modeSet.Restart(); FillModes(wantedMode); Tell(":ACQuire:TYPE " + wantedMode); } // the scope has the mode before the first record
            if (scope != null && demo) { filling = true; demoSignal.SelectedIndex = 0; filling = false; emitting = false; } UpdateButtons(); if (!working) { Idle(); RestorePending(); }
        }
        private void RestorePending() { if (pending != null && client != null && client.Identity.Serial == pendingSerial) Start(Job.RestoreOnly); }
        private void Cancel() { if (cancel != null) cancel.Cancel(); }
        /// <summary>Ends a measurement; completes after the scope has its settings back.</summary>
        public Task StopAsync() { Cancel(); return Task.WhenAll(work, saving); }
        protected override void Dispose(bool disposing) { if (disposing) menu.Dispose(); base.Dispose(disposing); }

        internal void Say(string text, Tone tone, string detail) { Action<string, Tone, string> handler = Notice; if (handler != null) handler(text, tone, detail); }
        /// <summary>Short reason in the status line, everything else in the log.</summary>
        internal void Fail(string key, Exception error) { Say(I18n.T(key) + " " + Failure.Short(error), Tone.Danger, Failure.Detail(error)); }
        private void Start(Job wanted, Request other = null)
        {
            if (client == null || working || opening || waiting) return; if (wanted != Job.RestoreOnly && other == null && selected.All(c => c == 0)) { Say(I18n.T("Gerilim veya akım kanalı seçin."), Tone.Danger, ""); return; }
            request = other; if (other != null && demo && other.DemoSignal < demoSignal.Items.Count) { filling = true; demoSignal.SelectedIndex = other.DemoSignal; filling = false; }
            working = true; job = wanted; cancel = new CancellationTokenSource(); beforeTone = state.Tone; beforeText = state.Text; UpdateButtons(); SetState("Hazırlanıyor…", Tone.Accent, ""); work = Measure(client, cancel.Token);
        }
        private Tone beforeTone; private string beforeText = ""; private bool emitting; // the demo still gives the emission example of the FFT page
        private async Task Measure(ScopeClient scope, CancellationToken stop)
        {
            int ownSignal = DemoSignal; Request ask = request; int[] channels = ask != null ? ask.Channels : selected; bool simulated = demo; Tone keptTone = beforeTone; string keptText = beforeText;
            SynchronizationContext ui = SynchronizationContext.Current; Action<Action> post = a => ui.Post(o => { if (!IsDisposed && client == scope) a(); }, null); Exception failure = null, unrestored = null; long count = depths[depth.SelectedIndex]; Job kind = job; bool done = false; Task settings = told; string origin = device, shownMode = modes[mode.SelectedIndex];
            await Task.Run(() =>
            { settings.Wait();
                ScopeSession session = null;
                try
                {
                    if (pending != null && pendingSerial == scope.Identity.Serial) { pending.Restore(scope); pending = null; } if (kind == Job.RestoreOnly) return;
                    if (ask != null && simulated) { scope.Send(":DEMO:SIGNal " + ask.DemoSignal); emitting = ask.DemoSignal >= DemoTransport.FirstEmission; } else if (simulated && emitting) { scope.Send(":DEMO:SIGNal " + ownSignal); emitting = false; } scope.Send(":ACQuire:TYPE " + shownMode); session = new ScopeSession(scope); int[] together = ask != null && ask.Others ? session.Wake(ask.All ? Enumerable.Range(1, scope.Identity.ChannelCount).ToArray() : channels) : channels; if (kind == Job.Auto) { double before = scope.QueryNumber(":TIMebase:MAIN:SCALe?"); RunAuto(session, channels, post, stop); if (ask != null && ask.KeepTime) scope.Send(":TIMebase:MAIN:SCALe " + before.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture)); } post(() => SetState("Ölçülüyor", Tone.Accent, ""));
                    int[] pair = ask != null ? together : selected; session.SetDepth(count); long taken = session.Depth; if (taken < count) post(() => Say(String.Format(I18n.T("Skop {0} yerine {1} nokta alıyor, kullanılmayan kanalları kapatın."), DepthText(count), DepthText(taken)), Tone.Warning, "")); double time = scope.QueryNumber(":TIMebase:MAIN:SCALe?"); string type = scope.Query(":ACQuire:TYPE?"); post(() => { timeSet.Reset(); FillTimes(time); FillModes(type); });
                    Wave[] waves = session.Capture(pair.Where(c => c > 0).Distinct().ToArray(), stop, part => { if (count > 1000000) post(() => SetState("Okunuyor", Tone.Accent, "  %" + (part * 100).ToString("0"))); });
                    if (ask != null) { Action show = ask.Analyze(waves, ModeText(type)); done = true; post(show); } // no return here: the scope still has to get its settings back
                    else { PowerResult result = PowerMath.Analyze(waves.FirstOrDefault(w => w.Channel == pair[0]), waves.FirstOrDefault(w => w.Channel == pair[1])); result.Mode = ModeText(type); result.Device = origin; result.Demo = simulated; done = true; post(() => Show(result)); }
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { failure = error; }
                if (session != null) try { session.Restore(scope); } catch (Exception error) { unrestored = error; pending = session; pendingSerial = scope.Identity.Serial; }
            });
            working = false; cancel.Dispose(); cancel = null; if (IsDisposed) return; UpdateButtons();
            if (failure != null) { SetState("Durdu", Tone.Danger, ""); Fail("Ölçüm durdu:", failure); } else if (client == null || ask == null && last == null || kind == Job.RestoreOnly) Idle(); else if (done) SetState("Ölçüldü", Tone.Success, "  ·  " + DateTime.Now.ToString("HH:mm:ss")); else SetState("Durdu", Tone.Muted, "");
            if (ask != null) { Tone tone = state.Tone; string text = state.Text; if (client != null) { state.Tone = keptTone; state.Text = keptText; } ask.Finished(tone, text); Announce(); } // the state belongs to the page that asked
            if (unrestored != null) Say(I18n.T("Skop ayarları bağlantı kurulunca geri yüklenecek."), Tone.Danger, unrestored.Message);
            if (client != null && client != scope) RestorePending();
        }
        private void RunAuto(ScopeSession session, int[] wantedChannels, Action<Action> post, CancellationToken stop)
        {
            int[] channels = wantedChannels.Where(c => c > 0).Distinct().ToArray(); AutoSetup setup = new AutoSetup(session, channels, stop, text => post(() => SetState(text, Tone.Accent, ""))); setup.Run();
            post(() =>
            {
                if (setup.Silent.Count > 0) Say(String.Format(I18n.T("{0} üzerinde sinyal bulunamadı."), String.Join(", ", setup.Silent.Select(c => "CH" + c))), Tone.Danger, "");
                else Say("✓  " + I18n.T("Otomatik ayar tamam"), Tone.Success, Double.IsNaN(setup.Frequency) ? "DC" : Units.Four(setup.Frequency, "Hz"));
            });
        }

        // ----- results -----
        private static string Plain(double value, string format) { return Double.IsNaN(value) ? "—" : value.ToString(format, I18n.Culture); }
        private void Show(PowerResult r)
        {
            last = r; wave.Result = r; vector.Result = r; bool none = r == null; SignalResult v = none ? null : r.Voltage, i = none ? null : r.Current;
            bool direct = !none && !r.Alternating && new[] { v, i }.Any(x => x != null && Math.Abs(x.Mean) > 0.02 * Wave.CodesPerDiv * x.Wave.Step);
            string[] text = { v == null ? "—" : Units.Four(v.Rms, "V"), i == null ? "—" : Units.Four(i.Rms, "A"), none ? "—" : Units.Four(r.P, "W"), none ? "—" : Units.Four(r.S, "VA"), none ? "—" : Units.Four(r.Q, "var"), none ? "—" : Plain(r.PF, "0.000"), none ? "—" : Plain(r.CosPhi, "0.000"), none ? "—" : direct ? "DC" : Units.Four(r.Frequency, "Hz") };
            for (int k = 0; k < tiles.Length; k++) tiles[k].Text = text[k]; if (v != null) tiles[0].Channel = v.Wave.Channel; else tiles[0].Channel = Math.Max(1, selected[0]); tiles[1].Channel = i != null ? i.Wave.Channel : Math.Max(1, selected[1]); tiles[0].Tone = tiles[1].Tone = Tone.Channel; // takes the new colour
            Row(0, v, selected[0], "Gerilim", "V"); Row(1, i, selected[1], "Akım", "A"); warning.Text = none ? "" : String.Join("   ·   ", Warnings(r));
            wave.Info = none ? "" : (r.Opened ? r.Taken.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "  ·  " : "") + (r.Mode.Length > 0 ? r.Mode + "  ·  " : "") + r.Points.ToString("N0", I18n.Culture) + " " + I18n.T("nokta") + "  ·  " + Units.Format(1 / r.Interval, "Sa/s") + "  ·  " + (r.Alternating ? r.Cycles.ToString("N0", I18n.Culture) + " " + I18n.T("periyot") + "  ·  " + Units.Four(r.Cycles / r.Frequency, "s") : Units.Four(r.Points * r.Interval, "s")); wave.Invalidate(); UpdateTools(); Announce();
        }
        // ----- files -----
        /// <summary>Work on a file that closing the program has to wait for. Returns the failure, or null.</summary>
        internal async Task<Exception> Background(Action work, bool replaces)
        {
            Exception failure = null; opening = replaces; saving = Task.Run(() => { try { work(); } catch (Exception error) { failure = error; } }); UpdateTools(); Announce(); await saving; opening = false; if (!IsDisposed) { UpdateTools(); Announce(); } return failure;
        }
        internal SavedMeasurement Pack() { SavedMeasurement m = new SavedMeasurement { Kind = SavedMeasurement.Power }; m.Parts.Add(SavedMeasurement.Part.Of(0, last, last.Voltage, last.Current)); return m; }
        /// <summary>Calculates on a worker; the returned part is for the window.</summary>
        internal Action Open(SavedMeasurement m)
        {
            SavedMeasurement.Part p = m.Parts[0]; PowerResult r = PowerMath.Analyze(p.Waves[0], p.Waves[1]); p.Mark(r); return () => { Show(r); SetState("Dosyadan", Tone.Accent, "  ·  " + r.Taken.ToString("dd.MM.yy HH:mm", System.Globalization.CultureInfo.InvariantCulture)); };
        }
        internal Report MakeReport()
        {
            PowerResult r = last; Report p = new Report { Title = I18n.T("Güç Kalitesi"), Origin = r, Vector = true, TileNames = TileNames, Tiles = tiles.Select(t => t.Text).ToArray(), Heads = Heads, Widths = new[] { 1.1f, 1, 1, 1, 1, 0.8f, 1 }, Notes = Warnings(r) };
            for (int k = 0; k < 2; k++) if ((k == 0 ? r.Voltage : r.Current) != null) p.Rows.Add(Enumerable.Range(0, Heads.Length).Select(c => cells[k, c].Text).ToArray()); p.Plots.Add(new Report.Plot { Title = I18n.T("Dalga Şekli"), Result = r, From = wave.From, Count = wave.Count, Active = wave.ShowActive, Apparent = wave.ShowApparent, Tops = wave.Tops }); return p;
        }
        // ----- saving -----
        private string AskUser(string name, string filter, string extension, ref int choice)
        {
            string start = Directory.Exists(preferences.SaveFolder) ? preferences.SaveFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            using (SaveFileDialog dialog = new SaveFileDialog { FileName = name, Filter = filter, DefaultExt = extension, AddExtension = true, InitialDirectory = start }) { if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return null; choice = dialog.FilterIndex; return dialog.FileName; }
        }
        internal string Ask(PowerResult r, string filter, string extension, ref int choice, string subject = "")
        {
            string file = AskPath(ScopeClient.FilePrefix(r.Device.Split(new[] { "  " }, StringSplitOptions.None)[0]) + (subject.Length > 0 ? subject + "_" : "") + r.Taken.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture), filter, extension, ref choice); if (file != null) { preferences.SaveFolder = Path.GetDirectoryName(file); Changed(); } return file;
        }
        internal void Saved(string file) { Say("✓  " + I18n.T("Kaydedildi"), Tone.Success, file); }
        private void SavePhoto()
        {
            PowerResult r = last; if (r == null) return; using (Bitmap picture = Photo(r))
            {
                int choice = 1; string file = Ask(r, I18n.T("PNG Resmi") + "|*.png", "png", ref choice); if (file == null) return;
                try { using (FileStream stream = new FileStream(file, FileMode.Create)) picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png); Saved(file); } catch (Exception error) { Fail("Kaydedilemedi:", error); }
            }
        }
        /// <summary>Values, waveform as zoomed now, and vectors, without the controls of the page.</summary>
        private Bitmap Photo(PowerResult r)
        {
            float s = DeviceDpi / 96f; int gap = (int)(10 * s), head = (int)(36 * s), left = vector.Width + 2 * gap, top = head + gap; Bitmap picture = new Bitmap(left + wave.Width + 3 * gap, top + values.Height + details.Height + wave.Height + 4 * gap);
            using (Graphics g = Graphics.FromImage(picture)) using (Font title = new Font("Segoe UI Semibold", 12)) using (Font small = new Font("Segoe UI", 9))
            {
                g.Clear(UiTheme.Panel); TextRenderer.DrawText(g, I18n.T("Güç Kalitesi") + (r.Demo ? "  ·  DEMO" : ""), title, new Rectangle(gap, gap / 2, picture.Width / 2, head), UiTheme.Ink, TextFormatFlags.VerticalCenter); TextRenderer.DrawText(g, r.Device + "  ·  " + r.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), small, new Rectangle(picture.Width / 2, gap / 2, picture.Width / 2 - 2 * gap, head), UiTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                int y = top; foreach (Card card in new[] { values, details }) { using (Bitmap part = new Bitmap(card.Width, card.Height)) { card.DrawToBitmap(part, new Rectangle(Point.Empty, part.Size)); g.DrawImageUnscaled(part, left, y); } y += card.Height + gap; }
                using (Bitmap part = wave.Picture()) g.DrawImageUnscaled(part, left, y); using (Bitmap part = vector.Picture()) g.DrawImageUnscaled(part, gap, top);
            }
            return picture;
        }
        private async Task SaveExcel()
        {
            PowerResult r = last; if (r == null || Saving) return; int first = Math.Max(0, (int)Math.Floor(wave.From)), count = Math.Min(r.Points - first, (int)Math.Ceiling(wave.Count)), choice = 1; bool mark = r.Demo; string name = r.Device;
            bool big = r.Points > ExcelFile.MostRows, bigPart = count > ExcelFile.MostRows; if (big && !Confirm(String.Format(I18n.T("Bu kayıtta {0} satır var. Excel bir sayfada en çok 1.048.576 satır açabilir, bu yüzden tüm kayıt Excel yerine CSV dosyası olarak kaydedilecek (yaklaşık {1} MB)."), r.Points.ToString("N0", I18n.Culture), Math.Max(1, r.Points * 46L / 1000000).ToString("N0", I18n.Culture)) + "\n\n" + I18n.T(bigPart ? "Excel dosyası için grafiği yakınlaştırın ve yalnız görünen aralığı kaydedin." : "Excel dosyası için açılan pencerede yalnız görünen aralığı seçin."))) return;
            string file = Ask(r, I18n.T(big ? "CSV, Tüm Kayıt" : "Excel, Tüm Kayıt") + (big ? "|*.csv|" : "|*.xlsx|") + I18n.T(bigPart ? "CSV, Ekranda Görünen Aralık" : "Excel, Ekranda Görünen Aralık") + (bigPart ? "|*.csv" : "|*.xlsx"), big ? "csv" : "xlsx", ref choice); if (file == null) return; if (choice != 2) { first = 0; count = r.Points; }
            bool csv = count > ExcelFile.MostRows; string ending = csv ? ".csv" : ".xlsx"; if (!file.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) file += ending;
            SynchronizationContext ui = SynchronizationContext.Current; Exception failure = null; Action<double> progress = part => ui.Post(o => { if (!IsDisposed && Saving) excel.Text = "% " + (part * 100).ToString("0"); }, null);
            saving = Task.Run(() => { try { if (csv) ExcelFile.SaveText(file, r, first, count, mark, I18n.Culture, progress); else ExcelFile.Save(file, r, first, count, name, mark, progress); } catch (Exception error) { failure = error; } });
            UpdateTools(); Announce(); Say(I18n.T(csv ? "CSV kaydediliyor" : "Excel kaydediliyor") + "…", Tone.Accent, ""); await saving; if (IsDisposed) return; excel.Text = I18n.T("Excel Kaydet"); UpdateTools(); Announce(); if (failure == null) Saved(file); else Fail("Kaydedilemedi:", failure);
        }
        private void Row(int row, SignalResult s, int channel, string name, string unit)
        {
            cells[row, 0].Channel = s != null ? s.Wave.Channel : Math.Max(1, channel); cells[row, 0].Tone = s == null && channel == 0 ? Tone.Muted : Tone.Channel; cells[row, 0].Text = (s != null ? "CH" + s.Wave.Channel + "  " : channel > 0 ? "CH" + channel + "  " : "") + I18n.T(name);
            string[] text = s == null ? Enumerable.Repeat("—", 6).ToArray() : new[] { Units.Four(s.Mean, unit), Units.Four(s.Max, unit), Units.Four(s.Min, unit), Plain(s.Crest, "0.00"), s.Alternating ? "% " + s.Thd.ToString("0.00", I18n.Culture) : "—", s.Alternating ? Units.Four(s.Fundamental, unit) : "—" }; for (int c = 1; c < Heads.Length; c++) cells[row, c].Text = text[c - 1];
        }
        /// <summary>Everything that makes the shown values doubtful, the most serious first.</summary>
        public static List<string> Warnings(PowerResult r, bool direction = true)
        {
            List<string> list = new List<string>(); SignalResult[] signals = { r.Voltage, r.Current }; Action<string, SignalResult> add = (key, s) => list.Add(String.Format(I18n.T(key), s.Wave.Channel));
            foreach (SignalResult s in signals) if (s != null && s.Clipped) add("CH{0} ekrandan taşıyor, değerler yanlış", s);
            if (r.Voltage != null && r.Voltage.Wave.Unit != "V") add("CH{0} birimi V değil, skopta V yapın", r.Voltage); if (r.Current != null && r.Current.Wave.Unit != "A") add("CH{0} birimi A değil, skopta A yapın", r.Current);
            if (direction && r.P < -0.02 * r.S) list.Add(I18n.T("Güç negatif, akım probu ters olabilir"));
            foreach (SignalResult s in signals) if (s != null && s.Small && !s.Clipped) add("CH{0} sinyali ekranda çok küçük", s);
            if (r.Cycles == 1) list.Add(I18n.T("Ekranda tek periyot var, zaman tabanını büyütün"));
            if (r.Alternating && 1 / (r.Frequency * r.Interval) < 20) list.Add(I18n.T("Periyot başına nokta az, zaman tabanını küçültün")); return list;
        }
    }
}