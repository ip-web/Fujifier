# GreyCard patch series

Source copy: `D:/Users/isisk/Documents/Dev/greycard-mobile-spike` (the
mobile spike's copy, itself taken from `D:/Users/isisk/Documents/Dev/greycard-master`).
The source was not a git repository, so no upstream commit hash exists; the
vendored tree is the copy's current state with these patches already applied.

- `0001-blake3-pure.patch` — `greycard-edit` takes `blake3` with the `pure`
  feature so a Windows `cargo check --target aarch64-apple-ios` does not ask
  xcrun for an SDK. Derived from `native/greycard_ffi_spike/GREYCARD-CHANGES.diff`.
- `0002-gpu-limits.patch` — `greycard-gpu::device_on` clamps the four
  adapter-sensitive limits (uniform binding, storage binding, buffer size,
  storage buffers per stage) while keeping `Limits::default()` for the rest.
  Derived from the same spike diff and validated on an Android Vulkan
  adapter (SwiftShader) at 2.5e-6 max diff against the CPU reference.
- `0003-ffi-profile-override.patch` — diagnostic only (S20). Plumbs an
  optional `DevelopSettings.profile` through `preview::develop_working` and
  the reduced open, and adds `gc_debug_profile_set`, `gc_debug_profile_clear`
  and `gc_debug_camera_profile_json`. The vendored crates need no change;
  this patch is to `native/greycard_ffi` itself and the app never calls the
  exports.
- `0004-export-finish-first.patch` — S26. Adds `export::render_finish_first`
  and `export::render_from_linear` to `greycard-render` so an export can
  finish at full size (through `finish_in_bands`, 256-row output-sharpen
  bands), decode back to linear light, resize with the Lanczos filter,
  sharpen only a downsize, then take the output space's primaries and
  curve and quantize. GreyCard's own `export::render` resizes before the
  finish; this is the order Fujify's export uses. The diff is against
  `greycard-master`; `export.rs` was otherwise unchanged by 0001–0003.
- `0005-local-contrast-at-frame-size.patch` — S27. Adds
  `local_contrast::local_contrast_reaching`, which takes the whole
  frame's size for the radii, the structure radius and the coarse grid
  steps while processing a region of it. A mosaic-crop develop applies
  the detail stages to its crop with the full frame's radii, so the
  interior matches the full develop. The diff is against
  `greycard-master`; the existing `local_contrast` callers are
  unchanged.
- `0006-vendored-test-scope.patch` — S29. The vendored tree intentionally
  excludes the fuzz workspace, the UI/Slint crates and the library
  crate; `greycard-core/tests/layering.rs` now reads
  `fuzz/Cargo.toml` only when it exists and gates the architecture and
  window checks when `crates/greycard-ui` is absent, so `cargo test`
  runs on the five embedded crates. It also ignores the adapter-sensitive
  GPU AMaZE and CA tolerance tests, which are run explicitly with
  `--ignored` on a reference GPU. The two fuzz corpus seeds the unit tests
  `include_bytes!`/`include_str!` are vendored under
  `native/vendor/greycard/fuzz/corpus`; the scrubbed damaged RW2 fixture
  the rawler tests read from the excluded `greycard-library` crate is
  vendored at `crates/greycard-library/tests/fixtures`.
- `0007-scene-controls.patch` — S32. The preview's detail stages now run
  the edit's `detail.dehaze` (after the local contrast, before the lens
  defringe), and `gc_debug_stage` gains stages 10–12: dehaze, the scene
  Oklab pass with black and white, and the grading colour shift. The
  vendored crates and the edit schema are unchanged.
- `0008-geometry-stage.patch` — S32.4. `gc_debug_stage` gains stage 13:
  the render's own straighten/keystone over a caller's working picture,
  for the 12/24/45 MP measurements; and `render` maps the ROI against
  the fitted picture when the geometry resamples, instead of the
  pre-fit canvas that could reach past the last row. The vendored crates
  are unchanged.
