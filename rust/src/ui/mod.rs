//! The window: connection, tabs, one page at a time, status line and log.

pub mod core;
mod device;
mod emission;
mod harmonic;
mod help;
pub mod keys;
pub mod live;
mod power;
pub mod quad;
pub mod raster;
pub mod spectrum;
pub mod theme;
pub mod trace;
pub mod waves;

use crate::file::{Kind, Part, Saved};
use crate::i18n::{set_english, t};
use crate::palette::{self as pal, set_dark, Tone};
use crate::power::{analyze, PowerResult};
use crate::prefs::Preferences;
use crate::scope::is_demo;
use crate::wave::{Error, Result, Wave};
use self::core::{guarded, heavily, Core, Post, Poster, State};
use egui::{pos2, vec2, Color32, CursorIcon, Event, Rect, Sense, Stroke, StrokeKind, Ui, ViewportCommand};
use help::Wiring;
use std::path::PathBuf;
use std::sync::mpsc::Receiver;
use std::sync::Arc;
use theme::{at, bold, card, mono, plain, strong, text, Button, Glyph, Role, Side};

pub const AUTHOR_URL: &str = "https://www.firatdeveci.com";
/// Smallest inside of the window; every page fits in it.
pub const SMALLEST: egui::Vec2 = vec2(1100.0, 728.0);
/// The caption bar with the name, the language and the theme.
const CAPTION: f32 = 34.0;
/// Handle in the bottom right corner.
const GRIP: f32 = 24.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Tab { Device, Live, Power, Harmonics, Fft, Efficiency, ThreePhase }
pub const TABS: [(Tab, &str); 7] = [(Tab::Device, "Cihaz"), (Tab::Live, "Canlı Ekran"), (Tab::Power, "Güç Kalitesi"), (Tab::Harmonics, "Harmonikler"), (Tab::Fft, "FFT"), (Tab::Efficiency, "Verim"), (Tab::ThreePhase, "3-Faz Güç")];

type Choice = Box<dyn FnOnce(&mut App)>;
/// A question with several answers; "İptal" is always there.
pub struct Dialog { title: String, text: String, choices: Vec<(String, Choice)> }
impl Dialog {
    pub fn new(title: &str, text: &str) -> Dialog { Dialog { title: title.into(), text: text.into(), choices: vec![] } }
    pub fn with(mut self, label: &str, then: impl FnOnce(&mut App) + 'static) -> Dialog { self.choices.push((label.into(), Box::new(then))); self }
}

pub struct App {
    pub core: Core,
    pub power: power::PowerPage,
    pub harmonics: harmonic::HarmonicPage,
    pub fft: spectrum::FftPage,
    pub efficiency: quad::EfficiencyPage,
    pub phases: quad::PhasePage,
    pub live: live::LivePage,
    from: Receiver<Post>,
    pub tab: Tab,
    helping: Option<Wiring>,
    pub dialog: Option<Dialog>,
    pub show_log: bool,
    icon: Option<egui::TextureHandle>,
    title: String,
}

impl App {
    pub fn new(ctx: &egui::Context, prefs: Preferences) -> App {
        set_dark(prefs.dark());
        set_english(prefs.english());
        theme::install(ctx);
        let (poster, from) = Poster::new(ctx.clone());
        let mut core = Core::new(prefs, poster);
        if is_demo(&core.address) { core.address = t("Demo Skop").into(); }
        core.add_log(t("Program hazır."));
        let picture = |name: &str, bytes: &[u8]| png_image(bytes).ok().map(|i| ctx.load_texture(name, i, egui::TextureOptions::LINEAR.with_mipmap_mode(Some(egui::TextureFilter::Linear))));
        let icon = picture("icon", include_bytes!("../../assets/app.png"));
        let fft = spectrum::FftPage::new(&core.prefs);
        App { core, power: Default::default(), harmonics: Default::default(), fft, efficiency: Default::default(), phases: Default::default(), live: Default::default(), from, tab: Tab::Device, helping: None, dialog: None, show_log: false, icon, title: String::new() }
    }
    pub fn select(&mut self, tab: Tab) { self.tab = tab; self.helping = None; }
    /// Does what the workers have finished.
    pub fn settle(&mut self) {
        while let Ok(f) = self.from.try_recv() { if let Err(e) = guarded(|| { f(self); Ok(()) }) { self.report_failure(&e); } }
        if self.core.leaving && !self.core.working { self.core.leaving = false; self.core.busy = None; self.core.drop_link(); self.core.set_status(t("Bağlantı kesildi.")); }
        self.fft.follow(&self.core);
    }
    fn idle(&self) -> bool { self.core.busy.is_none() && !self.core.working && self.core.saving == 0 && !self.core.asking }

