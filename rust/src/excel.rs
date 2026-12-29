//! Writes .xlsx workbooks without Excel: samples as numbers, and a summary in which formulas repeat the calculation.

use crate::file::finish;
use crate::i18n::{decimal, english, general, t, units};
use crate::limits::{angle, LimitState};
use crate::plot::{warnings, HarmonicData};
use crate::power::{PowerResult, THD_ORDERS};
use crate::wave::{Error, Result};
use std::fs::File;
use std::io::{BufWriter, Write};
use std::path::Path;
use zip::{write::SimpleFileOptions, ZipWriter};

/// A sheet ends at 1,048,576.
pub const MOST_ROWS: usize = 1_000_000;
const MAIN: &str = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
const OFFICE: &str = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const PACKAGE: &str = "http://schemas.openxmlformats.org/package/2006/";
type Zip<'a> = ZipWriter<&'a mut File>;

pub enum Cell { Text(String), Number(f64), Empty }
impl From<&str> for Cell { fn from(s: &str) -> Cell { Cell::Text(s.into()) } }
impl From<String> for Cell { fn from(s: String) -> Cell { Cell::Text(s) } }
impl From<f64> for Cell { fn from(v: f64) -> Cell { Cell::Number(v) } }
/// A row of a table; headings are bold.
pub struct Row { pub head: bool, pub cells: Vec<Cell> }
#[macro_export]
macro_rules! row { ($($c:expr),* $(,)?) => { $crate::excel::Row { head: false, cells: vec![$($crate::excel::Cell::from($c)),*] } } }
#[macro_export]
macro_rules! head { ($($c:expr),* $(,)?) => { $crate::excel::Row { head: true, cells: vec![$($crate::excel::Cell::from($c)),*] } } }

fn escape(s: &str) -> String { s.chars().filter(|&c| c >= ' ' || c == '\n').collect::<String>().replace('&', "&amp;").replace('<', "&lt;").replace('>', "&gt;").replace('"', "&quot;") }
fn text(at: &str, s: &str, style: usize) -> String { format!("<c r=\"{at}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{}</t></is></c>", escape(s)) }
fn value(at: &str, v: f64, style: usize) -> String { if v.is_finite() { format!("<c r=\"{at}\" s=\"{style}\"><v>{v}</v></c>") } else { String::new() } }
fn formula(at: &str, f: &str, v: f64) -> String { format!("<c r=\"{at}\" s=\"2\"><f>{}</f><v>{}</v></c>", escape(f), if v.is_finite() { v.to_string() } else { String::new() }) }
fn failed(e: zip::result::ZipError) -> Error { match e { zip::result::ZipError::Io(e) => e.into(), e => Error::Other(e.to_string()) } }

fn part(zip: &mut Zip, name: &str, write: impl FnOnce(&mut dyn Write) -> Result<()>) -> Result<()> {
    zip.start_file(name, SimpleFileOptions::default().compression_level(Some(1)).large_file(true)).map_err(failed)?;
    let mut w = BufWriter::with_capacity(1 << 16, zip);
    w.write_all(b"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n")?;
    write(&mut w)?;
    Ok(w.flush()?)
}
fn workbook(file: &Path, write: impl FnOnce(&mut Zip) -> Result<()>) -> Result<()> { finish(file, |f| { let mut zip = ZipWriter::new(f); write(&mut zip)?; zip.finish().map_err(failed)?; Ok(()) }) }

struct Sheet { at: usize, body: String }
impl Sheet {
    fn put(&mut self, cells: String) { self.body += &format!("<row r=\"{}\">{cells}</row>\n", self.at); self.at += 1; }
    fn cell(&self, column: char) -> String { format!("{column}{}", self.at) }
    fn info(&mut self, name: &str, s: &str) { self.put(text(&self.cell('A'), name, 0) + &text(&self.cell('B'), s, 0)); }
    fn title(&mut self, s: &str) { self.put(text(&self.cell('A'), s, 1)); }
}
fn sheet(w: &mut dyn Write, columns: &str, body: &str) -> Result<()> { Ok(write!(w, "<worksheet xmlns=\"{MAIN}\"><cols>{columns}</cols><sheetData>{body}</sheetData></worksheet>")?) }

