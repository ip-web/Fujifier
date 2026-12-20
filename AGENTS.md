# AGENTS.md — Fujifier (FujifyNET)

## Project
Fujifier converts any camera RAW into DNG (Lightroom/ACR) or RAF (Capture One) with Fujifilm camera-calibration metadata to unlock film simulations, and adds a Lightroom-style editor, a Fujifilm-simulation editor, and a mobile LUT camera. Cross-platform C#/.NET 11 + Avalonia 12.2.2 on desktop (Windows/macOS/Linux) and mobile (Android/iOS), with Rust FFI for RAW decode, RAF repack, and the GreyCard editor engine. One solution `FujifyNET.sln`; there is no web/JS app. Trust config files over stale docs (some docs still say Avalonia 11 / SDK 34).

## Layout & architecture map
- `Fujify/` — shared core (UI + logic). `WinExe` on desktop; built as `Library` for mobile/tests. Read `Fujify/AGENTS.md`.
  - `ViewModels/` MVVM state · `Views/`+`Controls/` AXAML/Skia UI · `Services/` conversion/metadata/native/dialogs/settings · `Services/PhotoEditor/` render+color+export (read its AGENTS.md) · `Services/Camera/` camera abstraction · `Common/` CLI/helpers · `Localization/` 12 languages · `RawMetadataReader.cs` EXIF reader · `libs/{RID}/` prebuilt natives.
- `Fujify.Android/`, `Fujify.iOS/` — platform heads (read their AGENTS.md).
- `Fujify.Tests/` — xUnit suite (read its AGENTS.md).
- `native/dnglab_ffi/`, `native/greycard_ffi/` — Rust FFI (read `native/AGENTS.md`).
- `tools/Raw2Raf/` — VENDORED separate git repo producing `raw2raf_ffi`. Read-only; do not modify or commit into this repo.
- `presets/lightroom/` — 20 simulation `.xmp` presets (tracked assets).
- `docs/`, `scripts/`, `build_assets/`, `.github/workflows/multiplatform.yml` — docs, packaging, CI.

Data flow: import (`DialogService`/SAF/picker → `MainViewModel` queue) → convert (`ConversionPipelineHelper` → `RawConverterService`→`dnglab_ffi`/CLI → `MetadataService`/`DngMetadataEditor` inject UniqueCameraModel + XMP; or `RafConverterService`→`raw2raf_ffi`) → editor decode (`DngLabNative.DecodeLinearRgbAsync` → linear sRGB D65) → render (GreyCard native engine only) → export (`GreyCardRenderEngine` → `ImageExportEncoders`/`UltraHdrJpegEncoder`) → persist (`SettingsService` settings.json, `PhotoCatalogService` editor-catalog.json).

