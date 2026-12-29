//! Spectrum of any channel, with its own records: channel, record length and sampling rate are chosen here. A new record of
//! the power page is shown as well. The spectrum is calculated on a worker, and only while the page is seen.

use super::core::{depth_text, guarded, heavily, Core, Post, Request, State, TIMES};
use super::emission::{axes, marks, text_at, EmissionView, HEADS};
use super::power::{header, start_buttons};
use super::raster;
use super::theme::{self, at, bold, caption, card, combo, label, left_button, plain, strong, surface, text, touch, Glyph, Role as Look, Side};
use super::waves::notches;
use super::App;
use crate::demo::{EMISSIONS, FIRST_EMISSION};
use crate::emission::{limit_at, lowest, signed, Detected, Emission, DETECTORS, MIDDLE, NAMES, SHORTEST_RECORD};
use crate::excel::{save_table, Row, MOST_ROWS};
use crate::fft::{calculate, frequency_text, level, level_text, number_text, try_frequency, unit_name, LevelUnit, Spectrum, LARGEST, LEVEL_UNITS, WINDOWS};
use crate::file::{Kind, Part, Saved};
use crate::i18n::{group, t, tf, units};
use crate::palette::{self as pal, Tone};
use crate::plot::{cut, nice, spectrum_plot, step, SpectrumPlot};
use crate::power::{PowerResult, Trace};
use crate::prefs::{Preferences, Role};
use crate::report::Report;
use crate::session::complete;
use crate::wave::{Error, Result, Stop, Wave};
use crate::{head, row};
use egui::{pos2, vec2, CursorIcon, Painter, Pos2, Rect, Response, Sense, Stroke, StrokeKind, Ui};
use std::sync::Arc;
use std::thread::spawn;
use std::time::{Duration, Instant};

const DOWN: f64 = 8.0;
const DIVISIONS: [f64; 7] = [0.5, 1.0, 2.0, 5.0, 10.0, 20.0, 50.0];

/// The spectrum with its own frequency range. The wheel zooms around the pointer, dragging moves, a double click shows
/// everything. With Ctrl the wheel scales the level; dragging beside the graph moves it. On the axes the wheel does nothing.
pub struct SpectrumView {
    pub spectrum: Option<Arc<Spectrum>>, unit: LevelUnit, pub demo: bool, pub message: String,
    /// The top that is being visited, by its frequency, so that it is found again in the next record.
    at: Option<f64>,
    // The wish survives records with another sampling rate; what is seen is the part of it that the spectrum has. 0 to 0 is everything.
    pub wish: (f64, f64), pub from: f64, pub to: f64,
    /// Top of the scale and level of a division; for volts only the top.
    level: Option<(f64, f64)>,
    turned: f64,
    drag: Option<(Pos2, bool, f64, f64)>,
    peak: Option<Option<usize>>,
    cut: Option<(usize, Arc<Trace>)>,
}
impl SpectrumView {
    fn new(wish: (f64, f64)) -> Self { SpectrumView { spectrum: None, unit: LevelUnit::DbV, demo: false, message: String::new(), at: None, wish, from: 0.0, to: 0.0, level: None, turned: 0.0, drag: None, peak: None, cut: None } }
    fn set(&mut self, s: Option<Arc<Spectrum>>) {
        let other = match (&self.spectrum, &s) { (Some(a), Some(b)) => a.wave.channel != b.wave.channel || a.wave.unit != b.wave.unit, _ => true };
        if other && s.is_some() { self.level = None; }
        self.spectrum = s;
        self.drag = None;
        self.fit();
    }
    fn set_unit(&mut self, u: LevelUnit) { if self.unit != u { self.unit = u; self.level = None; self.cut = None; } }
    fn visited(&self) -> Option<usize> { let (s, f) = (self.spectrum.as_ref()?, self.at?); s.tour.iter().position(|&k| (s.fine(k) - f).abs() <= 2.0 * s.step) }
    /// Goes to the next or the previous top and brings it to the middle. The span stays as long as the top can be told from its neighbours in it.
    fn visit(&mut self, forward: bool) {
        let Some(s) = self.spectrum.clone().filter(|s| !s.tour.is_empty()) else { return };
        let (tour, near) = (&s.tour, 2.0 * s.step);
        let n = self.at.and_then(|f| if forward { tour.iter().position(|&k| s.fine(k) > f + near) } else { tour.iter().rposition(|&k| s.fine(k) < f - near) }).unwrap_or(if forward { 0 } else { tour.len() - 1 });
        let f = s.fine(tour[n]);
        let mut apart = f;
        for other in [n.checked_sub(1), Some(n + 1)].into_iter().flatten().filter_map(|n| tour.get(n)) { apart = apart.min((s.fine(*other) - f).abs()); }
        let mut span = self.to - self.from;
        if self.full() || span > 20.0 * apart { span = (4.0 * apart).max(40.0 * s.step); }
        self.look(f - span / 2.0, f + span / 2.0);
        self.at = Some(f);
    }
    fn full(&self) -> bool { self.spectrum.as_ref().is_none_or(|s| self.from <= 0.0 && self.to >= s.top() * (1.0 - 1e-9)) }
    fn fit(&mut self) {
        match self.spectrum.as_ref().map(|s| s.top()) { None => { self.from = 0.0; self.to = 0.0; } Some(top) => { let (a, b) = self.wish; if !(b > a) || a >= top { self.from = 0.0; self.to = top; } else { self.clamp(a, b.min(top)); } } }
        self.changed();
    }
    fn clamp(&mut self, mut start: f64, stop: f64) {
        let Some(s) = &self.spectrum else { return };
        let top = s.top();
        let least = top.min(10.0 * s.step);
        let span = (stop - start).min(top).max(least);
        if stop - start < least { start = (start + stop - span) / 2.0; }
        self.from = start.min(top - span).max(0.0);
        self.to = top.min(self.from + span);
    }
    fn changed(&mut self) { self.cut = None; self.peak = None; }
    // Of the visible part; kept, because a long spectrum takes a while to search.
    fn peak_line(&mut self) -> Option<usize> { let s = self.spectrum.as_ref()?; *self.peak.get_or_insert_with(|| s.peak(self.from, self.to)) }
    /// Shows a part of the spectrum, moved so that it stays inside; everything when it is as wide as that.
    pub fn look(&mut self, start: f64, stop: f64) { if self.spectrum.is_none() { return; } self.clamp(start, stop); self.wish = if self.full() { (0.0, 0.0) } else { (self.from, self.to) }; self.changed(); }
    fn show_all(&mut self) { self.at = None; self.wish = (0.0, 0.0); self.fit(); }
    fn inside(&self, f: f64) -> f64 { f.clamp(0.0, self.spectrum.as_ref().map_or(0.0, |s| s.top())) }
    // The four entries. What was typed is what is shown, as far as the spectrum reaches.
    fn set_start(&mut self, f: f64) { let f = self.inside(f); self.look(f, if f < self.to { self.to } else { f + self.to - self.from }); }
    fn set_stop(&mut self, f: f64) { let f = self.inside(f); self.look(if f > self.from { self.from } else { (f - (self.to - self.from)).max(0.0) }, f); }
    /// Near an edge the span becomes smaller, because the centre is what was asked for.
    fn set_center(&mut self, f: f64) { let Some(top) = self.spectrum.as_ref().map(|s| s.top()) else { return }; let f = self.inside(f); let half = ((self.to - self.from) / 2.0).min(f.min(top - f)); self.look(f - half, f + half); }
    fn set_span(&mut self, span: f64) { if span > 0.0 { let middle = (self.from + self.to) / 2.0; self.look(middle - span / 2.0, middle + span / 2.0); } }
    fn zoom(&mut self, factor: f64, part: f64) { let Some(s) = &self.spectrum else { return }; let span = ((self.to - self.from) / factor).min(s.top()).max(s.top().min(10.0 * s.step)); let start = self.from + (self.to - self.from - span) * part; self.look(start, start + span); }

