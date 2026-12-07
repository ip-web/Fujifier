// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: the ABI's serialized masks into the vendored finish's locals.
// The finish-hosted controls (exposure, tone, white balance, colour,
// output-sharpen share) ride the vendored local blend, which adds the
// same parameters the global look adds, before the Fujifilm stage.
// The develop-side controls are left at zero here: they are applied
// in the develop as a delta blend (preview::apply_local_develop), so
// a mask of one equals the rail's own global application exactly.

use std::sync::Arc;

use greycard_core::image::WorkingImage;
use greycard_edit::brush::{Raster, Stroke as GcStroke};
use greycard_edit::mask as gc;
use greycard_edit::mixer::BANDS;
use greycard_edit::output_sharpen::{RADIUS_MAX, RADIUS_MIN, SHARE_MAX, SHARE_MIN, THRESHOLD_MAX};
use greycard_edit::white::LocalWhite;
use greycard_edit::{Adjustment, Color, Detail, Light, Look, Mixer, Tint, Tone};
use greycard_render::finish::{Local, RasterRef};

use crate::mask::{Bitmap, LocalLook, MaskEntry, MaskSet, Shape, StrokeOp};

/// The entry's mask as the vendored one, so `Local::of` can read it.
/// A brush joins as a raster shape with no strokes of its own: its
/// bitmap comes in `rasters`, as the vendored `rasterize` would give.
pub fn gc_mask(entry: &MaskEntry) -> gc::Mask {
    let component = |c: &crate::mask::Component| gc::Component {
        shape: match &c.shape {
            Shape::Linear { from, to } => gc::Shape::Linear {
                from: *from,
                to: *to,
            },
            Shape::Radial {
                center,
                radius,
                angle,
                feather,
            } => gc::Shape::Radial {
                center: *center,
                radius: *radius,
                angle: *angle,
                feather: *feather,
            },
            Shape::Brush { .. } => gc::Shape::Brush {
                strokes: Vec::<GcStroke>::new(),
            },
            Shape::Luminance {
                low,
                high,
                low_feather,
                high_feather,
            } => gc::Shape::Luminance {
                low: *low,
                high: *high,
                low_feather: *low_feather,
                high_feather: *high_feather,
            },
            Shape::Color {
                hue,
                width,
                hue_feather,
                chroma,
                chroma_feather,
            } => gc::Shape::Color {
                hue: *hue,
                width: *width,
                hue_feather: *hue_feather,
                chroma: *chroma,
                chroma_feather: *chroma_feather,
            },
        },
        mode: match c.mode {
            crate::mask::Mode::Add => gc::Mode::Add,
            crate::mask::Mode::Subtract => gc::Mode::Subtract,
            crate::mask::Mode::Intersect => gc::Mode::Intersect,
        },
        invert: c.invert,
        enabled: c.enabled,
    };
    gc::Mask {
        components: entry.mask.components.iter().map(component).collect(),
        invert: entry.mask.invert,
        refine: entry.mask.refine,
    }
}

/// Refine every local whose mask asks for it against `picture`, the
/// developed frame its coordinates live in. The guide picture is made
/// once; a local at refine zero is untouched, so the no-refine path
/// stays the current one. `aspect` is the picture's height over width,
/// `exposure` the finish's scene exposure and `stops` the picture's
/// shown exposure, as the vendored export passes them.
pub fn refine_locals(
    locals: &mut [Local],
    picture: &WorkingImage,
    aspect: f32,
    exposure: f32,
    stops: f32,
) {
    if !locals
        .iter()
        .any(|l| l.enabled && l.mask.refine > 0.0)
    {
        return;
    }
    let guide = greycard_render::refine::mask_picture(picture);
    for local in locals.iter_mut() {
        if local.enabled && local.mask.refine > 0.0 {
            local.refine(&guide, aspect, exposure, stops);
        }
    }
}

