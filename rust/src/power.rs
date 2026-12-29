//! All values come from the samples on the PC, over whole periods. The basic frequency is unknown and may be anything
//! from a fraction of a hertz to megahertz, so it is searched in the spectrum and then refined.

use crate::wave::{Error, Result, Wave};
use chrono::NaiveDateTime;
use rayon::prelude::*;
use rustfft::{num_complex::Complex, FftPlanner};
use std::f64::consts::PI;
use std::sync::Arc;

pub const HARMONIC_COUNT: usize = 100;
pub const THD_ORDERS: usize = 50;
pub const COLUMNS: usize = 2000;
const LONGEST_HARMONIC_WINDOW: f64 = 2_000_000.0;
const NAN: f64 = f64::NAN;

pub type Curve<'a> = &'a (dyn Fn(usize) -> f64 + Sync);

#[derive(Debug, Clone)]
pub struct SignalResult {
    pub wave: Arc<Wave>,
    pub rms: f64,
    pub mean: f64,
    pub max: f64,
    pub min: f64,
    pub thd: f64,
    /// Phase of the fundamental as a sine at the window start, radians.
    pub phase: f64,
    /// Rms values, and radians like phase; index 0 is the fundamental.
    pub harmonics: Vec<f64>,
    pub phases: Vec<f64>,
    pub alternating: bool,
    pub clipped: bool,
    pub small: bool,
}
impl SignalResult {
    pub fn peak(&self) -> f64 { self.max.abs().max(self.min.abs()) }
    pub fn crest(&self) -> f64 { if self.rms > 0.0 { self.peak() / self.rms } else { NAN } }
    pub fn fundamental(&self) -> f64 { self.harmonics.first().copied().unwrap_or(NAN) }
}

/// Lowest and highest value per column, ready to be drawn. With x (0 to 1) these are single points instead of columns.
#[derive(Debug, Clone, Default)]
pub struct Trace { pub low: Vec<f32>, pub high: Vec<f32>, pub x: Option<Vec<f32>> }
impl Trace {
    pub fn lowest(&self) -> f64 { self.low.iter().fold(f32::MAX, |a, &b| a.min(b)) as f64 }
    pub fn highest(&self) -> f64 { self.high.iter().fold(f32::MIN, |a, &b| a.max(b)) as f64 }
}

/// Lowest and highest value of every 256 samples. They make drawing long records fast.
#[derive(Debug, Clone, Default)]
pub struct Blocks { pub low: Vec<f32>, pub high: Vec<f32> }
impl Blocks {
    pub const SIZE: usize = 256;
    pub fn new(value: Curve, total: usize) -> Blocks {
        let pairs: Vec<(f32, f32)> = (0..total / Self::SIZE).into_par_iter().with_min_len(64).map(|b| {
            let (mut low, mut high) = (f64::MAX, f64::MIN);
            for k in b * Self::SIZE..(b + 1) * Self::SIZE { let x = value(k); if x < low { low = x } if x > high { high = x } }
            (low as f32, high as f32)
        }).collect();
        let (low, high) = pairs.into_iter().unzip();
        Blocks { low, high }
    }
}

#[derive(Debug, Clone)]
pub struct PowerResult {
    pub voltage: Option<SignalResult>,
    pub current: Option<SignalResult>,
    pub frequency: f64,
    pub interval: f64,
    pub p: f64,
    pub s: f64,
    pub q: f64,
    pub pf: f64,
    /// Degrees, positive when the current lags.
    pub phi: f64,
    pub cycles: usize,
    pub points: usize,
    /// The values belong to `count` samples from `first` on: whole periods.
    pub first: usize,
    pub count: usize,
    /// Seconds on the screen of the scope, and its divisions.
    pub screen: f64,
    pub divisions: f64,
    pub mode: String,
    pub taken: NaiveDateTime,
    pub device: String,
    pub demo: bool,
    /// Read from a file.
    pub opened: bool,
    pub voltage_trace: Option<Trace>,
    pub current_trace: Option<Trace>,
    pub power_trace: Option<Trace>,
    pub apparent_trace: Option<Trace>,
    pub voltage_blocks: Option<Blocks>,
    pub current_blocks: Option<Blocks>,
    pub power_blocks: Option<Blocks>,
}
impl PowerResult {
    pub fn empty(any: &Wave) -> PowerResult {
        let points = any.len();
        PowerResult {
            voltage: None, current: None, frequency: NAN, interval: any.interval, p: NAN, s: NAN, q: NAN, pf: NAN, phi: NAN, cycles: 0, points, first: 0, count: points,
            screen: if any.span > 0.0 { any.span } else { points as f64 * any.interval }, divisions: any.divisions(), mode: String::new(), taken: chrono::Local::now().naive_local(),
            device: String::new(), demo: false, opened: false, voltage_trace: None, current_trace: None, power_trace: None, apparent_trace: None, voltage_blocks: None, current_blocks: None, power_blocks: None,
        }
    }
    pub fn alternating(&self) -> bool { self.cycles > 0 }
    pub fn cos_phi(&self) -> f64 { (self.phi * PI / 180.0).cos() }
    pub fn time_div(&self) -> f64 { self.screen / self.divisions }
}

