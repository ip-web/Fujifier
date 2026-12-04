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
}

impl Default for Stroke {
    fn default() -> Self {
        Self {
            op: StrokeOp::Add,
            points: Vec::new(),
            radius: 0.05,
            feather: 0.5,
            flow: 1.0,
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