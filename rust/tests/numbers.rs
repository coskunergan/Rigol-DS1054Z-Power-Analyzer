//! The number checks of the C# program (PowerChecks, FftChecks, QuadChecks, EmissionChecks) with the same expected values,
//! each of them for the 16 bit codes of a DHO and, where it makes sense, for the 8 bit codes of a DS1000Z.

use rigol_power::emission::{self, Detected, Emission};
use rigol_power::fft::{self, LevelUnit, Spectrum};
use rigol_power::i18n::units;
use rigol_power::limits;
use rigol_power::power::{analyze, PowerResult};
use rigol_power::quad::{EfficiencyResult, EfficiencyTotal, ThreePhaseResult};
use rigol_power::wave::{Stop, Wave};
use std::f64::consts::PI;
use std::sync::Arc;

struct Random(u64);
impl Random { fn next(&mut self) -> f64 { self.0 ^= self.0 << 13; self.0 ^= self.0 >> 7; self.0 ^= self.0 << 17; (self.0 >> 11) as f64 / (1u64 << 53) as f64 } }
#[track_caller]
fn close(expected: f64, actual: f64, tolerance: f64, what: &str) { assert!((expected - actual).abs() <= tolerance, "{what}: expected {expected} +- {tolerance}, got {actual}"); }

fn wave(f: impl Fn(f64) -> f64, n: usize, dt: f64, scale: f64, channel: usize, unit: &str, noise: f64, bits: u32) -> Arc<Wave> {
    let mut random = Random((channel as u64).wrapping_mul(0x9E3779B97F4A7C15));
    let (per_div, zero, top) = if bits == 8 { (25.0, 127.0, 255.0) } else { (7500.0, 32768.0, 65535.0) };
    let step = scale / per_div;
    let codes = (0..n).map(|i| (zero + (f(i as f64 * dt) + (random.next() - 0.5) * noise * scale) / step).round().clamp(0.0, top) as u16).collect();
    Arc::new(Wave { channel, codes, step, zero, interval: dt, scale, span: 0.0, unit: unit.into() })
}
fn make(f: impl Fn(f64) -> f64, n: usize, dt: f64, scale: f64, channel: usize, unit: &str, noise: f64) -> Arc<Wave> { wave(f, n, dt, scale, channel, unit, noise, 16) }

