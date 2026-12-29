//! Efficiency and three phase power: four channels recorded at once.

use super::core::{Core, Post, Request, State};
use super::power::{header, start_buttons};
use super::raster;
use super::theme::{self, at, bold, caption, card, combo, label, left_button, plain, strong, surface, text, Glyph, Role, Side};
use super::waves::WaveView;
use super::App;
use crate::demo::THREE_PHASE;
use crate::excel::{save_table, Row};
use crate::file::{Kind, Part, Saved};
use crate::i18n::{fixed, group, t, tf, units};
use crate::palette::{self as pal, Tone};
use crate::plot::{number, percent, phi_text, warnings};
use crate::power::PowerResult;
use crate::quad::{EfficiencyResult, EfficiencyTotal, ThreePhaseResult, LINES, PHASES};
use crate::report::{Plot, Report};
use crate::wave::{Result, Wave};
use crate::{head, row};
use egui::{pos2, vec2, Color32, Painter, Rect, Stroke, Ui};
use std::cell::RefCell;
use std::sync::Arc;

/// State and connection as this page sees them.
#[derive(Default)]
pub struct SideState { pub state: Option<State>, connected: bool }
#[derive(Default)]
struct Pressed { single: bool, auto: bool, excel: bool, photo: bool }

/// The card with the controls that both pages share; the rows between the channels and the save buttons belong to the page itself.
#[allow(clippy::too_many_arguments)]
fn side(own: &mut SideState, core: &mut Core, ui: &mut Ui, r: Rect, page: &str, title: &str, names: [&str; 4], rows: usize, result: bool) -> Pressed {
    let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
    let connected = core.client.is_some();
    if own.connected != connected { own.connected = connected; own.state = None; } // the result stays, it knows its own origin
    let y = 126.0 + 31.0 * (4 + rows) as f32 + 2.0;
    card(ui, put(0.0, 0.0, 200.0, y + 81.0), &[]);
    strong(ui, put(12.0, 6.0, 176.0, 24.0), t(title), 11.0, Tone::Ink);
    let state = if core.working { core.state.clone() } else { own.state.clone().unwrap_or_else(|| State::new(if connected { "Hazır" } else { "Bağlanmadı" }, Tone::Muted, "")) };
    label(ui, put(12.0, 29.0, 180.0, 20.0), &state.text, 9.0, state.tone);
    let (single, auto) = start_buttons(core, ui, r.left() + 12.0, r.top() + 53.0);
    let mut now = core.prefs.quad(page);
    for (k, name) in names.iter().enumerate() {
        let y = 126.0 + k as f32 * 31.0;
        caption(ui, put(12.0, y, 60.0, 28.0), name);
        let mut chosen = now[k] - 1;
        if combo(ui, put(72.0, y, 116.0, 28.0), &["CH1", "CH2", "CH3", "CH4"], &mut chosen, !core.working) { now[k] = chosen + 1; core.prefs.set_quad(page, now); core.store(); }
    }
    let on = result && !core.working && !core.asking;
    let excel = left_button(ui, put(12.0, y, 176.0, 32.0), Glyph::Table, t("Excel Kaydet"), Role::Normal, on, 9.5);
    let photo = left_button(ui, put(12.0, y + 37.0, 176.0, 32.0), Glyph::Camera, t("Resim Kaydet"), Role::Normal, on, 9.5);
    Pressed { single, auto, excel, photo }
}
fn start(core: &mut Core, page: &str, automatic: bool, signal: usize, analyze: impl FnOnce(Vec<Arc<Wave>>, &str) -> Result<Post> + Send + 'static, finished: fn(&mut App, State)) {
    let wanted = core.prefs.quad(page);
    let mut all = wanted;
    all.sort_unstable();
    if all.windows(2).any(|w| w[0] == w[1]) { return core.say(t("Dört farklı kanal seçin."), Tone::Danger, ""); }
    if !core.ready() { return; }
    core.measure(automatic, Request { channels: wanted.to_vec(), others: false, all: false, keep_time: false, demo_signal: signal, analyze: Box::new(move |waves, mode| { let waves: Vec<Arc<Wave>> = waves.into_iter().map(Arc::new).collect(); analyze(wanted.iter().map(|&c| waves.iter().find(|w| w.channel == c).cloned().ok_or(crate::wave::Error::ChannelOff(c))).collect::<Result<_>>()?, mode) }), finished: Box::new(finished) });
}
fn stamp(r: &mut PowerResult, mode: &str, device: &str, demo: bool) { r.mode = mode.into(); r.device = device.into(); r.demo = demo; }
fn tiles(p: &Painter, r: Rect, names: &[&str], values: &[(String, Tone)]) {
    surface(p, r, &[]);
    let step = (840 / names.len()) as f32;
    for (k, (name, (value, tone))) in names.iter().zip(values).enumerate() {
        text(p, at(r.left() + 14.0 + k as f32 * step, r.top() + 8.0, step - 4.0, 20.0), t(name), plain(9.0), pal::muted(), Side::Left);
        text(p, at(r.left() + 14.0 + k as f32 * step, r.top() + 30.0, step - 2.0, 32.0), value, bold(13.0), tone.color(), Side::Left);
    }
}
fn wait(core: &Core) -> &'static str { t(if core.client.is_some() { "Tek Ölçüm veya Otomatik Ayar'a basın." } else { "Ölçüm için skopa bağlanın." }) }
fn write_table(core: &mut Core, r: &PowerResult, title: &'static str, table: Vec<Row>, notes: Vec<String>) {
    let mut rows = vec![head![t(title)]];
    if r.demo { rows.push(head![t("DEMO: gerçek ölçüm değildir")]); }
    rows.extend([row![t("Tarih"), r.taken.format("%d.%m.%Y %H:%M:%S").to_string()], row![t("Cihaz"), r.device.clone()], row![t("Mod"), r.mode.clone()], row![]]);
    rows.extend(table);
    if !notes.is_empty() { rows.extend([row![], row![t("Not"), notes.join("   ·   ")]]); }
    core.ask_save(r, t(title), "Excel", "xlsx", move |a, file| a.core.write(file, move |f| save_table(f, t(title), rows.into_iter())));
}
fn save_picture(core: &mut Core, r: &PowerResult, title: &str, image: egui::ColorImage) { core.ask_save(r, t(title), "PNG Resmi", "png", move |a, file| a.core.write(file, move |f| raster::save(&image, f))); }

