// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// The develop behind `gc_preview`: the edit's white balance (in the
// develop for the first full open, as a working-space matrix after it),
// the geometry, an ROI crop, a resize to the caller's target, and the
// finish — with the Fujifilm stage attached when the edit's extra block
// asks for it and its LUT is cached. Nothing here writes outside the
// caller's buffer.
//
// A full open's demosaic runs once and is kept, so a finish-only edit
// reuses it. A reduced open already holds its binned picture and applies
// only the white shift. The diagnostic exports (`gc_debug_linear`,
// `gc_debug_finish`) use the same develop and finish helpers.

use std::hash::{Hash, Hasher};
use std::sync::Arc;

use greycard_core::color::{
    apply3, invert3, matrix_rows, profile_from_frame, white_balance_at, white_shift,
};
use greycard_core::develop::defringe::{self, DefringeOptions};
use greycard_core::develop::lens::{self as lens_stage, LensCorrection};
use greycard_core::raw::{Orientation, RawFrame};
use greycard_edit::{Edit, LensChoice};
use greycard_lens::{Database, Pick, Profile, Wanted};
use greycard_core::develop::dehaze;
use greycard_core::develop::denoise::{self, DenoiseOptions, Strength};
use greycard_core::develop::local_contrast;
use greycard_core::develop::noise::estimate_picture_noise;
use greycard_core::develop::reduced::develop_reduced_by;
use greycard_core::develop::DevelopSettings;
use greycard_core::image::WorkingImage;
use greycard_core::WhitePoint;
use greycard_edit::geometry::Geometry;
use greycard_render::finish::{finish_with, Baked, Baseline, Source};
use greycard_render::fujifilm::{working_to_srgb_rows, FujifilmFinish};
use greycard_render::geometry;
use greycard_render::lanczos::resize;

use crate::{CachedDevelop, GcEngine, GcImage, GcImageData};

/// S-L2: what a lens database is asked of a file. Kept with the open
/// image, because a reduced open drops the frame that carries it.
#[derive(Clone)]
pub struct LensIdentity {
    pub make: String,
    pub model: String,
    pub shot: greycard_core::raw::Shot,
    pub raw: bool,
    pub orientation: Orientation,
}

impl LensIdentity {
    pub fn of(frame: &RawFrame) -> Self {
        Self {
            make: frame.make.clone(),
            model: frame.model.clone(),
            shot: frame.shot.clone(),
            raw: true,
            orientation: frame.orientation,
        }
    }

    pub(crate) fn tuple(&self) -> (&str, &str, &greycard_core::raw::Shot, bool) {
        (&self.make, &self.model, &self.shot, self.raw)
    }
}

/// How a file's lens name met a database entry.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum MatchQuality {
    Exact,
    Approximate,
    FromBody,
    None,
}

/// What a database made of a file, for the UI and for the automatic
/// gate: an approximate name is reported but never corrected without
/// the user's pick.
pub struct LensReport {
    pub camera: Option<String>,
    pub lens: Option<String>,
    pub quality: MatchQuality,
    pub offers: (bool, bool, bool),
}

/// The automatic match for a file: the body, the lens, and how close
/// the name was. `None` when no database is loaded.
pub fn resolve_from_file(db: &Database, identity: &LensIdentity) -> LensReport {
    let (make, model, shot, raw) = identity.tuple();
    let lookup = db.lookup_shot(make, model, shot, raw);
    let quality = match (lookup.lens, lookup.from_body) {
        (Some(_), true) => MatchQuality::FromBody,
        (Some(lens), false) => {
            let named = shot.lens_model.as_deref().unwrap_or("");
            if name_is_exact(named, lens) {
                MatchQuality::Exact
            } else {
                MatchQuality::Approximate
            }
        }
        (None, _) => MatchQuality::None,
    };
    let offers = lookup.lens.map_or((false, false, false), |lens| {
        (
            !lens.distortion.is_empty(),
            !lens.tca.is_empty(),
            !lens.vignetting.is_empty(),
        )
    });
    LensReport {
        camera: lookup.camera.map(|c| c.models[0].clone()),
        lens: lookup.lens.map(|l| l.name().to_string()),
        quality,
        offers,
    }
}

/// Whether a file's lens name is the database entry's exactly: the
/// same tokens in the same order, the maker's dropped. The matcher's
/// score accepts a name sharing a word or two (`DG DN` as `DG HSM`),
/// which is why the automatic correction does not.
pub fn name_is_exact(lens_model: &str, lens: &greycard_lens::Lens) -> bool {
    use greycard_lens::matching::{score, tokens};
    let mut file = tokens(lens_model);
    let mut db = tokens(lens.name());
    let makers: Vec<Vec<String>> = lens.makers().map(tokens).collect();
    for maker in &makers {
        file.retain(|t| !maker.contains(t));
        db.retain(|t| !maker.contains(t));
    }
    match score(&file, &db) {
        Some(s) => s >= 0.999,
        None => false,
    }
}

