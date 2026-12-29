//! Harmonics up to the 100th, compared with a standard. It shows the record of the power page, so both pages always speak
//! about the same measurement; channels, points and time base are chosen there.

use super::core::{Core, Job};
use super::power::{header, start_buttons};
use super::raster;
use super::theme::{self, at, bold, caption, card, combo, label, left_button, plain, strong, surface, text, touch, Glyph, Role, Side};
use super::waves::notches;
use crate::excel;
use crate::i18n::{fixed, t, tf, units};
use crate::limits::{check, classes, HarmonicCheck, LimitState, FULL_NAMES, STANDARDS};
use crate::palette::{self as pal, Tone};
use crate::plot::{order_step, percent, BarScale, HarmonicData};
use crate::power::PowerResult;
use crate::prefs::Preferences;
use crate::report::{Harmonics, Report};
use egui::{pos2, vec2, Color32, Painter, Pos2, Rect, Sense, Stroke, Ui};
use std::sync::Arc;

const TILES: [&str; 6] = ["THD", "RMS", "Temel (RMS)", "Frekans", "En Yakın Sınır", "Sonuç"];
const PLACES: [f32; 7] = [14.0, 144.0, 274.0, 404.0, 534.0, 694.0, 860.0];
const ORDERS: [usize; 4] = [20, 40, 50, 100];
const HEADS: [&str; 7] = ["Sıra", "Frekans", "RMS", "%", "Açı", "Sınır", ""];
const EDGES: [f32; 8] = [0.0, 34.0, 104.0, 172.0, 222.0, 278.0, 346.0, 368.0];
const HEAD: f32 = 26.0;
const ROW: f32 = 21.0;

/// What is chosen on the page.
struct Choice { voltage: bool, standard: usize, kind: usize, percent: bool, log: bool, orders: usize, stacked: bool }
impl Choice {
    fn of(p: &Preferences) -> Choice {
        let standard = p.number("HarmonicStandard", 1, STANDARDS.len() - 1);
        Choice { voltage: p.flag("HarmonicVoltage", false), standard, kind: p.number(&format!("HarmonicClass{standard}"), 0, 3).min(classes(standard).len() - 1), percent: !p.flag("HarmonicRms", false), log: p.flag("HarmonicLog", false), orders: p.number("HarmonicOrders", 40, 100), stacked: p.flag("HarmonicStacked", false) }
    }
}
/// Everything the page shows for one record.
struct Shown { data: Option<HarmonicData>, check: Arc<HarmonicCheck>, tiles: [(String, Tone); 6], heading: String, notes: String }
fn shown(core: &Core, c: &Choice) -> Shown {
    let r = core.last.as_ref();
    let check = Arc::new(check(r.map(|r| &**r), c.voltage, c.standard, c.kind));
    let data = r.and_then(|r| HarmonicData::new(r.clone(), c.voltage, check.clone(), c.percent, c.orders));
    let s = r.and_then(|r| if c.voltage { r.voltage.as_ref() } else { r.current.as_ref() });
    let own = s.map_or(Tone::Ink, |s| Tone::Channel(s.wave.channel));
    let unit = if c.voltage { "V" } else { "A" };
    let none = || "—".to_string();
    let tiles = [
        (if data.is_some() { percent(s.unwrap().thd, 2) } else { none() }, own),
        (s.map_or(none(), |s| units::four(s.rms, unit)), own),
        (if data.is_some() { units::four(s.unwrap().fundamental(), unit) } else { none() }, own),
        (if data.is_some() { units::four(r.unwrap().frequency, "Hz") } else { none() }, Tone::Ink),
        (if check.worst_order == 0 { none() } else { format!("{}  % {}", tf("{0}. Harmonik", &[&check.worst_order.to_string()]), fixed((check.worst_ratio * 100.0).min(9999.0), 0)) }, if check.worst_ratio > 1.0 { Tone::Danger } else { Tone::Ink }),
        match check.passed { None => (none(), Tone::Muted), Some(true) => (t("GEÇTİ").into(), Tone::Success), Some(false) => (t("KALDI").into(), Tone::Danger) },
    ];
    let name = format!("{}{}", if data.is_some() { format!("CH{}  ", s.unwrap().wave.channel) } else { String::new() }, t(if c.voltage { "Gerilim" } else { "Akım" }));
    let heading = if c.standard == 0 { name } else { format!("{name}   ·   {}   ·   {} {}", FULL_NAMES[c.standard], t("Sınıf"), classes(c.standard)[c.kind]) };
    Shown { notes: check.notes.join("   ·   "), data, check, tiles, heading }
}
/// The harmonics as chosen on the page, for the report of the measurement.
pub fn add_to(report: &mut Report, core: &Core) {
    let c = Choice::of(&core.prefs);
    let s = shown(core, &c);
    if let Some(data) = s.data { report.harmonics = Some(Harmonics { data, log: c.log, title: s.heading, notes: s.notes, names: TILES.map(String::from).to_vec(), tiles: s.tiles.map(|x| x.0).to_vec() }); }
}