/// The vendored raster of a bitmap painted here: its paint, and its
/// cut once a subtract stroke made one. Painted once per view, never
/// per finish.
pub fn vendors(bmp: &Bitmap) -> Raster {
    if bmp.cut.is_empty() {
        Raster::from_data(bmp.aspect, bmp.width, bmp.data.clone())
    } else {
        Raster::from_planes(bmp.aspect, bmp.width, bmp.data.clone(), bmp.cut.clone())
    }
}

/// The look as the vendored one: the finish-hosted controls, the
/// develop-side ones zero, the mixer off (Fujify's local set has no
/// HSL), and the colour only when a slider moves so no Oklab pass or
/// reference plane is made for a tone-only mask.
pub fn look(l: &LocalLook) -> Look {
    let tone = l.contrast;
    Look {
        light: Light {
            enabled: true,
            exposure: l.exposure,
            tone: Tone {
                contrast: if tone == 0.0 { 1.0 } else { tone },
                highlights: l.highlights,
                midtones: 0.0,
                shadows: l.shadows,
                whites: l.whites,
                blacks: l.blacks,
                dynamic_range: None,
            },
            baseline: None,
        },
        curves: Default::default(),
        mixer: Mixer {
            enabled: l.hue_shift.abs() > 1e-6,
            hue: [l.hue_shift; BANDS],
            ..Default::default()
        },
        color: Color {
            enabled: l.saturation != 0.0 || l.vibrance != 0.0,
            saturation: l.saturation,
            vibrance: l.vibrance,
        },
        grading: Default::default(),
        tint: if l.colorize_amount > 0.0 {
            Tint::new(l.colorize_hue, l.colorize_amount.clamp(0.0, 1.0))
        } else {
            Tint::default()
        },
        white_balance: match l.temperature {
            Some(temperature) => LocalWhite::Absolute {
                temperature,
                tint: l.tint,
            },
            None => LocalWhite::Off,
        },
        detail: Detail {
            enabled: true,
            texture: 0.0,
            clarity: 0.0,
            structure: 0.0,
            dehaze: 0.0,
            sharpen: 0.0,
            output_sharpen: l.sharpen.clamp(SHARE_MIN, SHARE_MAX),
            output_sharpen_radius: l
                .sharpen_radius
                .map(|r| r.clamp(RADIUS_MIN, RADIUS_MAX)),
            output_sharpen_threshold: l
                .sharpen_threshold
                .map(|t| t.clamp(0.0, THRESHOLD_MAX)),
        },
        grain: Default::default(),
    }
}

/// The entry as a vendored adjustment.
pub fn adjustment(entry: &MaskEntry) -> Adjustment {
    Adjustment {
        id: entry.id,
        name: entry.name.clone(),
        enabled: entry.enabled,
        mask: gc_mask(entry),
        look: look(&entry.look),
        opacity: entry.strength(),
    }
}

/// The finish locals of the mask set, its brushes as the bitmaps a
/// view already painted.
pub fn locals(
    set: &MaskSet,
    white: Option<&greycard_edit::WhiteShift>,
    rasters: &[Vec<Option<Bitmap>>],
) -> Vec<Local> {
    set.masks
        .iter()
        .enumerate()
        .filter(|(_, m)| m.enabled && m.strength() > 0.0)
        .take(greycard_render::finish::MAX_LOCALS)
        .map(|(i, m)| {
            let a = adjustment(m);
            let rv = rasters
                .get(i)
                .map(|per| {
                    per.iter()
                        .map(|o| o.as_ref().map(|b| RasterRef(Arc::new(vendors(b)))))
                        .collect()
                })
                .unwrap_or_default();
            Local::of(&a, rv, white)
        })
        .collect()
}

/// Whether any entry's brush uses a non-add stroke, which the cut
/// plane carries.
pub fn has_cut_stroke(entry: &MaskEntry) -> bool {
    entry.mask.components.iter().any(|c| match &c.shape {
        Shape::Brush { strokes } => strokes
            .iter()
            .any(|s| s.op != StrokeOp::Add),
        _ => false,
    })
}