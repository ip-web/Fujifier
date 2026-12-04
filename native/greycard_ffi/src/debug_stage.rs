// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// Diagnostic only (S19): run one develop stage over a caller-owned
// interleaved f32 RGB working-space buffer. The app never calls this.
// Stage 0 copies the buffer through the same WorkingImage allocation as
// the local-contrast and defringe stages, so a caller can subtract the
// copy baseline from their timings and peak memory.

use greycard_core::develop::defringe::{self, DefringeOptions};
use greycard_core::develop::dehaze::{self, DehazeOptions};
use greycard_core::develop::denoise::{self, DenoiseMethod, DenoiseOptions, Strength};
use greycard_core::develop::local_contrast::{self, LocalContrastOptions};
use greycard_core::develop::noise::NoiseModel;
use greycard_core::image::WorkingImage;
use greycard_edit::bw::{BlackWhite, Filter};
use greycard_edit::color::Color;
use greycard_edit::curve::{self, color_shift, Curves};
use greycard_edit::geometry::Geometry;
use greycard_edit::grain::{Grain, Kind};
use greycard_edit::grading::{Grading, Wheel};
use greycard_edit::mixer::Mixer;
use greycard_edit::tint::Tint;
use greycard_edit::vignette::{Place, Vignette};
use greycard_render::finish::{mix_with, shade_by};
use greycard_render::fujifilm::apply_color_chrome;
use greycard_render::geometry;
use greycard_render::output_sharpen::{self, Params};

pub const STAGE_COPY: u32 = 0;
pub const STAGE_TEXTURE: u32 = 1;
pub const STAGE_CLARITY: u32 = 2;
pub const STAGE_STRUCTURE: u32 = 3;
pub const STAGE_DEFRINGE: u32 = 4;
pub const STAGE_DENOISE: u32 = 5;
pub const STAGE_OUTPUT_SHARPEN: u32 = 6;
/// S21: the post-LUT stages, over sRGB-encoded f32 [0..1].
pub const STAGE_CURVE: u32 = 7;
pub const STAGE_VIGNETTE: u32 = 8;
pub const STAGE_GRAIN: u32 = 9;
/// S32: dehaze on the working picture, and the two display passes the
/// scene controls map to (black and white in the scene Oklab pass,
/// grading in the encoded colour shift).
pub const STAGE_DEHAZE: u32 = 10;
pub const STAGE_OKLAB_BW: u32 = 11;
pub const STAGE_GRADING: u32 = 12;
/// S32.4: straighten and keystone through the render's own geometry.
pub const STAGE_GEOMETRY: u32 = 13;
/// S33: the ACROS colour filter's working-space matrix on the developed
/// picture, and the Color Chrome / FX Blue op on encoded values.
pub const STAGE_MONO_FILTER: u32 = 14;
pub const STAGE_COLOR_CHROME: u32 = 15;

#[repr(C)]
pub struct GcDebugStageDesc {
    pub struct_size: u32,
    pub abi_version: u32,
    pub width: u32,
    pub height: u32,
    pub stage: u32,
    pub amount: f32,
    pub radius: f32,
    pub reserved: u32,
}

