//! Record, restore and automatic setup on the simulated DS1054Z, directly and through a real TCP socket.

use rigol_power::demo::{self, DemoTransport};
use rigol_power::power::analyze;
use rigol_power::scope::{Identity, ScopeClient, TcpTransport, Transport};
use rigol_power::session::{complete, time_base, AutoSetup, ScopeSession};
use rigol_power::wave::{Error, Stop};
use std::io::{BufRead, BufReader, Write};
use std::sync::Arc;

fn quiet() -> rigol_power::scope::Traffic { Arc::new(|_, _| {}) }
fn demo_client() -> Arc<ScopeClient> { Arc::new(ScopeClient::open("Demo Skop", quiet()).unwrap()) }
#[track_caller]
fn close(expected: f64, actual: f64, tolerance: f64, what: &str) { assert!((expected - actual).abs() <= tolerance, "{what}: expected {expected} +- {tolerance}, got {actual}"); }

#[test]
fn identity() {
    let z = Identity::parse("RIGOL TECHNOLOGIES,DS1104Z,DS1ZA000000000,00.04.04.SP4").unwrap();
    assert_eq!("DS1054Z", z.model);
    assert!(z.z() && z.channel_count() == 4 && z.divisions() == 12.0);
    assert_eq!(vec![6000, 60000, 600000, 6000000, 12000000], z.depth_options(2));
    assert_eq!((300_000, 600_000, 1_200_000, 12_000), (z.fit_depth(600_000, 4), z.fit_depth(600_000, 2), z.fit_depth(600_000, 1), z.fit_depth(3000, 1)));
    close(25e6, z.rate_for(6_000_000, 0.02, 2), 1.0, "as on the photo of the real scope: 20 ms/div, 6 Mpts, 25 MSa/s");
    close(2.5e8, z.rate_for(6_000_000, 1e-6, 4), 1.0, "limit with four channels");
    for (d, t, c, r) in [(6_000_000, 0.005, 2, 50e6), (12_000_000, 0.01, 1, 50e6), (24_000_000, 0.02, 1, 50e6), (300_000, 0.01, 4, 2.5e6), (12_000, 1e-6, 1, 500e6), (6_000_000, 0.2, 2, 2.5e6)] { close(r, z.rate_for(d, t, c), 1.0, "as measured"); }
    for (m, d) in [("DHO1104", false), ("DHO804", false), ("HDO1204", false), ("MSO1074Z", true), ("DS1054Z DEMO", true), ("DS1202Z-E", true)] { assert_eq!(d, Identity { model: m.into(), ..Default::default() }.z(), "{m}"); }
    let hdo = Identity { model: "HDO1204".into(), ..Default::default() };
    for (d, t, c, r) in [(1e5, 5e-5, 2, 125e6), (1e5, 2e-4, 4, 50e6), (1e6, 0.05, 2, 2e6), (1e7, 5e-3, 2, 125e6), (2.5e7, 0.01, 1, 2.5e8)] { close(r, hdo.rate_for(d as usize, t, c), 1.0, "rate of a HDO"); }
    assert!(Identity::parse("KEYSIGHT,1,2,3").is_err());
    assert_eq!(vec![2, 3], complete(&[3], 4));
    assert_eq!(vec![1, 2, 3], complete(&[1, 3], 4));
    for (f, s) in [(20.0, 0.05), (50.0, 0.02), (49.9, 0.02), (1e5, 1e-5), (2.0, 0.2), (1e9, 1e-7)] { close(s, time_base(f), s * 1e-9, "time base"); }
}

fn expected(signal: usize) -> (f64, f64, f64) {
    const N: usize = 1_000_000;
    let span = if signal == 5 { 1e-3 } else { 1.0 };
    let (mut v, mut i, mut p) = (0.0, 0.0, 0.0);
    for k in 0..N { let t = k as f64 / N as f64 * span; let (a, b) = (demo::value(signal, 1, t), demo::value(signal, 2, t)); v += a * a; i += b * b; p += a * b; }
    ((v / N as f64).sqrt(), (i / N as f64).sqrt(), p / N as f64)
}

