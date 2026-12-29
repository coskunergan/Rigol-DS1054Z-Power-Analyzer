//! The connection to the scope and the measuring that all pages share. Work runs on threads; what it has to tell the window
//! comes back as a closure, so everything on screen is changed in one place.

use super::App;
use crate::demo::{FIRST_EMISSION, SIGNALS};
use crate::file::{Part, Saved};
use crate::i18n::{t, tf, units};
use crate::palette::Tone;
use crate::power::{analyze, PowerResult};
use crate::prefs::{Preferences, Role};
use crate::scope::{depth_note, file_prefix, is_demo, Identity, ScopeClient, ScopeState, Traffic};
use crate::session::{complete, AutoSetup, ScopeSession};
use crate::wave::{Error, Result, Stop, Wave};
use chrono::Local;
use std::collections::VecDeque;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{channel, Receiver, Sender};
use std::sync::{Arc, Mutex};
use std::thread::{sleep, spawn, JoinHandle};
use std::time::{Duration, Instant};

pub type Post = Box<dyn FnOnce(&mut App) + Send>;
#[derive(Clone)]
pub struct Poster { to: Sender<Post>, ctx: egui::Context }
impl Poster {
    pub fn new(ctx: egui::Context) -> (Poster, Receiver<Post>) { let (to, from) = channel(); (Poster { to, ctx }, from) }
    pub fn post(&self, f: impl FnOnce(&mut App) + Send + 'static) { let _ = self.to.send(Box::new(f)); self.ctx.request_repaint(); }
    /// Puts a picture into a texture that is kept.
    pub fn show_texture(&self, to: &mut Option<egui::TextureHandle>, i: &Arc<egui::ColorImage>) { match to { Some(t) if t.resolution() == i.resolution() => t.set(i.clone(), egui::TextureOptions::LINEAR), _ => *to = Some(self.ctx.load_texture("screen", i.clone(), egui::TextureOptions::LINEAR)) } }
}
/// Calculations have threads of their own, so that the window never waits for them when it needs several threads for a curve.
pub fn heavily<T: Send>(work: impl FnOnce() -> T + Send) -> T {
    static POOL: std::sync::OnceLock<Option<rayon::ThreadPool>> = std::sync::OnceLock::new();
    match POOL.get_or_init(|| rayon::ThreadPoolBuilder::new().thread_name(|k| format!("calculation {k}")).build().ok()) { Some(p) => p.install(work), None => work() }
}
/// Runs work that must not take the program with it.
pub fn guarded<T>(work: impl FnOnce() -> Result<T>) -> Result<T> {
    catch_unwind(AssertUnwindSafe(work)).unwrap_or_else(|e| {
        let text = e.downcast_ref::<String>().cloned().or_else(|| e.downcast_ref::<&str>().map(|s| s.to_string())).unwrap_or_default();
        Err(Error::Other(format!("{} {text}", t("Beklenmeyen hata, ayrıntı günlükte."))))
    })
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Job { Single, Auto, RestoreOnly }
type Analysis = Box<dyn FnOnce(Vec<Wave>, &str) -> Result<Post> + Send>;
/// A measurement for another page: its channels, and what to do with the record. "analyze" runs on the worker and returns the part for the window.
pub struct Request {
    pub channels: Vec<usize>,
    /// Also record the channels that are on, or every channel; those that are off are on only for the record.
    pub others: bool,
    pub all: bool,
    /// The automatic setup leaves the time base as it was.
    pub keep_time: bool,
    pub demo_signal: usize,
    pub analyze: Analysis,
    pub finished: Box<dyn FnOnce(&mut App, State) + Send>,
}
#[derive(Clone, Debug)]
pub struct State { pub tone: Tone, pub text: String }
impl State {
    pub fn new(key: &str, tone: Tone, extra: &str) -> State { State { tone, text: format!("{}{}{extra}", if tone == Tone::Muted { "" } else { "●  " }, t(key)) } }
    pub fn from_file(r: &PowerResult) -> State { State::new("Dosyadan", Tone::Accent, &format!("  ·  {}", r.taken.format("%d.%m.%y %H:%M"))) }
}
enum Tell { Command(String), Reached(Sender<()>) }

pub const TIMES: [f64; 22] = [1e-7, 2e-7, 5e-7, 1e-6, 2e-6, 5e-6, 1e-5, 2e-5, 5e-5, 1e-4, 2e-4, 5e-4, 1e-3, 2e-3, 5e-3, 1e-2, 2e-2, 5e-2, 0.1, 0.2, 0.5, 1.0];
const RETRIES: u32 = 6;
fn same(a: f64, b: f64) -> bool { (a / b - 1.0).abs() < 1e-3 }
pub fn mode_text(kind: &str) -> &str { match kind { "NORM" => "Normal", "HRES" => "HighRes", "PEAK" => "Peak", "AVER" => "Average", "ULTR" => "UltraAcquire", k => k } }
pub fn depth_text(points: usize) -> String { if points >= 1_000_000 { format!("{}M", points / 1_000_000) } else { format!("{}k", points / 1000) } }

pub struct Core {
    pub prefs: Preferences,
    pub poster: Poster,
    // ----- the link -----
    pub address: String,
    pub found: Vec<String>,
    pub client: Option<Arc<ScopeClient>>,
    pub scope: Option<ScopeState>,
    linked: String,
    link: Arc<AtomicU64>,
    pub busy: Option<(Instant, String)>,
    pub searching: Option<Stop>,
    polling: bool,
    polled: Instant,
    closing: Option<JoinHandle<()>>,
    pub closing_down: Option<Instant>,
    /// The link is dropped as soon as the measurement has stopped.
    pub leaving: bool,
    pub hold: bool,
    pub raw: Arc<AtomicBool>,
    // ----- status line and log -----
    detail: String,
    notice: Option<(String, Tone, Option<Instant>)>,
    pub log: VecDeque<String>,
    // ----- measuring -----
    pub demo: bool,
    pub working: bool,
    waiting: bool,
    pub opening: bool,
    pub saving: usize,
    pub asking: bool,
    pub job: Job,
    stop: Stop,
    pending: Arc<Mutex<Option<(ScopeSession, String)>>>,
    teller: Option<Sender<Tell>>,
    pub depths: Vec<usize>,
    pub depth: usize,
    pub times: Vec<f64>,
    pub time: usize,
    pub modes: Vec<String>,
    pub mode: usize,
    time_set: Option<Instant>,
    mode_set: Option<Instant>,
    wanted_mode: String,
    pub enabled: Vec<usize>,
    pub demo_signal: usize,
    emitting: Arc<AtomicBool>,
    pub state: State,
    before: State,
    pub device: String,
    pub last: Option<Arc<PowerResult>>,
    /// The answer to the next question for a file, without a dialog; for the tests.
    pub answer: Option<PathBuf>,
}

impl Core {
    pub fn new(prefs: Preferences, poster: Poster) -> Core {
        Core {
            address: prefs.host(), prefs, poster, found: vec![], client: None, scope: None, linked: String::new(), link: Default::default(), busy: None, searching: None, polling: false, polled: Instant::now(), closing: None, closing_down: None, leaving: false, hold: false, raw: Default::default(),
            detail: String::new(), notice: None, log: VecDeque::new(), demo: false, working: false, waiting: false, opening: false, saving: 0, asking: false, job: Job::Single, stop: Stop::new(), pending: Default::default(), teller: None,
            depths: vec![120_000, 1_200_000, 12_000_000], depth: 1, times: TIMES.to_vec(), time: 15, modes: vec!["NORM".into(), "HRES".into()], mode: 0, time_set: None, mode_set: None, wanted_mode: "NORM".into(), enabled: vec![], demo_signal: 0, emitting: Default::default(),
            state: State::new("Bağlanmadı", Tone::Muted, ""), before: State::new("Bağlanmadı", Tone::Muted, ""), device: String::new(), last: None, answer: None,
        }
    }

    // ----- status and log -----
    pub fn add_log(&mut self, text: &str) { if self.log.len() > 3000 { self.log.drain(..1000); } self.log.push_back(format!("{}  {text}", Local::now().format("%H:%M:%S%.3f"))); }
    pub fn set_status(&mut self, detail: &str) { self.notice = None; self.detail = detail.into(); }
    /// Short message in the status line; the connection details return by themselves.
    pub fn show_notice(&mut self, text: &str, tone: Tone) { self.keep_notice(text, tone, Some(if tone == Tone::Danger { 12 } else { 5 })); }
    pub fn keep_notice(&mut self, text: &str, tone: Tone, seconds: Option<u64>) { self.notice = Some((text.into(), tone, seconds.map(|s| Instant::now() + Duration::from_secs(s)))); }
    pub fn say(&mut self, text: &str, tone: Tone, detail: &str) { self.add_log(&join(text, detail)); self.show_notice(text, tone); }
    /// Short reason in the status line, everything else in the log.
    pub fn fail(&mut self, key: &str, e: &Error) { self.say(&format!("{} {e}", t(key)), Tone::Danger, &detail(e)); }
    pub fn saved(&mut self, file: &Path) { self.say(&format!("{}  ·  {}", t("Kaydedildi"), file.file_name().unwrap_or_default().to_string_lossy()), Tone::Success, &file.display().to_string()); }
    /// Text, tone, and how many of the first letters have the tone; the rest is muted.
    pub fn status(&mut self) -> (String, Tone, usize) {
        if let Some((text, tone, until)) = &self.notice {
            if until.is_none_or(|u| Instant::now() < u) { return (text.clone(), *tone, text.len()); }
            self.notice = None;
            self.detail.clear();
        }
        let on = self.client.is_some();
        let state = t(if on { "Bağlandı" } else { "Bağlanmadı" });
        let detail = match (&self.client, &self.busy) {
            (_, Some((since, text))) if since.elapsed() > Duration::from_millis(250) => text.clone(),
            (Some(c), _) => { let id = &c.identity; format!("{}  |  {}  |  {}{}", id.model, id.serial, id.version, if self.demo { String::new() } else { format!("  |  {}", self.linked) }) }
            _ => self.detail.clone(),
        };
        (if detail.is_empty() { state.into() } else { format!("{state}  |  {detail}") }, if on { Tone::Success } else { Tone::Danger }, if on { state.len() } else { usize::MAX })
    }
    /// Carries the model the connected scope reports, or no model at all.
    pub fn program(&self) -> String { let model = self.model(); let model = model.replace("DEMO", ""); let model = model.trim(); format!("Rigol {}{}Power Analyzer V{}", model, if model.is_empty() { "" } else { " " }, env!("CARGO_PKG_VERSION")) }
    pub fn model(&self) -> String { self.client.as_ref().map_or(String::new(), |c| c.identity.model.clone()) }
    pub fn window_title(&self) -> String { format!("{} - {}{}", self.program(), t(if self.client.is_some() { "Bağlandı" } else { "Bağlanmadı" }), if self.demo { " [DEMO]" } else { "" }) }
    /// Buttons are only greyed out for work that takes noticeable time; quick steps would just make them flash.
    pub fn busy_shown(&self) -> bool { self.busy.as_ref().is_some_and(|b| b.0.elapsed() > Duration::from_millis(250)) }
    pub fn store(&mut self) { if let Err(e) = self.prefs.save() { self.add_log(&format!("{} {}", t("Ayarlar kaydedilemedi:"), Error::from(e))); } }

    // ----- the link -----
    fn begin(&mut self, key: &str) { self.busy = Some((Instant::now(), t(key).into())); self.notice = None; self.poster.ctx.request_repaint_after(Duration::from_millis(260)); }
    fn traffic(&self) -> Traffic {
        let (raw, poster) = (self.raw.clone(), self.poster.clone());
        Arc::new(move |sent, text| if raw.load(Ordering::Relaxed) { let line = format!("{}{text}", if sent { "TX  " } else { "RX  " }); poster.post(move |a| a.core.add_log(&line)); })
    }
    pub fn connect(&mut self) {
        if self.busy.is_some() || self.client.is_some() { return; }
        let address = self.address.trim().to_string();
        if address.is_empty() { return self.set_status(t("IP adresi girin.")); }
        self.begin("Bağlanılıyor…");
        let (poster, traffic, closing) = (self.poster.clone(), self.traffic(), self.closing.take());
        spawn(move || {
            if let Some(old) = closing { let _ = old.join(); } // the scope serves one link at a time
            let made = guarded(|| { let c = Arc::new(ScopeClient::open(&address, traffic)?); let s = c.read_state()?; Ok((c, s)) });
            poster.post(move |a| a.core.connected(address, made));
        });
    }
    fn connected(&mut self, address: String, made: Result<(Arc<ScopeClient>, ScopeState)>) {
        self.busy = None;
        match made {
            Ok((c, s)) => {
                let demo = is_demo(&address);
                self.prefs.demo = demo; // the demo scope has fixed channel roles; the choice for the real scope comes back afterwards
                self.linked = address.clone();
                self.add_log(&format!("{}: {} ({address})", t("Bağlandı"), c.identity.model));
                self.set_status("");
                self.set_scope(Some(c.clone()), demo);
                self.show_state(&c.identity, s);
                self.prefs.set_text("Host", if demo { "Demo Skop" } else { &address });
                self.store();
                self.polled = Instant::now();
            }
            Err(e) => { let text = format!("{} {e}", t("Bağlantı kurulamadı:")); self.set_status(&text); self.add_log(&join(&text, &detail(&e))); }
        }
    }
    pub fn disconnect(&mut self) {
        if self.busy.is_some() { return; }
        // The scope gets its settings back first.
        if self.working { self.cancel(); self.begin("Durduruluyor…"); self.leaving = true; return; }
        self.drop_link();
        self.set_status(t("Bağlantı kesildi."));
    }
    pub fn drop_link(&mut self) {
        self.link.fetch_add(1, Ordering::Relaxed);
        self.scope = None;
        if let Some(old) = self.client.clone() { self.closing = Some(spawn(move || old.close())); }
        self.prefs.demo = false;
        self.set_scope(None, false);
    }
    /// Waits for the link to be closed, but not for ever.
    pub fn finish(&mut self) { if self.client.is_some() { self.drop_link(); } if let Some(c) = self.closing.take() { let until = Instant::now() + Duration::from_secs(2); while !c.is_finished() && Instant::now() < until { sleep(Duration::from_millis(20)); } } }
    pub fn search(&mut self) {
        if self.busy.is_some() || self.client.is_some() { return; }
        let stop = Stop::new();
        self.searching = Some(stop.clone());
        self.begin("Ağda skop aranıyor…");
        let poster = self.poster.clone();
        spawn(move || {
            let found = guarded(|| crate::scope::find(&stop));
            poster.post(move |a| {
                let core = &mut a.core;
                core.searching = None;
                core.busy = None;
                let text = match found {
                    Ok(all) if all.is_empty() => t("Ağda skop bulunamadı.").to_string(),
                    Ok(all) => { let text = format!("{} {}", t("Skop bulundu:"), all.join(", ")); core.address = all[0].clone(); core.found = all; text }
                    Err(Error::Cancelled) => t("Arama iptal edildi.").into(),
                    Err(e) => format!("{} {e}", t("Arama yapılamadı:")),
                };
                core.set_status(&text);
                core.add_log(&text);
            });
        });
    }
    /// Called with every frame: reads the settings of the scope from time to time.
    pub fn tick(&mut self) {
        let Some(client) = self.client.clone() else { return };
        let each = Duration::from_millis(1500);
        self.poster.ctx.request_repaint_after(Duration::from_millis(500));
        if self.polled.elapsed() < each || self.busy.is_some() || self.polling || self.closing_down.is_some() || self.hold || self.working { return; }
        self.polling = true;
        let (poster, link, traffic, address) = (self.poster.clone(), self.link.clone(), self.traffic(), self.linked.clone());
        let own = link.load(Ordering::Relaxed);
        let here = move || link.load(Ordering::Relaxed) == own;
        spawn(move || {
            let mut failure = match guarded(|| client.read_state()) {
                Ok(s) => { let c = client.clone(); return poster.post(move |a| { a.core.polled(); if a.core.is(&c) { a.core.show_state(&c.identity, s); } }); }
                Err(e) => e,
            };
            // The first try is quiet: a single lost reply should not bother anybody. After that the pauses grow, because a scope
            // that restarts or a network that comes back needs some time. Disconnecting ends it at any moment.
            let reason = join(&failure.to_string(), &detail(&failure));
            let mut fresh = None;
            { let c = client.clone(); poster.post(move |a| if a.core.is(&c) && !a.core.working { a.core.waiting = true; }); }
            for attempt in 1..=RETRIES {
                if attempt > 1 {
                    let (n, reason) = (attempt, reason.clone());
                    let c = client.clone();
                    poster.post(move |a| if a.core.is(&c) { let text = tf("Bağlantı koptu, yeniden deneniyor ({0}/{1})…", &[&n.to_string(), &RETRIES.to_string()]); if n == 2 { a.core.add_log(&format!("{text} {reason}")); } a.core.keep_notice(&text, Tone::Warning, None); });
                    for _ in 0..10 * (attempt - 1) { if !here() { break; } sleep(Duration::from_millis(100)); }
                }
                if !here() { break; }
                client.close();
                match guarded(|| ScopeClient::open(&address, traffic.clone())) { Ok(c) => { fresh = Some(Arc::new(c)); break; } Err(e) => failure = e }
            }
            poster.post(move |a| {
                let core = &mut a.core;
                core.polled();
                core.waiting = false;
                if !core.is(&client) { if let Some(c) = fresh { core.closing = Some(spawn(move || c.close())); } return; }
                match fresh {
                    Some(c) => { let demo = core.demo; core.set_scope(Some(c), demo); core.set_status(""); core.add_log(&format!("{} {reason}", t("Bağlantı yenilendi:"))); }
                    None => { core.drop_link(); let text = format!("{} {failure}", t("Bağlantı kayboldu:")); core.set_status(&text); core.add_log(&join(&text, &detail(&failure))); }
                }
            });
        });
    }
    fn polled(&mut self) { self.polling = false; self.polled = Instant::now(); }
    fn is(&self, c: &Arc<ScopeClient>) -> bool { self.client.as_ref().is_some_and(|x| Arc::ptr_eq(x, c)) }

    // ----- settings of the scope -----
    fn set_scope(&mut self, scope: Option<Arc<ScopeClient>>, demo: bool) {
        let renewed = self.client.is_some();
        match &scope { None => self.cancel(), Some(c) => self.device = format!("{}  {}", c.identity.model, c.identity.serial) }
        self.teller = scope.clone().map(|c| {
            let (to, from) = channel();
            // Settings reach the scope in their order. A broken link is reported by the regular reading.
            spawn(move || for x in from { match x { Tell::Command(s) => { let _ = c.send(&s); } Tell::Reached(back) => { let _ = back.send(()); } } });
            to
        });
        self.demo = demo && scope.is_some();
        let on = scope.is_some();
        self.client = scope;
        self.time_set = None;
        self.fill_depths();
        if on && !renewed {
            self.mode_set = Some(Instant::now());
            let m = self.wanted_mode.clone();
            self.fill_modes(&m);
            self.tell(&format!(":ACQuire:TYPE {m}")); // the scope has the mode before the first record
        }
        if self.demo { self.demo_signal = 0; self.emitting.store(false, Ordering::Relaxed); }
        if !self.working { self.idle(); self.restore_pending(); }
    }
    pub fn tell(&self, command: &str) { if let Some(to) = &self.teller { let _ = to.send(Tell::Command(command.into())); } }
    fn show_state(&mut self, id: &Identity, s: ScopeState) {
        self.enabled = s.channels.iter().filter(|c| c.enabled).map(|c| c.number).collect();
        let possible = id.depth_options(complete(&self.enabled, id.channel_count()).len()); // some more may be on during a record
        if possible != self.depths { self.depths = possible; self.fill_depths(); }
        let old = |x: Option<Instant>| x.is_none_or(|x| x.elapsed() > Duration::from_secs(2)); // answers that were on their way still carry the old setting
        if s.time_scale > 0.0 && old(self.time_set) { self.fill_times(s.time_scale); }
        if !s.acquire_type.is_empty() && old(self.time_set) && old(self.mode_set) { self.fill_modes(&s.acquire_type.clone()); }
        self.scope = Some(s);
    }
    /// The wish is kept even when fewer points are possible now.
    pub fn fill_depths(&mut self) { let wish = self.prefs.single_points; self.depth = self.depths.iter().rposition(|&d| d <= wish).unwrap_or(0); }
    fn fill_times(&mut self, now: f64) {
        if same(self.times[self.time], now) { return; }
        self.times = TIMES.to_vec();
        if !self.times.iter().any(|&x| same(x, now)) { self.times.push(now); self.times.sort_by(f64::total_cmp); }
        self.time = self.times.iter().position(|&x| same(x, now)).unwrap_or(0);
    }
    // The user chooses between two; another mode set on the scope itself is shown as well.
    fn fill_modes(&mut self, kind: &str) {
        self.modes = vec!["NORM".into(), "HRES".into()];
        if !self.modes.iter().any(|m| m == kind) { self.modes.push(kind.into()); }
        self.mode = self.modes.iter().position(|m| m == kind).unwrap();
    }
    pub fn choose_time(&mut self, at: usize) { self.time = at; self.time_set = Some(Instant::now()); self.tell(&format!(":TIMebase:MAIN:SCALe {}", crate::i18n::plain(self.times[at], 10))); }
    pub fn choose_seconds(&mut self, seconds: f64) { if let Some(k) = self.times.iter().position(|&x| same(x, seconds)) { if self.ready() { self.choose_time(k); } } }
    pub fn choose_mode(&mut self, at: usize) { self.mode = at; self.wanted_mode = self.modes[at].clone(); self.time_set = Some(Instant::now()); self.tell(&format!(":ACQuire:TYPE {}", self.wanted_mode)); }
    pub fn choose_depth(&mut self, at: usize) { if !self.working { self.depth = at; self.prefs.single_points = self.depths[at]; } }
    pub fn choose_points(&mut self, points: usize) { if let Some(k) = self.depths.iter().position(|&d| d == points) { self.choose_depth(k); } }
    pub fn choose_signal(&mut self, at: usize) { self.demo_signal = at; if self.demo { self.tell(&format!(":DEMO:SIGNal {at}")); } }
    pub fn points(&self) -> usize { self.depths[self.depth] }
    pub fn time_scale(&self) -> f64 { self.times[self.time] }
    pub fn identity(&self) -> Identity { self.client.as_ref().map_or_else(|| Identity::parse("RIGOL TECHNOLOGIES,DS1104Z,-,-").expect("model"), |c| c.identity.clone()) }
    pub fn channel_count(&self) -> usize { self.identity().channel_count() }
    /// The sampling rate the scope will take with a time base, the chosen depth and a number of channels.
    pub fn rate_for(&self, time_scale: f64, channels: usize) -> f64 { let id = self.identity(); let most = id.depth_options(channels).last().copied().unwrap_or(usize::MAX); id.rate_for(self.points().min(most), time_scale, channels) }
    /// Voltage and current channel; 0 is "none".
    pub fn selected(&self) -> [usize; 2] { [self.prefs.channel(Role::Voltage), self.prefs.channel(Role::Current)] }

    // ----- measuring -----
    pub fn ready(&self) -> bool { self.client.is_some() && !self.working && !self.waiting }
    pub fn can_press(&self) -> bool { self.ready() || self.working && self.job != Job::RestoreOnly }
    pub fn idle(&mut self) { self.state = State::new(if self.client.is_some() { "Hazır" } else { "Bağlanmadı" }, Tone::Muted, ""); }
    pub fn cancel(&self) { self.stop.cancel(); }
    /// Same button starts and stops.
    pub fn press_single(&mut self) { if self.working { self.cancel(); } else { self.start(Job::Single, None); } }
    pub fn measure(&mut self, automatic: bool, wanted: Request) { self.start(if automatic { Job::Auto } else { Job::Single }, Some(wanted)); }
    fn restore_pending(&mut self) {
        let own = self.client.as_ref().map(|c| c.identity.serial.clone());
        if own.is_some() && self.pending.lock().unwrap().as_ref().map(|p| p.1.clone()) == own { self.start(Job::RestoreOnly, None); }
    }
    pub fn start(&mut self, job: Job, ask: Option<Request>) {
        let Some(scope) = self.client.clone() else { return };
        if self.working || self.opening || self.waiting { return; }
        let selected = self.selected();
        if job != Job::RestoreOnly && ask.is_none() && selected == [0, 0] { return self.say(t("Gerilim veya akım kanalı seçin."), Tone::Danger, ""); }
        let own_signal = self.demo_signal;
        if let Some(a) = ask.as_ref().filter(|a| self.demo && a.demo_signal < SIGNALS.len()) { self.demo_signal = a.demo_signal; }
        self.working = true;
        self.job = job;
        self.stop = Stop::new();
        self.before = self.state.clone();
        self.state = State::new("Hazırlanıyor…", Tone::Accent, "");
        let told = self.teller.as_ref().map(|to| { let (a, b) = channel(); let _ = to.send(Tell::Reached(a)); b });
        let m = Measuring { poster: self.poster.clone(), scope, stop: self.stop.clone(), selected, simulated: self.demo, count: self.points(), job, own_signal, pending: self.pending.clone(), emitting: self.emitting.clone(), device: self.device.clone(), mode: self.modes[self.mode].clone() };
        spawn(move || { if let Some(t) = told { let _ = t.recv(); } m.run(ask); });
    }
    fn end(&mut self, m: Outcome) {
        self.working = false;
        let from_other = m.finished.is_some();
        if let Some(e) = &m.failure { self.state = State::new("Durdu", Tone::Danger, ""); self.fail("Ölçüm durdu:", e); }
        else if self.client.is_none() || !from_other && self.last.is_none() || m.job == Job::RestoreOnly { self.idle(); }
        else if m.done { self.state = State::new("Ölçüldü", Tone::Success, &format!("  ·  {}", Local::now().format("%H:%M:%S"))); }
        else { self.state = State::new("Durdu", Tone::Muted, ""); }
        if let Some(e) = &m.unrestored { self.say(t("Skop ayarları bağlantı kurulunca geri yüklenecek."), Tone::Danger, &e.to_string()); }
    }
    pub fn post_state(&mut self, s: State) { if self.working { self.state = s; } }

    // ----- files -----
    /// Asks for a place on a thread, so that the window goes on.
    fn ask(&mut self, dialog: rfd::FileDialog, save: bool, then: impl FnOnce(&mut App, PathBuf) + Send + 'static) {
        if self.asking { return; }
        self.asking = true;
        let start = self.prefs.save_folder().or_else(|| Some(crate::prefs::home().join("Documents")).filter(|p| p.is_dir())).unwrap_or_else(crate::prefs::home);
        let (poster, answer) = (self.poster.clone(), self.answer.take());
        spawn(move || {
            let dialog = dialog.set_directory(start);
            let file = answer.or_else(|| catch_unwind(AssertUnwindSafe(|| if save { dialog.save_file() } else { dialog.pick_file() })).ok().flatten());
            poster.post(move |a| {
                a.core.asking = false;
                let Some(file) = file else { return };
                if let Some(folder) = file.parent() { a.core.prefs.set_text("SaveFolder", &folder.to_string_lossy()); a.core.store(); }
                then(a, file);
            });
        });
    }
    pub fn ask_save(&mut self, r: &PowerResult, subject: &str, kind: &str, ending: &'static str, then: impl FnOnce(&mut App, PathBuf) + Send + 'static) {
        let name = format!("{}{}{}.{ending}", file_prefix(r.device.split("  ").next().unwrap_or_default()), if subject.is_empty() { String::new() } else { format!("{}_", subject.replace(' ', "_")) }, r.taken.format("%Y-%m-%d_%H-%M-%S"));
        self.ask_named(name, kind, ending, then);
    }
    pub fn ask_named(&mut self, name: String, kind: &str, ending: &'static str, then: impl FnOnce(&mut App, PathBuf) + Send + 'static) {
        self.ask(rfd::FileDialog::new().add_filter(t(kind), &[ending]).set_file_name(name), true, move |a, file| {
            let named = file.extension().is_some_and(|e| e.eq_ignore_ascii_case(ending));
            then(a, if named { file } else { let mut f = file.into_os_string(); f.push(format!(".{ending}")); f.into() });
        });
    }
    pub fn ask_open(&mut self, then: impl FnOnce(&mut App, PathBuf) + Send + 'static) { self.ask(rfd::FileDialog::new().add_filter(t("Ölçüm Kaydı"), &[crate::file::EXTENSION]), false, then); }
    /// Work on a file that closing the program has to wait for; what it returns is done in the window.
    pub fn background(&mut self, replaces: bool, key: &'static str, work: impl FnOnce() -> Result<Post> + Send + 'static) {
        self.saving += 1;
        if replaces { self.opening = true; }
        let poster = self.poster.clone();
        spawn(move || {
            let done = guarded(work);
            poster.post(move |a| { a.core.saving -= 1; if replaces { a.core.opening = false; } match done { Ok(show) => show(a), Err(e) => a.core.fail(key, &e) } });
        });
    }
    /// The usual case: a file is written and reported.
    pub fn write(&mut self, file: PathBuf, work: impl FnOnce(&Path) -> Result<()> + Send + 'static) { self.background(false, "Kaydedilemedi:", move || { work(&file)?; Ok(Box::new(move |a: &mut App| a.core.saved(&file)) as Post) }); }
    /// Progress is only written when it has moved by a step that can be seen.
    pub fn progress(&self, key: &'static str) -> impl Fn(f64) + Send + 'static {
        let (poster, shown) = (self.poster.clone(), AtomicU64::new(u64::MAX));
        move |part| { let now = (part * 20.0) as u64 * 5; if shown.swap(now, Ordering::Relaxed) != now { poster.post(move |a| if a.core.saving > 0 { a.core.show_notice(&format!("{}…  % {now}", t(key)), Tone::Accent); }); } }
    }
    pub fn pack(&self) -> Option<Saved> { self.last.as_ref().map(|r| Saved { kind: crate::file::Kind::Power, parts: vec![Part::of(0, r, &[&r.voltage, &r.current])] }) }
}
pub fn join(text: &str, detail: &str) -> String { if detail.is_empty() { text.into() } else { format!("{text}{}{detail}", if text.ends_with('.') { "  " } else { ": " }) } }
fn detail(e: &Error) -> String { let long = format!("{e:?}"); if long.contains(&e.to_string()) { String::new() } else { long } }

struct Outcome { job: Job, failure: Option<Error>, unrestored: Option<Error>, done: bool, finished: Option<()> }
struct Measuring { poster: Poster, scope: Arc<ScopeClient>, stop: Stop, selected: [usize; 2], simulated: bool, count: usize, job: Job, own_signal: usize, pending: Arc<Mutex<Option<(ScopeSession, String)>>>, emitting: Arc<AtomicBool>, device: String, mode: String }
impl Measuring {
    /// Only for the window as long as this scope is the connected one.
    fn post(&self, f: impl FnOnce(&mut App) + Send + 'static) { let c = self.scope.clone(); self.poster.post(move |a| if a.core.is(&c) { f(a) }); }
    fn state(&self, key: &str, extra: &str) { let s = State::new(key, Tone::Accent, extra); self.post(move |a| a.core.post_state(s)); }
    fn run(self, ask: Option<Request>) {
        let mut session = None;
        let mut done = false;
        let (analysis, finished) = match ask { Some(a) => { let (channels, others, all, keep, signal) = (a.channels, a.others, a.all, a.keep_time, a.demo_signal); (Some((channels, others, all, keep, signal, a.analyze)), Some(a.finished)) } None => (None, None) };
        let result = guarded(|| self.work(analysis, &mut session, &mut done));
        let mut unrestored = None;
        if let Some(mut s) = session { if let Err(e) = guarded(|| s.restore(self.scope.clone())) { unrestored = Some(e); *self.pending.lock().unwrap() = Some((s, self.scope.identity.serial.clone())); } }
        let failure = result.err().filter(|e| !matches!(e, Error::Cancelled));
        let m = Outcome { job: self.job, failure, unrestored, done, finished: finished.as_ref().map(|_| ()) };
        let scope = self.scope.clone();
        self.poster.post(move |a| {
            a.core.end(m);
            if let Some(f) = finished {
                // The state belongs to the page that asked.
                let own = a.core.state.clone();
                if a.core.client.is_some() { a.core.state = a.core.before.clone(); }
                f(a, own);
            }
            if a.core.client.is_some() && !a.core.is(&scope) { a.core.restore_pending(); }
        });
    }
    #[allow(clippy::type_complexity)]
    fn work(&self, ask: Option<(Vec<usize>, bool, bool, bool, usize, Analysis)>, slot: &mut Option<ScopeSession>, done: &mut bool) -> Result<()> {
        let scope = &self.scope;
        let old = { let mut p = self.pending.lock().unwrap(); if p.as_ref().is_some_and(|p| p.1 == scope.identity.serial) { p.take() } else { None } };
        if let Some((mut s, serial)) = old { if let Err(e) = s.restore(scope.clone()) { *self.pending.lock().unwrap() = Some((s, serial)); return Err(e); } }
        if self.job == Job::RestoreOnly { return Ok(()); }
        if self.simulated {
            if let Some(a) = &ask { scope.send(&format!(":DEMO:SIGNal {}", a.4))?; self.emitting.store(a.4 >= FIRST_EMISSION, Ordering::Relaxed); }
            else if self.emitting.swap(false, Ordering::Relaxed) { scope.send(&format!(":DEMO:SIGNal {}", self.own_signal))?; }
        }
        scope.send(&format!(":ACQuire:TYPE {}", self.mode))?;
        *slot = Some(ScopeSession::new(scope.clone())?);
        let session = slot.as_mut().unwrap();
        let channels = ask.as_ref().map_or(self.selected.to_vec(), |a| a.0.clone());
        let together = match &ask { Some(a) if a.1 => if a.2 { session.wake(&(1..=scope.identity.channel_count()).collect::<Vec<_>>())? } else { session.wake(&channels)? }, _ => channels.clone() };
        if self.job == Job::Auto {
            let before = scope.query_number(":TIMebase:MAIN:SCALe?")?;
            self.auto(session, &channels)?;
            if ask.as_ref().is_some_and(|a| a.3) { scope.send(&format!(":TIMebase:MAIN:SCALe {}", crate::i18n::plain(before, 12)))?; }
        }
        self.state("Ölçülüyor", "");
        session.set_depth(self.count)?;
        let (taken, wanted) = (session.depth(), self.count);
        if taken < wanted { self.post(move |a| a.core.say(&depth_note(taken, wanted), Tone::Warning, "")); }
        let time = scope.query_number(":TIMebase:MAIN:SCALe?")?;
        let kind = scope.query(":ACQuire:TYPE?")?;
        { let kind = kind.clone(); self.post(move |a| { a.core.time_set = None; a.core.fill_times(time); a.core.fill_modes(&kind); }); }
        let mut wanted: Vec<usize> = Vec::new();
        for c in together { if c > 0 && !wanted.contains(&c) { wanted.push(c); } }
        let long = taken > 100_000;
        let mut shown = usize::MAX;
        let waves = session.capture(&wanted, &self.stop, &mut |part| { let now = (part * 100.0) as usize; if long && now != shown { shown = now; self.state("Okunuyor", &format!("  % {now}")); } })?;
        let mode = mode_text(&kind).to_string();
        match ask {
            Some(a) => { let show = heavily(|| (a.5)(waves, &mode))?; *done = true; self.post(show); }
            None => {
                let waves: Vec<Arc<Wave>> = waves.into_iter().map(Arc::new).collect();
                let find = |c: usize| waves.iter().find(|w| w.channel == c).cloned();
                let mut r = heavily(|| analyze(find(self.selected[0]), find(self.selected[1]), None))?;
                r.mode = mode;
                r.device = self.device.clone();
                r.demo = self.simulated;
                *done = true;
                let r = Arc::new(r);
                self.post(move |a| a.core.last = Some(r));
            }
        }
        Ok(())
    }
    fn auto(&self, session: &mut ScopeSession, wanted: &[usize]) -> Result<()> {
        let mut channels: Vec<usize> = Vec::new();
        for &c in wanted { if c > 0 && !channels.contains(&c) { channels.push(c); } }
        let mut report = |key: &str| self.state(key, "");
        let mut setup = AutoSetup::new(session, &channels, &self.stop, &mut report);
        setup.run()?;
        let (silent, f) = (setup.silent.clone(), setup.frequency);
        self.post(move |a| {
            if silent.is_empty() { a.core.say(t("Otomatik ayar tamam"), Tone::Success, &if f.is_nan() { "DC".into() } else { units::four(f, "Hz") }); }
            else { a.core.say(&tf("{0} üzerinde sinyal bulunamadı.", &[&silent.iter().map(|c| format!("CH{c}")).collect::<Vec<_>>().join(", ")]), Tone::Danger, ""); }
        });
        Ok(())
    }
}
