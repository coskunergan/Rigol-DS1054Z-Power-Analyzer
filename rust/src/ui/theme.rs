//! The controls of the program: cards, labels, buttons with drawn symbols, choice boxes and switches at fixed places.

use crate::i18n::t;
use crate::palette::{self as pal, Tone};
use egui::text::{LayoutJob, TextWrapping};
use egui::{pos2, vec2, Align2, Color32, CursorIcon, FontData, FontDefinitions, FontFamily, FontId, Galley, Painter, Pos2, Rect, Response, Sense, Shape, Stroke, StrokeKind, Ui};
use std::sync::Arc;

/// Size of a letter in pixels for the points of the original.
fn px(points: f32) -> f32 { points * 4.0 / 3.0 * 0.97 }
pub fn plain(points: f32) -> FontId { FontId::new(px(points), FontFamily::Proportional) }
pub fn bold(points: f32) -> FontId { FontId::new(px(points), FontFamily::Name("bold".into())) }
pub fn mono(points: f32) -> FontId { FontId::new(px(points), FontFamily::Monospace) }

pub fn install(ctx: &egui::Context) {
    let mut f = FontDefinitions::default();
    f.font_data.insert("regular".into(), Arc::new(FontData::from_static(crate::pdf::REGULAR)));
    f.font_data.insert("bold".into(), Arc::new(FontData::from_static(crate::pdf::BOLD)));
    let rest = f.families[&FontFamily::Proportional].clone();
    let with = |name: &str| std::iter::once(name.to_string()).chain(rest.iter().cloned()).collect::<Vec<_>>();
    f.families.insert(FontFamily::Proportional, with("regular"));
    f.families.insert(FontFamily::Name("bold".into()), with("bold"));
    ctx.set_fonts(f);
    paint(ctx);
}
/// Gives the parts that egui draws itself the colours of the theme.
pub fn paint(ctx: &egui::Context) {
    ctx.set_theme(if pal::dark() { egui::Theme::Dark } else { egui::Theme::Light });
    let mut v = if pal::dark() { egui::Visuals::dark() } else { egui::Visuals::light() };
    v.panel_fill = pal::window();
    v.window_fill = pal::panel();
    v.window_stroke = Stroke::new(1.0, pal::border());
    v.extreme_bg_color = pal::field();
    v.override_text_color = Some(pal::ink());
    v.selection.bg_fill = pal::accent_fill();
    v.selection.stroke = Stroke::new(1.0, Color32::WHITE);
    ctx.set_visuals(v);
}

pub fn at(x: f32, y: f32, w: f32, h: f32) -> Rect { Rect::from_min_size(pos2(x, y), vec2(w, h)) }
#[derive(Clone, Copy, PartialEq)]
pub enum Side { Left, Middle, Right }

/// One line that ends in "…" when it is too long.
pub fn line(p: &Painter, text: &str, font: FontId, color: Color32, width: f32) -> Arc<Galley> {
    let mut job = LayoutJob::simple_singleline(text.to_string(), font, color);
    job.wrap = TextWrapping { max_width: width.max(1.0), max_rows: 1, break_anywhere: true, overflow_character: Some('…') };
    p.layout_job(job)
}
/// A line in the vertical middle of a place.
pub fn text(p: &Painter, r: Rect, text: &str, font: FontId, color: Color32, side: Side) -> Rect {
    let g = line(p, text, font, color, r.width());
    let size = g.size();
    let x = match side { Side::Left => r.left(), Side::Middle => r.center().x - size.x / 2.0, Side::Right => r.right() - size.x };
    let from = pos2(x, r.center().y - size.y / 2.0);
    p.galley(from, g, color);
    Rect::from_min_size(from, size)
}
/// Several lines in the middle of a place.
pub fn paragraph(p: &Painter, r: Rect, text: &str, font: FontId, color: Color32) {
    let mut job = LayoutJob::simple(text.to_string(), font, color, r.width());
    job.halign = egui::Align::Center;
    let g = p.layout_job(job);
    p.galley(pos2(r.center().x, r.center().y - g.size().y / 2.0), g, color);
}
pub fn label(ui: &Ui, r: Rect, s: &str, points: f32, tone: Tone) { text(ui.painter(), r, s, plain(points), tone.color(), Side::Left); }
pub fn strong(ui: &Ui, r: Rect, s: &str, points: f32, tone: Tone) { text(ui.painter(), r, s, bold(points), tone.color(), Side::Left); }
pub fn caption(ui: &Ui, r: Rect, key: &str) { label(ui, r, t(key), 9.0, Tone::Muted); }

