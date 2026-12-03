// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// The neutral develop behind `gc_preview`: the edit's white balance
// (in the develop for a full open, as a working-space matrix for a
// reduced one), the geometry, a resize to the caller's target, and the
// finish — with the Fujifilm stage attached when the edit's extra
// block asks for it and its LUT is cached. Nothing here writes outside
// the caller's buffer.

use std::sync::Arc;

use greycard_core::color::{apply3, matrix_rows, white_balance_at, white_shift};
use greycard_core::develop::reduced::develop_reduced;
use greycard_core::develop::DevelopSettings;
use greycard_core::image::WorkingImage;
use greycard_core::{WhitePoint};
use greycard_edit::Edit;
use greycard_render::finish::{finish_with, Baked, Baseline, Source};
use greycard_render::fujifilm::{working_to_srgb_rows, FujifilmFinish};
use greycard_render::geometry;
use greycard_render::lanczos::resize;

use crate::{GcEngine, GcImage, GcImageData};

/// What the edit JSON's `fujifilm` block asks of the finish.
#[derive(Clone, Copy, Default)]
pub struct FujifilmRequest {
    pub active: bool,
    pub kind: u32,
    pub strength: f32,
    pub preserve_hue: bool,
}

/// Read the extra fields of the edit JSON the mapper writes beside
/// GreyCard's own: the Fujifilm block and Fujify's base lift.
pub fn parse_fujifilm(value: &serde_json::Value) -> (FujifilmRequest, f32) {
    let base_lift = value
        .get("base_lift_ev")
        .and_then(|v| v.as_f64())
        .filter(|v| v.is_finite())
        .unwrap_or(0.0) as f32;
    let Some(film) = value.get("fujifilm") else {
        return (FujifilmRequest::default(), base_lift);
    };
    let kind = film
        .get("lut_kind")
        .and_then(|v| v.as_u64())
        .unwrap_or(0) as u32;
    let strength = film
        .get("strength")
        .and_then(|v| v.as_f64())
        .unwrap_or(0.0) as f32;
    let preserve_hue = film
        .get("preserve_hue")
        .and_then(|v| v.as_bool())
        .unwrap_or(false);
    // Neutral (0) and F-Log2 Flat (1) carry no table; the official
    // profiles are 2 through 11.
    let active = strength > 0.0 && (2..=11).contains(&kind);
    (
        FujifilmRequest {
            active,
            kind,
            strength: strength.clamp(0.0, 1.0),
            preserve_hue,
        },
        base_lift,
    )
}

/// Develop `image` at the engine's edit and write sRGB BGRA8 into a
/// new buffer of `target` pixels.
pub fn render(engine: &GcEngine, image: &GcImage, target: (u32, u32)) -> Result<Vec<u8>, String> {
    let edit: Edit = engine
        .edit
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .clone()
        .unwrap_or_default();
    let fujifilm = *engine
        .fujifilm
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    let base_lift = *engine
        .base_lift
        .lock()
        .unwrap_or_else(|e| e.into_inner());

    let working = match &image.data {
        GcImageData::Full(frame) => {
            let settings = DevelopSettings {
                white_point: edit.white_balance.white_point(),
                ..DevelopSettings::default()
            };
            let reduced =
                develop_reduced(frame, &settings, None).map_err(|e| format!("develop: {e}"))?;
            reduced.developed.image
        }
        GcImageData::Reduced {
            image,
            base,
            profile,
            ..
        } => {
            let mut picture = image.clone();
            if let (Some(profile), WhitePoint::TempTint(target_white)) =
                (profile, edit.white_balance.white_point())
            {
                if let Ok(target) = white_balance_at(profile, target_white) {
                    if let Some(matrix) = white_shift(
                        base.coefficients_f32(),
                        matrix_rows(base),
                        target.coefficients_f32(),
                        matrix_rows(&target),
                    ) {
                        for px in picture.data.chunks_exact_mut(3) {
                            let out = apply3(&matrix, [px[0], px[1], px[2]]);
                            px.copy_from_slice(&out);
                        }
                    }
                }
            }
            picture
        }
        GcImageData::Metadata => {
            return Err("metadata-only open has no pixels to preview".into());
        }
    };

    let working = geometry::apply(&working, &edit.geometry)
        .map_err(|e| format!("geometry: {e}"))?;

    let (tw, th) = (target.0 as usize, target.1 as usize);
    if tw == 0 || th == 0 {
        return Err("target size must be non-zero".into());
    }
    let working = if (working.width, working.height) != (tw, th) {
        let data = resize(&working.data, working.width, working.height, 3, tw, th);
        WorkingImage::from_data(tw, th, data).map_err(|e| e.to_string())?
    } else {
        working
    };

    // The anchor: the scene white, no body baseline, with Fujify's own
    // absolute exposure (its base lift) added as the light's.
    let mut baked = Baked::global(&edit, Source::Scene(Baseline::of_stops(0.0)));
    baked.light.exposure += base_lift;
    if fujifilm.active {
        let lut = {
            let luts = engine.luts.lock().unwrap_or_else(|e| e.into_inner());
            luts.get(&fujifilm.kind)
                .cloned()
                .ok_or_else(|| "no LUT cached for the edit's profile".to_string())?
        };
        let finish = FujifilmFinish::new(lut, fujifilm.strength, fujifilm.preserve_hue);
        baked = baked.with_fujifilm(Some(Arc::new(finish)));
    }

    let to_out = working_to_srgb_rows();
    let encoded = finish_with(
        &working,
        None,
        &baked,
        &[],
        |x, y| (x as f32, y as f32),
        |_, _| (0.0, None),
        None,
        None,
        None,
        &to_out,
        |v| v.clamp(0.0, 1.0),
    );

    let mut bgra = vec![0u8; tw * th * 4];
    for (pixel, px) in encoded.chunks_exact(3).enumerate() {
        let o = pixel * 4;
        bgra[o] = to8(px[2]);
        bgra[o + 1] = to8(px[1]);
        bgra[o + 2] = to8(px[0]);
        bgra[o + 3] = 255;
    }
    Ok(bgra)
}

#[inline]
fn to8(v: f32) -> u8 {
    (v.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}