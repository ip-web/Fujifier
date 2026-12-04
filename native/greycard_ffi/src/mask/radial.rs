// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: the radial gradient, the vendored `Shape::Radial` of
// `greycard-edit`'s `mask::Shape::at`, to the operation.

/// The weight of a radial gradient: whole inside an ellipse at
/// `center` with `radius` along its own axes, turned by `angle`
/// degrees, fading over the outer `feather` fraction to nothing at the
/// edge.
pub fn at(center: [f32; 2], radius: [f32; 2], angle: f32, feather: f32, u: f32, v: f32) -> f32 {
    let (s, c) = angle.to_radians().sin_cos();
    let (dx, dy) = (u - center[0], v - center[1]);
    // Into the ellipse's own axes.
    let (x, y) = (c * dx + s * dy, -s * dx + c * dy);
    let (rx, ry) = (radius[0].max(1e-6), radius[1].max(1e-6));
    let e = ((x / rx).powi(2) + (y / ry).powi(2)).sqrt();
    1.0 - crate::mask::smoothstep(1.0 - feather.clamp(0.0, 1.0), 1.0, e)
}

#[cfg(test)]
mod tests {
    use super::*;

    const CENTER: [f32; 2] = [0.5, 0.3];
    const RADIUS: [f32; 2] = [0.2, 0.1];

    #[test]
    fn is_whole_at_the_center() {
        assert_eq!(at(CENTER, RADIUS, 0.0, 0.5, 0.5, 0.3), 1.0);
        assert_eq!(at(CENTER, RADIUS, 0.0, 0.5, 0.55, 0.3), 1.0);
    }

    #[test]
    fn feathers_between_nothing_and_whole() {
        let w = at(CENTER, RADIUS, 0.0, 0.5, 0.65, 0.3);
        assert!(w > 0.0 && w < 1.0, "{w}");
    }

    #[test]
    fn is_nothing_beyond_the_feathered_edge() {
        assert_eq!(at(CENTER, RADIUS, 0.0, 0.5, 0.71, 0.3), 0.0);
        assert_eq!(at(CENTER, RADIUS, 0.0, 0.5, 0.5, 0.41), 0.0);
    }

    #[test]
    fn no_feather_is_a_hard_edge() {
        assert_eq!(at(CENTER, RADIUS, 90.0, 0.0, 0.5, 0.499), 1.0);
        assert_eq!(at(CENTER, RADIUS, 90.0, 0.0, 0.5, 0.501), 0.0);
    }

    #[test]
    fn a_turned_radial_swaps_its_axes() {
        let turned = |u, v| at(CENTER, RADIUS, 90.0, 0.0, u, v);
        assert_eq!(turned(0.5, 0.49), 1.0);
        assert_eq!(turned(0.69, 0.3), 0.0);
    }

    #[test]
    fn falls_off_along_the_long_axis() {
        let mut last = at(CENTER, RADIUS, 0.0, 0.5, 0.5, 0.3);
        for i in 0..=1000 {
            let u = 0.5 + 0.21 * (i as f32 / 1000.0);
            let w = at(CENTER, RADIUS, 0.0, 0.5, u, 0.3);
            assert!(w <= last, "rises at step {i}: {last} then {w}");
            last = w;
        }
    }

    #[test]
    fn is_deterministic() {
        assert_eq!(
            at(CENTER, RADIUS, 33.0, 0.4, 0.37, 0.42),
            at(CENTER, RADIUS, 33.0, 0.4, 0.37, 0.42)
        );
    }
}