//! What the quasi-peak and the average detector of an EMI receiver would show between 9 kHz and 30 MHz, computed from the
//! record. A line of the normal FFT must not be compared with a limit: its bandwidth differs from the one of CISPR 16,
//! which is 200 Hz below 150 kHz and 9 kHz above.

use crate::fft::frequency_text;
use crate::i18n::fixed;
use crate::wave::{Result, Stop, Wave};
use rayon::prelude::*;
use rustfft::{num_complex::Complex, FftPlanner};
use std::f64::consts::PI;
use std::sync::Arc;

pub const LOWEST: f64 = 9e3;
pub const MIDDLE: f64 = 150e3;
pub const HIGHEST: f64 = 30e6;
const LEVELS: usize = 864;
const MOST_FRAMES: usize = 60000; // a count of frames has to fit into 16 bits

#[derive(Debug, Clone, Default)]
pub struct Detected {
    /// Rms values as the receiver is calibrated: a steady sine gives the same with both detectors.
    pub quasi_peak: Vec<f32>,
    pub average: Vec<f32>,
    pub frequency: Vec<f64>,
    pub length: f64,
    pub with_low: bool,
    pub low_done: bool,
    pub high_done: bool,
}

struct Band { lowest: f64, highest: f64, width: f64, charge: f64, discharge: f64 }

impl Detected {
    pub fn calculate(w: &Wave, low: bool, stop: &Stop) -> Result<Detected> {
        let n = w.len();
        let rate = 1.0 / w.interval;
        let mean = if n == 0 { 0.0 } else { w.codes.iter().map(|&c| c as u64).sum::<u64>() as f64 / n as f64 };
        let mut found = Detected { length: n as f64 * w.interval, with_low: low, ..Default::default() };
        if low {
            let every = ((rate / 1.5e6) as usize).max(1);
            let slow = reduce(&w.codes, mean.round_ties_even() as i64, every);
            let lines = PI / rate;
            let loss = move |x: f64| if every == 1 { 1.0 } else { ((lines * x * every as f64).sin() / (every as f64 * (lines * x).sin())).powi(4) };
            receive(&|k| slow[k], slow.len(), rate / every as f64, w, &Band { lowest: LOWEST, highest: MIDDLE, width: 200.0, charge: 45e-3, discharge: 500e-3 }, &loss, &mut found, stop)?;
            found.low_done = found.frequency.last().is_some_and(|&f| f > MIDDLE - 500.0);
        }
        receive(&|k| w.codes[k] as f64 - mean, n, rate, w, &Band { lowest: MIDDLE, highest: HIGHEST, width: 9e3, charge: 1e-3, discharge: 160e-3 }, &|_| 1.0, &mut found, stop)?;
        found.high_done = found.frequency.last().is_some_and(|&f| f > HIGHEST - 5e3);
        Ok(found)
    }
}

// Fewer samples for the narrow filter: four running means one after the other. What would fold into the range is 77 dB
// down, and the loss inside the range is known and taken back. The sums may overflow, their differences are still right.
fn reduce(codes: &[u16], zero: i64, every: usize) -> Vec<f64> {
    let most = (codes.len() / every).saturating_sub(4);
    let mut slow = Vec::with_capacity(most);
    let gain = (every as f64).powi(4);
    let (mut a, mut b, mut c, mut d, mut pa, mut pb, mut pc, mut pd) = (0i64, 0i64, 0i64, 0i64, 0i64, 0i64, 0i64, 0i64);
    let mut done = 0;
    for piece in codes.chunks_exact(every) {
        for &code in piece { a = a.wrapping_add(code as i64 - zero); b = b.wrapping_add(a); c = c.wrapping_add(b); d = d.wrapping_add(c); }
        let x = d.wrapping_sub(pa); pa = d;
        let y = x.wrapping_sub(pb); pb = x;
        let z = y.wrapping_sub(pc); pc = y;
        let v = z.wrapping_sub(pd); pd = z;
        done += 1;
        if done > 4 && slow.len() < most { slow.push(v as f64 / gain); }
    }
    slow
}

// The first bits of a floating point number are a logarithmic scale already: sixteen steps for each doubling of the power, at most 0.26 dB.
fn level_of(power: f64) -> i64 { (power.to_bits() >> 48) as i64 }