#[test]
fn power_numbers() {
    for bits in [16, 8] {
        let loose = if bits == 8 { 3.0 } else { 1.0 };
        let mut worst: f64 = 0.0;
        for cycles in [1.08, 1.5, 2.3, 4.7, 5.0, 9.99, 10.37, 38.2, 41.6, 333.3, 7000.4] {
            for angle in [0.0, 1.1, 4.0] {
                let f = cycles / 0.1;
                let what = format!("{bits} bit, {cycles} periods, start {angle}");
                let noise = if bits == 8 { 0.08 } else { 0.03 };
                let r = analyze(Some(wave(|t| 300.0 * (2.0 * PI * f * t + angle).sin(), 100000, 1e-6, 100.0, 1, "V", noise, bits)), Some(wave(|t| 5.0 * (2.0 * PI * f * t + angle - 0.5).sin(), 100000, 1e-6, 2.0, 2, "A", noise, bits)), None).unwrap();
                let v = r.voltage.as_ref().unwrap();
                worst = worst.max((r.frequency / f - 1.0).abs());
                close(f, r.frequency, f * 1e-3, &format!("frequency, {what}"));
                close(300.0 / 2f64.sqrt(), v.rms, 0.3 * loose, &format!("Vrms, {what}"));
                close(750.0 * 0.5f64.cos(), r.p, 1.5 * loose, &format!("P, {what}"));
                close(750.0, r.s, 1.5 * loose, &format!("S, {what}"));
                close(750.0 * 0.5f64.sin(), r.q, 2.5 * loose, &format!("Q, {what}"));
                close(0.5 * 180.0 / PI, r.phi, 0.3, &format!("phi, {what}"));
                assert!(v.thd < 0.5, "THD of a sine, {what}: {}", v.thd);
            }
        }
        println!("{bits} bit: largest frequency error {:.0} ppm", worst * 1e6);
    }
    let square = |t: f64| 100.0 * (2.0 * PI * 50.0 * t + 0.3).sin().signum();
    let q = analyze(Some(make(square, 100000, 1e-6, 50.0, 1, "V", 0.0)), Some(make(|t| 2.0 + 3.0 * (2.0 * PI * 50.0 * t + 1.0).sin(), 100000, 1e-6, 2.0, 2, "A", 0.0)), None).unwrap();
    let expected: f64 = (3..=50).step_by(2).map(|h| 1.0 / (h * h) as f64).sum();
    let (v, i) = (q.voltage.as_ref().unwrap(), q.current.as_ref().unwrap());
    close(expected.sqrt() * 100.0, v.thd, 0.15, "THD of a square wave to the 50th");
    close(100.0, v.rms, 0.05, "square rms");
    close(1.0, v.crest(), 0.005, "square crest");
    close(-0.7 * 180.0 / PI, q.phi, 0.2, "leading current");
    assert!(q.q < 0.0, "capacitive Q is negative");
    close(2.0, i.mean, 0.01, "direct part");
    close((4.0f64 + 4.5).sqrt(), i.rms, 0.01, "rms with direct part");
    let d = analyze(Some(make(|_| 48.0, 100000, 1e-6, 20.0, 1, "V", 0.05)), Some(make(|_| 3.0, 100000, 1e-6, 1.0, 2, "A", 0.05)), None).unwrap();
    assert!(!d.alternating() && d.frequency.is_nan() && d.phi.is_nan() && d.voltage.as_ref().unwrap().thd.is_nan());
    close(144.0, d.p, 0.1, "DC power");
    close(1.0, d.pf, 0.001, "DC power factor");
    for bits in [16, 8] {
        let n = analyze(Some(wave(|_| 0.0, 100000, 1e-6, 1.0, 1, "V", 0.1, bits)), None, None).unwrap();
        assert!(!n.alternating() && n.p.is_nan() && n.voltage.unwrap().small, "noise is no signal");
        let bad = analyze(Some(wave(|t| 400.0 * (314.159 * t).sin(), 100000, 1e-6, 50.0, 1, "V", 0.0, bits)), None, None).unwrap();
        assert!(bad.voltage.unwrap().clipped, "clipping");
    }
    let only = analyze(None, Some(make(|t| 3.0 * (314.159 * t).sin(), 100000, 1e-6, 1.0, 2, "A", 0.0)), None).unwrap();
    close(50.0, only.frequency, 0.05, "current alone");
    close(3.0 / 2f64.sqrt(), only.current.unwrap().rms, 0.01, "current alone rms");
    assert_eq!(["230,1 V", "1,000 kV", "26,60 mV", "—", "-1,058 kW"].map(String::from), [230.06, 999.99, 0.0266, f64::NAN, -1058.0].map(|x| units::four(x, if x == -1058.0 { "W" } else { "V" })));
}

fn lines(w: &Arc<Wave>, size: usize, window: usize) -> Option<Spectrum> { fft::calculate(&Arc::new(PowerResult::empty(w)), w, size, window, &Stop::new()).unwrap() }

