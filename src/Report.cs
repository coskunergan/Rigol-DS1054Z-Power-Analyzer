using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;

namespace RigolPower
{
    /// <summary>One measurement as a PDF. The pages of the program fill it with the texts they show, so report and screen cannot differ.</summary>
    public sealed class Report
    {
        /// <summary>Waveforms of one record; From and Count are samples, Count 0 is the picture of the scope.</summary>
        public sealed class Plot { public string Title = ""; public PowerResult Result; public ThreePhaseResult Phases; public double From, Count; public bool Active = true, Apparent = true, Half; public double[] Tops; /* chosen full scales as in WaveView, or null */ }
        public string Title; public PowerResult Origin; public string[] TileNames, Tiles;
        public string[] Heads; public float[] Widths; public readonly List<string[]> Rows = new List<string[]>(); public List<string> Notes = new List<string>(); public string Extra = "";
        public ThreePhaseResult Vectors; public bool Vector; public readonly List<Plot> Plots = new List<Plot>();
        public HarmonicData Harmonics; public bool Logarithmic; public string HarmonicTitle = "", HarmonicNotes = ""; public string[] HarmonicTileNames, HarmonicTiles;
        public SpectrumPlot Spectrum; public string SpectrumTitle = "";

        // The light colours of the program, whatever theme is on: this is for paper.
        private static readonly Color Ink = Color.FromArgb(15, 27, 42), Muted = Color.FromArgb(63, 78, 99), Grid = Color.FromArgb(211, 219, 229), Pale = Color.FromArgb(243, 245, 249), Orange = Color.FromArgb(135, 59, 0), Red = Color.FromArgb(173, 28, 28), Green = Color.FromArgb(8, 92, 58), Blue = Color.FromArgb(11, 79, 176);
        private const float Left = 40, Right = PdfFile.Width - 40, Foot = PdfFile.Height - 46;
        private PdfFile pdf; private float y;

