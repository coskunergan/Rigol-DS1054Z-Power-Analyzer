//! Draws without a window: for the pictures that are saved, and for the tests of the interface.

use egui::epaint::{ImageDelta, Primitive};
use egui::{Color32, ColorImage, Context, ImageData, Rect, TextureId};
use rayon::prelude::*;
use std::collections::HashMap;
use std::path::Path;

#[derive(Default)]
pub struct Raster { textures: HashMap<TextureId, ColorImage> }
impl Raster {
    fn take(&mut self, id: TextureId, d: &ImageDelta) {
        let ImageData::Color(new) = &d.image;
        match d.pos {
            None => { self.textures.insert(id, (**new).clone()); }
            Some([x, y]) => if let Some(old) = self.textures.get_mut(&id) {
                let (w, h) = (new.width(), new.height());
                let size = old.resolution();
                let mut pixels = old.pixels().to_vec();
                for r in 0..h { let to = (y + r) * size[0] + x; pixels[to..to + w].copy_from_slice(&new.pixels()[r * w..(r + 1) * w]); }
                *old = ColorImage::new(size, pixels);
            }
        }
    }
    /// Turns the shapes of one run into a picture of w × h pixels.
    pub fn paint(&mut self, ctx: &Context, mut out: egui::FullOutput, w: usize, h: usize, ground: Color32) -> ColorImage {
        let delta = std::mem::take(&mut out.textures_delta);
        for (id, all) in &delta.set { for d in all { self.take(*id, d); } }
        let mut delta = delta;
        let gone: Vec<TextureId> = delta.free.iter().copied().collect();
        delta.clear();
        let scale = out.pixels_per_point;
        let mut to = vec![ground; w * h];
        const BAND: usize = 32;
        let parts = ctx.tessellate(std::mem::take(&mut out.shapes), scale);
        // Every thread has some rows of the picture for itself.
        to.par_chunks_mut(w.max(1) * BAND).enumerate().for_each(|(band, to)| { let (top, bottom) = (band * BAND, band * BAND + to.len() / w.max(1)); for part in &parts {
            let Primitive::Mesh(mesh) = &part.primitive else { continue };
            let Some(texture) = self.textures.get(&mesh.texture_id) else { continue };
            let clip = Rect::from_min_max((part.clip_rect.min.to_vec2() * scale).to_pos2(), (part.clip_rect.max.to_vec2() * scale).to_pos2());
            let (cx0, cy0) = (clip.left().round().max(0.0) as i64, (clip.top().round() as i64).max(top as i64));
            let (cx1, cy1) = ((clip.right().round() as i64).min(w as i64), (clip.bottom().round() as i64).min(bottom as i64));
            let (tw, th) = (texture.width() as f32, texture.height() as f32);
            for three in mesh.indices.chunks_exact(3) {
                let v = [0, 1, 2].map(|k| mesh.vertices[three[k] as usize]);
                let q = v.map(|v| (v.pos.x * scale, v.pos.y * scale));
                let area = (q[1].0 - q[0].0) * (q[2].1 - q[0].1) - (q[2].0 - q[0].0) * (q[1].1 - q[0].1);
                if area.abs() < 1e-9 { continue; }
                let low = |f: fn(&(f32, f32)) -> f32| q.iter().map(f).fold(f32::MAX, f32::min);
                let high = |f: fn(&(f32, f32)) -> f32| q.iter().map(f).fold(f32::MIN, f32::max);
                let (x0, x1) = ((low(|p| p.0).floor() as i64).max(cx0), (high(|p| p.0).ceil() as i64).min(cx1));
                let (y0, y1) = ((low(|p| p.1).floor() as i64).max(cy0), (high(|p| p.1).ceil() as i64).min(cy1));
                let colour = v.map(|v| v.color.to_array().map(|c| c as f32));
                let flat = v[0].uv == v[1].uv && v[1].uv == v[2].uv;
                // An edge that two triangles share must be painted by one of them only.
                let edge = |k: usize| { let (a, b) = (q[(k + 1) % 3], q[(k + 2) % 3]); let (dx, dy) = if area > 0.0 { (b.0 - a.0, b.1 - a.1) } else { (a.0 - b.0, a.1 - b.1) }; dy < 0.0 || dy == 0.0 && dx > 0.0 };
                let owns = [edge(0), edge(1), edge(2)];
                for y in y0..y1 {
                    for x in x0..x1 {
                        let (px, py) = (x as f32 + 0.5, y as f32 + 0.5);
                        let part = |k: usize| { let (a, b) = (q[(k + 1) % 3], q[(k + 2) % 3]); ((b.0 - a.0) * (py - a.1) - (b.1 - a.1) * (px - a.0)) / area };
                        let m = [part(0), part(1), part(2)];
                        if m.iter().zip(owns).any(|(&m, own)| m < 0.0 || m == 0.0 && !own) { continue; }
                        let mut c: [f32; 4] = std::array::from_fn(|n| (0..3).map(|k| colour[k][n] * m[k]).sum());
                        let (u, t) = if flat { (v[0].uv.x, v[0].uv.y) } else { ((0..3).map(|k| v[k].uv.x * m[k]).sum(), (0..3).map(|k| v[k].uv.y * m[k]).sum()) };
                        let s = sample(texture, u * tw - 0.5, t * th - 0.5);
                        for n in 0..4 { c[n] *= s[n] / 255.0; }
                        let old = &mut to[(y as usize - top) * w + x as usize];
                        let o = old.to_array();
                        let n: [u8; 4] = std::array::from_fn(|k| (c[k] + o[k] as f32 * (1.0 - c[3] / 255.0)).round().clamp(0.0, 255.0) as u8);
                        *old = Color32::from_rgba_premultiplied(n[0], n[1], n[2], n[3]);
                    }
                }
            }
        } });
        for id in gone { self.textures.remove(&id); }
        ColorImage::new([w, h], to)
    }
}
fn sample(t: &ColorImage, x: f32, y: f32) -> [f32; 4] {
    let (w, h) = (t.width() as i64, t.height() as i64);
    let (fx, fy) = (x - x.floor(), y - y.floor());
    let at = |dx: i64, dy: i64| t.pixels()[((y.floor() as i64 + dy).clamp(0, h - 1) * w + (x.floor() as i64 + dx).clamp(0, w - 1)) as usize].to_array();
    if fx < 1e-4 && fy < 1e-4 { return at(0, 0).map(|c| c as f32); }
    let (a, b, c, d) = (at(0, 0), at(1, 0), at(0, 1), at(1, 1));
    std::array::from_fn(|k| (a[k] as f32 * (1.0 - fx) + b[k] as f32 * fx) * (1.0 - fy) + (c[k] as f32 * (1.0 - fx) + d[k] as f32 * fx) * fy)
}

