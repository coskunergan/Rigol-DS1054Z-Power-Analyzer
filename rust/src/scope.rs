//! SCPI access to the scope over the network: TCP port 5555.

use crate::i18n::{t, tf};
use crate::wave::{Error, Result, Stop};
use std::collections::VecDeque;
use std::io::{Read, Write};
use std::net::{Ipv4Addr, SocketAddr, TcpStream, ToSocketAddrs};
use std::sync::atomic::{AtomicUsize, Ordering::Relaxed};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

pub const PORT: u16 = 5555;

/// Line based SCPI link. Not shared between threads; ScopeClient serializes access.
pub trait Transport: Send {
    fn send(&mut self, command: &str) -> Result<()>;
    fn read_line(&mut self) -> Result<String>;
    /// Reads a binary block ("#", digit count, length, data, line end).
    fn read_block(&mut self) -> Result<Vec<u8>>;
    /// Throws away replies that nobody asked for on this link.
    fn discard_pending(&mut self);
    /// Milliseconds without any data before a read fails.
    fn set_read_timeout(&mut self, milliseconds: u64);
}

pub struct TcpTransport {
    stream: TcpStream,
    timeout: Duration,
    buffer: Vec<u8>,
    start: usize,
    end: usize,
    // Some models lose replies when a question arrives before the last one is answered. So only one question is under way; what follows it waits here.
    later: VecDeque<String>,
    asked: bool,
    // A read ends when nothing comes for the timeout; this ends one that comes too slowly or never ends.
    until: Instant,
}
/// Longer than any reply; a scope that announces more has lost its place.
const LONGEST_LINE: usize = 1 << 16;
const LONGEST_BLOCK: usize = 1 << 26;
impl TcpTransport {
    /// Host as "192.168.1.50" or "name" or "host:port".
    pub fn open(host: &str, connect: u64, read: u64) -> Result<TcpTransport> {
        let silent = || Error::Timeout(t("Skop yanıt vermedi. IP adresini ve ağ bağlantısını kontrol edin.").into());
        let (name, port) = match host.rsplit_once(':') { Some((h, p)) if p.parse::<u16>().is_ok() => (h, p.parse().unwrap()), _ => (host, PORT) };
        let address: SocketAddr = (name, port).to_socket_addrs().ok().and_then(|mut a| a.find(|a| a.is_ipv4())).ok_or_else(|| Error::Link(t("Skop bulunamadı, IP adresini kontrol edin.").into()))?;
        let stream = TcpStream::connect_timeout(&address, Duration::from_millis(connect)).map_err(|e| match e.kind() {
            std::io::ErrorKind::NetworkUnreachable => Error::Link(t("Ağ bağlantısı yok.").into()),
            std::io::ErrorKind::ConnectionRefused => Error::Link(t("Skop bulunamadı, IP adresini kontrol edin.").into()),
            _ => silent(),
        })?;
        let timeout = Duration::from_millis(read);
        let set = |s: &TcpStream| -> std::io::Result<()> { s.set_nodelay(true)?; s.set_read_timeout(Some(timeout))?; s.set_write_timeout(Some(timeout)) };
        set(&stream).map_err(|_| broken())?;
        Ok(TcpTransport { stream, timeout, buffer: vec![0; 65536], start: 0, end: 0, later: VecDeque::new(), asked: false, until: Instant::now() })
    }
    fn send_next(&mut self) -> Result<()> {
        if self.asked || self.later.is_empty() { return Ok(()); }
        let mut text = String::new();
        while !self.asked { let Some(line) = self.later.pop_front() else { break }; self.asked = line.contains('?'); text += &line; text.push('\n'); }
        self.stream.write_all(text.as_bytes()).map_err(|_| broken())
    }
    fn answered(&mut self) -> Result<()> { self.asked = false; self.send_next() }
    fn fill(&mut self) -> Result<()> { self.start = 0; self.end = 0; self.end = receive(&mut self.stream, &mut self.buffer)?; self.in_time() }
    fn in_time(&self) -> Result<()> { if Instant::now() < self.until { Ok(()) } else { Err(Error::Timeout(t("Skop yanıt vermedi.").into())) } }
    /// Time for a reply of this many bytes, at a rate far below that of the slowest scope.
    fn allow(&mut self, bytes: usize) { self.until = Instant::now() + 3 * self.timeout + Duration::from_secs_f64(bytes as f64 / 20e3); }
    fn byte(&mut self) -> Result<u8> { if self.start == self.end { self.fill()?; } self.start += 1; Ok(self.buffer[self.start - 1]) }
    fn waiting(&mut self) -> bool {
        let _ = self.stream.set_nonblocking(true);
        let there = matches!(self.stream.peek(&mut [0]), Ok(n) if n > 0);
        let _ = self.stream.set_nonblocking(false);
        there
    }
}
fn broken() -> Error { Error::Link(t("Skop bağlantısı koptu.").into()) }
fn receive(stream: &mut TcpStream, target: &mut [u8]) -> Result<usize> {
    loop {
        return match stream.read(target) {
            Ok(0) => Err(Error::Link(t("Skop bağlantıyı kapattı.").into())),
            Ok(n) => Ok(n),
            Err(e) => match e.kind() {
                std::io::ErrorKind::Interrupted => continue,
                std::io::ErrorKind::WouldBlock | std::io::ErrorKind::TimedOut => Err(Error::Timeout(t("Skop yanıt vermedi.").into())),
                _ => Err(broken()),
            },
        };
    }
}
impl Transport for TcpTransport {
    fn send(&mut self, command: &str) -> Result<()> { self.later.extend(command.split('\n').map(String::from)); self.send_next() }
    fn read_line(&mut self) -> Result<String> {
        let mut line = Vec::new();
        self.allow(0);
        loop {
            match self.byte()? {
                b'\n' if line.iter().all(u8::is_ascii_whitespace) => line.clear(), // a DS1104Z puts an empty line after "measure error!"
                b'\n' => { self.answered()?; return Ok(String::from_utf8_lossy(&line).trim().to_string()); }
                _ if line.len() >= LONGEST_LINE => return Err(Error::Garbled),
                c => line.push(c),
            }
        }
    }
    fn read_block(&mut self) -> Result<Vec<u8>> {
        self.allow(0);
        let digits = if self.byte()? == b'#' { self.byte()?.wrapping_sub(b'0') } else { 0 };
        if !(1..=9).contains(&digits) { return Err(Error::Garbled); }
        let mut length = 0usize;
        for _ in 0..digits { let d = self.byte()?.wrapping_sub(b'0'); if d > 9 { return Err(Error::Garbled); } length = length * 10 + d as usize; }
        if length > LONGEST_BLOCK { return Err(Error::Garbled); }
        self.allow(length);
        let mut data = vec![0; length];
        let mut at = length.min(self.end - self.start);
        data[..at].copy_from_slice(&self.buffer[self.start..self.start + at]);
        self.start += at;
        while at < length { at += receive(&mut self.stream, &mut data[at..])?; self.in_time()?; }
        self.byte()?;
        if self.later.is_empty() && (self.end > self.start || self.waiting()) { return Err(Error::Garbled); } // more than was announced
        self.answered()?;
        Ok(data)
    }
    fn discard_pending(&mut self) {
        self.later.clear();
        self.asked = false;
        std::thread::sleep(Duration::from_millis(30));
        let _ = self.stream.set_read_timeout(Some(Duration::from_millis(80)));
        let all = Instant::now();
        while all.elapsed().as_secs() < 5 && matches!(self.stream.read(&mut self.buffer), Ok(n) if n > 0) {}
        let _ = self.stream.set_read_timeout(Some(self.timeout));
        self.start = 0;
        self.end = 0;
    }
    fn set_read_timeout(&mut self, ms: u64) { self.timeout = Duration::from_millis(ms); let _ = self.stream.set_read_timeout(Some(self.timeout)); }
}

