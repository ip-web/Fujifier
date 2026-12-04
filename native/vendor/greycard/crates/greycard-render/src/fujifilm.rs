//! Fujifilm's finish: F-Log2 through an official 3D LUT, on the CPU.
//!
//! The Fujify editor's colour path, ported to the working space: the
//! scene-linear picture is taken as F-Gamut (the working space is
//! linear Rec.2020, the same primaries), encoded with the F-Log2 OETF
//! from the F-Log2 Data Sheet v1.1, sampled through a user-installed
//! 65-grid `.cube` LUT tetrahedrally, and the LUT's gamma-2.2 display
//! values converted to sRGB and back to linear Rec.2020 for the rest of
//! the finish. The strength blends in sRGB-encoded space between that
//! and the neutral render, and the optional hue preservation follows
//! `RawPhotoRenderEngine.PreserveFilmHue`.
//!
//! The constants, the tables and their interpolation match
//! `Fujify/Services/PhotoEditor/FLog2ColorPipeline.cs` so the two
//! pipelines agree to the last 8-bit code; the tests hold the reference
//! points and the parts of the transfer curve the LUT reads.

use std::sync::{Arc, OnceLock};

use greycard_core::color::{CAT, WORKING_SPACE, invert3};
use greycard_core::RgbSpace;

/// F-Log2 Data Sheet v1.1 constants.
pub const FLOG2_CUT: f32 = 0.000889;
pub const FLOG2_SLOPE: f32 = 8.799_461;
pub const FLOG2_OFFSET_LOW: f32 = 0.092_864;
pub const FLOG2_A: f32 = 5.555_556;
pub const FLOG2_B: f32 = 0.064_829;
pub const FLOG2_C: f32 = 0.245_281;
pub const FLOG2_D: f32 = 0.384_316;

/// The LUT's output display gamma (GFX ETERNA 55 white paper, p.13).
pub const LUT_DISPLAY_GAMMA: f32 = 2.2;

const TABLE_MAX: usize = 4096;
/// The steps in each transfer table: values at `TABLE_MAX + 1` points
/// from 0 to 1, read by linear interpolation.
pub const TRANSFER_TABLE_SIZE: usize = TABLE_MAX;

struct Tables {
    linear_to_srgb: Vec<f32>,
    srgb_to_linear: Vec<f32>,
    gamma22_to_srgb: Vec<f32>,
}

fn tables() -> &'static Tables {
    static TABLES: OnceLock<Tables> = OnceLock::new();
    TABLES.get_or_init(|| {
        let mut linear_to_srgb = vec![0.0f32; TABLE_MAX + 1];
        for (i, slot) in linear_to_srgb.iter_mut().enumerate() {
            let c = i as f32 / TABLE_MAX as f32;
            *slot = if c <= 0.003_130_8 {
                c * 12.92
            } else {
                1.055 * c.powf(1.0 / 2.4) - 0.055
            };
        }
        let mut srgb_to_linear = vec![0.0f32; TABLE_MAX + 1];
        for (i, slot) in srgb_to_linear.iter_mut().enumerate() {
            let c = i as f32 / TABLE_MAX as f32;
            *slot = if c <= 0.040_45 {
                c / 12.92
            } else {
                ((c + 0.055) / 1.055).powf(2.4)
            };
        }
        // The LUT's gamma-2.2 output, decoded and sRGB-encoded, exactly as
        // the C# path builds it: through the linear-to-sRGB table.
        let mut gamma22_to_srgb = vec![0.0f32; TABLE_MAX + 1];
        for (i, slot) in gamma22_to_srgb.iter_mut().enumerate() {
            let v = i as f32 / TABLE_MAX as f32;
            let lin = if v > 0.0 { v.powf(LUT_DISPLAY_GAMMA) } else { 0.0 };
            *slot = linear_to_srgb_of(&linear_to_srgb, lin);
        }
        Tables {
            linear_to_srgb,
            srgb_to_linear,
            gamma22_to_srgb,
        }
    })
}