    /// Top and bottom of the scale.
    fn range(&mut self) -> (f64, f64) {
        let peak = self.peak_line();
        let s = self.spectrum.as_ref().unwrap();
        if self.unit == LevelUnit::Rms { return (self.level.map_or_else(|| nice(peak.map_or(s.strongest, |k| s.rms[k] as f64) * 1.05), |l| l.0), 0.0); } // the direct part may run off the top, or it would flatten everything else
        if let Some((top, each)) = self.level { return (top, top - DOWN * each); }
        let of = |v: f64| level(v, self.unit, s.current());
        let top = ((of(s.strongest) + 2.0) / 10.0).ceil() * 10.0;
        let need = (top - of(s.floor) + 5.0) / DOWN;
        (top, top - DOWN * if need <= 5.0 { 5.0 } else if need <= 10.0 { 10.0 } else { 20.0 })
    }
    fn scale_level(&mut self, steps: i32, part: f64) {
        let (mut top, bottom) = self.range();
        if self.unit == LevelUnit::Rms { for _ in 0..steps.abs() { let next = step(top, steps < 0); if next > 1e-9 && next < 1e9 { top = next; } } self.level = Some((top, 0.0)); return; }
        let each = (top - bottom) / DOWN;
        let fixed = top - part * (top - bottom);
        let now = DIVISIONS.iter().position(|&d| d >= each * 0.999).unwrap_or(DIVISIONS.len() - 1) as i32;
        let next = DIVISIONS[(now - steps).clamp(0, DIVISIONS.len() as i32 - 1) as usize];
        self.level = Some((fixed + part * DOWN * next, next));
    }
    /// Everything to draw at a given size; "across" and "up" are about how many labels have room.
    fn plot(&mut self, columns: usize, across: usize, up: usize) -> SpectrumPlot {
        let range = self.range();
        let s = self.spectrum.clone().unwrap();
        let trace = match &self.cut { Some((n, t)) if *n == columns => t.clone(), _ => { let t = Arc::new(cut(&s, self.unit, self.from, self.to, columns)); self.cut = Some((columns, t.clone())); t } };
        spectrum_plot(&s, self.unit, trace, (self.from, self.to), range, self.visited().map(|n| (s.tour[n], n)), across, up)
    }
    fn area(r: Rect) -> Rect { Rect::from_min_max(pos2(r.left() + 62.0, r.top() + 20.0), pos2(r.right() - 14.0, r.bottom() - 22.0)) }
    fn show(&mut self, ui: &mut Ui, r: Rect, answer: &Response) {
        let a = Self::area(r);
        let pointer = answer.hover_pos();
        let part = |x: f32| ((x - a.left()) / a.width().max(1.0)).clamp(0.0, 1.0) as f64;
        if self.spectrum.is_some() {
            if let Some(p) = pointer {
                let (n, control) = notches(ui);
                if n != 0.0 && p.x >= a.left() && p.y <= a.bottom() { // the axes stay as they are
                    if control { self.turned += n; let steps = self.turned.trunc() as i32; self.turned -= steps as f64; if steps != 0 { self.scale_level(steps, ((p.y - a.top()) / a.height()).clamp(0.0, 1.0) as f64); } }
                    else { self.turned = 0.0; self.zoom(1.25f64.powf(n), part(p.x)); }
                }
                let beside = p.x < a.left();
                if answer.double_clicked() { if beside { self.level = None; } else { self.show_all(); } }
                ui.ctx().set_cursor_icon(match self.drag { Some((_, true, ..)) => CursorIcon::ResizeVertical, Some(_) => CursorIcon::ResizeHorizontal, None if beside => CursorIcon::ResizeVertical, None => CursorIcon::Crosshair });
            }
            if answer.drag_started_by(egui::PointerButton::Primary) {
                if let Some(o) = ui.input(|i| i.pointer.press_origin()) {
                    if o.x < a.left() { if self.unit != LevelUnit::Rms { let (top, bottom) = self.range(); self.drag = Some((o, true, bottom, top)); } } else if !self.full() { self.drag = Some((o, false, self.from, self.to)); }
                }
            }
            if let (Some((o, vertical, low, high)), Some(p)) = (self.drag, answer.interact_pointer_pos()) {
                if vertical { self.level = Some((high + ((p.y - o.y) / a.height().max(1.0)) as f64 * (high - low), (high - low) / DOWN)); }
                else { let by = ((p.x - o.x) / a.width().max(1.0)) as f64 * (high - low); if self.from != low - by { self.look(low - by, high - by); } }
            }
        }
        if !answer.is_pointer_button_down_on() { self.drag = None; }
        let p = ui.painter().with_clip_rect(r);
        self.draw(&p, r);
        if let (Some(at_), None, true) = (pointer, self.drag, self.spectrum.is_some()) { self.pointed(&p, r, a, at_); }
    }
    fn draw(&mut self, p: &Painter, r: Rect) {
        let Some(s) = self.spectrum.clone() else { theme::watermark(p, self.demo, r); return theme::paragraph(p, r.shrink(20.0), &self.message, plain(11.0), pal::muted()) };
        let a = Self::area(r);
        if a.width() < 40.0 || a.height() < 30.0 { return; }
        let plot = self.plot(a.width() as usize, (a.width() / 88.0).max(2.0) as usize, (a.height() / 22.0).max(2.0) as usize);
        text_at(p, pos2(r.left() + 4.0, r.top() + 1.0), plot.unit, plot.color);
        axes(p, r, a, &plot);
        let inside = p.with_clip_rect(a.expand(1.0).intersect(p.clip_rect()));
        let points = plot.curve(a);
        // The single lines, once there is room between them.
        if plot.trace.as_ref().is_some_and(|t| t.x.is_some()) && a.width() as f64 / ((self.to - self.from) / s.step).max(1.0) >= 7.0 { for q in &points { inside.circle_filled(*q, 2.0, plot.color); } }
        if points.len() > 1 { inside.line(points, Stroke::new(1.3, plot.color)); }
        marks(p, a, &plot, pal::orange(), &mut Vec::new(), a.top(), egui::Rangef::new(a.left() - 8.0, r.right()));
        theme::watermark(p, s.result.demo, r);
    }
    // Only on screen, not in a saved picture. The line the pointer means is the strongest within two pixels, so that a narrow top can be hit.
    fn pointed(&mut self, p: &Painter, r: Rect, a: Rect, at_: Pos2) {
        if at_.x < a.left() || at_.x > a.right() || at_.y > a.bottom() { return; }
        let (top, bottom) = self.range();
        let s = self.spectrum.as_ref().unwrap();
        let wide = self.to - self.from;
        let line = (self.from + ((at_.x - a.left()) / a.width()) as f64 * wide) / s.step;
        let reach = 2.5 * wide / s.step / a.width() as f64;
        let last = s.rms.len() - 1;
        let low = (self.from / s.step - 1e-6).ceil().max((line - reach).ceil()).max(0.0) as usize;
        let high = ((self.to / s.step + 1e-6).floor().min((line + reach).floor()).max(0.0) as usize).min(last);
        let mut k = (line.round().max(0.0) as usize).min(last);
        for n in low..=high { if s.rms[n] > s.rms[k] { k = n; } }
        let rms = s.rms[k] as f64;
        let x = (a.left() + ((k as f64 * s.step - self.from) / wide) as f32 * a.width()).clamp(a.left(), a.right());
        let y = a.bottom() - ((level(rms, self.unit, s.current()) - bottom) / (top - bottom)) as f32 * a.height();
        let color = pal::channel(s.wave.channel);
        theme::dashed(p, pos2(x, a.top()), pos2(x, a.bottom()), pal::muted(), 1.0);
        if a.y_range().contains(y) { theme::dashed(p, pos2(a.left(), y), pos2(a.right(), y), pal::muted(), 1.0); p.circle_filled(pos2(x, y), 3.5, color); }
        let mut lines = vec![(format!("f   {}", if k == 0 { "DC".into() } else { frequency_text(k as f64 * s.step, s.step / 10.0) }), pal::ink()), (level_text(rms, self.unit, s.current()), color)];
        if self.unit != LevelUnit::Rms { lines.push((level_text(rms, LevelUnit::Rms, s.current()), pal::muted())); }
        theme::bubble(p, at_, r, &lines);
    }
}

