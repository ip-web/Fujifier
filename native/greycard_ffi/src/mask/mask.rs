// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: a mask's weight at a point and over a region, the vendored
// `Mask::at_cut` join to the operation: add, subtract, intersect,
// each shape optionally inverted, a painting brush with its cut, and
// the whole mask inverted last.

use crate::mask::{
    Bitmap, Component, Mask, Mode, Sample, Shape, linear, radial, range,
};

/// A rectangle of the developed frame in width units, and the pixel
/// density to evaluate it at: what a crop develop or an export asks
/// for, so neither is given more than it needs.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct MaskRegion {
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
    pub pixels: (usize, usize),
}

/// A mask's weight field over a region, row-major f32.
#[derive(Debug, Clone, PartialEq)]
pub struct MaskPlane {
    pub width: usize,
    pub height: usize,
    pub data: Vec<f32>,
}

/// Whether the component is a brush that paints on the mask before it:
/// joined by Add and not inverted, so its paint adds and its cut takes
/// away, as the vendored `Component::paints_on_mask`.
fn paints_on_mask(c: &Component) -> bool {
    c.shape.is_brush() && c.mode == Mode::Add && !c.invert
}

/// One component's value at (u, v), before its invert and its mode.
fn value(
    c: &Component,
    i: usize,
    u: f32,
    v: f32,
    sample: Option<Sample>,
    rasters: &[Option<Bitmap>],
) -> f32 {
    match &c.shape {
        Shape::Brush { .. } => rasters
            .get(i)
            .and_then(|r| r.as_ref())
            .map_or(0.0, |r| r.at(u, v)),
        Shape::Linear { from, to } => linear::at(*from, *to, u, v),
        Shape::Radial {
            center,
            radius,
            angle,
            feather,
        } => radial::at(*center, *radius, *angle, *feather, u, v),
        Shape::Luminance {
            low,
            high,
            low_feather,
            high_feather,
        } => sample.map_or(0.0, |s| {
            range::luminance(*low, *high, *low_feather, *high_feather, s)
        }),
        Shape::Color {
            hue,
            width,
            hue_feather,
            chroma,
            chroma_feather,
        } => sample.map_or(0.0, |s| {
            range::color(*hue, *width, *hue_feather, *chroma, *chroma_feather, s)
        }),
    }
}

/// The mask's weight at (u, v). A mask with nothing live is nothing
/// everywhere, inverted or not.
pub fn weight(
    mask: &Mask,
    u: f32,
    v: f32,
    sample: Option<Sample>,
    rasters: &[Option<Bitmap>],
) -> f32 {
    if mask.is_empty() {
        return 0.0;
    }
    let mut acc = 0.0f32;
    for (i, c) in mask.components.iter().enumerate() {
        if !c.enabled {
            continue;
        }
        let s = value(c, i, u, v, sample, rasters);
        if paints_on_mask(c) {
            let cut = rasters
                .get(i)
                .and_then(|r| r.as_ref())
                .map_or(0.0, |r| r.cut_at(u, v));
            acc = (acc + s - acc * s - cut * acc).clamp(0.0, 1.0);
            continue;
        }
        let s = if c.invert { 1.0 - s } else { s };
        acc = match c.mode {
            Mode::Add => acc + s - acc * s,
            Mode::Subtract => acc * (1.0 - s),
            Mode::Intersect => acc * s,
        };
    }
    if mask.invert { 1.0 - acc } else { acc }
}

