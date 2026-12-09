# AGENTS.md — Fujify.iOS/ (iOS head)

Extends root. Platform-specific runner (`net10.0-ios`, min iOS 15.0); references `Fujify` as `Library`. iPhone + iPad (`UIDeviceFamily` 1,2).

## Key files
- `AppDelegate.cs` — `AvaloniaAppDelegate<App>`; registers `MobileCameraServiceRegistry.PlatformFactory` (AVFoundation) and platform storage/gallery bridges at startup.
- `IOSCameraService.cs` — AVFoundation capture implementing `IMobileCameraService`.
- `AdManager.cs` (AdMob), `Main.cs`, `Info.plist`, `Entitlements.plist`, `Resources/`.
- `Info.plist`: `UIFileSharingEnabled`, `LSSupportsOpeningDocumentsInPlace` (Files app), `NSPhotoLibraryUsageDescription`/`NSPhotoLibraryAddUsageDescription`/`NSCameraUsageDescription`.

## Hard platform constraint (overrides root)
- iOS forbids spawning external processes. `dnglab_ffi` and `raw2raf_ffi` native libs are MANDATORY — no `dnglab`/ExifTool CLI fallback. `RawConverterService` errors if the native lib is unavailable.
- CI builds only `dnglab_ffi` + `raw2raf_ffi` for iOS; `render_gpu_ffi` is no longer used by the editor. GreyCard availability is platform-specific; without `greycard_ffi` the CPU-only Fujify fallback serves the editor.

## Build & bundling
- Natives: `rustup target add aarch64-apple-ios`; `cargo build --lib --release --target aarch64-apple-ios` in `native/dnglab_ffi` and `tools/Raw2Raf` → copy `.dylib` to `Fujify.iOS/Frameworks/`. `mimalloc` is excluded on iOS.
- App: `dotnet build Fujify.iOS/Fujify.iOS.csproj -f net10.0-ios -c Release -r ios-arm64 -p:EnableCodeSigning=false -p:CodesignKey="-" -p:Registrar=dynamic …` (see CI). Requires `dotnet workload install ios` + Xcode.
- CI (`.github/workflows/multiplatform.yml`, `macos-15`): removes `global.json`, selects a verified Xcode 26/16 toolchain, exports `DEVELOPER_DIR`; packages `.app` → `Payload` → `.ipa`; deletes static `.a` from the bundle and copies dylibs into `.app/Frameworks` + root.
- `Frameworks/` dylibs are CI-built (not committed). `bin/ obj/` generated.

## Validation
- Build/signing/packaging must not be auto-run. Camera, file-sharing, and picker behavior need a device/simulator; unit tests cannot verify them.