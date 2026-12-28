using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>Palette taken from the UNI-T load program. Controls declare a role; Apply paints them for the active theme.</summary>
    public static class UiTheme
    {
        public static bool Dark = true;
        private static Color Pick(int dark, int light) { return Pick(dark, light, Dark); }
        private static Color Pick(int dark, int light, bool onDark) { return Color.FromArgb(unchecked((int)0xFF000000) | (onDark ? dark : light)); }
        public static Color Window { get { return Pick(0x0E141D, 0xF3F5F9); } }
        public static Color Panel { get { return Pick(0x171F2B, 0xFFFFFF); } }
        public static Color Field { get { return Pick(0x232E3E, 0xEEF2F7); } }
        public static Color FieldHover { get { return Pick(0x2D3A4D, 0xE2E8F1); } }
        public static Color Ink { get { return Pick(0xE8EEF6, 0x0F1B2A); } }
        public static Color Muted { get { return Pick(0x93A4B9, 0x3F4E63); } }
        public static Color Grid { get { return Pick(0x263242, 0xD3DBE5); } }
        public static Color Border { get { return Pick(0x37465A, 0xA3B0C0); } }
        public static Color Blue { get { return Pick(0x5AA9FF, 0x0B4FB0); } }
        public static Color Orange { get { return Pick(0xFFB35C, 0x873B00); } }
        public static Color Red { get { return Pick(0xFF6B6B, 0xAD1C1C); } }
        public static Color Green { get { return Pick(0x43D392, 0x085C3A); } }
        public static Color Disabled { get { return Pick(0x1C2532, 0xEEF1F6); } }
        public static Color DisabledInk { get { return Pick(0x66768B, 0x66758A); } }
        // Button fills below white text
        public static Color Success { get { return Pick(0x18915C, 0x117247); } }
        public static Color Danger { get { return Pick(0xD64045, 0xBE2F36); } }
        public static Color Accent { get { return Pick(0x216FDB, 0x1A5CBC); } }
        public static Color Warning { get { return Pick(0xBE821D, 0x8A5A08); } }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath(); float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90); path.AddArc(r.Right - d, r.Y, d, d, 270, 90); path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.X, r.Bottom - d, d, d, 90, 90); path.CloseFigure(); return path;
        }
        /// <summary>Fills a whole control as a rounded shape; the corners show the colour behind it.</summary>
        public static void FillRounded(Graphics g, Control control, Color fill, Color border, float radius)
        {
            float scale = control.DeviceDpi / 96f; Color behind = control.Parent == null ? Window : control.Parent.BackColor;
            using (Brush back = new SolidBrush(behind)) g.FillRectangle(back, control.ClientRectangle);
            GraphicsState state = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(new RectangleF(0.5f, 0.5f, control.Width - 1, control.Height - 1), radius * scale)) using (Brush brush = new SolidBrush(fill)) using (Pen pen = new Pen(border)) { g.FillPath(brush, path); g.DrawPath(pen, path); }
            g.Restore(state);
        }

        /// <summary>Rigol channel order: yellow, cyan, magenta, blue. The light theme inverts them (blue, red, green, amber), darkened so text stays readable.</summary>
        public static Color Channel(int number) { return Channel(number, Dark); }
        public static Color Channel(int number, bool onDark)
        {
            switch (number)
            {
                case 1: return Pick(0xFFE000, 0x001FD6, onDark);
                case 2: return Pick(0x00E0E0, 0xB50E0E, onDark);
                case 3: return Pick(0xF050F0, 0x0B640B, onDark);
                default: return Pick(0x4F8DFF, 0x744A00, onDark);
            }
        }

        /// <summary>The three phases R, S, T; they are partly computed, so they belong to no channel.</summary>
        public static Color Phase(int number) { return Phase(number, Dark); }
        public static Color Phase(int number, bool onDark) { return number == 0 ? Pick(0xFF6B6B, 0xAD1C1C, onDark) : number == 1 ? Pick(0xFFD24A, 0x744A00, onDark) : Pick(0x5AA9FF, 0x0B4FB0, onDark); }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string application, string classes);

        public static void Apply(Control control)
        {
            ThemeLabel label = control as ThemeLabel; UiButton button = control as UiButton;
            if (label != null) { label.BackColor = label.Parent is Card ? Panel : Window; label.ForeColor = label.CurrentColor; }
            else if (button != null) button.ApplyTheme();
            else if (control is Card) control.BackColor = Panel;
            else if (control is ComboBox) { control.BackColor = Field; control.ForeColor = Ink; }
            else if (control is TextBoxBase)
            {
                bool inField = control.Parent is AddressBox || control.Parent is FrequencyBox; control.BackColor = inField ? Field : Panel; control.ForeColor = Ink;
                if (control.IsHandleCreated && !inField) SetWindowTheme(control.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            else if (control is CheckBox) { control.BackColor = Panel; control.ForeColor = Ink; }
            foreach (Control child in control.Controls) Apply(child);
            control.Invalidate();
        }
    }
}