/// A frequency as a number with a unit to choose beside it. Both orders work: number first or unit first. A new unit keeps
/// the number, as on the keypad of an instrument. The unit follows by itself when the number would become unreadable.
#[derive(Default)]
struct FrequencyEntry { edit: String, shown: String, unit: usize, value: f64, typed: Option<f64>, focused: bool }
const UNITS: [&str; 3] = ["Hz", "kHz", "MHz"];
const FACTORS: [f64; 3] = [1.0, 1e3, 1e6];
impl FrequencyEntry {
    /// Shows what the graph shows now; returns a frequency that was entered.
    fn show(&mut self, ui: &mut Ui, r: Rect, value: f64, finest: f64, enabled: bool) -> Option<f64> {
        let place = Rect::from_min_max(r.min, pos2(r.right() - 75.0, r.bottom()));
        if value != self.value || !self.focused {
            let shown = value / FACTORS[self.unit];
            let own = self.typed.is_some_and(|x| (value - x).abs() <= finest / 2.0);
            if value > 0.0 && !own && !(0.1..1000.0).contains(&shown) { self.unit = if value >= 1e6 { 2 } else if value >= 1e3 { 1 } else { 0 }; }
            let text = if enabled { number_text(value, finest, FACTORS[self.unit]) } else { String::new() };
            if self.shown != text { self.shown = text.clone(); self.edit = text; }
            self.value = value;
        }
        let id = ui.scope_id().with((r.left() as i32, "frequency"));
        ui.painter().rect(place, 7.0, if enabled { pal::field() } else { pal::disabled() }, Stroke::new(1.0, if !enabled { pal::disabled() } else if self.focused { pal::blue() } else { pal::border() }), StrokeKind::Inside);
        let mut entered = false;
        if enabled {
            let inner = place.shrink2(vec2(8.0, 0.0));
            let answer = ui.put(inner, egui::TextEdit::singleline(&mut self.edit).id(id).font(plain(9.0)).frame(egui::Frame::NONE).align(egui::Align2::RIGHT_CENTER).desired_width(inner.width()));
            if answer.gained_focus() { if let Some(mut s) = egui::TextEdit::load_state(ui.ctx(), id) { s.cursor.set_char_range(Some(egui::text::CCursorRange::two(egui::text::CCursor::new(0), egui::text::CCursor::new(self.edit.chars().count())))); s.store(ui.ctx(), id); } }
            self.focused = answer.has_focus();
            if ui.input(|i| i.key_pressed(egui::Key::Escape)) && (answer.has_focus() || answer.lost_focus()) { self.edit = self.shown.clone(); }
            entered = answer.lost_focus() && self.edit != self.shown;
        } else { self.focused = false; }
        let list = Rect::from_min_max(pos2(r.right() - 72.0, r.top()), r.max);
        // Going from the number to its unit is not the end of the entry.
        if entered && ui.input(|i| i.pointer.interact_pos().is_some_and(|p| list.contains(p) && i.pointer.any_down())) { entered = false; }
        let changed = combo(ui, list, &UNITS, &mut self.unit, enabled);
        if !(entered || changed) { return None; }
        let text = self.edit.trim().to_string();
        let plain = text.chars().last().is_some_and(|c| !c.is_alphabetic());
        let found = try_frequency(&if plain { format!("{text}{}", UNITS[self.unit]) } else { text });
        self.edit = self.shown.clone();
        self.typed = found.filter(|_| plain);
        self.value = f64::NAN; // the graph answers with what it can show
        found
    }
}