#[derive(Debug, Clone, Default)]
pub struct Identity { pub maker: String, pub model: String, pub serial: String, pub version: String }
impl Identity {
    pub fn parse(reply: &str) -> Result<Identity> {
        let p: Vec<&str> = reply.split(',').map(str::trim).collect();
        if p.len() < 4 || !p[0].to_uppercase().contains("RIGOL") { return Err(Error::Other(format!("{} {reply}", t("Bu adresteki cihaz bir Rigol skop değil:")))); }
        // A DS1054Z with the 100 MHz option calls itself DS1104Z. It is the same scope, so the name on its front is shown.
        let model = if p[1] == "DS1104Z" { "DS1054Z" } else { p[1] };
        Ok(Identity { maker: p[0].into(), model: model.into(), serial: p[2].into(), version: p[3].into() })
    }
    fn number(&self) -> String { self.model.chars().skip_while(|c| !c.is_ascii_digit()).take_while(char::is_ascii_digit).collect() }
    /// DS1000Z and MSO1000Z: 8 bit samples, twelve divisions, reads of 250000 points.
    pub fn z(&self) -> bool { let n = self.number(); (self.model.starts_with("DS1") || self.model.starts_with("MSO1")) && self.model[self.model.find(&n).unwrap_or(0) + n.len()..].starts_with('Z') }
    /// Rigol encodes the channel count in the last digit of the model number (DS1054Z = 4, DS1202Z = 2).
    pub fn channel_count(&self) -> usize { if self.number().ends_with('2') { 2 } else { 4 } }
    pub fn divisions(&self) -> f64 { if self.z() { 12.0 } else { 10.0 } }
    /// The most points one read may ask for. DS1000Z: programming guide, :WAVeform:DATA?.
    pub fn chunk(&self) -> usize { if self.z() { 250_000 } else { 1_000_000 } }
    /// DHO800 and DHO900.
    pub fn small(&self) -> bool { let n = self.number(); self.model.starts_with("DHO") && n.len() == 3 && (n.starts_with('8') || n.starts_with('9')) }
    fn hdo(&self) -> bool { self.model.starts_with("HDO") }
    /// Memory depths by number of active channels. DS1000Z: programming guide, :ACQuire:MDEPth. The others as Fırat Deveci measured them.
    pub fn depth_options(&self, enabled: usize) -> Vec<usize> {
        if self.z() { return match enabled { 0 | 1 => vec![12_000, 120_000, 1_200_000, 12_000_000, 24_000_000], 2 => vec![6_000, 60_000, 600_000, 6_000_000, 12_000_000], _ => vec![3_000, 30_000, 300_000, 3_000_000, 6_000_000] }; }
        let n = self.number();
        let known = n.starts_with('1') && n.len() == 4 || self.small();
        let less = self.hdo() || self.small();
        let most = if !known { 10_000_000 } else { [100_000_000, 50_000_000, 25_000_000][if enabled <= 1 { 0 } else if enabled == 2 { 1 } else { 2 }] / if less { 2 } else { 1 } };
        let most = if less && enabled > 2 { 10_000_000 } else { most };
        [100_000, 1_000_000, 10_000_000, 25_000_000, 50_000_000, 100_000_000].into_iter().filter(|&d| d <= most).collect()
    }
    /// The depth to ask for with this many channels on. A DS1000Z has an own row of depths for each number of channels; the place in the row counts.
    pub fn fit_depth(&self, wanted: usize, enabled: usize) -> usize {
        let own = self.depth_options(enabled);
        if !self.z() || own.contains(&wanted) { return wanted; }
        for other in [2, 1, 4] { if let Some(k) = self.depth_options(other).iter().position(|&d| d == wanted) { return own[k]; } }
        own.iter().rev().copied().find(|&d| d <= wanted).unwrap_or(own[0])
    }
    /// The scope has no command for the sampling rate; it takes the fastest one with which the memory covers the screen.
    pub fn rate_for(&self, depth: usize, time_scale: f64, channels: usize) -> f64 {
        const SMALL: [f64; 14] = [1.25e9, 6.25e8, 3.125e8, 1.5625e8, 6.25e7, 3.125e7, 1.25e7, 6.25e6, 2.5e6, 1.25e6, 5e5, 2.5e5, 1.25e5, 1e5];
        let by = |a: f64, b: f64, c: f64| if channels <= 1 { a } else if channels == 2 { b } else { c };
        let needed = depth as f64 / (self.divisions() * time_scale) * (1.0 + 1e-9);
        if self.z() { return z_rate(depth, time_scale, channels).unwrap_or(needed.min(by(1e9, 5e8, 2.5e8))); }
        if self.small() { let top = by(1.25e9, 6.25e8, 3.125e8); return SMALL.into_iter().find(|&r| r <= top && r <= needed).unwrap_or(needed); }
        if !self.hdo() { return needed.min(by(2e9, 1e9, 5e8)); }
        let most = by(1e9, 1e9, 5e8);
        if let Some(r) = [1e9, 5e8, 2.5e8, 1.25e8, 5e7, 1e7].into_iter().find(|&r| r <= most && r <= needed) { return r; }
        let unit = 10f64.powf(needed.log10().floor());
        [5.0, 2.0, 1.0].into_iter().find(|f| f * unit <= needed).unwrap_or(1.0) * unit
    }
}
/// Megasamples per second as measured on a DS1104Z (firmware 00.04.04.SP4) from 1 µs/div to 100 ms/div with examples/rates.rs. The
/// guide does not tell that the scope often stays below what the memory allows; the record is then longer than the screen.
const Z_RATES: [[[f64; 5]; 16]; 3] = [
    [[500., 1000., 1000., 1000., 1000.], [250., 1000., 1000., 1000., 1000.], [125., 1000., 1000., 1000., 1000.], [50., 500., 1000., 1000., 1000.], [25., 250., 1000., 1000., 1000.], [10., 125., 1000., 1000., 1000.], [10., 50., 500., 1000., 1000.], [5., 25., 250., 1000., 1000.],
     [2., 10., 125., 1000., 1000.], [1., 10., 50., 500., 500.], [0.5, 5., 25., 250., 250.], [0.2, 2., 10., 125., 125.], [0.1, 1., 10., 50., 50.], [0.05, 0.5, 5., 25., 50.], [0.02, 0.2, 2., 10., 25.], [0.01, 0.1, 1., 10., 10.]],
    [[250., 500., 500., 500., 500.], [125., 500., 500., 500., 500.], [50., 500., 500., 500., 500.], [50., 250., 500., 500., 500.], [25., 125., 500., 500., 500.], [10., 50., 500., 500., 500.], [5., 50., 250., 500., 500.], [2.5, 25., 125., 500., 500.],
     [1., 10., 50., 500., 500.], [0.5, 5., 25., 250., 250.], [0.25, 2.5, 25., 125., 125.], [0.1, 1., 10., 50., 50.], [0.05, 0.5, 5., 25., 25.], [0.025, 0.25, 2.5, 25., 25.], [0.01, 0.1, 1., 10., 10.], [0.005, 0.05, 0.5, 5., 10.]],
    [[250., 250., 250., 250., 250.], [125., 250., 250., 250., 250.], [50., 250., 250., 250., 250.], [25., 250., 250., 250., 250.], [12.5, 125., 250., 250., 250.], [5., 50., 250., 250., 250.], [2.5, 25., 250., 250., 250.], [1.25, 12.5, 125., 250., 250.],
     [0.5, 5., 50., 250., 250.], [0.25, 2.5, 25., 250., 250.], [0.125, 1.25, 12.5, 125., 125.], [0.05, 0.5, 5., 50., 50.], [0.025, 0.25, 2.5, 25., 25.], [0.0125, 0.125, 1.25, 12.5, 12.5], [0.005, 0.05, 0.5, 5., 5.], [0.0025, 0.025, 0.25, 2.5, 5.]],
];
fn z_rate(depth: usize, time_scale: f64, channels: usize) -> Option<f64> {
    let group = channels.clamp(1, 3) - 1;
    let column = Identity { model: "DS1054Z".into(), ..Default::default() }.depth_options(channels).iter().position(|&d| d == depth)?;
    let place = (time_scale / 1e-6).log10() * 3.0; // 1, 2 and 5 lie almost a third of a decade apart
    let row = place.round();
    let nominal = [1.0, 2.0, 5.0][(row.rem_euclid(3.0)) as usize] * 10f64.powf((row / 3.0).floor()) * 1e-6;
    if !(0.0..16.0).contains(&row) || (time_scale / nominal - 1.0).abs() > 1e-3 { return None; }
    Some(Z_RATES[group][row as usize][column] * 1e6)
}
/// Start of a suggested file name, from the model the scope reports.
pub fn file_prefix(model: &str) -> String {
    let mut name = String::new();
    for c in model.chars() { if c.is_ascii_alphanumeric() || c == '-' { name.push(c); } else if !name.ends_with('_') { name.push('_'); } }
    let name = name.trim_matches('_');
    format!("{}_", if name.is_empty() { "Rigol" } else { name })
}

