// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2024 Fujifier Project / Isidore Paulin
//
// M2: the linear gradient, the vendored `Shape::Linear` of
// `greycard-edit`'s `mask::Shape::at`, to the operation.

/// The weight of a linear gradient: whole on the `from` side of the
/// line through `from` at right angles to `from`-`to`, nothing beyond
/// the like line through `to`, eased between. A collapsed line says
/// nothing.
pub fn at(from: [f32; 2], to: [f32; 2], u: f32, v: f32) -> f32 {
    let (dx, dy) = (to[0] - from[0], to[1] - from[1]);
    let len2 = dx * dx + dy * dy;
    if len2 < 1e-12 {
        return 0.0;
    }
    let d = ((u - from[0]) * dx + (v - from[1]) * dy) / len2;
    // Eased as the radial's feather is: a straight ramp's kink where it
    // meets the flat shows as a Mach band.
    1.0 - crate::mask::smoothstep(0.0, 1.0, d)
}

#[cfg(test)]
mod tests {
    use super::*;

    const FROM: [f32; 2] = [0.2, 0.5];
    const TO: [f32; 2] = [0.6, 0.5];

    #[test]
    fn is_whole_at_and_beyond_from() {
        assert_eq!(at(FROM, TO, 0.2, 0.5), 1.0);
        assert_eq!(at(FROM, TO, 0.0, 0.1), 1.0);
        assert_eq!(at(FROM, TO, 0.2, 0.9), 1.0);
    }

    #[test]
    fn is_nothing_at_and_beyond_to() {
        assert_eq!(at(FROM, TO, 0.6, 0.5), 0.0);
        assert_eq!(at(FROM, TO, 0.9, 0.5), 0.0);
    }

    #[test]
    fn is_half_at_the_midpoint() {
        assert!((at(FROM, TO, 0.4, 0.5) - 0.5).abs() < 1e-6);
    }

    #[test]
    fn is_eased_a_quarter_of_the_way() {
        assert!((at(FROM, TO, 0.3, 0.5) - 0.84375).abs() < 1e-6);
    }

    #[test]
    fn reads_along_its_own_direction_only() {
        assert_eq!(at(FROM, TO, 0.3, 0.0), at(FROM, TO, 0.3, 1.0));
    }

    #[test]
    fn a_collapsed_line_is_nothing() {
        assert_eq!(at([0.5, 0.5], [0.5, 0.5], 0.1, 0.1), 0.0);
    }

    #[test]
    fn never_rises_along_the_way() {
        let mut last = at(FROM, TO, -0.05, 0.5);
        for i in 0..=1000 {
            let u = -0.05 + 1.1 * (i as f32 / 1000.0);
            let w = at(FROM, TO, u, 0.5);
            assert!(w <= last, "rises at step {i}: {last} then {w}");
            last = w;
        }
    }

    #[test]
    fn is_deterministic() {
        assert_eq!(at(FROM, TO, 0.37, 0.42), at(FROM, TO, 0.37, 0.42));
    }
}