/// The whole periods used for the calculation, in samples. Period is 0 for direct current.
#[derive(Debug, Clone, Copy, Default)]
pub struct Window { pub start: f64, pub length: f64, pub period: f64, pub cycles: usize }

fn turn(x: f64) -> f64 { x.rem_euclid(1.0) }

/// The first channel with a basic wave gives the period.
pub fn find_window(waves: &[Option<&Wave>]) -> Window {
    let all: Vec<&Wave> = waves.iter().flatten().copied().collect();
    let total = all[0].len() as f64;
    let mut found = Window { length: total, ..Default::default() };
    let Some((reference, period)) = all.iter().find_map(|w| { let p = find_period(w); (p > 0.0).then_some((*w, p)) }) else { return found };
    // Begin at a rising zero crossing of the basic wave, so that the picture stands still.
    let (_, phase) = harmonic_rms(reference, 0.0, ((total / period + 1e-6).floor() * period).min(total), period, 1);
    found.start = turn(-phase / (2.0 * PI)) * period;
    if total - found.start < period { found.start = 0.0; }
    found.period = period;
    found.cycles = ((total - found.start) / period + 1e-6).floor() as usize;
    found.length = (found.cycles as f64 * period).min(total - found.start);
    found
}

/// Samples of a window: the first, how many, and the weight of the last one.
fn part(w: &Wave, start: f64, length: f64) -> (usize, usize, f64) {
    let a = start.ceil() as usize;
    let n = (length.ceil() as usize).min(w.len() - a);
    (a, n, 1.0 - (n as f64 - length.min(n as f64)))
}

/// Mean product of two channels over a window.
pub fn product(v: &Wave, i: &Wave, window: &Window) -> f64 {
    let (a, n, part) = part(v, window.start, window.length);
    let term = |k: usize| (v.codes[a + k] as f64 - v.zero) * (i.codes[a + k] as f64 - i.zero);
    let sum: f64 = (0..n - 1).map(term).sum::<f64>() + term(n - 1) * part;
    sum / (n as f64 - 1.0 + part) * v.step * i.step
}

pub fn analyze(v: Option<Arc<Wave>>, i: Option<Arc<Wave>>, shared: Option<Window>) -> Result<PowerResult> {
    let any = v.clone().or_else(|| i.clone()).ok_or_else(|| Error::Other("no signal".into()))?;
    if let (Some(v), Some(i)) = (&v, &i) { if v.len() != i.len() { return Err(Error::Other("records differ in length".into())); } }
    let window = shared.unwrap_or_else(|| find_window(&[v.as_deref(), i.as_deref()]));
    let mut r = PowerResult::empty(&any);
    r.cycles = window.cycles;
    if window.period > 0.0 { r.frequency = 1.0 / (window.period * any.interval); }
    let (a, b) = rayon::join(|| v.as_ref().map(|w| signal(w, &window)), || i.as_ref().map(|w| signal(w, &window)));
    r.voltage = a;
    r.current = b;
    if let (Some(sv), Some(si)) = (&r.voltage, &r.current) {
        r.p = product(&sv.wave, &si.wave, &window);
        r.s = sv.rms * si.rms;
        r.pf = if r.s > 0.0 { r.p / r.s } else { NAN };
        if sv.alternating && si.alternating {
            r.phi = (turn((sv.phase - si.phase) / (2.0 * PI) + 0.5) - 0.5) * 360.0;
            r.q = (r.s * r.s - r.p * r.p).max(0.0).sqrt() * if r.phi < -0.5 { -1.0 } else { 1.0 }; // around zero the sign would be noise
        }
    }
    let all = any.len();
    r.first = window.start.ceil() as usize;
    r.count = (window.length.ceil() as usize).min(all - r.first);
    let whole = |f: Curve| { let b = Blocks::new(f, all); (Some(slice(f, all, 0.0, all as f64, COLUMNS, Some(&b))), Some(b)) };
    if let Some(v) = &v { (r.voltage_trace, r.voltage_blocks) = whole(&|k| v.at(k)); }
    if let Some(i) = &i { (r.current_trace, r.current_blocks) = whole(&|k| i.at(k)); }
    if let (Some(v), Some(i)) = (&v, &i) {
        (r.power_trace, r.power_blocks) = whole(&|k| v.at(k) * i.at(k));
        r.apparent_trace = Some(apparent(v, i, window.period));
    }
    Ok(r)
}

