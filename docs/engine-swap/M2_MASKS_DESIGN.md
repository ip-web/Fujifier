# M2 — Local adjustments (masks): design note

Status: Step 1 of the masks work. Written after reading the vendored
develop pipeline, S19/S22/S26/S27/S30/S32/S33 and the vendored
local-adjustment machinery. Nothing here is implemented yet; Steps 2–4
follow this note.

## Summary of the design

A mask is a weight field `w(u, v)` in 0…1 over the developed picture,
in units of the picture's width (the vendored convention: `u` 0…1
across, `v` 0…aspect down). A local adjustment pairs a mask with a
subset of the develop controls. The mask blends the controls **before
the Fujifilm look**: F-Gamut → F-Log2 → official LUT are applied to
the already locally-adjusted scene, so the look table, Color Chrome
and the LUT strength are untouched by masks. With an empty mask list
every code path is the current one, byte-identical.

Two hosts, chosen per control group so that "a mask that is 1
everywhere equals the same adjustment applied globally" holds against
this rail's own global application:

1. **Finish-hosted controls** — exposure, contrast, highlights,
   shadows, whites, blacks, temperature/tint, saturation, vibrance,
   sharpening (output). These ride the vendored finish's built-in
   local machinery (`finish::Local`, `Baked`), which blends the same
   parameters the global look uses at `finish.rs:1097–1122`, before
   `shape_at` (`finish.rs:1156`) and the Fujifilm stage
   (`finish.rs:1162–1174`). A mask of 1 is the global parameter
   exactly, by the blend law `I + Σ wᵢ (Mᵢ − I)`.
2. **Develop-hosted controls** — texture, clarity, structure, dehaze,
   defringe, noise reduction. The FFI rail applies these in the
   develop (`preview::apply_detail_stages_for_frame`,
   `preview.rs:617–675`), not in the finish, so a masked version must
   use the **same operator** on the same input to meet the invariant.
   The local delta is blended in the scene-linear working space:
   `out = p₀ + Σᵢ wᵢ · (stage(p₀, vᵢ) − p₀)`, one stage run per mask
   value, before the geometry and the finish.

Not local (and why) is in "Which controls can be local" below.

## Where each control is applied today (verified in code)

Pipeline of the FFI preview (`native/greycard_ffi/src/preview.rs`,
crop twin `crop.rs`):

| # | Step | Where | Space |
|---|---|---|---|
| 1 | demosaic at AsShot, cached per open | `preview.rs:442–495` | mosaic → linear Rec.2020 |
| 2 | edit white balance (Temp/Tint vs AsShot), 3×3 | `preview.rs:497–521` | scene-linear working |
| 3 | ACROS R/Ye/G filter (S33) | `preview.rs:527–530` | scene-linear working |
| 4 | lens distortion/TCA/vignetting (L4) | `preview.rs:536–539` | working |
| 5 | denoise → local contrast → dehaze → defringe | `preview.rs:617–675` | working |
| 6 | geometry (turns, crop, straighten, keystone) | `preview.rs:703–722` | working |
| 7 | ROI crop, Lanczos resize to the target | `preview.rs:926–938, 1048–1053` | working |
| 8 | finish: tone, Fujifilm LUT, curves, vignette | `finish.rs:1053–1221` | working → sRGB |
| 9 | output sharpen, grain, output matrix/encode | `finish.rs:2667–2776, 1226–1255` | display-referred |

The Fujifilm stage is *inside* the finish pixel path: the tone-shaped
pixel (`shape_at`, `finish.rs:1156`) goes through F-Log2 → LUT →
strength blend (`fujifilm.rs:573–607`). The finish's locals loop adds
each mask's weight to exposure/tone/mixer/color/tint parameters
*before* that stage. Point/colour curves of a mask would act after
the LUT; we do not use those (Fujify has no local curve control in
this step).

## Which controls can be local

