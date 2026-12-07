// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: brush strokes and the bitmap they paint. A stroke is a run of
// points in the masks' units with a size, a feather and a flow; the
// bitmap is a fixed 2048 texels wide and sampled bilinearly, so a
// painted mask is the same at any output size.

use serde::{Deserialize, Serialize};

use crate::mask::smoothstep;

/// The bitmap's width, texels; its height follows the picture.
pub const WIDTH: usize = 2048;

/// What a stroke does to the mask under it.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum StrokeOp {
    /// Adds to the mask by its flow, feathered.
    #[default]
    Add,
    /// Takes from the mask by its flow, feathered.
    Subtract,
    /// Clears what the brush laid there, hard edged.
    Erase,
}

/// One stroke of the brush.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Stroke {
    pub op: StrokeOp,
    /// Points in units of the picture's width, as the mask's are.
    pub points: Vec<[f32; 2]>,
    /// The brush's radius, in units of the picture's width.
    pub radius: f32,
    /// How much of the radius fades, 0 to 1.
    pub feather: f32,
    /// How much the stroke lays down or takes away, 0 to 1.
    pub flow: f32,
    /// S49: one pressure per point, 0.05 to 1, the old painter's. Empty
    /// means no pressure, and the fast painter is the one used before
    /// the port.
    #[serde(default)]
    pub pressures: Vec<f32>,
    /// S49: the stroke's per-texel ceiling, 0 to 1. One is no cap, the
    /// value a stroke before the port had.
    #[serde(default = "one")]
    pub density: f32,
}

fn one() -> f32 {
    1.0
}

impl Default for Stroke {
    fn default() -> Self {
        Self {
            op: StrokeOp::Add,
            points: Vec::new(),
            radius: 0.05,
            feather: 0.5,
            flow: 1.0,
            pressures: Vec::new(),
            density: 1.0,
        }
    }
}

impl Stroke {
    /// Whether every number is finite.
    pub fn is_finite(&self) -> bool {
        self.points
            .iter()
            .all(|p| p.iter().all(|v| v.is_finite()))
            && self.radius.is_finite()
            && self.feather.is_finite()
            && self.flow.is_finite()
            && self.density.is_finite()
            && self.pressures.iter().all(|p| p.is_finite())
    }
}

/// The strokes painted: a texel is the finished strokes composited,
/// 0 to 255. `data` is the paint; `cut` is what subtract strokes took
/// away, empty until one lands. Covers u in 0 to 1 and v in 0 to
/// `aspect`, as the vendored raster does.
#[derive(Clone)]
pub struct Bitmap {
    pub width: usize,
    pub height: usize,
    pub aspect: f32,
    pub data: Vec<u8>,
    pub cut: Vec<u8>,
}

impl Bitmap {
    /// The strokes painted from nothing, at a picture `aspect`
    /// (height over width) tall.
    pub fn of(strokes: &[Stroke], aspect: f32) -> Self {
        let width = WIDTH;
        let height = ((width as f32 * aspect).round() as usize).max(1);
        let mut out = Self {
            width,
            height,
            aspect,
            data: vec![0; width * height],
            cut: Vec::new(),
        };
        for stroke in strokes {
            out.paint(stroke);
        }
        out
    }

