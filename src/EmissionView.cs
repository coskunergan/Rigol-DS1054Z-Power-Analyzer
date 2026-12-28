using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// The emission like on an EMI receiver: logarithmic frequency, dBµV, both detectors with their limits as named
    /// lines in the same colour, what is above a limit underlaid in red. A wide window has room for a list of the worst places. The wheel zooms, dragging moves, a double click shows everything.
    /// </summary>
    public sealed class EmissionView : Control
    {
        private Emission emission; private RectangleF area; private double from = Detected.Middle, to = Detected.Highest, top = Double.NaN, bottom; private int standard, drag = -1, at = -1; private double grabbedFrom, grabbedTo; private Point pointer = new Point(-1, -1);
        public string Message = ""; public bool Demo; public int Channel = 1;
        public event EventHandler RangeChanged;
        public EmissionView() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }
        /// <summary>Another standard shows its whole range; a new record keeps the visible part.</summary>
        public int Standard { get { return standard; } set { if (standard == value) return; standard = value; ShowAll(); } }
        public Emission Emission { get { return emission; } set { if (emission == value) return; emission = value; at = -1; Invalidate(); } }

        // ----- range -----
        public double From { get { return from; } }
        public double To { get { return to; } }
        private double Least { get { return Emission.From(standard); } }
        public bool Full { get { return from <= Least * 1.000001 && to >= Detected.Highest * 0.999999; } }
        public void ShowAll() { top = Double.NaN; at = -1; from = Least; to = Detected.Highest; Changed(); }
        public void ResetLevel() { top = Double.NaN; Invalidate(); }
        /// <summary>Keeps the ratio of both ends when the range has to be moved inside.</summary>
        public void Show(double start, double stop)
        {
            double ratio = Math.Max(1.05, Math.Min(Detected.Highest / Least, stop / Math.Max(1, start))); from = Math.Max(Least, Math.Min(Detected.Highest / ratio, start)); to = from * ratio; Changed();
        }
        public void SetStart(double f) { f = Math.Max(Least, Math.Min(Detected.Highest / 1.05, f)); Show(f, Math.Max(to, f * 1.05)); }
        public void SetStop(double f) { f = Math.Max(Least * 1.05, Math.Min(Detected.Highest, f)); Show(Math.Min(from, f / 1.05), f); }
        private void Changed() { Invalidate(); EventHandler handler = RangeChanged; if (handler != null) handler(this, EventArgs.Empty); }
        /// <summary>Goes through the worst places by frequency.</summary>
        public void Visit(bool forward)
        {
            if (emission == null || emission.Points.Count == 0) return; int[] tour = emission.Points.OrderBy(k => k).ToArray(); int n = Array.IndexOf(tour, at); n = n < 0 ? (forward ? 0 : tour.Length - 1) : (n + (forward ? 1 : tour.Length - 1)) % tour.Length;
            at = tour[n]; double f = emission.Frequency[at], ratio = Math.Min(Math.Sqrt(to / from), 1.6); Show(f / ratio, f * ratio);
        }

        // ----- mouse -----
        private double Part(int x) { return Math.Max(0, Math.Min(1, (x - area.Left) / Math.Max(1, area.Width))); }
        private bool Inside(Point p) { return area.Contains(p); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e); HandledMouseEventArgs handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true; if (emission == null || !Inside(e.Location)) return; double factor = Math.Pow(1.25, -e.Delta / 120.0);
            if ((ModifierKeys & Keys.Control) != 0) { double high, low; Range(out high, out low); double fixedLevel = high - (high - low) * (e.Y - area.Top) / area.Height, span = Math.Max(10, Math.Min(300, (high - low) * factor)); top = fixedLevel + (fixedLevel - high) * -1 * span / (high - low); bottom = top - span; Invalidate(); return; }
            double part = Part(e.X), wide = Math.Log(to / from), f = from * Math.Exp(wide * part), next = Math.Min(Math.Log(Detected.Highest / Least), wide * factor); Show(f * Math.Exp(-next * part), f * Math.Exp(next * (1 - part)));
        }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left && emission != null && !Full && Inside(e.Location)) { drag = e.X; grabbedFrom = from; grabbedTo = to; } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); pointer = e.Location; Cursor wanted = drag >= 0 ? Cursors.SizeWE : emission != null && Inside(pointer) ? Cursors.Cross : Cursors.Default; if (Cursor != wanted) Cursor = wanted;
            if (drag >= 0) { double turn = Math.Pow(grabbedTo / grabbedFrom, (drag - e.X) / (double)Math.Max(1, area.Width)); Show(grabbedFrom * turn, grabbedTo * turn); } else if (emission != null) Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = -1; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointer = new Point(-1, -1); Invalidate(); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); drag = -1; if (e.Button == MouseButtons.Left) ShowAll(); }

        // ----- drawing -----
        private void Range(out double high, out double low)
        {
            if (!Double.IsNaN(top)) { high = top; low = bottom; return; } double[] limits = Enumerable.Range(0, 2).SelectMany(d => Emission.LimitLine(standard, d)).Select(x => x.Value).ToArray(); high = limits.Max(); low = limits.Min();
            if (emission != null && emission.Ready) { high = Math.Max(high, emission.Values[0].Max()); float[] average = emission.Values[1].OrderBy(x => x).ToArray(); low = Math.Min(low, average[average.Length / 20]); } high = Math.Ceiling((high + 5) / 10) * 10; low = Math.Max(high - 160, Math.Floor((low - 5) / 10) * 10);
        }
        /// <summary>Everything to draw; "across" and "up" are about how many labels have room.</summary>
        internal SpectrumPlot Plot(int columns, int across, int up)
        {
            double high, low; Range(out high, out low); SpectrumPlot p = new SpectrumPlot { Log = true, From = from, To = to, Top = high, Bottom = low, Unit = "dBµV", Color = UiTheme.Channel(Channel), PaperColor = UiTheme.Channel(Channel, false) };
            double each = new[] { 1.0, 2, 5, 10, 20, 50 }.First(x => x == 50 || (high - low) / x <= up); for (double v = Math.Ceiling(low / each - 1e-9) * each; v <= high + 1e-6; v += each) p.Up.Add(new KeyValuePair<double, string>(v, v.ToString("0", I18n.Culture)));
            List<double> ticks = new List<double>(); double wide = Math.Log(to / from); if (to / from < 4) { double step = SpectrumView.Step((to - from) / Math.Max(1, across)); for (double f = Math.Ceiling(from / step - 1e-9) * step; f <= to * 1.000001; f += step) ticks.Add(f); }
            else { int[] digits = Math.Log10(to / from) * 3 <= across ? new[] { 1, 2, 5 } : new[] { 1 }; for (double size = 1e3; size < 1e8; size *= 10) foreach (int d in digits) if (d * size >= from * 0.999999 && d * size <= to * 1.000001) ticks.Add(d * size); if (Full) foreach (double end in new[] { from, to }) { ticks.RemoveAll(t => Math.Abs(Math.Log(t / end)) < 0.062 * wide); ticks.Add(end); } } // the ends of the range matter most, a neighbour without room gives way
            foreach (double f in ticks.OrderBy(f => f)) p.Across.Add(new KeyValuePair<double, string>(f, FftMath.FrequencyText(f, f * 1e-3))); Emission e = emission;
            Color[] screen = { UiTheme.Green, UiTheme.Blue }, paper = { Color.FromArgb(8, 92, 58), Color.FromArgb(11, 79, 176) };
            if (e != null) for (int d = 1; d >= 0; d--)
            {
                // The highest value of every column, so that no narrow line is lost.
                SpectrumPlot.Line line = new SpectrumPlot.Line { Color = screen[d], Paper = paper[d], Width = 1.1f }; List<double[]> run = null; int a = Array.BinarySearch(e.Frequency, from), n = e.Frequency.Length; if (a < 0) a = ~a; a = Math.Max(0, a - 1);
                for (int k = a; k < n && (k == a || e.Frequency[k - 1] <= to);)
                {
                    int column = (int)Math.Floor(Math.Log(e.Frequency[k] / from) / wide * columns), best = k; for (k++; k < n && (int)Math.Floor(Math.Log(e.Frequency[k] / from) / wide * columns) == column; k++) if (e.Values[d][k] > e.Values[d][best]) best = k;
                    double f = e.Frequency[best], level = e.Values[d][best]; line.Points.Add(new KeyValuePair<double, double>(f, level)); if (e.Over[d][best] >= 0) { if (run == null) p.Over.Add(run = new List<double[]>()); run.Add(new[] { f, level - e.Over[d][best], level }); } else run = null;
                }
                p.Lines.Add(line);
            }
            for (int d = 0; d < 2; d++) p.Lines.Add(new SpectrumPlot.Line { Color = screen[d], Paper = paper[d], Width = 2.4f, Name = Emission.Names[standard] + " " + Emission.Detectors[d], Points = Emission.LimitLine(standard, d) });
            if (e != null) foreach (int k in e.Points.OrderByDescending(k => k == at ? Single.MaxValue : e.Score(k)).Where(k => e.Frequency[k] >= from && e.Frequency[k] <= to)) p.Marks.Add(new SpectrumPlot.Mark { Frequency = e.Frequency[k], Level = e.Values[0][k], Failed = e.Score(k) >= 0, Selected = k == at, Text = e.FrequencyText(k) + "  " + Emission.Signed(e.Score(k)) + " dB" });
            return p;
        }
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); using (Graphics g = Graphics.FromImage(picture)) Draw(g); return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); if (emission != null && drag < 0 && Inside(pointer)) Pointed(e.Graphics, DeviceDpi / 96f); }
        private void Draw(Graphics g)
        {
            float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); area = RectangleF.Empty; if (standard == 0) return; bool list = emission != null && emission.Points.Count > 0 && Width >= 1100 * s; float right = Width - (list ? 372 : 14) * s;
            RectangleF r = RectangleF.FromLTRB(48 * s, 22 * s, right, Height - 22 * s); if (r.Width < 40 || r.Height < 30) return; area = r; SpectrumPlot p = Plot((int)(r.Width / 1.5f), (int)Math.Max(2, r.Width / (70 * s)), (int)Math.Max(2, r.Height / (24 * s)));
            using (Font small = new Font("Segoe UI", 8)) using (Pen grid = new Pen(UiTheme.Grid))
            {
                TextRenderer.DrawText(g, p.Unit, small, new Point((int)(4 * s), (int)(2 * s)), UiTheme.Muted); float x = r.Left + 8 * s; string[] names = { "QP", "AV" };
                for (int k = 0; k < 2; k++) { using (Pen pen = new Pen(k == 0 ? UiTheme.Green : UiTheme.Blue, 2 * s)) g.DrawLine(pen, x, 10 * s, x + 20 * s, 10 * s); TextRenderer.DrawText(g, names[k], small, new Point((int)(x + 23 * s), (int)(2 * s)), UiTheme.Muted); x += 34 * s + TextRenderer.MeasureText(names[k], small).Width; }
                foreach (KeyValuePair<double, string> t in p.Up) { float y = p.At(from, t.Key, r).Y; g.DrawLine(grid, r.Left, y, r.Right, y); Size size = TextRenderer.MeasureText(t.Value, small); TextRenderer.DrawText(g, t.Value, small, new Point((int)(r.Left - size.Width - 2 * s), (int)(y - size.Height / 2f)), UiTheme.Muted); }
                foreach (KeyValuePair<double, string> t in p.Across) { float at_ = p.X(t.Key, r); g.DrawLine(grid, at_, r.Top, at_, r.Bottom); Size size = TextRenderer.MeasureText(t.Value, small); TextRenderer.DrawText(g, t.Value, small, new Point((int)Math.Max(0, Math.Min(Width - size.Width, at_ - size.Width / 2f)), (int)(r.Bottom + 3 * s)), UiTheme.Muted); }
                g.DrawRectangle(grid, r.X, r.Y, r.Width, r.Height); GraphicsState state = g.Save(); g.SetClip(RectangleF.Inflate(r, 1, 1)); g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(Color.FromArgb(130, UiTheme.Red), 5 * s) { LineJoin = LineJoin.Round }) foreach (List<double[]> run in p.Over.Where(o => o.Count > 1)) g.DrawLines(pen, run.Select(o => p.At(o[0], o[2], r)).ToArray()); // below the curves, which keep their colours
                foreach (SpectrumPlot.Line line in p.Lines.Where(l => l.Points.Count > 1)) using (Pen pen = new Pen(line.Color, line.Width * s) { LineJoin = LineJoin.Round, DashStyle = line.Dashed ? DashStyle.Dash : DashStyle.Solid }) g.DrawLines(pen, line.Points.Select(d => p.At(d.Key, d.Value, r)).ToArray());
                g.Restore(state); List<Rectangle> used = new List<Rectangle>();
                foreach (SpectrumPlot.Line line in p.Lines.Where(l => l.Name != null && l.Points.Count > 0)) { Size size = TextRenderer.MeasureText(line.Name, small); double end = Emission.LimitAt(standard, line == p.Lines[p.Lines.Count - 1] ? 1 : 0, to * 0.999999); if (Double.IsNaN(end)) continue; float y = p.At(to, end, r).Y; if (y < r.Top || y > r.Bottom) continue; Rectangle place = new Rectangle((int)(r.Right - size.Width - 4 * s), (int)(y - size.Height - 2 * s), size.Width, size.Height); used.Add(place); using (Brush back = new SolidBrush(Color.FromArgb(190, UiTheme.Panel))) g.FillRectangle(back, place); TextRenderer.DrawText(g, line.Name, small, place.Location, line.Color); }
                foreach (SpectrumPlot.Mark m in p.Marks)
                {
                    PointF tip = p.At(m.Frequency, m.Level, r); tip.Y = Math.Max(r.Top + 24 * s, Math.Min(r.Bottom, tip.Y)) - 3 * s; Color color = m.Selected ? UiTheme.Blue : m.Failed ? UiTheme.Red : UiTheme.Muted; Size size = TextRenderer.MeasureText(m.Text, small); Rectangle place = new Rectangle((int)Math.Max(r.Left, Math.Min(r.Right - size.Width, tip.X - size.Width / 2f)), (int)(tip.Y - 8 * s - size.Height), size.Width, size.Height + (int)(9 * s));
                    if (used.Any(o => o.IntersectsWith(place))) continue; used.Add(place); state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; using (Brush fill = new SolidBrush(color)) g.FillPolygon(fill, new[] { tip, new PointF(tip.X - 4 * s, tip.Y - 7 * s), new PointF(tip.X + 4 * s, tip.Y - 7 * s) }); g.Restore(state); TextRenderer.DrawText(g, m.Text, small, place.Location, color);
                }
                if (list) List(g, right + 14 * s, s);
                if (emission == null) TextRenderer.DrawText(g, Message, Font, Rectangle.Round(r), UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
            WaveView.Watermark(g, Demo, (int)right, Height, s);
        }
        public static readonly string[] Heads = { "Frekans", "QP dBµV", "Fark dB", "AV dBµV", "Fark dB" };
        private void List(Graphics g, float left, float s)
        {
            float[] ends = { 76, 142, 204, 276, 338 }; int row = (int)(24 * s); using (Font head = new Font("Segoe UI", 8)) using (Font font = new Font("Segoe UI", 9.5f)) using (Font strong = new Font("Segoe UI", 9.5f, FontStyle.Bold)) using (Pen grid = new Pen(UiTheme.Grid))
            {
                Action<string, Font, int, int, Color> cell = (text, f, column, y, color) => { Size size = TextRenderer.MeasureText(text, f); TextRenderer.DrawText(g, text, f, new Point((int)(left + ends[column] * s) - size.Width, y), color); };
                for (int c = 0; c < 5; c++) cell(I18n.T(Heads[c]), head, c, (int)(24 * s), UiTheme.Muted); int top_ = (int)(44 * s); g.DrawLine(grid, left, top_, left + ends[4] * s, top_); top_ += (int)(4 * s);
                foreach (int k in emission.Points) { if (top_ + row > Height) break; string[] text = emission.Row(k); for (int c = 0; c < 5; c++) { int d = (c - 1) / 2; bool failed = c > 0 && emission.Over[d][k] >= 0; cell(text[c], c == 0 || failed ? strong : font, c, top_, k == at && c == 0 ? UiTheme.Blue : failed ? UiTheme.Red : UiTheme.Ink); } top_ += row; }
            }
        }
        // Only on screen, not in a saved picture.
        private void Pointed(Graphics g, float s)
        {
            double wide = Math.Log(to / from), f0 = from * Math.Exp(wide * Part(pointer.X - 3)), f1 = from * Math.Exp(wide * Part(pointer.X + 3)); int n = emission.Frequency.Length, a = Array.BinarySearch(emission.Frequency, f0); if (a < 0) a = ~a; if (a >= n) return; int best = a; for (int k = a; k < n && emission.Frequency[k] <= f1; k++) if (emission.Values[0][k] > emission.Values[0][best]) best = k;
            float x = area.Left + (float)(Math.Log(emission.Frequency[best] / from) / wide) * area.Width; if (Math.Abs(x - pointer.X) > 12 * s) return; string[] row = emission.Row(best); List<KeyValuePair<string, Color>> lines = new List<KeyValuePair<string, Color>> { new KeyValuePair<string, Color>("f   " + row[0], UiTheme.Ink) };
            for (int d = 0; d < 2; d++) if (!Single.IsNaN(emission.Over[d][best])) lines.Add(new KeyValuePair<string, Color>(Emission.Detectors[d] + "   " + row[1 + 2 * d] + " dBµV   " + row[2 + 2 * d] + " dB", emission.Over[d][best] >= 0 ? UiTheme.Red : UiTheme.Ink));
            GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen line = new Pen(UiTheme.Muted) { DashStyle = DashStyle.Dash }) g.DrawLine(line, x, area.Top, x, area.Bottom);
            using (Font font = new Font("Segoe UI", 9, FontStyle.Bold))
            {
                int row_ = TextRenderer.MeasureText("X", font).Height + (int)s, width = lines.Max(l => TextRenderer.MeasureText(l.Key, font).Width) + (int)(12 * s), high = lines.Count * row_ + (int)(10 * s), gap = (int)(14 * s), bx = pointer.X + gap + width > Width ? pointer.X - gap - width : pointer.X + gap, by = Math.Max(0, Math.Min(Height - high - 1, pointer.Y - high / 2));
                using (GraphicsPath shape = UiTheme.Rounded(new RectangleF(bx, by, width, high), 7 * s)) using (Brush fill = new SolidBrush(Color.FromArgb(238, UiTheme.Field))) using (Pen edge = new Pen(UiTheme.Border)) { g.FillPath(fill, shape); g.DrawPath(edge, shape); }
                for (int k = 0; k < lines.Count; k++) TextRenderer.DrawText(g, lines[k].Key, font, new Point(bx + (int)(6 * s), by + (int)(5 * s) + k * row_), lines[k].Value);
            }
            g.Restore(state);
        }
    }
}