#[test]
fn automatic_setup_and_values() {
    let frequency = [50.0, 50.0, 50.0, 50.0, 2.0, 100000.0, f64::NAN];
    let phi = [f64::NAN, 0.0, 35.0, 25.0, 45.0, 60.0, f64::NAN];
    for signal in 0..7 {
        let name = demo::SIGNALS[signal];
        let client = demo_client();
        client.send(&format!(":DEMO:SIGNal {signal}\n:CHANnel1:SCALe 5\n:CHANnel2:SCALe 100")).unwrap();
        let mut s = ScopeSession::new(client.clone()).unwrap();
        let mut report = |_: &str| {};
        let mut a = AutoSetup::new(&mut s, &[1, 2], &Stop::new(), &mut report);
        a.run().unwrap();
        assert!(a.silent.is_empty(), "{name}");
        s.set_depth(600_000).unwrap();
        assert_eq!(300_000, s.depth(), "four channels are on");
        let w: Vec<Arc<_>> = s.capture(&[1, 2], &Stop::new(), &mut |_| {}).unwrap().into_iter().map(Arc::new).collect();
        assert!(w[0].eight_bit() && !w[0].clipped() && w[0].divisions() == 12.0);
        s.restore(client.clone()).unwrap();
        assert_eq!(("AUTO", "NORM", "TD"), (client.query(":ACQuire:MDEPth?").unwrap().as_str(), client.query(":WAVeform:MODE?").unwrap().as_str(), client.query(":TRIGger:STATus?").unwrap().as_str()));
        let r = analyze(Some(w[0].clone()), Some(w[1].clone()), None).unwrap();
        let (v, i, p) = expected(signal);
        let (rv, ri) = (r.voltage.as_ref().unwrap(), r.current.as_ref().unwrap());
        println!("{name}: f {:.4}, V {:.2} ({v:.2}), I {:.4} ({i:.4}), P {:.2} ({p:.2}), phi {:.2}", r.frequency, rv.rms, ri.rms, r.p, r.phi);
        if frequency[signal].is_nan() { assert!(r.frequency.is_nan() || r.phi.is_nan(), "{name}"); } else { close(frequency[signal], r.frequency, frequency[signal] * 1e-3, name); }
        if !phi[signal].is_nan() { close(phi[signal], r.phi, 0.6, name); }
        close(v, rv.rms, v * 0.006, name);
        close(i, ri.rms, i * 0.012, name);
        close(p, r.p, p * 0.012, name);
    }
}

#[test]
fn session_rules() {
    let client = demo_client();
    client.send(":CHANnel3:DISPlay 0\n:CHANnel4:DISPlay 0\n:ACQuire:MDEPth 6000000").unwrap();
    assert_eq!(Some(6_000_000), client.query_depth().unwrap());
    let mut s = ScopeSession::new(client.clone()).unwrap();
    s.set_depth(60_000).unwrap();
    assert_eq!(Err(Error::ChannelOff(3)), s.capture(&[3], &Stop::new(), &mut |_| {}).map(|_| ()));
    assert_eq!(vec![1, 2, 3, 4], s.wake(&[3, 4]).unwrap());
    s.set_depth(600_000).unwrap();
    let mut last = 0.0;
    let w = s.capture(&[1, 3], &Stop::new(), &mut |p| { assert!(p >= last); last = p; }).unwrap();
    assert_eq!((300_000, 1.0), (w[1].len(), last));
    let stop = Stop::new();
    stop.cancel();
    assert_eq!(Err(Error::Cancelled), s.capture(&[1], &stop, &mut |_| {}).map(|_| ()));
    s.restore(client.clone()).unwrap();
    assert_eq!((Some(6_000_000), "0"), (client.query_depth().unwrap(), client.query(":CHANnel3:DISPlay?").unwrap().as_str()));
    client.send(":TIMebase:MAIN:SCALe 2").unwrap();
    let mut s = ScopeSession::new(client.clone()).unwrap();
    s.set_depth(60_000).unwrap();
    assert!(matches!(s.capture(&[1], &Stop::new(), &mut |_| {}), Err(Error::Other(_))), "too slow");
    client.close();
    assert!(client.query("*IDN?").is_err());
}

