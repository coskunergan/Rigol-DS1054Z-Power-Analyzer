//! Runs the whole interface without a window on the demo scope. With PICTURES=folder every page is saved as a picture.

mod stage;
use egui::vec2;
use rigol_power::ui::Tab;
use stage::Stage;

fn tour(size: egui::Vec2, english: bool, dark: bool, tail: &str) {
    let mut s = Stage::new(size, english, dark);
    s.see(&format!("start{tail}"));
    s.connect();
    s.see(&format!("device{tail}"));
    for (tab, name) in [(Tab::Live, "live"), (Tab::Power, "power"), (Tab::Harmonics, "harmonics"), (Tab::Fft, "fft"), (Tab::Efficiency, "efficiency"), (Tab::ThreePhase, "three-phase")] {
        s.app.select(tab);
        s.wait(|_| true);
        if matches!(tab, Tab::Power | Tab::Efficiency | Tab::ThreePhase) { s.measure(); }
        s.quiet();
        s.see(&format!("{name}{tail}"));
        s.click(size.x - 96.0, 120.0);
        s.see(&format!("help-{name}{tail}"));
        s.click(size.x - 96.0, 120.0);
    }
    s.app.select(Tab::Device);
    s.click(size.x - 96.0, 120.0);
    s.see(&format!("help-device{tail}"));
    s.app.core.prefs.set_number("EmissionStandard", 1);
    s.app.select(Tab::Fft);
    s.wait(|_| true);
    s.click(880.0, 285.0);
    s.measure();
    s.quiet();
    s.see(&format!("emi{tail}"));
    s.app.fft.emi.visit(true);
    s.see(&format!("emi-peak{tail}"));
    println!("slowest frame{tail}: {:?}", s.slowest);
    s.app.exit();
}
// The language and the theme belong to the whole program, so there is one test that does them in turn.
#[test]
fn every_page() {
    tour(vec2(1100.0, 728.0), true, true, "");
    tour(vec2(1100.0, 728.0), false, false, "-tr");
    tour(vec2(1700.0, 950.0), false, true, "-wide");
}
