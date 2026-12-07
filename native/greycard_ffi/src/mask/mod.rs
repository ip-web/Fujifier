// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: local adjustments (masks). A mask is a weight field 0…1 over
// the developed picture, in units of the picture's width (`u` 0…1
// across, `v` 0…aspect down). The weight blends a mask's look of the
// develop controls into the picture before the Fujifilm look, so the
// look table sees an adjusted scene and stays unchanged.

use serde::{Deserialize, Serialize};

pub mod brush;
pub mod convert;
pub mod linear;
pub mod mask;
pub mod radial;
pub mod range;

pub use self::brush::{Bitmap, Stroke, StrokeOp};
pub use self::mask::{MaskPlane, MaskRegion};
pub use self::range::Sample;

/// Hermite's step from `e0` to `e1`, a hard step when they meet, `e1`
/// itself on the high side. The vendored `mask::smoothstep`, to the
/// operation.
pub fn smoothstep(e0: f32, e1: f32, x: f32) -> f32 {
    if e1 - e0 < 1e-6 {
        return if x < e1 { 0.0 } else { 1.0 };
    }
    let t = ((x - e0) / (e1 - e0)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

/// The version of the serialized mask set this build speaks. The ABI
/// refuses any other, naming both values.
pub const MASK_SET_VERSION: u32 = 1;

/// How many masks a picture may carry, the vendored `MAX_MASKS`.
pub const MAX_MASKS: usize = 16;

/// The serialized mask set: one JSON document, never a pointer-heavy
/// struct. Positions are frame-relative and survive resolution
/// changes and crops.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct MaskSet {
    pub version: u32,
    #[serde(default)]
    pub masks: Vec<MaskEntry>,
}

/// One mask and its look: a stable id for the panel, the weight
/// field, and the local adjustment values in GreyCard units (the
/// units the global mapper writes).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct MaskEntry {
    pub id: u64,
    pub name: String,
    pub enabled: bool,
    pub opacity: f32,
    pub mask: Mask,
    pub look: LocalLook,
}

impl Default for MaskEntry {
    fn default() -> Self {
        Self {
            id: 0,
            name: String::new(),
            enabled: true,
            opacity: 1.0,
            mask: Mask::default(),
            look: LocalLook::default(),
        }
    }
}

impl MaskEntry {
    /// The weight scale: the opacity held to 0…1, and whole for a
    /// value that is not a number, as the vendored `strength` is.
    pub fn strength(&self) -> f32 {
        if self.opacity.is_nan() {
            1.0
        } else {
            self.opacity.clamp(0.0, 1.0)
        }
    }
}

/// A weight field: shapes in order, joined by their modes, the whole
/// optionally inverted, its edge optionally snapped to the picture.
#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Mask {
    pub components: Vec<Component>,
    pub invert: bool,
    /// Refine edge, 0 to 1: the composed weight put through the guided
    /// filter against the developed picture. Left out of the document
    /// at zero, so a set written before it stays byte-identical.
    #[serde(skip_serializing_if = "is_zero")]
    pub refine: f32,
}

fn is_zero(v: &f32) -> bool {
    *v == 0.0
}

/// One shape in a mask, and how it joins what is before it.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Component {
    pub shape: Shape,
    pub mode: Mode,
    pub invert: bool,
    pub enabled: bool,
}

impl Default for Component {
    fn default() -> Self {
        Self {
            shape: Shape::Linear {
                from: [0.0, 0.0],
                to: [0.0, 1.0],
            },
            mode: Mode::Add,
            invert: false,
            enabled: true,
        }
    }
}

/// How a component joins what is before it in the mask.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Mode {
    /// Where either is.
    #[default]
    Add,
    /// Taken away from what is there.
    Subtract,
    /// Only where both are.
    Intersect,
}

impl Mask {
    /// The mask's weight at (u, v), its brushes sampled from
    /// `rasters`, range shapes from `sample`; `0` for a shape whose
    /// raster is missing. The join is the vendored law
    /// (`greycard-edit`'s `Mask::at_cut`): add, subtract, intersect,
    /// each shape optionally inverted, the acc held to 0…1, and the
    /// whole mask inverted last.
    pub fn weight(
        &self,
        u: f32,
        v: f32,
        sample: Option<Sample>,
        rasters: &[Option<Bitmap>],
    ) -> f32 {
        mask::weight(self, u, v, sample, rasters)
    }

    /// Whether the mask says nothing: no components, or none enabled.
    pub fn is_empty(&self) -> bool {
        !self.components.iter().any(|c| c.enabled)
    }

