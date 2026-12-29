//! Live screen: fixed controls on the left, the picture takes the rest of the window. The DS1000Z sends no video, so the
//! picture is made of screenshots; a click on a menu button of the picture presses that button on the scope.

use super::core::Core;
use super::keys::{self, List};
use super::theme::{self, at, card, combo, label, left_button, plain, strong, switch, text, Glyph, Role, Side};
use super::trace::{Scene, Settings};
use super::App;
use crate::i18n::t;
use crate::palette::{self as pal, Tone};
use crate::scope::{file_prefix, ScopeClient};
use crate::wave::{Error, Result};
use egui::{pos2, vec2, Color32, ColorImage, CursorIcon, Pos2, Rect, Sense, TextureHandle, Ui};
use std::io::Write;
use std::path::PathBuf;
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{sleep, spawn, JoinHandle};
use std::time::{Duration, Instant};

/// Frames of a recording for every second, with drawn curves and with screenshots; the scope gives fewer, each is repeated until the next one.
const RATES: [u64; 2] = [20, 5];

struct Fetching { client: Arc<ScopeClient>, stop: Arc<AtomicBool>, rest: Arc<AtomicBool>, wish: Arc<Mutex<Wish>> }
/// What the window tells the thread that fetches.
#[derive(Clone, Default)]
struct Wish { mode: Mode, /** Commands behind `:SYSTem:KEY:` in their order. */ keys: Vec<String>, settings: Settings }
struct Recording { file: PathBuf, stop: Arc<AtomicBool>, frame: Arc<Mutex<Arc<ColorImage>>>, since: Instant, writer: JoinHandle<()> }

