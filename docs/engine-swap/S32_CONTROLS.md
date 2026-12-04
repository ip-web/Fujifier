# S32 — Remaining scene controls

This step maps the scene-wide controls GreyCard models — dehaze, the
three grading wheels, black and white, straighten and the vertical and
horizontal keystone — and records why every other remaining control
stays unmapped. Dynamic range is investigated and left unmapped with
its evidence; ACROS and Color Chrome are investigated read-only with a
proposal, not implemented.

> **S33 supersedes three rows below.** ACROS, Color Chrome / FX Blue and
> the keystone are now implemented; see `S33_FUJIFILM.md` for their
> formulas, test vectors, comparisons and costs. The S32 tables remain
> as the proposal and evidence trail.

The default Fujify engine is byte-identical; the S14 hashes are at the
end.

## Control table (S32 final)

| Control | GreyCard status | Units / conversion | Approximation |
|---|---|---|---|
| Film simulation | supported | official profile and LUT strength | LUT verified by SHA-256 |
| Custom LUT | unmapped | — | no GreyCard input space; preview degrades to Neutral and says so |
| ACROS filter | supported (S33) | gains × M(2020→sRGB)/M(sRGB→2020) | scene-linear 3×3 after WB, before the detail stages |
| White balance | supported | as-shot or temperature/tint (Duv) | — |
| WB fine shift | unmapped | — | raw edits have no R/B shift; the as-shot offset is a picture's |
| Light (exposure, contrast, highlights, shadows, whites, blacks) | supported | stops; contrast slope 1 ± 0.20; blacks ±0.3 | — |
| Dynamic range | unmapped | — | see the evidence below; only the frame's EXIF lift exists |
| Color (saturation, vibrance) | supported | /100 | — |
| HSL mixer | approximate | hue ±0.5 rad→degrees, sat/100, luminance ±1 stop | band luminance is a stop approximation of Oklab L |
| Texture / Clarity / Structure | supported | /100 | GreyCard's guided-filter bands, not Fujify's pixels |
| Defringe | approximate | /100 to both hue windows | radius/threshold/windows fixed |
| Sharpening | approximate | amount /50, radius px, masking /1000 | display-referred unsharp mask |
| Sharpen detail | unmapped | — | no detail/level control |
| Luminance NR | approximate | `0.1 + 2.9·N/100` | one profiled strength |
| NR detail & contrast | unmapped | — | no separate detail/contrast |
| Colour NR | unmapped | — | fixed engine chroma multiplier |
| Hot pixels | unmapped | — | develop-time switch, not an edit field |
| Dehaze | approximate | /100 | scene develop before the LUT, not after |
| Color Chrome / FX Blue | supported (S33) | 0…1 (×0.437); FX Blue 0…1 | display-encoded chroma op after the LUT |
| Tone curve (parametric + points) | approximate | /100; points 0…1 | master/channel order differs |
| Point colour | unmapped | — | no targeted ranges |
| Color grading | approximate | wheel hue sRGB→Oklab; sat·0.475; balance /100 | three wheels + balance only; no global/luminance/blend |
| Calibration | unmapped | — | no per-primary calibration stage |
| Black & white | approximate | `bw.enabled`; weights /100 | band gain in stops, not Oklab L steps |
| Vignette | approximate | amount→stops; midpoint/feather /√2 | one display falloff; no style or highlights |
| Grain | approximate | amount/100; size 0.1+1.9·s/100; roughness/100 | cubic crystals, not Fujify's law |
| Optical effects | unmapped | — | no diffusion/halation/bleach/fade |
| Geometry (crop, quarter turns, flips) | supported | fractions; turns; mirror | — |
| Straighten & keystone | supported (S33) | angle −θ; tilt per the frame shape | centre-scale normalisation folded; row exact |
| Upright, rotate, aspect, scale, offsets | unmapped | — | no detector or separate fields |
| Lens correction | supported (L4) | Off/Auto/Manual, switches, manual k1 ±0.5 and CA ±0.01 | exact and body-derived matches apply; approximate names are offered, not applied; auto scale is GreyCard's framing |
| Masks, retouch, lens blur | unmapped | — | GreyCard-only in a later step |

## Mapped in S32.1