#[allow(clippy::too_many_arguments)]
fn receive(value: &(dyn Fn(usize) -> f64 + Sync), n: usize, rate: f64, w: &Wave, band: &Band, loss: &dyn Fn(f64) -> f64, found: &mut Detected, stop: &Stop) -> Result<()> {
    let sigma = (2.0 * 2f64.ln()).sqrt() / (PI * band.width);
    if !(rate > 2.0 * band.lowest) || !rate.is_finite() { return Ok(()); }
    let mut size = 16;
    while (size as f64) < rate * 3.6 / band.width && size <= n { size *= 2; } // longer than the record is of no use
    let step = rate / size as f64;
    let first = (band.lowest / step).ceil() as usize;
    let lines = (size as i64 / 2 - 1).min((band.highest / step - 1e-9).floor() as i64) - first as i64 + 1;
    if n < size || lines < 2 { return Ok(()); }
    let lines = lines as usize;
    // A Gaussian window is the filter; the FFT is moved in steps shorter than the filter remembers, so that no burst is missed.
    let weight: Vec<f64> = (0..size).map(|k| { let t = (k as f64 - (size / 2) as f64) / rate / sigma; (-t * t / 2.0).exp() }).collect();
    let hop = ((0.6 * sigma * rate) as usize).max(1);
    let frames = ((n - size) / hop + 1).min(MOST_FRAMES);
    let workers = (rayon::current_num_threads().saturating_sub(1)).clamp(1, 4);
    let scale = 2f64.sqrt() / weight.iter().sum::<f64>() * w.step;
    let square = scale * scale;
    let lowest = level_of((65536.0 * w.step).powi(2)) - LEVELS as i64;
    let plan = FftPlanner::new().plan_fft_forward(size);
    let parts: Vec<Result<(Vec<f64>, Vec<u16>)>> = (0..workers).into_par_iter().map(|worker| {
        let mut data = vec![Complex::new(0.0, 0.0); size];
        let mut scratch = vec![Complex::new(0.0, 0.0); plan.get_inplace_scratch_len()];
        let mut sum = vec![0.0; lines];
        let mut count = vec![0u16; lines * LEVELS];
        let mut add = |power: f64, line: usize| { sum[line] += power.sqrt(); count[line * LEVELS + (level_of(power) - lowest).clamp(0, LEVELS as i64 - 1) as usize] += 1; };
        for frame in (2 * worker..frames).step_by(2 * workers) {
            stop.check()?;
            let two = frame + 1 < frames;
            let (a, b) = (frame * hop, (frame + 1) * hop);
            for k in 0..size { data[k] = Complex::new(value(a + k) * weight[k], if two { value(b + k) * weight[k] } else { 0.0 }); }
            plan.process_with_scratch(&mut data, &mut scratch); // two real pieces at once, taken apart again by their symmetry
            for line in 0..lines {
                let (p, q) = (data[first + line], data[size - first - line]);
                let (x, y) = ((p.re + q.re) / 2.0, (p.im - q.im) / 2.0);
                add((x * x + y * y) * square, line);
                if two { let (x, y) = ((p.im + q.im) / 2.0, (q.re - p.re) / 2.0); add((x * x + y * y) * square, line); }
            }
        }
        Ok((sum, count))
    }).collect();
    let mut sums = vec![0.0; lines];
    let mut counts = vec![0u16; lines * LEVELS];
    for part in parts { let (s, c) = part?; for (x, y) in sums.iter_mut().zip(s) { *x += y; } for (x, y) in counts.iter_mut().zip(c) { *x += y; } }
    // The record is taken as repeating. The detector rests where it gains as much above its value as it loses all the time.
    let steps: Vec<f64> = (0..LEVELS).map(|k| f64::from_bits((((k as i64 + lowest).max(0) as u64) << 48) | 1 << 47).sqrt()).collect();
    let frames = frames as f64;
    for line in 0..lines {
        let (mut value, mut sum, mut part) = (0.0, 0.0, 0.0);
        let hertz = (first + line) as f64 * step;
        let back = 1.0 / loss(hertz);
        for k in (0..LEVELS).rev() {
            if steps[k] <= value { break; }
            let c = counts[line * LEVELS + k] as f64;
            if c == 0.0 { continue; }
            sum += c * steps[k] / frames;
            part += c / frames;
            value = sum / band.charge / (part / band.charge + 1.0 / band.discharge);
        }
        found.frequency.push(hertz);
        found.quasi_peak.push((value * (1.0 + band.charge / band.discharge) * back) as f32);
        found.average.push((sums[line] / frames * back) as f32);
    }
    Ok(())
}

/// 0 is no standard.
pub const NAMES: [&str; 4] = ["Kapalı", "EN 55032 Class A", "EN 55032 Class B", "EN 55015 (9 kHz)"];
pub const DETECTORS: [&str; 2] = ["QP", "AV"];
const CORNERS: [f64; 6] = [9e3, 50e3, 150e3, 500e3, 5e6, 30e6];
/// One turn of a 50 Hz mains, in seconds with a little room for rounding. Many devices disturb only near the crest; a shorter record can miss that moment and would pass wrongly.
pub const SHORTEST_RECORD: f64 = 0.0199;

