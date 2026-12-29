//! A small PDF writer: lines, areas and text on A4 pages, measured in points from the top left corner. Only the used
//! letters of the font are embedded.

use crate::file::finish;
use crate::i18n::plain;
use crate::wave::Result;
use egui::{pos2, Color32, Pos2, Rect};
use flate2::{write::ZlibEncoder, Compression};
use std::collections::BTreeMap;
use std::f32::consts::TAU;
use std::io::Write;
use std::path::Path;
use ttf_parser::{GlyphId, Tag};

pub const WIDTH: f32 = 595.0;
pub const HEIGHT: f32 = 842.0;
pub static REGULAR: &[u8] = include_bytes!("../assets/LiberationSans-Regular.ttf");
pub static BOLD: &[u8] = include_bytes!("../assets/LiberationSans-Bold.ttf");

struct Face { name: &'static str, type_: ttf_parser::Face<'static>, used: BTreeMap<u16, char> }
impl Face {
    fn new(name: &'static str, data: &'static [u8]) -> Face { Face { name, type_: ttf_parser::Face::parse(data, 0).expect("font"), used: BTreeMap::new() } }
    fn glyph(&mut self, c: char) -> u16 {
        let (g, c) = match self.type_.glyph_index(c) { Some(g) => (g, c), None => (self.type_.glyph_index('?').unwrap_or(GlyphId(0)), '?') };
        self.used.insert(g.0, c);
        g.0
    }
    /// In thousandths of the font size.
    fn advance(&self, g: u16) -> f64 { self.type_.glyph_hor_advance(GlyphId(g)).unwrap_or(0) as f64 * 1000.0 / self.type_.units_per_em() as f64 }
}
#[derive(Clone, Copy, PartialEq)]
pub enum Side { Left, Middle, Right }

pub struct Pdf { faces: [Face; 2], pages: Vec<String>, page: usize }
fn n(x: f32) -> String { plain(x as f64, 2) }
fn paint(c: Color32, operation: &str) -> String { let p = |v: u8| plain(v as f64 / 255.0, 3); format!("{} {} {} {operation} ", p(c.r()), p(c.g()), p(c.b())) }
fn point(p: Pos2) -> String { format!("{} {} ", n(p.x), n(HEIGHT - p.y)) }
fn path(points: &[Pos2]) -> String { let mut s = format!("{}m ", point(points[0])); for &p in &points[1..] { s += &point(p); s += "l "; } s }
fn place(r: Rect) -> String { format!("{} {} {} {} re", n(r.left()), n(HEIGHT - r.bottom()), n(r.width()), n(r.height())) }

impl Default for Pdf { fn default() -> Self { Self::new() } }
impl Pdf {
    pub fn new() -> Pdf { Pdf { faces: [Face::new("F1", REGULAR), Face::new("F2", BOLD)], pages: vec![], page: 0 } }
    pub fn new_page(&mut self) { self.page = self.pages.len(); self.pages.push("1 j 1 J\n".into()); }
    pub fn count(&self) -> usize { self.pages.len() }
    /// Goes back to an earlier page, for example for the page numbers.
    pub fn select(&mut self, index: usize) { self.page = index; }
    fn put(&mut self, s: String) { let p = &mut self.pages[self.page]; p.push_str(&s); p.push('\n'); }

    pub fn lines(&mut self, points: &[Pos2], c: Color32, width: f32, dashed: bool) {
        if points.len() > 1 { self.put(format!("{}{} w {}{}S{}", paint(c, "RG"), n(width), if dashed { "[3 3] 0 d " } else { "" }, path(points), if dashed { " [] 0 d" } else { "" })); }
    }
    pub fn line(&mut self, x1: f32, y1: f32, x2: f32, y2: f32, c: Color32, width: f32) { self.lines(&[pos2(x1, y1), pos2(x2, y2)], c, width, false); }
    pub fn area(&mut self, points: &[Pos2], c: Color32) { self.put(format!("{}{}f", paint(c, "rg"), path(points))); }
    pub fn fill(&mut self, r: Rect, c: Color32) { self.put(format!("{}{} f", paint(c, "rg"), place(r))); }
    pub fn circle(&mut self, c: Pos2, radius: f32, color: Color32, width: f32) { let p: Vec<Pos2> = (0..=72).map(|k| { let a = k as f32 * TAU / 72.0; pos2(c.x + radius * a.cos(), c.y + radius * a.sin()) }).collect(); self.lines(&p, color, width, false); }
    pub fn clip(&mut self, r: Rect) { self.put(format!("q {} W n", place(r))); }
    pub fn end_clip(&mut self) { self.put("Q".into()); }

