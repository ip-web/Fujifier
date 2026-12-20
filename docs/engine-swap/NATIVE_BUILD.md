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
cargo ndk -t arm64-v8a -P 26 -o ../../Fujify.Android/libs build --release --locked
```

producing `Fujify.Android/libs/arm64-v8a/libgreycard_ffi.so`, which the
Android head packages like the other natives. Pass `-Targets arm64-v8a,x86_64`
for the emulator ABI too.

### Android CI job

The `greycard-android` job in `.github/workflows/multiplatform.yml` builds the
same library on `ubuntu-24.04`, for release tags and `workflow_dispatch` only
(normal pushes skip it and the APK job keeps its warning-only check). It:

- installs Rust 1.99.1 with the `aarch64-linux-android` target
  (`x86_64-linux-android` too when the dispatch input asks for it),
- pins `ANDROID_NDK_HOME`/`ANDROID_NDK_ROOT` to the runner's NDK `27.*`
  directory, because the images rotate their default NDK,
- installs `cargo-ndk` 4.1.2 through a cached binary install (not compiled on
  every run), caches the Rust build with `Swatinem/rust-cache`, and runs the
  same `cargo ndk -t arm64-v8a -P 26 -o Fujify.Android/libs build --release
  --locked` as the local script,
- verifies the result with `scripts/ci/verify-greycard-android.py` (ELF
  machine, every `gc_*` entry point declared in `GreyCardNative.cs`, the
  embedded fingerprint and the `gc_abi_version` immediate, ABI 10) using the
  NDK's `llvm-nm`/`llvm-objdump`,
- uploads `greycard-ffi-android-arm64` (and `-x86_64` when requested) with
  7-day retention. The APK job downloads the arm64 artifact into
  `Fujify.Android/libs/arm64-v8a/`, the path `Fujify.Android.csproj` globs, and
  still fails closed on tag builds when the APK lacks the library.

Run it manually once the workflow is on the default branch:

```bash
gh workflow run multiplatform.yml --ref master -f android_x86_64=false
```

A cold run takes roughly 10 minutes (the first cargo-ndk install plus the full
GreyCard build); a warm `rust-cache` run takes about 3-5 minutes. GitHub
Actions cannot be exercised locally, so the first manual dispatch is the real
test.

## macOS, Linux, win-arm64, iOS — CI builds

`.github/workflows/greycard-ffi-platforms.yml` builds every target this
machine cannot, on hosted runners, and verifies each library before
publishing it. It runs on a push to `feat/greycard-platforms` (paths
`native/**`, `scripts/**`, the workflow) and on a pull request touching
`native/**`; `workflow_dispatch` re-runs it from the default branch once
the file is merged. Runner images are pinned (`ubuntu-24.04`,
`ubuntu-24.04-arm`, `macos-15`, `windows-2025`), Rust is pinned to
`1.99.1`, and the jobs need only `contents: read`. Linux arm64 is built
natively on the arm64 runner, not cross-compiled.

| Target | Cargo target | Artifact | Job |
|---|---|---|---|
| win-x64 | `x86_64-pc-windows-msvc` | `greycard_ffi.dll` | `windows` |
| win-arm64 | `aarch64-pc-windows-msvc` | `greycard_ffi.dll` | `windows` |
| linux-x64 | `x86_64-unknown-linux-gnu` | `libgreycard_ffi.so`, `.a` | `linux` |
| linux-arm64 | `aarch64-unknown-linux-gnu` | `libgreycard_ffi.so`, `.a` | `linux-arm64` |
| macOS arm64 | `aarch64-apple-darwin` | `libgreycard_ffi.dylib`, `.a` | `apple` |
| macOS x64 | `x86_64-apple-darwin` | `libgreycard_ffi.dylib`, `.a` | `apple` |
| macOS universal | lipo of the two | `libgreycard_ffi.dylib`, `.a` | `apple` |
| iOS device | `aarch64-apple-ios` | `libgreycard_ffi.a` | `apple` |
| iOS simulator | `aarch64-apple-ios-sim`, `x86_64-apple-ios` | `libgreycard_ffi.a` (universal) | `apple` |
| iOS xcframework | device + simulator archives | `GreyCardFFI.xcframework` | `apple` |

Each job builds with `RUSTFLAGS=-D warnings` for `greycard_ffi` (vendored
dependencies keep cargo's cap-lints allow), runs the native
`patch_regression` tests, runs `scripts/check-greycard-snapshot.ps1`, and
verifies exports and the embedded fingerprint with
`scripts/ci/verify-greycard-library.py` — `gc_abi_version`,
`gc_build_fingerprint` equal to `FINGERPRINT.txt`, and `gc_preview_region`
present. The host target of each runner also loads its library and calls
the exports. The only C dependency is lcms2 (vendored C through the target
compiler); Linux additionally needs `pkg-config` and `libfontconfig1-dev`
for fontique.

The heads jobs are optional and non-required (`continue-on-error: true`)
until they are green twice in a row. They prove the library **loads**,
not only that it builds: every head honors `FUJIFY_NATIVE_SELFTEST=1`
before any UI exists, calls `gc_abi_version` and
`gc_build_fingerprint`, prints one line and exits. The workflow asserts
`FUJIFY_SELFTEST abi=10 fingerprint=<FINGERPRINT.txt> engine=GreyCard`.

- `heads` (macOS): publishes the macOS arm64 head and runs the line
  headlessly. It also builds the unsigned .NET iOS device and simulator
  heads, boots an iPhone simulator with `xcrun simctl`, installs the
  simulator app, launches it with
  `SIMCTL_CHILD_FUJIFY_NATIVE_SELFTEST=1` and parses the console line.
  It needs `dotnet workload install ios` and Xcode. The core project
  reference passes `FujifyBundleNativeLibs=false` so the staged desktop
  natives under `Fujify/libs/` are not linked into the iOS app, which
  links the CI-built static archive from `Fujify.iOS/Frameworks/`.
- `heads-linux` and `heads-windows` publish the Linux x64 and Windows
  x64 heads from the matching native artifacts and run the line.
- `heads-windows-arm64` does the same on the hosted `windows-11-arm`
  runner.

The `nm` step that used to fail is now information only: `-U` is
llvm-nm's `--defined-only`, so the old check did list defined globals and
the binary genuinely lacked them. Rooting the exports (below) fixes that;
the runtime line is the verdict. Latest platform runs are recorded in
`TESTING.md`.

Fetch the latest successful run's libraries into the git-ignored locations
the heads load from (nothing is committed):

```powershell
pwsh scripts/fetch-greycard-ci-artifacts.ps1            # latest success on the branch
pwsh scripts/fetch-greycard-ci-artifacts.ps1 -RunId 123456789
```

It places `win-*`, `linux-x64`, `osx-*` under `Fujify/libs/<RID>/`, the
iOS archives and dylibs under `Fujify.iOS/Frameworks/`, the simulator
archives as `libgreycard_ffi_sim.a`, and the xcframework as
`GreyCardFFI.xcframework/`, verifying each with the same script and
failing if anything it wrote is not git-ignored.

### iOS static linking

`Fujify.iOS.csproj` adds `Frameworks/libgreycard_ffi.a` as a `Static`
`NativeReference` for `ios-arm64` and `libgreycard_ffi_sim.a` for
`iossimulator-*` when they exist. `NativeLibraryResolver` probes
`gc_abi_version` in the main program (`NativeLibrary.GetMainProgramHandle`)
before any bundle dylib, so the statically linked exports resolve without
`__Internal` and the bundle-dylib path is unchanged on the other heads.

That path needs two linker settings, both in `Fujify.iOS.csproj`:

- `ExtraLinkerArg -u,_gc_*` for every exported entry point. IL never
  references the symbols (the C# declarations are resolved by the
  resolver), so without the roots `-dead_strip` drops them. Regenerate
  the list from the `extern gc_*` declarations in
  `Fujify/Services/PhotoEditor/GreyCardNative.cs`.
- `_ExportSymbolsExplicitly=false`. The SDK otherwise passes an
  `-exported_symbols_list` containing only IL-referenced native symbols,
  which localizes `gc_*` so `dlsym` on the main program cannot see them.

The macOS head self-test is green (runs `48685142512`, `48720336436`,
`49043629989`). The iOS simulator step builds and installs the app, but
the app exits about 13 s after `simctl launch` with no managed stdout on
`--console` and no `fujify-selftest.txt` in its data container (runs
`48720336436`, `49043629989`). The simulator runtime load therefore stays
unverified until that startup failure is diagnosed; see the platform
matrix in `TESTING.md`.

## Apple entitlements and deployment floors

The native Metal path needs no Apple entitlement:

- There is no Metal entitlement: neither App Sandbox nor the hardened
  runtime has one to request.
- App Sandbox already permits GPU access, so a sandboxed macOS or iOS build
  runs the wgpu Metal backend without an extra sandbox key.
- The hardened runtime needs no Metal exception either; GreyCard adds no
  `com.apple.security.*` key to the iOS or macOS entitlements.

Deployment floors: macOS 12.0 (Avalonia.Native 12.2.2 and the .NET runtime
both declare a 12.0 minimum) and iOS 15.0 (`Fujify.iOS/Info.plist`,
`SupportedOSPlatformVersion`).

## Re-running CI

```bash
gh workflow run greycard-ffi-platforms.yml --ref feat/greycard-platforms
gh run list --workflow greycard-ffi-platforms.yml --limit 3
gh run watch <id>
```

A `workflow_dispatch` run needs the workflow on the default branch; until
the branch is merged, push to it to trigger a run.

## Memory measurement

`gc_image_memory(image)` returns the bytes an open image holds: the decoded
mosaic for a full open, the binned working-space picture for a reduced open,
and zero for a metadata open. It is what the S11/S13 memory numbers report;
transient decode/develop peaks are higher and are reported separately.

## iOS native format, CI builds and the viewport memory source

GreyCard reaches the iOS head as a **static archive**, not a dylib:
`Frameworks/libgreycard_ffi.a` for `ios-arm64` and
`Frameworks/libgreycard_ffi_sim.a` for `iossimulator-*`, both `Static`
`NativeReference`s with `ForceLoad` (`Fujify.iOS/Fujify.iOS.csproj`). The
other iOS natives (`dnglab_ffi`, `raw2raf_ffi`) stay loose dylibs. The
archive is linked into the app binary and `NativeLibraryResolver` resolves
`gc_*` from the main program handle (see "iOS static linking" above).
Metal is already compiled into the engine: `wgpu` is used with its default
features (`native/vendor/greycard/Cargo.toml`), and `metal` is one of them
on Apple targets, so the iOS build adds no Cargo feature. The only
platform-specific native rule left is the FFI's 26 MP integrated-mobile
source cap (`native/greycard_ffi/src/viewport.rs`), applied to both Android
and iOS.

CI builds every slice on macOS runners and uploads them as artifacts
(nothing is committed):

- `greycard-ffi-platforms.yml` `apple`: device `aarch64-apple-ios` ->
  `ios-arm64`, simulator `aarch64-apple-ios-sim` + `x86_64-apple-ios`
  lipo'd into `iossim-universal`, plus a `GreyCardFFI.xcframework`.
- `multiplatform.yml` `greycard-apple`: the same device and simulator
  archives (the device one feeds the IPA job; the simulator one is uploaded
  for the simulator head), verified with the same
  `scripts/ci/verify-greycard-library.py` symbol/fingerprint check.

`scripts/fetch-greycard-ci-artifacts.ps1` places them as
`Fujify.iOS/Frameworks/libgreycard_ffi.a` and
`Fujify.iOS/Frameworks/libgreycard_ffi_sim.a`.

### iOS viewport memory

On iOS, `ViewportMemoryProbe` reads `os_proc_available_memory()` as the
system-available figure and reports the source `os-proc-available`. It is
the system's own answer for how much this process may still allocate before
jetsam kills it (0 in an app extension), the only honest pool figure this
core can read; when the call fails it keeps the `GC.GetGCMemoryInfo`
fallback (`system`). The viewport then takes
`ViewportMemoryBudget.MobileSharedPoolFraction` = 0.5 of that shared pool:
the same pool holds the engine's base image and L* plane, the RAW decode,
the preview bitmaps and the OS, while the adapter-side reduction keeps one
viewport source to ~180 MB for a 60 MP RAW on an 8192-limit adapter. The
budget is a ceiling for eviction, not an allocation. The P/Invoke's symbol
and library are UNVERIFIED on device; the proof is the viewport host log
line `viewport memory budget ... from os-proc-available` during an editor
session with a RAW open (or a device log showing the `os-proc-available`
source), not the native self-test, which never calls this code.