/// Limit in dBµV, or NaN where the standard has none; where two ranges meet the lower one counts.
pub fn limit_at(standard: usize, detector: usize, f: f64) -> f64 {
    if f < lowest(standard) || f > HIGHEST || detector == 1 && f < MIDDLE { return f64::NAN; }
    if f < 50e3 { return 110.0; }
    if f < 150e3 { return 90.0 - 10.0 * (f / 50e3).ln() / 3f64.ln(); }
    if standard == 1 { return if f < 500e3 { 79.0 } else { 73.0 } - if detector == 1 { 13.0 } else { 0.0 }; }
    (if f < 500e3 { 66.0 - 10.0 * (f / 150e3).ln() / (500f64 / 150.0).ln() } else if f <= 5e6 { 56.0 } else { 60.0 }) - if detector == 1 { 10.0 } else { 0.0 }
}
pub fn lowest(standard: usize) -> f64 { if standard == 3 { LOWEST } else { MIDDLE } }
/// The limit as a line; it is straight between its corners when the frequency axis is logarithmic.
pub fn limit_line(standard: usize, detector: usize) -> Vec<(f64, f64)> {
    CORNERS.windows(2).flat_map(|c| [c[0] * (1.0 + 1e-9), c[1] * (1.0 - 1e-9)]).map(|f| (f, limit_at(standard, detector, f))).filter(|x| !x.1.is_nan()).collect()
}
pub fn signed(decibels: f32) -> String {
    if decibels.is_nan() { return "—".into(); }
    let s = fixed(decibels as f64, 1);
    if decibels > 0.0 && s != "0.0" && s != "0,0" { format!("+{s}") } else { s }
}

/// Both detectors against the limits of a standard for the mains connection. Detector 0 is quasi-peak, 1 is average.
#[derive(Debug, Clone)]
pub struct Emission {
    pub standard: usize,
    pub source: Arc<Detected>,
    /// For each detector dBµV, and decibels above the limit (NaN without a limit).
    pub values: [Vec<f32>; 2],
    pub over: [Vec<f32>; 2],
    pub worst: [Option<usize>; 2],
    pub noisy: bool,
    /// The places closest to a limit or above it, the worst first.
    pub points: Vec<usize>,
}
impl Emission {
    pub fn new(source: Arc<Detected>, standard: usize) -> Emission {
        let decibels = |x: &[f32]| -> Vec<f32> { x.iter().map(|&v| (20.0 * ((v as f64).max(1e-12) / 1e-6).log10()) as f32).collect() };
        let values = [decibels(&source.quasi_peak), decibels(&source.average)];
        let excess = |d: usize| -> Vec<f32> { values[d].iter().zip(&source.frequency).map(|(&v, &f)| (v as f64 - limit_at(standard, d, f)) as f32).collect() };
        let over = [excess(0), excess(1)];
        let worst = [0, 1].map(|d: usize| (0..over[d].len()).filter(|&k| !over[d][k].is_nan()).fold(None, |a: Option<usize>, k| if a.is_none_or(|a| over[d][k] > over[d][a]) { Some(k) } else { a }));
        let mut all: Vec<f32> = over[0].iter().copied().filter(|x| !x.is_nan()).collect();
        all.sort_by(f32::total_cmp);
        let noisy = !all.is_empty() && all[all.len() * 3 / 10] > -6.0;
        let mut e = Emission { standard, source, values, over, worst, noisy, points: vec![] };
        let n = e.frequency().len();
        let score: Vec<f32> = (0..n).map(|k| e.score(k)).collect();
        let mut tops: Vec<usize> = (0..n).filter(|&k| score[k] > -20.0 && (k == 0 || score[k] >= score[k - 1]) && (k == n - 1 || score[k] > score[k + 1])).collect();
        tops.sort_by(|&a, &b| score[b].total_cmp(&score[a]));
        for k in tops {
            if e.points.iter().all(|&p| (e.frequency()[p] / e.frequency()[k]).ln().abs() > 0.08) { e.points.push(k); }
            if e.points.len() == 10 { break; }
        }
        e
    }
    pub fn frequency(&self) -> &[f64] { &self.source.frequency }
    /// The larger excess of both detectors.
    pub fn score(&self, k: usize) -> f32 {
        let (q, a) = (self.over[0][k], self.over[1][k]);
        match (q.is_nan(), a.is_nan()) { (true, true) => f32::NEG_INFINITY, (true, false) => a, (false, true) => q, _ => q.max(a) }
    }
    pub fn ready(&self) -> bool { self.worst[0].is_some() }
    pub fn failed(&self, d: usize) -> bool { self.worst[d].is_some_and(|k| self.over[d][k] >= 0.0) }
    /// The record is long enough and the whole range of the limit was seen.
    pub fn complete(&self, d: usize) -> bool { self.source.length >= SHORTEST_RECORD && self.source.high_done && (d == 1 || self.standard != 3 || self.source.low_done) }
    /// Key of the text for the result.
    pub fn result(&self, d: usize) -> &'static str { if self.worst[d].is_none() { "—" } else if self.failed(d) { "KALDI" } else if self.complete(d) { "GEÇTİ" } else { "EKSİK" } }
    pub fn frequency_text(&self, k: usize) -> String { let f = self.frequency()[k]; frequency_text(f, if f < 1e6 { 100.0 } else { 1e4 }) }
    /// Cells of one place: frequency, then level and excess for both detectors.
    pub fn row(&self, k: usize) -> Vec<String> {
        let mut row = vec![self.frequency_text(k)];
        for d in 0..2 { row.push(if self.over[d][k].is_nan() { "—".into() } else { fixed(self.values[d][k] as f64, 1) }); row.push(signed(self.over[d][k])); }
        row
    }
}