#[derive(Debug, Clone, Default)]
pub struct ChannelState { pub number: usize, pub enabled: bool, pub inverted: bool, pub scale: f64, pub offset: f64, pub probe: f64, pub unit: String, pub coupling: String, pub bandwidth: String }
pub fn unit_symbol(reply: &str) -> &'static str { let v = reply.to_uppercase(); if v.starts_with("VOLT") { "V" } else if v.starts_with("AMP") { "A" } else if v.starts_with("WATT") { "W" } else { "?" } }
pub fn is_on(reply: &str) -> bool { reply == "1" || reply.eq_ignore_ascii_case("ON") }

#[derive(Debug, Clone, Default)]
pub struct ScopeState { pub channels: Vec<ChannelState>, pub depth: usize, pub auto_depth: bool, pub sample_rate: f64, pub time_scale: f64, pub acquire_type: String, pub trigger: String }
impl ScopeState {
    pub fn enabled_count(&self) -> usize { self.channels.iter().filter(|c| c.enabled).count() }
    pub fn acquiring(&self) -> bool { matches!(self.trigger.as_str(), "TD" | "AUTO" | "RUN") }
}

pub fn number(command: &str, reply: &str) -> Result<f64> {
    reply.trim().parse::<f64>().map_err(|_| Error::Link(format!("{} {command} → {reply}", t("Skop yanıtı sayıya çevrilemedi:"))))
}

