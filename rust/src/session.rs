//! Takes complete, new records from the scope and puts its settings back afterwards; and the automatic setup.

use crate::i18n::{plain, t, tf};
use crate::power::find_period;
use crate::scope::{is_on, number, unit_symbol, ScopeClient};
use crate::wave::{Error, Result, Stop, Wave};
use std::collections::HashMap;
use std::sync::Arc;
use std::time::{Duration, Instant};

const NORMAL_TIMEOUT: u64 = 3000;
/// Seconds per division.
pub const SLOWEST_TIME_BASE: f64 = 1.0;
const SWEEP: &str = ":TRIGger:SWEep"; // stays at "single" when a record is given up
fn sleep(ms: u64) { std::thread::sleep(Duration::from_millis(ms)); }

/// Blocking; use from a worker thread. RUN followed by STOP can return the previous record again, SINGle never does once
/// the status has been seen to leave STOP.
pub struct ScopeSession {
    pub client: Arc<ScopeClient>,
    kept: Vec<(String, String)>,
    mode: String, // leaving the roll mode makes a DHO forget a mode chosen in it
    /// None: the scope chose it itself.
    depth_before: Option<usize>,
    stopped_before: bool,
    wanted: usize,
    accepted: usize,
    longest: f64,
    previous: Option<Vec<u16>>,
    woken: Vec<usize>,
    fillers: Vec<usize>, // nobody asked for them, for the user they are still off
}

// With some sets of channels the raw memory of a DHO comes from other channels than asked for, although the screen is right. These sets are right.
const SAFE: [&[usize]; 7] = [&[1], &[2], &[1, 2], &[2, 3], &[2, 4], &[1, 2, 3], &[1, 2, 3, 4]];
pub fn is_safe(on: &[usize]) -> bool { on.is_empty() || SAFE.contains(&on) }
/// The smallest set with these channels that gives every channel its own record.
pub fn complete(on: &[usize], channels: usize) -> Vec<usize> {
    let mut sorted = on.to_vec();
    sorted.sort();
    if is_safe(&sorted) { return sorted; }
    SAFE.iter().filter(|s| s.iter().all(|&c| c <= channels) && sorted.iter().all(|c| s.contains(c))).min_by_key(|s| s.len()).map_or(sorted.clone(), |s| s.to_vec())
}

impl ScopeSession {
    pub fn new(client: Arc<ScopeClient>) -> Result<ScopeSession> {
        let z = client.identity.z();
        let mut keys = vec![SWEEP, ":WAVeform:SOURce", ":WAVeform:FORMat", ":WAVeform:MODE"];
        if !z { keys.insert(1, ":TIMebase:ROLL"); } // unknown to a DS1000Z
        let time = client.query_number(":TIMebase:MAIN:SCALe?")?;
        let mut s = ScopeSession { client, kept: vec![], mode: String::new(), depth_before: None, stopped_before: false, wanted: 0, accepted: 0, longest: 0.0, previous: None, woken: vec![], fillers: vec![] };
        s.patient(s.divisions() * time);
        let ask: Vec<String> = keys.iter().copied().chain([":ACQuire:TYPE", ":TRIGger:STATus"]).map(|k| format!("{k}?")).collect();
        let r = s.client.query_all(&ask)?;
        s.kept = keys.iter().map(|k| k.to_string()).zip(r.iter().cloned()).collect();
        s.mode = r[keys.len()].clone();
        s.depth_before = s.client.query_depth()?;
        s.stopped_before = r[keys.len() + 1] == "STOP";
        // For about 0.2 s after a change of depth a running scope says STOP as well. Believing it would leave the scope stopped.
        let clock = Instant::now();
        while s.stopped_before && clock.elapsed().as_millis() < 1000 { s.stopped_before = s.client.query(":TRIGger:STATus?")? == "STOP"; sleep(20); }
        Ok(s)
    }
    fn divisions(&self) -> f64 { self.client.identity.divisions() }
    fn all(&self) -> std::ops::RangeInclusive<usize> { 1..=self.client.identity.channel_count() }
    /// The depth the scope really took.
    pub fn depth(&self) -> usize { self.accepted }