| Control | Local? | Host / mechanism | Mask=1 vs global |
|---|---|---|---|
| Exposure (stops) | yes | finish locals, `Light.exposure` | bit-identical (same gain, same place) |
| Contrast (slope 1 ± 0.2) | yes | finish locals, `Tone.contrast` excess | bit-identical |
| Highlights / Shadows / Whites / Blacks | yes | finish locals, `Tone.*` | bit-identical |
| Temperature / Tint | yes | finish locals, `LocalWhite` → `WhiteShift` matrix at the finish input | exact with no detail stage acting; with detail stages on, the application point differs (global WB runs before them, local WB after) — stated tolerance, see invariants |
| Saturation / Vibrance | yes | finish locals, `Color` in the Oklab pass | bit-identical |
| Texture / Clarity / Structure | yes | develop-side delta blend (`local_contrast` with the mask's options) | exact at w=1 by construction; f32 lerp is within 1 ulp |
| Dehaze | yes | develop-side delta blend (`dehaze`) | as above; note the dehaze model is a whole-picture fit (see halo) |
| Defringe | yes | develop-side delta blend (`defringe`) | as above |
| Noise reduction | yes (cost caveat) | develop-side delta blend (`denoise`), one run per mask strength | as above; the profiled denoiser is the most expensive stage — 8 NR masks rerun it 8 times (measured in Step 3) |
| Sharpening (output) | yes | finish local output-sharpen **share** = amount, picture's radius/threshold unless the mask names its own | exact: with the picture's sharpen off, a share `A/50` sharpens at exactly the global amount `A/50` (`output_sharpen.rs:136–160`) |
| Black & white | **no** | vendored finish is explicit: "The black and white is the picture's, not a local's" (`finish.rs:1127–1129`) | half a mono picture is not a look; Fujify's conversion is global |
| Tone curve, HSL mixer, colour grading, point colour | **no** in M2 | the vendored look supports local point curves/mixer, but Fujify's local control set is the slider list above; adding them later is a schema addition | — |
| Vignette, grain | **no** | frame effects after the look; grain has a vendored local share but it is not in Fujify's local set | — |
| Lens correction, CA correction, hot pixels, highlight reconstruction, capture sharpen, demosaic | **no** | frame-global develop facts; masks cannot scope a global measurement without changing it | — |
| White-balance fine shift, Dynamic Range | **no** | already unmapped globally (S32/S33) | — |

Local noise reduction is allowed but is the one control whose cost
scales dangerously (one denoise pass per distinct mask strength). The
design keeps it in the ABI; the Step 3 measurement reports its share
of the time and the report recommends whether the view can enable it
interactively.

## Where the mask blends, in which colour space

- **Finish locals**: at the top of `finish_pixel_display`
  (`finish.rs:1053`), on the developed picture in the linear Rec.2020
  working space, after the develop's detail stages and geometry and
  *before* the tone shaping and the Fujifilm stage. Exposure is a
  gain, tone are parameter additions, mixer/colour are an Oklab pass
  on the exposed scene, white balance is a working-space matrix;
  output-sharpen shares act display-referred after the look and the
  curves, which is where the global sharpen already acts.
- **Develop locals**: in the scene-linear working space, where each
  global stage runs today, immediately after the global stage of the
  same kind: denoise → local contrast → dehaze → defringe, each a
  delta blend over the picture produced by the stages before it.
- **The look**: F-Gamut → F-Log2 → LUT see the locally adjusted
  scene exactly as they see a globally adjusted one; no LUT input or
  strength changes. With no masks, no branch is taken and every
  stage's input is the current one.

## Mask types

All positions are in units of the developed picture's width (`u` in
0…1, `v` in 0…aspect), so a mask survives resolution changes and
crops. Angles are degrees, clockwise on screen. Feathers are Hermite
`smoothstep` ramps (the vendored `mask::smoothstep`).