    // ----- files: they belong to the measurement of the page that is open -----
    fn latest(&self) -> Option<Arc<PowerResult>> {
        match self.tab { Tab::Power | Tab::Harmonics => self.core.last.clone(), Tab::Fft => self.fft.latest(), Tab::Efficiency => self.efficiency.latest(), Tab::ThreePhase => self.phases.latest(), _ => None }
    }
    fn subject(&self) -> &'static str { match self.tab { Tab::Fft => "FFT", Tab::Efficiency => t("Verim"), Tab::ThreePhase => t("3-Faz Güç"), _ => t("Güç Kalitesi") } }
    pub fn save_measurement(&mut self) {
        let Some(r) = self.latest() else { return };
        let saved = match self.tab { Tab::Fft => self.fft.pack(), Tab::Efficiency => self.efficiency.pack(), Tab::ThreePhase => self.phases.pack(), _ => self.core.pack() };
        let (Some(saved), subject) = (saved, self.subject()) else { return };
        self.core.ask_save(&r, subject, "Ölçüm Kaydı", crate::file::EXTENSION, move |a, file| { let progress = a.core.progress("Kaydediliyor"); a.core.write(file, move |f| saved.save(f, &progress)); });
    }
    pub fn report(&mut self) -> Option<crate::report::Report> {
        match self.tab {
            Tab::Fft => self.fft.report(),
            Tab::Efficiency => self.efficiency.report(),
            Tab::ThreePhase => self.phases.report(),
            _ => { let mut p = self.power.report(self.core.last.as_ref()?); harmonic::add_to(&mut p, &self.core); Some(p) }
        }
    }
    pub fn save_report(&mut self) {
        let (Some(r), Some(report), subject) = (self.latest(), self.report(), self.subject()) else { return };
        self.core.ask_save(&r, subject, "PDF Belgesi", "pdf", move |a, file| a.core.write(file, move |f| report.save(f)));
    }
    /// Works without a scope; the page that belongs to the measurement comes to the front.
    pub fn open_measurement(&mut self) { self.core.ask_open(|a, file| a.open(file)); }
    pub fn open(&mut self, file: PathBuf) {
        let progress = self.core.progress("Açılıyor");
        self.core.background(true, "Açılamadı:", move || {
            let m = Saved::load(&file, &progress)?; heavily(move || {
            let (tab, show): (Tab, Post) = match m.kind {
                Kind::Efficiency => (Tab::Efficiency, quad::EfficiencyPage::open(m)?),
                Kind::ThreePhase => (Tab::ThreePhase, quad::PhasePage::open(m)?),
                Kind::Spectrum => (Tab::Fft, spectrum::FftPage::open(m)?),
                Kind::Power => (Tab::Power, open_power(m)?),
            };
            Ok(Box::new(move |a: &mut App| {
                show(a);
                if tab != Tab::Power || !matches!(a.tab, Tab::Harmonics | Tab::Fft) { a.select(tab); }
                a.core.say(&format!("{}  ·  {}", t("Açıldı"), file.file_name().unwrap_or_default().to_string_lossy()), Tone::Success, "");
            }) as Post) })
        });
    }

