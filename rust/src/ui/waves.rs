//! Voltage and current above, the computed power below; or three phases. The wheel zooms around the pointer, dragging
//! moves, a double click goes back to the picture of the scope.

use super::theme::{self, bold, plain, Side};
use crate::i18n::{t, units};
use crate::palette as pal;
use crate::plot::{apparent, axis_text, limits, nice, phi_text, points, range, step};
use crate::power::{slice, PowerResult, Trace};
use crate::quad::{curve, ThreePhaseResult, LINES, PHASES};
use crate::wave::Wave;
use egui::{pos2, vec2, Color32, CursorIcon, Painter, Pos2, Rect, Sense, Stroke, Ui};
use std::sync::Arc;

const FEWEST: f64 = 20.0;
/// One drawn curve: where it is and how a value becomes a height.
#[derive(Clone)]
struct Drawn { area: Rect, top: f64, bottom: f64, curve: usize, color: Color32, unit: &'static str, name: String }
impl Drawn {
    fn y(&self, v: f64) -> f32 { self.area.bottom() - ((v - self.bottom) / (self.top - self.bottom)) as f32 * self.area.height() }
    /// A chosen scale can be smaller than the signal.
    fn shows(&self, y: f32) -> bool { y >= self.area.top() - 1.0 && y <= self.area.bottom() + 1.0 }
}
#[derive(PartialEq, Clone, Copy)]
struct Key(f64, f64, usize);

#[derive(Default)]
pub struct WaveView {
    result: Option<Arc<PowerResult>>,
    phases: Option<Arc<ThreePhaseResult>>,
    pub hide_active: bool,
    pub hide_apparent: bool,
    pub demo: bool,
    pub info: String,
    pub message: String,
    // Full scale of the axes for voltage, current, active and apparent power; 0 follows the signal. A chosen scale stays
    // for the next records until the channel or its V/div on the scope changes.
    pub tops: [f64; 4],
    automatic: [f64; 4],
    scaled_for: String,
    split: f32,
    pub from: f64,
    pub count: f64,
    drag: Option<(f32, f64)>,
    asked: Pos2,
    drawn: Vec<Drawn>,
    cut: Option<(Key, Vec<Option<Trace>>)>,
    size: egui::Vec2,
}
/// What the menu of the graph can start on the page.
pub enum Wanted { Nothing, Picture }

impl WaveView {
    fn res(&self) -> Option<&PowerResult> { self.phases.as_ref().map(|p| &p.first).or(self.result.as_deref()) }
    /// Another view with the same curves switched on, for a picture.
    pub fn alike(&self) -> WaveView { WaveView { hide_active: self.hide_active, hide_apparent: self.hide_apparent, demo: self.demo, ..Default::default() } }
    pub fn set(&mut self, r: Option<Arc<PowerResult>>) { self.phases = None; self.result = r; self.fresh(); }
    pub fn set_phases(&mut self, r: Option<Arc<ThreePhaseResult>>) { self.result = None; self.phases = r; self.fresh(); }
    fn fresh(&mut self) {
        self.cut = None;
        self.drawn.clear();
        if let Some(r) = self.res() {
            let source = [&r.voltage, &r.current].map(|s| s.as_ref().map_or(String::new(), |s| format!("{} {} {:.3e}", s.wave.channel, s.wave.unit, s.wave.scale))).join("|");
            if source != self.scaled_for { self.scaled_for = source; self.tops = [0.0; 4]; }
        }
        self.reset_time();
    }
    fn home(&self) -> f64 { self.res().map_or(1.0, |r| (r.points as f64).min(r.screen / r.interval)) }
    fn total(&self) -> f64 { self.res().map_or(1.0, |r| r.points as f64) }
    pub fn scaled(&self) -> bool { self.tops.iter().any(|&t| t > 0.0) }
    pub fn zoomed(&self) -> bool { self.res().is_some() && (self.count / self.home() - 1.0).abs() > 1e-6 }
    pub fn can_zoom_in(&self) -> bool { self.res().is_some() && self.count > FEWEST.min(self.total()) * 1.001 }
    pub fn can_zoom_out(&self) -> bool { self.res().is_some() && self.count < self.total() * 0.999 }
    pub fn can_reset(&self) -> bool { self.scaled() || self.zoomed() || self.can_zoom_out() && self.from > 0.0 }
    pub fn reset(&mut self) { self.tops = [0.0; 4]; self.reset_time(); }
    fn reset_time(&mut self) { self.drag = None; let home = self.home(); self.view((self.total() - home) / 2.0, home); }
    fn view(&mut self, start: f64, length: f64) { self.count = length; self.from = start.min(self.total() - length).max(0.0); }
    /// A factor above one enlarges. The place at the given part of the width stays where it is.
    pub fn zoom(&mut self, factor: f64, at: f64) {
        if self.res().is_none() { return; }
        let next = (self.count / factor).min(self.total()).max(FEWEST.min(self.total()));
        self.view(self.from + (self.count - next) * at, next);
    }
    /// Shows the given part; used to keep two views together.
    pub fn look(&mut self, start: f64, length: f64) { if self.res().is_some() { self.view(start, length.min(self.total())); } }

