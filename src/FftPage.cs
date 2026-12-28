using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// Spectrum of any channel, with its own records: channel, record length and sampling rate are chosen here. A new record
    /// of the power page is shown as well. The spectrum is calculated on a worker, and only while the page is seen.
    /// </summary>
    public sealed class FftPage : Panel
    {
        private static readonly string[] TileNames = { "Tepe Frekansı", "Tepe Seviyesi", "Çözünürlük", "FFT Noktası", "Ortalama", "Örnekleme" };
        private static readonly int[] SizeChoices = new[] { 0 }.Concat(Enumerable.Range(10, 13).Select(k => 1 << k)).ToArray(); // 0: as many as the record allows
        private static readonly string[] EmissionTiles = { "QP Sonucu", "QP Farkı", "QP Frekansı", "AV Sonucu", "AV Farkı", "AV Frekansı" };
        private const int MostRows = 1000000; // of a sheet
        private const long EveryChannel = 1000000; // up to this many points all channels are recorded, so that they can be looked through without a new record
        /// <summary>One record; a channel that is not in it is null.</summary>
        private sealed class Record { public PowerResult Origin; public Wave[] Waves; public bool[] Clipped; }
        private readonly UserPreferences preferences; private readonly PowerPage source;
        private readonly ActionButton single = Button(ActionGlyph.One, ButtonRole.Accent), auto = Button(ActionGlyph.Auto, ButtonRole.Normal), excel = Button(ActionGlyph.Table, ButtonRole.Normal), photo = Button(ActionGlyph.Camera, ButtonRole.Normal), previous = Button(ActionGlyph.Previous, ButtonRole.Normal), next = Button(ActionGlyph.Next, ButtonRole.Accent), all = Button(ActionGlyph.Fit, ButtonRole.Normal);
        private readonly ThemeLabel state = new ThemeLabel { Font = new Font("Segoe UI", 9) }, note = new ThemeLabel { Font = new Font("Segoe UI", 9) };
        private readonly ThemeComboBox channel = Box(), depth = Box(), rate = Box(), points = Box(), window = Box(), unit = Box(), limit = Box(); private readonly ThemeComboBox example = Box(); private readonly ThemeLabel exampleCaption = Caption("Örnek"); private readonly ThemeLabel[] rangeNames = new ThemeLabel[4]; private readonly ActionButton prepare = Button(ActionGlyph.Auto, ButtonRole.Normal), wiring = Button(ActionGlyph.Help, ButtonRole.Normal); private readonly EmissionView emi = new EmissionView { Font = new Font("Segoe UI", 11), Visible = false }; private readonly ThemeLabel[] captions = new ThemeLabel[TileNames.Length];
        private readonly List<double> times = new List<double>(); // time base for each sampling rate
        private readonly FrequencyEntry start = Entry(), stop = Entry(), center = Entry(), span = Entry();
        private readonly ThemeLabel[] tiles = new ThemeLabel[TileNames.Length]; private readonly ThemeLabel peakCaption;
        private readonly SpectrumView view = new SpectrumView { Font = new Font("Segoe UI", 11) };
        private readonly ThemeMenu menu = new ThemeMenu(); private readonly Card values;
        private readonly System.Windows.Forms.Timer keep = new System.Windows.Forms.Timer { Interval = 600 }; // the range is stored once the mouse rests
        private bool filling, connected; private Tone ownTone = Tone.Muted; private string ownText;
        private Record record; private PowerResult seen; // last result of the power page
        public event EventHandler PreferencesChanged, ResultChanged, WiringWanted;

        private static ActionButton Button(ActionGlyph glyph, ButtonRole role) { return new ActionButton { Glyph = glyph, Role = role, TextLeft = true, Padding = new Padding(38, 0, 0, 0), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        private static ThemeComboBox Box() { return new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9), ItemHeight = 22 }; }
        private static FrequencyEntry Entry() { return new FrequencyEntry { Font = new Font("Segoe UI", 9) }; }
        private static void Add(Control parent, Control child, int x, int y, int w, int h) { child.Bounds = new Rectangle(x, y, w, h); parent.Controls.Add(child); }
        private static ThemeLabel Caption(string key) { return I18n.Bind(new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) }, key); }

        public FftPage(UserPreferences settings, PowerPage power)
        {
            preferences = settings; source = power; Size = new Size(1076, 474);
            Card side = new Card { Bounds = new Rectangle(0, 0, 200, 470) }; Add(side, I18n.Bind(new ThemeLabel { Font = new Font("Segoe UI Semibold", 11) }, "FFT"), 12, 6, 176, 24); Add(side, state, 12, 29, 180, 20);
            Add(side, single, 12, 53, 176, 32); Add(side, I18n.Bind(auto, "Otomatik Ayar"), 12, 89, 176, 32);
            string[] names = { "Kaynak", "Örnekleme", "Kayıt Noktası", "FFT Noktası", "Pencere", "Birim" }; ThemeComboBox[] boxes = { channel, rate, depth, points, window, unit };
            for (int i = 0; i < boxes.Length; i++) { Add(side, Caption(names[i]), 10, 123 + i * 45, 176, 17); Add(side, boxes[i], 12, 140 + i * 45, 176, 27); }
            Add(side, I18n.Bind(excel, "Excel Kaydet"), 12, 398, 176, 30); Add(side, I18n.Bind(photo, "Resim Kaydet"), 12, 432, 176, 30);
            values = new Card { Bounds = new Rectangle(212, 0, 864, 72) }; const int Wide = 141;
            for (int i = 0; i < tiles.Length; i++) { ThemeLabel name = Caption(TileNames[i]); captions[i] = name; if (i == 0) peakCaption = name; Add(values, name, 14 + i * Wide, 8, Wide - 4, 20); tiles[i] = new ThemeLabel { Font = new Font("Segoe UI", 13, FontStyle.Bold) }; Add(values, tiles[i], 12 + i * Wide, 30, Wide - 2, 32); }
            Card chart = new Card { Bounds = new Rectangle(212, 82, 864, 392), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom }; int x = 12;
            string[] labels = { "Başlangıç", "Bitiş", "Merkez", "Span" }; int[] widths = { 64, 38, 50, 40 }; FrequencyEntry[] entries = { start, stop, center, span };
            for (int i = 0; i < entries.Length; i++) { Add(chart, rangeNames[i] = Caption(labels[i]), x, 8, widths[i], 28); x += widths[i]; Add(chart, entries[i], x, 8, 155, 28); x += 164; }
            Add(chart, exampleCaption, 442, 8, 56, 28); Add(chart, example, 500, 8, 340, 28); // in place of centre and span, which the limits do not use
            Add(chart, I18n.Bind(previous, "Önceki Tepe"), 12, 42, 134, 30); Add(chart, I18n.Bind(next, "Sonraki Tepe"), 152, 42, 138, 30); Add(chart, I18n.Bind(all, "Tümü"), 296, 42, 88, 30); Add(chart, Caption("Sınır"), 398, 42, 40, 30); Add(chart, limit, 440, 43, 150, 28); Add(chart, I18n.Bind(prepare, "EMI Ayarı"), 598, 42, 118, 30); Add(chart, I18n.Bind(wiring, "Bağlantı"), 722, 42, 130, 30); Add(chart, note, 12, 75, 842, 20); Add(chart, view, 8, 97, 848, 287); view.Anchor = chart.Anchor; Add(chart, emi, 8, 97, 848, 287); emi.Anchor = chart.Anchor;
            Controls.AddRange(new Control[] { side, values, chart });

            single.Click += (s, e) => { if (source.Working) source.PressSingle(); else Start(false); }; auto.Click += (s, e) => Start(true); excel.Click += async (s, e) => await SaveExcel(); photo.Click += (s, e) => SavePhoto(); all.Click += (s, e) => ShowAll(); next.Click += (s, e) => Visit(true); previous.Click += (s, e) => Visit(false); prepare.Click += (s, e) => PrepareEmission(); wiring.Click += (s, e) => { EventHandler handler = WiringWanted; if (handler != null) handler(this, EventArgs.Empty); }; example.SelectedIndexChanged += (s, e) => { if (!filling) PrepareEmission(); }; emi.RangeChanged += (s, e) => ShowRange();
            menu.Add("Resim Kaydet", SavePhoto); menu.Add("Sonraki Tepe", () => Visit(true)); menu.Add("Önceki Tepe", () => Visit(false)); menu.Add("Tümü", ShowAll); menu.Add("Dikey Otomatik", ResetLevel); menu.Add("Sıfırla", () => { ShowAll(); ResetLevel(); }); menu.Opening += (s, e) => e.Cancel = Limited ? emi.Emission == null : view.Spectrum == null; view.ContextMenuStrip = emi.ContextMenuStrip = menu;
            start.Entered += f => { if (Limited) emi.SetStart(f); else view.SetStart(f); }; stop.Entered += f => { if (Limited) emi.SetStop(f); else view.SetStop(f); }; center.Entered += view.SetCenter; span.Entered += view.SetSpan; view.Wish(preferences.FftFrom, preferences.FftTo); view.RangeChanged += (s, e) => { ShowRange(); if (view.WishFrom != preferences.FftFrom || view.WishTo != preferences.FftTo) { preferences.FftFrom = view.WishFrom; preferences.FftTo = view.WishTo; keep.Stop(); keep.Start(); } };
            keep.Tick += (s, e) => { keep.Stop(); Store(); };
            limit.SelectedIndexChanged += (s, e) => Choose(() => preferences.EmissionStandard = limit.SelectedIndex);
            channel.SelectedIndexChanged += (s, e) => Choose(() => { preferences.FftChannel = channel.SelectedIndex + 1; view.At = Double.NaN; FillScope(); });
            depth.SelectedIndexChanged += (s, e) => { if (!filling) source.ChooseDepth(source.Depths[depth.SelectedIndex]); }; rate.SelectedIndexChanged += (s, e) => { if (!filling) source.ChooseTime(times[rate.SelectedIndex]); }; source.SettingsChanged += (s, e) => FillScope(); points.SelectedIndexChanged += (s, e) => Choose(() => preferences.FftSize = SizeChoices[points.SelectedIndex]); window.SelectedIndexChanged += (s, e) => Choose(() => preferences.FftWindow = window.SelectedIndex); unit.SelectedIndexChanged += (s, e) => Choose(() => preferences.FftUnit = unit.SelectedIndex);
            source.Updated += (s, e) => Follow(); VisibleChanged += (s, e) => { if (Visible) Follow(); }; RefreshTexts();
        }
        protected override void Dispose(bool disposing) { if (disposing) { if (running != null) running.Cancel(); if (detecting != null) detecting.Cancel(); keep.Dispose(); menu.Dispose(); } base.Dispose(disposing); }
        private void Visit(bool forward) { if (Limited) emi.Visit(forward); else view.Visit(forward); }
        private void ShowAll() { if (Limited) emi.ShowAll(); else view.ShowAll(); }
        private void ResetLevel() { if (Limited) emi.ResetLevel(); else view.ResetLevel(); }
        private void Store() { EventHandler handler = PreferencesChanged; if (handler != null) handler(this, EventArgs.Empty); }
        private void Choose(Action store) { if (filling) return; store(); FillUnits(); Calculate(); ShowResult(); Store(); }
        private static void Fill(ComboBox box, IEnumerable<string> names, int at) { box.Items.Clear(); foreach (string name in names) box.Items.Add(I18n.T(name)); box.SelectedIndex = Math.Max(0, Math.Min(box.Items.Count - 1, at)); }
        // The names of the units belong to the signal.
        private void FillUnits() { bool outer = filling; filling = true; string[] names = new[] { LevelUnit.Rms, LevelUnit.DBV, LevelUnit.DBm, LevelUnit.DBuV }.Select(u => FftMath.UnitName(u, Current) + (u == LevelUnit.DBm ? " (50 Ω)" : "")).ToArray(); if (!names.SequenceEqual(unit.Items.Cast<string>())) Fill(unit, names, preferences.FftUnit); filling = outer; }
        public void RefreshTexts()
        {
            filling = true; Fill(channel, Enumerable.Range(1, 4).Select(c => "CH" + c), Channel - 1); Fill(points, SizeChoices.Select(n => n == 0 ? "Otomatik" : n.ToString("N0", I18n.Culture)), Array.IndexOf(SizeChoices, preferences.FftSize)); Fill(window, FftMath.Windows, preferences.FftWindow); Fill(limit, Emission.Names, preferences.EmissionStandard); Fill(example, DemoTransport.Emissions, example.SelectedIndex); FillUnits(); filling = false; if (!source.Working) ownText = null; FillScope(); Follow();
        }
        /// <summary>Follows connection, state and buttons of the power page, which does the work with the scope.</summary>
        private void Follow()
        {
            if (connected != source.Connected) { connected = source.Connected; ownText = null; FillScope(); } if (source.Last != seen) { seen = source.Last; if (seen != null) { PowerResult r = seen; Take(new[] { r.Voltage, r.Current }.Where(x => x != null).Select(x => x.Wave), r); } }
            bool working = source.Working; state.Tone = working ? source.StateTone : ownText == null ? Tone.Muted : ownTone; state.Text = working ? source.StateText : ownText ?? I18n.T(connected ? "Hazır" : "Bağlanmadı"); channel.Enabled = depth.Enabled = !working; rate.Enabled = source.Ready; single.Glyph = working ? ActionGlyph.Stop : ActionGlyph.One; single.Role = working ? ButtonRole.Danger : ButtonRole.Accent; single.Text = I18n.T(working ? "Durdur" : "Tek Ölçüm"); single.Enabled = working ? source.CanPress : source.Ready; single.Invalidate(); auto.Enabled = source.Ready; Calculate(); ShowResult();
        }

        // ----- measuring -----
        /// <summary>The chosen channel; before the first choice that of the power page.</summary>
        public int Channel { get { int c = preferences.FftChannel; return c > 0 ? c : source.Channels.Where(x => x > 0).DefaultIfEmpty(1).First(); } }
        private bool Current { get { return Chosen != null ? Chosen.Unit == "A" : preferences.GetRole(Channel) == ChannelRole.Current; } }
        private bool Every { get { return source.Depth <= EveryChannel; } }
        private int Together { get { return Every ? source.ChannelCount : ScopeSession.Complete(source.EnabledChannels.Union(new[] { Channel }).ToArray(), source.ChannelCount).Length; } }
        // The scope has no setting for the rate. Every rate it can have with this record length is offered, with the slowest
        // time base that gives it, so that the screen shows most of the record.
        private void FillScope()
        {
            if (filling) return; filling = true; string[] texts = source.Depths.Select(d => PowerPage.DepthText(d)).ToArray(); if (!texts.SequenceEqual(depth.Items.Cast<string>())) { depth.Items.Clear(); depth.Items.AddRange(texts); } depth.SelectedIndex = Math.Max(0, Array.IndexOf(source.Depths, source.Depth));
            List<double> rates = new List<double>(); times.Clear(); double now = source.TimeScale, taken = source.RateFor(now, Together); foreach (double t in PowerPage.TimeSteps.Where(t => source.Depth >= 1000000 || t < 0.15).Concat(new[] { now })) { double r = source.RateFor(t, Together); int at = rates.FindIndex(x => Math.Abs(x / r - 1) < 1e-3); if (at < 0) { at = rates.TakeWhile(x => x > r).Count(); rates.Insert(at, r); times.Insert(at, t); } else if (t > times[at] && t != now) times[at] = t; } // a slower time base makes the record longer than 100k
            texts = rates.Select(r => Units.Format(r, "Sa/s") + "  ·  " + Units.Format(Math.Round(source.Depth / r, 9), "s")).ToArray(); if (!texts.SequenceEqual(rate.Items.Cast<string>())) { rate.Items.Clear(); rate.Items.AddRange(texts); } rate.SelectedIndex = rates.FindIndex(x => Math.Abs(x / taken - 1) < 1e-3); filling = false;
        }
        private void Start(bool automatic)
        {
            if (!source.Ready || Channel > source.ChannelCount) return;
            source.Measure(automatic, new PowerPage.Request { Channels = new[] { Channel }, Others = true, All = Every, KeepTime = true, DemoSignal = Limited ? DemoTransport.FirstEmission + example.SelectedIndex : source.DemoSignal, Analyze = (waves, mode) => { PowerResult r = OriginOf(waves[0]); r.Mode = mode; r.Device = source.Device; r.Demo = source.Demo; Record made = Make(waves, r); return () => Take(made); }, Finished = (tone, text) => { ownTone = tone; ownText = text; } });
        }
        private static PowerResult OriginOf(Wave any) { int n = any.Codes.Length; return new PowerResult { Interval = any.Interval, Points = n, Screen = any.Span > 0 ? any.Span : n * any.Interval }; }
        private static Record Make(IEnumerable<Wave> waves, PowerResult origin) { Record made = new Record { Origin = origin, Waves = new Wave[4], Clipped = new bool[4] }; foreach (Wave w in waves) { ushort low, high; w.Limits(out low, out high); made.Waves[w.Channel - 1] = w; made.Clipped[w.Channel - 1] = low == 0 || high == UInt16.MaxValue; } return made; }
        // The newest measurement is shown, whichever page took it.
        private void Take(IEnumerable<Wave> waves, PowerResult origin) { ownTone = origin.Opened ? Tone.Accent : Tone.Success; ownText = "●  " + (origin.Opened ? I18n.T("Dosyadan") + "  ·  " + origin.Taken.ToString("dd.MM.yy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : I18n.T("Ölçüldü") + "  ·  " + origin.Taken.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)); Take(Make(waves, origin)); }
        private void Take(Record made) { record = made; FillUnits(); Calculate(); ShowResult(); }

        // ----- files -----
        public bool HasResult { get { return view.Spectrum != null && !Calculating && view.Spectrum.Wave == Chosen && (!Limited || emi.Emission != null); } }
        internal PowerResult Latest { get { return record.Origin; } }
        internal SavedMeasurement Pack() { PowerResult r = record.Origin; SavedMeasurement m = new SavedMeasurement { Kind = SavedMeasurement.Spectrum }; m.Parts.Add(new SavedMeasurement.Part { Taken = r.Taken, Mode = r.Mode, Device = r.Device, Demo = r.Demo, Waves = record.Waves }); return m; }
        /// <summary>Calculates on a worker; the returned part is for the window.</summary>
        internal Action Open(SavedMeasurement m)
        {
            SavedMeasurement.Part p = m.Parts[0]; Wave[] waves = p.Waves.Where(w => w != null).ToArray(); PowerResult r = OriginOf(waves[0]); p.Mark(r);
            return () => { if (waves.All(w => w.Channel != Channel)) { preferences.FftChannel = waves[0].Channel; filling = true; channel.SelectedIndex = Channel - 1; filling = false; Store(); } Take(waves, r); Follow(); };
        }
        internal Report MakeReport()
        {
            if (Limited)
            {
                Emission e = emi.Emission; Report made = new Report { Title = "EMI", Origin = record.Origin, TileNames = captions.Select(c => c.Text).ToArray(), Tiles = tiles.Select(t => t.Text).ToArray(), Notes = Warnings(), Spectrum = emi.Plot(700, 9, 10), SpectrumTitle = Heading(), Extra = Judgement(), Heads = EmissionView.Heads, Widths = new[] { 1f, 1f, 1f, 1f, 1f } }; foreach (int k in e.Points) made.Rows.Add(e.Row(k)); return made;
            }
            return new Report { Title = "FFT", Origin = record.Origin, TileNames = new[] { peakCaption.Text }.Concat(TileNames.Skip(1)).ToArray(), Tiles = tiles.Select(t => t.Text).ToArray(), Notes = Warnings(), Spectrum = view.Plot(1000, 7, 8), SpectrumTitle = Heading() };
        }

        // ----- calculation -----
        private CancellationTokenSource running; private Tuple<Wave, int, int> wanted; // what is shown or being calculated
        private Wave Chosen { get { return record == null ? null : record.Waves[Channel - 1]; } }
        public Spectrum Spectrum { get { return view.Spectrum; } }
        /// <summary>The spectrum still belongs to an earlier record or choice.</summary>
        public bool Calculating { get { return running != null; } }
        private async void Calculate()
        {
            Detect(); Wave wave = Chosen; if (wave != null && !Visible) return; Tuple<Wave, int, int> key = wave == null ? null : Tuple.Create(wave, preferences.FftSize, preferences.FftWindow); if (Equals(key, wanted)) return;
            wanted = key; if (running != null) running.Cancel(); if (key == null) { running = null; view.Spectrum = null; Changed(); return; }
            CancellationTokenSource mine = running = new CancellationTokenSource(); PowerResult result = record.Origin; Spectrum found = null; Exception failure = null;
            try { found = await Task.Run(() => FftMath.Calculate(result, wave, key.Item2, key.Item3, mine.Token)); } catch (OperationCanceledException) { } catch (Exception error) { failure = error; }
            if (running != mine || IsDisposed) return; running = null; view.Spectrum = found; if (failure != null) source.Fail("Hesaplanamadı:", failure); ShowResult();
        }
        // The detectors need only the record, so another limit is judged at once. The range below 150 kHz is calculated when a standard asks for it.
        private CancellationTokenSource detecting; private Wave detectedFor; private bool detectedLow; private Detected detected; private Emission judged;
        private async void Detect()
        {
            Wave wave = !Limited || Chosen == null || Chosen.Unit != "V" ? null : Chosen; bool low = Emission.From(preferences.EmissionStandard) < Detected.Middle; if (wave == detectedFor && (detectedLow || !low) || wave != null && !Visible) return; detectedFor = wave; detectedLow = low; detected = null; if (detecting != null) detecting.Cancel(); detecting = null; if (wave == null) return;
            CancellationTokenSource mine = detecting = new CancellationTokenSource(); Detected found = null; Exception failure = null; try { found = await Task.Run(() => Detected.Calculate(wave, low, mine.Token)); } catch (OperationCanceledException) { } catch (Exception error) { failure = error; }
            if (detecting != mine || IsDisposed) return; detecting = null; detected = found; if (failure != null) source.Fail("Hesaplanamadı:", failure); ShowResult();
        }
        private bool Limited { get { return preferences.EmissionStandard > 0; } }
        private void Judge()
        {
            int standard = preferences.EmissionStandard; if (detected == null || standard == 0 || detectedFor != Chosen) judged = null; else if (judged == null || judged.Source != detected || judged.Standard != standard) judged = new Emission(detected, standard);
            emi.Standard = standard; emi.Channel = Channel; emi.Demo = view.Demo; emi.Emission = judged != null && judged.Ready ? judged : null; emi.Message = Chosen == null ? view.Message : Chosen.Unit != "V" ? I18n.T("Kaynak birimi V olmalı") : judged == null ? I18n.T("Hesaplanıyor…") : I18n.T("Kayıt sınır için yetersiz, EMI Ayarı'na basıp yeniden ölçün"); emi.Invalidate();
        }
        private string Judgement() { Emission e = emi.Emission; return !Limited || e == null ? "" : Emission.Names[e.Standard] + ":  " + String.Join("   ·   ", Enumerable.Range(0, 2).Select(d => Emission.Detectors[d] + " " + I18n.T(e.Result(d)) + (e.Worst[d] < 0 ? "" : " (" + e.FrequencyText(e.Worst[d]) + ", " + Emission.Signed(e.Over[d][e.Worst[d]]) + " dB)"))); }
        // The longest record that still reaches 30 MHz.
        private void PrepareEmission()
        {
            long most = source.Depths.Where(d => d <= 10000000).DefaultIfEmpty(source.Depth).Max(); source.ChooseDepth(most); double[] good = PowerPage.TimeSteps.Where(t => source.RateFor(t, Together) >= 60.1e6).ToArray(); if (good.Length > 0) source.ChooseTime(good.Max()); FillScope();
        }
        private void Changed() { EventHandler handler = ResultChanged; if (handler != null) handler(this, EventArgs.Empty); }

        // ----- display -----
        private void ShowResult()
        {
            PowerResult r = record == null ? null : record.Origin; Spectrum s = view.Spectrum; view.Unit = (LevelUnit)preferences.FftUnit; view.Demo = r == null ? source.Demo : r.Demo;
            view.Message = r == null ? I18n.T(source.Ready || source.Working ? "Tek Ölçüm veya Otomatik Ayar'a basın." : "Ölçüm için skopa bağlanın.") : Chosen == null ? String.Format(I18n.T("Bu kayıtta CH{0} yok, Tek Ölçüm'e basın."), Channel) : I18n.T("Hesaplanıyor…"); view.Invalidate(); Judge(); ShowRange();
            List<string> notes = Warnings(); bool quiet = !Limited && notes.Count == 0 && s != null && s.Peaks.Length == 0;
            note.Tone = notes.Count > 0 ? Tone.Warning : Tone.Muted; note.Text = notes.Count > 0 ? String.Join("   ·   ", notes) : quiet ? String.Format(I18n.T("CH{0} üzerinde belirgin bir tepe yok, yalnız gürültü görülüyor"), s.Wave.Channel) : I18n.T("Tekerlek: Yatay  ·  Ctrl + Tekerlek: Dikey  ·  Sürükle: Kaydır") + "  ·  " + I18n.T("Çift Tıkla: Tümü"); excel.Enabled = photo.Enabled = HasResult && !source.Working; Changed();
        }
        private List<string> Warnings()
        {
            Spectrum s = view.Spectrum; List<string> notes = new List<string>(); if (s != null) { if (record.Clipped[Channel - 1]) notes.Add(String.Format(I18n.T("CH{0} ekrandan taşıyor, değerler yanlış"), s.Wave.Channel)); if (s.Wave.Unit != "V" && s.Wave.Unit != "A") notes.Add(String.Format(I18n.T("CH{0} birimi V değil, skopta V yapın"), s.Wave.Channel)); if (preferences.FftSize > s.Size) notes.Add(String.Format(I18n.T("Kayıtta {0} nokta var, FFT en çok {1} nokta olabilir"), s.Wave.Codes.Length.ToString("N0", I18n.Culture), s.Size.ToString("N0", I18n.Culture))); } Emission e = Limited ? emi.Emission : null; if (e != null) { if (e.Standard == 3 && !e.Source.LowDone) notes.Add(I18n.T("150 kHz altı için en az 50 ms kayıt seçin")); if (!e.Source.HighDone) notes.Add(I18n.T("30 MHz sınırına kadar bakmak için 60 MSa/s üstü seçin")); if (e.Source.Length < Emission.ShortestRecord) notes.Add(I18n.T("QP ve AV için en az 20 ms kayıt seçin")); if (e.Noisy) notes.Add(I18n.T("Taban sınıra çok yakın, V/div veya prob oranını küçültün")); } return notes;
        }
        private void ShowRange()
        {
            bool limited = Limited; view.Visible = !limited; emi.Visible = limited; prepare.Visible = wiring.Visible = limited; prepare.Enabled = example.Enabled = source.Ready && !source.Working; bool examples = limited && source.Demo; example.Visible = exampleCaption.Visible = examples; center.Visible = span.Visible = rangeNames[2].Visible = rangeNames[3].Visible = !examples; points.Enabled = window.Enabled = unit.Enabled = !limited; for (int k = 0; k < captions.Length; k++) captions[k].Text = I18n.T((limited ? EmissionTiles : TileNames)[k]);
            if (limited)
            {
                Emission e = emi.Emission; start.Enabled = stop.Enabled = e != null; center.Enabled = span.Enabled = false; previous.Enabled = next.Enabled = e != null && e.Points.Count > 0; all.Enabled = e != null && !emi.Full; double fine = (emi.To - emi.From) / 10000; start.Display(emi.From, fine); stop.Display(emi.To, fine); center.Display((emi.From + emi.To) / 2, fine); span.Display(emi.To - emi.From, fine);
                for (int d = 0; d < 2; d++) { int worst = e == null ? -1 : e.Worst[d]; string result = worst < 0 ? "—" : e.Result(d); tiles[3 * d].Text = I18n.T(result); tiles[3 * d + 1].Text = worst < 0 ? "—" : Emission.Signed(e.Over[d][worst]) + " dB"; tiles[3 * d + 2].Text = worst < 0 ? "—" : e.FrequencyText(worst); tiles[3 * d].Tone = result == "KALDI" ? Tone.Danger : result == "GEÇTİ" ? Tone.Success : result == "EKSİK" ? Tone.Warning : Tone.Ink; tiles[3 * d + 1].Tone = result == "KALDI" ? Tone.Danger : Tone.Ink; tiles[3 * d + 2].Tone = Tone.Ink; } return;
            }
            Spectrum s = view.Spectrum; bool on = s != null; foreach (Control c in new Control[] { start, stop, center, span }) c.Enabled = on; previous.Enabled = next.Enabled = on && s.Tour.Length > 0; all.Enabled = on && !view.Full; int visited = view.Visited, peak = visited >= 0 ? s.Tour[visited] : -1; if (peak >= 0 && (peak * s.Step < view.From || peak * s.Step > view.To)) peak = visited = -1; if (on && peak < 0) peak = s.Peak(view.From, view.To); peakCaption.Text = visited < 0 ? I18n.T(TileNames[0]) : String.Format(I18n.T("{0}. Tepe"), visited + 1) + " / " + s.Tour.Length;
            double wide = view.To - view.From, step = Math.Max(wide / 10000, on ? s.Step / 10 : 0); start.Display(view.From, step); stop.Display(view.To, step); center.Display((view.From + view.To) / 2, step); span.Display(wide, step);
            tiles[0].Text = peak < 0 ? "—" : FftMath.FrequencyText(s.Fine(peak), Math.Max(s.Step / 10, s.Fine(peak) * 1e-6)); tiles[1].Text = peak < 0 ? "—" : FftMath.LevelText(s.Rms[peak], (LevelUnit)preferences.FftUnit, s.Current); tiles[2].Text = on ? Units.Four(s.Step, "Hz") : "—"; tiles[3].Text = on ? s.Size.ToString("N0", I18n.Culture) : "—"; tiles[4].Text = on ? s.Averages.ToString("N0", I18n.Culture) : "—"; tiles[5].Text = on ? Units.Format(1 / s.Wave.Interval, "Sa/s") : "—";
            for (int k = 0; k < tiles.Length; k++) { if (on && k < 2) tiles[k].Channel = s.Wave.Channel; tiles[k].Tone = on && k < 2 ? Tone.Channel : Tone.Ink; }
        }
        private string Heading() { Spectrum s = view.Spectrum; if (Limited) return "CH" + s.Wave.Channel + "   ·   " + Emission.Names[preferences.EmissionStandard]; return "CH" + s.Wave.Channel + "   ·   " + I18n.T(FftMath.Windows[s.Window]) + "   ·   " + s.Size.ToString("N0", I18n.Culture) + " " + I18n.T("nokta"); }

        // ----- saving -----
        /// <summary>The visible lines with all three levels. More than a sheet can hold are joined, the strongest of each group stays.</summary>
        internal static IEnumerable<object[]> Rows(Spectrum s, double from, double to, string heading)
        {
            int a = Math.Max(0, (int)Math.Ceiling(from / s.Step - 1e-6)), b = Math.Min(s.Rms.Length - 1, (int)Math.Floor(to / s.Step + 1e-6)), group = (b - a) / MostRows + 1; PowerResult r = s.Result;
            yield return new object[] { true, "FFT   " + heading }; if (r.Demo) yield return new object[] { true, I18n.T("DEMO: gerçek ölçüm değildir") }; yield return new object[] { I18n.T("Tarih"), r.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) }; yield return new object[] { I18n.T("Cihaz"), r.Device }; yield return new object[] { I18n.T("Mod"), r.Mode };
            yield return new object[] { I18n.T("Örnekleme"), Units.Format(1 / s.Wave.Interval, "Sa/s") }; yield return new object[] { I18n.T("Çözünürlük") + " (Hz)", s.Step }; yield return new object[] { I18n.T("Ortalama"), (double)s.Averages }; if (group > 1) yield return new object[] { I18n.T("Not"), String.Format(I18n.T("Her satır {0} çizginin en yükseğidir"), group) };
            yield return new object[0]; yield return new object[] { true, I18n.T("Frekans") + " (Hz)", FftMath.UnitName(LevelUnit.Rms, s.Current), FftMath.UnitName(LevelUnit.DBV, s.Current), "dBm (50 Ω)" };
            for (int k = a; k <= b; k += group) { int best = k; for (int j = k + 1; j < k + group && j <= b; j++) if (s.Rms[j] > s.Rms[best]) best = j; double rms = s.Rms[best]; yield return new object[] { best * s.Step, rms, FftMath.Level(rms, LevelUnit.DBV, s.Current), FftMath.Level(rms, LevelUnit.DBm, s.Current) }; }
        }
        private static IEnumerable<object[]> Rows(Emission e, PowerResult r, double from, double to, string heading)
        {
            yield return new object[] { true, "EMI   " + heading }; if (r.Demo) yield return new object[] { true, I18n.T("DEMO: gerçek ölçüm değildir") }; yield return new object[] { I18n.T("Tarih"), r.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) }; yield return new object[] { I18n.T("Cihaz"), r.Device };
            for (int d = 0; d < 2; d++) yield return new object[] { Emission.Detectors[d], I18n.T(e.Result(d)) }; yield return new object[0]; yield return new object[] { true, I18n.T("Frekans") + " (Hz)", "QP dBµV", "QP " + I18n.T("Sınır"), "AV dBµV", "AV " + I18n.T("Sınır"), I18n.T("Sonuç") };
            for (int k = 0; k < e.Frequency.Length; k++) if (e.Frequency[k] >= from && e.Frequency[k] <= to) { double q = Emission.LimitAt(e.Standard, 0, e.Frequency[k]), a = Emission.LimitAt(e.Standard, 1, e.Frequency[k]); yield return new object[] { e.Frequency[k], (double)e.Values[0][k], Double.IsNaN(q) ? (object)"" : q, (double)e.Values[1][k], Double.IsNaN(a) ? (object)"" : a, e.Score(k) >= 0 ? I18n.T("KALDI") : "" }; }
        }
        private async Task SaveExcel()
        {
            Spectrum s = view.Spectrum; if (s == null || source.Saving) return; int choice = 1; Emission judgement = Limited ? emi.Emission : null; double from = judgement != null ? emi.From : view.From, to = judgement != null ? emi.To : view.To; string heading = Heading(), file = source.Ask(s.Result, "Excel|*.xlsx", "xlsx", ref choice, "FFT"); if (file == null) return; if (!file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) file += ".xlsx";
            source.Say(I18n.T("Excel kaydediliyor") + "…", Tone.Accent, ""); Exception failure = await source.Background(() => ExcelFile.SaveTable(file, judgement != null ? "EMI" : "FFT", judgement != null ? Rows(judgement, s.Result, from, to, heading) : Rows(s, from, to, heading)), false); if (IsDisposed) return; if (failure == null) source.Saved(file); else source.Fail("Kaydedilemedi:", failure);
        }
        private void SavePhoto()
        {
            Spectrum s = view.Spectrum; if (s == null) return; PowerResult r = s.Result; float k = DeviceDpi / 96f; int gap = (int)(10 * k), head = (int)(36 * k), line = (int)(24 * k), width = Math.Max(values.Width, view.Width) + 2 * gap, height = head + 3 * gap + values.Height + line + view.Height;
            using (Bitmap picture = new Bitmap(width, height))
            {
                using (Graphics g = Graphics.FromImage(picture)) using (Font big = new Font("Segoe UI Semibold", 12)) using (Bitmap tilesPart = new Bitmap(values.Width, values.Height)) using (Bitmap graph = Limited ? emi.Picture() : view.Picture())
                {
                    g.Clear(UiTheme.Panel); TextRenderer.DrawText(g, (Limited ? "EMI" : "FFT") + (r.Demo ? "  ·  DEMO" : ""), big, new Rectangle(gap, gap / 2, width / 2, head), UiTheme.Ink, TextFormatFlags.VerticalCenter); TextRenderer.DrawText(g, r.Device + "  ·  " + r.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), note.Font, new Rectangle(width / 2, gap / 2, width / 2 - 2 * gap, head), UiTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                    values.DrawToBitmap(tilesPart, new Rectangle(Point.Empty, tilesPart.Size));
                    g.DrawImageUnscaled(tilesPart, gap, head + gap); TextRenderer.DrawText(g, String.Join("   ·   ", new[] { Heading(), Judgement() }.Where(x => x.Length > 0).Concat(Warnings())), note.Font, new Point(gap, head + 2 * gap + values.Height), UiTheme.Muted); g.DrawImageUnscaled(graph, gap, head + 2 * gap + values.Height + line);
                }
                int choice = 1; string file = source.Ask(r, I18n.T("PNG Resmi") + "|*.png", "png", ref choice, "FFT"); if (file == null) return;
                try { using (FileStream stream = new FileStream(file, FileMode.Create)) picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png); source.Saved(file); } catch (Exception error) { source.Fail("Kaydedilemedi:", error); }
            }
        }
    }
}
