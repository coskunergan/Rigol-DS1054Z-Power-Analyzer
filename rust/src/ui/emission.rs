//! The emission like on an EMI receiver: logarithmic frequency, dBµV, both detectors with their limits as named lines in the
//! same colour, what is above a limit underlaid in red. A wide window has room for a list of the worst places.

use super::theme::{self, at, bold, plain, Side};
use super::waves::notches;
use crate::emission::{limit_line, lowest, Emission, DETECTORS, HIGHEST, MIDDLE};
use crate::i18n::t;
use crate::palette as pal;
use crate::plot::{emission_plot, limit_end, SpectrumPlot};
use egui::{pos2, vec2, CursorIcon, Painter, Pos2, Rect, Response, Shape, Stroke, Ui};
use std::sync::Arc;

pub const HEADS: [&str; 5] = ["Frekans", "QP dBµV", "Fark dB", "AV dBµV", "Fark dB"];
const LIST: f32 = 372.0;

pub struct EmissionView {
    pub emission: Option<Arc<Emission>>, standard: usize, pub from: f64, pub to: f64, level: Option<(f64, f64)>, at: Option<usize>, drag: Option<(f32, f64, f64)>,
    pub message: String, pub demo: bool, pub channel: usize,
}
impl Default for EmissionView { fn default() -> Self { EmissionView { emission: None, standard: 0, from: MIDDLE, to: HIGHEST, level: None, at: None, drag: None, message: String::new(), demo: false, channel: 1 } } }
impl EmissionView {
    /// Another standard shows its whole range; a new record keeps the visible part.
    pub fn set(&mut self, standard: usize, e: Option<Arc<Emission>>) {
        if self.standard != standard { self.standard = standard; self.show_all(); }
        let same = match (&self.emission, &e) { (Some(a), Some(b)) => Arc::ptr_eq(a, b), (None, None) => true, _ => false };
        if !same { self.emission = e; self.at = None; }
    }
    fn least(&self) -> f64 { lowest(self.standard) }
    pub fn full(&self) -> bool { self.from <= self.least() * 1.000001 && self.to >= HIGHEST * 0.999999 }
    pub fn show_all(&mut self) { self.level = None; self.at = None; self.from = self.least(); self.to = HIGHEST; }
    pub fn reset_level(&mut self) { self.level = None; }
    /// Keeps the ratio of both ends when the range has to be moved inside.
    pub fn look(&mut self, start: f64, stop: f64) { let ratio = (stop / start.max(1.0)).clamp(1.05, HIGHEST / self.least()); self.from = start.min(HIGHEST / ratio).max(self.least()); self.to = self.from * ratio; }
    pub fn set_start(&mut self, f: f64) { let f = f.clamp(self.least(), HIGHEST / 1.05); self.look(f, self.to.max(f * 1.05)); }
    pub fn set_stop(&mut self, f: f64) { let f = f.clamp(self.least() * 1.05, HIGHEST); self.look(self.from.min(f / 1.05), f); }
    /// Goes through the worst places by frequency.
    pub fn visit(&mut self, forward: bool) {
        let Some(e) = &self.emission else { return };
        let mut tour = e.points.clone();
        tour.sort_unstable();
        if tour.is_empty() { return; }
        let n = match tour.iter().position(|&k| Some(k) == self.at) { None => if forward { 0 } else { tour.len() - 1 }, Some(n) => (n + if forward { 1 } else { tour.len() - 1 }) % tour.len() };
        let f = e.frequency()[tour[n]];
        self.at = Some(tour[n]);
        let ratio = (self.to / self.from).sqrt().min(1.6);
        self.look(f / ratio, f * ratio);
    }
    fn range(&self) -> (f64, f64) {
        if let Some(l) = self.level { return l; }
        let (mut low, mut high) = (0..2).flat_map(|d| limit_line(self.standard, d)).fold((f64::MAX, f64::MIN), |(a, b), x| (a.min(x.1), b.max(x.1)));
        if let Some(e) = self.emission.as_ref().filter(|e| e.ready()) {
            high = high.max(e.values[0].iter().fold(f32::MIN, |a, &b| a.max(b)) as f64);
            let mut average = e.values[1].clone();
            average.sort_by(f32::total_cmp);
            low = low.min(average[average.len() / 20] as f64);
        }
        let high = ((high + 5.0) / 10.0).ceil() * 10.0;
        (high, (((low - 5.0) / 10.0).floor() * 10.0).max(high - 160.0))
    }
    pub fn plot(&self, columns: usize, across: usize, up: usize) -> SpectrumPlot { emission_plot(self.emission.as_deref(), self.standard, self.channel, (self.from, self.to), self.full(), self.range(), self.at, columns, across, up) }