pub type Traffic = Arc<dyn Fn(bool, &str) + Send + Sync>;
struct Link { transport: Option<Box<dyn Transport>>, faulted: bool }

/// Blocking, serialized SCPI access. Call from a worker thread.
pub struct ScopeClient {
    link: Mutex<Link>,
    pub identity: Identity,
    traffic: Traffic,
    /// The channel whose curve on the screen is ready to be read, or 0. Only changed while the link is held.
    curve: AtomicUsize,
}
impl ScopeClient {
    pub fn new(mut transport: Box<dyn Transport>, traffic: Traffic) -> Result<ScopeClient> {
        // The scope delivers replies left over from an abandoned link to the next one. Skip them until something shaped like an identity (four comma separated fields) arrives.
        let mut first = || -> Result<String> {
            traffic(true, "*IDN?");
            transport.send("*IDN?")?;
            let mut reply = transport.read_line()?;
            for _ in 0..200 { if reply.split(',').count() >= 4 { break; } reply = transport.read_line()?; }
            traffic(false, &reply);
            Ok(reply)
        };
        // The scope accepts further TCP links but answers only one of them at a time.
        let reply = first().map_err(|e| match e { Error::Timeout(_) | Error::Link(_) => Error::Link(t("Skop yanıt vermiyor. Başka bir program skopa bağlı olabilir.").into()), e => e })?;
        let identity = Identity::parse(&reply)?;
        transport.discard_pending();
        Ok(ScopeClient { link: Mutex::new(Link { transport: Some(transport), faulted: false }), identity, traffic, curve: AtomicUsize::new(0) })
    }
    /// Address of a scope, or "Demo Skop".
    pub fn open(address: &str, traffic: Traffic) -> Result<ScopeClient> {
        let transport: Box<dyn Transport> = if is_demo(address) { Box::new(crate::demo::DemoTransport::new()) } else { Box::new(TcpTransport::open(address, 3000, 3000)?) };
        ScopeClient::new(transport, traffic)
    }

