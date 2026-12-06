// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// S27: a develop that demosaics only the region a 100 % view shows.
//
// The frame is prepared once — levels, white balance, hot pixels, the
// CA correction, the highlight reconstruction and the noise model —
// and that prepared mosaic is cached. A view crops the prepared mosaic
// with a margin from the demosaic and detail-stage radii, demosaics the
// crop, finishes it with the same matrix and profile, and returns the
// interior. Everything frame-global is the whole frame's, so the crop
// is the full develop of that region; the margin covers the stages that
// read only their neighborhood.

use std::sync::Arc;

use greycard_core::develop::{
    DevelopSettings, Prepared, demosaic_prepared, finish, prepare_with,
};
use greycard_core::image::WorkingImage;
use greycard_core::raw::{Orientation, RawFrame, SensorLayout};
use greycard_core::WhitePoint;
use greycard_edit::Edit;

use crate::{GcEngine, GcImage, GcImageData};

/// The demosaic's own neighborhood, pixels: the direction choice and
/// the color interpolation read this far at most.
const DEMOSAIC_HALO: usize = 32;

/// The non-local means' reach: search radius plus the largest patch
/// radius, a margin the denoiser can read.
const DENOISE_REACH: usize = 7 + 8;

/// A crop no larger than this many pixels a side of margin is not
/// worth cutting: the whole frame is cheaper than the guard pages.
const MAX_MARGIN: usize = 1024;

/// The margin a crop needs for `edit` on a `width` by `height` frame:
/// the largest reach of the demosaic, the denoiser, defringe and the
/// three local-contrast radii, plus a small edge allowance. Always a
/// multiple of the mosaic cell so the pattern phase survives the cut.
pub fn crop_margin(edit: &Edit, width: usize, height: usize, cell: usize) -> usize {
    let mut margin = DEMOSAIC_HALO;
    if edit.noise.profiled_runs() {
        margin = margin.max(DENOISE_REACH);
    }
    if edit.lens.defringe {
        margin = margin.max(edit.lens.defringe_radius.ceil() as usize + 2);
    }
    if edit.detail.options().is_some() {
        let (texture, clarity) = greycard_core::develop::local_contrast::radii(width, height);
        let structure = greycard_core::develop::local_contrast::structure_radius(width, height);
        margin = margin.max(texture).max(clarity).max(structure);
    }
    if edit.sharpen.enabled {
        // S38: the capture sharpen is a deconvolution over a kernel, so
        // the crop needs the radius perimeter plus the kernel's border.
        margin = margin.max(edit.sharpen.radius.ceil() as usize + 6);
    }
    let margin = (margin + 4).min(MAX_MARGIN);
    margin.div_ceil(cell) * cell
}

/// M2: the reach a mask's develop-side controls need beyond its edge,
/// on a `width` by `height` frame: the local-contrast radii, the
/// denoiser's, and the defringe's.
fn mask_reach(view: &super::preview::MaskViewData, edit: &Edit, width: usize, height: usize) -> usize {
    let mut reach = 0;
    for a in view
        .set
        .masks
        .iter()
        .filter(|m| m.enabled && m.strength() > 0.0 && m.look.acts_on_develop())
    {
        let look = &a.look;
        if look.texture != 0.0 || look.clarity != 0.0 || look.structure != 0.0 {
            let (texture, clarity) =
                greycard_core::develop::local_contrast::radii(width, height);
            let structure =
                greycard_core::develop::local_contrast::structure_radius(width, height);
            reach = reach.max(texture).max(clarity).max(structure);
        }
        if look.noise > 0.0 {
            reach = reach.max(DENOISE_REACH);
        }
        if look.defringe > 0.0 {
            reach = reach.max(edit.lens.defringe_radius.ceil() as usize + 2);
        }
    }
    reach
}

/// S30: what the prepared-mosaic cache holds and how it behaved.
#[derive(Default, Clone, Copy)]
pub struct PreparedCacheStats {
    pub bytes: u64,
    pub hits: u64,
    pub misses: u64,
    pub evictions: u64,
}