// ----- efficiency -----
const OUTPUTS: usize = 4;
const E_TILES: [&str; 6] = ["Verim", "Giriş Gücü", "Çıkış Gücü", "Kayıp", "Giriş PF", "Giriş Frekansı"];
const E_HEADS: [&str; 7] = ["", "V RMS", "I RMS", "P", "PF", "Frekans", "Verime Payı"];
const E_COLUMNS: [f32; 8] = [14.0, 150.0, 270.0, 390.0, 510.0, 620.0, 740.0, 850.0];
type Pair = (Arc<PowerResult>, Arc<PowerResult>);

/// Input and output power recorded at the same moment. Further outputs are measured one after the other and added.
#[derive(Default)]
pub struct EfficiencyPage { pub side: SideState, results: [Option<EfficiencyResult>; OUTPUTS], shared: [Option<Pair>; OUTPUTS], pub chosen: usize, input: WaveView, output: WaveView, for_: Option<Arc<PowerResult>>, size: egui::Vec2 }
fn output_name(n: usize) -> String { format!("{} {}", t("Çıkış"), n + 1) }
impl EfficiencyPage {
    pub fn has_result(&self) -> bool { self.results.iter().any(|r| r.is_some()) }
    pub fn latest(&self) -> Option<Arc<PowerResult>> { self.shared.iter().flatten().max_by_key(|p| p.0.taken).map(|p| p.0.clone()) }
    pub fn total(&self) -> EfficiencyTotal { EfficiencyTotal::new(self.results.iter().flatten()) }
    fn put(&mut self, n: usize, r: Option<EfficiencyResult>) { self.shared[n] = r.as_ref().map(|r| (Arc::new(r.input.clone()), Arc::new(r.output.clone()))); self.results[n] = r; }
    fn clear(&mut self) { for n in 0..OUTPUTS { self.put(n, None); } }
    pub fn pack(&self) -> Option<Saved> {
        let parts: Vec<Part> = self.results.iter().enumerate().filter_map(|(n, r)| r.as_ref().map(|r| Part::of(n, &r.input, &[&r.input.voltage, &r.input.current, &r.output.voltage, &r.output.current]))).collect();
        (!parts.is_empty()).then_some(Saved { kind: Kind::Efficiency, parts })
    }
    /// Calculates on a worker; the returned part is for the window.
    pub fn open(m: Saved) -> Result<Post> {
        let mut read: [Option<EfficiencyResult>; OUTPUTS] = Default::default();
        for p in &m.parts { let mut r = EfficiencyResult::analyze(&p.present())?; p.mark(&mut r.input); p.mark(&mut r.output); if p.slot < OUTPUTS { read[p.slot] = Some(r); } }
        Ok(Box::new(move |a| {
            let e = &mut a.efficiency;
            for (n, r) in read.into_iter().enumerate() { e.put(n, r); }
            e.chosen = e.results.iter().position(|r| r.is_some()).unwrap_or(0);
            if let Some(r) = e.latest() { e.side.state = Some(State::from_file(&r)); }
        }))
    }
    fn take(&mut self, r: EfficiencyResult) {
        // Outputs of another scope or from a file do not belong to this total.
        if self.results.iter().flatten().any(|o| o.input.opened || o.input.device != r.input.device) { self.clear(); }
        self.put(self.chosen, Some(r));
    }
    // The total depends on every output, so the warnings of those not shown count as well.
    fn notes(&self) -> Vec<String> {
        let mut list = Vec::new();
        let of = |r: &EfficiencyResult| { let mut all = warnings(&r.input, true); for w in warnings(&r.output, true) { if !all.contains(&w) { all.push(w); } } all };
        if let Some(r) = &self.results[self.chosen] { list = of(r); }
        let total = self.total();
        if total.percent > 100.0 { list.push(t("Verim %100 üstünde, prob oranlarını ve kanalları kontrol edin").into()); }
        if total.drift > 2.0 { list.push(tf("Giriş gücü ölçümler arasında % {0} değişti", &[&fixed(total.drift, 1)])); }
        for (n, r) in self.results.iter().enumerate().filter(|x| x.0 != self.chosen) { if let Some(r) = r { let other = of(r); if !other.is_empty() { list.push(format!("{}: {}", output_name(n), other.join(", "))); } } }
        list
    }
    fn tiles(&self) -> [(String, Tone); 6] {
        let total = self.total();
        let latest = self.latest();
        let first = self.shared[self.chosen].as_ref().map(|p| &p.0).or(latest.as_ref());
        [
            (percent(total.percent, 2), if total.percent.is_nan() { Tone::Ink } else if !(0.0..=100.0).contains(&total.percent) { Tone::Danger } else { Tone::Success }),
            (units::four(total.input, "W"), Tone::Ink), (units::four(total.output, "W"), Tone::Ink), (units::four(total.loss, "W"), if total.loss.is_nan() { Tone::Ink } else { Tone::Warning }),
            (first.map_or("—".into(), |r| number(r.pf, 3)), Tone::Ink), (first.map_or("—".into(), |r| frequency(r)), Tone::Ink),
        ]
    }
    fn row(name: String, r: Option<&PowerResult>, share: f64) -> [String; 7] {
        let none = || "—".to_string();
        let Some(r) = r else { return [name, none(), none(), none(), none(), none(), none()] };
        let rms = |s: &Option<crate::power::SignalResult>, unit| s.as_ref().map_or(none(), |s| units::four(s.rms, unit));
        [name, rms(&r.voltage, "V"), rms(&r.current, "A"), units::four(r.p, "W"), if r.alternating() { number(r.pf, 3) } else { none() }, frequency(r), percent(share, 2)]
    }
    fn rows(&self) -> Vec<[String; 7]> {
        let total = self.total();
        let latest = self.latest();
        let first = self.shared[self.chosen].as_ref().map(|p| &p.0).or(latest.as_ref());
        let mut all = vec![Self::row(t("Giriş").into(), first.map(|r| &**r), f64::NAN)];
        for (n, r) in self.results.iter().enumerate() { all.push(Self::row(output_name(n), r.as_ref().map(|r| &r.output), r.as_ref().filter(|_| total.input > 0.0).map_or(f64::NAN, |r| r.output.p / total.input * 100.0))); }
        all
    }
    fn details(&self, p: &Painter, r: Rect) {
        surface(p, r, &[28.0]);
        let place = |c: usize, y: f32, h: f32| at(r.left() + E_COLUMNS[c], r.top() + y, E_COLUMNS[c + 1] - E_COLUMNS[c] - 4.0, h);
        for (c, h) in E_HEADS.iter().enumerate().skip(1) { text(p, place(c, 4.0, 22.0), t(h), plain(9.0), pal::muted(), Side::Left); }
        for (k, cells) in self.rows().iter().enumerate() {
            let on = if k == 0 { self.has_result() } else { self.results[k - 1].is_some() };
            for (c, s) in cells.iter().enumerate() { text(p, place(c, 30.0 + k as f32 * 24.0, 23.0), s, if c == 0 { bold(9.5) } else { plain(9.5) }, if c == 0 { if k == self.chosen + 1 { pal::blue() } else { pal::ink() } } else if on { pal::ink() } else { pal::muted() }, Side::Left); }
        }
        text(p, at(r.left() + 14.0, r.top() + 152.0, r.width() - 28.0, 24.0), &self.notes().join("   ·   "), plain(9.0), pal::orange(), Side::Left);
    }
    /// Places of the values, the details and both graphs, from the left end of the values.
    fn places(r: Rect) -> [Rect; 4] {
        let wide = (r.width() - 10.0) / 2.0;
        let top = r.top() + 272.0;
        [at(r.left(), r.top(), r.width().min(864.0), 72.0), at(r.left(), r.top() + 82.0, r.width().min(864.0), 180.0), at(r.left(), top, wide, r.bottom() - top), at(r.right() - wide, top, wide, r.bottom() - top)]
    }
    fn titles(&self, p: &Painter, places: &[Rect; 4]) { for (k, s) in [t("Giriş").to_string(), output_name(self.chosen)].iter().enumerate() { let r = places[k + 2]; surface(p, r, &[]); text(p, at(r.left() + 14.0, r.top() + 4.0, 200.0, 20.0), s, plain(9.0), pal::muted(), Side::Left); } }
    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect) {
        let any = self.has_result();
        let pressed = side(&mut self.side, core, ui, r, "Efficiency", "Verim", ["Giriş V", "Giriş I", "Çıkış V", "Çıkış I"], 2, any);
        let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
        caption(ui, put(12.0, 250.0, 60.0, 28.0), "Ölçülen");
        combo(ui, put(72.0, 250.0, 116.0, 28.0), &std::array::from_fn::<_, OUTPUTS, _>(output_name), &mut self.chosen, !core.working);
        if left_button(ui, put(12.0, 281.0, 176.0, 28.0), Glyph::Cancel, t("Çıkışları Temizle"), Role::Normal, self.has_result() && !core.working, 9.5) { self.clear(); if !core.working { self.side.state = None; } }
        if pressed.single && core.working { core.press_single(); } else if pressed.single || pressed.auto {
            let (device, demo) = (core.device.clone(), core.demo);
            start(core, "Efficiency", pressed.auto, 0, move |w, mode| { let mut r = EfficiencyResult::analyze(&w)?; stamp(&mut r.input, mode, &device, demo); stamp(&mut r.output, mode, &device, demo); Ok(Box::new(move |a| a.efficiency.take(r))) }, |a, s| a.efficiency.side.state = Some(s));
        }
        let now = self.shared[self.chosen].clone();
        let same = match (&self.for_, &now) { (Some(a), Some(b)) => Arc::ptr_eq(a, &b.0), (None, None) => true, _ => false };
        if !same { self.for_ = now.as_ref().map(|n| n.0.clone()); self.input.set(now.as_ref().map(|n| n.0.clone())); self.output.set(now.as_ref().map(|n| n.1.clone())); }
        let area = Rect::from_min_max(pos2(r.left() + 212.0, r.top()), r.max);
        self.size = area.size();
        let places = Self::places(area);
        tiles(ui.painter(), places[0], &E_TILES, &self.tiles());
        self.details(ui.painter(), places[1]);
        self.titles(ui.painter(), &places);
        let message = if now.is_none() && self.has_result() { t("Bu çıkış henüz ölçülmedi.") } else { wait(core) };
        let info = now.as_ref().map_or(String::new(), |n| n.0.mode.clone());
        for v in [&mut self.input, &mut self.output] { v.hide_apparent = true; v.demo = core.demo; v.message = message.into(); v.info = info.clone(); }
        let graph = |r: Rect| Rect::from_min_max(pos2(r.left() + 6.0, r.top() + 24.0), pos2(r.right() - 6.0, r.bottom() - 4.0));
        let before = (self.input.from, self.input.count);
        let mut photo = matches!(self.input.show(ui, graph(places[2])), super::waves::Wanted::Picture);
        if (self.input.from, self.input.count) != before { self.output.look(self.input.from, self.input.count); }
        let before = (self.output.from, self.output.count);
        photo |= matches!(self.output.show(ui, graph(places[3])), super::waves::Wanted::Picture);
        if (self.output.from, self.output.count) != before { self.input.look(self.output.from, self.output.count); }
        let Some(latest) = self.latest() else { return };
        if pressed.excel { let (table, notes) = (self.table(), self.notes()); write_table(core, &latest, "Verim", table, notes); }
        if pressed.photo || photo {
            let views = RefCell::new([copy(&self.input, now.as_ref().map(|n| n.0.clone())), copy(&self.output, now.as_ref().map(|n| n.1.clone()))]);
            let size = self.size;
            let image = raster::picture(size.x + 20.0, size.y + 50.0, |p| {
                header(p, size.x + 20.0, t("Verim"), &latest);
                let places = Self::places(at(10.0, 40.0, size.x, size.y));
                tiles(p, places[0], &E_TILES, &self.tiles());
                self.details(p, places[1]);
                self.titles(p, &places);
                for (k, v) in views.borrow_mut().iter_mut().enumerate() { v.message = message.into(); v.draw(p, graph(places[k + 2])); }
            });
            save_picture(core, &latest, "Verim", image);
        }
    }
    pub fn report(&self) -> Option<Report> {
        let mut p = Report::new(t("Verim"), self.latest()?);
        p.tile_names = E_TILES.map(String::from).to_vec();
        p.tiles = self.tiles().map(|x| x.0).to_vec();
        p.heads = E_HEADS.map(String::from).to_vec();
        p.widths = vec![1.0, 1.0, 1.0, 1.0, 0.8, 1.0, 1.0];
        p.notes = self.notes();
        for (k, r) in self.rows().into_iter().enumerate() { if k == 0 || self.results[k - 1].is_some() { p.rows.push(r.to_vec()); } }
        for (n, r) in self.shared.iter().enumerate() { if let Some((i, o)) = r { let name = output_name(n); p.plots.push(Plot::Pair([(format!("{}  ({name})", t("Giriş")), i.clone()), (name, o.clone())])); } }
        Some(p)
    }
    fn table(&self) -> Vec<Row> {
        let total = self.total();
        let (o, i) = (t("Çıkış"), t("Giriş"));
        let mut rows = vec![row![t("Verim"), total.percent, "%"], row![t("Giriş Gücü"), total.input, "W"], row![t("Çıkış Gücü"), total.output, "W"], row![t("Kayıp"), total.loss, "W"], row![],
            head!["", format!("{o} V RMS (V)"), format!("{o} I RMS (A)"), format!("{o} P (W)"), format!("{i} V RMS (V)"), format!("{i} I RMS (A)"), format!("{i} P (W)"), format!("{i} PF"), format!("{} (%)", t("Verime Payı"))]];
        let rms = |s: &Option<crate::power::SignalResult>| s.as_ref().map_or(f64::NAN, |s| s.rms);
        for (n, r) in self.results.iter().enumerate() { if let Some(r) = r { rows.push(row![output_name(n), rms(&r.output.voltage), rms(&r.output.current), r.output.p, rms(&r.input.voltage), rms(&r.input.current), r.input.p, r.input.pf, r.output.p / total.input * 100.0]); } }
        rows
    }
}
fn frequency(r: &PowerResult) -> String { if r.alternating() { units::four(r.frequency, "Hz") } else { "DC".into() } }
/// The same view of the same record, for a picture.
fn copy(v: &WaveView, r: Option<Arc<PowerResult>>) -> WaveView { let mut c = v.alike(); c.set(r); c.look(v.from, v.count); c.tops = v.tops; c.info = v.info.clone(); c }