    // A failed exchange can leave a late reply in the stream, which would then answer the next question. The link is therefore never reused after an error.
    fn exchange<T>(&self, work: impl FnOnce(&mut dyn Transport) -> Result<T>) -> Result<T> {
        // After a panic in the middle of an exchange nobody knows which replies are still under way.
        let mut link = self.link.lock().unwrap_or_else(|e| { let mut l = e.into_inner(); l.faulted = true; l });
        let link = &mut *link;
        let closed = || Error::Link(t("Skop bağlantısı kapalı.").into());
        if link.faulted { return Err(closed()); }
        let r = work(link.transport.as_mut().ok_or_else(closed)?.as_mut());
        if r.is_err() { link.faulted = true; }
        r
    }
    pub fn send(&self, command: &str) -> Result<()> { self.exchange(|l| { (self.traffic)(true, &command.replace('\n', " ; ")); l.send(command) }) }
    pub fn query(&self, command: &str) -> Result<String> { Ok(self.query_all(&[command.to_string()])?.remove(0)) }
    /// Sends all questions in one go.
    pub fn query_all(&self, commands: &[String]) -> Result<Vec<String>> {
        self.exchange(|l| {
            for c in commands { (self.traffic)(true, c); }
            l.send(&commands.join("\n"))?;
            commands.iter().map(|_| { let r = l.read_line()?; (self.traffic)(false, &r); Ok(r) }).collect()
        })
    }
    pub fn query_number(&self, command: &str) -> Result<f64> { number(command, &self.query(command)?) }
    /// The depth, or None when the scope chooses it itself.
    pub fn query_depth(&self) -> Result<Option<usize>> { let r = self.query(":ACQuire:MDEPth?")?; if r.eq_ignore_ascii_case("AUTO") { Ok(None) } else { Ok(Some(number(":ACQuire:MDEPth?", &r)? as usize)) } }
    /// The scope's screen as a PNG file, about half a second.
    pub fn read_screen(&self) -> Result<Vec<u8>> {
        let ask = if self.identity.z() { ":DISPlay:DATA? ON,OFF,PNG" } else { ":DISPlay:DATA?" };
        self.exchange(|l| {
            (self.traffic)(true, ask);
            l.send(ask)?;
            let data = l.read_block()?;
            (self.traffic)(false, &format!("PNG, {} B", data.len()));
            if data.starts_with(&[0x89, b'P', b'N', b'G']) { Ok(data) } else { Err(Error::Garbled) }
        })
    }
    /// The scope's screen as quickly as it gives it: a DS1000Z needs 0.48 s for a BMP and 0.70 s for a PNG, which it has to pack first.
    pub fn read_picture(&self) -> Result<Vec<u8>> {
        if !self.identity.z() { return self.read_screen(); }
        self.exchange(|l| {
            let ask = ":DISPlay:DATA? ON,OFF,BMP24";
            (self.traffic)(true, ask);
            l.send(ask)?;
            let data = l.read_block()?;
            (self.traffic)(false, &format!("BMP, {} B", data.len()));
            Ok(data)
        })
    }
    /// The 1200 points of a curve on the screen of a DS1000Z, or none when the channel is off.
    pub fn read_curve(&self, channel: usize) -> Result<Option<Vec<u8>>> {
        self.exchange(|l| {
            let ask = |l: &mut dyn Transport, c: &str| -> Result<String> { l.send(c)?; l.read_line() };
            // Waiting for the curve of a channel that is off would cost the link.
            if !is_on(&ask(l, &format!(":CHANnel{channel}:DISPlay?"))?) { return Ok(Ok(None)); }
            let ready = self.curve.swap(0, Relaxed);
            if ready == 0 {
                l.send(":WAVeform:FORMat BYTE\n:WAVeform:MODE RAW\n:WAVeform:MODE NORMal\n:WAVeform:STARt 1\n:WAVeform:STOP 1200")?;
                // With the range of an earlier long record in force the scope stops answering for good.
                let range = (ask(l, ":WAVeform:STARt?")?, ask(l, ":WAVeform:STOP?")?);
                if range != ("1".into(), "1200".into()) { return Ok(Err(Error::Other(format!(":WAVeform:STARt?/STOP? → {} {}", range.0, range.1)))); }
            }
            if ready != channel { l.send(&format!(":WAVeform:SOURce CHANnel{channel}"))?; }
            l.send(":WAVeform:DATA?")?;
            let data = l.read_block()?;
            self.curve.store(channel, Relaxed);
            Ok(Ok(Some(data)))
        })?
    }
    /// Raw samples of a stopped scope: 8 bit from a DS1000Z, 16 bit from the others. First counts from 1.
    pub fn read_raw(&self, channel: usize, first: usize, count: usize) -> Result<(Vec<u16>, String)> {
        let z = self.identity.z();
        let format = if z { "BYTE" } else { "WORD" };
        for _ in 0..3 {
            let got = self.exchange(|l| {
                self.curve.store(0, Relaxed);
                let work = |l: &mut dyn Transport| -> Result<(Vec<u16>, String)> {
                    // The range is only accepted after the mode was left and entered again; otherwise the range of an earlier, longer record stays in force.
                    let ask = format!(":WAVeform:SOURce CHANnel{channel}\n:WAVeform:FORMat {format}\n:WAVeform:MODE NORMal\n:WAVeform:MODE RAW\n:WAVeform:STARt {first}\n:WAVeform:STOP {}\n:WAVeform:PREamble?", first + count - 1);
                    (self.traffic)(true, &ask.replace('\n', " ; "));
                    l.send(&ask)?;
                    let text = l.read_line()?;
                    (self.traffic)(false, &text);
                    (self.traffic)(true, ":WAVeform:DATA?");
                    l.send(":WAVeform:DATA?")?;
                    let data = l.read_block()?;
                    (self.traffic)(false, &format!("{format}, {} B", data.len()));
                    if data.len() != count * if z { 1 } else { 2 } || text.split(',').count() != 10 { return Err(Error::Garbled); }
                    Ok((if z { data.iter().map(|&b| b as u16).collect() } else { data.chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]])).collect() }, text))
                };
                match work(l) {
                    Err(Error::Garbled) => { (self.traffic)(false, "?"); l.discard_pending(); std::thread::sleep(Duration::from_millis(150)); Ok(None) }
                    other => other.map(Some),
                }
            })?;
            if let Some(got) = got { return Ok(got); }
        }
        Err(Error::Garbled) // outside the exchange: the link is empty and still good
    }
    pub fn set_read_timeout(&self, ms: u64) { let _ = self.exchange(|l| { l.set_read_timeout(ms); Ok(()) }); }

    pub fn read_state(&self) -> Result<ScopeState> {
        const FIELDS: [&str; 8] = ["DISPlay?", "SCALe?", "PROBe?", "UNITs?", "OFFSet?", "COUPling?", "BWLimit?", "INVert?"];
        let mut ask: Vec<String> = [":ACQuire:MDEPth?", ":ACQuire:SRATe?", ":TIMebase:MAIN:SCALe?", ":ACQuire:TYPE?", ":TRIGger:STATus?"].map(String::from).to_vec();
        for i in 1..=self.identity.channel_count() { ask.extend(FIELDS.iter().map(|f| format!(":CHANnel{i}:{f}"))); }
        let r = self.query_all(&ask)?;
        // The mode is a word; a number means that the replies no longer belong to their questions.
        if r[3].parse::<f64>().is_ok() { self.link.lock().unwrap_or_else(|e| e.into_inner()).faulted = true; return Err(Error::Link(Error::Garbled.to_string())); }
        let n = |i: usize| number(&ask[i], &r[i]);
        let auto_depth = r[0].eq_ignore_ascii_case("AUTO");
        let (sample_rate, time_scale) = (n(1)?, n(2)?);
        let mut s = ScopeState { depth: if auto_depth { (sample_rate * time_scale * self.identity.divisions()).round() as usize } else { n(0)? as usize }, auto_depth, sample_rate, time_scale, acquire_type: r[3].clone(), trigger: r[4].clone(), channels: vec![] };
        for i in 0..self.identity.channel_count() {
            let at = 5 + i * FIELDS.len();
            s.channels.push(ChannelState { number: i + 1, enabled: is_on(&r[at]), scale: n(at + 1)?, probe: n(at + 2)?, unit: unit_symbol(&r[at + 3]).into(), offset: n(at + 4)?, coupling: r[at + 5].clone(), bandwidth: r[at + 6].clone(), inverted: is_on(&r[at + 7]) });
        }
        Ok(s)
    }
    /// Lets a running exchange finish first, because the scope would hand its replies to the next link.
    pub fn close(&self) {
        let clock = Instant::now();
        loop {
            if let Ok(mut l) = self.link.try_lock() { l.faulted = true; l.transport = None; return; }
            if clock.elapsed().as_millis() > 1500 { return; }
            std::thread::sleep(Duration::from_millis(10));
        }
    }
}
pub fn is_demo(address: &str) -> bool { matches!(address.trim().to_lowercase().as_str(), "demo" | "demo skop" | "demo scope") }

