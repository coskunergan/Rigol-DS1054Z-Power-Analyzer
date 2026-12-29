//! A measurement on disk: the samples as the scope delivered them, not the results. Opening calculates again. The format
//! (.rpa) is that of the C# program, so files can be exchanged.

use crate::i18n::t;
use crate::power::{PowerResult, SignalResult};
use crate::wave::{Error, Result, Wave};
use chrono::{Duration, NaiveDate, NaiveDateTime};
use flate2::{read::GzDecoder, write::GzEncoder, Compression};
use std::fs::File;
use std::io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write};
use std::path::Path;
use std::sync::Arc;

pub const EXTENSION: &str = "rpa";
const MAGIC: &[u8; 12] = b"RigolPower1\n";
const BLOCK: usize = 1 << 20;
const MOST_POINTS: usize = 200_000_000;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Kind { Power, Efficiency, ThreePhase, Spectrum }
const KINDS: [(&str, Kind); 4] = [("Power", Kind::Power), ("Efficiency", Kind::Efficiency), ("ThreePhase", Kind::ThreePhase), ("Spectrum", Kind::Spectrum)];

/// One record: two channels (one may be missing) or four; for a spectrum every channel at its own place, any may be missing.
#[derive(Debug, Clone)]
pub struct Part { pub slot: usize, pub taken: NaiveDateTime, pub mode: String, pub device: String, pub demo: bool, pub waves: Vec<Option<Arc<Wave>>> }
impl Part {
    pub fn new(slot: usize, r: &PowerResult, waves: Vec<Option<Arc<Wave>>>) -> Part { Part { slot, taken: r.taken, mode: r.mode.clone(), device: r.device.clone(), demo: r.demo, waves } }
    pub fn of(slot: usize, r: &PowerResult, signals: &[&Option<SignalResult>]) -> Part { Part::new(slot, r, signals.iter().map(|s| s.as_ref().map(|s| s.wave.clone())).collect()) }
    /// Gives a result that was calculated again its origin back.
    pub fn mark(&self, r: &mut PowerResult) { r.taken = self.taken; r.mode = self.mode.clone(); r.device = self.device.clone(); r.demo = self.demo; r.opened = true; }
    pub fn present(&self) -> Vec<Arc<Wave>> { self.waves.iter().flatten().cloned().collect() }
}
#[derive(Debug, Clone)]
pub struct Saved { pub kind: Kind, pub parts: Vec<Part> }

/// The file appears only when it is complete.
pub fn finish(file: &Path, write: impl FnOnce(&mut File) -> Result<()>) -> Result<()> {
    let mut half = file.as_os_str().to_owned();
    half.push(".tmp");
    let half = Path::new(&half);
    let work = || -> Result<()> { let mut f = File::create(half)?; write(&mut f)?; f.sync_all()?; Ok(std::fs::rename(half, file)?) };
    let r = work();
    if r.is_err() { let _ = std::fs::remove_file(half); }
    r
}

// .NET counts 100 ns from the year 1.
fn epoch() -> NaiveDateTime { NaiveDate::from_ymd_opt(1, 1, 1).unwrap().and_hms_opt(0, 0, 0).unwrap() }
fn ticks(time: NaiveDateTime) -> i64 { let d = time - epoch(); d.num_seconds() * 10_000_000 + (d.subsec_nanos() / 100) as i64 }
fn from_ticks(n: i64) -> Option<NaiveDateTime> { if n < 0 { return None; } epoch().checked_add_signed(Duration::seconds(n / 10_000_000) + Duration::nanoseconds(n % 10_000_000 * 100)) }

struct Out<W: Write>(W);
impl<W: Write> Out<W> {
    fn int(&mut self, v: usize) -> Result<()> { Ok(self.0.write_all(&(v as i32).to_le_bytes())?) }
    fn flag(&mut self, v: bool) -> Result<()> { Ok(self.0.write_all(&[v as u8])?) }
    fn text(&mut self, s: &str) -> Result<()> {
        let mut n = s.len();
        while n >= 0x80 { self.0.write_all(&[n as u8 | 0x80])?; n >>= 7; }
        self.0.write_all(&[n as u8])?;
        Ok(self.0.write_all(s.as_bytes())?)
    }
}