    // ----- the window -----
    /// An unexpected error neither ends the program nor stops the window; the page that had it is left.
    pub fn show(&mut self, ui: &mut Ui) {
        if let Err(e) = guarded(|| { self.draw(ui); Ok(()) }) { self.dialog = None; self.show_log = false; self.select(Tab::Device); self.report_failure(&e); ui.ctx().request_repaint(); }
    }
    fn report_failure(&mut self, e: &Error) { self.core.add_log(&e.to_string()); self.core.show_notice(t("Beklenmeyen hata, ayrıntı günlükte."), Tone::Danger); }
    fn draw(&mut self, ui: &mut Ui) {
        self.settle();
        self.core.hold = ui.input(|i| i.pointer.primary_down()) && self.tab == Tab::Live;
        self.core.tick();
        let ctx = ui.ctx().clone();
        self.closing(&ctx);
        let title = self.core.window_title();
        if title != self.title { ctx.send_viewport_cmd(ViewportCommand::Title(title.clone())); self.title = title; }
        let whole = ctx.content_rect();
        let full = ctx.input(|i| i.viewport().maximized.unwrap_or(false) || i.viewport().fullscreen.unwrap_or(false));
        ui.painter().rect_filled(whole, 0.0, pal::border());
        let inside = if full { whole } else { whole.shrink(1.0) };
        ui.painter().rect_filled(inside, 0.0, pal::window());
        let edge = if full { None } else { ctx.input(|i| i.pointer.latest_pos()).and_then(|p| edge_at(whole, p)) };
        self.caption(ui, Rect::from_min_size(inside.min, vec2(inside.width(), CAPTION)), full, edge.is_some());
        let r = Rect::from_min_max(pos2(inside.left(), inside.top() + CAPTION), inside.max);
        self.connection(ui, at(r.left() + 12.0, r.top() + 4.0, r.width() - 24.0, 58.0));
        self.tabs(ui, at(r.left() + 12.0, r.top() + 68.0, r.width() - 24.0, 34.0));
        let page = Rect::from_min_max(pos2(r.left() + 12.0, r.top() + 110.0), pos2(r.right() - 12.0, r.bottom() - 42.0));
        self.live.update(&self.core, self.tab == Tab::Live && self.helping.is_none());
        match (self.helping, self.tab) {
            (Some(kind), _) => {
                let c = &self.core;
                let channels = match kind { Wiring::Efficiency => c.prefs.quad("Efficiency").to_vec(), Wiring::ThreePhase => c.prefs.quad("ThreePhase").to_vec(), Wiring::Spectrum | Wiring::Emission => vec![self.fft.channel(c)], _ => c.selected().to_vec() };
                help::show(ui, page, kind, &channels);
            }
            (_, Tab::Device) => device::show(&mut self.core, ui, page),
            (_, Tab::Live) => self.live.show(&mut self.core, ui, page),
            (_, Tab::Power) => self.power.show(&mut self.core, ui, page, &mut self.dialog),
            (_, Tab::Harmonics) => self.harmonics.show(&mut self.core, ui, page),
            (_, Tab::Fft) => if self.fft.show(&mut self.core, ui, page) { self.helping = Some(Wiring::Emission); },
            (_, Tab::Efficiency) => self.efficiency.show(&mut self.core, ui, page),
            (_, Tab::ThreePhase) => self.phases.show(&mut self.core, ui, page),
        }
        self.footer(ui, at(r.left() + 12.0, r.bottom() - 36.0, r.width() - 24.0, 28.0));
        if self.show_log { self.log(&ctx, Rect::from_min_max(pos2(page.right() - 380.0, page.top()), page.max)); }
        self.question(&ctx);
        if !full { for row in 0..3 { for column in 0..=row { ui.painter().circle_filled(pos2(inside.right() - 4.7 - column as f32 * 5.0, inside.bottom() - 4.7 - (2 - row) as f32 * 5.0), 1.3, pal::muted()); } } }
        if let Some((direction, cursor)) = edge { ctx.set_cursor_icon(cursor); if ctx.input(|i| i.pointer.primary_pressed()) { ctx.send_viewport_cmd(ViewportCommand::BeginResize(direction)); } }
    }
    // Closing waits for running work, so that the scope gets its settings back and a file is complete. Asked again after a few seconds, it no longer waits.
    fn closing(&mut self, ctx: &egui::Context) {
        let still = self.core.busy.is_some() || self.core.working || self.core.saving > 0;
        let patient = self.core.closing_down.is_none_or(|s| s.elapsed() < std::time::Duration::from_secs(4));
        if ctx.input(|i| i.viewport().close_requested()) && still && patient {
            ctx.send_viewport_cmd(ViewportCommand::CancelClose);
            if self.core.closing_down.is_none() { self.core.closing_down = Some(std::time::Instant::now()); self.core.cancel(); if let Some(s) = &self.core.searching { s.cancel(); } let text = t("Kapatılıyor…").to_string(); self.core.keep_notice(&text, Tone::Accent, None); }
        } else if self.core.closing_down.is_some() && !still { ctx.send_viewport_cmd(ViewportCommand::Close); }
    }
    pub fn exit(&mut self) { self.live.shutdown(); self.core.finish(); }

