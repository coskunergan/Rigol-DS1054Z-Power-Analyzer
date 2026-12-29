//! Shown over a page on request: how the probes of that page are connected, as a diagram and in words.

use super::theme::{at, bold, card, line, plain, Side};
use super::Tab;
use crate::i18n::{t, tf};
use crate::palette as pal;
use crate::quad::PHASES;
use egui::text::LayoutJob;
use egui::{pos2, Color32, FontId, Painter, Pos2, Rect, Shape, Stroke, StrokeKind, Ui};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Wiring { Network, Live, Power, Harmonics, Efficiency, ThreePhase, Spectrum, Emission }
impl Wiring { pub fn of(tab: Tab) -> Wiring { match tab { Tab::Device => Wiring::Network, Tab::Live => Wiring::Live, Tab::Power => Wiring::Power, Tab::Harmonics => Wiring::Harmonics, Tab::Fft => Wiring::Spectrum, Tab::Efficiency => Wiring::Efficiency, Tab::ThreePhase => Wiring::ThreePhase } } }

const ZERO: &str = "Akım problarını takmadan önce sıfırlayın.";
const SETUP: &str = "Skopta kanalın prob oranını probdakiyle aynı yapın; akım kanalında birimi A seçin.";
const NETWORK: &str = "Skopu ağ kablosuyla modeme veya switch'e takın. Bilgisayar da aynı ağda olsun.";
const TITLES: [&str; 8] = ["Skop ve Ağ Bağlantısı", "Canlı Ekran Bağlantısı", "Güç Kalitesi Bağlantısı", "Harmonik Bağlantısı", "Verim Bağlantısı", "3-Faz Güç Bağlantısı", "FFT Kullanımı", "EMI Bağlantısı"];
const STEPS: [&[&str]; 8] = [
    &[NETWORK, "Skopun LAN ayarlarında yazan IP adresini yukarıya girip Bağlan'a basın veya Skop Ara'yı kullanın.", "Skop aynı anda tek programla konuşur. Başka bir program skopa bağlıysa kapatın.", SETUP, "Kanallar tablosunda her kanalın rolünü Gerilim veya Akım olarak seçin."],
    &[NETWORK, "Görüntü Modu: RAW dalgaları noktalarından çizer ve en hızlısıdır. BMP ve PNG skopun ekran resmidir. Ek kablo gerekmez.", "Fareyle Kontrol açıkken menü düğmelerine, açılan listelere, soldaki ölçümlere ve alttaki kanal adlarına tıklayabilirsiniz.", "Tekerlek skopun çok işlevli düğmesini çevirir, tekerleğe basmak seçer. Sağ ve sol sütunda sayfa değiştirir. Skop yaklaşık bir saniyede yanıt verir."],
    &["Diferansiyel probun + ucunu L'ye, − ucunu N'ye bağlayın.", "Akım probunu yalnız L iletkenine takın, ok yüke doğru baksın. L ve N birlikte geçerse akım sıfır okunur.", ZERO, SETUP, "Önce Otomatik Ayar'a, sonra Tek Ölçüm'e basın. P negatif çıkarsa akım probunu ters çevirin."],
    &["Bağlantı Güç Kalitesi ile aynıdır: gerilim probu L ile N arasına, akım probu yalnız L'ye.", ZERO, SETUP, "Cihazı normal çalışma yükünde ölçün. Standartların sınırları yalnız akım içindir.", "C ve D sınıfının sınırları güce bağlıdır, bu yüzden gerilim probu da gerekir."],
    &["Gerilim problarını dönüştürücünün kendi giriş ve çıkış uçlarına bağlayın, yoksa kablodaki kayıp da sonuca girer.", "Akım probları yalnız bir iletkeni sarsın. Girişte ok dönüştürücüye, çıkışta yüke baksın.", "Akım problarını takmadan önce sıfırlayın. Küçük bir sıfır hatası bile verimi belirgin değiştirir.", SETUP, "Birden çok çıkış varsa çıkış problarını sırayla takın ve Ölçülen kutusundan o çıkışı seçin."],
    &["V R-T probunun + ucunu R'ye, − ucunu T'ye bağlayın.", "V S-T probunun + ucunu S'ye, − ucunu T'ye bağlayın.", "Akım problarından birini yalnız R'ye, diğerini yalnız S'ye takın. Oklar yüke doğru baksın.", "T fazının akımı hesaplanır, prob gerekmez. Bunun için nötr bağlı olmamalıdır.", ZERO, SETUP],
    &["Sinyali istediğiniz kanala bağlayın ve Kaynak kutusundan o kanalı seçin. Skopta kapalı olan kanal yalnız ölçüm sırasında açılır.", "Örnekleme hızını seçin. Grafik bu hızın yarısına kadar olan frekansları gösterir.", "Yakın frekansları ayırmak için daha düşük örnekleme veya daha çok nokta seçin; kayıt süresi uzadıkça çözünürlük incelir.", "Başlangıç, Bitiş, Merkez ve Span için sayıyı yazıp yanından Hz, kHz veya MHz seçin. Fare tekerleği de yakınlaştırır.", "Sonraki Tepe düğmesi tepeleri düşük frekanstan yükseğe doğru sırayla gösterir. Yakınlaştıkça daha çok tepenin frekansı yazılır.", "Seviyeyi en doğru Flat Top, yakın çizgileri en iyi Hann penceresi gösterir. dBm değeri 50 Ω içindir."],
    &["Cihazı LISN'in cihaz prizine, LISN'i de şebekeye takın. Cihaz yalnız LISN'den beslensin.", "LISN gövdesini enerjiden önce toprağa bağlayın. Kaçak akım rölesi atabilir, izolasyon trafosu kullanın.", "50 Ω ölçüm çıkışını koaksiyel kabloyla, sınırlayıcı üzerinden skopa bağlayın. 10 dB'lik sınırlayıcıda değerler 10 dB düşük okunur.", "Skop girişi 1 MΩ ise skop ucuna 50 Ω sonlandırıcı takın. Prob oranını 1X, birimi V yapın.", "L ve N hattını ayrı ayrı ölçün, ikisi de sınırın altında kalmalı.", "EMI Ayarı'na, sonra Tek Ölçüm'e basın. Bu bir ön testtir, resmî uygunluk testinin yerine geçmez."],
];
const SAFETY: [&str; 2] = ["Skopun bütün kanallarında şase ortaktır ve toprağa bağlıdır. Pasif probun krokodilini şebekeye bağlamayın, kısa devre olur.", "Şebekede yalnız diferansiyel veya izole prob kullanın. Probları enerji kesikken takın, probun gerilim ve akım sınırını aşmayın."];
/// Every sentence that needs a translation.
#[cfg(test)]
fn sentences() -> impl Iterator<Item = &'static str> { TITLES.into_iter().chain(STEPS.into_iter().flatten().copied()).chain(SAFETY).chain(["Güvenlik"]) }