impl Saved {
    pub fn save(&self, file: &Path, progress: &dyn Fn(f64)) -> Result<()> {
        finish(file, |f| {
            let all = self.parts.iter().flat_map(|p| p.waves.iter().flatten()).map(|w| w.len()).sum::<usize>().max(1) as f64;
            let mut done = 0;
            f.write_all(MAGIC)?;
            f.write_all(&[0; 8])?; // room for the length of the file, a missing end is not noticed otherwise
            {
            let mut w = Out(BufWriter::with_capacity(1 << 16, GzEncoder::new(&mut *f, Compression::fast())));
            w.text(KINDS.iter().find(|k| k.1 == self.kind).unwrap().0)?;
            w.int(self.parts.len())?;
            for p in &self.parts {
                w.int(p.slot)?;
                w.0.write_all(&ticks(p.taken).to_le_bytes())?;
                w.text(&p.mode)?;
                w.text(&p.device)?;
                w.flag(p.demo)?;
                w.int(p.waves.len())?;
                for v in &p.waves {
                    w.flag(v.is_some())?;
                    let Some(v) = v else { continue };
                    w.int(v.channel)?;
                    w.text(&v.unit)?;
                    for x in [v.step, v.zero, v.interval, v.scale, v.span] { w.0.write_all(&x.to_le_bytes())?; }
                    w.int(v.len())?;
                    for block in v.codes.chunks(BLOCK) {
                        w.0.write_all(&block.iter().flat_map(|c| c.to_le_bytes()).collect::<Vec<u8>>())?;
                        done += block.len();
                        progress(done as f64 / all);
                    }
                }
            }
            let Out(packed) = w;
            packed.into_inner().map_err(|e| Error::from(e.into_error()))?.finish()?;
            }
            let length = f.stream_position()?;
            f.seek(SeekFrom::Start(MAGIC.len() as u64))?;
            f.write_all(&length.to_le_bytes())?;
            Ok(())
        })
    }

    pub fn load(file: &Path, progress: &dyn Fn(f64)) -> Result<Saved> {
        let mut f = File::open(file)?;
        read(&mut f, progress).ok_or_else(|| Error::Other(t("Dosya bir ölçüm kaydı değil veya bozuk.").into()))
    }
}

struct In<R: Read>(R);
impl<R: Read> In<R> {
    fn bytes<const N: usize>(&mut self) -> Option<[u8; N]> { let mut b = [0; N]; self.0.read_exact(&mut b).ok()?; Some(b) }
    fn int(&mut self) -> Option<usize> { usize::try_from(i32::from_le_bytes(self.bytes()?)).ok() }
    fn flag(&mut self) -> Option<bool> { Some(self.bytes::<1>()?[0] != 0) }
    fn real(&mut self) -> Option<f64> { Some(f64::from_le_bytes(self.bytes()?)) }
    fn text(&mut self) -> Option<String> {
        let (mut n, mut shift) = (0usize, 0);
        loop { let [b] = self.bytes()?; n |= (b as usize & 0x7F) << shift; shift += 7; if b < 0x80 { break; } if shift > 21 { return None; } }
        if n > 100_000 { return None; }
        let mut b = vec![0; n];
        self.0.read_exact(&mut b).ok()?;
        String::from_utf8(b).ok()
    }
}
// None means that the file is no measurement or damaged.
fn read(f: &mut File, progress: &dyn Fn(f64)) -> Option<Saved> {
    let length = f.metadata().ok()?.len();
    let mut head = [0; 20];
    f.read_exact(&mut head).ok()?;
    if &head[..12] != MAGIC || u64::from_le_bytes(head[12..].try_into().unwrap()) != length { return None; }
    let mut r = In(GzDecoder::new(BufReader::with_capacity(1 << 16, f)));
    let kind = r.text()?;
    let kind = KINDS.iter().find(|k| k.0 == kind)?.1;
    let parts = r.int()?;
    let channels = if kind == Kind::Power { 2 } else { 4 };
    if parts < 1 || parts > if kind == Kind::Efficiency { 4 } else { 1 } { return None; }
    let mut m = Saved { kind, parts: vec![] };
    let positive = |x: f64| x > 0.0 && x.is_finite();
    for part in 0..parts {
        let mut p = Part { slot: r.int()?, taken: from_ticks(i64::from_le_bytes(r.bytes()?))?, mode: r.text()?, device: r.text()?, demo: r.flag()?, waves: vec![] };
        if p.slot >= 4 || m.parts.iter().any(|o| o.slot == p.slot) || r.int()? != channels { return None; }
        for c in 0..channels {
            if !r.flag()? { p.waves.push(None); continue; }
            let mut v = Wave { channel: r.int()?, unit: r.text()?, step: r.real()?, zero: r.real()?, interval: r.real()?, scale: r.real()?, span: r.real()?, codes: vec![] };
            let n = r.int()?;
            if !(1..=4).contains(&v.channel) || !positive(v.step) || !positive(v.interval) || !positive(v.scale) || !(v.span >= 0.0 && v.span.is_finite()) || !v.zero.is_finite() || n == 0 || n > MOST_POINTS { return None; }
            let mut bytes = vec![0; 2 * BLOCK.min(n)];
            while v.codes.len() < n {
                let now = (n - v.codes.len()).min(BLOCK);
                r.0.read_exact(&mut bytes[..2 * now]).ok()?;
                v.codes.extend(bytes[..2 * now].chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]])));
                progress((part as f64 + (c as f64 + v.codes.len() as f64 / n as f64) / channels as f64) / parts as f64);
            }
            p.waves.push(Some(Arc::new(v)));
        }
        let present = p.present();
        if present.is_empty() || !(channels == 2 || kind == Kind::Spectrum || present.len() == 4) || present.iter().any(|w| w.len() != present[0].len()) { return None; }
        m.parts.push(p);
    }
    // Reading to the end also checks the sum of the compressed data.
    if r.0.read(&mut [0; 1]).ok()? != 0 { return None; }
    Some(m)
}