/// Samples from `first` on, at most MOST_ROWS, with a summary.
pub fn save(file: &Path, r: &PowerResult, first: usize, count: usize, progress: &dyn Fn(f64)) -> Result<()> {
    if count > MOST_ROWS { return Err(Error::Other("too many rows".into())); }
    workbook(file, |zip| {
        let (v, i) = (r.voltage.as_ref().map(|s| &s.wave), r.current.as_ref().map(|s| &s.wave));
        let both = v.is_some() && i.is_some();
        let (cv, ci, cp) = ("B", if v.is_none() { "B" } else { "C" }, "D");
        // Rows of the whole periods the program calculated with; row 1 holds the captions.
        let inside = r.first >= first && r.first + r.count <= first + count;
        let from = r.first.wrapping_sub(first);
        let to = from.wrapping_add(r.count).wrapping_sub(1);
        let (mut sv, mut si, mut vv, mut ii, mut vi) = (0.0, 0.0, 0.0, 0.0, 0.0);
        let data = t("Ölçümler");
        part(zip, "xl/worksheets/sheet2.xml", |w| {
            write!(w, "<worksheet xmlns=\"{MAIN}\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols><col min=\"1\" max=\"4\" width=\"18\" customWidth=\"1\"/></cols><sheetData><row r=\"1\">{}", text("A1", &format!("{} (s)", t("Zaman")), 1))?;
            if let Some(v) = v { write!(w, "{}", text(&format!("{cv}1"), &format!("{} CH{} (V)", t("Gerilim"), v.channel), 1))?; }
            if let Some(i) = i { write!(w, "{}", text(&format!("{ci}1"), &format!("{} CH{} (A)", t("Akım"), i.channel), 1))?; }
            if both { write!(w, "{}", text(&format!("{cp}1"), &format!("{} (W)", t("Güç")), 1))?; }
            writeln!(w, "</row>")?;
            for n in 0..count {
                let (k, row) = (first + n, n + 2);
                let (a, b) = (v.map_or(0.0, |v| v.at(k)), i.map_or(0.0, |i| i.at(k)));
                if inside && n >= from && n <= to { sv += a; si += b; vv += a * a; ii += b * b; vi += a * b; }
                write!(w, "<row r=\"{row}\"><c r=\"A{row}\"><v>{}</v></c>", general(k as f64 * r.interval, 10))?;
                if v.is_some() { write!(w, "<c r=\"{cv}{row}\"><v>{}</v></c>", general(a, 8))?; }
                if i.is_some() { write!(w, "<c r=\"{ci}{row}\"><v>{}</v></c>", general(b, 8))?; }
                if both { write!(w, "<c r=\"{cp}{row}\"><v>{}</v></c>", general(a * b, 8))?; }
                writeln!(w, "</row>")?;
                if n % 20000 == 0 { progress(n as f64 / count as f64); }
            }
            Ok(write!(w, "</sheetData></worksheet>")?)
        })?;
        let mut s = Sheet { at: 1, body: String::new() };
        s.title(t("Güç Kalitesi"));
        if r.demo { s.title(t("DEMO: gerçek ölçüm değildir")); }
        s.info(t("Tarih"), &r.taken.format("%d.%m.%Y %H:%M:%S").to_string());
        s.info(t("Cihaz"), &r.device);
        s.info("Time/Div", &units::format(r.time_div(), "s"));
        s.info(t("Örnekleme"), &units::format(1.0 / r.interval, "Sa/s"));
        s.info(t("Mod"), &r.mode);
        for w in warnings(r, true) { s.info(t("Not"), &w); }
        s.put(text(&s.cell('A'), t("Satır"), 0) + &value(&s.cell('B'), count as f64, 0));
        s.at += 1;
        s.put(text(&s.cell('A'), t("Büyüklük"), 1) + &text(&s.cell('B'), t("Program"), 1) + &text(&s.cell('C'), t("Excel Formülü"), 1) + &text(&s.cell('D'), t("Birim"), 1));
        let size = r.count as f64;
        let (rms_v, rms_i, p) = ((vv / size).sqrt(), (ii / size).sqrt(), vi / size);
        let apparent = rms_v * rms_i;
        let range = |c: &str| format!("'{data}'!{c}{}:{c}{}", from.wrapping_add(2), to.wrapping_add(2));
        let rms = |c: &str| format!("SQRT(SUMSQ({0})/COUNT({0}))", range(c));
        let mut line = |name: &str, x: f64, unit: &str, f: Option<(String, f64)>| -> String {
            let at = s.cell('C');
            let c = f.filter(|f| inside && !f.1.is_nan()).map_or(String::new(), |f| formula(&at, &f.0, f.1));
            s.put(text(&s.cell('A'), name, 0) + &value(&s.cell('B'), x, 2) + &c + &text(&s.cell('D'), unit, 0));
            at
        };
        let (mut at_v, mut at_i) = (String::new(), String::new());
        if let Some(x) = &r.voltage { at_v = line("V RMS", x.rms, "V", Some((rms(cv), rms_v))); }
        if let Some(x) = &r.current { at_i = line("I RMS", x.rms, "A", Some((rms(ci), rms_i))); }
        if both {
            let negative = r.phi < -0.5;
            let at_p = line("P", r.p, "W", Some((format!("AVERAGE({})", range(cp)), p)));
            let at_s = line("S", r.s, "VA", Some((format!("{at_v}*{at_i}"), apparent)));
            line("Q", r.q, "var", (!r.q.is_nan()).then(|| (format!("{}SQRT(MAX(0,{at_s}^2-{at_p}^2))", if negative { "-" } else { "" }), if negative { -1.0 } else { 1.0 } * (apparent * apparent - p * p).max(0.0).sqrt())));
            line("PF", r.pf, "", Some((format!("{at_p}/{at_s}"), if apparent > 0.0 { p / apparent } else { f64::NAN })));
            line("Cos φ", r.cos_phi(), "", None);
            line("φ", r.phi, "°", None);
        }
        line(t("Frekans"), r.frequency, "Hz", None);
        for (x, c, unit, sum) in [(&r.voltage, cv, "V", sv), (&r.current, ci, "A", si)] {
            let Some(x) = x else { continue };
            let head = format!("CH{}  ", x.wave.channel);
            line(&format!("{head}{}", t("Ortalama (DC)")), x.mean, unit, Some((format!("AVERAGE({})", range(c)), sum / size)));
            line(&format!("{head}{}", t("Tepe +")), x.max, unit, None);
            line(&format!("{head}{}", t("Tepe −")), x.min, unit, None);
            line(&format!("{head}{}", t("Tepe Faktörü")), x.crest(), "", None);
            line(&format!("{head}THD"), if x.alternating { x.thd } else { f64::NAN }, "%", None);
            line(&format!("{head}{}", t("Temel (RMS)")), if x.alternating { x.fundamental() } else { f64::NAN }, unit, None);
        }
        if inside { s.at += 1; let at = s.cell('A'); s.put(text(&at, t("Formüller, programın kullandığı tam periyotların satırlarını kullanır."), 0)); }
        part(zip, "xl/worksheets/sheet1.xml", |w| sheet(w, "<col min=\"1\" max=\"1\" width=\"26\" customWidth=\"1\"/><col min=\"2\" max=\"3\" width=\"20\" customWidth=\"1\"/><col min=\"4\" max=\"4\" width=\"10\" customWidth=\"1\"/>", &s.body))?;
        frame(zip, &[t("Özet"), data])
    })
}

