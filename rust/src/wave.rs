//! Samples of one channel and the errors of the program.

use crate::i18n::{t, tf};
use std::fmt;

#[derive(Debug, Clone, PartialEq)]
pub enum Error {
    /// The reply is not what was asked for. The link itself still works.
    Garbled,
    /// A channel that is off has no samples.
    ChannelOff(usize),
    Cancelled,
    Timeout(String),
    /// The link is broken; the text is for the user.
    Link(String),
    Other(String),
}
impl fmt::Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter) -> fmt::Result {
        match self {
            Error::Garbled => f.write_str(t("Skoptan beklenmeyen veri geldi.")),
            Error::ChannelOff(c) => f.write_str(&tf("CH{0} skopta kapalı.", &[&c.to_string()])),
            Error::Cancelled => f.write_str(t("İptal")),
            Error::Timeout(s) | Error::Link(s) | Error::Other(s) => f.write_str(s),
        }
    }
}
impl std::error::Error for Error {}
impl From<std::io::Error> for Error {
    fn from(e: std::io::Error) -> Self { Error::Other(file_reason(&e)) }
}
pub type Result<T> = std::result::Result<T, Error>;

/// One short sentence about a file error.
pub fn file_reason(e: &std::io::Error) -> String {
    use std::io::ErrorKind::*;
    match e.kind() {
        PermissionDenied => t("Dosyaya yazma izni yok.").into(),
        NotFound => t("Dosya veya klasör bulunamadı.").into(),
        StorageFull => t("Disk dolu.").into(),
        _ => format!("{} {}", t("Dosyaya erişilemedi."), e),
    }
}

/// Stops a worker from the window.
#[derive(Clone, Default)]
pub struct Stop(std::sync::Arc<std::sync::atomic::AtomicBool>);
impl Stop {
    pub fn new() -> Self { Self::default() }
    pub fn cancel(&self) { self.0.store(true, std::sync::atomic::Ordering::Relaxed); }
    pub fn cancelled(&self) -> bool { self.0.load(std::sync::atomic::Ordering::Relaxed) }
    pub fn check(&self) -> Result<()> { if self.cancelled() { Err(Error::Cancelled) } else { Ok(()) } }
}

/// Kept in the form of the scope: 16 bit from a DHO, 8 bit from a DS1000Z.
#[derive(Debug, Clone, Default)]
pub struct Wave {
    pub channel: usize,
    pub codes: Vec<u16>,
    pub step: f64,
    pub zero: f64,
    pub interval: f64,
    pub scale: f64,
    /// Seconds on the screen of the scope; the record can be longer.
    pub span: f64,
    pub unit: String,
}
impl Wave {
    #[inline]
    pub fn at(&self, i: usize) -> f64 { (self.codes[i] as f64 - self.zero) * self.step }
    pub fn len(&self) -> usize { self.codes.len() }
    pub fn is_empty(&self) -> bool { self.codes.is_empty() }
    /// 7500 on a DHO (20 V/div gives 2.667 mV per code), 25 on a DS1000Z. It follows from scale and step, so files keep the format of the C# program.
    pub fn per_div(&self) -> f64 { if self.scale > 0.0 && self.step > 0.0 { self.scale / self.step } else { 7500.0 } }
    pub fn eight_bit(&self) -> bool { self.per_div() < 200.0 }
    /// The highest code; a sample there was cut off.
    pub fn top(&self) -> u16 { if self.eight_bit() { 255 } else { u16::MAX } }
    /// Divisions across the screen.
    pub fn divisions(&self) -> f64 { if self.eight_bit() { 12.0 } else { 10.0 } }
    pub fn limits(&self) -> (u16, u16) { self.codes.iter().fold((u16::MAX, 0), |(a, b), &c| (a.min(c), b.max(c))) }
    pub fn clipped(&self) -> bool { let (low, high) = self.limits(); low == 0 || high == self.top() }
    /// The preamble has ten fields: format, type, points, count, x step, x origin, x reference, y step, y origin, y reference.
    pub fn from_preamble(preamble: &str, codes: Vec<u16>) -> Result<Wave> {
        let f: Vec<&str> = preamble.split(',').collect();
        if f.len() < 10 || codes.is_empty() { return Err(Error::Garbled); }
        let n = |i: usize| f[i].trim().parse::<f64>().map_err(|_| Error::Garbled);
        let w = Wave { codes, interval: n(4)?, step: n(7)?, zero: n(8)? + n(9)?, ..Default::default() };
        if !(w.interval > 0.0 && w.step > 0.0 && w.interval.is_finite() && w.step.is_finite() && w.zero.is_finite()) { return Err(Error::Garbled); }
        Ok(w)
    }
}