    /// The program draws its own caption bar, like the original.
    fn caption(&mut self, ui: &mut Ui, r: Rect, full: bool, on_edge: bool) {
        let ctx = ui.ctx().clone();
        let left = r.right() - 262.0;
        let handle = theme::touch(ui, Rect::from_min_max(r.min, pos2(left, r.bottom())), Sense::click_and_drag());
        if handle.double_clicked() { ctx.send_viewport_cmd(ViewportCommand::Maximized(!full)); } else if handle.drag_started_by(egui::PointerButton::Primary) && !on_edge { ctx.send_viewport_cmd(ViewportCommand::StartDrag); }
        if let Some(icon) = &self.icon { ui.painter().image(icon.id(), at(r.left() + 9.0, r.top() + 8.0, 18.0, 18.0), Rect::from_min_max(pos2(0.0, 0.0), pos2(1.0, 1.0)), Color32::WHITE); }
        text(ui.painter(), Rect::from_min_max(pos2(r.left() + 36.0, r.top()), pos2(left - 6.0, r.bottom())), &self.title, plain(9.0), pal::ink(), Side::Left);
        for (k, kind) in [Caption::Minimize, Caption::Maximize(full), Caption::Close].into_iter().enumerate() {
            if !caption_button(ui, at(left + 142.0 + k as f32 * 40.0, r.top(), 40.0, r.height()), kind) || on_edge { continue; }
            ctx.send_viewport_cmd(match kind { Caption::Minimize => ViewportCommand::Minimized(true), Caption::Maximize(_) => ViewportCommand::Maximized(!full), Caption::Close => ViewportCommand::Close });
        }
        let mut language = self.core.prefs.english() as usize;
        if theme::combo(ui, at(left, r.top() + 5.0, 58.0, 24.0), &["TR", "EN"], &mut language, true) {
            self.core.prefs.set_flag("English", language == 1);
            set_english(language == 1);
            if is_demo(&self.core.address) { self.core.address = t("Demo Skop").into(); }
            self.core.set_status("");
            if !self.core.working { self.core.idle(); }
            self.fft.forget_state();
            self.efficiency.side.state = None;
            self.phases.side.state = None;
            self.core.store();
        }
        let mut dark = pal::dark();
        if theme::theme_switch(ui, at(left + 64.0, r.top() + 7.0, 68.0, 20.0), &mut dark) { set_dark(dark); theme::paint(ui.ctx()); self.core.prefs.set_flag("Dark", dark); self.core.store(); }
    }
    fn connection(&mut self, ui: &mut Ui, r: Rect) {
        card(ui, r, &[]);
        let connected = self.core.client.is_some();
        let free = self.core.busy.is_none() || !self.core.busy_shown();
        let open = !connected && free;
        if self.address(ui, at(r.left() + 14.0, r.top() + 14.0, 190.0, 30.0), open) { self.core.connect(); }
        let files = self.idle();
        let result = files && self.latest().is_some();
        let mut x = r.left() + 216.0;
        let mut put = |glyph, key: &str, role, wide: f32, enabled, hint: &str, gap: f32| { let hit = Button { glyph, text: t(key), role, enabled, hint: if hint.is_empty() { "" } else { t(hint) }, ..Default::default() }.show(ui, at(x, r.top() + 12.0, wide, 34.0)); x += wide + gap; hit };
        let pressed = [
            put(Glyph::Connect, "Bağlan", Role::Success, 108.0, open, "", 8.0),
            put(Glyph::Disconnect, "Bağlantı Kes", Role::Danger, 140.0, connected && free, "", 8.0),
            put(Glyph::Search, "Skop Ara", Role::Accent, 126.0, open, "", 8.0),
            put(Glyph::Cancel, "İptal", Role::Warning, 86.0, self.core.searching.is_some(), "", 8.0),
            put(Glyph::Folder, "Aç", Role::Normal, 82.0, files, "Kayıtlı Ölçümü Aç", 5.0),
            put(Glyph::Save, "Kaydet", Role::Normal, 86.0, result, "Ölçümü Sonra Açmak İçin Kaydet", 5.0),
            put(Glyph::Document, "PDF Rapor", Role::Normal, 120.0, result, "Ölçümü PDF Rapor Olarak Kaydet", 8.0),
        ].iter().position(|&x| x);
        match pressed {
            Some(0) => self.core.connect(),
            Some(1) => self.core.disconnect(),
            Some(2) => self.core.search(),
            Some(3) => if let Some(s) = &self.core.searching { s.cancel(); },
            Some(4) => self.open_measurement(),
            Some(5) => self.save_measurement(),
            Some(6) => self.save_report(),
            _ => {}
        }
        if let Some(logo) = &self.icon {
            let place = at(r.right() - 60.0, r.top() + 5.0, 48.0, 48.0);
            ui.painter().image(logo.id(), place, Rect::from_min_max(pos2(0.0, 0.0), pos2(1.0, 1.0)), Color32::WHITE);
            let answer = theme::touch(ui, place, Sense::click()).on_hover_cursor(CursorIcon::PointingHand);
            if answer.clicked() { ui.ctx().open_url(egui::OpenUrl::new_tab(AUTHOR_URL)); }
            answer.on_hover_text("Fırat Deveci");
        }
    }
    /// The address can be typed or chosen. True when Enter was pressed.
    fn address(&mut self, ui: &mut Ui, r: Rect, enabled: bool) -> bool {
        let id = ui.scope_id().with("address");
        let focused = ui.memory(|m| m.has_focus(id));
        ui.painter().rect(r, 7.0, if enabled { pal::field() } else { pal::disabled() }, Stroke::new(1.0, if focused && enabled { pal::blue() } else { pal::border() }), StrokeKind::Inside);
        let c = pos2(r.right() - 14.0, r.center().y);
        ui.painter().line(vec![pos2(c.x - 4.0, c.y - 2.0), pos2(c.x, c.y + 2.0), pos2(c.x + 4.0, c.y - 2.0)], Stroke::new(1.5, if enabled { pal::ink() } else { pal::disabled_ink() }));
        let place = Rect::from_min_max(pos2(r.left() + 9.0, r.top()), pos2(r.right() - 28.0, r.bottom()));
        if !enabled { text(ui.painter(), place, &self.core.address, plain(10.0), pal::disabled_ink(), Side::Left); return false; }
        let answer = ui.put(place, egui::TextEdit::singleline(&mut self.core.address).id(id).font(plain(10.0)).frame(egui::Frame::NONE).align(egui::Align2::LEFT_CENTER).desired_width(place.width()));
        let entered = answer.lost_focus() && ui.input(|i| i.key_pressed(egui::Key::Enter));
        answer.on_hover_text(t("Skop Adresi"));
        let arrow = theme::touch(ui, at(r.right() - 28.0, r.top(), 28.0, r.height()), Sense::click()).on_hover_cursor(CursorIcon::PointingHand);
        let mut all = self.core.found.clone();
        let host = self.core.prefs.host();
        if all.is_empty() && !is_demo(&host) { all.push(host); }
        all.push(t("Demo Skop").into());
        egui::Popup::from_toggle_button_response(&arrow).align(egui::RectAlign::BOTTOM_END).gap(2.0).frame(egui::Frame::NONE.fill(pal::field()).stroke(Stroke::new(1.0, pal::border())).corner_radius(6.0).inner_margin(3.0)).show(|ui| {
            ui.spacing_mut().item_spacing = vec2(0.0, 0.0);
            for s in all {
                let (row, answer) = ui.allocate_exact_size(vec2(182.0, 26.0), Sense::click());
                if answer.hovered() { ui.painter().rect_filled(row, 4.0, pal::accent_fill()); }
                text(ui.painter(), row.shrink2(vec2(7.0, 0.0)), &s, plain(9.5), if answer.hovered() { Color32::WHITE } else { pal::ink() }, Side::Left);
                if answer.clicked() { self.core.address = s; ui.close(); }
            }
        });
        entered
    }
    fn tabs(&mut self, ui: &mut Ui, r: Rect) {
        for (k, (tab, key)) in TABS.iter().enumerate() { if (Button { text: t(key), role: Role::Tab(self.tab == *tab), ..Default::default() }).show(ui, at(r.left() + k as f32 * 129.0, r.top(), 127.0, 34.0)) { self.select(*tab); } }
        let on = self.helping.is_some();
        let key = if on { "Yardımı Kapat" } else if self.tab == Tab::Fft { "FFT Yardımı" } else { "Bağlantı Yardımı" };
        if theme::button(ui, at(r.right() - 168.0, r.top(), 168.0, 34.0), Glyph::Help, t(key), if on { Role::Accent } else { Role::Normal }, true) { self.helping = if on { None } else { Some(Wiring::of(self.tab)) }; }
    }
    fn footer(&mut self, ui: &mut Ui, r: Rect) {
        let (s, tone, count) = self.core.status();
        let place = Rect::from_min_max(pos2(r.left() + 4.0, r.top()), pos2(r.right() - 54.0, r.bottom()));
        let toned = if count >= s.len() { s.as_str() } else { &s[..count] };
        let end = text(ui.painter(), place, toned, plain(9.0), tone.color(), Side::Left);
        if toned.len() < s.len() { text(ui.painter(), Rect::from_min_max(pos2(end.right(), r.top()), place.max), &s[count..], plain(9.0), pal::muted(), Side::Left); }
        if (Button { glyph: Glyph::Menu, hint: t("Günlüğü Aç/Kapat"), ..Default::default() }).show(ui, at(r.right() - 40.0, r.top(), 40.0, 28.0)) { self.show_log = !self.show_log; }
    }
    fn log(&mut self, ctx: &egui::Context, r: Rect) {
        egui::Area::new(egui::Id::unique("log")).order(egui::Order::Middle).fixed_pos(r.min).show(ctx, |ui| {
            ui.set_min_size(r.size());
            ui.interact(r, ui.scope_id().with("ground"), Sense::click_and_drag()); // nothing below the card gets the mouse
            card(ui, r, &[]);
            strong(ui, at(r.left() + 14.0, r.top() + 8.0, 80.0, 26.0), t("Günlük"), 11.0, Tone::Ink);
            let mut raw = self.core.raw.load(std::sync::atomic::Ordering::Relaxed);
            if theme::switch(ui, at(r.left() + 110.0, r.top() + 8.0, 130.0, 26.0), t("Ham Veri"), &mut raw, true) { self.core.raw.store(raw, std::sync::atomic::Ordering::Relaxed); }
            if theme::button(ui, at(r.left() + 248.0, r.top() + 7.0, 84.0, 28.0), Glyph::None, t("Temizle"), Role::Normal, true) { self.core.log.clear(); }
            if (Button { glyph: Glyph::Close, hint: t("Günlüğü Kapat"), ..Default::default() }).show(ui, at(r.left() + 340.0, r.top() + 7.0, 30.0, 28.0)) { self.show_log = false; }
            let all = self.core.log.iter().map(String::as_str).collect::<Vec<_>>().join("\n");
            let place = Rect::from_min_max(pos2(r.left() + 10.0, r.top() + 42.0), pos2(r.right() - 10.0, r.bottom() - 10.0));
            let mut inner = ui.new_child(egui::UiBuilder::new().max_rect(place));
            egui::ScrollArea::vertical().auto_shrink([false, false]).stick_to_bottom(true).show(&mut inner, |ui| { ui.add(egui::TextEdit::multiline(&mut all.as_str()).font(mono(8.5)).text_color(pal::ink()).frame(egui::Frame::NONE).desired_width(f32::INFINITY)); });
        });
    }
    fn question(&mut self, ctx: &egui::Context) {
        let Some(d) = &self.dialog else { return };
        let mut chosen = None;
        let answer = egui::Modal::new(egui::Id::unique("question")).frame(egui::Frame::NONE.fill(pal::panel()).stroke(Stroke::new(1.0, pal::border())).corner_radius(10.0).inner_margin(18.0)).show(ctx, |ui| {
            ui.set_width(440.0);
            ui.label(egui::RichText::new(&d.title).font(bold(12.0)));
            if !d.text.is_empty() { ui.add_space(8.0); ui.label(egui::RichText::new(&d.text).font(plain(9.5)).color(pal::muted())); }
            ui.add_space(14.0);
            for (k, s) in d.choices.iter().map(|c| c.0.as_str()).chain([t("İptal")]).enumerate() {
                let (r, _) = ui.allocate_exact_size(vec2(440.0, 34.0), Sense::hover());
                if theme::button(ui, r, Glyph::None, s, if k == 0 { Role::Accent } else { Role::Normal }, true) { chosen = Some(k); }
            }
        });
        if chosen.is_none() && !answer.should_close() { return; }
        self.choose(chosen);
    }
    /// Ends the question with one of its answers, or with none.
    pub fn choose(&mut self, answer: Option<usize>) { if let (Some(d), Some(k)) = (self.dialog.take(), answer) { if let Some((_, then)) = d.choices.into_iter().nth(k) { then(self); } } }
}
#[derive(Clone, Copy)]
enum Caption { Minimize, Maximize(bool), Close }
fn caption_button(ui: &Ui, r: Rect, kind: Caption) -> bool {
    let answer = theme::touch(ui, r, Sense::click());
    let red = answer.hovered() && matches!(kind, Caption::Close);
    let ground = if red { pal::danger_fill() } else if answer.hovered() { pal::field_hover() } else { pal::window() };
    let p = ui.painter();
    p.rect_filled(r, 0.0, ground);
    let o = r.center() - vec2(5.0, 5.0);
    let pen = Stroke::new(1.2, if red { Color32::WHITE } else { pal::ink() });
    let square = |x: f32, y: f32, w: f32| { p.rect(at(o.x + x, o.y + y, w, w), 0.0, ground, pen, StrokeKind::Middle); };
    match kind {
        Caption::Minimize => { p.line_segment([o + vec2(0.0, 6.0), o + vec2(10.0, 6.0)], pen); }
        Caption::Close => { p.line_segment([o + vec2(1.0, 1.0), o + vec2(9.0, 9.0)], pen); p.line_segment([o + vec2(9.0, 1.0), o + vec2(1.0, 9.0)], pen); }
        Caption::Maximize(true) => { square(3.0, 0.0, 7.0); square(0.0, 3.0, 7.0); }
        Caption::Maximize(false) => square(0.0, 0.0, 10.0),
    }
    answer.clicked()
}
/// The edge of the window at a place: 8 pixels wide, 4 at the top, the bottom right corner as large as its handle.
fn edge_at(r: Rect, p: egui::Pos2) -> Option<(egui::ResizeDirection, CursorIcon)> {
    use egui::ResizeDirection as D;
    if !r.contains(p) { return None; }
    let (right, bottom) = (r.right() - p.x, r.bottom() - p.y);
    if right <= GRIP && bottom <= GRIP { return Some((D::SouthEast, CursorIcon::ResizeNwSe)); }
    let (l, e, n, s) = (p.x - r.left() < 8.0, right <= 8.0, p.y - r.top() < 4.0, bottom <= 8.0);
    Some(match (n, s, l, e) {
        (true, _, true, _) => (D::NorthWest, CursorIcon::ResizeNwSe), (true, _, _, true) => (D::NorthEast, CursorIcon::ResizeNeSw), (true, ..) => (D::North, CursorIcon::ResizeVertical),
        (_, true, true, _) => (D::SouthWest, CursorIcon::ResizeNeSw), (_, true, ..) => (D::South, CursorIcon::ResizeVertical),
        (_, _, true, _) => (D::West, CursorIcon::ResizeHorizontal), (_, _, _, true) => (D::East, CursorIcon::ResizeHorizontal), _ => return None,
    })
}
impl eframe::App for App {
    fn ui(&mut self, ui: &mut Ui, _: &mut eframe::Frame) { self.show(ui); }
    fn on_exit(&mut self, _: Option<&eframe::glow::Context>) { self.exit(); }
    fn persist_egui_memory(&self) -> bool { false }
}

fn open_power(m: Saved) -> Result<Post> {
    let part: &Part = &m.parts[0];
    let wave = |k: usize| -> Option<Arc<Wave>> { part.waves.get(k).cloned().flatten() };
    let mut r = analyze(wave(0), wave(1), None)?;
    part.mark(&mut r);
    Ok(Box::new(move |a: &mut App| { a.core.state = State::from_file(&r); a.core.last = Some(Arc::new(r)); }))
}
/// Reads a picture of the scope, BMP or PNG.
pub fn any_image(bytes: &[u8]) -> Result<egui::ColorImage> { if bytes.starts_with(b"BM") { bmp_image(bytes) } else { png_image(bytes) } }
/// Reads an unpacked BMP of 24 bits.
fn bmp_image(bytes: &[u8]) -> Result<egui::ColorImage> {
    let four = |at: usize| bytes.get(at..at + 4).map(|b| i32::from_le_bytes([b[0], b[1], b[2], b[3]])).ok_or(Error::Garbled);
    let (start, w, h, kind, packed) = (four(10)?, four(18)?, four(22)?, four(26)?, four(30)?);
    if start < 54 || !(1..=4096).contains(&w) || h == 0 || h.unsigned_abs() > 4096 || kind >> 16 != 24 || packed != 0 { return Err(Error::Garbled); }
    let (start, w, rows) = (start as usize, w as usize, h.unsigned_abs() as usize);
    let line = (w * 3).next_multiple_of(4);
    let all = bytes.get(start..start + line * rows).ok_or(Error::Garbled)?;
    // The lowest line comes first, unless the height is negative.
    let pixels = (0..rows).flat_map(|y| { let y = if h > 0 { rows - 1 - y } else { y }; all[y * line..][..w * 3].chunks_exact(3).map(|p| Color32::from_rgb(p[2], p[1], p[0])) }).collect();
    Ok(egui::ColorImage::new([w, rows], pixels))
}
/// Reads a PNG of any colour kind.
pub fn png_image(bytes: &[u8]) -> Result<egui::ColorImage> {
    let bad = |e: png::DecodingError| Error::Other(e.to_string());
    let mut d = png::Decoder::new(std::io::Cursor::new(bytes));
    d.set_transformations(png::Transformations::normalize_to_color8());
    let mut reader = d.read_info().map_err(bad)?;
    let mut data = vec![0; reader.output_buffer_size().ok_or(Error::Garbled)?];
    let info = reader.next_frame(&mut data).map_err(bad)?;
    let n = info.color_type.samples();
    let pixels = data[..info.buffer_size()].chunks_exact(n).map(|p| match n { 1 => Color32::from_gray(p[0]), 2 => Color32::from_rgba_unmultiplied(p[0], p[0], p[0], p[1]), 3 => Color32::from_rgb(p[0], p[1], p[2]), _ => Color32::from_rgba_unmultiplied(p[0], p[1], p[2], p[3]) }).collect();
    Ok(egui::ColorImage::new([info.width as usize, info.height as usize], pixels))
}
/// The event of a click, for the tests.
pub fn click(at: egui::Pos2) -> [Event; 3] {
    let button = |pressed| Event::PointerButton { pos: at, button: egui::PointerButton::Primary, pressed, modifiers: Default::default() };
    [Event::PointerMoved(at), button(true), button(false)]
}
