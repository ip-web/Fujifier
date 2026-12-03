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

The spike's workspace-member additions are not in this series: the vendored
workspace lists only the five crates Fujify embeds.
