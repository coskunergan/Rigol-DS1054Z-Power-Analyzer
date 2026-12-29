//! Four channels at once: efficiency, and three phases with two wattmeters.

use crate::power::{analyze, find_window, product, slice, Blocks, PowerResult, SignalResult, Trace, Window, COLUMNS, THD_ORDERS};
use crate::wave::{Result, Wave};
use std::f64::consts::PI;
use std::ops::{Add, Mul, Sub};
use std::sync::Arc;

const NAN: f64 = f64::NAN;

#[derive(Debug, Clone, Copy, Default)]
pub struct Phasor { pub re: f64, pub im: f64 }
impl Add for Phasor { type Output = Self; fn add(self, b: Self) -> Self { Phasor { re: self.re + b.re, im: self.im + b.im } } }
impl Sub for Phasor { type Output = Self; fn sub(self, b: Self) -> Self { Phasor { re: self.re - b.re, im: self.im - b.im } } }
impl Mul<f64> for Phasor { type Output = Self; fn mul(self, f: f64) -> Self { Phasor { re: self.re * f, im: self.im * f } } }
impl Phasor {
    /// One harmonic of a channel, order counted from 1, with its rms value as length.
    pub fn of(s: &SignalResult, order: usize) -> Phasor { let (a, r) = (s.phases[order - 1], s.harmonics[order - 1]); Phasor { re: r * a.cos(), im: r * a.sin() } }
    pub fn turn(self, degrees: f64) -> Phasor { let (s, c) = (degrees * PI / 180.0).sin_cos(); Phasor { re: self.re * c - self.im * s, im: self.re * s + self.im * c } }
    pub fn size(self) -> f64 { self.re.hypot(self.im) }
    /// Angle by which this one leads the other, -180 to 180 degrees.
    pub fn before(self, o: Phasor) -> f64 { (self.im * o.re - self.re * o.im).atan2(self.re * o.re + self.im * o.im) * 180.0 / PI }
}

/// Input and one output, recorded at the same moment.
#[derive(Debug, Clone)]
pub struct EfficiencyResult { pub input: PowerResult, pub output: PowerResult }
impl EfficiencyResult {
    pub fn analyze(w: &[Arc<Wave>]) -> Result<EfficiencyResult> {
        let mut a = find_window(&[Some(&w[0]), Some(&w[1])]);
        let mut b = find_window(&[Some(&w[2]), Some(&w[3])]);
        // The direct current side carries the ripple of the other one, so it is averaged over the same whole periods.
        let plain = |w: &Window| Window { start: w.start, length: w.length, ..Default::default() };
        if a.period > 0.0 && b.period <= 0.0 { b = plain(&a); } else if b.period > 0.0 && a.period <= 0.0 { a = plain(&b); }
        Ok(EfficiencyResult { input: analyze(Some(w[0].clone()), Some(w[1].clone()), Some(a))?, output: analyze(Some(w[2].clone()), Some(w[3].clone()), Some(b))? })
    }
}

/// Total of several outputs that were measured one after the other, each together with the input.
#[derive(Debug, Clone, Copy)]
pub struct EfficiencyTotal { pub input: f64, pub output: f64, pub loss: f64, pub percent: f64, pub drift: f64 }
impl EfficiencyTotal {
    pub fn new<'a>(outputs: impl Iterator<Item = &'a EfficiencyResult>) -> EfficiencyTotal {
        let all: Vec<(f64, f64)> = outputs.map(|o| (o.input.p, o.output.p)).collect();
        let mut t = EfficiencyTotal { input: NAN, output: NAN, loss: NAN, percent: NAN, drift: 0.0 };
        if all.is_empty() { return t; }
        t.input = all.iter().map(|x| x.0).sum::<f64>() / all.len() as f64;
        t.output = all.iter().map(|x| x.1).sum();
        t.loss = t.input - t.output;
        if t.input > 0.0 {
            t.percent = t.output / t.input * 100.0;
            let (low, high) = all.iter().fold((f64::MAX, f64::MIN), |(a, b), x| (a.min(x.0), b.max(x.0)));
            t.drift = (high - low) / t.input * 100.0;
        }
        t
    }
}

pub const LINES: [&str; 3] = ["RS", "ST", "TR"];
pub const PHASES: [&str; 3] = ["R", "S", "T"];

/// Three wires, two wattmeters: voltages R-T and S-T, currents R and S. The third voltage and current follow from
/// Kirchhoff's laws, so they are exact for any waveform and any load as long as no neutral carries current.
#[derive(Debug, Clone)]
pub struct ThreePhaseResult {
    pub first: PowerResult,
    pub second: PowerResult,
    pub v: [f64; 3],
    pub i: [f64; 3],
    pub thd_v: [f64; 3],
    pub thd_i: [f64; 3],
    pub phi: [f64; 3],
    pub p: f64,
    pub s: f64,
    pub q: f64,
    pub pf: f64,
    pub angle: f64,
    pub unbalance_v: f64,
    pub unbalance_i: f64,
    pub reversed: bool,
    pub vectors: bool,
    /// Basic waves; voltages against the virtual star point.
    pub star: [Phasor; 3],
    pub current: [Phasor; 3],
    /// Three voltages, three currents, whole record.
    pub blocks: Vec<Blocks>,
    pub traces: Vec<Trace>,
    pub top_v: f64,
    pub top_i: f64,
}

