//! What must never happen: a window that stands still, work that never ends, an error that ends the program.

mod stage;
use egui::vec2;
use rigol_power::demo::DemoTransport;
use rigol_power::power::analyze;
use rigol_power::quad::{EfficiencyResult, ThreePhaseResult};
use rigol_power::scope::Transport;
use rigol_power::ui::Tab;
use rigol_power::wave::{Stop, Wave};
use stage::Stage;
use std::io::{BufRead, BufReader, Write};
use std::net::{TcpListener, TcpStream};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

const FINE: usize = 0;
const TROUBLES: [&str; 8] = ["fine", "silent", "hangs up", "rubbish", "a line without end", "a block without end", "very slow", "half a block"];
/// A scope behind a socket that misbehaves on demand. It accepts new links like a real one.
fn serve(trouble: Arc<AtomicUsize>) -> u16 {
    let listener = TcpListener::bind("127.0.0.1:0").unwrap();
    let port = listener.local_addr().unwrap().port();
    let demo = Arc::new(Mutex::new(DemoTransport::new()));
    std::thread::spawn(move || for stream in listener.incoming() { let (t, d) = (trouble.clone(), demo.clone()); std::thread::spawn(move || answer(stream.unwrap(), &t, &d)); });
    port
}
fn answer(stream: TcpStream, trouble: &AtomicUsize, demo: &Mutex<DemoTransport>) {
    let mut out = stream.try_clone().unwrap();
    for line in BufReader::new(stream).lines() {
        let Ok(line) = line else { return };
        let mut demo = demo.lock().unwrap();
        demo.send(&line).unwrap();
        if !line.contains('?') { continue; }
        let data = line.contains("DATA?");
        let reply = if data { let b = demo.read_block().unwrap_or_default(); let mut m = format!("#9{:09}", b.len()).into_bytes(); m.extend(b); m.push(b'\n'); m } else { format!("{}\n", demo.read_line().unwrap()).into_bytes() };
        drop(demo);
        let sent = match trouble.load(Ordering::Relaxed) {
            1 => Ok(()),
            2 => return,
            3 => out.write_all(b"\x00\xff#?,,;\n"),
            4 => loop { if let Err(e) = out.write_all(&[b'x'; 4096]) { break Err(e); } },
            5 if data => loop { if let Err(e) = out.write_all(b"#9999999999").and_then(|_| out.write_all(&[0; 4096])) { break Err(e); } },
            6 => reply.iter().try_for_each(|b| { std::thread::sleep(Duration::from_millis(700)); out.write_all(&[*b]) }),
            7 if data => { let _ = out.write_all(&reply[..reply.len() / 2]); return; }
            _ => out.write_all(&reply),
        };
        if sent.is_err() { return; }
    }
}
/// The tests run side by side and share the language.
fn unexpected(s: &str) -> bool { s.contains("Unexpected") || s.contains("Beklenmeyen hata") }
fn settled(a: &rigol_power::ui::App) -> bool { let c = &a.core; !c.working && c.busy.is_none() && c.ready() || c.client.is_none() && c.busy.is_none() && !c.working }

#[test]
fn a_scope_that_misbehaves() {
    let all: Vec<_> = (1..TROUBLES.len()).map(|kind| std::thread::spawn(move || {
        let trouble = Arc::new(AtomicUsize::new(FINE));
        let mut s = Stage::new(vec2(1100.0, 728.0), false, true);
        s.app.core.address = format!("127.0.0.1:{}", serve(trouble.clone()));
        s.connect();
        s.app.select(Tab::Power);
        s.wait(|_| true);
        s.measure();
        assert!(s.app.core.last.is_some());
        // It begins in the middle of a measurement.
        s.click(110.0, 214.0);
        trouble.store(kind, Ordering::Relaxed);
        let began = Instant::now();
        while !(began.elapsed() > Duration::from_secs(2) && settled(&s.app)) {
            s.frame(vec![], false);
            std::thread::sleep(Duration::from_millis(5));
            assert!(began.elapsed() < Duration::from_secs(120), "{}: still at work, {:?}", TROUBLES[kind], s.app.core.status());
        }
        let took = began.elapsed();
        println!("{:<20} settled after {took:?}, slowest frame {:?}, says {:?}", TROUBLES[kind], s.slowest, s.app.core.status().0);
        // The scope is fine again: the program carries on, with a new link when it lost the old one.
        trouble.store(FINE, Ordering::Relaxed);
        s.wait(settled);
        if s.app.core.client.is_none() { s.connect(); }
        let old = s.app.core.last.clone();
        let until = Instant::now() + Duration::from_secs(60);
        while s.app.core.last.as_ref().map(Arc::as_ptr) == old.as_ref().map(Arc::as_ptr) {
            assert!(Instant::now() < until, "{}: never recovered, {:?}", TROUBLES[kind], s.app.core.status());
            if s.app.core.client.is_none() && s.app.core.busy.is_none() { s.app.core.connect(); }
            if s.app.core.ready() { s.app.core.press_single(); }
            s.frame(vec![], false);
            std::thread::sleep(Duration::from_millis(5));
        }
        s.wait(settled);
        s.app.exit();
        s.slowest
    })).collect();
    for (k, t) in all.into_iter().enumerate() { let slowest = t.join().unwrap_or_else(|_| panic!("{}", TROUBLES[k + 1])); assert!(slowest < Duration::from_millis(500), "{}: the window stood still for {slowest:?}", TROUBLES[k + 1]); }
}