#[test]
fn fft_numbers() {
    const N: usize = 4096;
    const DT: f64 = 1e-6;
    let line = 1.0 / (N as f64 * DT);
    let rms = 1.5;
    for window in 0..5 {
        let name = fft::WINDOWS[window];
        let a = lines(&make(|t| rms * 2f64.sqrt() * (2.0 * PI * 200.0 * line * t + 0.3).sin() + 0.8, N, DT, 1.0, 1, "V", 0.0), N, window).unwrap();
        let b = lines(&make(|t| rms * 2f64.sqrt() * (2.0 * PI * 200.5 * line * t + 0.3).sin(), N, DT, 1.0, 1, "V", 0.0), N, window).unwrap();
        assert_eq!((N / 2 + 1, 1, Some(200)), (a.rms.len(), a.averages, a.peak(0.0, a.top())));
        close(line, a.step, 1e-9, "resolution");
        close(rms, a.rms[200] as f64, 0.001, name);
        close(0.8, a.rms[0] as f64, 0.001, name);
        assert!(a.rms[20] < 0.001, "{name}: direct part does not spread");
        let loss = 20.0 * (b.rms[b.peak(0.0, b.top()).unwrap()] as f64 / rms).log10();
        close([-3.92, -1.42, -1.75, -0.83, -0.01][window], loss, 0.03, name);
        for part in [0.0, 0.2, 0.5, 0.7] {
            let c = lines(&make(|t| rms * (2.0 * PI * (200.0 + part) * line * t + 0.3).sin(), N, DT, 1.0, 1, "V", 0.0), N, window).unwrap();
            close(0.0, c.fine(c.peak(0.0, c.top()).unwrap()) / line - 200.0 - part, 0.05, &format!("{name}: frequency {part} beside a line"));
        }
    }
    // Compared with the plain sum of the definition.
    let mut random = Random(5);
    let noise: Vec<f64> = (0..1024).map(|_| random.next() - 0.5).collect();
    let rough = make(|t| noise[(t / DT).round() as usize % 1024], 1024, DT, 0.5, 1, "V", 0.0);
    let fast = lines(&rough, 1024, 1).unwrap();
    let mean = (0..1024).map(|k| rough.at(k)).sum::<f64>() / 1024.0;
    for k in [1usize, 7, 300, 511, 512] {
        let (mut re, mut im, mut sum) = (0.0, 0.0, 0.0);
        for j in 0..1024 {
            let h = 0.5 - 0.5 * (2.0 * PI * j as f64 / 1024.0).cos();
            let (s, c) = (2.0 * PI * (k * j) as f64 / 1024.0).sin_cos();
            sum += h;
            re += (rough.at(j) - mean) * h * c;
            im += (rough.at(j) - mean) * h * s;
        }
        close(re.hypot(im) / sum * if k == 512 { 1.0 } else { 2f64.sqrt() }, fast.rms[k] as f64, 1e-6, &format!("line {k} of the definition"));
    }
    for points in [4096usize, 6144, 8192, 50000] {
        let s = lines(&make(|t| (2.0 * PI * 50.0 / (1024.0 * DT) * t).sin(), points, DT, 1.0, 1, "V", 0.0), 1024, 1).unwrap();
        assert_eq!((points - 1024) / 512 + 1, s.averages);
        close(0.5f64.sqrt(), s.rms[50] as f64, 0.0005, "averaged tone");
    }
    let far = lines(&make(|t| 2f64.sqrt() * ((2.0 * PI * 400.0 * line * t).sin() + 1e-3 * (2.0 * PI * 900.0 * line * t).sin()), N * 4, DT, 0.4, 1, "V", 0.0), N, 3).unwrap();
    close(-60.0, fft::level(far.rms[900] as f64, LevelUnit::DbV, false), 0.2, "a tone 60 dB below");
    assert!(far.rms[650] < 1e-4);
    assert_eq!([524288, 1024, 65536, fft::LARGEST], [fft::size_for(1000000, 0), fft::size_for(1000000, 1024), fft::size_for(100000, 1 << 20), fft::size_for(25000000, 0)]);
    assert!(lines(&make(|_| 1.0, 10, DT, 1.0, 1, "V", 0.0), 0, 1).is_none());
    // Tones above noise are found with their frequencies, noise alone has none, with every window and with averages.
    for window in 0..5 {
        for points in [65536, 1000000] {
            for bits in [16, 8] {
                let noise = if bits == 8 { 0.08 } else { 0.003 };
                let (tones, sizes) = ([1000.0, 3000.4, 5000.7, 120000.0], [1.0, 0.1, 0.03, 0.01]);
                let what = format!("{}, {points}, {bits} bit", fft::WINDOWS[window]);
                let many = lines(&wave(|t| (0..4).map(|k| sizes[k] * (2.0 * PI * tones[k] * t).sin()).sum(), points, DT, 0.4, 1, "V", noise, bits), 65536, window).unwrap();
                let none = lines(&wave(|_| 0.0, points, DT, 0.4, 1, "V", noise, bits), 65536, window).unwrap();
                assert_eq!(4, many.tour.len(), "{what}: tones, found {:?}", many.tour.iter().map(|&k| many.fine(k)).collect::<Vec<_>>());
                for k in 0..4 { close(tones[k], many.fine(many.tour[k]), many.step * 0.3, &what); }
                assert_eq!(0, none.peaks.len(), "{what}: noise has no peaks");
            }
        }
    }
    assert_eq!(0, lines(&make(|_| 0.0, 65536, DT, 1.0, 1, "V", 0.0), 0, 1).unwrap().peaks.len());
    assert_eq!(["0,05", "50", "50000", "12,5"].map(String::from), [fft::number_text(50.0, 0.1, 1000.0), fft::number_text(50.0, 0.1, 1.0), fft::number_text(5e7, 1000.0, 1000.0), fft::number_text(12500.0, 1.0, 1000.0)]);
    close(13.0103, fft::level(1.0, LevelUnit::Dbm, false), 1e-3, "1 V in 50 ohms is 20 mW");
    close(46.9897, fft::level(1.0, LevelUnit::Dbm, true), 1e-3, "1 A in 50 ohms is 50 W");
    for (text, expected) in [("50", 50.0), ("1,5 kHz", 1500.0), ("1.5k", 1500.0), ("2,25MHz", 2.25e6), ("500 mHz", 0.5), ("500.000", 500000.0), ("1.250.000,5", 1250000.5), ("0,125", 0.125), ("1,125 kHz", 1125.0), ("1.125 kHz", 1125.0), ("0", 0.0)] {
        close(expected, fft::try_frequency(text).unwrap_or(f64::NAN), expected * 1e-9, text);
    }
    for bad in ["", "abc", "-5", "1,2,3", "k", "Hz", "1 2 x"] { assert_eq!(None, fft::try_frequency(bad), "refused: {bad}"); }
    for (f, step, text) in [(1234500.0, 100.0, "1,2345 MHz"), (5e7, 1000.0, "50 MHz"), (0.0, 10.0, "0 Hz"), (999.99, 0.1, "1 kHz"), (999.9, 0.1, "999,9 Hz"), (0.0, 5e5, "0 Hz"), (49.95, 0.01, "49,95 Hz")] { assert_eq!(text, fft::frequency_text(f, step)); }
}