/// The channels are those chosen on the page, in its own order; 0 is "none".
pub fn show(ui: &mut Ui, r: Rect, kind: Wiring, channels: &[usize]) {
    let left = Rect::from_min_max(r.min, pos2(r.right() - 400.0, r.bottom()));
    let right = Rect::from_min_max(pos2(r.right() - 388.0, r.top()), r.max);
    card(ui, left, &[]);
    card(ui, right, &[]);
    Diagram::new(ui.painter(), left.shrink(8.0)).draw(kind, channels);
    words(ui.painter(), right.shrink(8.0), kind);
}
/// Title, numbered steps and the safety rules. Returns the lowest pixel of the text.
fn words(p: &Painter, r: Rect, kind: Wiring) -> f32 {
    let (x, wide, mut y) = (r.left() + 8.0, r.width() - 16.0, r.top() + 2.0);
    let put = |s: &str, font: FontId, from: f32, y: f32, width: f32, color: Color32| { let g = p.layout_job(LayoutJob::simple(s.to_string(), font, color, width)); let high = g.size().y; p.galley(pos2(from, y), g, color); high };
    y += put(t(TITLES[kind as usize]), bold(12.0), x, y, wide, pal::ink()) + 6.0;
    for (n, s) in STEPS[kind as usize].iter().enumerate() {
        put(&format!("{}.", n + 1), bold(9.5), x, y, 20.0, pal::blue());
        y += put(t(s), plain(9.5), x + 20.0, y, wide - 20.0, pal::ink()) + 6.0;
    }
    if !matches!(kind, Wiring::Network | Wiring::Live) {
        y += 3.0;
        p.line_segment([pos2(x, y), pos2(x + wide, y)], Stroke::new(1.0, pal::grid()));
        y += 6.0;
        y += put(t("Güvenlik"), bold(9.5), x, y, wide, pal::orange()) + 3.0;
        for s in SAFETY { y += put(t(s), plain(9.5), x, y, wide, pal::orange()) + 3.0; }
    }
    y
}