    pub fn measure(&mut self, text: &str, size: f32, bold: bool) -> f32 { let f = &mut self.faces[bold as usize]; text.chars().map(|c| { let g = f.glyph(c); f.advance(g) }).sum::<f64>() as f32 * size / 1000.0 }
    /// One line of text; y is its upper edge.
    #[allow(clippy::too_many_arguments)]
    pub fn text(&mut self, text: &str, x: f32, y: f32, size: f32, c: Color32, bold: bool, side: Side) {
        if text.is_empty() { return; }
        let x = match side { Side::Left => x, Side::Middle => x - self.measure(text, size, bold) / 2.0, Side::Right => x - self.measure(text, size, bold) };
        let f = &mut self.faces[bold as usize];
        let glyphs: String = text.chars().map(|c| format!("{:04X}", f.glyph(c))).collect();
        let name = f.name;
        self.put(format!("BT {}/{name} {} Tf {} {} Td <{glyphs}> Tj ET", paint(c, "rg"), n(size), n(x), n(HEIGHT - y - size * 0.95)));
    }
    /// Breaks a text into lines that fit the width.
    pub fn wrap(&mut self, text: &str, width: f32, size: f32) -> Vec<String> {
        let (mut lines, mut line) = (Vec::new(), String::new());
        for word in text.split(' ') {
            let longer = if line.is_empty() { word.to_string() } else { format!("{line} {word}") };
            if !line.is_empty() && self.measure(&longer, size, false) > width { lines.push(std::mem::replace(&mut line, word.into())); } else { line = longer; }
        }
        lines.push(line);
        lines
    }

