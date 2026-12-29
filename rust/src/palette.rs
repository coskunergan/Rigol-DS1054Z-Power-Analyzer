//! Colours of the program for the dark and the light theme.

use egui::Color32;
use std::sync::atomic::{AtomicBool, Ordering};

static DARK: AtomicBool = AtomicBool::new(true);
pub fn dark() -> bool { DARK.load(Ordering::Relaxed) }
pub fn set_dark(on: bool) { DARK.store(on, Ordering::Relaxed); }

pub const fn rgb(v: u32) -> Color32 { Color32::from_rgb((v >> 16) as u8, (v >> 8) as u8, v as u8) }
fn pick(on_dark: bool, dark: u32, light: u32) -> Color32 { rgb(if on_dark { dark } else { light }) }
/// The colour with another opacity, 0 to 255.
pub fn faded(c: Color32, alpha: u8) -> Color32 { Color32::from_rgba_unmultiplied(c.r(), c.g(), c.b(), alpha) }

macro_rules! colours { ($($name:ident $dark:literal $light:literal)*) => { $(pub fn $name() -> Color32 { pick(dark(), $dark, $light) })* } }
colours! {
    window 0x0E141D 0xF3F5F9
    panel 0x171F2B 0xFFFFFF
    field 0x232E3E 0xEEF2F7
    field_hover 0x2D3A4D 0xE2E8F1
    ink 0xE8EEF6 0x0F1B2A
    muted 0x93A4B9 0x3F4E63
    grid 0x263242 0xD3DBE5
    border 0x37465A 0xA3B0C0
    blue 0x5AA9FF 0x0B4FB0
    orange 0xFFB35C 0x873B00
    red 0xFF6B6B 0xAD1C1C
    green 0x43D392 0x085C3A
    disabled 0x1C2532 0xEEF1F6
    disabled_ink 0x66768B 0x66758A
    success_fill 0x18915C 0x117247
    danger_fill 0xD64045 0xBE2F36
    accent_fill 0x216FDB 0x1A5CBC
    warning_fill 0xBE821D 0x8A5A08
}

/// Rigol channel order: yellow, cyan, magenta, blue. On light ground they are darkened so that text stays readable.
pub fn channel_on(number: usize, on_dark: bool) -> Color32 {
    match number { 1 => pick(on_dark, 0xFFE000, 0x001FD6), 2 => pick(on_dark, 0x00E0E0, 0xB50E0E), 3 => pick(on_dark, 0xF050F0, 0x0B640B), _ => pick(on_dark, 0x4F8DFF, 0x744A00) }
}
pub fn channel(number: usize) -> Color32 { channel_on(number, dark()) }
/// The phases R, S, T; they are partly computed, so they belong to no channel.
pub fn phase_on(number: usize, on_dark: bool) -> Color32 {
    match number { 0 => pick(on_dark, 0xFF6B6B, 0xAD1C1C), 1 => pick(on_dark, 0xFFD24A, 0x744A00), _ => pick(on_dark, 0x5AA9FF, 0x0B4FB0) }
}
pub fn phase(number: usize) -> Color32 { phase_on(number, dark()) }

/// Meaning of a text.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Tone { Ink, Muted, Accent, Warning, Danger, Success, Channel(usize) }
impl Tone {
    pub fn color(self) -> Color32 {
        match self { Tone::Ink => ink(), Tone::Muted => muted(), Tone::Accent => blue(), Tone::Warning => orange(), Tone::Danger => red(), Tone::Success => green(), Tone::Channel(c) => channel(c) }
    }
}
