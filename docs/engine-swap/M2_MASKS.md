# M2 — Local adjustments (masks)

Masks are now local adjustments that apply a subset of the develop
controls to part of the picture. The weight field blends **before the
Fujifilm look**: the official LUT, F-Log2, Color Chrome and the LUT
strength never see a mask, and with no masks the output is
byte-identical to master (six default-engine hashes unchanged at the
end of every step). The GPU viewport does not draw masks yet; the
preview and the export honour them on the CPU rail.

Branch `feature/masks`, four commits on master `393d1e2`:
design `f14b925`, model `e0460c9`, integration `e7b5167`, ABI and
wrapper `c507849`.

## Numbers

| Item | Value |
|---|---|
| Vendored patch | `0019-brush-planes.patch` (Rust: `Raster::from_planes`, public `finish::decode`) |
| ABI | 7 → **8** (`gc_masks_set_json`, `gc_masks_clear`; the viewport plan keeps ABI 7's exports) |
| Default-engine hashes | all six unchanged (S14 values) |
| Fast+Native loop | 37 classes (Steps 1–3), 38 (Step 4), 0 failures, 67–85 s per run (Windows x64) |
| Rust tests | 63 unit (1 ignored measurement) + 18 patch regression, 0 failures |
| C# mask tests | 6, all pass (`GreyCardMaskTests`, Category Fast) |

The parallel viewport task landed first (patches 0017 and 0018, ABI 7),
so this branch merged master and renumbered its patch to 0019 and the
ABI to 8. The masks are additive to the viewport: both sets of exports
remain, and the GPU viewport still does not draw masks.

## Which controls are local

| Control | Local | Where it blends |
|---|---|---|
| Exposure (stops) | yes | finish locals, before the Fujifilm stage |
| Contrast (slope 1 ± 0.2) | yes | finish locals |
| Highlights, Shadows, Whites, Blacks | yes | finish locals |
| Temperature / Tint | yes | finish locals via a local white-balance matrix |
| Saturation / Vibrance | yes | finish locals, Oklab pass |
| Texture, Clarity, Structure | yes | develop delta blend, scene-linear working space |
| Dehaze | yes | develop delta blend |
| Defringe | yes | develop delta blend (both hue windows at the mask's amount) |
| Noise reduction | yes (cost caveat) | develop delta blend; one denoise run per mask strength |
| Sharpening (output) | yes | finish output-sharpen share = the global `A/50` amount |
| Black & white | **no** | the vendored finish is explicit: a mask carries a look, a picture is mono or it is not |
| Vignette, grain, lens, CA, hot pixels, highlight reconstruction, demosaic, capture sharpen | **no** | frame-global or after-the-look work; no local field exists |
| White-balance fine shift, Dynamic Range | **no** | already unmapped globally (S32/S33) |

The finish-hosted controls ride the vendored local-adjustment
machinery (`Local::of`, `Baked`, the `finish_pixel_display` locals
loop), which adds the same parameters the global look adds at the same
place; the develop-hosted ones are a delta blend
`p₀ + Σ wᵢ·(stage(p₀, vᵢ) − p₀)` using the rail's own stage functions.

## Mask model

- Five kinds: linear gradient, radial gradient, brush, luminance
  window, colour window, in units of the developed picture's width
  (frame-relative across resolution and crops). Hermite feathering
  in the shape, never a post-blur.
- Combination: add / subtract / intersect, per-component invert, a
  whole-mask invert; a painting brush keeps its paint and cut planes.
  Several masks add their parameter contributions at a pixel, the
  same law the finish uses, so mask order does not change the result;
  a develop-side delta likewise adds per mask value.
- Brush storage: a single-channel u8 bitmap **2048 texels wide**,
  bilinearly sampled and clamped (the vendored `Raster` scale), 1 byte
  per texel; the FFI paints it from strokes with the vendored
  painter's coverage/flow/carry rules. Analytic shapes cost no
  storage.
- Serialized ABI document, version 1, GreyCard units in the look
  (the C# typed model does the slider conversion): the schema is in
  `M2_MASKS_DESIGN.md`. Rust is the authority; the C# model emits the
  same field names and rejects version ≠ 1 first.

## Invariants (all tested)

| Invariant | Result |
|---|---|
| Empty mask list = master | byte-identical path (locals `&[]`, export keeps `render_finish_first`); six hashes unchanged |
| Mask 0 = unmasked | bit-identical (finish and develop) |
| Mask 1 = the global adjustment | finish-hosted: max 2.9e-6 in sRGB f32 (0.0007 of one 8-bit code); develop-hosted: ≤ 1e-6 in linear f32; tested tolerance 1e-4 |
| Order / additivity | two masks of a parameter equal one at the sum; deltas add per mask value |
| Crop = region of the full develop | develop weights equal at equal frame coordinates; a padded crop with the mask radii matches the full develop inside (max < 2e-2, mask shown to move the picture) |
| Export honours masks | the finish-first rail runs `finish_encoded` with locals and the shared `render_from_linear`; frame-relative positions |
| Determinism | identical inputs give identical bitmaps and weights |

One vendored limit is stated, not patched: the finish builds its
highlight span and whites pivot from the **global** contrast before
the locals loop (`finish.rs:1142–1152`), so mask 1 with a local
contrast ≠ 1 **and** highlights/whites ≠ 0 follows a slightly
different ramp span than the global pair. Local contrast alone, or
tone shifts alone, are exact.

## Development-side crop and cache

`develop_crop` widens the S27 margin by the acting masks' reaches (the
local-contrast radii, the denoiser's 15 px, the defringe's
`ceil(σ)+2`, +4, capped 1024, cell-aligned), applies the global
stages and the mask deltas on the padded crop with the full frame's
radii, and returns the interior. `crop_path_wanted` returns true for a
develop-side mask before either cache check, so a cache hit cannot
develop whole and re-run masked stages full-frame per ROI. The S22
detail cache is bypassed (never read or written) when a develop mask
acts; its key has no mask term.

## Time and peak memory

`mask_time_and_memory_at_26_and_61_megapixels`, Rust, `#[ignore]`,
gated by `FUJIFY_M2_MEASURE=1`, one run per cell, `--test-threads=1`.
Release, Windows x64 desktop. Synthetic 12 B/px picture at the stated
size; masks are analytic radials each carrying **all** develop
controls (exposure 0.2, texture 0.3, clarity 0.2, structure 0.1,
dehaze 0.2, defringe 0.3, noise 0.2), edit otherwise at defaults.
“Develop” is `apply_detail_stages_for_frame` (global stages at zero,
so the time is the masks themselves); “finish” is `finish_working`
with the finish locals. Peak working set is sampled every 2 ms,
baseline taken after the picture and the rasters, so the delta is the
tick’s own allocation.

| Size | Masks | Develop | Finish | Peak Δ |
|---|---:|---:|---:|---:|
| 26 MP (6240×4160) | 0 | 48 ms | 874 ms | 893 MB |
| 26 MP | 1 | 1283 ms | 927 ms | 1414 MB |
| 26 MP | 4 | 4610 ms | 1169 ms | 1411 MB |
| 26 MP | 8 | 9213 ms | 1399 ms | 1411 MB |
| 61 MP (9504×6336) | 0 | 114 ms | 2212 ms | 2066 MB |
| 61 MP | 1 | 3073 ms | 2436 ms | 3276 MB |
| 61 MP | 4 | 11018 ms | 3275 ms | 3274 MB |
| 61 MP | 8 | 22296 ms | 3661 ms | 3283 MB |

Read: peak memory is **flat in the mask count** (the staging and
finish buffers are reused), adding ≈ 520 MB at 26 MP and ≈ 1.2 GB at
61 MP over the zero-mask tick — the two 12 B/px staging pictures.
Develop time grows linearly, ≈ 1.2 s per mask at 26 MP and ≈ 2.9 s at
61 MP, because every mask re-runs the full develop stage set; finish
locals add ≈ 50–200 ms per mask. Eight masks with local noise
reduction at 61 MP is 22.3 s + 3.7 s: an export-size workload, not an
interactive one. A colour-window mask additionally builds the 5×5
Oklab mean (8 B/px) and the vendored `local_ab_at` transient
(24 B/px): ≈ +459 MiB held and a ≈ 1.35 GiB transient at 61 MP, over a
3 GiB cap — colour-range masks are not recommended at 61 MP
interactively.

## Subagent usage and what changed after review

| Step | Implementation agents | Review agents | Changes after review |
|---|---|---|---|
| 1 design | 0 | 3 read-only (control map, halo/seam, memory) | findings checked against the code; note written by the lead |
| 2 model | 4 launched (linear+radial, brush, range, combination) | 3 (math, crop, no-mask) | two agents hit output limits and one was stopped; the lead wrote brush, range and combination; reviews fixed the brush's frozen-base compounding, rounded coverage, contrast default 1.0, finite validation, and added a painter parity test |
| 3 integration | 0 (core kept by the lead) | 3 (math, crop, no-mask) | base lift threaded into the range sample; crop margin widened by mask reach; crop path forced for develop masks; export position through the pre-geometry source size; brushes painted once per view; cache bypass on hash failure; early space check; contrast/span exception documented |
| 4 ABI + C# | 1 (typed model, wrapper, tests) | 2 (schema, wiring) | wrapper sends first and throws when unavailable; unused C# mirror dropped; a divergent `colour` alias dropped; raster cache cleared on set/clear; invalid tests extended to 17 masks and a zero radius |

## Limitations

- **The viewport does not render masks.** The GPU shader needs the
  vendored locals loop: a per-local uniform block (shape parameters,
  weight, opacity), brush rasters as an R8 2D texture array, the same
  analytic shape evaluation in WGSL, the local parameter blend before
  the Fujifilm stage, and an ABI handshake. That is a capability of its
  own. The viewport series landed first (0017/0018, ABI 7), so this
  branch is patch 0019 and ABI 8.
- No masks UI, no AI subject/sky/depth masks, no retouch; five shapes
  only.
- Range masks read the post-detail picture when detail stages act (no
  second full-size picture is kept). The develop-side delta samples
  the post-global picture at the edit’s exposure plus the engine’s
  base lift, which is the finish’s own sample gain.
- Local white balance acts at the finish input; the global white
  balance acts before the detail stages. Exact without detail stages;
  the application-point difference is stated.
- Dehaze and denoise remain whole-picture measurements; a crop’s own
  fit is the S27 residual, inherited by a masked dehaze/denoise.
- Geometry + masks map positions through `geometry.frame`/`to_source`
  as the vendored export does, which assumes the fitted picture’s
  pixels are the frame’s. Verified on the X-T4 with straighten 2° and
  keystone 10/4: the masked whole develop (fitted 5883×3922) and the
  ROI at the centre and at a corner are byte-identical in the shared
  region (ΔE00 mean/p95 0.000, versus 27.4 mean against the unmasked
  develop, so the mask acts), and the masked PNG export succeeds.
- Masks are engine-level and persist across images until cleared; a
  new engine starts with none. The C# wrapper throws when the native
  engine is unavailable rather than storing a set no one will send.
- The `_masks` mirror was removed: the native engine is the state, and
  `GreyCardRenderEngine` has no mask getter in M2.

## Risks

- Eight local-noise masks at 61 MP re-run the profiled denoiser eight
  times (22 s); the view should not enable local detail/NR at full
  resolution in this step.
- A colour-window mask’s mean plane and the `local_ab_at` transient can
  push a 61 MP host over 3 GiB; mitigations are the existing reference
  reuse and a reduced mean plane (not implemented).
- The finish builds its span/pivot from the global contrast, so the
  contrast+highlights combination above is the one stated exception to
  “mask 1 = global”.
- ABI 8 follows the viewport plan (ABI 7) so the two additions do not
  share a version; the mask exports and the viewport exports coexist.
- Masks are CPU-only in M2. The V3 GPU viewport host now exists; it
  falls back to the CPU preview (whole view and zoomed region) whenever
  the engine's mask list is non-empty, with the status naming the
  masks, and returns to the host once the masks are cleared.

## Recommended next step

Land the GPU viewport’s mask pass now that the viewport series has
merged, reusing the vendored
`greycard-viewport` locals loop; add a real-RAW `Slow` parity test
(masked Neutral, a mask inside an S27 crop, and an export) to the
pre-merge gate; and, if interactive local detail on a full 61 MP frame
becomes a target, add a banded/tiled develop-side mask path.

## Verification

The pre-merge loop (`Fast,Native`) passed at the end of Steps 1–4: 37,
37, 37 and 38 classes, 0 failures, 67–79 s. The full gate (`-All`, run
twice) is left to the merge owner; its run counts are not claimed
here. Timing and memory studies are opt-in (`FUJIFY_M2_MEASURE=1`).
The default-engine hashes reproduced in every run are the S14 values:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```