/// Any number of samples as text. Decimal sign and separator are the ones Excel expects for the language.
pub fn save_text(file: &Path, r: &PowerResult, first: usize, count: usize, progress: &dyn Fn(f64)) -> Result<()> {
    finish(file, |f| {
        let mut w = BufWriter::with_capacity(1 << 20, f);
        let (v, i) = (r.voltage.as_ref().map(|s| &s.wave), r.current.as_ref().map(|s| &s.wave));
        let split = if decimal() == ',' { ';' } else { ',' };
        let mark = if r.demo { "DEMO " } else { "" };
        let n = |x: f64, digits: usize| { let s = general(x, digits); if english() { s } else { s.replace('.', ",") } };
        write!(w, "\u{feff}")?;
        let notes = warnings(r, true);
        if !notes.is_empty() { write!(w, "\"{}: {}\"\r\n", t("Not"), notes.join("  ·  "))?; }
        write!(w, "{mark}{} (s)", t("Zaman"))?;
        if let Some(v) = v { write!(w, "{split}{mark}{} CH{} (V)", t("Gerilim"), v.channel)?; }
        if let Some(i) = i { write!(w, "{split}{mark}{} CH{} (A)", t("Akım"), i.channel)?; }
        if v.is_some() && i.is_some() { write!(w, "{split}{mark}{} (W)", t("Güç"))?; }
        write!(w, "\r\n")?;
        for k in first..first + count {
            write!(w, "{}", n(k as f64 * r.interval, 10))?;
            if let Some(v) = v { write!(w, "{split}{}", n(v.at(k), 8))?; }
            if let Some(i) = i { write!(w, "{split}{}", n(i.at(k), 8))?; }
            if let (Some(v), Some(i)) = (v, i) { write!(w, "{split}{}", n(v.at(k) * i.at(k), 8))?; }
            write!(w, "\r\n")?;
            if (k - first) % 100_000 == 0 { progress((k - first) as f64 / count as f64); }
        }
        Ok(w.flush()?)
    })
}

