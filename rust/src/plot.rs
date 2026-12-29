//! What screen and report draw in the same way: scales, curves, harmonics, and the warnings about a result.

use crate::emission::{limit_at, limit_line, signed, Emission, DETECTORS, NAMES};
use crate::fft::{frequency_text, level, unit_name, LevelUnit, Spectrum};
use crate::i18n::{fixed, short, t, tf, units};
use crate::limits::{angle, HarmonicCheck};
use crate::palette::{channel_on, rgb};
use crate::power::{slice, PowerResult, SignalResult, Trace};
use egui::{pos2, Color32, Pos2, Rect};
use std::sync::Arc;

/// Next larger round value, so that an axis does not change with every measurement.
pub fn nice(value: f64) -> f64 {
    if !(value > 0.0) { return 1.0; }
    let unit = 10f64.powf(value.log10().floor());
    [1.0, 1.5, 2.0, 2.5, 3.0, 4.0, 5.0, 6.0, 8.0].iter().map(|f| f * unit).find(|&x| x >= value * 0.9999).unwrap_or(10.0 * unit)
}
/// Neighbour of a full scale in 1-2-5 steps.
pub fn step(now: f64, larger: bool) -> f64 {
    let unit = 10f64.powf((now.log10() + 1e-9).floor());
    let all = [unit / 2.0, unit, 2.0 * unit, 5.0 * unit, 10.0 * unit];
    if larger { all.into_iter().find(|&x| x > now * 1.001) } else { all.into_iter().rev().find(|&x| x < now * 0.999) }.unwrap_or(now)
}
/// Places of the lines of an axis. Never more than anybody could draw, whatever the numbers are.
fn lines(from: f64, to: f64, each: f64) -> Vec<f64> {
    if !(each > 0.0 && each.is_finite() && from.is_finite() && to.is_finite()) { return vec![]; }
    let first = (from / each - 1e-9).ceil();
    (0..200).map(|k| (first + k as f64) * each).take_while(|&v| v <= to + each * 1e-6).map(|v| if v == 0.0 { 0.0 } else { v }).collect()
}
/// 1-2-5 step for the lines of an axis.
pub fn tick(least: f64) -> f64 { let size = 10f64.powf(least.log10().floor()); [1.0, 2.0, 5.0, 10.0].into_iter().find(|f| f * size >= least * 0.9999).unwrap_or(10.0) * size }
/// Upper and lower end of an axis. `full` is a chosen full scale or 0.
pub fn range(both: bool, low: f64, high: f64, full: f64) -> (f64, f64) {
    let top = if full > 0.0 { full } else { nice(high.max(-low)) };
    if !both && high <= 0.0 { (0.0, -top) } else { (top, if both { -top } else { 0.0 }) }
}
/// Three digits are enough beside an axis, a freely chosen scale would have many.
pub fn axis_text(value: f64, unit: &str) -> String {
    if value == 0.0 { return "0".into(); }
    let size = 10f64.powf(value.abs().log10().floor() - 2.0);
    units::format((value / size).round() * size, unit)
}
/// Lowest and highest value together with zero.
pub fn limits(t: &Trace) -> (f64, f64) { (t.lowest().min(0.0), t.highest().max(0.0)) }
/// Points of a curve; columns become a zigzag between their lowest and highest value.
pub fn points(t: &Trace, r: Rect, y: impl Fn(f64) -> f32) -> Vec<Pos2> {
    if let Some(x) = &t.x { return x.iter().zip(&t.low).map(|(&x, &v)| pos2(r.left() + x * r.width(), y(v as f64))).collect(); }
    let n = t.low.len();
    let mut all = Vec::with_capacity(2 * n);
    for k in 0..n {
        let x = r.left() + (k as f32 + 0.5) / n as f32 * r.width();
        let (a, b) = (y(t.low[k] as f64), y(t.high[k] as f64));
        let (a, b) = if k % 2 == 0 { (a, b) } else { (b, a) };
        all.push(pos2(x, a));
        if (a - b).abs() > 0.01 { all.push(pos2(x, b)); }
    }
    all
}
pub fn flat(value: f64) -> Trace { let y = vec![value as f32; 2]; Trace { low: y.clone(), high: y, x: Some(vec![0.0, 1.0]) } }
/// The apparent power at a sample; it is kept in columns only.
pub fn apparent(r: &PowerResult, sample: f64) -> f64 {
    let Some(all) = &r.apparent_trace else { return f64::NAN };
    let n = all.low.len();
    let at = (sample * n as f64 / r.points as f64 - 0.5).clamp(0.0, (n - 1) as f64);
    let k = (at as usize).min(n - 1);
    let next = (k + 1).min(n - 1);
    all.low[k] as f64 + (all.low[next] - all.low[k]) as f64 * (at - k as f64)
}
pub fn percent(v: f64, decimals: usize) -> String { if v.is_nan() { "—".into() } else { format!("% {}", fixed(v, decimals)) } }
pub fn number(v: f64, decimals: usize) -> String { if v.is_nan() { "—".into() } else { fixed(v, decimals) } }
pub fn phi_text(phi: f64) -> String { format!("φ = {}°{}", fixed(phi, 1), if phi.abs() < 1.0 { String::new() } else { format!("  ·  {}", t(if phi > 0.0 { "Endüktif" } else { "Kapasitif" })) }) }

