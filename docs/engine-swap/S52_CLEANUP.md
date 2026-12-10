# S52 — Dropped editor features and red-test cleanup

GreyCard is the only editor engine going forward. This step removes the UI and
capability surface of the features that were never shipped and that GreyCard
cannot honor. The model keeps the old fields until the Fujify engine is
deleted, so old catalogs still load and the camera-side recipe code keeps
compiling.

## Part A — red tests

`PhotoEditorInitialPreviewTests` (7/10) and the two
`PhotoEditorTests.Library*` cases were red on master before Stage 2-4.

- Initial preview: test double, not a product bug. Stage 1a moved the linear
  decode behind a preview-only engine from the Fujify thumbnail seam to
  `DngLabNative.DecodeLinearRgbAsync`. The synthetic path has no RAW behind it,
  so the fake returned an image without pixels and the load stopped before the
  first render. The primary fake seam now carries the pixels itself.
- Library cases: environment/order bug. `LibraryViewModel.RunOnUi` posts to
  `Dispatcher.UIThread`; a headless test process has no running dispatcher
  loop, and `Dispatcher.UIThread.RunJobs()` throws when called from the test
  thread. The cases passed only while no earlier class had initialized
  Avalonia in the same process. `LibraryViewModel` now exposes an internal
  `UiDispatch` seam; the two cases install an inline dispatcher. In production
  the default still posts to the real dispatcher.

End state: both classes green, 10/10 and 12/12 in the combined repro run.

## Part B — removed UI and capability surface

Removed from the editor:

- Semantic mask tools Subject, Sky, Background and Object Selection (buttons,
  one-click creation, object-hint pointer handling). Brush, Linear, Radial,
  Luma and Color remain.
- Global Disc Bokeh Lens Blur (section, sliders, shape pills, focus/blur
  brushes, view-model commands and pointer stroke mode) and the local mask
  Lens Blur amount / Blur Outside Selection rows.
- GeometryFine: Upright Off/Auto/Level/Vertical/Full/Guided, guided lines and
  their overlay, Rotate, Aspect, Scale, X/Y Offset and Constrain Crop.
  Straighten (line tool, Auto Level, angle slider) and the Vertical/Horizontal
  keystone sliders remain.
- Mask Moiré Reduction slider.
- Brush Auto Mask checkbox, its GreyCard notice and the
  `EditorGcBrushAutoMask` key in all 12 locales. Brush Density stays.
- Visualize Spots checkbox. The render-request field remains but every UI path
  now sends `false`.
- `GreyCardRetouch.Unsupported` and the `EditorGcRetouchUnsupported` key; the
  only entry was Lens Blur.
- `EditControlGroup.GeometryFine`, `EditControlGroup.LensBlur` and their
  catalogue/availability entries, plus the `GreyCardEditControls` rows.
- One hundred forty-four lines from `PhotoEditorView.axaml`, its guided-line
  overlay code and the mask pointer paths.

No editor UI exposes the camera-only recipe fields (Tonality, SrgbSharpness,
SkinAdjustment, LutOverdrive, Flash, Bloom, SoftLight, Dispersion, AddedNoise,
LowRes), so no editor change was needed there.

Net diff: 26 files, 55 insertions, 915 deletions.

## What stays in the model, and why

`RawEditParameters` keeps `UprightMode`, `PerspectiveGuides`,
`UprightHomography`, `PerspectiveRotate/Aspect/Scale/OffsetX/OffsetY`,
`PerspectiveConstrainCrop` and `LensBlur`; `ImageMask` keeps `AutoMask`,
`Moire`, `LensBlur`, `LensBlurOutside`, `LensBlurBoost`, `LensBlurTransition`;
`MaskComponentType` keeps Subject/Sky/Background/ObjectSelection;
`LensBlurSettings` and `LensBlurBrushMode`-related engine code stay. Reasons:

- The camera shares `RawEditParameters` and the recipe serializers.
- `PhotoCatalogService` may restore old `editor-catalog.json` values.
- Deleting them now would touch the camera and the old engine before the old
  engine itself is deleted. They are inert: no editor control, command or
  pointer path can set them, GreyCard ignores them, and
  `RenderEngineControlSupportTests` records them as dropped editor fields.
- `RenderPreviewRequest.VisualizeSpots` and `GreyCardMaskConverter`'s
  unsupported-value notices remain as defensive engine contracts; no UI can
  create the values anymore.

