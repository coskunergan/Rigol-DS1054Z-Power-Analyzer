using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace RigolPower
{
    public enum Wiring { Network, Live, Power, Harmonics, Efficiency, ThreePhase, Spectrum, Emission }

    /// <summary>Shown over a page on request: how the probes of that page are connected, as a diagram and in words.</summary>
    public sealed class HelpPage : Panel
    {
        private readonly WiringView diagram; private readonly HelpText text = new HelpText(); private readonly Card left = new Card(), right = new Card();
        public Wiring Kind { get { return diagram.Kind; } set { diagram.Kind = text.Kind = value; diagram.Invalidate(); text.Invalidate(); } }
        /// <summary>The channels chosen on the page, in its own order; 0 is "none".</summary>
        public HelpPage(Func<Wiring, int[]> channels)
        {
            diagram = new WiringView(channels); Size = new Size(1076, 474); left.Controls.Add(diagram); right.Controls.Add(text); Controls.Add(left); Controls.Add(right); Arrange();
        }
        private void Arrange()
        {
            if (right == null || right.Controls.Count == 0) return; float s = DeviceDpi / 96f; int gap = (int)(12 * s), wide = (int)(388 * s), pad = (int)(8 * s);
            left.SetBounds(0, 0, Width - wide - gap, Height); right.SetBounds(Width - wide, 0, wide, Height); foreach (Card card in new[] { left, right }) card.Controls[0].SetBounds(pad, pad, card.Width - 2 * pad, card.Height - 2 * pad);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
    }

    /// <summary>Title, numbered steps and the safety rules.</summary>
    public sealed class HelpText : Control
    {
        public Wiring Kind;
        private const string Zero = "Akım problarını takmadan önce sıfırlayın.", Setup = "Skopta kanalın prob oranını probdakiyle aynı yapın; akım kanalında birimi A seçin.", Network = "Skopu ağ kablosuyla modeme veya switch'e takın. Bilgisayar da aynı ağda olsun.";
        private static readonly string[] Titles = { "Skop ve Ağ Bağlantısı", "Canlı Ekran Bağlantısı", "Güç Kalitesi Bağlantısı", "Harmonik Bağlantısı", "Verim Bağlantısı", "3-Faz Güç Bağlantısı", "FFT Kullanımı", "EMI Bağlantısı" };
        private static readonly string[][] Steps = {
            new[] { Network, "Skopun LAN ayarlarında yazan IP adresini yukarıya girip Bağlan'a basın veya Skop Ara'yı kullanın.", "Skop aynı anda tek programla konuşur. Başka bir program skopa bağlıysa kapatın.", Setup, "Kanallar tablosunda her kanalın rolünü Gerilim veya Akım olarak seçin." },
            new[] { Network, "Görüntü de fare komutları da ağdan gider, ek kablo gerekmez.", "Fareyle Kontrol açıkken görüntüye tıklamak skopun ekranına dokunmakla aynıdır.", "Skopun ekranı başka bir cihazda da izleniyorsa görüntü kesilebilir, orayı kapatın." },
            new[] { "Diferansiyel probun + ucunu L'ye, − ucunu N'ye bağlayın.", "Akım probunu yalnız L iletkenine takın, ok yüke doğru baksın. L ve N birlikte geçerse akım sıfır okunur.", Zero, Setup, "Önce Otomatik Ayar'a, sonra Tek Ölçüm'e basın. P negatif çıkarsa akım probunu ters çevirin." },
            new[] { "Bağlantı Güç Kalitesi ile aynıdır: gerilim probu L ile N arasına, akım probu yalnız L'ye.", Zero, Setup, "Cihazı normal çalışma yükünde ölçün. Standartların sınırları yalnız akım içindir.", "C ve D sınıfının sınırları güce bağlıdır, bu yüzden gerilim probu da gerekir." },
            new[] { "Gerilim problarını dönüştürücünün kendi giriş ve çıkış uçlarına bağlayın, yoksa kablodaki kayıp da sonuca girer.", "Akım probları yalnız bir iletkeni sarsın. Girişte ok dönüştürücüye, çıkışta yüke baksın.", Zero + " Küçük bir sıfır hatası bile verimi belirgin değiştirir.", Setup, "Birden çok çıkış varsa çıkış problarını sırayla takın ve Ölçülen kutusundan o çıkışı seçin." },
            new[] { "V R-T probunun + ucunu R'ye, − ucunu T'ye bağlayın.", "V S-T probunun + ucunu S'ye, − ucunu T'ye bağlayın.", "Akım problarından birini yalnız R'ye, diğerini yalnız S'ye takın. Oklar yüke doğru baksın.", "T fazının akımı hesaplanır, prob gerekmez. Bunun için nötr bağlı olmamalıdır.", Zero, Setup },
            new[] { "Sinyali istediğiniz kanala bağlayın ve Kaynak kutusundan o kanalı seçin. Skopta kapalı olan kanal yalnız ölçüm sırasında açılır.", "Örnekleme hızını seçin. Grafik bu hızın yarısına kadar olan frekansları gösterir.", "Yakın frekansları ayırmak için daha düşük örnekleme veya daha çok nokta seçin; kayıt süresi uzadıkça çözünürlük incelir.", "Başlangıç, Bitiş, Merkez ve Span için sayıyı yazıp yanından Hz, kHz veya MHz seçin. Fare tekerleği de yakınlaştırır.", "Sonraki Tepe düğmesi tepeleri düşük frekanstan yükseğe doğru sırayla gösterir. Yakınlaştıkça daha çok tepenin frekansı yazılır.", "Seviyeyi en doğru Flat Top, yakın çizgileri en iyi Hann penceresi gösterir. dBm değeri 50 Ω içindir." },
            new[] { "Cihazı LISN'in cihaz prizine, LISN'i de şebekeye takın. Cihaz yalnız LISN'den beslensin.", "LISN gövdesini enerjiden önce toprağa bağlayın. Kaçak akım rölesi atabilir, izolasyon trafosu kullanın.", "50 Ω ölçüm çıkışını koaksiyel kabloyla, sınırlayıcı üzerinden skopa bağlayın. 10 dB'lik sınırlayıcıda değerler 10 dB düşük okunur.", "Skop girişi 1 MΩ ise skop ucuna 50 Ω sonlandırıcı takın. Prob oranını 1X, birimi V yapın.", "L ve N hattını ayrı ayrı ölçün, ikisi de sınırın altında kalmalı.", "EMI Ayarı'na, sonra Tek Ölçüm'e basın. Bu bir ön testtir, resmî uygunluk testinin yerine geçmez." } };
        private static readonly string[] Safety = { "Skopun bütün kanallarında şase ortaktır ve toprağa bağlıdır. Pasif probun krokodilini şebekeye bağlamayın, kısa devre olur.", "Şebekede yalnız diferansiyel veya izole prob kullanın. Probları enerji kesikken takın, probun gerilim ve akım sınırını aşmayın." };
        /// <summary>Lowest pixel of the text at the last painting.</summary>
        public int TextEnd { get; private set; }

        /// <summary>Every sentence that needs a translation.</summary>
        public static IEnumerable<string> Sentences { get { return Titles.Concat(Steps.SelectMany(s => s)).Concat(Safety).Concat(new[] { "Güvenlik" }); } }
        public HelpText() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; float s = DeviceDpi / 96f; g.Clear(UiTheme.Panel); int x = (int)(8 * s), y = (int)(2 * s), indent = (int)(20 * s), gap = (int)(6 * s), wide = Width - 2 * x; TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            Func<string, Font, int, int, Color, int> put = (words, font, at, width, color) => { int high = TextRenderer.MeasureText(g, words, font, new Size(width, 9999), wrap).Height; TextRenderer.DrawText(g, words, font, new Rectangle(at, y, width, high), color, wrap); return high; };
            using (Font title = new Font("Segoe UI Semibold", 12)) using (Font body = new Font("Segoe UI", 9.5f)) using (Font bold = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            {
                y += put(I18n.T(Titles[(int)Kind]), title, x, wide, UiTheme.Ink) + gap; string[] steps = Steps[(int)Kind];
                for (int n = 0; n < steps.Length; n++) { put((n + 1) + ".", bold, x, indent, UiTheme.Blue); y += put(I18n.T(steps[n]), body, x + indent, wide - indent, UiTheme.Ink) + gap; }
                if (Kind != Wiring.Network && Kind != Wiring.Live)
                {
                    y += gap / 2; using (Pen line = new Pen(UiTheme.Grid)) g.DrawLine(line, x, y, x + wide, y); y += gap; y += put(I18n.T("Güvenlik"), bold, x, wide, UiTheme.Orange) + gap / 2; foreach (string rule in Safety) y += put(I18n.T(rule), body, x, wide, UiTheme.Orange) + gap / 2;
                }
            }
            TextEnd = y;
        }
    }

    /// <summary>The wiring as a drawing of 760 x 440 units, scaled to its place. Cables have the colour of their channel.</summary>
    public sealed class WiringView : Control
    {
        private const float Across = 760, Down = 440, ProbeTop = 196, ScopeTop = 326;
        private static readonly float[] Lanes = { 300, 273, 282, 291 }; // the outer cables run lower, so that they do not cross in the usual order
        public Wiring Kind;
        private readonly Func<Wiring, int[]> channels; private Graphics g; private float k, left, top;
        public WiringView(Func<Wiring, int[]> chosen) { channels = chosen; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false); TabStop = false; }

        private PointF At(float x, float y) { return new PointF(left + x * k, top + y * k); }
        private void Wire(Color color, float width, params float[] xy)
        {
            PointF[] points = Enumerable.Range(0, xy.Length / 2).Select(i => At(xy[2 * i], xy[2 * i + 1])).ToArray();
            using (Pen gap = new Pen(UiTheme.Panel, (width + 6) * k)) g.DrawLines(gap, points); using (Pen pen = new Pen(color, width * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, points); // the gap shows that crossing lines do not touch
        }
        private void Dot(float x, float y, Color color) { PointF p = At(x, y); float r = 4 * k; using (Brush fill = new SolidBrush(color)) g.FillEllipse(fill, p.X - r, p.Y - r, 2 * r, 2 * r); }
        private void Words(string text, float x, float y, float width, Color color, float size = 13, bool bold = false, bool centered = true)
        {
            PointF p = At(x, y); using (Font font = new Font("Segoe UI", size * k, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, text, font, new Rectangle((int)p.X, (int)p.Y, (int)(width * k), (int)((size + 6) * k)), color, (centered ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        private void Box(float x, float y, float width, float height, Color border, params string[] lines)
        {
            PointF p = At(x, y); using (GraphicsPath path = UiTheme.Rounded(new RectangleF(p.X, p.Y, width * k, height * k), 8 * k)) using (Brush fill = new SolidBrush(UiTheme.Field)) using (Pen pen = new Pen(border, 1.5f * k)) { g.FillPath(fill, path); g.DrawPath(pen, path); }
            for (int i = 0; i < lines.Length; i++) Words(I18n.T(lines[i]), x, y + height / 2 - lines.Length * 9.5f + i * 19, width, UiTheme.Ink, 13, true);
        }
        private static Color Cable(int channel) { return channel > 0 ? UiTheme.Channel(channel) : UiTheme.Muted; }
        private static float Socket(int channel) { return 230 + 60 * channel; }
        private void ToScope(float x, float y, int channel, int lane) { if (channel > 0) Wire(Cable(channel), 3, x, y, x, Lanes[lane], Socket(channel), Lanes[lane], Socket(channel), ScopeTop + 14); }
        private void Label(float x, int channel, string what) { Words((channel > 0 ? "CH" + channel : "—") + "  " + what, x, 243, 110, Cable(channel), 13, true, false); }

        /// <summary>Differential probe between two wires, with its cable to the scope.</summary>
        private void VoltageProbe(float x, float plusAt, float minusAt, int channel, int lane, string what)
        {
            ToScope(x, ProbeTop + 38, channel, lane); Wire(UiTheme.Red, 2.2f, x - 16, plusAt, x - 16, ProbeTop); Wire(UiTheme.Muted, 2.2f, x + 16, minusAt, x + 16, ProbeTop); Dot(x - 16, plusAt, UiTheme.Red); Dot(x + 16, minusAt, UiTheme.Muted);
            Words("+", x - 33, ProbeTop - 21, 14, UiTheme.Red, 15, true); Words("−", x + 20, ProbeTop - 21, 14, UiTheme.Muted, 15, true); Box(x - 47, ProbeTop, 94, 38, Cable(channel), "Diferansiyel", "Prob"); Label(x + 7, channel, what);
        }
        /// <summary>Current probe around one wire. The arrow points to the load.</summary>
        private void CurrentProbe(float x, float wire, int channel, int lane, string what)
        {
            Color color = Cable(channel); ToScope(x, wire + 15, channel, lane); if (channel == 0) Wire(color, 3, x, wire + 15, x, 262); PointF p = At(x, wire); float w = 9 * k, h = 15 * k;
            using (Pen ring = new Pen(color, 4 * k)) { g.DrawArc(ring, p.X - w, p.Y - h, 2 * w, 2 * h, 0, 180); g.DrawArc(ring, p.X - w, p.Y - h, 2 * w, 2 * h, 180, 180); }
            PointF from = At(x + 16, wire - 11), to = At(x + 46, wire - 11); using (Pen pen = new Pen(color, 2.5f * k)) using (Brush fill = new SolidBrush(color)) { g.DrawLine(pen, from, to); g.FillPolygon(fill, new[] { new PointF(to.X + 8 * k, to.Y), new PointF(to.X - 2 * k, to.Y - 5 * k), new PointF(to.X - 2 * k, to.Y + 5 * k) }); }
            Words(I18n.T("Akım Probu"), x + 7, 205, 110, UiTheme.Muted, 13, false, false); Label(x + 7, channel, what);
        }
        private void Scope()
        {
            Box(230, ScopeTop, 300, 100, UiTheme.Border); Words(I18n.T("Skop"), 230, ScopeTop + 66, 300, UiTheme.Ink, 14, true);
            for (int c = 1; c <= 4; c++) { PointF p = At(Socket(c), ScopeTop + 24); float r = 10 * k; using (Pen pen = new Pen(UiTheme.Channel(c), 3 * k)) using (Brush fill = new SolidBrush(UiTheme.Panel)) { g.FillEllipse(fill, p.X - r, p.Y - r, 2 * r, 2 * r); g.DrawEllipse(pen, p.X - r, p.Y - r, 2 * r, 2 * r); } Dot(Socket(c), ScopeTop + 24, UiTheme.Channel(c)); Words("CH" + c, Socket(c) - 25, ScopeTop + 40, 50, UiTheme.Channel(c), 13, true); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            g = e.Graphics; g.Clear(UiTheme.Panel); k = Math.Min(Width / Across, Height / Down); if (k < 0.2f) return; left = (Width - Across * k) / 2; top = (Height - Down * k) / 2; g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Kind == Wiring.Network || Kind == Wiring.Live) Network(); else { Scope(); int[] c = channels(Kind); if (Kind == Wiring.Efficiency) Efficiency(c); else if (Kind == Wiring.ThreePhase) ThreePhase(c); else if (Kind == Wiring.Spectrum) AnyChannel(c[0]); else if (Kind == Wiring.Emission) Mains(c[0]); else OnePhase(c); }
        }
        private void Network()
        {
            Wire(UiTheme.Blue, 3, 170, 185, 590, 185); Words(I18n.T("Ağ Kablosu"), 170, 156, 145, UiTheme.Muted); Words(I18n.T("Ağ Kablosu"), 445, 156, 145, UiTheme.Muted);
            Box(20, 130, 150, 110, UiTheme.Border, "Bilgisayar"); Box(315, 150, 130, 70, UiTheme.Border, "Modem", "veya Switch"); Box(590, 130, 150, 110, UiTheme.Border, "Skop", "LAN"); Words("192.168.1.35", 590, 246, 150, UiTheme.Muted); Words(I18n.T("Örnek Adres"), 590, 266, 150, UiTheme.Muted);
            Words(I18n.T(Kind == Wiring.Live ? "Görüntü ve fare komutları aynı kablodan gider." : "Hepsi aynı ağda olmalı."), 100, 320, 560, UiTheme.Ink, 14);
        }
        private void OnePhase(int[] c)
        {
            float live = 62, neutral = 104, earth = 146; Wire(UiTheme.Ink, 3, 100, live, 650, live); Wire(UiTheme.Muted, 3, 100, neutral, 650, neutral); Wire(UiTheme.Green, 2, 100, earth, 650, earth);
            Box(10, 40, 90, 128, UiTheme.Border, "Şebeke"); Box(650, 40, 100, 128, UiTheme.Border, "Cihaz /", "Yük"); Words("L", 106, live - 20, 20, UiTheme.Ink, 13, true); Words("N", 106, neutral - 20, 20, UiTheme.Muted, 13, true); Words("PE", 106, earth - 20, 24, UiTheme.Green, 13, true);
            VoltageProbe(250, live, neutral, c[0], 0, "V"); CurrentProbe(480, live, c[1], 3, "I"); Words(I18n.T("Yüke Doğru"), 496, live - 34, 90, UiTheme.Muted, 12, false, false);
        }
        /// <summary>One signal to the chosen channel, and what the four frequency fields mean on the graph.</summary>
        private void AnyChannel(int channel)
        {
            Color color = Cable(channel); Wire(color, 3, 125, 106, 125, 270, Socket(channel), 270, Socket(channel), ScopeTop + 14); Box(20, 20, 210, 90, UiTheme.Border); Words(I18n.T("Ölçülen Sinyal"), 20, 84, 210, UiTheme.Ink, 13, true); Box(78, 160, 94, 38, color, "Prob"); Words("CH" + channel, 132, 243, 60, color, 13, true, false);
            Func<float, float> wave = x => 52 - 20 * (float)(Math.Sin(x * 0.075) + 0.35 * Math.Sin(x * 0.225)); PointF[] line = Enumerable.Range(0, 86).Select(i => At(40 + 2 * i, wave(2 * i))).ToArray(); using (Pen pen = new Pen(color, 2.2f * k) { LineJoin = LineJoin.Round }) g.DrawLines(pen, line);
            const float L = 290, R = 740, T = 40, B = 190, Mid = (L + R) / 2; Box(L, T, R - L, B - T, UiTheme.Border); using (Pen pen = new Pen(color, 2 * k)) g.DrawLine(pen, At(L + 8, B - 14), At(R - 8, B - 14));
            float[] at = { 365, Mid, 665 }, high = { 82, 58, 40 }; for (int i = 0; i < 3; i++) { PointF tip = At(at[i], B - 14 - high[i]); using (Brush fill = new SolidBrush(color)) g.FillPolygon(fill, new[] { At(at[i] - 6, B - 14), tip, At(at[i] + 6, B - 14) }); Words(String.Format(I18n.T("{0}. Tepe"), i + 1), at[i] - 45, B - 14 - high[i] - 22, 90, UiTheme.Orange, 13, true); }
            Words(I18n.T("Başlangıç"), L, B + 5, 100, UiTheme.Ink, 13, true, false); Words(I18n.T("Merkez"), Mid - 50, B + 5, 100, UiTheme.Ink, 13, true); Words(I18n.T("Bitiş"), R - 60, B + 5, 80, UiTheme.Ink, 13, true, true);
            using (Pen pen = new Pen(UiTheme.Muted, 1.6f * k)) { g.DrawLine(pen, At(L, 25), At(R, 25)); foreach (float x in new[] { L, R }) { float into = x == L ? 7 : -7; g.DrawLines(pen, new[] { At(x + into, 21), At(x, 25), At(x + into, 29) }); } } using (Brush back = new SolidBrush(UiTheme.Panel)) { PointF p = At(Mid - 28, 14); g.FillRectangle(back, p.X, p.Y, 56 * k, 22 * k); } Words("Span", Mid - 28, 15, 56, UiTheme.Ink, 13, true);
        }
        /// <summary>Device behind a LISN, whose measuring output goes through a limiter and a terminator to the scope.</summary>
        private void Mains(int channel)
        {
            const float Out = 365; float live = 62, neutral = 104, earth = 146, socket = Socket(channel); Color color = Cable(channel);
            foreach (float x in new[] { 100f, 440f }) { Wire(UiTheme.Ink, 3, x, live, x + 200, live); Wire(UiTheme.Muted, 3, x, neutral, x + 200, neutral); Wire(UiTheme.Green, 2, x, earth, x + 200, earth); Words("L", x + 6, live - 20, 20, UiTheme.Ink, 13, true); Words("N", x + 6, neutral - 20, 20, UiTheme.Muted, 13, true); Words("PE", x + 6, earth - 20, 24, UiTheme.Green, 13, true); }
            Wire(color, 3, Out, 168, Out, 264, socket, 264, socket, ScopeTop + 14); Dot(Out, 168, color);
            Box(10, 40, 90, 128, UiTheme.Border, "Şebeke"); Box(290, 40, 150, 128, UiTheme.Orange, "LISN", "50 Ω / 50 µH"); Box(640, 40, 110, 128, UiTheme.Border, "Cihaz");
            Words(I18n.T("50 Ω Ölçüm Çıkışı"), Out + 12, 174, 180, color, 13, true, false); Box(Out - 52, 204, 104, 34, color, "Sınırlayıcı"); Words(I18n.T("Koaksiyel Kablo"), Out + 62, 212, 160, UiTheme.Muted, 13, false, false);
            Box(socket - 27, 280, 54, 28, color, "50 Ω"); Words(I18n.T("Skop ucunda"), 545, 276, 205, UiTheme.Muted, 13, false, false); Words(I18n.T("50 Ω sonlandırıcı"), 545, 295, 205, UiTheme.Muted, 13, false, false);
        }
        private void Efficiency(int[] c)
        {
            float plus = 72, minus = 134; foreach (float x in new[] { 85f, 425f }) { Wire(UiTheme.Ink, 3, x, plus, x + 245, plus); Wire(UiTheme.Muted, 3, x, minus, x + 245, minus); }
            Box(5, 44, 80, 118, UiTheme.Border, "Kaynak"); Box(330, 44, 95, 118, UiTheme.Border, "Dönüştürücü"); Box(670, 44, 80, 118, UiTheme.Border, "Yük"); Words(I18n.T("Giriş"), 85, 16, 245, UiTheme.Ink, 14, true); Words(I18n.T("Çıkış"), 425, 16, 245, UiTheme.Ink, 14, true);
            Words("L / +", 89, plus - 20, 40, UiTheme.Ink, 12, true, false); Words("N / −", 89, minus - 20, 40, UiTheme.Muted, 12, true, false); Words("+", 432, plus - 20, 20, UiTheme.Ink, 13, true, false); Words("−", 432, minus - 20, 20, UiTheme.Muted, 13, true, false);
            VoltageProbe(278, plus, minus, c[0], 1, "V"); CurrentProbe(135, plus, c[1], 0, "I"); VoltageProbe(495, plus, minus, c[2], 2, "V"); CurrentProbe(602, plus, c[3], 3, "I");
        }
        private void ThreePhase(int[] c)
        {
            float[] at = { 56, 98, 140 }; for (int p = 0; p < 3; p++) { Wire(UiTheme.Phase(p), 3, 85, at[p], 670, at[p]); Words(ThreePhaseResult.Phases[p], 92, at[p] - 20, 20, UiTheme.Phase(p), 14, true); }
            Box(5, 34, 80, 128, UiTheme.Border, "3-Faz", "Kaynak"); Box(670, 34, 80, 128, UiTheme.Border, "Motor");
            VoltageProbe(180, at[0], at[2], c[0], 0, "V R-T"); CurrentProbe(300, at[0], c[1], 1, "I R"); VoltageProbe(455, at[1], at[2], c[2], 2, "V S-T"); CurrentProbe(585, at[1], c[3], 3, "I S"); Words(I18n.T("Yüke Doğru"), 316, at[0] - 34, 90, UiTheme.Muted, 12, false, false);
        }
    }
}
