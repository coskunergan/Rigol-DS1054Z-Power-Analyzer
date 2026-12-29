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
#[test]
fn pictures_of_the_scope() {
    use rigol_power::ui::any_image;
    let bmp = |w: i32, h: i32, bits: u16| {
        let line = (w as usize * 3).next_multiple_of(4);
        let mut b = vec![0u8; 54 + line * h.unsigned_abs() as usize];
        b[..2].copy_from_slice(b"BM");
        for (at, v) in [(10, 54), (14, 40), (18, w), (22, h)] { b[at..at + 4].copy_from_slice(&i32::to_le_bytes(v)); }
        b[26] = 1;
        b[28..30].copy_from_slice(&bits.to_le_bytes());
        (b, line)
    };
    for h in [2, -2] {
        let (mut b, line) = bmp(3, h, 24);
        let top = 54 + if h > 0 { line } else { 0 };
        b[top..top + 3].copy_from_slice(&[1, 2, 3]); // blue, green, red of the point at the top left
        let i = any_image(&b).unwrap();
        assert_eq!(([3, 2], egui::Color32::from_rgb(3, 2, 1)), ([i.width(), i.height()], i.pixels()[0]));
        assert!(i.pixels()[1..].iter().all(|&p| p == egui::Color32::BLACK));
        for cut in [0, 1, 2, 20, 53, b.len() - 1] { assert!(any_image(&b[..cut]).is_err(), "cut at {cut}"); }
    }
    for (w, h, bits) in [(0i32, 2i32, 24), (-3, 2, 24), (i32::MAX, 2, 24), (3, 0, 24), (3, 2, 8)] {
        let (mut b, _) = bmp(3, 2, bits);
        b[18..22].copy_from_slice(&w.to_le_bytes());
        b[22..26].copy_from_slice(&h.to_le_bytes());
        assert!(any_image(&b).is_err(), "{w} x {h}, {bits} bits");
    }
    let (mut b, _) = bmp(3, 2, 24);
    b[22..26].copy_from_slice(&i32::MIN.to_le_bytes());
    assert!(any_image(&b).is_err());
}
#[test]
fn mouse_on_the_scope() {
    use rigol_power::ui::keys::{list_in, target_at, wheel_at, List};
    let name = |x, y, l| target_at(x, y, l).map(|t| { assert!(t.keys.len() > 1 || t.area.expand(3.0).contains(egui::pos2(x, y)), "{x} {y} {:?}", t.area); t.keys.join(" ").replace("PRESs ", "") });
    for (x, y, key) in [(750.0, 70.0, "F1"), (750.0, 140.0, "F2"), (750.0, 205.0, "F3"), (750.0, 270.0, "F4"), (750.0, 335.0, "F5"), (750.0, 400.0, "F6"), (50.0, 470.0, "CH1"), (400.0, 470.0, "CH4"), (30.0, 45.0, "QOFF"), (30.0, 80.0, "QM1"), (30.0, 171.0, "QM2"), (30.0, 236.0, "QM3"), (30.0, 301.0, "QM4"), (30.0, 366.0, "QM5"), (30.0, 431.0, "QM6"), (796.0, 200.0, "MPRevious"), (796.0, 220.0, "MNEXt")] { assert_eq!(Some(key), name(x, y, None).as_deref(), "{x} {y}"); }
    for (x, y) in [(300.0, 200.0), (750.0, 20.0), (600.0, 470.0), (660.0, 100.0)] { assert!(name(x, y, None).is_none(), "{x} {y}"); }
    // A list of five lines, the second one is chosen, with the colours of the scope.
    let mut p = vec![egui::Color32::BLACK; 800 * 480];
    for y in 42..=169 { p[y * 800 + 620] = egui::Color32::from_rgb(0, 204, 248); }
    for y in 81..=97 { p[y * 800 + 622] = egui::Color32::from_rgb(0, 128, 160); }
    let l = list_in(&egui::ColorImage::new([800, 480], p.clone()));
    assert_eq!(Some(List { top: 42.0, bottom: 169.0, chosen: 89.0 }), l);
    let (up, down) = ("INCRease KFUNction,1", "DECRease KFUNction,1");
    assert_eq!(Some("ZKFUNction".to_string()), name(660.0, 92.0, l));
    assert_eq!(Some(format!("{up} ZKFUNction")), name(660.0, 66.0, l));
    assert_eq!(Some(format!("{down} {down} {down} ZKFUNction")), name(660.0, 155.0, l));
    assert_eq!(None, name(660.0, 46.0, l));
    for y in 81..=97 { p[y * 800 + 622] = egui::Color32::from_rgb(0, 252, 248); }
    assert_eq!(None, list_in(&egui::ColorImage::new([800, 480], p)));
    assert_eq!(None, list_in(&egui::ColorImage::filled([800, 480], egui::Color32::from_rgb(0, 204, 248))));
    assert_eq!([down, up, down, up], [wheel_at(400.0, true, true), wheel_at(400.0, false, true), wheel_at(400.0, true, false), wheel_at(400.0, false, false)]);
    assert_eq!(["PRESs QNEXt", "PRESs MPRevious", up], [wheel_at(20.0, true, false), wheel_at(750.0, false, false), wheel_at(750.0, false, true)]);
    // Pictures taken from a real scope, when they are there.
    for f in std::env::var("LISTS").iter().flat_map(|d| std::fs::read_dir(d).unwrap()) { let f = f.unwrap().path(); println!("{:?} {:?}", f.file_name().unwrap(), list_in(&rigol_power::ui::any_image(&std::fs::read(&f).unwrap()).unwrap())); }
}