/// The profile an automatic (from-file) correction may use, or none:
/// a named lens must be an exact match; a compact's fixed lens taken
/// from the body is allowed.
pub(crate) fn automatic_correction(
    db: &Database,
    identity: &LensIdentity,
    size: (usize, usize),
) -> Option<LensCorrection> {
    let (make, model, shot, raw) = identity.tuple();
    let lookup = db.lookup_shot(make, model, shot, raw);
    let lens = lookup.lens?;
    if !lookup.from_body {
        let named = shot.lens_model.as_deref().unwrap_or("");
        if !name_is_exact(named, lens) {
            return None;
        }
    }
    let profile = Profile {
        lens,
        camera: lookup.camera,
        from_body: lookup.from_body,
    };
    Some(
        profile
            .correction(size.0, size.1, shot, Wanted::ALL)
            .oriented(identity.orientation),
    )
}

/// The corrections the edit asks of the lens for a picture `size`,
/// combining the profile with the manual values. Empty for an edit
/// that wants none, a missing database, or an approximate automatic
/// match.
pub fn corrections_for(
    engine: &GcEngine,
    identity: &LensIdentity,
    edit: &Edit,
    size: (usize, usize),
) -> Vec<LensCorrection> {
    if !edit.lens.enabled {
        return Vec::new();
    }
    let db = engine
        .database
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .clone();
    let profile_dir = engine
        .profile_dir
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .clone();
    let profile = match db.as_deref() {
        None => None,
        Some(db) => match &edit.lens.chosen {
            LensChoice::FromFile => automatic_correction(db, identity, size),
            LensChoice::Database(name) => greycard_lens::picked_correction(
                Some(db),
                identity.tuple(),
                Pick::Named(name),
                size,
                identity.orientation,
            ),
            LensChoice::Lcp(file) => match profile_dir
                .as_deref()
                .and_then(|dir| greycard_lens::lcp::path_in(dir, file))
            {
                Some(path) => greycard_lens::picked_correction(
                    Some(db),
                    identity.tuple(),
                    Pick::Adobe(&path),
                    size,
                    identity.orientation,
                ),
                None => None,
            },
        },
    };
    edit.lens.corrections(profile)
}

/// The developed picture with the edit's lens corrections, when it
/// asks for any.
pub fn apply_lens(
    engine: &GcEngine,
    image: &GcImage,
    edit: &Edit,
    picture: &WorkingImage,
) -> Option<WorkingImage> {
    let corrections = corrections_for(
        engine,
        &image.identity,
        edit,
        (picture.width, picture.height),
    );
    if corrections.is_empty() {
        return None;
    }
    let mut out = picture.clone();
    for c in corrections {
        out = lens_stage::correct(&out, &c).0;
    }
    Some(out)
}

/// Whether the lens section moves or shades a pixel for this image.
pub fn lens_acts(engine: &GcEngine, image: &GcImage, edit: &Edit) -> bool {
    if !edit.lens.enabled {
        return false;
    }
    if edit.lens.manual != 0.0 || edit.lens.manual_ca().is_some() {
        return true;
    }
    !corrections_for(engine, &image.identity, edit, (3, 2)).is_empty()
}

/// What the edit JSON's `fujifilm` block asks of the finish.
#[derive(Clone, Copy, Default)]
pub struct FujifilmRequest {
    pub active: bool,
    pub kind: u32,
    pub strength: f32,
    pub preserve_hue: bool,
    /// The ACROS colour filter: 0 none, 1 red, 2 yellow, 3 green. It is
    /// Fujify's linear-sRGB gain, hosted as a scene-linear matrix; zero
    /// for every profile but ACROS.
    pub mono_filter: u32,
    /// Color Chrome strength (Weak 0.5 × 0.437, Strong 0.437), applied
    /// on the display-encoded LUT output after the strength blend.
    pub color_chrome: f32,
    /// FX Blue strength (Weak 0.5, Strong 1.0), after Color Chrome.
    pub fx_blue: f32,
}

/// The official ACROS LUT kind (`FilmProfileId.Acros` in the app).
pub const ACROS_KIND: u32 = 11;

/// Linear-sRGB gains of Fujify's ACROS filters
/// (`RawPhotoRenderEngine` Stage A.1).
pub fn mono_filter_gains(mono_filter: u32) -> Option<[f32; 3]> {
    match mono_filter {
        1 => Some([1.50, 0.80, 0.40]),
        2 => Some([1.20, 1.10, 0.50]),
        3 => Some([0.70, 1.25, 0.70]),
        _ => None,
    }
}

/// The filter in GreyCard's working space: the working space is linear
/// Rec.2020 while Fujify's gains are linear sRGB, so the exact host is
/// `M(2020→sRGB) · diag(g) · M(sRGB→2020)`, one matrix per filter.
pub fn mono_filter_matrix(mono_filter: u32) -> Option<[[f32; 3]; 3]> {
    let gains = mono_filter_gains(mono_filter)?;
    let to_srgb = working_to_srgb_rows();
    let from_srgb = invert3(to_srgb)?;
    let mut matrix = [[0.0f32; 3]; 3];
    for (i, row) in matrix.iter_mut().enumerate() {
        for (j, slot) in row.iter_mut().enumerate() {
            let mut sum = 0.0;
            for k in 0..3 {
                sum += from_srgb[i][k] * gains[k] * to_srgb[k][j];
            }
            *slot = sum;
        }
    }
    Some(matrix)
}