/// Looks for Rigol scopes on the computer's own /24 networks. Runs only when the user asks.
pub fn find(stop: &Stop) -> Result<Vec<String>> {
    let mut hosts: Vec<Ipv4Addr> = Vec::new();
    for own in own_addresses() { let [a, b, c, d] = own.octets(); for last in 1..255 { let h = Ipv4Addr::new(a, b, c, last); if last != d && !hosts.contains(&h) { hosts.push(h); } } }
    let found = Mutex::new(Vec::new());
    let next = std::sync::atomic::AtomicUsize::new(0);
    std::thread::scope(|s| {
        for _ in 0..64 {
            s.spawn(|| while !stop.cancelled() {
                let Some(host) = hosts.get(next.fetch_add(1, std::sync::atomic::Ordering::Relaxed)) else { return };
                if TcpStream::connect_timeout(&SocketAddr::from((*host, PORT)), Duration::from_millis(1000)).is_err() { continue; }
                std::thread::sleep(Duration::from_millis(100));
                let host = host.to_string();
                // Some other device may answer on this port.
                if TcpTransport::open(&host, 1000, 1500).and_then(|t| ScopeClient::new(Box::new(t), Arc::new(|_, _| {}))).is_ok() { found.lock().unwrap().push(host); }
            });
        }
    });
    stop.check()?;
    let mut found = found.into_inner().unwrap();
    found.sort();
    Ok(found)
}
/// Addresses of this computer with a directly attached network, from the routing table of the kernel.
fn own_addresses() -> Vec<Ipv4Addr> {
    let mut own = Vec::new();
    for line in std::fs::read_to_string("/proc/net/route").unwrap_or_default().lines().skip(1) {
        let f: Vec<&str> = line.split_whitespace().collect();
        let hex = |i: usize| f.get(i).and_then(|s| u32::from_str_radix(s, 16).ok()).map(u32::swap_bytes);
        let (Some(net), Some(gateway), Some(mask)) = (hex(1), hex(2), hex(7)) else { continue };
        if gateway != 0 || mask.count_ones() < 16 || mask.count_ones() > 30 || net >> 16 == 0xA9FE { continue; }
        // Asking the kernel which own address leads there sends nothing.
        let Ok(socket) = std::net::UdpSocket::bind("0.0.0.0:0") else { continue };
        if socket.connect((Ipv4Addr::from(net + 1), 9)).is_err() { continue; }
        if let Ok(SocketAddr::V4(a)) = socket.local_addr() { if u32::from(*a.ip()) & mask == net && !own.contains(a.ip()) { own.push(*a.ip()); } }
    }
    own
}

/// Hint about a limit of the scope for the user.
pub fn depth_note(taken: usize, wanted: usize) -> String { tf("Skop {0} yerine {1} nokta alıyor, kullanılmayan kanalları kapatın.", &[&crate::i18n::units::format(wanted as f64, "").trim().to_string(), &crate::i18n::units::format(taken as f64, "").trim().to_string()]) }