        /// <summary>Runs on a worker thread.</summary>
        public void Save(string file)
        {
            pdf = new PdfFile(); NewPage(); PowerResult o = Origin; string model = o.Device.Split(new[] { "  " }, StringSplitOptions.None)[0]; float side = Vector || Vectors != null ? 150 : 0, start = y;
            string[][] facts = { new[] { "Cihaz", o.Device }, new[] { "Tarih", o.Taken.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) }, new[] { "Mod", o.Mode }, new[] { "Time/Div", Units.Format(o.Screen / 10, "s") }, new[] { "Örnekleme", Units.Format(1 / o.Interval, "Sa/s") }, new[] { "Nokta", o.Points.ToString("N0", I18n.Culture) } };
            foreach (string[] fact in facts) { pdf.Text(I18n.T(fact[0]), Left, y, 9.5f, Muted); pdf.Text(fact[1], Left + 90, y, 9.5f, Ink, true); y += 17; }
            if (side > 0) { Arrows(new RectangleF(Right - side, start - 6, side, 134)); y = Math.Max(y, start + 132); }
            y += 4; TileRow(TileNames, Tiles); Table(); if (Extra.Length > 0) Paragraph(Extra, Muted); foreach (string note in Notes) Paragraph("•  " + note, Orange); y += 4;
            for (int k = 0; k < Plots.Count; k++)
            {
                Plot p = Plots[k]; if (!p.Half) { float high = p.Phases != null || p.Result.PowerTrace != null ? 290 : 200; Need(high + 24); Heading(p.Title); Draw(p, new RectangleF(Left, y, Right - Left, high)); y += high + 10; }
                else { Need(190); Plot other = Plots[++k]; float wide = (Right - Left - 14) / 2; pdf.Text(p.Title, Left, y, 11, Ink, true); pdf.Text(other.Title, Left + wide + 14, y, 11, Ink, true); y += 18; Draw(p, new RectangleF(Left, y, wide, 160)); Draw(other, new RectangleF(Left + wide + 14, y, wide, 160)); y += 172; }
            }
            if (Spectrum != null) { Need(270); y += 10; Heading(SpectrumTitle); y += 14; Lines(new RectangleF(Left + 38, y, Right - Left - 48, 200)); y += 224; }
            if (Harmonics != null && Harmonics.Ready) HarmonicPages();
            for (int k = 0; k < pdf.Pages; k++) { pdf.Select(k); pdf.Line(Left, Foot + 8, Right, Foot + 8, Grid, 0.7f); pdf.Text(MainForm.ProgramTitle(model), Left, Foot + 13, 8, Muted); pdf.Text(I18n.T("Sayfa") + " " + (k + 1) + " / " + pdf.Pages, Right, Foot + 13, 8, Muted, false, 2); }
            pdf.Save(file, Title);
        }
        private void NewPage()
        {
            pdf.NewPage(); pdf.Text(Title, Left, 34, 17, Ink, true); if (Origin.Demo) pdf.Text(I18n.T("DEMO: gerçek ölçüm değildir"), Right, 40, 11, Red, true, 2); pdf.Line(Left, 62, Right, 62, Blue, 1.5f); y = 76;
        }
        private void Need(float height) { if (y + height > Foot) NewPage(); }
        private void Heading(string text) { pdf.Text(text, Left, y, 12, Ink, true); y += 20; }
        private void Paragraph(string text, Color color) { foreach (string line in pdf.Wrap(text, Right - Left, 9)) { Need(14); pdf.Text(line, Left, y, 9, color); y += 13; } }
        private void TileRow(string[] names, string[] values)
        {
            const int Across = 4; float wide = (Right - Left) / Across; for (int k = 0; k < names.Length; k++) { if (k % Across == 0) { Need(42); pdf.Fill(new RectangleF(Left, y, Right - Left, 36), Pale); } float x = Left + 8 + k % Across * wide; pdf.Text(I18n.T(names[k]), x, y + 4, 8, Muted); pdf.Text(values[k], x, y + 15, 12.5f, values[k] == I18n.T("KALDI") ? Red : values[k] == I18n.T("GEÇTİ") ? Green : Ink, true); if (k % Across == Across - 1 || k == names.Length - 1) y += 40; } y += 4;
        }
        private void Table()
        {
            if (Heads == null) return; float unit = (Right - Left) / Widths.Sum(); Need(20 + 16 * Rows.Count); Action<string[], float, Color, bool> row = (cells, size, color, strong) => { float x = Left + 8; for (int c = 0; c < cells.Length; c++) { pdf.Text(cells[c], x, y, size, color, strong && c == 0); x += Widths[c] * unit; } };
            row(Heads.Select(h => I18n.T(h)).ToArray(), 8.5f, Muted, false); y += 14; pdf.Line(Left, y, Right, y, Grid, 0.7f); y += 3; foreach (string[] cells in Rows) { row(cells, 9.5f, Ink, true); y += 16; } y += 4;
        }

