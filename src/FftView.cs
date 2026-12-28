using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>What is seen of a spectrum, without a place or size: the screen and the report draw the same.</summary>
    public sealed class SpectrumPlot
    {
        public Trace Trace; public double From, To, Bottom, Top; public Color Color, PaperColor; public string Unit; public readonly List<KeyValuePair<double, string>> Across = new List<KeyValuePair<double, string>>(), Up = new List<KeyValuePair<double, string>>(); // values with their labels
        /// <summary>A top with its frequency. The first ones are the most important, for the case that not all have room.</summary>
        public sealed class Mark { public double Frequency, Level; public string Text; public bool Selected, Failed; }
        public readonly List<Mark> Marks = new List<Mark>();
        /// <summary>Further curves as frequency and level. "Over" is the part of a curve above its limit, as frequency, limit and level.</summary>
        public sealed class Line { public List<KeyValuePair<double, double>> Points = new List<KeyValuePair<double, double>>(); public Color Color, Paper; public bool Dashed; public float Width = 1.6f; public string Name; }
        public readonly List<Line> Lines = new List<Line>(); public readonly List<List<double[]>> Over = new List<List<double[]>>();
        /// <summary>The frequency axis is logarithmic.</summary>
        public bool Log;
        public float X(double f, RectangleF r) { return r.Left + (float)(Log ? Math.Log(f / From) / Math.Log(To / From) : (f - From) / (To - From)) * r.Width; }
        public PointF At(double f, double level, RectangleF r) { return new PointF(X(f, r), r.Bottom - (float)Math.Max(-1, Math.Min(2, (level - Bottom) / (Top - Bottom))) * r.Height); }
    }

    /// <summary>
    /// The spectrum with its own frequency range. The wheel zooms around the pointer, dragging moves, a double click shows
    /// everything. With Ctrl the wheel scales the level; dragging beside the graph moves it. On the axes the wheel does nothing.
    /// </summary>
    public sealed class SpectrumView : Control
    {
        private Spectrum spectrum; private LevelUnit unit; private RectangleF area; private int wheel;
        public bool Demo; public string Message = "";
        /// <summary>The visible range has changed by itself, by the mouse or by the caller.</summary>
        public event EventHandler RangeChanged;
        public SpectrumView() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }
        public Spectrum Spectrum
        {
            get { return spectrum; }
            set { if (spectrum == value) return; bool other = spectrum == null || value == null || spectrum.Wave.Channel != value.Wave.Channel || spectrum.Wave.Unit != value.Wave.Unit; spectrum = value; cut = null; if (other && value != null) ForgetLevel(); drag = 0; Fit(); } // Fit forgets the peak as well
        }
        public LevelUnit Unit { get { return unit; } set { if (unit == value) return; unit = value; ForgetLevel(); cut = null; Invalidate(); } }
        private double at = Double.NaN;
        /// <summary>The top that is being visited, by its frequency, so that it is found again in the next record. NaN is none.</summary>
        public double At { get { return at; } set { at = value; Invalidate(); } }
        /// <summary>Its place in the tour, or -1.</summary>
        public int Visited { get { return spectrum == null || Double.IsNaN(at) ? -1 : Array.FindIndex(spectrum.Tour, k => Math.Abs(spectrum.Fine(k) - at) <= 2 * spectrum.Step); } }
        /// <summary>Goes to the next or the previous top and brings it to the middle. The span stays as long as the top can be told from its neighbours in it.</summary>
        public void Visit(bool forward)
        {
            if (spectrum == null || spectrum.Tour.Length == 0) return; int[] tour = spectrum.Tour; double near = 2 * spectrum.Step; int n = Double.IsNaN(at) ? -1 : forward ? Array.FindIndex(tour, k => spectrum.Fine(k) > at + near) : Array.FindLastIndex(tour, k => spectrum.Fine(k) < at - near); if (n < 0) n = forward ? 0 : tour.Length - 1;
            double f = spectrum.Fine(tour[n]), apart = f; foreach (int other in new[] { n - 1, n + 1 }) if (other >= 0 && other < tour.Length) apart = Math.Min(apart, Math.Abs(spectrum.Fine(tour[other]) - f)); double span = to - from; if (Full || span > 20 * apart) span = Math.Max(4 * apart, 40 * spectrum.Step); at = f; Show(f - span / 2, f + span / 2);
        }
        public double Level(double rms) { return FftMath.Level(rms, unit, spectrum.Current); }

        // ----- frequency range -----
        // The wish survives records with another sampling rate; what is seen is the part of it that the spectrum has.
        private double wishFrom, wishTo, from, to; // a wish of 0 to 0 is everything
        private const double Fewest = 10; // lines
        public double From { get { return from; } }
        public double To { get { return to; } }
        public double WishFrom { get { return wishFrom; } }
        public double WishTo { get { return wishTo; } }
        public bool Full { get { return spectrum == null || from <= 0 && to >= spectrum.Top * (1 - 1e-9); } }
        public void Wish(double start, double stop) { wishFrom = start; wishTo = stop; Fit(); }
        private void Fit()
        {
            if (spectrum == null) { from = to = 0; } else { double top = spectrum.Top; if (!(wishTo > wishFrom) || wishFrom >= top) { from = 0; to = top; } else Clamp(wishFrom, Math.Min(top, wishTo)); } Changed();
        }
        private void Clamp(double start, double stop)
        {
            double top = spectrum.Top, least = Math.Min(top, Fewest * spectrum.Step), span = Math.Max(least, Math.Min(top, stop - start)); if (stop - start < least) start = (start + stop - span) / 2; from = Math.Max(0, Math.Min(top - span, start)); to = Math.Min(top, from + span);
        }
        private int peakLine = -2; private int PeakLine { get { if (peakLine == -2) peakLine = spectrum.Peak(from, to); return peakLine; } } // of the visible part; kept, because a long spectrum takes a while to search
        private void Changed() { cut = null; peakLine = -2; Invalidate(); EventHandler handler = RangeChanged; if (handler != null) handler(this, EventArgs.Empty); }
        /// <summary>Shows a part of the spectrum, moved so that it stays inside; everything when it is as wide as that.</summary>
        public void Show(double start, double stop) { if (spectrum == null) return; Clamp(start, stop); if (Full) wishFrom = wishTo = 0; else { wishFrom = from; wishTo = to; } Changed(); }
        public void ShowAll() { at = Double.NaN; wishFrom = wishTo = 0; Fit(); }
        // The four entries. What was typed is what is shown, as far as the spectrum reaches.
        public void SetStart(double f) { if (spectrum == null) return; f = Math.Max(0, Math.Min(spectrum.Top, f)); Show(f, f < to ? to : f + (to - from)); }
        public void SetStop(double f) { if (spectrum == null) return; f = Math.Max(0, Math.Min(spectrum.Top, f)); Show(f > from ? from : Math.Max(0, f - (to - from)), f); }
        /// <summary>Near an edge the span becomes smaller, because the centre is what was asked for.</summary>
        public void SetCenter(double f) { if (spectrum == null) return; f = Math.Max(0, Math.Min(spectrum.Top, f)); double half = Math.Min((to - from) / 2, Math.Min(f, spectrum.Top - f)); Show(f - half, f + half); }
        public void SetSpan(double span) { if (spectrum == null || !(span > 0)) return; double middle = (from + to) / 2; Show(middle - span / 2, middle + span / 2); }
        public void Zoom(double factor, double at) { if (spectrum == null) return; double span = Math.Max(Math.Min(spectrum.Top, Fewest * spectrum.Step), Math.Min(spectrum.Top, (to - from) / factor)), start = from + (to - from - span) * at; Show(start, start + span); }

        // ----- level range -----
        private double levelTop = Double.NaN, perDivision; // chosen in dB, or levelTop as the full scale in volts; NaN follows the spectrum
        private static readonly double[] Divisions = { 0.5, 1, 2, 5, 10, 20, 50 }; private const int Down = 8;
        public bool Scaled { get { return !Double.IsNaN(levelTop); } }
        private void ForgetLevel() { levelTop = Double.NaN; perDivision = 0; }
        public void ResetLevel() { ForgetLevel(); Invalidate(); }
        internal void Range(out double top, out double bottom)
        {
            if (unit == LevelUnit.Rms) { int peak = PeakLine; top = Scaled ? levelTop : WaveView.Nice((peak < 0 ? spectrum.Strongest : spectrum.Rms[peak]) * 1.05); bottom = 0; return; } // the direct part may run off the top, or it would flatten everything else
            if (Scaled) { top = levelTop; bottom = top - Down * perDivision; return; } double each; Automatic(out top, out each); bottom = top - Down * each;
        }
        private void Automatic(out double top, out double each) { double high = Level(spectrum.Strongest); top = Math.Ceiling((high + 2) / 10) * 10; double need = (top - Level(spectrum.Floor) + 5) / Down; each = need <= 5 ? 5 : need <= 10 ? 10 : 20; }
        private void ScaleLevel(int steps, double at)
        {
            double top, bottom; Range(out top, out bottom);
            if (unit == LevelUnit.Rms) { for (int k = Math.Abs(steps); k > 0; k--) { double next = WaveView.Step(top, steps < 0); if (next > 1e-9 && next < 1e9) top = next; } levelTop = top; }
            else { double each = (top - bottom) / Down, fixedLevel = top - at * (top - bottom); int now = Array.FindIndex(Divisions, d => d >= each * 0.999); perDivision = Divisions[Math.Max(0, Math.Min(Divisions.Length - 1, now - steps))]; levelTop = fixedLevel + at * Down * perDivision; }
            Invalidate();
        }

        // ----- mouse -----
        private int drag; private Point grabbed; private double grabbedFrom, grabbedTo; private Point pointer = new Point(-1, -1); // drag: 1 frequency, 2 level
        private bool Beside(Point p) { return p.X < area.Left; }
        private double Part(int x) { return Math.Max(0, Math.Min(1, (x - area.Left) / Math.Max(1, area.Width))); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e); HandledMouseEventArgs handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true; if (spectrum == null || area.IsEmpty) return;
            if (Beside(e.Location) || e.Y > area.Bottom) return; /* the axes stay as they are */ if ((ModifierKeys & Keys.Control) != 0) { wheel += e.Delta; int steps = wheel / 120; wheel -= steps * 120; if (steps != 0) ScaleLevel(steps, Math.Max(0, Math.Min(1, (e.Y - area.Top) / area.Height))); } else { wheel = 0; Zoom(Math.Pow(1.25, e.Delta / 120.0), Part(e.X)); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus(); if (e.Button != MouseButtons.Left || spectrum == null || area.IsEmpty) return; grabbed = e.Location; if (Beside(e.Location)) { if (unit == LevelUnit.Rms) return; drag = 2; Range(out grabbedTo, out grabbedFrom); } else if (!Full) { drag = 1; grabbedFrom = from; grabbedTo = to; }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); pointer = e.Location; if (spectrum == null) return;
            if (drag == 1) { double by = (e.X - grabbed.X) / (double)Math.Max(1, area.Width) * (grabbedTo - grabbedFrom); if (e.X != grabbed.X || from != grabbedFrom) Show(grabbedFrom - by, grabbedTo - by); }
            else if (drag == 2 && e.Y != grabbed.Y) { perDivision = (grabbedTo - grabbedFrom) / Down; levelTop = grabbedTo + (e.Y - grabbed.Y) / (double)Math.Max(1, area.Height) * (grabbedTo - grabbedFrom); }
            Cursor wanted = drag == 2 || drag == 0 && Beside(e.Location) ? Cursors.SizeNS : drag == 1 ? Cursors.SizeWE : Cursors.Cross; if (Cursor != wanted) Cursor = wanted; Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointer = new Point(-1, -1); Invalidate(); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (e.Button != MouseButtons.Left || spectrum == null) return; drag = 0; if (Beside(e.Location)) ResetLevel(); else ShowAll(); }

        // ----- drawing -----
        private Trace cut; private int cutColumns;
        private Trace Cut(int columns)
        {
            if (cut != null && cutColumns == columns) return cut; float[] rms = spectrum.Rms; Trace raw = PowerMath.Slice(k => rms[k], rms.Length, from / spectrum.Step, (to - from) / spectrum.Step, columns, spectrum.Blocks); Func<float[], float[]> levels = x => x.Select(v => (float)Level(v)).ToArray();
            cut = new Trace { Low = levels(raw.Low), X = raw.X }; cut.High = raw.High == raw.Low ? cut.Low : levels(raw.High); cutColumns = columns; return cut;
        }
        /// <summary>Everything to draw at a given size; "across" and "up" are about how many labels have room.</summary>
        internal SpectrumPlot Plot(int columns, int across, int up)
        {
            double top, bottom; Range(out top, out bottom); int channel = spectrum.Wave.Channel; SpectrumPlot p = new SpectrumPlot { Trace = Cut(columns), From = from, To = to, Top = top, Bottom = bottom, Color = UiTheme.Channel(channel), PaperColor = UiTheme.Channel(channel, false), Unit = FftMath.UnitName(unit, spectrum.Current) };
            double step = Step((to - from) / Math.Max(1, across)); for (double f = Math.Ceiling(from / step - 1e-9) * step; f <= to + step * 1e-6; f += step) p.Across.Add(new KeyValuePair<double, string>(f, FftMath.FrequencyText(Math.Abs(f) < step * 1e-6 ? 0 : f, step)));
            if (unit == LevelUnit.Rms) for (int k = 0; k <= 4; k++) p.Up.Add(new KeyValuePair<double, string>(top * k / 4, k == 0 ? "0" : Units.Format(top * k / 4, spectrum.Current ? "A" : "V")));
            else { double each = (top - bottom) / Down; while ((top - bottom) / each > up + 0.01) each *= 2; for (double v = Math.Ceiling(bottom / each - 1e-9) * each; v <= top + each * 1e-6; v += each) p.Up.Add(new KeyValuePair<double, string>(v, v.ToString("0.#", I18n.Culture))); }
            int visited = Visited, chosen = visited < 0 ? -1 : spectrum.Tour[visited];
            foreach (int k in spectrum.Peaks.Where(k => k * spectrum.Step >= from && k * spectrum.Step <= to).OrderByDescending(k => k == chosen ? Double.MaxValue : spectrum.Rms[k]).Take(MostMarks)) p.Marks.Add(new SpectrumPlot.Mark { Frequency = k * spectrum.Step, Level = Level(spectrum.Rms[k]), Selected = k == chosen, Text = (k == chosen ? String.Format(I18n.T("{0}. Tepe"), visited + 1) + "  " : "") + FftMath.FrequencyText(spectrum.Fine(k), Math.Max(spectrum.Step / 10, spectrum.Fine(k) * 1e-6)) }); return p;
        }
        private const int MostMarks = 80; private int marked; // labels at the last drawing
        internal static double Step(double least) { double size = Math.Pow(10, Math.Floor(Math.Log10(least))); return new[] { 1, 2, 5, 10 }.First(f => f * size >= least * 0.9999) * size; }
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); using (Graphics g = Graphics.FromImage(picture)) Draw(g); return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); if (spectrum != null && drag == 0 && !area.IsEmpty) Pointed(e.Graphics, DeviceDpi / 96f); }
        private float X(double f) { return area.Left + (float)((f - from) / (to - from)) * area.Width; }
        private float Y(double level, double top, double bottom) { return area.Bottom - (float)((level - bottom) / (top - bottom)) * area.Height; }
        private void Draw(Graphics g)
        {
            float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); area = RectangleF.Empty;
            if (spectrum == null) { WaveView.Watermark(g, Demo, Width, Height, s); TextRenderer.DrawText(g, Message, Font, ClientRectangle, UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            RectangleF r = RectangleF.FromLTRB(62 * s, 20 * s, Width - 14 * s, Height - 22 * s); if (r.Width < 40 || r.Height < 30) return; area = r; SpectrumPlot p = Plot((int)r.Width, (int)Math.Max(2, r.Width / (88 * s)), (int)Math.Max(2, r.Height / (22 * s)));
            using (Font small = new Font("Segoe UI", 8)) using (Pen grid = new Pen(UiTheme.Grid))
            {
                g.DrawRectangle(grid, r.X, r.Y, r.Width, r.Height); TextRenderer.DrawText(g, p.Unit, small, new Point((int)(4 * s), (int)(1 * s)), p.Color);
                foreach (KeyValuePair<double, string> t in p.Up) { float y = Y(t.Key, p.Top, p.Bottom); g.DrawLine(grid, r.Left, y, r.Right, y); Size size = TextRenderer.MeasureText(t.Value, small); TextRenderer.DrawText(g, t.Value, small, new Point((int)(r.Left - size.Width - 2 * s), (int)(y - size.Height / 2f)), UiTheme.Muted); }
                foreach (KeyValuePair<double, string> t in p.Across) { float x = X(t.Key); g.DrawLine(grid, x, r.Top, x, r.Bottom); Size size = TextRenderer.MeasureText(t.Value, small); TextRenderer.DrawText(g, t.Value, small, new Point((int)Math.Max(0, Math.Min(Width - size.Width, x - size.Width / 2f)), (int)(r.Bottom + 3 * s)), UiTheme.Muted); }
                GraphicsState state = g.Save(); g.SetClip(RectangleF.Inflate(r, 1, 1)); g.SmoothingMode = SmoothingMode.AntiAlias; PointF[] points = Points(p, r); if (points.Length > 1) using (Pen pen = new Pen(p.Color, 1.3f * s) { LineJoin = LineJoin.Round }) g.DrawLines(pen, points);
                if (p.Trace.X != null && r.Width / Math.Max(1, (to - from) / spectrum.Step) >= 7 * s) using (Brush dot = new SolidBrush(p.Color)) foreach (PointF q in points) g.FillEllipse(dot, q.X - 2 * s, q.Y - 2 * s, 4 * s, 4 * s); // the single lines
                g.Restore(state);
                // As many as have room, the visited one and the strongest first; zooming in makes room for more.
                List<Rectangle> used = new List<Rectangle>();
                foreach (SpectrumPlot.Mark m in p.Marks)
                {
                    float x = X(m.Frequency), y = Math.Max(r.Top, Math.Min(r.Bottom, Y(m.Level, p.Top, p.Bottom))) - 2 * s; Color color = m.Selected ? UiTheme.Blue : UiTheme.Orange; Size size = TextRenderer.MeasureText(m.Text, small);
                    Rectangle place = new Rectangle((int)Math.Max(r.Left - 8 * s, Math.Min(Width - size.Width, x - size.Width / 2f)), (int)Math.Max(0, y - 8 * s - size.Height), size.Width, size.Height + (int)(9 * s)); if (used.Any(u => u.IntersectsWith(place))) continue; used.Add(place);
                    state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; using (Brush fill = new SolidBrush(color)) g.FillPolygon(fill, new[] { new PointF(x, y), new PointF(x - 4 * s, y - 7 * s), new PointF(x + 4 * s, y - 7 * s) }); g.Restore(state); TextRenderer.DrawText(g, m.Text, small, place.Location, color);
                } marked = used.Count;
            }
            WaveView.Watermark(g, spectrum.Result.Demo, Width, Height, s);
        }
        internal static PointF[] Points(SpectrumPlot p, RectangleF r)
        {
            Trace t = p.Trace; if (t == null) return new PointF[0]; int n = t.Low.Length; List<PointF> points = new List<PointF>(); Func<double, float> y = v => r.Bottom - (float)Math.Max(-1, Math.Min(2, (v - p.Bottom) / (p.Top - p.Bottom))) * r.Height; // far outside would be too much for the drawing
            for (int k = 0; k < n; k++) { if (t.X != null) { points.Add(new PointF(r.Left + t.X[k] * r.Width, y(t.Low[k]))); continue; } float x = r.Left + (k + 0.5f) / n * r.Width, a = y(t.Low[k]), b = y(t.High[k]); points.Add(new PointF(x, k % 2 == 0 ? a : b)); points.Add(new PointF(x, k % 2 == 0 ? b : a)); } return points.ToArray();
        }
        /// <summary>The line the pointer means: the strongest within two pixels, so that a narrow top can be hit.</summary>
        internal int LineAt(int x)
        {
            double at = (from + Part(x) * (to - from)) / spectrum.Step, reach = 2.5 * (to - from) / spectrum.Step / Math.Max(1, area.Width); int last = spectrum.Rms.Length - 1, best = Math.Max(0, Math.Min(last, (int)Math.Round(at))), low = Math.Max((int)Math.Ceiling(from / spectrum.Step - 1e-6), (int)Math.Ceiling(at - reach)), high = Math.Min(Math.Min(last, (int)Math.Floor(to / spectrum.Step + 1e-6)), (int)Math.Floor(at + reach));
            for (int k = Math.Max(0, low); k <= high; k++) if (spectrum.Rms[k] > spectrum.Rms[best]) best = k; return best;
        }
        // Only on screen, not in a saved picture.
        private void Pointed(Graphics g, float s)
        {
            if (pointer.X < area.Left || pointer.X > area.Right || pointer.Y < 0 || pointer.Y > area.Bottom) return; int k = LineAt(pointer.X); double rms = spectrum.Rms[k], top, bottom; Range(out top, out bottom); float x = Math.Max(area.Left, Math.Min(area.Right, X(k * spectrum.Step))), y = Y(Level(rms), top, bottom); Color color = UiTheme.Channel(spectrum.Wave.Channel);
            GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; using (Pen line = new Pen(UiTheme.Muted) { DashStyle = DashStyle.Dash }) { g.DrawLine(line, x, area.Top, x, area.Bottom); if (y >= area.Top && y <= area.Bottom) g.DrawLine(line, area.Left, y, area.Right, y); } if (y >= area.Top - 1 && y <= area.Bottom + 1) using (Brush fill = new SolidBrush(color)) g.FillEllipse(fill, x - 3.5f * s, y - 3.5f * s, 7 * s, 7 * s);
            List<KeyValuePair<string, Color>> lines = new List<KeyValuePair<string, Color>> { new KeyValuePair<string, Color>("f   " + (k == 0 ? "DC" : FftMath.FrequencyText(k * spectrum.Step, spectrum.Step / 10)), UiTheme.Ink), new KeyValuePair<string, Color>(FftMath.LevelText(rms, unit, spectrum.Current), color) }; if (unit != LevelUnit.Rms) lines.Add(new KeyValuePair<string, Color>(FftMath.LevelText(rms, LevelUnit.Rms, spectrum.Current), UiTheme.Muted));
            using (Font font = new Font("Segoe UI", 9, FontStyle.Bold))
            {
                int row = TextRenderer.MeasureText("X", font).Height + (int)s, wide = lines.Max(l => TextRenderer.MeasureText(l.Key, font).Width) + (int)(12 * s), high = lines.Count * row + (int)(10 * s), gap = (int)(14 * s), bx = pointer.X + gap + wide > Width ? pointer.X - gap - wide : pointer.X + gap, by = Math.Max(0, Math.Min(Height - high - 1, pointer.Y - high / 2));
                using (GraphicsPath shape = UiTheme.Rounded(new RectangleF(bx, by, wide, high), 7 * s)) using (Brush fill = new SolidBrush(Color.FromArgb(238, UiTheme.Field))) using (Pen edge = new Pen(UiTheme.Border)) { g.FillPath(fill, shape); g.DrawPath(edge, shape); }
                for (int i = 0; i < lines.Count; i++) TextRenderer.DrawText(g, lines[i].Key, font, new Point(bx + (int)(6 * s), by + (int)(5 * s) + i * row), lines[i].Value);
            }
            g.Restore(state);
        }
    }

    /// <summary>
    /// A frequency as a number with a unit to choose beside it. Both orders work: number first or unit first. A new unit keeps
    /// the number, as on the keypad of an instrument. The unit follows by itself when the number would become unreadable.
    /// </summary>
    public sealed class FrequencyEntry : Control
    {
        private static readonly string[] Names = { "Hz", "kHz", "MHz" }; private static readonly double[] Factors = { 1, 1e3, 1e6 };
        private readonly FrequencyBox number = new FrequencyBox(); private readonly ThemeComboBox unit = new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, ItemHeight = 22 };
        private double value, step = 1, typed = Double.NaN; private bool filling;
        public event Action<double> Entered;
        public FrequencyEntry()
        {
            SetStyle(ControlStyles.Selectable, false); TabStop = false; unit.Items.AddRange(Names); unit.SelectedIndex = 0; Controls.Add(number); Controls.Add(unit); number.Taken += Take;
            unit.SelectedIndexChanged += (s, e) => { if (!filling) Take(number.Typed); }; unit.DropDownClosed += (s, e) => { if (unit.Focused) Later(number.Begin); }; number.Gone += Leave_; unit.LostFocus += (s, e) => Leave_();
        }
        private void Later(Action action) { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
        // Going from the number to its unit is not the end of the entry.
        private void Leave_() { Later(() => { if (!IsDisposed && !ContainsFocus) number.Take(); }); }
        internal double Value { get { return value; } }
        internal string Shown { get { return number.Text + (number.Text.Length == 0 ? "" : " " + unit.Text); } }
        internal void Type(string text, int newUnit = -1) { number.Write(text); if (newUnit >= 0 && newUnit != unit.SelectedIndex) unit.SelectedIndex = newUnit; else number.Take(); }
        private void Take(string text)
        {
            text = text.Trim(); bool plain = text.Length > 0 && !Char.IsLetter(text[text.Length - 1]); if (plain) text += Names[unit.SelectedIndex]; double hertz; bool good = FftMath.TryFrequency(text, out hertz); if (good) { typed = plain ? hertz : Double.NaN; Action<double> handler = Entered; if (handler != null) handler(hertz); } Display(); typed = Double.NaN;
        }
        /// <summary>Takes over what the graph shows now.</summary>
        public void Display(double hertz, double finest) { value = hertz; step = finest; Display(); }
        private void Display()
        {
            if (!Enabled) { number.Text = ""; return; } double shown = value / Factors[unit.SelectedIndex]; bool own = Math.Abs(value - typed) <= step / 2;
            if (value > 0 && !own && (shown < 0.1 || shown >= 1000)) { filling = true; unit.SelectedIndex = value >= 1e6 ? 2 : value >= 1e3 ? 1 : 0; filling = false; } number.Text = FftMath.NumberText(value, step, Factors[unit.SelectedIndex]);
        }
        private void Place() { int wide = 72 * DeviceDpi / 96, gap = 3 * DeviceDpi / 96; number.SetBounds(0, 0, Math.Max(10, Width - wide - gap), Height); unit.SetBounds(Width - wide, 0, wide, Height); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Display(); }
    }

    /// <summary>The number of an entry. Enter takes it over, Escape brings the old one back.</summary>
    public sealed class FrequencyBox : Control
    {
        private readonly TextBox edit = new TextBox { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right }; private string shown = ""; private bool entered;
        public event Action<string> Taken; public event Action Gone;
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string name, string list);
        public FrequencyBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; Controls.Add(edit); Cursor = Cursors.IBeam; edit.HandleCreated += (s, e) => SetWindowTheme(edit.Handle, "", ""); // as in AddressBox
            edit.GotFocus += (s, e) => { entered = true; Invalidate(); }; edit.LostFocus += (s, e) => { Invalidate(); if (Gone != null) Gone(); }; edit.MouseUp += (s, e) => { if (entered && edit.SelectionLength == 0) edit.SelectAll(); entered = false; };
            edit.KeyDown += (s, e) => { entered = false; if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Take(); edit.SelectAll(); } else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; edit.Text = shown; edit.SelectAll(); } };
        }
        /// <summary>The text of the program; one that is being typed is replaced as well, since the range it belonged to is gone.</summary>
        public override string Text { get { return edit.Text; } set { if (shown == value) return; shown = value; edit.Text = value; } }
        internal string Typed { get { return edit.Text; } }
        internal void Take() { string text = edit.Text; if (text == shown) return; edit.Text = shown; if (Taken != null) Taken(text); }
        internal void Write(string text) { edit.Text = text; }
        internal void Begin() { edit.Focus(); edit.SelectAll(); entered = false; }
        private void Place() { int pad = 8 * DeviceDpi / 96, high = edit.PreferredHeight; edit.SetBounds(pad, (Height - high) / 2, Math.Max(10, Width - 2 * pad), high); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Place(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); edit.Visible = Enabled; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Begin(); }
        protected override void OnPaint(PaintEventArgs e) { UiTheme.FillRounded(e.Graphics, this, Enabled ? UiTheme.Field : UiTheme.Disabled, !Enabled ? UiTheme.Disabled : edit.Focused ? UiTheme.Blue : UiTheme.Border, 7); }
    }
}