    /// On a slow time base the scope answers late, after a change of settings too. Holds until restore; a slower screen from before still counts there.
    fn patient(&mut self, span: f64) { self.longest = self.longest.max(span.min(self.divisions() * SLOWEST_TIME_BASE)); self.client.set_read_timeout(NORMAL_TIMEOUT + (self.longest * 4000.0) as u64); }
    fn shown(&self) -> Result<Vec<usize>> {
        let r = self.client.query_all(&self.all().map(|c| format!(":CHANnel{c}:DISPlay?")).collect::<Vec<_>>())?;
        Ok(self.all().filter(|c| is_on(&r[c - 1])).collect())
    }
    fn turn_on(&mut self, c: usize) -> Result<()> { if !self.woken.contains(&c) { self.woken.push(c); } self.client.send(&format!(":CHANnel{c}:DISPlay 1")) }
    /// Turns channels on until restore. Returns them together with those that were on before.
    pub fn wake(&mut self, wanted: &[usize]) -> Result<Vec<usize>> {
        let on = self.shown()?;
        for &c in wanted { if !on.contains(&c) { self.turn_on(c)?; } }
        Ok(self.all().filter(|c| on.contains(c) || wanted.contains(c)).collect())
    }
    /// The scope keeps triggering by itself afterwards, whatever it did before.
    pub fn leave_automatic(&mut self) { self.kept[0].1 = "AUTO".into(); }

    /// The depth can only be changed while the scope runs.
    pub fn set_depth(&mut self, points: usize) -> Result<()> {
        let z = self.client.identity.z();
        let mut on = self.shown()?;
        if !z { for c in complete(&on, self.client.identity.channel_count()) { if !on.contains(&c) { self.fillers.push(c); self.turn_on(c)?; on.push(c); } } }
        self.wanted = points;
        let ask = self.client.identity.fit_depth(points, on.len());
        if z {
            // Right after RUN a DS1000Z may still refuse the depth.
            self.client.send(":RUN")?;
            let clock = Instant::now();
            while self.client.query(":TRIGger:STATus?")? == "STOP" && clock.elapsed().as_millis() < 1000 { sleep(20); }
        } else { self.client.send(&format!(":RUN\n:TIMebase:ROLL 0\n:ACQuire:TYPE {}", self.mode))?; }
        let mut got = None;
        for _ in 0..if z { 5 } else { 1 } {
            self.client.send(&format!(":ACQuire:MDEPth {ask}"))?;
            got = self.client.query_depth()?;
            if got == Some(ask) { break; }
            sleep(120);
        }
        self.accepted = got.ok_or(Error::Garbled)?;
        Ok(())
    }

    pub fn capture(&mut self, channels: &[usize], stop: &Stop, progress: &mut dyn FnMut(f64)) -> Result<Vec<Wave>> {
        let mut ask: Vec<String> = vec![":TIMebase:MAIN:SCALe?".into(), ":ACQuire:MDEPth?".into()];
        for c in channels { ask.extend(["DISPlay?", "UNITs?", "SCALe?"].iter().map(|f| format!(":CHANnel{c}:{f}"))); }
        let state = self.client.query_all(&ask)?;
        let scale = number(&ask[0], &state[0])?;
        let span = self.divisions() * scale;
        if scale > SLOWEST_TIME_BASE * 1.001 { return Err(Error::Other(t("Zaman tabanı ölçüm için çok yavaş. En çok 1 s/div olabilir.").into())); }
        for (i, &c) in channels.iter().enumerate() { if !is_on(&state[2 + 3 * i]) || self.fillers.contains(&c) { return Err(Error::ChannelOff(c)); } }
        self.patient(span);
        if state[1].parse::<f64>().ok().map(|d| d as usize) != Some(self.accepted) { let w = self.wanted; self.set_depth(w)?; } // somebody changed it on the scope
        let (mut empty, mut attempt) = (0, 0);
        loop {
            let seen = self.wait_for_record(span, stop)?;
            if self.client.identity.small() { self.settle(span, stop)?; }
            let mut waves = Vec::new();
            let mut garbled = false;
            for (i, &c) in channels.iter().enumerate() {
                if !is_on(&self.client.query(&ask[2 + 3 * i])?) { return Err(Error::ChannelOff(c)); }
                match self.read(c, stop, &mut |part| progress((i as f64 + part) / channels.len() as f64)) {
                    Ok(w) => waves.push(Wave { channel: c, span, unit: unit_symbol(&state[3 + 3 * i]).into(), scale: number(&ask[4 + 3 * i], &state[4 + 3 * i])?, ..w }),
                    Err(Error::Garbled) if empty < 4 => { empty += 1; garbled = true; break; } // now and then a DHO804 has no data for a record; after running for a moment the next one is fine
                    Err(e) => return Err(e),
                }
            }
            if garbled { self.client.send(":RUN")?; sleep(500); continue; }
            let repeated = !seen && self.previous.as_ref() == Some(&waves[0].codes);
            self.previous = Some(waves[0].codes.clone());
            if !repeated { return Ok(waves); }
            attempt += 1;
            if attempt == 3 { return Err(Error::Other(t("Skop yeni ölçüm almadı.").into())); }
        }
    }