// ----- the page -----
const TILES: [&str; 6] = ["Tepe Frekansı", "Tepe Seviyesi", "Çözünürlük", "FFT Noktası", "Ortalama", "Örnekleme"];
const LIMIT_TILES: [&str; 6] = ["QP Sonucu", "QP Farkı", "QP Frekansı", "AV Sonucu", "AV Farkı", "AV Frekansı"];
/// Up to this many points all channels are recorded, so that they can be looked through without a new record.
const EVERY: usize = 1_000_000;
/// 0: as many as the record allows.
fn sizes() -> Vec<usize> { std::iter::once(0).chain((10..=22).map(|k| 1 << k)).collect() }
fn same_arc<T>(a: &Option<Arc<T>>, b: &Option<Arc<T>>) -> bool { match (a, b) { (Some(a), Some(b)) => Arc::ptr_eq(a, b), (None, None) => true, _ => false } }

/// One record; a channel that is not in it is None.
#[derive(Clone)]
struct Record { origin: Arc<PowerResult>, waves: [Option<Arc<Wave>>; 4], clipped: [bool; 4] }
impl Record {
    fn new(waves: impl IntoIterator<Item = Arc<Wave>>, origin: Arc<PowerResult>) -> Record { let mut r = Record { origin, waves: Default::default(), clipped: [false; 4] }; for w in waves { let k = w.channel - 1; r.clipped[k] = w.clipped(); r.waves[k] = Some(w); } r }
}
type Key = (Arc<Wave>, usize, usize);

pub struct FftPage {
    pub view: SpectrumView, pub emi: EmissionView, record: Option<Record>, seen: Option<Arc<PowerResult>>, state: Option<State>, connected: bool,
    entries: [FrequencyEntry; 4], example: usize,
    wanted: Option<Key>, running: Option<Stop>, detecting: Option<Stop>, detected_for: Option<(Arc<Wave>, bool)>, detected: Option<Arc<Detected>>, judged: Option<Arc<Emission>>,
    channel: usize, unit: LevelUnit, standard: usize, size: usize, keep: Option<Instant>, picture: egui::Vec2,
}
impl FftPage {
    pub fn new(p: &Preferences) -> FftPage {
        FftPage { view: SpectrumView::new((p.frequency("FftFrom"), p.frequency("FftTo"))), emi: Default::default(), record: None, seen: None, state: None, connected: false, entries: Default::default(), example: 0, wanted: None, running: None, detecting: None, detected_for: None, detected: None, judged: None, channel: 1, unit: LevelUnit::DbV, standard: 0, size: 0, keep: None, picture: vec2(848.0, 287.0) }
    }
    /// The chosen channel; before the first choice that of the power page.
    pub fn channel(&self, core: &Core) -> usize { match core.prefs.number("FftChannel", 0, 4) { 0 => core.selected().into_iter().find(|&c| c > 0).unwrap_or(1), c => c } }
    pub fn forget_state(&mut self) { self.state = None; }
    fn chosen(&self) -> Option<Arc<Wave>> { self.record.as_ref().and_then(|r| r.waves[self.channel - 1].clone()) }
    fn limited(&self) -> bool { self.standard > 0 }
    fn current(&self, core: &Core) -> bool { self.chosen().map_or_else(|| core.prefs.role(self.channel) == Role::Current, |w| w.unit == "A") }
    /// Every frame, also while another page is seen: the newest measurement is shown, whichever page took it.
    pub fn follow(&mut self, core: &Core) {
        self.channel = self.channel(core);
        self.unit = LEVEL_UNITS[core.prefs.number("FftUnit", 1, 3)];
        self.standard = core.prefs.number("EmissionStandard", 0, NAMES.len() - 1);
        self.size = core.prefs.number("FftSize", 0, LARGEST);
        let connected = core.client.is_some();
        if self.connected != connected { self.connected = connected; self.state = None; }
        if !same_arc(&self.seen, &core.last) {
            self.seen = core.last.clone();
            if let Some(r) = &core.last { let r = r.clone(); self.take(Record::new([&r.voltage, &r.current].into_iter().flatten().map(|s| s.wave.clone()), r.clone())); }
        }
        self.judge();
    }
    fn take(&mut self, r: Record) {
        let o = &r.origin;
        self.state = Some(if o.opened { State::from_file(o) } else { State::new("Ölçüldü", Tone::Success, &format!("  ·  {}", o.taken.format("%H:%M:%S"))) });
        self.record = Some(r);
    }

    // ----- files -----
    fn emission(&self) -> Option<&Arc<Emission>> { self.emi.emission.as_ref() }
    pub fn has_result(&self) -> bool { self.running.is_none() && self.view.spectrum.as_ref().is_some_and(|s| self.chosen().is_some_and(|w| Arc::ptr_eq(&s.wave, &w))) && (!self.limited() || self.emission().is_some()) }
    pub fn calculating(&self) -> bool { self.running.is_some() || self.detecting.is_some() }
    pub fn latest(&self) -> Option<Arc<PowerResult>> { self.record.as_ref().filter(|_| self.has_result()).map(|r| r.origin.clone()) }
    pub fn pack(&self) -> Option<Saved> { self.record.as_ref().map(|r| Saved { kind: Kind::Spectrum, parts: vec![Part::new(0, &r.origin, r.waves.to_vec())] }) }
    pub fn open(m: Saved) -> Result<Post> {
        let p = &m.parts[0];
        let waves = p.present();
        let Some(first) = waves.first() else { return Err(Error::Garbled) };
        let mut r = PowerResult::empty(first);
        p.mark(&mut r);
        let (channel, record) = (first.channel, Record::new(waves, Arc::new(r)));
        Ok(Box::new(move |a: &mut App| { if record.waves[a.fft.channel(&a.core) - 1].is_none() { a.core.prefs.set_number("FftChannel", channel); a.core.store(); } a.fft.take(record); a.fft.follow(&a.core); }))
    }
    pub fn report(&mut self) -> Option<Report> {
        let r = self.latest()?;
        let mut p = Report::new(if self.limited() { "EMI" } else { "FFT" }, r);
        let (names, tiles) = self.tiles();
        p.tile_names = names;
        p.tiles = tiles.map(|x| x.0).to_vec();
        p.notes = self.warnings();
        if let Some(e) = self.emission().filter(|_| self.limited()).cloned() {
            p.extra = self.judgement();
            p.heads = HEADS.map(String::from).to_vec();
            p.widths = vec![1.0; 5];
            p.rows = e.points.iter().map(|&k| e.row(k)).collect();
            p.spectrum = Some((self.heading(), self.emi.plot(700, 9, 10)));
        } else { p.spectrum = Some((self.heading(), self.view.plot(1000, 7, 8))); self.view.cut = None; }
        Some(p)
    }