| Fujify control | Fujify range | GreyCard field | GreyCard unit/range | Conversion | Kind |
|---|---|---|---|---|---|
| Dehaze | −100…100 | `detail.dehaze` | −1…1 | `D / 100` | approximate: GreyCard's dark-channel prior runs in the scene develop *before* the Fujifilm finish; Fujify's runs after the LUT |
| Grading shadows hue | 0…360° sRGB | `grading.shadows.hue` | Oklab hue, degrees | sRGB hue → Oklab hue (`SrgbHueToOklabDegrees`, the same conversion the wheels compile with) | exact hue; the shift law is approximate |
| Grading shadows saturation | 0…100 | `grading.shadows.saturation` | 0…1 | `S / 100 · 0.475` | scaled so a wheel's Oklab shift (±0.095 at 100) matches GreyCard's ±0.2 at 1 |
| Grading midtones / highlights | as above | `grading.midtones` / `grading.highlights` | as above | as above | as above |
| Grading balance | −100…100 | `grading.balance` | −1…1 | `B / 100` | same direction; the weight curve differs |
| Grading global wheel | 0…360°, 0…100, −100…100 | — | — | not sent | **no equivalent**: GreyCard has three wheels, no global one |
| Grading wheel luminance | −100…100 | — | — | not sent | **no equivalent**: GreyCard's wheels shift a and b only |
| Grading blending | 0…100 | — | — | not sent | **no equivalent**: GreyCard's wheel width is fixed |
| Black & white conversion | bool | `bw.enabled` | bool | identity | exact switch |
| Grayscale mix, 8 bands | −100…100 each | `bw.weights[8]` | −1…1 | `M / 100` | approximate: GreyCard's band gain is in stops, Fujify's is an Oklab L step (±0.28); bands and order match |
| (GreyCard strength) | — | `bw.strength` | 0…3 | fixed 1 | keeps GreyCard's written tables |

The grading hue is a real conversion, not a units identity: sRGB red
(0°) is Oklab's ~29°, so sending the slider number unchanged would put
the wheel on the wrong colour. `OklabDegreesToSrgbHue` inverts it by
nearest search for the round trip.

## Straighten and keystone

Straighten and Fujify's manual vertical/horizontal perspective are now a
separate control group, `GeometryKeystone`, from the automatic upright
and the rest of the transform. The UI enables the straighten slider and
the Vertical/Horizontal sliders; the Upright buttons, guided lines,
Rotate, Aspect, Scale, Offsets and Constrain Crop stay disabled with
their own reason.

| Fujify control | Fujify range | GreyCard field | GreyCard unit/range | Conversion | Kind |
|---|---|---|---|---|---|
| Straighten | −45…45° | `geometry.angle` | degrees, ±45 | `−StraightenAngleDeg` | sign-exact; GreyCard fits the turned source rather than zooming to the original frame |
| Perspective vertical | −100…100 | `geometry.vertical` | camera tilt, ±40° | `atan(−cos(ay)·sin(ax)·ph/(3L))`, `ax = −v/100·0.5`, `L = max(pw,ph)/2` | approximate: Fujify's centre-scale normalisation is not reproduced (about 3–6 % weaker at the slider's end) |
| Perspective horizontal | −100…100 | `geometry.horizontal` | camera tilt, ±40° | `atan(−sin(ay)·pw/(3L))`, `ay = h/100·0.5` | as above |
| Upright auto/level/vertical/full/guided | enum | — | — | not sent | **no equivalent**: GreyCard has no scene-line detector |
| Guided lines, upright homography | points / 3×3 | — | — | not sent | **no equivalent** |
| Rotate | −45…45° | — | — | not sent | no separate field; straighten owns the one fine angle |
| Aspect, scale, X/Y offset | various | — | — | not sent | **no equivalent** (crop can approximate a scale/offset by hand) |
| Constrain crop | bool | — | — | always constrained | GreyCard always fits the frame to the source; the switch is not sent |

