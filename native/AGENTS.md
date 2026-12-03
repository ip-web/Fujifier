# AGENTS.md — native/ (Rust FFI)

Extends root. Different language/build from the C# core. Two crates live here; a third (`raw2raf_ffi`) is in the vendored `tools/Raw2Raf/` (separate repo — do not modify).

## Crates
- `dnglab_ffi/` (edition 2024, LGPL-2.1) — RAW/DNG decode + convert + lensfun, on `rawler` (git dep `dnglab/dnglab`). `src/lib.rs`.
- `render_gpu_ffi/` (edition 2024, GPL-3.0) — wgpu 30 compute/swapchain renderer (metal/vulkan/dx12/wgsl). `src/lib.rs`, `shaders.rs`, `types.rs`.
- Both `crate-type = ["cdylib","staticlib"]`; `Cargo.lock` committed (keep deps pinned). `mimalloc` excluded on iOS (`cfg(not(target_os="ios"))`).

## C-ABI contract (must match C# P/Invoke)
- Export with `#[unsafe(no_mangle)] pub extern "C"` (edition 2024). snake_case, lib-prefixed: `dnglab_*` (version, is_extension_supported, convert_file, convert_file_with_options, decode_linear_rgb, free_linear_buffer, lensfun_*); `rgpu_*` (abi_version, create_renderer, destroy_renderer, resize, upload_base_image, update_detail_radii, upload_lut1d, upload_film_lut, clear_roi, set_uniforms_and_present, render_headless_bgra).
- Strings = `*const c_char` (C# `LPUTF8Str`); errors via caller `[Out] byte[]` + len; return `int` 0=ok or `IntPtr`. Never panic/unwind across the boundary; catch and write errBuf.
- `render_gpu_ffi/src/types.rs` structs are mirrored byte-for-byte by `RenderGpuNative.NativeGpuUniforms` (`[StructLayout(Sequential)]`). Change both together; bump `rgpu_abi_version` on layout changes.
- Free native buffers with the matching `*_free_*` export; C# owns marshaled copies.

## Build & placement
- Linux: `cargo build --release` → copy `target/release/libdnglab_ffi.so` to `Fujify/libs/linux-x64/`.
- macOS: `rustup target add aarch64-apple-darwin x86_64-apple-darwin`; `cargo build --release --target <triple>`; `package_macos.sh` lipo's a universal dylib into `Fujify/libs/osx-*`.
- Windows ARM64: `cargo build --release --target aarch64-pc-windows-gnullvm` (see `build_windows_arm64.ps1`).
- Android: `cargo ndk -t arm64-v8a -t x86_64 -P 26 -o Fujify.Android/libs build --release`.
- iOS: `cargo build --lib --release --target aarch64-apple-ios` → `Fujify.iOS/Frameworks/` (CI builds dnglab_ffi + raw2raf_ffi only).
- Toolchain: recent stable (edition 2024 needs ≥1.85). No `rust-toolchain.toml`. TODO: verify exact MSRV (wgpu 30 / rawler).

## Dev/test profile
- Each crate sets `[profile.dev]` and `[profile.test]` to `opt-level = 1`,
  `lto = false`, `codegen-units = 16`; `cargo test --no-run` is the native test
  build.
- `[profile.release]` is unchanged (`opt-level = 3`, thin LTO, one codegen
  unit) for packaging and measurements.
- First `cargo test --no-run` after the profile (2026-12-04): greycard_ffi
  1 m 50 s, dnglab_ffi 51.9 s, render_gpu_ffi 31.3 s; the earlier unoptimized
  test targets built in 14.1/20.1/26.6 s. Later builds are incremental.

## Rules
- Do not hand-edit committed binaries in `Fujify/libs/**` / `Fujify.Android/libs/**`; regenerate with cargo and let scripts copy them.
- `native/*/target/` is generated — never commit.
- Validate: `cargo build --release` (and `--target <triple>` for cross), then rebuild/re-run the C# side consuming the changed export.