// ----- three phases -----
const P_TILES: [&str; 7] = ["P", "S", "Q", "PF", "Cos φ", "Frekans", "Faz Sırası"];
const P_HEADS: [&str; 7] = ["Hat", "V RMS", "V THD", "Faz", "I RMS", "I THD", "Faz Açısı φ"];
const P_COLUMNS: [f32; 8] = [14.0, 110.0, 230.0, 350.0, 440.0, 560.0, 690.0, 850.0];

/// Three phases over three wires with two voltages and two currents (two wattmeters), with the vectors.
#[derive(Default)]
pub struct PhasePage { pub side: SideState, pub last: Option<Arc<ThreePhaseResult>>, first: Option<Arc<PowerResult>>, wave: WaveView, for_: Option<Arc<ThreePhaseResult>>, size: egui::Vec2 }
impl PhasePage {
    pub fn latest(&self) -> Option<Arc<PowerResult>> { self.first.clone() }
    fn take(&mut self, r: ThreePhaseResult) { self.first = Some(Arc::new(r.first.clone())); self.last = Some(Arc::new(r)); }
    pub fn pack(&self) -> Option<Saved> { self.last.as_ref().map(|r| Saved { kind: Kind::ThreePhase, parts: vec![Part::of(0, &r.first, &[&r.first.voltage, &r.first.current, &r.second.voltage, &r.second.current])] }) }
    pub fn open(m: Saved) -> Result<Post> {
        let mut r = ThreePhaseResult::analyze(&m.parts[0].present())?;
        m.parts[0].mark(&mut r.first);
        Ok(Box::new(move |a| { a.phases.side.state = Some(State::from_file(&r.first)); a.phases.take(r); }))
    }
    fn tiles(&self) -> [(String, Tone); 7] {
        let tones = [Tone::Warning, Tone::Success, Tone::Ink, Tone::Ink, Tone::Ink, Tone::Ink, Tone::Ink];
        let texts = self.last.as_ref().map_or(std::array::from_fn(|_| "—".to_string()), |r| [units::four(r.p, "W"), units::four(r.s, "VA"), units::four(r.q, "var"), number(r.pf, 3), number(r.cos_phi(), 3), frequency(&r.first), if r.unbalance_v.is_nan() { "—" } else if r.reversed { "R-T-S" } else { "R-S-T" }.into()]);
        let mut n = 0;
        texts.map(|s| { n += 1; (s, tones[n - 1]) })
    }
    fn rows(&self) -> [[String; 7]; 3] {
        std::array::from_fn(|k| {
            let own = self.last.as_ref().map_or(std::array::from_fn(|_| "—".to_string()), |r| [units::four(r.v[k], "V"), percent(r.thd_v[k], 2), units::four(r.i[k], "A"), percent(r.thd_i[k], 2), if r.phi[k].is_nan() { "—".into() } else { format!("{}°", fixed(r.phi[k], 1)) }]);
            let [v, tv, i, ti, phi] = own;
            [LINES[k].into(), v, tv, PHASES[k].into(), i, ti, phi]
        })
    }
    fn extra(&self) -> String {
        match &self.last {
            None => t("İki wattmetre: nötr bağlı değilken geçerlidir. Gerilim probları T fazını ortak alır.").into(),
            Some(r) => format!("W1  {}   ·   W2  {}   ·   {}  {}   ·   {}  {}", units::four(r.first.p, "W"), units::four(r.second.p, "W"), t("Gerilim Dengesizliği"), percent(r.unbalance_v, 1), t("Akım Dengesizliği"), percent(r.unbalance_i, 1)),
        }
    }
    fn notes(&self) -> Vec<String> {
        let Some(r) = &self.last else { return vec![] };
        let mut list = warnings(&r.first, false);
        for s in warnings(&r.second, false) { if !list.contains(&s) { list.push(s); } }
        for (on, key) in [(!r.vectors, "AC gerilim ve akım gerekir."), (r.p < -0.02 * r.s, "Toplam güç negatif, akım yönlerini kontrol edin"), (r.unbalance_v > 10.0, "Gerilimler çok dengesiz, prob bağlantısını kontrol edin"), (r.unbalance_i > 30.0, "Akımlar çok dengesiz, prob yönlerini kontrol edin")] { if on { list.push(t(key).into()); } }
        list
    }
    fn details(&self, p: &Painter, r: Rect) {
        surface(p, r, &[28.0, 104.0]);
        let place = |c: usize, y: f32, h: f32| at(r.left() + P_COLUMNS[c], r.top() + y, P_COLUMNS[c + 1] - P_COLUMNS[c] - 4.0, h);
        for (c, h) in P_HEADS.iter().enumerate() { text(p, place(c, 4.0, 22.0), t(h), plain(9.0), pal::muted(), Side::Left); }
        for (k, cells) in self.rows().iter().enumerate() { for (c, s) in cells.iter().enumerate() { text(p, place(c, 30.0 + k as f32 * 24.0, 23.0), s, if c == 0 || c == 3 { bold(9.5) } else { plain(9.5) }, pal::ink(), Side::Left); } }
        text(p, at(r.left() + 14.0, r.top() + 106.0, r.width() - 28.0, 22.0), &self.extra(), plain(9.0), pal::muted(), Side::Left);
        text(p, at(r.left() + 14.0, r.top() + 127.0, r.width() - 28.0, 22.0), &self.notes().join("   ·   "), plain(9.0), pal::orange(), Side::Left);
    }
    fn info(&self) -> String {
        self.last.as_ref().map_or(String::new(), |r| { let f = &r.first; format!("{}{}  ·  {} {}", if f.opened { format!("{}  ·  ", f.taken.format("%d.%m.%Y %H:%M")) } else { String::new() }, f.mode, group(f.points as i64), t("nokta")) })
    }
    /// The circle grows with the window.
    fn places(r: Rect) -> [Rect; 4] {
        let top = r.top() + 244.0;
        let high = r.bottom() - top;
        let wide = (high + 20.0).min(r.width() * 0.4);
        [at(r.left(), r.top(), r.width().min(864.0), 72.0), at(r.left(), r.top() + 82.0, r.width().min(864.0), 152.0), at(r.left(), top, wide, high), Rect::from_min_max(pos2(r.left() + wide + 10.0, top), r.max)]
    }
    pub fn show(&mut self, core: &mut Core, ui: &mut Ui, r: Rect) {
        let pressed = side(&mut self.side, core, ui, r, "ThreePhase", "3-Faz Güç", ["V R-T", "I R", "V S-T", "I S"], 0, self.last.is_some());
        if pressed.single && core.working { core.press_single(); } else if pressed.single || pressed.auto {
            let (device, demo) = (core.device.clone(), core.demo);
            start(core, "ThreePhase", pressed.auto, THREE_PHASE, move |w, mode| { let mut r = ThreePhaseResult::analyze(&w)?; stamp(&mut r.first, mode, &device, demo); Ok(Box::new(move |a| a.phases.take(r))) }, |a, s| a.phases.side.state = Some(s));
        }
        let same = match (&self.for_, &self.last) { (Some(a), Some(b)) => Arc::ptr_eq(a, b), (None, None) => true, _ => false };
        if !same { self.for_ = self.last.clone(); self.wave.set_phases(self.last.clone()); }
        let area = Rect::from_min_max(pos2(r.left() + 212.0, r.top()), r.max);
        self.size = area.size();
        let places = Self::places(area);
        tiles(ui.painter(), places[0], &P_TILES, &self.tiles());
        self.details(ui.painter(), places[1]);
        for k in [2, 3] { card(ui, places[k], &[]); }
        vectors(ui.painter(), places[2].shrink(6.0), self.last.as_deref());
        self.wave.demo = core.demo;
        self.wave.message = wait(core).into();
        self.wave.info = self.info();
        let photo = matches!(self.wave.show(ui, places[3].shrink(6.0)), super::waves::Wanted::Picture);
        let Some(first) = self.first.clone() else { return };
        if pressed.excel { let (table, notes) = (self.table(), self.notes()); write_table(core, &first, "3-Faz Güç", table, notes); }
        if pressed.photo || photo {
            let mut v = WaveView::default();
            v.set_phases(self.last.clone());
            v.look(self.wave.from, self.wave.count);
            v.tops = self.wave.tops;
            v.info = self.info();
            let v = RefCell::new(v);
            let size = self.size;
            let image = raster::picture(size.x + 20.0, size.y + 50.0, |p| {
                header(p, size.x + 20.0, t("3-Faz Güç"), &first);
                let places = Self::places(at(10.0, 40.0, size.x, size.y));
                tiles(p, places[0], &P_TILES, &self.tiles());
                self.details(p, places[1]);
                for k in [2, 3] { surface(p, places[k], &[]); }
                vectors(p, places[2].shrink(6.0), self.last.as_deref());
                v.borrow_mut().draw(p, places[3].shrink(6.0));
            });
            save_picture(core, &first, "3-Faz Güç", image);
        }
    }
    pub fn report(&self) -> Option<Report> {
        let last = self.last.clone()?;
        let mut p = Report::new(t("3-Faz Güç"), self.first.clone()?);
        p.tile_names = P_TILES.map(String::from).to_vec();
        p.tiles = self.tiles().map(|x| x.0).to_vec();
        p.heads = P_HEADS.map(String::from).to_vec();
        p.widths = vec![0.7, 1.0, 1.0, 0.7, 1.0, 1.0, 1.0];
        p.extra = self.extra();
        p.notes = self.notes();
        p.rows = self.rows().map(|r| r.to_vec()).to_vec();
        // A page that was never seen has not laid out its graph yet.
        let shown = self.for_.as_ref().is_some_and(|x| Arc::ptr_eq(x, &last));
        let home = (last.first.points as f64).min(last.first.screen / last.first.interval);
        let (from, count) = if shown { (self.wave.from, self.wave.count) } else { ((last.first.points as f64 - home) / 2.0, home) };
        p.plots.push(Plot::Phases { title: t("Dalga Şekli").into(), result: last.clone(), from, count, tops: if shown { self.wave.tops } else { [0.0; 4] } });
        p.vectors = Some(last);
        Some(p)
    }
    fn table(&self) -> Vec<Row> {
        let Some(r) = &self.last else { return vec![] };
        let mut rows = vec![
            row!["P", r.p, "W"], row!["W1", r.first.p, "W"], row!["W2", r.second.p, "W"], row!["S", r.s, "VA"], row!["Q", r.q, "var"], row!["PF", r.pf, ""], row!["Cos φ", r.cos_phi(), ""], row![t("Frekans"), r.first.frequency, "Hz"],
            row![t("Faz Sırası"), self.tiles()[6].0.clone()], row![t("Gerilim Dengesizliği"), r.unbalance_v, "%"], row![t("Akım Dengesizliği"), r.unbalance_i, "%"], row![],
            head![t("Hat"), "V RMS (V)", "V THD (%)", t("Faz"), "I RMS (A)", "I THD (%)", format!("{} (°)", t("Faz Açısı φ"))]];
        for k in 0..3 { rows.push(row![LINES[k], r.v[k], r.thd_v[k], PHASES[k], r.i[k], r.thd_i[k], r.phi[k]]); }
        rows
    }
}
/// Basic waves of three phase voltages (against the star point) and three currents. R points right; phases that come later turn clockwise.
fn vectors(p: &Painter, r: Rect, result: Option<&ThreePhaseResult>) {
    let radius = (r.width() / 2.0 - 24.0).min((r.height() - 26.0) / 2.0 - 16.0);
    if radius < 20.0 { return; }
    let c = pos2(r.center().x, r.top() + radius + 16.0);
    let pen = Stroke::new(1.0, pal::grid());
    p.circle_stroke(c, radius, pen);
    p.circle_stroke(c, radius / 2.0, pen);
    p.line_segment([pos2(c.x - radius, c.y), pos2(c.x + radius, c.y)], pen);
    p.line_segment([pos2(c.x, c.y - radius), pos2(c.x, c.y + radius)], pen);
    let Some(x) = result.filter(|x| x.vectors) else { return };
    let most = |all: &[crate::quad::Phasor; 3]| all.iter().map(|p| p.size()).fold(0.0, f64::max);
    let (v, i) = (most(&x.star), most(&x.current));
    let draw = |length: f32, degrees: f64, name: String, color: Color32, ink: Color32| {
        if length < 0.04 * radius { return; }
        theme::arrow(p, c, length.max(14.0), degrees as f32, color);
        let (s, k) = (degrees as f32).to_radians().sin_cos();
        let at_ = length + 13.0;
        text(p, Rect::from_center_size(pos2(c.x + at_ * k, c.y + at_ * s), vec2(40.0, 16.0)), &name, plain(9.0), ink, Side::Middle);
    };
    for k in 0..3 {
        draw((radius as f64 * x.star[k].size() / v) as f32, -x.star[k].before(x.star[0]), format!("V {}", PHASES[k]), pal::phase(k), pal::phase(k));
        draw((radius as f64 * 0.68 * x.current[k].size() / i) as f32, -x.current[k].before(x.star[0]), format!("I {}", PHASES[k]), pal::phase(k), pal::ink());
    }
    text(p, Rect::from_min_max(pos2(r.left(), r.bottom() - 22.0), r.max), &phi_text(x.angle), bold(9.5), pal::ink(), Side::Middle);
}