/// The frame prepared once and kept: the whole frame's levels, white
/// balance, hot pixels, CA correction, highlight reconstruction and
/// noise model. A crop demosaics its own region of this, so it cannot
/// measure a different dual threshold or CA fit than the full develop.
///
/// S30: the prepared mosaic is admitted only inside the engine's S22
/// interactive budget. Over it, the crop still runs but the mosaic is
/// not kept, so the next ROI prepares again rather than holding a
/// full-frame buffer the policy did not allow.
fn full_prepared(
    engine: &GcEngine,
    image: &GcImage,
    frame: &RawFrame,
    settings: &DevelopSettings,
) -> Result<Arc<Prepared>, String> {
    let budget = *engine
        .detail_budget
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    let mut cache = image
        .prepared
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    let mut stats = image
        .prepared_stats
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    if let Some(prepared) = cache.as_ref() {
        let bytes = (prepared.samples.capacity() * std::mem::size_of::<f32>()) as u64;
        if budget > 0 && bytes <= budget {
            stats.hits += 1;
            stats.bytes = bytes;
            return Ok(Arc::clone(prepared));
        }
        *cache = None;
        stats.evictions += 1;
        stats.bytes = 0;
    }
    stats.misses += 1;
    let prepared = prepare_with(frame, settings, true, None)
        .map_err(|e| format!("prepare: {e}"))?;
    let arc = Arc::new(prepared);
    let bytes = (arc.samples.capacity() * std::mem::size_of::<f32>()) as u64;
    if budget > 0 && bytes <= budget {
        *cache = Some(Arc::clone(&arc));
        stats.bytes = bytes;
    } else {
        stats.evictions += 1;
        stats.bytes = 0;
    }
    Ok(arc)
}

/// S30: release the prepared mosaic before a full-frame develop or
/// export, where the working and finished pictures need the room.
pub fn release_prepared(image: &GcImage) {
    let mut cache = image
        .prepared
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    if cache.take().is_some() {
        let mut stats = image
            .prepared_stats
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        stats.evictions += 1;
        stats.bytes = 0;
    }
}

/// The edit's white balance applied to a developed crop, as
/// [`super::preview::develop_working`] applies it to the whole frame.
fn shift_white(
    mut image: WorkingImage,
    base: &greycard_core::WhiteBalance,
    target_white: Option<greycard_core::TempTint>,
    profile: Option<&Arc<greycard_core::CameraProfile>>,
) -> WorkingImage {
    use greycard_core::color::{apply3, matrix_rows, white_balance_at, white_shift};
    let (Some(profile), Some(target_white)) = (profile, target_white) else {
        return image;
    };
    let Ok(target) = white_balance_at(profile, target_white) else {
        return image;
    };
    let Some(matrix) = white_shift(
        base.coefficients_f32(),
        matrix_rows(base),
        target.coefficients_f32(),
        matrix_rows(&target),
    ) else {
        return image;
    };
    for px in image.data.chunks_exact_mut(3) {
        let out = apply3(&matrix, [px[0], px[1], px[2]]);
        px.copy_from_slice(&out);
    }
    image
}