    fn listed(&self, r: Rect) -> bool { r.width() >= 1100.0 && self.emission.as_ref().is_some_and(|e| !e.points.is_empty()) }
    fn area(&self, r: Rect) -> Rect { Rect::from_min_max(pos2(r.left() + 48.0, r.top() + 22.0), pos2(r.right() - if self.listed(r) { LIST } else { 14.0 }, r.bottom() - 22.0)) }
    pub fn show(&mut self, ui: &mut Ui, r: Rect, answer: &Response) {
        let a = self.area(r);
        let pointer = answer.hover_pos().filter(|p| a.contains(*p));
        let part = |x: f32| ((x - a.left()) / a.width().max(1.0)).clamp(0.0, 1.0) as f64;
        if self.emission.is_some() {
            if let Some(at_) = pointer {
                let (n, control) = notches(ui);
                let factor = 1.25f64.powf(-n);
                if n != 0.0 && control { let (high, low) = self.range(); let place = ((at_.y - a.top()) / a.height()) as f64; let fixed = high - (high - low) * place; let span = ((high - low) * factor).clamp(10.0, 300.0); let top = fixed + place * span; self.level = Some((top, top - span)); }
                else if n != 0.0 { let (p, wide) = (part(at_.x), (self.to / self.from).ln()); let f = self.from * (wide * p).exp(); let next = (wide * factor).min((HIGHEST / self.least()).ln()); self.look(f * (-next * p).exp(), f * (next * (1.0 - p)).exp()); }
                ui.ctx().set_cursor_icon(if self.drag.is_some() { CursorIcon::ResizeHorizontal } else { CursorIcon::Crosshair });
            }
            if answer.drag_started_by(egui::PointerButton::Primary) { if let Some(o) = ui.input(|i| i.pointer.press_origin()) { if !self.full() && a.contains(o) { self.drag = Some((o.x, self.from, self.to)); } } }
            if let (Some((x, from, to)), Some(at_)) = (self.drag, answer.interact_pointer_pos()) { let turn = (to / from).powf(((x - at_.x) / a.width().max(1.0)) as f64); self.look(from * turn, to * turn); }
        }
        if !answer.is_pointer_button_down_on() { self.drag = None; }
        if answer.double_clicked() { self.show_all(); }
        let p = ui.painter().with_clip_rect(r);
        self.draw(&p, r);
        if let (Some(e), Some(at_), None) = (&self.emission, pointer, self.drag) { self.pointed(&p, r, a, at_, e); }
    }
    pub fn draw(&self, p: &Painter, r: Rect) {
        if self.standard == 0 { return; }
        let a = self.area(r);
        if a.width() < 40.0 || a.height() < 30.0 { return; }
        let s = self.plot((a.width() / 1.5) as usize, (a.width() / 70.0).max(2.0) as usize, (a.height() / 24.0).max(2.0) as usize);
        text_at(p, pos2(r.left() + 4.0, r.top() + 2.0), s.unit, pal::muted());
        let mut x = a.left() + 8.0;
        for (name, color) in DETECTORS.iter().zip([pal::green(), pal::blue()]) { p.line_segment([pos2(x, r.top() + 10.0), pos2(x + 20.0, r.top() + 10.0)], Stroke::new(2.0, color)); x = text_at(p, pos2(x + 24.0, r.top() + 2.0), name, pal::muted()).right() + 14.0; }
        axes(p, r, a, &s);
        let inside = p.with_clip_rect(a.expand(1.0).intersect(p.clip_rect()));
        for o in s.over.iter().filter(|o| o.len() > 1) { inside.line(o.iter().map(|d| s.at(d.0, d.1, a)).collect(), Stroke::new(5.0, pal::faded(pal::red(), 130))); } // below the curves, which keep their colours
        for l in s.lines.iter().filter(|l| l.points.len() > 1) { inside.line(l.points.iter().map(|d| s.at(d.0, d.1, a)).collect(), Stroke::new(l.width, l.color)); }
        let mut used: Vec<Rect> = Vec::new();
        for (d, l) in s.lines.iter().filter(|l| l.name.is_some()).enumerate() {
            let end = limit_end(self.standard, d, self.to);
            let y = s.y(end, a);
            if end.is_nan() || !a.y_range().contains(y) { continue; }
            let g = p.layout_no_wrap(l.name.clone().unwrap(), plain(8.0), l.color);
            let place = Rect::from_min_size(pos2(a.right() - g.size().x - 4.0, y - g.size().y - 2.0), g.size());
            used.push(place);
            p.rect_filled(place, 0.0, pal::faded(pal::panel(), 190));
            p.galley(place.min, g, l.color);
        }
        marks(p, a, &s, pal::muted(), &mut used, a.top() + 24.0, a.x_range());
        if self.listed(r) { self.list(p, r, a.right() + 14.0); }
        if self.emission.is_none() { theme::paragraph(p, a.shrink(20.0), &self.message, plain(11.0), pal::muted()); }
        theme::watermark(p, self.demo, Rect::from_min_max(r.min, pos2(a.right() + 14.0, r.bottom())));
    }
    fn list(&self, p: &Painter, r: Rect, left: f32) {
        const ENDS: [f32; 6] = [0.0, 76.0, 142.0, 204.0, 276.0, 338.0];
        let e = self.emission.as_ref().unwrap();
        let cell = |c: usize, y: f32| Rect::from_min_max(pos2(left + ENDS[c], y), pos2(left + ENDS[c + 1], y + 20.0));
        for (c, h) in HEADS.iter().enumerate() { text(p, cell(c, r.top() + 22.0), t(h), plain(8.0), pal::muted(), Side::Right); }
        let mut y = r.top() + 44.0;
        p.line_segment([pos2(left, y), pos2(left + ENDS[5], y)], Stroke::new(1.0, pal::grid()));
        y += 4.0;
        for &k in &e.points {
            if y + 24.0 > r.bottom() { break; }
            for (c, s) in e.row(k).iter().enumerate() {
                let failed = c > 0 && e.over[(c - 1) / 2][k] >= 0.0;
                text(p, cell(c, y), s, if c == 0 || failed { bold(9.5) } else { plain(9.5) }, if Some(k) == self.at && c == 0 { pal::blue() } else if failed { pal::red() } else { pal::ink() }, Side::Right);
            }
            y += 24.0;
        }
    }
    // Only on screen, not in a saved picture.
    fn pointed(&self, p: &Painter, r: Rect, a: Rect, at_: Pos2, e: &Emission) {
        let wide = (self.to / self.from).ln();
        let f = |x: f32| self.from * (wide * ((x - a.left()) / a.width()).clamp(0.0, 1.0) as f64).exp();
        let all = e.frequency();
        let first = all.partition_point(|&x| x < f(at_.x - 3.0));
        if first >= all.len() { return; }
        let last = all.partition_point(|&x| x <= f(at_.x + 3.0)).max(first + 1);
        let best = (first..last).fold(first, |b, k| if e.values[0][k] > e.values[0][b] { k } else { b });
        let x = a.left() + ((all[best] / self.from).ln() / wide) as f32 * a.width();
        if (x - at_.x).abs() > 12.0 { return; }
        let row = e.row(best);
        let mut lines = vec![(format!("f   {}", row[0]), pal::ink())];
        for d in 0..2 { if !e.over[d][best].is_nan() { lines.push((format!("{}   {} dBµV   {} dB", DETECTORS[d], row[1 + 2 * d], row[2 + 2 * d]), if e.over[d][best] >= 0.0 { pal::red() } else { pal::ink() })); } }
        theme::dashed(p, pos2(x, a.top()), pos2(x, a.bottom()), pal::muted(), 1.0);
        theme::bubble(p, at_, r, &lines);
    }
}
fn text(p: &Painter, r: Rect, s: &str, font: egui::FontId, color: egui::Color32, side: Side) { theme::text(p, r, s, font, color, side); }
pub fn text_at(p: &Painter, o: Pos2, s: &str, color: egui::Color32) -> Rect { let g = p.layout_no_wrap(s.to_string(), plain(8.0), color); let r = Rect::from_min_size(o, g.size()); p.galley(o, g, color); r }
/// Frame, grid lines and their labels.
pub fn axes(p: &Painter, r: Rect, a: Rect, s: &SpectrumPlot) {
    let pen = Stroke::new(1.0, pal::grid());
    p.rect_stroke(a, 0.0, pen, egui::StrokeKind::Middle);
    for (v, name) in &s.up { let y = s.y(*v, a); p.line_segment([pos2(a.left(), y), pos2(a.right(), y)], pen); text(p, at(r.left(), y - 8.0, a.left() - r.left() - 4.0, 16.0), name, plain(8.0), pal::muted(), Side::Right); }
    for (f, name) in &s.across {
        let x = s.x(*f, a);
        p.line_segment([pos2(x, a.top()), pos2(x, a.bottom())], pen);
        let g = p.layout_no_wrap(name.clone(), plain(8.0), pal::muted());
        p.galley(pos2((x - g.size().x / 2.0).min(r.right() - g.size().x).max(r.left()), a.bottom() + 3.0), g, pal::muted());
    }
}
/// Names of the tops, as many as have room, the important ones first.
pub fn marks(p: &Painter, a: Rect, s: &SpectrumPlot, usual: egui::Color32, used: &mut Vec<Rect>, highest: f32, across: egui::Rangef) {
    for m in &s.marks {
        let color = if m.selected { pal::blue() } else if m.failed { pal::red() } else { usual };
        let tip = pos2(s.x(m.frequency, a), s.y(m.level, a).min(a.bottom()).max(highest) - 3.0);
        let g = p.layout_no_wrap(m.text.clone(), plain(8.0), color);
        let size = g.size();
        let place = Rect::from_min_size(pos2((tip.x - size.x / 2.0).min(across.max - size.x).max(across.min), tip.y - 8.0 - size.y), vec2(size.x + 4.0, size.y + 9.0));
        if used.iter().any(|o| o.intersects(place)) { continue; }
        used.push(place);
        p.add(Shape::convex_polygon(vec![tip, pos2(tip.x - 4.0, tip.y - 7.0), pos2(tip.x + 4.0, tip.y - 7.0)], color, Stroke::NONE));
        p.galley(place.min, g, color);
    }
}
