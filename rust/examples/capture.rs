//! Takes real records, compares them with the scope's own measurement and checks that every setting came back.
//! cargo run --release --example capture -- 192.168.1.17 60000 600000
use rigol_power::{power::analyze, scope::ScopeClient, session::ScopeSession, wave::Stop};
use std::{sync::Arc, time::Instant};
const KEPT: [&str; 14] = [":ACQuire:MDEPth?", ":ACQuire:TYPE?", ":TIMebase:MAIN:SCALe?", ":TIMebase:MAIN:OFFSet?", ":TRIGger:SWEep?", ":WAVeform:SOURce?", ":WAVeform:FORMat?", ":WAVeform:MODE?", ":CHANnel1:SCALe?", ":CHANnel1:OFFSet?", ":CHANnel2:SCALe?", ":CHANnel2:OFFSet?", ":CHANnel1:DISPlay?", ":CHANnel2:DISPlay?"];
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let mut args = std::env::args().skip(1);
    let c = Arc::new(ScopeClient::open(&args.next().expect("address"), Arc::new(|_, _| {}))?);
    let ask = KEPT.map(String::from);
    let before = c.query_all(&ask)?;
    let on: Vec<usize> = c.read_state()?.channels.iter().filter(|c| c.enabled).map(|c| c.number).collect();
    for ch in &on { println!("scope itself CH{ch}: VRMS {} VAVG {} VPP {} FREQ {}", c.query(&format!(":MEASure:ITEM? VRMS,CHANnel{ch}"))?, c.query(&format!(":MEASure:ITEM? VAVG,CHANnel{ch}"))?, c.query(&format!(":MEASure:ITEM? VPP,CHANnel{ch}"))?, c.query(&format!(":MEASure:ITEM? FREQuency,CHANnel{ch}"))?); }
    let mut s = ScopeSession::new(c.clone())?;
    let mut work = || -> Result<(), Box<dyn std::error::Error>> {
        for depth in args.by_ref() {
            let clock = Instant::now();
            s.set_depth(depth.parse()?)?;
            let set = clock.elapsed();
            let waves = s.capture(&on, &Stop::new(), &mut |_| {})?;
            let time = clock.elapsed();
            println!("--- asked {depth}, took {}, set {} ms, whole {} ms, {:.2} MB/s", s.depth(), set.as_millis(), time.as_millis(), (s.depth() * on.len()) as f64 / (time - set).as_secs_f64() / 1e6);
            for w in waves {
                let (low, high) = w.limits();
                println!("CH{} {} points, dt {:e}, span {}, step {:e}, zero {}, per div {:.2}, codes {low}..{high}", w.channel, w.len(), w.interval, w.span, w.step, w.zero, w.per_div());
                let r = analyze(Some(Arc::new(w)), None, None)?;
                let v = r.voltage.unwrap();
                println!("    rms {:.6e} mean {:.6e} pp {:.4e} f {:.4} thd {:.2} alternating {} small {}", v.rms, v.mean, v.max - v.min, r.frequency, v.thd, v.alternating, v.small);
            }
        }
        Ok(())
    };
    let r = work();
    if let Err(e) = &r { println!("ERROR {e}"); }
    println!("restore {:?}", s.restore(c.clone()));
    let after = c.query_all(&ask)?;
    for k in 0..ask.len() { println!("{} {} {} {}", if before[k] == after[k] { "same   " } else { "CHANGED" }, ask[k], before[k], after[k]); }
    println!("status {}, error {}", c.query(":TRIGger:STATus?")?, c.query(":SYSTem:ERRor?")?);
    Ok(())
}