#[test]
fn harmonic_limits() {
    for (expected, standard, kind, n, power) in [(2.30, 1, 0, 3, 100.0), (0.15, 1, 0, 15, 100.0), (2.25 / 39.0, 1, 0, 39, 100.0), (1.08, 1, 0, 2, 100.0), (0.23, 1, 0, 8, 100.0), (0.046, 1, 0, 40, 100.0), (3.45, 1, 1, 3, 100.0), (0.315, 1, 1, 13, 100.0), (0.54, 1, 2, 3, 100.0), (0.48, 2, 2, 3, 100.0), (0.04, 1, 2, 2, 100.0), (0.06, 1, 2, 39, 100.0), (0.34, 1, 3, 3, 100.0), (0.035, 1, 3, 11, 100.0), (0.385 / 13.0, 1, 3, 13, 100.0), (2.30, 1, 3, 3, 5000.0), (0.33, 2, 3, 11, 5000.0)] {
        close(expected, limits::limit(standard, kind, n, 2.0, power, 0.8), 1e-6, &format!("limit {standard}/{kind}/{n}"));
    }
    for (s, k, n) in [(1, 0, 41), (1, 2, 4), (1, 3, 2), (0, 0, 3), (1, 0, 1)] { assert!(limits::limit(s, k, n, 2.0, 100.0, 0.8).is_nan()); }
    let w = 314.15926536;
    let make2 = |third: f64| analyze(Some(make(|t| 325.0 * (w * t + 0.4).sin(), 200000, 1e-6, 100.0, 1, "V", 0.0)), Some(make(|t| 1.5 * (w * t - 0.1).sin() + third * 2f64.sqrt() * (3.0 * (w * t + 0.4) + 1.0).sin() + 0.02 * (100.0 * (w * t + 0.4) - 2.0).sin(), 200000, 1e-6, 1.0, 2, "A", 0.0)), None).unwrap();
    let r = make2(0.5);
    let i = r.current.as_ref().unwrap();
    assert_eq!(100, i.harmonics.len());
    close(0.5, i.harmonics[2], 1e-4, "third");
    close(0.02 / 2f64.sqrt(), i.harmonics[99], 1e-4, "hundredth");
    close(180.0 / PI, limits::angle(&r, i, 3), 0.05, "angle of the third");
    close(-2.0 * 180.0 / PI, limits::angle(&r, i, 100), 1.0, "angle of the hundredth");
    close(-0.5 * 180.0 / PI, limits::angle(&r, i, 1), 0.05, "angle of the fundamental");
    let edge = 0.0034 * r.p;
    for part in [0.99, 1.01] {
        let c = limits::check(Some(&make2(edge * part)), false, 1, 3);
        assert_eq!((Some(part < 1.0), 3), (c.passed, c.worst_order));
        close(part, c.worst_ratio, 0.002, "ratio");
    }
    assert_eq!(None, limits::check(Some(&r), true, 1, 0).passed);
    assert_eq!(None, limits::check(None, false, 1, 0).passed);
}

