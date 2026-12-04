# S33 — ACROS, Color Chrome and the exact keystone

This step maps the last three Fujifilm-specific controls S32 left as
proposals or approximations:

- the **ACROS colour filter** (Red / Yellow / Green), as a scene-linear
  gain before F-Log2;
- **Color Chrome and Color Chrome FX Blue**, as Fujify's
  display-encoded chroma-density op after the LUT;
- the **exact keystone**, folding Fujify's recentre centre-scale
  normalisation into the tilt conversion.

The default Fujify engine is byte-identical; the S14 hashes are at the
end. With ACROS off (or no filter) and both Color Chrome switches off,
the GreyCard output is unchanged bit for bit: no JSON field is written
and no pixel is touched.

## ACROS filter

Fujify applies the filter **before** the LUT, as three linear-sRGB
channel gains, in `RawPhotoRenderEngine` Stage A.1 after white balance
and exposure and before noise reduction, calibration, the scene tone
and F-Gamut. The GPU engine mirrors it with `uAcrosFilter`
(`GpuPhotoRenderPipeline`). The gains, which the app and the tests both
read from `GreyCardEditMapper.AcrosFilterGains`, are:

| Filter | R | G | B |
|---|---:|---:|---:|
| None | 1.00 | 1.00 | 1.00 |
| Red | 1.50 | 0.80 | 0.40 |
| Yellow | 1.20 | 1.10 | 0.50 |
| Green | 0.70 | 1.25 | 0.70 |

GreyCard's working space is linear Rec.2020, not linear sRGB, so the
exact host is one 3×3 matrix per filter:

```text
M = M(2020 → sRGB) · diag(gR, gG, gB) · M(sRGB → 2020)
```

`native/greycard_ffi/src/preview.rs` builds `M` from the finish's own
`working_to_srgb_rows()` and its inverse. It applies it to the developed
picture immediately after the white-balance shift and before the
noise / local-contrast / dehaze stages, so the detail stages and the LUT
both see the filtered picture, as in Fujify. The crop develop
(`develop_crop`) applies the same helper, so a 100 % view carries it.
The detail-cache key includes the filter.

