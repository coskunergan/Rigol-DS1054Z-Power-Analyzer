//! The whole program without a window.
#![allow(dead_code)]

use egui::{pos2, Event, Pos2, Rect};
use rigol_power::{palette, prefs::Preferences, ui::{click, raster::{self, Raster}, App}};
use std::path::PathBuf;
use std::time::{Duration, Instant};

pub struct Stage { pub slowest: Duration, pub ctx: egui::Context, pub app: App, raster: Raster, size: egui::Vec2, start: Instant }
impl Stage {
    pub fn new(size: egui::Vec2, english: bool, dark: bool) -> Stage {
        let ctx = egui::Context::default();
        let mut prefs = Preferences::new(None);
        prefs.set_flag("English", english);
        prefs.set_flag("Dark", dark);
        prefs.set_text("Host", "Demo Skop");
        let app = App::new(&ctx, prefs);
        let mut s = Stage { slowest: Duration::ZERO, ctx, app, raster: Raster::default(), size, start: Instant::now() };
        s.wait(|_| true);
        s
    }
    pub fn frame(&mut self, events: Vec<Event>, see: bool) -> Option<egui::ColorImage> {
        let input = egui::RawInput { screen_rect: Some(Rect::from_min_size(Pos2::ZERO, self.size)), time: Some(self.start.elapsed().as_secs_f64()), focused: true, events, ..Default::default() };
        let (ctx, app) = (self.ctx.clone(), &mut self.app);
        let began = Instant::now();
        let out = ctx.run_ui(input, |ui| app.show(ui));
        self.slowest = self.slowest.max(began.elapsed());
        let (w, h) = if see { (self.size.x as usize, self.size.y as usize) } else { (1, 1) };
        let i = self.raster.paint(&ctx, out, w, h, palette::window());
        see.then_some(i)
    }
    #[track_caller]
    pub fn wait(&mut self, done: impl Fn(&App) -> bool) {
        let until = Instant::now() + Duration::from_secs(60);
        for n in 0.. { self.frame(vec![], false); if n > 2 && done(&self.app) { return; } if Instant::now() > until { for l in self.app.core.log.iter().rev().take(40) { println!("{l}"); } } assert!(Instant::now() < until, "waited too long: {:?} {} {:?} {}", self.app.core.status(), self.app.core.working, self.app.core.state, self.app.fft.calculating()); std::thread::sleep(Duration::from_millis(1)); }
    }
    pub fn pass(&mut self, time: Duration) { let until = Instant::now() + time; while Instant::now() < until { self.frame(vec![], false); std::thread::sleep(Duration::from_millis(10)); } }
    pub fn click(&mut self, x: f32, y: f32) { let [a, b, c] = click(pos2(x, y)); self.frame(vec![a], false); self.frame(vec![b], false); self.frame(vec![c], false); self.frame(vec![Event::PointerGone], false); }
    pub fn see(&mut self, name: &str) {
        for _ in 0..8 { self.frame(vec![], false); std::thread::sleep(Duration::from_millis(20)); }
        let i = self.frame(vec![], true).unwrap();
        if let Some(f) = std::env::var_os("PICTURES") { std::fs::create_dir_all(&f).unwrap(); raster::save(&i, &PathBuf::from(f).join(format!("{name}.png"))).unwrap(); }
    }
    pub fn connect(&mut self) { self.app.core.connect(); self.wait(|a| a.core.client.is_some()); }
    pub fn answer_first(&mut self) { self.app.choose(Some(0)); }
    /// The button for one measurement is at the same place on every page.
    #[track_caller]
    pub fn measure(&mut self) { self.click(110.0, 214.0); assert!(self.app.core.working, "no measurement started"); self.wait(|a| !a.core.working); }
    #[track_caller]
    pub fn quiet(&mut self) { self.wait(|a| !a.fft.calculating()); }
}