/// Table of all harmonics with the limits.
pub fn save_harmonics(file: &Path, d: &HarmonicData, heading: &str, verdict: &str, notes: &str) -> Result<()> {
    workbook(file, |zip| {
        let (r, s) = (&d.result, d.signal());
        let mut x = Sheet { at: 1, body: String::new() };
        x.title(&format!("{}   {heading}", t("Harmonikler")));
        if r.demo { x.title(t("DEMO: gerçek ölçüm değildir")); }
        x.info(t("Tarih"), &r.taken.format("%d.%m.%Y %H:%M:%S").to_string());
        x.info(t("Cihaz"), &r.device);
        x.info(t("Mod"), &r.mode);
        let mut number = |name: &str, v: f64, unit: &str| x.put(text(&x.cell('A'), name, 0) + &value(&x.cell('B'), v, 2) + &text(&x.cell('C'), unit, 0));
        number(t("Frekans"), r.frequency, "Hz");
        number("RMS", s.rms, d.unit());
        number(&format!("THD (2-{THD_ORDERS})"), s.thd, "%");
        if !r.p.is_nan() { number("P", r.p, "W"); }
        x.info(t("Sonuç"), verdict);
        if !notes.is_empty() { x.info(t("Not"), notes); }
        x.at += 1;
        let heads = [t("Sıra").to_string(), format!("{} (Hz)", t("Frekans")), format!("RMS ({})", d.unit()), "%".into(), format!("{} (°)", t("Açı")), format!("{} ({})", t("Sınır"), d.unit()), format!("{} (%)", t("Sınır")), t("Sonuç").into()];
        x.put(heads.iter().zip('A'..).map(|(h, c)| text(&x.cell(c), h, 1)).collect());
        for (k, &rms) in s.harmonics.iter().enumerate() {
            let (n, limit) = ((k + 1) as f64, d.check.limits[k]);
            let numbers = [n, n * r.frequency, rms, rms / s.fundamental() * 100.0, angle(r, s, k + 1), limit, limit / s.fundamental() * 100.0];
            let mut cells: String = numbers.iter().zip('A'..).map(|(&v, c)| value(&x.cell(c), v, if c == 'A' { 0 } else { 2 })).collect();
            match d.check.states[k] { LimitState::None => {} state => cells += &text(&x.cell('H'), t(match state { LimitState::Fail => "KALDI", LimitState::Ignored => "Dikkate Alınmaz", _ => "GEÇTİ" }), 0) }
            x.put(cells);
        }
        part(zip, "xl/worksheets/sheet1.xml", |w| sheet(w, "<col min=\"1\" max=\"8\" width=\"17\" customWidth=\"1\"/>", &x.body))?;
        frame(zip, &[t("Harmonikler")])
    })
}