        // ----- drawings -----
        private sealed class Curve { public Trace Trace; public double Low, High, Full; public Color Color; public string Unit; public int Axis; public bool Dashed; public float Width = 0.9f; } // axis: 0 none, 1 left, 2 right
        private static double[] Limits(Trace t) { return new[] { Math.Min(0, t.Low.Min()), Math.Max(0, (double)t.High.Max()) }; }
        private void Draw(Plot p, RectangleF area)
        {
            PowerResult r = p.Result; double count = p.Count > 0 ? p.Count : Math.Min(r.Points, r.Screen / r.Interval), from = p.Count > 0 ? p.From : (r.Points - count) / 2; bool pair = p.Phases == null && r.Voltage != null && r.Current != null; RectangleF inner = RectangleF.FromLTRB(area.Left + 38, area.Top + 4, area.Right - (pair ? 38 : 4), area.Bottom - 14); int columns = (int)(inner.Width * 2);
            Func<Func<int, double>, Trace> slice = f => PowerMath.Slice(f, r.Points, from, count, columns); List<Curve> above = new List<Curve>(), below = new List<Curve>(); bool two = false, lowerTwo = true; Func<int, double> full = a => p.Tops == null ? 0 : p.Tops[a];
            if (p.Phases != null)
            {
                two = true; for (int k = 0; k < 6; k++) { double most = k < 3 ? p.Phases.TopV : p.Phases.TopI; (k < 3 ? above : below).Add(new Curve { Trace = slice(p.Phases.At(k)), Low = -most, High = most, Full = full(k < 3 ? 0 : 1), Color = UiTheme.Phase(k % 3, false), Unit = k < 3 ? "V" : "A", Axis = k % 3 == 0 ? 1 : 0 }); }
            }
            else
            {
                Wave v = r.Voltage == null ? null : r.Voltage.Wave, i = r.Current == null ? null : r.Current.Wave; Action<Wave, Trace, string, int> add = (w, whole, unit, axis) => { double[] l = Limits(whole); above.Add(new Curve { Trace = slice(k => w[k]), Low = l[0], High = l[1], Full = full(unit == "V" ? 0 : 1), Color = UiTheme.Channel(w.Channel, false), Unit = unit, Axis = axis }); two |= l[0] < -0.03 * l[1]; };
                if (v != null) add(v, r.VoltageTrace, "V", 1); if (i != null) add(i, r.CurrentTrace, "A", v == null ? 1 : 2);
                if (pair)
                {
                    double[] l = { 0, 0 }; foreach (Trace t in new[] { p.Active ? r.PowerTrace : null, p.Apparent ? r.ApparentTrace : null }) if (t != null) { double[] one = Limits(t); l[0] = Math.Min(l[0], one[0]); l[1] = Math.Max(l[1], one[1]); } lowerTwo = l[0] < -0.03 * l[1];
                    if (p.Active) { below.Add(new Curve { Trace = slice(k => v[k] * i[k]), Low = l[0], High = l[1], Full = full(2), Color = Orange, Unit = "W", Axis = 1 }); below.Add(new Curve { Trace = Flat(r.P), Low = l[0], High = l[1], Full = full(2), Color = Ink, Dashed = true, Unit = "W", Width = 0.7f }); }
                    if (p.Apparent) { float[] s = r.ApparentTrace.Low; int a = Math.Max(0, (int)(from / r.Points * s.Length)), n = Math.Max(1, Math.Min(s.Length - a, (int)Math.Ceiling(count / r.Points * s.Length))); float[] part = s.Skip(a).Take(n).ToArray(); Trace q = n < 2 ? Flat(part[0]) : new Trace { Low = part, High = part, X = Enumerable.Range(0, n).Select(k => k / (n - 1f)).ToArray() }; below.Add(new Curve { Trace = q, Low = l[0], High = l[1], Full = full(3), Color = Green, Unit = "VA", Axis = p.Active ? 2 : 1, Width = 1.3f }); }
                }
            }
            float middle = below.Count == 0 ? inner.Bottom : inner.Top + inner.Height * (p.Phases != null ? 0.5f : 0.6f); Chart(RectangleF.FromLTRB(inner.Left, inner.Top, inner.Right, below.Count == 0 ? middle : middle - 5), above, two); if (below.Count > 0) Chart(RectangleF.FromLTRB(inner.Left, middle + 5, inner.Right, inner.Bottom), below, lowerTwo);
            pdf.Text(from < 0.5 ? "0" : Units.Four(from * r.Interval, "s"), inner.Left, inner.Bottom + 2, 7, Muted); pdf.Text(Units.Four((from + count) * r.Interval, "s"), inner.Right, inner.Bottom + 2, 7, Muted, false, 2); pdf.Text(Units.Format(count * r.Interval / 10, "s") + "/div", inner.Left + inner.Width / 2, inner.Bottom + 2, 7, Muted, false, 1);
        }
        private static Trace Flat(double value) { float[] y = { (float)value, (float)value }; return new Trace { Low = y, High = y, X = new[] { 0f, 1f } }; }
        private void Chart(RectangleF r, List<Curve> curves, bool twoSided)
        {
            for (int k = 0; k <= 10; k++) pdf.Line(r.Left + r.Width * k / 10, r.Top, r.Left + r.Width * k / 10, r.Bottom, Grid, 0.5f); for (int k = 0; k <= 4; k++) pdf.Line(r.Left, r.Top + r.Height * k / 4, r.Right, r.Top + r.Height * k / 4, Grid, 0.5f);
            if (Origin.Demo) pdf.Text("DEMO", r.Left + r.Width / 2, r.Top + r.Height / 2 - 26, 44, Color.FromArgb(250, 228, 205), true, 1);
            foreach (Curve c in curves)
            {
                double top, bottom; WaveView.Range(twoSided, c.Low, c.High, c.Full, out top, out bottom); Func<double, float> at = v => r.Bottom - (float)((v - bottom) / (top - bottom)) * r.Height; int n = c.Trace.Low.Length; List<PointF> points = new List<PointF>();
                for (int k = 0; k < n; k++) { float x = r.Left + (c.Trace.X != null ? c.Trace.X[k] : (k + 0.5f) / n) * r.Width; if (c.Trace.X != null) { points.Add(new PointF(x, at(c.Trace.Low[k]))); continue; } float a = at(c.Trace.Low[k]), b = at(c.Trace.High[k]); points.Add(new PointF(x, k % 2 == 0 ? a : b)); points.Add(new PointF(x, k % 2 == 0 ? b : a)); }
                pdf.Clip(RectangleF.Inflate(r, 1, 1)); pdf.Lines(points, c.Color, c.Width, c.Dashed); pdf.EndClip();
                if (c.Axis > 0) foreach (double v in new[] { top, (top + bottom) / 2, bottom }) pdf.Text(WaveView.AxisText(v, c.Unit), c.Axis == 1 ? r.Left - 3 : r.Right + 3, Math.Min(r.Bottom - 7, Math.Max(r.Top - 3, at(v) - 5)), 7, Vectors == null ? c.Color : Muted, false, c.Axis == 1 ? 2 : 0);
            }
        }
        private void Arrow(PointF c, float length, double degrees, Color color, string name, float aside = 0)
        {
            float cos = (float)Math.Cos(degrees * Math.PI / 180), sin = (float)Math.Sin(degrees * Math.PI / 180); Func<float, float, PointF> at = (along, across) => new PointF(c.X + along * cos - across * sin, c.Y + along * sin + across * cos); if (length < 9) return;
            pdf.Lines(new[] { c, at(length - 6, 0) }, color, 1.6f); pdf.Fill(new[] { at(length, 0), at(length - 8, -3.2f), at(length - 8, 3.2f) }, color); PointF label = at(aside > 0 ? length - 4 : length + 8, aside); pdf.Text(name, label.X, label.Y - 5, 7.5f, color, true, 1);
        }
        private void Arrows(RectangleF r)
        {
            float radius = r.Height / 2 - 20; PointF c = new PointF(r.Left + r.Width / 2, r.Top + radius + 10); pdf.Circle(c, radius, Grid, 0.7f); pdf.Circle(c, radius / 2, Grid, 0.7f); pdf.Line(c.X - radius, c.Y, c.X + radius, c.Y, Grid, 0.7f); pdf.Line(c.X, c.Y - radius, c.X, c.Y + radius, Grid, 0.7f); double angle = Double.NaN;
            if (Vectors != null && Vectors.Vectors)
            {
                double v = Vectors.Star.Max(x => x.Size), i = Vectors.Current.Max(x => x.Size); angle = Vectors.Angle; for (int k = 0; k < 3; k++) { Arrow(c, (float)(radius * 0.95 * Vectors.Star[k].Size / v), -Vectors.Star[k].Before(Vectors.Star[0]), UiTheme.Phase(k, false), "V " + ThreePhaseResult.Phases[k]); Arrow(c, (float)(radius * 0.6 * Vectors.Current[k].Size / i), -Vectors.Current[k].Before(Vectors.Star[0]), UiTheme.Phase(k, false), "I " + ThreePhaseResult.Phases[k]); }
            }
            else if (Vectors == null && !Double.IsNaN(Origin.Phi)) { angle = Origin.Phi; Arrow(c, radius * 0.95f, 0, UiTheme.Channel(Origin.Voltage.Wave.Channel, false), "V"); Arrow(c, radius * 0.65f, angle, UiTheme.Channel(Origin.Current.Wave.Channel, false), "I", 9); /* beside its arrow, the voltage may lie on the same line */ }
            pdf.Text(Double.IsNaN(angle) ? "φ = —" : "φ = " + angle.ToString("0.0", I18n.Culture) + "°" + (Math.Abs(angle) < 1 ? "" : "  ·  " + I18n.T(angle > 0 ? "Endüktif" : "Kapasitif")), c.X, r.Bottom - 14, 9, Ink, true, 1);
        }