/// The developed picture with the ACROS filter's gain, or a borrow of
/// the caller's picture when the filter is off.
pub(crate) fn apply_mono_filter(image: &WorkingImage, mono_filter: u32) -> Option<WorkingImage> {
    let matrix = mono_filter_matrix(mono_filter)?;
    let mut out = image.clone();
    for px in out.data.chunks_exact_mut(3) {
        let v = apply3(&matrix, [px[0], px[1], px[2]]);
        px.copy_from_slice(&v);
    }
    Some(out)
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
    let mono_filter = film
        .get("mono_filter")
        .and_then(|v| v.as_u64())
        .unwrap_or(0) as u32;
    // Neutral (0) and F-Log2 Flat (1) carry no table; the official
    // profiles are 2 through 11. The ACROS filter is only Fujify's with
    // the ACROS LUT; every other kind ignores it.
    let active = strength > 0.0 && (2..=11).contains(&kind);
    let mono_filter = if kind == ACROS_KIND && (1..=3).contains(&mono_filter) {
        mono_filter
    } else {
        0
    };
    let (color_chrome, fx_blue) = film
        .get("color_chrome")
        .filter(|v| v.is_object())
        .map(|v| {
            (
                v.get("strength").and_then(|x| x.as_f64()).unwrap_or(0.0) as f32,
                v.get("fx_blue").and_then(|x| x.as_f64()).unwrap_or(0.0) as f32,
            )
        })
        .unwrap_or((0.0, 0.0));
    (
        FujifilmRequest {
            active,
            kind,
            strength: strength.clamp(0.0, 1.0),
            preserve_hue,
            mono_filter,
            color_chrome: color_chrome.clamp(0.0, 1.0),
            fx_blue: fx_blue.clamp(0.0, 1.0),
        },
        base_lift,
    )
}

/// The engine's current edit, Fujifilm request and base lift.
pub fn current(engine: &GcEngine) -> (Edit, FujifilmRequest, f32) {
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
    (edit, fujifilm, base_lift)
}

/// S22: one full open's detail-stage result. The key covers the white
/// balance the stages ran after and every parameter they read; geometry
/// comes later and is not part of it.
pub struct DetailCacheEntry {
    pub key: u64,
    pub image: Arc<WorkingImage>,
}

#[derive(Default)]
pub struct DetailCacheStats {
    pub hits: u64,
    pub misses: u64,
}

pub fn detail_cache_key(edit: &Edit, mono_filter: u32) -> u64 {
    let value = serde_json::json!({
        "white_balance": edit.white_balance,
        "noise": edit.noise,
        "detail": edit.detail,
        "lens": edit.lens,
        "mono_filter": mono_filter,
    });
    let bytes = serde_json::to_vec(&value).unwrap_or_default();
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut hasher);
    hasher.finish()
}