    pub fn save(&mut self, file: &Path, title: &str) -> Result<()> {
        let mut o = Objects(vec![]);
        let (catalog, tree, info) = (o.reserve(), o.reserve(), o.reserve());
        let mut fonts = String::new();
        for f in &self.faces {
            if f.used.is_empty() { continue; }
            let data = subset(&f.type_, f.used.keys().copied());
            let file = o.stream(&data, &format!("/Length1 {}", data.len()));
            let name = if f.name == "F2" { "RPAAAB+ReportBold" } else { "RPAAAA+Report" };
            let k = 1000.0 / f.type_.units_per_em() as f64;
            let size = |v: i16| plain(v as f64 * k, 2);
            let descriptor = o.add(format!("<</Type/FontDescriptor/FontName/{name}/Flags 32/FontBBox[-600 -400 2000 1200]/ItalicAngle 0/Ascent {}/Descent {}/CapHeight {}/StemV 80/FontFile2 {file} 0 R>>", size(f.type_.ascender()), size(f.type_.descender()), size(f.type_.capital_height().unwrap_or(1409))));
            let widths: String = f.used.keys().map(|&g| format!("{g}[{}]", plain(f.advance(g), 2))).collect();
            let letters = o.add(format!("<</Type/Font/Subtype/CIDFontType2/BaseFont/{name}/CIDSystemInfo<</Registry(Adobe)/Ordering(Identity)/Supplement 0>>/FontDescriptor {descriptor} 0 R/CIDToGIDMap/Identity/W[{widths}]>>"));
            let mut map = String::from("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Map def /CMapType 2 def 1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
            for (g, c) in &f.used { map += &format!("1 beginbfchar <{g:04X}> <{:04X}> endbfchar\n", *c as u32); }
            map += "endcmap end end";
            let unicode = o.stream(map.as_bytes(), "");
            let font = o.add(format!("<</Type/Font/Subtype/Type0/BaseFont/{name}/Encoding/Identity-H/DescendantFonts[{letters} 0 R]/ToUnicode {unicode} 0 R>>"));
            fonts += &format!("/{} {font} 0 R", f.name);
        }
        let mut sheets = String::new();
        for content in &self.pages {
            let body = o.stream(content.as_bytes(), "");
            let sheet = o.add(format!("<</Type/Page/Parent {tree} 0 R/MediaBox[0 0 {WIDTH} {HEIGHT}]/Resources<</Font<<{fonts}>>>>/Contents {body} 0 R>>"));
            sheets += &format!("{sheet} 0 R ");
        }
        o.0[catalog - 1] = format!("<</Type/Catalog/Pages {tree} 0 R>>").into_bytes();
        o.0[tree - 1] = format!("<</Type/Pages/Count {}/Kids[{}]>>", self.pages.len(), sheets.trim_end()).into_bytes();
        o.0[info - 1] = format!("<</Title<FEFF{}>/Producer(Rigol Power Analyzer)>>", title.encode_utf16().map(|u| format!("{u:04X}")).collect::<String>()).into_bytes();
        let mut out = b"%PDF-1.5\n%\xE2\xE3\xCF\xD3\n".to_vec();
        let mut table = format!("xref\n0 {}\n0000000000 65535 f \n", o.0.len() + 1);
        for (k, body) in o.0.iter().enumerate() { table += &format!("{:010} 00000 n \n", out.len()); out.extend(format!("{} 0 obj\n", k + 1).as_bytes()); out.extend(body); out.extend(b"\nendobj\n"); }
        let at = out.len();
        out.extend(format!("{table}trailer\n<</Size {}/Root {catalog} 0 R/Info {info} 0 R>>\nstartxref\n{at}\n%%EOF\n", o.0.len() + 1).as_bytes());
        finish(file, |f| Ok(f.write_all(&out)?))
    }
}
struct Objects(Vec<Vec<u8>>);
impl Objects {
    fn reserve(&mut self) -> usize { self.0.push(vec![]); self.0.len() }
    fn add(&mut self, s: String) -> usize { self.0.push(s.into_bytes()); self.0.len() }
    fn stream(&mut self, data: &[u8], extra: &str) -> usize {
        let mut z = ZlibEncoder::new(Vec::new(), Compression::best());
        z.write_all(data).expect("memory");
        let packed = z.finish().expect("memory");
        let mut o = format!("<</Filter/FlateDecode/Length {}{extra}>>stream\n", packed.len()).into_bytes();
        o.extend(packed);
        o.extend(b"\nendstream");
        self.0.push(o);
        self.0.len()
    }
}

/// The font with empty outlines for all letters that are not used; the numbers of the glyphs stay.
fn subset(face: &ttf_parser::Face, used: impl Iterator<Item = u16>) -> Vec<u8> {
    let raw = face.raw_face();
    let table = |tag: &[u8; 4]| raw.table(Tag::from_bytes(tag)).unwrap_or(&[]);
    let (loca, glyf, head) = (table(b"loca"), table(b"glyf"), table(b"head"));
    let short = head[51] == 0;
    let u16_at = |b: &[u8], i: usize| u16::from_be_bytes([b[i], b[i + 1]]);
    let place = |g: usize| if short { u16_at(loca, 2 * g) as usize * 2 } else { u32::from_be_bytes(loca[4 * g..4 * g + 4].try_into().unwrap()) as usize };
    let count = face.number_of_glyphs() as usize;
    let mut keep = vec![false; count];
    let mut todo: Vec<usize> = used.map(|g| g as usize).chain([0]).collect();
    while let Some(g) = todo.pop() {
        if g >= count || std::mem::replace(&mut keep[g], true) { continue; }
        let d = &glyf[place(g)..place(g + 1)];
        if d.len() < 10 || (d[0] as i8) >= 0 { continue; }
        // A letter made of others, for example with an accent.
        let mut at = 10;
        loop {
            let flags = u16_at(d, at);
            todo.push(u16_at(d, at + 2) as usize);
            at += 4 + if flags & 1 != 0 { 4 } else { 2 } + if flags & 8 != 0 { 2 } else if flags & 0x40 != 0 { 4 } else if flags & 0x80 != 0 { 8 } else { 0 };
            if flags & 0x20 == 0 { break; }
        }
    }
    let (mut new_glyf, mut new_loca) = (Vec::new(), Vec::new());
    for (g, &k) in keep.iter().enumerate() { new_loca.extend((new_glyf.len() as u32).to_be_bytes()); if k { new_glyf.extend(&glyf[place(g)..place(g + 1)]); while new_glyf.len() % 4 != 0 { new_glyf.push(0); } } }
    new_loca.extend((new_glyf.len() as u32).to_be_bytes());
    let mut new_head = head.to_vec();
    new_head[8..12].fill(0);
    new_head[51] = 1; // long offsets
    let tables: Vec<([u8; 4], Vec<u8>)> = [b"cvt ", b"fpgm", b"glyf", b"head", b"hhea", b"hmtx", b"loca", b"maxp", b"prep"].into_iter()
        .map(|t| (*t, match t { b"glyf" => std::mem::take(&mut new_glyf), b"loca" => std::mem::take(&mut new_loca), b"head" => std::mem::take(&mut new_head), t => table(t).to_vec() })).filter(|t| !t.1.is_empty()).collect();
    let sum = |b: &[u8]| b.chunks(4).fold(0u32, |a, c| { let mut w = [0; 4]; w[..c.len()].copy_from_slice(c); a.wrapping_add(u32::from_be_bytes(w)) });
    let k = tables.len();
    let power = k.ilog2();
    let mut out = vec![0, 1, 0, 0];
    for v in [k as u16, 16 << power, power as u16, (16 * k - (16 << power)) as u16] { out.extend(v.to_be_bytes()); }
    let mut at = 12 + 16 * k;
    let mut head_at = 0;
    for (tag, data) in &tables { if tag == b"head" { head_at = at; } out.extend(tag); for v in [sum(data), at as u32, data.len() as u32] { out.extend(v.to_be_bytes()); } at += data.len().next_multiple_of(4); }
    for (_, data) in &tables { out.extend(data); while out.len() % 4 != 0 { out.push(0); } }
    let total = 0xB1B0AFBAu32.wrapping_sub(sum(&out));
    out[head_at + 8..head_at + 12].copy_from_slice(&total.to_be_bytes());
    out
}