| Kind | Parameters | Value |
|---|---|---|
| `linear` | `from`, `to` | 1 on the `from` side of the line through `from` perpendicular to `from`→`to`, 0 beyond the like line through `to`, eased over the whole band (`1 − smoothstep(0,1,d)`) |
| `radial` | `center`, `radius` (two axes), `angle`, `feather` 0…1 | 1 inside the ellipse, fading over the outer `feather` fraction of the radii to 0 at the edge; `feather=0` is a hard edge |
| `brush` | strokes (points, radius, feather, flow, op) | painted bitmap; a stroke is a disc of `radius` (width units) with a `feather` fade and `flow`, stamped along the path at radius/6 spacing; `op` add/subtract/erase accumulates the paint; stored as an 8-bit bitmap (below) |
| `luminance` | `low`, `high`, `low_feather`, `high_feather` (Oklab L 0…1) | window over the sample's lightness; a low at 0 / high at 1 is open-ended |
| `colour` | `hue` (deg), `width`, `hue_feather`, `chroma`, `chroma_feather` (Oklab LCh) | window over the sample's hue within `width/2`, times a chroma floor ramp; a true grey is in no colour window |

The **sample** for range masks is the developed picture before the
Detail section, brought to the global exposure: pixel → Oklab; `a,b`
from the 5×5 mean about the pixel (the vendored `Sample` and
`local_ab_at`, `finish.rs:1578`, `MEAN_RADIUS=2`). In the FFI the
sample picture is the develop's picture before `apply_detail_stages`
(one extra picture is not kept — see memory); a range mask therefore
reads the post-detail picture when detail stages act, documented as
the same order approximation S19 already carries. A range mask never
moves under its own adjustment.

## How masks combine

Each mask is an ordered list of components; each component is a shape,
a mode and an optional invert; the mask has an optional global invert.
The join is the vendored one (`mask.rs:1306–1341`), right-to-left
composition in list order:

```text
acc = 0
for each enabled component, in order:
    s = shape value (brush from its raster; range from the sample)
    s = 1 − s if the component is inverted
    acc = acc + s − acc·s      (add)
    acc = acc · (1 − s)        (subtract)
    acc = acc · s              (intersect)
acc = 1 − acc if the mask is inverted
weight = acc · opacity
```

An empty mask (no live components) is weight 0 everywhere, not 1: an
empty mask is no place rather than every place. A brush whose mode is
add and which is not inverted paints on the accumulated mask with its
cut taken away, as the vendored `paints_on_mask` does
(`mask.rs:812–820`); other brushes join their paint by their mode.
Several masks **add their effects** at a pixel in mask-list order —
the same law as the finish's parameter blend (`I + Σ wᵢ(Mᵢ − I)`), so
mask order does not change the result of two masks of the same
control group; for develop-side detail the blend is additive per
mask value, so it is order-independent too. This order definition is
part of the design and is tested.

## Feathering

Feathering lives in the shape (linear ramp eased over the band;
radial over the outer fraction of its radii; brush over the outer
fraction of its radius; range windows over their feather widths),
never in a post-blur of a composed plane. Feathers are evaluated
analytically per pixel (analytic shapes) or sampled bilinearly from
the brush bitmap, so a feather is resolution-independent and the same
on a crop, the preview and the export. `refine` (guided-filter edge
snapping) is not part of M2.

## Serialized mask description for the ABI

The ABI takes one UTF-8 JSON document, never a pointer-heavy struct
(the same style as `gc_edit_set_json`), with a version at the root:

```json
{
  "version": 1,
  "masks": [
    {
      "id": 1,
      "name": "Sky",
      "enabled": true,
      "opacity": 1.0,
      "mask": {
        "invert": false,
        "components": [
          { "shape": { "kind": "linear", "from": [0.0, 0.1], "to": [1.0, 0.1] },
            "mode": "add", "invert": false },
          { "shape": { "kind": "linear", "from": [0.0, 0.35], "to": [1.0, 0.35] },
            "mode": "subtract", "invert": true }
        ]
      },
      "look": {
        "exposure": 0.35, "contrast": 1.0, "highlights": 0.0,
        "shadows": 0.0, "whites": 0.0, "blacks": 0.0,
        "temperature": null, "tint": 0.0,
        "saturation": 0.0, "vibrance": 0.15,
        "texture": 0.0, "clarity": 0.0, "structure": 0.0,
        "dehaze": 0.0, "defringe": 0.0, "noise": 0.0,
        "sharpen": 0.0, "sharpen_radius": null, "sharpen_threshold": null
      }
    }
  ]
}
```

