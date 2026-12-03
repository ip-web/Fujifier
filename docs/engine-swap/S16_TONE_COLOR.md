# S16 — Scene tone and colour mapping

GreyCard's scene-linear placement is accepted for tone and colour. Point
curves, vignette and grain go after the LUT. Fujify's post-LUT Blacks,
Whites and Contrast are folded into GreyCard's scene tone; there is no
second contrast pass.

## What is written

Everything is in `GreyCardEditMapper.ToJson`, beside the existing
exposure, white balance, geometry and film block:

```json
"light": {
  "exposure": 0.0,
  "baseline": 0.0,
  "tone": {
    "contrast": 1.074,
    "highlights": -0.84,
    "shadows": 1.10,
    "whites": -0.36,
    "blacks": 0.192
  }
},
"color": { "enabled": true, "saturation": 0.33, "vibrance": -0.21 },
"mixer": {
  "enabled": true,
  "hue": [14.324, ...8],
  "saturation": [-0.25, ...8],
  "luminance": [0.40, ...8]
}
```

`mixer.enabled` is false when all eight Fujify bands are neutral; the
arrays are always written so a later GreyCard read is deterministic.

## Unit and range conversions

| Fujify control | Fujify range | GreyCard field | GreyCard unit/range | Conversion |
|---|---|---|---|---|
| Exposure | EV, −20…20 | `light.exposure` | stops | identity |
| Contrast | −100…100 | `light.tone.contrast` | slope about mid grey, 1 = base curve | `1 + 0.20 · C/100` |
| Highlights | −100…100 | `light.tone.highlights` | stops, ±2 | `2 · H/100` |
| Shadows | −100…100 | `light.tone.shadows` | stops, ±2 | `2 · S/100` |
| Whites | −100…100 | `light.tone.whites` | stops, ±2 | `2 · W/100` |
| Blacks | −100…100 | `light.tone.blacks` | fraction of mid grey, ±0.3 | `0.3 · B/100` |
| Saturation | −100…100 | `color.saturation` | Oklab chroma scale, −1…1 | `S/100` |
| Vibrance | −100…100 | `color.vibrance` | Oklab chroma scale, −1…1 | `V/100` |
| HSL hue (8 bands) | −100…100 | `mixer.hue[i]` | degrees | `28.6478898 · H/100` (±0.50 rad) |
| HSL saturation (8 bands) | −100…100 | `mixer.saturation[i]` | chroma scale, −1…1 | `S/100` |
| HSL luminance (8 bands) | −100…100 | `mixer.luminance[i]` | stops | `1.0 · L/100` (chosen map; see below) |

Band order is direct: Fujify Red, Orange, Yellow, Green, Aqua, Blue,
Purple, Magenta = GreyCard centres 25°, 60°, 100°, 140°, 195°, 265°,
300°, 335°.

The HSL luminance conversion is the one approximation. Fujify adds
±0.18 Oklab L; GreyCard's band luminance is a light gain in stops, and
there is no single stop value equivalent to a fixed Oklab L delta (it
depends on the starting lightness). ±1 stop at ±100 is the chosen
monotonic map and is stated here rather than hidden.

Contrast is a scene-tone slope, not a second display pass. Whites and
Blacks are folded into the same scene tone, as decided. GreyCard applies
the mixer and global saturation/vibrance in its scene-linear Oklab pass
(before the LUT), which is the accepted placement; Fujify's HSL is
post-LUT, so the look differs by construction.

## Controls with no GreyCard equivalent (not guessed)

- Dynamic range (100/200/400): no GreyCard slider. Not written.
- White-balance fine shifts (`WbShiftRed`, `WbShiftBlue`): no GreyCard
  field. Not written; temperature/tint still map.
- Dehaze, Texture, Clarity, Structure, Defringe, noise reduction,
  output sharpening: Detail section, out of S16 scope. Not written.
- Point curves, parametric curve, point colour, colour grading,
  calibration, grayscale/ACROS filter: not written.
- Vignette, grain, optical effects (bleach/fade/diffusion/halation),
  lens blur and retouch: not written.
- Midtones exists on GreyCard's tone section but has no Fujify control,
  so it stays at 0.

## Verification

`GreyCardEditMapperTests` covers:

- round trip of every new control, including all eight bands;
- exact JSON units (Contrast 37 → 1.074, Highlights −42 → −0.84,
  Blacks 64 → 0.192, HSL hue 50 → 14.324°);
- strict monotonic response of every control over −100…100;
- GreyCard's own `gc_edit_set_json` accepts a full edit with tone,
  colour and mixer fields.

`GreyCardParityDiagnosticsTests.S16ToneAndColorRespond` renders the same
real frame with each control and checks the expected direction:

| Control | D60 base 121.0 mean / 49.6 p10 / 187.0 p90 / 55.1 chroma | Result |
|---|---|---|
| Exposure +1 | mean 167.8 | brighter |
| Contrast +50 | p10 43.7, p90 191.6 | range widens |
| Highlights −80 | p90 155.8 | highlights down |
| Shadows +80 | p10 87.9 | shadows up |
| Whites +50 | p90 228.0 | white point up |
| Blacks −50 | p10 18.7 | toe crushes |
| Saturation +50 | chroma 77.6 | chroma up |
| Vibrance +50 | chroma 73.7 | chroma up |
| HSL green saturation +80 | chroma 62.3, ΔE 1.19 | band acts |

X-T4 shows the same directions on a much darker frame (base mean 63.0;
shadows +80 p10 15.5 → 45.8; highlights −80 p90 105.5 → 84.8; HSL green
chroma 30.9 → 41.7).

## Parity after mapping

Neutral is unchanged (no tone/colour controls set): ΔE00 mean
6.82 / 8.50 / 7.54 for X-T4 / D60 / Z6.

PROVIA, the S14 test edit with Highlights +10:

| Camera | Before S16 (Highlights ignored) | After S16 (0.2 stops) |
|---|---|---|
| D60 | 2.60 | 2.88 |
| X-T4 | 2.61 | 2.58 |
| Z6 | 2.32 | 2.29 |

The D60 rose because the two highlight operators have different shapes;
that is expected and not treated as a defect. There is no new clipping
or crushing outside the existing tail (clipped 0.00% on all three,
crushed 0.23–2.03% in PROVIA). The controls are judged by direction and
monotonicity, not by matching the old Fujify numbers.

ROI/mask/retouch fallback behavior is unchanged.

## Remaining risks

- The mixer's Oklab band model is not Fujify's HSL model; a strongly
  saturated band can land a few degrees away from the Fujify look.
- The ±1 stop HSL luminance map is a stated approximation.
- Dynamic range and WB fine shifts remain Fujify-only. S18 adds the
  capability table that disables them (and every other unmapped group)
  on the GreyCard path and reports values already in the edit.