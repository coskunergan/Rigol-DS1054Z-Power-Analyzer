//! Simulated DS1054Z so that the program can be used without hardware: 8 bit samples, twelve divisions and the memory
//! depths of the real one, spoken to in the same commands. The signals are those of the C# program.

use crate::emission::{limit_at, HIGHEST, MIDDLE};
use crate::scope::{Identity, Transport};
use crate::wave::{Error, Result};
use rayon::prelude::*;
use std::collections::{HashMap, VecDeque};
use std::f64::consts::PI;
use std::sync::OnceLock;
use std::time::Instant;

/// Selected with ":DEMO:SIGNAL n". CH1/CH2 carry the signal, CH3/CH4 a 36 V direct current output. The motor uses all four: V R-T, I R, V S-T, I S.
pub const SIGNALS: [&str; 8] = ["SMPS Adaptör", "Omik Yük", "Motor", "PWM İnverter", "AC 2 Hz", "AC 100 kHz", "DC 48 V", "3-Faz Motor"];
pub const THREE_PHASE: usize = 7;
/// What a LISN gives to the scope, for the limits of the FFT page. Their numbers follow those of the signals above.
pub const EMISSIONS: [&str; 4] = ["Filtreli Adaptör  ·  Hepsinden GEÇER", "LED Sürücü  ·  Hepsinden GEÇER", "Motor Sürücü  ·  Yalnız Class A GEÇER", "Filtresiz Adaptör  ·  KALIR"];
pub const FIRST_EMISSION: usize = SIGNALS.len();
const SWITCHING: [f64; 4] = [65e3, 45e3, 16e3, 65e3];
const EMISSION_SCALES: [f64; 4] = [0.01, 0.02, 0.2, 0.5];
const PERIOD_POINTS: usize = 65536;
/// About 92 % of the input power of each signal at 36 V.
const OUTPUT_AMPS: [f64; 8] = [12.84, 19.11, 14.43, 13.89, 2.71, 1.92, 3.68, 0.0];
const PER_DIV: f64 = 25.0;
const MIDDLE_CODE: f64 = 127.0;

