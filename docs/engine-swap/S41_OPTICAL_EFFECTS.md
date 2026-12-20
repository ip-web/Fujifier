# S41 — Optical effects on the GreyCard rail

The four optical/film effects the old engine carries — bleach bypass,
matte fade, highlight diffusion and red halation — now exist on the
GreyCard rail as well, with sliders in the editor for both engines (two
of them retired later; see the note below).
`RawEditParameters` stays the single source of truth; the C# mapper
writes the four native fields; the old engine renders them exactly as it
did before.

> **Retired controls (Stage 4).** The Highlight Diffusion and Halation
> sliders are gone from the editor inspector (`DECISIONS.md` D14);
> Bleach Bypass and Fade stay visible. The four fields are still
> serialized, loaded and rendered exactly as this page describes, so old
> edits and presets look the same - only those two sliders were retired.
> Halation and diffusion are adjusted in the **Film Effects** block now
> (the linear-light stage, `AREA2_FILM_EFFECTS.md`). This page remains
> the historical record of the S41 stage.

## The old engine's formulas

`RawPhotoRenderEngine.ApplyOpticalAndFilmEffects` runs
display-referred, after the tone curves, the colour ops, the vignette
and the sharpness, before the grain. Each amount is 0..100 and
normalised to 0..1.

Bleach and fade, pointwise on the encoded display values:

```
lum   = 0.2126 R + 0.7152 G + 0.0722 B
cLum  = lum² (3 − 2 lum)
mono  = clamp(lum + (cLum − lum) · 0.65)
R    += bb · ((R + (mono − R) · 0.62) − R)      (same for G, B)
lift  = fade · 0.11
comp  = 1 − fade · 0.06
C     = clamp(lift + C · (comp − lift))          (R, G, B)
```

Diffusion and halation, from a glow at a quarter of each side:

```
dw = max(4, w/4), dh = max(4, h/4)
sample the display value at (min(w−1, 4dx), min(h−1, 4dy))
lum  = 0.2126 R + 0.7152 G + 0.0722 B
mask = clamp((lum − 0.62) / 0.38)²
glow = display colour · mask
radius = clamp(max(dw, dh) / 48, 2, 12)
separable box blur, 2·radius + 1 taps, edges clamped
upsample by x/4, y/4 (nearest)
diffusion: C = 1 − (1 − C) · (1 − clamp(glow_C · df · 0.55, 0, 0.9))
halation:  R = clamp(R + glow_R · hal · 0.65)
           G = clamp(G + glow_R · hal · 0.65 · 0.16)      (B unchanged)
```

The thresholds are the old engine's exactly: bleach and fade act over
0.001, the glows over 0.005, and the call site skips the stage when all
four are at or under 0.1 of 100.

## Where the stage runs on GreyCard

The native edit gains four additive fields (`bleach_bypass`, `fade`,
`highlight_diffusion`, `halation`, each 0..1, left out of the JSON at
zero). The finish stage is in `greycard-render`'s `finish_in_bands`,
after the look table, the vignette and the output sharpen, before the
grain: bleach and fade pointwise on the encoded display values, the
glow pre-pass from the whole picture at a quarter of each side, then
the diffusion/halation mix at each pixel. That is the old engine's order
(sharpness → optical → grain); the output sharpen therefore stays final
and the diffusion does not undo it. Zero everywhere adds no arithmetic
and serialises nothing, so an existing edit renders as it did.

The glow pre-pass runs inside the same `finish_encoded` the preview,
the fit render, the ROI render and the export all use. It allocates
three quarter-size glow planes and one quarter-size temporary, nothing
frame-sized.

## ROI and zoom

A glow is the whole frame's, so an ROI tile cannot compute it locally.
The FFI's `render` runs the finish over the whole picture whenever
diffusion or halation acts, then crops the requested region and resizes
it to the target: the 100 % view is the corresponding crop of the full
render, up to the resampling the ROI already has. The capture sharpen's
rule (`crop_path_wanted` returns false) is extended the same way: a
crop develop is not taken while a spatial optical effect acts.

## Differences from the old engine

- Bleach, fade, diffusion and halation are ported formula for formula,
  but GreyCard grades in its own display space and output transform; in
  sRGB the arithmetic is the old engine's, in a wide output space the
  same constants apply to that space's primaries.
- The glow samples the picture before the output sharpen (the old
  engine sampled it after its sharpness), a deliberate change so the
  sharpening is not undone by the diffusion.
- The old engine's GPU path never implemented these four effects; it
  still does not, as before. GreyCard renders them on the CPU finish.
- The old engine's ROI renders applied the pointwise stages to the tile
  only; GreyCard's spatial effects take the whole-frame rule above.

## Measured cost (24 MP)

The ignored Rust case `optical_finish_cost_on_24_mp` finishes a
6000×4000 frame twice, once without the stage and once with all four at
1: the numbers are recorded below from the release build.

- plain finish: 944 ms
- with all four: 1611 ms (+667 ms)
- glow buffers: three planes + one temporary at 1500×1000 f32, 24.0 MB

Measured 2026-12-06 on this machine's release build, one run, rayon
parallel as the finish normally runs; research numbers, not a gate.

## Android

The `.so` files must be rebuilt before phone testing:

```
pwsh scripts/build-greycard-ffi-android.ps1
```

(or `-Targets arm64-v8a,x86_64` for both ABIs). The glow adds 24 MB of
transient quarter-size buffers on a 24 MP frame; nothing frame-sized is
added beyond the finish's own output buffer. Not built here.

## Visual checklist

1. An untouched edit and every edit saved before S41 render and export
   as before (all four at 0).
2. Bleach at 100 desaturates and steepens the picture pointwise; fade
   at 100 lifts the blacks and compresses the whites.
3. Diffusion at 100 blooms only the highlights; halation at 100 adds a
   warm glow around bright areas, strongest in red and slight in green.
4. Each effect is monotonic as its slider rises; reset returns the
   picture to zero.
5. The 100 % view is the same picture as the export crop; panning a
   zoomed view does not change the glow.
6. Undo/redo and recipe import carry the four values; the compare view
   shows the neutral before frame with all four cleared.
7. Closing and reopening the editor keeps the four values and the same
   render.

## Localization keys

Added to every locale file (English text; translation pending):

- `EditorOpticalEffects` — "OPTICAL EFFECTS"
- `EditorHighlightDiffusion` — "Highlight Diffusion"
- `EditorHalation` — "Halation"
- `EditorBleachBypass` — "Bleach Bypass"
- `EditorFade` — "Fade"
