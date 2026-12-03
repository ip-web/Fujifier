# AGENTS.md — Fujify/ (shared core app)

Extends root AGENTS.md. Platform-neutral core: all UI, ViewModels, and business logic. Desktop builds it as `WinExe`; `Fujify.Android`/`Fujify.iOS`/`Fujify.Tests` reference it as `Library` (net10.0). Keep platform-only code out of here.

## Key files
- `Program.cs` — entry: CLI/headless detection, Windows single-instance IPC, context-menu register/unregister, crash log to `{AppData}/Fujifier/crash.log`.
- `App.axaml(.cs)` — startup wiring; branches on `IClassicDesktopStyleApplicationLifetime` (MainWindow) vs `ISingleViewApplicationLifetime` (MainView); creates services and assigns static `Instance` singletons.
- `ViewLocator.cs` — VM→View via `FullName.Replace("ViewModel","View")` + `Activator.CreateInstance`.
- `RawMetadataReader.cs` — in-process RAW make/model/EXIF reader (no external tool).

## Wiring (detail beyond root)
- No DI container. Services are ctor-injected with optional params defaulting to `new ConcreteService()`.
- Static singletons: `MainViewModel.Instance`, `LicenseService.Instance`, `LocalizationManager.Instance` (Lazy). Mobile dialogs route through `MainViewModel.Instance` (no `Window` on mobile).
- The platform head registers static delegates BEFORE base startup: `MobileCameraServiceRegistry.PlatformFactory`, `NativeGpuPlatformBridge.AndroidSurfaceFactory`, `DialogService.Platform*` (storage/permissions), `PlatformSaveToGalleryCallback`. Always keep a managed fallback (e.g. `UnsupportedMobileCameraService`).

## MVVM
- `ViewModelBase : ObservableObject`. Manual `_camelCase` + `SetProperty`; dependent notifications inside `if (SetProperty(...)) { OnPropertyChanged(nameof(Dep)); }`.
- Commands: `public ICommand XxxCommand { get; }` = `new RelayCommand(...)`/`RelayCommand<T>`/`AsyncRelayCommand(ExecuteXxxAsync, canExecute)` in ctor. No source generators.
- Split large VMs into partial classes by concern (`PhotoEditorViewModel.*.cs`). Nested item VMs may be `IDisposable`.

## UI thread & async
- Guard with `Dispatcher.UIThread.CheckAccess()`; `Post` fire-and-forget, `InvokeAsync` when completion needed. Off-thread invalidation must dispatch (avoids `CompositionObject.VerifyAccess()` throws and headless deadlocks).
- CPU work in `Task.Run(…, ct)`; `ConfigureAwait(false)` in services; `SemaphoreSlim` to serialize; thread `CancellationToken`.

## Localization & persistence
- `Localization/LocalizationManager` (12 langs; en/fr/es/de inline + 8 partial files). Use `Tr(key)`/`TrFormat`; AXAML `{Loc Key}`. Add new keys to ALL languages; fallback current→en→key.
- `Services/SettingsService` → `{AppData}/Fujifier/settings.json` (LocalApplicationData on mobile). Atomic save (.tmp→.bak→move) + mirrors; redact OAuth tokens; Unix mode 600; `lock(_ioLock)`. POCO `AppSettings` in `ISettingsService.cs`; custom-path ctor for tests.
- `Services/PhotoEditor/PhotoCatalogService` → `editor-catalog.json` (non-destructive edits). `Services/ConversionLogService` → `logs/latest_failures.log`.

## Conversion / metadata boundary
- `ConversionPipelineHelper.ExecuteSingleConversionAsync` is the single shared pipeline (GUI/QuickProcess/CLI). Preserve its backup/rollback/trash semantics.
- `DngMetadataEditor` does in-process TIFF IFD writes (UniqueCameraModel 0xC614, XMP CameraProfiles 0x02BC). `MetadataService` orchestrates; ExifTool is a legacy fallback only.
- Native access only via `DngLabNative`/`Raw2RafNative`/`RenderGpuNative` + `NativeLibraryResolver`; gate on `IsAvailable`.

## Validate
- `dotnet build Fujify/Fujify.csproj -c Debug -f net10.0 -r win-x64 --no-self-contained`; run `Fujify.Tests`. UI changes need a running desktop app — headless tests skip visual verification.