/// Develop `image` at `edit`'s white balance and return the linear
/// working-space picture before the geometry. A full open's demosaic is
/// made once at AsShot and cached; every later call borrows it and only
/// applies the white shift the edit asks for. A reduced open already
/// holds its binned picture.
pub fn develop_working(
    engine: &GcEngine,
    image: &GcImage,
    edit: &Edit,
) -> Result<Arc<WorkingImage>, String> {
    let mono_filter = engine
        .fujifilm
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .mono_filter;
    let (picture, base, profile) = match &image.data {
        GcImageData::Full(frame) => {
            let mut cache = image
                .developed
                .lock()
                .unwrap_or_else(|e| e.into_inner());
            if cache.is_none() {
                let settings = DevelopSettings {
                    white_point: WhitePoint::AsShot,
                    // Diagnostic only (S20): a caller-supplied profile
                    // develops the frame in place of its own calibrations.
                    profile: engine
                        .profile_override
                        .lock()
                        .unwrap_or_else(|e| e.into_inner())
                        .clone(),
                    chromatic_aberration: diagnostic_ca(engine),
                    hot_pixels: diagnostic_hot(engine),
                    highlights: diagnostic_highlights(engine),
                    dual_contrast: diagnostic_dual(engine),
                    ..DevelopSettings::default()
                };
                // A true full demosaic, not the memory-rule bin: a full
                // open is the caller's explicit request for the frame.
                let developed = develop_reduced_by(frame, &settings, None, 1)
                    .map_err(|e| format!("develop: {e}"))?
                    .developed;
                let profile = profile_from_frame(frame).ok().map(Arc::new);
                *cache = Some(CachedDevelop {
                    image: Arc::new(developed.image),
                    base: developed.white_balance,
                    profile,
                });
                // S30: a full develop supersedes the crop's prepared
                // mosaic; release it before the detail stages allocate.
                super::crop::release_prepared(image);
            }
            let cached = cache.as_ref().expect("just filled");
            (
                Arc::clone(&cached.image),
                cached.base.clone(),
                cached.profile.clone(),
            )
        }
        GcImageData::Reduced {
            image,
            base,
            profile,
            ..
        } => (Arc::clone(image), base.clone(), profile.clone()),
        GcImageData::Metadata => {
            return Err("metadata-only open has no pixels to preview".into());
        }
    };

    let picture = if let (Some(profile), WhitePoint::TempTint(target_white)) =
        (profile.as_ref(), edit.white_balance.white_point())
    {
        if let Ok(target) = white_balance_at(profile, target_white) {
            if let Some(matrix) = white_shift(
                base.coefficients_f32(),
                matrix_rows(&base),
                target.coefficients_f32(),
                matrix_rows(&target),
            ) {
                let mut shifted = (*picture).clone();
                for px in shifted.data.chunks_exact_mut(3) {
                    let out = apply3(&matrix, [px[0], px[1], px[2]]);
                    px.copy_from_slice(&out);
                }
                Arc::new(shifted)
            } else {
                picture
            }
        } else {
            picture
        }
    } else {
        picture
    };

    // S33: the ACROS R/Ye/G filter, immediately after the white-balance
    // shift and before the noise/local-contrast/dehaze stages, where
    // Fujify's Stage A.1 applies it. It filters the picture the detail
    // stages and the LUT then see. Off for every other profile.
    let picture = match apply_mono_filter(&picture, mono_filter) {
        Some(filtered) => Arc::new(filtered),
        None => picture,
    };

    // S-L2: the lens profile's distortion, aberration and vignetting,
    // with the manual values, on the developed picture before the
    // detail stages and the defringe, as GreyCard's develop order has
    // them. An approximate automatic match corrects nothing.
    let picture = match apply_lens(engine, image, edit, &picture) {
        Some(corrected) => Arc::new(corrected),
        None => picture,
    };

    // Noise, local contrast and defringe are develop stages; the edit's
    // own settings are applied to the working picture here. A preview
    // that asks for none of them keeps borrowing the cached develop.
    // GreyCard's capture sharpen is left to the engine's own pipeline
    // and is not part of this preview seam.
    if detail_stages_act(edit) {
        // S22: only a full open keeps a detail result. A reduced open's
        // picture is already the interactive one and is small enough to
        // stage directly.
        if !matches!(image.data, crate::GcImageData::Full(_)) {
            let staged = apply_detail_stages(&picture, edit)?;
            return Ok(Arc::new(staged));
        }
        // A full-resolution drag reuses the last detail result for
        // the same white balance and stage settings instead of running
        // noise, local contrast and defringe every tick. The entry is
        // bounded by the engine's budget: over it, nothing is kept.
        let key = detail_cache_key(edit, mono_filter);
        let mut stats = image
            .detail_stats
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        {
            let cache = image
                .detail_cache
                .lock()
                .unwrap_or_else(|e| e.into_inner());
            if let Some(entry) = cache.as_ref() {
                if entry.key == key {
                    stats.hits += 1;
                    return Ok(Arc::clone(&entry.image));
                }
            }
        }
        stats.misses += 1;
        drop(stats);

        let staged = apply_detail_stages(&picture, edit)?;
        let bytes = (staged.data.len() * std::mem::size_of::<f32>()) as u64;
        let budget = *engine
            .detail_budget
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        let staged = Arc::new(staged);
        let mut cache = image
            .detail_cache
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        if budget > 0 && bytes <= budget {
            *cache = Some(DetailCacheEntry {
                key,
                image: Arc::clone(&staged),
            });
        } else {
            // Evict: an entry over budget, or the cache disabled.
            *cache = None;
        }
        return Ok(staged);
    }
    Ok(picture)
}

fn detail_stages_act(edit: &Edit) -> bool {
    edit.noise.profiled_runs()
        || edit.detail.options().is_some()
        || edit.detail.dehaze_options().is_some()
        || edit.lens.defringe
}

fn apply_detail_stages(picture: &WorkingImage, edit: &Edit) -> Result<WorkingImage, String> {
    apply_detail_stages_for_frame(picture, edit, None)
}