/// A small workbook of one sheet.
pub fn save_table(file: &Path, name: &str, rows: impl Iterator<Item = Row>) -> Result<()> {
    workbook(file, |zip| {
        part(zip, "xl/worksheets/sheet1.xml", |w| {
            write!(w, "<worksheet xmlns=\"{MAIN}\"><cols><col min=\"1\" max=\"1\" width=\"30\" customWidth=\"1\"/><col min=\"2\" max=\"10\" width=\"17\" customWidth=\"1\"/></cols><sheetData>")?;
            for (n, row) in rows.enumerate() {
                let line: String = row.cells.iter().zip('A'..).map(|(c, column)| { let at = format!("{column}{}", n + 1); match c { Cell::Number(v) => value(&at, *v, 2), Cell::Text(s) => text(&at, s, row.head as usize), Cell::Empty => String::new() } }).collect();
                writeln!(w, "<row r=\"{}\">{line}</row>", n + 1)?;
            }
            Ok(write!(w, "</sheetData></worksheet>")?)
        })?;
        frame(zip, &[name])
    })
}

// Everything around the sheets, which are named sheet1.xml and so on.
fn frame(zip: &mut Zip, names: &[&str]) -> Result<()> {
    let kind = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
    let (mut sheets, mut links, mut types) = (String::new(), String::new(), String::new());
    for (k, name) in names.iter().enumerate() {
        let n = k + 1;
        sheets += &format!("<sheet name=\"{}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>", escape(name));
        links += &format!("<Relationship Id=\"rId{n}\" Type=\"{OFFICE}/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>");
        types += &format!("<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"{kind}worksheet+xml\"/>");
    }
    let mut put = |name: &str, body: String| part(zip, name, |w| Ok(w.write_all(body.as_bytes())?));
    put("xl/styles.xml", format!("<styleSheet xmlns=\"{MAIN}\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.000000\"/></numFmts><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"3\"><xf xfId=\"0\"/><xf xfId=\"0\" fontId=\"1\" applyFont=\"1\"/><xf xfId=\"0\" numFmtId=\"164\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>"))?;
    put("xl/workbook.xml", format!("<workbook xmlns=\"{MAIN}\" xmlns:r=\"{OFFICE}\"><sheets>{sheets}</sheets><calcPr fullCalcOnLoad=\"1\"/></workbook>"))?;
    put("xl/_rels/workbook.xml.rels", format!("<Relationships xmlns=\"{PACKAGE}relationships\">{links}<Relationship Id=\"rId{}\" Type=\"{OFFICE}/styles\" Target=\"styles.xml\"/></Relationships>", names.len() + 1))?;
    put("_rels/.rels", format!("<Relationships xmlns=\"{PACKAGE}relationships\"><Relationship Id=\"rId1\" Type=\"{OFFICE}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>"))?;
    put("[Content_Types].xml", format!("<Types xmlns=\"{PACKAGE}content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"{kind}sheet.main+xml\"/>{types}<Override PartName=\"/xl/styles.xml\" ContentType=\"{kind}styles+xml\"/></Types>"))
}