#[inline]
fn table_at(table: &[f32], c: f32) -> f32 {
    let f_idx = c * TABLE_MAX as f32;
    let i0 = f_idx as usize;
    if i0 >= TABLE_MAX {
        return table[TABLE_MAX];
    }
    let frac = f_idx - i0 as f32;
    table[i0] + frac * (table[i0 + 1] - table[i0])
}

#[inline]
fn linear_to_srgb_of(table: &[f32], c: f32) -> f32 {
    if !(c > 0.0) {
        return 0.0;
    }
    if c >= 1.0 {
        return 1.0;
    }
    table_at(table, c)
}

/// The three transfer tables, flat, in this order: linear to sRGB,
/// sRGB to linear, the LUT's gamma-2.2 output to sRGB. Each holds
/// [`TRANSFER_TABLE_SIZE`] + 1 values from 0 to 1 and is read by linear
/// interpolation exactly as `table_at` reads it; the viewport's shader
/// uploads the run and interpolates the same way, so the GPU stage is
/// the CPU's arithmetic and not a near-miss curve.
pub fn transfer_tables() -> Vec<f32> {
    let t = tables();
    let mut flat = Vec::with_capacity(3 * (TABLE_MAX + 1));
    flat.extend_from_slice(&t.linear_to_srgb);
    flat.extend_from_slice(&t.srgb_to_linear);
    flat.extend_from_slice(&t.gamma22_to_srgb);
    flat
}

/// Linear sRGB to its sRGB encoding, as the C# table does it.
#[inline]
pub fn linear_to_srgb(c: f32) -> f32 {
    linear_to_srgb_of(&tables().linear_to_srgb, c)
}

/// The sRGB encoding back to linear sRGB, as the C# table does it.
#[inline]
pub fn srgb_to_linear(c: f32) -> f32 {
    if !(c > 0.0) {
        return 0.0;
    }
    if c < 1.0 {
        return table_at(&tables().srgb_to_linear, c);
    }
    if c == 1.0 {
        return 1.0;
    }
    ((c + 0.055) / 1.055).powf(2.4)
}

/// A LUT's gamma-2.2 output to sRGB-encoded.
#[inline]
pub fn lut_output_gamma22_to_srgb(v: f32) -> f32 {
    if !(v > 0.0) {
        return 0.0;
    }
    if v >= 1.0 {
        return 1.0;
    }
    table_at(&tables().gamma22_to_srgb, v)
}

/// The F-Log2 OETF: negatives are clamped to zero (and land on the
/// low-segment floor, 0.092864), and nothing is clamped above the cut
/// or at one.
#[inline]
pub fn encode_flog2(reflection: f32) -> f32 {
    let x = if reflection > 0.0 { reflection } else { 0.0 };
    if x < FLOG2_CUT {
        FLOG2_SLOPE * x + FLOG2_OFFSET_LOW
    } else {
        FLOG2_C * (FLOG2_A * x + FLOG2_B).log10() + FLOG2_D
    }
}

/// A 3D `.cube` table: `size^3` RGB triples, red fastest, then green,
/// then blue, as the C# parser stores them.
#[derive(Debug, Clone)]
pub struct Lut3D {
    pub size: usize,
    pub data: Vec<f32>,
}

