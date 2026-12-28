using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>Input and output power recorded at the same moment. Further outputs are measured one after the other and added.</summary>
    public sealed class EfficiencyPage : QuadPage
    {
        private const int Outputs = 4;
        private static readonly string[] Heads = { "", "V RMS", "I RMS", "P", "PF", "Frekans", "Verime Payı" };
        private static readonly int[] Columns = { 14, 150, 270, 390, 510, 620, 740, 850 };
        private readonly Card details, inCard, outCard;
        private readonly ThemeLabel[,] cells = new ThemeLabel[Outputs + 1, Heads.Length];
        private readonly WaveView input = View(), output = View();
        private readonly ThemeLabel outTitle = new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) };
        private readonly ThemeComboBox target = Box();
        private readonly ActionButton clear = Button(ActionGlyph.Cancel, ButtonRole.Normal);
        private readonly EfficiencyResult[] results = new EfficiencyResult[Outputs];
        private int shown; private bool filling;

        public EfficiencyPage(UserPreferences settings, PowerPage power) : base(settings, power, "Efficiency", "Verim", new[] { "Giriş V", "Giriş I", "Çıkış V", "Çıkış I" }, new[] { "Verim", "Giriş Gücü", "Çıkış Gücü", "Kayıp", "Giriş PF", "Giriş Frekansı" }, 0, 2)
        {
            Add(side, Caption("Ölçülen"), 12, 250, 60, 28); Add(side, target, 72, 250, 116, 28); Add(side, I18n.Bind(clear, "Çıkışları Temizle"), 12, 281, 176, 28);
            details = new Card { Bounds = new Rectangle(212, 82, 864, 180), Lines = new[] { 28 } }; for (int c = 1; c < Heads.Length; c++) Add(details, Caption(Heads[c]), Columns[c], 4, Columns[c + 1] - Columns[c] - 4, 22);
            for (int r = 0; r <= Outputs; r++) for (int c = 0; c < Heads.Length; c++) { cells[r, c] = new ThemeLabel { Font = new Font("Segoe UI", 9.5f, c == 0 ? FontStyle.Bold : FontStyle.Regular) }; Add(details, cells[r, c], Columns[c], 30 + r * 24, Columns[c + 1] - Columns[c] - 4, 23); } Add(details, note, 14, 152, 836, 24);
            inCard = new Card(); outCard = new Card(); Add(inCard, Caption("Giriş"), 14, 4, 200, 20); Add(outCard, outTitle, 14, 4, 200, 20); inCard.Controls.Add(input); outCard.Controls.Add(output); Controls.AddRange(new Control[] { details, inCard, outCard });
            input.ViewChanged += (s, e) => output.Look(input.From, input.Count); output.ViewChanged += (s, e) => input.Look(output.From, output.Count);
            target.SelectedIndexChanged += (s, e) => { if (filling) return; shown = target.SelectedIndex; ShowResult(); }; clear.Click += (s, e) => { Clear(); ShowResult(); RefreshTexts(); }; Arrange(); RefreshTexts();
        }
        private static WaveView View() { return new WaveView { Font = new Font("Segoe UI", 10), ShowApparent = false }; }
        private void Arrange()
        {
            if (outCard == null) return; float s = DeviceDpi / 96f; int gap = (int)(10 * s), top = details.Bottom + gap, left = values.Left, wide = (Width - left - gap) / 2, high = Math.Max(1, Height - top);
            inCard.SetBounds(left, top, wide, high); outCard.SetBounds(Width - wide, top, wide, high); foreach (WaveView view in new[] { input, output }) view.SetBounds((int)(6 * s), (int)(24 * s), wide - (int)(12 * s), Math.Max(1, high - (int)(28 * s)));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        public override bool HasResult { get { return results.Any(r => r != null); } }
        private EfficiencyResult Selected { get { return results[shown]; } }
        internal override PowerResult Latest { get { return results.Where(r => r != null).OrderBy(r => r.In.Taken).Last().In; } }
        protected override Action Analyze(Wave[] waves, string mode) { EfficiencyResult r = EfficiencyResult.Analyze(waves); Stamp(r.In, mode); Stamp(r.Out, mode); return () => { if (results.Any(o => o != null && (o.In.Opened || o.In.Device != r.In.Device))) Clear(); /* outputs of another scope or from a file do not belong to this total */ results[shown] = r; ShowResult(); }; }
        internal override SavedMeasurement Pack() { SavedMeasurement m = new SavedMeasurement { Kind = SavedMeasurement.Efficiency }; for (int n = 0; n < Outputs; n++) { EfficiencyResult r = results[n]; if (r != null) m.Parts.Add(SavedMeasurement.Part.Of(n, r.In, r.In.Voltage, r.In.Current, r.Out.Voltage, r.Out.Current)); } return m; }
        internal override Action Open(SavedMeasurement m)
        {
            EfficiencyResult[] read = new EfficiencyResult[Outputs]; foreach (SavedMeasurement.Part p in m.Parts) { EfficiencyResult r = EfficiencyResult.Analyze(p.Waves); p.Mark(r.In); p.Mark(r.Out); read[p.Slot] = r; }
            return () => { read.CopyTo(results, 0); shown = Array.FindIndex(results, r => r != null); filling = true; target.SelectedIndex = shown; filling = false; ShowOpened(); };
        }
        internal override Report MakeReport()
        {
            Report p = new Report { Title = Title, Origin = Latest, TileNames = new[] { "Verim", "Giriş Gücü", "Çıkış Gücü", "Kayıp", "Giriş PF", "Giriş Frekansı" }, Tiles = tiles.Select(t => t.Text).ToArray(), Heads = Heads, Widths = new[] { 1f, 1, 1, 1, 0.8f, 1, 1 }, Notes = Notes(Selected, new EfficiencyTotal(results), results) };
            for (int k = 0; k <= Outputs; k++) if (k == 0 || results[k - 1] != null) p.Rows.Add(Enumerable.Range(0, Heads.Length).Select(c => cells[k, c].Text).ToArray());
            for (int n = 0; n < Outputs; n++) if (results[n] != null) { string name = I18n.T("Çıkış") + " " + (n + 1); p.Plots.Add(new Report.Plot { Title = I18n.T("Giriş") + "  (" + name + ")", Result = results[n].In, Half = true, Apparent = false }); p.Plots.Add(new Report.Plot { Title = name, Result = results[n].Out, Half = true, Apparent = false }); } return p;
        }
        protected override void Clear() { Array.Clear(results, 0, results.Length); }
        protected override void Enable(bool idle) { target.Enabled = idle; clear.Enabled = idle && HasResult; }
        public override void RefreshTexts() { filling = true; target.Items.Clear(); for (int n = 1; n <= Outputs; n++) target.Items.Add(I18n.T("Çıkış") + " " + n); target.SelectedIndex = shown; filling = false; base.RefreshTexts(); }

        protected override void ShowResult()
        {
            EfficiencyResult now = Selected; EfficiencyTotal total = new EfficiencyTotal(results); input.Demo = output.Demo = source.Demo; input.Message = output.Message = now == null && HasResult ? I18n.T("Bu çıkış henüz ölçülmedi.") : WaitText;
            input.Info = output.Info = now == null ? "" : now.In.Mode; if (input.Result != (now == null ? null : now.In)) { input.Result = now == null ? null : now.In; output.Result = now == null ? null : now.Out; } input.Invalidate(); output.Invalidate(); outTitle.Text = I18n.T("Çıkış") + " " + (shown + 1);
            PowerResult first = now != null ? now.In : HasResult ? Latest : null; string[] text = { Percent(total.Percent, "0.00"), Units.Four(total.In, "W"), Units.Four(total.Out, "W"), Units.Four(total.Loss, "W"), first == null ? "—" : Plain(first.PF, "0.000"), first == null ? "—" : first.Alternating ? Units.Four(first.Frequency, "Hz") : "DC" }; if (Double.IsNaN(total.In)) text[1] = text[2] = text[3] = "—";
            for (int k = 0; k < text.Length; k++) tiles[k].Text = text[k]; tiles[0].Tone = Double.IsNaN(total.Percent) ? Tone.Ink : total.Percent > 100 || total.Percent < 0 ? Tone.Danger : Tone.Success; tiles[3].Tone = Double.IsNaN(total.Loss) ? Tone.Ink : Tone.Warning;
            Row(0, I18n.T("Giriş"), first, Double.NaN, false); for (int n = 0; n < Outputs; n++) Row(n + 1, I18n.T("Çıkış") + " " + (n + 1), results[n] == null ? null : results[n].Out, results[n] == null || !(total.In > 0) ? Double.NaN : results[n].Out.P / total.In * 100, n == shown); note.Text = String.Join("   ·   ", Notes(now, total, results)); clear.Enabled = HasResult && !source.Working;
        }
        private void Row(int row, string name, PowerResult r, double share, bool chosen)
        {
            string[] text = r == null ? new[] { name, "—", "—", "—", "—", "—", "—" } : new[] { name, Units.Four(r.Voltage.Rms, "V"), Units.Four(r.Current.Rms, "A"), Units.Four(r.P, "W"), r.Alternating ? Plain(r.PF, "0.000") : "—", r.Alternating ? Units.Four(r.Frequency, "Hz") : "DC", Percent(share, "0.00") };
            for (int c = 0; c < text.Length; c++) { cells[row, c].Text = text[c]; cells[row, c].Tone = c == 0 ? chosen ? Tone.Accent : Tone.Ink : r == null ? Tone.Muted : Tone.Ink; }
        }
        // The total depends on every output, so the warnings of those not shown count as well.
        private static List<string> Notes(EfficiencyResult now, EfficiencyTotal total, EfficiencyResult[] all)
        {
            List<string> list = new List<string>(); if (now != null) { list.AddRange(PowerPage.Warnings(now.In)); list.AddRange(PowerPage.Warnings(now.Out).Where(w => !list.Contains(w))); }
            if (total.Percent > 100) list.Add(I18n.T("Verim %100 üstünde, prob oranlarını ve kanalları kontrol edin")); if (total.Drift > 2) list.Add(String.Format(I18n.T("Giriş gücü ölçümler arasında % {0} değişti"), total.Drift.ToString("0.0", I18n.Culture)));
            for (int n = 0; n < all.Length; n++) if (all[n] != null && all[n] != now) { string[] other = PowerPage.Warnings(all[n].In).Concat(PowerPage.Warnings(all[n].Out)).Distinct().ToArray(); if (other.Length > 0) list.Add(I18n.T("Çıkış") + " " + (n + 1) + ": " + String.Join(", ", other)); } return list;
        }
        protected override IEnumerable<object[]> Table()
        {
            EfficiencyTotal total = new EfficiencyTotal(results); yield return new object[] { I18n.T("Verim"), total.Percent, "%" }; yield return new object[] { I18n.T("Giriş Gücü"), total.In, "W" }; yield return new object[] { I18n.T("Çıkış Gücü"), total.Out, "W" }; yield return new object[] { I18n.T("Kayıp"), total.Loss, "W" }; yield return new object[0];
            yield return new object[] { true, "", I18n.T("Çıkış") + " V RMS (V)", I18n.T("Çıkış") + " I RMS (A)", I18n.T("Çıkış") + " P (W)", I18n.T("Giriş") + " V RMS (V)", I18n.T("Giriş") + " I RMS (A)", I18n.T("Giriş") + " P (W)", I18n.T("Giriş") + " PF", I18n.T("Verime Payı") + " (%)" };
            for (int n = 0; n < Outputs; n++) { EfficiencyResult r = results[n]; if (r != null) yield return new object[] { I18n.T("Çıkış") + " " + (n + 1), r.Out.Voltage.Rms, r.Out.Current.Rms, r.Out.P, r.In.Voltage.Rms, r.In.Current.Rms, r.In.P, r.In.PF, r.Out.P / total.In * 100 }; }
        }
    }
}