using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>Three phases over three wires with two voltages and two currents (two wattmeters), with the vectors.</summary>
    public sealed class ThreePhasePage : QuadPage
    {
        private static readonly string[] Heads = { "Hat", "V RMS", "V THD", "Faz", "I RMS", "I THD", "Faz Açısı φ" };
        private static readonly int[] Columns = { 14, 110, 230, 350, 440, 560, 690, 850 };
        private readonly Card details, vectors, waves; private readonly ThemeLabel[,] cells = new ThemeLabel[3, Heads.Length];
        private readonly PhaseVectors vector = new PhaseVectors { Font = new Font("Segoe UI", 9) }; private readonly WaveView wave = new WaveView { Font = new Font("Segoe UI", 11) };
        private readonly ThemeLabel extra = new ThemeLabel { Tone = Tone.Muted, Font = new Font("Segoe UI", 9) };
        private ThreePhaseResult last;
        public ThreePhaseResult Last { get { return last; } }

        public ThreePhasePage(UserPreferences settings, PowerPage power) : base(settings, power, "ThreePhase", "3-Faz Güç", new[] { "V R-T", "I R", "V S-T", "I S" }, new[] { "P", "S", "Q", "PF", "Cos φ", "Frekans", "Faz Sırası" }, DemoTransport.ThreePhase, 0)
        {
            details = new Card { Bounds = new Rectangle(212, 82, 864, 152), Lines = new[] { 28, 104 } }; for (int c = 0; c < Heads.Length; c++) Add(details, Caption(Heads[c]), Columns[c], 4, Columns[c + 1] - Columns[c] - 4, 22);
            for (int r = 0; r < 3; r++) for (int c = 0; c < Heads.Length; c++) { cells[r, c] = new ThemeLabel { Font = new Font("Segoe UI", 9.5f, c == 0 || c == 3 ? FontStyle.Bold : FontStyle.Regular), Text = c == 0 ? ThreePhaseResult.Lines[r] : c == 3 ? ThreePhaseResult.Phases[r] : "—" }; Add(details, cells[r, c], Columns[c], 30 + r * 24, Columns[c + 1] - Columns[c] - 4, 23); }
            Add(details, extra, 14, 106, 836, 22); Add(details, note, 14, 127, 836, 22); tiles[0].Tone = Tone.Warning; tiles[1].Tone = Tone.Success;
            vectors = new Card(); waves = new Card(); vectors.Controls.Add(vector); waves.Controls.Add(wave); Controls.AddRange(new Control[] { details, vectors, waves }); Arrange(); RefreshTexts();
        }
        private void Arrange()
        {
            if (waves == null) return; float s = DeviceDpi / 96f; int gap = (int)(10 * s), top = details.Bottom + gap, left = values.Left, high = Math.Max(1, Height - top), wide = Math.Min(high + (int)(20 * s), (Width - left) * 2 / 5), pad = (int)(6 * s); // the circle grows with the window
            vectors.SetBounds(left, top, wide, high); vector.SetBounds(pad, pad, wide - 2 * pad, Math.Max(1, high - 2 * pad)); waves.SetBounds(left + wide + gap, top, Width - left - wide - gap, high); wave.SetBounds(pad, pad, Math.Max(1, waves.Width - 2 * pad), Math.Max(1, high - 2 * pad));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        public override bool HasResult { get { return last != null; } }
        internal override PowerResult Latest { get { return last.First; } }
        protected override Action Analyze(Wave[] waves, string mode) { ThreePhaseResult r = ThreePhaseResult.Analyze(waves); Stamp(r.First, mode); return () => { last = r; ShowResult(); }; }
        internal override SavedMeasurement Pack() { SavedMeasurement m = new SavedMeasurement { Kind = SavedMeasurement.ThreePhase }; m.Parts.Add(SavedMeasurement.Part.Of(0, last.First, last.First.Voltage, last.First.Current, last.Second.Voltage, last.Second.Current)); return m; }
        internal override Action Open(SavedMeasurement m) { ThreePhaseResult r = ThreePhaseResult.Analyze(m.Parts[0].Waves); m.Parts[0].Mark(r.First); return () => { last = r; ShowOpened(); }; }
        internal override Report MakeReport()
        {
            Report p = new Report { Title = Title, Origin = last.First, Vectors = last, TileNames = new[] { "P", "S", "Q", "PF", "Cos φ", "Frekans", "Faz Sırası" }, Tiles = tiles.Select(t => t.Text).ToArray(), Heads = Heads, Widths = new[] { 0.7f, 1, 1, 0.7f, 1, 1, 1 }, Extra = extra.Text, Notes = Notes(last) }; for (int k = 0; k < 3; k++) p.Rows.Add(Enumerable.Range(0, Heads.Length).Select(c => cells[k, c].Text).ToArray());
            p.Plots.Add(new Report.Plot { Title = I18n.T("Dalga Şekli"), Result = last.First, Phases = last, From = wave.From, Count = wave.Count, Tops = wave.Tops }); return p;
        }
        protected override void Clear() { last = null; }
        protected override void ShowResult()
        {
            ThreePhaseResult r = last; bool none = r == null; if (wave.Phases != r) wave.Phases = r; vector.Result = r; wave.Demo = source.Demo; wave.Message = WaitText; wave.Info = none ? "" : (r.First.Opened ? r.First.Taken.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) + "  ·  " : "") + r.First.Mode + "  ·  " + r.First.Points.ToString("N0", I18n.Culture) + " " + I18n.T("nokta"); wave.Invalidate();
            string[] text = none ? new[] { "—", "—", "—", "—", "—", "—", "—" } : new[] { Units.Four(r.P, "W"), Units.Four(r.S, "VA"), Double.IsNaN(r.Q) ? "—" : Units.Four(r.Q, "var"), Plain(r.PF, "0.000"), Plain(r.CosPhi, "0.000"), r.First.Alternating ? Units.Four(r.First.Frequency, "Hz") : "DC", Double.IsNaN(r.UnbalanceV) ? "—" : r.Reversed ? "R-T-S" : "R-S-T" }; for (int k = 0; k < text.Length; k++) tiles[k].Text = text[k];
            for (int k = 0; k < 3; k++) { string[] row = none ? new[] { "—", "—", "—", "—" } : new[] { Units.Four(r.V[k], "V"), Percent(r.ThdV[k], "0.00"), Units.Four(r.I[k], "A"), Percent(r.ThdI[k], "0.00") }; cells[k, 1].Text = row[0]; cells[k, 2].Text = row[1]; cells[k, 4].Text = row[2]; cells[k, 5].Text = row[3]; cells[k, 6].Text = none || Double.IsNaN(r.Phi[k]) ? "—" : r.Phi[k].ToString("0.0", I18n.Culture) + "°"; }
            extra.Text = none ? I18n.T("İki wattmetre: nötr bağlı değilken geçerlidir. Gerilim probları T fazını ortak alır.") : "W1  " + Units.Four(r.First.P, "W") + "   ·   W2  " + Units.Four(r.Second.P, "W") + "   ·   " + I18n.T("Gerilim Dengesizliği") + "  " + Percent(r.UnbalanceV) + "   ·   " + I18n.T("Akım Dengesizliği") + "  " + Percent(r.UnbalanceI); note.Text = none ? "" : String.Join("   ·   ", Notes(r));
        }
        private static List<string> Notes(ThreePhaseResult r)
        {
            List<string> list = PowerPage.Warnings(r.First, false); foreach (string text in PowerPage.Warnings(r.Second, false)) if (!list.Contains(text)) list.Add(text); if (!r.Vectors) list.Add(I18n.T("AC gerilim ve akım gerekir."));
            if (r.P < -0.02 * r.S) list.Add(I18n.T("Toplam güç negatif, akım yönlerini kontrol edin")); if (r.UnbalanceV > 10) list.Add(I18n.T("Gerilimler çok dengesiz, prob bağlantısını kontrol edin")); if (r.UnbalanceI > 30) list.Add(I18n.T("Akımlar çok dengesiz, prob yönlerini kontrol edin")); return list;
        }
        protected override IEnumerable<object[]> Table()
        {
            ThreePhaseResult r = last; Func<string, double, string, object[]> line = (name, value, unit) => new object[] { name, value, unit };
            yield return line("P", r.P, "W"); yield return line("W1", r.First.P, "W"); yield return line("W2", r.Second.P, "W"); yield return line("S", r.S, "VA"); yield return line("Q", r.Q, "var"); yield return line("PF", r.PF, ""); yield return line("Cos φ", r.CosPhi, ""); yield return line(I18n.T("Frekans"), r.First.Frequency, "Hz"); yield return new object[] { I18n.T("Faz Sırası"), tiles[6].Text }; yield return line(I18n.T("Gerilim Dengesizliği"), r.UnbalanceV, "%"); yield return line(I18n.T("Akım Dengesizliği"), r.UnbalanceI, "%"); yield return new object[0];
            yield return new object[] { true, I18n.T("Hat"), "V RMS (V)", "V THD (%)", I18n.T("Faz"), "I RMS (A)", "I THD (%)", I18n.T("Faz Açısı φ") + " (°)" }; for (int k = 0; k < 3; k++) yield return new object[] { ThreePhaseResult.Lines[k], r.V[k], r.ThdV[k], ThreePhaseResult.Phases[k], r.I[k], r.ThdI[k], r.Phi[k] };
        }
    }

    /// <summary>Basic waves of three phase voltages (against the star point) and three currents. R points right; phases that come later turn clockwise.</summary>
    public sealed class PhaseVectors : Control
    {
        private ThreePhaseResult result;
        public ThreePhaseResult Result { get { return result; } set { if (result == value) return; result = value; Invalidate(); } }
        public PhaseVectors() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); float radius = Math.Min(Width / 2f - 24 * s, (Height - 26 * s) / 2 - 16 * s); PointF c = new PointF(Width / 2f, radius + 16 * s); if (radius < 20) return; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(UiTheme.Grid)) { g.DrawEllipse(pen, c.X - radius, c.Y - radius, 2 * radius, 2 * radius); g.DrawEllipse(pen, c.X - radius / 2, c.Y - radius / 2, radius, radius); g.DrawLine(pen, c.X - radius, c.Y, c.X + radius, c.Y); g.DrawLine(pen, c.X, c.Y - radius, c.X, c.Y + radius); }
            if (result == null || !result.Vectors) return; double mostV = 0, mostI = 0; for (int k = 0; k < 3; k++) { mostV = Math.Max(mostV, result.Star[k].Size); mostI = Math.Max(mostI, result.Current[k].Size); }
            for (int k = 0; k < 3; k++)
            {
                Draw(g, c, (float)(radius * result.Star[k].Size / mostV), radius, -result.Star[k].Before(result.Star[0]), "V " + ThreePhaseResult.Phases[k], UiTheme.Phase(k), 0, s);
                Draw(g, c, (float)(radius * 0.68 * result.Current[k].Size / mostI), radius, -result.Current[k].Before(result.Star[0]), "I " + ThreePhaseResult.Phases[k], UiTheme.Phase(k), 1, s);
            }
            string text = "φ = " + result.Angle.ToString("0.0", I18n.Culture) + "°" + (Math.Abs(result.Angle) < 1 ? "" : "  ·  " + I18n.T(result.Angle > 0 ? "Endüktif" : "Kapasitif")); using (Font bold = new Font("Segoe UI", 9.5f, FontStyle.Bold)) TextRenderer.DrawText(g, text, bold, new Rectangle(0, (int)(Height - 22 * s), Width, (int)(22 * s)), UiTheme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
        private void Draw(Graphics g, PointF c, float length, float radius, double degrees, string name, Color color, int kind, float s)
        {
            if (length < 0.04f * radius) return; VectorView.Arrow(g, c, Math.Max(length, 14 * s), (float)degrees, color, s); double a = degrees * Math.PI / 180; float at = length + 13 * s; Size size = TextRenderer.MeasureText(name, Font, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, name, Font, new Point((int)(c.X + at * Math.Cos(a) - size.Width / 2f), (int)(c.Y + at * Math.Sin(a) - size.Height / 2f)), kind == 0 ? color : UiTheme.Ink, TextFormatFlags.NoPadding);
        }
    }
}