/// S27: the detail stages over `picture`. `frame` is the whole frame's
/// size when `picture` is a crop of it, so the local-contrast radii are
/// the full frame's; `None` for a picture of the whole frame.
pub(crate) fn apply_detail_stages_for_frame(
    picture: &WorkingImage,
    edit: &Edit,
    frame: Option<(usize, usize)>,
) -> Result<WorkingImage, String> {
    let mut image = picture.clone();

    if edit.noise.profiled_runs() {
        let known = vec![false; image.width * image.height];
        let noise = estimate_picture_noise(&image.data, image.width, image.height, &known);
        let options = DenoiseOptions {
            strength: Strength::Fixed(edit.noise.strength),
            ..Default::default()
        };
        denoise::denoise_picture(
            &mut image.data,
            image.width,
            image.height,
            &noise.axes,
            &options,
            false,
        )
        .map_err(|e| format!("denoise: {e}"))?;
    }

    if let Some(options) = edit.detail.options() {
        match frame {
            Some((width, height)) => {
                let _ = local_contrast::local_contrast_reaching(&mut image, &options, f32::INFINITY, (width, height));
            }
            None => {
                let _ = local_contrast::local_contrast(&mut image, &options, f32::INFINITY);
            }
        }
    }

    // S32: the haze removal GreyCard's Detail section names, after the
    // local contrast and before the lens defringe, as the develop order
    // puts it. It is a develop-stage op on the working picture; the
    // edit's switch and amount arrive in `detail.dehaze`.
    if let Some(options) = edit.detail.dehaze_options() {
        dehaze::dehaze(&mut image, &options);
    }

    if edit.lens.defringe {
        let mut options = DefringeOptions::default();
        options.radius = edit.lens.defringe_radius;
        options.threshold = edit.lens.defringe_threshold;
        options.purple.center = edit.lens.defringe_purple_center;
        options.purple.width = edit.lens.defringe_purple_width;
        options.purple.amount = edit.lens.defringe_purple_amount;
        options.green.center = edit.lens.defringe_green_center;
        options.green.width = edit.lens.defringe_green_width;
        options.green.amount = edit.lens.defringe_green_amount;
        defringe::defringe(&mut image, &options);
    }

    Ok(image)
}

/// S27: a rectangle of a working picture, for the crop develop's
/// diagnostic and its preview path.
pub(crate) fn crop_region(
    working: &WorkingImage,
    x0: usize,
    y0: usize,
    w: usize,
    h: usize,
) -> WorkingImage {
    crop(working, x0, y0, w, h)
}

/// The developed picture with the edit's geometry, borrowing the cached
/// develop when the geometry does nothing.
pub struct Prepared {
    pub source: Arc<WorkingImage>,
    pub shaped: Option<WorkingImage>,
}

impl Prepared {
    #[inline]
    pub fn image(&self) -> &WorkingImage {
        self.shaped.as_ref().unwrap_or(&self.source)
    }
}

pub fn prepare_working(
    engine: &GcEngine,
    image: &GcImage,
    edit: &Edit,
) -> Result<Prepared, String> {
    let source = develop_working(engine, image, edit)?;
    if geometry_is_identity(&edit.geometry) {
        Ok(Prepared {
            source,
            shaped: None,
        })
    } else {
        let shaped = geometry::apply(&source, &edit.geometry)
            .map_err(|e| format!("geometry: {e}"))?;
        Ok(Prepared {
            source,
            shaped: Some(shaped),
        })
    }
}

fn geometry_is_identity(g: &Geometry) -> bool {
    g.turns == 0
        && !g.flip
        && g.angle.abs() < 1e-6
        && g.vertical.abs() < 1e-6
        && g.horizontal.abs() < 1e-6
        && g.crop.is_none()
        && !g.frames_by_aspect()
}

/// The canvas the ROI is measured in: the opened image's display size
/// (the full frame for a full open, the binned picture for a reduced
/// one), less the edit's crop, turned as the edit turns it.
fn canvas_size(full_w: u32, full_h: u32, g: &Geometry) -> (f32, f32) {
    let (mut w, mut h) = (full_w as f32, full_h as f32);
    if let Some(c) = g.crop {
        w *= c.w;
        h *= c.h;
    }
    if g.turns % 2 == 1 {
        std::mem::swap(&mut w, &mut h);
    }
    (w.max(1.0), h.max(1.0))
}

/// The ROI (full-canvas coordinates) in the working picture's pixels.
/// A zero width or height means the whole picture.
fn roi_region(
    work_w: usize,
    work_h: usize,
    canvas_w: f32,
    canvas_h: f32,
    roi: (u32, u32, u32, u32),
) -> (usize, usize, usize, usize) {
    if roi.2 == 0 || roi.3 == 0 {
        return (0, 0, work_w, work_h);
    }
    let sx = work_w as f32 / canvas_w;
    let sy = work_h as f32 / canvas_h;
    let x0 = (roi.0 as f32 * sx).round() as usize;
    let y0 = (roi.1 as f32 * sy).round() as usize;
    let x1 = ((roi.0 + roi.2) as f32 * sx).round() as usize;
    let y1 = ((roi.1 + roi.3) as f32 * sy).round() as usize;
    let x0 = x0.min(work_w.saturating_sub(1));
    let y0 = y0.min(work_h.saturating_sub(1));
    let w = x1.saturating_sub(x0).clamp(1, work_w - x0);
    let h = y1.saturating_sub(y0).clamp(1, work_h - y0);
    (x0, y0, w, h)
}

