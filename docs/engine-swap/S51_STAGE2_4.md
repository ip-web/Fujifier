# S51 — Decouple stage 2-4: GreyCard default, Fujify CPU-only fallback

Date: 2026-12-09. Branch `refactor/decouple-stage2` from master `1326b39`.

## What changed

Stage 2-3:
- GreyCard is the default editor engine: `AppSettings.EditorRenderEngine`
  defaults to `"GreyCard"`, and `RenderEngineFactory.ResolveKind` falls back to
  `RenderEngineKind.GreyCard`. The environment override is
  `FUJIFY_EDITOR_ENGINE=fujify` for developer diagnostics only.
- The live Fujify/GreyCard switch is gone from the editor header and from
  Preferences. Its command, test hook and localization keys were removed.
- The GreyCard migration notice was removed: `GreyCardMigrationNotice`,
  `PhotoEditorViewModel.GreyCardMigrationNotice`, its localization keys and
  `EditorGreyCardMigrationNoticeDismissed`. The unapplied/inert-control notice
  in the editor remains, because it describes genuinely unsupported fields
  still stored in edits.

Stage 4 (Fujify GPU path removed; Fujify becomes CPU-only):
| Removed file | Lines |
|---|---|
| `Fujify/Services/PhotoEditor/GpuPhotoRenderPipeline.cs` | 1443 |
| `Fujify/Services/PhotoEditor/RenderGpuNative.cs` | 455 |
| `Fujify/Controls/NativeGpuViewportControl.cs` | 394 |
| `Fujify/Controls/GpuPreviewCanvas.cs` | 207 |
| `Fujify.Tests/PhotoEditorEngineSwitchTests.cs` | 279 |
| `Fujify/Services/PhotoEditor/GreyCardMigrationNotice.cs` | 68 |
| `Fujify/ViewModels/PhotoEditorViewModel.GreyCardMigrationNotice.cs` | 72 |
| `Fujify.Tests/GreyCardMigrationNoticeTests.cs` | 71 |

Also removed: GPU members in `PhotoEditorViewModel` (frame/ROI caches, overlay
properties, `CanUseGpuInteractivePreview`, cold-prepare and synchronous frame
updates, GPU branches in the render/settle paths), `GpuBaseSnapshot`,
`PrepareGpuBaseSnapshot`, `TryGetCachedGpuBaseSnapshot`, `TryResolveLut`,
`CloneLightweightForGpu`, the GPU XAML controls and code-behind wiring, the
`render_gpu_ffi` entry in `NativeLibraryResolver`, and every
`render_gpu_ffi` build/copy step in `build_mobile.ps1`,
`build_windows.ps1`, `build_windows_arm64.ps1` and `package_macos.sh`.
The Rust crate `native/render_gpu_ffi/` is not deleted in this task; it is
simply no longer built, packaged or loaded. GreyCard's own native viewport is
untouched.

## Default-engine behavior without `greycard_ffi`

`RenderEngineFactory.Create()` always builds
`FallbackRenderEngine(GreyCardRenderEngine, FujifyRenderEngineAdapter)`.
When `greycard_ffi` is missing (e.g. a platform build not yet merged), the
GreyCard capability reports unavailable and every call delegates to the
CPU Fujify adapter. `ActiveEngineKind` is then `Fujify`, the editor shows
`Fujify (fallback from GreyCard)` plus the fallback reason. There is no
second GPU/CPU choice anymore: preview, ROI, scopes and export all run on the
CPU fallback until the native engine exists.

## Asserted GreyCard identity gate

`GreyCardByteIdentityTests` renders the GreyCard seam directly (not the
factory fallback) with the same three RAWs, the same neutral/F-Log2 modes and
a 512 px long edge as the Fujify adapter gate. SHA-256 of
`PreviewFrame.BgraBytes` is asserted in `InlineData` constants:

| RAW | Mode | Size | SHA-256 |
|---|---|---|---|
| Canon-EOS-D60.CRW | neutral | 512x341 | `f8f006eba3e601f016b098e968068d72d6cfe7e59c94bdccb81e921f192fefcf` |
| Canon-EOS-D60.CRW | flog2 | 512x341 | `35abebdf4beddbb9f449af593746497ce86cf981d154eb36626fe87588a911bb` |
| Fujifilm-X-T4.RAF | neutral | 512x341 | `3b50d5751ceed8d935d744fef370d996198a10ab40257b4dbb0586c74f9e0845` |
| Fujifilm-X-T4.RAF | flog2 | 512x341 | `f229fdb228b09e984c436c4e505d5d0ef6221c4c621025773194aff4bf939a89` |
| Nikon-Z6.NEF | neutral | 512x341 | `83960d9711abbbf6286ad190607cf03d2b812779f307bc376ca0cbb205c486fd` |
| Nikon-Z6.NEF | flog2 | 512x341 | `1fe739e2a232f5753ba9b217ed951cff00e1ce2c0f22d4b23f717f8774fe0d86` |

The constants were captured after the stage 2-4 removals and verified
identical in two separate `dotnet test` processes (6/6 each run). The gate
runs on win-x64 where the reference `greycard_ffi.dll` is used. Other
platforms and a missing DLL print an explicit reason and return (xUnit 2 has
no dynamic skip); they are recorded here rather than failed.

`DefaultEngineByteIdentityTests` was renamed `FujifyEngineByteIdentityTests`
because it targets the Fujify adapter explicitly. Its six hashes are unchanged
from master: D60 `662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`,
Z6 `8094dc71…`/`4cc2025b…`.

## What still references the old engine

The old engine remains compiled and reachable only in these places, all as
fallback/diagnostic paths:
- `FujifyRenderEngineAdapter` + `RawPhotoRenderEngine` (CPU preview, ROI,
  scopes and the Fujify export rail).
- `FallbackRenderEngine` (delegates when GreyCard is unavailable).
- `RenderEngineFactory`'s explicit `RenderEngineKind.Fujify` branch and the
  `FUJIFY_EDITOR_ENGINE` override.
- `FujifyEngineByteIdentityTests`, the Fujify half of
  `RenderEngineContractTests`/`RenderEngineControlSupportTests`, and
  `GreyCardViewportHostTests`' fallback case.
- Export formats the GreyCard rail does not write (Ultra HDR etc.) use the
  Fujify export fallback.

It stays until the platform builds are merged and verified; then a later task
can delete it.
