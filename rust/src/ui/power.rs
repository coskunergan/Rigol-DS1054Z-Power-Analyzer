//! Power quality: values, waveforms and vectors of one voltage and one current channel.

use super::core::{depth_text, mode_text, Core, Job};
use super::theme::{self, at, bold, caption, card, combo, label, left_button, plain, strong, text, Glyph, Role as Look, Side};
use super::waves::{vectors, Wanted, WaveView};
use super::{raster, Dialog};
use crate::demo::SIGNALS;
use crate::excel;
use crate::i18n::{group, t, tf, units};
use crate::palette::{self as pal, Tone};
use crate::plot::{number, percent, warnings};
use crate::power::{PowerResult, SignalResult};
use crate::prefs::Role;
use crate::report::{Plot, Report};
use egui::{pos2, vec2, Painter, Rect, Ui};
use std::path::PathBuf;
use std::sync::Arc;

pub const TILES: [&str; 8] = ["V RMS", "I RMS", "P", "S", "Q", "PF", "Cos φ", "Frekans"];
pub const HEADS: [&str; 7] = ["", "Ortalama (DC)", "Tepe +", "Tepe −", "Tepe Faktörü", "THD", "Temel (RMS)"];
const COLUMNS: [f32; 8] = [14.0, 130.0, 254.0, 372.0, 490.0, 612.0, 716.0, 850.0];

#[derive(Default)]
pub struct PowerPage { pub wave: WaveView, shown: Option<Arc<PowerResult>>, /// Part of an Excel file that is written.
    pub part: Option<usize> }