    // ----- calculation -----
    fn calculate(&mut self, core: &Core) {
        self.detect(core);
        let window = core.prefs.number("FftWindow", 1, WINDOWS.len() - 1);
        let key = self.chosen().map(|w| (w, self.size, window));
        let same = match (&key, &self.wanted) { (Some(a), Some(b)) => Arc::ptr_eq(&a.0, &b.0) && a.1 == b.1 && a.2 == b.2, (None, None) => true, _ => false };
        if same { return; }
        self.wanted = key.clone();
        if let Some(s) = self.running.take() { s.cancel(); }
        let Some((wave, size, window)) = key else { return self.view.set(None) };
        let stop = Stop::new();
        self.running = Some(stop.clone());
        let (origin, poster) = (self.record.as_ref().unwrap().origin.clone(), core.poster.clone());
        spawn(move || {
            let found = guarded(|| heavily(|| calculate(&origin, &wave, size, window, &stop)));
            poster.post(move |a| {
                if stop.cancelled() { return; }
                a.fft.running = None;
                match found { Ok(s) => a.fft.view.set(s.map(Arc::new)), Err(e) => { a.fft.view.set(None); a.core.fail("Hesaplanamadı:", &e); } }
            });
        });
    }
    // The detectors need only the record, so another limit is judged at once. The range below 150 kHz is calculated when a standard asks for it.
    fn detect(&mut self, core: &Core) {
        let wave = self.chosen().filter(|w| self.limited() && w.unit == "V");
        let low = self.limited() && lowest(self.standard) < MIDDLE;
        match (&wave, &self.detected_for) { (None, None) => return, (Some(a), Some((b, done))) if Arc::ptr_eq(a, b) && (*done || !low) => return, _ => {} }
        self.detected_for = wave.clone().map(|w| (w, low));
        self.detected = None;
        if let Some(s) = self.detecting.take() { s.cancel(); }
        let Some(wave) = wave else { return };
        let stop = Stop::new();
        self.detecting = Some(stop.clone());
        let poster = core.poster.clone();
        spawn(move || {
            let found = guarded(|| heavily(|| Detected::calculate(&wave, low, &stop)));
            poster.post(move |a| { if stop.cancelled() { return; } a.fft.detecting = None; match found { Ok(d) => a.fft.detected = Some(Arc::new(d)), Err(e) => a.core.fail("Hesaplanamadı:", &e) } });
        });
    }
    fn judge(&mut self) {
        let chosen = self.chosen();
        let fits = self.detected_for.as_ref().is_some_and(|d| chosen.as_ref().is_some_and(|c| Arc::ptr_eq(&d.0, c)));
        match self.detected.clone().filter(|_| self.limited() && fits) {
            None => self.judged = None,
            Some(d) => if !self.judged.as_ref().is_some_and(|j| Arc::ptr_eq(&j.source, &d) && j.standard == self.standard) { self.judged = Some(Arc::new(Emission::new(d, self.standard))); },
        }
        self.emi.channel = self.channel;
        self.emi.set(self.standard, self.judged.clone().filter(|j| j.ready()));
        self.emi.message = match &chosen { None => self.view.message.clone(), Some(w) if w.unit != "V" => t("Kaynak birimi V olmalı").into(), _ => t(if self.judged.is_none() { "Hesaplanıyor…" } else { "Kayıt sınır için yetersiz, EMI Ayarı'na basıp yeniden ölçün" }).into() };
    }
    fn judgement(&self) -> String {
        let Some(e) = self.emission().filter(|_| self.limited()) else { return String::new() };
        let of = |d: usize| format!("{} {}{}", DETECTORS[d], t(e.result(d)), e.worst[d].map_or(String::new(), |k| format!(" ({}, {} dB)", e.frequency_text(k), signed(e.over[d][k]))));
        format!("{}:  {}   ·   {}", t(NAMES[e.standard]), of(0), of(1))
    }

    // ----- measuring -----
    fn every(core: &Core) -> bool { core.points() <= EVERY }
    fn together(&self, core: &Core) -> usize { if Self::every(core) { core.channel_count() } else { let mut all = core.enabled.clone(); if !all.contains(&self.channel) { all.push(self.channel); } complete(&all, core.channel_count()).len() } }
    // The scope has no setting for the rate. Every rate it can have with this record length is offered, with the slowest
    // time base that gives it, so that the screen shows most of the record.
    fn rates(&self, core: &Core) -> (Vec<(f64, f64)>, usize) {
        let together = self.together(core);
        let now = core.time_scale();
        let taken = core.rate_for(now, together);
        let near = |a: f64, b: f64| (a / b - 1.0).abs() < 1e-3;
        let mut all: Vec<(f64, f64)> = Vec::new();
        for time in TIMES.into_iter().filter(|&x| core.points() >= 1_000_000 || x < 0.15).chain([now]) { // a slower time base makes the record longer than 100k
            let rate = core.rate_for(time, together);
            match all.iter().position(|x| near(x.0, rate)) { None => { let k = all.iter().take_while(|x| x.0 > rate).count(); all.insert(k, (rate, time)); } Some(k) => if time > all[k].1 && time != now { all[k].1 = time; } }
        }
        let at_ = all.iter().position(|x| near(x.0, taken)).unwrap_or(0);
        (all, at_)
    }
    fn start(&mut self, core: &mut Core, automatic: bool) {
        if !core.ready() || self.channel > core.channel_count() { return; }
        let (device, demo) = (core.device.clone(), core.demo);
        core.measure(automatic, Request {
            channels: vec![self.channel], others: true, all: Self::every(core), keep_time: true, demo_signal: if self.limited() { FIRST_EMISSION + self.example } else { core.demo_signal },
            analyze: Box::new(move |waves, mode| {
                let Some(first) = waves.first() else { return Err(Error::Garbled) };
                let mut r = PowerResult::empty(first);
                (r.mode, r.device, r.demo) = (mode.into(), device, demo);
                let made = Record::new(waves.into_iter().map(Arc::new), Arc::new(r));
                Ok(Box::new(move |a: &mut App| a.fft.take(made)))
            }),
            finished: Box::new(|a, s| a.fft.state = Some(s)),
        });
    }
    // The longest record that still reaches 30 MHz.
    fn prepare(&mut self, core: &mut Core) {
        let most = core.depths.iter().copied().filter(|&d| d <= 12_000_000).max().unwrap_or(core.points());
        core.choose_points(most);
        let together = self.together(core);
        if let Some(time) = TIMES.into_iter().filter(|&x| core.rate_for(x, together) >= 60.1e6).max_by(f64::total_cmp) { core.choose_seconds(time); }
    }

