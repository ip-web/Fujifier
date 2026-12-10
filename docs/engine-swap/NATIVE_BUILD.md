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

The `heads` job is optional and non-required (`continue-on-error: true`):
it publishes the macOS head unsigned (the dylib lands under
`publish/osx-arm64/libs/osx-arm64/`) and builds the unsigned .NET iOS
device and simulator heads to prove the csproj packaging. It needs
`dotnet workload install ios` and Xcode. The iOS head compiles again at
`731444f`; the core project reference passes `FujifyBundleNativeLibs=false`
so the staged desktop natives under `Fujify/libs/` are not linked into the
iOS app, which links the CI-built static archive from
`Fujify.iOS/Frameworks/` instead. The job's last step, the `nm -gU`
static-symbol probe, still reads red, and it is a true negative: `-U` is
llvm-nm's `--defined-only`, so the step really does list defined globals,
and the built app binary exposes neither `gc_abi_version` nor
`gc_preview_region`. The device and simulator builds themselves succeed.
Whether the archive symbols need explicit linker exports or the iOS head
should load a bundled framework is a design decision; until it is made
and the job goes green twice in a row it stays optional. Latest full run:
`48582878300` at `686a8e2` — required jobs green, heads job red only at
that probe.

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