type F<'a> = Box<dyn Fn(f64) -> f64 + 'a>;
fn four(f: &[F], noise: f64, bits: u32) -> Vec<Arc<Wave>> {
    f.iter().enumerate().map(|(k, g)| {
        let top = (0..5000).map(|n| g(n as f64 * 2e-5).abs()).fold(0.0, f64::max);
        wave(g, 100000, 1e-6, (top / 3.3).max(1e-3), k + 1, if k % 2 == 0 { "V" } else { "A" }, if bits == 8 { 0.08 } else { noise }, bits)
    }).collect()
}

#[test]
fn efficiency_numbers() {
    let w = 2.0 * PI * 47.3;
    for bits in [16, 8] {
        let loose = if bits == 8 { 4.0 } else { 1.0 };
        let a = EfficiencyResult::analyze(&four(&[Box::new(|t| 325.0 * (w * t).sin()), Box::new(|t| 3.0 * (w * t - 0.4).sin()), Box::new(|t| 24.0 + 0.5 * (2.0 * w * t).sin()), Box::new(|t| 15.0 + 0.6 * (2.0 * w * t).sin())], 0.01, bits)).unwrap();
        let (pin, pout) = (325.0 * 3.0 / 2.0 * 0.4f64.cos(), 24.0 * 15.0 + 0.15);
        close(pin, a.input.p, 0.6 * loose, "input");
        close(pout, a.output.p, 0.3 * loose, "output with ripple");
        assert!(!a.output.alternating() && a.input.alternating());
        let one = EfficiencyTotal::new([&a].into_iter());
        close(pout / pin * 100.0, one.percent, 0.15 * loose, "efficiency");
        close(pin - pout, one.loss, 0.8 * loose, "loss");
        let two = EfficiencyTotal::new([&a, &a].into_iter());
        close(2.0 * pout, two.output, 0.6 * loose, "two outputs add");
        close(pin, two.input, 0.6 * loose, "the input counts once");
        close(0.0, two.drift, 1e-9, "no drift");
    }
    let b = EfficiencyResult::analyze(&four(&[Box::new(|t| 48.0 - 0.4 * (2.0 * w * t).cos()), Box::new(|t| 10.0 + (2.0 * w * t).cos()), Box::new(|t| 325.0 * (w * t).sin()), Box::new(|t| 2.7 * (w * t).sin())], 0.01, 16)).unwrap();
    close(479.8, b.input.p, 0.4, "direct input");
    close(325.0 * 2.7 / 2.0, b.output.p, 0.5, "alternating output");
    assert!(EfficiencyTotal::new([].into_iter()).percent.is_nan());
    let back = EfficiencyResult::analyze(&four(&[Box::new(|t| 325.0 * (w * t).sin()), Box::new(|t| -3.0 * (w * t).sin()), Box::new(|_| 24.0), Box::new(|_| 15.0)], 0.01, 16)).unwrap();
    assert!(EfficiencyTotal::new([&back].into_iter()).percent.is_nan(), "no efficiency with a reversed input");
}

