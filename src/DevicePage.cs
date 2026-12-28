using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RigolPower
{
    /// <summary>
    /// Scope information, measurement settings and channel roles. Every control has a fixed place that fits the
    /// smallest window, so resizing the window computes nothing here.
    /// </summary>
    public sealed class DevicePage : Panel
    {
        private static readonly ChannelRole[] Roles = { ChannelRole.None, ChannelRole.Voltage, ChannelRole.Current };
        private static readonly string[] Heads = { "Kanal", "Durum", "Ölçek", "Prob", "Birim", "Ofset", "Bağlaşım", "Bant Sınırı", "Ölçüm Rolü", "Not" };
        private static readonly int[] Columns = { 14, 84, 164, 274, 344, 408, 508, 608, 712, 872, 1066 }; // left edges, then the right end
        private const int RoleColumn = 8, NoteColumn = 9;
        private readonly UserPreferences preferences;
        private readonly ThemeLabel model = Value(), serial = Value(), version = Value(), trigger = Value(), timeBase = Value(), memory = Value();
        private readonly ComboBox single = new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly List<ThemeLabel[]> cells = new List<ThemeLabel[]>();
        private readonly List<ComboBox> roles = new List<ComboBox>();
        private long[] depths = new long[0];
        private ScopeIdentity identity;
        private ScopeState state;
        private bool filling;
        public event EventHandler PreferencesChanged;

        public DevicePage(UserPreferences settings)
        {
            preferences = settings; Font = new Font("Segoe UI", 10);
            Card info = new Card { Bounds = new Rectangle(0, 0, 380, 176) }, measure = new Card { Bounds = new Rectangle(390, 0, 686, 176) }, channels = new Card { Bounds = new Rectangle(0, 186, 1076, 270), Lines = new[] { 65, 105, 145, 185, 228 } };
            Rows(info, "Skop Bilgisi", 120, new[] { "Model", "Seri No", "Yazılım", "Tetik Durumu" }, new Control[] { model, serial, version, trigger });
            Rows(measure, "Ölçüm Ayarları", 150, new[] { "Zaman Tabanı", "Bellek / Örnekleme", "Tek Ölçüm" }, new Control[] { timeBase, memory, single });
            single.SetBounds(single.Left + 3, single.Top - 1, 215, single.Height);
            measure.Controls.Add(Caption("Süreler yaklaşık okuma süresidir.", single.Right + 12, single.Top + 1, 280));
            BuildChannels(channels); Controls.AddRange(new Control[] { info, measure, channels });
            single.SelectedIndexChanged += (s, e) => { if (filling || single.SelectedIndex < 0) return; preferences.SinglePoints = depths[single.SelectedIndex]; Changed(); };
            RefreshTexts();
        }
        private void Changed() { EventHandler handler = PreferencesChanged; if (handler != null) handler(this, EventArgs.Empty); }
        private static ThemeLabel Value() { return new ThemeLabel { Text = "—", Font = new Font("Segoe UI", 10, FontStyle.Bold) }; }
        private static ThemeLabel Caption(string key, int x, int y, int width) { return I18n.Bind(new ThemeLabel { Tone = Tone.Muted, Bounds = new Rectangle(x, y, width, 28) }, key); }
        private static ThemeLabel Title(string key) { ThemeLabel title = Caption(key, 14, 6, 300); title.Tone = Tone.Ink; title.Font = new Font("Segoe UI Semibold", 11); return title; }

        private static void Rows(Card card, string title, int captionWidth, string[] names, Control[] values)
        {
            card.Controls.Add(Title(title));
            for (int i = 0; i < names.Length; i++)
            {
                int y = 38 + i * 32; card.Controls.Add(Caption(names[i], 14, y, captionWidth));
                values[i].Bounds = new Rectangle(14 + captionWidth, y, card.Width - captionWidth - 28, 28); card.Controls.Add(values[i]);
            }
        }
        private void BuildChannels(Card card)
        {
            card.Controls.Add(Title("Kanallar"));
            for (int i = 0; i < Heads.Length; i++) card.Controls.Add(Caption(Heads[i], Columns[i], 36, Columns[i + 1] - Columns[i] - 4));
            for (int n = 1; n <= 4; n++)
            {
                int channel = n, y = 68 + (n - 1) * 40; ThemeLabel[] row = new ThemeLabel[Heads.Length];
                for (int i = 0; i < Heads.Length; i++)
                {
                    if (i == RoleColumn) continue;
                    row[i] = new ThemeLabel { Text = "—", Bounds = new Rectangle(Columns[i], y, Columns[i + 1] - Columns[i] - 4, 32) }; card.Controls.Add(row[i]);
                }
                row[0].Text = "CH" + n; row[0].Channel = n; row[0].Tone = Tone.Channel; row[0].Font = new Font("Segoe UI", 12, FontStyle.Bold); row[NoteColumn].Tone = Tone.Warning;
                ComboBox role = new ThemeComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(Columns[RoleColumn], y + 1, 140, 30), AccessibleName = "CH" + n };
                role.SelectedIndexChanged += (s, e) => { if (filling) return; preferences.SetRole(channel, Roles[role.SelectedIndex]); ShowChannels(); Changed(); };
                roles.Add(role); cells.Add(row); card.Controls.Add(role);
            }
            ThemeLabel note = Caption("Prob oranı, birim ve ölçek skoptan okunur; değişiklikler buraya kendiliğinden yansır.", 14, 234, 1000); note.Font = new Font("Segoe UI", 9); card.Controls.Add(note);
        }

        public void ShowScope(ScopeIdentity scope, ScopeState current)
        {
            bool changed = identity != scope || (scope != null && state.EnabledCount != current.EnabledCount);
            identity = scope; state = current;
            if (changed) FillDepths(scope == null ? new long[0] : scope.DepthOptions(current.EnabledCount));
            ShowState();
        }
        private void FillDepths(long[] list)
        {
            filling = true; depths = list; single.Items.Clear();
            foreach (long points in list) single.Items.Add(points.ToString("N0", I18n.Culture) + " · ~" + ReadSeconds(points).ToString("0.0", I18n.Culture) + " " + I18n.T("sn/kanal"));
            // The preference is kept even when fewer points are possible now; the closest smaller value is shown instead.
            if (list.Length > 0) single.SelectedIndex = Math.Max(0, Array.FindLastIndex(list, d => d <= preferences.SinglePoints));
            single.Enabled = list.Length > 0; filling = false;
        }
        /// <summary>Measured on a DHO1104 over LAN: 100k points in about 0.12 s, 1M in about 0.67 s per channel.</summary>
        public static double ReadSeconds(long points) { return 0.06 + points * 0.61e-6; }

        public void RefreshTexts()
        {
            filling = true;
            for (int i = 0; i < roles.Count; i++)
            {
                roles[i].Items.Clear(); roles[i].Items.AddRange(new object[] { I18n.T("Kullanılmıyor"), I18n.T("Gerilim"), I18n.T("Akım") });
                roles[i].SelectedIndex = Array.IndexOf(Roles, preferences.GetRole(i + 1));
            }
            filling = false;
            FillDepths(depths); ShowState();
        }
        private void ShowState()
        {
            bool live = identity != null && state != null;
            model.Text = live ? identity.Model : "—"; serial.Text = live ? identity.Serial : "—"; version.Text = live ? identity.Version : "—"; trigger.Text = live ? state.Trigger : "—";
            timeBase.Text = live ? Units.Format(state.TimeScale, "s") + "/div  (" + I18n.T("ekran") + " " + Units.Format(state.TimeScale * 10, "s") + ")" : "—";
            memory.Text = live ? state.Depth.ToString("N0", I18n.Culture) + " " + I18n.T("nokta") + " · " + Units.Format(state.SampleRate, "Sa/s") + " · " + state.AcquireType : "—";
            ShowChannels();
        }
        private void ShowChannels()
        {
            for (int i = 0; i < cells.Count; i++)
            {
                ChannelState c = state != null && i < state.Channels.Length ? state.Channels[i] : null; ThemeLabel[] row = cells[i]; ChannelRole role = preferences.GetRole(i + 1);
                roles[i].Enabled = !preferences.Demo && (state == null || c != null);
                row[1].Text = c == null ? "—" : I18n.T(c.Enabled ? "Açık" : "Kapalı"); row[1].Tone = c != null && !c.Enabled ? Tone.Muted : Tone.Ink;
                row[2].Text = c == null ? "—" : Units.Format(c.Scale, c.Unit) + "/div"; row[3].Text = c == null ? "—" : c.Probe.ToString("0.####", I18n.Culture) + "×";
                row[4].Text = c == null ? "—" : c.Unit; row[5].Text = c == null ? "—" : Units.Format(c.Offset, c.Unit);
                row[6].Text = c == null ? "—" : c.Coupling + (c.Inverted ? " · " + I18n.T("ters") : ""); row[7].Text = c == null ? "—" : c.Bandwidth == "OFF" ? I18n.T("Kapalı") : c.Bandwidth;
                string note = "";
                if (c != null && role != ChannelRole.None)
                    note = !c.Enabled ? "Kanal skopta kapalı" : role == ChannelRole.Current && c.Unit != "A" ? "Skopta birimi A yapın" : role == ChannelRole.Voltage && c.Unit != "V" ? "Skopta birimi V yapın" : "";
                row[NoteColumn].Text = note.Length == 0 ? "" : I18n.T(note);
            }
        }
    }

    public static class Units
    {
        private static readonly string[] Prefixes = { "p", "n", "µ", "m", "", "k", "M", "G" };
        /// <summary>Four digits that keep their count, so that a running value does not jump about.</summary>
        public static string Four(double value, string unit)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value)) return "—"; if (Math.Abs(value) < 1e-12) return "0 " + unit;
            int step = Math.Max(-4, Math.Min(3, (int)Math.Floor(Math.Log10(Math.Abs(value) * 1.00005) / 3 + 1e-9))); double shown = value / Math.Pow(1000, step), size = Math.Abs(shown) * 1.00005;
            return shown.ToString(size >= 100 ? "0.0" : size >= 10 ? "0.00" : "0.000", I18n.Culture) + " " + Prefixes[step + 4] + unit;
        }
        public static string Format(double value, string unit)
        {
            if (value == 0 || Double.IsNaN(value) || Double.IsInfinity(value)) return value.ToString("0", I18n.Culture) + " " + unit;
            int step = Math.Max(-4, Math.Min(3, (int)Math.Floor(Math.Log10(Math.Abs(value)) / 3 + 1e-9)));
            return (value / Math.Pow(1000, step)).ToString("0.###", I18n.Culture) + " " + Prefixes[step + 4] + unit;
        }
    }
}