    fn pair(&self) -> bool { self.phases.is_none() && self.res().is_some_and(|r| r.voltage.is_some() && r.current.is_some()) }
    fn edges(&self, r: Rect) -> (f32, f32) { (r.left() + 62.0, r.right() - if self.pair() { 62.0 } else { 10.0 }) }
    fn part(&self, x: f32, r: Rect) -> f64 { let (a, b) = self.edges(r); ((x - a) / (b - a).max(1.0)).clamp(0.0, 1.0) as f64 }
    /// The axes at a place: the one under the pointer beside the graph, or with "inside" all of that graph.
    fn axes(&self, at: Pos2, r: Rect, inside: bool) -> Vec<usize> {
        let Some(res) = self.res() else { return vec![] };
        let (a, b) = self.edges(r);
        let (left, right, below) = (at.x < a, self.pair() && at.x > b, at.y >= self.split);
        if !inside && !left && !right { return vec![]; }
        if self.phases.is_some() { return vec![below as usize]; }
        if below { return if self.hide_apparent { vec![2] } else if self.hide_active { vec![3] } else if left { vec![2] } else if right { vec![3] } else { vec![2, 3] }; }
        if !self.pair() { return vec![res.voltage.is_none() as usize]; }
        if left { vec![0] } else if right { vec![1] } else { vec![0, 1] }
    }
    fn scale(&mut self, axes: &[usize], larger: bool) {
        for &a in axes {
            let auto = self.automatic[a];
            if auto <= 0.0 { continue; }
            let next = step(if self.tops[a] > 0.0 { self.tops[a] } else { auto }, !larger);
            if next < auto * 1000.0 && next > auto / 1000.0 { self.tops[a] = next; }
        }
    }
    // The wheel changes the scale by a tenth per notch, and by less with a fine wheel or a touch pad.
    fn scale_smoothly(&mut self, axes: &[usize], notches: f64) { for &a in axes { let auto = self.automatic[a]; if auto > 0.0 { self.tops[a] = (if self.tops[a] > 0.0 { self.tops[a] } else { auto } * 1.1f64.powf(-notches)).clamp(auto / 1000.0, auto * 1000.0); } } }

