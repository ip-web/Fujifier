// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S49: the old engine's red-eye and pet-eye correction, ported to the
// FFI develop stage: a user-placed ellipse, a red (or pet-dark) pupil
// found by a weighted centroid inside it, the pupil's red cast
// neutralised at the eye's strength, and an optional pet catchlight.
// The formulas are the old `RetouchAndLensBlurEngine.ApplyRedEyes` ones,
// over the working picture's width units.

use serde::{Deserialize, Serialize};

use greycard_core::image::WorkingImage;

/// One correction, in the retouch stage's width units: `center` and
/// `radius` are fractions of the picture's width, as the patch
/// coordinates are.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct RedEye {
    pub center: [f32; 2],
    pub radius: [f32; 2],
    /// 0..1, the pupil share of the found radius (the old PupilSize/100).
    pub pupil: f32,
    /// 0..1, the eye's strength (the old Darken/100).
    pub darken: f32,
    /// Pet eyes take the luminance law and may open a catchlight.
    pub pet: bool,
    pub catchlight: bool,
    /// In found-radius units, as the old CatchlightOffsetX/Y.
    pub catchlight_offset: [f32; 2],
}

impl Default for RedEye {
    fn default() -> Self {
        Self {
            center: [0.5, 0.5],
            radius: [0.025, 0.025],
            pupil: 0.5,
            darken: 0.55,
            pet: false,
            catchlight: true,
            catchlight_offset: [-0.32, -0.32],
        }
    }
}

impl RedEye {
    fn finite(&self) -> bool {
        self.center.iter().all(|v| v.is_finite())
            && self.radius.iter().all(|v| v.is_finite())
            && self.pupil.is_finite()
            && self.darken.is_finite()
            && self.catchlight_offset.iter().all(|v| v.is_finite())
    }
}

/// The `red_eye` block's eyes, empty when the block is absent. A
/// malformed block reads as none rather than failing the edit.
pub fn parse(value: &serde_json::Value) -> Vec<RedEye> {
    let Some(eyes) = value
        .get("red_eye")
        .and_then(|block| block.get("eyes"))
        .and_then(|eyes| eyes.as_array())
    else {
        return Vec::new();
    };
    eyes.iter()
        .filter_map(|eye| serde_json::from_value::<RedEye>(eye.clone()).ok())
        .filter(RedEye::finite)
        .map(|mut eye| {
            for r in &mut eye.radius {
                *r = r.max(0.0).min(0.45);
            }
            eye
        })
        .collect()
}