pub fn tiles(r: Option<&PowerResult>) -> [String; 8] {
    let Some(r) = r else { return std::array::from_fn(|_| "—".into()) };
    let direct = !r.alternating() && [&r.voltage, &r.current].into_iter().flatten().any(|s| s.mean.abs() > 0.02 * s.wave.per_div() * s.wave.step);
    let rms = |s: &Option<SignalResult>, unit: &str| s.as_ref().map_or("—".into(), |s| units::four(s.rms, unit));
    [rms(&r.voltage, "V"), rms(&r.current, "A"), units::four(r.p, "W"), units::four(r.s, "VA"), units::four(r.q, "var"), number(r.pf, 3), number(r.cos_phi(), 3), if direct { "DC".into() } else { units::four(r.frequency, "Hz") }]
}
/// The line of one signal in the table of details.
pub fn row(s: Option<&SignalResult>, channel: usize, name: &str, unit: &str) -> [String; 7] {
    let head = match s { Some(s) => format!("CH{}  {}", s.wave.channel, t(name)), None if channel > 0 => format!("CH{channel}  {}", t(name)), None => t(name).into() };
    let Some(s) = s else { let mut all: [String; 7] = std::array::from_fn(|_| "—".into()); all[0] = head; return all };
    let ac = |x: String| if s.alternating { x } else { "—".into() };
    [head, units::four(s.mean, unit), units::four(s.max, unit), units::four(s.min, unit), number(s.crest(), 2), ac(percent(s.thd, 2)), ac(units::four(s.fundamental(), unit))]
}
/// What the foot of a waveform says about its record.
pub fn info(r: &PowerResult) -> String {
    let opened = if r.opened { format!("{}  ·  ", r.taken.format("%d.%m.%Y %H:%M")) } else { String::new() };
    let mode = if r.mode.is_empty() { String::new() } else { format!("{}  ·  ", r.mode) };
    let time = if r.alternating() { format!("{} {}  ·  {}", group(r.cycles as i64), t("periyot"), units::four(r.cycles as f64 / r.frequency, "s")) } else { units::four(r.points as f64 * r.interval, "s") };
    format!("{opened}{mode}{} {}  ·  {}  ·  {time}", group(r.points as i64), t("nokta"), units::format(1.0 / r.interval, "Sa/s"))
}
fn values(p: &Painter, o: Rect, r: Option<&PowerResult>, selected: [usize; 2]) {
    theme::surface(p, o, &[]);
    let channel = |s: Option<&SignalResult>, c: usize| pal::channel(s.map_or(c.max(1), |s| s.wave.channel));
    let colours = [channel(r.and_then(|r| r.voltage.as_ref()), selected[0]), channel(r.and_then(|r| r.current.as_ref()), selected[1]), pal::orange(), pal::green(), pal::ink(), pal::ink(), pal::ink(), pal::ink()];
    for (k, s) in tiles(r).iter().enumerate() {
        let x = o.left() + 14.0 + k as f32 * 105.0;
        text(p, at(x, o.top() + 8.0, 100.0, 20.0), t(TILES[k]), plain(9.0), pal::muted(), Side::Left);
        text(p, at(x, o.top() + 30.0, 101.0, 32.0), s, bold(12.5), colours[k], Side::Left);
    }
}
fn details(p: &Painter, o: Rect, r: Option<&PowerResult>, selected: [usize; 2]) {
    theme::surface(p, o, &[32.0, 63.0]);
    let place = |c: usize, y: f32, h: f32| at(o.left() + COLUMNS[c], o.top() + y, COLUMNS[c + 1] - COLUMNS[c] - 4.0, h);
    for (c, h) in HEADS.iter().enumerate().skip(1) { text(p, place(c, 6.0, 24.0), t(h), plain(9.0), pal::muted(), Side::Left); }
    for (k, (name, unit)) in [("Gerilim", "V"), ("Akım", "A")].into_iter().enumerate() {
        let s = r.and_then(|r| if k == 0 { r.voltage.as_ref() } else { r.current.as_ref() });
        let colour = match s { Some(s) => pal::channel(s.wave.channel), None if selected[k] == 0 => pal::muted(), None => pal::channel(selected[k]) };
        for (c, cell) in row(s, selected[k], name, unit).iter().enumerate() { text(p, place(c, 34.0 + k as f32 * 31.0, 28.0), cell, if c == 0 { bold(10.0) } else { plain(10.0) }, if c == 0 { colour } else { pal::ink() }, Side::Left); }
    }
    if let Some(r) = r { text(p, at(o.left() + 14.0, o.top() + 97.0, 836.0, 24.0), &warnings(r, true).join("   ·   "), plain(9.0), pal::orange(), Side::Left); }
}

/// The buttons above a graph, from the right. Returns the pressed one: picture, reset, larger, smaller.
pub fn tools(ui: &Ui, right: f32, y: f32, picture: bool, reset: bool, larger: bool, smaller: bool) -> Option<usize> {
    let mut x = right;
    let mut pressed = None;
    for (k, (glyph, key, wide, on)) in [(Glyph::Camera, "Resim Kaydet", 150.0, picture), (Glyph::Fit, "Sıfırla", 90.0, reset), (Glyph::ZoomIn, "Yakınlaştır", 118.0, larger), (Glyph::ZoomOut, "Uzaklaştır", 118.0, smaller)].into_iter().enumerate() {
        x -= wide;
        if left_button(ui, at(x, y, wide, 28.0), glyph, t(key), Look::Normal, on, 9.0) { pressed = Some(k); }
        x -= 6.0;
    }
    pressed
}
/// The pair of buttons that starts a measurement, the same on every page.
pub fn start_buttons(core: &Core, ui: &Ui, x: f32, y: f32) -> (bool, bool) {
    let single = left_button(ui, at(x, y, 176.0, 32.0), if core.working { Glyph::Stop } else { Glyph::One }, t(if core.working { "Durdur" } else { "Tek Ölçüm" }), if core.working { Look::Danger } else { Look::Accent }, core.can_press(), 9.5);
    (single, left_button(ui, at(x, y + 36.0, 176.0, 32.0), Glyph::Auto, t("Otomatik Ayar"), Look::Normal, core.ready(), 9.5))
}

