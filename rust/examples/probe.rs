//! Talks to a real scope without changing its settings: identity, state and one picture of its screen.
//! cargo run --example probe -- 192.168.1.17 [picture.png]
use std::{sync::Arc, time::Instant};
fn main() -> Result<(), Box<dyn std::error::Error>> {
    let host = std::env::args().nth(1).expect("address");
    let c = rigol_power::scope::ScopeClient::open(&host, Arc::new(|sent, s| println!("{} {s}", if sent { ">" } else { "<" })))?;
    let clock = Instant::now();
    let state = c.read_state()?;
    println!("{:#?}\nstate {} ms, channels {}, z {}", state, clock.elapsed().as_millis(), c.identity.channel_count(), c.identity.z());
    for q in [":TIMebase:MODE?", ":TRIGger:SWEep?", ":WAVeform:SOURce?", ":WAVeform:FORMat?", ":WAVeform:MODE?", ":SYSTem:ERRor?"] { c.query(q)?; }
    if let Some(file) = std::env::args().nth(2) { let clock = Instant::now(); let png = c.read_screen()?; println!("screen {} B, {} ms", png.len(), clock.elapsed().as_millis()); std::fs::write(file, png)?; }
    Ok(())
}