/// Apply every correction to `image`, a crop whose top-left is
/// `origin` of the full frame `full` (the base the retouch runs on).
/// The detection samples, the pupil and the darkening are the old
/// engine's buffer-local math, so a crop that carries a window gives
/// the whole frame's pixels to the bit.
pub fn apply_at(image: &mut WorkingImage, origin: (usize, usize), full: (usize, usize), eyes: &[RedEye]) {
    let (w, h) = (image.width, image.height);
    if eyes.is_empty() || w < 4 || h < 4 {
        return;
    }
    let (ox, oy) = (origin.0 as f32, origin.1 as f32);
    let full_w = full.0 as f32;
    for eye in eyes {
        let cx = eye.center[0] * full_w - ox;
        let cy = eye.center[1] * full_w - oy;
        let rx = (eye.radius[0] * full_w).max(2.0);
        let ry = (eye.radius[1] * full_w).max(2.0);

        // The red (or pet-bright) pupil inside the user's ellipse.
        const GRID: usize = 24;
        let mut samples = Vec::with_capacity(GRID * GRID);
        let (mut l_max, mut l_sum) = (0.0f32, 0.0f64);
        for gy in 0..GRID {
            let dy = ((gy as f32 + 0.5) / GRID as f32) * 2.0 - 1.0;
            for gx in 0..GRID {
                let dx = ((gx as f32 + 0.5) / GRID as f32) * 2.0 - 1.0;
                if dx * dx + dy * dy > 1.0 {
                    continue;
                }
                let sx = cx + dx * rx;
                let sy = cy + dy * ry;
                if sx < 0.0 || sy < 0.0 || sx >= w as f32 || sy >= h as f32 {
                    continue;
                }
                let (r, g, b) = sample(image, sx, sy);
                let l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                l_max = l_max.max(l);
                l_sum += l as f64;
                samples.push((sx, sy, r, g, b, l));
            }
        }

        let mut pup_x = cx;
        let mut pup_y = cy;
        let mut pup_r = 0.55 * rx.min(ry);
        if !samples.is_empty() {
            let mean_l = (l_sum / samples.len() as f64) as f32;
            let (mut w_sum, mut wx_sum, mut wy_sum) = (0.0f64, 0.0f64, 0.0f64);
            for &(sx, sy, r, g, b, l) in &samples {
                let weight = if eye.pet {
                    if l_max > 1e-5 && l_max >= 1.45 * mean_l {
                        smooth(0.50, 0.80, l / l_max)
                    } else {
                        0.0
                    }
                } else if r > 1e-3 {
                    let red_ratio = (r - g.max(b)) / (r + g + b + 1e-6);
                    smooth(0.20, 0.42, red_ratio)
                } else {
                    0.0
                };
                if weight > 0.001 {
                    w_sum += weight as f64;
                    wx_sum += (sx as f64) * (weight as f64);
                    wy_sum += (sy as f64) * (weight as f64);
                }
            }
            if w_sum >= 2.5 {
                pup_x = (wx_sum / w_sum) as f32;
                pup_y = (wy_sum / w_sum) as f32;
                let frac = (w_sum / samples.len() as f64) as f32;
                pup_r = (frac * rx * ry).sqrt();
            }
        }

        let final_r = (pup_r * (0.5 + eye.pupil.clamp(0.0, 1.0)))
            .min(rx.max(ry) * 1.15)
            .max(1.5);
        let darken = eye.darken.clamp(0.0, 1.0);
        let c_x = pup_x + eye.catchlight_offset[0] * final_r;
        let c_y = pup_y + eye.catchlight_offset[1] * final_r;
        let c_r = (0.22 * final_r).max(0.8);

        let x0 = ((pup_x - final_r * 1.4).floor() as i64).clamp(0, w as i64 - 1) as usize;
        let y0 = ((pup_y - final_r * 1.4).floor() as i64).clamp(0, h as i64 - 1) as usize;
        let x1 = ((pup_x + final_r * 1.4).ceil() as i64).clamp(0, w as i64 - 1) as usize;
        let y1 = ((pup_y + final_r * 1.4).ceil() as i64).clamp(0, h as i64 - 1) as usize;

        for y in y0..=y1 {
            let py = y as f32 + 0.5;
            for x in x0..=x1 {
                let px = x as f32 + 0.5;
                let d_norm = ((px - pup_x).powi(2) + (py - pup_y).powi(2)).sqrt() / final_r;
                let m = if eye.pet {
                    1.0 - smooth(0.95, 1.20, d_norm)
                } else {
                    1.0 - smooth(1.00, 1.35, d_norm)
                };
                let i = (y * w + x) * 3;
                let (mut r, mut g, mut b) = (image.data[i], image.data[i + 1], image.data[i + 2]);

                if m > 0.0 {
                    if eye.pet {
                        let l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                        let target = l.min(0.04) * (1.0 - 0.85 * darken);
                        r += (target - r) * m;
                        g += (target - g) * m;
                        b += (target - b) * m;
                    } else {
                        let red = (r - g.max(b)) / r.max(1e-6);
                        let a = m * smooth(0.22, 0.48, red);
                        let neutral = 0.5 * (g + b) * (1.0 - 0.90 * darken);
                        r += (neutral - r) * a;
                        g += (neutral - g) * a;
                        b += (neutral - b) * a;
                    }
                }

                if eye.pet && eye.catchlight {
                    let dc = ((px - c_x).powi(2) + (py - c_y).powi(2)).sqrt() / c_r;
                    let mc = 1.0 - smooth(0.5, 1.0, dc);
                    if mc > 0.0 {
                        r += (0.85 - r) * mc;
                        g += (0.85 - g) * mc;
                        b += (0.85 - b) * mc;
                    }
                }

                image.data[i] = r.max(0.0);
                image.data[i + 1] = g.max(0.0);
                image.data[i + 2] = b.max(0.0);
            }
        }
    }
}