The sign and scale come from Fujify's own math. `StraightenBilinear`
samples the source at `R(−θ)` of an output point, so the picture turns
clockwise by a positive angle; GreyCard's `to_source` applies
`R(a)`, so `a = −θ`. The keystone is Fujify's out-of-plane rotation of
`ax = −v/100·0.5` and `ay = h/100·0.5` rad through a focal length of
1.5 half-long-edges; equating its perspective row with GreyCard's
`[tan(h)/(pw/2), −tan(v)/(ph/2)]` gives the two formulas above. The
conversion uses the plane's actual shape (the frame's aspect, swapped
by a quarter turn), so a portrait frame and a 4:3 frame get the tilt
for their own geometry. Fujify's `Recentre` scales the homography back
to unit centre scale; GreyCard has no such normalisation, and that is
the 3–6 % difference the mapper states.

The geometry tests:

- `GeometryKeystoneUnitsAndRoundTrip` checks the negated angle, the two
  tilt conversions on a turned (portrait-plane) frame, the canonical
  turns/flip and the crop, and recovers every value through
  `FromJson`.
- `PerspectiveTiltMatchesFujifyHomographyRow` compares the converted
  row with `PerspectiveSolver.BuildManualHomography`'s row for five
  settings and three shapes, within 10 %.
- `GeometryControlsAreMonotonic` and `GeometrySymmetriesShareOneCanonicalEdit`
  check the response and that two Fujify slider sets naming the same
  transform (180° + horizontal flip vs vertical flip) produce the same
  JSON.
- `GreyCardGeometrySampleTests` (Study) renders a straighten, a
  keystone and a combined crop + 180° turn + flip + straighten +
  keystone on D60, X-T4 and Z6. Both canonical slider sets render
  byte-identically; the fitted frame holds no blank border (0.00 %,
  0.02 % and 0.08 % pure black); and each control moves the picture by
  0.07–0.31 mean absolute code values.

## Straighten and keystone time and peak memory

`gc_debug_stage` stage 13, release, Windows x64, one run, one angle of
5° and a vertical tilt of 10°. Peak working-set delta is sampled every
2 ms after the caller buffer is allocated. The stage copies the caller
buffer into a `WorkingImage` (as the texture/clarity stages do) and
allocates the fitted output; the copy-only baseline from the S19/S32
tables is 40.2/96.4/181.7 ms and 137/275/513 MB.

| Size | Geometry time | Peak WS delta | Incremental over the copy |
|---|---:|---:|---:|
| 12 MP (4000×3000) | 70.8 ms | 226.3 MB | 30.6 ms / 89.3 MB |
| 24 MP (6000×4000) | 134.3 ms | 450.2 MB | 37.9 ms / 175.5 MB |
| 45 MP (8192×5472) | 243.1 ms | 839.6 MB | 61.4 ms / 326.6 MB |

The incremental memory is the fitted frame plus the Catmull-Rom taps;
the frame is slightly smaller than the source at these settings. The
real preview already holds the working picture, so the output frame is
the cost it adds. On the reduced mobile open (1.0–1.5 MP) that is a
few megabytes and a few milliseconds.

## Still unmapped, with the evidence

| Fujify control | GreyCard evidence | Status |
|---|---|---|
| WB fine shift (`WbShiftRed/Blue`, ±9) | A raw's edit is as-shot or temperature/tint; `WhiteBalance::Offset` is documented as a *picture's* and `white_point()` reads it as As shot on a raw. Fujify applies the shift by moving the target Kelvin/tint (`RawPhotoRenderEngine`), which needs the file's as-shot Kelvin the JSON mapper does not carry. | unmapped |
| Remove hot pixels | `DevelopSettings.hot_pixels` is a develop-time option (on by default in GreyCard), not an edit field; the preview's develop is made once per open and cached, so a later toggle cannot reach it. Fujify's default is also on. | unmapped |
| Sharpen detail | `output_sharpen` has amount, radius and threshold only; the capture `sharpen` has radius and iterations, no detail/level. | unmapped |
| NR detail & contrast | `greycard_core::develop::denoise::DenoiseOptions` is one BayesShrink `strength` plus a fixed chroma multiplier; no detail or contrast knob. | unmapped |
| Colour NR | `DenoiseOptions.chroma` exists but is an engine option, not an edit field, and runs only with the profiled denoiser. The edit's `Noise` has no chroma. | unmapped |
| Calibration | GreyCard's camera profile is the file's own DCP/calibration (`DevelopSettings.profile`); there is no Lightroom-style per-primary hue/saturation stage. | unmapped |
| Point colour | No targeted-range stage in the edit or finish. | unmapped |
| Automatic upright / guided lines / homography | GreyCard has no scene-line detector; a homography is a fixed 3×3, not an edit field. | unmapped |
| Perspective rotate / aspect / scale / X,Y offset | No separate fields; the one fine angle is the straighten control, and crop can approximate a scale or offset by hand. | unmapped |
| Perspective constrain crop | GreyCard always fits the frame to the source, so the preview behaves as constrained whether or not the switch is on. | unmapped |
| Dynamic range (100/200/400) | See the section below: Fujify couples a +0/+1/+2 stop base lift with a pre-LUT rational highlight shoulder above middle grey; GreyCard has only the frame's `lift`, read from EXIF, and no edit control or shoulder. | unmapped |
| ACROS filter (`MonoFilter`) | No filter field in GreyCard. **Mapped in S33** as a scene-linear 3×3 gain after WB and before the detail stages (`fujifilm.mono_filter`). | mapped (S33) |
| Color Chrome / FX Blue | No chroma-density stage in GreyCard. **Mapped in S33** inside the Fujifilm finish, on the display-encoded LUT output before the curves (`fujifilm.color_chrome`). | mapped (S33) |

