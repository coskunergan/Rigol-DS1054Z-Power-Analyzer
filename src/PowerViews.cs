using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// Voltage and current above, the computed power below. Shows ten divisions like the scope; the wheel zooms around the
    /// pointer, dragging moves, a double click goes back to the picture of the scope.
    /// </summary>
    public sealed class WaveView : Control
    {
        private PowerResult result;
        private ThreePhaseResult phases;
        /// <summary>Three voltages above and three currents below instead of one pair.</summary>
        public ThreePhaseResult Phases { get { return phases; } set { phases = value; Result = value == null ? null : value.First; } }
        /// <summary>Shows the given part; used to keep two views together.</summary>
        public void Look(double start, double length) { if (result == null || Math.Abs(start - from) < 1e-9 && Math.Abs(length - count) < 1e-9) return; View(start, Math.Min(result.Points, length)); }
        public bool Demo, ShowActive = true, ShowApparent = true;
        public string Info = "";
        public string Message = "";
        public PowerResult Result { get { return result; } set { bool other = result != value; result = value; if (other) { string source = Source(value); if (source != null && source != scaledFor) { scaledFor = source; Array.Clear(tops, 0, tops.Length); } ResetTime(); } Invalidate(); } }
        public WaveView() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }

        // ----- vertical scale -----
        // Full scale of the axes for voltage, current, active and apparent power; 0 follows the signal. A chosen scale stays for the next
        // records, so that noise is not blown up again, until the channel or its V/div on the scope changes.
        private readonly double[] tops = new double[4], automatic = new double[4];
        private string scaledFor; private float split = Single.MaxValue;
        private static string Source(PowerResult r) { return r == null ? null : String.Join("|", new[] { r.Voltage, r.Current }.Select(s => s == null ? "" : s.Wave.Channel + " " + s.Wave.Unit + " " + s.Wave.Scale.ToString("0.###E0", System.Globalization.CultureInfo.InvariantCulture))); }
        public double[] Tops { get { return (double[])tops.Clone(); } }
        public bool Scaled { get { return tops.Any(t => t > 0); } }
        /// <summary>The axes at a place: the one under the pointer beside the graph, or with "inside" all of that graph.</summary>
        private int[] AxesAt(Point at, bool inside)
        {
            float left, right; if (result == null) return new int[0]; Edges(Width, DeviceDpi / 96f, out left, out right); bool pair = phases == null && result.Voltage != null && result.Current != null, atLeft = at.X < left, atRight = pair && at.X > right, below = at.Y >= split; if (!inside && !atLeft && !atRight) return new int[0];
            if (phases != null) return new[] { below ? 1 : 0 }; if (below) return !ShowApparent ? new[] { 2 } : !ShowActive ? new[] { 3 } : atLeft ? new[] { 2 } : atRight ? new[] { 3 } : new[] { 2, 3 }; if (!pair) return new[] { result.Voltage != null ? 0 : 1 }; return atLeft ? new[] { 0 } : atRight ? new[] { 1 } : new[] { 0, 1 };
        }
        /// <summary>Next full scale in 1-2-5 steps; a positive number of steps enlarges the curve.</summary>
        public void ScaleAt(Point at, int steps) { Scale(AxesAt(at, true), steps); }
        private void Scale(int[] axes, int steps)
        {
            foreach (int a in axes) for (int k = Math.Abs(steps); k > 0 && automatic[a] > 0; k--) { double next = Step(tops[a] > 0 ? tops[a] : automatic[a], steps < 0); if (next < automatic[a] * 1000 && next > automatic[a] / 1000) tops[a] = next; } Changed();
        }
        // The wheel changes the scale by a tenth per notch, and by less with a fine wheel or a touch pad.
        private void ScaleSmoothly(int[] axes, double notches)
        {
            foreach (int a in axes) if (automatic[a] > 0) tops[a] = Math.Max(automatic[a] / 1000, Math.Min(automatic[a] * 1000, (tops[a] > 0 ? tops[a] : automatic[a]) * Math.Pow(1.1, -notches))); Changed();
        }
        /// <summary>Three digits are enough beside an axis, a freely chosen scale would have many.</summary>
        internal static string AxisText(double value, string unit) { if (value == 0) return "0"; double size = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(value))) - 2); return Units.Format(Math.Round(value / size) * size, unit); }
        internal static double Step(double now, bool larger)
        {
            double unit = Math.Pow(10, Math.Floor(Math.Log10(now) + 1e-9)); double[] all = { unit / 2, unit, 2 * unit, 5 * unit, 10 * unit }; return larger ? all.First(x => x > now * 1.001) : all.Last(x => x < now * 0.999);
        }
        public void ResetScaleAt(Point at) { foreach (int a in AxesAt(at, true)) tops[a] = 0; Changed(); }
        private void Changed() { Invalidate(); EventHandler handler = ViewChanged; if (handler != null) handler(this, EventArgs.Empty); }
        internal static void Range(bool both, double low, double high, double full, out double top, out double bottom)
        {
            top = full > 0 ? full : Nice(Math.Max(high, -low)); bottom = both ? -top : 0; if (!both && high <= 0) { bottom = -top; top = 0; }
        }

        // ----- visible part, in samples -----
        private const double Fewest = 20;
        private double from, count = 1, dragFrom;
        private int dragX = -1;
        private Point pointer = new Point(-1, -1);
        // One drawn curve: where it is, how a value becomes a height, and the exact value of a sample.
        private sealed class Drawn { public RectangleF Area; public Func<double, float> Y; public Func<int, double> Value; public Color Color; public string Unit, Name; }
        private readonly List<Drawn> drawn = new List<Drawn>();
        private Trace[] cut; private double cutFrom, cutCount; private int cutColumns; private PowerResult cutOf;
        public event EventHandler ViewChanged;
        public double From { get { return from; } }
        public double Count { get { return count; } }
        private double Home { get { return Math.Min(result.Points, result.Screen / result.Interval); } }
        public bool Zoomed { get { return result != null && Math.Abs(count / Home - 1) > 1e-6; } }
        public bool CanZoomIn { get { return result != null && count > Math.Min(Fewest, result.Points) * 1.001; } }
        public bool CanZoomOut { get { return result != null && count < result.Points * 0.999; } }
        public void ResetView() { Array.Clear(tops, 0, tops.Length); ResetTime(); }
        private void ResetTime() { dragX = -1; if (result != null) View((result.Points - Home) / 2, Home); else View(0, 1); }
        /// <summary>A factor above one enlarges. The place at the given part of the width stays where it is.</summary>
        public void Zoom(double factor, double at) { if (result == null) return; double next = Math.Max(Math.Min(Fewest, result.Points), Math.Min(result.Points, count / factor)); View(from + (count - next) * at, next); }
        private void View(double start, double length)
        {
            count = length; from = result == null ? 0 : Math.Max(0, Math.Min(result.Points - length, start)); Cursor = CanZoomOut ? Cursors.SizeWE : Cursors.Default; Invalidate(); EventHandler handler = ViewChanged; if (handler != null) handler(this, EventArgs.Empty);
        }
        private void Edges(int width, float s, out float left, out float right) { left = 62 * s; right = width - (phases == null && result != null && result.Current != null && result.Voltage != null ? 62 : 10) * s; }
        private double Part(int x) { float left, right; Edges(Width, DeviceDpi / 96f, out left, out right); return Math.Max(0, Math.Min(1, (x - left) / Math.Max(1, right - left))); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); HandledMouseEventArgs handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true;
            int[] axes = AxesAt(e.Location, (ModifierKeys & Keys.Control) != 0); if (axes.Length > 0) { ScaleSmoothly(axes, e.Delta / 120.0); return; } Zoom(Math.Pow(1.25, e.Delta / 120.0), Part(e.X)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left && CanZoomOut && AxesAt(e.Location, false).Length == 0) { dragX = e.X; dragFrom = from; } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); pointer = e.Location; if (result == null) return; Invalidate(); if (dragX < 0) { Cursor wanted = AxesAt(e.Location, false).Length > 0 ? Cursors.SizeNS : CanZoomOut ? Cursors.SizeWE : Cursors.Default; if (Cursor != wanted) Cursor = wanted; return; } float left, right; Edges(Width, DeviceDpi / 96f, out left, out right); View(dragFrom - (e.X - dragX) / (double)Math.Max(1, right - left) * count, count); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragX = -1; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointer = new Point(-1, -1); Invalidate(); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button != MouseButtons.Left) return; if (AxesAt(e.Location, false).Length > 0) ResetScaleAt(e.Location); else ResetView(); }

        private double Apparent(double sample) { Trace all = result.ApparentTrace; int n = all.Low.Length; double at = Math.Max(0, Math.Min(n - 1, sample * n / result.Points - 0.5)); int k = Math.Min(n - 1, (int)at), next = Math.Min(n - 1, k + 1); return all.Low[k] + (all.Low[next] - all.Low[k]) * (at - k); }
        private Trace[] Cut(int columns)
        {
            if (cut != null && cutOf == result && cutFrom == from && cutCount == count && cutColumns == columns) return cut;
            if (phases != null) { cut = Enumerable.Range(0, 6).Select(k => PowerMath.Slice(phases.At(k), result.Points, from, count, columns, phases.Blocks[k])).ToArray(); cutOf = result; cutFrom = from; cutCount = count; cutColumns = columns; return cut; } Wave v = result.Voltage == null ? null : result.Voltage.Wave, i = result.Current == null ? null : result.Current.Wave; Trace all = result.ApparentTrace, q = null;
            if (all != null) { float[] y = new float[columns]; for (int c = 0; c < columns; c++) y[c] = (float)Apparent(from + count * (c + 0.5) / columns); q = new Trace { Low = y, High = y }; }
            cut = new[] { v == null ? null : PowerMath.Slice(k => v[k], result.Points, from, count, columns, result.VoltageBlocks), i == null ? null : PowerMath.Slice(k => i[k], result.Points, from, count, columns, result.CurrentBlocks), all == null ? null : PowerMath.Slice(k => v[k] * i[k], result.Points, from, count, columns, result.PowerBlocks), q };
            cutOf = result; cutFrom = from; cutCount = count; cutColumns = columns; return cut;
        }
        /// <summary>The same picture for a file.</summary>
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); using (Graphics g = Graphics.FromImage(picture)) Draw(g); return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); if (result != null && dragX < 0) Pointed(e.Graphics, DeviceDpi / 96f); }

        // ----- values in the graph -----
        /// <summary>Near enough to write values into the graph: two periods or less, or a quarter of a direct current.</summary>
        public bool Near { get { return result != null && (result.Alternating ? count * result.Interval * result.Frequency <= 2.05 : count <= Home * 0.26); } }
        private float X(int sample, RectangleF area) { return area.Left + (float)((sample - from) / count) * area.Width; }
        private static void Dot(Graphics g, float x, float y, float radius, Color color) { using (Brush fill = new SolidBrush(color)) g.FillEllipse(fill, x - radius, y - radius, 2 * radius, 2 * radius); }
        private static bool Inside(Drawn d, float y) { return y >= d.Area.Top - 1 && y <= d.Area.Bottom + 1; } // a chosen scale can be smaller than the signal
        private void Values(Graphics g, float s)
        {
            GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; List<Rectangle> used = new List<Rectangle>();
            using (Font small = new Font("Segoe UI", 8)) foreach (Drawn d in drawn)
            {
                if (d.Area.Width / count >= 7 * s && d.Unit != "VA") for (int k = Math.Max(0, (int)Math.Ceiling(from)); k <= from + count && k < result.Points; k++) { float y = d.Y(d.Value(k)); if (Inside(d, y)) Dot(g, X(k, d.Area), y, 1.8f * s, d.Color); } // the single samples
                if (!Near) continue;
                for (int k = 0; k < 10; k++)
                {
                    if (d.Unit == "VA" && k != 9) continue; int n = Math.Max(0, Math.Min(result.Points - 1, (int)Math.Round(from + count * (k + 0.5) / 10))); double value = d.Value(n); float x = X(n, d.Area), y = d.Y(value);
                    string text = Units.Four(value, d.Unit); Size size = TextRenderer.MeasureText(text, small, Size.Empty, TextFormatFlags.NoPadding); int above = (int)(y - size.Height - 4 * s), below = (int)(y + 4 * s);
                    foreach (int top in d.Unit == "A" ? new[] { below, above } : new[] { above, below })
                    {
                        Rectangle place = new Rectangle((int)(x - size.Width / 2f), top, size.Width, size.Height); if (place.Top < d.Area.Top || place.Bottom > d.Area.Bottom || used.Any(o => o.IntersectsWith(place))) continue;
                        used.Add(place); Dot(g, x, y, 2.6f * s, d.Color); using (Brush back = new SolidBrush(Color.FromArgb(200, UiTheme.Panel))) g.FillRectangle(back, place); TextRenderer.DrawText(g, text, small, place.Location, d.Color, TextFormatFlags.NoPadding); break;
                    }
                }
            }
            g.Restore(state);
        }
        // Time and all values at the pointer; only on screen, not in a saved picture.
        private void Pointed(Graphics g, float s)
        {
            if (drawn.Count == 0 || pointer.X < drawn[0].Area.Left || pointer.X > drawn[0].Area.Right || pointer.Y < 0 || pointer.Y > drawn.Max(d => d.Area.Bottom)) return;
            int n = Math.Max(0, Math.Min(result.Points - 1, (int)Math.Round(from + Part(pointer.X) * count))); float x = Math.Max(drawn[0].Area.Left, Math.Min(drawn[0].Area.Right, X(n, drawn[0].Area))); GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen line = new Pen(UiTheme.Muted) { DashStyle = DashStyle.Dash }) foreach (RectangleF area in drawn.Select(d => d.Area).Distinct()) g.DrawLine(line, x, area.Top, x, area.Bottom);
            List<KeyValuePair<string, Color>> lines = new List<KeyValuePair<string, Color>> { new KeyValuePair<string, Color>("t   " + (n == 0 ? "0" : Units.Four(n * result.Interval, "s")), UiTheme.Ink) };
            foreach (Drawn d in drawn) { double value = d.Value(n); if (Inside(d, d.Y(value))) Dot(g, x, d.Y(value), 3.5f * s, d.Color); lines.Add(new KeyValuePair<string, Color>((d.Name != null ? d.Name + "   " : d.Unit == "V" ? "V   " : d.Unit == "A" ? "I   " : d.Unit == "W" ? "P   " : "S   ") + Units.Four(value, d.Unit), d.Color)); }
            using (Font font = new Font("Segoe UI", 9, FontStyle.Bold))
            {
                int row = TextRenderer.MeasureText("X", font).Height + (int)s, wide = lines.Max(l => TextRenderer.MeasureText(l.Key, font).Width) + (int)(12 * s), high = lines.Count * row + (int)(10 * s), gap = (int)(14 * s);
                int bx = pointer.X + gap + wide > Width ? pointer.X - gap - wide : pointer.X + gap, by = Math.Max(0, Math.Min(Height - high - 1, pointer.Y - high / 2));
                using (GraphicsPath shape = UiTheme.Rounded(new RectangleF(bx, by, wide, high), 7 * s)) using (Brush fill = new SolidBrush(Color.FromArgb(238, UiTheme.Field))) using (Pen edge = new Pen(UiTheme.Border)) { g.FillPath(fill, shape); g.DrawPath(edge, shape); }
                for (int k = 0; k < lines.Count; k++) TextRenderer.DrawText(g, lines[k].Key, font, new Point(bx + (int)(6 * s), by + (int)(5 * s) + k * row), lines[k].Value);
            }
            g.Restore(state);
        }

        /// <summary>Next larger 1-2-2.5-5 value, so that the axis does not change with every measurement.</summary>
        internal static double Nice(double value) { if (!(value > 0)) return 1; double unit = Math.Pow(10, Math.Floor(Math.Log10(value))); foreach (double f in new[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8 }) if (f * unit >= value * 0.9999) return f * unit; return 10 * unit; }
        private static void Limits(Trace t, out double low, out double high) { low = 0; high = 0; foreach (float v in t.Low) low = Math.Min(low, v); foreach (float v in t.High) high = Math.Max(high, v); }

        private void Draw(Graphics g)
        {
            float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); drawn.Clear();
            if (result == null) { Watermark(g, Demo, Width, Height * 0.62f, s); TextRenderer.DrawText(g, Message, Font, ClientRectangle, UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            if (phases != null) { DrawPhases(g, s); return; }
            Trace v = result.VoltageTrace, i = result.CurrentTrace, p = result.PowerTrace, q = result.ApparentTrace; float left, right, top = 8 * s, bottom = Height - 22 * s, middle = p == null ? bottom : top + (bottom - top) * 0.62f; Edges(Width, s, out left, out right); split = p == null ? Single.MaxValue : middle;
            RectangleF upper = RectangleF.FromLTRB(left, top, right, p == null ? bottom : middle - 6 * s), lower = RectangleF.FromLTRB(left, middle + 6 * s, right, bottom); if (upper.Width < 20 || upper.Height < 20) return;
            Trace[] part = Cut(Math.Max(2, (int)upper.Width)); Grid(g, upper, s); if (p != null) Grid(g, lower, s);
            double lowV = 0, highV = 0, lowI = 0, highI = 0; if (v != null) Limits(v, out lowV, out highV); if (i != null) Limits(i, out lowI, out highI); automatic[0] = v == null ? 0 : Nice(Math.Max(highV, -lowV)); automatic[1] = i == null ? 0 : Nice(Math.Max(highI, -lowI));
            // Both share the zero line. Pure direct quantities use the full height.
            bool both = lowV < -0.03 * highV || lowI < -0.03 * highI || highV <= 0 && highI <= 0;
            Func<int, double> atV = null, atI = null; if (v != null) { Wave w = result.Voltage.Wave; atV = k => w[k]; } if (i != null) { Wave w = result.Current.Wave; atI = k => w[k]; }
            if (v != null) Keep(upper, atV, UiTheme.Channel(result.Voltage.Wave.Channel), "V", Curve(g, upper, part[0], both, lowV, highV, tops[0], UiTheme.Channel(result.Voltage.Wave.Channel), "V", true, s));
            if (i != null) Keep(upper, atI, UiTheme.Channel(result.Current.Wave.Channel), "A", Curve(g, upper, part[1], both, lowI, highI, tops[1], UiTheme.Channel(result.Current.Wave.Channel), "A", v == null, s));
            if (p != null)
            {
                // Both begin with the same scale, so that the distance between them can be read; each has its own axis to change it.
                double low = 0, high = 0, a, b; if (ShowActive) Limits(p, out low, out high); if (ShowApparent) { Limits(q, out a, out b); low = Math.Min(low, a); high = Math.Max(high, b); } bool sides = low < -0.03 * high; automatic[2] = automatic[3] = Nice(Math.Max(high, -low));
                if (ShowActive) { Keep(lower, k => atV(k) * atI(k), UiTheme.Orange, "W", Curve(g, lower, part[2], sides, low, high, tops[2], UiTheme.Orange, "W", true, s)); Trace mean = new Trace(); mean.Low = mean.High = new[] { (float)result.P, (float)result.P }; mean.X = new[] { 0f, 1f }; Curve(g, lower, mean, sides, low, high, tops[2], UiTheme.Ink, null, true, s); }
                if (ShowApparent) Keep(lower, k => Apparent(k + 0.5), UiTheme.Green, "VA", Curve(g, lower, part[3], sides, low, high, tops[3], UiTheme.Green, "VA", !ShowActive, s));
            }
            Values(g, s); Watermark(g, result.Demo, Width, Height * 0.62f, s); // over the curves, because a switched voltage fills the whole area
            Foot(g, left, right, bottom, s);
        }
        private void Foot(Graphics g, float left, float right, float bottom, float s)
        {
            using (Font small = new Font("Segoe UI", 8)) { TextRenderer.DrawText(g, from == 0 ? "0" : Units.Four(from * result.Interval, "s"), small, new Point((int)left, (int)(bottom + 3 * s)), UiTheme.Muted); string end = Units.Four((from + count) * result.Interval, "s"); Size size = TextRenderer.MeasureText(end, small); TextRenderer.DrawText(g, end, small, new Point((int)right - size.Width, (int)(bottom + 3 * s)), UiTheme.Muted); TextRenderer.DrawText(g, Units.Format(count * result.Interval / 10, "s") + "/div" + (Info.Length > 0 ? "  ·  " + Info : ""), small, new Rectangle((int)left, (int)(bottom + 3 * s), (int)(right - left), size.Height), UiTheme.Muted, TextFormatFlags.HorizontalCenter); }
        }
        private void DrawPhases(Graphics g, float s)
        {
            float left, right, top = 8 * s, bottom = Height - 22 * s, middle = (top + bottom) / 2; Edges(Width, s, out left, out right); split = middle; automatic[0] = Nice(phases.TopV); automatic[1] = Nice(phases.TopI); RectangleF upper = RectangleF.FromLTRB(left, top, right, middle - 6 * s), lower = RectangleF.FromLTRB(left, middle + 6 * s, right, bottom); if (upper.Width < 20 || upper.Height < 20) return;
            Trace[] part = Cut(Math.Max(2, (int)upper.Width)); Grid(g, upper, s); Grid(g, lower, s);
            for (int k = 0; k < 6; k++)
            {
                bool voltage = k < 3; RectangleF area = voltage ? upper : lower; double most = voltage ? phases.TopV : phases.TopI; string unit = voltage ? "V" : "A"; Color color = UiTheme.Phase(k % 3);
                Keep(area, phases.At(k), color, unit, Curve(g, area, part[k], true, -most, most, tops[voltage ? 0 : 1], color, unit, true, s, k % 3 == 0 ? 2 : 0)); drawn[drawn.Count - 1].Name = voltage ? "V " + ThreePhaseResult.Lines[k] : "I " + ThreePhaseResult.Phases[k - 3];
            }
            Values(g, s); Watermark(g, result.Demo, Width, Height, s); Foot(g, left, right, bottom, s);
        }
        private void Keep(RectangleF area, Func<int, double> value, Color color, string unit, Func<double, float> y) { drawn.Add(new Drawn { Area = area, Value = value, Color = color, Unit = unit, Y = y }); }
        // A demo value must never be taken for a real one, on screen or in a picture of it.
        internal static void Watermark(Graphics g, bool demo, int width, float height, float s)
        {
            if (!demo) return; using (Font big = new Font("Segoe UI", 72 * s, FontStyle.Bold, GraphicsUnit.Pixel)) using (StringFormat center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) using (GraphicsPath text = new GraphicsPath())
            {
                text.AddString("DEMO", big.FontFamily, (int)FontStyle.Bold, 72 * s, new RectangleF(0, 0, width, height), center); GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Brush pale = new SolidBrush(Color.FromArgb(30, UiTheme.Orange))) using (Pen edge = new Pen(Color.FromArgb(55, UiTheme.Panel), 2 * s) { LineJoin = LineJoin.Round }) { g.DrawPath(edge, text); g.FillPath(pale, text); } g.Restore(state);
            }
        }
        private static void Grid(Graphics g, RectangleF r, float s) { using (Pen pen = new Pen(UiTheme.Grid)) { for (int k = 0; k <= 10; k++) { float x = r.Left + r.Width * k / 10; g.DrawLine(pen, x, r.Top, x, r.Bottom); } for (int k = 0; k <= 4; k++) { float y = r.Top + r.Height * k / 4; g.DrawLine(pen, r.Left, y, r.Right, y); } } }
        private static Func<double, float> Curve(Graphics g, RectangleF r, Trace t, bool bothSides, double low, double high, double full, Color color, string unit, bool leftAxis, float s, int axis = 1)
        {
            double top, bottom; Range(bothSides, low, high, full, out top, out bottom);
            Func<double, float> y = value => r.Bottom - (float)((value - bottom) / (top - bottom)) * r.Height; int n = t.Low.Length; List<PointF> points = new List<PointF>();
            for (int k = 0; k < n; k++)
            {
                if (t.X != null) { points.Add(new PointF(r.Left + t.X[k] * r.Width, y(t.Low[k]))); continue; }
                PointF one = new PointF(r.Left + k, y(t.Low[k])), two = new PointF(r.Left + k, y(t.High[k])); if (k % 2 == 0) { points.Add(one); points.Add(two); } else { points.Add(two); points.Add(one); }
            }
            if (points.Count < 2) return y;
            GraphicsState state = g.Save(); g.SetClip(RectangleF.Inflate(r, 1, 1)); g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen pen = new Pen(color, (unit == null ? 1.2f : unit == "VA" ? 2.2f : 1.5f) * s) { LineJoin = LineJoin.Round, DashStyle = unit == null ? DashStyle.Dash : DashStyle.Solid }) g.DrawLines(pen, points.ToArray()); g.Restore(state);
            if (unit == null || axis == 0) return y; // only a mark, the axis belongs to its curve
            using (Font small = new Font("Segoe UI", 8)) foreach (double value in new[] { top, (top + bottom) / 2, bottom })
            {
                string text = AxisText(value, unit); Size size = TextRenderer.MeasureText(text, small); int at = (int)Math.Max(0, Math.Min(r.Bottom - size.Height + 4 * s, y(value) - size.Height / 2f));
                TextRenderer.DrawText(g, text, small, new Point(leftAxis ? (int)(r.Left - size.Width - 2 * s) : (int)(r.Right + 2 * s), at), axis == 2 ? UiTheme.Muted : color);
            }
            return y;
        }
    }

    /// <summary>Voltage and current of the basic wave as arrows; the angle between them is the phase shift.</summary>
    public sealed class VectorView : Control
    {
        private PowerResult result;
        public PowerResult Result { get { return result; } set { result = value; Invalidate(); } }
        public VectorView() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; }
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); using (Graphics g = Graphics.FromImage(picture)) Draw(g); return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); }
        private void Draw(Graphics g)
        {
            float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); float radius = Math.Min(Width / 2f - 4 * s, (Height - 30 * s) / 2); PointF c = new PointF(Width / 2f, radius + 2 * s); if (radius < 20) return; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(UiTheme.Grid)) { g.DrawEllipse(pen, c.X - radius, c.Y - radius, 2 * radius, 2 * radius); g.DrawEllipse(pen, c.X - radius / 2, c.Y - radius / 2, radius, radius); g.DrawLine(pen, c.X - radius, c.Y, c.X + radius, c.Y); g.DrawLine(pen, c.X, c.Y - radius, c.X, c.Y + radius); }
            Rectangle foot = new Rectangle(0, (int)(Height - 24 * s), Width, (int)(24 * s)); bool ready = result != null && !Double.IsNaN(result.Phi);
            if (!ready) { TextRenderer.DrawText(g, result == null ? "" : I18n.T("AC gerilim ve akım gerekir."), Font, foot, UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            // The voltage points right; a lagging current turns clockwise, as in textbooks.
            Color voltage = UiTheme.Channel(result.Voltage.Wave.Channel), current = UiTheme.Channel(result.Current.Wave.Channel); float phi = (float)result.Phi;
            if (Math.Abs(phi) > 1) using (Pen arc = new Pen(UiTheme.Muted, 1.3f * s)) g.DrawArc(arc, c.X - radius * 0.3f, c.Y - radius * 0.3f, radius * 0.6f, radius * 0.6f, 0, phi);
            Arrow(g, c, radius * 0.95f, 0, voltage, s); Arrow(g, c, radius * 0.7f, phi, current, s);
            string text = "φ = " + phi.ToString("0.0", I18n.Culture) + "°" + (Math.Abs(phi) < 1 ? "" : "  ·  " + I18n.T(phi > 0 ? "Endüktif" : "Kapasitif")); using (Font bold = new Font("Segoe UI", 9.5f, FontStyle.Bold)) TextRenderer.DrawText(g, text, bold, foot, UiTheme.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
        internal static void Arrow(Graphics g, PointF c, float length, float degrees, Color color, float s)
        {
            GraphicsState state = g.Save(); g.TranslateTransform(c.X, c.Y); g.RotateTransform(degrees); // screen angles grow clockwise
            using (Pen pen = new Pen(color, 2.6f * s)) g.DrawLine(pen, 0, 0, length - 8 * s, 0); using (Brush fill = new SolidBrush(color)) g.FillPolygon(fill, new[] { new PointF(length, 0), new PointF(length - 12 * s, -5 * s), new PointF(length - 12 * s, 5 * s) }); g.Restore(state);
        }
    }
}