fn signal(w: &Arc<Wave>, window: &Window) -> SignalResult {
    let (a, n, last) = part(w, window.start, window.length);
    let (mut sum, mut squares, mut low, mut high) = (0.0, 0.0, u16::MAX, 0u16);
    for k in 0..n {
        let code = w.codes[a + k];
        low = low.min(code);
        high = high.max(code);
        let (x, weight) = (code as f64 - w.zero, if k == n - 1 { last } else { 1.0 });
        sum += x * weight;
        squares += x * x * weight;
    }
    let total = n as f64 - 1.0 + last;
    let (from_low, from_high) = (low as f64 - w.zero, high as f64 - w.zero);
    let mut s = SignalResult {
        wave: w.clone(), rms: (squares / total).sqrt() * w.step, mean: sum / total * w.step, min: from_low * w.step, max: from_high * w.step, thd: NAN, phase: 0.0, harmonics: vec![], phases: vec![], alternating: false,
        clipped: low == 0 || high == w.top(), small: ((high - low) as f64) < w.per_div() && from_low.abs().max(from_high.abs()) < w.per_div(),
    };
    let period = window.period;
    if period <= 0.0 { return s; }
    let most = (HARMONIC_COUNT as f64).min((period / 2.0 - 1e-6).floor());
    if most < 1.0 { return s; }
    let length = if window.length > LONGEST_HARMONIC_WINDOW { (LONGEST_HARMONIC_WINDOW / period).floor().max(1.0) * period } else { window.length };
    (s.harmonics, s.phases) = (1..=most as usize).into_par_iter().map(|h| harmonic_rms(w, window.start, length, period, h)).unzip();
    // A channel without a basic wave (noise, plain direct current) has neither phase nor distortion.
    let alternating = (s.rms * s.rms - s.mean * s.mean).max(0.0).sqrt();
    let first = s.harmonics[0];
    s.phase = s.phases[0];
    s.alternating = first > 0.05 * alternating && first > 0.02 * s.mean.abs() && first > 0.004 * w.per_div() * w.step;
    if s.alternating { s.thd = s.harmonics.iter().take(THD_ORDERS).skip(1).map(|x| x * x).sum::<f64>().sqrt() / first * 100.0; }
    s
}

/// Rms value of one harmonic over a window of whole periods, and its phase as a sine at the window start.
fn harmonic_rms(w: &Wave, start: f64, length: f64, period: f64, order: usize) -> (f64, f64) {
    let (a, n, last) = part(w, start, length);
    let step = 2.0 * PI * order as f64 / period;
    let (turn_s, turn_c) = step.sin_cos();
    let (mut re, mut im) = (0.0, 0.0);
    for block in (0..n).step_by(4096) {
        let (mut s, mut c) = (step * (a as f64 - start + block as f64)).sin_cos(); // a fresh angle per block keeps rounding errors away
        for k in block..n.min(block + 4096) {
            let x = (w.codes[a + k] as f64 - w.zero) * if k == n - 1 { last } else { 1.0 };
            re += x * c;
            im += x * s;
            (c, s) = (c * turn_c - s * turn_s, s * turn_c + c * turn_s);
        }
    }
    ((2.0 * (re * re + im * im)).sqrt() / (n as f64 - 1.0 + last) * w.step, re.atan2(im))
}

/// Apparent power has no value for a single moment. The curve is Vrms x Irms of the whole periods around each moment,
/// so it stays level with a steady load and follows a changing one.
fn apparent(v: &Wave, i: &Wave, period: f64) -> Trace {
    let n = v.len();
    let width = if period > 0.0 { (((1000.0 / period).ceil().max(1.0) * period).round_ties_even() as usize).min(n) } else { n };
    let columns = COLUMNS.min(n);
    let square = |k: usize| { let (x, y) = (v.codes[k] as f64 - v.zero, i.codes[k] as f64 - i.zero); (x * x, y * y) };
    let (mut vv, mut ii, mut at) = (0.0, 0.0, None);
    let low: Vec<f32> = (0..columns).map(|c| {
        let from = (((c as f64 + 0.5) * n as f64 / columns as f64) as isize - (width / 2) as isize).clamp(0, (n - width) as isize) as usize;
        let mut now = at.unwrap_or_else(|| { for k in from..from + width { let (x, y) = square(k); vv += x; ii += y; } from });
        while now < from { let ((x, y), (x2, y2)) = (square(now), square(now + width)); vv += x2 - x; ii += y2 - y; now += 1; }
        at = Some(now);
        ((vv.max(0.0) / width as f64).sqrt() * v.step * (ii.max(0.0) / width as f64).sqrt() * i.step) as f32
    }).collect();
    Trace { high: low.clone(), low, x: None }
}