## Old-engine references still present (for the deletion stage)

Production code:

- `Fujify/Services/PhotoEditor/RawPhotoRenderEngine.cs` — CPU Fujify renderer.
- `Fujify/Services/PhotoEditor/FujifyRenderEngineAdapter.cs` — `IRenderEngine`
  adapter and `FujifyOpenImage`.
- `Fujify/Services/PhotoEditor/FallbackRenderEngine.cs` — GreyCard→Fujify
  fallback.
- `Fujify/Services/PhotoEditor/RenderEngineFactory.cs` —
  `FUJIFY_EDITOR_ENGINE`, `RenderEngineKind.Fujify`, fallback construction.
- `Fujify/Services/PhotoEditor/RenderEngineSeam.cs` — unwraps
  `FallbackRenderEngine`.
- `Fujify/Services/PhotoEditor/GreyCardViewportHost.cs` — fallback unwrap and
  `FUJIFY_VIEWPORT_HOST`.
- `Fujify/ViewModels/PhotoEditorViewModel.cs` — `_renderEngine`,
  `_thumbRenderEngine`/`_thumbRenderEngineSeam`, `TryGetFujifyPixels`,
  `FujifyOpenImage.Wrap`, fallback export note.
- `Fujify/ViewModels/PhotoEditorViewModel.ControlSupport.cs` —
  `ActiveEngineKind` default and fallback engine name.
- `Fujify/ViewModels/PhotoEditorViewModel.GeometryAndViews.cs`,
  `...Masking.cs`, `...RetouchAndBlur.cs`, `...RetouchPreview.cs` —
  engine-neutral `FujifyOpenImage.Wrap` usage.
- `Fujify/Services/PhotoEditor/GreyCardEditMapper.cs` and
  `RenderSupport.cs` — comments/doc references to the old Stage A.1 renderer.

Tests (30 files): `BaseLiftIdentityTests`, `ExportPipelineTests`,
`FujifyEngineByteIdentityTests`, `GreyCardColorDiagnosticsTests`,
`GreyCardDatasetSupport`, `GreyCardDecodeThreadTests`, `GreyCardDngRouteTests`,
`GreyCardDynamicRangeStudyTests`, `GreyCardExportMetadataTests`,
`GreyCardExportParityTests`, `GreyCardExportTests`, `GreyCardFitPreviewTests`,
`GreyCardGroundTruthSupport`, `GreyCardNativeContractTests`,
`GreyCardParityDiagnosticsTests`, `GreyCardPreviewFixture`,
`GreyCardS15PreviewTests`, `GreyCardScopesTests`, `GreyCardSliderLatencyTests`,
`GreyCardViewportHostTests`, `LocalContrastAndDefringeTests`,
`PhotoEditorInitialPreviewTests`, `PhotoEditorStage1aDecodeTests`,
`PhotoEditorStage1bThumbnailTests`, `PhotoEditorTests`,
`PhotoEditorViewportGreyCardTests`, `PhotoEditorZoomRegionTests`,
`RenderEngineContractTests`, `RenderEngineControlSupportTests`,
`RenderEngineSeamTests`. The identity suites are the deletion gate: keep them
until the old engine goes.

## Verification

- Debug win-x64 app and Release test builds: 0 warnings, 0 errors.
- One class per test-host process (the documented gate shape), all 0 skipped:
  `SpotViewContractTests` 56, `ObsidianGlassMobileUiTests` 7,
  `GreyCardViewportHostTests` 18, `CameraModeFixTests` 14,
  `CameraHudLayoutTests` 26, `NativeLibraryResolverTests` 8,
  `SettingsPersistenceTests` 7, `LocExtensionLiveBindingTests` 4,
  `FujifyEngineByteIdentityTests` 3, `GreyCardMaskTests` 6,
  `GreyCardEditMapperTests` 43, `GreyCardMaskRenderTests` 2,
  `RenderEngineContractTests` 17, `RenderEngineSeamTests` 3,
  `RenderEngineControlSupportTests` 9, `PhotoEditorInitialPreviewTests` 10.
- `PhotoEditorTests` 65/65 (including the two Library cases).
- Batch run: 131/131 across the capability/contract/identity/localization
  classes; `GreyCardByteIdentityTests` 6/6 natively, hashes unchanged.