/// Everything that makes the shown values doubtful, the most serious first.
pub fn warnings(r: &PowerResult, direction: bool) -> Vec<String> {
    let mut list = Vec::new();
    let signals: Vec<&SignalResult> = [&r.voltage, &r.current].into_iter().flatten().collect();
    let add = |key: &str, s: &SignalResult| tf(key, &[&s.wave.channel.to_string()]);
    for s in &signals { if s.clipped { list.push(add("CH{0} ekrandan taşıyor, değerler yanlış", s)); } }
    if let Some(v) = r.voltage.as_ref().filter(|v| v.wave.unit != "V") { list.push(add("CH{0} birimi V değil, skopta V yapın", v)); }
    if let Some(i) = r.current.as_ref().filter(|i| i.wave.unit != "A") { list.push(add("CH{0} birimi A değil, skopta A yapın", i)); }
    if direction && r.p < -0.02 * r.s { list.push(t("Güç negatif, akım probu ters olabilir").into()); }
    for s in &signals { if s.small && !s.clipped { list.push(add("CH{0} sinyali ekranda çok küçük", s)); } }
    if r.cycles == 1 { list.push(t("Ekranda tek periyot var, zaman tabanını büyütün").into()); }
    if r.alternating() && 1.0 / (r.frequency * r.interval) < 20.0 { list.push(t("Periyot başına nokta az, zaman tabanını küçültün").into()); }
    list
}