## Dynamic range — what it is, and why GreyCard has no faithful control

Fujify's `DynamicRange` (100/200/400) acts in two coupled places, both
visible in the code:

1. **Exposure.** `RenderSupport.ComputeBaseLiftEv(raw, dr)` adds
   `log2(dr / 100)` to the file's `BaselineExposureEv` (0, +1 or +2
   stops). The caller passes that lift into the render, so raising DR
   opens the frame brighter as well as compressing its highlights.
2. **A scene-linear highlight shoulder.** `RawPhotoRenderEngine`
   (and, identically, `GpuPhotoRenderPipeline`) computes
   `drK = (dr/100 − 1) / ((dr/100 − 0.18)(1 − 0.18))` and, for every
   pixel whose luminance is above middle grey (0.18), replaces it by
   `0.18 + (L − 0.18) / (1 + drK·(L − 0.18))`. This runs after camera
   calibration and the scene tone, and before F-Gamut → F-Log2 → the
   LUT. Nothing below middle grey is touched. DR100 sends `drK = 0`.

`GreyCardDynamicRangeStudyTests` renders the default engine at DR100,
200 and 400 with the base lift held at the DR100 value, so the numbers
below are the shoulder alone. `shadow`, `midtone`, `highlight` are the
means of the darkest quarter, the 45–55 % band and the brightest
quarter of the central 80 %; `top1%` is the brightest 1 %.

| Camera | DR | mean | shadow | midtone | highlight | top 1 % |
|---|---|---:|---:|---:|---:|---:|
| D60 | 100 | 0.5276 | 0.3215 | 0.5415 | 0.7252 | 0.9878 |
| D60 | 200 | 0.5156 | 0.3215 | 0.5375 | 0.6876 | 0.8857 |
| D60 | 400 | 0.5112 | 0.3215 | 0.5359 | 0.6743 | 0.8416 |
| X-T4 | 100 | 0.3726 | 0.1964 | 0.3611 | 0.5790 | 0.9918 |
| X-T4 | 200 | 0.3682 | 0.1964 | 0.3611 | 0.5614 | 0.9068 |
| X-T4 | 400 | 0.3665 | 0.1964 | 0.3611 | 0.5547 | 0.8592 |
| Z6 | 100 | 0.4706 | 0.2334 | 0.4872 | 0.7008 | 0.8920 |
| Z6 | 200 | 0.4607 | 0.2334 | 0.4865 | 0.6660 | 0.8061 |
| Z6 | 400 | 0.4572 | 0.2334 | 0.4862 | 0.6542 | 0.7773 |

The shadows are byte-for-byte unchanged on all three cameras, the
45–55 % mid-band moves by at most 0.006 (D60, code value), and only the
bright end moves: DR400 takes the brightest quarter down by 4–7 % and
the top 1 % by 13–15 %. That is a highlight-only, exposure-independent
compression about middle grey.

GreyCard's model:

- `Edit.lift` is the **frame's** DR fact, read from the RAF's EXIF by
  `decode::style::exposure_lift_path` (DR200 +1 stop, DR400 +2). It is
  not an edit control, and it is set before the edit exists; it is the
  faithful equivalent of Fujify's *exposure* coupling, not of the
  slider.
- There is no highlight-shoulder stage. `Tone.highlights` is a
  region-based stops shift over the span from the frame's median to its
  top (1.6–3.5 stops), and `Tone.whites` is a display white-point
  compression after the LUT. Neither is a per-pixel rational curve
  above middle grey before the Fujifilm stage, and both depend on the
  frame's statistics rather than on the luminance alone.

The same test renders the GreyCard preview at DR100/200/400: the BGRA
bytes are identical, because the capability table resets the field
before the edit is sent. So there is no faithful equivalent today, and
Dynamic Range stays **unmapped**. Mapping it would need either a new
GreyCard edit field for the rational shoulder (a vendored patch and a
schema bump) or a documented approximation to `light.tone.whites`
whose place in the pipeline and frame dependence differ; neither is
part of S32.

## ACROS filter and Color Chrome — how Fujify places them, and a proposal

Both are Fujifilm-specific and neither is implemented in GreyCard. They
sit on opposite sides of the F-Log2 LUT, which decides how each could
be hosted.

### ACROS filter (the R/Ye/G contrast filter)

Fujify applies the filter **before** the LUT, as three scene-linear
channel gains. In `RawPhotoRenderEngine`'s Stage A.1 (after white
balance and exposure, before noise reduction, local contrast,
calibration, the scene tone and F-Gamut):

| Filter | R gain | G gain | B gain |
|---|---:|---:|---:|
| None | 1.00 | 1.00 | 1.00 |
| Red | 1.50 | 0.80 | 0.40 |
| Yellow | 1.20 | 1.10 | 0.50 |
| Green | 0.70 | 1.25 | 0.70 |

The official ACROS LUT then renders the (now filtered) scene as
monochrome. The filter is applied only when `FilmProfile == Acros`
and `MonoFilter != None`; it is also part of the stage-cache key.

GreyCard's finish already takes the developed working picture as
F-Gamut (the working space is linear Rec.2020, the same primaries),
encodes F-Log2 and samples the LUT. So the LUT side needs nothing.

**Proposal.** Host the filter as a scene-linear 3×3 gain at the start
of the develop, immediately after the white-balance shift and before
the noise/local-contrast/dehaze stages, so the filtered picture is
what the rest of the develop and the LUT see, as in Fujify. The gains
are Fujify's linear-sRGB gains; because the working space is linear
Rec.2020, the exact host is
`M(2020→sRGB) · diag(gR, gG, gB) · M(sRGB→2020)` (one matrix per
pixel), not the same diagonal in Rec.2020. Carry the choice in the
FFI's existing `fujifilm` JSON block (`mono_filter`: 0 none, 1 red,
2 yellow, 3 green) gated on `lut_kind == Acros`; no change to the
vendored edit schema or the LUT. The mapper sends it only when the
film profile is ACROS, and `MonoFilter` becomes supported for that
profile (for any other profile Fujify ignores it too).

Why not fold the gains into the white balance: Fujify's filter is
applied after WB in sRGB, not in camera space, so folding it into the
raw's WB gains would change the white balance's meaning and the
demosaic's highlight reconstruction would see the wrong channels.