fn crop(working: &WorkingImage, x0: usize, y0: usize, w: usize, h: usize) -> WorkingImage {
    let mut data = Vec::with_capacity(w * h * 3);
    for y in y0..y0 + h {
        let start = (y * working.width + x0) * 3;
        data.extend_from_slice(&working.data[start..start + w * 3]);
    }
    WorkingImage {
        width: w,
        height: h,
        data,
    }
}

/// The finish over a linear working-space picture: the scene placement,
/// GreyCard's tone, the Fujifilm stage when active, the curves and the
/// working-to-sRGB output. Returns sRGB-encoded floats.
pub fn finish_working(
    engine: &GcEngine,
    edit: &Edit,
    fujifilm: FujifilmRequest,
    base_lift: f32,
    working: &WorkingImage,
) -> Result<Vec<f32>, String> {
    let baked = build_baked(engine, edit, fujifilm, base_lift)?;
    let to_out = working_to_srgb_rows();
    Ok(finish_with(
        working,
        None,
        &baked,
        &[],
        |x, y| (x as f32, y as f32),
        frame_closure(edit, working.width, working.height),
        None,
        None,
        None,
        &to_out,
        |v| v.clamp(0.0, 1.0),
    ))
}

/// The finish's baked tone for `edit`: the anchor is the scene white, no
/// body baseline, with Fujify's own absolute exposure (its base lift)
/// added as the light's, and the Fujifilm stage attached when the
/// edit's extra block asks for it and its LUT is cached.
pub fn build_baked(
    engine: &GcEngine,
    edit: &Edit,
    fujifilm: FujifilmRequest,
    base_lift: f32,
) -> Result<Baked, String> {
    let mut baked = Baked::global(edit, Source::Scene(Baseline::of_stops(0.0)));
    baked.light.exposure += base_lift;
    if fujifilm.active {
        let lut = {
            let luts = engine.luts.lock().unwrap_or_else(|e| e.into_inner());
            luts.get(&fujifilm.kind)
                .cloned()
                .ok_or_else(|| "no LUT cached for the edit's profile".to_string())?
        };
        let finish = FujifilmFinish::new(lut, fujifilm.strength, fujifilm.preserve_hue)
            .with_color_chrome(fujifilm.color_chrome, fujifilm.fx_blue);
        baked = baked.with_fujifilm(Some(Arc::new(finish)));
    }
    Ok(baked)
}

/// The Fujifilm finish for `request`, when the edit asks for one and
/// its table is cached: what the viewport's `View` names to draw the
/// stage, and what `build_baked` attaches on the CPU.
pub fn fujifilm_finish(engine: &GcEngine, request: FujifilmRequest) -> Option<Arc<FujifilmFinish>> {
    if !request.active {
        return None;
    }
    let lut = engine
        .luts
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .get(&request.kind)
        .cloned()?;
    Some(Arc::new(
        FujifilmFinish::new(lut, request.strength, request.preserve_hue)
            .with_color_chrome(request.color_chrome, request.fx_blue),
    ))
}

/// S21/S26: the vignette's exposure stops and the grain sample at a
/// pixel of a `width` by `height` frame, read after the display curve
/// and the LUT. The same closure the preview finishes with and the
/// export's full-resolution finish uses.
pub fn frame_closure(
    edit: &Edit,
    width: usize,
    height: usize,
) -> impl Fn(usize, usize) -> (f32, Option<[f32; 3]>) + Sync + 'static {
    let vignette = edit.vignette;
    let grain = (edit.grain.acting() > 0.0).then_some(edit.grain);
    let width = width as f32;
    let height = height as f32;
    let aspect = width / height.max(1.0);
    move |x, y| {
        let fx = (x as f32 + 0.5) / width;
        let fy = (y as f32 + 0.5) / height;
        let stops = if vignette.enabled {
            vignette.amount * vignette.at(fx, fy, aspect)
        } else {
            0.0
        };
        (stops, grain.map(|g| g.at(fx, fy, aspect)))
    }
}