    pub fn show(&mut self, ui: &mut Ui, r: Rect) -> Wanted {
        self.size = r.size();
        let answer = theme::touch(ui, r, Sense::click_and_drag());
        let pointer = answer.hover_pos();
        let mut wanted = Wanted::Nothing;
        if self.res().is_some() {
            if let Some(at) = pointer {
                let (notches, control) = notches(ui);
                if notches != 0.0 { let axes = self.axes(at, r, control); if axes.is_empty() { let part = self.part(at.x, r); self.zoom(1.25f64.powf(notches), part); } else { self.scale_smoothly(&axes, notches); } }
                let beside = !self.axes(at, r, false).is_empty();
                ui.ctx().set_cursor_icon(if beside { CursorIcon::ResizeVertical } else if self.can_zoom_out() { CursorIcon::ResizeHorizontal } else { CursorIcon::Default });
                if answer.double_clicked() { if beside { for a in self.axes(at, r, true) { self.tops[a] = 0.0; } } else { self.reset(); } }
                if answer.secondary_clicked() { self.asked = at; }
            }
            if answer.drag_started_by(egui::PointerButton::Primary) { if let Some(at) = ui.input(|i| i.pointer.press_origin()) { if self.can_zoom_out() && self.axes(at, r, false).is_empty() { self.drag = Some((at.x, self.from)); } } }
            if let (Some((x, from)), Some(at)) = (self.drag, answer.interact_pointer_pos()) { let (a, b) = self.edges(r); self.view(from - ((at.x - x) / (b - a).max(1.0)) as f64 * self.count, self.count); }
            if !answer.is_pointer_button_down_on() { self.drag = None; }
            let axes = self.axes(self.asked, r, true);
            match theme::menu(&answer, &[("Resim Kaydet", true), ("Sıfırla", self.can_reset()), ("Dikey Yakınlaştır", true), ("Dikey Uzaklaştır", true), ("Dikey Otomatik", true)]) {
                Some(0) => wanted = Wanted::Picture,
                Some(1) => self.reset(),
                Some(2) => self.scale(&axes, true),
                Some(3) => self.scale(&axes, false),
                Some(_) => for a in axes { self.tops[a] = 0.0; },
                None => {}
            }
        }
        let p = ui.painter().with_clip_rect(r);
        self.draw(&p, r);
        if self.res().is_some() && self.drag.is_none() { if let Some(at) = pointer { self.pointed(&p, r, at); } }
        wanted
    }
    pub fn size(&self) -> egui::Vec2 { self.size }

    fn value(&self, d: &Drawn, k: usize) -> f64 {
        if let Some(p) = &self.phases { return curve(&p.waves(), d.curve, k); }
        let r = self.res().unwrap();
        let v = |s: &Option<crate::power::SignalResult>| s.as_ref().map_or(f64::NAN, |s| s.wave.at(k));
        match d.curve { 0 => v(&r.voltage), 1 => v(&r.current), 2 => v(&r.voltage) * v(&r.current), _ => apparent(r, k as f64 + 0.5) }
    }
    fn cut(&mut self, columns: usize) -> Vec<Option<Trace>> {
        let key = Key(self.from, self.count, columns);
        if let Some((k, all)) = &self.cut { if *k == key { return all.clone(); } }
        let r = self.res().unwrap();
        let (from, count, total) = (self.from, self.count, r.points);
        let all: Vec<Option<Trace>> = if let Some(p) = &self.phases {
            let w = p.waves();
            (0..6).map(|c| Some(slice(&|k| curve(&w, c, k), total, from, count, columns, Some(&p.blocks[c])))).collect()
        } else {
            let (v, i): (Option<&Wave>, Option<&Wave>) = (r.voltage.as_ref().map(|s| &*s.wave), r.current.as_ref().map(|s| &*s.wave));
            let own = |w: Option<&Wave>, b: &Option<crate::power::Blocks>| w.map(|w| slice(&|k| w.at(k), total, from, count, columns, b.as_ref()));
            let power = v.zip(i).filter(|_| r.power_trace.is_some()).map(|(v, i)| slice(&|k| v.at(k) * i.at(k), total, from, count, columns, r.power_blocks.as_ref()));
            let q = r.apparent_trace.as_ref().map(|_| { let y: Vec<f32> = (0..columns).map(|c| apparent(r, from + count * (c as f64 + 0.5) / columns as f64) as f32).collect(); Trace { low: y.clone(), high: y, x: None } });
            vec![own(v, &r.voltage_blocks), own(i, &r.current_blocks), power, q]
        };
        self.cut = Some((key, all.clone()));
        all
    }