/// Rounded surface with thin separators at the given heights.
pub fn card(ui: &Ui, r: Rect, lines: &[f32]) { surface(ui.painter(), r, lines); }
pub fn surface(p: &Painter, r: Rect, lines: &[f32]) {
    p.rect(r, 10.0, pal::panel(), Stroke::new(1.0, pal::grid()), StrokeKind::Inside);
    for y in lines { p.line_segment([pos2(r.left() + 14.0, r.top() + y), pos2(r.right() - 14.0, r.top() + y)], Stroke::new(1.0, pal::grid())); }
}
/// Every control is known by its place, so its text can change while it is pressed.
pub fn touch(ui: &Ui, r: Rect, sense: Sense) -> Response { ui.interact(r, ui.scope_id().with((r.left() as i32, r.top() as i32, "control")), sense) }

#[derive(Clone, Copy, PartialEq)]
pub enum Role { Normal, Success, Danger, Accent, Warning, Tab(bool) }
#[derive(Clone, Copy, PartialEq)]
pub enum Glyph { None, Connect, Disconnect, Search, Cancel, Camera, Record, Stop, Folder, Refresh, Play, One, Auto, ZoomIn, ZoomOut, Fit, Table, Help, Save, Document, Previous, Next, Menu, Close }

fn mix(a: Color32, b: Color32, part: f32) -> Color32 { let m = |a: u8, b: u8| (a as f32 + (b as f32 - a as f32) * part).round() as u8; Color32::from_rgb(m(a.r(), b.r()), m(a.g(), b.g()), m(a.b(), b.b())) }

pub struct Button<'a> { pub glyph: Glyph, pub text: &'a str, pub role: Role, pub enabled: bool, /// Starts after the symbol instead of being centred.
    pub left: bool, pub points: f32, pub hint: &'a str }
impl Default for Button<'_> { fn default() -> Self { Button { glyph: Glyph::None, text: "", role: Role::Normal, enabled: true, left: false, points: 9.5, hint: "" } } }
impl Button<'_> {
    pub fn show(self, ui: &Ui, r: Rect) -> bool {
        let answer = touch(ui, r, if self.enabled { Sense::click() } else { Sense::hover() });
        let (over, down) = (answer.hovered(), answer.is_pointer_button_down_on());
        let fill = if !self.enabled { pal::disabled() } else {
            match self.role {
                Role::Tab(chosen) => if chosen { pal::panel() } else if over { pal::field() } else { pal::window() },
                Role::Normal => if down { pal::border() } else if over { pal::field_hover() } else { pal::field() },
                role => {
                    let c = match role { Role::Success => pal::success_fill(), Role::Danger => pal::danger_fill(), Role::Accent => pal::accent_fill(), _ => pal::warning_fill() };
                    if down { mix(c, Color32::BLACK, 0.12) } else if over { mix(c, Color32::WHITE, 0.14) } else { c }
                }
            }
        };
        let ink = if !self.enabled { pal::disabled_ink() } else { match self.role { Role::Tab(_) if pal::dark() => Color32::WHITE, Role::Tab(_) | Role::Normal => pal::ink(), _ => Color32::WHITE } };
        let p = ui.painter();
        p.rect(r, 8.0, fill, Stroke::new(1.0, if answer.has_focus() { pal::blue() } else { fill }), StrokeKind::Inside);
        if self.role == Role::Tab(true) { p.rect_filled(Rect::from_center_size(pos2(r.center().x, r.bottom() - 2.5), vec2(36.0, 3.0)), 1.5, pal::blue()); }
        let lone = self.text.is_empty();
        if self.glyph != Glyph::None { glyph(p, self.glyph, pos2(if lone { r.center().x - 9.0 } else { r.left() + 12.0 }, r.center().y - 9.0), ink); }
        let from = if self.glyph == Glyph::None { 0.0 } else if self.left { 38.0 } else { 26.0 };
        if !lone { text(p, Rect::from_min_max(pos2(r.left() + from + 2.0, r.top()), pos2(r.right() - 3.0, r.bottom())), self.text, bold(self.points), ink, if self.left { Side::Left } else { Side::Middle }); }
        let clicked = answer.clicked();
        let answer = if self.enabled { answer.on_hover_cursor(CursorIcon::PointingHand) } else { answer };
        if !self.hint.is_empty() { answer.on_hover_text(self.hint); }
        clicked
    }
}
pub fn button(ui: &Ui, r: Rect, glyph: Glyph, text: &str, role: Role, enabled: bool) -> bool { Button { glyph, text, role, enabled, ..Default::default() }.show(ui, r) }
pub fn left_button(ui: &Ui, r: Rect, glyph: Glyph, text: &str, role: Role, enabled: bool, points: f32) -> bool { Button { glyph, text, role, enabled, left: true, points, ..Default::default() }.show(ui, r) }

