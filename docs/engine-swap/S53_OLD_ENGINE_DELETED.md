# S53 — Old editor engine deleted

GreyCard is the only editor render engine. Stages 7-8 of the decoupling remove
the CPU Fujify engine, its adapter, every fallback path and the tests that only
existed to compare against it.

## Production removed

| File | Lines |
|---|---:|
| `Fujify/Services/PhotoEditor/RawPhotoRenderEngine.cs` | 3698 |
| `Fujify/Services/PhotoEditor/FujifyRenderEngineAdapter.cs` | 684 |
| `Fujify/Services/PhotoEditor/RetouchAndLensBlurEngine.cs` | 934 |
| `Fujify/Services/PhotoEditor/LocalContrastProcessor.cs` | 348 |
| `Fujify/Services/PhotoEditor/DefringeProcessor.cs` | 281 |
| `Fujify/Services/PhotoEditor/OutputSharpener.cs` | 234 |
| `Fujify/Services/PhotoEditor/FallbackRenderEngine.cs` | 229 |
| `native/render_gpu_ffi/` (crate + `src/lib.rs`) | 1229 + manifests |

- `LocalMaskEnhancements.cs` keeps only `AllMasksOverlayToken`,
  `RefineMaskAlphaGuided` and its separable blur. The brush dab painter,
  semantic Subject/Sky/Background/Object selection heuristics and the
  Moiré/defringe/colorize per-pixel ops are gone.
- `BoxBlurPlane` moved into `SpotDetection.cs`, its only remaining caller.
- `FujifyOpenImage` became `MemoryOpenImage` in its own file: an
  engine-neutral wrapper over already-decoded linear pixels. It cannot render;
  it only feeds geometry, retouch detection and tests.
- `PreviewFrame` <-> `RenderedPhotoResult` conversion moved into
  `PhotoExportModels.cs`.
- `RenderEngineFactory` creates GreyCard only. `RenderEngineKind.Fujify` stays
  as the persisted enum value; `TryParseKind("Fujify")` and an old
  `EditorRenderEngine = "Fujify"` setting resolve to GreyCard.
- `FUJIFY_EDITOR_ENGINE` is gone. `FUJIFY_VIEWPORT_HOST` is unchanged.
- `RenderEngineSeam.Unwrap` is an identity; `GreyCardViewportHost.TryCreate`
  casts the seam directly.
- The view model no longer holds a `RawPhotoRenderEngine`, a lazy Fujify
  thumbnail engine or a thumb seam. Film thumbnails always open the RAW at
  112 px on GreyCard and render each profile through it.

## Unavailable native library

When `greycard_ffi` is missing, stale or ABI-mismatched, the constructed
engine reports `IsAvailable = false` with `FallbackReason` equal to the native
loader error (`GreyCard native library failed to load: …`, ABI mismatch, or the
fingerprint/stale message). The editor becomes a clean unavailable engine:
opening a RAW throws `RenderEngineUnavailableException` carrying that text and
the view model shows it in the status area. There is no CPU fallback renderer.

## Export coverage

GreyCard serves every format the editor UI exposes: JPEG, PNG, TIFF 16-bit,
HEIC, DNG and Ultra HDR JPEG. `ExportFormats` lists all five enum values and
`ExportAsync` has no fallback rail, so `ExportEngineNote` is always null.

## Tests removed

Whole files: `FujifyEngineByteIdentityTests`, `LocalContrastAndDefringeTests`,
`RenderEngineSeamTests`, `GreyCardParityTests`, `GreyCardParityDiagnosticsTests`,
`GreyCardExportParityTests`, `GreyCardFujifilmFilterStudyTests`,
`GreyCardDynamicRangeStudyTests`, `GreyCardGroundTruthTests`,
`GreyCardGroundTruthCorpusTests`, `GreyCardPreviewFixture` (3,047 lines).
`ColorMetrics` moved to its own test file because `GreyCardCropDevelopTests`
still uses it.

Individual cases deleted from `RenderEngineContractTests`,
`RenderEngineControlSupportTests`, `ExportPipelineTests`, `PhotoEditorTests`,
`GreyCardViewportHostTests`, `GreyCardExportTests`,
`GreyCardExportMetadataTests`, `GreyCardScopesTests`,
`GreyCardS15PreviewTests`, `GreyCardSliderLatencyTests`, `GreyCardDngRouteTests`
and `NativeSelfTestTests`. `GreyCardGroundTruthSupport` keeps its
GreyCard-only helpers. `BaseLiftIdentityTests` now pins only the shared
`RenderSupport.ComputeNormalizedBaseLiftEv` golden bits.

Kept: `GreyCardByteIdentityTests` (six hashes), `GreyCardExportTests`,
`GreyCardExportMetadataTests`, `GreyCardScopesTests`, `GreyCardS15PreviewTests`,
`GreyCardCropDevelopTests`, `GreyCardColorDiagnosticsTests`, the fit/decode
seam tests and every camera/Fotufilm suite.