## Commands (from repo root unless noted; verified in CI/scripts/config)
| Purpose | Command |
|---|---|
| Restore | `dotnet restore Fujify/Fujify.csproj` · `dotnet restore Fujify.Tests/Fujify.Tests.csproj` |
| Dev build | `dotnet build Fujify/Fujify.csproj -c Debug -f net11.0 -r win-x64 --no-self-contained` |
| Test | `pwsh scripts/run-tests-batched.ps1` (Fast+Native, one class per test-host process) · `-All` for the full gate; see `Fujify.Tests/AGENTS.md` |
| Publish desktop | `dotnet publish Fujify/Fujify.csproj -f net11.0 -c Release -r <RID> --self-contained true -o ./publish/<RID>` (RID: win-x64/win-arm64/linux-x64/osx-arm64/osx-x64) |
| Native (Linux) | `cargo build --release` in `native/dnglab_ffi`; `cargo build --lib --release` in `tools/Raw2Raf` |
| Native (macOS) | `cargo build --release --target aarch64-apple-darwin` (and `x86_64-apple-darwin`) in crate dir |
| Native (Android) | `cargo ndk -t arm64-v8a -t x86_64 -P 26 -o Fujify.Android/libs build --release` in crate dir |
| Android APK | `dotnet build Fujify.Android/Fujify.Android.csproj -c Release -p:AndroidPackageFormat=apk` (multi-ABI arm64+x86_64; do not pass `-r` for emulator builds — an arm64-only APK crashes under x86_64 ARM translation with CoreCLR's missing-AdvSimd abort) |
| iOS | `dotnet build Fujify.iOS/Fujify.iOS.csproj -f net11.0-ios -c Release -r ios-arm64 -p:EnableCodeSigning=false` |
| Workloads | `dotnet workload install android` · `dotnet workload install ios` |

Run desktop via the built `Fujifier` executable (`.vscode/launch.json`). CLI: `Fujifier --cli photo.arw` (see README). Packaging scripts (`build_*.ps1`, `package_macos.sh`, `installer.iss`) exist but sign/install — do not auto-run.

## Runtime & packages
- .NET 11 SDK (`11.0.x` per CI); `global.json` pins `11.0.101` with `rollForward=latestPatch`.
- NuGet central package management (`Directory.Packages.props`); `nuget.config` adds dotnet10 preview feeds. Add versions centrally, not per-project.
- Rust: recent stable via rustup. `native/*` use edition 2024 (requires ≥1.85); `tools/Raw2Raf` edition 2021. No `rust-toolchain.toml`; CI uses runner default stable. TODO: verify exact MSRV (wgpu 30 / rawler).
- Mobile: JDK 21, Android SDK/NDK, `cargo-ndk`. TODO: verify cargo-ndk install command. macOS targets: `rustup target add aarch64-apple-darwin x86_64-apple-darwin`; iOS: `aarch64-apple-ios`.

## Platform notes
- Natives live in `Fujify/libs/{RID}`; committed binaries are partial (Windows DLLs + Android `.so` + a `dnglab` CLI for linux-x64/osx-arm64). Linux/macOS FFI `.so`/`.dylib` are CI/script-built — build them with cargo (or install `dnglab`) for non-win-x64 dev.
- iOS forbids external processes → `dnglab_ffi`/`raw2raf_ffi` are mandatory (no CLI fallback).
- Android: SAF tree-URI persistence, edge-to-edge insets, Camera2; min SDK 26, target android37.0.
- macOS validates Mach-O arch (Intel vs Apple Silicon); Linux runs GUI + headless CLI (auto when no DISPLAY/WAYLAND_DISPLAY).

## Core conventions
- Put the GPLv3 header block on every new `.cs` file (copy from an existing file).
- `.editorconfig`: C# 4 spaces; XML/JSON/AXAML 2; CRLF; final newline; trim trailing whitespace (Markdown exempt). No lint/format script configured. TODO: verify `dotnet format` usage.
- MVVM: `ViewModelBase : ObservableObject`; manual `SetProperty(ref _x, value)`; `ICommand` props via `new RelayCommand`/`AsyncRelayCommand` in ctor. NO `[ObservableProperty]`/`[RelayCommand]` generators. Split large VMs into partial classes by concern.
- No DI container: manual ctor injection (optional params default to `new Service()`); static `Instance` singletons; platform services via static registry delegates set by the head. The `.Instance` count is ratcheted by `Fujify.Tests/StaticInstanceRatchetTests.cs`: no new usages - pass dependencies explicitly - and lower the baseline when you remove references.
- FFI: `[DllImport(LibraryName, Cdecl)]`; call `NativeLibraryResolver.EnsureRegistered()`; gate on `IsAvailable`/`LoadError`; return result tuples/records, never throw across C-ABI.
- Errors: result objects for operations; swallow-and-log (`Debug.WriteLine("[Component] …")`) for IO/platform; rethrow `OperationCanceledException`.
- Async: `Task.Run(…, ct)` for CPU; `Dispatcher.UIThread` with `CheckAccess()` guard; `ConfigureAwait(false)` in services; thread `CancellationToken`; `ArrayPool`/`Parallel.For` for pixels.
- Localization: `LocalizationManager.Tr(key)` + `LocExtension` in AXAML; add keys to all 12 languages.
- Keep `Fujify/` platform-neutral (`OperatingSystem.Is*`/`RuntimeInformation` guards); platform code only in heads/platform services.

## Boundaries — do not modify
- Generated/output: `bin/ obj/ dist/ release/ publish*/ build_assets/ native/*/target/ tools/Raw2Raf/target/ Fujify.Tests/TestResults/`. `test_files/` is local-only except the three CC0 RAW samples and their provenance README tracked for the native tests (see `test_files/README.md`); do not add other samples or generated artifacts there.
- Vendored `tools/Raw2Raf/` (separate repo). Committed binaries `Fujify/libs/**`, `Fujify.Android/libs/**` — regenerate via cargo/scripts, never hand-edit.
- Secrets (git-ignored; never read/expose/commit): `client_secret*.json`, `*.keystore`, `keyandroid.txt`, `admob_ids.txt`.
- `presets/lightroom/*.xmp` are released assets — change only with intent.

## Security & safety
- Untrusted RAW parsing + FFI raw pointers: bounds-check buffers; no panics across C-ABI.
- File ops: `FileTrashHelper.SendToTrash` (not hard delete) for originals; keep backup/rollback in `ConversionPipelineHelper`; unique paths via `GetUniqueFilePath`.
- External processes (`ProcessRunner`: dnglab/ExifTool) — quote args. ExifTool is a legacy fallback only; the in-process `DngMetadataEditor` is primary.
- IPC named pipes (`SingleInstanceService`), remote fetches (`UpdateService`/`LicenseService`/AdMob): validate input; redact OAuth tokens in settings mirrors.
- Never auto-run signing/packaging/installer/workload-install/context-menu-registration or release/deploy. Ask first.

## Git / PR
- Conventional Commits with scopes: `feat(mobile):`, `fix(ios):`, `ci:`, `perf:`, `chore:`. Branch `master`; features `feature/**`. No PR template/CONTRIBUTING in repo.
- Respect `.gitattributes` (`* text=auto`) normalization.
- Version: released 2.2.1 (csproj is source of truth); v3 in development. Do not bump versions unless asked.

## Before completing a task
- [ ] Build affected project(s); run the default `Fujify.Tests` loop (`pwsh scripts/run-tests-batched.ps1`, see `Fujify.Tests/AGENTS.md`).
- [ ] New `.cs` has GPLv3 header; follows MVVM/FFI/error conventions and `.editorconfig`.
- [ ] Core stays platform-neutral; rebuild natives for changed Rust; keep CPU/GPU/GLSL color parity.
- [ ] No secrets/generated/vendored/binary files staged; no speculative commands.
- [ ] Read the relevant nested AGENTS.md before editing a subsystem.