/// The pixel window an eye's detection, darkening and catchlight can
/// reach, in full-frame pixels, clamped at the frame. `None` when it
/// lies wholly outside.
pub fn window(eye: &RedEye, full: (usize, usize)) -> Option<(usize, usize, usize, usize)> {
    if full.0 == 0 || full.1 == 0 {
        return None;
    }
    let full_w = full.0 as f32;
    let cx = eye.center[0] * full_w;
    let cy = eye.center[1] * full_w;
    let rx = (eye.radius[0] * full_w).max(2.0);
    let ry = (eye.radius[1] * full_w).max(2.0);
    let final_r = (rx.max(ry) * 1.15).max(1.5);
    // The centroid stays inside the ellipse; the box is 1.4 radii
    // around it, and the catchlight sits at its offset plus its own
    // radius.
    let reach = (eye.catchlight_offset[0].abs().max(eye.catchlight_offset[1].abs()) + 0.22)
        .max(1.4);
    let half_x = rx.max(ry) + final_r * reach;
    let half_y = rx.max(ry) + final_r * reach;
    let x0 = ((cx - half_x).floor() as i64).clamp(0, full.0 as i64) as usize;
    let y0 = ((cy - half_y).floor() as i64).clamp(0, full.1 as i64) as usize;
    let x1 = ((cx + half_x).ceil() as i64).clamp(0, full.0 as i64) as usize;
    let y1 = ((cy + half_y).ceil() as i64).clamp(0, full.1 as i64) as usize;
    (x0 < x1 && y0 < y1).then_some((x0, y0, x1, y1))
}

