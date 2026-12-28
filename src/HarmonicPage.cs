using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// Harmonics up to the 100th, compared with a standard. It shows the record of the power page, so both pages always
    /// speak about the same measurement; channels, points and time base are chosen there.
    /// </summary>
    public sealed class HarmonicPage : Panel
    {
        private static readonly string[] TileNames = { "THD", "RMS", "Temel (RMS)", "Frekans", "En Yakın Sınır", "Sonuç" };
        private static readonly int[] OrderChoices = { 20, 40, 50, 100 };
        private readonly UserPreferences preferences; private readonly PowerPage source;
        private readonly ActionButton single = Button(ActionGlyph.One, ButtonRole.Accent), auto = Button(ActionGlyph.Auto, ButtonRole.Normal), excel = Button(ActionGlyph.Table, ButtonRole.Normal), photo = Button(ActionGlyph.Camera, ButtonRole.Normal);
        private readonly ThemeLabel state = new ThemeLabel { Font = new Font("Segoe UI", 9) }, note = new ThemeLabel { Tone = Tone.Warning, Font = new Font("Segoe UI", 9) }, title = new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) };
        private readonly ThemeComboBox signal = Box(), standard = Box(), kind = Box(), unit = Box(), scale = Box(), orders = Box(), arrangement = Box();
        private readonly ThemeLabel[] tiles = new ThemeLabel[TileNames.Length];
        private readonly HarmonicView view = new HarmonicView { Font = new Font("Segoe UI", 11) };
        private readonly HarmonicTable table = new HarmonicTable();
        private readonly ThemeMenu menu = new ThemeMenu();
        private readonly Card values, chart, list;
        private bool filling;
        public event EventHandler PreferencesChanged;
        public HarmonicData Data { get { return view.Data; } }

        private static ActionButton Button(ActionGlyph glyph, ButtonRole role) { return new ActionButton { Glyph = glyph, Role = role, TextLeft = true, Padding = new Padding(38, 0, 0, 0), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        private static ThemeComboBox Box() { return new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9), ItemHeight = 22 }; }
        private static void Add(Control parent, Control child, int x, int y, int w, int h) { child.Bounds = new Rectangle(x, y, w, h); parent.Controls.Add(child); }
        private static ThemeLabel Caption(string key) { return I18n.Bind(new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) }, key); }

        public HarmonicPage(UserPreferences settings, PowerPage power)
        {
            preferences = settings; source = power; Size = new Size(1076, 474); AnchorStyles down = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Bottom;
            Card side = new Card { Bounds = new Rectangle(0, 0, 200, 426) }; Add(side, I18n.Bind(new ThemeLabel { Font = new Font("Segoe UI Semibold", 11) }, "Harmonikler"), 12, 6, 176, 24); Add(side, state, 12, 29, 180, 20);
            Add(side, single, 12, 53, 176, 32); Add(side, I18n.Bind(auto, "Otomatik Ayar"), 12, 89, 176, 32);
            string[] names = { "Sinyal", "Standart", "Sınıf", "Birim", "Ölçek", "Sıra", "Yerleşim" }; ThemeComboBox[] boxes = { signal, standard, kind, unit, scale, orders, arrangement };
            for (int i = 0; i < boxes.Length; i++) { Add(side, Caption(names[i]), 12, 126 + i * 31, 54, 28); Add(side, boxes[i], 66, 126 + i * 31, 122, 28); }
            Add(side, I18n.Bind(excel, "Excel Kaydet"), 12, 345, 176, 32); Add(side, I18n.Bind(photo, "Resim Kaydet"), 12, 382, 176, 32);
            values = new Card { Bounds = new Rectangle(212, 0, 864, 98), Lines = new[] { 70 } }; int[] places = { 14, 144, 274, 404, 534, 694, 860 };
            for (int i = 0; i < tiles.Length; i++) { Add(values, Caption(TileNames[i]), places[i], 8, places[i + 1] - places[i] - 4, 20); tiles[i] = new ThemeLabel { Font = new Font("Segoe UI", 13, FontStyle.Bold) }; Add(values, tiles[i], places[i] - 2, 30, places[i + 1] - places[i] - 2, 32); } Add(values, note, 14, 72, 836, 22);
            chart = new Card { Bounds = new Rectangle(212, 108, 460, 366) }; list = new Card { Bounds = new Rectangle(682, 108, 394, 366) };
            Add(chart, title, 14, 5, 436, 24); Add(chart, view, 8, 30, 444, 328); view.Anchor = down | AnchorStyles.Right; Add(list, table, 6, 6, 382, 352); table.Anchor = down | AnchorStyles.Right;
            Controls.AddRange(new Control[] { side, values, chart, list });

            single.Click += (s, e) => source.PressSingle(); auto.Click += (s, e) => source.PressAuto(); excel.Click += (s, e) => SaveExcel(); photo.Click += (s, e) => SavePhoto(); menu.Add("Resim Kaydet", SavePhoto); menu.Opening += (s, e) => e.Cancel = !Data.Ready; view.ContextMenuStrip = menu;
            view.SelectionChanged += (s, e) => table.Selected = view.Selected; table.SelectionChanged += (s, e) => view.Selected = table.Selected;
            signal.SelectedIndexChanged += (s, e) => Choose(() => preferences.HarmonicVoltage = signal.SelectedIndex == 0); standard.SelectedIndexChanged += (s, e) => Choose(() => { preferences.HarmonicStandard = standard.SelectedIndex; FillKinds(); }); kind.SelectedIndexChanged += (s, e) => Choose(() => preferences.HarmonicClass = kind.SelectedIndex);
            unit.SelectedIndexChanged += (s, e) => Choose(() => preferences.HarmonicRms = unit.SelectedIndex == 1); scale.SelectedIndexChanged += (s, e) => Choose(() => preferences.HarmonicLog = scale.SelectedIndex == 1); orders.SelectedIndexChanged += (s, e) => Choose(() => preferences.HarmonicOrders = OrderChoices[orders.SelectedIndex]);
            arrangement.SelectedIndexChanged += (s, e) => Choose(() => { preferences.HarmonicStacked = arrangement.SelectedIndex == 1; Arrange(); });
            source.Updated += (s, e) => Follow(); RefreshTexts();
        }
        /// <summary>Side by side, or the graph on top over the whole width with the values and the table below it.</summary>
        private void Arrange()
        {
            if (list == null || table.Parent == null) return; float s = DeviceDpi / 96f; int gap = (int)(10 * s), left = values.Left, width = Width - left, right = (int)(394 * s); SuspendLayout();
            if (preferences.HarmonicStacked)
            {
                int free = Height - values.Height - 2 * gap, rows = Math.Min(table.HeightFor(width - (list.Width - table.Width)) + list.Height - table.Height, Math.Max((int)(122 * s), (int)(free * 0.34))); // no higher than its rows need
                chart.SetBounds(left, 0, width, free - rows); values.SetBounds(left, chart.Bottom + gap, width, values.Height); list.SetBounds(left, values.Bottom + gap, width, rows);
            }
            else { values.SetBounds(left, 0, (int)(864 * s), values.Height); int top = values.Height + gap; chart.SetBounds(left, top, width - right - gap, Height - top); list.SetBounds(Width - right, top, right, Height - top); }
            ResumeLayout();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
        protected override void Dispose(bool disposing) { if (disposing) menu.Dispose(); base.Dispose(disposing); }
        private void Choose(Action store) { if (filling) return; store(); ShowResult(); EventHandler handler = PreferencesChanged; if (handler != null) handler(this, EventArgs.Empty); }
        private static void Fill(ComboBox box, IEnumerable<string> names, int at) { box.Items.Clear(); foreach (string name in names) box.Items.Add(I18n.T(name)); box.SelectedIndex = Math.Max(0, Math.Min(box.Items.Count - 1, at)); }
        private void FillKinds() { bool outer = filling; filling = true; string[] names = HarmonicLimits.Classes(preferences.HarmonicStandard); Fill(kind, names, preferences.HarmonicClass); kind.Enabled = names.Length > 1; filling = outer; }
        public void RefreshTexts()
        {
            filling = true; Fill(signal, new[] { "Gerilim", "Akım" }, preferences.HarmonicVoltage ? 0 : 1); Fill(standard, HarmonicLimits.Standards, preferences.HarmonicStandard); FillKinds(); Fill(unit, new[] { "%", "RMS" }, preferences.HarmonicRms ? 1 : 0); Fill(scale, new[] { "Doğrusal", "Logaritmik" }, preferences.HarmonicLog ? 1 : 0); Fill(orders, OrderChoices.Select(o => o.ToString()), Array.IndexOf(OrderChoices, preferences.HarmonicOrders)); Fill(arrangement, new[] { "Yan Yana", "Grafik Üstte" }, preferences.HarmonicStacked ? 1 : 0); filling = false; Follow();
        }
        // State and buttons are those of the power page.
        private void Follow()
        {
            state.Tone = source.StateTone; state.Text = source.StateText; bool working = source.Working; single.Glyph = working ? ActionGlyph.Stop : ActionGlyph.One; single.Role = working ? ButtonRole.Danger : ButtonRole.Accent; single.Text = I18n.T(working ? "Durdur" : "Tek Ölçüm"); single.Enabled = source.CanPress; single.Invalidate(); auto.Enabled = source.Ready; ShowResult();
        }
        private void ShowResult()
        {
            PowerResult r = source.Last; SignalResult s = r == null ? null : preferences.HarmonicVoltage ? r.Voltage : r.Current; HarmonicCheck check = HarmonicLimits.Check(r, s, preferences.HarmonicStandard, kind.SelectedIndex);
            HarmonicData data = new HarmonicData { Result = r, Signal = s, Check = check, Percent = !preferences.HarmonicRms, Orders = preferences.HarmonicOrders }; bool ready = data.Ready;
            view.Demo = r == null ? source.Demo : r.Demo; view.Logarithmic = preferences.HarmonicLog; view.Message = r == null ? I18n.T(source.Ready || source.Working ? "Tek Ölçüm veya Otomatik Ayar'a basın." : "Ölçüm için skopa bağlanın.") : I18n.T(s == null ? "Güç Kalitesi ekranında bu sinyal için kanal seçin." : "Bu sinyalde temel dalga yok, harmonik hesaplanamaz."); view.Data = data; table.Data = data; if (view.Selected > data.Count) view.Selected = 0;
            tiles[0].Text = ready ? "% " + s.Thd.ToString("0.00", I18n.Culture) : "—"; tiles[1].Text = s == null ? "—" : Units.Four(s.Rms, data.Unit); tiles[2].Text = ready ? Units.Four(s.Fundamental, data.Unit) : "—"; tiles[3].Text = ready ? Units.Four(r.Frequency, "Hz") : "—";
            tiles[4].Text = check.WorstOrder == 0 ? "—" : String.Format(I18n.T("{0}. Harmonik"), check.WorstOrder) + "  % " + Math.Min(9999, check.WorstRatio * 100).ToString("0", I18n.Culture); tiles[4].Font = check.WorstOrder == 0 ? tiles[0].Font : note.Font; tiles[4].Tone = check.WorstRatio > 1 ? Tone.Danger : Tone.Ink;
            tiles[5].Text = check.Passed == null ? "—" : I18n.T(check.Passed.Value ? "GEÇTİ" : "KALDI"); tiles[5].Tone = check.Passed == null ? Tone.Muted : check.Passed.Value ? Tone.Success : Tone.Danger; for (int k = 0; k < 3; k++) { if (s != null) tiles[k].Channel = s.Wave.Channel; tiles[k].Tone = s == null ? Tone.Ink : Tone.Channel; }
            Arrange(); note.Text = String.Join("   ·   ", check.Notes); title.Text = Heading(); excel.Enabled = photo.Enabled = ready;
        }
        private string Heading() { int n = preferences.HarmonicStandard; string text = (Data.Signal == null ? "" : "CH" + Data.Signal.Wave.Channel + "  ") + I18n.T(preferences.HarmonicVoltage ? "Gerilim" : "Akım"); return n == 0 ? text : text + "   ·   " + HarmonicLimits.FullNames[n] + "   ·   " + I18n.T("Sınıf") + " " + kind.Text; }

        // ----- saving -----
        /// <summary>The harmonics as chosen on this page, for the report of the measurement.</summary>
        internal void AddTo(Report report) { if (!Data.Ready) return; report.Harmonics = Data; report.Logarithmic = preferences.HarmonicLog; report.HarmonicTitle = Heading(); report.HarmonicNotes = note.Text; report.HarmonicTileNames = TileNames; report.HarmonicTiles = tiles.Select(t => t.Text).ToArray(); }
        private void Try(string file, Action write) { try { write(); source.Saved(file); } catch (Exception error) { source.Fail("Kaydedilemedi:", error); } }
        private void SaveExcel()
        {
            if (!Data.Ready) return; int choice = 1; HarmonicData data = Data; string verdict = tiles[5].Text, heading = Heading(), notes = note.Text; string file = source.Ask(data.Result, "Excel|*.xlsx", "xlsx", ref choice, I18n.T("Harmonikler")); if (file == null) return;
            if (!file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) file += ".xlsx"; Try(file, () => ExcelFile.SaveHarmonics(file, data, heading, verdict, notes, data.Result.Device, data.Result.Demo));
        }
        private void SavePhoto()
        {
            if (!Data.Ready) return; PowerResult r = Data.Result; float s = DeviceDpi / 96f; int gap = (int)(10 * s), head = (int)(36 * s), line = (int)(24 * s); bool stacked = preferences.HarmonicStacked; // arranged as on the page
            int width = Math.Max(values.Width, stacked ? Math.Max(view.Width, table.Width) : view.Width + gap + table.Width) + 2 * gap, height = head + 3 * gap + values.Height + line + (stacked ? view.Height + 2 * gap + table.Height : Math.Max(view.Height, table.Height));
            using (Bitmap picture = new Bitmap(width, height))
            {
                using (Graphics g = Graphics.FromImage(picture)) using (Font big = new Font("Segoe UI Semibold", 12))
                {
                    g.Clear(UiTheme.Panel); TextRenderer.DrawText(g, I18n.T("Harmonikler") + (r.Demo ? "  ·  DEMO" : ""), big, new Rectangle(gap, gap / 2, width / 2, head), UiTheme.Ink, TextFormatFlags.VerticalCenter); TextRenderer.DrawText(g, r.Device + "  ·  " + r.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), note.Font, new Rectangle(width / 2, gap / 2, width / 2 - 2 * gap, head), UiTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                    int y = head + gap; Action<Bitmap, int> put = (part, x) => { using (part) g.DrawImageUnscaled(part, x, y); }; Action tilesRow = () => { Bitmap part = new Bitmap(values.Width, values.Height); values.DrawToBitmap(part, new Rectangle(Point.Empty, part.Size)); put(part, gap); y += values.Height + gap; };
                    if (!stacked) tilesRow(); TextRenderer.DrawText(g, title.Text, note.Font, new Point(gap, y), UiTheme.Muted); y += line; put(view.Picture(), gap);
                    if (stacked) { y += view.Height + gap; tilesRow(); put(table.Picture(), gap); } else put(table.Picture(), 2 * gap + view.Width);
                }
                int choice = 1; string file = source.Ask(Data.Result, I18n.T("PNG Resmi") + "|*.png", "png", ref choice, I18n.T("Harmonikler")); if (file == null) return; Try(file, () => { using (FileStream stream = new FileStream(file, FileMode.Create)) picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png); });
            }
        }
    }
}