fn values(p: &Painter, r: Rect, s: &Shown) {
    surface(p, r, &[70.0]);
    for (k, (value, tone)) in s.tiles.iter().enumerate() {
        let wide = PLACES[k + 1] - PLACES[k];
        text(p, at(r.left() + PLACES[k], r.top() + 8.0, wide - 4.0, 20.0), t(TILES[k]), plain(9.0), pal::muted(), Side::Left);
        text(p, at(r.left() + PLACES[k], r.top() + 30.0, wide - 4.0, 32.0), value, if k == 4 && s.check.worst_order > 0 { bold(9.0) } else { bold(13.0) }, tone.color(), Side::Left);
    }
    text(p, at(r.left() + 14.0, r.top() + 72.0, 836.0, 22.0), &s.notes, plain(9.0), pal::orange(), Side::Left);
}
fn area(r: Rect) -> Rect { Rect::from_min_max(pos2(r.left() + 56.0, r.top() + 18.0), pos2(r.right() - 12.0, r.bottom() - 20.0)) }
/// Bars of the harmonics with the limit of each as a mark.
fn bars(p: &Painter, r: Rect, d: &HarmonicData, log: bool, demo: bool, marked: [usize; 2]) {
    let a = area(r);
    if a.width() < 40.0 || a.height() < 30.0 { return; }
    let s = BarScale::new(d, log);
    let y = |v: f64| a.bottom() - s.part(v) * a.height();
    let pen = Stroke::new(1.0, pal::grid());
    for (v, name) in &s.ticks { let at_ = y(*v); p.line_segment([pos2(a.left(), at_), pos2(a.right(), at_)], pen); text(p, Rect::from_min_max(pos2(r.left(), at_ - 8.0), pos2(a.left() - 4.0, at_ + 8.0)), name, plain(8.0), pal::muted(), Side::Right); }
    let count = s.values.len();
    let wide = a.width() / count as f32;
    let bar = (wide * 0.62).clamp(1.0, 26.0);
    let step = order_step(wide, 22.0);
    let own = d.color(pal::dark());
    for (k, (&v, &limit)) in s.values.iter().zip(&s.limits).enumerate() {
        let n = k + 1;
        let x = a.left() + (k as f32 + 0.5) * wide;
        if marked.contains(&n) { p.rect_filled(at(a.left() + k as f32 * wide, a.top(), wide, a.height()), 0.0, pal::field()); }
        let fill = if d.check.states[k] == LimitState::Fail { pal::red() } else if k == 0 { pal::faded(own, 110) } else { own };
        let high = (a.bottom() - y(v)).max(if v > s.floor { 1.0 } else { 0.0 });
        p.rect_filled(at(x - bar / 2.0, a.bottom() - high, bar, high), 0.0, fill);
        if !limit.is_nan() && limit <= s.top { let half = bar.max(wide * 0.86) / 2.0; p.line_segment([pos2(x - half, y(limit)), pos2(x + half, y(limit))], Stroke::new(2.0, pal::orange())); }
        if n == 1 || n % step == 0 { text(p, at(x - 20.0, a.bottom() + 2.0, 40.0, 16.0), &n.to_string(), plain(8.0), pal::muted(), Side::Middle); }
    }
    if s.values[0] > s.top { text(p, at(a.left() + 0.5 * wide - bar / 2.0, r.top() + 1.0, 200.0, 16.0), &format!("{}  ↑", d.text(d.signal().fundamental())), plain(8.0), own, Side::Left); } // the bar goes on
    theme::watermark(p, demo, r);
}
fn pointed(p: &Painter, r: Rect, d: &HarmonicData, n: usize) {
    let a = area(r);
    let rms = d.signal().harmonics[n - 1];
    let limit = d.check.limits[n - 1];
    let mut lines = vec![
        (format!("{}   {}", tf("{0}. Harmonik", &[&n.to_string()]), units::four(n as f64 * d.result.frequency, "Hz")), pal::ink()),
        (format!("{}   % {}", units::four(rms, d.unit()), fixed(rms / d.signal().fundamental() * 100.0, 2)), d.color(pal::dark())),
        (format!("{}   {}", t("Açı"), d.angle_text(n)), pal::muted()),
    ];
    if !limit.is_nan() { lines.push((format!("{}   {}", t("Sınır"), d.text(limit)), if d.check.states[n - 1] == LimitState::Fail { pal::red() } else { pal::orange() })); }
    theme::bubble(p, pos2(a.left() + (n as f32 - 0.5) * a.width() / d.count() as f32, a.top() + 40.0), r, &lines);
}