impl Lut3D {
    /// Parse a `.cube` file's bytes as the C# parser does: a size from
    /// 2 to 256, a full `size^3` grid, finite values, and the domain
    /// normalized into [0,1] only when it is not already the unit cube.
    pub fn parse_cube(bytes: &[u8]) -> Result<Self, String> {
        let mut size = 0usize;
        let mut min = [0.0f32; 3];
        let mut max = [1.0f32; 3];
        let mut values: Vec<f32> = Vec::new();

        let mut pos = 0usize;
        while pos < bytes.len() {
            let nl = bytes[pos..].iter().position(|&b| b == b'\n');
            let mut line = match nl {
                Some(n) => &bytes[pos..pos + n],
                None => &bytes[pos..],
            };
            pos = match nl {
                Some(n) => pos + n + 1,
                None => bytes.len(),
            };
            while let [first, rest @ ..] = line {
                if *first <= b' ' {
                    line = rest;
                } else {
                    break;
                }
            }
            while let [rest @ .., last] = line {
                if *last <= b' ' {
                    line = rest;
                } else {
                    break;
                }
            }
            if line.is_empty() || line[0] == b'#' {
                continue;
            }

            let first = line[0];
            if first.is_ascii_digit() || first == b'-' || first == b'.' || first == b'+' {
                let text = std::str::from_utf8(line).map_err(|_| "LUT line is not UTF-8")?;
                let mut fields = text.split_whitespace();
                let r: f32 = fields
                    .next()
                    .and_then(|s| s.parse().ok())
                    .ok_or("LUT line has no red value")?;
                let g: f32 = fields
                    .next()
                    .and_then(|s| s.parse().ok())
                    .ok_or("LUT line has no green value")?;
                let b: f32 = fields
                    .next()
                    .and_then(|s| s.parse().ok())
                    .ok_or("LUT line has no blue value")?;
                if !r.is_finite() || !g.is_finite() || !b.is_finite() {
                    return Err("LUT contains non-finite values".into());
                }
                values.extend_from_slice(&[r, g, b]);
                continue;
            }

            let header = std::str::from_utf8(line).map_err(|_| "LUT header is not UTF-8")?;
            let upper = header.to_ascii_uppercase();
            if upper.starts_with("LUT_3D_SIZE") {
                if let Ok(parsed) = header["LUT_3D_SIZE".len()..].trim().parse::<usize>() {
                    size = parsed;
                }
            } else if upper.starts_with("DOMAIN_MIN") {
                parse_triple(&header["DOMAIN_MIN".len()..], &mut min);
            } else if upper.starts_with("DOMAIN_MAX") {
                parse_triple(&header["DOMAIN_MAX".len()..], &mut max);
            }
        }

        if !(2..=256).contains(&size) {
            return Err(format!("unsupported LUT_3D_SIZE={size}"));
        }
        let expected = size * size * size * 3;
        if values.len() != expected {
            return Err(format!(
                "expected {size}^3 ({} entries), got {}",
                expected / 3,
                values.len() / 3
            ));
        }

        let range = [max[0] - min[0], max[1] - min[1], max[2] - min[2]];
        let unit = min.iter().all(|v| v.abs() <= 1e-4)
            && range.iter().all(|r| (r - 1.0).abs() <= 1e-4);
        if !unit {
            let inv = range.map(|r| if r.abs() > 1e-5 { 1.0 / r } else { 1.0 });
            for (i, v) in values.iter_mut().enumerate() {
                let c = i % 3;
                *v = ((*v - min[c]) * inv[c]).clamp(0.0, 1.0);
            }
        }

        Ok(Lut3D { size, data: values })
    }

    /// Tetrahedral interpolation, exactly as `FLog2ColorPipeline` does
    /// it: inputs clamp to [0,1], then the cube's cell is walked by the
    /// descending channel deltas.
    #[inline]
    pub fn sample_tetrahedral(&self, r: f32, g: f32, b: f32) -> [f32; 3] {
        let n = self.size;
        let max_idx = n - 1;
        let data = &self.data;

        let rx = r.clamp(0.0, 1.0) * max_idx as f32;
        let gx = g.clamp(0.0, 1.0) * max_idx as f32;
        let bx = b.clamp(0.0, 1.0) * max_idx as f32;

        let mut r0 = rx as usize;
        let mut g0 = gx as usize;
        let mut b0 = bx as usize;
        if r0 >= max_idx {
            r0 = max_idx - 1;
        }
        if g0 >= max_idx {
            g0 = max_idx - 1;
        }
        if b0 >= max_idx {
            b0 = max_idx - 1;
        }
        let (r1, g1, b1) = (r0 + 1, g0 + 1, b0 + 1);

        let dr = rx - r0 as f32;
        let dg = gx - g0 as f32;
        let db = bx - b0 as f32;

        let stride_g = n;
        let stride_b = n * n;
        let at = |b: usize, g: usize, r: usize| (b * stride_b + g * stride_g + r) * 3;

        let idx000 = at(b0, g0, r0);
        let idx111 = at(b1, g1, r1);

        let (idx_a, idx_b, c1, c2, c3);
        if dr >= dg {
            if dg >= db {
                idx_a = at(b0, g0, r1);
                idx_b = at(b0, g1, r1);
                c1 = dr - dg;
                c2 = dg - db;
                c3 = db;
            } else if dr >= db {
                idx_a = at(b0, g0, r1);
                idx_b = at(b1, g0, r1);
                c1 = dr - db;
                c2 = db - dg;
                c3 = dg;
            } else {
                idx_a = at(b1, g0, r0);
                idx_b = at(b1, g0, r1);
                c1 = db - dr;
                c2 = dr - dg;
                c3 = dg;
            }
        } else if db >= dg {
            idx_a = at(b1, g0, r0);
            idx_b = at(b1, g1, r0);
            c1 = db - dg;
            c2 = dg - dr;
            c3 = dr;
        } else if db >= dr {
            idx_a = at(b0, g1, r0);
            idx_b = at(b1, g1, r0);
            c1 = dg - db;
            c2 = db - dr;
            c3 = dr;
        } else {
            idx_a = at(b0, g1, r0);
            idx_b = at(b0, g1, r1);
            c1 = dg - dr;
            c2 = dr - db;
            c3 = db;
        }
        let c0 = 1.0 - (c1 + c2 + c3);
        [
            c0 * data[idx000] + c1 * data[idx_a] + c2 * data[idx_b] + c3 * data[idx111],
            c0 * data[idx000 + 1] + c1 * data[idx_a + 1] + c2 * data[idx_b + 1] + c3 * data[idx111 + 1],
            c0 * data[idx000 + 2] + c1 * data[idx_a + 2] + c2 * data[idx_b + 2] + c3 * data[idx111 + 2],
        ]
    }
}

