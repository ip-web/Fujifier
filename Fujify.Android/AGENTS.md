# AGENTS.md — Fujify.Android/ (Android head)

Extends root. Platform-specific runner (`net11.0-android37.0`, min SDK 26); references `Fujify` as `Library`. All Android-only code lives here — keep `Fujify/` neutral.

## Key files
- `MainActivity.cs` — `AvaloniaMainActivity<App>`. `WirePlatformStorageAndCameraBridges()` runs BEFORE `base.OnCreate` so storage/camera resolvers exist when `LibraryViewModel` scans saved folders. Registers `MobileCameraServiceRegistry.PlatformFactory`, GPU surface factory, SAF resolvers. `ApplyEdgeToEdgeWindow` (EdgeToEdge.Enable, decorFitsSystemWindows=false, cutout ShortEdges, RequestApplyInsets) re-applied post-layout/OnResume/OnWindowFocusChanged.
- `AndroidCameraService.cs` — Camera2: logical multi-cam zoom vs physical lenses (`CameraZoomHelper`); ISP tonemap `HighQuality`→`Fast` (NOT ContrastCurve — underexposes on CamX HALs); EXIF orientation; DNG (`DngCreator`) + JPEG capture.
- `AndroidCameraPreviewGlView.cs` — OpenGL ES GLSL viewfinder; official 65³ `.cube` LUTs (RGBA16F, RGBA8 fallback) + custom LUT modes; must match `FLog2ColorPipeline` CPU math.
- `AndroidNativeGpuSurfaceFactory.cs`, `AndroidCameraVideoRecorder.cs`, `AdManager.cs` (AdMob), `MainApplication.cs`.
- `Properties/AndroidManifest.xml` — CAMERA, RECORD_AUDIO, INTERNET, AD_ID; queries `com.adobe.lrmobile`; SEND/SEND_MULTIPLE; FileProvider. Also `proguard.cfg`, `Resources/`.

## Storage (SAF)
- Canonicalize picked tree URIs with `DocumentsContract.BuildTreeDocumentUri` before `TryTakePersistableReadWritePermission`. Persist `(logicalPath → treeUri)` via `ContentResolver.PersistedUriPermissions` + `FujifierSafTrees` SharedPreferences; reload on start.

## Build
- Natives: `cargo ndk -t arm64-v8a -t x86_64 -P 26 -o Fujify.Android/libs build --release` in each crate (`native/dnglab_ffi`, `native/greycard_ffi`, `tools/Raw2Raf`). Requires JDK 21, Android SDK/NDK, `cargo-ndk`, `dotnet workload install android`.
- APK: `dotnet build Fujify.Android/Fujify.Android.csproj -c Release -p:AndroidPackageFormat=apk` — the default produces one multi-ABI APK (arm64 + x86_64). Do NOT pass `-r android-arm64` for emulator testing: the arm64-only APK crashes at startup under x86_64 ARM translation because CoreCLR requires AdvSimd. Single-ABI builds (`-r android-arm64`, `-r android-x64`) and `aab` remain available for store packaging.
- **Composite ReadyToRun stays on in Release, and every XAML populate method must stay small.** Crossgen'ing the framework plus `Fujifier.dll` is the whole cold-start win: measured fork-to-first-layout on a Galaxy Z Fold6 / Android 17 went 5.67 s -> 2.45 s (-57%, n=5 each). The constraint is .NET 11 arm64 R2R: it mis-loads read-only constants in methods that grow past ~1 MB once compiled (dotnet/runtime#137346), which crashed startup with `ArgumentException` about `Width`/`GridLength` while `PhotoEditorView.XamlIlPopulate` was 343 KB of IL. That markup now lives in `PhotoEditorInspectorPanel` (see below), leaving the largest populate methods at 132 KB (`PhotoEditorView`), 216 KB (`PhotoEditorInspectorPanel`) and 223 KB (`MainView`). Run `pwsh scripts/measure-xaml-il.ps1` before adding a large view — it reads the newest ILLink-trimmed `Fujifier.dll` under `obj/Release` and lists each `!XamlIlPopulate`, warning at 300 KB; past that, split it into a child `UserControl`. Release still uses R8 (`proguard.cfg`); `Xamarin.Kotlin.StdLib` is a TrimmerRootAssembly.
- `PhotoEditorView.axaml` holds the chrome (top bar, viewport, filmstrip, modals); the scrollable inspector sliders/film stack is `PhotoEditorInspectorPanel.axaml`, its own `UserControl` bound to the same inherited `PhotoEditorViewModel` data context. Split seam rules: no `#Name`/`ElementName`/`x:Reference` bindings may cross it, and a named element that moves must be reached through the panel instance (`FindControl<PhotoEditorInspectorPanel>("InspectorPanel")`) — the parent's name scope does not see into a child `UserControl`. Styles still reach descendants, so the parent's `editor-inspector …` selectors keep applying.
- Cold-start phase marks come from `Fujify/Diagnostics/StartupTrace` (logcat tag `FujifierStartup`), wired by `MainApplication`/`MainActivity`. `am start -W` is **not** a startup metric on Android 17 (no `Displayed` line; its `WaitTime` reports a pause timeout ~3 s regardless of real start) — measure fork-to-`ui:first-layout` from logcat timestamps instead.
- `build_mobile.ps1` orchestrates natives + APK/AAB + signing. Signing uses `fujifier-upload.keystore` (secret, git-ignored) — do not auto-run signing or expose the keystore.

## Boundaries & validation
- `libs/{arm64-v8a,x86_64}/*.so` are committed prebuilt natives — regenerate via cargo ndk, never hand-edit. `bin/ obj/` generated.
- Verify on a physical device/emulator: camera, SAF persistence across restart, edge-to-edge insets, repeated pinch-zoom. Unit tests cannot cover these.