Rules:

- `version` is `1` for this schema. The ABI rejects any other value
  with `GC_ERR_INVALID_ARGUMENT` and a message naming the version; it
  never guesses. Unknown shape kinds, non-finite numbers, a radius
  ≤ 0 and a `mode` other than add/subtract/intersect are rejected the
  same way. Unknown *fields* are ignored (forward tolerance).
- `look` values are **GreyCard units**, the same the global mapper
  already writes: exposure in stops; contrast a slope (1 is none,
  `1 ± 0.2` the slider ends); highlights/shadows/whites in stops
  (mapper spans 1.5/1.5/1.0); blacks a fraction (±0.3); temperature a
  Kelvin light or `null` for the global's, tint a Duv; saturation,
  vibrance, texture, clarity, structure, dehaze, defringe and noise
  in −1…1 (noise as `strength = 0.1 + 2.9·N/100`); sharpen an output
  share −1…2 (Fujify's 0…100 maps to 0…2, i.e. the global `A/50`
  amount). The C# typed model does the Fujify-slider conversion, as
  `GreyCardEditMapper` does for the global fields.
- Serialization of a brush stroke: `{ "op": "add|subtract|erase",
  "points": [[u,v],…], "radius": 0.03, "feather": 0.5, "flow": 1.0 }`.
- Coordinates are frame-relative and invariant under resolution and
  crop, as above. A quarter turn, flip, crop or straighten carries
  the mask through the edit's geometry: the render maps each output
  pixel back to the developed frame (`geometry.to_source`) and reads
  the mask there — the same mapping the vendored export uses
  (`export.rs:1211–1223`), so masks stay on scene content.

## Mask resolution and storage

- **Analytic shapes** (linear, radial, luminance, colour) are
  evaluated per pixel; nothing is held per mask. This is the
  vendored engine's own approach (`Local::weight_sampled`,
  `finish.rs:2639–2645`), zero bytes.
- **Brush masks** are a single-channel bitmap at a **fixed 2048
  texels wide** (height = aspect), **1 byte per texel (u8, 0…255)**,
  sampled **bilinearly, clamped to the edge**. The same raster reads
  at any output size: 1:3.05 at 26 MP, 1:4.64 at 61 MP. This is
  exactly the vendored `brush::Raster` (`RASTER_WIDTH = 2048`,
  `brush.rs:23`; `Raster::at` bilinear on `u8/255`, `brush.rs:447–470`),
  which the FFI feeds from its own stroke rasterizer via
  `Raster::from_data`. Storage: 2048×1365 = 2.67 MiB at 3:2; a live
  `Raster` (paint+base+cover planes) is 8.0 MiB, plus 5.3 MiB more if
  a subtract stroke lands (the cut planes). Eight brushes are ≤ 107
  MiB worst case; typical one-plane rasters 21 MiB.
- A composed mask is **never** materialized as a per-mask f32 plane:
  one f32 plane is 99.0 MiB at 26 MP and 229.7 MiB at 61 MP (the
  measured prepared mosaic is 103,833,600 B at 26 MP, the same
  4 B/px — S30), and eight would add 1.79 GiB at 61 MP, which does
  not fit the 3 GiB mobile cap on top of the measured 2.71 GiB. The
  weights are computed on the fly where they are read (finish locals
  loop, develop delta blending).

The rasterization interface (Step 2) makes the rectangle and scale
explicit so a crop develop and an export ask for just what they need:

```rust
/// A rectangle of the developed frame, in width units: origin and
/// size, and the pixel density to evaluate at.
pub struct MaskRegion { pub x: f32, pub y: f32, pub width: f32, pub height: f32,
                        pub pixels: (usize, usize) }

/// The weight field of one mask over `region`, row-major f32.
pub trait MaskRaster { fn weights(&self, region: MaskRegion, sample: SampleSource<'_>) -> MaskPlane; }
```

`MaskPlane { width, height, data: Vec<f32> }` is a diagnostic and
crop-path type (it is used on a padded crop's *interior* margin, never
held for a full 61 MP frame in the interactive path). Brush rasters
are built once per mask at frame aspect (2048 wide) and cached beside
the mask set; a crop evaluates the composed weight through the same
mask at frame coordinates, so "crop mask = region of full-frame mask"
holds analytically and is tested.

## Hard invariants (all tested in Step 3)

1. **No masks = byte-identical.** An empty mask list takes every
   current branch: `locals` stays `&[]` (`preview.rs:803`), the
   develop detail path is unchanged, the export keeps calling
   `export::render_finish_first`. The six default-engine hashes and
   the GreyCard parity tests are re-run at the end of every step.
2. **A mask of 1 everywhere = the same adjustment applied globally.**
   Finish-hosted controls are bit-identical to the global (same
   parameter, same place). Develop-hosted controls are exact at w=1
   by construction (`p₀ + 1·(s − p₀)` is `s` to 1 ulp); the test
   tolerance is 1 ulp in linear f32 / ≤ 1 code at 8 bits. Temperature/
   tint is exact with no detail stage acting and differs by the
   application point relative to detail stages otherwise; the test
   states that condition. One vendored limit is stated rather than
   patched: the finish builds its highlight span and whites pivot from
   the **global** contrast before the locals loop
   (`finish.rs:1142–1152`), so a mask of 1 with a local contrast ≠ 1
   **and** highlights or whites ≠ 0 follows a slightly different ramp
   span than the global pair. A local contrast alone, or tone
   shifts alone, are exact; the exception is documented and tested.
3. **A mask of 0 everywhere = the unmasked result**, bit-identical.
4. **Order**: several masks add their parameter contributions
   (`I + Σ wᵢ(Mᵢ − I)`); develop-side deltas add per mask value. Two
   masks swapped give the same picture to the bit for finish-hosted
   controls (sum order is floating-point order, so the test compares
   against a sorted-term sum, as the vendored output-sharpen plan
   already sorts its terms).
5. **Crop develop (S27)** honours masks: weights are evaluated in
   frame coordinates on the padded crop, the develop-side detail
   delta runs on the padded crop with the full frame's radii, and the
   interior is returned. The seam test is the S27 comparison plus a
   mask with an edge inside the ROI: ΔE00 mean under 0.5, as S27.
6. **Export (S26)** honours masks: the finish-first rail receives the
   locals (`finish::finish_encoded` with `locals` and a frame-relative
   `position`, then decode → `render_from_linear`, both public); the
   develop-side locals are already in the working picture handed to
   the finish. Masks are evaluated frame-relative across the
   256-row output-sharpen bands and the Lanczos resize.

## Halo and seam requirements per stage

Reach beyond a pixel, from `crop_margin` (`crop.rs:43–58`) and the
stage code: demosaic 32 px (`crop.rs:29`); denoise search 7 + patch
(2 in the auto path; the 15 px margin is conservative, `crop.rs:33`);
local contrast texture/clarity/structure the **full frame's** radii
(e.g. 3/156/520 px on a 6240 edge, `local_contrast.rs:64–73`);
defringe `ceil(σ)+2`, actual window `ceil(2σ)+1` (1 px short at the
default σ=2, `defringe.rs:292`); allowance +4, cap 1024
(`crop.rs:37,56`).

A **local detail** control needs the same halo as its global stage:
the staged picture must be correct out to the stage's radius past the
mask edge. `develop_crop` widens the S27 margin by the acting masks'
looks — the local-contrast texture/clarity/structure radii, the
denoiser's 15 px reach and the defringe's `ceil(σ)+2` — before the
cell alignment and the 1024 px cap, and the crop path runs the detail
stages on the padded crop with the mask delta inside it. A detail
cache hit or an existing full develop must not skip the crop while a
develop mask acts, so `crop_path_wanted` returns true for a
develop-side mask before either cache check. Two hazards are stated,
not hidden:

- **Dehaze** fits its transmission model on the whole picture reduced
  under 1536 px (`dehaze.rs:41`); a crop's fit is its own. A masked
  dehaze on a crop therefore carries the same crop-fit difference
  S27 already documents for the global control; the seam test
  includes it.
- **Range masks on a crop** read the sample from the crop's own
  pixels. A luminance/colour window's sample is pixel-local (plus
  the 5×5 mean), so this is exact inside the interior, which the
  seam test checks. The *dehaze* model and the *denoise* noise model
  are the two whole-picture measurements; both stay whole-picture on
  the full path, and the crop path's difference is the S27 residual.

The export runs the finish at the picture's own size (no resize
before the look), the S26 order; masks therefore see the same
picture in the export as in a full-resolution preview, and the
downsize happens after, as S26 specifies. The output-sharpen share
is applied band-wise; the mask position is frame-relative, not
band-relative. A mask position is in the **pre-geometry developed
frame's** width units: the export maps each finish pixel through the
edit's geometry (`geometry.frame` and `to_source` at the develop's
own size, as the vendored export does), and the preview maps a picked
pixel back through the ROI crop and then the same geometry.

## S22 detail cache

The cache key today covers white balance, noise, detail and lens
(`preview.rs:413–425`). Masks enter two ways: finish-hosted locals
change no develop parameter (the cached detail result stays valid;
the finish applies the locals), but a **develop-side local** changes
the developed picture. Design: the cache is bypassed when the mask
set has a develop-side component (texture/clarity/structure/dehaze/
defringe/noise), and the cache key gains a mask-set hash so a cached
result can never serve a different mask set. The simplest correct
rule — cache only when no develop-side mask acts — is adopted; the
alternative (mask content in the key) buys little because a mask
edit is a drag.

## Memory budget per mask type

Frame sizes: 26 MP X-T4 6240×4160 = 25,958,400 px; 61 MP ILCE-7RM4
9504×6336 = 60,217,344 px. One f32 plane is 4 B/px; the working
picture is 12 B/px (S27/S30). All bytes below are **additive** to the
measured S30 peaks (1220 MB at 26 MP, 2704 MB at 61 MP), which
contain no mask cost today.

| Item | 26 MP | 61 MP | Note |
|---|---:|---:|---|
| 1 f32 weight plane | 99.0 MiB | 229.7 MiB | not used for masks |
| 4 / 8 f32 planes | 396 / 792 MiB | 919 / 1,838 MiB | rejected: 8 planes alone put 61 MP over 3 GiB |
| analytic masks, on the fly | 0 | 0 | adopted for linear/radial/range |
| brush u8 2048-wide bitmap | 1.55–2.67 MiB | 3.6–2.67 MiB | fixed 2048 wide; 2.67 at 3:2 |
| live raster planes (paint+base+cover) | 8.0 MiB | 8.0 MiB | +5.3 if a subtract lands |
| 8 brushes, worst case | ≤ 107 MiB | ≤ 107 MiB | typical one-plane 21 MiB |
| finish `local_ab` reference (8 B/px) | 198 MiB | 459 MiB | only when a mixer local acts |
| finish `local_ab` transient (24 B/px) | 594 MiB | 1,378 MiB | only when a colour-window mask exists |
| one develop-side staged picture (12 B/px, transient) | 297 MiB | 690 MiB | one at a time, per mask, reused buffer |
| S27 prepared mosaic (existing) | 99 MiB | — | unchanged |