/// How the rows of the table are spread: a wide table continues in further columns to the right.
#[derive(Clone, Copy)]
struct Spread { rows: usize, blocks: usize, wide: f32 }
impl Spread {
    fn blocks(width: f32) -> usize { (((width - 10.0) / (EDGES[7] + 4.0)) as usize).max(1) }
    fn of(r: Rect) -> Spread { let blocks = Spread::blocks(r.width()); Spread { rows: (((r.height() - HEAD) / ROW) as usize).max(1), blocks, wide: (r.width() - 10.0) / blocks as f32 } }
    fn shown(&self) -> usize { self.rows * self.blocks }
    /// Height at which every row is visible.
    fn high(count: usize, width: f32) -> f32 { HEAD + count.div_ceil(Spread::blocks(width)).max(1) as f32 * ROW }
}
fn tick(p: &Painter, r: Rect, ok: bool, color: Color32) {
    let c = pos2(r.right() - 7.0, r.center().y);
    let pen = Stroke::new(1.8, color);
    if ok { p.line(vec![pos2(c.x - 5.0, c.y), pos2(c.x - 1.5, c.y + 3.5), pos2(c.x + 5.0, c.y - 4.0)], pen); } else { p.line_segment([pos2(c.x - 4.0, c.y - 4.0), pos2(c.x + 4.0, c.y + 4.0)], pen); p.line_segment([pos2(c.x + 4.0, c.y - 4.0), pos2(c.x - 4.0, c.y + 4.0)], pen); }
}
fn table(p: &Painter, r: Rect, d: Option<&HarmonicData>, first: usize, selected: usize) {
    let s = Spread::of(r);
    let cell = |left: f32, c: usize, top: f32, high: f32| at(left + EDGES[c], top, EDGES[c + 1] - EDGES[c] - 4.0, high);
    for b in 0..s.blocks {
        let left = r.left() + b as f32 * s.wide;
        for (c, h) in HEADS.iter().enumerate().filter(|h| !h.1.is_empty()) { text(p, cell(left, c, r.top(), HEAD), t(h), plain(8.5), pal::muted(), Side::Right); }
        p.line_segment([pos2(left, r.top() + HEAD - 1.0), pos2(left + EDGES[7], r.top() + HEAD - 1.0)], Stroke::new(1.0, pal::grid()));
    }
    let Some(d) = d else { return };
    for k in first..d.count().min(first + s.shown()) {
        let (row, left) = ((k - first) % s.rows, r.left() + ((k - first) / s.rows) as f32 * s.wide);
        let top = r.top() + HEAD + row as f32 * ROW;
        let whole = at(left, top, EDGES[7], ROW);
        if k + 1 == selected { p.rect_filled(whole, 0.0, pal::field_hover()); } else if row % 2 == 1 { p.rect_filled(whole, 0.0, pal::faded(pal::field(), 110)); }
        let state = d.check.states[k];
        let failed = state == LimitState::Fail;
        let ink = if failed { pal::red() } else { pal::ink() };
        for (c, s) in d.row(k + 1).iter().enumerate() { text(p, cell(left, c, top, ROW), s, if c == 0 || failed { bold(9.0) } else { plain(9.0) }, if matches!(c, 1 | 4) || c == 5 && !failed { pal::muted() } else { ink }, Side::Right); }
        if state != LimitState::None { tick(p, cell(left, 6, top, ROW), !failed, if failed { pal::red() } else if state == LimitState::Ignored { pal::muted() } else { pal::green() }); }
    }
}
fn thumb(r: Rect, count: usize, first: usize) -> Option<Rect> {
    let shown = Spread::of(r).shown();
    if count <= shown { return None; }
    let track = r.height() - HEAD;
    let high = (track * shown as f32 / count as f32).max(24.0);
    Some(at(r.right() - 7.0, r.top() + HEAD + (track - high) * first as f32 / (count - shown) as f32, 6.0, high))
}