/// Develop `image` at the engine's edit, crop the request's ROI, and
/// write sRGB BGRA8 of `target` pixels into a new buffer.
pub fn render(
    engine: &GcEngine,
    image: &GcImage,
    target: (u32, u32),
    roi: (u32, u32, u32, u32),
) -> Result<Vec<u8>, String> {
    let (edit, fujifilm, base_lift) = current(engine);
    let (canvas_w, canvas_h) = canvas_size(image.info.display_width, image.info.display_height, &edit.geometry);
    let full_w = image.info.display_width as usize;
    let full_h = image.info.display_height as usize;
    let initial = roi_region(full_w, full_h, canvas_w, canvas_h, roi);
    let (x0, y0, w, h) = initial;

    // S27: a 100 % view of a full open whose develop cache is absent
    // (or whose detail result is not kept) cuts the mosaic instead of
    // developing the whole frame. A cached develop, or a geometry the
    // crop cannot carry, keeps the full path.
    if roi.2 > 0
        && roi.3 > 0
        && geometry_is_identity(&edit.geometry)
        && matches!(image.data, GcImageData::Full(_))
        // A whole-frame request is not a 100 % view: it develops whole,
        // so the S22 detail cache and the full develop cache stay in
        // play.
        && !(x0 == 0 && y0 == 0 && w == full_w && h == full_h)
        && crop_path_wanted(engine, image, &edit)
    {
        if let Ok(region) = crate::crop::develop_crop(engine, image, &edit, x0, y0, w, h) {
            return encode_finished(engine, &edit, fujifilm, base_lift, &region, target);
        }
    }

    let prepared = prepare_working(engine, image, &edit)?;
    let working = prepared.image();

    // S32: a straighten or a keystone fits a frame smaller than the
    // display canvas. Map the ROI against the picture the renderer
    // actually made, not the pre-fit canvas, or a whole-frame request
    // reaches past the last row.
    let (x0, y0, w, h) = if geometry_is_identity(&edit.geometry) {
        initial
    } else {
        roi_region(working.width, working.height, canvas_w, canvas_h, roi)
    };

    let cropped;
    let picked: &WorkingImage = if x0 == 0 && y0 == 0 && w == working.width && h == working.height {
        working
    } else {
        cropped = crop(working, x0, y0, w, h);
        &cropped
    };
    encode_finished(engine, &edit, fujifilm, base_lift, picked, target)
}

/// S27 diagnostic: the CA correction the develop settings carry, from
/// the engine's switches. On by default, as `DevelopSettings::default`.
pub(crate) fn diagnostic_ca(
    engine: &GcEngine,
) -> Option<greycard_core::develop::ca::CaOptions> {
    (*engine
        .develop_ca
        .lock()
        .unwrap_or_else(|e| e.into_inner()))
    .then(Default::default)
}

/// S27 diagnostic: the hot-pixel repair, from the engine's switches.
pub(crate) fn diagnostic_hot(
    engine: &GcEngine,
) -> Option<greycard_core::develop::hotpixels::HotPixelOptions> {
    (*engine
        .develop_hot
        .lock()
        .unwrap_or_else(|e| e.into_inner()))
    .then(Default::default)
}

/// S27 diagnostic: highlight reconstruction or a plain clip.
pub(crate) fn diagnostic_highlights(
    engine: &GcEngine,
) -> greycard_core::develop::HighlightMode {
    if *engine
        .develop_highlights
        .lock()
        .unwrap_or_else(|e| e.into_inner())
    {
        greycard_core::develop::HighlightMode::InpaintOpposed
    } else {
        greycard_core::develop::HighlightMode::Clip
    }
}

/// S27 diagnostic: the dual demosaic's threshold, Auto unless pinned.
pub(crate) fn diagnostic_dual(engine: &GcEngine) -> greycard_core::develop::dual::DualContrast {
    if *engine
        .develop_dual_fixed
        .lock()
        .unwrap_or_else(|e| e.into_inner())
    {
        greycard_core::develop::dual::DualContrast::Fixed(0.0)
    } else {
        greycard_core::develop::dual::DualContrast::Auto
    }
}

/// S27: whether the ROI render should cut the mosaic. A cached detail
/// result for this edit is cheaper than a crop develop; a cached full
/// develop is cheaper still when no detail stage acts. Otherwise the
/// crop is the path: this is the "cache does not exist or is over
/// budget" rule, with the budget already applied when the entry was
/// stored.
fn crop_path_wanted(engine: &GcEngine, image: &GcImage, edit: &Edit) -> bool {
    // A lens correction resamples the whole frame: a crop cannot see
    // across its margin, so the whole develop is the path.
    if lens_acts(engine, image, edit) {
        return false;
    }
    if !*engine
        .crop_develop
        .lock()
        .unwrap_or_else(|e| e.into_inner())
    {
        return false;
    }
    if detail_stages_act(edit) {
        let mono_filter = engine
            .fujifilm
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .mono_filter;
        let key = detail_cache_key(edit, mono_filter);
        let hit = image
            .detail_cache
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .as_ref()
            .is_some_and(|entry| entry.key == key);
        return !hit;
    }
    image
        .developed
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .is_none()
}

