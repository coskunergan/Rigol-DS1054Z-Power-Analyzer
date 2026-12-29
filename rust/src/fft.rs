//! Amplitude spectrum of one channel.

use crate::i18n::{decimal, fixed, short, units};
use crate::power::{Blocks, PowerResult};
use crate::wave::{Result, Stop, Wave};
use rayon::prelude::*;
use rustfft::{num_complex::Complex, FftPlanner};
use std::f64::consts::PI;
use std::sync::Arc;

pub const SMALLEST: usize = 1024;
pub const LARGEST: usize = 1 << 22;
/// Reference of dBm.
pub const OHMS: f64 = 50.0;
const MOST_SAMPLES: usize = 1 << 24; // for the average; keeps the longest records below about a second
pub const WINDOWS: [&str; 5] = ["Dikdörtgen", "Hann", "Hamming", "Blackman-Harris", "Flat Top"];
const TERMS: [&[f64]; 5] = [&[1.0], &[0.5, 0.5], &[0.54, 0.46], &[0.35875, 0.48829, 0.14128, 0.01168], &[0.21557895, 0.41663158, 0.277263158, 0.083578947, 0.006947368]];

/// Rms value per line, line k at k * step hertz. Line 0 is the direct part.
#[derive(Debug, Clone)]
pub struct Spectrum {
    pub result: Arc<PowerResult>,
    pub wave: Arc<Wave>,
    pub rms: Vec<f32>,
    pub blocks: Blocks,
    pub step: f64,
    pub size: usize,
    pub window: usize,
    pub averages: usize,
    /// Strongest line, and a level that nine tenths of the lines exceed; both for the scale.
    pub strongest: f64,
    pub floor: f64,
    /// Lines that stand clearly above the noise around them, by frequency; and the strongest of them, to be visited one after the other.
    pub peaks: Vec<usize>,
    pub tour: Vec<usize>,
}
impl Spectrum {
    pub fn top(&self) -> f64 { (self.rms.len() - 1) as f64 * self.step }
    pub fn current(&self) -> bool { self.wave.unit == "A" }
    /// Strongest line in a part of the spectrum without the direct part. A real top is preferred to the slope of one outside.
    pub fn peak(&self, from: f64, to: f64) -> Option<usize> {
        let rms = &self.rms;
        let last = rms.len() - 1;
        let a = ((from / self.step - 1e-6).ceil().max(1.0)) as usize;
        let b = ((to / self.step + 1e-6).floor().max(0.0) as usize).min(last);
        let (mut best, mut any): (Option<usize>, Option<usize>) = (None, None);
        for k in a..=b {
            let x = rms[k];
            if any.is_none_or(|n| x > rms[n]) { any = Some(k); }
            if best.is_none_or(|n| x > rms[n]) && (k == 1 || x >= rms[k - 1]) && (k == last || x >= rms[k + 1]) { best = Some(k); }
        }
        best.or(any)
    }
    /// Frequency of a top, finer than the lines: the balance point of the power that the window spreads around it. Without a window the two highest lines tell it.
    pub fn fine(&self, k: usize) -> f64 {
        let rms = &self.rms;
        if k < 1 || k >= rms.len() - 1 { return k as f64 * self.step; }
        if self.window == 0 {
            let up = rms[k + 1] > rms[k - 1];
            let side = if up { rms[k + 1] } else { rms[k - 1] } as f64;
            return (k as f64 + if up { 1.0 } else { -1.0 } * side / (rms[k] as f64 + side).max(1e-30)) * self.step;
        }
        let reach = reach(self.window).min(k - 1).min(rms.len() - 1 - k) as isize;
        let (mut sum, mut turn) = (0.0, 0.0);
        for d in -reach..=reach { let p = (rms[(k as isize + d) as usize] as f64).powi(2); sum += p; turn += d as f64 * p; }
        (k as f64 + if sum > 0.0 { (turn / sum).clamp(-0.6, 0.6) } else { 0.0 }) * self.step
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LevelUnit { Rms, DbV, Dbm, DbuV }
pub const LEVEL_UNITS: [LevelUnit; 4] = [LevelUnit::Rms, LevelUnit::DbV, LevelUnit::Dbm, LevelUnit::DbuV];

/// Lines on each side that belong to a tone.
fn reach(window: usize) -> usize { TERMS[window].len() }
/// Points really used: a power of two that the record can fill. Zero asks for as many as possible.
pub fn size_for(samples: usize, wanted: usize) -> usize {
    let most = samples.min(LARGEST);
    let most = if most == 0 { 1 } else { 1usize << most.ilog2() };
    if wanted > 0 { wanted.min(most) } else { most }
}

/// Every line shows the rms value of a sine at that frequency, whatever the window. When the record is longer than the
/// FFT, pieces that overlap by half are averaged as power: the noise becomes steady and nothing of the record is ignored.
pub fn calculate(result: &Arc<PowerResult>, w: &Arc<Wave>, wanted: usize, window: usize, stop: &Stop) -> Result<Option<Spectrum>> {
    let n = w.len();
    let size = size_for(n, wanted);
    if size < 16 { return Ok(None); }
    let half = size / 2;
    let pieces = ((n - size) / half + 1).min((MOST_SAMPLES / size).max(1));
    let mean = w.codes.iter().map(|&c| c as u64).sum::<u64>() as f64 / n as f64; // taken out first, otherwise the window spreads it over its neighbours
    let terms = TERMS[window];
    let weight: Vec<f64> = (0..size).into_par_iter().map(|k| {
        let mut sign = -1.0;
        let mut x = terms[0];
        for (t, term) in terms.iter().enumerate().skip(1) { x += sign * term * (2.0 * PI * ((k * t) % size) as f64 / size as f64).cos(); sign = -sign; }
        x
    }).collect();
    let gain: f64 = weight.iter().sum();
    let plan = FftPlanner::new().plan_fft_forward(size);
    // Two real pieces go through one complex FFT, one of them as the imaginary part; the sum of their powers comes out directly.
    let from = |piece: usize| if pieces == 1 { 0 } else { piece * (n - size) / (pieces - 1) };
    let pairs = pieces.div_ceil(2);
    let workers = if size > 1 << 19 { 2 } else { rayon::current_num_threads() }.min(pairs).max(1); // long ones need much memory
    let parts: Vec<Result<Vec<f64>>> = (0..workers).into_par_iter().map(|worker| {
        let mut data = vec![Complex::new(0.0, 0.0); size];
        let mut scratch = vec![Complex::new(0.0, 0.0); plan.get_inplace_scratch_len()];
        let mut add = vec![0.0; half + 1];
        for pair in (worker..pairs).step_by(workers) {
            stop.check()?;
            let a = from(2 * pair);
            let b = (2 * pair + 1 < pieces).then(|| from(2 * pair + 1));
            for k in 0..size { data[k] = Complex::new((w.codes[a + k] as f64 - mean) * weight[k], b.map_or(0.0, |b| (w.codes[b + k] as f64 - mean) * weight[k])); }
            plan.process_with_scratch(&mut data, &mut scratch);
            for k in 0..=half { add[k] += (data[k].norm_sqr() + data[(size - k) & (size - 1)].norm_sqr()) / 2.0; }
        }
        Ok(add)
    }).collect();
    let mut power = vec![0.0; half + 1];
    for part in parts { for (p, x) in power.iter_mut().zip(part?) { *p += x; } }
    let scale = 1.0 / (pieces as f64 * gain * gain);
    let level = (mean - w.zero) * w.step;
    let mut rms: Vec<f32> = power.iter().enumerate().map(|(k, p)| ((p * scale * if k == 0 || k == half { 1.0 } else { 2.0 }).sqrt() * w.step) as f32).collect();
    let direct = rms[0] as f64;
    rms[0] = level.hypot(direct) as f32;
    let skip = (half / 8192).max(1);
    let mut some: Vec<f32> = (0..half / skip).map(|k| rms[1 + k * skip]).collect();
    some.sort_by(f32::total_cmp);
    let floor = some[some.len() / 10] as f64;
    let strongest = rms.iter().fold(0.0f32, |a, &b| a.max(b)) as f64;
    let (peaks, tour) = find_peaks(&rms, window, pieces, direct);
    let blocks = Blocks::new(&|k| rms[k] as f64, rms.len());
    Ok(Some(Spectrum { result: result.clone(), wave: w.clone(), blocks, step: 1.0 / (size as f64 * w.interval), size, window, averages: pieces, strongest, floor, peaks, tour, rms }))
}

// The level that three tenths of the lines stay below: tones do not move it, even when there are many.
fn low(rms: &[f32], from: usize, to: usize) -> f64 {
    let skip = ((to - from) / 1024).max(1);
    let mut some: Vec<f32> = rms[from..to].iter().step_by(skip).copied().collect();
    some.sort_by(f32::total_cmp);
    some[some.len() * 3 / 10] as f64
}
const MOST_PEAKS: usize = 2000;
const LONGEST_TOUR: usize = 50;
const TOUR_DEPTH: f64 = 1e-3; // 60 dB below the strongest

/// The noise is not the same everywhere, so every line is compared with its own neighbourhood: blocks that grow with the
/// frequency. The limit is the height that the noise itself does not reach among millions of lines; averages lower it.
fn find_peaks(rms: &[f32], window: usize, averages: usize, direct: f64) -> (Vec<usize>, Vec<usize>) {
    let n = rms.len();
    let reach = reach(window) + 1;
    let factor = 1.4 + 5.6 / (averages as f64).sqrt();
    let mut all: Vec<usize> = Vec::new();
    let mut from = 1;
    while from < n {
        let wide = (from / 2).max(16);
        let to = if n - from < 2 * wide { n } else { from + wide };
        let end = n.min(to.max(from + 128));
        let limit = factor * low(rms, from, to).max(low(rms, from, end)); // a few lines alone would be a poor sample of the noise
        for k in from..to {
            let x = rms[k];
            if !(x as f64 > limit) || k <= reach && (x as f64) < 2.0 * direct { continue; } // what is left of the direct part spreads as well
            let top = (1..=reach).all(|d| {
                let a = if k < d + 1 { 0.0 } else { rms[k - d] };
                let b = if k + d >= n { 0.0 } else { rms[k + d] };
                x > a && x >= b && (d < reach || x > 2.0 * a.max(b))
            });
            if top { all.push(k); }
        }
        from = to;
    }
    // A strong tone that wavers has a foot that falls with the distance; small tops on it are not tones of their own.
    const FOOT: usize = 20;
    const SLOPE: f64 = 10.0;
    let over = |other: usize, k: usize| rms[other] as f64 > SLOPE * other.abs_diff(k) as f64 * rms[k] as f64;
    let own = |i: usize| { let k = all[i]; !all[..i].iter().rev().take_while(|&&o| k - o <= FOOT).any(|&o| over(o, k)) && !all[i + 1..].iter().take_while(|&&o| o - k <= FOOT).any(|&o| over(o, k)) };
    let strongest = |mut list: Vec<usize>, most: usize| { list.sort_by(|&a, &b| rms[b].total_cmp(&rms[a])); list.truncate(most); list.sort(); list };
    let peaks = strongest((0..all.len()).filter(|&i| own(i)).map(|i| all[i]).collect(), MOST_PEAKS);
    let least = peaks.iter().map(|&k| rms[k]).fold(0.0f32, f32::max) as f64 * TOUR_DEPTH;
    let tour = strongest(peaks.iter().copied().filter(|&k| rms[k] as f64 >= least).collect(), LONGEST_TOUR);
    (peaks, tour)
}

// ----- levels and texts -----
/// dBV for a voltage, dBA for a current; dBm is the power that voltage or current would give in 50 ohms.
pub fn level(rms: f64, unit: LevelUnit, current: bool) -> f64 {
    let db = 20.0 * rms.max(1e-12).log10();
    match unit {
        LevelUnit::Rms => rms,
        LevelUnit::DbV => db,
        LevelUnit::DbuV => db + 120.0,
        LevelUnit::Dbm => db + 10.0 * (if current { OHMS } else { 1.0 / OHMS } * 1000.0).log10(),
    }
}
pub fn unit_name(unit: LevelUnit, current: bool) -> &'static str {
    match (unit, current) {
        (LevelUnit::Dbm, _) => "dBm",
        (LevelUnit::DbuV, true) => "dBµA",
        (LevelUnit::DbuV, false) => "dBµV",
        (LevelUnit::DbV, true) => "dBA",
        (LevelUnit::DbV, false) => "dBV",
        (LevelUnit::Rms, true) => "Arms",
        (LevelUnit::Rms, false) => "Vrms",
    }
}
pub fn level_text(rms: f64, unit: LevelUnit, current: bool) -> String {
    let name = unit_name(unit, current);
    if unit == LevelUnit::Rms { units::four(rms, name) } else { format!("{} {name}", fixed(level(rms, unit, current), 2)) }
}
fn digits(step: f64) -> usize { (-step.log10() - 1e-9).ceil().clamp(0.0, 9.0) as usize }
fn rounded(x: f64, digits: usize) -> f64 { let f = 10f64.powi(digits as i32); (x * f).round() / f }
/// A frequency with as many digits as a given step needs, so that a small span far up stays readable.
pub fn frequency_text(hertz: f64, step: f64) -> String {
    let size = hertz.abs().max(step);
    if !(size > 0.0) { return "0 Hz".into(); }
    let p = (((size * 1.0000001).log10() / 3.0).floor() as i32).clamp(-1, 3);
    let unit = 1000f64.powi(p);
    let digits = digits(step / unit);
    let shown = rounded(hertz / unit, digits);
    if shown == 0.0 { return "0 Hz".into(); }
    if shown.abs() >= 1000.0 && p < 3 { return frequency_text(shown * unit, step); } // 999,999 has become 1000
    format!("{} {}Hz", short(shown, digits), ["m", "", "k", "M", "G"][(p + 1) as usize])
}
/// Only the number, for a field that has its unit beside it.
pub fn number_text(hertz: f64, step: f64, unit: f64) -> String { let d = digits(step.max(1e-6) / unit); short(rounded(hertz / unit, d), d) }

/// Reads "50", "1,5k", "2.5 MHz". Between groups of three digits without a prefix a foreign decimal sign is a thousands sign: 500.000 is half a million in Turkish.
pub fn try_frequency(text: &str) -> Option<f64> {
    let mut s: String = text.chars().filter(|c| *c != ' ' && *c != '\u{a0}').collect();
    if s.len() >= 2 && s.is_char_boundary(s.len() - 2) && s[s.len() - 2..].eq_ignore_ascii_case("hz") { s.truncate(s.len() - 2); }
    let last = s.chars().last()?;
    let factor = match last { 'm' => 1e-3, 'k' | 'K' => 1e3, 'M' => 1e6, 'g' | 'G' => 1e9, _ => 0.0 };
    if factor > 0.0 { s.pop(); }
    let (comma, dot) = (s.rfind(','), s.rfind('.'));
    let point = if comma > dot { ',' } else { '.' };
    let other = if point == ',' { '.' } else { ',' };
    let parts: Vec<&str> = s.split(point).collect();
    let groups = parts.len() > 1 && (1..=3).contains(&parts[0].len()) && parts[1..].iter().all(|p| p.len() == 3);
    let number = if comma.is_some() && dot.is_some() {
        if parts.len() > 2 { return None; }
        s.replace(other, "")
    } else if parts.len() > 2 {
        if !groups { return None; }
        s.replace(point, "")
    } else if groups && factor == 0.0 && parts[0] != "0" && decimal() != point { s.replace(point, "") } else { s.clone() };
    let number = number.replace(',', ".");
    if number.is_empty() || !number.chars().all(|c| c.is_ascii_digit() || c == '.') { return None; }
    Some(number.parse::<f64>().ok()? * if factor > 0.0 { factor } else { 1.0 })
}
