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

The spike's workspace-member additions are not in this series: the vendored
workspace lists only the five crates Fujify embeds.
