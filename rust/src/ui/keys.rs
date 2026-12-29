//! What the mouse does on the picture of a DS1000Z. The scope has no touch screen, so every place stands for keys of its front panel.
//! The commands are not in the manual of Rigol; their names are listed in the notes of github.com/KrizzleTech/sillyscoper, and those
//! used here were tried on a DS1054Z. A name the scope does not know does no harm.

use egui::{pos2, Color32, ColorImage, Rect};

/// Distance of two lines in a list, in points of the screen of 800 x 480.
const LINE: f32 = 22.0;
const LEFT: f32 = 620.0;
const RIGHT: f32 = 701.0;

/// A list that lies open over the grid, and the middle of its chosen line.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct List { pub top: f32, pub bottom: f32, pub chosen: f32 }
/// Looks for the light blue left edge of a list and for the bar of the chosen line.
pub fn list_in(i: &ColorImage) -> Option<List> {
    if [i.width(), i.height()] != [800, 480] { return None; }
    let at = |x: usize, y: usize| i.pixels()[y * 800 + x];
    let edge = |c: Color32| c.r() < 16 && (196..=212).contains(&c.g()) && c.b() >= 240;
    let bar = |c: Color32| c.r() < 32 && (100..=156).contains(&c.g()) && (128..=192).contains(&c.b()) && c.b() - c.g() >= 20;
    let run = |from: usize, to: usize, good: &dyn Fn(usize) -> bool| -> Option<(usize, usize)> {
        let (mut best, mut start) = (None::<(usize, usize)>, None);
        for y in from..=to + 1 {
            if y <= to && good(y) { start.get_or_insert(y); } else if let Some(s) = start.take() { if best.is_none_or(|(a, b)| y - 1 - s > b - a) { best = Some((s, y - 1)); } }
        }
        best
    };
    let (top, bottom) = run(36, 440, &|y| edge(at(LEFT as usize, y)))?;
    if bottom - top < 30 { return None; }
    let (first, last) = run(top, bottom, &|y| bar(at(LEFT as usize + 2, y)))?;
    (10..=20).contains(&(last - first)).then(|| List { top: top as f32, bottom: bottom as f32, chosen: (first + last) as f32 / 2.0 })
}

/// A place that can be clicked, and the commands behind `:SYSTem:KEY:`.
#[derive(Clone, Debug, PartialEq)]
pub struct Target { pub keys: Vec<String>, pub area: Rect }
fn press(name: &str) -> String { format!("PRESs {name}") }
/// One click of the multifunction knob: to the right a number grows and a list goes up.
pub fn turn(right: bool) -> String { format!("{} KFUNction,1", if right { "INCRease" } else { "DECRease" }) }
/// The push of the multifunction knob, which takes the chosen line.
pub fn push() -> String { press("ZKFUNction") }

/// What lies below a place of the screen of 800 x 480 points.
pub fn target_at(x: f32, y: f32, list: Option<List>) -> Option<Target> {
    let of = |name: &str, x0: f32, y0: f32, x1: f32, y1: f32| Some(Target { keys: vec![press(name)], area: Rect::from_min_max(pos2(x0, y0), pos2(x1, y1)) });
    if let Some(l) = list.filter(|l| (LEFT..=RIGHT).contains(&x) && (l.top..=l.bottom).contains(&y)) {
        let line = ((y - l.chosen) / LINE).round();
        let middle = l.chosen + line * LINE;
        // Above the first line there is only the sign of the knob.
        if middle - LINE / 2.0 < l.top + 8.0 || middle > l.bottom { return None; }
        let mut keys = vec![turn(line < 0.0); line.abs() as usize];
        keys.push(push());
        return Some(Target { keys, area: Rect::from_min_max(pos2(LEFT, middle - LINE / 2.0), pos2(RIGHT, middle + LINE / 2.0)) });
    }
    // The points at the edge of the menu show its pages.
    if x >= 793.0 && (170.0..210.0).contains(&y) { return of("MPRevious", 792.0, 170.0, 800.0, 210.0); }
    if x >= 793.0 && (210.0..250.0).contains(&y) { return of("MNEXt", 792.0, 210.0, 800.0, 250.0); }
    if x >= 705.0 && (40.0..434.0).contains(&y) { let k = (((y - 38.0) / 66.0) as usize).min(5); let top = 40.0 + k as f32 * 66.0; return of(&format!("F{}", k + 1), 705.0, top, 793.0, top + 63.0); }
    if y >= 455.0 && x < 468.0 { let k = (x / 117.0) as usize; return of(&format!("CH{}", k + 1), k as f32 * 117.0, 459.0, k as f32 * 117.0 + 112.0, 478.0); }
    if x < 60.0 && (36.0..50.0).contains(&y) { return of("QOFF", 0.0, 37.0, 60.0, 51.0); }
    if x < 60.0 && (50.0..440.0).contains(&y) { let k = (((y - 50.0) / 65.0) as usize).min(5); let top = 51.0 + k as f32 * 65.0; return of(&format!("QM{}", k + 1), 9.0, top, 60.0, top + 63.0); }
    None
}
/// What one step of the wheel does at a place: pages on both sides, the multifunction knob elsewhere.
pub fn wheel_at(x: f32, down: bool, list: bool) -> String {
    if x < 60.0 { return press(if down { "QNEXt" } else { "QPRevious" }); }
    if x >= 705.0 && !list { return press(if down { "MNEXt" } else { "MPRevious" }); }
    turn(!down)
}
