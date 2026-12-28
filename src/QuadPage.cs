using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>What the efficiency and the three phase page share: four channels recorded at once, buttons, state, saving. The scope work is done by the power page.</summary>
    public abstract class QuadPage : Panel
    {
        protected readonly UserPreferences preferences; protected readonly PowerPage source; protected readonly Card side, values;
        protected readonly ThemeLabel note = new ThemeLabel { Tone = Tone.Warning, Font = new Font("Segoe UI", 9) };
        protected readonly ThemeLabel[] tiles;
        private readonly ActionButton single = Button(ActionGlyph.One, ButtonRole.Accent), auto = Button(ActionGlyph.Auto, ButtonRole.Normal), excel = Button(ActionGlyph.Table, ButtonRole.Normal), photo = Button(ActionGlyph.Camera, ButtonRole.Normal);
        private readonly ThemeLabel state = new ThemeLabel { Font = new Font("Segoe UI", 9) };
        private readonly ThemeComboBox[] channels = { Box(), Box(), Box(), Box() };
        private readonly string key, title; private readonly int demoSignal;
        private bool filling, connected, mine; private Tone ownTone = Tone.Muted; private string ownText;
        public event EventHandler PreferencesChanged, ResultChanged;

        protected static ActionButton Button(ActionGlyph glyph, ButtonRole role) { return new ActionButton { Glyph = glyph, Role = role, TextLeft = true, Padding = new Padding(38, 0, 0, 0), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }; }
        protected static ThemeComboBox Box() { return new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 9), ItemHeight = 22 }; }
        protected static void Add(Control parent, Control child, int x, int y, int w, int h) { child.Bounds = new Rectangle(x, y, w, h); parent.Controls.Add(child); }
        protected static ThemeLabel Caption(string name) { return I18n.Bind(new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) }, name); }
        protected static string Plain(double value, string format) { return Double.IsNaN(value) ? "—" : value.ToString(format, I18n.Culture); }
        protected static string Percent(double value, string format = "0.0") { return Double.IsNaN(value) ? "—" : "% " + value.ToString(format, I18n.Culture); }

        /// <summary>The rows between the channels and the save buttons belong to the page itself.</summary>
        protected QuadPage(UserPreferences settings, PowerPage power, string name, string caption, string[] channelNames, string[] tileNames, int signal, int ownRows)
        {
            preferences = settings; source = power; key = name; title = caption; demoSignal = signal; Size = new Size(1076, 474); int y = 126 + 31 * (4 + ownRows) + 2; side = new Card { Bounds = new Rectangle(0, 0, 200, y + 81) };
            Add(side, I18n.Bind(new ThemeLabel { Font = new Font("Segoe UI Semibold", 11) }, caption), 12, 6, 176, 24); Add(side, state, 12, 29, 180, 20); Add(side, single, 12, 53, 176, 32); Add(side, I18n.Bind(auto, "Otomatik Ayar"), 12, 89, 176, 32);
            for (int i = 0; i < 4; i++)
            {
                int index = i; Add(side, Caption(channelNames[i]), 12, 126 + i * 31, 60, 28); Add(side, channels[i], 72, 126 + i * 31, 116, 28); for (int c = 1; c <= 4; c++) channels[i].Items.Add("CH" + c);
                channels[i].SelectedIndexChanged += (s, e) => { if (filling) return; int[] now = preferences.GetChannels(key); now[index] = channels[index].SelectedIndex + 1; preferences.SetChannels(key, now); Changed(); };
            }
            Add(side, I18n.Bind(excel, "Excel Kaydet"), 12, y, 176, 32); Add(side, I18n.Bind(photo, "Resim Kaydet"), 12, y + 37, 176, 32);
            values = new Card { Bounds = new Rectangle(212, 0, 864, 72) }; tiles = new ThemeLabel[tileNames.Length]; int step = 840 / tileNames.Length;
            for (int i = 0; i < tiles.Length; i++) { Add(values, Caption(tileNames[i]), 14 + i * step, 8, step - 4, 20); tiles[i] = new ThemeLabel { Font = new Font("Segoe UI", 13, FontStyle.Bold) }; Add(values, tiles[i], 12 + i * step, 30, step, 32); }
            Controls.Add(side); Controls.Add(values); single.Click += (s, e) => { if (source.Working) source.PressSingle(); else Start(false); }; auto.Click += (s, e) => Start(true); excel.Click += (s, e) => SaveExcel(); photo.Click += (s, e) => SavePhoto(); source.Updated += (s, e) => Follow();
        }

        // ----- supplied by the page -----
        public abstract bool HasResult { get; }
        internal abstract PowerResult Latest { get; }
        internal abstract SavedMeasurement Pack();
        /// <summary>Calculates on a worker; the returned part is for the window.</summary>
        internal abstract Action Open(SavedMeasurement m);
        internal abstract Report MakeReport();
        internal string Title { get { return I18n.T(title); } }
        protected void Stamp(PowerResult r, string mode) { r.Mode = mode; r.Device = source.Device; r.Demo = source.Demo; }
        protected void ShowOpened() { PowerResult r = Latest; ownTone = Tone.Accent; ownText = "●  " + I18n.T("Dosyadan") + "  ·  " + r.Taken.ToString("dd.MM.yy HH:mm", System.Globalization.CultureInfo.InvariantCulture); Follow(); }
        /// <summary>Runs on a worker and returns what the window has to do with the result.</summary>
        protected abstract Action Analyze(Wave[] waves, string mode);
        protected abstract void ShowResult();
        protected abstract void Clear();
        protected abstract IEnumerable<object[]> Table();
        /// <summary>Other controls that must not change during a measurement.</summary>
        protected virtual void Enable(bool idle) { }

        /// <summary>The chosen channels in the order of the boxes.</summary>
        public int[] Channels { get { return preferences.GetChannels(key); } }
        protected void Changed() { EventHandler handler = PreferencesChanged; if (handler != null) handler(this, EventArgs.Empty); }
        private void Start(bool automatic)
        {
            int[] wanted = preferences.GetChannels(key); if (wanted.Distinct().Count() < 4) { source.Say(I18n.T("Dört farklı kanal seçin."), Tone.Danger, ""); return; } if (!source.Ready) return;
            mine = true; source.Measure(automatic, new PowerPage.Request { Channels = wanted, DemoSignal = demoSignal, Analyze = Analyze, Finished = (tone, text) => { mine = false; ownTone = tone; ownText = text; } });
        }
        /// <summary>Follows connection, state and buttons of the power page.</summary>
        private void Follow()
        {
            bool working = source.Working; if (connected != source.Connected) { connected = source.Connected; ownText = null; FillChannels(); } // the result stays, it knows its own origin
            state.Tone = working ? source.StateTone : ownText == null ? Tone.Muted : ownTone; state.Text = working ? source.StateText : ownText ?? I18n.T(connected ? "Hazır" : "Bağlanmadı");
            single.Glyph = working ? ActionGlyph.Stop : ActionGlyph.One; single.Role = working ? ButtonRole.Danger : ButtonRole.Accent; single.Text = I18n.T(working ? "Durdur" : "Tek Ölçüm"); single.Enabled = working ? source.CanPress : source.Ready; single.Invalidate(); auto.Enabled = source.Ready; foreach (ComboBox box in channels) box.Enabled = !working; Enable(!working); if (!working || !mine) ShowResult(); excel.Enabled = photo.Enabled = HasResult && !working; EventHandler handler = ResultChanged; if (handler != null) handler(this, EventArgs.Empty);
        }
        private void FillChannels() { filling = true; int[] now = preferences.GetChannels(key); for (int i = 0; i < 4; i++) channels[i].SelectedIndex = now[i] - 1; filling = false; }
        public virtual void RefreshTexts() { if (!source.Working) ownText = null; FillChannels(); Follow(); }
        protected string WaitText { get { return I18n.T(source.Connected ? "Tek Ölçüm veya Otomatik Ayar'a basın." : "Ölçüm için skopa bağlanın."); } }

        // ----- saving -----
        private void Save(string filter, string ending, Action<string> write)
        {
            if (!HasResult) return; int choice = 1; string file = source.Ask(Latest, filter + "|*." + ending, ending, ref choice, I18n.T(title).Replace(' ', '_')); if (file == null) return; if (!file.EndsWith("." + ending, StringComparison.OrdinalIgnoreCase)) file += "." + ending;
            try { write(file); source.Saved(file); } catch (Exception error) { source.Fail("Kaydedilemedi:", error); }
        }
        private void SaveExcel()
        {
            Save("Excel", "xlsx", file =>
            {
                List<object[]> rows = new List<object[]> { new object[] { true, I18n.T(title) } }; if (Latest.Demo) rows.Add(new object[] { true, I18n.T("DEMO: gerçek ölçüm değildir") }); rows.Add(new object[] { I18n.T("Tarih"), Latest.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) }); rows.Add(new object[] { I18n.T("Cihaz"), Latest.Device }); rows.Add(new object[] { I18n.T("Mod"), Latest.Mode });
                rows.Add(new object[0]); rows.AddRange(Table()); if (note.Text.Length > 0) { rows.Add(new object[0]); rows.Add(new object[] { I18n.T("Not"), note.Text }); } ExcelFile.SaveTable(file, I18n.T(title), rows);
            });
        }
        /// <summary>Everything right of the side card, under a line with device and time.</summary>
        private void SavePhoto()
        {
            if (!HasResult) return; float s = DeviceDpi / 96f; int gap = (int)(10 * s), head = (int)(40 * s), left = values.Left;
            using (Bitmap picture = new Bitmap(Width - left + 2 * gap, Height + head + gap))
            {
                using (Graphics g = Graphics.FromImage(picture)) using (Font big = new Font("Segoe UI Semibold", 12))
                {
                    g.Clear(UiTheme.Panel); TextRenderer.DrawText(g, I18n.T(title) + (Latest.Demo ? "  ·  DEMO" : ""), big, new Rectangle(gap, 0, picture.Width / 2, head), UiTheme.Ink, TextFormatFlags.VerticalCenter); TextRenderer.DrawText(g, Latest.Device + "  ·  " + Latest.Taken.ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), note.Font, new Rectangle(picture.Width / 2, 0, picture.Width / 2 - 2 * gap, head), UiTheme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
                    foreach (Card card in Controls.OfType<Card>().Where(c => c != side)) using (Bitmap part = new Bitmap(card.Width, card.Height)) { card.DrawToBitmap(part, new Rectangle(Point.Empty, part.Size)); g.DrawImageUnscaled(part, card.Left - left + gap, card.Top + head); }
                }
                Save(I18n.T("PNG Resmi"), "png", file => { using (FileStream stream = new FileStream(file, FileMode.Create)) picture.Save(stream, ImageFormat.Png); });
            }
        }
    }
}