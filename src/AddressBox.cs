using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// Text field with a list of suggestions. Windows erases and redraws a themed text field whenever the pointer enters or
    /// leaves it, and the stock combo box redrew itself as a whole with it, which flickered. Here the field has no theme.
    /// </summary>
    public sealed class AddressBox : Control
    {
        private readonly TextBox edit = new TextBox { BorderStyle = BorderStyle.None };
        private readonly ThemeMenu list = new ThemeMenu();
        private bool entered; private DateTime closed;
        public readonly List<string> Items = new List<string>();
        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string name, string list);
        public AddressBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; Controls.Add(edit);
            edit.HandleCreated += (s, e) => SetWindowTheme(edit.Handle, "", "");
            edit.GotFocus += (s, e) => { entered = true; Invalidate(); }; edit.LostFocus += (s, e) => Invalidate(); edit.TextChanged += (s, e) => { OnTextChanged(e); if (!edit.Visible) Invalidate(); };
            edit.MouseUp += (s, e) => { if (entered && edit.SelectionLength == 0) edit.SelectAll(); entered = false; }; // the first click marks everything, so that a new address can be typed at once
            edit.KeyDown += (s, e) => { entered = false; if (e.KeyCode == Keys.Down || e.KeyCode == Keys.F4) { e.Handled = true; Open(); } else OnKeyDown(e); }; list.Closed += (s, e) => closed = DateTime.UtcNow;
        }
        public override string Text { get { return edit.Text; } set { edit.Text = value; edit.Select(0, 0); } }
        private int Arrow { get { return 26 * DeviceDpi / 96; } }
        private void Place() { int pad = 9 * DeviceDpi / 96, high = edit.PreferredHeight; edit.SetBounds(pad, (Height - high) / 2, Math.Max(10, Width - pad - Arrow), high); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Place(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Place(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); edit.Visible = Enabled; Invalidate(); } // Windows draws a disabled text box in its own grey
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); Cursor wanted = e.X >= Width - Arrow ? Cursors.Hand : Cursors.IBeam; if (Cursor != wanted) Cursor = wanted; }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; edit.Focus(); entered = false; if (e.X >= Width - Arrow) Open(); }
        protected override void Dispose(bool disposing) { if (disposing) list.Dispose(); base.Dispose(disposing); }
        private void Open()
        {
            if ((DateTime.UtcNow - closed).TotalMilliseconds < 200) return; // the click on the arrow has just closed it
            list.Items.Clear(); foreach (string item in Items) { string text = item; ToolStripItem row = list.Add(text, () => { Text = text; edit.Focus(); }); row.AutoSize = false; row.Size = new Size(Width - 2, 28 * DeviceDpi / 96); } if (list.Items.Count > 0) list.Show(this, 0, Height + 2);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            float s = DeviceDpi / 96f; UiTheme.FillRounded(e.Graphics, this, UiTheme.Field, edit.Focused ? UiTheme.Blue : UiTheme.Border, 7);
            if (!Enabled) TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle((int)(9 * s), 0, Width - Arrow, Height), UiTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; float x = Width - 13 * s, y = Height / 2f; using (Pen pen = new Pen(Enabled ? UiTheme.Ink : UiTheme.Muted, 1.5f * s)) e.Graphics.DrawLines(pen, new[] { new PointF(x - 4 * s, y - 2 * s), new PointF(x, y + 2 * s), new PointF(x + 4 * s, y - 2 * s) });
        }
    }
}