const F3: f64 = 47.3;
fn sine(rms: f64, degrees: f64, w: f64) -> F<'static> { Box::new(move |t| rms * 2f64.sqrt() * (w * t + degrees * PI / 180.0).sin()) }
/// Expected values come from the three phases themselves by plain integration; the program only sees two voltages and two currents.
fn compare(name: &str, phase: &[F; 3], current: &[F; 3]) -> ThreePhaseResult {
    let r = ThreePhaseResult::analyze(&four(&[Box::new(|t| phase[0](t) - phase[2](t)), Box::new(|t| current[0](t)), Box::new(|t| phase[1](t) - phase[2](t)), Box::new(|t| current[1](t))], 0.005, 16)).unwrap();
    const N: usize = 20000;
    let (mut p, mut v, mut i) = (0.0, [0.0f64; 3], [0.0f64; 3]);
    for n in 0..N {
        let t = n as f64 / (N as f64 * F3);
        let (u, c) = ([0, 1, 2].map(|k: usize| phase[k](t)), [0, 1, 2].map(|k: usize| current[k](t)));
        assert!(c.iter().sum::<f64>().abs() < 1e-6);
        for k in 0..3 { p += u[k] * c[k] / N as f64; v[k] += (u[k] - u[(k + 1) % 3]).powi(2) / N as f64; i[k] += c[k] * c[k] / N as f64; }
    }
    let s = (v.iter().sum::<f64>() * i.iter().sum::<f64>() / 3.0).sqrt();
    close(p, r.p, s * 0.002, name);
    close(s, r.s, s * 0.002, name);
    close(F3, r.first.frequency, F3 * 1e-4, name);
    let most = |x: &[f64; 3]| x.iter().fold(0.0f64, |a, &b| a.max(b)).sqrt();
    for k in 0..3 { close(v[k].sqrt(), r.v[k], most(&v) * 0.002, name); close(i[k].sqrt(), r.i[k], most(&i) * 0.003, name); }
    r
}
#[test]
fn three_phase_numbers() {
    let w = 2.0 * PI * F3;
    let u = 400.0 / 3f64.sqrt();
    let net = || [sine(u, 20.0, w), sine(u, -100.0, w), sine(u, 140.0, w)];
    for phi in [0.0, 30.0, 75.0, -40.0] {
        let r = compare(&format!("balanced {phi}"), &net(), &[sine(5.0, 20.0 - phi, w), sine(5.0, -100.0 - phi, w), sine(5.0, 140.0 - phi, w)]);
        let (s, a) = (3f64.sqrt() * 2000.0, phi * PI / 180.0);
        close(s * a.cos(), r.p, 8.0, "balanced P");
        close(s * a.sin(), r.q, if phi == 0.0 { 220.0 } else { 12.0 }, "balanced Q");
        close(phi, r.angle, 0.2, "angle");
        for k in 0..3 { close(phi, r.phi[k], 0.4, "phase angle"); close(u, r.star[k].size(), 0.6, "phase voltage"); }
        assert!(!r.reversed && r.unbalance_v < 0.3 && r.unbalance_i < 0.4);
        if phi == 75.0 { assert!(r.first.p * r.second.p < 0.0, "one negative wattmeter is normal"); }
        close(-120.0, r.star[1].before(r.star[0]), 0.2, "S follows R");
    }
    let [a, b, c] = net();
    let back = compare("reverse order", &[a, c, b], &[sine(5.0, -10.0, w), sine(5.0, 110.0, w), sine(5.0, 230.0, w)]);
    assert!(back.reversed, "R-T-S is recognised");
    close(30.0, back.angle, 0.2, "angle in reverse order");
    let g = [1.0 / 40.0, 1.0 / 80.0, 1.0 / 160.0];
    let n = net();
    let star = |t: f64| (0..3).map(|k| n[k](t) * g[k]).sum::<f64>() / g.iter().sum::<f64>();
    let resistor = |k: usize| -> F<'static> { let (n, own) = (net(), net()); let sum: f64 = g.iter().sum(); let _ = &star; Box::new(move |t| (own[k](t) - (0..3).map(|j| n[j](t) * g[j]).sum::<f64>() / sum) * g[k]) };
    let odd = compare("unequal resistors", &net(), &[resistor(0), resistor(1), resistor(2)]);
    assert!(odd.unbalance_i > 20.0 && odd.unbalance_v < 0.3);
    let bridge = |d: f64| -> F<'static> { let (a, b, c) = (sine(5.0, d, w), sine(1.0, 5.0 * d + 180.0, 5.0 * w), sine(0.55, 7.0 * d + 180.0, 7.0 * w)); Box::new(move |t| a(t) + b(t) + c(t)) };
    let six = compare("rectifier", &net(), &[bridge(20.0), bridge(-100.0), bridge(140.0)]);
    for k in 0..3 { close((0.04f64 + 0.0121).sqrt() * 100.0, six.thd_i[k], 0.3, "current THD"); assert!(six.thd_v[k] < 0.3); }
    let n = net();
    let (x, y) = (sine(5.0, 20.0, w), sine(5.0, 80.0, w));
    let wrong = ThreePhaseResult::analyze(&four(&[Box::new(|t| n[0](t) - n[2](t)), Box::new(|t| x(t)), Box::new(|t| n[1](t) - n[2](t)), Box::new(|t| y(t))], 0.005, 16)).unwrap();
    close(50.0, wrong.unbalance_i, 0.5, "a reversed clamp shows as unbalance");
    let dc = ThreePhaseResult::analyze(&four(&[Box::new(|_| 48.0), Box::new(|_| 3.0), Box::new(|_| 24.0), Box::new(|_| 1.0)], 0.01, 16)).unwrap();
    close(48.0 * 3.0 + 24.0, dc.p, 0.3, "direct current");
    assert!(!dc.vectors && dc.q.is_nan());
}