fn arc(p: &Painter, c: Pos2, radius: f32, from: f32, sweep: f32, stroke: Stroke) {
    let n = (sweep.abs() / 8.0).ceil().max(2.0) as usize;
    p.line((0..=n).map(|k| { let a = (from + sweep * k as f32 / n as f32).to_radians(); pos2(c.x + radius * a.cos(), c.y + radius * a.sin()) }).collect(), stroke);
}
pub fn arc_line(p: &Painter, c: Pos2, radius: f32, from: f32, sweep: f32, stroke: Stroke) { arc(p, c, radius, from, sweep, stroke); }
/// A symbol in a square of 18 pixels.
pub fn glyph(p: &Painter, g: Glyph, o: Pos2, ink: Color32) {
    let pen = Stroke::new(1.8, ink);
    let to = |x: f32, y: f32| pos2(o.x + x, o.y + y);
    let l = |a: f32, b: f32, c: f32, d: f32| { p.line_segment([to(a, b), to(c, d)], pen); };
    let way = |points: &[(f32, f32)]| { p.line(points.iter().map(|q| to(q.0, q.1)).collect(), pen); };
    let shape = |points: &[(f32, f32)]| { p.add(Shape::closed_line(points.iter().map(|q| to(q.0, q.1)).collect(), pen)); };
    let ring = |x: f32, y: f32, r: f32| { p.circle_stroke(to(x, y), r, pen); };
    let body = |x: f32, y: f32, w: f32, h: f32, r: f32| { p.rect_stroke(at(o.x + x, o.y + y, w, h), r, pen, StrokeKind::Middle); };
    match g {
        Glyph::None => {}
        Glyph::Search => { ring(6.0, 6.0, 6.0); l(11.0, 11.0, 17.0, 17.0); }
        Glyph::Cancel => { ring(8.5, 8.5, 8.5); l(5.5, 5.5, 11.5, 11.5); l(11.5, 5.5, 5.5, 11.5); }
        Glyph::Camera => { body(0.0, 4.0, 18.0, 12.0, 2.5); l(6.0, 2.0, 12.0, 2.0); ring(9.0, 10.0, 3.0); }
        Glyph::Record => { ring(9.0, 9.0, 8.0); p.circle_filled(to(9.0, 9.0), 4.0, ink); }
        Glyph::Stop => { p.rect_filled(at(o.x + 3.0, o.y + 3.0, 12.0, 12.0), 2.0, ink); }
        Glyph::Play => { p.add(Shape::convex_polygon(vec![to(4.0, 2.0), to(16.0, 9.0), to(4.0, 16.0)], ink, Stroke::new(1.0, ink))); }
        Glyph::One => { ring(9.0, 9.0, 8.5); way(&[(7.0, 6.5), (9.5, 5.0), (9.5, 13.0)]); }
        Glyph::Auto => { l(1.0, 17.0, 11.0, 7.0); l(13.0, 1.0, 13.0, 4.0); l(13.0, 9.0, 13.0, 12.0); l(7.5, 6.5, 10.0, 6.5); l(15.5, 6.5, 18.0, 6.5); }
        Glyph::ZoomIn | Glyph::ZoomOut => { ring(6.5, 6.5, 6.5); l(11.5, 11.5, 17.0, 17.0); l(3.5, 6.5, 9.5, 6.5); if g == Glyph::ZoomIn { l(6.5, 3.5, 6.5, 9.5); } }
        Glyph::Fit => { l(1.0, 2.0, 1.0, 16.0); l(17.0, 2.0, 17.0, 16.0); l(4.0, 9.0, 14.0, 9.0); way(&[(6.5, 6.0), (4.0, 9.0), (6.5, 12.0)]); way(&[(11.5, 6.0), (14.0, 9.0), (11.5, 12.0)]); }
        Glyph::Table => { body(0.0, 1.0, 18.0, 16.0, 2.0); l(0.0, 6.0, 18.0, 6.0); l(0.0, 11.5, 18.0, 11.5); l(6.0, 1.0, 6.0, 17.0); }
        Glyph::Help => { ring(9.0, 9.0, 8.5); arc(p, to(9.0, 7.0), 3.0, 180.0, 200.0, pen); l(9.0, 9.8, 9.0, 10.8); p.circle_filled(to(9.0, 13.6), 1.2, ink); }
        Glyph::Save => { shape(&[(1.0, 1.0), (13.0, 1.0), (17.0, 5.0), (17.0, 17.0), (1.0, 17.0)]); way(&[(5.0, 1.0), (5.0, 6.0), (12.0, 6.0), (12.0, 1.0)]); way(&[(4.5, 17.0), (4.5, 11.0), (13.5, 11.0), (13.5, 17.0)]); }
        Glyph::Document => { shape(&[(2.0, 0.5), (11.0, 0.5), (16.0, 5.5), (16.0, 17.5), (2.0, 17.5)]); l(5.5, 9.0, 12.5, 9.0); l(5.5, 13.0, 12.5, 13.0); }
        Glyph::Previous => way(&[(12.0, 3.0), (6.0, 9.0), (12.0, 15.0)]),
        Glyph::Next => way(&[(6.0, 3.0), (12.0, 9.0), (6.0, 15.0)]),
        Glyph::Folder => shape(&[(0.0, 3.0), (6.0, 3.0), (8.0, 6.0), (18.0, 6.0), (18.0, 16.0), (0.0, 16.0)]),
        Glyph::Refresh => { arc(p, to(9.0, 9.0), 7.0, -40.0, 290.0, pen); way(&[(15.5, 0.5), (15.0, 5.0), (10.5, 4.8)]); }
        Glyph::Menu => { l(2.0, 4.0, 16.0, 4.0); l(2.0, 9.0, 16.0, 9.0); l(2.0, 14.0, 16.0, 14.0); }
        Glyph::Close => { l(4.5, 4.5, 13.5, 13.5); l(13.5, 4.5, 4.5, 13.5); }
        Glyph::Connect | Glyph::Disconnect => {
            way(&[(0.0, 5.0), (6.0, 5.0), (6.0, 12.0), (0.0, 12.0)]);
            way(&[(19.0, 5.0), (13.0, 5.0), (13.0, 12.0), (19.0, 12.0)]);
            if g == Glyph::Disconnect { l(7.0, 3.0, 12.0, 14.0); } else { l(6.0, 8.5, 13.0, 8.5); }
        }
    }
}