    /// The mask's brushes as bitmaps, one per component: a brush at
    /// `aspect` (height over width) tall, painted from its strokes.
    /// Analytic shapes and disabled components leave none.
    pub fn rasterize_brushes(&self, aspect: f32) -> Vec<Option<Bitmap>> {
        self.components
            .iter()
            .map(|c| match (&c.shape, c.enabled) {
                (Shape::Brush { strokes }, true) => Some(Bitmap::of(strokes, aspect)),
                _ => None,
            })
            .collect()
    }

    /// The weight field of the mask over `region`, row-major f32. The
    /// way the crop path and the seam tests ask for exactly the
    /// rectangle they need, at their own pixel density.
    pub fn rasterize(
        &self,
        region: MaskRegion,
        source: Option<&dyn range::MaskSampleSource>,
        rasters: &[Option<Bitmap>],
    ) -> MaskPlane {
        mask::rasterize(self, region, source, rasters)
    }

    /// Reject what the engine cannot evaluate: a radial with no
    /// radius, a refine edge outside 0…1, and any non-finite number.
    fn validate(&self) -> Result<(), String> {
        if !self.refine.is_finite() || !(0.0..=1.0).contains(&self.refine) {
            return Err("a mask refine edge must be 0 to 1".into());
        }
        for c in &self.components {
            if let Shape::Radial { radius, .. } = &c.shape {
                if !(radius[0] > 0.0 && radius[1] > 0.0) {
                    return Err("a radial mask needs a positive radius".into());
                }
            }
            if !c.shape.is_finite() {
                return Err("a mask has a non-finite number".into());
            }
        }
        Ok(())
    }
}

/// A shape: one of the five the ABI knows.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all = "snake_case")]
pub enum Shape {
    /// One on the `from` side of the line through `from` at right
    /// angles to `from`-`to`, nothing beyond the like line through
    /// `to`, eased between.
    Linear { from: [f32; 2], to: [f32; 2] },
    /// One inside an ellipse at `center` with `radius` along its own
    /// axes, turned by `angle` degrees, fading over the outer
    /// `feather` fraction to nothing at the edge.
    Radial {
        center: [f32; 2],
        radius: [f32; 2],
        #[serde(default)]
        angle: f32,
        feather: f32,
    },
    /// Painted: its strokes in order.
    Brush { strokes: Vec<Stroke> },
    /// A window on the sample's lightness, in Oklab L.
    Luminance {
        low: f32,
        high: f32,
        #[serde(default)]
        low_feather: f32,
        #[serde(default)]
        high_feather: f32,
    },
    /// A window on the sample's color in Oklch.
    #[serde(rename = "color")]
    Color {
        hue: f32,
        #[serde(default = "range::width_default")]
        width: f32,
        #[serde(default)]
        hue_feather: f32,
        #[serde(default)]
        chroma: f32,
        #[serde(default)]
        chroma_feather: f32,
    },
}

impl Shape {
    /// Whether the shape reads the picture's sample (a range shape).
    pub fn is_range(&self) -> bool {
        matches!(self, Shape::Luminance { .. } | Shape::Color { .. })
    }

    /// Whether the shape reads the picture's color, which needs the
    /// mean about a pixel.
    pub fn is_color(&self) -> bool {
        matches!(self, Shape::Color { .. })
    }

    /// Whether the shape is a raster made elsewhere (a brush).
    pub fn is_brush(&self) -> bool {
        matches!(self, Shape::Brush { .. })
    }

    fn is_finite(&self) -> bool {
        match self {
            Shape::Linear { from, to } => {
                from.iter().chain(to.iter()).all(|v| v.is_finite())
            }
            Shape::Radial {
                center,
                radius,
                angle,
                feather,
            } => {
                center
                    .iter()
                    .chain(radius.iter())
                    .all(|v| v.is_finite())
                    && angle.is_finite()
                    && feather.is_finite()
            }
            Shape::Brush { strokes } => strokes.iter().all(|s| s.is_finite()),
            Shape::Luminance {
                low,
                high,
                low_feather,
                high_feather,
            } => [low, high, low_feather, high_feather]
                .iter()
                .all(|v| v.is_finite()),
            Shape::Color {
                hue,
                width,
                hue_feather,
                chroma,
                chroma_feather,
            } => [hue, width, hue_feather, chroma, chroma_feather]
                .iter()
                .all(|v| v.is_finite()),
        }
    }
}