fn unbalance(x: &[Phasor; 3]) -> (f64, bool) {
    let plus = (x[0] + x[1].turn(120.0) + x[2].turn(240.0)).size();
    let minus = (x[0] + x[1].turn(240.0) + x[2].turn(120.0)).size();
    (if plus.max(minus) > 0.0 { plus.min(minus) / plus.max(minus) * 100.0 } else { NAN }, minus > plus)
}
fn thd(size: &dyn Fn(usize) -> f64, most: usize) -> f64 { (2..=most.min(THD_ORDERS)).map(|h| size(h).powi(2)).sum::<f64>().sqrt() / size(1) * 100.0 }

/// One of the six curves: V RS, ST, TR, then I R, S, T.
pub fn curve(w: &[Arc<Wave>; 4], curve: usize, k: usize) -> f64 {
    let [rt, r, st, s] = w;
    match curve { 0 => rt.at(k) - st.at(k), 1 => st.at(k), 2 => -rt.at(k), 3 => r.at(k), 4 => s.at(k), _ => -r.at(k) - s.at(k) }
}

impl ThreePhaseResult {
    pub fn cos_phi(&self) -> f64 { (self.angle * PI / 180.0).cos() }
    /// Waves in the order V R-T, I R, V S-T, I S.
    pub fn waves(&self) -> [Arc<Wave>; 4] {
        let w = |s: &Option<SignalResult>| s.as_ref().unwrap().wave.clone();
        [w(&self.first.voltage), w(&self.first.current), w(&self.second.voltage), w(&self.second.current)]
    }
    pub fn analyze(w: &[Arc<Wave>]) -> Result<ThreePhaseResult> {
        let window = find_window(&[Some(&w[0]), Some(&w[2]), Some(&w[1]), Some(&w[3])]);
        let a = analyze(Some(w[0].clone()), Some(w[1].clone()), Some(window))?;
        let b = analyze(Some(w[2].clone()), Some(w[3].clone()), Some(window))?;
        let own: [Arc<Wave>; 4] = [w[0].clone(), w[1].clone(), w[2].clone(), w[3].clone()];
        let points = a.points;
        let (rt, r) = (a.voltage.clone().unwrap(), a.current.clone().unwrap());
        let (st, s) = (b.voltage.clone().unwrap(), b.current.clone().unwrap());
        let (vv, ii) = (product(&w[0], &w[2], &window), product(&w[1], &w[3], &window));
        let v = [(rt.rms * rt.rms + st.rms * st.rms - 2.0 * vv).max(0.0).sqrt(), st.rms, rt.rms];
        let i = [r.rms, s.rms, (r.rms * r.rms + s.rms * s.rms + 2.0 * ii).max(0.0).sqrt()];
        let blocks: Vec<Blocks> = (0..6).map(|c| Blocks::new(&|k| curve(&own, c, k), points)).collect();
        let traces: Vec<Trace> = (0..6).map(|c| slice(&|k| curve(&own, c, k), points, 0.0, points as f64, COLUMNS, Some(&blocks[c]))).collect();
        let top = |from: usize| traces[from..from + 3].iter().map(|t| t.highest().max(-t.lowest())).fold(f64::MIN, f64::max);
        let squares = |x: &[f64; 3]| x.iter().map(|x| x * x).sum::<f64>();
        let mut t = ThreePhaseResult {
            p: a.p + b.p, s: (squares(&v) * squares(&i) / 3.0).sqrt(), // effective values of IEEE 1459; with equal phases the same as √3·V·I
            q: NAN, pf: NAN, angle: NAN, unbalance_v: NAN, unbalance_i: NAN, thd_v: [NAN; 3], thd_i: [NAN; 3], phi: [NAN; 3], reversed: false, vectors: false,
            star: Default::default(), current: Default::default(), top_v: top(0), top_i: top(3), first: a, second: b, v, i, blocks, traces,
        };
        if t.s > 0.0 { t.pf = t.p / t.s; }
        if window.period <= 0.0 || rt.harmonics.is_empty() { return Ok(t); }
        let most = rt.harmonics.len();
        let (vrt, vst, ir, si, zero) = (Phasor::of(&rt, 1), Phasor::of(&st, 1), Phasor::of(&r, 1), Phasor::of(&s, 1), Phasor::default());
        t.star = [(vrt * 2.0 - vst) * (1.0 / 3.0), (vst * 2.0 - vrt) * (1.0 / 3.0), (vrt + vst) * (-1.0 / 3.0)];
        t.current = [ir, si, zero - ir - si];
        if !(rt.alternating && st.alternating) { return Ok(t); }
        (t.unbalance_v, t.reversed) = unbalance(&[vrt - vst, vst, zero - vrt]);
        t.thd_v = [thd(&|h| (Phasor::of(&rt, h) - Phasor::of(&st, h)).size(), most), st.thd, rt.thd];
        if !(r.alternating || s.alternating) { return Ok(t); }
        t.vectors = true;
        t.unbalance_i = unbalance(&t.current).0;
        let least = 0.02 * t.current.iter().map(|x| x.size()).fold(0.0, f64::max);
        let sizes: [&dyn Fn(usize) -> f64; 3] = [&|h| Phasor::of(&r, h).size(), &|h| Phasor::of(&s, h).size(), &|h| (Phasor::of(&r, h) + Phasor::of(&s, h)).size()];
        let (mut p, mut q) = (0.0, 0.0);
        for k in 0..3 {
            let (u, c) = (t.star[k], t.current[k]);
            if c.size() > least { t.thd_i[k] = thd(sizes[k], most); t.phi[k] = u.before(c); }
            p += u.re * c.re + u.im * c.im;
            q += u.im * c.re - u.re * c.im;
        }
        t.angle = q.atan2(p) * 180.0 / PI;
        t.q = (t.s * t.s - t.p * t.p).max(0.0).sqrt() * if t.angle < -0.5 { -1.0 } else { 1.0 };
        Ok(t)
    }
}