        private void Lines(RectangleF r)
        {
            SpectrumPlot p = Spectrum; pdf.Text(p.Unit, r.Left - 3, r.Top - 14, 7, p.PaperColor, true, 2);
            foreach (KeyValuePair<double, string> t in p.Up) { float at = r.Bottom - (float)((t.Key - p.Bottom) / (p.Top - p.Bottom)) * r.Height; pdf.Line(r.Left, at, r.Right, at, Grid, 0.5f); pdf.Text(t.Value, r.Left - 3, at - 5, 7, Muted, false, 2); }
            foreach (KeyValuePair<double, string> t in p.Across) { float at = p.X(t.Key, r); pdf.Line(at, r.Top, at, r.Bottom, Grid, 0.5f); pdf.Text(t.Value, at, r.Bottom + 3, 7, Muted, false, 1); }
            if (Origin.Demo) pdf.Text("DEMO", r.Left + r.Width / 2, r.Top + r.Height / 2 - 26, 44, Color.FromArgb(250, 228, 205), true, 1); pdf.Clip(RectangleF.Inflate(r, 1, 1)); pdf.Lines(SpectrumView.Points(p, r), p.PaperColor, 0.8f); foreach (List<double[]> o in p.Over) pdf.Lines(o.Select(d => p.At(d[0], d[2], r)).ToArray(), Color.FromArgb(240, 165, 165), 3); foreach (SpectrumPlot.Line l in p.Lines) pdf.Lines(l.Points.Select(d => p.At(d.Key, d.Value, r)).ToArray(), l.Paper, l.Width * 0.6f, l.Dashed); foreach (SpectrumPlot.Line l in p.Lines.Where(l => l.Name != null && l.Points.Count > 0 && l.Points[l.Points.Count - 1].Key <= p.To * 1.001)) { PointF end = p.At(l.Points[l.Points.Count - 1].Key, l.Points[l.Points.Count - 1].Value, r); pdf.Text(l.Name, r.Right - 3, end.Y - 11, 7, l.Paper, true, 2); } pdf.EndClip(); List<RectangleF> used = new List<RectangleF>();
            foreach (SpectrumPlot.Mark m in p.Marks)
            {
                float at = p.X(m.Frequency, r), high = r.Bottom - (float)Math.Max(0, Math.Min(1, (m.Level - p.Bottom) / (p.Top - p.Bottom))) * r.Height, wide = pdf.Measure(m.Text, 7); RectangleF place = new RectangleF(at - wide / 2, high - 10, wide, 8); if (place.Left < r.Left || place.Right > r.Right + 10 || used.Any(o => o.IntersectsWith(place))) continue; used.Add(RectangleF.Inflate(place, 2, 0)); pdf.Text(m.Text, at, place.Top, 7, m.Failed ? Red : Orange, false, 1);
            }
        }