/// The resize and the finish over a picked region, at full working
/// resolution: the tail both the full path and the crop path share.
fn encode_finished(
    engine: &GcEngine,
    edit: &Edit,
    fujifilm: FujifilmRequest,
    base_lift: f32,
    picked: &WorkingImage,
    target: (u32, u32),
) -> Result<Vec<u8>, String> {
    let (tw, th) = (target.0 as usize, target.1 as usize);
    if tw == 0 || th == 0 {
        return Err("target size must be non-zero".into());
    }
    let resized = if (picked.width, picked.height) != (tw, th) {
        let data = resize(&picked.data, picked.width, picked.height, 3, tw, th);
        Some(WorkingImage::from_data(tw, th, data).map_err(|e| e.to_string())?)
    } else {
        None
    };
    let finished: &WorkingImage = resized.as_ref().unwrap_or(picked);

    let encoded = finish_working(engine, edit, fujifilm, base_lift, finished)?;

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

/// The developed linear working picture, optionally a crop of it, for
/// the S14 decode isolation. The ROI is in full-image display
/// coordinates; the working picture's canvas scales it.
pub fn debug_linear(
    engine: &GcEngine,
    image: &GcImage,
    roi: (u32, u32, u32, u32),
    _full_demosaic: bool,
) -> Result<(usize, usize, Vec<f32>), String> {
    let (edit, _, _) = current(engine);
    let prepared = prepare_working(engine, image, &edit)?;
    let working = prepared.image();
    let (canvas_w, canvas_h) = canvas_size(image.info.display_width, image.info.display_height, &edit.geometry);
    let (x0, y0, w, h) = roi_region(working.width, working.height, canvas_w, canvas_h, roi);

    if x0 == 0 && y0 == 0 && w == working.width && h == working.height {
        return Ok((working.width, working.height, working.data.clone()));
    }
    let cropped = crop(working, x0, y0, w, h);
    Ok((cropped.width, cropped.height, cropped.data))
}

/// The finish over a caller-owned linear working-space picture, for the
/// S14 stage isolation. Nothing is developed or resized.
pub fn debug_finish(
    engine: &GcEngine,
    width: usize,
    height: usize,
    rgb: &[f32],
) -> Result<Vec<f32>, String> {
    let (edit, fujifilm, base_lift) = current(engine);
    let working = WorkingImage::from_data(width, height, rgb.to_vec()).map_err(|e| e.to_string())?;
    finish_working(engine, &edit, fujifilm, base_lift, &working)
}

#[inline]
fn to8(v: f32) -> u8 {
    (v.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dehaze_is_a_detail_stage_and_follows_the_section_switch() {
        let mut edit = Edit::default();
        assert!(!detail_stages_act(&edit));
        edit.detail.dehaze = 0.4;
        assert!(detail_stages_act(&edit));
        assert!(edit.detail.dehaze_options().is_some());
        edit.detail.enabled = false;
        assert!(!detail_stages_act(&edit));
        assert!(edit.detail.dehaze_options().is_none());
    }

    #[test]
    fn mono_filter_matrix_is_the_srgb_gain_in_the_working_space() {
        let to_srgb = working_to_srgb_rows();
        let from_srgb = invert3(to_srgb).expect("the sRGB matrix inverts");
        let filters = [
            (1u32, [1.50f32, 0.80, 0.40]),
            (2, [1.20, 1.10, 0.50]),
            (3, [0.70, 1.25, 0.70]),
        ];
        for (filter, gains) in filters {
            let matrix = mono_filter_matrix(filter).expect("an active filter");
            for srgb in [
                [0.05f32, 0.40, 0.80],
                [0.60, 0.60, 0.60],
                [0.90, 0.20, 0.10],
                [0.00, 0.50, 1.00],
            ] {
                let working = apply3(&from_srgb, srgb);
                let filtered = apply3(&matrix, working);
                let back = apply3(&to_srgb, filtered);
                for k in 0..3 {
                    assert!(
                        (back[k] - gains[k] * srgb[k]).abs() < 5e-5,
                        "filter {filter}: {srgb:?} through the working matrix gave {back:?}"
                    );
                }
            }
        }
        assert!(mono_filter_matrix(0).is_none());
        let image = WorkingImage::from_data(2, 1, vec![0.2, 0.3, 0.4, 0.5, 0.6, 0.7])
            .expect("a working picture");
        assert!(
            apply_mono_filter(&image, 0).is_none(),
            "no filter means no new picture, so the develop stays byte-identical"
        );
    }

    #[test]
    fn mono_filter_is_only_the_acros_lut() {
        let acros = serde_json::json!({
            "fujifilm": {"lut_kind": 11, "strength": 1.0, "mono_filter": 1}
        });
        assert_eq!(parse_fujifilm(&acros).0.mono_filter, 1);

        let provia = serde_json::json!({
            "fujifilm": {"lut_kind": 2, "strength": 1.0, "mono_filter": 1}
        });
        assert_eq!(parse_fujifilm(&provia).0.mono_filter, 0);

        let off = serde_json::json!({
            "fujifilm": {"lut_kind": 11, "strength": 1.0}
        });
        assert_eq!(parse_fujifilm(&off).0.mono_filter, 0);
    }

    #[test]
    fn color_chrome_is_read_and_clamped() {
        let value = serde_json::json!({
            "fujifilm": {
                "lut_kind": 2, "strength": 1.0,
                "color_chrome": {"strength": 0.437, "fx_blue": 0.5}
            }
        });
        let request = parse_fujifilm(&value).0;
        assert!((request.color_chrome - 0.437).abs() < 1e-6);
        assert!((request.fx_blue - 0.5).abs() < 1e-6);

        let off = serde_json::json!({"fujifilm": {"lut_kind": 2, "strength": 1.0}});
        let request = parse_fujifilm(&off).0;
        assert_eq!(request.color_chrome, 0.0);
        assert_eq!(request.fx_blue, 0.0);
    }
}
