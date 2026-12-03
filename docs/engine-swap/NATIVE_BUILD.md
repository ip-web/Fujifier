# GreyCard native build and packaging (S11)

`native/greycard_ffi` must produce `greycard_ffi.dll` in the layout Fujify's
native resolver searches. The library is built locally; it is not committed
(`Fujify/libs/*/greycard_ffi.*` and `Fujify.Android/libs/*/libgreycard_ffi.so`
are ignored). Fujify builds and runs without it: GreyCard then reports
unavailable and the Fujify engine is used.

The vendored GreyCard workspace and the FFI manifest both patch `rawler` to
the same fork revision. `scripts/check-greycard-pin.ps1` fails when the
manifests or either `Cargo.lock` disagree; every build script below runs it
first.

## Windows desktop (win-x64)

```powershell
pwsh scripts/build-greycard-ffi.ps1
```

This runs `cargo build --release` for `native/greycard_ffi` and copies
`target/release/greycard_ffi.dll` to `Fujify/libs/win-x64/`. `Fujify.csproj`
already copies `libs/<RID>/**` to the output, and
`NativeLibraryResolver` searches `libs/win-x64`, so the app and the test host
find it without further wiring. `build_windows.ps1` calls the script before
publishing and copies the DLL beside the executable.

If cargo is absent the script warns and exits 0; the desktop build still
succeeds and GreyCard stays unavailable.

Win-arm64 (`-RuntimeIdentifier win-arm64`) needs the
`aarch64-pc-windows-msvc` target and the gnullvm/llvm toolchain; it is not
built by default.

## Android arm64-v8a

NDK 27.2.12479018, `cargo-ndk` 4.x.

```powershell
pwsh scripts/build-greycard-ffi-android.ps1
```

The script resolves `ANDROID_NDK_HOME` from the default SDK path when unset,
then runs:

```text
cargo ndk -t arm64-v8a -P 26 -o ../../Fujify.Android/libs build --release
```

producing `Fujify.Android/libs/arm64-v8a/libgreycard_ffi.so`, which the
Android head packages like the other natives. Pass `-Targets arm64-v8a,x86_64`
for the emulator ABI too.

## iOS — Mac steps (not attempted here)

From the mobile spike report, on a Mac with Xcode installed:

```sh
rustup target add aarch64-apple-ios
cargo build --manifest-path native/greycard_ffi/Cargo.toml \
  --target aarch64-apple-ios --release
# or, statically linked:
cargo rustc --manifest-path native/greycard_ffi/Cargo.toml \
  --target aarch64-apple-ios --release --lib --crate-type staticlib
```

Artifacts: `native/greycard_ffi/target/aarch64-apple-ios/release/libgreycard_ffi.a`
(or `.dylib` from the first form). To ship it, add the archive as a
`NativeReference` in `Fujify.iOS/Fujify.iOS.csproj` and link it into the app;
iOS forbids `dlopen` of the build's shared libraries, so the static archive is
the intended form and `DllImport("greycard_ffi")` resolves inside the
executable once the symbols are linked (`__Internal` semantics). The spike
verified only the cross-compile on Windows; the Mac build and the
NativeReference wiring are unverified.

## Memory measurement

`gc_image_memory(image)` returns the bytes an open image holds: the decoded
mosaic for a full open, the binned working-space picture for a reduced open,
and zero for a metadata open. It is what the S11/S13 memory numbers report;
transient decode/develop peaks are higher and are reported separately.