// One switching period, summed from its harmonics up to 30 MHz. Each has a chosen distance to the limit, so the result is known beforehand.
// Not in parallel: it is first asked for from inside a parallel loop, whose other parts would wait for it on the same threads.
fn period(kind: usize) -> &'static Vec<f32> {
    static PERIODS: [OnceLock<Vec<f32>>; 4] = [const { OnceLock::new() }; 4];
    PERIODS[kind].get_or_init(|| {
        let first = [72.0, 86.0, 100.0, 105.0];
        let apart = [-16.0, -14.0, -15.0, 18.0];
        let bump = [4.0, 4.0, 3.0, 2.0];
        let middle = [12e6, 3e6, 8e6, 6e6];
        let count = (HIGHEST / SWITCHING[kind]) as usize;
        let sum = (1..=count).fold(vec![0.0f64; PERIOD_POINTS], |mut sum, n| {
            let f = n as f64 * SWITCHING[kind];
            let near = (f / middle[kind]).ln() / 0.25;
            let level = if f < MIDDLE { first[kind] - 12.0 * (n as f64).log2() } else { limit_at(if kind == 2 { 1 } else { 2 }, 0, f) + apart[kind] + bump[kind] * (-near * near).exp() + 2.0 * (n as f64 * 12.9898).sin() };
            let peak = 2f64.sqrt() * 1e-6 * 10f64.powf(level / 20.0);
            let chance = (n as f64 * 78.233).sin() * 43758.5453;
            let phase = 2.0 * PI * (chance - chance.floor());
            let (s, c) = (2.0 * PI * n as f64 / PERIOD_POINTS as f64).sin_cos();
            let (mut x, mut y) = (peak * phase.cos(), peak * phase.sin());
            for v in sum.iter_mut() { *v += y; (x, y) = (x * c - y * s, x * s + y * c); }
            sum
        });
        sum.into_iter().map(|v| v as f32).collect()
    })
}
// The emission swells with the mains voltage, a hundred times a second. That keeps the average about 7 dB below the quasi-peak.
fn emitted(kind: usize, t: f64) -> f64 {
    let turns = SWITCHING[kind] * t;
    let at = (turns - turns.floor()) * PERIOD_POINTS as f64;
    let k = at as usize;
    let p = period(kind);
    let (low, high) = (p[k % PERIOD_POINTS] as f64, p[(k + 1) % PERIOD_POINTS] as f64);
    (low + (high - low) * (at - k as f64)) * (0.1 + 0.9 * (2.0 * PI * 50.0 * t).sin().powi(4))
}
fn triangle(turns: f64) -> f64 { let x = turns - turns.floor(); if x < 0.5 { 4.0 * x - 1.0 } else { 3.0 - 4.0 * x } }
/// The noiseless signal in volts or amperes.
pub fn value(signal: usize, channel: usize, t: f64) -> f64 {
    if signal >= FIRST_EMISSION { return emitted(signal - FIRST_EMISSION, t); }
    if signal == THREE_PHASE { // 400 V between the lines, 6 A, 32 degrees behind
        let (w, third, late) = (2.0 * PI * 50.0 * t, 2.0 * PI / 3.0, 32.0 * PI / 180.0);
        let (line, amps) = (400.0 * 2f64.sqrt(), 6.0 * 2f64.sqrt());
        let current = |a: f64| amps * a.sin() + 0.04 * amps * (5.0 * a).sin();
        return match channel { 1 => line * (w - PI / 6.0).sin(), 2 => current(w - late), 3 => line * (w - PI / 2.0).sin(), _ => current(w - third - late) };
    }
    let ripple = (2.0 * PI * 100.0 * t).sin();
    if channel == 3 { return 36.0 + 0.15 * ripple; }
    if channel == 4 { return OUTPUT_AMPS[signal] * (1.0 + 0.003 * ripple); }
    let a = 2.0 * PI * match signal { 4 => 2.0, 5 => 100000.0, _ => 50.0 } * t;
    let voltage = channel == 1;
    let degree = PI / 180.0;
    let two = |v: f64, i: f64, late: f64| if voltage { v * a.sin() } else { i * (a - late * degree).sin() };
    match signal {
        1 => two(325.0, 4.6, 0.0),
        2 => two(325.0, 4.2426, 35.0),
        3 => { let carrier = triangle(5000.0 * t); if voltage { if 0.8 * a.sin() > carrier { 300.0 } else { -300.0 } } else { 5.0 * (a - 25.0 * degree).sin() + 0.2 * carrier } }
        4 => two(100.0, 3.0, 45.0),
        5 => two(100.0, 3.0, 60.0),
        6 => if voltage { 48.0 + 0.3 * (2.0 * a).sin() } else { 3.0 + 0.1 * (2.0 * a).sin() },
        _ if voltage => 325.0 * a.sin() + 6.5 * (3.0 * a).sin() + 4.9 * (5.0 * a).sin(),
        _ => { let s = a.sin(); s.signum() * 6.0 * ((s.abs() - 0.8) / 0.2).max(0.0) } // the capacitor is charged near the peaks only
    }
}