fn parse_triple(raw: &str, out: &mut [f32; 3]) {
    let mut parts = raw.split_whitespace();
    let mut parsed = [0.0f32; 3];
    for slot in &mut parsed {
        match parts.next().and_then(|s| s.parse().ok()) {
            Some(v) => *slot = v,
            None => return,
        }
    }
    *out = parsed;
}

/// Luminance weights `PreserveFilmHue` reads the sRGB-encoded values
/// with.
const LUMA: [f32; 3] = [0.2126, 0.7152, 0.0722];

/// Fujify's Color Chrome / FX Blue chroma-density op
/// (`RawPhotoRenderEngine` Stage C), on one display-encoded sRGB pixel.
/// `chrome` is the already-scaled Color Chrome strength (Weak 0.5 ×
/// 0.437, Strong 0.437) and `blue` the FX Blue strength (Weak 0.5,
/// Strong 1.0). It is not a tint and not scene-linear: it reads the
/// encoded channel max/min and pulls the pixel toward its luminance,
/// clipping the gain to the min/max channels. A neutral pixel is
/// untouched. The two loops are sequential, as Fujify's are: FX Blue
/// sees the Color Chrome result.
#[inline]
pub fn apply_color_chrome(
    px: [f32; 3],
    chrome: f32,
    blue: f32,
) -> [f32; 3] {
    let (mut r, mut g, mut b) = (px[0], px[1], px[2]);
    let hi = r.max(g).max(b);
    let lo = r.min(g).min(b);
    let chroma = hi - lo;
    let sat = if hi > 1e-6 { (chroma / hi).clamp(0.0, 1.0) } else { 0.0 };
    let lum = LUMA[0] * r + LUMA[1] * g + LUMA[2] * b;

    if chrome > 0.0 && chroma > 1e-6 {
        let hue = ((r.max(g) - b) / chroma).clamp(0.0, 1.0);
        let mask = sat.powf(1.094_37) * hue;
        let density = 0.153_686 * mask;
        let target = lum * (1.0 - density);
        let mut gain = 1.0 - density + mask * (1.0 - sat);
        if lum - lo > 1e-6 {
            gain = gain.min(target / (lum - lo));
        }
        if hi - lum > 1e-6 {
            gain = gain.min((1.0 - target) / (hi - lum));
        }
        let sr = target + gain * (r - lum);
        let sg = target + gain * (g - lum);
        let sb = target + gain * (b - lum);
        r = (r + chrome * (sr - r)).clamp(0.0, 1.0);
        g = (g + chrome * (sg - g)).clamp(0.0, 1.0);
        b = (b + chrome * (sb - b)).clamp(0.0, 1.0);
    }

    if blue > 0.0 && chroma > 1e-6 {
        let hi2 = r.max(g).max(b);
        let lo2 = r.min(g).min(b);
        let ch2 = hi2 - lo2;
        if ch2 > 1e-6 {
            let sat2 = if hi2 > 1e-6 { (ch2 / hi2).clamp(0.0, 1.0) } else { 0.0 };
            let hue_blue = ((b - r.max(g)) / ch2).clamp(0.0, 1.0);
            let mask = sat2.powf(1.324) * hue_blue.powf(0.370);
            let lum2 = LUMA[0] * r + LUMA[1] * g + LUMA[2] * b;
            let sub = blue * 0.691 * mask * lum2;
            r = (r - sub).clamp(0.0, 1.0);
            g = (g - sub).clamp(0.0, 1.0);
            b = (b - sub).clamp(0.0, 1.0);
        }
    }
    [r, g, b]
}