const ACROSS: f32 = 760.0;
const DOWN: f32 = 440.0;
const PROBE: f32 = 196.0;
const SCOPE: f32 = 326.0;
/// The outer cables run lower, so that they do not cross in the usual order.
const LANES: [f32; 4] = [300.0, 273.0, 282.0, 291.0];
fn cable(channel: usize) -> Color32 { if channel > 0 { pal::channel(channel) } else { pal::muted() } }
fn socket(channel: usize) -> f32 { 230.0 + 60.0 * channel as f32 }

/// The wiring as a drawing of 760 x 440 units, scaled to its place. Cables have the colour of their channel.
struct Diagram<'a> { p: &'a Painter, k: f32, o: Pos2 }
impl<'a> Diagram<'a> {
    fn new(p: &'a Painter, r: Rect) -> Self { let k = (r.width() / ACROSS).min(r.height() / DOWN); Diagram { p, k, o: pos2(r.center().x - ACROSS * k / 2.0, r.center().y - DOWN * k / 2.0) } }
    fn at(&self, x: f32, y: f32) -> Pos2 { pos2(self.o.x + x * self.k, self.o.y + y * self.k) }
    fn wire(&self, color: Color32, width: f32, way: &[(f32, f32)]) {
        let points: Vec<Pos2> = way.iter().map(|w| self.at(w.0, w.1)).collect();
        self.p.line(points.clone(), Stroke::new((width + 6.0) * self.k, pal::panel())); // the gap shows that crossing lines do not touch
        self.p.line(points, Stroke::new(width * self.k, color));
    }
    fn dot(&self, x: f32, y: f32, color: Color32) { self.p.circle_filled(self.at(x, y), 4.0 * self.k, color); }
    #[allow(clippy::too_many_arguments)]
    fn words(&self, s: &str, x: f32, y: f32, width: f32, color: Color32, size: f32, strong: bool, side: Side) {
        let mut font = if strong { bold(1.0) } else { plain(1.0) };
        font.size = size * self.k;
        let g = line(self.p, s, font, color, width * self.k * 1.15);
        let c = self.at(x, y + (size + 6.0) / 2.0);
        let from = if side == Side::Left { c.x } else { c.x + (width * self.k - g.size().x) / 2.0 };
        self.p.galley(pos2(from, c.y - g.size().y / 2.0), g, color);
    }
    fn mid(&self, s: &str, x: f32, y: f32, width: f32, color: Color32, size: f32, strong: bool) { self.words(s, x, y, width, color, size, strong, Side::Middle); }
    fn left(&self, s: &str, x: f32, y: f32, width: f32, color: Color32, size: f32, strong: bool) { self.words(s, x, y, width, color, size, strong, Side::Left); }
    fn block(&self, x: f32, y: f32, width: f32, height: f32, border: Color32, lines: &[&str]) {
        let o = self.at(x, y);
        self.p.rect(at(o.x, o.y, width * self.k, height * self.k), 8.0 * self.k, pal::field(), Stroke::new(1.5 * self.k, border), StrokeKind::Middle);
        for (i, s) in lines.iter().enumerate() { self.mid(t(s), x, y + height / 2.0 - lines.len() as f32 * 9.5 + i as f32 * 19.0, width, pal::ink(), 13.0, true); }
    }
    fn to_scope(&self, x: f32, y: f32, channel: usize, lane: usize) { if channel > 0 { self.wire(cable(channel), 3.0, &[(x, y), (x, LANES[lane]), (socket(channel), LANES[lane]), (socket(channel), SCOPE + 14.0)]); } }
    fn label(&self, x: f32, channel: usize, what: &str) { self.left(&format!("{}  {what}", if channel > 0 { format!("CH{channel}") } else { "—".into() }), x, 243.0, 110.0, cable(channel), 13.0, true); }

    /// Differential probe between two wires, with its cable to the scope.
    fn voltage(&self, x: f32, plus: f32, minus: f32, channel: usize, lane: usize, what: &str) {
        self.to_scope(x, PROBE + 38.0, channel, lane);
        self.wire(pal::red(), 2.2, &[(x - 16.0, plus), (x - 16.0, PROBE)]);
        self.wire(pal::muted(), 2.2, &[(x + 16.0, minus), (x + 16.0, PROBE)]);
        self.dot(x - 16.0, plus, pal::red());
        self.dot(x + 16.0, minus, pal::muted());
        self.mid("+", x - 33.0, PROBE - 21.0, 14.0, pal::red(), 15.0, true);
        self.mid("−", x + 20.0, PROBE - 21.0, 14.0, pal::muted(), 15.0, true);
        self.block(x - 47.0, PROBE, 94.0, 38.0, cable(channel), &["Diferansiyel", "Prob"]);
        self.label(x + 7.0, channel, what);
    }
    /// Current probe around one wire. The arrow points to the load.
    fn current(&self, x: f32, wire: f32, channel: usize, lane: usize, what: &str) {
        let color = cable(channel);
        self.to_scope(x, wire + 15.0, channel, lane);
        if channel == 0 { self.wire(color, 3.0, &[(x, wire + 15.0), (x, 262.0)]); }
        let ring: Vec<Pos2> = (0..48).map(|k| { let a = k as f32 * std::f32::consts::TAU / 48.0; self.at(x + 9.0 * a.cos(), wire + 15.0 * a.sin()) }).collect();
        self.p.add(Shape::closed_line(ring, Stroke::new(4.0 * self.k, color)));
        self.p.line_segment([self.at(x + 16.0, wire - 11.0), self.at(x + 46.0, wire - 11.0)], Stroke::new(2.5 * self.k, color));
        self.p.add(Shape::convex_polygon(vec![self.at(x + 54.0, wire - 11.0), self.at(x + 44.0, wire - 6.0), self.at(x + 44.0, wire - 16.0)], color, Stroke::NONE));
        self.left(t("Akım Probu"), x + 7.0, 205.0, 110.0, pal::muted(), 13.0, false);
        self.label(x + 7.0, channel, what);
    }
    fn scope(&self) {
        self.block(230.0, SCOPE, 300.0, 100.0, pal::border(), &[]);
        self.mid(t("Skop"), 230.0, SCOPE + 66.0, 300.0, pal::ink(), 14.0, true);
        for c in 1..=4 {
            self.p.circle(self.at(socket(c), SCOPE + 24.0), 10.0 * self.k, pal::panel(), Stroke::new(3.0 * self.k, pal::channel(c)));
            self.dot(socket(c), SCOPE + 24.0, pal::channel(c));
            self.mid(&format!("CH{c}"), socket(c) - 25.0, SCOPE + 40.0, 50.0, pal::channel(c), 13.0, true);
        }
    }
    fn draw(&self, kind: Wiring, c: &[usize]) {
        if self.k < 0.2 { return; }
        if matches!(kind, Wiring::Network | Wiring::Live) { return self.network(kind == Wiring::Live); }
        self.scope();
        match kind { Wiring::Efficiency => self.efficiency(c), Wiring::ThreePhase => self.three_phase(c), Wiring::Spectrum => self.any_channel(c[0]), Wiring::Emission => self.mains(c[0]), _ => self.one_phase(c) }
    }
    fn network(&self, live: bool) {
        self.wire(pal::blue(), 3.0, &[(170.0, 185.0), (590.0, 185.0)]);
        for x in [170.0, 445.0] { self.mid(t("Ağ Kablosu"), x, 156.0, 145.0, pal::muted(), 13.0, false); }
        self.block(20.0, 130.0, 150.0, 110.0, pal::border(), &["Bilgisayar"]);
        self.block(315.0, 150.0, 130.0, 70.0, pal::border(), &["Modem", "veya Switch"]);
        self.block(590.0, 130.0, 150.0, 110.0, pal::border(), &["Skop", "LAN"]);
        self.mid("192.168.1.35", 590.0, 246.0, 150.0, pal::muted(), 13.0, false);
        self.mid(t("Örnek Adres"), 590.0, 266.0, 150.0, pal::muted(), 13.0, false);
        self.mid(t(if live { "Görüntü ve tuş komutları aynı kablodan gider." } else { "Hepsi aynı ağda olmalı." }), 100.0, 320.0, 560.0, pal::ink(), 14.0, false);
    }
    /// Three wires with their names at the left end.
    fn mains_wires(&self, x: f32, to: f32) {
        for (name, y, color, width) in [("L", 62.0, pal::ink(), 3.0), ("N", 104.0, pal::muted(), 3.0), ("PE", 146.0, pal::green(), 2.0)] { self.wire(color, width, &[(x, y), (to, y)]); self.mid(name, x + 6.0, y - 20.0, 22.0, color, 13.0, true); }
    }
    fn one_phase(&self, c: &[usize]) {
        self.mains_wires(100.0, 650.0);
        self.block(10.0, 40.0, 90.0, 128.0, pal::border(), &["Şebeke"]);
        self.block(650.0, 40.0, 100.0, 128.0, pal::border(), &["Cihaz /", "Yük"]);
        self.voltage(250.0, 62.0, 104.0, c[0], 0, "V");
        self.current(480.0, 62.0, c[1], 3, "I");
        self.left(t("Yüke Doğru"), 496.0, 28.0, 90.0, pal::muted(), 12.0, false);
    }
    /// One signal to the chosen channel, and what the four frequency fields mean on the graph.
    fn any_channel(&self, channel: usize) {
        let color = cable(channel);
        self.wire(color, 3.0, &[(125.0, 106.0), (125.0, 270.0), (socket(channel), 270.0), (socket(channel), SCOPE + 14.0)]);
        self.block(20.0, 20.0, 210.0, 90.0, pal::border(), &[]);
        self.mid(t("Ölçülen Sinyal"), 20.0, 84.0, 210.0, pal::ink(), 13.0, true);
        self.block(78.0, 160.0, 94.0, 38.0, color, &["Prob"]);
        self.left(&format!("CH{channel}"), 132.0, 243.0, 60.0, color, 13.0, true);
        self.p.line((0..86).map(|i| { let x = 2.0 * i as f32; self.at(40.0 + x, 52.0 - 20.0 * ((x * 0.075).sin() + 0.35 * (x * 0.225).sin())) }).collect(), Stroke::new(2.2 * self.k, color));
        let (l, r, top, b) = (290.0, 740.0, 40.0, 190.0);
        let mid = (l + r) / 2.0;
        self.block(l, top, r - l, b - top, pal::border(), &[]);
        self.p.line_segment([self.at(l + 8.0, b - 14.0), self.at(r - 8.0, b - 14.0)], Stroke::new(2.0 * self.k, color));
        for (i, (x, high)) in [(365.0, 82.0), (mid, 58.0), (665.0, 40.0)].into_iter().enumerate() {
            self.p.add(Shape::convex_polygon(vec![self.at(x - 6.0, b - 14.0), self.at(x, b - 14.0 - high), self.at(x + 6.0, b - 14.0)], color, Stroke::NONE));
            self.mid(&tf("{0}. Tepe", &[&(i + 1).to_string()]), x - 45.0, b - 14.0 - high - 22.0, 90.0, pal::orange(), 13.0, true);
        }
        self.left(t("Başlangıç"), l, b + 5.0, 100.0, pal::ink(), 13.0, true);
        self.mid(t("Merkez"), mid - 50.0, b + 5.0, 100.0, pal::ink(), 13.0, true);
        self.mid(t("Bitiş"), r - 60.0, b + 5.0, 80.0, pal::ink(), 13.0, true);
        let pen = Stroke::new(1.6 * self.k, pal::muted());
        for (a, z) in [(l, mid - 28.0), (r, mid + 28.0)] { self.p.line_segment([self.at(a, 25.0), self.at(z, 25.0)], pen); let into = if a == l { 7.0 } else { -7.0 }; self.p.line(vec![self.at(a + into, 21.0), self.at(a, 25.0), self.at(a + into, 29.0)], pen); }
        self.mid("Span", mid - 28.0, 15.0, 56.0, pal::ink(), 13.0, true);
    }
    /// Device behind a LISN, whose measuring output goes through a limiter and a terminator to the scope.
    fn mains(&self, channel: usize) {
        let (out, plug, color) = (365.0, socket(channel), cable(channel));
        self.mains_wires(100.0, 300.0);
        self.mains_wires(440.0, 640.0);
        self.wire(color, 3.0, &[(out, 168.0), (out, 264.0), (plug, 264.0), (plug, SCOPE + 14.0)]);
        self.dot(out, 168.0, color);
        self.block(10.0, 40.0, 90.0, 128.0, pal::border(), &["Şebeke"]);
        self.block(290.0, 40.0, 150.0, 128.0, pal::orange(), &["LISN", "50 Ω / 50 µH"]);
        self.block(640.0, 40.0, 110.0, 128.0, pal::border(), &["Cihaz"]);
        self.left(t("50 Ω Ölçüm Çıkışı"), out + 12.0, 174.0, 180.0, color, 13.0, true);
        self.block(out - 52.0, 204.0, 104.0, 34.0, color, &["Sınırlayıcı"]);
        self.left(t("Koaksiyel Kablo"), out + 62.0, 212.0, 160.0, pal::muted(), 13.0, false);
        self.block(plug - 27.0, 280.0, 54.0, 28.0, color, &["50 Ω"]);
        self.left(t("Skop ucunda"), 545.0, 276.0, 205.0, pal::muted(), 13.0, false);
        self.left(t("50 Ω sonlandırıcı"), 545.0, 295.0, 205.0, pal::muted(), 13.0, false);
    }
    fn efficiency(&self, c: &[usize]) {
        let (plus, minus) = (72.0, 134.0);
        for x in [85.0, 425.0] { self.wire(pal::ink(), 3.0, &[(x, plus), (x + 245.0, plus)]); self.wire(pal::muted(), 3.0, &[(x, minus), (x + 245.0, minus)]); }
        self.block(5.0, 44.0, 80.0, 118.0, pal::border(), &["Kaynak"]);
        self.block(330.0, 44.0, 95.0, 118.0, pal::border(), &["Dönüştürücü"]);
        self.block(670.0, 44.0, 80.0, 118.0, pal::border(), &["Yük"]);
        self.mid(t("Giriş"), 85.0, 16.0, 245.0, pal::ink(), 14.0, true);
        self.mid(t("Çıkış"), 425.0, 16.0, 245.0, pal::ink(), 14.0, true);
        for (s, x, y, color) in [("L / +", 89.0, plus, pal::ink()), ("N / −", 89.0, minus, pal::muted()), ("+", 432.0, plus, pal::ink()), ("−", 432.0, minus, pal::muted())] { self.left(s, x, y - 20.0, 40.0, color, 12.5, true); }
        self.voltage(278.0, plus, minus, c[0], 1, "V");
        self.current(135.0, plus, c[1], 0, "I");
        self.voltage(495.0, plus, minus, c[2], 2, "V");
        self.current(602.0, plus, c[3], 3, "I");
    }
    fn three_phase(&self, c: &[usize]) {
        let rows = [56.0, 98.0, 140.0];
        for (p, y) in rows.into_iter().enumerate() { self.wire(pal::phase(p), 3.0, &[(85.0, y), (670.0, y)]); self.mid(PHASES[p], 92.0, y - 20.0, 20.0, pal::phase(p), 14.0, true); }
        self.block(5.0, 34.0, 80.0, 128.0, pal::border(), &["3-Faz", "Kaynak"]);
        self.block(670.0, 34.0, 80.0, 128.0, pal::border(), &["Motor"]);
        self.voltage(180.0, rows[0], rows[2], c[0], 0, "V R-T");
        self.current(300.0, rows[0], c[1], 1, "I R");
        self.voltage(455.0, rows[1], rows[2], c[2], 2, "V S-T");
        self.current(585.0, rows[1], c[3], 3, "I S");
        self.left(t("Yüke Doğru"), 316.0, rows[0] - 34.0, 90.0, pal::muted(), 12.0, false);
    }
}

#[cfg(test)]
mod tests { #[test] fn everything_is_translated() { for s in super::sentences() { assert!(crate::i18n::knows(s), "{s}"); } } }