    // ----- display -----
    fn warnings(&self) -> Vec<String> {
        let mut notes = Vec::new();
        if let (Some(s), Some(r)) = (&self.view.spectrum, &self.record) {
            let c = s.wave.channel.to_string();
            if r.clipped[self.channel - 1] { notes.push(tf("CH{0} ekrandan taşıyor, değerler yanlış", &[&c])); }
            if s.wave.unit != "V" && s.wave.unit != "A" { notes.push(tf("CH{0} birimi V değil, skopta V yapın", &[&c])); }
            if self.size > s.size { notes.push(tf("Kayıtta {0} nokta var, FFT en çok {1} nokta olabilir", &[&group(s.wave.len() as i64), &group(s.size as i64)])); }
        }
        if let Some(e) = self.emission().filter(|_| self.limited()) {
            for (on, key) in [(e.standard == 3 && !e.source.low_done, "150 kHz altı için en az 50 ms kayıt seçin"), (!e.source.high_done, "30 MHz sınırına kadar bakmak için 60 MSa/s üstü seçin"), (e.source.length < SHORTEST_RECORD, "QP ve AV için en az 20 ms kayıt seçin"), (e.noisy, "Taban sınıra çok yakın, V/div veya prob oranını küçültün")] { if on { notes.push(t(key).into()); } }
        }
        notes
    }
    fn tiles(&mut self) -> (Vec<String>, [(String, Tone); 6]) {
        let none = || ("—".to_string(), Tone::Ink);
        let mut all: [(String, Tone); 6] = std::array::from_fn(|_| none());
        if self.limited() {
            if let Some(e) = self.emission() {
                for d in 0..2 {
                    let Some(k) = e.worst[d] else { continue };
                    let result = e.result(d);
                    let tone = match result { "KALDI" => Tone::Danger, "GEÇTİ" => Tone::Success, "EKSİK" => Tone::Warning, _ => Tone::Ink };
                    all[3 * d] = (t(result).into(), tone);
                    all[3 * d + 1] = (format!("{} dB", signed(e.over[d][k])), if tone == Tone::Danger { tone } else { Tone::Ink });
                    all[3 * d + 2] = (e.frequency_text(k), Tone::Ink);
                }
            }
            return (LIMIT_TILES.map(String::from).to_vec(), all);
        }
        let mut names = TILES.map(String::from).to_vec();
        let Some(s) = self.view.spectrum.clone() else { return (names, all) };
        let visited = self.view.visited().filter(|&n| (self.view.from..=self.view.to).contains(&(s.tour[n] as f64 * s.step)));
        let peak = visited.map(|n| s.tour[n]).or_else(|| self.view.peak_line());
        if let Some(n) = visited { names[0] = format!("{} / {}", tf("{0}. Tepe", &[&(n + 1).to_string()]), s.tour.len()); }
        let own = Tone::Channel(s.wave.channel);
        if let Some(k) = peak { all[0] = (frequency_text(s.fine(k), (s.step / 10.0).max(s.fine(k) * 1e-6)), own); all[1] = (level_text(s.rms[k] as f64, self.unit, s.current()), own); }
        for (k, text) in [units::four(s.step, "Hz"), group(s.size as i64), group(s.averages as i64), units::format(1.0 / s.wave.interval, "Sa/s")].into_iter().enumerate() { all[k + 2] = (text, Tone::Ink); }
        (names, all)
    }
    fn heading(&self) -> String {
        if self.limited() { return format!("CH{}   ·   {}", self.channel, t(NAMES[self.standard])); }
        self.view.spectrum.as_ref().map_or(String::new(), |s| format!("CH{}   ·   {}   ·   {} {}", s.wave.channel, t(WINDOWS[s.window]), group(s.size as i64), t("nokta")))
    }
    fn values(p: &Painter, r: Rect, (names, tiles): &(Vec<String>, [(String, Tone); 6])) {
        surface(p, r, &[]);
        for (k, (name, (value, tone))) in names.iter().zip(tiles).enumerate() {
            let x = r.left() + 14.0 + k as f32 * 141.0;
            text(p, at(x, r.top() + 8.0, 137.0, 20.0), t(name), plain(9.0), pal::muted(), Side::Left);
            text(p, at(x, r.top() + 30.0, 139.0, 32.0), value, bold(13.0), tone.color(), Side::Left);
        }
    }
    /// True when the drawing of the wiring for the limits is wanted.
    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect) -> bool {
        self.calculate(core);
        self.view.set_unit(self.unit);
        let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
        let working = core.working;
        let mut changed = false;
        card(ui, put(0.0, 0.0, 200.0, 470.0), &[]);
        strong(ui, put(12.0, 6.0, 176.0, 24.0), "FFT", 11.0, Tone::Ink);
        let state = if working { core.state.clone() } else { self.state.clone().unwrap_or_else(|| State::new(if self.connected { "Hazır" } else { "Bağlanmadı" }, Tone::Muted, "")) };
        label(ui, put(12.0, 29.0, 180.0, 20.0), &state.text, 9.0, state.tone);
        let (single, auto) = start_buttons(core, ui, r.left() + 12.0, r.top() + 53.0);
        if single && working { core.press_single(); } else if single || auto { self.start(core, auto); }

        for (k, key) in ["Kaynak", "Örnekleme", "Kayıt Noktası", "FFT Noktası", "Pencere", "Birim"].iter().enumerate() { caption(ui, put(12.0, 123.0 + k as f32 * 45.0, 176.0, 17.0), key); }
        let spot = |k: usize| put(12.0, 140.0 + k as f32 * 45.0, 176.0, 27.0);
        let limited = self.limited();
        let mut c = self.channel - 1;
        if combo(ui, spot(0), &["CH1", "CH2", "CH3", "CH4"], &mut c, !working) { core.prefs.set_number("FftChannel", c + 1); self.view.at = None; changed = true; }
        let (rates, mut at_) = self.rates(core);
        let names: Vec<String> = rates.iter().map(|x| format!("{}  ·  {}", units::format(x.0, "Sa/s"), units::format((core.points() as f64 / x.0 * 1e9).round() / 1e9, "s"))).collect();
        if combo(ui, spot(1), &names, &mut at_, core.ready()) { core.choose_seconds(rates[at_].1); }
        let (depths, mut depth) = (core.depths.iter().map(|&d| depth_text(d)).collect::<Vec<_>>(), core.depth);
        if combo(ui, spot(2), &depths, &mut depth, !working) { core.choose_depth(depth); }
        let sizes = sizes();
        let mut size = sizes.iter().position(|&n| n == self.size).unwrap_or(0);
        let names: Vec<String> = sizes.iter().map(|&n| if n == 0 { t("Otomatik").into() } else { group(n as i64) }).collect();
        if combo(ui, spot(3), &names, &mut size, !limited) { core.prefs.set_number("FftSize", sizes[size]); changed = true; }
        let mut window = core.prefs.number("FftWindow", 1, WINDOWS.len() - 1);
        if combo(ui, spot(4), &WINDOWS.map(t), &mut window, !limited) { core.prefs.set_number("FftWindow", window); changed = true; }
        let mut unit = core.prefs.number("FftUnit", 1, 3);
        let current = self.current(core);
        let names = LEVEL_UNITS.map(|u| format!("{}{}", unit_name(u, current), if u == LevelUnit::Dbm { " (50 Ω)" } else { "" }));
        if combo(ui, spot(5), &names, &mut unit, !limited) { core.prefs.set_number("FftUnit", unit); changed = true; }
        let result = self.has_result() && !working && !core.asking;
        let excel = left_button(ui, put(12.0, 398.0, 176.0, 30.0), Glyph::Table, t("Excel Kaydet"), Look::Normal, result && core.saving == 0, 9.5);
        let mut photo = left_button(ui, put(12.0, 432.0, 176.0, 30.0), Glyph::Camera, t("Resim Kaydet"), Look::Normal, result, 9.5);

        let demo = self.record.as_ref().map_or(core.demo, |r| r.origin.demo);
        (self.view.demo, self.emi.demo) = (demo, demo);
        self.view.message = match &self.record { None => t(if core.client.is_some() { "Tek Ölçüm veya Otomatik Ayar'a basın." } else { "Ölçüm için skopa bağlanın." }).into(), Some(_) if self.chosen().is_none() => tf("Bu kayıtta CH{0} yok, Tek Ölçüm'e basın.", &[&self.channel.to_string()]), _ => t("Hesaplanıyor…").into() };
        let tiles = self.tiles();
        Self::values(ui.painter(), put(212.0, 0.0, (r.width() - 212.0).min(864.0), 72.0), &tiles);
        let chart = Rect::from_min_max(pos2(r.left() + 212.0, r.top() + 82.0), r.max);
        card(ui, chart, &[]);
        let on = |x: f32, y: f32, w: f32, h: f32| at(chart.left() + x, chart.top() + y, w, h);

        // The visible range.
        let examples = limited && core.demo;
        let ready = if limited { self.emission().is_some() } else { self.view.spectrum.is_some() };
        let (from, to) = if limited { (self.emi.from, self.emi.to) } else { (self.view.from, self.view.to) };
        let finest = ((to - from) / 10000.0).max(if limited { 0.0 } else { self.view.spectrum.as_ref().map_or(0.0, |s| s.step / 10.0) });
        let mut x = 12.0;
        for (k, (key, wide, value)) in [("Başlangıç", 64.0, from), ("Bitiş", 38.0, to), ("Merkez", 50.0, (from + to) / 2.0), ("Span", 40.0, to - from)].into_iter().enumerate() {
            if k >= 2 && examples { break; }
            caption(ui, on(x, 8.0, wide, 28.0), key);
            x += wide;
            let entered = self.entries[k].show(ui, on(x, 8.0, 155.0, 28.0), value, finest, ready && (k < 2 || !limited));
            if let Some(f) = entered { match (k, limited) { (0, true) => self.emi.set_start(f), (1, true) => self.emi.set_stop(f), (0, _) => self.view.set_start(f), (1, _) => self.view.set_stop(f), (2, _) => self.view.set_center(f), _ => self.view.set_span(f) } }
            x += 164.0;
        }
        let free = core.ready();
        if examples { // in place of centre and span, which the limits do not use
            caption(ui, on(442.0, 8.0, 56.0, 28.0), "Örnek");
            if combo(ui, on(500.0, 8.0, 340.0, 28.0), &EMISSIONS.map(t), &mut self.example, free) { self.prepare(core); }
        }
        let tour = if limited { self.emission().is_some_and(|e| !e.points.is_empty()) } else { self.view.spectrum.as_ref().is_some_and(|s| !s.tour.is_empty()) };
        let part = ready && !if limited { self.emi.full() } else { self.view.full() };
        let mut wish = [
            left_button(ui, on(12.0, 42.0, 134.0, 30.0), Glyph::Previous, t("Önceki Tepe"), Look::Normal, tour, 9.5), left_button(ui, on(152.0, 42.0, 138.0, 30.0), Glyph::Next, t("Sonraki Tepe"), Look::Accent, tour, 9.5), left_button(ui, on(296.0, 42.0, 88.0, 30.0), Glyph::Fit, t("Tümü"), Look::Normal, part, 9.5), false, false,
        ];
        caption(ui, on(398.0, 42.0, 40.0, 30.0), "Sınır");
        let mut standard = self.standard;
        if combo(ui, on(440.0, 43.0, 150.0, 28.0), &NAMES.map(t), &mut standard, true) { core.prefs.set_number("EmissionStandard", standard); changed = true; }
        let mut wiring = false;
        if limited {
            if left_button(ui, on(598.0, 42.0, 118.0, 30.0), Glyph::Auto, t("EMI Ayarı"), Look::Normal, free, 9.5) { self.prepare(core); }
            wiring = left_button(ui, on(722.0, 42.0, 130.0, 30.0), Glyph::Help, t("Bağlantı"), Look::Normal, true, 9.5);
        }
        let notes = self.warnings();
        let quiet = self.view.spectrum.as_ref().filter(|s| !limited && s.peaks.is_empty());
        let (note, tone) = if !notes.is_empty() { (notes.join("   ·   "), Tone::Warning) } else if let Some(s) = quiet { (tf("CH{0} üzerinde belirgin bir tepe yok, yalnız gürültü görülüyor", &[&s.wave.channel.to_string()]), Tone::Muted) } else { (format!("{}  ·  {}", t("Tekerlek: Yatay  ·  Ctrl + Tekerlek: Dikey  ·  Sürükle: Kaydır"), t("Çift Tıkla: Tümü")), Tone::Muted) };
        label(ui, on(12.0, 75.0, chart.width() - 22.0, 20.0), &note, 9.0, tone);

        let graph = Rect::from_min_max(pos2(chart.left() + 8.0, chart.top() + 97.0), pos2(chart.right() - 8.0, chart.bottom() - 8.0));
        self.picture = graph.size();
        let answer = touch(ui, graph, Sense::click_and_drag());
        if limited { self.emi.show(ui, graph, &answer); } else { self.view.show(ui, graph, &answer); }
        if ready { match theme::menu(&answer, &[("Resim Kaydet", result), ("Sonraki Tepe", tour), ("Önceki Tepe", tour), ("Tümü", true), ("Dikey Otomatik", true), ("Sıfırla", true)]) { Some(0) => photo = true, Some(1) => wish[1] = true, Some(2) => wish[0] = true, Some(3) => wish[2] = true, Some(4) => wish[3] = true, Some(_) => { wish[2] = true; wish[3] = true; } None => {} } }
        for forward in [false, true] { if wish[forward as usize] { if limited { self.emi.visit(forward); } else { self.view.visit(forward); } } }
        if wish[2] { if limited { self.emi.show_all(); } else { self.view.show_all(); } }
        if wish[3] { if limited { self.emi.reset_level(); } else { self.view.level = None; } }

        // The range is stored once the mouse rests.
        if self.view.wish != (core.prefs.frequency("FftFrom"), core.prefs.frequency("FftTo")) { core.prefs.set_frequency("FftFrom", self.view.wish.0); core.prefs.set_frequency("FftTo", self.view.wish.1); self.keep = Some(Instant::now()); ui.ctx().request_repaint_after(Duration::from_millis(650)); }
        if self.keep.is_some_and(|k| k.elapsed() > Duration::from_millis(600)) { self.keep = None; changed = true; }
        if changed { core.store(); self.follow(core); ui.ctx().request_repaint(); }
        if excel { self.save_excel(core); } else if photo { self.photo(core, &tiles); }
        wiring
    }

    // ----- saving -----
    fn save_excel(&mut self, core: &mut Core) {
        let (Some(s), Some(r)) = (self.view.spectrum.clone(), self.latest()) else { return };
        let (heading, limits) = (self.heading(), self.emission().filter(|_| self.limited()).cloned());
        let (from, to) = if limits.is_some() { (self.emi.from, self.emi.to) } else { (self.view.from, self.view.to) };
        core.ask_save(&r.clone(), "FFT", "Excel", "xlsx", move |a, file| {
            a.core.say(&format!("{}…", t("Excel kaydediliyor")), Tone::Accent, "");
            a.core.write(file, move |f| match limits { Some(e) => save_table(f, "EMI", limit_rows(&e, &r, from, to, &heading).into_iter()), None => save_table(f, "FFT", rows(&s, from, to, &heading)) });
        });
    }
    fn photo(&mut self, core: &mut Core, tiles: &(Vec<String>, [(String, Tone); 6])) {
        let Some(r) = self.latest() else { return };
        let (gap, first, note) = (10.0, 36.0, 24.0);
        let w = self.picture.x.max(864.0) + 2.0 * gap;
        let line = [self.heading(), self.judgement()].into_iter().filter(|s| !s.is_empty()).chain(self.warnings()).collect::<Vec<_>>().join("   ·   ");
        let limited = self.limited();
        let (size, emi, view) = (self.picture, &self.emi, std::cell::RefCell::new(&mut self.view));
        let image = raster::picture(w, first + 3.0 * gap + 72.0 + note + size.y, |p| {
            header(p, w, if limited { "EMI" } else { "FFT" }, &r);
            Self::values(p, at(gap, first + gap, 864.0, 72.0), tiles);
            text(p, at(gap, first + 2.0 * gap + 72.0, w - 2.0 * gap, note), &line, plain(9.0), pal::muted(), Side::Left);
            let place = Rect::from_min_size(pos2(gap, first + 2.0 * gap + 72.0 + note), size);
            if limited { emi.draw(p, place); } else { view.borrow_mut().draw(p, place); }
        });
        core.ask_save(&r, "FFT", "PNG Resmi", "png", move |a, file| a.core.write(file, move |f| raster::save(&image, f)));
    }
}
/// The visible lines with all three levels. More than a sheet can hold are joined, the strongest of each group stays.
fn rows(s: &Arc<Spectrum>, from: f64, to: f64, heading: &str) -> impl Iterator<Item = Row> {
    let a = (from / s.step - 1e-6).ceil().max(0.0) as usize;
    let b = ((to / s.step + 1e-6).floor() as usize).min(s.rms.len() - 1);
    let joined = (b - a) / MOST_ROWS + 1;
    let r = &s.result;
    let mut first = vec![head![format!("FFT   {heading}")]];
    if r.demo { first.push(head![t("DEMO: gerçek ölçüm değildir")]); }
    first.extend([row![t("Tarih"), r.taken.format("%d.%m.%Y %H:%M:%S").to_string()], row![t("Cihaz"), r.device.clone()], row![t("Mod"), r.mode.clone()], row![t("Örnekleme"), units::format(1.0 / s.wave.interval, "Sa/s")], row![format!("{} (Hz)", t("Çözünürlük")), s.step], row![t("Ortalama"), s.averages as f64]]);
    if joined > 1 { first.push(row![t("Not"), tf("Her satır {0} çizginin en yükseğidir", &[&joined.to_string()])]); }
    first.extend([row![], head![format!("{} (Hz)", t("Frekans")), unit_name(LevelUnit::Rms, s.current()), unit_name(LevelUnit::DbV, s.current()), "dBm (50 Ω)"]]);
    let s = s.clone();
    first.into_iter().chain((a..=b).step_by(joined).map(move |k| {
        let best = (k..(k + joined).min(b + 1)).fold(k, |m, j| if s.rms[j] > s.rms[m] { j } else { m });
        let rms = s.rms[best] as f64;
        row![best as f64 * s.step, rms, level(rms, LevelUnit::DbV, s.current()), level(rms, LevelUnit::Dbm, s.current())]
    }))
}
fn limit_rows(e: &Emission, r: &PowerResult, from: f64, to: f64, heading: &str) -> Vec<Row> {
    let mut all = vec![head![format!("EMI   {heading}")]];
    if r.demo { all.push(head![t("DEMO: gerçek ölçüm değildir")]); }
    all.extend([row![t("Tarih"), r.taken.format("%d.%m.%Y %H:%M:%S").to_string()], row![t("Cihaz"), r.device.clone()]]);
    for d in 0..2 { all.push(row![DETECTORS[d], t(e.result(d))]); }
    let limit = t("Sınır");
    all.extend([row![], head![format!("{} (Hz)", t("Frekans")), "QP dBµV", format!("QP {limit}"), "AV dBµV", format!("AV {limit}"), t("Sonuç")]]);
    for (k, &f) in e.frequency().iter().enumerate() { if f >= from && f <= to { all.push(row![f, e.values[0][k] as f64, limit_at(e.standard, 0, f), e.values[1][k] as f64, limit_at(e.standard, 1, f), if e.score(k) >= 0.0 { t("KALDI") } else { "" }]); } }
    all
}
