//! Every file the program can write, written through the interface. With FILES=folder they are kept.

mod stage;
use egui::vec2;
use rigol_power::ui::Tab;
use stage::Stage;
use std::path::{Path, PathBuf};

fn folder() -> PathBuf { let f = std::env::var_os("FILES").map(PathBuf::from).unwrap_or_else(|| std::env::temp_dir().join(format!("rigol-power-{}", std::process::id()))); std::fs::create_dir_all(&f).unwrap(); f }
/// Answers the question for a file, starts the saving and waits for the file.
fn save(s: &mut Stage, file: &Path, start: impl FnOnce(&mut Stage)) {
    let _ = std::fs::remove_file(file);
    s.app.core.answer = Some(file.to_path_buf());
    start(s);
    s.frame(vec![], false);
    s.wait(|a| !a.core.asking && a.core.saving == 0);
    assert!(std::fs::metadata(file).is_ok_and(|m| m.len() > 500), "{} was not written: {:?}", file.display(), s.app.core.status());
}
#[test]
fn everything_that_is_saved() {
    let all = folder();
    for english in [true, false] {
        let mut s = Stage::new(vec2(1100.0, 728.0), english, true);
        let tail = if english { "en" } else { "tr" };
        s.connect();
        for (tab, name, excel, photo) in [(Tab::Power, "power", 475.0, None), (Tab::Harmonics, "harmonics", 506.0, Some(543.0)), (Tab::Fft, "fft", 558.0, Some(592.0)), (Tab::Efficiency, "efficiency", 475.0, Some(512.0)), (Tab::ThreePhase, "three-phase", 413.0, Some(450.0))] {
            s.app.select(tab);
            s.wait(|_| true);
            if tab != Tab::Harmonics && tab != Tab::Fft { s.measure(); }
            s.quiet();
            let file = |ending: &str| all.join(format!("{name}-{tail}.{ending}"));
            save(&mut s, &file("rpa"), |s| s.app.save_measurement());
            save(&mut s, &file("pdf"), |s| s.app.save_report());
            save(&mut s, &file("xlsx"), |s| { s.click(110.0, excel); if s.app.dialog.is_some() { s.see(&format!("question-{tail}")); s.answer_first(); } });
            save(&mut s, &file("png"), |s| match photo { Some(y) => s.click(110.0, y), None => s.click(1006.0, 383.0) });
            // Opened again it shows the same, without the scope.
            let before = s.app.report().map(|r| r.tiles).unwrap();
            let mut other = Stage::new(vec2(1100.0, 728.0), english, false);
            other.app.select(tab);
            other.app.open(file("rpa"));
            other.wait(|a| a.core.saving == 0);
            other.quiet();
            for _ in 0..3 { other.frame(vec![], false); }
            other.quiet();
            assert_eq!(before, other.app.report().expect(name).tiles, "{name} after opening");
            other.see(&format!("opened-{name}-{tail}"));
        }
        s.app.select(Tab::Fft);
        s.app.core.prefs.set_number("EmissionStandard", 3);
        s.wait(|_| true);
        s.click(880.0, 285.0);
        s.measure();
        s.quiet();
        for _ in 0..3 { s.frame(vec![], false); }
        for (ending, y) in [("xlsx", 558.0), ("png", 592.0)] { save(&mut s, &all.join(format!("emi-{tail}.{ending}")), |s| s.click(110.0, y)); }
        save(&mut s, &all.join(format!("emi-{tail}.pdf")), |s| s.app.save_report());
        println!("slowest frame {:?}", s.slowest);
        // Files that are none.
        for bytes in [&b""[..], b"rubbish", &std::fs::read(all.join(format!("power-{tail}.rpa"))).unwrap()[..3000]] {
            let bad = all.join(format!("bad-{tail}.rpa"));
            std::fs::write(&bad, bytes).unwrap();
            s.app.open(bad.clone());
            s.wait(|a| a.core.saving == 0);
            std::fs::remove_file(bad).unwrap();
        }
        s.app.core.answer = Some("/proc/none/x.pdf".into());
        s.app.save_report();
        s.wait(|a| !a.core.asking && a.core.saving == 0);
        println!("{:?}", s.app.core.status());
        s.app.exit();
    }
    if std::env::var_os("FILES").is_none() { std::fs::remove_dir_all(all).unwrap(); }
}