    // Measured on a DHO804: read at once, the first block is empty or followed by old data. It may also say STOP too early.
    fn settle(&self, span: f64, stop: &Stop) -> Result<()> {
        let clock = Instant::now();
        loop { sleep(150); stop.check()?; if self.client.query(":TRIGger:STATus?")? == "STOP" || clock.elapsed().as_secs_f64() > 2.0 + 3.0 * span { return Ok(()); } }
    }

    // True when the acquisition was seen to start. A very short one can end between two questions.
    fn wait_for_record(&self, span: f64, stop: &Stop) -> Result<bool> {
        let clock = Instant::now();
        let screen = span * 1000.0;
        let (mut force, mut again, mut left) = (0.0, 1000.0 + 3.0 * screen, false);
        self.client.send(":SINGle")?;
        loop {
            stop.check()?;
            let status = self.client.query(":TRIGger:STATus?")?;
            let now = clock.elapsed().as_secs_f64() * 1000.0;
            if status != "STOP" { left = true; } else if left { return Ok(true); } else if now > 400.0 + 2.0 * screen { return Ok(false); }
            // Which moment is recorded does not matter for the calculation, so a missing trigger must not delay it.
            // Sometimes the scope is not ready for the first force yet, so it is repeated.
            if status == "WAIT" && now >= force { self.client.send(":TFORce")?; force = now + (1.5 * screen).max(150.0); }
            if self.client.identity.small() && status != "STOP" && status != "WAIT" && now > again { self.client.send(":SINGle")?; again = now + 1000.0 + 3.0 * screen; } // a DHO804 sometimes misses it and goes on running
            if now > 5000.0 + 5.0 * screen { return Err(Error::Other(t("Skop ölçümü tamamlamadı.").into())); }
            sleep(4);
        }
    }
    fn read(&self, channel: usize, stop: &Stop, progress: &mut dyn FnMut(f64)) -> Result<Wave> {
        let points = self.accepted;
        let mut all: Vec<u16> = Vec::with_capacity(points);
        let mut head = String::new();
        while all.len() < points {
            stop.check()?;
            let count = self.client.identity.chunk().min(points - all.len());
            let (part, preamble) = self.client.read_raw(channel, all.len() + 1, count)?;
            all.extend(part);
            if head.is_empty() { head = preamble; }
            progress(all.len() as f64 / points as f64);
        }
        Wave::from_preamble(&head, all)
    }

