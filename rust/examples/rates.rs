//! Measures which sampling rate a real scope takes for each time base, depth and number of channels; everything is put back.
//! cargo run --example rates -- 192.168.1.17
use rigol_power::{scope::ScopeClient, session::ScopeSession};
use std::{sync::Arc, time::Duration};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let c = Arc::new(ScopeClient::open(&std::env::args().nth(1).expect("address"), Arc::new(|_, _| {}))?);
    let time = c.query(":TIMebase:MAIN:SCALe?")?;
    let on: Vec<String> = (1..=4).map(|i| c.query(&format!(":CHANnel{i}:DISPlay?"))).collect::<Result<_, _>>()?;
    let mut s = ScopeSession::new(c.clone())?;
    let work = || -> Result<(), Box<dyn std::error::Error>> {
        for channels in [1usize, 2, 3, 4] {
            for i in 1..=4 { c.send(&format!(":CHANnel{i}:DISPlay {}", (i <= channels) as u8))?; }
            c.send(":RUN")?;
            std::thread::sleep(Duration::from_millis(300));
            println!("== {channels} channels; depths {:?}", c.identity.depth_options(channels));
            for scale in [1e-6, 2e-6, 5e-6, 1e-5, 2e-5, 5e-5, 1e-4, 2e-4, 5e-4, 1e-3, 2e-3, 5e-3, 1e-2, 2e-2, 5e-2, 0.1] {
                c.send(&format!(":TIMebase:MAIN:SCALe {}", rigol_power::i18n::plain(scale, 12)))?;
                let mut row = format!("{scale:e}:");
                for depth in c.identity.depth_options(channels) {
                    c.send(&format!(":ACQuire:MDEPth {depth}"))?;
                    std::thread::sleep(Duration::from_millis(60));
                    let r = c.query_all(&[":ACQuire:MDEPth?".into(), ":ACQuire:SRATe?".into()])?;
                    let (rate, got): (f64, f64) = (r[1].parse()?, r[0].parse().unwrap_or(0.0));
                    row += &format!("  {}{:>6}M{}", if got as usize == depth { "" } else { "!" }, rate / 1e6, if (rate / c.identity.rate_for(depth, scale, channels) - 1.0).abs() < 0.001 { "" } else { "*" });
                }
                println!("{row}");
            }
        }
        Ok(())
    };
    let r = work();
    if let Err(e) = &r { println!("ERROR {e}"); }
    let mut back: Vec<String> = on.iter().enumerate().map(|(i, v)| format!(":CHANnel{}:DISPlay {v}", i + 1)).collect();
    back.push(format!(":TIMebase:MAIN:SCALe {}", rigol_power::i18n::plain(time.parse()?, 12)));
    c.send(&back.join("\n"))?;
    println!("restore {:?}; time {} (was {time}), depth {}, status {}", s.restore(c.clone()), c.query(":TIMebase:MAIN:SCALe?")?, c.query(":ACQuire:MDEPth?")?, c.query(":TRIGger:STATus?")?);
    Ok(())
}