impl PowerPage {
    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect, dialog: &mut Option<Dialog>) {
        self.follow(core);
        let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
        let side = if core.demo { 388.0 } else { 355.0 };
        card(ui, put(0.0, 0.0, 200.0, side), &[]);
        strong(ui, put(12.0, 6.0, 176.0, 24.0), t("Güç Kalitesi"), 11.0, Tone::Ink);
        label(ui, put(12.0, 29.0, 180.0, 20.0), &core.state.text, 9.0, core.state.tone);
        let (single, auto) = start_buttons(core, ui, r.left() + 12.0, r.top() + 53.0);
        if single { core.press_single(); }
        if auto { core.start(Job::Auto, None); }

        for (k, key) in ["Time/Div", "Nokta", "Mod", "Gerilim", "Akım", "Güç"].iter().enumerate() { caption(ui, put(12.0, 126.0 + k as f32 * 31.0, 56.0, 28.0), key); }
        let spot = |k: usize| put(68.0, 126.0 + k as f32 * 31.0, 120.0, 28.0);
        let (idle, free) = (core.ready(), !core.working);
        choose_time(core, ui, spot(0));
        choose_depth(core, ui, spot(1));
        let (modes, mut mode) = (core.modes.iter().map(|m| mode_text(m)).map(String::from).collect::<Vec<_>>(), core.mode);
        if combo(ui, spot(2), &modes, &mut mode, idle) { core.choose_mode(mode); }
        for (k, role) in [(3, Role::Voltage), (4, Role::Current)] {
            let all = core.prefs.candidates(role);
            let mut chosen = all.iter().position(|&c| c == core.prefs.channel(role)).unwrap_or(0);
            let names: Vec<String> = all.iter().map(|&c| if c == 0 { t("Yok").into() } else { format!("CH{c}") }).collect();
            if combo(ui, spot(k), &names, &mut chosen, free) { core.prefs.set_channel(role, all[chosen]); core.store(); }
        }
        let mut curve = core.prefs.number("PowerCurve", 2, 2);
        if combo(ui, spot(5), &[t("Aktif"), t("Görünür"), t("İkisi")], &mut curve, true) { core.prefs.set_number("PowerCurve", curve); core.store(); }
        self.wave.hide_active = curve == 1;
        self.wave.hide_apparent = curve == 0;
        let writing = self.part.map(|p| format!("% {p}"));
        if left_button(ui, put(12.0, 314.0, 176.0, 32.0), Glyph::Table, writing.as_deref().unwrap_or(t("Excel Kaydet")), Look::Normal, core.last.is_some() && core.saving == 0 && !core.asking, 9.5) { *dialog = self.excel(core); }
        if core.demo {
            caption(ui, put(12.0, 351.0, 56.0, 28.0), "Demo");
            let mut signal = core.demo_signal;
            if combo(ui, put(68.0, 351.0, 120.0, 28.0), &SIGNALS.map(t), &mut signal, free) { core.choose_signal(signal); }
        }
        let high = (r.height() - side - 10.0).clamp(60.0, 218.0);
        card(ui, put(0.0, side + 10.0, 200.0, high), &[]);
        let last = core.last.clone();
        vectors(ui.painter(), put(8.0, side + 16.0, 184.0, high - 12.0), last.as_deref());

        let wide = r.width() - 212.0;
        values(ui.painter(), put(212.0, 0.0, wide, 72.0), last.as_deref(), core.selected());
        details(ui.painter(), put(212.0, 82.0, wide, 126.0), last.as_deref(), core.selected());
        card(ui, put(212.0, 218.0, wide, r.height() - 218.0), &[]);
        caption(ui, put(226.0, 225.0, 346.0, 28.0), "Tekerlek: Yatay  ·  Eksen Üzerinde: Dikey  ·  Sürükle: Kaydır");
        let mut photo = false;
        match tools(ui, r.right() - 8.0, r.top() + 224.0, last.is_some(), self.wave.can_reset(), self.wave.can_zoom_in(), self.wave.can_zoom_out()) {
            Some(0) => photo = true,
            Some(1) => self.wave.reset(),
            Some(2) => self.wave.zoom(1.6, 0.5),
            Some(3) => self.wave.zoom(1.0 / 1.6, 0.5),
            _ => {}
        }
        self.wave.demo = core.demo;
        self.wave.message = t(if core.client.is_none() { "Ölçüm için skopa bağlanın." } else { "Tek Ölçüm veya Otomatik Ayar'a basın." }).into();
        photo |= matches!(self.wave.show(ui, put(220.0, 256.0, wide - 16.0, r.height() - 262.0)), Wanted::Picture);
        if photo { self.photo(core); }
    }
    /// The page follows the measurement of the program.
    pub fn follow(&mut self, core: &Core) {
        let same = match (&self.shown, &core.last) { (Some(a), Some(b)) => Arc::ptr_eq(a, b), (None, None) => true, _ => false };
        if !same { self.shown = core.last.clone(); self.wave.set(core.last.clone()); }
        self.wave.info = core.last.as_ref().map_or(String::new(), |r| info(r)); // also takes a new language
    }
    pub fn report(&self, r: &Arc<PowerResult>) -> Report {
        let mut p = Report::new(t("Güç Kalitesi"), r.clone());
        p.vector = true;
        p.tile_names = TILES.iter().map(|s| s.to_string()).collect();
        p.tiles = tiles(Some(r)).to_vec();
        p.heads = HEADS.iter().map(|s| s.to_string()).collect();
        p.widths = vec![1.1, 1.0, 1.0, 1.0, 1.0, 0.8, 1.0];
        p.notes = warnings(r, true);
        for (s, name, unit) in [(&r.voltage, "Gerilim", "V"), (&r.current, "Akım", "A")] { if let Some(s) = s { p.rows.push(row(Some(s), 0, name, unit).to_vec()); } }
        p.plots.push(Plot::Wave { title: t("Dalga Şekli").into(), result: r.clone(), from: self.wave.from, count: self.wave.count, active: !self.wave.hide_active, apparent: !self.wave.hide_apparent, tops: self.wave.tops });
        p
    }
    /// Values, waveform as zoomed now, and vectors, without the controls of the page.
    fn photo(&mut self, core: &mut Core) {
        let Some(r) = core.last.clone() else { return };
        let picture = self.picture(&r);
        core.ask_save(&r, "", "PNG Resmi", "png", move |a, file| a.core.write(file, move |f| raster::save(&picture, f)));
    }
    pub fn picture(&self, r: &Arc<PowerResult>) -> egui::ColorImage {
        let size = self.wave.size().max(vec2(848.0, 212.0));
        let (w, h) = (204.0 + size.x + 30.0, 46.0 + 72.0 + 126.0 + size.y + 40.0);
        let state = std::cell::RefCell::new(self.wave.alike());
        { let mut v = state.borrow_mut(); v.set(Some(r.clone())); v.look(self.wave.from, self.wave.count); v.tops = self.wave.tops; v.info = info(r); }
        raster::picture(w, h, |p| {
            header(p, w, t("Güç Kalitesi"), r);
            values(p, at(204.0, 46.0, size.x.max(864.0), 72.0), Some(r), [0, 0]);
            details(p, at(204.0, 128.0, size.x.max(864.0), 126.0), Some(r), [0, 0]);
            vectors(p, at(10.0, 46.0, 184.0, 200.0), Some(r));
            state.borrow_mut().draw(p, at(204.0, 264.0, size.x, size.y));
        })
    }
    fn excel(&self, core: &Core) -> Option<Dialog> {
        let r = core.last.clone()?;
        let first = self.wave.from.floor().max(0.0) as usize;
        let count = (r.points - first).min(self.wave.count.ceil() as usize);
        let (big, big_part) = (r.points > excel::MOST_ROWS, count > excel::MOST_ROWS);
        let note = if !big { String::new() } else {
            format!("{}\n\n{}", tf("Bu kayıtta {0} satır var. Excel bir sayfada en çok 1.048.576 satır açabilir, bu yüzden tüm kayıt Excel yerine CSV dosyası olarak kaydedilecek (yaklaşık {1} MB).", &[&group(r.points as i64), &group((r.points as i64 * 46 / 1_000_000).max(1))]),
                t(if big_part { "Excel dosyası için grafiği yakınlaştırın ve yalnız görünen aralığı kaydedin." } else { "Excel dosyası için açılan pencerede yalnız görünen aralığı seçin." }))
        };
        let mut d = Dialog::new(t(if big { "Kayıt Excel İçin Çok Büyük" } else { "Excel Kaydet" }), &note);
        for (key, first, count, csv) in [(if big { "CSV, Tüm Kayıt" } else { "Excel, Tüm Kayıt" }, 0, r.points, big), (if big_part { "CSV, Ekranda Görünen Aralık" } else { "Excel, Ekranda Görünen Aralık" }, first, count, big_part)] {
            let r = r.clone();
            d = d.with(t(key), move |a| { let own = r.clone(); a.core.ask_save(&r, "", if csv { "CSV" } else { "Excel" }, if csv { "csv" } else { "xlsx" }, move |a, file| write_excel(a, own, file, first, count, csv)); });
        }
        Some(d)
    }
}
fn write_excel(a: &mut super::App, r: Arc<PowerResult>, file: PathBuf, first: usize, count: usize, csv: bool) {
    a.core.say(&format!("{}…", t(if csv { "CSV kaydediliyor" } else { "Excel kaydediliyor" })), Tone::Accent, "");
    let poster = a.core.poster.clone();
    a.power.part = Some(0);
    a.core.background(false, "Kaydedilemedi:", move || {
        let shown = std::cell::Cell::new(0);
        let progress = |part: f64| { let now = (part * 100.0) as usize; if shown.replace(now) != now { poster.post(move |a| if a.power.part.is_some() { a.power.part = Some(now); }); } };
        let done = super::core::guarded(|| if csv { excel::save_text(&file, &r, first, count, &progress) } else { excel::save(&file, &r, first, count, &progress) });
        poster.post(|a| a.power.part = None);
        done?;
        Ok(Box::new(move |a: &mut super::App| a.core.saved(&file)))
    });
}
/// First line of a saved picture.
pub fn header(p: &Painter, w: f32, title: &str, r: &PowerResult) {
    p.rect_filled(p.clip_rect(), 0.0, pal::panel());
    text(p, Rect::from_min_max(pos2(10.0, 5.0), pos2(w / 2.0, 41.0)), &format!("{title}{}", if r.demo { "  ·  DEMO" } else { "" }), bold(12.0), pal::ink(), Side::Left);
    text(p, Rect::from_min_max(pos2(w / 2.0, 5.0), pos2(w - 12.0, 41.0)), &format!("{}  ·  {}", r.device, r.taken.format("%d.%m.%Y %H:%M:%S")), plain(9.0), pal::muted(), Side::Right);
}
pub fn choose_time(core: &mut Core, ui: &mut Ui, r: Rect) { let (times, mut k) = (core.times.iter().map(|&x| units::format(x, "s")).collect::<Vec<_>>(), core.time); if combo(ui, r, &times, &mut k, core.ready()) { core.choose_time(k); } }
pub fn choose_depth(core: &mut Core, ui: &mut Ui, r: Rect) { let (all, mut k) = (core.depths.iter().map(|&d| depth_text(d)).collect::<Vec<_>>(), core.depth); if combo(ui, r, &all, &mut k, !core.working) { core.choose_depth(k); } }
