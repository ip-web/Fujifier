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
use greycard_edit::{Edit, LensChoice, WhiteShift};
use greycard_lens::{Database, Pick, Profile, Wanted};
use greycard_core::develop::dehaze;
use greycard_core::develop::denoise::{self, DenoiseOptions, Strength};
use greycard_core::develop::local_contrast;
use greycard_core::develop::noise::estimate_picture_noise;
use greycard_core::develop::sharpen as capture_sharpen;
use greycard_core::develop::reduced::develop_reduced_by;
use greycard_core::develop::DevelopSettings;
use greycard_core::image::WorkingImage;
use greycard_core::WhitePoint;
use greycard_edit::geometry::Geometry;
use greycard_render::finish::{
    finish_with, local_ab as finish_local_ab, sample as finish_sample, Baked, Baseline, Local,
    Source,
};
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

/// M2: the mask set with its painted brush bitmaps at a frame's
/// aspect, built once per (set, aspect) and shared by the develop and
/// the finish.
pub struct MaskViewData {
    pub set: crate::mask::MaskSet,
    /// One entry per mask, one per component: the brush bitmaps.
    pub rasters: Vec<Vec<Option<crate::mask::Bitmap>>>,
}

impl MaskViewData {
    fn of(set: crate::mask::MaskSet, width: usize, height: usize) -> Self {
        let aspect = height as f32 / width.max(1) as f32;
        let rasters = set
            .masks
            .iter()
            .map(|m| m.mask.rasterize_brushes(aspect))
            .collect();
        Self { set, rasters }
    }

    pub fn acts_on_develop(&self) -> bool {
        self.set.acts_on_develop()
    }
}

fn mask_set_hash(set: &crate::mask::MaskSet) -> Option<u64> {
    let bytes = serde_json::to_vec(set).ok()?;
    let mut hasher = std::collections::hash_map::DefaultHasher::new();
    bytes.hash(&mut hasher);
    Some(hasher.finish())
}

/// The engine's masks at a `width` by `height` frame, the brushes
/// painted once per set and aspect. `None` when no entry is live, so
/// the no-mask path stays the current one.
pub fn mask_view(engine: &GcEngine, width: usize, height: usize) -> Option<Arc<MaskViewData>> {
    let set = engine
        .masks
        .lock()
        .unwrap_or_else(|e| e.into_inner())
        .clone()?;
    if !set.masks.iter().any(|m| m.enabled && m.strength() > 0.0) {
        return None;
    }
    let Some(hash) = mask_set_hash(&set) else {
        return Some(Arc::new(MaskViewData::of(set, width, height)));
    };
    let aspect = height as f32 / width.max(1) as f32;
    let key = aspect.to_bits();
    {
        let cache = engine
            .mask_cache
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        if let Some((h, a, view)) = cache.as_ref() {
            if *h == hash && *a == key {
                return Some(Arc::clone(view));
            }
        }
    }
    let view = Arc::new(MaskViewData::of(set, width, height));
    *engine
        .mask_cache
        .lock()
        .unwrap_or_else(|e| e.into_inner()) = Some((hash, key, Arc::clone(&view)));
    Some(view)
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
        // S38: the capture sharpen runs in the detail chain, so every
        // parameter that moves the deconvolution must move the key.
        "sharpen": edit.sharpen,
        "lens": edit.lens,
        // S40: the retouch runs in the detail chain too.
        "retouch": edit.retouch,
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
/// What `develop_working` made: the picture, and the develop's white
/// balance resolved as a mask's own white balance is made a matrix
/// from.
pub struct Developed {
    pub picture: Arc<WorkingImage>,
    pub white: Option<WhiteShift>,
}

pub fn develop_working(
    engine: &GcEngine,
    image: &GcImage,
    edit: &Edit,
    view: Option<&MaskViewData>,
) -> Result<Developed, String> {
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

    // M2: the develop's white, which a mask's LocalWhite is resolved
    // through at the finish.
    let white = profile
        .as_ref()
        .map(|p| WhiteShift::new((**p).clone(), &base));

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
    // own settings are applied to the working picture here, and M2's
    // mask deltas after them. A preview that asks for none of them
    // keeps borrowing the cached develop. GreyCard's capture sharpen
    // runs at the end of this seam so the preview, ROI and export all
    // share the same deconvolution.
    let mask_develop = view.map_or(false, |v| v.acts_on_develop());
    // The engine skips the capture sharpen on a reduced develop
    // (`Skip::Reduced`): its radius is in sensor pixels and the binned
    // picture has none of their meaning.
    let sharpen_on = matches!(image.data, crate::GcImageData::Full(_));
    let base_lift = *engine
        .base_lift
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    // S40: the retouch changes the developed picture as a patch is
    // dragged or its source is chosen, so the S22 entry is never read
    // or written while a patch exists; the whole-frame develop keeps
    // the ROI and the export on the same picture.
    let retouch_acts = !edit.retouch.is_empty();
    if detail_stages_act(edit, sharpen_on) || mask_develop {
        let frame = (picture.width, picture.height);
        // A develop-side mask or a retouch changes the developed
        // picture, so the S22 result can never serve it: no read and
        // no write.
        if mask_develop || retouch_acts || !matches!(image.data, crate::GcImageData::Full(_)) {
            let staged = apply_detail_stages_for_frame(
                &picture, edit, None, view, base_lift, (0, 0), frame, sharpen_on,
            )?;
            return Ok(Developed {
                picture: Arc::new(staged),
                white,
            });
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
                    return Ok(Developed {
                        picture: Arc::clone(&entry.image),
                        white,
                    });
                }
            }
        }
        stats.misses += 1;
        drop(stats);

        let staged = apply_detail_stages_for_frame(
            &picture, edit, None, view, base_lift, (0, 0), frame, sharpen_on,
        )?;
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
        return Ok(Developed {
            picture: staged,
            white,
        });
    }
    Ok(Developed { picture, white })
}