The choice travels as `fujifilm.mono_filter`: 0 none, 1 red, 2 yellow,
3 green (note: not the `MonoColorFilter` enum's order). The mapper
writes the field only when the profile is ACROS and a filter is chosen;
the FFI ignores it for every other `lut_kind`.

### Order-of-operations differences

| Step | Fujify | GreyCard |
|---|---|---|
| white balance, exposure | before the filter | before the filter |
| ACROS filter | after WB/exposure, before NR | after WB, before the detail stages |
| noise / local contrast / dehaze | after the filter | after the filter |
| camera calibration and scene tone | after the filter, before F-Gamut | GreyCard's develop/profile, then its scene tone in the finish |
| F-Gamut → F-Log2 → LUT | same official table | same official table (working space is already F-Gamut) |

The filter itself is the same linear-sRGB gain in both engines; the
residual is the develop/tone difference the other steps already carry,
plus the 1e-6 matrix round trip. With no filter chosen, no field is
written and the pixels are unchanged.

### Comparison against the default engine

Reduced 1600 px opens, 512 px target, Neutral/AsShot white balance,
LUT strength 100, no tone controls. ΔE00 is on the 8-bit preview.

| Camera | Filter | ΔE00 mean | p95 | max | GreyCard luma |
|---|---|---:|---:|---:|---:|
| D60 | None | 1.15 | 4.16 | 24.66 | 0.4415 |
| D60 | Yellow | 1.16 | 4.16 | 24.12 | 0.4451 |
| D60 | Red | 1.10 | 3.92 | 22.73 | 0.4003 |
| D60 | Green | 1.19 | 4.30 | 24.99 | 0.4568 |
| X-T4 | None | 1.05 | 2.91 | 51.82 | 0.2826 |
| X-T4 | Yellow | 1.02 | 2.92 | 49.73 | 0.2858 |
| X-T4 | Red | 0.83 | 2.52 | 44.46 | 0.2471 |
| X-T4 | Green | 1.16 | 3.16 | 51.82 | 0.2965 |
| Z6 | None | 0.99 | 3.04 | 33.24 | 0.4405 |
| Z6 | Yellow | 0.94 | 2.72 | 32.04 | 0.4442 |
| Z6 | Red | 0.77 | 2.14 | 29.54 | 0.4129 |
| Z6 | Green | 1.12 | 3.49 | 33.09 | 0.4441 |

The filter moves the picture in the same direction on all three
cameras: Red darkens the ACROS grey, Yellow and Green lift it, and the
ACROS LUT output has zero measured chroma. The differences against the
default engine are the engine's, not the filter's: the same ΔE00 is
about 1 for the unfiltered ACROS look.

## Color Chrome and FX Blue

Fujify applies Color Chrome **after** the LUT, in display-referred
Stage C, before saturation, vibrance, the HSL mixer, point colour and
grading. It is a chroma-density op on **sRGB-encoded** values, not a
scene-linear operation and not a tint. The strengths are Fujify's:

| Control | Off | Weak | Strong |
|---|---:|---:|---:|
| Color Chrome (`color_chrome.strength`) | 0 | 0.5 × 0.437 | 1.0 × 0.437 |
| FX Blue (`color_chrome.fx_blue`) | 0 | 0.5 | 1.0 |

### The reference function

`apply_color_chrome(rgb, chrome, blue)` in
`native/vendor/greycard/crates/greycard-render/src/fujifilm.rs` is the
exact port. The shader-friendly form, on encoded sRGB `r, g, b` in
`[0,1]`:

```text
hi = max(r,g,b); lo = min(r,g,b); chroma = hi - lo
sat = hi > 1e-6 ? clamp(chroma/hi, 0, 1) : 0
lum = 0.2126 r + 0.7152 g + 0.0722 b

if chrome > 0 and chroma > 1e-6:
    hue    = clamp((max(r,g) - b) / chroma, 0, 1)
    mask   = sat^1.09437 * hue
    density= 0.153686 * mask
    target = lum * (1 - density)
    gain   = 1 - density + mask * (1 - sat)
    if lum - lo > 1e-6: gain = min(gain, target / (lum - lo))
    if hi  - lum > 1e-6: gain = min(gain, (1 - target) / (hi - lum))
    s      = target + gain * (rgb - lum)
    rgb    = clamp(rgb + chrome * (s - rgb), 0, 1)

if blue > 0 and chroma > 1e-6:
    hi2 = max(r,g,b); lo2 = min(r,g,b); ch2 = hi2 - lo2
    if ch2 > 1e-6:
        sat2  = hi2 > 1e-6 ? clamp(ch2/hi2, 0, 1) : 0
        hueB  = clamp((b - max(r,g)) / ch2, 0, 1)
        maskB = sat2^1.324 * hueB^0.370
        lum2  = 0.2126 r + 0.7152 g + 0.0722 b
        sub   = blue * 0.691 * maskB * lum2
        rgb   = clamp(rgb - sub, 0, 1)
```

The two blocks are sequential: FX Blue sees the Color Chrome result. A
neutral pixel is untouched.

### Test vectors

These are the vectors in `GreyCardFujifilmTests`
(`ColorChromeVectors`) and in the vendored `color_chrome_reference_vectors`
test. Input and output are encoded sRGB.

| Input R,G,B | chrome | blue | Expected R,G,B |
|---|---:|---:|---|
| 0.8, 0.2, 0.1 | 0.437 | 0 | 0.776215, 0.182714, 0.083797 |
| 0.2, 0.4, 0.8 | 0.437 | 0 | 0.2, 0.4, 0.8 (hue mask 0) |
| 0.2, 0.4, 0.8 | 0 | 1.0 | 0.043001, 0.243001, 0.643001 |
| 0.6, 0.3, 0.9 | 0.2185 | 0.5 | 0.536376, 0.236376, 0.836376 |
| 0.5, 0.5, 0.5 | 1.0 | 1.0 | 0.5, 0.5, 0.5 |
| 0.9, 0.6, 0.2 | 0.2185 | 0 | 0.886822, 0.583409, 0.178860 |

The native stage (`GcFujifilmStage.Apply` with a synthetic 2-grid cube,
strength 0) reproduces them to 0.001 encoded; the Rust test pins them to
2e-5.

### Why a vendored patch

The faithful seam is the gamma-2.2 LUT output while it is still
sRGB-encoded, before the finish decodes it and before GreyCard's
curves, vignette and grain. That moment exists only inside
`FujifilmFinish::pixel`, which `finish_with` calls in the vendored
crate. An FFI-owned wrapper could only run before or after the whole
finish — after the curves, vignette and grain is the wrong order — so
patch `0010` adds the op and the `with_color_chrome` builder to
`fujifilm.rs`, and patch `0011` plumbs the values. The patch is small
and self-contained in one file, so `rebase-greycard-patches.ps1` can
re-apply it unchanged.

The op sits **outside** the LUT-strength blend, exactly as Fujify
applies it after its blend. It applies with every film profile.

### Comparison against the default engine

Same reduced opens and 512 px target as the ACROS table, PROVIA LUT at
strength 100. ΔE00 against the default engine.

| Camera | Control | ΔE00 mean | p95 | max | GreyCard chroma | Fujify chroma |
|---|---|---:|---:|---:|---:|---:|
| D60 | off | 2.60 | 7.45 | 30.06 | 0.2214 | 0.2258 |
| D60 | Chrome 0.5 | 2.58 | 7.47 | 30.55 | 0.2226 | 0.2276 |
| D60 | Chrome 1.0 | 2.57 | 7.48 | 31.03 | 0.2236 | 0.2294 |
| D60 | FX Blue 0.5 | 2.60 | 7.47 | 29.55 | 0.2214 | 0.2258 |
| D60 | FX Blue 1.0 | 2.62 | 7.49 | 28.55 | 0.2214 | 0.2258 |
| X-T4 | off | 2.61 | 6.21 | 52.43 | 0.1481 | 0.1492 |
| X-T4 | Chrome 0.5 | 2.63 | 6.22 | 52.43 | 0.1517 | 0.1531 |
| X-T4 | Chrome 1.0 | 2.65 | 6.25 | 52.43 | 0.1553 | 0.1571 |
| X-T4 | FX Blue 0.5 | 2.60 | 6.22 | 49.59 | 0.1478 | 0.1490 |
| X-T4 | FX Blue 1.0 | 2.60 | 6.22 | 47.00 | 0.1473 | 0.1487 |
| Z6 | off | 2.32 | 4.68 | 34.83 | 0.2360 | 0.2250 |
| Z6 | Chrome 0.5 | 2.34 | 4.62 | 35.15 | 0.2398 | 0.2288 |
| Z6 | Chrome 1.0 | 2.36 | 4.57 | 35.31 | 0.2436 | 0.2326 |
| Z6 | FX Blue 0.5 | 2.29 | 4.59 | 35.33 | 0.2355 | 0.2249 |
| Z6 | FX Blue 1.0 | 2.27 | 4.52 | 35.82 | 0.2348 | 0.2246 |

Both engines move the same way on every camera: Chrome raises the mean
chroma by about 2–3 % at Strong, FX Blue lowers it slightly, and the
ΔE00 against the engine changes by hundredths of a unit, i.e. the op is
faithful and the remaining gap is the PROVIA finish gap. (The mean
chroma rises because the density op clips the gain to the min/max
channels; on this scene it redistributes more than it compresses.)

## Exact keystone

S32 converted the keystone from the row of Fujify's **unrecentred**
homography, `[−sin ay / f, cos ay · sin ax / f]`. Fujify then
recentres the homography and scales it to unit centre scale
(`PerspectiveSolver.Recentre`). The row the recentred matrix leaves,
normalised so the divisor is one at the centre, is

```text
[ −tan(ay) / (f · cos ax),  tan(ax) / f ]
```

so the old conversion was weak by `cos ax · cos ay` on both rows. The
mapper now converts that row exactly (the recentre translation and
uniform scale cancel):

```text
tan(vertical)   = −tan(ax) · ph / (3L)
tan(horizontal) = −tan(ay) · pw / (3L) / cos(ax)
ax = −v/100 · 0.5 rad,  ay = h/100 · 0.5 rad,  L = max(pw, ph)/2
```

`PerspectiveSliders` inverts both with `atan`, so the slider values round
trip.

### Residual at the slider ends

Row residual against `PerspectiveSolver.BuildManualHomography`, aspect
3:2, before and after this step:

| Vertical | Horizontal | Previous | Now |
|---:|---:|---:|---:|
| 50 | 0 | 3.1 % weak | 0 (≤ 2e-5) |
| 0 | 50 | 3.1 % weak | 0 (≤ 2e-5) |
| 50 | 50 | 6.1 % weak | 0 (≤ 2e-5) |
| 100 | 0 | 12.2 % weak | 0 (≤ 2e-5) |
| 0 | 100 | 12.2 % weak | 0 (≤ 2e-5) |
| 100 | 100 | 23.0 % weak | 0 (≤ 2e-5) |
| 100 | −100 | 23.0 % weak | 0 (≤ 2e-5) |

(`1 − cos 0.25 = 3.1 %`, `1 − cos² 0.25 = 6.1 %`,
`1 − cos 0.5 = 12.2 %`, `1 − cos² 0.5 = 23.0 %`; the last two columns
are the fractional deficiency of the old row.)

Straighten and crop do not enter the perspective row: the angle is a
separate composition and the crop selects a rectangle afterwards, so
the tilt conversion above is unchanged by either. The image-level
difference that remains is the frame fit — GreyCard fits the turned
source, Fujify zooms to the original frame — which S32 already
documents as a straighten/keystone approximation and which is not a
tilt-strength error.

### Sub-ROI mapping under a straighten

`preview::roi_region` maps a requested ROI by the ratio of the working
picture to the display canvas. That is exact for a whole-frame request
(the ROI is the whole canvas). For a sub-ROI under a straighten or
keystone it is a proportional approximation: the fitted frame's origin
and size differ from the pre-fit canvas, and the render request carries
only the pre-geometry canvas size, not the fitted frame. A precise fix
needs the viewport to send the post-geometry canvas (or the fitted
frame's origin/size); that is a viewport change, not a render one, so it
is documented here rather than guessed. The S32.4 full-frame fix
(mapping against the fitted picture when the geometry resamples) is in
place and remains exact.

## Time and peak memory

`gc_debug_stage` stages 14 (ACROS, through the develop's helper) and 15
(Color Chrome) — diagnostic only; the app never calls them. Release,
Windows x64 desktop, one run per cell, synthetic 12/24/45 MP buffers.
Peak working-set delta is sampled every 2 ms after the caller buffer is
allocated, so it excludes that buffer. The stages run on one thread;
the real finish parallelises Color Chrome across rows, and the ACROS
gain rides on the develop's own rows.

| Size | Stage | Time | Peak WS delta |
|---|---|---:|---:|
| 12 MP (4000×3000) | copy baseline | 58.9 ms | 137.3 MB |
| 12 MP | ACROS red | 128.3 ms | 274.8 MB |
| 12 MP | Color Chrome 1.0 + FX Blue 0.5 | 433.6 ms | 1.5 MB |
| 24 MP (6000×4000) | copy baseline | 121.4 ms | 274.7 MB |
| 24 MP | ACROS red | 242.8 ms | 549.4 MB |
| 24 MP | Color Chrome 1.0 + FX Blue 0.5 | 928.0 ms | 0.1 MB |
| 45 MP (8192×5472) | copy baseline | 232.9 ms | 513.0 MB |
| 45 MP | ACROS red | 480.3 ms | 1026.0 MB |
| 45 MP | Color Chrome 1.0 + FX Blue 0.5 | 1620.3 ms | 0.0 MB |

The ACROS stage's peak is the copy baseline plus one working picture:
the real develop already clones the borrowed picture when a filter is
on (the cached demosaic is never modified), so that copy is the real
incremental memory. The gain itself is the remaining time over the
copy. Color Chrome works in place and allocates nothing; its
single-thread time is per-pixel `powf` work that the finish splits
across rows. On the reduced mobile open (1.0–1.5 MP) both are a few
milliseconds and the ACROS copy is a few megabytes, which is the
binding constraint.

## Capability and UI

- `MonoFilter` and `ColorChrome` move from `Unsupported` to
  `Approximate` in `GreyCardEditControls`. The ACROS filter is exact
  for the ACROS LUT but the look around it is approximate; Color
  Chrome is exact per pixel and sits in the same display pass.
- `PhotoEditorViewModel.MonoFilterAvailable` additionally requires
  `FilmProfile == Acros`, and the block is shown only for ACROS; the
  control is therefore enabled only while the ACROS LUT is active, as
  in Fujify.
- Both groups leave the limitation banner.

## Still unmapped

Everything S32 left unmapped stays so; the three rows this step maps
are removed:

| Fujify control | Status |
|---|---|
| WB fine shift | unmapped (as-shot offset is a picture's) |
| Dynamic range | unmapped (no shoulder stage; evidence in S32) |
| Sharpen detail | unmapped (no detail/level) |
| NR detail & contrast, Colour NR | unmapped (one strength) |
| Hot pixels | unmapped (develop-time switch) |
| Calibration | unmapped (file's own profile) |
| Point colour | unmapped (no targeted ranges) |
| Custom LUT | unmapped (different input space) |
| Upright auto/level/vertical/full/guided, guided lines | unmapped (no detector) |
| Perspective rotate/aspect/scale/offset | unmapped (no separate fields) |
| Perspective constrain crop | unmapped (always fitted) |
| Optical effects (diffusion/halation/bleach/fade) | unmapped |
| Lens correction | supported (L4: exact/body auto, approximate by pick) |
| Masks, retouch, lens blur | unmapped (GreyCard-only later) |

## Tests

`GreyCardEditMapperTests`:

- `AcrosFilterUnitsAndRoundTrip`, `AcrosFilterIsAbsentWithoutAcrosOrAFilter`;
- `ColorChromeUnitsAndRoundTrip`;
- `PerspectiveTiltMatchesFujifyHomographyRow` now to 2e-5 on ten
  settings including the slider ends, and
  `PerspectiveTiltRoundTripsThroughTheSliders`.

`RenderEngineControlSupportTests` enables both groups and checks the
ACROS-only gating and the copy keeping both values.

`GreyCardFujifilmTests` (Native) pins the Color Chrome reference vectors
and drives the same vectors through `gc_fujifilm_apply` with a synthetic
cube.

Rust: `fujifilm.rs` holds the reference vectors, the grey no-op, the
Weak < Strong ordering and the off-is-the-previous-pixel test;
`preview.rs` checks the working-space matrix and the JSON gating;
`debug_stage.rs` checks both diagnostic stages.

Studies: `GreyCardFujifilmFilterStudyTests` prints the two comparison
tables (skips without the user-installed LUTs);
`GreyCardFujifilmStageTimingTests` produces the cost table
(`FUJIFY_S33_TIMING=1`).

## Verification

The pre-merge loop (`Fast,Native,Slow`) passed at the end of each of the
three code steps: 45 classes, 0 failures. The full gate (`-All`) ran once
after the last step (see the task report). Timing studies are opt-in.

## Default engine

No Fujify render code changed. The S14 hashes are unchanged and were
reproduced by this step's runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```