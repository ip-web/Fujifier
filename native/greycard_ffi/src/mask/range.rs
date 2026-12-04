// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: the range masks, the vendored `Shape::of_sample` luminance and
// colour windows, to the operation.

use crate::mask::smoothstep;

/// The picture at a point, as the range shapes read it: Oklab
/// lightness and a, b (the mean about a pixel for a colour window).
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct Sample {
    pub lightness: f32,
    pub a: f32,
    pub b: f32,
}

impl Sample {
    /// The Oklch hue in degrees, 0 to 360.
    pub fn hue(self) -> f32 {
        self.b.atan2(self.a).to_degrees().rem_euclid(360.0)
    }

    pub fn chroma(self) -> f32 {
        self.a.hypot(self.b)
    }
}

/// The picture the range shapes read, sampled at a point in the
/// masks' units. The caller maps the point to its own pixel.
pub trait MaskSampleSource: Sync {
    fn sample(&self, u: f32, v: f32) -> Option<Sample>;
}

/// A colour window's width left out: the vendored `Shape::color_at`
/// width, 30 degrees.
pub fn width_default() -> f32 {
    30.0
}

/// One from `low` to `high`, both ends in; rising from nothing at
/// `low - low_feather`, falling to nothing at `high + high_feather`,
/// each by Hermite's step; a feather of nothing is a hard edge.
pub fn window(x: f32, low: f32, high: f32, low_feather: f32, high_feather: f32) -> f32 {
    smoothstep(low - low_feather.max(0.0), low, x)
        * smoothstep(-high - high_feather.max(0.0), -high, -x)
}

/// [`window`] on a scale from 0 to 1 whose ends are open: a `low` at 0
/// or under takes everything below it, a `high` at 1 or over
/// everything above, each whatever its feather, so the window is one
/// sided there (the vendored `open_window`).
pub fn open_window(x: f32, low: f32, high: f32, low_feather: f32, high_feather: f32) -> f32 {
    let rise = if low <= 0.0 {
        1.0
    } else {
        smoothstep(low - low_feather.max(0.0), low, x)
    };
    let fall = if high >= 1.0 {
        1.0
    } else {
        smoothstep(-high - high_feather.max(0.0), -high, -x)
    };
    rise * fall
}

/// A window on the sample's lightness: full from `low` to `high`,
/// fading over the feathers, the ends open as the vendored one.
pub fn luminance(
    low: f32,
    high: f32,
    low_feather: f32,
    high_feather: f32,
    sample: Sample,
) -> f32 {
    open_window(sample.lightness, low, high.max(low), low_feather, high_feather)
}

/// A window on the sample's color: full where the hue lies within
/// `width / 2` degrees of `hue` and the chroma is `chroma` or more,
/// fading over the feathers. No chroma, no hue: a true grey is in no
/// colour's window.
pub fn color(
    hue: f32,
    width: f32,
    hue_feather: f32,
    chroma: f32,
    chroma_feather: f32,
    sample: Sample,
) -> f32 {
    let c = sample.chroma();
    if c <= 0.0 {
        return 0.0;
    }
    let d = (sample.hue() - hue + 180.0).rem_euclid(360.0) - 180.0;
    let half = (width * 0.5).max(0.0);
    let h = window(d.abs(), 0.0, half, 0.0, hue_feather.max(0.0));
    let floor = chroma.max(0.0);
    let fade = chroma_feather.clamp(0.0, floor);
    h * smoothstep(floor - fade, floor, c)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn s(lightness: f32, a: f32, b: f32) -> Sample {
        Sample { lightness, a, b }
    }

    #[test]
    fn a_low_at_zero_is_open() {
        assert_eq!(luminance(0.0, 0.5, 0.1, 0.1, s(0.01, 0.0, 0.0)), 1.0);
    }

    #[test]
    fn a_high_at_one_is_open() {
        assert_eq!(luminance(0.5, 1.0, 0.1, 0.1, s(0.9, 0.0, 0.0)), 1.0);
    }

    #[test]
    fn no_feather_is_a_hard_step() {
        assert_eq!(luminance(0.4, 0.6, 0.0, 0.0, s(0.39, 0.0, 0.0)), 0.0);
        assert_eq!(luminance(0.4, 0.6, 0.0, 0.0, s(0.41, 0.0, 0.0)), 1.0);
        assert_eq!(luminance(0.4, 0.6, 0.0, 0.0, s(0.59, 0.0, 0.0)), 1.0);
        assert_eq!(luminance(0.4, 0.6, 0.0, 0.0, s(0.61, 0.0, 0.0)), 0.0);
    }

    #[test]
    fn falls_monotonically_over_the_high_feather() {
        let mut last = 1.0;
        for i in 0..=1000 {
            let l = 0.5 + 0.2 * (i as f32 / 1000.0);
            let w = luminance(0.4, 0.5, 0.0, 0.1, s(l, 0.0, 0.0));
            assert!(w <= last, "rises at {i}: {last} then {w}");
            last = w;
        }
    }

    #[test]
    fn a_grey_is_in_no_colour_window() {
        assert_eq!(color(0.0, 30.0, 30.0, 0.0, 0.0, s(0.5, 0.0, 0.0)), 0.0);
    }

    #[test]
    fn the_centre_of_a_window_is_whole() {
        let hue0 = s(0.5, 0.5, 0.0);
        assert!((color(0.0, 30.0, 30.0, 0.0, 0.0, hue0) - 1.0).abs() < 1e-6);
    }

    #[test]
    fn a_hue_past_the_feather_is_out() {
        let far = s(0.5, 0.5 * 80f32.to_radians().cos(), 0.5 * 80f32.to_radians().sin());
        assert_eq!(color(0.0, 30.0, 30.0, 0.0, 0.0, far), 0.0);
    }

    #[test]
    fn hues_wrap_around_zero() {
        let a = color(350.0, 40.0, 10.0, 0.0, 0.0, s(0.5, 0.5, 0.0));
        let b = color(-10.0, 40.0, 10.0, 0.0, 0.0, s(0.5, 0.5, 0.0));
        assert!((a - b).abs() < 1e-6, "{a} {b}");
    }

    #[test]
    fn the_chroma_floor_fades() {
        let at = |c: f32| color(0.0, 30.0, 30.0, 0.03, 0.02, s(0.5, c, 0.0));
        assert_eq!(at(0.01), 0.0);
        assert_eq!(at(0.03), 1.0);
    }

    #[test]
    fn is_deterministic() {
        let a = color(33.0, 40.0, 12.0, 0.02, 0.01, s(0.5, 0.1, 0.1));
        let b = color(33.0, 40.0, 12.0, 0.02, 0.01, s(0.5, 0.1, 0.1));
        assert_eq!(a, b);
    }
}