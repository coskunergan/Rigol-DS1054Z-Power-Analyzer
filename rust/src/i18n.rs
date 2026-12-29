//! Language and number formats. Turkish source text is the key, English is looked up.

use crate::words::WORDS;
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::OnceLock;

static ENGLISH: AtomicBool = AtomicBool::new(false);

fn words() -> &'static HashMap<&'static str, &'static str> {
    static MAP: OnceLock<HashMap<&'static str, &'static str>> = OnceLock::new();
    MAP.get_or_init(|| WORDS.iter().chain(EXTRA).copied().collect())
}

/// Texts that exist only in this port.
const EXTRA: &[(&str, &str)] = &[
    ("Skopun bellek derinliği bu kanal sayısıyla en çok {0} nokta olabilir.", "With this number of channels the scope takes at most {0} points."),
    ("Canlı görüntü alınamadı:", "No live picture:"),
    ("Kaydı oluşturmak için ffmpeg gerekir.", "ffmpeg is needed for recording."),
    ("Ölçüm sırasında görüntü yenilenmez.", "The picture rests during a measurement."),
    ("Durduruluyor…", "Stopping…"),
    ("Görüntü Modu: RAW dalgaları noktalarından çizer ve en hızlısıdır. BMP ve PNG skopun ekran resmidir. Ek kablo gerekmez.", "Picture Mode: RAW draws the curves from their points and is the fastest. BMP and PNG are screenshots of the scope. No further cable is needed."),
    ("Fareyle Kontrol açıkken menü düğmelerine, açılan listelere, soldaki ölçümlere ve alttaki kanal adlarına tıklayabilirsiniz.", "With Mouse Control on you can click the menu buttons, open lists, the measurements on the left and the channel names at the bottom."),
    ("Tekerlek skopun çok işlevli düğmesini çevirir, tekerleğe basmak seçer. Sağ ve sol sütunda sayfa değiştirir. Skop yaklaşık bir saniyede yanıt verir.", "The wheel turns the multifunction knob of the scope, pressing it selects. Over the right and left column it changes the page. The scope answers after about a second."),
    ("Görüntü ve tuş komutları aynı kablodan gider.", "Picture and key commands share one cable."),
    ("kare/dk", "frames/min"),
    ("Görüntü Modu", "Picture Mode"),
];

pub fn set_english(on: bool) { ENGLISH.store(on, Ordering::Relaxed); }
pub fn english() -> bool { ENGLISH.load(Ordering::Relaxed) }
pub fn knows(text: &str) -> bool { words().contains_key(text) }

pub fn t(text: &str) -> &str {
    if !english() { return text; }
    words().get(text).copied().unwrap_or(text)
}
/// Translates and fills {0}, {1}, …
pub fn tf(text: &str, args: &[&str]) -> String {
    let mut s = t(text).to_string();
    for (k, a) in args.iter().enumerate() { s = s.replace(&format!("{{{k}}}"), a); }
    s
}

pub fn decimal() -> char { if english() { '.' } else { ',' } }
fn local(s: String) -> String { if english() { s } else { s.replace('.', ",") } }

/// .NET rounds a half away from zero where Rust rounds to even; the factor lifts exact halves.
fn lifted(v: f64) -> f64 { v * (1.0 + 2.0 * f64::EPSILON) }
fn no_minus_zero(s: String) -> String { if s.starts_with('-') && s.chars().all(|c| matches!(c, '-' | '0' | '.')) { s[1..].to_string() } else { s } }

/// Like ToString("0.00"): always this many decimals.
pub fn fixed(v: f64, decimals: usize) -> String { local(no_minus_zero(format!("{:.*}", decimals, lifted(v)))) }
/// Like ToString("0.###"): at most this many decimals.
pub fn short(v: f64, decimals: usize) -> String { local(plain(v, decimals)) }
/// The same with a decimal point, for commands and files.
pub fn plain(v: f64, decimals: usize) -> String {
    let mut s = no_minus_zero(format!("{:.*}", decimals, lifted(v)));
    if s.contains('.') { s.truncate(s.trim_end_matches('0').trim_end_matches('.').len()); }
    no_minus_zero(s)
}
/// Like ToString("N0"): groups of three digits.
pub fn group(n: i64) -> String {
    let digits = n.unsigned_abs().to_string();
    let mark = if english() { ',' } else { '.' };
    let mut s = String::new();
    for (k, c) in digits.chars().enumerate() { if k > 0 && (digits.len() - k) % 3 == 0 { s.push(mark); } s.push(c); }
    if n < 0 { format!("-{s}") } else { s }
}
/// Like ToString("G8"): significant digits, short exponent.
pub fn general(v: f64, digits: usize) -> String {
    if v == 0.0 || !v.is_finite() { return if v == 0.0 { "0".into() } else { String::new() }; }
    let e = format!("{:.*e}", digits - 1, v);
    let (m, x) = e.split_once('e').unwrap();
    let x: i32 = x.parse().unwrap();
    if x < -5 || x >= digits as i32 {
        let m = if m.contains('.') { m.trim_end_matches('0').trim_end_matches('.') } else { m };
        return format!("{m}E{}{:02}", if x < 0 { '-' } else { '+' }, x.abs());
    }
    let s = format!("{:.*}", (digits as i32 - 1 - x).max(0) as usize, v);
    if s.contains('.') { s.trim_end_matches('0').trim_end_matches('.').to_string() } else { s }
}

/// Values with SI prefixes.
pub mod units {
    use super::{fixed, short};
    const PREFIXES: [&str; 8] = ["p", "n", "µ", "m", "", "k", "M", "G"];
    fn step(size: f64) -> i32 { ((size.log10() / 3.0 + 1e-9).floor() as i32).clamp(-4, 3) }
    /// Four digits that keep their count, so that a running value does not jump about.
    pub fn four(value: f64, unit: &str) -> String {
        if !value.is_finite() { return "—".into(); }
        if value.abs() < 1e-12 { return format!("0 {unit}"); }
        let step = step(value.abs() * 1.00005);
        let shown = value / 1000f64.powi(step);
        let size = shown.abs() * 1.00005;
        format!("{} {}{}", fixed(shown, if size >= 100.0 { 1 } else if size >= 10.0 { 2 } else { 3 }), PREFIXES[(step + 4) as usize], unit)
    }
    pub fn format(value: f64, unit: &str) -> String {
        if value == 0.0 || !value.is_finite() { return format!("{} {unit}", if value == 0.0 { "0" } else { "—" }); }
        let step = step(value.abs());
        format!("{} {}{}", short(value / 1000f64.powi(step), 3), PREFIXES[(step + 4) as usize], unit)
    }
}