fn volts(rate: f64, n: usize, full: f64, value: impl Fn(usize) -> f64) -> Wave {
    let step = 2.0 * full / 65536.0;
    Wave { channel: 1, codes: (0..n).map(|k| (value(k) / step + 32768.0).round().clamp(0.0, 65535.0) as u16).collect(), step, zero: 32768.0, interval: 1.0 / rate, scale: step * 7500.0, span: 0.0, unit: "V".into() }
}
fn near(d: &Detected, values: &[f32], f: f64) -> f64 { 20.0 * ((0..values.len()).filter(|&k| d.frequency[k] > f * 0.99 && d.frequency[k] < f * 1.01).map(|k| values[k]).fold(0.0f32, f32::max) as f64 / 1e-6).log10() }
#[test]
fn emission_numbers() {
    let rate = 62.5e6;
    let turn = 2.0 * PI / rate;
    let run = |w: &Wave, low| Detected::calculate(w, low, &Stop::new()).unwrap();
    let d = run(&volts(rate, 10000000, 1.0, |k| 0.1 * 2f64.sqrt() * ((turn * 2e6 * k as f64).sin() + (turn * 100e3 * k as f64).sin() + (turn * 20e3 * k as f64).sin())), true);
    assert!(d.low_done && d.high_done);
    for f in [2e6, 100e3, 20e3] { close(100.0, near(&d, &d.quasi_peak, f), 0.6, "sine, quasi-peak"); close(100.0, near(&d, &d.average, f), 0.6, "sine, average"); }
    // CISPR 16: 0.158 µVs a hundred times a second reads 60 dBµV, 1000 a second 4.5 dB more, 20 a second 6.5 dB less.
    let read = [1000.0, 100.0, 20.0].map(|hz| { let every = (rate / hz) as usize; let p = run(&volts(rate, every * ((0.1 * hz) as usize).max(1), 40.0, |k| if k % every == every / 2 { 0.158e-6 * rate } else { 0.0 }), false); near(&p, &p.quasi_peak, 1e6) });
    close(60.0, read[1], 1.5, "pulses at 100 Hz");
    close(4.5, read[0] - read[1], 1.2, "1000 Hz");
    close(-6.5, read[2] - read[1], 1.2, "20 Hz");
    for (expected, s, det, f) in [(66.0, 2, 0, 150e3), (56.0, 2, 0, 1e6), (50.0, 2, 1, 10e6), (79.0, 1, 0, 200e3), (60.0, 1, 1, 1e6), (110.0, 3, 0, 20e3)] { close(expected, emission::limit_at(s, det, f), 1e-6, "limit"); }
    close(80.0, emission::limit_at(3, 0, 149999.0), 0.01, "15");
    assert!(emission::limit_at(3, 1, 20e3).is_nan());
    let e = Emission::new(Arc::new(d), 2);
    assert!(e.failed(0) && e.failed(1) && (e.frequency()[e.worst[0].unwrap()] / 2e6 - 1.0).abs() < 0.01);
    let judge = |w: &Wave| Emission::new(Arc::new(run(w, false)), 2);
    assert_eq!("GEÇTİ", judge(&volts(rate, 2000000, 0.01, |k| 1e-5 * (turn * 1e6 * k as f64).sin())).result(0));
    assert_eq!("EKSİK", judge(&volts(1e7, 1000000, 0.01, |_| 0.0)).result(0));
    let piece = |start: f64, length: f64| judge(&volts(rate, (rate * length).round() as usize, 0.2, |k| { let mains = (2.0 * PI * 50.0 * (start + k as f64 / rate)).sin(); 3e-3 * mains.powi(8) * (turn * 1e6 * k as f64).sin() }));
    for length in [0.001, 0.002, 0.004, 0.019] { for k in 0..5 { let part = piece(k as f64 * 2e-3 - length / 2.0, length); for j in 0..2 { assert_ne!("GEÇTİ", part.result(j), "short record passes: {length} s"); } } }
    assert_eq!("EKSİK", piece(-0.0005, 0.001).result(0));
    assert_eq!("KALDI", piece(0.0045, 0.001).result(0));
    assert_eq!("KALDI", piece(0.0, 0.02).result(0));
}
#[test]
fn big_record_as_text() {
    let n = 1_200_000; // more rows than a page of Excel has
    let r = analyze(Some(make(|t| 300.0 * (314.16 * t).sin(), n, 1e-7, 100.0, 1, "V", 0.0)), Some(make(|t| 5.0 * (314.16 * t).sin(), n, 1e-7, 2.0, 2, "A", 0.0)), None).unwrap();
    let file = std::env::temp_dir().join(format!("rigol-power-big-{}.csv", std::process::id()));
    rigol_power::excel::save_text(&file, &r, 0, r.points, &|_| {}).unwrap();
    let text = std::fs::read_to_string(&file).unwrap();
    std::fs::remove_file(&file).unwrap();
    let rows: Vec<&str> = text.trim_end().lines().skip_while(|l| !l.contains("(s)")).skip(1).collect();
    assert_eq!(n, rows.len());
    let split = if rows[0].contains(';') { ';' } else { ',' };
    for k in [0, 1, 777_777, n - 1] {
        let f: Vec<f64> = rows[k].split(split).map(|x| x.replace(',', ".").parse().unwrap()).collect();
        close(k as f64 * 1e-7, f[0], 1e-9, "time");
        close(300.0 * (314.16 * k as f64 * 1e-7).sin(), f[1], 0.02, "voltage");
        close(f[1] * f[2], f[3], 0.01, "power");
    }
}