    /// Puts everything back. The depth comes last because it depends on the other settings. May be repeated on a new link when the old one broke.
    pub fn restore(&mut self, client: Arc<ScopeClient>) -> Result<()> {
        self.client = client;
        self.patient(0.0);
        let r = self.put_back();
        self.client.set_read_timeout(NORMAL_TIMEOUT);
        r
    }
    fn put_back(&mut self) -> Result<()> {
        let mut c: Vec<String> = self.woken.iter().map(|c| format!(":CHANnel{c}:DISPlay 0")).collect();
        c.extend(self.kept.iter().map(|(k, v)| format!("{k} {v}")));
        c.push(format!(":ACQuire:TYPE {}", self.mode));
        c.push(":RUN".into());
        self.client.send(&c.join("\n"))?;
        let on = self.shown()?.len();
        // More channels may be on now than before; then the largest possible depth is the closest one.
        let mut depths = vec![self.depth_before];
        if let Some(before) = self.depth_before { depths.extend(self.client.identity.depth_options(on).into_iter().rev().filter(|&d| d < before).map(Some)); }
        for depth in depths {
            for _ in 0..3 {
                self.client.send(&format!(":ACQuire:MDEPth {}", depth.map_or("AUTO".into(), |d| d.to_string())))?;
                if self.client.query_depth()? == depth { if self.stopped_before { self.client.send(":STOP")?; } return Ok(()); }
                sleep(120);
            }
        }
        Err(Error::Other(t("Skopun bellek derinliği geri yüklenemedi.").into()))
    }
}

/// Smallest 1-2-5 step that is not below the value.
pub fn step_up(value: f64) -> f64 {
    let unit = 10f64.powf((value.log10() + 1e-9).floor());
    [1.0, 2.0, 5.0].into_iter().find(|f| f * unit >= value * (1.0 - 1e-6)).unwrap_or(10.0) * unit
}
const USED_DIVISIONS: f64 = 7.0;
const SLOWEST_SETUP: f64 = 0.2;
/// At least ten periods on the screen, fewer when that would take longer than half a second.
pub fn time_base(f: f64) -> f64 { let ten = step_up(0.97 / f); /* 49.9 Hz is mains as well */ if ten <= 0.05 { ten.max(1e-7) } else { step_up(0.25 / f).max(0.05).min(SLOWEST_SETUP) } }