#[derive(Default)]
pub struct LivePage {
    fetching: Option<Fetching>,
    texture: Option<TextureHandle>,
    pub frame: Option<Arc<ColorImage>>,
    /// Arrival of the last pictures, for the rate.
    seen: Vec<Instant>,
    recording: Option<Recording>,
    ending: Option<JoinHandle<()>>,
    shooting: bool,
    failure: String,
    failed_for: Option<Arc<ScopeClient>>,
    pub no_mouse: bool,
    mode: Mode,
    /// The open list of the last picture.
    list: Option<List>,
    /// The place of the last click, on the screen of the scope, and the time.
    clicked: Option<(Rect, Instant)>,
    /// Parts of a step of the wheel.
    wheel: f32,
}
/// Where the picture of a DS1000Z comes from. The others know screenshots only.
#[derive(Clone, Copy, Default, PartialEq, Debug)]
pub enum Mode { /** The points of the curves, drawn here. */ Raw, /** Screenshots that are not packed. */ Bmp, #[default] /** Packed screenshots. */ Png }
fn mode(core: &Core) -> Mode { if core.identity().z() { [Mode::Raw, Mode::Bmp, Mode::Png][core.prefs.number("LiveMode", 0, 2)] } else { Mode::Png } }
fn png(client: &ScopeClient) -> Result<Vec<u8>> { client.read_screen() }

impl LivePage {
    /// The picture is only fetched while it is on show or being recorded, and rests during a measurement.
    pub fn update(&mut self, core: &Core, active: bool) {
        let client = core.client.as_ref().filter(|_| !core.demo && !core.leaving);
        self.mode = mode(core);
        if let Some(f) = &self.fetching {
            let mut w = f.wish.lock().unwrap();
            if w.mode != self.mode { self.seen.clear(); }
            w.mode = self.mode;
            if let Some(s) = &core.scope { w.settings = Settings::of(s); }
            drop(w);
            f.rest.store(core.working, Ordering::Relaxed);
            if !client.is_some_and(|c| Arc::ptr_eq(c, &f.client)) || !active && self.recording.is_none() { self.stop(); }
        }
        if client.is_none() { self.end_recording(); self.texture = None; self.frame = None; self.failed_for = None; }
        let Some(client) = client else { return };
        if self.fetching.is_some() || !active && self.recording.is_none() || self.failed_for.as_ref().is_some_and(|c| Arc::ptr_eq(c, client)) { return; }
        let f = Fetching { client: client.clone(), stop: Default::default(), rest: Arc::new(AtomicBool::new(core.working)), wish: Arc::new(Mutex::new(Wish { mode: self.mode, keys: Vec::new(), settings: core.scope.as_ref().map(Settings::of).unwrap_or_default() })) };
        let (client, stop, rest, wish, poster) = (f.client.clone(), f.stop.clone(), f.rest.clone(), f.wish.clone(), core.poster.clone());
        self.fetching = Some(f);
        self.seen.clear();
        self.failure.clear();
        spawn(move || {
            let (mut missed, mut bmp) = (0, true);
            let mut scene = Scene::default();
            while !stop.load(Ordering::Relaxed) {
                if rest.load(Ordering::Relaxed) { scene = Scene::default(); sleep(Duration::from_millis(100)); continue; }
                let now = { let mut w = wish.lock().unwrap(); let now = w.clone(); w.keys.clear(); now };
                if !now.keys.is_empty() { scene.look(); }
                let made = super::core::guarded(|| {
                    // Sent between two pictures, one after the other, and with a rest, or the scope loses some.
                    for k in &now.keys { client.send(&format!(":SYSTem:KEY:{k}"))?; sleep(Duration::from_millis(120)); }
                    // A screenshot asked for too early holds the key back, up to six seconds; after 0.4 s it is there in the first picture.
                    if !now.keys.is_empty() { sleep(Duration::from_millis(300)); }
                    let screenshot = || super::any_image(&if bmp && now.mode != Mode::Png { client.read_picture() } else { client.read_screen() }?);
                    if now.mode == Mode::Raw { scene.next(&client, &now.settings, screenshot) } else { screenshot().map(Some) }
                });
                if stop.load(Ordering::Relaxed) { break; }
                match made {
                    Ok(None) => missed = 0,
                    Ok(Some(i)) => { missed = 0; let own = stop.clone(); poster.post(move |a| if !own.load(Ordering::Relaxed) { a.live.take(&a.core, i); }); }
                    // Another firmware may not know the quick format.
                    Err(Error::Garbled) if bmp && now.mode != Mode::Png => bmp = false,
                    // A single lost picture should not bother anybody.
                    Err(_) if missed < 2 => { missed += 1; sleep(Duration::from_millis(400)); }
                    Err(e) => { let c = client.clone(); poster.post(move |a| a.lost_picture(c, e)); break; }
                }
                sleep(Duration::from_millis(if now.mode == Mode::Raw { 3 } else { 30 })); // room for the other questions to the scope
            }
        });
    }
    fn stop(&mut self) { if let Some(f) = self.fetching.take() { f.stop.store(true, Ordering::Relaxed); } }
    fn take(&mut self, core: &Core, i: ColorImage) {
        let i = Arc::new(i);
        if let Some(r) = &self.recording { *r.frame.lock().unwrap() = i.clone(); }
        core.poster.show_texture(&mut self.texture, &i);
        self.list = keys::list_in(&i);
        self.frame = Some(i);
        self.seen.push(Instant::now());
        if self.seen.len() > if self.mode == Mode::Raw { 60 } else { 10 } { self.seen.remove(0); }
    }
    /// Pictures in a minute.
    pub fn rate(&self) -> Option<f64> { let (a, b) = (self.seen.first()?, self.seen.last()?); (self.seen.len() > 1).then(|| (self.seen.len() - 1) as f64 / b.duration_since(*a).as_secs_f64().max(1e-3) * 60.0) }

    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect) {
        let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
        card(ui, Rect::from_min_size(r.min, vec2(200.0, r.height())), &[260.0]);
        strong(ui, put(12.0, 8.0, 176.0, 26.0), t("Canlı Ekran"), 11.0, Tone::Ink);
        let connected = core.client.is_some() && !core.demo;
        let live = self.fetching.is_some();
        let (state, tone) = if !live { (t(if core.demo { "Demo" } else if connected { "Durduruldu" } else { "Bağlanmadı" }).to_string(), Tone::Muted) } else if core.working { (core.state.text.clone(), core.state.tone) } else {
            match self.rate() { Some(n) if self.mode == Mode::Raw => (format!("●  {}  ·  {:.0} {}", t("Canlı"), n / 60.0, t("kare/sn")), Tone::Success), Some(n) => (format!("●  {}  ·  {n:.0} {}", t("Canlı"), t("kare/dk")), Tone::Success), None => (t("Görüntü bekleniyor…").into(), Tone::Ink) }
        };
        label(ui, put(12.0, 34.0, 176.0, 22.0), &state, 9.0, tone);
        let recording = self.recording.is_some();
        let folder = core.prefs.save_folder();
        if left_button(ui, put(12.0, 68.0, 176.0, 38.0), Glyph::Camera, t("Ekran Görüntüsü"), Role::Accent, connected && !self.shooting && !core.asking && !core.working, 9.5) { self.shoot(core); }
        if left_button(ui, put(12.0, 114.0, 176.0, 38.0), if recording { Glyph::Stop } else { Glyph::Record }, t(if recording { "Kaydı Durdur" } else { "Kaydı Başlat" }), Role::Danger, recording || live && self.frame.is_some() && !core.asking, 9.5) { if recording { self.end_recording(); } else { self.ask_recording(core); } }
        if left_button(ui, put(12.0, 160.0, 176.0, 38.0), Glyph::Refresh, t("Görüntüyü Yenile"), Role::Normal, connected && !recording, 9.5) { self.stop(); self.failed_for = None; }
        if left_button(ui, put(12.0, 206.0, 176.0, 38.0), Glyph::Folder, t("Klasörü Aç"), Role::Normal, folder.is_some(), 9.5) { if let Some(f) = folder { if let Err(e) = Command::new("xdg-open").arg(f).stdout(Stdio::null()).stderr(Stdio::null()).spawn() { core.fail("Klasör açılamadı:", &e.into()); } } }
        let mut mouse = !self.no_mouse;
        if switch(ui, put(14.0, 272.0, 172.0, 28.0), t("Fareyle Kontrol"), &mut mouse, true) { self.no_mouse = !mouse; }
        if core.identity().z() {
            label(ui, put(12.0, 304.0, 176.0, 22.0), t("Görüntü Modu"), 9.0, Tone::Muted);
            let names = [format!("RAW  ·  ~16 {}", t("kare/sn")), format!("BMP  ·  ~2 {}", t("kare/sn")), format!("PNG  ·  ~72 {}", t("kare/dk"))];
            let mut chosen = core.prefs.number("LiveMode", 0, 2);
            if combo(ui, put(12.0, 326.0, 176.0, 30.0), &names, &mut chosen, true) { core.prefs.set_number("LiveMode", chosen); core.store(); }
        }
        if let Some(x) = &self.recording { let s = x.since.elapsed().as_secs(); strong(ui, put(12.0, 364.0, 176.0, 26.0), &format!("●  {}  {:02}:{:02}:{:02}", t("Kayıt"), s / 3600, s / 60 % 60, s % 60), 10.0, Tone::Danger); ui.ctx().request_repaint_after(Duration::from_millis(500)); }

        let place = Rect::from_min_max(pos2(r.left() + 212.0, r.top()), r.max);
        let message = if !connected { t(if core.demo { "Demo skopun canlı ekranı yoktur. Gerçek bir skopa bağlanın." } else { "Canlı ekran için skopa bağlanın." }).to_string() } else if !self.failure.is_empty() { self.failure.clone() } else { t("Görüntü bekleniyor…").into() };
        let (Some(texture), true) = (&self.texture, connected && self.failure.is_empty()) else { card(ui, place, &[]); return theme::paragraph(ui.painter(), place.shrink2(vec2(30.0, 10.0)), &message, plain(11.0), pal::muted()) };
        let size = texture.resolution_vec2();
        let scale = (place.width() / size.x).min(place.height() / size.y);
        let picture = Rect::from_min_size(place.min, size * scale);
        ui.painter().image(texture.id(), picture, Rect::from_min_max(Pos2::ZERO, pos2(1.0, 1.0)), Color32::WHITE);
        if core.working { text(ui.painter(), at(picture.left() + 10.0, picture.bottom() - 30.0, picture.width() - 20.0, 24.0), t("Ölçüm sırasında görüntü yenilenmez."), plain(10.0), pal::orange(), Side::Left); }
        let answer = theme::touch(ui, picture, Sense::click());
        if self.no_mouse || core.working || !core.identity().z() { return; }
        self.mouse(ui, picture, &answer);
    }
    /// Clicks, the wheel and its button on the picture.
    fn mouse(&mut self, ui: &Ui, picture: Rect, answer: &egui::Response) {
        let to_scope = |p: Pos2| ((p.x - picture.left()) / picture.width() * 800.0, (p.y - picture.top()) / picture.height() * 480.0);
        let on_picture = |r: Rect| Rect::from_min_max(picture.min + r.min.to_vec2() * picture.width() / 800.0, picture.min + r.max.to_vec2() * picture.width() / 800.0);
        // The scope answers after about a second, so the click itself is shown at once.
        const SHOWN: f32 = 1.2;
        if let Some((area, when)) = self.clicked {
            let left = 1.0 - when.elapsed().as_secs_f32() / SHOWN;
            if left > 0.0 { ui.painter().rect_filled(on_picture(area), 4.0, Color32::from_white_alpha((left * 110.0) as u8)); ui.ctx().request_repaint_after(Duration::from_millis(30)); } else { self.clicked = None; }
        }
        let (Some(f), Some(p)) = (&self.fetching, answer.hover_pos().map(to_scope)) else { return };
        let since = self.clicked.map_or(f32::MAX, |c| c.1.elapsed().as_secs_f32());
        let mut keys = Vec::new();
        if let Some(target) = keys::target_at(p.0, p.1, self.list) {
            ui.ctx().set_cursor_icon(CursorIcon::PointingHand);
            ui.painter().rect_stroke(on_picture(target.area), 4.0, egui::Stroke::new(1.0, Color32::from_white_alpha(90)), egui::StrokeKind::Inside);
            // A second click on a channel would switch it off, one on a list would count from a line that is no longer chosen.
            let again = since < SHOWN && (target.keys.len() > 1 || target.keys[0] == keys::push() || target.keys[0].contains("CH"));
            if answer.clicked() && !again { keys = target.keys; self.clicked = Some((target.area, Instant::now())); }
        }
        if answer.clicked_by(egui::PointerButton::Middle) { keys.push(keys::push()); }
        self.wheel += ui.input(|i| i.events.iter().map(|e| match e { egui::Event::MouseWheel { unit: egui::MouseWheelUnit::Point, delta, .. } => delta.y / 50.0, egui::Event::MouseWheel { delta, .. } => delta.y, _ => 0.0 }).sum::<f32>());
        let steps = self.wheel.trunc();
        self.wheel -= steps;
        for _ in 0..steps.abs().min(10.0) as usize { keys.push(keys::wheel_at(p.0, steps < 0.0, self.list.is_some())); }
        if keys.is_empty() { return; }
        let mut wish = f.wish.lock().unwrap();
        // Turning on while the scope is still busy should not go on for minutes.
        if wish.keys.len() < 20 { wish.keys.extend(keys); }
    }
    fn ask(&mut self, core: &mut Core, kind: &str, ending: &'static str, then: impl FnOnce(&mut App, PathBuf) + Send + 'static) {
        let name = format!("{}{}.{ending}", file_prefix(&core.model()), chrono::Local::now().format("%Y-%m-%d_%H-%M-%S"));
        core.ask_named(name, kind, ending, then);
    }
    fn shoot(&mut self, core: &mut Core) {
        let Some(client) = core.client.clone() else { return };
        self.shooting = true;
        let poster = core.poster.clone();
        // Taken at once, the question comes afterwards.
        spawn(move || { let made = super::core::guarded(|| png(&client)); poster.post(move |a| { a.live.shooting = false; match made { Ok(bytes) => a.live.ask(&mut a.core, "PNG Resmi", "png", move |a, file| a.core.write(file, move |f| crate::file::finish(f, |f| Ok(f.write_all(&bytes)?)))), Err(e) => a.core.fail("Ekran görüntüsü alınamadı:", &e) } }); });
    }
    fn ask_recording(&mut self, core: &mut Core) { self.ask(core, "MP4 Videosu", "mp4", |a, file| { if let Err(e) = a.live.record(&a.core, file.clone()) { a.core.fail("Kayıt başlatılamadı:", &e); } else { let text = t("Kayıt başladı.").to_string(); a.core.say(&text, Tone::Ink, &file.display().to_string()); } }); }
    pub fn record(&mut self, core: &Core, file: PathBuf) -> Result<()> {
        let Some(first) = self.frame.clone() else { return Err(Error::Other(t("Görüntü bekleniyor…").into())) };
        if self.recording.is_some() { return Ok(()); }
        let (w, h) = (first.width(), first.height());
        let rate = RATES[(self.mode != Mode::Raw) as usize];
        let mut child = Command::new("ffmpeg")
            .args(["-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", &format!("{w}x{h}"), "-r", &rate.to_string(), "-i", "-", "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-f", "mp4"])
            .arg(&file).stdin(Stdio::piped()).stdout(Stdio::null()).stderr(Stdio::piped()).spawn()
            .map_err(|e| if e.kind() == std::io::ErrorKind::NotFound { Error::Other(t("Kaydı oluşturmak için ffmpeg gerekir.").into()) } else { e.into() })?;
        let stop: Arc<AtomicBool> = Default::default();
        let frame = Arc::new(Mutex::new(first));
        let since = Instant::now();
        let (ended, latest, name, poster) = (stop.clone(), frame.clone(), file.clone(), core.poster.clone());
        let writer = spawn(move || {
            let mut to = child.stdin.take().unwrap();
            let (mut written, mut broken) = (0, false);
            let mut bytes = Vec::new();
            let mut of: Option<Arc<ColorImage>> = None;
            loop {
                let last = ended.load(Ordering::Relaxed);
                let due = (since.elapsed().as_millis() as u64 * rate / 1000 + 1).max(written);
                let now = latest.lock().unwrap().clone();
                if !of.as_ref().is_some_and(|o| Arc::ptr_eq(o, &now)) && now.width() == w && now.height() == h { bytes = now.pixels().iter().flat_map(|c| [c.r(), c.g(), c.b()]).collect(); of = Some(now); }
                while written < due && !broken { broken = to.write_all(&bytes).is_err(); written += 1; }
                if last || broken { break; }
                sleep(Duration::from_millis(1000 / rate / 2));
            }
            drop(to);
            let done = child.wait_with_output();
            let problem = match done { Ok(o) if o.status.success() => None, Ok(o) => Some(String::from_utf8_lossy(&o.stderr).lines().last().unwrap_or("ffmpeg").to_string()), Err(e) => Some(e.to_string()) };
            poster.post(move |a| match problem { None => a.core.saved(&name), Some(s) => { a.live.recording = None; a.core.fail("Kayıt durdu:", &Error::Other(s)); } });
        });
        self.recording = Some(Recording { file, stop, frame, since, writer });
        Ok(())
    }
    pub fn end_recording(&mut self) { if let Some(r) = self.recording.take() { r.stop.store(true, Ordering::Relaxed); self.ending = Some(r.writer); } }
    pub fn recorded(&self) -> Option<&PathBuf> { self.recording.as_ref().map(|r| &r.file) }
    /// Waits until a running recording is safely on disk.
    pub fn shutdown(&mut self) {
        self.stop();
        self.end_recording();
        if let Some(w) = self.ending.take() { let until = Instant::now() + Duration::from_secs(5); while !w.is_finished() && Instant::now() < until { sleep(Duration::from_millis(20)); } }
    }
}
impl App {
    fn lost_picture(&mut self, c: Arc<ScopeClient>, e: Error) {
        if !self.live.fetching.as_ref().is_some_and(|f| Arc::ptr_eq(&f.client, &c)) { return; }
        self.live.stop();
        self.live.end_recording();
        self.live.failure = format!("{} {e}", t("Canlı görüntü alınamadı:"));
        self.live.failed_for = Some(c);
        self.core.fail("Canlı görüntü alınamadı:", &e);
    }
}