fn detail_stages_act(edit: &Edit, capture_sharpen: bool) -> bool {
    !edit.retouch.is_empty()
        || edit.noise.profiled_runs()
        || edit.detail.options().is_some()
        || edit.detail.dehaze_options().is_some()
        || edit.lens.defringe
        || (capture_sharpen && edit.sharpen.enabled)
}

/// S27: the detail stages over `picture`. `frame` is the whole frame's
/// size when `picture` is a crop of it, so the local-contrast radii are
/// the full frame's; `None` for a picture of the whole frame. `view`
/// carries M2's masks: their develop-side controls are a delta blend
/// over the picture the global stages made, `origin` the crop's place
/// in `mask_frame` so a mask reads the frame's own coordinates.
pub(crate) fn apply_detail_stages_for_frame(
    picture: &WorkingImage,
    edit: &Edit,
    frame: Option<(usize, usize)>,
    view: Option<&MaskViewData>,
    base_lift: f32,
    origin: (usize, usize),
    mask_frame: (usize, usize),
    capture_sharpen: bool,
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

    // S40: the retouch, on the scene-linear picture after the white
    // balance and the noise reduction and before the detail stages,
    // as the old engine's Stage A.2b. Sources are chosen from this
    // same picture, so an automatic source is the edit's, not the
    // render's. Only the whole frame: a padded crop's coordinates are
    // its own, and the ROI rail keeps the full develop while patches
    // exist (`crop_path_wanted`).
    if frame.is_none() && !edit.retouch.is_empty() {
        let chosen = edit.retouch.choose_sources(&image);
        let retouch = edit.retouch.with_sources(&chosen);
        retouch.apply(&mut image);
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

    // M2: a mask's develop-side controls, a delta blend over the
    // picture the global stages made: a mask of one is the stage run
    // at the mask's values, exactly.
    if let Some(view) = view.filter(|v| v.acts_on_develop()) {
        image = apply_local_develop(view, &image, edit, base_lift, origin, mask_frame)?;
    }

    // S38: the capture sharpening. The engine defines it as the last
    // stage of the detail chain: after the local contrast, the dehaze
    // and the defringe, and before the finish, so the preview, the ROI
    // crop and the export all sharpen the same working picture. Off is
    // no work and the bytes stay the picture's own.
    if capture_sharpen {
        if let Some(options) = edit.sharpen.options() {
            // 1.0: the working picture is normalized, so no channel
            // counts as clipped for the sharpen's mask; the desktop rail
            // reads its ceiling, which the FFI's reduced develop does
            // not keep.
            let _ = capture_sharpen::sharpen(&mut image, &options, None, 1.0);
        }
    }

    Ok(image)
}

/// M2: every acting mask's develop-side delta over `base` (the picture
/// after the global stages). Each mask's stage run is its own values on
/// `base`; the deltas add by the mask's weight, the same law the
/// finish's parameter blend uses, so mask order does not change the
/// result and a mask of one equals the global stage.
fn apply_local_develop(
    view: &MaskViewData,
    base: &WorkingImage,
    edit: &Edit,
    base_lift: f32,
    origin: (usize, usize),
    frame: (usize, usize),
) -> Result<WorkingImage, String> {
    let acting: Vec<usize> = view
        .set
        .masks
        .iter()
        .enumerate()
        .filter(|(_, m)| m.enabled && m.strength() > 0.0 && m.look.acts_on_develop())
        .map(|(i, _)| i)
        .collect();
    if acting.is_empty() {
        return Ok(base.clone());
    }
    let (w, h) = (base.width, base.height);
    let reads_color = acting.iter().any(|i| {
        view.set.masks[*i]
            .mask
            .components
            .iter()
            .any(|c| c.enabled && c.shape.is_color())
    });
    let ab = reads_color.then(|| finish_local_ab(base));
    // The finish samples at the engine's base lift added to the edit's
    // exposure (`build_baked` adds it); a range component must gate the
    // same pixels here.
    let exposure = edit.light.exposure + base_lift;
    let known = vec![false; w * h];
    let mut out = base.clone();
    let mut staged = base.clone();

    for i in acting {
        let entry = &view.set.masks[i];
        let look = &entry.look;
        staged.data.copy_from_slice(&base.data);
        if look.noise > 0.0 {
            let strength = 0.1 + 2.9 * look.noise.clamp(0.0, 1.0);
            let denoise_options = DenoiseOptions {
                strength: Strength::Fixed(strength),
                ..Default::default()
            };
            let noise = estimate_picture_noise(&staged.data, w, h, &known);
            denoise::denoise_picture(
                &mut staged.data,
                w,
                h,
                &noise.axes,
                &denoise_options,
                false,
            )
            .map_err(|e| format!("local denoise: {e}"))?;
        }
        let detail = greycard_edit::Detail {
            enabled: true,
            texture: look.texture,
            clarity: look.clarity,
            structure: look.structure,
            ..Default::default()
        };
        if let Some(options) = detail.options() {
            let _ = local_contrast::local_contrast_reaching(
                &mut staged,
                &options,
                f32::INFINITY,
                frame,
            );
        }
        if look.dehaze != 0.0 {
            dehaze::dehaze(
                &mut staged,
                &dehaze::DehazeOptions {
                    amount: look.dehaze.clamp(-1.0, 1.0),
                },
            );
        }
        if look.defringe > 0.0 {
            let mut local = DefringeOptions::default();
            local.radius = edit.lens.defringe_radius;
            local.threshold = edit.lens.defringe_threshold;
            local.purple.center = edit.lens.defringe_purple_center;
            local.purple.width = edit.lens.defringe_purple_width;
            local.green.center = edit.lens.defringe_green_center;
            local.green.width = edit.lens.defringe_green_width;
            let amount = look.defringe.clamp(0.0, 1.0);
            local.purple.amount = amount;
            local.green.amount = amount;
            defringe::defringe(&mut staged, &local);
        }

        let strength = entry.strength();
        let rasters = &view.rasters[i];
        let reads = entry
            .mask
            .components
            .iter()
            .any(|c| c.enabled && c.shape.is_range());
        for y in 0..h {
            let v = (origin.1 + y) as f32 + 0.5;
            let v = v / frame.0 as f32;
            for x in 0..w {
                let weight = {
                    let u = ((origin.0 + x) as f32 + 0.5) / frame.0 as f32;
                    let sample = reads.then(|| {
                        let at = y * w + x;
                        let px = [base.data[at * 3], base.data[at * 3 + 1], base.data[at * 3 + 2]];
                        let s = finish_sample(px, ab.as_ref().map(|a| a[at]), exposure);
                        crate::mask::Sample {
                            lightness: s.lightness,
                            a: s.a,
                            b: s.b,
                        }
                    });
                    entry.mask.weight(u, v, sample, rasters) * strength
                };
                if weight <= 0.0 {
                    continue;
                }
                let at = (y * w + x) * 3;
                for c in 0..3 {
                    out.data[at + c] += weight * (staged.data[at + c] - base.data[at + c]);
                }
            }
        }
    }
    Ok(out)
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
    /// M2: the develop's white, for a mask's own white balance.
    pub white: Option<WhiteShift>,
    /// M2: the masks with their brushes, when any is live.
    pub masks: Option<Arc<MaskViewData>>,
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
    let view = mask_view(
        engine,
        image.info.display_width as usize,
        image.info.display_height as usize,
    );
    let developed = develop_working(engine, image, edit, view.as_deref())?;
    let source = developed.picture;
    let white = developed.white;
    if geometry_is_identity(&edit.geometry) {
        Ok(Prepared {
            source,
            shaped: None,
            white,
            masks: view,
        })
    } else {
        let shaped = geometry::apply(&source, &edit.geometry)
            .map_err(|e| format!("geometry: {e}"))?;
        Ok(Prepared {
            source,
            shaped: Some(shaped),
            white,
            masks: view,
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
    locals: &[Local],
    position: &(dyn Fn(usize, usize) -> (f32, f32) + Sync),
) -> Result<Vec<f32>, String> {
    let baked = build_baked(engine, edit, fujifilm, base_lift)?;
    let to_out = working_to_srgb_rows();
    Ok(finish_with(
        working,
        None,
        &baked,
        locals,
        position,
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
        if let Ok((region, white)) =
            crate::crop::develop_crop(engine, image, &edit, x0, y0, w, h)
        {
            let view = mask_view(engine, full_w, full_h);
            let locals = view
                .as_ref()
                .map(|v| crate::mask::convert::locals(&v.set, white.as_ref(), &v.rasters))
                .unwrap_or_default();
            let position =
                mask_position(&edit, full_w as f32, full_h as f32, x0, y0, w, h, target);
            return encode_finished(
                engine, &edit, fujifilm, base_lift, &region, target, &locals, &position,
            );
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

    // S41: Diffusion and Halation glow from the whole frame, at a
    // quarter of each side; an ROI tile cannot compute that locally, so
    // the whole picture is finished and the ROI is its crop, as the
    // capture sharpen's ROI is the full develop's. The fit preview and
    // the export reach the same finish unchanged.
    let spatial = edit.highlight_diffusion > 0.005 || edit.halation > 0.005;
    if spatial && !(x0 == 0 && y0 == 0 && w == working.width && h == working.height) {
        let locals = prepared
            .masks
            .as_ref()
            .map(|v| crate::mask::convert::locals(&v.set, prepared.white.as_ref(), &v.rasters))
            .unwrap_or_default();
        let full_position = mask_position(
            &edit,
            prepared.source.width as f32,
            prepared.source.height as f32,
            0,
            0,
            working.width,
            working.height,
            (working.width as u32, working.height as u32),
        );
        let full = encode_finished(
            engine,
            &edit,
            fujifilm,
            base_lift,
            working,
            (working.width as u32, working.height as u32),
            &locals,
            &full_position,
        )?;
        let mut rgba = Vec::with_capacity(w * h * 3);
        for y in y0..y0 + h {
            for x in x0..x0 + w {
                let o = (y * working.width + x) * 4;
                rgba.extend_from_slice(&[
                    full[o + 2] as f32 / 255.0,
                    full[o + 1] as f32 / 255.0,
                    full[o] as f32 / 255.0,
                ]);
            }
        }
        let scaled = if (w, h) != (target.0 as usize, target.1 as usize) {
            resize(&rgba, w, h, 3, target.0 as usize, target.1 as usize)
        } else {
            rgba
        };
        let mut bgra = vec![0u8; target.0 as usize * target.1 as usize * 4];
        for (pixel, px) in scaled.chunks_exact(3).enumerate() {
            let o = pixel * 4;
            bgra[o] = to8(px[2]);
            bgra[o + 1] = to8(px[1]);
            bgra[o + 2] = to8(px[0]);
            bgra[o + 3] = 255;
        }
        return Ok(bgra);
    }

    let cropped;
    let picked: &WorkingImage = if x0 == 0 && y0 == 0 && w == working.width && h == working.height {
        working
    } else {
        cropped = crop(working, x0, y0, w, h);
        &cropped
    };
    let locals = prepared
        .masks
        .as_ref()
        .map(|v| crate::mask::convert::locals(&v.set, prepared.white.as_ref(), &v.rasters))
        .unwrap_or_default();
    let position = mask_position(
        &edit,
        prepared.source.width as f32,
        prepared.source.height as f32,
        x0,
        y0,
        w,
        h,
        target,
    );
    encode_finished(
        engine, &edit, fujifilm, base_lift, picked, target, &locals, &position,
    )
}

/// M2: a finish pixel's place in the masks' units (the developed
/// picture's width), through the ROI crop and then the edit's geometry,
/// as the vendored export maps an output pixel back to the source.
fn mask_position(
    edit: &Edit,
    source_w: f32,
    source_h: f32,
    x0: usize,
    y0: usize,
    w: usize,
    h: usize,
    target: (u32, u32),
) -> Box<dyn Fn(usize, usize) -> (f32, f32) + Sync> {
    let (tw, th) = (target.0.max(1) as f32, target.1.max(1) as f32);
    if geometry_is_identity(&edit.geometry) {
        Box::new(move |x, y| {
            let px = x0 as f32 + (x as f32 + 0.5) * w as f32 / tw;
            let py = y0 as f32 + (y as f32 + 0.5) * h as f32 / th;
            (px / source_w, py / source_w)
        })
    } else {
        let frame = edit.geometry.frame(source_w, source_h, None);
        let geom = edit.geometry.clone();
        Box::new(move |x, y| {
            let r = (
                frame.origin.0 + x0 as f32 + (x as f32 + 0.5) * w as f32 / tw,
                frame.origin.1 + y0 as f32 + (y as f32 + 0.5) * h as f32 / th,
            );
            let s = geom.to_source(r, source_w, source_h);
            (s.0 / source_w, s.1 / source_w)
        })
    }
}

/// M2: the S26 finish-first export rail with the masks' finish locals.
/// The finish runs at the picture's own size (`finish_encoded`), its
/// sRGB result decodes to linear light, and the shared post-finish half
/// (Lanczos, output sharpen, output space, encode) is the vendored one.
/// The no-mask rail keeps `export::render_finish_first`, to the byte.
pub fn export_finish_first_masked(
    edit: &Edit,
    baked: &Baked,
    picture: &WorkingImage,
    source: (usize, usize),
    locals: &[Local],
    settings: &greycard_render::export::Settings,
    mut hook: impl FnMut(&'static str, f32) -> bool,
) -> Result<greycard_render::export::Rendered, String> {
    use greycard_render::export::render_from_linear;
    settings.space.check().map_err(|e| e.to_string())?;
    if !hook("finish", 0.10) {
        return Err("cancelled".into());
    }
    let to_srgb = working_to_srgb_rows();
    let (sw, sh) = (source.0 as f32, source.1 as f32);
    let frame = edit.geometry.frame(sw, sh, None);
    let geom = edit.geometry.clone();
    let position = move |x: usize, y: usize| {
        let r = (
            frame.origin.0 + x as f32 + 0.5,
            frame.origin.1 + y as f32 + 0.5,
        );
        let s = geom.to_source(r, sw, sh);
        (s.0 / sw, s.1 / sw)
    };
    let mut srgb = greycard_render::finish::finish_encoded::<f32, 3>(
        picture,
        1.0,
        None,
        baked,
        locals,
        position,
        frame_closure(edit, picture.width, picture.height),
        None,
        None,
        None,
        &to_srgb,
        |px, _, _| px,
    );
    if !hook("finish", 0.55) {
        return Err("cancelled".into());
    }
    for v in srgb.iter_mut() {
        *v = greycard_render::finish::decode(v.clamp(0.0, 1.0));
    }
    render_from_linear(
        WorkingImage {
            width: picture.width,
            height: picture.height,
            data: srgb,
        },
        settings,
        &mut hook,
    )
    .map_err(|e| e.to_string())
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
    // S40: a patch's source may lie outside any crop that holds it,
    // and its automatic source is chosen from the whole frame: the
    // ROI uses the whole develop, exactly as the export does.
    if !edit.retouch.is_empty() {
        return false;
    }
    // S38: the capture sharpen's automatic threshold and blend are the
    // whole picture's, so a crop cannot reproduce them: cut nothing, and
    // let the full develop (kept by the S22 cache in budget) serve the
    // ROI. The export and the 100 % view then share one develop.
    if edit.sharpen.enabled {
        return false;
    }
    if !*engine
        .crop_develop
        .lock()
        .unwrap_or_else(|e| e.into_inner())
    {
        return false;
    }
    // A develop-side mask bypasses the S22 cache (its key has no mask
    // term), so a cached develop would silently develop whole and
    // re-run the masked stages full-frame on every ROI: take the crop.
    let mask_develop = mask_view(
        engine,
        image.info.display_width as usize,
        image.info.display_height as usize,
    )
    .map_or(false, |v| v.acts_on_develop());
    if mask_develop {
        return true;
    }
    if detail_stages_act(edit, true) {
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
    locals: &[Local],
    position: &(dyn Fn(usize, usize) -> (f32, f32) + Sync),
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

    let encoded = finish_working(engine, edit, fujifilm, base_lift, finished, locals, position)?;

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
    let position = |x: usize, y: usize| {
        (
            (x as f32 + 0.5) / width.max(1) as f32,
            (y as f32 + 0.5) / width.max(1) as f32,
        )
    };
    finish_working(engine, &edit, fujifilm, base_lift, &working, &[], &position)
}

#[inline]
fn to8(v: f32) -> u8 {
    (v.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}
#[cfg(test)]
mod tests {
    use super::*;
    use greycard_edit::retouch;

    #[test]
    fn edit_round_trips_retouch_patch() {
        let mut edit = Edit::default();
        edit.retouch.patches.push(retouch::Patch {
            id: 7,
            method: retouch::Method::Heal,
            points: vec![[0.25, 0.75], [0.5, 0.5]],
            radius: 0.02,
            feather: 0.3,
            opacity: 0.8,
            source: Some([0.25, 0.5]),
            seed: 7,
            remove: true,
            fast: false,
            more: vec![retouch::Stroke {
                points: vec![[0.3, 0.6]],
                radius: 0.05,
            }],
        });
        let json = edit.to_json();
        let back = Edit::from_json(&json).expect("a valid edit");
        assert_eq!(back.retouch, edit.retouch);
    }

    #[test]
    fn gc_edit_set_json_round_trips_retouch() {
        use std::ffi::CString;
        let mut edit = Edit::default();
        edit.retouch.patches.push(retouch::Patch {
            id: 3,
            method: retouch::Method::Clone,
            points: vec![[0.4, 0.6]],
            radius: 0.03,
            feather: 0.2,
            opacity: 0.7,
            source: Some([0.1, 0.2]),
            seed: 0,
            remove: false,
            fast: false,
            more: vec![],
        });
        let json = CString::new(edit.to_json()).unwrap();
        let mut engine = crate::GcEngine::for_test();
        let mut error = [0u8; 256];
        let code = unsafe {
            crate::gc_edit_set_json(
                &mut engine,
                json.as_ptr(),
                json.as_bytes().len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_OK);
        let stored = engine.edit.lock().unwrap().clone().expect("stored");
        assert_eq!(stored.retouch, edit.retouch);

        let bad = CString::new(edit.to_json().replace("\"clone\"", "\"unknown\"")).unwrap();
        let code = unsafe {
            crate::gc_edit_set_json(
                &mut engine,
                bad.as_ptr(),
                bad.as_bytes().len(),
                error.as_mut_ptr().cast(),
                error.len(),
            )
        };
        assert_eq!(code, crate::GC_ERR_INVALID_ARGUMENT);
        assert!(error.iter().any(|b| *b != 0), "an error message");
    }

    #[test]
    fn edit_retouch_patch_rejects_unknown_method() {
        let mut edit = Edit::default();
        edit.retouch.patches.push(retouch::Patch::default());
        let json = edit.to_json();
        let mut value: serde_json::Value = serde_json::from_str(&json).unwrap();
        value["retouch"]["patches"][0]["method"] = serde_json::json!("Unknown");
        let bad = serde_json::to_string(&value).unwrap();
        assert!(Edit::from_json(&bad).is_err());
    }

    #[test]
    fn retouch_patch_applies_and_opacity_zero_is_no_patch() {
        let mut image = WorkingImage::new(4, 4);
        for (i, v) in image.data.iter_mut().enumerate() {
            *v = (i % 7) as f32 / 7.0;
        }
        let base = apply_detail_stages_for_frame(
            &image, &Edit::default(), None, None, 0.0, (0, 0), (4, 4), false,
        )
        .unwrap();
        let mut edit = Edit::default();
        edit.retouch.patches.push(retouch::Patch {
            id: 1,
            method: retouch::Method::Heal,
            points: vec![[0.5, 0.5]],
            radius: 0.5,
            feather: 0.5,
            opacity: 1.0,
            source: Some([0.25, 0.25]),
            seed: 0,
            remove: false,
            fast: false,
            more: vec![],
        });
        let out = apply_detail_stages_for_frame(
            &image, &edit, None, None, 0.0, (0, 0), (4, 4), false,
        )
        .unwrap();
        assert!(out.data != base.data, "a patch should change the picture");
        edit.retouch.patches[0].opacity = 0.0;
        let zero = apply_detail_stages_for_frame(
            &image, &edit, None, None, 0.0, (0, 0), (4, 4), false,
        )
        .unwrap();
        assert_eq!(zero.data, base.data, "zero opacity is no patch");
    }

    #[test]
    fn retouch_patch_is_deterministic() {
        let mut image = WorkingImage::new(4, 4);
        for (i, v) in image.data.iter_mut().enumerate() {
            *v = (i % 5) as f32 / 5.0;
        }
        let mut edit = Edit::default();
        edit.retouch.patches.push(retouch::Patch {
            id: 2,
            method: retouch::Method::Heal,
            points: vec![[0.5, 0.5]],
            radius: 0.5,
            feather: 0.5,
            opacity: 1.0,
            source: Some([0.25, 0.75]),
            seed: 0,
            remove: false,
            fast: false,
            more: vec![],
        });
        let a = apply_detail_stages_for_frame(
            &image, &edit, None, None, 0.0, (0, 0), (4, 4), false,
        )
        .unwrap();
        let b = apply_detail_stages_for_frame(
            &image, &edit, None, None, 0.0, (0, 0), (4, 4), false,
        )
        .unwrap();
        assert_eq!(a.data, b.data, "the patch is deterministic");
    }

    #[test]
    fn retouch_moves_the_detail_cache_key() {
        let mut edit = Edit::default();
        let key = detail_cache_key(&edit, 0);
        edit.retouch.patches.push(retouch::Patch::default());
        assert_ne!(key, detail_cache_key(&edit, 0));
    }

    #[test]
    fn dehaze_is_a_detail_stage_and_follows_the_section_switch() {
        let mut edit = Edit::default();
        assert!(!detail_stages_act(&edit, false));
        edit.detail.dehaze = 0.4;
        assert!(detail_stages_act(&edit, false));
        assert!(edit.detail.dehaze_options().is_some());
        edit.detail.enabled = false;
        assert!(!detail_stages_act(&edit, false));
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

    // ---- M2 masks: the hard invariants ----

    use crate::mask::{Component, LocalLook, Mask, MaskEntry, MaskSet, Shape};

    fn all_one(radius: f32) -> Mask {
        Mask {
            components: vec![Component {
                shape: Shape::Radial {
                    center: [0.5, 0.5],
                    radius: [radius, radius],
                    angle: 0.0,
                    feather: 0.0,
                },
                ..Default::default()
            }],
            invert: false,
        }
    }

    fn set_of(entries: Vec<MaskEntry>) -> MaskSet {
        MaskSet {
            version: crate::mask::MASK_SET_VERSION,
            masks: entries,
        }
    }

    fn entry(look: LocalLook, mask: Mask) -> MaskEntry {
        MaskEntry {
            id: 1,
            name: "m".into(),
            enabled: true,
            opacity: 1.0,
            mask,
            look,
        }
    }

    fn picture(w: usize, h: usize) -> WorkingImage {
        let mut data = Vec::with_capacity(w * h * 3);
        for y in 0..h {
            for x in 0..w {
                let fx = x as f32 / w as f32;
                let fy = y as f32 / h as f32;
                let grating = if (x / 3 + y / 3) % 2 == 0 { 0.08 } else { -0.08 };
                data.push(0.18 + 0.2 * fx + grating);
                data.push(0.2 + 0.15 * fy - grating);
                data.push(0.16 + 0.1 * (fx + fy) + 0.5 * grating);
            }
        }
        WorkingImage::from_data(w, h, data).expect("a working picture")
    }

    fn bits(a: &[f32], b: &[f32]) -> bool {
        a.len() == b.len() && a.iter().zip(b).all(|(x, y)| x.to_bits() == y.to_bits())
    }

    fn max_diff(a: &[f32], b: &[f32]) -> f32 {
        assert_eq!(a.len(), b.len());
        a.iter()
            .zip(b)
            .map(|(x, y)| (x - y).abs())
            .fold(0.0f32, f32::max)
    }

    fn sharpen_edit(iterations: u32) -> Edit {
        let mut edit = Edit::default();
        edit.sharpen.enabled = true;
        edit.sharpen.iterations = iterations;
        edit.sharpen.auto_threshold = false;
        edit.sharpen.threshold = 0.0;
        edit
    }

    #[test]
    fn capture_sharpen_acts_on_and_is_no_work_off() {
        let pic = picture(64, 48);
        let on = sharpen_edit(10);
        let mut off = Edit::default();
        off.sharpen.enabled = false;
        let sharpened = apply_detail_stages_for_frame(
            &pic, &on, None, None, 0.0, (0, 0), (64, 48), true,
        )
        .expect("sharpened");
        let plain = apply_detail_stages_for_frame(
            &pic, &off, None, None, 0.0, (0, 0), (64, 48), false,
        )
        .expect("plain");
        // The switch off is no work and the bytes stay the picture's own.
        assert!(bits(&plain.data, &pic.data));
        assert!(max_diff(&sharpened.data, &plain.data) > 1e-3);
    }

    #[test]
    fn capture_sharpen_is_deterministic_across_two_runs() {
        let pic = picture(64, 48);
        let edit = sharpen_edit(10);
        let a = apply_detail_stages_for_frame(
            &pic, &edit, None, None, 0.0, (0, 0), (64, 48), true,
        )
        .expect("first");
        let b = apply_detail_stages_for_frame(
            &pic, &edit, None, None, 0.0, (0, 0), (64, 48), true,
        )
        .expect("second");
        assert!(bits(&a.data, &b.data));
    }

    #[test]
    #[ignore]
    fn capture_sharpen_timing_at_full_and_preview() {
        for (w, h, label) in [
            (6000usize, 4000usize, "full 24 MP"),
            (1600, 1067, "preview 1600 px"),
        ] {
            let mut image = picture(w, h);
            let edit = sharpen_edit(10);
            let options = edit.sharpen.settings();
            let start = std::time::Instant::now();
            let _ = capture_sharpen::sharpen(&mut image, &options, None, 1.0);
            println!("{label} ({w} x {h}): {:?}", start.elapsed());
        }
    }

    #[test]
    fn detail_cache_key_moves_with_every_capture_sharpen_field() {
        let base = Edit::default();
        let key = detail_cache_key(&base, 0);
        assert_eq!(key, detail_cache_key(&base, 0), "the same edit, the same key");
        let mut moved = base.clone();
        moved.sharpen.iterations += 1;
        assert_ne!(key, detail_cache_key(&moved, 0), "iterations");
        let mut radius = base.clone();
        radius.sharpen.auto_radius = false;
        radius.sharpen.radius = 1.25;
        assert_ne!(key, detail_cache_key(&radius, 0), "radius");
        let mut threshold = base.clone();
        threshold.sharpen.auto_threshold = false;
        threshold.sharpen.threshold = 0.5;
        assert_ne!(key, detail_cache_key(&threshold, 0), "threshold");
        let mut off = base.clone();
        off.sharpen.enabled = false;
        assert_ne!(key, detail_cache_key(&off, 0), "the switch");
        assert_ne!(detail_cache_key(&base, 0), detail_cache_key(&base, 1), "the mono filter");
    }

    #[test]
    fn capture_sharpen_roi_equals_the_crop_of_the_full_develop() {
        let (w, h) = (64usize, 48usize);
        let pic = picture(w, h);
        let edit = sharpen_edit(10);
        let full = apply_detail_stages_for_frame(
            &pic, &edit, None, None, 0.0, (0, 0), (w, h), true,
        )
        .expect("full");
        // The margin carries the deconvolution's reach into the crop.
        let (x0, y0, rw, rh, margin) = (16usize, 12usize, 24usize, 20usize, 12usize);
        let (cx0, cy0) = (x0 - margin, y0 - margin);
        let (cw, ch) = (rw + 2 * margin, rh + 2 * margin);
        let crop = crop_region(&pic, cx0, cy0, cw, ch);
        let staged = apply_detail_stages_for_frame(
            &crop,
            &edit,
            Some((w, h)),
            None,
            0.0,
            (cx0, cy0),
            (w, h),
            true,
        )
        .expect("crop");
        let mut worst = 0.0f32;
        for y in 0..rh {
            for x in 0..rw {
                for c in 0..3 {
                    let f = full.data[((y0 + y) * w + x0 + x) * 3 + c];
                    let g = staged.data[((margin + y) * cw + margin + x) * 3 + c];
                    worst = worst.max((f - g).abs());
                }
            }
        }
        assert!(worst < 1e-2, "sharpen ROI differs from the full crop: {worst}");
    }

    fn finish_with_locals(
        engine: &GcEngine,
        edit: &Edit,
        working: &WorkingImage,
        set: Option<&MaskSet>,
    ) -> Vec<f32> {
        if let Some(set) = set {
            *engine.masks.lock().unwrap() = Some(set.clone());
        }
        let view = mask_view(engine, working.width, working.height);
        let locals = view
            .as_ref()
            .map(|v| crate::mask::convert::locals(&v.set, None, &v.rasters))
            .unwrap_or_default();
        let width = working.width as f32;
        let position = move |x: usize, y: usize| {
            ((x as f32 + 0.5) / width, (y as f32 + 0.5) / width)
        };
        finish_working(
            engine,
            edit,
            FujifilmRequest::default(),
            0.0,
            working,
            &locals,
            &position,
        )
        .expect("the finish")
    }

    #[test]
    fn an_empty_mask_list_is_the_no_mask_path() {
        let engine = GcEngine::for_test();
        let edit = Edit::default();
        let pic = picture(8, 6);
        let plain = finish_with_locals(&engine, &edit, &pic, None);
        let empty = finish_with_locals(&engine, &edit, &pic, Some(&set_of(Vec::new())));
        assert!(bits(&plain, &empty));
    }

    #[test]
    fn a_mask_of_one_equals_the_global_adjustment() {
        let engine = GcEngine::for_test();
        let pic = picture(8, 6);
        let mut global = Edit::default();
        global.light.exposure = 0.35;
        global.light.tone.contrast = 1.1;
        let mut local = Edit::default();
        local.light.exposure = 0.0;
        let set = set_of(vec![entry(
            LocalLook {
                exposure: 0.35,
                contrast: 1.1,
                ..Default::default()
            },
            all_one(10.0),
        )]);
        let a = finish_with_locals(&engine, &global, &pic, None);
        let b = finish_with_locals(&engine, &local, &pic, Some(&set));
        // One 8-bit code is 3.9e-3; the blend's f32 rounding shows at
        // 2.9e-6 through the tone curve, far inside one code.
        assert!(max_diff(&a, &b) < 1e-4, "max {}", max_diff(&a, &b));
    }

    #[test]
    fn a_mask_of_zero_is_the_unmasked_result() {
        let engine = GcEngine::for_test();
        let edit = Edit::default();
        let pic = picture(8, 6);
        let plain = finish_with_locals(&engine, &edit, &pic, None);
        let zero = Component {
            shape: Shape::Linear {
                from: [0.0, 0.0],
                to: [0.0, 0.0],
            },
            ..Default::default()
        };
        let set = set_of(vec![entry(
            LocalLook {
                exposure: 1.0,
                ..Default::default()
            },
            Mask {
                components: vec![zero],
                invert: false,
            },
        )]);
        let masked = finish_with_locals(&engine, &edit, &pic, Some(&set));
        assert!(bits(&plain, &masked));
    }

    #[test]
    fn two_masks_of_a_parameter_add_up_like_one() {
        let engine = GcEngine::for_test();
        let pic = picture(8, 6);
        let edit = Edit::default();
        let two = set_of(vec![
            entry(
                LocalLook {
                    exposure: 0.25,
                    ..Default::default()
                },
                all_one(10.0),
            ),
            MaskEntry {
                id: 2,
                look: LocalLook {
                    exposure: 0.25,
                    ..Default::default()
                },
                ..entry(LocalLook::default(), all_one(10.0))
            },
        ]);
        let one = set_of(vec![entry(
            LocalLook {
                exposure: 0.5,
                ..Default::default()
            },
            all_one(10.0),
        )]);
        let a = finish_with_locals(&engine, &edit, &pic, Some(&one));
        let b = finish_with_locals(&engine, &edit, &pic, Some(&two));
        assert!(max_diff(&a, &b) <= 1e-6);
    }

    fn view_of(set: &MaskSet, w: usize, h: usize) -> MaskViewData {
        MaskViewData::of(set.clone(), w, h)
    }

    #[test]
    fn a_develop_mask_of_one_equals_the_global_stage() {
        let pic = picture(32, 24);
        let frame = (32, 24);
        let mut global = Edit::default();
        global.detail.texture = 0.6;
        global.detail.dehaze = 0.4;
        let a = apply_detail_stages_for_frame(&pic, &global, None, None, 0.0, (0, 0), frame, false)
            .expect("global stages");
        let mut local = Edit::default();
        local.detail.texture = 0.0;
        local.detail.dehaze = 0.0;
        let set = set_of(vec![entry(
            LocalLook {
                texture: 0.6,
                dehaze: 0.4,
                ..Default::default()
            },
            all_one(10.0),
        )]);
        let view = view_of(&set, frame.0, frame.1);
        let b = apply_detail_stages_for_frame(&pic, &local, None, Some(&view), 0.0, (0, 0), frame, false)
            .expect("local stages");
        let delta = max_diff(&a.data, &b.data);
        assert!(delta < 1e-6, "local texture differs from global by {delta}");
    }

    #[test]
    fn a_develop_mask_of_zero_leaves_the_picture() {
        let pic = picture(32, 24);
        let edit = Edit::default();
        let mask = Mask {
            components: vec![Component {
                shape: Shape::Linear {
                    from: [1.0, 1.0],
                    to: [1.0, 1.0],
                },
                ..Default::default()
            }],
            invert: false,
        };
        let set = set_of(vec![entry(
            LocalLook {
                texture: 0.6,
                ..Default::default()
            },
            mask,
        )]);
        let view = view_of(&set, 32, 24);
        let out = apply_detail_stages_for_frame(
            &pic,
            &edit,
            None,
            Some(&view),
            0.0,
            (0, 0),
            (32, 24),
            false,
        )
        .expect("local stages");
        assert!(bits(&pic.data, &out.data));
    }

    #[test]
    fn a_crop_with_a_mask_matches_the_full_develop_inside() {
        let (w, h) = (240usize, 180usize);
        let pic = picture(w, h);
        let frame = (w, h);
        let edit = Edit::default();
        let mask = Mask {
            components: vec![Component {
                shape: Shape::Radial {
                    center: [0.5, 0.5],
                    radius: [0.3, 0.3],
                    angle: 0.0,
                    feather: 0.5,
                },
                ..Default::default()
            }],
            invert: false,
        };
        let set = set_of(vec![entry(
            LocalLook {
                clarity: 0.4,
                structure: 0.4,
                ..Default::default()
            },
            mask,
        )]);
        let view = view_of(&set, frame.0, frame.1);
        let full = apply_detail_stages_for_frame(&pic, &edit, None, Some(&view), 0.0, (0, 0), frame, false)
            .expect("full");
        // The mask must move the picture, or the seam proves nothing.
        let moved = max_diff(&full.data, &pic.data);
        assert!(moved > 1e-3, "the mask barely moved the picture: {moved}");
        // A 48x36 region at (96,72). The clarity/structure radii on a
        // 240 px long edge are 8 and 20 px; a 28 px margin covers them.
        let (x0, y0, margin) = (96usize, 72usize, 28usize);
        let (rw, rh) = (48usize, 36usize);
        let (cx0, cy0) = (x0 - margin, y0 - margin);
        let (cw, ch) = (rw + 2 * margin, rh + 2 * margin);
        let crop = crop_region(&pic, cx0, cy0, cw, ch);
        let staged = apply_detail_stages_for_frame(
            &crop,
            &edit,
            Some(frame),
            Some(&view),
            0.0,
            (cx0, cy0),
            frame,
            false,
        )
        .expect("crop");
        let mut worst = 0.0f32;
        for y in 0..rh {
            for x in 0..rw {
                for c in 0..3 {
                    let f = full.data[((y0 + y) * w + x0 + x) * 3 + c];
                    let g = staged.data[((margin + y) * cw + margin + x) * 3 + c];
                    worst = worst.max((f - g).abs());
                }
            }
        }
        assert!(worst < 2e-2, "seam of {worst} in the interior");
    }

    // ---- M2 measurement (Study): release, alone, FUJIFY_M2_MEASURE=1 ----

    #[cfg(windows)]
    fn working_set_bytes() -> u64 {
        use std::ffi::c_void;
        #[repr(C)]
        #[allow(dead_code)]
        struct Counters {
            cb: u32,
            page_fault_count: u32,
            peak_working_set_size: usize,
            working_set_size: usize,
            quota_peak_paged_pool_usage: usize,
            quota_paged_pool_usage: usize,
            quota_peak_non_paged_pool_usage: usize,
            quota_non_paged_pool_usage: usize,
            pagefile_usage: usize,
            peak_pagefile_usage: usize,
        }
        #[link(name = "Kernel32")]
        unsafe extern "system" {
            fn GetCurrentProcess() -> *mut c_void;
        }
        #[link(name = "psapi")]
        unsafe extern "system" {
            fn K32GetProcessMemoryInfo(
                process: *mut c_void,
                counters: *mut Counters,
                cb: u32,
            ) -> i32;
        }
        unsafe {
            let mut c: Counters = std::mem::zeroed();
            let cb = std::mem::size_of::<Counters>() as u32;
            K32GetProcessMemoryInfo(GetCurrentProcess(), &mut c, cb);
            c.working_set_size as u64
        }
    }

    #[cfg(not(windows))]
    fn working_set_bytes() -> u64 {
        0
    }

    fn timing_picture(w: usize, h: usize) -> WorkingImage {
        let mut data = Vec::with_capacity(w * h * 3);
        for y in 0..h {
            for x in 0..w {
                let fx = x as f32 / w as f32;
                let fy = y as f32 / h as f32;
                let grating = if (x / 3 + y / 3) % 2 == 0 { 0.06 } else { -0.06 };
                data.push(0.18 + 0.2 * fx + grating);
                data.push(0.2 + 0.15 * fy - grating);
                data.push(0.16 + 0.1 * (fx + fy) + 0.5 * grating);
            }
        }
        WorkingImage::from_data(w, h, data).expect("a working picture")
    }

    fn measurement_set(count: usize) -> MaskSet {
        let masks = (0..count)
            .map(|i| MaskEntry {
                id: i as u64 + 1,
                name: format!("m{i}"),
                enabled: true,
                opacity: 1.0,
                mask: Mask {
                    components: vec![Component {
                        shape: Shape::Radial {
                            center: [0.2 + 0.6 * (i as f32 / count.max(1) as f32), 0.4],
                            radius: [0.18, 0.22],
                            angle: 15.0,
                            feather: 0.5,
                        },
                        ..Default::default()
                    }],
                    invert: false,
                },
                look: LocalLook {
                    exposure: 0.2,
                    texture: 0.3,
                    clarity: 0.2,
                    structure: 0.1,
                    dehaze: 0.2,
                    defringe: 0.3,
                    noise: 0.2,
                    ..Default::default()
                },
            })
            .collect();
        set_of(masks)
    }

    #[test]
    #[ignore]
    fn mask_time_and_memory_at_26_and_61_megapixels() {
        if std::env::var("FUJIFY_M2_MEASURE").is_err() {
            return;
        }
        let sizes = [("26 MP", 6240usize, 4160usize), ("61 MP", 9504, 6336)];
        for (label, w, h) in sizes {
            for masks in [0usize, 1, 4, 8] {
                let pic = timing_picture(w, h);
                let set = measurement_set(masks);
                let view = MaskViewData::of(set.clone(), w, h);
                let edit = Edit::default();
                let engine = GcEngine::for_test();
                *engine.masks.lock().unwrap() = Some(set.clone());
                let locals = crate::mask::convert::locals(&set, None, &view.rasters);
                let width = w as f32;
                let position = move |x: usize, y: usize| {
                    ((x as f32 + 0.5) / width, (y as f32 + 0.5) / width)
                };
                let baseline = working_set_bytes();
                let stop = std::sync::Arc::new(std::sync::atomic::AtomicBool::new(false));
                let peak = std::sync::Arc::new(std::sync::atomic::AtomicU64::new(0));
                let watcher = {
                    let stop = stop.clone();
                    let peak = peak.clone();
                    std::thread::spawn(move || {
                        while !stop.load(std::sync::atomic::Ordering::Relaxed) {
                            let now = working_set_bytes();
                            peak.fetch_max(now, std::sync::atomic::Ordering::Relaxed);
                            std::thread::sleep(std::time::Duration::from_millis(2));
                        }
                    })
                };
                let t0 = std::time::Instant::now();
                let developed =
                    apply_detail_stages_for_frame(
                        &pic,
                        &edit,
                        None,
                        Some(&view),
                        0.0,
                        (0, 0),
                        (w, h),
                        false,
                    )
                        .expect("develop");
                let t_develop = t0.elapsed();
                let t1 = std::time::Instant::now();
                let _ = finish_working(
                    &engine,
                    &edit,
                    FujifilmRequest::default(),
                    0.0,
                    &developed,
                    &locals,
                    &position,
                )
                .expect("finish");
                let t_finish = t1.elapsed();
                stop.store(true, std::sync::atomic::Ordering::Relaxed);
                watcher.join().unwrap();
                let peak = peak.load(std::sync::atomic::Ordering::Relaxed);
                let delta = peak.saturating_sub(baseline);
                println!(
                    "M2 {label} {masks} masks: develop {} ms, finish {} ms, peak delta {} MB",
                    t_develop.as_millis(),
                    t_finish.as_millis(),
                    delta / (1024 * 1024)
                );
                drop(developed);
                drop(pic);
                drop(view);
            }
        }
    }
}