/// The weight field of the mask over `region`, row-major f32. A pixel
/// is evaluated at its own centre in the masks' units, and the sample
/// source is asked there.
pub fn rasterize(
    mask: &Mask,
    region: MaskRegion,
    source: Option<&dyn range::MaskSampleSource>,
    rasters: &[Option<Bitmap>],
) -> MaskPlane {
    let (pw, ph) = region.pixels;
    let mut data = vec![0.0f32; pw * ph];
    for y in 0..ph {
        let v = region.y + region.height * (y as f32 + 0.5) / ph as f32;
        for x in 0..pw {
            let u = region.x + region.width * (x as f32 + 0.5) / pw as f32;
            let sample = source.and_then(|s| s.sample(u, v));
            data[y * pw + x] = weight(mask, u, v, sample, rasters);
        }
    }
    MaskPlane {
        width: pw,
        height: ph,
        data,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::mask::{LocalLook, MaskEntry, MaskSet, Stroke, StrokeOp};

    fn disc(center: [f32; 2], radius: [f32; 2]) -> Component {
        Component {
            shape: Shape::Radial {
                center,
                radius,
                angle: 0.0,
                feather: 0.0,
            },
            ..Default::default()
        }
    }

    fn two_discs(first: Mode, second: Mode) -> Mask {
        let mut a = disc([0.3, 0.5], [0.2, 0.2]);
        a.mode = first;
        let mut b = disc([0.6, 0.5], [0.2, 0.2]);
        b.mode = second;
        Mask {
            components: vec![a, b],
            invert: false,
            refine: 0.0,
        }
    }

    #[test]
    fn an_empty_mask_is_nothing() {
        let mask = Mask::default();
        assert_eq!(mask.weight(0.5, 0.5, None, &[]), 0.0);
        let out = mask.rasterize(
            MaskRegion {
                x: 0.0,
                y: 0.0,
                width: 1.0,
                height: 1.0,
                pixels: (8, 8),
            },
            None,
            &[],
        );
        assert!(out.data.iter().all(|v| *v == 0.0));
    }

    #[test]
    fn a_linear_mask_runs_from_whole_to_nothing() {
        let mask = Mask {
            components: vec![Component {
                shape: Shape::Linear {
                    from: [0.0, 0.5],
                    to: [1.0, 0.5],
                },
                ..Default::default()
            }],
            invert: false,
            refine: 0.0,
        };
        assert_eq!(mask.weight(0.0, 0.5, None, &[]), 1.0);
        assert!((mask.weight(0.5, 0.5, None, &[]) - 0.5).abs() < 1e-6);
        assert_eq!(mask.weight(1.0, 0.5, None, &[]), 0.0);
    }

    #[test]
    fn components_join_subtract_and_intersect() {
        let add = two_discs(Mode::Add, Mode::Add);
        assert!((add.weight(0.45, 0.5, None, &[]) - 1.0).abs() < 1e-6);
        assert_eq!(add.weight(0.15, 0.5, None, &[]), 1.0);
        assert_eq!(add.weight(0.9, 0.5, None, &[]), 0.0);

        let sub = two_discs(Mode::Add, Mode::Subtract);
        assert_eq!(sub.weight(0.45, 0.5, None, &[]), 0.0);
        assert_eq!(sub.weight(0.15, 0.5, None, &[]), 1.0);

        let isect = two_discs(Mode::Add, Mode::Intersect);
        assert_eq!(isect.weight(0.45, 0.5, None, &[]), 1.0);
        assert_eq!(isect.weight(0.15, 0.5, None, &[]), 0.0);
        assert_eq!(isect.weight(0.9, 0.5, None, &[]), 0.0);
    }

    #[test]
    fn a_component_and_the_whole_mask_invert() {
        let mut mask = Mask {
            components: vec![disc([0.5, 0.5], [0.2, 0.2])],
            invert: false,
            refine: 0.0,
        };
        mask.components[0].invert = true;
        assert_eq!(mask.weight(0.5, 0.5, None, &[]), 0.0);
        assert_eq!(mask.weight(0.9, 0.5, None, &[]), 1.0);
        mask.components[0].invert = false;
        mask.invert = true;
        assert_eq!(mask.weight(0.5, 0.5, None, &[]), 0.0);
        assert_eq!(mask.weight(0.9, 0.5, None, &[]), 1.0);
    }

    fn brush_mask(strokes: Vec<Stroke>) -> Mask {
        Mask {
            components: vec![Component {
                shape: Shape::Brush { strokes },
                ..Default::default()
            }],
            invert: false,
            refine: 0.0,
        }
    }

    fn stroke(op: StrokeOp) -> Stroke {
        Stroke {
            op,
            points: vec![[0.5, 0.5]],
            radius: 0.05,
            feather: 0.0,
            flow: 1.0,
            pressures: Vec::new(),
            density: 1.0,
        }
    }

    #[test]
    fn a_brush_reads_its_bitmap() {
        let mask = brush_mask(vec![stroke(StrokeOp::Add)]);
        let rasters = mask.rasterize_brushes(1.0);
        assert!(mask.weight(0.5, 0.5, None, &rasters) > 0.99);
        assert_eq!(mask.weight(0.9, 0.9, None, &rasters), 0.0);
        assert_eq!(mask.weight(0.5, 0.5, None, &[]), 0.0, "a missing raster is nothing");
    }

    #[test]
    fn a_painting_brush_cuts_the_mask_before_it() {
        let mut cut = stroke(StrokeOp::Add);
        cut.op = StrokeOp::Subtract;
        let mask = Mask {
            components: vec![
                disc([0.5, 0.5], [0.2, 0.2]),
                Component {
                    shape: Shape::Brush {
                        strokes: vec![stroke(StrokeOp::Add), cut],
                    },
                    ..Default::default()
                },
            ],
            invert: false,
            refine: 0.0,
        };
        let rasters = mask.rasterize_brushes(1.0);
        assert!(mask.weight(0.5, 0.5, None, &rasters) < 0.02);
        assert!(mask.weight(0.42, 0.5, None, &rasters) > 0.9);
    }

    struct Flat(Sample);
    impl range::MaskSampleSource for Flat {
        fn sample(&self, _u: f32, _v: f32) -> Option<Sample> {
            Some(self.0)
        }
    }

    #[test]
    fn a_luminance_window_reads_the_sample() {
        let mask = Mask {
            components: vec![Component {
                shape: Shape::Luminance {
                    low: 0.7,
                    high: 1.0,
                    low_feather: 0.1,
                    high_feather: 0.0,
                },
                ..Default::default()
            }],
            invert: false,
            refine: 0.0,
        };
        let bright = Flat(Sample {
            lightness: 0.9,
            a: 0.0,
            b: 0.0,
        });
        let dark = Flat(Sample {
            lightness: 0.5,
            a: 0.0,
            b: 0.0,
        });
        assert_eq!(mask.weight(0.5, 0.5, Some(bright.0), &[]), 1.0);
        assert_eq!(mask.weight(0.5, 0.5, Some(dark.0), &[]), 0.0);
    }

    fn mixed_mask() -> Mask {
        Mask {
            components: vec![
                Component {
                    shape: Shape::Linear {
                        from: [0.1, 0.1],
                        to: [0.9, 0.9],
                    },
                    ..Default::default()
                },
                Component {
                    shape: Shape::Radial {
                        center: [0.5, 0.5],
                        radius: [0.25, 0.15],
                        angle: 20.0,
                        feather: 0.4,
                    },
                    mode: Mode::Add,
                    ..Default::default()
                },
                Component {
                    shape: Shape::Brush {
                        strokes: vec![Stroke {
                            op: StrokeOp::Add,
                            points: vec![[0.4, 0.6]],
                            radius: 0.08,
                            feather: 0.5,
                            flow: 1.0,
                            pressures: Vec::new(),
                            density: 1.0,
                        }],
                    },
                    mode: Mode::Subtract,
                    ..Default::default()
                },
            ],
            invert: false,
            refine: 0.0,
        }
    }

    #[test]
    fn a_crop_of_a_mask_equals_the_same_region_of_the_frame() {
        let mask = mixed_mask();
        let rasters = mask.rasterize_brushes(1.0);
        let full = mask.rasterize(
            MaskRegion {
                x: 0.0,
                y: 0.0,
                width: 1.0,
                height: 1.0,
                pixels: (256, 256),
            },
            None,
            &rasters,
        );
        let crop = mask.rasterize(
            MaskRegion {
                x: 0.25,
                y: 0.25,
                width: 0.5,
                height: 0.5,
                pixels: (128, 128),
            },
            None,
            &rasters,
        );
        for y in 0..128 {
            for x in 0..128 {
                let a = full.data[(64 + y) * 256 + 64 + x];
                let b = crop.data[y * 128 + x];
                assert!((a - b).abs() < 1e-6, "at {x},{y}: {a} vs {b}");
            }
        }
    }

    #[test]
    fn rasterization_is_deterministic() {
        let mask = mixed_mask();
        let rasters = mask.rasterize_brushes(1.0);
        let region = MaskRegion {
            x: 0.0,
            y: 0.0,
            width: 1.0,
            height: 1.0,
            pixels: (32, 32),
        };
        assert_eq!(
            mask.rasterize(region, None, &rasters),
            mask.rasterize(region, None, &rasters)
        );
    }

    #[test]
    fn the_shape_math_agrees_with_the_vendored_crate() {
        use greycard_edit::mask as gc;
        let grid: Vec<(f32, f32)> = (0..=8)
            .flat_map(|i| (0..=8).map(move |j| (i as f32 / 8.0, j as f32 / 8.0)))
            .collect();

        let (from, to) = ([0.1, 0.2], [0.7, 0.6]);
        let vendored = gc::Shape::Linear { from, to };
        for &(u, v) in &grid {
            let a = linear::at(from, to, u, v);
            let b = vendored.at(u, v);
            assert!((a - b).abs() < 1e-6, "linear at {u},{v}: {a} vs {b}");
        }

        let (center, radius, angle, feather) = ([0.4, 0.5], [0.25, 0.1], 20.0, 0.3);
        let vendored = gc::Shape::Radial {
            center,
            radius,
            angle,
            feather,
        };
        for &(u, v) in &grid {
            let a = radial::at(center, radius, angle, feather, u, v);
            let b = vendored.at(u, v);
            assert!((a - b).abs() < 1e-6, "radial at {u},{v}: {a} vs {b}");
        }

        let lum = (
            [0.3f32, 0.8, 0.1, 0.05],
            gc::Shape::Luminance {
                low: 0.3,
                high: 0.8,
                low_feather: 0.1,
                high_feather: 0.05,
            },
        );
        let col = (
            [40.0f32, 35.0, 12.0, 0.04, 0.02],
            gc::Shape::Color {
                hue: 40.0,
                width: 35.0,
                hue_feather: 12.0,
                chroma: 0.04,
                chroma_feather: 0.02,
            },
        );
        for &(u, v) in &grid {
            let ours = Sample {
                lightness: u,
                a: u * 0.3,
                b: v * 0.3,
            };
            let theirs = greycard_edit::mask::Sample {
                lightness: u,
                a: u * 0.3,
                b: v * 0.3,
            };
            let a = range::luminance(lum.0[0], lum.0[1], lum.0[2], lum.0[3], ours);
            let b = lum.1.of_sample(theirs);
            assert!((a - b).abs() < 1e-6, "luminance at {u},{v}: {a} vs {b}");
            let a = range::color(col.0[0], col.0[1], col.0[2], col.0[3], col.0[4], ours);
            let b = col.1.of_sample(theirs);
            assert!((a - b).abs() < 1e-6, "colour at {u},{v}: {a} vs {b}");
        }

        let stroke = Stroke {
            op: StrokeOp::Add,
            points: vec![[0.2, 0.5], [0.7, 0.5]],
            radius: 0.08,
            feather: 0.6,
            flow: 0.8,
            pressures: Vec::new(),
            density: 1.0,
        };
        let bmp = Bitmap::of(std::slice::from_ref(&stroke), 1.0);
        let vendored =
            greycard_edit::brush::Raster::from_data(1.0, bmp.width, bmp.data.clone());
        for &(u, v) in &grid {
            assert!((bmp.at(u, v) - vendored.at(u, v)).abs() < 1e-6, "brush sample at {u},{v}");
        }
        let vendored_stroke = greycard_edit::brush::Stroke {
            op: greycard_edit::brush::Op::Add,
            points: stroke.points.clone(),
            radius: stroke.radius,
            feather: stroke.feather,
            flow: stroke.flow,
        };
        let painted = greycard_edit::brush::Raster::of(&[vendored_stroke], 1.0);
        for &(u, v) in &grid {
            assert!(
                (bmp.at(u, v) - painted.at(u, v)).abs() < 2e-3,
                "brush painter at {u},{v}: {} vs {}",
                bmp.at(u, v),
                painted.at(u, v)
            );
        }

        let ours = two_discs(Mode::Add, Mode::Subtract);
        let vendored = gc::Mask {
            components: vec![
                gc::Component {
                    shape: gc::Shape::Radial {
                        center: [0.3, 0.5],
                        radius: [0.2, 0.2],
                        angle: 0.0,
                        feather: 0.0,
                    },
                    mode: gc::Mode::Add,
                    invert: false,
                    enabled: true,
                },
                gc::Component {
                    shape: gc::Shape::Radial {
                        center: [0.6, 0.5],
                        radius: [0.2, 0.2],
                        angle: 0.0,
                        feather: 0.0,
                    },
                    mode: gc::Mode::Subtract,
                    invert: false,
                    enabled: true,
                },
            ],
            invert: false,
            ..Default::default()
        };
        for &(u, v) in &grid {
            let a = ours.weight(u, v, None, &[]);
            let b = vendored.at(u, v);
            assert!((a - b).abs() < 1e-6, "join at {u},{v}: {a} vs {b}");
        }
    }

    #[test]
    fn a_mask_set_round_trips_and_rejects_a_wrong_version() {
        let set = MaskSet {
            version: crate::mask::MASK_SET_VERSION,
            masks: vec![MaskEntry {
                id: 3,
                name: "Sky".into(),
                enabled: true,
                opacity: 1.0,
                mask: mixed_mask(),
                look: LocalLook {
                    exposure: 0.35,
                    ..Default::default()
                },
            }],
        };
        let json = serde_json::to_string(&set).unwrap();
        let back = MaskSet::from_json(&json).unwrap();
        assert_eq!(back, set);
        assert!(MaskSet::from_json(r#"{"version":2,"masks":[]}"#).is_err());
        assert!(MaskSet::from_json(r#"{"version":1,"masks":[{"mask":{"components":[{"shape":{"kind":"radial","center":[0,0],"radius":[0,0],"feather":0}}]}}]}"#).is_err());
    }

    #[test]
    fn a_refine_edge_round_trips_and_zero_stays_out_of_the_document() {
        let mut mask = mixed_mask();
        let set = MaskSet {
            version: crate::mask::MASK_SET_VERSION,
            masks: vec![MaskEntry {
                id: 4,
                name: "edge".into(),
                enabled: true,
                opacity: 1.0,
                mask: mask.clone(),
                look: LocalLook::default(),
            }],
        };
        let plain = serde_json::to_string(&set).unwrap();
        assert!(!plain.contains("refine"), "zero refine was written: {plain}");

        mask.refine = 0.4;
        let set = MaskSet {
            masks: vec![MaskEntry {
                mask,
                ..set.masks[0].clone()
            }],
            ..set
        };
        let json = serde_json::to_string(&set).unwrap();
        assert!(json.contains("\"refine\":0.4"), "{json}");
        let back = MaskSet::from_json(&json).unwrap();
        assert!((back.masks[0].mask.refine - 0.4).abs() < 1e-6);

        let out_of_range = json.replace("\"refine\":0.4", "\"refine\":1.4");
        assert!(MaskSet::from_json(&out_of_range).is_err());
    }
}