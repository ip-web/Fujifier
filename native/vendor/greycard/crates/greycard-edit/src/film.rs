//! The linear-light film effects: halation, diffusion, and the
//! white-balance crossover.
//!
//! These are not S41's optical finish ([`crate::Edit::bleach_bypass`],
//! `fade`, `highlight_diffusion`, `halation`). That stage is
//! display-referred: it is laid on the encoded picture after the look
//! table, as a print would be. A film's halation and diffusion are
//! emulsion effects of the negative, so their parameters are read in
//! linear light: the glow is taken from scene radiance, not from the
//! display encoding, and the white-balance crossover tints the exposure's
//! shadows and highlights rather than the print's. The two sets are
//! independent, and an edit may use both.
//!
//! Every field has a neutral default, and a neutral film is an exact
//! no-op: [`FilmEffects::is_neutral`] is true only for the default, and
//! [`crate::Edit`] leaves the section out of its JSON then, so an edit
//! that never used the panel writes the bytes it always wrote.

use serde::{Deserialize, Serialize};

/// The linear-light film effects of an edit.
///
/// The three `*_amount` fields are the switches, 0..1 with zero off; the
/// fields beside each shape an effect and act only through its amount.
/// Each field's default is its neutral value, so a section read from an
/// older file, or one with a field left out, is neutral in it.
#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct FilmEffects {
    /// The halation glow's strength, 0..1; 0 is off.
    pub halation_amount: f32,
    /// The scene level the glow takes hold above, 0..1.
    pub halation_threshold: f32,
    /// The glow's radius, as a fraction of the frame's short edge.
    pub halation_radius: f32,
    /// The glow's tint, in hue degrees around the red-orange axis.
    pub halation_tint: f32,
    /// How much of the source the glow's core keeps.
    pub halation_core: f32,
    /// The diffusion's strength, 0..1; 0 is off.
    pub diffusion_amount: f32,
    /// The scene level the diffusion takes hold above, 0..1.
    pub diffusion_threshold: f32,
    /// The diffusion's radius, as a fraction of the frame's short edge.
    pub diffusion_radius: f32,
    /// How softly the diffusion's highlights roll into its glow.
    pub diffusion_rolloff: f32,
    /// A lift of the midtones under the diffusion.
    pub diffusion_mid_lift: f32,
    /// Whether the diffusion reuses the halation's glow pass.
    pub diffusion_reuse_halation: bool,
    /// The white-balance crossover's strength, 0..1; 0 is off.
    pub wb_amount: f32,
    /// The shadow end's tint, -1..1.
    pub wb_shadow: f32,
    /// The highlight end's tint, -1..1.
    pub wb_highlight: f32,
}

impl Default for FilmEffects {
    fn default() -> Self {
        Self {
            halation_amount: 0.0,
            halation_threshold: 0.5,
            halation_radius: 0.5,
            halation_tint: 20.0,
            halation_core: 0.35,
            diffusion_amount: 0.0,
            diffusion_threshold: 0.5,
            diffusion_radius: 0.5,
            diffusion_rolloff: 0.5,
            diffusion_mid_lift: 0.0,
            diffusion_reuse_halation: false,
            wb_amount: 0.0,
            wb_shadow: 0.0,
            wb_highlight: 0.0,
        }
    }
}

impl FilmEffects {
    /// Whether this is the default, field for field: the effects change
    /// no pixel then, and the section is left out of the JSON.
    pub fn is_neutral(&self) -> bool {
        *self == Self::default()
    }

    /// Whether the glow pass has anything to do: a halation or a
    /// diffusion amount past the threshold a shader's zero test uses.
    pub fn spatial_active(&self) -> bool {
        self.halation_amount > 0.005 || self.diffusion_amount > 0.005
    }