enum Reply { Line(String), Block(Vec<u8>) }
pub struct DemoTransport {
    values: HashMap<String, String>,
    replies: VecDeque<Reply>,
    sweep: String, // the real scope shows "SING" until the record is complete
    single: bool,
    since: Option<Instant>,
    begin: f64, // signal time of the first sample
    random: u64,
    identity: Identity,
}
fn text(v: f64) -> String { let s = format!("{v:.6e}"); let (m, e) = s.split_once('e').unwrap(); let e: i32 = e.parse().unwrap(); format!("{m}e{}{:02}", if e < 0 { '-' } else { '+' }, e.abs()) }
impl Default for DemoTransport { fn default() -> Self { Self::new() } }
impl DemoTransport {
    pub fn new() -> Self {
        let mut d = DemoTransport { values: HashMap::new(), replies: VecDeque::new(), sweep: "AUTO".into(), single: false, since: None, begin: 0.0, random: Instant::now().elapsed().as_nanos() as u64 ^ 0x9E37_79B9_7F4A_7C15 ^ std::process::id() as u64, identity: Identity { model: "DS1054Z DEMO".into(), ..Default::default() } };
        for (k, v) in [("*IDN", "RIGOL TECHNOLOGIES,DS1054Z DEMO,DEMO0001,00.00.00"), (":DEMO:SIGNAL", "0"), (":ACQUIRE:MDEPTH", "AUTO"), (":ACQUIRE:TYPE", "NORM"), (":TIMEBASE:MAIN:SCALE", "2.000000e-02"), (":TRIGGER:SWEEP", "AUTO"), (":WAVEFORM:SOURCE", "CHAN1"), (":WAVEFORM:MODE", "NORM"), (":WAVEFORM:FORMAT", "BYTE"), (":WAVEFORM:START", "1"), (":WAVEFORM:STOP", "1200")] { d.set(k, v); }
        for i in 1..=4 {
            let odd = i % 2 == 1;
            for (k, v) in [("DISPLAY", "1"), ("UNITS", if odd { "VOLT" } else { "AMP" }), ("COUPLING", "DC"), ("BWLIMIT", if odd { "OFF" } else { "20M" }), ("INVERT", "0")] { d.set(&format!(":CHANNEL{i}:{k}"), v); }
        }
        d.probes();
        d.wire(false);
        d
    }
    fn set(&mut self, key: &str, value: &str) { self.values.insert(key.to_uppercase(), value.to_string()); }
    fn get(&self, key: &str) -> &str { self.values.get(key).map_or("", |s| s) }
    fn number(&self, key: &str) -> f64 { self.get(key).parse().unwrap_or(0.0) }
    fn probes(&mut self) { for i in 1..=4 { self.set(&format!(":CHANNEL{i}:PROBE"), if i == 1 { "1.000000e+02" } else { "1.000000e+01" }); } }
    fn scales(&mut self, scales: [f64; 4]) { for (i, s) in scales.into_iter().enumerate() { self.set(&format!(":CHANNEL{}:SCALE", i + 1), &text(s)); self.set(&format!(":CHANNEL{}:OFFSET", i + 1), "0.000000e+00"); } }
    fn wire(&mut self, motor: bool) { self.scales(if motor { [200.0, 5.0, 200.0, 5.0] } else { [100.0, 2.0, 20.0, 5.0] }); }
    fn wire_signal(&mut self, signal: usize, was: usize) {
        if signal >= FIRST_EMISSION { // the four inputs all show the output of the LISN, without a probe
            if signal != was { self.scales([EMISSION_SCALES[signal - FIRST_EMISSION]; 4]); for i in 1..=4 { self.set(&format!(":CHANNEL{i}:PROBE"), "1.000000e+00"); } }
            return;
        }
        if was < FIRST_EMISSION && (signal == THREE_PHASE) == (was == THREE_PHASE) { return; }
        self.wire(signal == THREE_PHASE);
        if was >= FIRST_EMISSION { self.probes(); }
    }
    fn on(&self) -> usize { (1..=4).filter(|i| self.get(&format!(":CHANNEL{i}:DISPLAY")) == "1").count() }
    fn chance(&mut self) -> f64 { self.random ^= self.random << 13; self.random ^= self.random >> 7; self.random ^= self.random << 17; (self.random >> 11) as f64 / (1u64 << 53) as f64 }
    fn time_scale(&self) -> f64 { self.number(":TIMEBASE:MAIN:SCALE") }
    fn depth(&self) -> usize { self.get(":ACQUIRE:MDEPTH").parse().unwrap_or_else(|_| { let o = self.identity.depth_options(self.on()); let full = 12.0 * self.time_scale() * [1e9, 5e8, 2.5e8][self.on().clamp(1, 3) - 1]; o.iter().copied().find(|&d| d as f64 >= full).unwrap_or(o[3]) }) }
    fn interval(&self) -> f64 { 1.0 / self.identity.rate_for(self.depth(), self.time_scale(), self.on()) }
    fn status(&mut self) -> &'static str {
        if !self.single { return "TD"; }
        if let Some(since) = self.since { if since.elapsed().as_secs_f64() < 0.05 + (12.0 * self.time_scale()).min(0.5) { return "WAIT"; } self.since = None; let s = self.sweep.clone(); self.set(":TRIGGER:SWEEP", &s); }
        "STOP"
    }
    fn execute(&mut self, command: &str) {
        let command = command.trim();
        let upper = command.to_uppercase();
        match upper.as_str() {
            ":WAVEFORM:DATA?" => { let s = self.samples(); return self.replies.push_back(Reply::Block(s)); }
            ":SINGLE" => { if self.status() != "WAIT" { self.sweep = self.get(":TRIGGER:SWEEP").into(); } self.set(":TRIGGER:SWEEP", "SING"); self.single = true; self.begin = self.chance() * 1000.0; self.since = Some(Instant::now()); return; }
            ":RUN" => { self.single = false; self.since = None; return; }
            ":STOP" => { if !self.single { self.begin = self.chance() * 1000.0; } self.single = true; self.since = None; return; }
            _ => {}
        }
        if let Some(key) = upper.strip_suffix('?') { let a = self.answer(key); return self.replies.push_back(Reply::Line(a)); }
        let Some((key, value)) = upper.split_once(' ') else { return };
        let value = value.trim();
        if !self.values.contains_key(key) { return; }
        match key {
            // Refused while stopped, and for a depth that does not belong to this number of channels.
            ":ACQUIRE:MDEPTH" => { if !self.single && (value == "AUTO" || value.parse().is_ok_and(|d| self.identity.depth_options(self.on()).contains(&d))) { self.set(key, value); } }
            ":DEMO:SIGNAL" => { let was = self.number(key) as usize; self.set(key, value); self.wire_signal(self.number(key) as usize, was); }
            ":WAVEFORM:MODE" => { self.set(key, value); let d = if value.starts_with("RAW") { self.depth() } else { 1200 }; self.set(":WAVEFORM:START", "1"); self.set(":WAVEFORM:STOP", &d.to_string()); }
            _ if key.starts_with(":CHANNEL") && key.ends_with(":SCALE") => {
                let offset = format!("{}:OFFSET", &key[..9]);
                let probe = self.number(&format!("{}:PROBE", &key[..9]));
                let scale = value.parse::<f64>().unwrap_or(1.0).clamp(1e-3 * probe, 10.0 * probe);
                let moved = self.number(&offset) * scale / self.number(key);
                self.set(&offset, &text(moved)); // the trace keeps its place on the screen
                self.set(key, &text(scale));
            }
            _ if key.starts_with(":CHANNEL") && key.ends_with(":DISPLAY") => {
                let before = self.on();
                self.set(key, if value == "1" || value == "ON" { "1" } else { "0" });
                if let Ok(d) = self.get(":ACQUIRE:MDEPTH").parse::<usize>() { if before != self.on() { let d = self.identity.fit_depth(d, self.on()); self.set(":ACQUIRE:MDEPTH", &d.to_string()); } }
            }
            _ => self.set(key, value),
        }
    }
    fn source(&self) -> usize { self.get(":WAVEFORM:SOURCE").chars().last().and_then(|c| c.to_digit(10)).unwrap_or(1).clamp(1, 4) as usize }
    fn answer(&mut self, key: &str) -> String {
        match key {
            ":SYSTEM:ERROR" => "0,\"No error\"".into(),
            ":ACQUIRE:SRATE" => text(1.0 / self.interval()),
            ":TRIGGER:STATUS" => self.status().into(),
            ":WAVEFORM:PREAMBLE" => {
                let c = format!(":CHANNEL{}", self.source());
                let step = self.number(&format!("{c}:SCALE")) / PER_DIV;
                let dt = self.interval();
                format!("0,2,{},1,{},{},0,{},{},127", self.depth(), text(dt), text(-(self.depth() as f64) * dt / 2.0), text(step), (self.number(&format!("{c}:OFFSET")) / step).round())
            }
            _ => self.get(key).into(),
        }
    }
    fn samples(&mut self) -> Vec<u8> {
        let channel = self.source();
        let (first, last) = (self.number(":WAVEFORM:START") as usize, self.number(":WAVEFORM:STOP") as usize);
        if last < first || last - first >= 250_000 { return vec![]; }
        let signal = self.number(":DEMO:SIGNAL") as usize;
        let (dt, begin) = (self.interval(), self.begin);
        let step = self.number(&format!(":CHANNEL{channel}:SCALE")) / PER_DIV;
        let zero = MIDDLE_CODE + (self.number(&format!(":CHANNEL{channel}:OFFSET")) / step).round();
        let seed = (self.chance() * u32::MAX as f64) as u64;
        (first - 1..last).into_par_iter().with_min_len(4096).map(|i| {
            let mut r = (seed ^ i as u64).wrapping_mul(0x9E37_79B9_7F4A_7C15);
            r = (r ^ (r >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
            r ^= r >> 27;
            let noise = ((r & 0xFFFF) as f64 + (r >> 16 & 0xFFFF) as f64) / 65536.0 - 1.0;
            (zero + value(signal, channel, begin + i as f64 * dt) / step + noise * 1.2).round().clamp(0.0, 255.0) as u8
        }).collect()
    }
}
impl Transport for DemoTransport {
    fn send(&mut self, command: &str) -> Result<()> { for c in command.split('\n') { self.execute(c); } Ok(()) }
    fn read_line(&mut self) -> Result<String> { match self.replies.pop_front() { Some(Reply::Line(s)) => Ok(s), _ => Err(Error::Timeout("No reply".into())) } }
    fn read_block(&mut self) -> Result<Vec<u8>> { match self.replies.pop_front() { Some(Reply::Block(b)) if !b.is_empty() => Ok(b), Some(Reply::Block(_)) => Err(Error::Garbled), _ => Err(Error::Timeout("No reply".into())) } }
    fn discard_pending(&mut self) { self.replies.clear(); }
    fn set_read_timeout(&mut self, _: u64) {}
}
