using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>Panel that lets the window underneath handle the mouse along the window edge, so the window can be resized there.</summary>
    public class EdgePanel : Panel
    {
        protected override void WndProc(ref Message m)
        {
            if (!PassToFrame(this, ref m)) base.WndProc(ref m);
        }
        public static bool PassToFrame(Control control, ref Message m)
        {
            WindowFrame frame = m.Msg == 0x84 ? control.FindForm() as WindowFrame : null;
            if (frame == null || frame.EdgeAt(m.LParam) == 0) return false;
            m.Result = new IntPtr(-1); return true;
        }
    }
    public sealed class EdgeLabel : Label
    {
        protected override void WndProc(ref Message m) { if (!EdgePanel.PassToFrame(this, ref m)) base.WndProc(ref m); }
    }

    /// <summary>Visible handle in the bottom right corner.</summary>
    public sealed class SizeGrip : EdgePanel
    {
        public const int Side = 24;
        public SizeGrip() { Size = new Size(Side, Side); DoubleBuffered = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = DeviceDpi / 96f; float dot = 2.6f * scale, step = 5 * scale; e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (Brush brush = new SolidBrush(UiTheme.Muted))
                for (int row = 0; row < 3; row++) for (int column = 0; column <= row; column++)
                    e.Graphics.FillEllipse(brush, Width - 6 * scale - column * step, Height - 6 * scale - (2 - row) * step, dot, dot);
        }
    }

    /// <summary>Borderless window with its own caption bar, theme switch and language picker (same look as the UNI-T program).</summary>
    public class WindowFrame : Form
    {
        private const int CaptionHeight = 34;
        protected readonly Panel ContentHost = new EdgePanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        protected readonly ThemeSwitch ThemeToggle = new ThemeSwitch();
        protected readonly ComboBox LanguagePicker = new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 58, ItemHeight = 18, Font = new Font("Segoe UI", 8) };
        private readonly Panel caption = new EdgePanel { Dock = DockStyle.Top, Height = CaptionHeight };
        private readonly Label captionText = new EdgeLabel { Dock = DockStyle.Fill, Padding = new Padding(33, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9), AutoEllipsis = true };
        private readonly CaptionButton minimize = new CaptionButton { Kind = CaptionKind.Minimize, AccessibleName = "Minimize" }, maximize = new CaptionButton { Kind = CaptionKind.Maximize, AccessibleName = "Maximize / Restore" }, close = new CaptionButton { Kind = CaptionKind.Close, AccessibleName = "Close" };
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        public WindowFrame()
        {
            FormBorderStyle = FormBorderStyle.None; Padding = new Padding(1);
            Panel buttons = new Panel { Dock = DockStyle.Right, Size = new Size(262, CaptionHeight) };
            LanguagePicker.Items.AddRange(new object[] { "TR", "EN" }); LanguagePicker.Location = new Point(0, 5); ThemeToggle.Location = new Point(64, 7); int x = 142;
            buttons.Controls.Add(LanguagePicker); buttons.Controls.Add(ThemeToggle);
            foreach (CaptionButton button in new[] { minimize, maximize, close }) { button.Bounds = new Rectangle(x, 0, 40, CaptionHeight); x += 40; buttons.Controls.Add(button); }
            minimize.Click += (s, e) => WindowState = FormWindowState.Minimized; maximize.Click += (s, e) => ToggleMaximized(); close.Click += (s, e) => Close();
            captionText.Paint += (s, e) => { if (Icon != null) { int size = 18 * DeviceDpi / 96; e.Graphics.DrawIcon(Icon, new Rectangle(size / 2, (captionText.Height - size) / 2, size, size)); } };
            captionText.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left && e.Clicks == 1) { ReleaseCapture(); SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero); } };
            captionText.DoubleClick += (s, e) => ToggleMaximized();
            caption.Controls.Add(captionText); caption.Controls.Add(buttons);
            Controls.Add(ContentHost); Controls.Add(caption);
            TextChanged += (s, e) => captionText.Text = Text;
        }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } // rounded corners; older Windows just refuses
        private void ToggleMaximized()
        {
            MaximizedBounds = Screen.FromControl(this).WorkingArea;
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }
        protected void ApplyFrameTheme()
        {
            BackColor = UiTheme.Border; ContentHost.BackColor = caption.BackColor = captionText.BackColor = UiTheme.Window; captionText.ForeColor = UiTheme.Ink;
            if (IsHandleCreated) { int edge = ColorTranslator.ToWin32(UiTheme.Border); DwmSetWindowAttribute(Handle, 34, ref edge, 4); } // the default edge lets the desktop shine through
            ThemeToggle.BackColor = UiTheme.Window; ThemeToggle.AccessibleName = I18n.T("Koyu Tema"); LanguagePicker.AccessibleName = I18n.T("Dil");
        }
        /// <summary>Windows hit test code of the window edge at a screen position, or 0. Edges are 8 px wide, the bottom right corner 24 px.</summary>
        internal int EdgeAt(IntPtr position)
        {
            if (WindowState == FormWindowState.Maximized) return 0;
            long packed = position.ToInt64(); Point p = PointToClient(new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff)));
            int band = 8 * DeviceDpi / 96, corner = SizeGrip.Side * DeviceDpi / 96, right = ClientSize.Width - p.X, bottom = ClientSize.Height - p.Y;
            if (p.X < 0 || p.Y < 0 || right <= 0 || bottom <= 0) return 0;
            if (right <= corner && bottom <= corner) return 17;
            bool atLeft = p.X < band, atRight = right <= band, atTop = p.Y < band / 2, atBottom = bottom <= band;
            return atTop ? atLeft ? 13 : atRight ? 14 : 12 : atBottom ? atLeft ? 16 : 15 : atLeft ? 10 : atRight ? 11 : 0;
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); bool full = WindowState == FormWindowState.Maximized; if (maximize.IsMaximized != full) { maximize.IsMaximized = full; maximize.Invalidate(); } }
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.Style = (p.Style | 0x40000 | 0x20000 | 0x10000 | 0x80000) & ~0xC00000; return p; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x83 && m.WParam != IntPtr.Zero || m.Msg == 0x85) { m.Result = IntPtr.Zero; return; } // no native border
            if (m.Msg == 0x86) { m.Result = new IntPtr(1); return; }
            if (m.Msg == 0x84) { int edge = EdgeAt(m.LParam); if (edge != 0) { m.Result = new IntPtr(edge); return; } }
            base.WndProc(ref m);
        }
    }
}