#[inline]
fn smoothstep(v: f32) -> f32 {
    let t = v.clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

/// `RawPhotoRenderEngine.PreserveFilmHue`, on sRGB-encoded values: the
/// reference's hue direction at the adjusted colour's luminance.
#[inline]
pub fn preserve_film_hue(reference: [f32; 3], adjusted: [f32; 3]) -> [f32; 3] {
    let y = LUMA[0] * reference[0] + LUMA[1] * reference[1] + LUMA[2] * reference[2];
    let target = (LUMA[0] * adjusted[0] + LUMA[1] * adjusted[1] + LUMA[2] * adjusted[2])
        .clamp(0.0, 1.0);

    let chroma = reference.map(|v| v - y);
    let ref_min = reference[0].min(reference[1]).min(reference[2]);
    let ref_max = reference[0].max(reference[1]).max(reference[2]);

    let mut gain = target / y.max(1e-6);
    gain = gain.min(target / (y - ref_min).max(1e-6));
    gain = gain.min((1.0 - target) / (ref_max - y).max(1e-6));

    let stepped = chroma.map(|c| target + gain * c);
    let rec_w = smoothstep((ref_max - 0.85) / 0.15);
    std::array::from_fn(|k| {
        (stepped[k] * (1.0 - rec_w) + adjusted[k] * rec_w).clamp(0.0, 1.0)
    })
}

/// The Fujifilm finish as the finish stage holds it: the LUT, the
/// strength in sRGB-encoded space, whether the reference hue is kept,
/// and the working-space/sRGB matrices it needs.
#[derive(Debug, Clone)]
pub struct FujifilmFinish {
    lut: Arc<Lut3D>,
    strength: f32,
    preserve_hue: bool,
    /// Color Chrome strength (already × 0.437), after the strength blend
    /// and before the rest of the finish.
    color_chrome: f32,
    /// FX Blue strength, applied after Color Chrome in the same op.
    fx_blue: f32,
    to_srgb: [[f32; 3]; 3],
    from_srgb: [[f32; 3]; 3],
}

impl PartialEq for FujifilmFinish {
    fn eq(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.lut, &other.lut)
            && self.strength == other.strength
            && self.preserve_hue == other.preserve_hue
            && self.color_chrome == other.color_chrome
            && self.fx_blue == other.fx_blue
    }
}

/// The working space (linear Rec.2020) to linear sRGB, rows, as the
/// finish's output matrix takes it.
pub fn working_to_srgb_rows() -> [[f32; 3]; 3] {
    let cols = WORKING_SPACE
        .to_space_matrix(&RgbSpace::SRGB, CAT)
        .expect("the working space reaches sRGB")
        .to_cols_f32();
    [
        [cols[0][0], cols[1][0], cols[2][0]],
        [cols[0][1], cols[1][1], cols[2][1]],
        [cols[0][2], cols[1][2], cols[2][2]],
    ]
}

impl FujifilmFinish {
    pub fn new(lut: Arc<Lut3D>, strength: f32, preserve_hue: bool) -> Self {
        let to_srgb = working_to_srgb_rows();
        let from_srgb = invert3(to_srgb).expect("the sRGB matrix inverts");
        FujifilmFinish {
            lut,
            strength: strength.clamp(0.0, 1.0),
            preserve_hue,
            color_chrome: 0.0,
            fx_blue: 0.0,
            to_srgb,
            from_srgb,
        }
    }