// ----- harmonics -----
/// What graph, table and report show of the harmonics.
#[derive(Clone)]
pub struct HarmonicData { pub result: Arc<PowerResult>, pub voltage: bool, pub check: Arc<HarmonicCheck>, pub percent: bool, pub orders: usize }
impl HarmonicData {
    /// None when the signal is missing or has no fundamental.
    pub fn new(result: Arc<PowerResult>, voltage: bool, check: Arc<HarmonicCheck>, percent: bool, orders: usize) -> Option<HarmonicData> {
        let ready = (if voltage { &result.voltage } else { &result.current }).as_ref().is_some_and(|s| s.alternating);
        ready.then_some(HarmonicData { result, voltage, check, percent, orders })
    }
    pub fn signal(&self) -> &SignalResult { (if self.voltage { &self.result.voltage } else { &self.result.current }).as_ref().unwrap() }
    pub fn count(&self) -> usize { self.orders.min(self.signal().harmonics.len()) }
    pub fn unit(&self) -> &'static str { if self.voltage { "V" } else { "A" } }
    pub fn color(&self, on_dark: bool) -> Color32 { channel_on(self.signal().wave.channel, on_dark) }
    pub fn shown(&self, rms: f64) -> f64 { if self.percent { rms / self.signal().fundamental() * 100.0 } else { rms } }
    pub fn text(&self, rms: f64) -> String { if rms.is_nan() { "—".into() } else if self.percent { percent(rms / self.signal().fundamental() * 100.0, 2) } else { units::four(rms, self.unit()) } }
    pub fn angle_text(&self, n: usize) -> String { let a = angle(&self.result, self.signal(), n); if a.is_nan() { "—".into() } else { format!("{}°", fixed(a, 1)) } }
    /// Order, frequency, rms, percent, angle and limit.
    pub fn row(&self, n: usize) -> [String; 6] {
        let s = self.signal();
        let rms = s.harmonics[n - 1];
        [n.to_string(), units::four(n as f64 * self.result.frequency, "Hz"), units::four(rms, self.unit()), fixed(rms / s.fundamental() * 100.0, 2), self.angle_text(n), self.text(self.check.limits[n - 1])]
    }
}
/// The axis of the bars. The fundamental is cut off so that the others stay readable.
pub struct BarScale { pub values: Vec<f64>, pub limits: Vec<f64>, pub ticks: Vec<(f64, String)>, pub floor: f64, pub top: f64, log: bool }
impl BarScale {
    pub fn new(d: &HarmonicData, log: bool) -> BarScale {
        let n = d.count();
        let values: Vec<f64> = d.signal().harmonics[..n].iter().map(|&x| d.shown(x)).collect();
        let limits: Vec<f64> = d.check.limits[..n].iter().map(|&x| d.shown(x)).collect();
        let mut most = values.iter().skip(1).copied().fold(0.0, f64::max);
        let limit = limits.iter().copied().filter(|x| !x.is_nan()).fold(0.0, f64::max);
        if limit < 4.0 * most { most = most.max(limit); } // far away limits would flatten the bars
        let mut floor = values[0] * 1e-3;
        let (top, mut at);
        if log {
            top = 10f64.powf((values[0].log10() - 1e-9).ceil());
            floor = 10f64.powf((floor.log10() + 1e-9).floor());
            at = Vec::new();
            let mut v = floor;
            while v <= top * 1.001 { at.push(v); v *= 10.0; }
        } else { top = nice((most * 1.02).max(floor)); at = (0..=4).map(|k| top * k as f64 / 4.0).collect(); }
        at.dedup();
        let ticks = at.into_iter().map(|v| (v, if v == 0.0 { "0".into() } else if d.percent { format!("% {}", short(v, 2)) } else { units::format(v, d.unit()) })).collect();
        BarScale { values, limits, ticks, floor, top, log }
    }
    /// Height of a value, 0 to 1.
    pub fn part(&self, v: f64) -> f32 { (if self.log { (v.max(self.floor) / self.floor).log10() / (self.top / self.floor).log10() } else { v / self.top }).clamp(0.0, 1.0) as f32 }
}
/// Every how many orders a number has room below its bar.
pub fn order_step(wide: f32, room: f32) -> usize { [1, 2, 5, 10].into_iter().find(|&n| n as f32 * wide >= room).unwrap_or(20) }

