# S50 Stage 1: GreyCard direct decode and film-simulation thumbnails

Stage 1a moves the GreyCard linear-decode proxy off the Fujify adapter.
Stage 1b moves film-simulation thumbnails onto the GreyCard engine. No Rust,
vendored, C ABI, or native-binary change; the committed `greycard_ffi.dll`
still matches fingerprint `b99ad6dc292dbec413e6ad4bcf847ceefb2df77c7c329294ac09b91ad5e67456`.

## Part A — direct decode proxy

`PhotoEditorViewModel.DecodeFujifyProxyAsync` (which opened a
`FujifyRenderEngineAdapter` over a throw-away `RawPhotoRenderEngine` and
unwrapped `FujifyOpenImage`) is replaced by `DecodeLinearProxyAsync`:

- Calls `DngLabNative.DecodeLinearRgbAsync` directly. `maxEdge <= 0` still
  means a full decode; a full open still downsamples its display copy with
  `RenderSupport.DownsampleLinearRaw` to `DisplayEdge`.
- Returns the engine-neutral `DecodedLinearRaw` pair (`Full`, `Display`)
  produced by the native decode. `DecodedLinearRaw` is already oriented,
  cropped, and unclipped linear sRGB D65.
- Both call sites (preview open and full-resolution upgrade) use it; the
  preview-only engine's own `GreyCardOpenImage` still owns the developed
  frame, so orientation, lens correction, zoom and full-resolution switching
  keep their previous consumers.

`AuxiliaryPreviewEngine` and the Fujify thumbnail path now read a lazily
created `ThumbRenderEngineSeam`. The Fujify `RawPhotoRenderEngine` and
`FujifyRenderEngineAdapter` are no longer constructed in the constructor;
they exist only if Fujify is the active engine and a Fujify thumbnail is
actually requested. With GreyCard active they stay `null`.

## Part B — GreyCard film thumbnails

When `IsGreyCardPreviewActive`, `ScheduleFilmThumbnailsRefresh` enters
`RenderFilmThumbnailsOnGreyCardAsync`:

- Opens the RAW once through the active seam at `MaxEdge: 112`
  (`GreyCardOpenImage`), and disposes it when the pass ends.
- Renders each installed, non-header film profile through the same
  `_renderEngineSeam.RenderPreviewAsync` with `TargetWidth/TargetHeight` at a
  112 px long edge, so the GreyCard C ABI produces the film simulation.
- Applies the same 112 px edit cleanup (Clarity/Texture/Structure/Defringe/
  Sharpness/NR/Grain off) and the same capability mapping as the Fujify path.
- Cancellation: the thumb generation and `CancellationToken` are checked
  before the open, after it, before each profile and before the dispatcher
  post; the image is disposed in `finally`.

The Fujify thumbnail path is unchanged apart from reading the lazy seam; it
still runs when GreyCard is not the active engine. `_thumbRenderEngine` is
never touched while GreyCard is active.

## Thumbnail timing (GreyCard C ABI, 112 px)

Measured in the native timing test with the locally installed official LUTs,
so 12 renderable film profiles per file (installed official profiles plus
F-Log2 Flat and Neutral):

| File | Profiles | Size | Total |
|---|---|---|---|
| Nikon-Z6.NEF | 12 | 112x74 | 777 ms |
| Canon-EOS-D60.CRW | 12 | 110x73 | 785 ms |

Nikon-Z6.NEF is below the 1.5 s stop threshold, so no native pre-decoded
source API is warranted for this stage. The C ABI renders eight profiles in
under 0.8 s total; the cost scales with installed profile count.

## Tests

- `PhotoEditorStage1aDecodeTests` (Native): opens Nikon-Z6.NEF on a GreyCard
  seam and asserts a non-empty `DecodedLinearRaw`, zero opens/renders on the
  counting Fujify thumb seam, and `_thumbRenderEngine == null`. A second case
  drives the full-resolution upgrade with Canon-EOS-D60.CRW and asserts the
  same. The native decode output is logged (`decoded=True`, full 3088x2056).
- `PhotoEditorStage1bThumbnailTests` (Fast): asserts every renderable profile
  gets a non-empty, per-profile-distinct thumbnail with zero Fujify thumb-seam
  calls, and that clearing the thumbnails mid-render cancels cleanly.
- `PhotoEditorStage1bThumbnailTimingTests` (Native): the timings above plus
  per-profile non-empty and distinct output.
- `GreyCardFitPreviewTests` now opens Nikon-Z6.NEF (the decoder is native now)
  and still pins the fit-slider tick to the reduced open.

Minimal gate (each class in its own process): `GreyCardFitPreviewTests`,
`PhotoEditorViewportGreyCardTests`, `PhotoEditorTests` (67),
`RenderEngineSeamTests` (3), `RenderEngineControlSupportTests` (10),
`DecoupleStage0SerializationTests`, `BaseLiftIdentityTests` (3),
`GreyCardWbFineShiftNativeTests` (3, native run),
`DefaultEngineByteIdentityTests` (3, six hashes unchanged),
and the three Stage 1 classes. All passed; 0 warnings on the Debug win-x64
build. A single-process parallel run of the same classes is flaky on the
shared headless dispatcher, so the gate runs one class per process.