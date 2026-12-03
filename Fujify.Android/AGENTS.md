# AGENTS.md — Fujify.Android/ (Android head)

Extends root. Platform-specific runner (`net10.0-android36.0`, min SDK 26); references `Fujify` as `Library`. All Android-only code lives here — keep `Fujify/` neutral.

## Key files
- `MainActivity.cs` — `AvaloniaMainActivity<App>`. `WirePlatformStorageAndCameraBridges()` runs BEFORE `base.OnCreate` so storage/camera resolvers exist when `LibraryViewModel` scans saved folders. Registers `MobileCameraServiceRegistry.PlatformFactory`, GPU surface factory, SAF resolvers. `ApplyEdgeToEdgeWindow` (EdgeToEdge.Enable, decorFitsSystemWindows=false, cutout ShortEdges, RequestApplyInsets) re-applied post-layout/OnResume/OnWindowFocusChanged.
- `AndroidCameraService.cs` — Camera2: logical multi-cam zoom vs physical lenses (`CameraZoomHelper`); ISP tonemap `HighQuality`→`Fast` (NOT ContrastCurve — underexposes on CamX HALs); EXIF orientation; DNG (`DngCreator`) + JPEG capture.
- `AndroidCameraPreviewGlView.cs` — OpenGL ES GLSL viewfinder; official 65³ `.cube` LUTs (RGBA16F, RGBA8 fallback) + custom LUT modes; must match `FLog2ColorPipeline` CPU math.
- `AndroidNativeGpuSurfaceFactory.cs`, `AndroidCameraVideoRecorder.cs`, `AdManager.cs` (AdMob), `MainApplication.cs`.
- `Properties/AndroidManifest.xml` — CAMERA, RECORD_AUDIO, INTERNET, AD_ID; queries `com.adobe.lrmobile`; SEND/SEND_MULTIPLE; FileProvider. Also `proguard.cfg`, `Resources/`.

## Storage (SAF)
- Canonicalize picked tree URIs with `DocumentsContract.BuildTreeDocumentUri` before `TryTakePersistableReadWritePermission`. Persist `(logicalPath → treeUri)` via `ContentResolver.PersistedUriPermissions` + `FujifierSafTrees` SharedPreferences; reload on start.

## Build
- Natives: `cargo ndk -t arm64-v8a -t x86_64 -P 26 -o Fujify.Android/libs build --release` in each crate (`native/dnglab_ffi`, `native/render_gpu_ffi`, `tools/Raw2Raf`). Requires JDK 17, Android SDK/NDK, `cargo-ndk`, `dotnet workload install android`.
- APK: `dotnet build Fujify.Android/Fujify.Android.csproj -c Release -r android-arm64 -p:AndroidPackageFormat=apk` (or `android-x64`, `aab`). Release uses R8 (`proguard.cfg`); `Xamarin.Kotlin.StdLib` is a TrimmerRootAssembly.
- `build_mobile.ps1` orchestrates natives + APK/AAB + signing. Signing uses `fujifier-upload.keystore` (secret, git-ignored) — do not auto-run signing or expose the keystore.

## Boundaries & validation
- `libs/{arm64-v8a,x86_64}/*.so` are committed prebuilt natives — regenerate via cargo ndk, never hand-edit. `bin/ obj/` generated.
- Verify on a physical device/emulator: camera, SAF persistence across restart, edge-to-edge insets, repeated pinch-zoom. Unit tests cannot cover these.