/// The local adjustment values in GreyCard units, the same the global
/// mapper writes. The identity is zero for every field but contrast,
/// whose identity is the slope 1.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct LocalLook {
    /// Stops.
    pub exposure: f32,
    /// Slope about mid grey, 1 is none.
    pub contrast: f32,
    pub highlights: f32,
    pub shadows: f32,
    pub whites: f32,
    /// A fraction, ±0.3.
    pub blacks: f32,
    /// A Kelvin light, or none for the develop's own.
    pub temperature: Option<f64>,
    /// Duv, added to the temperature's.
    pub tint: f64,
    pub saturation: f32,
    pub vibrance: f32,
    /// A uniform Oklab hue rotation, degrees, −180…180. The vendored
    /// mixer's eight bands all turn by it, so the shift is the same at
    /// every hue.
    pub hue_shift: f32,
    /// Colorize: an Oklab hue, degrees, and how far toward it, 0…1.
    #[serde(default)]
    pub colorize_hue: f32,
    #[serde(default)]
    pub colorize_amount: f32,
    pub texture: f32,
    pub clarity: f32,
    pub structure: f32,
    pub dehaze: f32,
    /// A defringe amount, 0…1.
    pub defringe: f32,
    /// A noise-reduction amount, 0…1 (`strength = 0.1 + 2.9·N`).
    pub noise: f32,
    /// The output sharpen's share of the picture's, −1…2 (Fujify's
    /// Sharpness 0…100 maps to 0…2, the global `A / 50` amount).
    pub sharpen: f32,
    pub sharpen_radius: Option<f32>,
    pub sharpen_threshold: Option<f32>,
}

impl Default for LocalLook {
    fn default() -> Self {
        Self {
            exposure: 0.0,
            contrast: 1.0,
            highlights: 0.0,
            shadows: 0.0,
            whites: 0.0,
            blacks: 0.0,
            temperature: None,
            tint: 0.0,
            saturation: 0.0,
            vibrance: 0.0,
            hue_shift: 0.0,
            colorize_hue: 0.0,
            colorize_amount: 0.0,
            texture: 0.0,
            clarity: 0.0,
            structure: 0.0,
            dehaze: 0.0,
            defringe: 0.0,
            noise: 0.0,
            sharpen: 0.0,
            sharpen_radius: None,
            sharpen_threshold: None,
        }
    }
}

impl LocalLook {
    /// Whether every look value is finite, as a hand-edited or
    /// machine-written document may not be.
    pub fn is_finite(&self) -> bool {
        [
            self.exposure,
            self.contrast,
            self.highlights,
            self.shadows,
            self.whites,
            self.blacks,
            self.saturation,
            self.vibrance,
            self.hue_shift,
            self.colorize_hue,
            self.colorize_amount,
            self.texture,
            self.clarity,
            self.structure,
            self.dehaze,
            self.defringe,
            self.noise,
            self.sharpen,
        ]
        .iter()
        .all(|v| v.is_finite())
            && self.tint.is_finite()
            && self.temperature.is_none_or(|t| t.is_finite())
            && self.sharpen_radius.is_none_or(|r| r.is_finite())
            && self.sharpen_threshold.is_none_or(|t| t.is_finite())
    }

    /// Whether any develop-side control acts: texture, clarity,
    /// structure, dehaze, defringe or noise.
    pub fn acts_on_develop(&self) -> bool {
        self.texture != 0.0
            || self.clarity != 0.0
            || self.structure != 0.0
            || self.dehaze != 0.0
            || self.defringe != 0.0
            || self.noise != 0.0
    }
}

impl MaskSet {
    /// Parse a serialized mask set. Invalid JSON, a version this
    /// build does not speak, an unknown shape kind and a non-positive
    /// radius are errors; unknown fields are ignored, so a sidecar
    /// from a later build still loads.
    pub fn from_json(json: &str) -> Result<Self, String> {
        let set: Self =
            serde_json::from_str(json).map_err(|e| format!("invalid mask JSON: {e}"))?;
        if set.version != MASK_SET_VERSION {
            return Err(format!(
                "unsupported mask set version {}, expected {}",
                set.version, MASK_SET_VERSION
            ));
        }
        if set.masks.len() > MAX_MASKS {
            return Err(format!("{} masks of {} allowed", set.masks.len(), MAX_MASKS));
        }
        for entry in &set.masks {
            if !entry.opacity.is_finite() || !entry.look.is_finite() {
                return Err("a mask has a non-finite number".into());
            }
            entry.mask.validate()?;
        }
        Ok(set)
    }

    /// Whether any entry has a develop-side control acting, which the
    /// S22 detail cache must not serve.
    pub fn acts_on_develop(&self) -> bool {
        self.masks
            .iter()
            .any(|m| m.enabled && m.strength() > 0.0 && m.look.acts_on_develop())
    }
}