/// Records that no real signal gives, on every page. Nothing may end the program or run for ever.
#[test]
fn strange_records() {
    let make = |n: usize, interval: f64, f: &dyn Fn(usize) -> u16| (1..=4).map(|c| Arc::new(Wave { codes: (0..n).map(f).collect(), interval, step: 0.04, zero: 127.0, channel: c, unit: if c % 2 == 1 { "V" } else { "A" }.into(), scale: 1.0, span: n as f64 * interval })).collect::<Vec<_>>();
    let mut cases: Vec<(String, Vec<Arc<Wave>>)> = Vec::new();
    for n in [1usize, 2, 3, 10, 1000, 70_000] {
        for interval in [1e-300, 1e-9, 4e-7, 1e-3, 1e6, 1e300] {
            cases.push((format!("middle {n} {interval}"), make(n, interval, &|_| 127)));
            cases.push((format!("top {n} {interval}"), make(n, interval, &|_| 255)));
            cases.push((format!("jumps {n} {interval}"), make(n, interval, &|k| if k % 2 == 0 { 0 } else { 255 })));
            cases.push((format!("single {n} {interval}"), make(n, interval, &|k| if k == n / 2 { 255 } else { 127 })));
            cases.push((format!("noise {n} {interval}"), make(n, interval, &|k| (k.wrapping_mul(2654435761) >> 7) as u16 & 255)));
        }
    }
    let mut s = Stage::new(vec2(1300.0, 800.0), true, true);
    let began = Instant::now();
    for (name, w) in cases {
        let one = Instant::now();
        s.app.core.log.clear();
        for (v, i) in [(true, true), (true, false), (false, true)] {
            if let Ok(r) = analyze(v.then(|| w[0].clone()), i.then(|| w[1].clone()), None) {
                let r = Arc::new(r);
                s.app.core.last = Some(r.clone());
                for k in 0..5 { let _ = rigol_power::fft::calculate(&r, &w[0], 0, k, &Stop::new()); }
            }
            for standard in [0, 3] {
                s.app.core.prefs.set_number("EmissionStandard", standard);
                for tab in [Tab::Power, Tab::Harmonics, Tab::Fft] {
                    s.app.select(tab);
                    for _ in 0..3 { s.frame(vec![], false); }
                    s.wait(|a| !a.fft.calculating());
                    s.frame(vec![], false);
                    let _ = s.app.report();
                    for f in [false, true] { s.app.fft.emi.visit(f); }
                    s.frame(vec![], false);
                }
            }
        }
        let _ = EfficiencyResult::analyze(&w);
        let _ = ThreePhaseResult::analyze(&w);
        assert!(!s.app.core.log.iter().any(|l| unexpected(l)), "{name}: {:?}", s.app.core.log);
        assert!(one.elapsed() < Duration::from_secs(20), "{name} took {:?}", one.elapsed());
    }
    println!("all in {:?}, slowest frame {:?}", began.elapsed(), s.slowest);
}
/// An error on a page is reported, and the program goes on.
#[test]
fn an_error_in_the_window() {
    let mut s = Stage::new(vec2(1100.0, 728.0), true, true);
    s.app.core.poster.post(|_| panic!("on purpose"));
    for _ in 0..3 { s.frame(vec![], false); }
    assert!(unexpected(&s.app.core.status().0), "{:?}", s.app.core.status());
    s.connect();
}
