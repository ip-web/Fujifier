# S48 Stage 0: decoupling moves, WB fine shift, GreyCard viewport guard

No behavior change in Part A; Parts B and C are the two fixes the audit
named. `DefaultEngineByteIdentityTests` kept all six hashes unchanged
(D60 neutral `662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` /
flog2 `21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`).

## Part A — moves

- `PhotoExportFormat`, `EditorPostExportAction` and `RenderedPhotoResult`
  moved from `RawPhotoRenderEngine.cs` to `PhotoExportModels.cs`.
- `SpotMode`, `SpotAdjustment`, `RedEyeCorrection`, `FocusShape` and
  `LensBlurSettings` moved from `RetouchAndLensBlurEngine.cs` to
  `RetouchModels.cs`; same members, same enum numbers.
- `DetectDustSpots` / `DetectBlemishes` moved to the shared `SpotDetection`
  class; the editor's Find Dust / Find Blemishes commands call it. The
  internal `BoxBlurPlane` helper stayed with the retouch engine.
- The normalized base lift (`ComputeNormalizedBaseLiftEv` and its JPEG-preview
  quantile helpers) moved from `RawPhotoRenderEngine` to `RenderSupport`;
  the engine method delegates with its LUT service. GreyCard no longer
  constructs a `RawPhotoRenderEngine` for either base-lift path.
  `BaseLiftIdentityTests` pins the pre-move float bits for D60, X-T4 and Z6
  on both entry points.
- Deleted the dead `_rawRenderEngine` field in `PhotoCameraViewModel` and the
  unreferenced `GreyCardRenderEnginePlaceholder`.
- `DecoupleStage0SerializationTests` pins the pre-move edit JSON hash and
  every persisted enum number.

## Part B — WB fine shift on GreyCard

`WbFineShift` is now `Supported` on GreyCard. `ClearUnsupported` therefore
leaves `WbShiftRed`/`WbShiftBlue` alone, and the S40 mapper turns them into a
custom white balance target from the as-shot or preset temperature/tint.
The engine maps the native open's zero as-shot report to "unknown", where the
shift is skipped and the existing notice fires. The zero-shift D60 render
hash (`ecb0c92e…`) is unchanged from the pre-change master. With as-shot
5500 K, the R/B ratio is 1.183354 neutral, 1.238985 at R+9 (warmer) and
0.753452 at B+9 (cooler).

## Part C — viewport image swap

Reachable. With GreyCard active, a >15 % viewport growth replaced
`_activePreviewOpenImage` with a `FujifyOpenImage`; the next GreyCard preview
then threw "Expected a GreyCard image". The growth path is now skipped while
GreyCard is the active preview engine. `PhotoEditorViewportGreyCardTests`
fails on the old code (the field becomes `FujifyOpenImage`) and passes now.

## Untouched audit decisions

The S48 audit document is not in master; only the Stage 0 findings above were
executed. The wider open decisions remain open: the remaining engine/caller
coupling outside these moves, sidecar schema changes, C ABI or vendored patch
changes, and any Fujify/GreyCard parity work beyond the fine shift.