    fn paint(&mut self, stroke: &Stroke) {
        if stroke.points.is_empty() {
            return;
        }
        if stroke.op == StrokeOp::Subtract && self.cut.is_empty() {
            self.cut = vec![0; self.data.len()];
        }
        let (w, h, aspect) = (self.width as f32, self.height as f32, self.aspect);
        let radius = (stroke.radius.max(1e-4) * w).max(0.5);
        // S49: a pressure list or a density below one selects the old
        // dab painter; subtract strokes keep the fast compositing.
        let slow = !stroke.pressures.is_empty() || stroke.density < 0.999;
        if slow && stroke.op != StrokeOp::Subtract {
            self.paint_dabs(stroke, w, aspect);
            return;
        }
        let spacing = (radius / 6.0).max(0.5);
        let px = |p: [f32; 2]| (p[0] * w, p[1] / aspect * h);
        let p = &stroke.points;
        // The stroke stamps over the finished strokes, frozen: discs
        // within one stroke take the most coverage, not compounding
        // ones over the others, as the vendored raster's `base` does.
        let base = self.data.clone();
        let cut_base = self.cut.clone();
        let mut cover = vec![0u8; self.data.len()];
        self.stamp_point(px(p[0]), radius, stroke, &base, &cut_base, &mut cover);
        let mut carry = spacing;
        for j in 1..p.len() {
            let (a, b) = (px(p[j - 1]), px(p[j]));
            let (dx, dy) = (b.0 - a.0, b.1 - a.1);
            let len = (dx * dx + dy * dy).sqrt();
            let mut t = carry;
            while t <= len {
                self.stamp_point(
                    (a.0 + dx * t / len, a.1 + dy * t / len),
                    radius,
                    stroke,
                    &base,
                    &cut_base,
                    &mut cover,
                );
                t += spacing;
            }
            carry = t - len;
        }
    }

    /// S49: the old dab painter: points densified at a quarter radius,
    /// each dab's radius `0.1 + 0.9 × pressure` of the stroke's (the
    /// feather band scaling with it), flow `flow × pressure`, and the
    /// stroke's coverage `min(density, prev + a df (1 - prev))` per
    /// texel, capped at the density. An add takes the most of the plane
    /// and the stroke's coverage; an erase keeps `plane (1 - coverage)`.
    fn paint_dabs(&mut self, stroke: &Stroke, w: f32, aspect: f32) {
        let r = (stroke.radius.max(1e-4) * w).max(0.5);
        let feather = stroke.feather.clamp(0.0, 1.0);
        let hard = r * (1.0 - feather);
        let flow = stroke.flow.clamp(0.01, 1.0);
        let density = stroke.density.clamp(0.01, 1.0);
        let has_pressure = stroke.pressures.len() == stroke.points.len();
        let pressure = |i: usize| {
            if has_pressure {
                stroke.pressures[i].clamp(0.05, 1.0)
            } else {
                1.0
            }
        };
        let at = |p: [f32; 2]| (p[0] * w, p[1] / aspect * self.height as f32);
        // The old spacing is a quarter radius, with the old
        // 0.0015-of-width floor in this fixed-width raster.
        let floor = 0.0015 * w;
        let dab_step = (r * 0.25).max(floor);
        let mut cover = vec![0.0f32; self.data.len()];
        {
            let (width, height) = (self.width, self.height);
            let mut add_dab = |cx: f32, cy: f32, pressure: f32| {
                let dr = (r * (0.1 + 0.9 * pressure)).max(floor);
                let dh = hard * (dr / r);
                let df = flow * pressure;
                let x0 = ((cx - dr).floor() as i64 - 1).clamp(0, width as i64 - 1) as usize;
                let y0 = ((cy - dr).floor() as i64 - 1).clamp(0, height as i64 - 1) as usize;
                let x1 = ((cx + dr).ceil() as i64 + 1).clamp(0, width as i64 - 1) as usize;
                let y1 = ((cy + dr).ceil() as i64 + 1).clamp(0, height as i64 - 1) as usize;
                for y in y0..=y1 {
                    let dy = y as f32 + 0.5 - cy;
                    for x in x0..=x1 {
                        let dx = x as f32 + 0.5 - cx;
                        let dist = (dx * dx + dy * dy).sqrt();
                        if dist > dr {
                            continue;
                        }
                        let a = if dist <= dh {
                            1.0
                        } else {
                            1.0 - smoothstep(dh, dr, dist)
                        };
                        let i = y * width + x;
                        let prev = cover[i];
                        let next = (prev + a * df * (1.0 - prev)).min(density);
                        if next > prev {
                            cover[i] = next;
                        }
                    }
                }
            };
            let p = &stroke.points;
            let (x, y) = at(p[0]);
            add_dab(x, y, pressure(0));
            let mut carry = dab_step;
            for j in 1..p.len() {
                let (ax, ay) = at(p[j - 1]);
                let (bx, by) = at(p[j]);
                let (dx, dy) = (bx - ax, by - ay);
                let len = (dx * dx + dy * dy).sqrt();
                let mut t = carry;
                while t <= len {
                    let k = t / len;
                    add_dab(
                        ax + dx * k,
                        ay + dy * k,
                        pressure(j - 1) + (pressure(j) - pressure(j - 1)) * k,
                    );
                    t += dab_step;
                }
                carry = t - len;
            }
        }

        let cut_on = !self.cut.is_empty();
        for i in 0..cover.len() {
            let a = cover[i];
            if a <= 0.0 {
                continue;
            }
            let b = self.data[i] as f32 / 255.0;
            let shown = match stroke.op {
                StrokeOp::Add => b.max(a),
                StrokeOp::Subtract | StrokeOp::Erase => b * (1.0 - a),
            };
            self.data[i] = (shown.clamp(0.0, 1.0) * 255.0).round() as u8;
            if cut_on {
                let was = self.cut[i] as f32 / 255.0;
                self.cut[i] = ((was * (1.0 - a)).clamp(0.0, 1.0) * 255.0).round() as u8;
            }
        }
    }