/// A choice box. Returns true when another item was chosen.
pub fn combo<S: AsRef<str>>(ui: &mut Ui, r: Rect, items: &[S], chosen: &mut usize, enabled: bool) -> bool {
    let answer = touch(ui, r, if enabled { Sense::click() } else { Sense::hover() });
    let open = egui::Popup::is_id_open(ui.ctx(), egui::Popup::default_response_id(&answer));
    let (fill, edge, ink) = if !enabled { (pal::disabled(), pal::disabled(), pal::disabled_ink()) } else { (if answer.hovered() || open { pal::field_hover() } else { pal::field() }, if open { pal::blue() } else { pal::border() }, pal::ink()) };
    let p = ui.painter();
    p.rect(r, 7.0, fill, Stroke::new(1.0, edge), StrokeKind::Inside);
    if let Some(s) = items.get(*chosen) { text(p, Rect::from_min_max(pos2(r.left() + 9.0, r.top()), pos2(r.right() - 20.0, r.bottom())), s.as_ref(), plain(9.0), ink, Side::Left); }
    let (x, y) = (r.right() - 11.0, r.center().y);
    p.line(vec![pos2(x - 4.0, y - 2.0), pos2(x, y + 2.0), pos2(x + 4.0, y - 2.0)], Stroke::new(1.5, ink));
    if !enabled { return false; }
    let mut changed = false;
    egui::Popup::from_toggle_button_response(&answer).width(r.width()).gap(2.0).frame(egui::Frame::NONE.fill(pal::field()).stroke(Stroke::new(1.0, pal::border())).corner_radius(6.0).inner_margin(3.0)).show(|ui| {
        egui::ScrollArea::vertical().max_height(26.0 * 16.0).show(ui, |ui| {
            ui.spacing_mut().item_spacing = vec2(0.0, 0.0);
            let wide = items.iter().map(|s| ui.painter().layout_no_wrap(s.as_ref().to_string(), plain(9.0), ink).size().x + 20.0).fold(r.width() - 8.0, f32::max);
            for (k, s) in items.iter().enumerate() {
                let (row, answer) = ui.allocate_exact_size(vec2(wide, 26.0), Sense::click());
                let on = answer.hovered() || k == *chosen;
                if on { ui.painter().rect_filled(row, 4.0, if answer.hovered() { pal::accent_fill() } else { pal::field_hover() }); }
                text(ui.painter(), row.shrink2(vec2(7.0, 0.0)), s.as_ref(), plain(9.0), if answer.hovered() { Color32::WHITE } else { pal::ink() }, Side::Left);
                if answer.clicked() { changed = *chosen != k; *chosen = k; ui.close(); }
            }
        });
    });
    answer.on_hover_cursor(CursorIcon::PointingHand);
    changed
}
/// True while the list of the box at this place is open.
pub fn combo_open(ui: &Ui, r: Rect) -> bool { egui::Popup::is_id_open(ui.ctx(), egui::Popup::default_response_id(&touch(ui, r, Sense::hover()))) }