/// Develop `image`'s full frame cropped to the working-space rectangle
/// (`x`, `y`, `w`, `h`), and return exactly that rectangle. Only a full
/// open with no geometry is served; the caller checks that.
pub fn develop_crop(
    engine: &GcEngine,
    image: &GcImage,
    edit: &Edit,
    x: usize,
    y: usize,
    w: usize,
    h: usize,
) -> Result<(WorkingImage, Option<greycard_edit::WhiteShift>), String> {
    let GcImageData::Full(frame) = &image.data else {
        return Err("crop develop needs a full open".into());
    };
    if frame.orientation != Orientation::Normal {
        return Err("crop develop needs an unrotated frame".into());
    }
    if !frame.dng.mosaic.is_empty() || !frame.dng.warps.is_empty() {
        return Err("a frame with DNG opcodes is developed whole".into());
    }
    if frame.levels.black_deltas.is_some() {
        return Err("a frame with black deltas is developed whole".into());
    }
    let cell = match &frame.layout {
        SensorLayout::Cfa(pattern) => {
            if pattern.is_xtrans() { 6 } else { 2 }
        }
        _ => 1,
    };
    let settings = DevelopSettings {
        white_point: WhitePoint::AsShot,
        profile: engine
            .profile_override
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone(),
        chromatic_aberration: super::preview::diagnostic_ca(engine),
        hot_pixels: super::preview::diagnostic_hot(engine),
        highlights: super::preview::diagnostic_highlights(engine),
        dual_contrast: super::preview::diagnostic_dual(engine),
        ..DevelopSettings::default()
    };
    let full = full_prepared(engine, image, frame, &settings)?;
    // The prepared picture is the active area, orientation normal, so a
    // working-space pixel is the active area's.
    let (aw, ah) = (full.width, full.height);
    if x + w > aw || y + h > ah {
        return Err("crop is outside the active area".into());
    }
    let view = super::preview::mask_view(engine, aw, ah);
    let margin = if let Some(view) = &view {
        let reach = mask_reach(view, edit, aw, ah);
        let margin = crop_margin(edit, aw, ah, cell).max(reach);
        let margin = (margin + 4).min(MAX_MARGIN);
        margin.div_ceil(cell) * cell
    } else {
        crop_margin(edit, aw, ah, cell)
    };
    let x0 = x.saturating_sub(margin);
    let y0 = y.saturating_sub(margin);
    let x0 = x0 - (x0 % cell);
    let y0 = y0 - (y0 % cell);
    let x1 = (x + w + margin).min(aw);
    let y1 = (y + h + margin).min(ah);
    let cw = x1 - x0;
    let ch = y1 - y0;
    let cpp = if full.pattern.is_some() { 1 } else { 3 };
    let mut samples = Vec::with_capacity(cw * ch * cpp);
    for row in y0..y0 + ch {
        let start = (row * aw + x0) * cpp;
        samples.extend_from_slice(&full.samples[start..start + cw * cpp]);
    }
    let cropped = Prepared {
        samples,
        width: cw,
        height: ch,
        pattern: full.pattern.as_ref().map(|p| p.shifted(x0, y0)),
        gains: full.gains,
        white_balance: full.white_balance.clone(),
        noise: full.noise.clone(),
        ceiling: full.ceiling,
        headroom: full.headroom,
        ca_reference: None,
        highlights: full.highlights.clone(),
        segments: full.segments.clone(),
        chromatic_aberration: full.chromatic_aberration,
        hot_pixels: full.hot_pixels,
        sharpen_radius: full.sharpen_radius,
        demosaic: full.demosaic,
        orientation: Orientation::Normal,
        monochrome: full.monochrome,
        clip_codes: None,
    };
    let (rgb, dual, denoise) = demosaic_prepared(&cropped, &settings)
        .map_err(|e| format!("crop demosaic: {e}"))?;
    let developed = finish(cropped, rgb, dual, denoise, &settings)
        .map_err(|e| format!("crop finish: {e}"))?;
    let profile = greycard_core::color::profile_from_frame(frame).ok().map(Arc::new);
    let picture = shift_white(
        developed.image,
        &developed.white_balance,
        match edit.white_balance.white_point() {
            WhitePoint::TempTint(t) => Some(t),
            _ => None,
        },
        profile.as_ref(),
    );
    // S33: the crop develop shares the whole develop's ACROS filter, so
    // a 100 % view of an ACROS frame carries the same scene-linear gain.
    let mono_filter = engine
        .fujifilm
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .mono_filter;
    let picture = super::preview::apply_mono_filter(&picture, mono_filter).unwrap_or(picture);
    // M2: the develop-side masks read the frame's own coordinates; the
    // padded crop carries the stages' reach, and the interior returns.
    let base_lift = *engine
        .base_lift
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    let picture = super::preview::apply_detail_stages_for_frame(
        &picture,
        edit,
        Some((aw, ah)),
        view.as_deref(),
        base_lift,
        (x0, y0),
        (aw, ah),
        // A full-resolution crop sharpens like the whole frame; the
        // margin above carries the deconvolution's reach.
        true,
    )?;
    let ox = x - x0;
    let oy = y - y0;
    if ox + w > picture.width || oy + h > picture.height {
        return Err("crop develop produced a short region".into());
    }
    let white = profile
        .as_ref()
        .map(|p| greycard_edit::WhiteShift::new((**p).clone(), &developed.white_balance));
    Ok((super::preview::crop_region(&picture, ox, oy, w, h), white))
}