Tests to add with the implementation: a red filter lifts a red patch
over a blue one (the `Band::Red`/`Band::Blue` direction already used by
GreyCard's own B&W tests), the neutral filter is byte-identical to the
ACROS LUT alone, and the filter is a no-op for every other profile.

Cost: one 3×3 multiply per pixel before the detail stages; the same
order of magnitude as the WB shift already applied for a custom white.
No new allocation.

### Color Chrome / Color Chrome FX Blue

Fujify applies Color Chrome **after** the LUT, in its display-referred
Stage C, before saturation, vibrance, the HSL mixer, point colour and
grading. The code is a chroma-density op on encoded sRGB values: for
`EffectStrength.Weak/Strong` it scales Color Chrome by 0.5/1.0 ×
0.437 and FX Blue by 0.5/1.0, then, per pixel, computes
`sat = (max−min)/max`, a hue mask, a density `0.153686 · mask`, and a
gain that pulls the pixel toward its luminance while clipping to the
min/max channels. It is not a scene-linear operation and not a tint.

GreyCard's finish has the right seam: after the Fujifilm LUT is
sampled and before the curves and the display Oklab pass. The LUT
output is gamma-2.2 display values; the finish already converts them
to sRGB and back to linear Rec.2020 for the rest of the pipeline. The
faithful place is therefore inside the Fujifilm finish, on the
display-encoded LUT output, before that conversion — not a post-finish
8-bit pass in the FFI, which would run after GreyCard's curves,
vignette and grain and in the wrong order.

**Proposal.** Add an optional `color_chrome` block to the FFI's
`fujifilm` extension (strength 0…2 and a blue flag, from the two
enums), and port the density op into the finish immediately after the
LUT sample. This needs a vendored patch (or an FFI-owned wrapper around
the LUT sample that reproduces the exact constants). It applies with
any film profile, as in Fujify.

Tests: a saturated red patch gains chroma more than a pale one; a grey
ramp is bit-identical; Weak < Strong; FX Blue moves blue patches more
than red ones; and the op is a no-op when both switches are off.

Risks: the exact constants live in `RawPhotoRenderEngine`; porting them
without the LUT requires care (the op reads encoded max/min, not linear
light). The finish's neutral-blend path must decide whether Chrome is
inside or outside the LUT-strength blend; Fujify applies it after the
blend, so it should sit outside. Both controls are per-pixel
display-space work and are cheap on the reduced mobile preview.

Neither is implemented in S32; this section is the proposal for a
later step.

## Tests

`GreyCardEditMapperTests`:

- `SceneControlUnitsAndRoundTrip` checks `detail.dehaze` 0.4, the eight
  `bw.weights` in the mixer's band order, `bw.strength` 1, the Oklab hue
  of sRGB red (~29°), the scaled wheel saturation (0.2375 at 50),
  `grading.balance` 0.5, and that `FromJson(ToJson(edit))` recovers
  dehaze, the conversion, all eight weights and each wheel's hue,
  saturation and balance.
- `SceneControlsAreMonotonic` checks strictly increasing JSON for
  dehaze, the red band weight, the wheel saturation and balance.
- `JsonIsAcceptedByGreyCardItself` feeds the new `detail.dehaze`,
  `grading` and `bw` blocks to GreyCard's own parser.

`RenderEngineControlSupportTests` moves Dehaze, Color grading and Black
& white from the disabled set to the approximate set, checks that they
are enabled in the view model and absent from the limitation banner, and
that a cleared copy keeps their values.

The Rust stage tests in `native/greycard_ffi/src/debug_stage.rs` check
that haze in lifts a dark field, that black and white lifts red above
blue and leaves the picture neutral, and that grading tints a grey
working pixel. `preview.rs` checks that dehaze is in the detail stage
list and follows the Detail section's switch.

`GreyCardDynamicRangeStudyTests` renders the default engine at DR100,
200 and 400 as the table above reports, asserts that the shadows do not
move, that the mid-band moves by less than 0.01 and that the highlights
fall monotonically, and asserts that the GreyCard preview's bytes are
identical at all three values.

`GreyCardSceneSampleTests` (Study), reduced 1600 px opens at 1024 px,
Neutral/AsShot. `chroma` is the mean max−min channel, `shadow warmth`
the mean R−B over the darkest quarter, `highlight warmth` over the
brightest quarter, `blue luma` the mean luma of pixels with B above R
and G.

| Camera | Control | mean | chroma | shadow warmth | highlight warmth |
|---|---|---:|---:|---:|---:|
| D60 | baseline | 0.6159 | 0.2546 | −0.2153 | 0.2921 |
| D60 | dehaze +80 | 0.4811 | **0.4285** | −0.6217 | 0.3055 |
| D60 | grading shadows red 80 | 0.6139 | 0.2709 | **−0.1997** | 0.3411 |
| D60 | grading highlights blue 80 | 0.6144 | 0.2604 | −0.3991 | **0.1289** |
| D60 | black & white | 0.6190 | **0.0000** | 0.0000 | 0.0000 |
| D60 | black & white, blue +80 | 0.6601 | 0.0000 | 0.0000 | 0.0000 |
| X-T4 | baseline | 0.4042 | 0.1667 | 0.1062 | 0.0964 |
| X-T4 | dehaze +80 | 0.3146 | **0.2555** | 0.1961 | 0.1710 |
| X-T4 | grading shadows red 80 | 0.3998 | 0.2004 | **0.1741** | 0.1741 |
| X-T4 | grading highlights blue 80 | 0.4042 | 0.1394 | 0.0077 | **0.0175** |
| X-T4 | black & white | 0.4063 | **0.0000** | 0.0000 | 0.0000 |
| X-T4 | black & white, blue +80 | 0.4130 | 0.0000 | 0.0000 | 0.0000 |
| Z6 | baseline | 0.5304 | 0.2693 | 0.1950 | 0.2733 |
| Z6 | dehaze +80 | 0.4283 | **0.4007** | 0.3664 | 0.4071 |
| Z6 | grading shadows red 80 | 0.5262 | 0.2946 | **0.2294** | 0.3104 |
| Z6 | grading highlights blue 80 | 0.5335 | 0.1886 | 0.0450 | **0.1371** |
| Z6 | black & white | 0.5460 | **0.0000** | 0.0000 | 0.0000 |
| Z6 | black & white, blue +80 | 0.5567 | 0.0000 | 0.0000 | 0.0000 |

Every control moves the intended metric in the intended direction on
all three cameras: dehaze raises mean chroma by 68 % (D60), 53 %
(X-T4) and 49 % (Z6); a red shadows wheel warms the darkest quarter; a
blue highlights wheel cools the brightest quarter; black and white
zeroes the chroma. The blue band weight changes the grey on all three
(D60 +0.041, X-T4 +0.007, Z6 +0.011).

## Time and peak memory

`gc_debug_stage` stages 10–12 (diagnostic only; the app never calls
them). Release, Windows x64 desktop, one run, `FUJIFY_S32_TIMING=1`.
Peak working-set delta is sampled every 2 ms and measured after the
caller buffer is allocated, so it excludes that buffer. The dehaze is
single-threaded in the diagnostic stage; the real develop parallelises
its per-pixel reconstruction. Black and white and grading are
single-threaded here too, whereas the finish parallelises rows.

| Size | Stage | Time | Peak WS delta |
|---|---|---:|---:|
| 12 MP (4000×3000) | copy baseline | 40.2 ms | 137.3 MB |
| 12 MP | dehaze +80 | 124.4 ms | 217.1 MB |
| 12 MP | black & white | 1721.3 ms | 1.9 MB |
| 12 MP | grading | 582.3 ms | 0.1 MB |
| 24 MP (6000×4000) | copy baseline | 96.4 ms | 274.7 MB |
| 24 MP | dehaze +80 | 191.3 ms | 359.0 MB |
| 24 MP | black & white | 3406.6 ms | 0.0 MB |
| 24 MP | grading | 1310.5 ms | 0.0 MB |
| 45 MP (8192×5472) | copy baseline | 181.7 ms | 513.0 MB |
| 45 MP | dehaze +80 | 368.8 ms | 585.7 MB |
| 45 MP | black & white | 6079.2 ms | 0.1 MB |
| 45 MP | grading | 2279.9 ms | 0.0 MB |

The synthetic scene is a hazy sky-to-ground gradient with a fine
grating and deterministic noise. Dehaze is the only stage with a large
allocation (the reduced copy and its transmission map, about 80 MB over
the 12 MP buffer); the two display passes work in place. The
single-thread numbers are per-pixel costs, not the wall time of a real
preview, which splits the picture across rows.

The binding mobile constraint is unchanged: a reduced interactive open
stays at 1.0–1.5 MP. Dehaze at 1.5 MP is a few tens of milliseconds and
a few megabytes; black and white and grading scale with pixels and are
cheap there.

## Verification

The pre-merge loop (`Fast,Native,Slow`, 45 classes) passed at the end of
each step. The full gate (`-All`) ran once after the last step: 63
classes, 670 tests, 459.8 s, 0 failures (Windows x64, .NET 10, release,
2026-12-04). The timing studies are opt-in: `FUJIFY_S32_TIMING=1` for
dehaze/grading/BW and `FUJIFY_S32_GEOMETRY_TIMING=1` for the geometry
stage.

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