pub fn apply_stage(desc: &GcDebugStageDesc, buffer: &mut [f32]) -> Result<(), String> {
    let width = desc.width as usize;
    let height = desc.height as usize;
    if width == 0 || height == 0 || buffer.len() != width * height * 3 {
        return Err("stage buffer size does not match width x height x 3".into());
    }

    let amount = desc.amount.clamp(-1.0, 3.0);
    match desc.stage {
        STAGE_COPY => {
            let image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            buffer.copy_from_slice(&image.data);
        }
        STAGE_TEXTURE | STAGE_CLARITY | STAGE_STRUCTURE => {
            let mut image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            let options = LocalContrastOptions {
                texture: if desc.stage == STAGE_TEXTURE { amount } else { 0.0 },
                clarity: if desc.stage == STAGE_CLARITY { amount } else { 0.0 },
                structure: if desc.stage == STAGE_STRUCTURE { amount } else { 0.0 },
            };
            local_contrast::local_contrast(&mut image, &options, f32::INFINITY);
            buffer.copy_from_slice(&image.data);
        }
        STAGE_DEFRINGE => {
            let mut image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            let mut options = DefringeOptions::default();
            options.purple.amount = amount.clamp(0.0, 1.0);
            options.green.amount = amount.clamp(0.0, 1.0);
            defringe::defringe(&mut image, &options);
            buffer.copy_from_slice(&image.data);
        }
        STAGE_DENOISE => {
            let model = NoiseModel {
                a: [1e-4; 3],
                b: [1e-6; 3],
            };
            let options = DenoiseOptions {
                method: DenoiseMethod::Wavelets,
                strength: Strength::Fixed(amount.max(0.1)),
                ..Default::default()
            };
            denoise::denoise_picture(buffer, width, height, &model, &options, false)
                .map_err(|e| e.to_string())?;
        }
        STAGE_OUTPUT_SHARPEN => {
            let colors = unsafe {
                std::slice::from_raw_parts_mut(buffer.as_mut_ptr() as *mut [f32; 3], width * height)
            };
            let params = Params {
                amount: amount.clamp(0.0, 2.0),
                sigma: desc.radius.clamp(0.5, 3.0),
                threshold: 0.01,
                hold: false,
            };
            output_sharpen::sharpen(colors, width, height, &params);
        }
        STAGE_CURVE => {
            // A master curve with a parametric lift and a soft toe: a
            // nontrivial 256-entry bake over the encoded picture.
            let curves = Curves {
                rgb: vec![[0.0, 0.0], [0.25, 0.20], [0.75, 0.82], [1.0, 1.0]],
                ..Curves::default()
            };
            let lut = curves.bake();
            for px in buffer.chunks_exact_mut(3) {
                for c in 0..3 {
                    px[c] = curve::lookup(&lut, c, px[c].clamp(0.0, 1.0));
                }
            }
        }
        STAGE_VIGNETTE => {
            let vignette = Vignette {
                enabled: true,
                amount: amount.clamp(-2.0, 0.0),
                midpoint: 0.5,
                feather: 0.5,
                roundness: 0.0,
                place: Place::Display,
            };
            let aspect = width as f32 / height.max(1) as f32;
            for (i, px) in buffer.chunks_exact_mut(3).enumerate() {
                let (x, y) = (i % width, i / width);
                let fx = (x as f32 + 0.5) / width as f32;
                let fy = (y as f32 + 0.5) / height as f32;
                let out = Vignette::shown(
                    [px[0], px[1], px[2]],
                    vignette.amount * vignette.at(fx, fy, aspect),
                );
                px.copy_from_slice(&out);
            }
        }
        STAGE_GRAIN => {
            let grain = Grain {
                enabled: true,
                amount: amount.clamp(0.0, 2.0),
                size: 0.5,
                roughness: 0.5,
                kind: Kind::Cubic,
            };
            let aspect = width as f32 / height.max(1) as f32;
            for (i, px) in buffer.chunks_exact_mut(3).enumerate() {
                let (x, y) = (i % width, i / width);
                let fx = (x as f32 + 0.5) / width as f32;
                let fy = (y as f32 + 0.5) / height as f32;
                let out = Grain::apply(grain.at(fx, fy, aspect), [px[0], px[1], px[2]]);
                px.copy_from_slice(&out);
            }
        }
        STAGE_DEHAZE => {
            let mut image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            dehaze::dehaze(&mut image, &DehazeOptions { amount });
            buffer.copy_from_slice(&image.data);
        }
        STAGE_OKLAB_BW => {
            // The scene Oklab pass with the black-and-white conversion
            // on, as the finish runs it: a red contrast filter at the
            // amount's strength on the band weights.
            let mixer = Mixer::default();
            let color = Color::default();
            let bw = BlackWhite {
                enabled: true,
                weights: Filter::Red.weights(),
                strength: amount.clamp(0.0, 3.0).max(0.1),
            };
            for px in buffer.chunks_exact_mut(3) {
                let out = mix_with(
                    [px[0], px[1], px[2]],
                    &mixer,
                    &color,
                    &bw,
                    &Tint::OFF,
                    None,
                );
                px.copy_from_slice(&out);
            }
        }
        STAGE_GRADING => {
            // Grading is baked into the curves' colour shift; the
            // pixels are the linear working picture the finish shades.
            let grading = Grading {
                enabled: true,
                shadows: Wheel {
                    hue: 30.0,
                    saturation: amount.clamp(0.0, 1.0),
                },
                midtones: Wheel::default(),
                highlights: Wheel {
                    hue: 220.0,
                    saturation: 0.5 * amount.clamp(0.0, 1.0),
                },
                balance: 0.0,
            };
            let curves = Curves::default().bake_with(&grading);
            for px in buffer.chunks_exact_mut(3) {
                let graded = shade_by(
                    [px[0].clamp(0.0, 1.0), px[1].clamp(0.0, 1.0), px[2].clamp(0.0, 1.0)],
                    |l| color_shift(&curves, l),
                );
                px.copy_from_slice(&graded);
            }
        }
        STAGE_GEOMETRY => {
            // The render's own straighten/keystone, including its fit to
            // the turned source. The fitted frame can be smaller than the
            // caller's buffer; the leading pixels are the result, and the
            // rest of the buffer is left as it was.
            let image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            let shaped = {
                let g = Geometry {
                    angle: amount.clamp(-45.0, 45.0),
                    vertical: desc.radius.clamp(-40.0, 40.0),
                    ..Geometry::default()
                };
                geometry::apply(&image, &g).map_err(|e| e.to_string())?
            };
            let n = buffer.len().min(shaped.data.len());
            buffer[..n].copy_from_slice(&shaped.data[..n]);
        }
        STAGE_MONO_FILTER => {
            // The develop's ACROS filter: the real helper clones the
            // borrowed picture, so its timing and peak include that copy.
            let image = WorkingImage::from_data(width, height, buffer.to_vec())
                .map_err(|e| e.to_string())?;
            let filter = if (1.0..=3.0).contains(&amount) {
                amount as u32
            } else {
                1
            };
            let filtered = crate::preview::apply_mono_filter(&image, filter)
                .ok_or("the mono filter matrix is active")?;
            buffer.copy_from_slice(&filtered.data);
        }
        STAGE_COLOR_CHROME => {
            // Color Chrome on values already in the sRGB encoding (the
            // LUT output is where the finish runs it). Strong at the
            // amount's strength, FX Blue at the amount of a second pass
            // is not needed for cost: both loops are in one call.
            let chrome = amount.clamp(0.0, 1.0);
            for px in buffer.chunks_exact_mut(3) {
                let out = apply_color_chrome(
                    [px[0].clamp(0.0, 1.0), px[1].clamp(0.0, 1.0), px[2].clamp(0.0, 1.0)],
                    chrome,
                    0.5 * chrome,
                );
                px.copy_from_slice(&out);
            }
        }
        _ => return Err(format!("unknown stage {}", desc.stage)),
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn desc(width: u32, height: u32, stage: u32, amount: f32) -> GcDebugStageDesc {
        GcDebugStageDesc {
            struct_size: std::mem::size_of::<GcDebugStageDesc>() as u32,
            abi_version: 1,
            width,
            height,
            stage,
            amount,
            radius: 1.2,
            reserved: 0,
        }
    }

    fn high_frequency_std(buffer: &[f32], width: usize, height: usize) -> f32 {
        let mut sum = 0.0f64;
        let mut count = 0usize;
        for y in 1..height - 1 {
            for x in 1..width - 1 {
                let i = (y * width + x) * 3;
                let mut mean = 0.0f32;
                for yy in y - 1..=y + 1 {
                    for xx in x - 1..=x + 1 {
                        let j = (yy * width + xx) * 3;
                        mean += buffer[j];
                    }
                }
                mean /= 9.0;
                let d = buffer[i] - mean;
                sum += (d * d) as f64;
                count += 1;
            }
        }
        (sum / count as f64).sqrt() as f32
    }

    #[test]
    fn copy_stage_round_trips_the_caller_buffer() {
        let mut buffer = vec![0.18f32; 16 * 8 * 3];
        buffer[7] = 0.42;
        let before = buffer.clone();
        apply_stage(&desc(16, 8, STAGE_COPY, 0.0), &mut buffer).unwrap();
        assert_eq!(before, buffer);
    }

    #[test]
    fn texture_lifts_a_fine_grating() {
        let (w, h) = (64usize, 32usize);
        let mut buffer = vec![0.0f32; w * h * 3];
        for y in 0..h {
            for x in 0..w {
                let v = 0.18 * (1.0 + 0.08 * (std::f32::consts::TAU * x as f32 / 8.0).sin());
                let i = (y * w + x) * 3;
                buffer[i] = v;
                buffer[i + 1] = v;
                buffer[i + 2] = v;
            }
        }
        let before = high_frequency_std(&buffer, w, h);
        apply_stage(&desc(w as u32, h as u32, STAGE_TEXTURE, 0.8), &mut buffer).unwrap();
        let after = high_frequency_std(&buffer, w, h);
        assert!(after > before * 1.2, "texture {before} -> {after}");
    }

    #[test]
    fn denoise_reduces_a_noisy_flat_field() {
        let (w, h) = (64usize, 64usize);
        let mut buffer = vec![0.18f32; w * h * 3];
        let mut seed = 0x1234_5678u32;
        for v in buffer.iter_mut() {
            seed = seed.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            let n = ((seed >> 8) as f32 / 16_777_215.0 - 0.5) * 0.08;
            *v += n;
        }
        let before = high_frequency_std(&buffer, w, h);
        apply_stage(&desc(w as u32, h as u32, STAGE_DENOISE, 2.5), &mut buffer).unwrap();
        let after = high_frequency_std(&buffer, w, h);
        assert!(after < before * 0.95, "denoise {before} -> {after}");
    }

    #[test]
    fn dehaze_lifts_a_dark_field_when_haze_is_put_in() {
        let (w, h) = (32usize, 16usize);
        let mut buffer = vec![0.0f32; w * h * 3];
        for (i, px) in buffer.chunks_exact_mut(3).enumerate() {
            let v = 0.05 + 0.02 * ((i % 7) as f32 / 6.0);
            px.copy_from_slice(&[v, v * 0.9, v * 0.8]);
        }
        let before: f32 = buffer.iter().sum::<f32>() / buffer.len() as f32;
        apply_stage(&desc(w as u32, h as u32, STAGE_DEHAZE, -1.0), &mut buffer).unwrap();
        let after: f32 = buffer.iter().sum::<f32>() / buffer.len() as f32;
        assert!(after > before * 1.05, "haze in {before} -> {after}");
    }

    #[test]
    fn black_and_white_lifts_red_above_blue() {
        let mut buffer = vec![0.0f32; 2 * 3];
        buffer[0..3].copy_from_slice(&[0.8, 0.05, 0.05]);
        buffer[3..6].copy_from_slice(&[0.05, 0.05, 0.8]);
        apply_stage(&desc(2, 1, STAGE_OKLAB_BW, 1.0), &mut buffer).unwrap();
        assert!(buffer[0] > buffer[3] * 1.2, "red {} blue {}", buffer[0], buffer[3]);
        assert!((buffer[0] - buffer[1]).abs() < 1e-4, "not neutral: {buffer:?}");
    }

    #[test]
    fn grading_tints_a_grey_working_pixel() {
        let mut buffer = vec![0.18f32; 16 * 3];
        apply_stage(&desc(16, 1, STAGE_GRADING, 1.0), &mut buffer).unwrap();
        let mut spread = 0.0f32;
        for px in buffer.chunks_exact(3) {
            let hi = px[0].max(px[1]).max(px[2]);
            let lo = px[0].min(px[1]).min(px[2]);
            spread = spread.max(hi - lo);
        }
        assert!(spread > 0.002, "grading left the grey neutral: {spread}");
    }

    #[test]
    fn mono_filter_lifts_red_over_blue() {
        let mut buffer = vec![0.0f32; 2 * 3];
        buffer[0..3].copy_from_slice(&[0.8, 0.05, 0.05]);
        buffer[3..6].copy_from_slice(&[0.05, 0.05, 0.8]);
        apply_stage(&desc(2, 1, STAGE_MONO_FILTER, 1.0), &mut buffer).unwrap();
        assert!(buffer[0] > buffer[3] * 1.2, "red {} blue {}", buffer[0], buffer[3]);
    }

    #[test]
    fn color_chrome_keeps_a_grey_and_moves_blue() {
        let mut buffer = vec![0.42f32; 3];
        apply_stage(&desc(1, 1, STAGE_COLOR_CHROME, 1.0), &mut buffer).unwrap();
        for v in &buffer {
            assert!((v - 0.42).abs() < 1e-6, "a grey moved: {buffer:?}");
        }

        let mut blue = vec![0.2f32, 0.4, 0.8];
        apply_stage(&desc(1, 1, STAGE_COLOR_CHROME, 1.0), &mut blue).unwrap();
        assert!(blue[2] < 0.8, "{blue:?}");
    }

    #[test]
    fn geometry_resamples_and_copies_the_fitted_frame() {
        let (w, h) = (64usize, 48usize);
        let before: Vec<f32> = (0..w * h * 3)
            .map(|i| (i % 97) as f32 / 97.0)
            .collect();
        let mut buffer = before.clone();
        let mut d = desc(w as u32, h as u32, STAGE_GEOMETRY, 10.0);
        d.radius = 12.0;
        apply_stage(&d, &mut buffer).unwrap();
        let changed = buffer
            .iter()
            .zip(before.iter())
            .filter(|(a, b)| (*a - *b).abs() > 1e-6)
            .count();
        assert!(changed > buffer.len() / 4, "geometry changed {changed} values");
    }
}