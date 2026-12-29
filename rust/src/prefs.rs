//! Settings as key=value lines. Dark theme and Turkish are the first-run defaults.

use std::collections::{BTreeMap, HashMap};
use std::path::PathBuf;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Role { None, Voltage, Current }
const ROLES: [(&str, Role); 3] = [("None", Role::None), ("Voltage", Role::Voltage), ("Current", Role::Current)];

#[derive(Default)]
pub struct Preferences {
    path: Option<PathBuf>,
    values: BTreeMap<String, String>,
    /// Set while the demo scope is connected: its channels are wired V, I, V, I, whatever the real scope uses. Not stored.
    pub demo: bool,
    demo_pair: [Option<usize>; 2],
    demo_quad: HashMap<String, [usize; 4]>,
    /// Not stored either: the program always starts with 1M, long records are slow.
    pub single_points: usize,
}
pub fn home() -> PathBuf { std::env::var_os("HOME").map(PathBuf::from).unwrap_or_else(|| ".".into()) }
/// Folder of the settings and of the error file.
pub fn folder() -> PathBuf { std::env::var_os("XDG_CONFIG_HOME").map(PathBuf::from).filter(|p| p.is_absolute()).unwrap_or_else(|| home().join(".config")).join("rigol-power-analyzer") }

impl Preferences {
    /// Without a file nothing is stored.
    pub fn new(path: Option<PathBuf>) -> Preferences {
        let text = path.as_ref().and_then(|p| std::fs::read_to_string(p).ok()).unwrap_or_default();
        let values = text.trim_start_matches('\u{feff}').lines().filter_map(|l| l.split_once('=')).map(|(k, v)| (k.to_string(), v.to_string())).collect();
        Preferences { path, values, single_points: 1_000_000, ..Default::default() }
    }
    pub fn load() -> Preferences { Preferences::new(Some(folder().join("preferences.ini"))) }
    pub fn save(&self) -> std::io::Result<()> {
        let Some(path) = &self.path else { return Ok(()) };
        if let Some(folder) = path.parent() { std::fs::create_dir_all(folder)?; }
        let half = path.with_extension("tmp");
        std::fs::write(&half, self.values.iter().map(|(k, v)| format!("{k}={v}\n")).collect::<String>())?;
        std::fs::rename(half, path)
    }
    pub fn text(&self, key: &str, fallback: &str) -> String { self.values.get(key).filter(|v| !v.is_empty()).cloned().unwrap_or_else(|| fallback.into()) }
    pub fn set_text(&mut self, key: &str, value: &str) { self.values.insert(key.into(), value.replace(['\r', '\n'], "").trim().into()); }
    pub fn flag(&self, key: &str, fallback: bool) -> bool { match self.text(key, "").to_lowercase().as_str() { "true" => true, "false" => false, _ => fallback } }
    pub fn set_flag(&mut self, key: &str, value: bool) { self.set_text(key, if value { "True" } else { "False" }); }
    /// A number up to `most`, or the fallback.
    pub fn number(&self, key: &str, fallback: usize, most: usize) -> usize { self.text(key, "").parse().ok().filter(|&v| v <= most).unwrap_or(fallback) }
    pub fn set_number(&mut self, key: &str, value: usize) { self.set_text(key, &value.to_string()); }
    pub fn frequency(&self, key: &str) -> f64 { self.text(key, "").parse().ok().filter(|v| (0.0..1e12).contains(v)).unwrap_or(0.0) }
    pub fn set_frequency(&mut self, key: &str, value: f64) { self.set_text(key, &value.to_string()); }

    pub fn dark(&self) -> bool { self.flag("Dark", true) }
    pub fn english(&self) -> bool { self.flag("English", false) }
    pub fn host(&self) -> String { self.text("Host", "192.168.1.35") }
    /// Folder of the last saved or opened file.
    pub fn save_folder(&self) -> Option<PathBuf> { Some(PathBuf::from(self.text("SaveFolder", ""))).filter(|p| p.is_dir()) }

    pub fn role(&self, channel: usize) -> Role {
        let fallback = if channel % 2 == 1 { Role::Voltage } else { Role::Current };
        if self.demo { return fallback; }
        let name = self.text(&format!("Role{channel}"), "");
        ROLES.iter().find(|r| r.0 == name).map_or(fallback, |r| r.1)
    }
    pub fn set_role(&mut self, channel: usize, role: Role) { if !self.demo { self.set_text(&format!("Role{channel}"), ROLES.iter().find(|r| r.1 == role).unwrap().0); } }
    /// Channels that can be chosen on the power page; 0 is "none".
    pub fn candidates(&self, role: Role) -> Vec<usize> { (1..=4).filter(|&c| self.role(c) == role).chain([0]).collect() }
    /// Channel of the power page, the first one with the role when nothing fits.
    pub fn channel(&self, role: Role) -> usize {
        let all = self.candidates(role);
        let (key, slot) = if role == Role::Voltage { ("VoltageChannel", 0) } else { ("CurrentChannel", 1) };
        let wanted = if self.demo { self.demo_pair[slot] } else { self.text(key, "").parse().ok() };
        wanted.filter(|c| all.contains(c)).unwrap_or(all[0])
    }
    pub fn set_channel(&mut self, role: Role, channel: usize) {
        let (key, slot) = if role == Role::Voltage { ("VoltageChannel", 0) } else { ("CurrentChannel", 1) };
        if self.demo { self.demo_pair[slot] = Some(channel); } else { self.set_number(key, channel); }
    }
    /// The four channels of the efficiency or the three phase page. Those of the demo are not stored.
    pub fn quad(&self, page: &str) -> [usize; 4] {
        if self.demo { return self.demo_quad.get(page).copied().unwrap_or([1, 2, 3, 4]); }
        let all: Vec<usize> = self.text(&format!("{page}Channels"), "").split(',').filter_map(|x| x.parse().ok()).filter(|c| (1..=4).contains(c)).collect();
        all.try_into().unwrap_or([1, 2, 3, 4])
    }
    pub fn set_quad(&mut self, page: &str, channels: [usize; 4]) {
        if self.demo { self.demo_quad.insert(page.into(), channels); } else { self.set_text(&format!("{page}Channels"), &channels.map(|c| c.to_string()).join(",")); }
    }
}
