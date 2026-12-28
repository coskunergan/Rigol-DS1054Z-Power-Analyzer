using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RigolPower
{
    public enum Tone { Ink, Muted, Accent, Warning, Danger, Success, Channel }

    /// <summary>
    /// Single line text that only repaints itself. The stock Label re-lays out its whole table on every text
    /// change (about 70 ms each here), which froze the window while connecting.
    /// </summary>
    public sealed class ThemeLabel : Control
    {
        private Tone tone;
        public int Channel { get; set; }
        public ContentAlignment TextAlign { get; set; }
        /// <summary>Only so many first characters have the tone, the rest is muted; 0 means the whole text.</summary>
        public int TonedLength { get; set; }
        public Tone Tone { get { return tone; } set { tone = value; ForeColor = CurrentColor; } }
        public ThemeLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            SetStyle(ControlStyles.Selectable, false); TabStop = false; TextAlign = ContentAlignment.MiddleLeft; AccessibleRole = AccessibleRole.StaticText;
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (TonedLength > 0 && TonedLength < Text.Length)
            {
                string head = Text.Substring(0, TonedLength); TextFormatFlags line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                int wide = TextRenderer.MeasureText(e.Graphics, head, Font, ClientSize, line | TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(e.Graphics, head, Font, ClientRectangle, ForeColor, line); TextRenderer.DrawText(e.Graphics, Text.Substring(TonedLength), Font, new Rectangle(wide, 0, Width - wide, Height), UiTheme.Muted, line | TextFormatFlags.EndEllipsis); return;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, (TextAlign == ContentAlignment.MiddleCenter ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left)
                | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        public Color CurrentColor
        {
            get
            {
                switch (tone)
                {
                    case Tone.Muted: return UiTheme.Muted;
                    case Tone.Accent: return UiTheme.Blue;
                    case Tone.Warning: return UiTheme.Orange;
                    case Tone.Danger: return UiTheme.Red;
                    case Tone.Success: return UiTheme.Green;
                    case Tone.Channel: return UiTheme.Channel(Channel);
                    default: return UiTheme.Ink;
                }
            }
        }
    }

    /// <summary>Rounded surface. Lines are thin separators at the given heights.</summary>
    public sealed class Card : Panel
    {
        public int[] Lines = new int[0];
        public Card() { DoubleBuffered = true; ResizeRedraw = true; } // the outline moves with the size; fixed cards cost nothing
        protected override void OnPaintBackground(PaintEventArgs e) { UiTheme.FillRounded(e.Graphics, this, BackColor, UiTheme.Grid, 10); }
        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = DeviceDpi / 96f; using (Pen pen = new Pen(UiTheme.Grid)) foreach (int y in Lines) e.Graphics.DrawLine(pen, 14 * scale, y * scale, Width - 14 * scale, y * scale);
        }
    }

    public enum ButtonRole { Normal, Success, Danger, Accent, Warning, Tab, Caption }

    public class UiButton : Button
    {
        private bool over, down, selected;
        public ButtonRole Role { get; set; }
        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }
        public UiButton() { DoubleBuffered = true; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; }
        public void ApplyTheme() { Invalidate(); }

        protected Color Background
        {
            get
            {
                if (!Enabled) return UiTheme.Disabled;
                if (Role == ButtonRole.Caption) return over ? UiTheme.FieldHover : Parent == null ? UiTheme.Window : Parent.BackColor;
                if (Role == ButtonRole.Tab) return selected ? UiTheme.Panel : over ? UiTheme.Field : UiTheme.Window;
                if (Role == ButtonRole.Normal) return down ? UiTheme.Border : over ? UiTheme.FieldHover : UiTheme.Field;
                Color color = Role == ButtonRole.Success ? UiTheme.Success : Role == ButtonRole.Danger ? UiTheme.Danger : Role == ButtonRole.Accent ? UiTheme.Accent : UiTheme.Warning;
                return down ? ControlPaint.Dark(color, 0.02f) : over ? ControlPaint.Light(color, 0.25f) : color;
            }
        }
        protected Color Foreground
        {
            get
            {
                if (!Enabled) return UiTheme.DisabledInk;
                if (Role == ButtonRole.Tab) return UiTheme.Dark ? Color.White : UiTheme.Ink;
                return Role == ButtonRole.Normal || Role == ButtonRole.Caption ? UiTheme.Ink : Color.White;
            }
        }
        /// <summary>Text starts after the glyph instead of being centered, for buttons stacked in a column.</summary>
        public bool TextLeft { get; set; }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); over = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); over = down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Color fill = Background; float scale = DeviceDpi / 96f;
            if (Role == ButtonRole.Caption) using (Brush brush = new SolidBrush(fill)) g.FillRectangle(brush, ClientRectangle);
            else UiTheme.FillRounded(g, this, fill, Focused && ShowFocusCues ? UiTheme.Blue : fill, 8);
            if (Role == ButtonRole.Tab && selected)
            {
                GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias; float w = 36 * scale, h = 3 * scale;
                using (GraphicsPath line = UiTheme.Rounded(new RectangleF((Width - w) / 2, Height - h - 1, w, h), h / 2)) using (Brush brush = new SolidBrush(UiTheme.Blue)) g.FillPath(brush, line); g.Restore(state);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Padding.Left, 0, Width - Padding.Horizontal, Height), Foreground,
                (TextLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public enum ActionGlyph { Connect, Disconnect, Search, Cancel, Camera, Record, Stop, Folder, Refresh, Play, One, Auto, ZoomIn, ZoomOut, Fit, Table, Help, Save, Document, Previous, Next }

    /// <summary>Button with a vector glyph that stays crisp at any display scale.</summary>
    public sealed class ActionButton : UiButton
    {
        public ActionGlyph Glyph { get; set; }
        public ActionButton() { Padding = new Padding(24, 0, 0, 0); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); Graphics g = e.Graphics; GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = DeviceDpi / 96f; g.TranslateTransform(12 * scale, Height / 2f - 9 * scale); g.ScaleTransform(scale, scale);
            using (Pen pen = new Pen(Foreground, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (Glyph == ActionGlyph.Search) { g.DrawEllipse(pen, 0, 0, 12, 12); g.DrawLine(pen, 11, 11, 17, 17); }
                else if (Glyph == ActionGlyph.Cancel) { g.DrawEllipse(pen, 0, 0, 17, 17); g.DrawLine(pen, 5, 5, 12, 12); g.DrawLine(pen, 12, 5, 5, 12); }
                else if (Glyph == ActionGlyph.Camera) { using (GraphicsPath body = UiTheme.Rounded(new RectangleF(0, 4, 18, 12), 2.5f)) g.DrawPath(pen, body); g.DrawLine(pen, 6, 2, 12, 2); g.DrawEllipse(pen, 6, 7, 6, 6); }
                else if (Glyph == ActionGlyph.Record) { g.DrawEllipse(pen, 1, 1, 16, 16); using (Brush dot = new SolidBrush(Foreground)) g.FillEllipse(dot, 5, 5, 8, 8); }
                else if (Glyph == ActionGlyph.Stop) { using (GraphicsPath body = UiTheme.Rounded(new RectangleF(3, 3, 12, 12), 2)) using (Brush fill = new SolidBrush(Foreground)) g.FillPath(fill, body); }
                else if (Glyph == ActionGlyph.Play) { pen.LineJoin = LineJoin.Round; using (Brush fill = new SolidBrush(Foreground)) g.FillPolygon(fill, new[] { new PointF(4, 2), new PointF(16, 9), new PointF(4, 16) }); g.DrawPolygon(pen, new[] { new PointF(4, 2), new PointF(16, 9), new PointF(4, 16) }); }
                else if (Glyph == ActionGlyph.One) { g.DrawEllipse(pen, 0.5f, 0.5f, 17, 17); g.DrawLines(pen, new[] { new PointF(7, 6.5f), new PointF(9.5f, 5), new PointF(9.5f, 13) }); }
                else if (Glyph == ActionGlyph.Auto) { g.DrawLine(pen, 1, 17, 11, 7); g.DrawLine(pen, 13, 1, 13, 4); g.DrawLine(pen, 13, 9, 13, 12); g.DrawLine(pen, 7.5f, 6.5f, 10, 6.5f); g.DrawLine(pen, 15.5f, 6.5f, 18, 6.5f); }
                else if (Glyph == ActionGlyph.ZoomIn || Glyph == ActionGlyph.ZoomOut) { g.DrawEllipse(pen, 0, 0, 13, 13); g.DrawLine(pen, 11.5f, 11.5f, 17, 17); g.DrawLine(pen, 3.5f, 6.5f, 9.5f, 6.5f); if (Glyph == ActionGlyph.ZoomIn) g.DrawLine(pen, 6.5f, 3.5f, 6.5f, 9.5f); }
                else if (Glyph == ActionGlyph.Fit) { g.DrawLine(pen, 1, 2, 1, 16); g.DrawLine(pen, 17, 2, 17, 16); g.DrawLine(pen, 4, 9, 14, 9); g.DrawLines(pen, new[] { new PointF(6.5f, 6), new PointF(4, 9), new PointF(6.5f, 12) }); g.DrawLines(pen, new[] { new PointF(11.5f, 6), new PointF(14, 9), new PointF(11.5f, 12) }); }
                else if (Glyph == ActionGlyph.Table) { using (GraphicsPath body = UiTheme.Rounded(new RectangleF(0, 1, 18, 16), 2)) g.DrawPath(pen, body); g.DrawLine(pen, 0, 6, 18, 6); g.DrawLine(pen, 0, 11.5f, 18, 11.5f); g.DrawLine(pen, 6, 1, 6, 17); }
                else if (Glyph == ActionGlyph.Help) { g.DrawEllipse(pen, 0.5f, 0.5f, 17, 17); g.DrawArc(pen, 6, 4, 6, 6, 180, 200); g.DrawLine(pen, 9, 9.8f, 9, 10.6f); g.DrawLine(pen, 9, 13.6f, 9, 13.7f); }
                else if (Glyph == ActionGlyph.Save) { pen.LineJoin = LineJoin.Round; g.DrawPolygon(pen, new[] { new PointF(1, 1), new PointF(13, 1), new PointF(17, 5), new PointF(17, 17), new PointF(1, 17) }); g.DrawLines(pen, new[] { new PointF(5, 1), new PointF(5, 6), new PointF(12, 6), new PointF(12, 1) }); g.DrawLines(pen, new[] { new PointF(4.5f, 17), new PointF(4.5f, 11), new PointF(13.5f, 11), new PointF(13.5f, 17) }); }
                else if (Glyph == ActionGlyph.Document) { pen.LineJoin = LineJoin.Round; g.DrawPolygon(pen, new[] { new PointF(2, 0.5f), new PointF(11, 0.5f), new PointF(16, 5.5f), new PointF(16, 17.5f), new PointF(2, 17.5f) }); g.DrawLine(pen, 5.5f, 9, 12.5f, 9); g.DrawLine(pen, 5.5f, 13, 12.5f, 13); }
                else if (Glyph == ActionGlyph.Previous || Glyph == ActionGlyph.Next) { bool next = Glyph == ActionGlyph.Next; pen.LineJoin = LineJoin.Round; g.DrawLines(pen, next ? new[] { new PointF(6, 3), new PointF(12, 9), new PointF(6, 15) } : new[] { new PointF(12, 3), new PointF(6, 9), new PointF(12, 15) }); }
                else if (Glyph == ActionGlyph.Folder) { pen.LineJoin = LineJoin.Round; g.DrawPolygon(pen, new[] { new PointF(0, 3), new PointF(6, 3), new PointF(8, 6), new PointF(18, 6), new PointF(18, 16), new PointF(0, 16) }); }
                else if (Glyph == ActionGlyph.Refresh) { g.DrawArc(pen, 2, 2, 14, 14, -40, 290); g.DrawLines(pen, new[] { new PointF(15.5f, 0.5f), new PointF(15, 5), new PointF(10.5f, 4.8f) }); }
                else
                {
                    g.DrawLine(pen, 0, 5, 6, 5); g.DrawLine(pen, 0, 12, 6, 12); g.DrawLine(pen, 6, 5, 6, 12);
                    g.DrawLine(pen, 13, 5, 19, 5); g.DrawLine(pen, 13, 12, 19, 12); g.DrawLine(pen, 13, 5, 13, 12);
                    if (Glyph == ActionGlyph.Disconnect) g.DrawLine(pen, 7, 3, 12, 14); else g.DrawLine(pen, 6, 8.5f, 13, 8.5f);
                }
            }
            g.Restore(state);
        }
    }

    /// <summary>Context menu in the colours of the program.</summary>
    public sealed class ThemeMenu : ContextMenuStrip
    {
        private sealed class Colours : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return UiTheme.Field; } }
            public override Color MenuBorder { get { return UiTheme.Border; } }
            public override Color MenuItemBorder { get { return UiTheme.Accent; } }
            public override Color MenuItemSelected { get { return UiTheme.FieldHover; } }
        }
        private sealed class Painter : ToolStripProfessionalRenderer
        {
            public Painter() : base(new Colours()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? UiTheme.Ink : UiTheme.DisabledInk; base.OnRenderItemText(e); }
        }
        public ThemeMenu() { Renderer = new Painter(); ShowImageMargin = false; Font = new Font("Segoe UI", 9.5f); }
        public ToolStripItem Add(string key, Action action) { ToolStripItem item = Items.Add(key, null, (s, e) => action()); item.Name = key; item.Padding = new Padding(4, 4, 4, 4); return item; }
        protected override void OnOpening(System.ComponentModel.CancelEventArgs e) { foreach (ToolStripItem item in Items) item.Text = I18n.T(item.Name); base.OnOpening(e); }
    }

    public enum CaptionKind { Minimize, Maximize, Close }

    public sealed class CaptionButton : UiButton
    {
        public CaptionKind Kind { get; set; }
        public bool IsMaximized { get; set; }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); inside = true; }
        protected override void OnMouseLeave(EventArgs e) { inside = false; base.OnMouseLeave(e); }
        private bool inside;
        public CaptionButton() { Role = ButtonRole.Caption; TabStop = false; Cursor = Cursors.Default; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); Graphics g = e.Graphics; GraphicsState state = g.Save(); bool red = inside && Kind == CaptionKind.Close; if (red) g.Clear(UiTheme.Danger);
            float scale = DeviceDpi / 96f; g.TranslateTransform(Width / 2f - 5 * scale, Height / 2f - 5 * scale); g.ScaleTransform(scale, scale);
            using (Pen pen = new Pen(red ? Color.White : UiTheme.Ink, 1.2f))
            {
                if (Kind == CaptionKind.Minimize) g.DrawLine(pen, 0, 6, 10, 6);
                else if (Kind == CaptionKind.Close) { g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawLine(pen, 1, 1, 9, 9); g.DrawLine(pen, 9, 1, 1, 9); }
                else if (IsMaximized) { g.DrawRectangle(pen, 3, 0, 7, 7); using (Brush fill = new SolidBrush(Background)) g.FillRectangle(fill, 0, 3, 7, 7); g.DrawRectangle(pen, 0, 3, 7, 7); }
                else g.DrawRectangle(pen, 0, 0, 10, 10);
            }
            g.Restore(state);
        }
    }

    public sealed class ThemeComboBox : ComboBox
    {
        // The program draws the closed box completely and in one step. Letting Windows draw its own box first and painting
        // over it showed the old look for a moment whenever the pointer entered or left.
        public ThemeComboBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DrawMode = DrawMode.OwnerDrawFixed; FlatStyle = FlatStyle.Flat; ItemHeight = 24; Cursor = Cursors.Hand;
        }
        private bool over;
        private void Light(bool on) { if (over == on) return; over = on; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Light(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Light(false); }
        protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Light(ClientRectangle.Contains(PointToClient(MousePosition))); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; int arrow = SystemInformation.VerticalScrollBarWidth + 1; float scale = DeviceDpi / 96f;
            UiTheme.FillRounded(g, this, !Enabled ? UiTheme.Disabled : over || DroppedDown ? UiTheme.FieldHover : UiTheme.Field, !Enabled ? UiTheme.Disabled : ContainsFocus ? UiTheme.Blue : UiTheme.Border, 7);
            if (SelectedIndex >= 0) DrawText(g, SelectedIndex, new Rectangle(3, 3, Width - arrow - 6, Height - 6), Enabled ? UiTheme.Ink : UiTheme.DisabledInk);
            g.SmoothingMode = SmoothingMode.AntiAlias; float x = Width - arrow / 2f - 1, y = Height / 2f;
            using (Pen pen = new Pen(Enabled ? UiTheme.Ink : UiTheme.DisabledInk, 1.5f * scale))
                g.DrawLines(pen, new[] { new PointF(x - 4 * scale, y - 2 * scale), new PointF(x, y + 2 * scale), new PointF(x + 4 * scale, y - 2 * scale) });
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.ComboBoxEdit) == 0 && (e.State & DrawItemState.Selected) != 0;
            using (Brush fill = new SolidBrush(selected ? UiTheme.Accent : UiTheme.Field)) e.Graphics.FillRectangle(fill, e.Bounds);
            DrawText(e.Graphics, e.Index, e.Bounds, selected ? Color.White : Enabled ? UiTheme.Ink : UiTheme.Muted);
        }
        private void DrawText(Graphics g, int index, Rectangle place, Color color)
        {
            TextRenderer.DrawText(g, GetItemText(Items[index]), Font, Rectangle.Inflate(place, -6, 0), color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Check box drawn as a small on/off switch.</summary>
    public sealed class SwitchBox : CheckBox
    {
        public SwitchBox() { AutoSize = false; Cursor = Cursors.Hand; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; float scale = DeviceDpi / 96f, w = 34 * scale, h = 18 * scale, y = (Height - h) / 2, gap = 3 * scale;
            using (Brush back = new SolidBrush(Parent == null ? UiTheme.Panel : Parent.BackColor)) g.FillRectangle(back, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath track = UiTheme.Rounded(new RectangleF(0.5f, y, w, h), h / 2)) using (Brush fill = new SolidBrush(Checked ? UiTheme.Accent : UiTheme.Border)) { g.FillPath(fill, track); if (Focused && ShowFocusCues) using (Pen ring = new Pen(UiTheme.Blue)) g.DrawPath(ring, track); }
            g.FillEllipse(Brushes.White, (Checked ? w - h : 0) + gap + 0.5f, y + gap, h - 2 * gap, h - 2 * gap);
            int left = (int)(w + 9 * scale); TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Width - left, Height), UiTheme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public sealed class ThemeSwitch : Control
    {
        private bool on, pressed, moved;
        private int downX;
        public event EventHandler CheckedChanged;
        public bool Checked { get { return on; } set { if (on == value) return; on = value; Invalidate(); EventHandler handler = CheckedChanged; if (handler != null) handler(this, EventArgs.Empty); } }
        // "Açık" already means "On" for channels, so the light theme needs its own translation.
        public string StateText { get { return on ? I18n.T("Koyu") : I18n.English ? "Light" : "Açık"; } }
        public ThemeSwitch()
        {
            Size = new Size(68, 20); Cursor = Cursors.Hand; DoubleBuffered = true; TabStop = true; AccessibleRole = AccessibleRole.CheckButton;
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, false); // otherwise the second of two quick clicks is lost
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Rectangle track = new Rectangle(2, 2, Width - 4, Height - 4); int d = track.Height - 2;
            using (Pen line = new Pen(on ? Color.FromArgb(53, 135, 225) : Color.FromArgb(166, 180, 198), track.Height) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(line, track.Left + track.Height / 2, track.Top + track.Height / 2, track.Right - track.Height / 2, track.Top + track.Height / 2);
            g.FillEllipse(Brushes.White, on ? track.Right - d - 1 : track.Left + 1, track.Top + 1, d, d);
            Rectangle label = new Rectangle(on ? track.Left + 3 : track.Left + d + 3, track.Top, track.Width - d - 7, track.Height);
            using (Font font = new Font("Segoe UI", 8, FontStyle.Bold))
                TextRenderer.DrawText(g, StateText, font, label, on ? Color.White : Color.FromArgb(35, 52, 73), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        // Same behavior as the UNI-T program: a click anywhere toggles, dragging sets the side under the pointer.
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); pressed = true; moved = false; downX = e.X; }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (pressed && (moved || Math.Abs(e.X - downX) > 6)) { moved = true; Checked = e.X >= Width / 2; } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && pressed) { pressed = false; if (!moved) Checked = !Checked; } }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; } }
    }
}