#[inline]
fn smooth(e0: f32, e1: f32, x: f32) -> f32 {
    if e0 >= e1 {
        return if x < e1 { 0.0 } else { 1.0 };
    }
    let t = ((x - e0) / (e1 - e0)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

/// The old bilinear sample: the sample point is a pixel-centre
/// coordinate, clamped at the border.
fn sample(image: &WorkingImage, x: f32, y: f32) -> (f32, f32, f32) {
    let (w, h) = (image.width, image.height);
    let fx = (x - 0.5).clamp(0.0, w as f32 - 1.0);
    let fy = (y - 0.5).clamp(0.0, h as f32 - 1.0);
    let x0 = fx as usize;
    let y0 = fy as usize;
    let x1 = (x0 + 1).min(w - 1);
    let y1 = (y0 + 1).min(h - 1);
    let (tx, ty) = (fx - x0 as f32, fy - y0 as f32);
    let at = |x: usize, y: usize| {
        let i = (y * w + x) * 3;
        (image.data[i], image.data[i + 1], image.data[i + 2])
    };
    let (p00, p10, p01, p11) = (at(x0, y0), at(x1, y0), at(x0, y1), at(x1, y1));
    let (w00, w10, w01, w11) = (
        (1.0 - tx) * (1.0 - ty),
        tx * (1.0 - ty),
        (1.0 - tx) * ty,
        tx * ty,
    );
    (
        p00.0 * w00 + p10.0 * w10 + p01.0 * w01 + p11.0 * w11,
        p00.1 * w00 + p10.1 * w10 + p01.1 * w01 + p11.1 * w11,
        p00.2 * w00 + p10.2 * w10 + p01.2 * w01 + p11.2 * w11,
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame(width: usize, height: usize) -> WorkingImage {
        let mut data = Vec::with_capacity(width * height * 3);
        for y in 0..height {
            for x in 0..width {
                let dx = x as f32 - 22.0;
                let dy = y as f32 - 18.0;
                // A strongly red pupil on a neutral field, as a flash
                // photograph gives the old detector.
                if dx * dx + dy * dy < 36.0 {
                    data.extend([0.6, 0.15, 0.10]);
                } else {
                    data.extend([0.20, 0.20, 0.20]);
                }
            }
        }
        WorkingImage {
            width,
            height,
            data,
        }
    }

    fn human_eye() -> RedEye {
        RedEye {
            center: [22.0 / 40.0, 18.0 / 40.0],
            radius: [6.0 / 40.0, 6.0 / 40.0],
            pupil: 0.6,
            darken: 0.7,
            ..Default::default()
        }
    }

    #[test]
    fn a_human_eye_neutralises_the_red_pupil() {
        let mut image = frame(40, 36);
        let before = image.clone();
        let eyes = [human_eye()];
        apply_at(&mut image, (0, 0), (40, 36), &eyes);
        let center = (18 * 40 + 22) * 3;
        let (r, g, b) = (
            image.data[center],
            image.data[center + 1],
            image.data[center + 2],
        );
        assert!(r < before.data[center], "red fell: {r}");
        assert!((r - g).abs() < 0.12, "channels converge: {r} {g} {b}");
        assert_eq!(image.data[0], before.data[0], "the corner is untouched");
        let mut again = before.clone();
        apply_at(&mut again, (0, 0), (40, 36), &eyes);
        assert_eq!(again.data, image.data, "deterministic");
    }

    #[test]
    fn a_pet_eye_darkens_and_opens_its_catchlight() {
        let mut image = frame(40, 36);
        let before = image.clone();
        let eyes = [RedEye {
            pet: true,
            catchlight: true,
            ..human_eye()
        }];
        apply_at(&mut image, (0, 0), (40, 36), &eyes);
        let center = (18 * 40 + 22) * 3;
        let l = 0.2126 * image.data[center]
            + 0.7152 * image.data[center + 1]
            + 0.0722 * image.data[center + 2];
        let before_l = 0.2126 * before.data[center]
            + 0.7152 * before.data[center + 1]
            + 0.0722 * before.data[center + 2];
        assert!(l < before_l, "the pupil darkened: {l} < {before_l}");
        // The catchlight opens a highlight the same eye without it
        // does not make, somewhere in the eye's window.
        let mut without = before.clone();
        apply_at(&mut without, (0, 0), (40, 36), &[RedEye {
            catchlight: false,
            ..eyes[0]
        }]);
        let (x0, y0, x1, y1) = window(&eyes[0], (40, 36)).unwrap();
        let mut extra = 0.0f32;
        for y in y0..y1 {
            for x in x0..x1 {
                let i = (y * 40 + x) * 3;
                extra = extra.max(image.data[i] - without.data[i]);
            }
        }
        assert!(extra > 0.05, "the catchlight adds light: {extra}");
    }

    #[test]
    fn a_crop_carrying_the_window_makes_the_whole_frames_pixels() {
        let full = frame(60, 48);
        let eyes = [human_eye()];
        let mut whole = full.clone();
        apply_at(&mut whole, (0, 0), (60, 48), &eyes);
        // The window the region rail grows the crop to.
        let (x0, y0, x1, y1) = window(&eyes[0], (60, 48)).unwrap();
        let (w, h) = (x1 - x0, y1 - y0);
        let mut crop = WorkingImage {
            width: w,
            height: h,
            data: Vec::new(),
        };
        for y in y0..y0 + h {
            let start = (y * full.width + x0) * 3;
            crop.data
                .extend_from_slice(&full.data[start..start + w * 3]);
        }
        apply_at(&mut crop, (x0, y0), (60, 48), &eyes);
        for y in y0..y0 + h {
            for x in x0..x0 + w {
                let a = (y * full.width + x) * 3;
                let b = ((y - y0) * w + (x - x0)) * 3;
                for c in 0..3 {
                    assert_eq!(
                        whole.data[a + c].to_bits(),
                        crop.data[b + c].to_bits(),
                        "{x},{y}"
                    );
                }
            }
        }
    }

    #[test]
    fn the_window_holds_the_darkened_box_and_clamps_at_the_frame() {
        let eye = human_eye();
        let (x0, y0, x1, y1) = window(&eye, (40, 36)).unwrap();
        assert!(x0 <= 22 && x1 >= 23 && y0 <= 18 && y1 >= 19);
        let mut off = eye;
        off.center = [300.0, 300.0];
        assert_eq!(window(&off, (40, 36)), None);
    }
}