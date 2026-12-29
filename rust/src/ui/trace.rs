//! The quick live screen of a DS1000Z. A screenshot takes the scope half a second, the points of a curve only a refresh of its
//! screen (about 55 ms). So the curves are read again and again and drawn here, one channel after the other, and everything around
//! them (menus, texts, scales) comes from a screenshot that is renewed when the settings change.

use super::keys::list_in;
use crate::scope::{ScopeClient, ScopeState};
use crate::wave::Result;
use egui::{Color32, ColorImage};
use std::time::{Duration, Instant};

/// Screen of the scope and the place of its grid: twelve by eight divisions of 50 points.
const SCREEN: [usize; 2] = [800, 480];
const LEFT: usize = 84;
const TOP: usize = 38;
const WIDE: usize = 600;
const HIGH: usize = 400;
const COLOURS: [Color32; 4] = [Color32::from_rgb(248, 252, 0), Color32::from_rgb(0, 252, 248), Color32::from_rgb(248, 0, 248), Color32::from_rgb(0, 124, 248)];
const GRID: Color32 = Color32::from_rgb(48, 48, 48);

/// What the picture around the curves depends on: the channels that are on, and the settings as one text.
#[derive(Clone, Default, PartialEq)]
pub struct Settings { pub on: Vec<usize>, pub text: String }
impl Settings {
    pub fn of(s: &ScopeState) -> Settings {
        let on: Vec<_> = s.channels.iter().filter(|c| c.enabled).collect();
        Settings { text: format!("{} {:?}", s.time_scale, on.iter().map(|c| (c.number, c.scale, c.offset, c.probe, &c.coupling, &c.bandwidth, &c.unit)).collect::<Vec<_>>()), on: on.iter().map(|c| c.number).collect() }
    }
}

#[derive(Default)]
pub struct Scene { base: Option<(ColorImage, Instant, Settings)>, curves: [Option<Vec<u8>>; 4], last: usize, plain: Option<Instant>, list: bool }
impl Scene {
    /// A key was pressed: for some seconds, and as long as a list lies over the grid, whole screenshots are shown.
    pub fn look(&mut self) { self.plain = Some(Instant::now() + Duration::from_millis(2500)); }
    /// The next picture, or none when nothing on it changed.
    pub fn next(&mut self, client: &ScopeClient, now: &Settings, screenshot: impl FnOnce() -> Result<ColorImage>) -> Result<Option<ColorImage>> {
        let plain = now.on.is_empty() || self.plain.is_some_and(|until| Instant::now() < until) || self.list;
        if plain || !self.base.as_ref().is_some_and(|(_, taken, of)| of == now && taken.elapsed() < Duration::from_secs(15)) {
            let image = screenshot()?;
            self.list = list_in(&image).is_some();
            if self.base.as_ref().is_some_and(|b| b.2 != *now) { self.curves = Default::default(); }
            self.base = Some((image.clone(), Instant::now(), now.clone()));
            if plain || self.list || self.curves.iter().all(|c| c.is_none()) { return Ok(Some(image)); }
            return Ok(Some(draw(&image, &self.curves)));
        }
        let channel = now.on.iter().copied().find(|&c| c > self.last).unwrap_or(now.on[0]);
        self.last = channel;
        let Some(place) = self.curves.get_mut(channel - 1) else { return Ok(None) };
        let got = client.read_curve(channel)?;
        // Without a change of the channel the scope answers at once, mostly with the same curve again.
        if got == *place { std::thread::sleep(Duration::from_millis(6)); return Ok(None); }
        *place = got;
        Ok(self.base.as_ref().map(|b| draw(&b.0, &self.curves)))
    }
}
/// Puts the curves into the grid of a screenshot. The codes are places on the screen: 25 to a division, 127 in the middle.
pub fn draw(base: &ColorImage, curves: &[Option<Vec<u8>>; 4]) -> ColorImage {
    if [base.width(), base.height()] != SCREEN { return base.clone(); }
    let mut p = base.pixels().to_vec();
    for y in 0..=HIGH {
        let line = &mut p[(TOP + y) * SCREEN[0] + LEFT..][..=WIDE];
        for (x, p) in line.iter_mut().enumerate() {
            let edge = y == 0 || y == HIGH || x == 0 || x == WIDE;
            *p = if edge || y % 50 == 0 && x % 2 == 0 || x % 50 == 0 && y % 2 == 0 { GRID } else { Color32::BLACK };
        }
    }
    // The first channel lies on top.
    for (curve, colour) in curves.iter().zip(COLOURS).rev() {
        let Some(curve) = curve.as_ref().filter(|c| !c.is_empty()) else { continue };
        let n = curve.len();
        let level = |code: u8| (HIGH as i32 / 2 - (code as i32 - 127) * 2).clamp(0, HIGH as i32 - 1) as usize;
        for x in 0..WIDE {
            let from = x * n / WIDE;
            // One point further, so that neighbouring columns touch.
            let part = &curve[from..((x + 1) * n / WIDE + 1).clamp(from + 1, n)];
            let (low, high) = part.iter().fold((u8::MAX, 0), |(a, b), &c| (a.min(c), b.max(c)));
            for y in level(high)..=level(low) + 1 { p[(TOP + y) * SCREEN[0] + LEFT + x] = colour; }
        }
    }
    ColorImage::new(SCREEN, p)
}