/// The simulated scope behind a socket, as the real one is reached.
fn serve(stale: bool) -> u16 {
    let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
    let port = listener.local_addr().unwrap().port();
    std::thread::spawn(move || {
        let (stream, _) = listener.accept().unwrap();
        let mut out = stream.try_clone().unwrap();
        if stale { out.write_all(b"1.0\nSTOP\n").unwrap(); } // left over from an earlier link
        let mut demo = DemoTransport::new();
        for line in BufReader::new(stream).lines() {
            let Ok(line) = line else { return };
            demo.send(&line).unwrap();
            if line.contains("DATA?") { let b = demo.read_block().unwrap_or_default(); let mut m = format!("#9{:09}", b.len()).into_bytes(); m.extend(b); m.push(b'\n'); for part in m.chunks(5000) { if out.write_all(part).is_err() { return; } } }
            else if line.contains('?') { let l = demo.read_line().unwrap(); if out.write_all(format!("{l}\n").as_bytes()).is_err() { return; } }
        }
    });
    port
}
#[test]
fn over_the_network() {
    for stale in [false, true] {
        let link = TcpTransport::open(&format!("127.0.0.1:{}", serve(stale)), 1000, 2000).unwrap();
        let client = Arc::new(ScopeClient::new(Box::new(link), quiet()).unwrap());
        assert_eq!("DS1054Z DEMO", client.identity.model);
        let state = client.read_state().unwrap();
        assert!(state.auto_depth && state.enabled_count() == 4 && state.channels[1].unit == "A" && state.acquiring());
        let mut s = ScopeSession::new(client.clone()).unwrap();
        s.set_depth(3_000_000).unwrap();
        let w: Vec<Arc<_>> = s.capture(&[1, 2], &Stop::new(), &mut |_| {}).unwrap().into_iter().map(Arc::new).collect();
        s.restore(client.clone()).unwrap();
        let r = analyze(Some(w[0].clone()), Some(w[1].clone()), None).unwrap();
        assert_eq!(3_000_000, r.points);
        close(50.0, r.frequency, 0.02, "frequency over the network");
    }
    assert!(TcpTransport::open("127.0.0.1:1", 500, 500).is_err());
}
#[test]
fn curves_of_the_screen() {
    use rigol_power::ui::trace;
    let c = ScopeClient::open("demo", quiet()).unwrap();
    for channel in [1, 1, 2, 4] { assert_eq!(1200, c.read_curve(channel).unwrap().unwrap().len()); }
    // A measurement in between leaves another range behind.
    c.send(":STOP").unwrap();
    assert_eq!(100, c.read_raw(1, 5001, 100).unwrap().0.len());
    assert_eq!(1200, c.read_curve(1).unwrap().unwrap().len());
    c.send(":CHANnel3:DISPlay 0").unwrap();
    assert!(c.read_curve(3).unwrap().is_none());
    assert_eq!(1200, c.read_curve(2).unwrap().unwrap().len());

    let base = egui::ColorImage::filled([800, 480], egui::Color32::RED);
    for n in [0, 1, 7, 600, 1200, 5000] {
        for code in [0u8, 27, 127, 227, 255] {
            let i = trace::draw(&base, &[Some(vec![code; n]), None, None, None]);
            let at = |x: usize, y: usize| i.pixels()[y * 800 + x];
            assert!([(83, 238), (685, 238), (300, 37), (300, 439)].iter().all(|&(x, y)| at(x, y) == egui::Color32::RED));
            let y = (238 - (code as i32 - 127) * 2).clamp(38, 437) as usize;
            assert_eq!(n > 0, at(301, y) == egui::Color32::from_rgb(248, 252, 0), "{n} points of {code}");
        }
    }
    let small = egui::ColorImage::filled([10, 10], egui::Color32::RED);
    assert_eq!(small, trace::draw(&small, &[const { None }; 4]));
}
