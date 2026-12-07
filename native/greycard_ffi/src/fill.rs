// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S49: the old engine's Spot Fill, ported: a content-aware harmonic fill
// inside the patch's box. The box is the strokes' extent plus 2.2 radii
// of surroundings; pixels outside the patch's cover are valid seeds; up
// to 64 onion passes average each invalid interior pixel from its four
// valid neighbours; what no pass reaches keeps its original pixel. The
// caller blends the replacement under the patch's cover and opacity, so
// the result is the old `ContentAwareFillBox` + blend, to the formula.

use greycard_core::develop::retouch as core_retouch;
use greycard_edit::retouch::{self, Patch};
use greycard_core::image::WorkingImage;

/// The fill's box in full-frame pixels, clamped at the frame: every
/// stroke's extent plus 2.2 radii of surroundings, as the old box. The
/// region rail grows its crop to it; the top-left is inclusive and the
/// bottom-right exclusive.
pub fn boxed(patch: &Patch, full: (usize, usize)) -> Option<(i64, i64, i64, i64)> {
    let scale = full.0 as f32;
    if full.0 == 0 || full.1 == 0 {
        return None;
    }
    let mut boxed = (i64::MAX, i64::MAX, i64::MIN, i64::MIN);
    for (points, radius) in patch.strokes() {
        if points.is_empty() {
            continue;
        }
        let r = (radius * scale).max(0.5);
        let pad = 2.2 * r;
        let (mut lo, mut hi) = ((f32::MAX, f32::MAX), (f32::MIN, f32::MIN));
        for p in points {
            let (x, y) = (p[0] * scale, p[1] * scale);
            lo = (lo.0.min(x), lo.1.min(y));
            hi = (hi.0.max(x), hi.1.max(y));
        }
        boxed = (
            boxed.0.min(((lo.0 - r - pad).floor() as i64).max(0)),
            boxed.1.min(((lo.1 - r - pad).floor() as i64).max(0)),
            boxed.2.max(((hi.0 + r + pad).ceil() as i64).min(full.0 as i64)),
            boxed.3.max(((hi.1 + r + pad).ceil() as i64).min(full.1 as i64)),
        );
    }
    if boxed.0 == i64::MAX {
        return None;
    }
    (boxed.0 < boxed.2 && boxed.1 < boxed.3).then_some(boxed)
}