- `0009-acros-filter.patch` — S33. The preview's develop applies the
  ACROS R/Ye/G filter as the working-space matrix
  `M(2020→sRGB)·diag(g)·M(sRGB→2020)`, immediately after the
  white-balance shift and before the detail stages, gated on the ACROS
  LUT kind and carried in `fujifilm.mono_filter`. The crop develop
  applies it too, and the detail-cache key includes it. The vendored
  crates and the edit schema are unchanged.
- `0010-color-chrome-finish.patch` — S33. Vendored: `FujifilmFinish`
  gains Fujify's Color Chrome / FX Blue chroma-density op, applied to
  the display-encoded LUT output after the LUT-strength blend and
  before the curves, and a `with_color_chrome` builder. Zero for both
  is a no-op.
- `0011-color-chrome-ffi.patch` — S33. FFI: reads
  `fujifilm.color_chrome` from the edit JSON, adds it to the preview's
  baked finish, and extends `GcFujifilmParams` (ABI 4 at the time; ABI 5
  after the viewport rebase) so the standalone stage can be driven with
  numeric vectors.
- `0012-fujifilm-stage-timing.patch` — S33. `gc_debug_stage` gains
  stages 14 (the ACROS filter, through the develop's own helper) and 15
  (the Color Chrome op) for the 12/24/45 MP measurements. The app never
  calls them.
- `0013-lens-no-downloader.patch` — S-L2. Vendors `greycard-lens` with
  the downloader behind a `download` feature (off for the app, which
  ships a verified local snapshot and calls `Database::load_dir`), so no
  `ureq`/`rustls`/`ring`/`bzip2`/`tar` reaches the application build. It
  also compares a body's exact name before the token set: "EOS D60" and
  "EOS 60D" tokenize alike, and the older body used to win for being
  listed first. The new FFI exports (`gc_lens_*`, ABI 5) are FFI-only.

- `0014-fujifilm-viewport.patch` — V1.1, renumbered from the original
  `0009` in the rebase. `greycard-viewport`'s `viewport.wgsl` gains
  Fujifilm's finish in the display curve's place: the F-Log2 OETF, the
  official 65-grid LUT sampled tetrahedrally by node from an f32 3D
  texture, its gamma-2.2 output through the CPU's own 4097-step table to
  sRGB, the strength blend, hue preservation, Color Chrome / FX Blue on
  the encoded LUT output (after the strength blend, before the decode),
  and the way back to linear Rec.2020. `View` carries an optional
  `FujifilmFinish`; the renderer re-uploads the table only when the
  allocation changes. `greycard-render::fujifilm` exposes the table run,
  the matrices, the strength/preserve/Color Chrome accessors. The tests
  hold the stage and a finish with tone, curves, colour, vignette and
  grain to the CPU to one 8-bit code on the test GPU, and skip with a
  printed message without one; they also run the S33 Color Chrome
  reference vectors through the shader. It also normalizes the shader's
  line endings in `reduced_tests.rs`, whose structural edit assumed LF.
- `0015-viewport-abi.patch` — V1.4, renumbered from the original `0010`.
  ABI 6 adds the viewport's capability query, create/destroy, source,
  view, render-to-caller-RGBA8 and memory exports, all returning errors
  rather than panicking; no window handle is involved. The view is the
  engine edit's own derivation, the same one the CPU preview takes, so
  the two paths share one parameter set and the same Color Chrome / FX
  Blue values. The FFI's tests compare a synthetic scene through the ABI
  with `gc_debug_finish` to one code, and hold the software adapter's
  fallback to a clear refusal and a working CPU finish.
- `0016-vendored-golden-crlf.patch` — renumbered from the original
  `0011`. Test-harness only: the sidecar golden file and the sparse
  defaults fixture are read with CRLF normalized to LF, so the
  byte-for-byte golden tests pass on a Windows checkout whose fixture
  has CRLF. The writer's bytes are LF everywhere and the snapshot hashes
  normalize CRLF, so no product bytes change.
- `0017-viewport-plan.patch` — V2, step 1. FFI: ABI 7 adds
  `gc_viewport_adapter_info` (initialize an adapter and the pipelines
  without drawing; report the backend, adapter name and type, texture
  and buffer limits, the float format's renderable/filterable flags and
  the shader's compile state) and `gc_viewport_plan` ("can the viewport
  run this source at this preview edge, and in which mode — CPU, single
  pass or two pass — with a reason"). The probe is cached per adapter.
  The vendored crates are unchanged.
- `0018-viewport-two-pass.patch` — V2, step 2. Vendored:
  `viewport.wgsl` gains a stop after the develop and the display
  transform (tap 5, returning the color the point curves take in and
  the source's alpha) and `fs_split`, the second pass: the view's
  sampling of that intermediate at the target, then the curves, the
  colour curves, the look table, the vignette on the display, the
  output sharpen, the output matrix, grain, the display table and the
  overlays. `Renderer` gains the pass A and split pipelines, the
  `Rgba16Float` intermediate, a pass A cache keyed on the develop, and
  `render_split` (which refuses a crop, a turn, a reduced source, a
  local adjustment or a mask overlay, so those stay on the single
  pass); the output sharpen's luminance draws from the intermediate
  through a split pipeline. `split_tests.rs` holds the two passes to
  the single pass at 1:1, a whole-pixel pan and a magnified block to
  one code, and prints (with a wider bound) the subpixel and minified
  views where the composition order differs. FFI: ABI 7's viewport
  create takes a mode (auto/single/two), the view takes a blocks flag,
  and the memory report carries the intermediate.
- `0019-brush-planes.patch` — M2, renumbered from `0017` after the
  viewport series landed (ABI 8). A brush component paints on the mask
  before it joins as `acc + p(1−acc) − c·acc`, so the finish needs the
  paint plane and the cut plane the FFI's own stroke painter keeps.
  Adds `Raster::from_planes`, which takes both planes in the same
  layout `Raster` keeps for its own stamps, so a caller-made raster
  samples exactly as its stroke painter would have drawn it; and makes
  `finish::decode` public so the masked export can compose the same
  finish-first rail (`finish_encoded` + `render_from_linear`). No
  arithmetic changes to any existing path.
- `0020-viewport-split-only.patch` — the Adreno 730 viewport fix (S22U
  device run). That driver's compiler refuses to link `fs_main` — the
  develop and the finish in one fragment stage — with
  `VK_ERROR_UNKNOWN` ("Failed to link shaders"), and wgpu loses the
  device, so every later buffer reads invalid. The viewport source now
  marks the single-pass entry and the point where its develop ends;
  `Renderer::new_split` cuts the entry there, renames it `fs_develop`
  and returns the develop's color, so the two-pass pipelines build from
  a module without `fs_main`. The full renderer keeps the single pass.
  `OutputSharpen` builds its plain luminance pipeline only when the
  single pass exists. FFI: the capability probe, the plan and
  `gc_viewport_create` fall back to the two passes on a fresh device
  when the single-pass build is refused; a requested single pass then
  answers the reason instead of drawing. Output is the existing
  two-pass path, within one code of the single pass and the CPU
  finish (measured on the S22: max 1, mean 0.06).
- `0021-viewport-strips-deadline.patch` — the 24 MP stall (S22U run).
  One pass-A render covering a large frame left the Adreno 730's
  queue waiting with no error (`device.poll(wait)` never returned; the
  callers saw neither a device loss nor a timeout). The develop now
  draws in `PASS_A_STRIP`-row strips, one submission each, through the
  existing `Part` rect (with the strip's own view size and no tile
  origin), and the upload is flushed so its staging buffer is freed
  before the first frame. Output is the untitled pass's arithmetic
  within one code. Adds `lost::WaitError` and `lost::wait` with a
  deadline, and `Renderer::read_back_within`. FFI: a frame past
  `GC_VIEWPORT_FRAME_DEADLINE` (10 s) returns `GC_ERR_VIEWPORT_TIMEOUT`
  and a device lost while waiting `GC_ERR_VIEWPORT_DEVICE_LOST`; the
  viewport is failed and every later render returns the same status.
  A device-lost callback is installed so a loss reaches the frame's
  wait. The plan caps integrated adapters at
  `GC_VIEWPORT_SAFE_INTEGRATED_PIXELS` (26 MP, measured 26 MP in 2.7 s
  against the 10 s deadline) with a CPU reason; discrete adapters keep
  the uncapped plan.
- `0022-optical-finish.patch` — S41. The vendored `greycard-edit` gains
  the optical finish schema (`bleach_bypass`, `fade`,
  `highlight_diffusion`, `halation`), and `greycard-render`'s
  `finish_in_bands` gains the whole-frame glow pre-pass plus the
  bleach/fade/diffusion/halation pixel stage, applied on the encoded
  display values after the output sharpen and before the grain. The
  FFI reads the four fields from the edit JSON and the C# mapper writes
  them, scaled to 0..1.
- `0024-dynamic-range.patch` — S45. The vendored `greycard-edit` gains
  `Tone.dynamic_range` (100..400, absent/100 is off), left out of the
  sidecar at none, and `greycard-render` applies Fujify's rational
  highlight knee after the highlights and before the white point on the
  working space's luminance. The FFI and the ABI are unchanged; the C#
  mapper writes the field inside `light.tone`.
- `0025-camera-calibration.patch` — S45. The vendored `greycard-edit`
  gains `Edit.calibration` (the seven Lightroom sliders, neutral at
  zero and left out of the sidecar), its census and feature level (19),
  and `greycard-render` applies Fujify's sRGB-basis primary matrix and
  shadow tint once per pixel after the exposure and before the Oklab
  pass. The FFI and the ABI are unchanged; the C# mapper writes the
  top-level `calibration` object.
- `0026-point-color.patch` — S46. The vendored `greycard-edit` gains
  `Edit.point_color` (sampled OkLCh targets with Fujify's four shifts
  and four ranges, neutral swatches left out and the section omitted at
  empty), its census and feature level (20), and `greycard-render`
  applies the targets in list order after the look table and before the
  vignette shown. The FFI and the ABI are unchanged; the C# mapper
  writes the active swatches and the range preview composites on the
  C# preview.
- `0027-lens-number-validation.patch` — D6-002. `greycard-lens`' database
  reader takes a `<cropfactor>` only as a finite number in 0.1..=100 and
  a calibration's focal length only as a finite positive number, so a bad
  entry is refused whole instead of dividing a correction's radii to
  infinity or NaN; every calibration attribute must be finite, and
  `parse_ratio` returns only finite positive ratios. `Profile` and `Lcp`
  corrections hold `radius_scale` and `vignetting_scale` at one when a
  crop factor or shape is not finite and positive, which also keeps a
  user's `.lcp` profile finite. Regression tests in `db.rs`, `lib.rs`,
  `lcp.rs` and the FFI's lens tests.
- `0028-viewport-pass-a-cache-and-roi.patch` — the two-pass viewport's
  pass A is cached on exactly its own inputs and drawn for the region the
  target shows. `greycard-viewport` keys the intermediate on the look it
  draws plus a generation of the renderer state pass A reads (source,
  guide, detail planes, range sample, Fujifilm table), so a finish-only
  change (the look table, the display table, the output matrix, a
  display-place vignette) no longer invalidates it; a source change does,
  even under an unchanged view. It shades only the source rectangle under
  the target plus a halo derived from the kernels (pass A's 5x5
  `local_ab` box, pass B's bilinear, cubic and minify taps, the block
  snap) and overscan, falling back to the whole source for the fit view
  and caching the region across small pans. The FFI and the ABI are
  unchanged. Regression tests in `split_tests.rs`; the vendored sweep's
  two dropped-field patterns (S24/S26) are repaired so the crate's tests
  build again.
- `0029-viewport-bgra-output-and-readback-reuse.patch` — the viewport
  frame comes back in the host bitmap's BGRA order, and the read-back
  staging buffer is reused. `greycard-viewport` adds `out_bgra` to the
  shader's `Params` (a vec4 at the end, x the flag) and swaps red and blue
  at the two final fragment writes (`fs_main` after the develop marker and
  `fs_split`; the intermediate and the sharpen's luminance target are not
  swapped). `Renderer::set_out_bgra` marks the target for a redraw when it
  changes; `read_back_into_within` maps one persistent staging buffer into
  the caller's rows, so no per-frame buffer or intermediate image is
  allocated. FFI: `gc_viewport_render` sets the flag, advertises
  `GcViewportInfo.format = 2` (`GC_VIEWPORT_PIXEL_FORMAT_BGRA8`) and fills
  the caller's buffer directly. The ABI version stays 10: the struct
  layout and every signature are unchanged. `format` is the contract a
  host reads; one that ignores it and treats the bytes as RGBA would show
  red and blue exchanged, so the C# mirror refuses a frame whose format is
  not 2. Regression tests in `bgra_tests.rs` (the swap and the reused
  staging buffer).
- `0030-film-effects-schema.patch` — S47. The vendored `greycard-edit`
  gains the linear-light film effects: `FilmEffects` (halation, diffusion
  and the white-balance crossover, every field neutral by default),
  `Edit.film` left out of the sidecar at neutral, its census and feature
  level (21). There is no render code yet: the pixel stages come in later
  stages. The FFI gains `gc_film_effects_capability` (the ABI version
  stays 10; the parameters travel in the edit JSON) and the C# mapper
  writes and reads the nested `film` object.
- `0031-halation.patch` — S48. The vendored `greycard-render` gains the
  linear-light halation stage: `FilmPlan` (the film's halation fields
  clamped, neutral when off), `Baked.film`, and a half-resolution
  whole-frame glow from the developed picture before the display curve
  (masked by a luminance smoothstep, blurred tight and wide, core
  suppressed, tinted), screened onto each pixel in linear light. The
  glow is whole-frame, so the FFI's spatial gates treat an active film
  as they treat the display-referred diffusion and halation.
- `0032-diffusion.patch` — S49. The vendored `greycard-render` gains the
  linear-light diffusion stage beside the halation in `FilmPlan` and
  `FilmGlow`: the six diffusion fields clamped; a half-resolution glow
  masked by its own luminance smoothstep (or by the halation's, at
  `diffusion_reuse_halation`), blurred tight and wide at its own radius,
  rolled off above the threshold; then screened onto each pixel in
  linear light, a midtone lift from the original pixel's luma, and a
  clamp to the picture's peak channel. Both glows are non-negative, so
  the stage cannot ring or crush black. The FFI and the ABI are
  unchanged: `FilmEffects::spatial_active` already gates the diffusion.
- `0033-wb-crossover.patch` — S50. The vendored `greycard-render` gains
  the linear-light white-balance crossover, last in the film stage: the
  three `FilmPlan` fields clamped (`wb_amount` 0..1, `wb_shadow` and
  `wb_highlight` -1..1) and `acts` extended by `wb_amount`; a pointwise
  red/blue split weighted by the pixel's log2 luminance about mid grey,
  applied as a gain normalized to the pixel's own luminance so the
  stage preserves luminance exactly, composes (`T(a)T(b) = T(a+b)`) and
  inverts (`T(d)T(-d) = identity`). `spatial` stays the glow only, so
  the FFI's whole-frame gates and the ABI are unchanged. The C#
  `WbShiftRed/Blue` recipe shift is untouched: this is a separate
  control.

- `0034-film-gpu-stage.patch` — S48 Stage 1. The linear-light film effects
  get their WGSL stage in the two-pass viewport's pass A, in the CPU's order
  (after the masks read the source, before the detail bands, the white
  balance and the exposure). `FilmPlan` gains `glow_radius`, the one kernel
  both finishes derive their tight and wide radii from.
  `greycard-viewport` gains `film.wgsl` (the seed: the admitted 2x2 mean
  through the highlight mask; the box blur applied twice an axis at each
  scale, clamping between passes as the CPU does; the mix that takes 0.6 of
  the tight scale and 0.4 of the wide, then the halation's core and tint
  recomputed from the source or the diffusion's roll-off) and
  `render/film.rs` (the plan from `View::film`, four pooled `Rgba16Float`
  planes at half of each side, the region on the full frame's
  half-resolution grid, and a cache keyed on the source size, the plan and
  the develop generation). `fs_main` composites the two glows and the
  crossover with `film_pixel`'s own arithmetic, a neutral plan returning
  the pixel bit for bit. The diffusion's peak is the picture's largest
  admitted channel, scanned once when the picture is uploaded (the halves
  are what the GPU sees) and carried in the draw's uniform: it is
  whole-frame, so no frame reads the source again for it. Pass A's region
  grows by the kernel's reach (`2*(2r+1)+2` source pixels: the box twice an
  axis, the bilinear tap and the half-resolution grid's alignment) and the
  region cache serves a later view only when it holds that reach too.
  Memory is 32 bytes a half-resolution sample while the film acts (8 bytes
  a source pixel: about 481 MB at 60 MP, 14 MB at a 1600 px preview),
  reported as `GcViewportMemory::film_bytes` and included in
  `total_bytes`; a neutral plan releases the planes and draws no pass.
  Stage 2 holds the stage to the CPU finish in `render/film_tests.rs`,
  per effect (halation, diffusion, both, the reused mask, the crossover)
  and per picture (black, a bright point, a step edge, full white, a flat
  grey whose peak clamp takes the diffusion back, and a scene): the frame
  against `finish_with`'s in 8-bit code values at max 2 and mean 0.5, at a
  larger radius too, and the properties each effect is shaped for on the
  GPU - a stronger amount glows more with the halo falling off from its
  source, the reuse path seeds from the halation's mask (and is the
  diffusion's own without an acting halation), the diffusion clamps to
  the picture's peak, and the crossover preserves the pixel's luminance.
  `greycard-render` makes `wb_crossover` public for that last check: it
  is the reference the shader's crossover is the port of.
  Stage 3 adds the live-drag allocation check: a sequence of film edits at
  a fixed view draws the glow again each time, while the glow planes, the
  pass A intermediate and the read-back staging buffer are each made once.

`native/greycard_ffi/tests/patch_regression.rs` fails when 0001, 0002,
0004, 0005, 0006, 0007, 0008, 0009, 0010, 0011, 0012, 0013, 0014, 0015,
0016, 0017, 0018, 0019, 0020, 0021, 0022, 0023, 0024, 0025, 0026, 0027, 0028,
0029, 0030, 0031, 0032, 0033 or 0034 loses its marker on an upstream bump. 0003,
0007, 0008, 0009, 0011, 0012, 0015 and 0017 are the FFI itself and are
covered by their exports and markers; 0013, 0014, 0018, 0019, 0020, 0021, 0022 and
0023 carry both vendored-crate and FFI changes.

The spike's workspace-member additions are not in this series: the
vendored workspace lists six crates now — the five Fujify embeds plus
`greycard-lens`.

- `0023-retouch-dirty-region.patch` — S43. The vendored `greycard-edit`
  needs nothing; `greycard-core`'s sharpen keeps the whole-frame L*
  plane it already computes (`sharpen_with_lstar`, `lstar_of`,
  `auto_threshold_of`) and its retouch applies a full-frame region to a
  crop (`apply_at`, `apply_replacement_at`), so a dirty region is the
  whole develop's retouch and sharpen arithmetic, not an approximation.
  The FFI keeps the pre-retouch picture, the L* plane and the chosen
  sources on the open image, serves `gc_preview_region` (ABI 9) and
  `gc_retouch_cache_clear`, and falls back to the whole frame for
  geometry, dehaze, diffusion/halation, masks, another upstream edit,
  a missing whole-frame measurement or a region past 35%.
