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
    }
}