/// Chooses vertical scales, time base and trigger for the measured channels. Probe ratio and unit stay as set on the scope.
pub struct AutoSetup<'a> {
    session: &'a mut ScopeSession,
    channels: Vec<usize>,
    stop: Stop,
    report: &'a mut dyn FnMut(&str),
    /// Channels on which nothing but noise was found; their scale is put back.
    pub silent: Vec<usize>,
    pub frequency: f64,
}
impl<'a> AutoSetup<'a> {
    pub fn new(session: &'a mut ScopeSession, channels: &[usize], stop: &Stop, report: &'a mut dyn FnMut(&str)) -> Self { AutoSetup { session, channels: channels.to_vec(), stop: stop.clone(), report, silent: vec![], frequency: f64::NAN } }
    fn send(&self, command: &str, value: f64) -> Result<()> { self.session.client.send(&format!("{command} {}", plain(value, 12))) }
    pub fn run(&mut self) -> Result<()> {
        self.session.client.send(":TIMebase:MODE MAIN")?;
        for c in &self.channels { self.session.client.send(&format!(":CHANnel{c}:DISPlay 1"))?; }
        self.send(":TIMebase:MAIN:OFFSet", 0.0)?;
        self.send(":TIMebase:MAIN:SCALe", 0.01)?;
        let fast = if self.session.client.identity.z() { self.session.client.identity.depth_options(self.channels.len())[1] } else { 100_000 };
        self.session.set_depth(fast)?;
        (self.report)("Ölçekler ayarlanıyor…");
        let mut waves = self.fit_scales()?;
        (self.report)("Frekans aranıyor…");
        let f = self.find_frequency(&waves)?;
        if f > 0.0 {
            self.frequency = f;
            self.set_time_base(time_base(f))?;
            (self.report)("Ölçekler ayarlanıyor…");
            waves = self.fit_scales()?; // a slow or fast signal shows its full height only now
        } else { self.set_time_base(0.01)?; }
        let Some(first) = waves.iter().find(|w| !self.silent.contains(&w.channel)) else { return Ok(()) };
        let (low, high) = first.limits();
        self.session.client.send(&format!(":TRIGger:MODE EDGE\n:TRIGger:EDGE:SOURce CHANnel{}\n:TRIGger:EDGE:SLOPe POSitive", first.channel))?;
        self.session.leave_automatic();
        self.send(":TRIGger:EDGE:LEVel", ((low as f64 + high as f64) / 2.0 - first.zero) * first.step)
    }
    fn set_time_base(&self, scale: f64) -> Result<()> { self.send(":TIMebase:MAIN:SCALe", scale) }
    fn capture(&mut self) -> Result<Vec<Wave>> { self.session.capture(&self.channels, &self.stop, &mut |_| {}) }
    fn fit_scales(&mut self) -> Result<Vec<Wave>> {
        let mut original = HashMap::new();
        for &c in &self.channels { original.insert(c, self.session.client.query_number(&format!(":CHANnel{c}:SCALe?"))?); }
        let mut waves = Vec::new();
        let mut at_limit: Vec<usize> = Vec::new();
        for _ in 0..12 {
            waves = self.capture()?;
            let mut done = true;
            for w in &waves {
                if self.silent.contains(&w.channel) || at_limit.contains(&w.channel) { continue; }
                let name = format!(":CHANnel{}", w.channel);
                let (low, high) = w.limits();
                let mut offset = 0.0;
                let target = if low == 0 || high == w.top() { step_up(w.scale * 4.0) } else {
                    // Zero stays in view: the values are measured from it, and the picture remains readable.
                    let (bottom, top) = (((low as f64 - w.zero) * w.step).min(0.0), ((high as f64 - w.zero) * w.step).max(0.0));
                    let target = step_up(((top - bottom) / USED_DIVISIONS).max(w.scale / 20.0));
                    offset = -(top + bottom) / 2.0;
                    if offset.abs() < 0.5 * target { offset = 0.0 } else { offset = (offset / target * 2.0).round_ties_even() / 2.0 * target }
                    target
                };
                let now = self.session.client.query_number(&format!("{name}:OFFSet?"))?;
                if (target / w.scale - 1.0).abs() < 0.01 && (now - offset).abs() < 0.05 * target { continue; }
                done = false;
                self.send(&format!("{name}:SCALe"), target)?;
                self.send(&format!("{name}:OFFSet"), offset)?;
                let got = self.session.client.query_number(&format!("{name}:SCALe?"))?;
                if (got / w.scale - 1.0).abs() < 0.01 && (got / target - 1.0).abs() > 0.01 {
                    // The scope goes no further. Less than one division there is only noise.
                    if target < got && ((high - low) as f64) < w.per_div() { self.silent.push(w.channel); self.send(&format!("{name}:SCALe"), original[&w.channel])?; self.send(&format!("{name}:OFFSet"), 0.0)?; } else { at_limit.push(w.channel); }
                }
            }
            if done { break; }
        }
        Ok(waves)
    }
    // A wave above half the sample rate shows up at a wrong, low frequency. It gives itself away by moving when the sample rate changes, so every candidate is measured a second time.
    fn find_frequency(&mut self, waves: &[Wave]) -> Result<f64> {
        let found = self.period(waves);
        if found > 0.0 { let again = self.measure(time_base(found))?; if again > 0.0 && (again / found - 1.0).abs() < 0.02 { return Ok(again); } }
        for scale in [1e-6, 1e-4, SLOWEST_SETUP] {
            let f = self.measure(scale)?;
            if f <= 0.0 { continue; }
            let again = self.measure(time_base(f))?;
            if again > 0.0 && (again / f - 1.0).abs() < 0.05 { return Ok(again); }
        }
        Ok(0.0)
    }
    fn measure(&mut self, scale: f64) -> Result<f64> { self.set_time_base(scale)?; let w = self.capture()?; Ok(self.period(&w)) }
    fn period(&self, waves: &[Wave]) -> f64 {
        waves.iter().filter(|w| !self.silent.contains(&w.channel)).find_map(|w| { let p = find_period(w); (p > 0.0 && w.len() as f64 / p >= 1.5).then(|| 1.0 / (p * w.interval)) }).unwrap_or(0.0)
    }
}
/// Said when the scope took fewer points than wanted.
pub fn depth_limit(points: usize) -> String { tf("Skopun bellek derinliği bu kanal sayısıyla en çok {0} nokta olabilir.", &[&crate::i18n::group(points as i64)]) }
