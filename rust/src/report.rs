//! One measurement as a PDF. The pages of the program fill it with the texts they show, so report and screen cannot differ.

use crate::i18n::{group, t, units};
use crate::limits::LimitState;
use crate::palette::{channel_on, phase_on, rgb};
use crate::pdf::{Pdf, Side, HEIGHT, WIDTH};
use crate::plot::{axis_text, flat, limits, order_step, phi_text, points, range, BarScale, HarmonicData, SpectrumPlot};
use crate::power::{slice, PowerResult, Trace};
use crate::quad::{curve, ThreePhaseResult, PHASES};
use crate::wave::Result;
use egui::{pos2, vec2, Color32, Pos2, Rect};
use std::path::Path;
use std::sync::Arc;

/// Waveforms of one record; from and count are samples.
#[derive(Clone)]
pub enum Plot {
    Wave { title: String, result: Arc<PowerResult>, from: f64, count: f64, active: bool, apparent: bool, /// Chosen full scales, 0 follows the signal.
        tops: [f64; 4] },
    Phases { title: String, result: Arc<ThreePhaseResult>, from: f64, count: f64, tops: [f64; 4] },
    /// Two records side by side as the scope showed them.
    Pair([(String, Arc<PowerResult>); 2]),
}
pub struct Harmonics { pub data: HarmonicData, pub log: bool, pub title: String, pub notes: String, pub names: Vec<String>, pub tiles: Vec<String> }

pub struct Report {
    pub title: String,
    pub origin: Arc<PowerResult>,
    pub tile_names: Vec<String>,
    pub tiles: Vec<String>,
    pub heads: Vec<String>,
    pub widths: Vec<f32>,
    pub rows: Vec<Vec<String>>,
    pub notes: Vec<String>,
    pub extra: String,
    pub vector: bool,
    pub vectors: Option<Arc<ThreePhaseResult>>,
    pub plots: Vec<Plot>,
    pub harmonics: Option<Harmonics>,
    pub spectrum: Option<(String, SpectrumPlot)>,
}

// The light colours of the program, whatever theme is on: this is for paper.
const INK: Color32 = rgb(0x0F1B2A);
const MUTED: Color32 = rgb(0x3F4E63);
const GRID: Color32 = rgb(0xD3DBE5);
const PALE: Color32 = rgb(0xF3F5F9);
const ORANGE: Color32 = rgb(0x873B00);
const RED: Color32 = rgb(0xAD1C1C);
const GREEN: Color32 = rgb(0x085C3A);
const BLUE: Color32 = rgb(0x0B4FB0);
const DEMO: Color32 = rgb(0xFAE4CD);
const LEFT: f32 = 40.0;
const RIGHT: f32 = WIDTH - 40.0;
const FOOT: f32 = HEIGHT - 46.0;

fn area(l: f32, t: f32, r: f32, b: f32) -> Rect { Rect::from_min_max(pos2(l, t), pos2(r, b)) }
struct Curve { trace: Trace, low: f64, high: f64, full: f64, color: Color32, unit: &'static str, axis: Option<Side>, dashed: bool, width: f32 }
struct Sheet<'a> { pdf: Pdf, y: f32, r: &'a Report }