/// The part of a record from a sample on, as columns, or as points when there are fewer samples than columns. The blocks of the same curve only make it faster.
pub fn slice(value: Curve, total: usize, from: f64, count: f64, columns: usize, blocks: Option<&Blocks>) -> Trace {
    if count < columns as f64 {
        let a = from.floor().max(0.0) as usize;
        let b = ((from + count).ceil() as usize).min(total - 1).max(a);
        let low: Vec<f32> = (a..=b).map(|k| value(k) as f32).collect();
        return Trace { high: low.clone(), low, x: Some((a..=b).map(|k| ((k as f64 - from) / count) as f32).collect()) };
    }
    let (low, high) = (0..columns).into_par_iter().map(|c| {
        let edge = |c: usize| (from + count * c as f64 / columns as f64).floor().max(0.0) as usize;
        let a = edge(c).min(total - 1);
        let b = edge(c + 1).min(total).max(a + 1);
        let (mut low, mut high, mut k) = (f64::MAX, f64::MIN, a);
        while k < b {
            if let Some(blocks) = blocks {
                let n = k / Blocks::SIZE;
                if k % Blocks::SIZE == 0 && k + Blocks::SIZE <= b && n < blocks.low.len() { low = low.min(blocks.low[n] as f64); high = high.max(blocks.high[n] as f64); k += Blocks::SIZE; continue; }
            }
            let x = value(k);
            if x < low { low = x }
            if x > high { high = x }
            k += 1;
        }
        (low as f32, high as f32)
    }).unzip();
    Trace { low, high, x: None }
}

/// Forward transform in place.
pub fn fft(data: &mut [Complex<f64>]) { FftPlanner::new().plan_fft_forward(data.len()).process(data); }

/// Period of the basic wave in samples, or 0 for direct current, noise, or less than one whole period.
pub fn find_period(w: &Wave) -> f64 {
    let mut group = 1;
    while w.len() / group > 1 << 20 { group += 1; }
    let n = w.len() / group;
    if n < 16 { return 0.0; }
    let x: Vec<f64> = (0..n).into_par_iter().map(|k| w.codes[k * group..(k + 1) * group].iter().map(|&c| c as f64).sum::<f64>() / group as f64 - w.zero).collect();
    let size = n.next_power_of_two();
    let plain = x.iter().sum::<f64>() / n as f64;
    let window: Vec<f64> = (0..n).map(|k| 0.5 - 0.5 * (2.0 * PI * (k as f64 + 0.5) / n as f64).cos()).collect();
    let weight: f64 = window.iter().sum();
    let mean = window.iter().zip(&x).map(|(h, x)| h * x).sum::<f64>() / weight;
    let power = x.iter().map(|x| (x - plain).powi(2)).sum::<f64>() / n as f64;
    let mut data = vec![Complex::new(0.0, 0.0); size];
    for k in 0..n { data[k].re = window[k] * (x[k] - mean); }
    fft(&mut data);
    let level: Vec<f64> = data[..size / 2].iter().map(|z| z.norm() * 2.0 / weight).collect();
    let best = level[1..].iter().fold(0.0, |a: f64, &b| a.max(b)); // the direct part is gone, so even a single period has its own top
    // The lowest strong line is the basic wave. The strongest one can be the carrier of an inverter.
    let Some(peak) = (1..level.len() - 1).find(|&k| level[k] >= 0.25 * best && level[k] >= level[k - 1] && level[k] >= level[k + 1]) else { return 0.0 };
    let rms2 = level[peak] * level[peak] / 2.0; // compared with the whole alternating part, then with the direct part, then with one division
    if rms2 < 0.03 * power || rms2 < 0.01 * mean * mean || rms2.sqrt() < 0.004 * w.per_div() { return 0.0; }
    let log = |k: usize| (level[k] + 1e-12).ln();
    let (l, m, r) = (log(peak - 1), log(peak), log(peak + 1));
    let curve = l - 2.0 * m + r;
    let mut bins = peak as f64;
    if curve < 0.0 { bins += 0.5 * (l - r) / curve; }
    let mut cycles = bins * n as f64 / size as f64;
    if cycles < 40.0 { cycles = refine(&x, cycles); } // few periods: lines blur into each other
    if cycles < 0.999 { return 0.0; }
    let mut period = n as f64 * group as f64 / cycles;
    // The basic wave of the second half must continue that of the first; a drift between them shows the remaining error.
    if cycles >= 4.0 {
        for _ in 0..2 {
            let count = (w.len() as f64 / period / 2.0).floor();
            let half = count * period;
            let (a, b) = rayon::join(|| harmonic_rms(w, 0.0, half, period, 1).1, || harmonic_rms(w, half, half, period, 1).1);
            period /= 1.0 + (turn((b - a) / (2.0 * PI) + 0.5) - 0.5) / count;
        }
    }
    period
}

