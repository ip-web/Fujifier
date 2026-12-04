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
  baked finish, and extends `GcFujifilmParams` (ABI 4) so the standalone
  stage can be driven with numeric vectors.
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

`native/greycard_ffi/tests/patch_regression.rs` fails when 0001, 0002,
0004, 0005, 0006, 0007, 0008, 0009, 0010, 0011, 0012 or 0013 loses its
marker on an upstream bump. 0003, 0007, 0008, 0009, 0011, 0012 and 0013
are the FFI itself and are covered by their exports and markers.

The spike's workspace-member additions are not in this series: the
vendored workspace lists six crates now — the five Fujify embeds plus
`greycard-lens`.