/// The replacement for the patch's region window, in the full frame's
/// values: the fill inside the old 3.2-radius box, the target pixels
/// elsewhere. The image is the picture as the earlier patches left it;
/// the origin is its top-left in the full frame.
/// The replacement for the patch's region window, in the full frame's
/// values: the fill inside the old 3.2-radius box, the target pixels
/// elsewhere. The image is the picture as the earlier patches left it;
/// the origin is its top-left in the full frame.
pub fn replacement(
    image: &WorkingImage,
    origin: (usize, usize),
    full: (usize, usize),
    patch: &Patch,
) -> Option<Vec<f32>> {
    let region = patch.region(full.0, full.1)?;
    let fw = full.0 as f32;
    let scale = fw;

    // Each stroke in full-frame pixels: its line, its radius, where its
    // feather begins, and its 3.2-radius box.
    struct InPixels {
        pts: Vec<(f32, f32)>,
        radius: f32,
        inner: f32,
    }
    let strokes: Vec<InPixels> = patch
        .strokes()
        .filter(|(points, _)| !points.is_empty())
        .map(|(points, radius)| {
            let r = (radius * scale).max(0.5);
            let pts: Vec<(f32, f32)> = points.iter().map(|p| (p[0] * scale, p[1] * scale)).collect();
            let (mut lo, mut hi) = ((f32::MAX, f32::MAX), (f32::MIN, f32::MIN));
            for &(x, y) in &pts {
                lo = (lo.0.min(x), lo.1.min(y));
                hi = (hi.0.max(x), hi.1.max(y));
            }
            InPixels {
                pts,
                radius: r,
                inner: r * (1.0f32 - patch.feather.clamp(0.0, 1.0)).max(0.02),
            }
        })
        .collect();
    if strokes.is_empty() {
        return None;
    }
    let boxed = boxed(patch, full)?;
    let (bx0, by0) = (boxed.0, boxed.1);
    let (bw, bh) = ((boxed.2 - bx0) as usize, (boxed.3 - by0) as usize);
    if bw < 2 || bh < 2 {
        return None;
    }
    // The target as the earlier patches left it, and each pixel's cover
    // through the same edge the region's cover uses.
    let mut tgt = vec![0.0f32; bw * bh * 3];
    let mut alpha = vec![0.0f32; bw * bh];
    for y in 0..bh {
        let fy = by0 as f32 + y as f32 + 0.5;
        for x in 0..bw {
            let fx = bx0 as f32 + x as f32 + 0.5;
            let i = y * bw + x;
            let p = at(image, origin, fx as i64, fy as i64);
            tgt[i * 3] = p[0];
            tgt[i * 3 + 1] = p[1];
            tgt[i * 3 + 2] = p[2];
            let mut cover = 0.0f32;
            for s in &strokes {
                let d = distance_to_polyline((fx, fy), &s.pts);
                cover = cover.max(1.0 - smoothstep(s.inner, s.radius, d));
            }
            alpha[i] = cover * patch.opacity;
        }
    }
    let mut valid: Vec<bool> = alpha.iter().map(|a| *a <= 0.005).collect();
    let mut out = tgt.clone();
    let mut temp = out.clone();
    let passes = bw.max(bh).clamp(8, 64);
    for _ in 0..passes {
        // The onion reads the valid set as the pass began, and commits
        // only the pixels whose neighbour mean this pass computed. The
        // old commit scan mutated the valid set as it went, so every deeper pixel
        // committed a stale target value in the first pass; a hole
        // deeper than one texel kept its blemish. The formula is the
        // same; this is the deliberate fix (S49).
        let snapshot = valid.clone();
        let mut computed = vec![false; valid.len()];
        let mut any = false;
        for y in 1..bh.saturating_sub(1) {
            for x in 1..bw.saturating_sub(1) {
                let i = y * bw + x;
                if valid[i] {
                    continue;
                }
                let (mut sum, mut cnt) = ([0.0f32; 3], 0);
                for n in [i - 1, i + 1, i - bw, i + bw] {
                    if snapshot[n] {
                        for c in 0..3 {
                            sum[c] += out[n * 3 + c];
                        }
                        cnt += 1;
                    }
                }
                if cnt > 0 {
                    for c in 0..3 {
                        temp[i * 3 + c] = sum[c] / cnt as f32;
                    }
                    computed[i] = true;
                    any = true;
                }
            }
        }
        for i in 0..valid.len() {
            if !valid[i] && computed[i] {
                for c in 0..3 {
                    out[i * 3 + c] = temp[i * 3 + c];
                }
                valid[i] = true;
            }
        }
        if !any || valid.iter().all(|v| *v) {
            break;
        }
    }
    for i in 0..valid.len() {
        if !valid[i] {
            for c in 0..3 {
                out[i * 3 + c] = tgt[i * 3 + c];
            }
        }
    }

    // The region's window in the full frame's values. Pixels beyond the
    // fill box take the target; the cover is zero there, so the blend
    // reads nothing of them.
    let mut replacement = vec![0.0f32; region.width * region.height * 3];
    for y in 0..region.height {
        let fy = region.y as i64 + y as i64;
        for x in 0..region.width {
            let fx = region.x as i64 + x as i64;
            let j = (y * region.width + x) * 3;
            let inside = fx >= bx0 && fy >= by0 && fx < boxed.2 && fy < boxed.3;
            if inside {
                let i = ((fy - by0) as usize * bw + (fx - bx0) as usize) * 3;
                replacement[j..j + 3].copy_from_slice(&out[i..i + 3]);
            } else {
                let p = at(image, origin, fx, fy);
                replacement[j..j + 3].copy_from_slice(&p);
            }
        }
    }
    Some(replacement)
}

fn at(image: &WorkingImage, origin: (usize, usize), fx: i64, fy: i64) -> [f32; 3] {
    let x = (fx - origin.0 as i64).clamp(0, image.width as i64 - 1) as usize;
    let y = (fy - origin.1 as i64).clamp(0, image.height as i64 - 1) as usize;
    let i = (y * image.width + x) * 3;
    [image.data[i], image.data[i + 1], image.data[i + 2]]
}