impl Report {
    pub fn new(title: &str, origin: Arc<PowerResult>) -> Report {
        Report { title: title.into(), origin, tile_names: vec![], tiles: vec![], heads: vec![], widths: vec![], rows: vec![], notes: vec![], extra: String::new(), vector: false, vectors: None, plots: vec![], harmonics: None, spectrum: None }
    }
    pub fn save(&self, file: &Path) -> Result<()> {
        let mut s = Sheet { pdf: Pdf::new(), y: 0.0, r: self };
        s.new_page();
        let o = &self.origin;
        let model = o.device.split("  ").next().unwrap_or_default().replace("DEMO", "");
        let start = s.y;
        let facts = [("Cihaz", o.device.clone()), ("Tarih", o.taken.format("%d.%m.%Y %H:%M:%S").to_string()), ("Mod", o.mode.clone()), ("Time/Div", units::format(o.time_div(), "s")), ("Örnekleme", units::format(1.0 / o.interval, "Sa/s")), ("Nokta", group(o.points as i64))];
        for (name, value) in facts {
            s.pdf.text(t(name), LEFT, s.y, 9.5, MUTED, false, Side::Left);
            s.pdf.text(&value, LEFT + 90.0, s.y, 9.5, INK, true, Side::Left);
            s.y += 17.0;
        }
        if self.vector || self.vectors.is_some() { s.arrows(area(RIGHT - 150.0, start - 6.0, RIGHT, start + 128.0)); s.y = s.y.max(start + 132.0); }
        s.y += 4.0;
        s.tile_row(&self.tile_names, &self.tiles);
        s.table();
        if !self.extra.is_empty() { s.paragraph(&self.extra, MUTED); }
        for note in &self.notes { s.paragraph(&format!("•  {note}"), ORANGE); }
        s.y += 4.0;
        for p in &self.plots {
            match p {
                Plot::Wave { title, result, from, count, active, apparent, tops } => { let high = if result.power_trace.is_some() { 290.0 } else { 200.0 }; s.need(high + 24.0); s.heading(title); let r = area(LEFT, s.y, RIGHT, s.y + high); s.wave(result, (*from, *count), (*active, *apparent), tops, r); s.y += high + 10.0; }
                Plot::Phases { title, result, from, count, tops } => { s.need(314.0); s.heading(title); let r = area(LEFT, s.y, RIGHT, s.y + 290.0); s.phases(result, (*from, *count), tops, r); s.y += 300.0; }
                Plot::Pair(two) => {
                    s.need(190.0);
                    let wide = (RIGHT - LEFT - 14.0) / 2.0;
                    for (k, (title, result)) in two.iter().enumerate() {
                        let x = LEFT + k as f32 * (wide + 14.0);
                        s.pdf.text(title, x, s.y, 11.0, INK, true, Side::Left);
                        let count = (result.points as f64).min(result.screen / result.interval);
                        let r = area(x, s.y + 18.0, x + wide, s.y + 178.0);
                        s.wave(result, ((result.points as f64 - count) / 2.0, count), (true, true), &[0.0; 4], r);
                    }
                    s.y += 190.0;
                }
            }
        }
        if let Some((title, p)) = &self.spectrum { s.need(270.0); s.y += 10.0; s.heading(title); s.y += 14.0; let r = area(LEFT + 38.0, s.y, RIGHT - 10.0, s.y + 200.0); s.lines(p, r); s.y += 224.0; }
        if let Some(h) = &self.harmonics { s.harmonic_pages(h); }
        let count = s.pdf.count();
        for k in 0..count {
            s.pdf.select(k);
            s.pdf.line(LEFT, FOOT + 8.0, RIGHT, FOOT + 8.0, GRID, 0.7);
            let model = model.trim();
            s.pdf.text(&format!("Rigol {model}{}Power Analyzer V{}", if model.is_empty() { "" } else { " " }, env!("CARGO_PKG_VERSION")), LEFT, FOOT + 13.0, 8.0, MUTED, false, Side::Left);
            s.pdf.text(&format!("{} {} / {count}", t("Sayfa"), k + 1), RIGHT, FOOT + 13.0, 8.0, MUTED, false, Side::Right);
        }
        s.pdf.save(file, &self.title)
    }
}
impl Sheet<'_> {
    fn new_page(&mut self) {
        self.pdf.new_page();
        self.pdf.text(&self.r.title, LEFT, 34.0, 17.0, INK, true, Side::Left);
        if self.r.origin.demo { self.pdf.text(t("DEMO: gerçek ölçüm değildir"), RIGHT, 40.0, 11.0, RED, true, Side::Right); }
        self.pdf.line(LEFT, 62.0, RIGHT, 62.0, BLUE, 1.5);
        self.y = 76.0;
    }
    fn need(&mut self, height: f32) { if self.y + height > FOOT { self.new_page(); } }
    fn heading(&mut self, text: &str) { self.pdf.text(text, LEFT, self.y, 12.0, INK, true, Side::Left); self.y += 20.0; }
    fn paragraph(&mut self, text: &str, color: Color32) { for line in self.pdf.wrap(text, RIGHT - LEFT, 9.0) { self.need(14.0); self.pdf.text(&line, LEFT, self.y, 9.0, color, false, Side::Left); self.y += 13.0; } }
    fn tile_row(&mut self, names: &[String], values: &[String]) {
        let wide = (RIGHT - LEFT) / 4.0;
        for (k, (name, value)) in names.iter().zip(values).enumerate() {
            if k % 4 == 0 { self.need(42.0); self.pdf.fill(area(LEFT, self.y, RIGHT, self.y + 36.0), PALE); }
            let x = LEFT + 8.0 + (k % 4) as f32 * wide;
            self.pdf.text(t(name), x, self.y + 4.0, 8.0, MUTED, false, Side::Left);
            let color = if value == t("KALDI") { RED } else if value == t("GEÇTİ") { GREEN } else { INK };
            self.pdf.text(value, x, self.y + 15.0, 12.5, color, true, Side::Left);
            if k % 4 == 3 || k + 1 == names.len() { self.y += 40.0; }
        }
        self.y += 4.0;
    }
    fn table(&mut self) {
        let r = self.r;
        if r.heads.is_empty() { return; }
        let unit = (RIGHT - LEFT) / r.widths.iter().sum::<f32>();
        self.need(20.0 + 16.0 * r.rows.len() as f32);
        let row = |s: &mut Self, cells: &[String], size: f32, color: Color32, strong: bool| { let mut x = LEFT + 8.0; for (c, cell) in cells.iter().enumerate() { s.pdf.text(cell, x, s.y, size, color, strong && c == 0, Side::Left); x += r.widths[c] * unit; } };
        row(self, &r.heads.iter().map(|h| t(h).to_string()).collect::<Vec<_>>(), 8.5, MUTED, false);
        self.y += 14.0;
        self.pdf.line(LEFT, self.y, RIGHT, self.y, GRID, 0.7);
        self.y += 3.0;
        for cells in &r.rows { row(self, cells, 9.5, INK, true); self.y += 16.0; }
        self.y += 4.0;
    }

    // ----- drawings -----
    fn wave(&mut self, r: &PowerResult, (from, count): (f64, f64), (active, apparent): (bool, bool), tops: &[f64; 4], place: Rect) {
        let pair = r.voltage.is_some() && r.current.is_some();
        let inner = area(place.left() + 38.0, place.top() + 4.0, place.right() - if pair { 38.0 } else { 4.0 }, place.bottom() - 14.0);
        let columns = (inner.width() * 2.0) as usize;
        let cut = |f: &(dyn Fn(usize) -> f64 + Sync)| slice(f, r.points, from, count, columns, None);
        let (mut above, mut below) = (Vec::new(), Vec::new());
        let (mut two, mut lower_two) = (false, true);
        for (k, (s, whole, unit)) in [(&r.voltage, &r.voltage_trace, "V"), (&r.current, &r.current_trace, "A")].into_iter().enumerate() {
            let (Some(s), Some(whole)) = (s, whole) else { continue };
            let (low, high) = limits(whole);
            two |= low < -0.03 * high;
            let w = &s.wave;
            above.push(Curve { trace: cut(&|k| w.at(k)), low, high, full: tops[k], color: channel_on(w.channel, false), unit, axis: Some(if k == 0 || !pair { Side::Left } else { Side::Right }), dashed: false, width: 0.9 });
        }
        if let (Some(v), Some(i), Some(p), Some(q)) = (&r.voltage, &r.current, &r.power_trace, &r.apparent_trace) {
            let (mut low, mut high) = (0.0f64, 0.0f64);
            for x in [p, q].into_iter().zip([active, apparent]).filter(|x| x.1).map(|x| limits(x.0)) { low = low.min(x.0); high = high.max(x.1); }
            lower_two = low < -0.03 * high;
            if active {
                below.push(Curve { trace: cut(&|k| v.wave.at(k) * i.wave.at(k)), low, high, full: tops[2], color: ORANGE, unit: "W", axis: Some(Side::Left), dashed: false, width: 0.9 });
                below.push(Curve { trace: flat(r.p), low, high, full: tops[2], color: INK, unit: "W", axis: None, dashed: true, width: 0.7 });
            }
            if apparent {
                let y: Vec<f32> = (0..columns).map(|c| crate::plot::apparent(r, from + count * (c as f64 + 0.5) / columns as f64) as f32).collect();
                below.push(Curve { trace: Trace { low: y.clone(), high: y, x: None }, low, high, full: tops[3], color: GREEN, unit: "VA", axis: Some(if active { Side::Right } else { Side::Left }), dashed: false, width: 1.3 });
            }
        }
        self.two_charts(r, inner, above, below, (two, lower_two), 0.6, (from, count), false);
    }
    fn phases(&mut self, r: &ThreePhaseResult, (from, count): (f64, f64), tops: &[f64; 4], place: Rect) {
        let inner = area(place.left() + 38.0, place.top() + 4.0, place.right() - 4.0, place.bottom() - 14.0);
        let w = r.waves();
        let mut all: Vec<Curve> = (0..6).map(|k| {
            let most = if k < 3 { r.top_v } else { r.top_i };
            Curve { trace: slice(&|n| curve(&w, k, n), r.first.points, from, count, (inner.width() * 2.0) as usize, Some(&r.blocks[k])), low: -most, high: most, full: tops[k / 3], color: phase_on(k % 3, false), unit: if k < 3 { "V" } else { "A" }, axis: (k % 3 == 0).then_some(Side::Left), dashed: false, width: 0.9 }
        }).collect();
        let below = all.split_off(3);
        self.two_charts(&r.first, inner, all, below, (true, true), 0.5, (from, count), true);
    }
    #[allow(clippy::too_many_arguments)]
    fn two_charts(&mut self, r: &PowerResult, inner: Rect, above: Vec<Curve>, below: Vec<Curve>, two: (bool, bool), part: f32, (from, count): (f64, f64), muted: bool) {
        let middle = if below.is_empty() { inner.bottom() + 5.0 } else { inner.top() + inner.height() * part };
        let n = r.divisions.round() as usize;
        self.chart(area(inner.left(), inner.top(), inner.right(), middle - 5.0), &above, two.0, n, muted);
        if !below.is_empty() { self.chart(area(inner.left(), middle + 5.0, inner.right(), inner.bottom()), &below, two.1, n, muted); }
        let y = inner.bottom() + 2.0;
        self.pdf.text(&if from < 0.5 { "0".into() } else { units::four(from * r.interval, "s") }, inner.left(), y, 7.0, MUTED, false, Side::Left);
        self.pdf.text(&units::four((from + count) * r.interval, "s"), inner.right(), y, 7.0, MUTED, false, Side::Right);
        self.pdf.text(&format!("{}/div", units::format(count * r.interval / r.divisions, "s")), inner.center().x, y, 7.0, MUTED, false, Side::Middle);
    }
    fn demo(&mut self, r: Rect) { if self.r.origin.demo { self.pdf.text("DEMO", r.center().x, r.center().y - 26.0, 44.0, DEMO, true, Side::Middle); } }
    fn chart(&mut self, r: Rect, curves: &[Curve], two_sided: bool, across: usize, muted: bool) {
        for k in 0..=across { let x = r.left() + r.width() * k as f32 / across as f32; self.pdf.line(x, r.top(), x, r.bottom(), GRID, 0.5); }
        for k in 0..=4 { let y = r.top() + r.height() * k as f32 / 4.0; self.pdf.line(r.left(), y, r.right(), y, GRID, 0.5); }
        self.demo(r);
        for c in curves {
            let (top, bottom) = range(two_sided, c.low, c.high, c.full);
            let at = |v: f64| r.bottom() - ((v - bottom) / (top - bottom)) as f32 * r.height();
            self.pdf.clip(r.expand(1.0));
            self.pdf.lines(&points(&c.trace, r, at), c.color, c.width, c.dashed);
            self.pdf.end_clip();
            if let Some(side) = c.axis {
                for v in [top, (top + bottom) / 2.0, bottom] {
                    let (x, align) = if side == Side::Left { (r.left() - 3.0, Side::Right) } else { (r.right() + 3.0, Side::Left) };
                    self.pdf.text(&axis_text(v, c.unit), x, (at(v) - 5.0).max(r.top() - 3.0).min(r.bottom() - 7.0), 7.0, if muted { MUTED } else { c.color }, false, align);
                }
            }
        }
    }
    fn arrow(&mut self, c: Pos2, length: f32, degrees: f64, color: Color32, name: &str, aside: f32) {
        if length < 9.0 { return; }
        let (sin, cos) = (degrees as f32).to_radians().sin_cos();
        let at = |along: f32, across: f32| pos2(c.x + along * cos - across * sin, c.y + along * sin + across * cos);
        self.pdf.lines(&[c, at(length - 6.0, 0.0)], color, 1.6, false);
        self.pdf.area(&[at(length, 0.0), at(length - 8.0, -3.2), at(length - 8.0, 3.2)], color);
        let label = at(if aside > 0.0 { length - 4.0 } else { length + 8.0 }, aside);
        self.pdf.text(name, label.x, label.y - 5.0, 7.5, color, true, Side::Middle);
    }
    fn arrows(&mut self, r: Rect) {
        let radius = r.height() / 2.0 - 20.0;
        let c = pos2(r.center().x, r.top() + radius + 10.0);
        self.pdf.circle(c, radius, GRID, 0.7);
        self.pdf.circle(c, radius / 2.0, GRID, 0.7);
        self.pdf.line(c.x - radius, c.y, c.x + radius, c.y, GRID, 0.7);
        self.pdf.line(c.x, c.y - radius, c.x, c.y + radius, GRID, 0.7);
        let mut angle = f64::NAN;
        let o = &self.r.origin;
        match &self.r.vectors {
            Some(x) if x.vectors => {
                let most = |all: &[crate::quad::Phasor; 3]| all.iter().map(|p| p.size()).fold(0.0, f64::max);
                let (v, i) = (most(&x.star), most(&x.current));
                angle = x.angle;
                for k in 0..3 {
                    let color = phase_on(k, false);
                    self.arrow(c, (radius as f64 * 0.95 * x.star[k].size() / v) as f32, -x.star[k].before(x.star[0]), color, &format!("V {}", PHASES[k]), 0.0);
                    self.arrow(c, (radius as f64 * 0.6 * x.current[k].size() / i) as f32, -x.current[k].before(x.star[0]), color, &format!("I {}", PHASES[k]), 0.0);
                }
            }
            None => if let (Some(v), Some(i), false) = (&o.voltage, &o.current, o.phi.is_nan()) {
                angle = o.phi;
                self.arrow(c, radius * 0.95, 0.0, channel_on(v.wave.channel, false), "V", 0.0);
                self.arrow(c, radius * 0.65, angle, channel_on(i.wave.channel, false), "I", 9.0); // beside its arrow, the voltage may lie on the same line
            },
            _ => {}
        }
        self.pdf.text(&if angle.is_nan() { "φ = —".into() } else { phi_text(angle) }, c.x, r.bottom() - 14.0, 9.0, INK, true, Side::Middle);
    }

    fn lines(&mut self, p: &SpectrumPlot, r: Rect) {
        self.pdf.text(p.unit, r.left() - 3.0, r.top() - 14.0, 7.0, p.paper, true, Side::Right);
        for (v, s) in &p.up { let at = p.y(*v, r); self.pdf.line(r.left(), at, r.right(), at, GRID, 0.5); self.pdf.text(s, r.left() - 3.0, at - 5.0, 7.0, MUTED, false, Side::Right); }
        for (f, s) in &p.across { let at = p.x(*f, r); self.pdf.line(at, r.top(), at, r.bottom(), GRID, 0.5); self.pdf.text(s, at, r.bottom() + 3.0, 7.0, MUTED, false, Side::Middle); }
        self.demo(r);
        self.pdf.clip(r.expand(1.0));
        self.pdf.lines(&p.curve(r), p.paper, 0.8, false);
        let place = |all: &[(f64, f64)]| all.iter().map(|d| p.at(d.0, d.1, r)).collect::<Vec<_>>();
        for o in &p.over { self.pdf.lines(&place(o), rgb(0xF0A5A5), 3.0, false); }
        for l in &p.lines { self.pdf.lines(&place(&l.points), l.paper, l.width * 0.6, false); }
        for l in &p.lines { if let (Some(name), Some(end)) = (&l.name, l.points.last()) { if end.0 <= p.to * 1.001 { self.pdf.text(name, r.right() - 3.0, p.y(end.1, r) - 11.0, 7.0, l.paper, true, Side::Right); } } }
        self.pdf.end_clip();
        let mut used: Vec<Rect> = Vec::new();
        for m in &p.marks {
            let wide = self.pdf.measure(&m.text, 7.0, false);
            let high = p.y(m.level, r).clamp(r.top(), r.bottom());
            let place = Rect::from_min_size(pos2(p.x(m.frequency, r) - wide / 2.0, high - 10.0), vec2(wide, 8.0));
            if place.left() < r.left() || place.right() > r.right() + 10.0 || used.iter().any(|o| o.intersects(place)) { continue; }
            used.push(place.expand2(vec2(2.0, 0.0)));
            self.pdf.text(&m.text, place.center().x, place.top(), 7.0, if m.failed { RED } else { ORANGE }, false, Side::Middle);
        }
    }

    // ----- harmonics -----
    fn harmonic_pages(&mut self, h: &Harmonics) {
        let d = &h.data;
        self.new_page();
        self.heading(&format!("{}   {}", t("Harmonikler"), h.title));
        self.tile_row(&h.names, &h.tiles);
        if !h.notes.is_empty() { self.paragraph(&h.notes, ORANGE); }
        self.y += 4.0;
        self.bars(d, h.log, area(LEFT + 38.0, self.y + 10.0, RIGHT, self.y + 160.0));
        self.y += 184.0;
        const ENDS: [f32; 7] = [22.0, 68.0, 112.0, 146.0, 184.0, 226.0, 252.0];
        let (block, row, count) = ((RIGHT - LEFT) / 2.0, 12.5, d.count());
        let mut done = 0;
        while done < count {
            self.need(80.0);
            let rows = (((FOOT - self.y - 18.0) / row) as usize).min((count - done).div_ceil(2));
            for b in 0..2 {
                let x = LEFT + b as f32 * block;
                if done + b * rows >= count { break; }
                for (c, head) in ["Sıra", "Frekans", "RMS", "%", "Açı", "Sınır", "Sonuç"].iter().enumerate() { self.pdf.text(t(head), x + ENDS[c], self.y, 7.5, MUTED, false, Side::Right); }
                self.pdf.line(x, self.y + 12.0, x + ENDS[6], self.y + 12.0, GRID, 0.7);
                for k in 0..rows.min(count - done - b * rows) {
                    let n = done + b * rows + k + 1;
                    let state = d.check.states[n - 1];
                    let failed = state == LimitState::Fail;
                    let y = self.y + 14.0 + k as f32 * row;
                    if k % 2 == 1 { self.pdf.fill(area(x, y, x + ENDS[6], y + row), PALE); }
                    for (c, cell) in d.row(n).iter().enumerate() { self.pdf.text(cell, x + ENDS[c], y + 1.0, 8.0, if failed { RED } else if c == 1 || c >= 4 { MUTED } else { INK }, c == 0 || failed, Side::Right); }
                    let (word, color) = match state { LimitState::None => continue, LimitState::Ignored => ("—", MUTED), LimitState::Fail => (t("KALDI"), RED), LimitState::Pass => (t("GEÇTİ"), GREEN) };
                    self.pdf.text(word, x + ENDS[6], y + 1.5, 6.5, color, true, Side::Right);
                }
            }
            done += 2 * rows;
            self.y += 18.0 + rows as f32 * row;
            if done < count { self.new_page(); }
        }
    }
    fn bars(&mut self, d: &HarmonicData, log: bool, r: Rect) {
        let s = BarScale::new(d, log);
        let at = |v: f64| r.bottom() - s.part(v) * r.height();
        for (v, text) in &s.ticks { self.pdf.line(r.left(), at(*v), r.right(), at(*v), GRID, 0.5); self.pdf.text(text, r.left() - 3.0, at(*v) - 5.0, 7.0, MUTED, false, Side::Right); }
        self.demo(r);
        let count = s.values.len();
        let wide = r.width() / count as f32;
        let bar = (wide * 0.62).clamp(0.8, 18.0);
        let step = order_step(wide, 14.0);
        let color = d.color(false);
        let pale = Color32::from_rgb((color.r() as u16 + 255).div_ceil(2) as u8, (color.g() as u16 + 255).div_ceil(2) as u8, (color.b() as u16 + 255).div_ceil(2) as u8);
        for (k, (&v, &limit)) in s.values.iter().zip(&s.limits).enumerate() {
            let x = r.left() + (k as f32 + 0.5) * wide;
            if r.bottom() - at(v) > 0.2 { self.pdf.fill(area(x - bar / 2.0, at(v), x + bar / 2.0, r.bottom()), if d.check.states[k] == LimitState::Fail { RED } else if k == 0 { pale } else { color }); }
            if !limit.is_nan() && limit <= s.top { self.pdf.line(x - wide * 0.4, at(limit), x + wide * 0.4, at(limit), ORANGE, 1.3); }
            if k == 0 || (k + 1) % step == 0 { self.pdf.text(&(k + 1).to_string(), x, r.bottom() + 3.0, 7.0, MUTED, false, Side::Middle); }
        }
        if s.values[0] > s.top { self.pdf.text(&format!("{}  ↑", d.text(d.signal().fundamental())), r.left() + wide / 2.0 - bar / 2.0, r.top() - 11.0, 7.5, color, true, Side::Left); }
    }
}