// ----- spectra -----
#[derive(Clone)]
pub struct Mark { pub frequency: f64, pub level: f64, pub text: String, pub selected: bool, pub failed: bool }
/// A further curve as frequency and level.
#[derive(Clone)]
pub struct PlotLine { pub points: Vec<(f64, f64)>, pub color: Color32, pub paper: Color32, pub width: f32, pub name: Option<String> }
/// What is seen of a spectrum, without a place or size.
#[derive(Clone, Default)]
pub struct SpectrumPlot {
    pub trace: Option<Arc<Trace>>, pub from: f64, pub to: f64, pub bottom: f64, pub top: f64,
    pub color: Color32, pub paper: Color32, pub unit: &'static str,
    /// Values with their labels.
    pub across: Vec<(f64, String)>, pub up: Vec<(f64, String)>,
    /// The first ones are the most important, for the case that not all have room.
    pub marks: Vec<Mark>,
    pub lines: Vec<PlotLine>,
    /// Parts of a curve above its limit, as frequency and level.
    pub over: Vec<Vec<(f64, f64)>>,
    pub log: bool,
}
impl SpectrumPlot {
    pub fn x(&self, f: f64, r: Rect) -> f32 { r.left() + (if self.log { (f / self.from).ln() / (self.to / self.from).ln() } else { (f - self.from) / (self.to - self.from) }) as f32 * r.width() }
    /// Far outside would be too much for the drawing.
    pub fn y(&self, level: f64, r: Rect) -> f32 { r.bottom() - ((level - self.bottom) / (self.top - self.bottom)).clamp(-1.0, 2.0) as f32 * r.height() }
    pub fn at(&self, f: f64, level: f64, r: Rect) -> Pos2 { pos2(self.x(f, r), self.y(level, r)) }
    pub fn curve(&self, r: Rect) -> Vec<Pos2> { self.trace.as_ref().map_or(vec![], |t| points(t, r, |v| self.y(v, r))) }
}
/// The visible part of a spectrum in the chosen unit.
pub fn cut(s: &Spectrum, unit: LevelUnit, from: f64, to: f64, columns: usize) -> Trace {
    let raw = slice(&|k| s.rms[k] as f64, s.rms.len(), from / s.step, (to - from) / s.step, columns, Some(&s.blocks));
    let levels = |x: &[f32]| -> Vec<f32> { x.iter().map(|&v| level(v as f64, unit, s.current()) as f32).collect() };
    Trace { low: levels(&raw.low), high: levels(&raw.high), x: raw.x }
}
/// "across" and "up" are about how many labels have room; `chosen` is the visited top with its place in the tour.
#[allow(clippy::too_many_arguments)]
pub fn spectrum_plot(s: &Spectrum, unit: LevelUnit, trace: Arc<Trace>, (from, to): (f64, f64), (top, bottom): (f64, f64), chosen: Option<(usize, usize)>, across: usize, up: usize) -> SpectrumPlot {
    let channel = s.wave.channel;
    let mut p = SpectrumPlot { trace: Some(trace), from, to, top, bottom, color: channel_on(channel, crate::palette::dark()), paper: channel_on(channel, false), unit: unit_name(unit, s.current()), ..Default::default() };
    let each = tick((to - from) / across.max(1) as f64);
    p.across = lines(from, to, each).into_iter().map(|v| (v, frequency_text(v, each))).collect();
    if unit == LevelUnit::Rms { p.up = (0..=4).map(|k| { let v = top * k as f64 / 4.0; (v, if k == 0 { "0".into() } else { units::format(v, if s.current() { "A" } else { "V" }) }) }).collect(); }
    else {
        let mut each = (top - bottom) / 8.0;
        for _ in 0..8 { if (top - bottom) / each > up as f64 + 0.01 { each *= 2.0; } }
        p.up = lines(bottom, top, each).into_iter().map(|v| (v, short(v, 1))).collect();
    }
    let line = chosen.map(|c| c.0);
    let mut seen: Vec<usize> = s.peaks.iter().copied().filter(|&k| k as f64 * s.step >= from && k as f64 * s.step <= to).collect();
    seen.sort_by(|&a, &b| (Some(b) == line).cmp(&(Some(a) == line)).then(s.rms[b].total_cmp(&s.rms[a])));
    p.marks = seen.into_iter().take(80).map(|k| {
        let text = frequency_text(s.fine(k), (s.step / 10.0).max(s.fine(k) * 1e-6));
        let text = match chosen { Some((c, n)) if c == k => format!("{}  {text}", tf("{0}. Tepe", &[&(n + 1).to_string()])), _ => text };
        Mark { frequency: k as f64 * s.step, level: level(s.rms[k] as f64, unit, s.current()), selected: Some(k) == line, failed: false, text }
    }).collect();
    p
}
/// Both detectors and their limits over a logarithmic frequency.
#[allow(clippy::too_many_arguments)]
pub fn emission_plot(e: Option<&Emission>, standard: usize, channel: usize, (from, to): (f64, f64), full: bool, (high, low): (f64, f64), at: Option<usize>, columns: usize, across: usize, up: usize) -> SpectrumPlot {
    let mut p = SpectrumPlot { log: true, from, to, top: high, bottom: low, unit: "dBµV", color: channel_on(channel, crate::palette::dark()), paper: channel_on(channel, false), ..Default::default() };
    let each = [1.0, 2.0, 5.0, 10.0, 20.0, 50.0].into_iter().find(|&x| x == 50.0 || (high - low) / x <= up as f64).unwrap_or(50.0);
    p.up = lines(low, high, each).into_iter().map(|v| (v, fixed(v, 0))).collect();
    let wide = (to / from).ln();
    let mut ticks: Vec<f64> = Vec::new();
    if to / from < 4.0 { ticks = lines(from, to, tick((to - from) / across.max(1) as f64)); }
    else {
        let digits: &[f64] = if (to / from).log10() * 3.0 <= across as f64 { &[1.0, 2.0, 5.0] } else { &[1.0] };
        for power in 3..8 { for d in digits { let f = d * 10f64.powi(power); if f >= from * 0.999999 && f <= to * 1.000001 { ticks.push(f); } } }
        // The ends of the range matter most, a neighbour without room gives way.
        if full { for end in [from, to] { ticks.retain(|t| (t / end).ln().abs() >= 0.062 * wide); ticks.push(end); } }
    }
    ticks.sort_by(f64::total_cmp);
    p.across = ticks.into_iter().map(|f| (f, frequency_text(f, f * 1e-3))).collect();
    let screen = [crate::palette::green(), crate::palette::blue()];
    let paper = [rgb(0x085C3A), rgb(0x0B4FB0)];
    if let Some(e) = e {
        let f = e.frequency();
        for d in [1, 0] {
            // The highest value of every column, so that no narrow line is lost.
            let mut line = PlotLine { points: vec![], color: screen[d], paper: paper[d], width: 1.1, name: None };
            let column = |k: usize| ((f[k] / from).ln() / wide * columns as f64).floor();
            let mut k = f.partition_point(|&x| x < from).saturating_sub(1);
            let first = k;
            let mut run = false;
            while k < f.len() && (k == first || f[k - 1] <= to) {
                let (c, mut best) = (column(k), k);
                k += 1;
                while k < f.len() && column(k) == c { if e.values[d][k] > e.values[d][best] { best = k; } k += 1; }
                let point = (f[best], e.values[d][best] as f64);
                line.points.push(point);
                if e.over[d][best] >= 0.0 { if !run { p.over.push(vec![]); } run = true; p.over.last_mut().unwrap().push(point); } else { run = false; }
            }
            p.lines.push(line);
        }
    }
    for d in 0..2 { p.lines.push(PlotLine { points: limit_line(standard, d), color: screen[d], paper: paper[d], width: 2.4, name: Some(format!("{} {}", NAMES[standard], DETECTORS[d])) }); }
    if let Some(e) = e {
        let mut all: Vec<usize> = e.points.iter().copied().filter(|&k| e.frequency()[k] >= from && e.frequency()[k] <= to).collect();
        all.sort_by(|&a, &b| (Some(b) == at).cmp(&(Some(a) == at)).then(e.score(b).total_cmp(&e.score(a))));
        p.marks = all.into_iter().map(|k| Mark { frequency: e.frequency()[k], level: e.values[0][k] as f64, failed: e.score(k) >= 0.0, selected: Some(k) == at, text: format!("{}  {} dB", e.frequency_text(k), signed(e.score(k))) }).collect();
    }
    p
}
/// Level at the right end of a limit, for its name.
pub fn limit_end(standard: usize, detector: usize, to: f64) -> f64 { limit_at(standard, detector, to * 0.999999) }