    /// This finish with Fujify's Color Chrome and FX Blue densities. Both
    /// act on the display-encoded LUT output after the strength blend,
    /// before the curves and the rest of the finish, as Fujify's Stage C
    /// does. Zero for both leaves the pixel untouched.
    pub fn with_color_chrome(mut self, color_chrome: f32, fx_blue: f32) -> Self {
        self.color_chrome = color_chrome.clamp(0.0, 1.0);
        self.fx_blue = fx_blue.clamp(0.0, 1.0);
        self
    }

    pub fn lut(&self) -> &Lut3D {
        &self.lut
    }

    /// The table shared with this finish, for a GPU upload that can tell
    /// a moved strength from another table by its allocation alone.
    pub fn shared_lut(&self) -> Arc<Lut3D> {
        Arc::clone(&self.lut)
    }

    pub fn strength(&self) -> f32 {
        self.strength
    }

    pub fn preserve_hue(&self) -> bool {
        self.preserve_hue
    }

    /// The Color Chrome and FX Blue strengths this finish applies to
    /// the display-encoded LUT output, as the shader's stage does.
    pub fn color_chrome(&self) -> f32 {
        self.color_chrome
    }

    pub fn fx_blue(&self) -> f32 {
        self.fx_blue
    }

    /// The working-space (linear Rec.2020) to linear sRGB matrix and its
    /// inverse, rows: the neutral render and the way back, which the
    /// viewport's shader reads as the same two.
    pub fn matrices(&self) -> ([[f32; 3]; 3], [[f32; 3]; 3]) {
        (self.to_srgb, self.from_srgb)
    }

    /// One scene-linear working-space pixel (linear Rec.2020, the
    /// F-Gamut) through F-Log2, the LUT and back to linear Rec.2020;
    /// `reference` is the same pixel before the tone stage, for the hue
    /// preservation (aside from a develop that tones nothing, it is the
    /// pixel itself).
    pub fn pixel(&self, scene: [f32; 3], reference: Option<[f32; 3]>) -> [f32; 3] {
        let mapped = self.lut_of(scene);
        let mapped = match (self.preserve_hue, reference) {
            (true, Some(reference)) => {
                preserve_film_hue(self.lut_of(reference), mapped)
            }
            _ => mapped,
        };
        let neutral = self.neutral(scene);
        let out = if self.strength < 0.999 {
            std::array::from_fn(|k| neutral[k] + self.strength * (mapped[k] - neutral[k]))
        } else {
            mapped
        };
        // Fujify's Color Chrome/FX Blue sit after the LUT-strength blend
        // and before the curves; the finish's own curves run later, so
        // the encoded value is the right seam.
        let out = if self.color_chrome > 0.0 || self.fx_blue > 0.0 {
            apply_color_chrome(out, self.color_chrome, self.fx_blue)
        } else {
            out
        };
        let linear_srgb = out.map(srgb_to_linear);
        [
            self.from_srgb[0][0] * linear_srgb[0]
                + self.from_srgb[0][1] * linear_srgb[1]
                + self.from_srgb[0][2] * linear_srgb[2],
            self.from_srgb[1][0] * linear_srgb[0]
                + self.from_srgb[1][1] * linear_srgb[1]
                + self.from_srgb[1][2] * linear_srgb[2],
            self.from_srgb[2][0] * linear_srgb[0]
                + self.from_srgb[2][1] * linear_srgb[1]
                + self.from_srgb[2][2] * linear_srgb[2],
        ]
    }

    /// The LUT's output for a scene-linear working pixel, sRGB-encoded.
    #[inline]
    fn lut_of(&self, scene: [f32; 3]) -> [f32; 3] {
        let log = scene.map(encode_flog2);
        self.lut.sample_tetrahedral(log[0], log[1], log[2]).map(lut_output_gamma22_to_srgb)
    }