    /// One disc of the brush at `c` (texels): the stroke's coverage is
    /// the most any disc gave; the paint is `b + k(1−b)` (Add) or
    /// `b(1−k)` (Subtract, Erase), `k` coverage times flow, over the
    /// frozen `base`; the cut mirrors a subtract over `cut_base` and
    /// is lifted by add and erase once it exists.
    fn stamp_point(
        &mut self,
        c: (f32, f32),
        radius: f32,
        stroke: &Stroke,
        base: &[u8],
        cut_base: &[u8],
        cover: &mut [u8],
    ) {
        let op = stroke.op;
        let (feather, flow) = match op {
            StrokeOp::Erase => (0.0, 1.0),
            _ => (stroke.feather.clamp(0.0, 1.0), stroke.flow.clamp(0.0, 1.0)),
        };
        let x0 = ((c.0 - radius).floor().max(0.0)) as usize;
        let y0 = ((c.1 - radius).floor().max(0.0)) as usize;
        let x1 = (((c.0 + radius).ceil().max(0.0)) as usize).min(self.width);
        let y1 = (((c.1 + radius).ceil().max(0.0)) as usize).min(self.height);
        for y in y0..y1 {
            let dy = y as f32 + 0.5 - c.1;
            for x in x0..x1 {
                let dx = x as f32 + 0.5 - c.0;
                let d = (dx * dx + dy * dy).sqrt() / radius;
                let s = 1.0 - smoothstep(1.0 - feather, 1.0, d);
                if s <= 0.0 {
                    continue;
                }
                let i = y * self.width + x;
                let s255 = (s * 255.0).round() as u8;
                if s255 <= cover[i] {
                    continue;
                }
                cover[i] = s255;
                let k = s255 as f32 / 255.0 * flow;
                let b = base[i] as f32 / 255.0;
                let shown = match op {
                    StrokeOp::Add => b + k * (1.0 - b),
                    StrokeOp::Subtract | StrokeOp::Erase => b * (1.0 - k),
                };
                self.data[i] = (shown.clamp(0.0, 1.0) * 255.0).round() as u8;
                if !self.cut.is_empty() {
                    let was = cut_base[i] as f32 / 255.0;
                    let cut = match op {
                        StrokeOp::Subtract => was + k * (1.0 - was),
                        StrokeOp::Add | StrokeOp::Erase => was * (1.0 - k),
                    };
                    self.cut[i] = (cut.clamp(0.0, 1.0) * 255.0).round() as u8;
                }
            }
        }
    }