/// A small on/off switch.
pub fn switch(ui: &Ui, r: Rect, s: &str, on: &mut bool, enabled: bool) -> bool {
    let answer = touch(ui, r, if enabled { Sense::click() } else { Sense::hover() });
    let clicked = answer.clicked();
    if clicked { *on = !*on; }
    let p = ui.painter();
    let track = at(r.left() + 0.5, r.center().y - 9.0, 34.0, 18.0);
    p.rect_filled(track, 9.0, if !enabled { pal::disabled() } else if *on { pal::accent_fill() } else { pal::border() });
    p.circle_filled(pos2(if *on { track.right() - 9.0 } else { track.left() + 9.0 }, track.center().y), 6.0, if enabled { Color32::WHITE } else { pal::disabled_ink() });
    text(p, Rect::from_min_max(pos2(r.left() + 43.0, r.top()), r.max), s, plain(10.0), if enabled { pal::ink() } else { pal::disabled_ink() }, Side::Left);
    if enabled { answer.on_hover_cursor(CursorIcon::PointingHand); }
    clicked
}
/// The switch between the dark and the light theme.
pub fn theme_switch(ui: &Ui, r: Rect, dark: &mut bool) -> bool {
    let answer = touch(ui, r, Sense::click());
    let clicked = answer.clicked();
    if clicked { *dark = !*dark; }
    let p = ui.painter();
    let track = r.shrink(2.0);
    p.rect_filled(track, track.height() / 2.0, if *dark { pal::rgb(0x3587E1) } else { pal::rgb(0xA6B4C6) });
    let d = track.height() - 2.0;
    p.circle_filled(pos2(if *dark { track.right() - d / 2.0 - 1.0 } else { track.left() + d / 2.0 + 1.0 }, track.center().y), d / 2.0, Color32::WHITE);
    let place = at(if *dark { track.left() + 3.0 } else { track.left() + d + 3.0 }, track.top(), track.width() - d - 7.0, track.height());
    // "Açık" already means "On" for channels, so the light theme has its own translation.
    let name = if *dark { t("Koyu") } else if crate::i18n::english() { "Light" } else { "Açık" };
    text(p, place, name, bold(8.0), if *dark { Color32::WHITE } else { pal::rgb(0x233449) }, Side::Middle);
    answer.on_hover_cursor(CursorIcon::PointingHand);
    clicked
}

