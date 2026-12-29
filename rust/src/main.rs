#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
use rigol_power::{prefs::Preferences, ui};

/// The last errors are kept beside the settings, because a window that is gone cannot tell them.
fn keep_errors() {
    let usual = std::panic::take_hook();
    std::panic::set_hook(Box::new(move |e| {
        usual(e);
        let folder = rigol_power::prefs::folder();
        let _ = std::fs::create_dir_all(&folder);
        let file = folder.join("error.log");
        let old = std::fs::read_to_string(&file).unwrap_or_default();
        let old: String = old.chars().take(100_000).collect();
        let _ = std::fs::write(&file, format!("{}  V{}\n{e}\n{}\n\n{old}", chrono::Local::now().format("%d.%m.%Y %H:%M:%S"), env!("CARGO_PKG_VERSION"), std::backtrace::Backtrace::force_capture()));
    }));
}
fn main() -> eframe::Result {
    keep_errors();
    let icon = ui::png_image(include_bytes!("../assets/app.png")).ok().map(|i| egui::IconData { width: i.width() as u32, height: i.height() as u32, rgba: i.pixels().iter().flat_map(|c| c.to_srgba_unmultiplied()).collect() });
    let mut view = egui::ViewportBuilder::default().with_title("Rigol Power Analyzer").with_app_id("rigol-power-analyzer").with_inner_size(ui::SMALLEST).with_min_inner_size(ui::SMALLEST).with_decorations(false);
    if let Some(icon) = icon { view = view.with_icon(icon); }
    eframe::run_native("rigol-power-analyzer", eframe::NativeOptions { viewport: view, centered: true, ..Default::default() }, Box::new(|c| Ok(Box::new(ui::App::new(&c.egui_ctx, Preferences::load())))))
}