#[derive(Default)]
pub struct HarmonicPage { selected: usize, first: usize, grab: Option<(f32, usize)>, view: egui::Vec2, list: egui::Vec2 }
impl HarmonicPage {
    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect) {
        let mut c = Choice::of(&core.prefs);
        let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
        card(ui, put(0.0, 0.0, 200.0, 426.0), &[]);
        strong(ui, put(12.0, 6.0, 176.0, 24.0), t("Harmonikler"), 11.0, Tone::Ink);
        label(ui, put(12.0, 29.0, 180.0, 20.0), &core.state.text, 9.0, core.state.tone);
        let (single, auto) = start_buttons(core, ui, r.left() + 12.0, r.top() + 53.0);
        if single { core.press_single(); }
        if auto { core.start(Job::Auto, None); }
        for (k, key) in ["Sinyal", "Standart", "Sınıf", "Birim", "Ölçek", "Sıra", "Yerleşim"].iter().enumerate() { caption(ui, put(12.0, 126.0 + k as f32 * 31.0, 54.0, 28.0), key); }
        let spot = |k: usize| put(66.0, 126.0 + k as f32 * 31.0, 122.0, 28.0);
        let (mut signal, mut unit, mut scale, mut stacked) = (!c.voltage as usize, !c.percent as usize, c.log as usize, c.stacked as usize);
        let mut orders = ORDERS.iter().position(|&o| o == c.orders).unwrap_or(1);
        let prefs = &mut core.prefs;
        let mut changed = false;
        if combo(ui, spot(0), &[t("Gerilim"), t("Akım")], &mut signal, true) { prefs.set_flag("HarmonicVoltage", signal == 0); changed = true; }
        if combo(ui, spot(1), &STANDARDS.map(t), &mut c.standard, true) { prefs.set_number("HarmonicStandard", c.standard); changed = true; }
        else if combo(ui, spot(2), classes(c.standard), &mut c.kind, classes(c.standard).len() > 1) { prefs.set_number(&format!("HarmonicClass{}", c.standard), c.kind); changed = true; }
        if combo(ui, spot(3), &["%", "RMS"], &mut unit, true) { prefs.set_flag("HarmonicRms", unit == 1); changed = true; }
        if combo(ui, spot(4), &[t("Doğrusal"), t("Logaritmik")], &mut scale, true) { prefs.set_flag("HarmonicLog", scale == 1); changed = true; }
        if combo(ui, spot(5), &ORDERS.map(|o| o.to_string()), &mut orders, true) { prefs.set_number("HarmonicOrders", ORDERS[orders]); changed = true; }
        if combo(ui, spot(6), &[t("Yan Yana"), t("Grafik Üstte")], &mut stacked, true) { prefs.set_flag("HarmonicStacked", stacked == 1); changed = true; }
        if changed { core.store(); c = Choice::of(&core.prefs); }
        let s = shown(core, &c);
        let ready = s.data.is_some() && !core.asking;
        let to_excel = left_button(ui, put(12.0, 345.0, 176.0, 32.0), Glyph::Table, t("Excel Kaydet"), Role::Normal, ready, 9.5);
        let mut to_picture = left_button(ui, put(12.0, 382.0, 176.0, 32.0), Glyph::Camera, t("Resim Kaydet"), Role::Normal, ready, 9.5);

        // Side by side, or the graph on top over the whole width with the values and the table below it.
        let count = s.data.as_ref().map_or(0, |d| d.count());
        let (left, gap) = (r.left() + 212.0, 10.0);
        let wide = r.right() - left;
        let (tiles, chart, list);
        if c.stacked {
            let free = r.height() - 98.0 - 2.0 * gap;
            let rows = (Spread::high(count, wide - 12.0) + 14.0).min((free * 0.34).max(122.0)); // no higher than its rows need
            chart = at(left, r.top(), wide, free - rows);
            tiles = at(left, chart.bottom() + gap, wide, 98.0);
            list = at(left, tiles.bottom() + gap, wide, rows);
        } else {
            tiles = at(left, r.top(), wide.min(864.0), 98.0);
            let top = tiles.bottom() + gap;
            chart = Rect::from_min_max(pos2(left, top), pos2(r.right() - 394.0 - gap, r.bottom()));
            list = Rect::from_min_max(pos2(r.right() - 394.0, top), r.max);
        }
        for x in [chart, list] { card(ui, x, &[]); }
        values(ui.painter(), tiles, &s);
        label(ui, at(chart.left() + 14.0, chart.top() + 5.0, chart.width() - 24.0, 24.0), &s.heading, 9.0, Tone::Muted);
        let graph = Rect::from_min_max(pos2(chart.left() + 8.0, chart.top() + 30.0), pos2(chart.right() - 8.0, chart.bottom() - 8.0));
        let place = list.shrink(6.0);
        (self.view, self.list) = (graph.size(), place.size());
        if self.selected > count { self.selected = 0; }

        let answer = touch(ui, graph, Sense::click());
        let demo = core.last.as_ref().map_or(core.demo, |r| r.demo);
        let p = ui.painter().with_clip_rect(graph);
        if let Some(d) = &s.data {
            let a = area(graph);
            let order = |x: Pos2| if x.x < a.left() || x.x >= a.right() { 0 } else { (1 + ((x.x - a.left()) / a.width() * count as f32) as usize).min(count) };
            let over = answer.hover_pos().map_or(0, order);
            if answer.clicked() { self.selected = if over == self.selected { 0 } else { over }; self.reveal(place, count); }
            bars(&p, graph, d, c.log, demo, [self.selected, over]);
            if over > 0 { pointed(&p, graph, d, over); }
            to_picture |= theme::menu(&answer, &[("Resim Kaydet", ready)]).is_some();
        } else {
            theme::watermark(&p, demo, graph);
            let key = match &core.last { None => if core.client.is_some() { "Tek Ölçüm veya Otomatik Ayar'a basın." } else { "Ölçüm için skopa bağlanın." }, Some(r) if (if c.voltage { &r.voltage } else { &r.current }).is_none() => "Güç Kalitesi ekranında bu sinyal için kanal seçin.", _ => "Bu sinyalde temel dalga yok, harmonik hesaplanamaz." };
            theme::paragraph(&p, graph, t(key), plain(11.0), pal::muted());
        }
        self.rows(ui, place, s.data.as_ref(), count);
        if to_excel { save_excel(core, s); } else if to_picture { self.photo(core, &c, s); }
    }
    fn reveal(&mut self, r: Rect, count: usize) { let n = Spread::of(r).shown(); if self.selected > 0 && !(self.first..self.first + n).contains(&(self.selected - 1)) { self.scroll(r, count, self.selected as f64 - 1.0 - (n / 2) as f64); } }
    fn scroll(&mut self, r: Rect, count: usize, to: f64) { self.first = to.round().clamp(0.0, count.saturating_sub(Spread::of(r).shown()) as f64) as usize; }
    fn rows(&mut self, ui: &mut Ui, r: Rect, d: Option<&HarmonicData>, count: usize) {
        let answer = touch(ui, r, Sense::click_and_drag());
        self.scroll(r, count, self.first as f64);
        if answer.hovered() { let n = notches(ui).0; if n != 0.0 { self.scroll(r, count, self.first as f64 - n.signum() * (n.abs() * 3.0).ceil()); } }
        let s = Spread::of(r);
        let at_ = answer.interact_pointer_pos();
        if let (Some(at_), Some(t)) = (at_.filter(|_| answer.is_pointer_button_down_on()), thumb(r, count, self.first)) {
            if ui.input(|i| i.pointer.primary_pressed()) && at_.x >= r.right() - 12.0 {
                let track = r.height() - HEAD - t.height();
                if !t.y_range().contains(at_.y) { self.scroll(r, count, ((at_.y - r.top() - HEAD - t.height() / 2.0) / track) as f64 * (count - s.shown()) as f64); }
                self.grab = Some((at_.y, self.first));
            } else if let Some((y, first)) = self.grab { self.scroll(r, count, first as f64 + ((at_.y - y) / (r.height() - HEAD - t.height()).max(1.0)) as f64 * (count - s.shown()) as f64); }
        } else { self.grab = None; }
        if let Some(at_) = at_.filter(|a| answer.clicked() && a.y >= r.top() + HEAD && a.x < r.right() - 12.0) {
            let row = ((at_.y - r.top() - HEAD) / ROW) as usize;
            let n = self.first + ((((at_.x - r.left()) / s.wide) as usize).min(s.blocks - 1)) * s.rows + row + 1;
            if row < s.rows && n <= count { self.selected = if n == self.selected { 0 } else { n }; }
        }
        let p = ui.painter().with_clip_rect(r);
        table(&p, r, d, self.first, self.selected);
        if let Some(t) = thumb(r, count, self.first) { p.rect_filled(t, 3.0, pal::border()); }
    }
    fn photo(&self, core: &mut Core, c: &Choice, s: Shown) {
        let Some(r) = core.last.clone() else { return };
        let image = picture(&r, c, &s, self.view, self.list);
        core.ask_save(&r, t("Harmonikler"), "PNG Resmi", "png", move |a, file| a.core.write(file, move |f| raster::save(&image, f)));
    }
}
/// Arranged as on the page.
fn picture(r: &Arc<PowerResult>, c: &Choice, s: &Shown, view: egui::Vec2, list: egui::Vec2) -> egui::ColorImage {
    let (gap, head, note) = (10.0, 36.0, 24.0);
    let d = s.data.as_ref().unwrap();
    let list = if c.stacked { vec2(list.x, Spread::high(d.count(), list.x)) } else { list };
    let w = 864f32.max(if c.stacked { view.x.max(list.x) } else { view.x + gap + list.x }) + 2.0 * gap;
    let h = head + 3.0 * gap + 98.0 + note + if c.stacked { view.y + 2.0 * gap + list.y } else { view.y.max(list.y) };
    raster::picture(w, h, |p| {
        header(p, w, t("Harmonikler"), r);
        let mut y = head + gap;
        if !c.stacked { values(p, at(gap, y, 864.0, 98.0), s); y += 98.0 + gap; }
        text(p, at(gap, y, w - 2.0 * gap, note), &s.heading, plain(9.0), pal::muted(), Side::Left);
        y += note;
        let graph = at(gap, y, view.x, view.y);
        bars(p, graph, d, c.log, r.demo, [0, 0]);
        if c.stacked { y += view.y + gap; values(p, at(gap, y, 864.0, 98.0), s); y += 98.0 + gap; table(p, at(gap, y, list.x, list.y), Some(d), 0, 0); }
        else { table(p, at(2.0 * gap + view.x, y, list.x, list.y), Some(d), 0, 0); }
    })
}
fn save_excel(core: &mut Core, s: Shown) {
    let Some(d) = s.data else { return };
    let r = d.result.clone();
    let (heading, notes, verdict) = (s.heading, s.notes, s.tiles[5].0.clone());
    core.ask_save(&r, t("Harmonikler"), "Excel", "xlsx", move |a, file| a.core.write(file, move |f| excel::save_harmonics(f, &d, &heading, &verdict, &notes)));
}