    /// The neutral render in sRGB-encoded space: the working pixel
    /// through the working-to-sRGB matrix, encoded.
    #[inline]
    fn neutral(&self, scene: [f32; 3]) -> [f32; 3] {
        let linear = [
            self.to_srgb[0][0] * scene[0]
                + self.to_srgb[0][1] * scene[1]
                + self.to_srgb[0][2] * scene[2],
            self.to_srgb[1][0] * scene[0]
                + self.to_srgb[1][1] * scene[1]
                + self.to_srgb[1][2] * scene[2],
            self.to_srgb[2][0] * scene[0]
                + self.to_srgb[2][1] * scene[1]
                + self.to_srgb[2][2] * scene[2],
        ];
        linear.map(linear_to_srgb)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn close(a: f32, b: f32, tol: f32) -> bool {
        (a - b).abs() <= tol
    }

    #[test]
    fn flog2_reference_points() {
        assert!(close(encode_flog2(0.0), 0.092_864, 1e-6));
        assert!(close(encode_flog2(-1.0), 0.092_864, 1e-6));
        assert!(close(encode_flog2(0.18), 0.391_008, 5e-5));
        assert!(close(encode_flog2(0.90), 0.557_1, 5e-4));
        // Nothing is clamped above one: a scene value of ten keeps going.
        assert!(encode_flog2(10.0) > encode_flog2(1.0));
    }

    #[test]
    fn flog2_is_continuous_at_the_cut() {
        let low = FLOG2_SLOPE * FLOG2_CUT + FLOG2_OFFSET_LOW;
        let high = FLOG2_C * (FLOG2_A * FLOG2_CUT + FLOG2_B).log10() + FLOG2_D;
        assert!(close(low, high, 1e-6), "{low} {high}");
        assert!(close(encode_flog2(FLOG2_CUT), low, 1e-5));
    }

    fn identity_cube(size: usize) -> Lut3D {
        let mut data = Vec::with_capacity(size * size * size * 3);
        let max = (size - 1) as f32;
        for b in 0..size {
            for g in 0..size {
                for r in 0..size {
                    data.push(r as f32 / max);
                    data.push(g as f32 / max);
                    data.push(b as f32 / max);
                }
            }
        }
        Lut3D { size, data }
    }

    #[test]
    fn identity_cube_samples_back_the_input() {
        let lut = identity_cube(17);
        for (r, g, b) in [
            (0.0, 0.0, 0.0),
            (1.0, 1.0, 1.0),
            (0.25, 0.5, 0.75),
            (0.123, 0.987, 0.456),
            (2.0, -1.0, 0.5),
        ] {
            let out = lut.sample_tetrahedral(r, g, b);
            assert!(close(out[0], r.clamp(0.0, 1.0), 1e-5), "{out:?}");
            assert!(close(out[1], g.clamp(0.0, 1.0), 1e-5), "{out:?}");
            assert!(close(out[2], b.clamp(0.0, 1.0), 1e-5), "{out:?}");
        }
    }

    #[test]
    fn ramp_cube_interpolates_each_axis() {
        // out = (r, 1 - g, (r + b) / 2), defined on the 2-grid; every
        // cell of the cube then interpolates the same affine map, which
        // tetrahedral interpolation reproduces exactly.
        let size = 2;
        let mut data = Vec::new();
        for b in 0..size {
            for g in 0..size {
                for r in 0..size {
                    let (rf, gf, bf) = (r as f32, g as f32, b as f32);
                    data.push(rf);
                    data.push(1.0 - gf);
                    data.push((rf + bf) / 2.0);
                }
            }
        }
        let lut = Lut3D { size, data };
        for (r, g, b) in [(0.25, 0.25, 0.25), (0.8, 0.1, 0.6), (0.5, 0.5, 0.5)] {
            let out = lut.sample_tetrahedral(r, g, b);
            assert!(close(out[0], r, 1e-5), "{out:?}");
            assert!(close(out[1], 1.0 - g, 1e-5), "{out:?}");
            assert!(close(out[2], (r + b) / 2.0, 1e-5), "{out:?}");
        }
    }

    #[test]
    fn parse_reads_header_grid_and_domain() {
        let cube = "TITLE \"ramp\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n\
0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n";
        let lut = Lut3D::parse_cube(cube.as_bytes()).unwrap();
        assert_eq!(lut.size, 2);
        assert_eq!(lut.data.len(), 24);
    }

    #[test]
    fn parse_rejects_a_short_grid() {
        let cube = "LUT_3D_SIZE 2\n0 0 0\n";
        assert!(Lut3D::parse_cube(cube.as_bytes()).is_err());
    }

    #[test]
    fn stage_mid_grey_uses_the_flog2_anchor() {
        // The identity LUT maps the encoded value straight back, so a
        // full-strength finish on mid grey is exactly F-Log2 -> gamma-2.2
        // decoded -> sRGB, independent of the matrix.
        let finish = FujifilmFinish::new(Arc::new(identity_cube(17)), 1.0, false);
        let scene = [0.18f32; 3];
        let out = finish.pixel(scene, None);
        let code = encode_flog2(0.18);
        let expected_srgb = lut_output_gamma22_to_srgb(code);
        let expected_linear = srgb_to_linear(expected_srgb);
        assert!(close(out[0], expected_linear, 5e-4), "{out:?} {expected_linear}");
    }

    #[test]
    fn zero_strength_is_the_neutral_render() {
        let finish = FujifilmFinish::new(Arc::new(identity_cube(17)), 0.0, false);
        let scene = [0.4f32, 0.2, 0.05];
        let out = finish.pixel(scene, None);
        for k in 0..3 {
            assert!(close(out[k], scene[k], 1e-3), "{out:?}");
        }
    }

    #[test]
    fn color_chrome_reference_vectors() {
        // (input, chrome, fx blue, expected) — the constants the GPU
        // viewport must reproduce; see docs/engine-swap/S33_FUJIFILM.md.
        let vectors = [
            ([0.8, 0.2, 0.1], 0.437, 0.0, [0.776_215, 0.182_714, 0.083_797]),
            ([0.2, 0.4, 0.8], 0.437, 0.0, [0.2, 0.4, 0.8]),
            ([0.2, 0.4, 0.8], 0.0, 1.0, [0.043_001, 0.243_001, 0.643_001]),
            ([0.6, 0.3, 0.9], 0.218_5, 0.5, [0.536_376, 0.236_376, 0.836_376]),
            ([0.5, 0.5, 0.5], 1.0, 1.0, [0.5, 0.5, 0.5]),
            ([0.9, 0.6, 0.2], 0.218_5, 0.0, [0.886_822, 0.583_409, 0.178_860]),
        ];
        for (input, chrome, blue, expected) in vectors {
            let out = apply_color_chrome(input, chrome, blue);
            for k in 0..3 {
                assert!(
                    close(out[k], expected[k], 2e-5),
                    "{input:?} chrome {chrome} blue {blue}: {out:?} != {expected:?}"
                );
            }
        }
    }

    #[test]
    fn color_chrome_is_monotonic_and_leaves_neutrals() {
        let red = [0.85, 0.25, 0.12];
        let weak = apply_color_chrome(red, 0.5 * 0.437, 0.0);
        let strong = apply_color_chrome(red, 0.437, 0.0);
        let saturation = |p: [f32; 3]| {
            p[0].max(p[1]).max(p[2]) - p[0].min(p[1]).min(p[2])
        };
        assert!(saturation(strong) < saturation(weak), "{weak:?} {strong:?}");
        assert!(saturation(weak) < saturation(red), "{weak:?} {red:?}");

        let blue = apply_color_chrome([0.2, 0.4, 0.8], 0.0, 1.0);
        assert!(blue[2] < 0.8 && blue[0] < 0.2, "{blue:?}");

        let grey = apply_color_chrome([0.42, 0.42, 0.42], 1.0, 1.0);
        assert_eq!(grey, [0.42, 0.42, 0.42]);
    }

    #[test]
    fn color_chrome_off_is_the_previous_pixel() {
        let finish = FujifilmFinish::new(Arc::new(identity_cube(17)), 1.0, false);
        let scene = [0.3f32, 0.2, 0.1];
        let plain = finish.pixel(scene, None);
        let off = finish.with_color_chrome(0.0, 0.0).pixel(scene, None);
        assert_eq!(plain, off);
    }
}