    pub fn draw(&mut self, p: &Painter, r: Rect) {
        self.drawn.clear();
        let Some(res) = self.result.clone().filter(|_| self.phases.is_none()) else {
            if self.phases.is_some() { return self.draw_phases(p, r); }
            theme::watermark(p, self.demo, Rect::from_min_size(r.min, vec2(r.width(), r.height() * 0.62)));
            theme::paragraph(p, r, &self.message, plain(11.0), pal::muted());
            return;
        };
        let power = res.power_trace.is_some();
        let (top, bottom) = (r.top() + 8.0, r.bottom() - 22.0);
        let middle = if power { top + (bottom - top) * 0.62 } else { bottom };
        let (left, right) = self.edges(r);
        self.split = if power { middle } else { f32::MAX };
        let upper = Rect::from_min_max(pos2(left, top), pos2(right, if power { middle - 6.0 } else { bottom }));
        let lower = Rect::from_min_max(pos2(left, middle + 6.0), pos2(right, bottom));
        if upper.width() < 20.0 || upper.height() < 20.0 { return; }
        let part = self.cut(upper.width().max(2.0) as usize);
        let n = res.divisions.round() as usize;
        theme::grid(p, upper, n, 4);
        if power { theme::grid(p, lower, n, 4); }
        let (v, i) = (res.voltage_trace.as_ref().map(limits), res.current_trace.as_ref().map(limits));
        self.automatic = [v, i, None, None].map(|x| x.map_or(0.0, |(low, high): (f64, f64)| nice(high.max(-low))));
        let ((lv, hv), (li, hi)) = (v.unwrap_or_default(), i.unwrap_or_default());
        // Both share the zero line. Pure direct quantities use the full height.
        let both = lv < -0.03 * hv || li < -0.03 * hi || hv <= 0.0 && hi <= 0.0;
        for (c, s, (low, high), unit) in [(0, &res.voltage, (lv, hv), "V"), (1, &res.current, (li, hi), "A")] {
            if let (Some(s), Some(part)) = (s, &part[c]) { self.curve(p, upper, part, c, range(both, low, high, self.tops[c]), pal::channel(s.wave.channel), unit, if c == 0 || res.voltage.is_none() { Axis::Left } else { Axis::Right }); }
        }
        if let (Some(a), Some(q)) = (&res.power_trace, &res.apparent_trace) {
            // Both begin with the same scale, so that the distance between them can be read; each has its own axis to change it.
            let (mut low, mut high) = if self.hide_active { (0.0, 0.0) } else { limits(a) };
            if !self.hide_apparent { let (a, b) = limits(q); low = low.min(a); high = high.max(b); }
            let sides = low < -0.03 * high;
            self.automatic[2] = nice(high.max(-low));
            self.automatic[3] = self.automatic[2];
            if !self.hide_active {
                let scale = range(sides, low, high, self.tops[2]);
                self.curve(p, lower, part[2].as_ref().unwrap(), 2, scale, pal::orange(), "W", Axis::Left);
                let y = self.drawn.last().unwrap().y(res.p);
                if y >= lower.top() && y <= lower.bottom() { theme::dashed(p, pos2(lower.left(), y), pos2(lower.right(), y), pal::ink(), 1.2); }
            }
            if !self.hide_apparent { self.curve(p, lower, part[3].as_ref().unwrap(), 3, range(sides, low, high, self.tops[3]), pal::green(), "VA", if self.hide_active { Axis::Left } else { Axis::Right }); }
        }
        self.values(p);
        // Over the curves, because a switched voltage fills the whole area.
        theme::watermark(p, res.demo, Rect::from_min_size(r.min, vec2(r.width(), r.height() * 0.62)));
        self.foot(p, left, right, bottom);
    }
    fn draw_phases(&mut self, p: &Painter, r: Rect) {
        let res = self.phases.clone().unwrap();
        let (top, bottom) = (r.top() + 8.0, r.bottom() - 22.0);
        let middle = (top + bottom) / 2.0;
        let (left, right) = self.edges(r);
        self.split = middle;
        self.automatic = [nice(res.top_v), nice(res.top_i), 0.0, 0.0];
        let upper = Rect::from_min_max(pos2(left, top), pos2(right, middle - 6.0));
        let lower = Rect::from_min_max(pos2(left, middle + 6.0), pos2(right, bottom));
        if upper.width() < 20.0 || upper.height() < 20.0 { return; }
        let part = self.cut(upper.width().max(2.0) as usize);
        let n = res.first.divisions.round() as usize;
        theme::grid(p, upper, n, 4);
        theme::grid(p, lower, n, 4);
        for (k, part) in part.iter().enumerate() {
            let volts = k < 3;
            let most = if volts { res.top_v } else { res.top_i };
            self.curve(p, if volts { upper } else { lower }, part.as_ref().unwrap(), k, range(true, -most, most, self.tops[!volts as usize]), pal::phase(k % 3), if volts { "V" } else { "A" }, if k % 3 == 0 { Axis::Shared } else { Axis::None });
            self.drawn.last_mut().unwrap().name = if volts { format!("V {}", LINES[k]) } else { format!("I {}", PHASES[k - 3]) };
        }
        self.values(p);
        theme::watermark(p, res.first.demo, r);
        self.foot(p, left, right, bottom);
    }
    #[allow(clippy::too_many_arguments)]
    fn curve(&mut self, p: &Painter, area: Rect, trace: &Trace, curve: usize, (top, bottom): (f64, f64), color: Color32, unit: &'static str, axis: Axis) {
        let d = Drawn { area, top, bottom, curve, color, unit, name: String::new() };
        let line = points(trace, area, |v| d.y(v).clamp(area.top() - 5000.0, area.bottom() + 5000.0));
        if line.len() > 1 { p.with_clip_rect(area.expand(1.0).intersect(p.clip_rect())).line(line, Stroke::new(if unit == "VA" { 2.2 } else { 1.5 }, color)); }
        if axis != Axis::None {
            for v in [top, (top + bottom) / 2.0, bottom] {
                let g = p.layout_no_wrap(axis_text(v, unit), plain(8.0), if axis == Axis::Shared { pal::muted() } else { color });
                let y = (d.y(v) - g.size().y / 2.0).min(area.bottom() - g.size().y + 4.0);
                let x = if axis == Axis::Right { area.right() + 4.0 } else { area.left() - g.size().x - 4.0 };
                p.galley(pos2(x, y), g, color);
            }
        }
        self.drawn.push(d);
    }
    fn foot(&self, p: &Painter, left: f32, right: f32, bottom: f32) {
        let r = self.res().unwrap();
        let place = Rect::from_min_max(pos2(left, bottom + 3.0), pos2(right, bottom + 20.0));
        let put = |s: &str, side| theme::text(p, place, s, plain(8.0), pal::muted(), side);
        let a = put(&if self.from == 0.0 { "0".into() } else { units::four(self.from * r.interval, "s") }, Side::Left);
        let b = put(&units::four((self.from + self.count) * r.interval, "s"), Side::Right);
        let info = format!("{}/div{}{}", units::format(self.count * r.interval / r.divisions, "s"), if self.info.is_empty() { "" } else { "  ·  " }, self.info);
        let room = 2.0 * ((place.center().x - a.right()).min(b.left() - place.center().x) - 6.0);
        theme::text(p, Rect::from_center_size(place.center(), vec2(room.max(1.0), place.height())), &info, plain(8.0), pal::muted(), Side::Middle);
    }
    /// Near enough to write values into the graph: two periods or less, or a quarter of a direct current.
    pub fn near(&self) -> bool { self.res().is_some_and(|r| if r.alternating() { self.count * r.interval * r.frequency <= 2.05 } else { self.count <= self.home() * 0.26 }) }
    fn x(&self, sample: usize, area: Rect) -> f32 { area.left() + ((sample as f64 - self.from) / self.count) as f32 * area.width() }
    fn values(&self, p: &Painter) {
        let last = self.total() as usize - 1;
        let mut used: Vec<Rect> = Vec::new();
        for d in &self.drawn {
            let p = p.with_clip_rect(p.clip_rect().intersect(d.area.expand(4.0)));
            if d.area.width() as f64 / self.count >= 7.0 && d.unit != "VA" {
                for k in self.from.ceil() as usize..=((self.from + self.count) as usize).min(last) { let y = d.y(self.value(d, k)); if d.shows(y) { p.circle_filled(pos2(self.x(k, d.area), y), 1.8, d.color); } }
            }
            if !self.near() { continue; }
            for k in 0..10 {
                if d.unit == "VA" && k != 9 { continue; }
                let n = ((self.from + self.count * (k as f64 + 0.5) / 10.0).round() as usize).min(last);
                let v = self.value(d, n);
                let (x, y) = (self.x(n, d.area), d.y(v));
                let g = p.layout_no_wrap(units::four(v, d.unit), plain(8.0), d.color);
                let (above, below) = (y - g.size().y - 4.0, y + 4.0);
                for top in if d.unit == "A" { [below, above] } else { [above, below] } {
                    let place = Rect::from_min_size(pos2(x - g.size().x / 2.0, top), g.size());
                    if place.top() < d.area.top() || place.bottom() > d.area.bottom() || used.iter().any(|o| o.intersects(place)) { continue; }
                    used.push(place);
                    p.circle_filled(pos2(x, y), 2.6, d.color);
                    p.rect_filled(place, 0.0, pal::faded(pal::panel(), 200));
                    p.galley(place.min, g, d.color);
                    break;
                }
            }
        }
    }
    // Time and all values at the pointer; only on screen, not in a saved picture.
    fn pointed(&self, p: &Painter, r: Rect, at: Pos2) {
        let Some(first) = self.drawn.first() else { return };
        let bottom = self.drawn.iter().map(|d| d.area.bottom()).fold(0.0, f32::max);
        if at.x < first.area.left() || at.x > first.area.right() || at.y > bottom { return; }
        let res = self.res().unwrap();
        let n = ((self.from + self.part(at.x, r) * self.count).round() as usize).min(res.points - 1);
        let x = self.x(n, first.area).clamp(first.area.left(), first.area.right());
        let mut seen: Vec<Rect> = Vec::new();
        for d in &self.drawn { if !seen.contains(&d.area) { seen.push(d.area); theme::dashed(p, pos2(x, d.area.top()), pos2(x, d.area.bottom()), pal::muted(), 1.0); } }
        let mut lines = vec![(format!("t   {}", if n == 0 { "0".into() } else { units::four(n as f64 * res.interval, "s") }), pal::ink())];
        for d in &self.drawn {
            let v = self.value(d, n);
            if d.shows(d.y(v)) { p.circle_filled(pos2(x, d.y(v)), 3.5, d.color); }
            let name = if !d.name.is_empty() { &d.name } else { match d.unit { "V" => "V", "A" => "I", "W" => "P", _ => "S" } };
            lines.push((format!("{name}   {}", units::four(v, d.unit)), d.color));
        }
        theme::bubble(p, at, r, &lines);
    }
}
#[derive(PartialEq, Clone, Copy)]
enum Axis { None, Left, Right, Shared }

/// Turns of the wheel in this frame, and whether Ctrl was held. egui makes a zoom out of Ctrl and the wheel.
pub fn notches(ui: &Ui) -> (f64, bool) {
    ui.input(|i| {
        let mut all = (0.0, i.modifiers.ctrl);
        for e in &i.events {
            if let egui::Event::MouseWheel { unit, delta, modifiers, .. } = e {
                all.0 += match unit { egui::MouseWheelUnit::Point => delta.y as f64 / 50.0, egui::MouseWheelUnit::Line => delta.y as f64, egui::MouseWheelUnit::Page => delta.y as f64 * 5.0 };
                all.1 |= modifiers.ctrl;
            }
        }
        all
    })
}

/// Voltage and current of the basic wave as arrows; the angle between them is the phase shift.
pub fn vectors(p: &Painter, r: Rect, result: Option<&PowerResult>) {
    let radius = (r.width() / 2.0 - 4.0).min((r.height() - 30.0) / 2.0);
    if radius < 20.0 { return; }
    let c = pos2(r.center().x, r.top() + radius + 2.0);
    let pen = Stroke::new(1.0, pal::grid());
    p.circle_stroke(c, radius, pen);
    p.circle_stroke(c, radius / 2.0, pen);
    p.line_segment([pos2(c.x - radius, c.y), pos2(c.x + radius, c.y)], pen);
    p.line_segment([pos2(c.x, c.y - radius), pos2(c.x, c.y + radius)], pen);
    let foot = Rect::from_min_max(pos2(r.left(), r.bottom() - 24.0), r.max);
    let Some(res) = result else { return };
    let (Some(v), Some(i), false) = (&res.voltage, &res.current, res.phi.is_nan()) else { theme::paragraph(p, foot, t("AC gerilim ve akım gerekir."), plain(9.0), pal::muted()); return };
    // The voltage points right; a lagging current turns clockwise, as in textbooks.
    if res.phi.abs() > 1.0 { theme::arc_line(p, c, radius * 0.3, 0.0, res.phi as f32, Stroke::new(1.3, pal::muted())); }
    theme::arrow(p, c, radius * 0.95, 0.0, pal::channel(v.wave.channel));
    theme::arrow(p, c, radius * 0.7, res.phi as f32, pal::channel(i.wave.channel));
    theme::text(p, foot, &phi_text(res.phi), bold(9.5), pal::ink(), Side::Middle);
}