Verdict: analytic masks + 2048-wide u8 brushes add **≈ 82 MiB** at
61 MP (2.72 GiB total, 286 MiB under a 3 GiB cap). A colour-range
mask adds its mean plane (+459 MiB held at 61 MP) and a 1.35 GiB
transient inside `local_ab_at`; that is the one configuration over
the cap, and the report lists it as a limitation with the mitigation
(reuse the reference plane when the pictures coincide — the code
already does, `finish.rs:2591–2593` — or a reduced mean plane).
Develop-side locals stage **one** picture at a time, never one per
mask.

## ABI and patches (Steps 3–4)

- New exports: `gc_masks_set_json(engine, json, json_len, error,
  error_len)` and `gc_masks_clear(engine)`, in the style of
  `gc_edit_set_json` (`lib.rs:502`). `GC_ABI_VERSION` 7 → **8** after
  the viewport plan took ABI 7; the engine holds the parsed mask set
  beside the edit. The default engine ignores masks entirely.
- Prefer **no vendored patch** for the blend point: `Local::of`,
  `finish::finish_encoded` and `export::render_from_linear` are
  public, and `Raster::from_data` lets the FFI inject its own brush
  bitmap. If the integration shows a needed seam that is private, a
  patch `0019` adds it; then the fingerprint, snapshot and rebase
  script are refreshed per S29 and `PATCH_REBASE.md`.
- ABI version checks: the C# wrapper compares `AbiVersion` (8) and
  refuses older; invalid mask JSON returns `GC_ERR_INVALID_ARGUMENT`
  with a message; the round trip and invalid-input tests are Step 4.

## Limitations

- **The GPU viewport does not render masks.** The viewport (ABI 7 at
  the plan, ABI 8 with masks) draws the global look; a masked preview
  today is the CPU finish. Rendering masks in the viewport needs the
  mask weights in the shader (the vendored `greycard-viewport` already
  carries a mask loop for its own panel, `MAX_LOCALS`), a brush-texel
  upload and a local-adjustment uniform block; that is a separate step.
- **Local detail changes the develop**, so a full-resolution masked
  detail edit re-runs its stages; the S22 cache is off while such a
  mask acts.
- **Range masks read the post-detail picture** when detail stages
  act (no second full picture is kept); stated approximation.
- **Local white balance** acts at the finish input, not before the
  detail stages as the global WB does; exact without detail stages.
- **Dehaze and denoise stay whole-picture measurements**; a crop's
  own fit is the S27 residual, and a masked dehaze/denoise on a crop
  inherits it.
- **No retouch, AI subject/sky masks, depth masks** in M2; the
  serialized schema names only the five shapes.

## Risks

- The finish locals path changes the preview's per-pixel work when
  masks act; the no-mask path must stay untouched (branch on an
  empty mask set, not on "weight 0").
- `local_ab_at`'s transient (1.35 GiB at 61 MP) is the real peak risk,
  not the mask planes.
- Local noise reduction multiplies the most expensive stage by the
  number of distinct mask strengths; the Step 3 measurement decides
  whether the view may enable it interactively.
- Brush rasterization is ours (stroke accumulation) while sampling is
  the vendored `Raster`; the conversion must be pinned by a test that
  compares our bitmap against the vendored stroke painter for the
  same strokes.
- The export rail's locals must be composed with the public
  `finish_encoded` + `render_from_linear`; if a vendored signature
  changes at rebase, patch 0019 is the fallback.

## Step plan

1. (this note) design, committed.
2. Mask model and rasterization in `native/greycard_ffi/src/mask/`:
   shared types and the raster interface first, then linear/radial,
   brush, range windows, combination/invert, each with unit tests
   (analytic values, feather profiles, crop = region of full frame,
   determinism), cross-checked against the vendored `mask.rs`.
3. Develop integration: finish locals for the finish-hosted controls,
   develop delta blending for detail locals; invariant tests (empty,
   all-1, all-0, order), S27 crop seam with a mask, S26 export;
   timing and memory at 1/4/8 masks × 26/61 MP, all detail on.
4. ABI 8 + C# wrapper, typed model and tests; wired to the GreyCard
   engine only.
5. `M2_MASKS.md` report and the TESTING.md table update.