/// Menu for the right mouse button; the entries are keys, disabled ones are grey. Returns the chosen one.
pub fn menu(answer: &Response, entries: &[(&str, bool)]) -> Option<usize> {
    let mut chosen = None;
    egui::Popup::context_menu(answer).frame(egui::Frame::NONE.fill(pal::field()).stroke(Stroke::new(1.0, pal::border())).inner_margin(3.0)).show(|ui| {
        ui.spacing_mut().item_spacing = vec2(0.0, 0.0);
        let wide = entries.iter().map(|e| ui.painter().layout_no_wrap(t(e.0).into(), plain(9.5), Color32::WHITE).size().x + 24.0).fold(120.0, f32::max);
        for (k, (key, enabled)) in entries.iter().enumerate() {
            let (row, answer) = ui.allocate_exact_size(vec2(wide, 27.0), if *enabled { Sense::click() } else { Sense::hover() });
            if *enabled && answer.hovered() { ui.painter().rect_filled(row, 0.0, pal::field_hover()); }
            text(ui.painter(), row.shrink2(vec2(10.0, 0.0)), t(key), plain(9.5), if *enabled { pal::ink() } else { pal::disabled_ink() }, Side::Left);
            if answer.clicked() { chosen = Some(k); ui.close(); }
        }
    });
    chosen
}

// ----- parts of the graphs -----
pub fn grid(p: &Painter, r: Rect, across: usize, up: usize) {
    let pen = Stroke::new(1.0, pal::grid());
    for k in 0..=across { let x = r.left() + r.width() * k as f32 / across as f32; p.line_segment([pos2(x, r.top()), pos2(x, r.bottom())], pen); }
    for k in 0..=up { let y = r.top() + r.height() * k as f32 / up as f32; p.line_segment([pos2(r.left(), y), pos2(r.right(), y)], pen); }
}
/// A demo value must never be taken for a real one, on screen or in a picture of it.
pub fn watermark(p: &Painter, demo: bool, r: Rect) { if demo { p.text(r.center(), Align2::CENTER_CENTER, "DEMO", FontId::new(72.0, FontFamily::Name("bold".into())), pal::faded(pal::orange(), 34)); } }
/// The box with values beside the pointer.
pub fn bubble(p: &Painter, at: Pos2, bounds: Rect, lines: &[(String, Color32)]) {
    let all: Vec<_> = lines.iter().map(|(s, c)| (p.layout_no_wrap(s.clone(), bold(9.0), *c), *c)).collect();
    let row = all[0].0.size().y + 2.0;
    let (w, h) = (all.iter().map(|g| g.0.size().x).fold(0.0, f32::max) + 14.0, all.len() as f32 * row + 10.0);
    let x = if at.x + 14.0 + w > bounds.right() { at.x - 14.0 - w } else { at.x + 14.0 };
    let y = (at.y - h / 2.0).min(bounds.bottom() - h - 1.0).max(bounds.top());
    p.rect(Rect::from_min_size(pos2(x, y), vec2(w, h)), 7.0, pal::faded(pal::field(), 240), Stroke::new(1.0, pal::border()), StrokeKind::Inside);
    for (k, (g, c)) in all.into_iter().enumerate() { p.galley(pos2(x + 7.0, y + 5.0 + k as f32 * row), g, c); }
}
pub fn dashed(p: &Painter, a: Pos2, b: Pos2, color: Color32, width: f32) { p.extend(Shape::dashed_line(&[a, b], Stroke::new(width, color), 4.0, 3.0)); }
/// An arrow from the centre; the angle grows clockwise as on the screen.
pub fn arrow(p: &Painter, c: Pos2, length: f32, degrees: f32, color: Color32) {
    let (s, k) = degrees.to_radians().sin_cos();
    let to = |x: f32, y: f32| pos2(c.x + x * k - y * s, c.y + x * s + y * k);
    p.line_segment([c, to(length - 8.0, 0.0)], Stroke::new(2.6, color));
    p.add(Shape::convex_polygon(vec![to(length, 0.0), to(length - 12.0, 5.0), to(length - 12.0, -5.0)], color, Stroke::NONE));
}