        // ----- harmonics -----
        private void HarmonicPages()
        {
            HarmonicData d = Harmonics; NewPage(); Heading(I18n.T("Harmonikler") + "   " + HarmonicTitle); TileRow(HarmonicTileNames, HarmonicTiles); if (HarmonicNotes.Length > 0) Paragraph(HarmonicNotes, Orange); y += 4; Bars(new RectangleF(Left + 38, y + 10, Right - Left - 38, 150)); y += 184;
            string[] heads = { "Sıra", "Frekans", "RMS", "%", "Açı", "Sınır", "Sonuç" }; float[] ends = { 22, 68, 112, 146, 184, 226, 252 }; float block = (Right - Left) / 2, row = 12.5f; int done = 0;
            while (done < d.Count)
            {
                Need(80); int fit = (int)((Foot - y - 18) / row), rows = Math.Min(fit, (d.Count - done + 1) / 2);
                for (int b = 0; b < 2; b++)
                {
                    float x = Left + b * block; if (done + b * rows >= d.Count) break; for (int c = 0; c < heads.Length; c++) pdf.Text(I18n.T(heads[c]), x + ends[c], y, 7.5f, Muted, false, 2); pdf.Line(x, y + 12, x + ends[6], y + 12, Grid, 0.7f);
                    for (int k = 0; k < rows && done + b * rows + k < d.Count; k++)
                    {
                        int n = done + b * rows + k + 1; double rms = d.Signal.Harmonics[n - 1]; LimitState state = d.Check.States[n - 1]; bool failed = state == LimitState.Fail; float at = y + 14 + k * row; if (k % 2 == 1) pdf.Fill(new RectangleF(x, at, ends[6], row), Pale);
                        string[] text = { n.ToString(), Units.Four(n * d.Result.Frequency, "Hz"), Units.Four(rms, d.Unit), (rms / d.Signal.Fundamental * 100).ToString("0.00", I18n.Culture), d.AngleText(n), d.Text(d.Check.Limits[n - 1]) }; for (int c = 0; c < text.Length; c++) pdf.Text(text[c], x + ends[c], at + 1, 8, failed ? Red : c == 1 || c >= 4 ? Muted : Ink, c == 0 || failed, 2);
                        if (state != LimitState.None) pdf.Text(state == LimitState.Ignored ? "—" : failed ? I18n.T("KALDI") : I18n.T("GEÇTİ"), x + ends[6], at + 1.5f, 6.5f, failed ? Red : state == LimitState.Ignored ? Muted : Green, true, 2);
                    }
                }
                done += 2 * rows; y += 18 + rows * row; if (done < d.Count) NewPage();
            }
        }
        private void Bars(RectangleF r)
        {
            HarmonicData d = Harmonics; int count = d.Count; double[] value = Enumerable.Range(0, count).Select(k => d.Shown(d.Signal.Harmonics[k])).ToArray(), limit = Enumerable.Range(0, count).Select(k => d.Shown(d.Check.Limits[k])).ToArray(); double floor = value[0] * 1e-3, top; Func<double, float> at; List<double> ticks = new List<double>();
            if (Logarithmic) { double up = Math.Pow(10, Math.Ceiling(Math.Log10(value[0]) - 1e-9)), down = Math.Pow(10, Math.Floor(Math.Log10(floor) + 1e-9)); top = up; at = v => r.Bottom - (float)Math.Max(0, Math.Min(1, Math.Log10(Math.Max(v, down) / down) / Math.Log10(up / down))) * r.Height; for (double t = down; t <= up * 1.001; t *= 10) ticks.Add(t); }
            else { double most = value.Skip(1).DefaultIfEmpty(0).Max(), limits = limit.Where(v => !Double.IsNaN(v)).DefaultIfEmpty(0).Max(); if (limits < 4 * most) most = Math.Max(most, limits); top = WaveView.Nice(Math.Max(most * 1.02, floor)); at = v => r.Bottom - (float)Math.Max(0, Math.Min(1, v / top)) * r.Height; for (int k = 0; k <= 4; k++) ticks.Add(top * k / 4); }
            foreach (double t in ticks) { pdf.Line(r.Left, at(t), r.Right, at(t), Grid, 0.5f); pdf.Text(t == 0 ? "0" : d.Percent ? "% " + t.ToString("0.##", I18n.Culture) : Units.Format(t, d.Unit), r.Left - 3, at(t) - 5, 7, Muted, false, 2); }
            if (Origin.Demo) pdf.Text("DEMO", r.Left + r.Width / 2, r.Top + r.Height / 2 - 26, 44, Color.FromArgb(250, 228, 205), true, 1); float wide = r.Width / count, bar = Math.Max(0.8f, Math.Min(18, wide * 0.62f)); int step = new[] { 1, 2, 5, 10, 20 }.First(n => n == 20 || n * wide >= 14); Color color = UiTheme.Channel(d.Signal.Wave.Channel, false);
            for (int k = 0; k < count; k++)
            {
                float x = r.Left + (k + 0.5f) * wide, high = at(value[k]); if (r.Bottom - high > 0.2f) pdf.Fill(new RectangleF(x - bar / 2, high, bar, r.Bottom - high), d.Check.States[k] == LimitState.Fail ? Red : k == 0 ? Color.FromArgb((color.R + 255) / 2, (color.G + 255) / 2, (color.B + 255) / 2) : color);
                if (!Double.IsNaN(limit[k]) && limit[k] <= top) pdf.Line(x - wide * 0.4f, at(limit[k]), x + wide * 0.4f, at(limit[k]), Orange, 1.3f); if (k == 0 || (k + 1) % step == 0) pdf.Text((k + 1).ToString(), x, r.Bottom + 3, 7, Muted, false, 1);
            }
            if (value[0] > top) pdf.Text(d.Text(d.Signal.Fundamental) + "  ↑", r.Left + wide / 2 - bar / 2, r.Top - 11, 7.5f, color, true);
        }
    }
}