    /// Whether any film effect acts: the glow pass or the white-balance
    /// crossover.
    pub fn acts(&self) -> bool {
        self.spatial_active() || self.wb_amount > 0.005
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::Edit;

    #[test]
    fn neutral_is_the_default_and_is_neutral() {
        let neutral = FilmEffects::default();
        assert!(neutral.is_neutral());
        assert!(!neutral.spatial_active());
        assert!(!neutral.acts());
    }

    #[test]
    fn neutral_is_not_written() {
        let json = serde_json::to_string(&Edit::default()).unwrap();
        assert!(!json.contains("\"film\""), "{json}");
    }

    /// Every field of the section, one at a time away from its default,
    /// makes it non-neutral: no field is left out of the neutral test.
    #[test]
    fn every_field_away_from_its_default_is_not_neutral() {
        let d = FilmEffects::default();
        let changed = [
            FilmEffects { halation_amount: 0.1, ..d },
            FilmEffects { halation_threshold: 0.4, ..d },
            FilmEffects { halation_radius: 0.6, ..d },
            FilmEffects { halation_tint: 30.0, ..d },
            FilmEffects { halation_core: 0.5, ..d },
            FilmEffects { diffusion_amount: 0.1, ..d },
            FilmEffects { diffusion_threshold: 0.4, ..d },
            FilmEffects { diffusion_radius: 0.6, ..d },
            FilmEffects { diffusion_rolloff: 0.6, ..d },
            FilmEffects { diffusion_mid_lift: 0.1, ..d },
            FilmEffects { diffusion_reuse_halation: true, ..d },
            FilmEffects { wb_amount: 0.1, ..d },
            FilmEffects { wb_shadow: -0.1, ..d },
            FilmEffects { wb_highlight: 0.1, ..d },
        ];
        assert_eq!(changed.len(), 14, "every field is here");
        for (i, film) in changed.into_iter().enumerate() {
            assert_ne!(film, d, "case {i} changed nothing");
            assert!(!film.is_neutral(), "case {i}");
        }
    }

    /// A section with every field away from its default is written whole
    /// and reads back field for field, alone and under an edit.
    #[test]
    fn a_full_film_round_trips_through_json() {
        let film = FilmEffects {
            halation_amount: 0.6,
            halation_threshold: 0.4,
            halation_radius: 0.7,
            halation_tint: 30.0,
            halation_core: 0.5,
            diffusion_amount: 0.5,
            diffusion_threshold: 0.3,
            diffusion_radius: 0.8,
            diffusion_rolloff: 0.6,
            diffusion_mid_lift: 0.2,
            diffusion_reuse_halation: true,
            wb_amount: 0.4,
            wb_shadow: -0.3,
            wb_highlight: 0.3,
        };
        assert!(!film.is_neutral());
        let json = serde_json::to_string(&film).unwrap();
        let back: FilmEffects = serde_json::from_str(&json).unwrap();
        assert_eq!(back, film);
        assert_eq!(serde_json::to_string(&back).unwrap(), json);
        let edit = Edit {
            film,
            ..Edit::default()
        };
        let json = serde_json::to_string(&edit).unwrap();
        assert!(json.contains("\"film\""), "{json}");
        let back: Edit = serde_json::from_str(&json).unwrap();
        assert_eq!(back.film, film);
    }

    #[test]
    fn a_partial_object_reads_with_defaults() {
        let edit: Edit = serde_json::from_str(r#"{"film":{"halation_amount":0.5}}"#).unwrap();
        assert_eq!(edit.film.halation_amount, 0.5);
        assert_eq!(
            edit.film.halation_radius,
            FilmEffects::default().halation_radius
        );
        assert_eq!(edit.film.wb_amount, 0.0);
        assert!(edit.film.spatial_active());
        assert!(edit.film.acts());
    }

    #[test]
    fn spatial_active_is_amounts_only() {
        let mut film = FilmEffects {
            wb_amount: 1.0,
            ..FilmEffects::default()
        };
        assert!(!film.spatial_active());
        assert!(film.acts());
        film.halation_amount = 0.005;
        assert!(!film.spatial_active());
        film.halation_amount = 0.006;
        assert!(film.spatial_active());
        film.halation_amount = 0.0;
        film.diffusion_amount = 0.006;
        assert!(film.spatial_active());
        film.diffusion_amount = 0.005;
        assert!(!film.spatial_active());
        // The shaping fields act only through an amount.
        let shaped = FilmEffects {
            halation_threshold: 0.9,
            halation_radius: 0.1,
            halation_tint: 300.0,
            halation_core: 0.9,
            diffusion_threshold: 0.1,
            diffusion_radius: 0.2,
            diffusion_rolloff: 0.9,
            diffusion_mid_lift: 0.5,
            diffusion_reuse_halation: true,
            ..FilmEffects::default()
        };
        assert!(!shaped.spatial_active());
    }

    /// The white-balance crossover acts past the same threshold, alone or
    /// with the glow pass; a shaping field or a tint with no amount does
    /// not.
    #[test]
    fn acts_is_the_glow_pass_or_the_white_balance_crossover() {
        let mut film = FilmEffects::default();
        assert!(!film.acts());
        film.wb_shadow = -1.0;
        film.wb_highlight = 1.0;
        assert!(!film.acts(), "the tints act only through the amount");
        film.wb_amount = 0.005;
        assert!(!film.acts());
        film.wb_amount = 0.006;
        assert!(film.acts());
        film.wb_amount = 0.0;
        film.halation_amount = 0.006;
        assert!(film.acts());
    }
}