/// A picture of its own, in twice the resolution so that text in it stays sharp.
pub fn picture(w: f32, h: f32, draw: impl Fn(&egui::Painter)) -> ColorImage {
    let scale = 2.0;
    let ctx = Context::default();
    super::theme::install(&ctx);
    let mut raster = Raster::default();
    let place = Rect::from_min_size(egui::Pos2::ZERO, egui::vec2(w, h));
    let run = || {
        let mut input = egui::RawInput { screen_rect: Some(place), ..Default::default() };
        input.viewports.entry(egui::ViewportId::ROOT).or_default().native_pixels_per_point = Some(scale);
        ctx.run_ui(input, |ui| { let p = ui.ctx().layer_painter(egui::LayerId::background()).with_clip_rect(place); draw(&p); })
    };
    // The fonts are ready from the second run on.
    let first = run();
    raster.paint(&ctx, first, 1, 1, Color32::TRANSPARENT);
    let second = run();
    raster.paint(&ctx, second, (w * scale) as usize, (h * scale) as usize, crate::palette::panel())
}
pub fn png(image: &ColorImage) -> crate::wave::Result<Vec<u8>> {
    let mut out = Vec::new();
    let mut e = png::Encoder::new(&mut out, image.width() as u32, image.height() as u32);
    e.set_color(png::ColorType::Rgb);
    e.set_depth(png::BitDepth::Eight);
    let bytes: Vec<u8> = image.pixels().iter().flat_map(|c| [c.r(), c.g(), c.b()]).collect();
    let failed = |e: png::EncodingError| crate::wave::Error::Other(e.to_string());
    e.write_header().and_then(|mut w| w.write_image_data(&bytes)).map_err(failed)?;
    Ok(out)
}
pub fn save(image: &ColorImage, file: &Path) -> crate::wave::Result<()> {
    let bytes = png(image)?;
    crate::file::finish(file, |f| Ok(std::io::Write::write_all(f, &bytes)?))
}
