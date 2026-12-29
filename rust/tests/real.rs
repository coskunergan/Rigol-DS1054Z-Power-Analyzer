//! With a real scope: SCOPE=192.168.1.17 cargo test --test real -- --ignored --nocapture. Its settings are put back afterwards.

mod stage;
use egui::vec2;
use rigol_power::scope::ScopeClient;
use rigol_power::ui::{live::key_at, Tab};
use stage::Stage;
use std::path::PathBuf;
use std::sync::Arc;
use std::time::{Duration, Instant};

#[test]
fn keys_of_the_picture() {
    for (x, y, key) in [(750.0, 70.0, Some("F1")), (750.0, 140.0, Some("F2")), (750.0, 205.0, Some("F3")), (750.0, 270.0, Some("F4")), (750.0, 335.0, Some("F5")), (750.0, 400.0, Some("F6")), (50.0, 470.0, Some("CH1")), (400.0, 470.0, Some("CH4")), (300.0, 200.0, None), (750.0, 20.0, None), (600.0, 470.0, None)] { assert_eq!(key.map(String::from), key_at(x, y), "{x} {y}"); }
}
fn settings(c: &ScopeClient) -> Vec<(String, String)> {
    let mut all: Vec<String> = [":TIMebase:MAIN:SCALe", ":TIMebase:MAIN:OFFSet", ":TRIGger:MODE", ":TRIGger:SWEep", ":TRIGger:EDGe:SOURce", ":ACQuire:TYPE"].map(String::from).to_vec();
    for k in 1..=4 { for f in ["DISPlay", "PROBe", "SCALe", "OFFSet", "COUPling", "BWLimit", "UNITs"] { all.push(format!(":CHANnel{k}:{f}")); } }
    all.extend([":TRIGger:EDGe:LEVel", ":ACQuire:MDEPth"].map(String::from)); // the level moves with the scale of its channel
    all.into_iter().map(|k| { let v = c.query(&format!("{k}?")).unwrap(); (k, v) }).collect()
}
#[test]
#[ignore = "needs a scope"]
fn found_in_the_network() {
    let clock = Instant::now();
    let all = rigol_power::scope::find(&rigol_power::wave::Stop::new()).unwrap();
    println!("{all:?} in {:?}", clock.elapsed());
    assert!(all.contains(&std::env::var("SCOPE").expect("SCOPE=address")));
}
/// The picture of the documentation; nothing is changed on the scope.
#[test]
#[ignore = "needs a scope"]
fn live_picture() {
    for english in [true, false] {
        let mut s = Stage::new(vec2(1100.0, 728.0), english, true);
        s.app.core.address = std::env::var("SCOPE").expect("SCOPE=address");
        s.connect();
        s.app.select(Tab::Live);
        s.wait(|a| a.live.frame.is_some());
        for (mode, name) in ["raw", "bmp", "png"].iter().enumerate() {
            s.app.core.prefs.set_number("LiveMode", mode);
            s.pass(Duration::from_secs(8));
            println!("{name}: {:.1} pictures a second, failure {:?}", s.app.live.rate().unwrap_or(0.0) / 60.0, s.app.core.status().0);
            s.see(&format!("live-{name}-{}", if english { "en" } else { "tr" }));
        }
        println!("slowest frame {:?}", s.slowest);
        s.app.exit();
        std::thread::sleep(Duration::from_millis(500));
    }
}
#[test]
#[ignore = "needs a scope"]
fn whole_program() {
    let host = std::env::var("SCOPE").expect("SCOPE=address");
    let files = std::env::var_os("FILES").map(PathBuf::from).unwrap_or_else(std::env::temp_dir);
    std::fs::create_dir_all(&files).unwrap();
    let open = || Arc::new(ScopeClient::open(&host, Arc::new(|_, _| {})).unwrap());
    let c = open();
    let before = settings(&c);
    c.close();
    std::thread::sleep(Duration::from_millis(300));

    let mut s = Stage::new(vec2(1100.0, 728.0), false, true);
    s.app.core.address = host.clone();
    s.connect();
    s.wait(|a| a.core.scope.is_some());
    s.see("real-device");
    s.app.select(Tab::Live);
    s.wait(|a| a.live.frame.is_some());
    s.pass(Duration::from_secs(6));
    s.see("real-live");
    let video = files.join("real.mp4");
    s.app.live.record(&s.app.core, video.clone()).unwrap();
    s.pass(Duration::from_secs(5));
    s.see("real-recording");
    s.app.live.end_recording();
    s.pass(Duration::from_secs(2));
    println!("{:?}", s.app.core.status().0);
    let shot = files.join("real-screen.png");
    let _ = std::fs::remove_file(&shot);
    s.app.core.answer = Some(shot.clone());
    s.click(110.0, 230.0);
    s.pass(Duration::from_secs(3));
    assert!(shot.exists() && video.exists());
    for (tab, name) in [(Tab::Power, "power"), (Tab::Harmonics, "harmonics"), (Tab::Fft, "fft"), (Tab::Efficiency, "efficiency"), (Tab::ThreePhase, "three-phase")] {
        s.app.select(tab);
        s.wait(|_| true);
        let clock = Instant::now();
        if tab != Tab::Harmonics { s.measure(); }
        s.quiet();
        println!("{name}: {:?}, {:?} {:?}", clock.elapsed(), s.app.core.status().0, s.app.core.state.text);
        s.see(&format!("real-{name}"));
    }
    // The automatic setup changes the scope on purpose.
    s.app.select(Tab::Power);
    s.wait(|_| true);
    let clock = Instant::now();
    s.click(110.0, 250.0);
    s.wait(|a| !a.core.working);
    println!("auto: {:?}, {:?}", clock.elapsed(), s.app.core.status().0);
    s.see("real-auto");
    println!("slowest frame {:?}", s.slowest);
    s.app.exit();
    std::thread::sleep(Duration::from_millis(300));

    let c = open();
    c.set_read_timeout(20_000); // so many settings in a row keep the scope busy for some seconds
    for (k, v) in &before { if k != ":ACQuire:MDEPth" { c.send(&format!("{k} {v}")).unwrap(); } }
    c.send(":RUN").unwrap();
    std::thread::sleep(Duration::from_millis(500));
    c.send(&format!(":ACQuire:MDEPth {}", before.last().unwrap().1)).unwrap();
    std::thread::sleep(Duration::from_millis(500));
    let after = settings(&c);
    for (a, b) in before.iter().zip(&after) { if a != b { println!("DIFFERENT {a:?} {b:?}"); } }
    assert_eq!(before, after);
}
