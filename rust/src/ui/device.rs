//! Information about the scope, settings of the measurement and the roles of the channels.

use super::core::Core;
use super::theme::{self, at, bold, card, combo, label, plain, strong, text, Side};
use crate::i18n::{fixed, group, short, t, units};
use crate::palette::{self as pal, Tone};
use crate::prefs::Role;
use egui::{Rect, Ui};

const HEADS: [&str; 10] = ["Kanal", "Durum", "Ölçek", "Prob", "Birim", "Ofset", "Bağlaşım", "Bant Sınırı", "Ölçüm Rolü", "Not"];
/// Left edges, then the right end.
const COLUMNS: [f32; 11] = [14.0, 84.0, 164.0, 274.0, 344.0, 408.0, 508.0, 608.0, 712.0, 872.0, 1066.0];
const ROLES: [Role; 3] = [Role::None, Role::Voltage, Role::Current];

/// Measured on a DS1054Z over LAN: 600k points in about 1.9 s per channel.
pub fn read_seconds(points: usize, z: bool) -> f64 { if z { 0.4 + points as f64 * 2.5e-6 } else { 0.06 + points as f64 * 0.61e-6 } }

pub fn show(core: &mut Core, ui: &mut Ui, r: Rect) {
    let put = |x: f32, y: f32, w: f32, h: f32| at(r.left() + x, r.top() + y, w, h);
    let title = |ui: &Ui, x: f32, y: f32, key: &str| strong(ui, put(x + 14.0, y + 6.0, 300.0, 28.0), t(key), 11.0, Tone::Ink);
    let live = core.client.as_ref().zip(core.scope.as_ref()).map(|(c, s)| (c.identity.clone(), s.clone()));
    let none = || "—".to_string();

    card(ui, put(0.0, 0.0, 380.0, 176.0), &[]);
    title(ui, 0.0, 0.0, "Skop Bilgisi");
    let info = live.as_ref().map_or(std::array::from_fn(|_| none()), |(i, s)| [i.model.clone(), i.serial.clone(), i.version.clone(), s.trigger.clone()]);
    for (k, (name, value)) in ["Model", "Seri No", "Yazılım", "Tetik Durumu"].iter().zip(&info).enumerate() {
        let y = 38.0 + k as f32 * 32.0;
        label(ui, put(14.0, y, 120.0, 28.0), t(name), 10.0, Tone::Muted);
        strong(ui, put(134.0, y, 232.0, 28.0), value, 10.0, Tone::Ink);
    }
    card(ui, put(390.0, 0.0, 686.0, 176.0), &[]);
    title(ui, 390.0, 0.0, "Ölçüm Ayarları");
    let id = core.identity();
    let values = live.as_ref().map_or([none(), none()], |(i, s)| [
        format!("{}/div  ({} {})", units::format(s.time_scale, "s"), t("ekran"), units::format(s.time_scale * i.divisions(), "s")),
        format!("{} {} · {} · {}", group(s.depth as i64), t("nokta"), units::format(s.sample_rate, "Sa/s"), s.acquire_type),
    ]);
    for (k, name) in ["Zaman Tabanı", "Bellek / Örnekleme", "Tek Ölçüm"].iter().enumerate() {
        let y = 38.0 + k as f32 * 32.0;
        label(ui, put(404.0, y, 150.0, 28.0), t(name), 10.0, Tone::Muted);
        if k < 2 { strong(ui, put(554.0, y, 508.0, 28.0), &values[k], 10.0, Tone::Ink); }
    }
    let items: Vec<String> = if live.is_some() { core.depths.iter().map(|&n| format!("{} · ~{} {}", group(n as i64), fixed(read_seconds(n, id.z()), 1), t("sn/kanal"))).collect() } else { vec![] };
    let mut depth = core.depth;
    if combo(ui, put(557.0, 101.0, 215.0, 28.0), &items, &mut depth, live.is_some() && !core.working) { core.choose_depth(depth); }
    label(ui, put(784.0, 101.0, 280.0, 28.0), t("Süreler yaklaşık okuma süresidir."), 9.0, Tone::Muted);

    card(ui, put(0.0, 186.0, 1076.0, 270.0), &[65.0, 105.0, 145.0, 185.0, 228.0]);
    title(ui, 0.0, 186.0, "Kanallar");
    for (k, h) in HEADS.iter().enumerate() { label(ui, put(COLUMNS[k], 222.0, COLUMNS[k + 1] - COLUMNS[k] - 4.0, 28.0), t(h), 10.0, Tone::Muted); }
    let names = [t("Kullanılmıyor"), t("Gerilim"), t("Akım")];
    for n in 1..=4 {
        let y = 254.0 + (n - 1) as f32 * 40.0;
        let c = live.as_ref().and_then(|(_, s)| s.channels.iter().find(|c| c.number == n));
        let role = core.prefs.role(n);
        text(ui.painter(), put(COLUMNS[0], y, 60.0, 32.0), &format!("CH{n}"), bold(12.0), pal::channel(n), Side::Left);
        let row = c.map_or(std::array::from_fn(|_| none()), |c| [
            t(if c.enabled { "Açık" } else { "Kapalı" }).to_string(), format!("{}/div", units::format(c.scale, &c.unit)), format!("{}×", short(c.probe, 4)), c.unit.clone(), units::format(c.offset, &c.unit),
            format!("{}{}", c.coupling, if c.inverted { format!(" · {}", t("ters")) } else { String::new() }), if c.bandwidth == "OFF" { t("Kapalı").into() } else { c.bandwidth.clone() },
        ]);
        for (k, s) in row.iter().enumerate() { text(ui.painter(), put(COLUMNS[k + 1], y, COLUMNS[k + 2] - COLUMNS[k + 1] - 4.0, 32.0), s, plain(10.0), if k == 0 && c.is_some_and(|c| !c.enabled) { pal::muted() } else { pal::ink() }, Side::Left); }
        let mut at = ROLES.iter().position(|&x| x == role).unwrap();
        if combo(ui, put(COLUMNS[8], y + 1.0, 140.0, 30.0), &names, &mut at, !core.prefs.demo && !core.working && (live.is_none() || c.is_some())) { core.prefs.set_role(n, ROLES[at]); core.store(); }
        let note = match c { Some(c) if role != Role::None => if !c.enabled { "Kanal skopta kapalı" } else if role == Role::Current && c.unit != "A" { "Skopta birimi A yapın" } else if role == Role::Voltage && c.unit != "V" { "Skopta birimi V yapın" } else { "" }, _ => "" };
        if !note.is_empty() { theme::label(ui, put(COLUMNS[9], y, 190.0, 32.0), t(note), 10.0, Tone::Warning); }
    }
    label(ui, put(14.0, 420.0, 1000.0, 28.0), t("Prob oranı, birim ve ölçek skoptan okunur; değişiklikler buraya kendiliğinden yansır."), 9.0, Tone::Muted);
}