// Fits direct part, basic wave and harmonics to the record; the best frequency leaves the smallest rest. A plain sine
// comes first: with harmonics, a short record fits almost any frequency.
fn refine(x: &[f64], cycles: f64) -> f64 {
    let m = x.len().min(2048);
    let group = x.len() as f64 / m as f64;
    let y: Vec<f64> = (0..m).map(|k| {
        let a = (k as f64 * group) as usize;
        let b = (((k + 1) as f64 * group) as usize).max(a + 1).min(x.len());
        x[a..b].iter().sum::<f64>() / (b - a) as f64
    }).collect();
    let coarse = best(&y, (cycles - 0.8).max(0.6), cycles.max(1.2) + 0.8, 1);
    let reach = if coarse < 2.0 { 0.03 * coarse } else { 0.15 };
    let most = (m as f64 / coarse / 4.0) as usize;
    best(&y, coarse - reach, coarse + reach, most.min(if coarse < 1.9 { 1 } else { 7 }).max(1))
}
fn best(y: &[f64], low: f64, high: f64, harmonics: usize) -> f64 {
    const STEPS: usize = 40;
    let place = |k: usize| low + (high - low) * k as f64 / STEPS as f64;
    let rests: Vec<f64> = (0..=STEPS).into_par_iter().map(|k| rest(y, place(k), harmonics)).collect();
    let at = (0..=STEPS).fold(0, |a, k| if rests[k] < rests[a] { k } else { a });
    let (mut left, mut right) = (place(at.saturating_sub(1)), place((at + 1).min(STEPS)));
    let g = (5f64.sqrt() - 1.0) / 2.0;
    let (mut c, mut d) = (right - g * (right - left), left + g * (right - left));
    let (mut rc, mut rd) = (rest(y, c, harmonics), rest(y, d, harmonics));
    for _ in 0..100 {
        if !(right - left > 1e-6 * high) { break; }
        if rc < rd { right = d; d = c; rd = rc; c = right - g * (right - left); rc = rest(y, c, harmonics); }
        else { left = c; c = d; rc = rd; d = left + g * (right - left); rd = rest(y, d, harmonics); }
    }
    (left + right) / 2.0
}
fn rest(y: &[f64], cycles: f64, harmonics: usize) -> f64 {
    const MOST: usize = 15;
    let size = 2 * harmonics + 1;
    let mut a = [[0.0f64; MOST + 1]; MOST];
    let mut row = [0.0f64; MOST + 1];
    let step = 2.0 * PI * cycles / y.len() as f64;
    let mut total = 0.0;
    for (k, &value) in y.iter().enumerate() {
        let (s1, c1) = (step * (k as f64 + 0.5)).sin_cos();
        let (mut c, mut s) = (1.0, 0.0);
        row[0] = 1.0;
        for h in 0..harmonics { (c, s) = (c * c1 - s * s1, s * c1 + c * s1); row[1 + 2 * h] = c; row[2 + 2 * h] = s; }
        row[size] = value;
        total += value * value;
        for i in 0..size { for j in i..=size { a[i][j] += row[i] * row[j]; } }
    }
    for i in 0..size { a[i][i] *= 1.0 + 1e-9; for j in 0..i { a[i][j] = a[j][i]; } }
    let right: Vec<f64> = (0..size).map(|i| a[i][size]).collect();
    for i in 0..size { for j in i + 1..size { let f = a[j][i] / a[i][i]; for k in i..=size { a[j][k] -= f * a[i][k]; } } }
    let mut z = [0.0f64; MOST];
    for i in (0..size).rev() {
        let sum = a[i][size] - (i + 1..size).map(|j| a[i][j] * z[j]).sum::<f64>();
        z[i] = sum / a[i][i];
        total -= z[i] * right[i];
    }
    total
}
