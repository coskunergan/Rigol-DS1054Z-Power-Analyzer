//! Measured harmonics compared with the limits of a standard. Pre-compliance only: a standard also prescribes supply, test
//! setup and duration. Class A, B and D and the 0.6 % / 5 mA rule follow IEC 61000-3-2; class C uses 27 % for the third
//! harmonic since amendment 1 of 2020, and 30 % x power factor in the older text with amendment 14.

use crate::i18n::{t, tf};
use crate::power::{PowerResult, SignalResult, HARMONIC_COUNT};
use std::f64::consts::PI;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LimitState { None, Ignored, Pass, Fail }

/// Limits are rms amperes; index 0 is the fundamental.
#[derive(Debug, Clone, Default)]
pub struct HarmonicCheck {
    pub limits: Vec<f64>,
    pub states: Vec<LimitState>,
    /// None: no statement possible.
    pub passed: Option<bool>,
    pub worst_order: usize,
    /// Measured / limit.
    pub worst_ratio: f64,
    pub notes: Vec<String>,
}

pub const STANDARDS: [&str; 3] = ["Yok", "IEC 61000-3-2", "AM 14"];
pub const FULL_NAMES: [&str; 3] = ["", "IEC 61000-3-2", "EN 61000-3-2 AM 14"];
pub fn classes(standard: usize) -> &'static [&'static str] { if standard == 0 { &["—"] } else { &["A", "B", "C", "D"] } }
const LAST_IEC: usize = 40;

fn class_a(n: usize) -> f64 {
    match n { 3 => 2.30, 5 => 1.14, 7 => 0.77, 9 => 0.40, 11 => 0.33, 13 => 0.21, 2 => 1.08, 4 => 0.43, 6 => 0.30, _ if n % 2 == 1 => 2.25 / n as f64, _ => 1.84 / n as f64 }
}
/// NaN where the standard has no limit. Fundamental in amperes rms, power in watts.
pub fn limit(standard: usize, kind: usize, n: usize, fundamental: f64, power: f64, factor: f64) -> f64 {
    if n < 2 || standard == 0 || n > LAST_IEC { return f64::NAN; }
    match kind {
        0 => class_a(n),
        1 => 1.5 * class_a(n),
        2 => (match n { 2 => 2.0, 3 => if standard == 1 { 27.0 } else { 30.0 * factor }, 5 => 10.0, 7 => 7.0, 9 => 5.0, _ if n % 2 == 0 => f64::NAN, _ => 3.0 }) / 100.0 * fundamental,
        _ if n % 2 == 0 => f64::NAN,
        _ => { let per_watt = match n { 3 => 3.4, 5 => 1.9, 7 => 1.0, 9 => 0.5, 11 => 0.35, _ => 3.85 / n as f64 }; let own = per_watt / 1000.0 * power; if own.is_nan() { own } else { own.min(class_a(n)) } }
    }
}

/// `voltage` says which signal of the result is checked.
pub fn check(r: Option<&PowerResult>, voltage: bool, standard: usize, kind: usize) -> HarmonicCheck {
    let mut c = HarmonicCheck::default();
    let Some((r, s)) = r.and_then(|r| if voltage { r.voltage.as_ref() } else { r.current.as_ref() }.map(|s| (r, s))) else { return c };
    let count = s.harmonics.len();
    c.limits = vec![f64::NAN; count];
    c.states = vec![LimitState::None; count];
    if !s.alternating || standard == 0 { return c; }
    let own = |s: &SignalResult| s.wave.channel.to_string();
    if voltage { c.notes.push(t("Sınırlar yalnız akım içindir, sinyal olarak akımı seçin.").into()); return c; }
    // A channel in volts would be compared with amperes and could pass by mistake.
    if s.wave.unit != "A" { c.notes.push(tf("CH{0} birimi A değil, skopta A yapın", &[&own(s)])); return c; }
    let mut power = r.p.abs();
    let power_kind = kind == 3 || kind == 2 && standard == 2;
    if let Some(v) = r.voltage.as_ref().filter(|v| v.wave.unit != "V") {
        power = f64::NAN;
        c.notes.push(tf("CH{0} birimi V değil, skopta V yapın", &[&own(v)]));
        if power_kind { return c; }
    }
    if power_kind && power.is_nan() { c.notes.push(t("Bu sınıfın sınırları güce bağlı, gerilim kanalını da seçin.").into()); return c; }
    if kind == 2 && power <= 25.0 { c.notes.push(t("25 W ve altı aydınlatmanın kuralları farklıdır, burada denetlenmez.").into()); return c; }
    let ignored = (0.006 * s.rms).max(0.005);
    let (mut needed, mut failed) = (0, false);
    for n in 2..=HARMONIC_COUNT {
        let limit = limit(standard, kind, n, s.fundamental(), power, r.pf.abs());
        if limit.is_nan() { continue; }
        needed = n;
        if n > count { continue; }
        let value = s.harmonics[n - 1];
        c.limits[n - 1] = limit;
        c.states[n - 1] = if value < ignored { LimitState::Ignored } else if value <= limit { LimitState::Pass } else { LimitState::Fail };
        if value < ignored { continue; }
        failed |= value > limit;
        let ratio = if limit > 0.0 { value / limit } else { f64::INFINITY };
        if ratio > c.worst_ratio { c.worst_ratio = ratio; c.worst_order = n; }
    }
    if failed { c.passed = Some(false); } else if needed <= count { c.passed = Some(true); } else { c.notes.push(tf("Örnekleme az, yalnız {0}. harmoniğe kadar ölçüldü.", &[&count.to_string()])); }
    if s.clipped { c.passed = None; c.notes.push(tf("CH{0} ekrandan taşıyor, değerler yanlış", &[&own(s)])); }
    if kind != 2 && power < 75.0 { c.notes.push(t("Güç 75 W altında: standart bu güçte sınır koymaz, sonuç bilgi içindir.").into()); }
    if kind == 3 && power > 600.0 { c.notes.push(t("600 W üstü D sınıfına girmez, A sınıfını seçin.").into()); }
    if s.rms > 16.0 { c.notes.push(t("16 A üstü bu standardın dışındadır.").into()); }
    if (r.frequency / 50.0 - 1.0).abs() > 0.02 && (r.frequency / 60.0 - 1.0).abs() > 0.02 { c.notes.push(t("Standart 50/60 Hz şebeke içindir.").into()); }
    c
}

/// Angle of a harmonic in degrees, as a sine that starts with the fundamental of the voltage (or its own without a voltage).
pub fn angle(r: &PowerResult, s: &SignalResult, n: usize) -> f64 {
    if n > s.phases.len() || s.harmonics[n - 1] < 0.001 * s.fundamental() { return f64::NAN; }
    let zero = r.voltage.as_ref().filter(|v| v.alternating).unwrap_or(s);
    let turns = (s.phases[n - 1] - n as f64 * zero.phase) / (2.0 * PI) + 0.5;
    let angle = (turns - turns.floor() - 0.5) * 360.0;
    if angle < -179.95 { angle + 360.0 } else { angle } // half a turn has one name
}
