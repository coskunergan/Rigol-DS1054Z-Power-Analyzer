using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>What both views show; they only draw it.</summary>
    public sealed class HarmonicData
    {
        public PowerResult Result; public SignalResult Signal; public HarmonicCheck Check; public bool Percent; public int Orders;
        public bool Ready { get { return Signal != null && Signal.Alternating; } }
        public int Count { get { return Ready ? Math.Min(Orders, Signal.Harmonics.Length) : 0; } }
        public string Unit { get { return Signal == Result.Voltage ? "V" : "A"; } }
        public Color Color { get { return UiTheme.Channel(Signal.Wave.Channel); } }
        public double Shown(double rms) { return Percent ? rms / Signal.Fundamental * 100 : rms; }
        public string Text(double rms) { return Double.IsNaN(rms) ? "—" : Percent ? "% " + (rms / Signal.Fundamental * 100).ToString("0.00", I18n.Culture) : Units.Four(rms, Unit); }
        public string AngleText(int n) { double a = HarmonicLimits.Angle(Result, Signal, n); return Double.IsNaN(a) ? "—" : a.ToString("0.0", I18n.Culture) + "°"; }
    }

    /// <summary>Bars of the harmonics with the limit of each as a mark. The fundamental is cut off so that the others stay readable.</summary>
    public sealed class HarmonicView : Control
    {
        private HarmonicData data = new HarmonicData();
        private int pointed, selected; private RectangleF area;
        public bool Demo, Logarithmic; public string Message = "";
        public event EventHandler SelectionChanged;
        public HarmonicData Data { get { return data; } set { data = value; Invalidate(); } }
        /// <summary>Chosen harmonic, 0 for none.</summary>
        public int Selected { get { return selected; } set { if (selected == value) return; selected = value; Invalidate(); EventHandler handler = SelectionChanged; if (handler != null) handler(this, EventArgs.Empty); } }
        public HarmonicView() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }

        private int At(int x) { if (data.Count == 0 || x < area.Left || x >= area.Right) return 0; return Math.Min(data.Count, 1 + (int)((x - area.Left) / area.Width * data.Count)); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int now = At(e.X); if (now != pointed) { pointed = now; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointed = 0; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { int now = At(e.X); Selected = now == selected ? 0 : now; } }
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); int was = pointed; pointed = 0; using (Graphics g = Graphics.FromImage(picture)) Draw(g); pointed = was; return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); if (pointed > 0 && pointed <= data.Count) Pointed(e.Graphics, DeviceDpi / 96f); }

        private void Draw(Graphics g)
        {
            float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); area = RectangleF.Empty; int count = data.Count;
            if (count == 0) { WaveView.Watermark(g, Demo, Width, Height, s); TextRenderer.DrawText(g, Message, Font, ClientRectangle, UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak); return; }
            area = RectangleF.FromLTRB(56 * s, 18 * s, Width - 12 * s, Height - 20 * s); if (area.Width < 40 || area.Height < 30) return;
            double[] value = Enumerable.Range(0, count).Select(k => data.Shown(data.Signal.Harmonics[k])).ToArray(), limit = Enumerable.Range(0, count).Select(k => data.Shown(data.Check.Limits[k])).ToArray();
            double most = value.Skip(1).DefaultIfEmpty(0).Max(); double limits = limit.Where(x => !Double.IsNaN(x)).DefaultIfEmpty(0).Max(); if (limits < 4 * most) most = Math.Max(most, limits); // far away limits would flatten the bars
            double floor = data.Shown(data.Signal.Fundamental) * 1e-3, top; Func<double, float> y;
            if (Logarithmic) { double up = Math.Pow(10, Math.Ceiling(Math.Log10(value[0]) - 1e-9)), down = Math.Pow(10, Math.Floor(Math.Log10(floor) + 1e-9)), decades = Math.Log10(up / down); top = up; floor = down; y = v => area.Bottom - (float)(Math.Max(0, Math.Min(1, Math.Log10(Math.Max(v, down) / down) / decades))) * area.Height; }
            else { top = WaveView.Nice(Math.Max(most * 1.02, floor)); y = v => area.Bottom - (float)Math.Max(0, Math.Min(1, v / top)) * area.Height; }

            using (Font small = new Font("Segoe UI", 8)) using (Pen line = new Pen(UiTheme.Grid))
            {
                List<double> ticks = new List<double>(); if (Logarithmic) for (double t = floor; t <= top * 1.001; t *= 10) ticks.Add(t); else for (int k = 0; k <= 4; k++) ticks.Add(top * k / 4);
                foreach (double t in ticks) { float at = y(t); g.DrawLine(line, area.Left, at, area.Right, at); string text = t == 0 ? "0" : data.Percent ? "% " + t.ToString("0.##", I18n.Culture) : Units.Format(t, data.Unit); Size size = TextRenderer.MeasureText(text, small); TextRenderer.DrawText(g, text, small, new Point((int)(area.Left - size.Width), (int)(at - size.Height / 2f)), UiTheme.Muted); }
                float wide = area.Width / count, bar = Math.Max(1, Math.Min(26 * s, wide * 0.62f)); int step = new[] { 1, 2, 5, 10, 20 }.First(n => n == 20 || n * wide >= 22 * s);
                for (int k = 0; k < count; k++)
                {
                    int n = k + 1; float x = area.Left + (k + 0.5f) * wide, at = y(value[k]); if (n == selected || n == pointed) using (Brush glow = new SolidBrush(UiTheme.Field)) g.FillRectangle(glow, area.Left + k * wide, area.Top, wide, area.Height);
                    bool failed = data.Check.States[k] == LimitState.Fail; using (Brush fill = new SolidBrush(failed ? UiTheme.Red : k == 0 ? Color.FromArgb(110, data.Color) : data.Color)) g.FillRectangle(fill, x - bar / 2, at, bar, Math.Max(value[k] > floor ? 1 : 0, area.Bottom - at));
                    if (!Double.IsNaN(limit[k]) && limit[k] <= top) using (Pen mark = new Pen(UiTheme.Orange, 2 * s)) g.DrawLine(mark, x - Math.Max(bar, wide * 0.86f) / 2, y(limit[k]), x + Math.Max(bar, wide * 0.86f) / 2, y(limit[k]));
                    if (n == 1 || (step == 1 ? true : n % step == 0)) TextRenderer.DrawText(g, n.ToString(), small, new Rectangle((int)(x - 20 * s), (int)(area.Bottom + 2 * s), (int)(40 * s), (int)(16 * s)), UiTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
                }
                if (value[0] > top) TextRenderer.DrawText(g, data.Text(data.Signal.Fundamental) + "  ↑", small, new Point((int)(area.Left + 0.5f * wide - bar / 2), (int)(1 * s)), data.Color, TextFormatFlags.NoPadding); // the bar goes on
            }
            WaveView.Watermark(g, Demo, Width, Height, s);
        }
        private void Pointed(Graphics g, float s)
        {
            int n = pointed; HarmonicData d = data; double rms = d.Signal.Harmonics[n - 1], limit = d.Check.Limits[n - 1]; List<KeyValuePair<string, Color>> lines = new List<KeyValuePair<string, Color>>();
            Action<string, Color> add = (text, color) => lines.Add(new KeyValuePair<string, Color>(text, color)); add(String.Format(I18n.T("{0}. Harmonik"), n) + "   " + Units.Four(n * d.Result.Frequency, "Hz"), UiTheme.Ink); add(Units.Four(rms, d.Unit) + "   % " + (rms / d.Signal.Fundamental * 100).ToString("0.00", I18n.Culture), d.Color); add(I18n.T("Açı") + "   " + d.AngleText(n), UiTheme.Muted);
            if (!Double.IsNaN(limit)) add(I18n.T("Sınır") + "   " + d.Text(limit), d.Check.States[n - 1] == LimitState.Fail ? UiTheme.Red : UiTheme.Orange);
            using (Font font = new Font("Segoe UI", 9, FontStyle.Bold))
            {
                int row = TextRenderer.MeasureText("X", font).Height + (int)s, wide = lines.Max(l => TextRenderer.MeasureText(l.Key, font).Width) + (int)(12 * s), high = lines.Count * row + (int)(10 * s); float x = area.Left + (n - 0.5f) * area.Width / d.Count; int bx = x + 16 * s + wide > Width ? (int)(x - 16 * s - wide) : (int)(x + 16 * s), by = (int)(area.Top + 4 * s);
                GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; using (GraphicsPath shape = UiTheme.Rounded(new RectangleF(bx, by, wide, high), 7 * s)) using (Brush fill = new SolidBrush(Color.FromArgb(238, UiTheme.Field))) using (Pen edge = new Pen(UiTheme.Border)) { g.FillPath(fill, shape); g.DrawPath(edge, shape); }
                for (int k = 0; k < lines.Count; k++) TextRenderer.DrawText(g, lines[k].Key, font, new Point(bx + (int)(6 * s), by + (int)(5 * s) + k * row), lines[k].Value); g.Restore(state);
            }
        }
    }

    /// <summary>One row per harmonic; scrolls with the wheel or its own bar in the colours of the program.</summary>
    public sealed class HarmonicTable : Control
    {
        private static readonly string[] Heads = { "Sıra", "Frekans", "RMS", "%", "Açı", "Sınır", "" };
        private static readonly int[] Edges = { 0, 34, 104, 172, 222, 278, 346, 368 };
        private HarmonicData data = new HarmonicData(); private int first, selected, grab = -1, grabFirst;
        public event EventHandler SelectionChanged;
        public HarmonicData Data { get { return data; } set { data = value; Scroll(first); Invalidate(); } }
        public int Selected { get { return selected; } set { if (selected == value) return; selected = value; if (value > 0 && (value - 1 < first || value - 1 >= first + Shown)) Scroll(value - 1 - Shown / 2); Invalidate(); EventHandler handler = SelectionChanged; if (handler != null) handler(this, EventArgs.Empty); } }
        public HarmonicTable() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = false; }

        private float S { get { return DeviceDpi / 96f; } }
        private int RowHeight { get { return (int)(21 * S); } }
        private int Head { get { return (int)(26 * S); } }
        private int Rows { get { return Math.Max(1, (Height - Head) / RowHeight); } }
        // A wide table continues in further columns to the right.
        private int BlocksFor(int width) { return Math.Max(1, (int)((width - 10 * S) / ((Edges[Edges.Length - 1] + 4) * S))); }
        private int Blocks { get { return BlocksFor(Width); } }
        private int BlockWidth { get { return (int)((Width - 10 * S) / Blocks); } }
        private int Shown { get { return Rows * Blocks; } }
        /// <summary>Height at which every row is visible.</summary>
        public int HeightFor(int width) { int blocks = BlocksFor(width); return Head + Math.Max(1, (data.Count + blocks - 1) / blocks) * RowHeight; }
        public int First { get { return first; } }
        public void Scroll(int to) { first = Math.Max(0, Math.Min(data.Count - Shown, to)); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Scroll(first); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); HandledMouseEventArgs handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true; Scroll(first - Math.Sign(e.Delta) * 3); }
        private RectangleF Thumb() { int n = data.Count; if (n <= Shown) return RectangleF.Empty; float track = Height - Head, high = Math.Max(24 * S, track * Shown / n); return new RectangleF(Width - 7 * S, Head + (track - high) * first / (n - Shown), 6 * S, high); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); RectangleF thumb = Thumb();
            if (!thumb.IsEmpty && e.X >= Width - 12 * S) { if (e.Y < thumb.Top || e.Y > thumb.Bottom) Scroll((int)((e.Y - Head - thumb.Height / 2) / (Height - Head - thumb.Height) * (data.Count - Shown))); grab = e.Y; grabFirst = first; return; }
            int row = (e.Y - Head) / RowHeight, n = e.Y < Head || row >= Rows ? 0 : first + Math.Min(Blocks - 1, e.X / BlockWidth) * Rows + row + 1; if (n > 0 && n <= data.Count) Selected = n == selected ? 0 : n;
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (grab >= 0) Scroll(grabFirst + (int)Math.Round((e.Y - grab) / Math.Max(1, Height - Head - Thumb().Height) * (data.Count - Shown))); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); grab = -1; }
        public Bitmap Picture() { Bitmap picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height)); int was = first; first = 0; using (Graphics g = Graphics.FromImage(picture)) Draw(g); first = was; return picture; }
        protected override void OnPaint(PaintEventArgs e) { Draw(e.Graphics); }

        private void Draw(Graphics g)
        {
            float s = S; g.Clear(UiTheme.Panel); TextFormatFlags right = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            using (Font head = new Font("Segoe UI", 8.5f)) using (Font font = new Font("Segoe UI", 9)) using (Font bold = new Font("Segoe UI", 9, FontStyle.Bold)) using (Pen line = new Pen(UiTheme.Grid))
            {
                int left = 0, wide = (int)(Edges[Edges.Length - 1] * s); Func<int, int, int, Rectangle> cell = (c, top, high) => Rectangle.FromLTRB(left + (int)(Edges[c] * s), top, left + (int)(Edges[c + 1] * s) - (int)(4 * s), top + high);
                for (int b = 0; b < Blocks; b++) { left = b * BlockWidth; for (int c = 0; c < Heads.Length; c++) TextRenderer.DrawText(g, I18n.T(Heads[c]), head, cell(c, 0, Head), UiTheme.Muted, right); g.DrawLine(line, left, Head - 1, left + wide, Head - 1); }
                for (int k = first; k < data.Count && k < first + Shown; k++)
                {
                    int n = k + 1, top = Head + (k - first) % Rows * RowHeight; left = (k - first) / Rows * BlockWidth; if (n == selected) using (Brush back = new SolidBrush(UiTheme.FieldHover)) g.FillRectangle(back, left, top, wide, RowHeight); else if ((k - first) % Rows % 2 == 1) using (Brush back = new SolidBrush(Color.FromArgb(110, UiTheme.Field))) g.FillRectangle(back, left, top, wide, RowHeight);
                    double rms = data.Signal.Harmonics[k]; LimitState state = data.Check.States[k]; bool failed = state == LimitState.Fail; Color ink = failed ? UiTheme.Red : UiTheme.Ink;
                    string[] text = { n.ToString(), Units.Four(n * data.Result.Frequency, "Hz"), Units.Four(rms, data.Unit), (rms / data.Signal.Fundamental * 100).ToString("0.00", I18n.Culture), data.AngleText(n), data.Text(data.Check.Limits[k]) };
                    for (int c = 0; c < text.Length; c++) TextRenderer.DrawText(g, text[c], c == 0 || failed ? bold : font, cell(c, top, RowHeight), c == 1 || c == 4 || c == 5 ? (failed && c == 5 ? ink : UiTheme.Muted) : ink, right);
                    if (state != LimitState.None) TextRenderer.DrawText(g, failed ? "✕" : "✓", bold, cell(6, top, RowHeight), failed ? UiTheme.Red : state == LimitState.Ignored ? UiTheme.Muted : UiTheme.Green, right);
                }
            }
            RectangleF thumb = Thumb(); if (!thumb.IsEmpty) { g.SmoothingMode = SmoothingMode.AntiAlias; using (GraphicsPath shape = UiTheme.Rounded(thumb, 3 * s)) using (Brush fill = new SolidBrush(UiTheme.Border)) g.FillPath(fill, shape); }
        }
    }
}
