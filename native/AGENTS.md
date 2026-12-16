# AGENTS.md — native/ (Rust FFI)

Extends root. Different language/build from the C# core. Two crates live here; `raw2raf_ffi` is in the vendored `tools/Raw2Raf/` (separate repo — do not modify).

## Crates
- `dnglab_ffi/` (edition 2024, LGPL-2.1) — RAW/DNG decode + convert + lensfun, on `rawler` (git dep `dnglab/dnglab`). `src/lib.rs`.
- `greycard_ffi/` (edition 2024, GPL-3.0) — the editor render engine (preview, export, scopes, retouch, viewport). Its C ABI is frozen; no C# mirror of its internals.
- Both `crate-type = ["cdylib","staticlib"]`; `Cargo.lock` committed (keep deps pinned). `mimalloc` excluded on iOS (`cfg(not(target_os="ios"))`).

## C-ABI contract (must match C# P/Invoke)
- Export with `#[unsafe(no_mangle)] pub extern "C"` (edition 2024). snake_case, lib-prefixed: `dnglab_*` (version, is_extension_supported, convert_file, convert_file_with_options, decode_linear_rgb, free_linear_buffer, lensfun_*); `gc_*` (engine, image, preview, export, scopes, retouch, masks, lens, viewport).
- Strings = `*const c_char` (C# `LPUTF8Str`); errors via caller `[Out] byte[]` + len; return `int` 0=ok or `IntPtr`. Never panic/unwind across the boundary; catch and write errBuf.
- Free native buffers with the matching `*_free_*` export; C# owns marshaled copies.

## ABI versioning
- `greycard_ffi` exports `GC_ABI_VERSION` (`src/lib.rs`) and `gc_abi_version()`; descriptors carry `abi_version` and the equality handshake rejects a mismatch with `GC_ERR_ABI`. The C# mirror is `GreyCardNative.AbiVersion` (`Fujify/Services/PhotoEditor/GreyCardNative.cs`) — bump both together and update the self-test greps, `scripts/ci/verify-greycard-library.py`, `patch_regression.rs` and the docs that quote the version.
- Structs are `#[repr(C)]` with `struct_size`; the Rust side rejects a smaller struct (`GC_ERR_ABI`), so an older caller fails cleanly instead of reading past its struct.
- `dnglab_ffi` has no ABI constant or version guard: its contract is the exported signatures plus the C# P/Invoke declarations. Additive exports are safe; changing an existing signature is not. Committed binaries under `Fujify/libs/` and `Fujify.Android/libs/` must be rebuilt when its exports change.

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
- First `cargo test --no-run` after the profile (2026-12-04):
  greycard_ffi 1 m 50 s, dnglab_ffi 51.9 s; the earlier unoptimized test
  targets built in 14.1/20.1 s. Later builds are incremental.

## Rules
- Do not hand-edit committed binaries in `Fujify/libs/**` / `Fujify.Android/libs/**`; regenerate with cargo and let scripts copy them.
- `native/*/target/` is generated — never commit.
- Validate: `cargo build --release` (and `--target <triple>` for cross), then rebuild/re-run the C# side consuming the changed export.