    /// The paint at (u, v), bilinear and clamped to the edge.
    pub fn at(&self, u: f32, v: f32) -> f32 {
        self.sample(&self.data, u, v)
    }

    /// The cut at (u, v), read as [`Bitmap::at`] reads the paint;
    /// nothing where no stroke has cut.
    pub fn cut_at(&self, u: f32, v: f32) -> f32 {
        if self.cut.is_empty() {
            0.0
        } else {
            self.sample(&self.cut, u, v)
        }
    }

    fn sample(&self, plane: &[u8], u: f32, v: f32) -> f32 {
        let x = (u * self.width as f32 - 0.5).clamp(0.0, (self.width - 1) as f32);
        let y = (v / self.aspect * self.height as f32 - 0.5).clamp(0.0, (self.height - 1) as f32);
        let (x0, y0) = (x.floor() as usize, y.floor() as usize);
        let (x1, y1) = ((x0 + 1).min(self.width - 1), (y0 + 1).min(self.height - 1));
        let (fx, fy) = (x - x0 as f32, y - y0 as f32);
        let t = |x: usize, y: usize| plane[y * self.width + x] as f32 / 255.0;
        let top = t(x0, y0) * (1.0 - fx) + t(x1, y0) * fx;
        let bottom = t(x0, y1) * (1.0 - fx) + t(x1, y1) * fx;
        top * (1.0 - fy) + bottom * fy
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    /// The old `LocalMaskEnhancements` dab painter, transcribed: the
    /// spacing, the pressure-scaled radius and flow, the density cap,
    /// and the stroke's composition. It reads as the reference for the
    /// ported painter.
    fn old_painter(stroke: &Stroke, aspect: f32) -> Vec<u8> {
        let w = WIDTH as f32;
        let height = (WIDTH as f32 * aspect).round() as usize;
        let r = (stroke.radius.max(1e-4) * w).max(0.5);
        let hard = r * (1.0 - stroke.feather.clamp(0.0, 1.0));
        let flow = stroke.flow.clamp(0.01, 1.0);
        let density = stroke.density.clamp(0.01, 1.0);
        let has_pressure = stroke.pressures.len() == stroke.points.len();
        let pressure = |i: usize| {
            if has_pressure {
                stroke.pressures[i].clamp(0.05, 1.0)
            } else {
                1.0
            }
        };
        let at = |p: [f32; 2]| (p[0] * w, p[1] / aspect * height as f32);
        let pin = |p: [f32; 2]| (p[0] * w, p[1] * w);
        let floor = 0.0015 * w;
        let step = (r * 0.25).max(floor);
        let mut dabs = Vec::new();
        let mut push = |cx: f32, cy: f32, pressure: f32| {
            let dr = (r * (0.1 + 0.9 * pressure)).max(floor);
            dabs.push((cx, cy, dr, hard * (dr / r), flow * pressure));
        };
        let _ = at;
        let pts: Vec<(f32, f32)> = stroke.points.iter().map(|p| pin(*p)).collect();
        push(pts[0].0, pts[0].1, pressure(0));
        let mut carry = step;
        for j in 1..pts.len() {
            let (ax, ay) = pts[j - 1];
            let (bx, by) = pts[j];
            let (dx, dy) = (bx - ax, by - ay);
            let len = (dx * dx + dy * dy).sqrt();
            let mut t = carry;
            while t <= len {
                let k = t / len;
                push(
                    ax + dx * k,
                    ay + dy * k,
                    pressure(j - 1) + (pressure(j) - pressure(j - 1)) * k,
                );
                t += step;
            }
            carry = t - len;
        }
        let mut cover = vec![0.0f32; WIDTH * height];
        for (cx, cy, dr, dh, df) in dabs {
            let x0 = ((cx - dr).floor() as i64 - 1).clamp(0, WIDTH as i64 - 1) as usize;
            let y0 = ((cy - dr).floor() as i64 - 1).clamp(0, height as i64 - 1) as usize;
            let x1 = ((cx + dr).ceil() as i64 + 1).clamp(0, WIDTH as i64 - 1) as usize;
            let y1 = ((cy + dr).ceil() as i64 + 1).clamp(0, height as i64 - 1) as usize;
            for y in y0..=y1 {
                let dy = y as f32 + 0.5 - cy;
                for x in x0..=x1 {
                    let dx = x as f32 + 0.5 - cx;
                    let dist = (dx * dx + dy * dy).sqrt();
                    if dist > dr {
                        continue;
                    }
                    let a = if dist <= dh {
                        1.0
                    } else {
                        1.0 - smoothstep(dh, dr, dist)
                    };
                    let i = y * WIDTH + x;
                    let prev = cover[i];
                    let next = (prev + a * df * (1.0 - prev)).min(density);
                    if next > prev {
                        cover[i] = next;
                    }
                }
            }
        }
        cover
            .iter()
            .map(|a| (a.clamp(0.0, 1.0) * 255.0).round() as u8)
            .collect()
    }

    fn painted(stroke: &Stroke, aspect: f32) -> Vec<u8> {
        Bitmap::of(std::slice::from_ref(stroke), aspect).data
    }

    #[test]
    fn the_dab_painter_is_the_old_formula() {
        let stroke = Stroke {
            points: vec![[0.4, 0.5], [0.6, 0.5]],
            radius: 0.06,
            feather: 0.35,
            flow: 0.8,
            pressures: vec![0.2, 1.0],
            density: 0.6,
            ..Default::default()
        };
        let aspect = 0.5f32;
        assert_eq!(painted(&stroke, aspect), old_painter(&stroke, aspect));
        let again = Stroke { ..stroke.clone() };
        assert_eq!(painted(&stroke, aspect), painted(&again, aspect), "deterministic");
    }

    #[test]
    fn density_caps_a_stroke_and_pressure_scales_its_radius_and_flow() {
        let dense = Stroke {
            points: vec![[0.5, 0.5]],
            radius: 0.05,
            feather: 0.0,
            flow: 1.0,
            pressures: vec![],
            density: 0.35,
            ..Default::default()
        };
        let aspect = 1.0f32;
        let data = painted(&dense, aspect);
        assert!(data.iter().all(|v| *v <= 90), "the stroke is capped: {}", data.iter().max().unwrap());

        let light = Stroke {
            points: vec![[0.5, 0.5]],
            radius: 0.05,
            feather: 0.0,
            flow: 1.0,
            pressures: vec![0.2],
            density: 1.0,
            ..Default::default()
        };
        let data = painted(&light, aspect);
        let height = (WIDTH as f32 * aspect).round() as usize;
        assert_eq!(height, WIDTH);
        let at = |x: usize, y: usize| data[y * WIDTH + x];
        let (cx, cy) = (WIDTH / 2, height / 2);
        let r = (0.05 * WIDTH as f32) as usize;
        assert!(at(cx + r / 5, cy) > 0, "inside the pressure radius");
        assert_eq!(at(cx + r, cy), 0, "outside the pressure radius");
        assert!(at(cx, cy) < 255, "the pressure scales the flow");
    }

    #[test]
    fn no_pressure_and_full_density_keeps_the_fast_plane() {
        let stroke = Stroke {
            points: vec![[0.5, 0.5]],
            radius: 0.05,
            feather: 0.5,
            flow: 0.8,
            ..Default::default()
        };
        assert!(stroke.pressures.is_empty());
        assert_eq!(stroke.density, 1.0);
        // The fast stroke paints the stroke's flow once, not a capped
        // accumulation: the centre is 0.8, not one.
        let data = painted(&stroke, 1.0);
        let height = WIDTH;
        let centre = data[(height / 2) * WIDTH + WIDTH / 2];
        assert!(centre > 190 && centre < 210, "centre {centre}");
    }
}