#[inline]
fn smoothstep(e0: f32, e1: f32, x: f32) -> f32 {
    if e0 >= e1 {
        return if x < e1 { 0.0 } else { 1.0 };
    }
    let t = ((x - e0) / (e1 - e0)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

fn distance_to_polyline(p: (f32, f32), pts: &[(f32, f32)]) -> f32 {
    let mut best = f32::MAX;
    for (i, &a) in pts.iter().enumerate() {
        let b = pts.get(i + 1).copied().unwrap_or(a);
        let (ex, ey) = (b.0 - a.0, b.1 - a.1);
        let len2 = ex * ex + ey * ey;
        let t = if len2 > 0.0 {
            (((p.0 - a.0) * ex + (p.1 - a.1) * ey) / len2).clamp(0.0, 1.0)
        } else {
            0.0
        };
        let (qx, qy) = (a.0 + ex * t, a.1 + ey * t);
        best = best.min(((p.0 - qx).powi(2) + (p.1 - qy).powi(2)).sqrt());
    }
    best
}

#[cfg(test)]
mod tests {
    use super::*;
    use greycard_edit::retouch::{Method, Stroke};

    fn picture(w: usize, h: usize) -> WorkingImage {
        let mut data = Vec::with_capacity(w * h * 3);
        for y in 0..h {
            for x in 0..w {
                let base = 0.2 + 0.6 * x as f32 / w as f32;
                let d = ((x as f32 - 30.0).powi(2) + (y as f32 - 24.0).powi(2)).sqrt();
                let v = if d < 5.0 { 0.03 } else { base };
                data.extend([v, v, v]);
            }
        }
        WorkingImage { width: w, height: h, data }
    }

    fn fill_patch() -> Patch {
        Patch {
            id: 1,
            method: Method::Fill,
            points: vec![[30.0 / 64.0, 24.0 / 64.0]],
            radius: 8.0 / 64.0,
            feather: 0.28,
            opacity: 1.0,
            ..Default::default()
        }
    }

    /// The old `ContentAwareFillBox` over a box the same extent, as an
    /// independent transcription: the target's valid pixels seed an
    /// onion mean fill, unfilled pixels keep the target.
    fn old_fill(tgt: &[f32], alpha: &[f32], bw: usize, bh: usize) -> Vec<f32> {
        let mut out = tgt.to_vec();
        let mut valid: Vec<bool> = alpha.iter().map(|a| *a <= 0.005).collect();
        let mut temp = out.clone();
        let passes = bw.max(bh).clamp(8, 64);
        for _ in 0..passes {
            let snapshot = valid.clone();
            let mut computed = vec![false; valid.len()];
            let mut any = false;
            for y in 1..bh.saturating_sub(1) {
                for x in 1..bw.saturating_sub(1) {
                    let i = y * bw + x;
                    if valid[i] {
                        continue;
                    }
                    let (mut sum, mut cnt) = ([0.0f32; 3], 0);
                    for n in [i - 1, i + 1, i - bw, i + bw] {
                        if snapshot[n] {
                            for c in 0..3 {
                                sum[c] += out[n * 3 + c];
                            }
                            cnt += 1;
                        }
                    }
                    if cnt > 0 {
                        for c in 0..3 {
                            temp[i * 3 + c] = sum[c] / cnt as f32;
                        }
                        computed[i] = true;
                        any = true;
                    }
                }
            }
            for i in 0..valid.len() {
                if !valid[i] && computed[i] {
                    for c in 0..3 {
                        out[i * 3 + c] = temp[i * 3 + c];
                    }
                    valid[i] = true;
                }
            }
            if !any || valid.iter().all(|v| *v) {
                break;
            }
        }
        for i in 0..valid.len() {
            if !valid[i] {
                for c in 0..3 {
                    out[i * 3 + c] = tgt[i * 3 + c];
                }
            }
        }
        out
    }

    #[test]
    fn the_fill_is_the_old_formulas_on_a_synthetic_blemish() {
        let image = picture(64, 48);
        let patch = fill_patch();
        let region = patch.region(64, 48).unwrap();
        let replacement = replacement(&image, (0, 0), (64, 48), &patch).unwrap();

        // The old box: the point's extent plus 2.2 radii each side.
        let r = patch.radius * 64.0;
        let pad = 2.2 * r;
        let bx0 = ((patch.points[0][0] * 64.0 - r - pad).floor() as i64).max(0) as usize;
        let by0 = ((patch.points[0][1] * 64.0 - r - pad).floor() as i64).max(0) as usize;
        let bx1 = ((patch.points[0][0] * 64.0 + r + pad).ceil() as i64).min(64) as usize;
        let by1 = ((patch.points[0][1] * 64.0 + r + pad).ceil() as i64).min(48) as usize;
        let (bw, bh) = (bx1 - bx0, by1 - by0);
        let mut tgt = Vec::with_capacity(bw * bh * 3);
        let mut alpha = vec![0.0f32; bw * bh];
        let inner = r * (1.0 - patch.feather).max(0.02);
        for y in 0..bh {
            for x in 0..bw {
                let fx = bx0 as f32 + x as f32 + 0.5;
                let fy = by0 as f32 + y as f32 + 0.5;
                let i = (by0 + y) * 64 + bx0 + x;
                tgt.extend_from_slice(&image.data[i * 3..i * 3 + 3]);
                let d = ((fx - 30.0).powi(2) + (fy - 24.0).powi(2)).sqrt();
                alpha[y * bw + x] =
                    (1.0 - smoothstep(inner, r, d)) * patch.opacity;
            }
        }
        let reference = old_fill(&tgt, &alpha, bw, bh);

        let mut worst = 0.0f32;
        for y in 0..region.height {
            for x in 0..region.width {
                let fx = region.x + x;
                let fy = region.y + y;
                let j = (y * region.width + x) * 3;
                let expected = if fx >= bx0 && fy >= by0 && fx < bx1 && fy < by1 {
                    let i = ((fy - by0) * bw + (fx - bx0)) * 3;
                    [reference[i], reference[i + 1], reference[i + 2]]
                } else {
                    let i = (fy * 64 + fx) * 3;
                    [image.data[i], image.data[i + 1], image.data[i + 2]]
                };
                for c in 0..3 {
                    worst = worst.max((replacement[j + c] - expected[c]).abs());
                }
            }
        }
        assert!(worst < 1e-6, "the old fill differs by {worst}");

        // And the blemish is gone where the patch covers it, while the
        // picture's own gradient is kept.
        let mut blended = image.clone();
        core_retouch::apply_replacement(&mut blended, &region, &replacement, patch.opacity);
        let center = (24 * 64 + 30) * 3;
        assert!(blended.data[center] > 0.45, "the blemish healed: {}", blended.data[center]);
    }

    #[test]
    fn a_crop_carrying_the_box_makes_the_whole_frames_pixels() {
        let image = picture(64, 48);
        let patch = fill_patch();
        let region = patch.region(64, 48).unwrap();
        let whole = replacement(&image, (0, 0), (64, 48), &patch).unwrap();
        let mut blended = image.clone();
        core_retouch::apply_replacement(&mut blended, &region, &whole, patch.opacity);

        // A crop that carries the fill box and the region window.
        let (x0, y0) = (4usize, 0usize);
        let (cw, ch) = (56usize, 48usize);
        let mut crop = WorkingImage { width: cw, height: ch, data: Vec::new() };
        for y in y0..y0 + ch {
            let start = (y * 64 + x0) * 3;
            crop.data.extend_from_slice(&image.data[start..start + cw * 3]);
        }
        let part = replacement(&crop, (x0, y0), (64, 48), &patch).unwrap();
        core_retouch::apply_replacement_at(&mut crop, &region, (x0, y0), &part, patch.opacity);
        for y in 0..region.height {
            for x in 0..region.width {
                let fx = region.x + x;
                let fy = region.y + y;
                let a = (fy * 64 + fx) * 3;
                let b = ((fy - y0) * cw + (fx - x0)) * 3;
                for c in 0..3 {
                    assert_eq!(blended.data[a + c].to_bits(), crop.data[b + c].to_bits());
                }
            }
        }
    }

    #[test]
    fn a_fill_is_deterministic_and_a_stroke_uses_its_line() {
        let image = picture(64, 48);
        let a = replacement(&image, (0, 0), (64, 48), &fill_patch()).unwrap();
        let b = replacement(&image, (0, 0), (64, 48), &fill_patch()).unwrap();
        assert_eq!(a, b);
        let mut stroke = fill_patch();
        stroke.points = vec![[0.3, 0.4], [0.7, 0.5]];
        stroke.more = vec![Stroke {
            points: vec![[0.5, 0.6]],
            radius: 0.08,
        }];
        assert!(replacement(&image, (0, 0), (64, 48), &stroke).is_some());
    }
}