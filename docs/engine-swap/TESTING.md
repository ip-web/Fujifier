# Test loops: fast, pre-merge and full gate

The suite runs one test class per test-host process
(`scripts/run-tests-batched.ps1`). That keeps one class's native/managed peak
from accumulating into the next and makes abort attribution obvious (see
`TEST_FLAKE.md`).

Since 2026-12-15 the default loop is the batched runner's Fast+Native set.
Study is opt-in only (`-Category Study`); CI adds `--filter "Category!=Study"`.
Heavy real-RAW parity classes moved from Native to Slow, and the diagnostics-
only `GreyCardColorDiagnosticsTests` moved from Slow to Study. The tier lists
and timings below are historical measurements and may predate that split.
The no-assertion latency benchmarks (`GreyCardRetouchLatencyTests`,
`GreyCardSliderLatencyTests`) and the diagnostics-only classes
(`GreyCardColorDiagnosticsTests`, `GreyCardColorFitTests`,
`GreyCardDatasetAuditTests`, `GreyCardShoulderStudyTests`) were removed the
same day; their results stay in the S20/S23/S24/S25/S40/S42 docs and the code
remains in git history.

Measured on 2026-12-03/04: Windows x64, .NET SDK 10.0.402, Release, rustc
1.99.1, with the local `test_files/` and `fuji_samples/` present.

## Categories

Every test class carries exactly one xUnit trait:

```csharp
[Trait("Category", "Fast")]   // default loop
[Trait("Category", "Native")] // greycard_ffi smoke tests, default loop
[Trait("Category", "Slow")]   // real-RAW parity, diagnostics and functional native tests
[Trait("Category", "Study")]  // timing/research experiments that already produced conclusions
```

The runner reads the traits from the test sources and refuses to run when a
test class has no category, so the four categories partition the previous full
suite exactly.

| Category | Classes |
|---|---|
| Fast (90) | `AuditImprovementsTests`, `BackNavigationTests`, `BackupAndTrashOptionTests`, `CameraAspectRatioTests`, `CameraBurstBgraTests`, `CameraBurstContractTests`, `CameraBurstGradingConverterTests`, `CameraBurstGradingProcessorTests`, `CameraBurstUiTests`, `CameraCaptureGalleryServiceTests`, `CameraCaptureStorageTests`, `CameraDngLibraryInsertTests`, `CameraEngineSelectionTests`, `CameraGalleryViewerTests`, `CameraHudLayoutTests`, `CameraLensSwitchSerializationTests`, `CameraLevelMathTests`, `CameraLifecycleRecoveryTests`, `CameraModeFixTests`, `CameraPreviewEngineRouterTests`, `CameraRecipeRoundTripTests`, `CameraRenderParityTests`, `CameraShootingSettingsTests`, `CameraVideoSettingsPlannerTests`, `CameraZoomPumpTests`, `CaptureOneIntegrationTests`, `ContextMenuAndCommandLineTests`, `DecoupleStage0SerializationTests`, `ExportPipelineTests`, `FeatureEnhancementsTests`, `FileIntegrityTests`, `FotufilmCaptureGradingTests`, `FotufilmControlsTests`, `FotufilmPreviewLutTests`, `FotufilmPreviewLutTrackerTests`, `FotufilmPreviewRendererTests`, `FotufilmRoundTripTests`, `GreyCardByteIdentityTests`, `GreyCardCaptureSharpenMapperTests`, `GreyCardCustomLutTests`, `GreyCardDecodeThreadTests`, `GreyCardDngRouteTests`, `GreyCardEditMapperTests`, `GreyCardFitPreviewTests`, `GreyCardMaskConverterTests`, `GreyCardMaskTests`, `GreyCardPointColorVisualizerTests`, `GreyCardRetouchMapperTests`, `GreyCardViewportHostTests`, `GreyCardViewportStatusTests`, `GreyCardWbShiftMapperTests`, `LicensingAndTierGatingTests`, `LightroomPresetServiceTests`, `LocExtensionLiveBindingTests`, `LutImportPngTests`, `LutImportXmpTests`, `MacOsDngLabPathResolutionTests`, `MacQuickActionTests`, `MetadataAndConversionTests`, `MultilingualLocalizationTests`, `NativeLibraryResolverTests`, `NativeSelfTestTests`, `ObsidianGlassMobileUiTests`, `PhotoEditorCompareTests`, `PhotoEditorInitialPreviewTests`, `PhotoEditorOpticalVmTests`, `PhotoEditorRetouchRenderQueueTests`, `PhotoEditorRetouchVmTests`, `PhotoEditorStage1bThumbnailTests`, `PhotoEditorTests`, `PhotoEditorViewportGreyCardTests`, `PhotoEditorZoomRegionTests`, `PhotonRecipeMapperTests`, `PreferencesCameraSettingsTests`, `PreviewLutAtlasPackerTests`, `PreviewQualityTests`, `RecipeSchemaNoOpTests`, `RenderEngineContractTests`, `RenderEngineControlSupportTests`, `RightSidebarScrollTests`, `ScopeRendererTests`, `ScreenshotVerificationTests`, `SettingsPersistenceTests`, `SingleInstanceIpcTests`, `SpektrafilmRoundTripTests`, `SpotViewContractTests`, `SubfolderAndLightroomOptionsTests`, `ThumbnailExtractionTests`, `UpdateServiceTests`, `WindowDecorationsTests` |
| Native (20) | `BaseLiftIdentityTests`, `GreyCardCompareNativeTests`, `GreyCardCustomLutNativeTests`, `GreyCardDngNativeTests`, `GreyCardFujifilmTests`, `GreyCardLensSnapshotTests`, `GreyCardMaskRenderTests`, `GreyCardOpticalNativeTests`, `GreyCardPreparedCacheTests`, `GreyCardRetouchNativeTests`, `GreyCardRetouchParityTests`, `GreyCardRetouchRegionParityTests`, `GreyCardRetouchViewNativeTests`, `GreyCardScopesTests`, `GreyCardViewportHostNativeTests`, `GreyCardViewportTests`, `GreyCardWbFineShiftNativeTests`, `PhotoEditorRetouchRegionVmTests`, `PhotoEditorStage1aDecodeTests`, `PhotoEditorStage1bThumbnailTimingTests` |
| Slow (8) | `GreyCardColorDiagnosticsTests`, `GreyCardCropDevelopTests`, `GreyCardDetailCacheTests`, `GreyCardExportMetadataTests`, `GreyCardExportTests`, `GreyCardLensTests`, `GreyCardNativeContractTests`, `GreyCardS15PreviewTests` |
| Study (22) | `GreyCardColorFitTests`, `GreyCardCropTimingTests`, `GreyCardDatasetAuditTests`, `GreyCardDetailCacheTimingTests`, `GreyCardDetailSampleTests`, `GreyCardDetailTimingTests`, `GreyCardExportTimingTests`, `GreyCardFujifilmStageTimingTests`, `GreyCardGeometrySampleTests`, `GreyCardGeometryTimingTests`, `GreyCardLensFramingTests`, `GreyCardLensStudyTests`, `GreyCardMemoryReportTests`, `GreyCardPostLutSampleTests`, `GreyCardPostLutTimingTests`, `GreyCardRetouchLatencyTests`, `GreyCardSceneSampleTests`, `GreyCardSceneTimingTests`, `GreyCardShoulderStudyTests`, `GreyCardSliderLatencyTests`, `GreyCardViewportHostTimingTests`, `GreyCardViewportSplitTimingTests` |

Coverage check, 2026-12-05, after the Android GreyCard merge and S34:
763 tests across 80 classes (38 Fast, 7 Native, 11 Slow, 24 Study), no overlap. S-L3
added four Native cases (the snapshot contract) and one Study case (the load
measurement); S-L4 adds one Fast mapper case, seven Slow lens cases and four
Study framing cases; the V1 viewport adds two Native cases, V2 adds two more
plus one Study case, and V3 adds 15 Fast, two Native and one Study case. The
masks add six Fast cases (`GreyCardMaskTests`), three Fast host-fallback
cases and one Slow geometry case. The zoom-regenerate fix adds eleven Fast
cases (`PhotoEditorZoomRegionTests`, five from the first commit and six from
the resize/gesture follow-up). The compare (S34) adds four Fast cases
(`PhotoEditorCompareTests`) and one Native case (`GreyCardCompareNativeTests`).
The M3 mask wiring (S35) adds six Fast converter cases
(`GreyCardMaskConverterTests`) and one Native render case
(`GreyCardMaskRenderTests`, skipped without the DLL and RAW); the existing
Slow `MaskedGeometryRoiMatchesTheWholeFrame` now derives its mask from the
edit instead of setting it on the engine.

Coverage check, 2026-12-06, after the masks merge (S35): 770 tests across
82 classes (39 Fast, 8 Native, 11 Slow, 24 Study), no overlap; the full gate
ran all 82 classes.

Coverage check, 2026-12-06, after the custom-LUT merge (S36): 797 tests
across 84 classes (40 Fast, 9 Native, 11 Slow, 24 Study), no overlap.
S36 adds 22 Fast cases (`GreyCardCustomLutTests`: parser, domain, adapter,
binder and preset policy) and 5 Native cases
(`GreyCardCustomLutNativeTests`: identity oracle, strong look, missing-LUT
fallback, ROI and compare). The native cases skip without the gitignored
`greycard_ffi.dll` and the repo `test_files/`. The full gate ran all 84
classes on 2026-12-06: 665.3 s, 0 failures. A second gate run the same day
re-ran all 84 classes (797 tests) in 721.9 s with 0 failures: the five
native custom-LUT cases executed (none skipped), and the six default-engine
hashes matched S33 unchanged.

Coverage check, 2026-12-06, after the S37 detail controls: 811 tests
across 88 classes (43 Fast, 10 Native, 11 Slow, 24 Study), no overlap.
S37 adds three Fast classes (`RenderEngineSeamTests`, three cases;
`GreyCardMigrationNoticeTests`, two cases; `GreyCardDngRouteTests`, two
cases) and one Native class (`GreyCardDngNativeTests`, one case, skipped
without the GreyCard DLL, dnglab and the repo RAW), plus five new
`GreyCardEditMapperTests` cases and one new
`RenderEngineControlSupportTests` case.

Coverage check, 2026-12-06, after S38 (capture sharpening): 815 tests
across 89 classes (44 Fast, 10 Native, 11 Slow, 24 Study), no overlap.
S38 adds one Fast class (`GreyCardCaptureSharpenMapperTests`, four
cases: engine defaults, round trip, the separate output-sharpen
section, and the off switch) and three Rust cases in the FFI crate
(`preview::tests::capture_sharpen_acts_on_and_is_no_work_off`,
`capture_sharpen_is_deterministic_across_two_runs` and
`capture_sharpen_roi_equals_the_crop_of_the_full_develop`), plus an
ignored timing case. The six `DefaultEngineByteIdentity` hashes are
unchanged.

Coverage check, 2026-12-06, after S40 (retouch): 832 tests
across 92 classes (46 Fast, 11 Native, 11 Slow, 24 Study), no overlap.
S40 adds two Fast classes (`GreyCardRetouchMapperTests`, nine cases and
`PhotoEditorRetouchVmTests`, six cases) and one Native class
(`GreyCardRetouchNativeTests`, two cases, skipped without the GreyCard
DLL and the repo RAW), plus six Rust cases in the FFI crate. The six
`DefaultEngineByteIdentity` hashes are unchanged.

Coverage check, 2026-12-06, after S41 (optical effects): 844 tests
across 94 classes (47 Fast, 12 Native, 11 Slow, 24 Study), no overlap.
S41 adds one Fast class (`PhotoEditorOpticalVmTests`, five cases) and
one Native class (`GreyCardOpticalNativeTests`, seven cases, skipped
without the GreyCard DLL and the repo RAW), plus five Rust cases (four
gates and the ignored 24 MP cost case) and the 0022 patch marker. The
catalog suite now expects the optical group on GreyCard. The Fast+Native
batch of 723 cases ran 710 passed, 11 skipped and two pre-existing
failures outside S41: `GreyCardPreparedCacheTests` (S30, made stale by
S38's sharpen-on ROI rule) and `GreyCardRetouchNativeTests.HealAndClone…`
(a negative spot id reaching the native u64). The six
`DefaultEngineByteIdentity` hashes are unchanged.

The V1 viewport adds `GreyCardViewportTests` to Native: a capability and
fallback check (live/frozen masks), and 1:1 render parity against the
CPU finish on X-T4 + the local official PROVIA LUT for Color Chrome
1.0, FX Blue 1.0, both at 0.5 and an edited case, each within one 8-bit
code. The render test skips with a printed message without a usable
adapter or the local-only LUT; it never fails for want of a GPU. The
rebased Fast+Native loop measured 101.6 s across 37 class runs (the
viewport class 15.3 s on the RTX 4080).

The V2 viewport adds to the same class the ABI 7 adapter/plan check and
the two-pass cases (base view, whole-pixel pan, 2:1 magnified block and
an exposure step, two-pass against single-pass within one code), and a
Study class `GreyCardViewportSplitTimingTests` for the desktop timings
(1600×1067, 26 MP and 61 MP; time to first frame, view-only and develop
frames for both modes, and the GPU memory). The timings are research
numbers, not a gate.

The V3 host adds `GreyCardViewportHostTests` to Fast (the path choice
including the software-adapter plan, the forced creation error, the
refused render, coalescing under a blocked render, dispose/recreate
cycles, the missing-LUT retry and the setting-off rule; fake ABI and
engine, no GPU), `GreyCardViewportHostNativeTests` to Native (the real
software-adapter plan falls back to CPU; the hardware adapter plans
two-pass and the host creates the single pass, draws a synthetic source
and releases the device), and a Study class
`GreyCardViewportHostTimingTests` (26 MP, host single pass against the
CPU preview at a 1600-wide view and at the full frame, with the
readback size). The native tests skip with a printed message without a
usable adapter; the Study also needs the local RAW and LUT.

The M2 masks add `GreyCardMaskTests` to Fast (the model's JSON against
the Rust schema, the ABI 8 handshake, the wrapper's set/clear and
`HasMasks`), three Fast cases in `GreyCardViewportHostTests` (masks keep
the whole view and the zoomed region on the CPU preview, clearing the
masks restores the host, and never setting them is unchanged), and one
Slow case in `GreyCardCropDevelopTests` (`MaskedGeometryRoiMatchesTheWholeFrame`:
an X-T4 masked develop with straighten and keystone, the centre and
corner ROI against the whole-frame result, and a masked PNG export).

Coverage check and gate record, 2026-12-06, after the C1
camera-attribution merge: branch `feat/camera-attribution` (commits
`a63fb7c`, `386aa39`, `3cad61e`, `09cb49f`), merged as `f6659f5`; the
diff is the Apache-2.0 licence text, the Photon attribution notice, a
comment-only `AndroidCameraService.cs` edit and
`docs/camera-photon/PORT_PLAN.md`. The full gate at C1 merge time showed
6 pre-existing failures in the two stale Study classes
(`GreyCardDetailSampleTests`, `GreyCardPostLutSampleTests`), unrelated to
C1; the gate record was held until the repair `15a5823` landed. The green
`-All` gate after that repair ran 95 classes in 726.9 s: 838 passed, 0
failed, 11 skipped (the visual-inspection `[Fact(Skip)]` cases). The
native categories executed (36 cases, 0 skipped: 21 in the preserved
class logs plus 15 re-run on the same build), `FujifyEngineByteIdentityTests`
ran its 3 cases with the six SHA-256 hashes matching the
`M2_MASKS.md` baseline unchanged, and both repaired Study classes
executed on all three RAWs with movable deltas (D60 sharpen
high-frequency 0.0425 → 0.0697; X-T4 grain 0.0290 → 0.0438).

Study-test repair, 2026-12-06: branch `feat/study-greycard-fields`,
commit `15a5823`, merged as `278eb0a` (`merge(tests): repair stale
GreyCard detail/grain study cases`); two test files only. The S19/S21
sample cases now drive `GreyCardSharpenAmount` and the
`GreyCardGrainAmount/Size/Roughness` trio through the mapper, and each
adds a legacy-field-alone no-op guard. Gate command
`pwsh scripts/run-tests-batched.ps1 -All`: 95 classes, 838 passed, 0
failed, 11 skipped; native ran (36, 0 skipped);
`FujifyEngineByteIdentityTests` 3/3 with the six hashes unchanged; both
Study classes executed on D60/X-T4/Z6 with the printed deltas above. The
`wip/engine-switch` merge-tree dry-check was clean before and after this
merge.

Coverage check and gate record, 2026-12-06, after the initial-preview
fix: branch `fix/initial-preview-blank` (`2e0d009`, `31618d9`, `f8ac4bc`),
merged as `38ce59e` on top of `2397428`. The fix keeps the native GPU
surface hidden until a GPU frame is active, gives the first fit preview
the 1600-long-edge default until the viewport is known, and re-issues one
debounced fit render when the viewport arrives or changes. The full gate
(`-All`) ran 100 class runs in 770.7 s, exit 0, 0 failures;
`PhotoEditorInitialPreviewTests` added one Fast class with 12 cases,
`SpotViewContractTests` ran 57, `GreyCardRetouchViewNativeTests` ran 6
with the real D60 bodies (changed-pixel boxes printed),
`GreyCardRetouchNativeTests` ran 2 and `GreyCardRetouchParityTests`
passed. `FujifyEngineByteIdentityTests` ran 3/3 and its six hashes
match S33 unchanged. The vendored snapshot matched 736 files and
`greycard_ffi.dll` stayed at fingerprint `40cde2d…` (no rebuild).

Coverage check and gate record, 2026-12-06, after the C2a camera recipe
schema merge: branch `feat/camera-recipe-schema` (commits `04a869b`,
`146312c`), merged as `2397428` on top of `4ff4c64`. The branch adds ten
camera-only no-op fields to `RawEditParameters` (`Tonality`, `Flash`,
`Bloom`, `SoftLight`, `Dispersion`, `AddedNoise`, `LowRes`,
`SrgbSharpness`, `LutOverdrive`, `SkinAdjustment`), zeroes them in
`ResetAdjustments`, and adds `RecipeSchemaNoOpTests` (4 cases) plus
`CameraRecipeRoundTripTests` (2 cases); no engine, mapper, UI or native
source changed. The ten fields are camera-engine-only — never sent to an
editor render engine, as `RecipeSchemaNoOpTests` shows with a
byte-identical `GreyCardEditMapper.ToJson` under perturbation — so
`RenderEngineControlSupportTests.CatalogCoversEverySettableEditField`
exempts exactly those ten names rather than adding an editor control
group. The first `-All` run at `2397428` was green (99 classes, 766.0 s,
exit 0), but the unrelated initial-preview merge `38ce59e` landed
mid-run, so the recorded gate is a clean re-run on that integrated code
tip (the docs-only `9941006` landed during the run and touches only this
file). Command `pwsh scripts/run-tests-batched.ps1 -All`: 100 class runs
in 690.7 s, exit 0, 0 failures; 883 cases, 872 passed, 11 skipped (the
visual-inspection `[Fact(Skip)]` cases). Both new classes passed
(`RecipeSchemaNoOpTests` 4, `CameraRecipeRoundTripTests` 2),
`RenderEngineControlSupportTests` passed with the exemption, and
`SpotViewContractTests` passed 57 under per-class batching. The native
category ran 42 cases, 0 skipped; `FujifyEngineByteIdentityTests` ran
3/3 with the six SHA-256 hashes matching the `M2_MASKS.md` baseline
unchanged. The `wip/engine-switch` merge-tree dry-check was clean before
(`3e553a0…`) and after (`950e1ad…`) the merge.

Coverage check and gate record, 2026-12-07, after the retouch latency
merge: branch `perf/retouch-latency` (`8c6c1d3`, `06ddd1d`, `814e1d6`,
`fa5fc3a`), merged as `96587c2` on top of `8c75b84`, C# and docs only.
The branch adds `PhotoEditorRetouchRenderQueueTests` (Fast, 1 case:
five quick spot edits reach the engine once in flight and once for the
latest state, the old bitmap stays and `IsRetouchRefining` is set) and
`GreyCardRetouchLatencyTests` (Study, 1 case; 30.1 MP Canon-5D-Mark-IV
timings). The full gate (`-All`) ran 102 class runs in 871.7 s, exit 0,
0 failures; 885 cases, 874 passed, 11 skipped (the visual-inspection
`[Fact(Skip)]` cases). `PhotoEditorInitialPreviewTests` ran 12,
`SpotViewContractTests` 57, `GreyCardRetouchViewNativeTests` 6 with the
real D60 bodies, `GreyCardRetouchParityTests` 2,
`GreyCardRetouchNativeTests` 2, and `FujifyEngineByteIdentityTests`
3/3 with the six hashes matching S33 unchanged. The native category
ran 42 cases, 0 skipped. Snapshot 736 files and DLL fingerprint
`40cde2d…` unchanged (no Rust change). The `wip/engine-switch`
merge-tree dry-check is clean (`5a3b4649…`).

Coverage check and gate record, 2026-12-07, after the C2b camera recipe
correspondence merge: branch `feat/camera-recipe-mapper` (commit
`98a7524`), merged as `61d98a7` on top of `96587c2` and recorded on the
integrated tip `e415692` (the docs-only retouch gate record landed on top
during the first gate run). The branch adds only two files:
`Fujify/Services/Camera/PhotonRecipeMapper.cs` — the Photon
`ColorRecipeParams` (76 fields) and `EffectParams` (11 fields) schema
records, public unit constants, pure conversion helpers, and
`FromPhoton`/`ToPhoton` with effects-over-recipe precedence, legacy
halation zeroing, Cyan→Aqua band mapping and primary-lightness skip; the
Apache-2.0 schema is reimplemented clean-room with no upstream source
copied — and `PhotonRecipeMapperTests.cs` (Fast, 18 cases). No engine,
GreyCard mapper, native or UI source changed. Because the branch was
behind master, `git diff master` lists the concurrent retouch-perf files
as deletions; that is a behind-branch tree artifact, and the 3-way merge
retained them all — the first-parent diff is exactly the two added camera
files. The first `-All` run at `61d98a7` failed
`PhotoEditorRetouchRenderQueueTests` and was discarded because `e415692`
landed mid-run; the clean re-run on `e415692` was green. Command
`pwsh scripts/run-tests-batched.ps1 -All`: 103 class runs in 837.9 s,
exit 0, 0 failures; 903 cases (885 at the retouch gate plus the 18 new),
892 passed, 11 skipped (the visual-inspection `[Fact(Skip)]` cases).
`PhotonRecipeMapperTests` ran 18/18; `PhotoEditorRetouchRenderQueueTests`
and `GreyCardRetouchLatencyTests` were retained and passed;
`SpotViewContractTests` passed 57 under per-class batching; the native
category ran 42 cases, 0 skipped; `FujifyEngineByteIdentityTests` ran
3/3 with the six SHA-256 hashes matching the `M2_MASKS.md` baseline
unchanged. The `wip/engine-switch` × `master` merge-tree dry-check was
clean before (`5a3b4649…`) and the `master` × branch dry-check was clean
(`6970a644…`); the post-merge `wip/engine-switch` × `master` dry-check was
clean (`fa1bccd6…`).

Coverage check and gate record, 2026-12-07, after the C3a PNG LUT import
merge: branch `feat/camera-lut-png` (commit `e76e1ab`), merged as
`84bca3ba` on top of `6a1a6cd`; the main tree did not move during the
branch, so the integrated tip is `84bca3ba` and no concurrent merge had
to be re-gated. The branch adds `Fujify/Services/PhotoEditor/PngLutParser.cs`
— HALD CLUT and unwrapped-cube PNG decode with SkiaSharp mapped into
`LutCube3D`; the layout math is an independent C# implementation of the
Apache-2.0 Photon Camera `LutConverter.kt`, pinned at v1.29.2.3 / 666fb29
per `docs/camera-photon/PORT_PLAN.md` — and `LutImportPngTests.cs`
(Fast, 8 cases), a 12-line PNG branch in
`OfficialLutService.ImportCustomLutFile` that serializes the decoded
grid to the existing `.cube` text storage (the `.cube` import path still
stores the source bytes verbatim; the storage schema, `LoadCustomLut`
and `DeleteCustomLut` are unchanged), and a one-line `.png` file-filter
change in `DialogService`. No `PhotoEditorViewModel*` /
`PhotoEditorView.axaml`, engine, GreyCard mapper, native or camera
renderer source changed; the live camera consumes an imported PNG LUT
through the unchanged custom-LUT id path. This is smoke-only; the full
`-All` gate is at the next milestone. Tier-1 smoke: the Debug win-x64
app and Release test builds both at 0 warnings; filter
`FullyQualifiedName~LutImportPngTests|FullyQualifiedName~OfficialLut|FullyQualifiedName~CustomLut|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 44 tests in 10.6 s, exit 0, 44 passed, 0 failed — PNG import 8/8
(HALD 4 identity and lattice order, unwrapped cube detected by content,
`.cube` byte-for-byte storage, unsupported layouts), the existing LUT
classes and the native GreyCard custom-LUT tests retained and green,
and `FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes
matching the `M2_MASKS.md` baseline unchanged. Merge-tree dry-checks:
`wip/engine-switch` × `master` clean (`e71e6a4b…`) and `master` ×
`feat/camera-lut-png` clean (`a417c9f7…`).

Coverage check and gate record, 2026-12-07, after the C3b Adobe .xmp LUT
import merge: branch `feat/camera-lut-xmp` (commit `b9c6f14`), merged as
`5e21e31` on top of `e036a66`; the main tree did not move during the
branch, so the integrated tip is `5e21e31` and no concurrent merge had
to be re-gated. The branch adds `Fujify/Services/PhotoEditor/XmpLutParser.cs`
— the BTT_RGB_TABLE version 1 payload found in Adobe camera-raw-settings
`.xmp` files: the `crs:Table_*` attribute (selected through `crs:RGBTable`
or the first table attribute), Adobe's custom base85 alphabet, zlib
inflate, and the per-channel uint16 samples with the division-dependent
no-op ramp mapped into `LutCube3D`; the decode is an independent C#
implementation of the Apache-2.0 Photon Camera `XmpLutParser.kt`, pinned
at v1.29.2.3 / 666fb29 per `docs/camera-photon/PORT_PLAN.md` — and
`LutImportXmpTests.cs` (Fast, 18 cases), a 5-line `.xmp` branch in
`OfficialLutService.ImportCustomLutFile` (extension or content detection)
that serializes the decoded grid to the existing `.cube` text storage
while `.xmp` files without a table are rejected with the preset-import
hint (the `.cube` import path still stores the source bytes verbatim; the
storage schema, `LoadCustomLut` and `DeleteCustomLut` are unchanged), and
a one-line `.xmp` file-filter change in `DialogService`. No
`PhotoEditorViewModel*` / `PhotoEditorView.axaml`, engine, GreyCard
mapper, native or camera renderer source changed; the live camera
consumes an imported XMP LUT through the unchanged custom-LUT id path.
This is smoke-only; the full `-All` gate is at the next milestone. Tier-1
smoke: the Debug win-x64 app and Release test builds both at 0 warnings;
filter
`FullyQualifiedName~LutImportXmpTests|FullyQualifiedName~LutImportPngTests|FullyQualifiedName~OfficialLut|FullyQualifiedName~CustomLut|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 62 tests in 8 s, exit 0, 62 passed, 0 failed — XMP import 18/18
(base85 vectors and roundtrip, identity lattice and title, stored `.cube`
re-parse, content detection, table fallback, no-table rejection, invalid
XML, non-RGB table type, `.cube` byte-for-byte storage, PNG regression),
the prior 44 LUT cases retained and green, and
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes matching
the `M2_MASKS.md` baseline unchanged. Merge-tree dry-checks:
`wip/engine-switch` × `master` clean (`3786c1ab…`) and `master` ×
`feat/camera-lut-xmp` clean (`972aa149…`).

Coverage check and gate record, 2026-12-07, after the C4a camera UI Tint +
Grain Size merge: branch `feat/camera-ui-tint` (commit `9402250`), merged as
`f52e8ee` on top of `d0331aa`; the main tree did not move during the branch,
so the integrated tip is `f52e8ee` (tree `b619122a…`, identical to the gated
branch tree and to the merge-tree dry-check) and no concurrent merge had to
be re-gated. The branch is UI/VM plumbing only: `PhotoCameraViewModel` gains
a `Tint` property (clamped -100..100, `BakeRecipe`, mirroring the WB setters)
and a `GrainSize` property with `SetGrainSizeCommand` / `IsGrainSizeSmall` /
`IsGrainSizeLarge` feeding the existing `RawEditParameters.GrainSize` used by
the capture JPEG grain path
(`RealTimeFilmPreviewRenderer.ApplyRecipeToJpegFileAsync`); the existing
Grain Off/Weak/Strong control is unchanged. `PhotoCameraView.axaml` adds a
Tint slider (new full-width row in the WB/tonal grid) and a Small/Large grain
size pill row; `RaiseAllRecipeBindings` raises the new properties. No
Sharpness/Clarity/NR/Color-Chrome widgets were added, and no render math,
renderer, photo-editor VM/view, engine, GreyCard mapper, native/ABI or
data-format code changed. New localization keys `EditorTint`,
`EditorGrainSize`, `EditorGrainSmall`, `EditorGrainLarge` are present in all
twelve language dictionaries (English, fr, es, de in `LocalizationManager.cs`
plus the eight satellite files). This is smoke-only; the full `-All` gate is
at the next milestone. Tier-1 smoke: the Debug win-x64 app and Release test
builds both at 0 warnings; filter
`FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~ObsidianGlassMobileUiTests|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 26 tests in 3 s, exit 0, 26 passed, 0 failed;
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes matching the
`M2_MASKS.md` baseline unchanged. Merge-tree dry-checks: `wip/engine-switch` ×
`master` clean (`f9e20e93…`) and `master` × `feat/camera-ui-tint` clean
(`b619122a…`).

Coverage check and gate record, 2026-12-07, after the C4b camera CPU pointwise
batch: branch `feat/camera-c4b` (commit `a68c061`), merged as `1f0dafb` on top
of `8faf904`; the main tree did not move during the branch, so the integrated
tip is `1f0dafb` (tree `590e1789…`, identical to the gated branch tree and to
the merge-tree dry-check) and no concurrent merge had to be re-gated. The
branch replaces the luma-slope contrast with Photon's normalized algebraic
sigmoid and fuses three-way shadow/midtone/highlight grading plus the OkLab
8-band LCH mixer and CIE-Lab skin classifier into the 33^3 composite cube
after the film LUT (contrast → tone sliders → saturation → LCH → grading →
bleach/fade); the tetrahedral CPU path, GPU payload and GL viewfinder are
untouched (GL parity is C4c). Neutral settings are an exact no-op: a golden
SHA-256 of the Neutral composite cube (`ee835f01…805f54a`, recorded from the
pre-batch bake) is asserted in `Fujify.Tests/CameraRenderParityTests.cs`.
Attribution per upstream GREEN path (ContrastShader, ThreeWayColorGradingShader,
ColorRecipeGl consulted for stage order only, PreviewColorShaderModules LCH) is
added to the Photon section of `THIRD_PARTY_NOTICES.md`; the host and
non-pointwise branches are not ported. This is smoke-only; the full `-All` gate
is at the next milestone. Tier-1 smoke: the Debug win-x64 app and Release test
builds both at 0 warnings; filter
`FullyQualifiedName~CameraRenderParityTests|FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~PhotonRecipeMapperTests|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 44 tests in 2 s, exit 0, 44 passed, 0 failed (9 new camera parity cases);
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes matching the
`M2_MASKS.md` baseline unchanged (editor untouched). Merge-tree dry-checks:
`wip/engine-switch` × `master` clean (`83c45c10…`) and `master` ×
`feat/camera-c4b` clean (`590e1789…`).

Coverage check and gate record, 2026-12-07, after the C4c camera GL viewfinder
parity merge: branch `feat/camera-c4c` (commit `c88f643`), merged as `03aa90f`
on top of `584e00c`; the main tree did not move during the branch, so the
integrated tip is `03aa90f` (tree `f55f825f…`, identical to the gated branch
tree and to the merge-tree dry-check) and no concurrent merge had to be
re-gated. The Android ES2 viewfinder now samples the same 33^3 composite cube
that the CPU bake feeds to capture (`UpdateLutAndOpticalParams` is
authoritative; the GL view ignores the payload LUT/tone fields because those
stages are already fused into the cube), so the C4b contrast sigmoid,
three-way grading, LCH/skin and the tone/curve/saturation/bleach/fade stages
reach live preview unchanged. The dead uniform pipeline (direct LUT modes,
tone/colour/bleach/fade uniforms, curve texture) was removed from the shader:
fragment uniforms are down to 8 vectors (2 samplers + 6), below the ES2 floor
of 16, with zero new uniforms. CPU/GL parity is asserted headlessly by
mirroring the half-float atlas pack and `sampleLut3D` math in
`Fujify.Tests/CameraRenderParityTests.cs` (3 new cases: contrast, grading,
LCH+skin) within half-float quantization tolerance; GL runtime and the
on-device uniform budget remain device-only checks. Attribution notes the
CPU/GL split in the Photon section of `THIRD_PARTY_NOTICES.md`; no upstream
GLSL was copied. This is smoke-only; the full `-All` gate is at the next
milestone. Tier-1 smoke: the Debug win-x64 app and the Android head compile
target both at 0 warnings (the full APK build keeps the three pre-existing
XA4301 duplicate-native-lib packaging notices); filter
`FullyQualifiedName~CameraRenderParityTests|FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~PhotonRecipeMapperTests|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 47 tests in 1 s, exit 0, 47 passed, 0 failed (44 prior + 3 new GL-parity
cases); `FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes
matching the `M2_MASKS.md` baseline unchanged (editor untouched). Merge-tree
dry-checks: `wip/engine-switch` × `master` clean (`95a5a026…`) and `master` ×
`feat/camera-c4c` clean (`f55f825f…`).

Coverage check and gate record, 2026-12-07, after the C4d camera flash and
sharpness merge: branch `feat/camera-c4d` (commit `366e95b`), merged as
`3af1c62` on top of `0b47d29`. Master moved during the branch (concurrent
`merge(perf)` retouch dirty-region / GreyCard ABI 9); the 3-way merge
retained all concurrent files (GreyCard native patches, retouch preview VM,
engine), the merged tree is `8349bcf5…` identical to the `master` ×
`feat/camera-c4d` dry-check, and Tier-1 was re-run on the integrated tip.
The CPU capture pixel pass (`ApplyToPreviewBgra`, shared with
`ApplyRecipeToJpegFileAsync`) and the Android ES2 viewfinder now both run
two post-cube display stages, flash before sharpness: DirectFlash is a
position-dependent radial axial-flash brightening (aspect-aware falloff
normalized to the frame corner, boost scaled by remaining headroom so
highlights converge to white without clipping, no neighbour taps);
sRGB sharpness is a signed 4-neighbour cross unsharp (positive sharpens,
negative softens toward the local average, clamped to gamut), distinct
from GreyCardSharpenAmount and legacy Sharpness. GL uses the single
existing pass with 5 taps (4 neighbours plus center, each cube-sampled);
no second pass. Strengths are injected into the GLSL from the shared
`CameraDisplayOperators` constants (`FlashMaxBoost`, `SrgbSharpnessGain`,
`SrgbSharpnessTapScale`), so CPU and GL cannot drift. Fragment uniforms
are 10 vectors (2 samplers + 8: uTexelSize, uLutDim, and six scalars
including uFlash/uSharpness), below the ES2 floor of 16; a device that
still fails to link falls back to the existing software path, skipping
sharpness, instead of running a failing program. Neutral settings remain
byte-identical: the golden Neutral cube hash (`ee835f01…805f54a`) still
passes, and the six default-engine hashes match the S14 values in
`M2_MASKS.md` unchanged. Fourteen new C4d cases in
`Fujify.Tests/CameraRenderParityTests.cs` cover flash no-op, radial profile
on 4:3 and 16:9, extreme/headroom safety, signed and monotone sharpness,
gamut safety, and a headless CPU/GL math-consistency mirror (half-float
atlas + flash + 5-tap sharpness). Attribution for DirectFlashShader.kt and
SrgbSharpnessShader.kt (Kotlin→C#/ES2 adaptation, CPU/GL split, omitted
branches) is added to the Photon section of `THIRD_PARTY_NOTICES.md`; no
upstream GLSL was copied. This is smoke-only; the full `-All` gate is at
the next milestone. Tier-1 smoke: the Debug win-x64 app rebuilt at 0
warnings and the Android head at 0 errors (three pre-existing XA4301
duplicate-native-lib packaging notices); filter
`FullyQualifiedName~CameraRenderParityTests|FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~PhotonRecipeMapperTests|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 61 tests, exit 0, 61 passed, 0 failed (47 prior + 14 new C4d cases) both
on the branch and again on the integrated tip. Merge-tree dry-checks:
`wip/engine-switch` × `master` clean (`52891def…`) and `master` ×
`feat/camera-c4d` clean (`8349bcf5…`). Device-only checks remain: GL
runtime on the ES2 floor, sharpness tap cost/thermal on a long session,
video frames, low-end shader compile, plus owner visual checks (edge
chart, 4:3 vs 16:9, front/back, flash aspect).

Coverage check and gate record, 2026-12-07, after the dirty-region
retouch merge (S43): branch `perf/retouch-dirty-region` (commits
`8c98097`, `f85242b`, `1cfec68`), merged as `0b47d29` on top of
`fc2a784`, with the C ABI bump to 9 explicitly approved. Master moved
during the merge: C4d merged as `3af1c62` on top of `0b47d29` and its
docs `68e746b` followed; the integrated tip also carries the Android
budget `5eb7a73`. The 3-way merge retained both sides; no file
overlapped between the branch and the C3/C4 gains (the branch touches
the PhotoEditor retouch VM/engine, the GreyCard native/FFI and its
docs; master's gains were camera/LUT/localization and `TESTING.md`).

The branch keeps the whole-frame develop before the retouch, its L*
plane and the chosen heal sources on the open GreyCard image; a spot
add/move/resize/opacity/toggle/delete serves only its dirty rectangle
through `gc_preview_region`, composites into the same BGRA bitmap, and
one idle whole-frame render closes any difference. The vendored
sharpen/retouch additions are recorded in patch 0023; `GC_ABI_VERSION`
is 9 and adds `gc_preview_region` and `gc_retouch_cache_clear`. The C#
binding and the ABI check expect 9. `FINGERPRINT.txt` is
`f3e7e16bf23da27f7c483c406217e3868f2762cb299ff642a23cd126677d79bd`
and `VENDORED_SNAPSHOT.sha256` matches 737 files; `greycard_ffi.dll`
was rebuilt with `scripts/build-greycard-ffi.ps1`, and both the
snapshot and FFI checks pass.

This is smoke-only; the full `-All` gate is at the next milestone.
Tier-1 smoke plus the touched classes: 18 class runs in 58.8 s, exit
0, 182 tests, 182 passed, 0 failed, 0 skipped. The camera smoke filter
covered 61 cases (`CameraRenderParityTests` 26, `CameraModeFixTests`
14, `PhotonRecipeMapperTests` 18, `FujifyEngineByteIdentityTests` 3).
The touched set ran `GreyCardRetouchRegionParityTests` 2,
`PhotoEditorRetouchRegionVmTests` 1, `GreyCardRetouchParityTests` 2,
`GreyCardRetouchNativeTests` 2, `GreyCardRetouchViewNativeTests` 6,
`GreyCardMaskRenderTests` 1, `GreyCardOpticalNativeTests` 7,
`SpotViewContractTests` 57, `PhotoEditorInitialPreviewTests` 12,
`GreyCardMaskTests` 6, `GreyCardMaskConverterTests` 6,
`PhotoEditorRetouchRenderQueueTests` 1, `GreyCardRetouchMapperTests`
12 and `PhotoEditorRetouchVmTests` 6. The native classes ran their 21
cases with 0 skipped (checked per class: region parity 2, region VM 1,
retouch parity 2, retouch native 2, view native 6, mask render 1,
optical 7) with `test_files/` present. The Debug win-x64 app and the
Release test project built at 0 warnings. The six default-engine
hashes match the S33/S14 baseline in `M2_MASKS.md` unchanged: D60
neutral `662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2
`21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`. The
`wip/engine-switch` × `master` merge-tree dry-check on the code tip
before this docs commit was clean (`35e42aad…`).

Android budget: `RenderEngineFactory` previously passed no budget, so
the native 512 MiB default applied on every platform and a 30 MP phone
frame would hold the ~480 MB pre-retouch base plus L* plane. The budget
is configurable through `GreyCardRenderEngine(interactiveDetailBudgetBytes)`
and `gc_set_detail_budget`; commit `5eb7a73` sets 192 MiB on Android
(about a 12 MP frame at the rail's 16 bytes a pixel) and leaves the
desktop at the native 512 MiB default and iOS unchanged. A larger
phone RAW opens reduced (~16.7 MP under the existing 12 B/px S22 rule)
and the region rail is refused rather than admitted over budget.
Device-only checks remain: the Android retouch preview and bitmap
update with spots on a real phone after rebuilding the .so files with
`scripts/build-greycard-ffi-android.ps1` (ABI 9), plus the desktop
visual spot edit at fit and zoom.

Coverage check and gate record, 2026-12-07, after the C4e camera
soft-light diffusion merge: branch `feat/camera-c4e` (commit `2d1409a`),
merged as `927b25b` on top of `d56a444`. Master did not move during the
branch, so nothing concurrent needed 3-way handling; the merged tree is
`04b05765…` identical to the `master` × `feat/camera-c4e` dry-check.
Step 0 re-verified before any code: `scripts/check-greycard-snapshot.ps1`
matches 737 files at `d56a444`, whose committed manifests already list
patch 0023 (refreshed by the retouch gate); no duplicate manifest commit
was needed. The CPU capture pixel pass (`ApplyToPreviewBgra`, shared
with `ApplyRecipeToJpegFileAsync`) and the Android ES2 viewfinder now run
soft light (our name for the screen-blend diffusion): SoftLight 0..100
maps to 0..1, a blurred copy of the display frame is screen-blended with
the original, and 0 remains an exact no-op. The blur runs on a reduced
working copy at a fixed working long edge (480, or the source long edge
when smaller; shared `SoftLightWorkingSize`), a separable 9-tap Gaussian
with normalized-coordinate taps clamped at the frame edge; strength
scales the screen mix (0.42, 0.75), adds a luma lift (0.025) and softens
display contrast (0.05). CPU order is cube, direct flash, sRGB sharpness,
soft light; the capture export's HDF/halation and grain stay after it.
GL is a new multi-pass: cube+flash+sharpness target, horizontal 2.8x
blur at the working size, vertical 2.0x blur, then a full-size
screen-blend composite into a second output texture drawn by Skia;
RGBA8 intermediates replace the upstream RGBA16F targets. Two new
programs use 2 and 3 uniform vectors (blur: sampler + vec2; composite:
2 samplers + float), and the existing single-pass program stays at 10
vectors, all below the ES2 floor of 16. Video recording reuses the same
passes with its own video-sized targets and composites straight to the
encoder surface; if either program or a target cannot be created the
viewfinder degrades to the existing single pass, skipping soft light,
rather than running a failing program. Strengths, taps and composite
constants are injected into the GLSL from the shared
`CameraDisplayOperators` values, so CPU and GL cannot drift. Neutral
settings remain byte-identical: the golden Neutral cube hash
(`ee835f01…805f54a`) still passes, a new SoftLight=0 frame golden
(`800c4a0e…`) equals the neutral pass output, and the six
default-engine hashes match the S14 values in `M2_MASKS.md` unchanged.
Nine new C4e cases in `Fujify.Tests/CameraRenderParityTests.cs` cover
the zero no-op and its frame golden hash, glow direction (lift of dark
neighbours, edge step softening, and a far corner matching a uniform
black frame's non-spatial contrast term), strength monotonicity, working
resolution stability across 576 and 1152 long edges, gamut/alpha safety
at full strength, and a headless CPU/GL multi-pass math mirror with
RGBA8 re-quantization at 30/60/100. Attribution for `SoftLightGl.kt`
with the blur/composite shaders in `Shaders.kt` (Kotlin→C#/ES2
adaptation, multi-pass split, RGBA8 targets, omitted HDF branches) is
added to the Photon section of `THIRD_PARTY_NOTICES.md`; no upstream
GLSL or Kotlin was copied. This is smoke-only; the full `-All` gate is
at the next milestone. Tier-1 smoke: the Debug win-x64 app rebuilt at 0
warnings and the Android head at 0 errors (three pre-existing XA4301
duplicate-native-lib packaging notices); filter
`FullyQualifiedName~CameraRenderParityTests|FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~PhotonRecipeMapperTests|FullyQualifiedName~FujifyEngineByteIdentityTests`
ran 70 tests, exit 0, 70 passed, 0 failed (61 prior + 9 new C4e cases)
both on the branch and again on the integrated tip. Merge-tree
dry-checks: `wip/engine-switch` × `master` clean (`ce4934dc…`) and
`master` × `feat/camera-c4e` clean (`04b05765…`). Device-only checks
remain: GL runtime for the multi-pass on the ES2 floor, low-end
FBO/shader compile, video frames, thermal cost on a long session, plus
owner visual checks (glow look, 4:3 vs 16:9, front/back, edge cases).

Coverage check and gate record, 2026-12-07, after the live engine switch
merge (S44): branch `feat/engine-switch` (commits `85a881c`, `6726db3`;
master merges `d967824` and `1cc9d28`), merged as `84a049c` on top of
`4d72c7d`, and the merge applied cleanly. The branch adds the editor
header's segmented Fujify/GreyCard buttons, `SwitchRenderEngineCommand`
with the `RenderEngineFactoryOverride` test hook, the control-support
notifications for masks, retouch, LCP import and the fallback
properties, and `_decodeTask` tracking so a live switch drains the
decode and the whole-frame retouch settle before disposing the old
native engine. It adds four status keys to all twelve languages,
`PhotoEditorEngineSwitchTests` (Fast, five cases) and
`docs/engine-swap/S44_ENGINE_SWITCH.md`. The switch only writes
`EditorRenderEngine` on a user click, so the default engine is
unchanged: `FujifyEngineByteIdentityTests` ran 3/3 with the six
SHA-256 hashes matching the `M2_MASKS.md` baseline unchanged (D60
neutral `662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2
`21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`). This is smoke-only;
the full `-All` gate is at the next milestone. Tier-1 smoke on the
integrated tip: the Debug win-x64 app and the Release test project both
at 0 warnings; filter
`PhotoEditorEngineSwitchTests|RenderEngineControlSupportTests|RenderEngineSeamTests|PhotoEditorTests|MultilingualLocalizationTests|CameraRenderParityTests|CameraModeFixTests|PhotonRecipeMapperTests|FujifyEngineByteIdentityTests`
ran 208 tests in 14 s, exit 0, 0 failed (the five switch cases and the
nine C4e SoftLight parity cases included).
`PhotoEditorInitialPreviewTests` 12/12 and
`PhotoEditorRetouchRenderQueueTests` 1/1 pass in isolation; a
single-process mix of the retouch, viewport-host, initial-preview,
optical and contract classes shows 11 order-dependent failures that are
identical on untouched `4d72c7d` (the official runner keeps one class
per process). Manual checks remain: switching with a photo open both
ways, during a spot drag or zoom render, during the first decode, after
a restart, and with the GreyCard DLL absent.

Milestone gate record, 2026-12-07, C4 camera core. This is the first full
gate since the ABI 9 bump (`f85242b`, merged `0b47d29`) set
`GreyCardNative.AbiVersion = 9`; it was blocked by three deterministic
viewport-test failures that still pinned ABI 8. Branch `fix/abi9-viewport`
(commit `780f281`) repairs only the two test files: the viewport-status
case now asserts `AbiVersion >= 8` (the two status codes stay pinned at
8/9, they are not the ABI), and the two viewport cases assert
`gc_abi_version() == GreyCardNative.AbiVersion` plus `>= 8`, so a stale
DLL still fails while a healthy ABI bump does not. The fix merged
`--no-ff` as `2b1e6e5` on top of `53d3757`; the integrated tip is
`2b1e6e5` (tree `92d2cc88…`), byte-identical to the `wip/engine-switch` ×
`master` merge-tree (`92d2cc88…`, `wip/engine-switch` at `c526041`,
already fully merged) and the tree did not move during the gate.
`pwsh scripts/run-tests-batched.ps1 -All` exited 0: 109 class runs in
695.0 s, 972 discovered cases, 961 passed, 0 failed, 11 skipped (the
static visual-inspection skips: 7 `ScreenshotVerificationTests`, 3
`WindowDecorationsTests`, 1 `RightSidebarScrollTests`). The native
category ran 45 cases across 16 classes with 0 skipped, and all 25 Study
classes executed for real (ground truth 35.1 s, retouch latency 31.5 s,
viewport host/split timing 24.9 s / 21.0 s). `SpotViewContractTests` is
green under the per-class batching, as is the retouch render queue.
`FujifyEngineByteIdentityTests` ran 3/3 with the six SHA-256 hashes
matching the `M2_MASKS.md` baseline unchanged (D60 neutral `662813…` /
flog2 `5cb590…`, X-T4 neutral `828811…` / flog2 `21cb9a…`, Z6 neutral
`8094dc…` / flog2 `4cc202…`). A first attempt was discarded: an external
solution-wide clean removed the test project's `bin/obj` at the
light→heavy phase boundary, aborting `FeatureEnhancementsTests` with
MSB4019 and leaving the heavy phase unexecuted; the gate above re-ran on
the settled tip. C4a–e: camera UI Tint + Grain Size, CPU pointwise
operators, GL viewfinder parity, flash + sharpness, and SoftLight.
C4f/g (Local Laplacian) and C4h (65³ LUT) remain deferred pending the
owner's on-device check.

Smoke-only gate record, 2026-12-07, C4-UI2 camera UI exposure. Branch
`feat/camera-ui2` (commit `e4c9228`) from master `870abe5` exposes the
three camera controls whose render math landed in C4d/e: Flash effect
(0..100, axial flash look, distinct from the hardware flash toggle),
Soft light (0..100), and sRGB Sharpness (-100..100, display sharpen,
not the editor's Fuji Sharpness). VM setters mirror the Tint clamp →
recipe write → BakeRecipe pattern and are added to
`RaiseAllRecipeBindings`; the camera panel gains two slider rows plus a
full-width Sharpness row. The hardcoded grain Off/Weak/Strong pill labels
are now localized, and six new keys (grain pills, flash effect, soft
light, sRGB sharpness) exist in all 12 dictionaries. No renderer, math,
`PhotoEditor*`, native, or ABI changes. `git merge-tree` dry checks for
`master` × `wip/engine-switch` (`c526041`, tree `6483a2de`) and `master`
× `feat/camera-ui2` (tree `eb8685a2`) were clean; the `--no-ff` merge is
`2e16606` and its tree `eb8685a2` is identical to the tested branch tree
(no concurrent merge landed). Tier-1 smoke only, not the full suite:
`dotnet build` of `Fujify` Debug win-x64 and `Fujify.Tests` Release both
0 warnings, 0 errors; the filtered run
(`CameraModeFixTests|ObsidianGlassMobileUiTests|FujifyEngineByteIdentityTests`)
passed 26/26 (14 + 9 + 3) with `FujifyEngineByteIdentityTests` 3/3 and
the six SHA-256 hashes matching the `M2_MASKS.md` baseline unchanged
(D60 neutral `662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` /
flog2 `21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`). Owner's
on-device check remains: the three sliders drive flash radial, softlight
glow, and edge sharpness live, and fit preview vs capture.

Gate record, 2026-12-07, S45 Dynamic range and Camera calibration.
Branch `feat/greycard-tone` (commits `427cb67`, `d8b3e04`, `9828e45`,
`9823c5e`, `721f6a8`), merged as `4e74bab` on top of master `e28ce16`.
The merge applied cleanly; the merged tree `8bbf0413…` is identical to
the pre-merge `master` × `feat/greycard-tone` dry-check, and the
`wip/engine-switch` × `master` dry-check produced the same clean tree
(`8bbf0413…`). The branch adds the continuous GreyCard DR shoulder
(`light.tone.dynamic_range`, 100..400, inherited from the Fujify step
while unset; patch 0024), the seven-slider camera calibration stage
(linear-sRGB matrix and shadow tint conjugated into the working space;
patch 0025), and the supporting catalogue/UI/locale wiring. The S41
optical fields also gain feature levels 14–17 so the census and sidecar
floor are honest; calibration is 19, the shoulder 18.

Native: `cargo test -p greycard-edit` ran 772 tests (763 passed, 9
ignored, 0 failed) including the census, feature-level and floor tests;
`cargo test -p greycard-render s45` ran the 3 DR and 3 calibration
cases; the tone serialization case ran 1/1; the FFI patch regression ran
26/26, including the new 0024/0025 markers. The two stale ABI-8 patch
assertions were repaired to ABI 9. Eight C# Native cases
(`GreyCardOpticalNativeTests` 7, `GreyCardCompareNativeTests` 1)
executed with 0 skipped.

C#: the touched five classes ran 117/117; the 11-class targeted gate
(edit mapper, optical VM, control support, migration notice,
localization, viewport host, engine switch, engine seam,
`PhotoEditorTests`, optical native, compare native) exited 0 in 24.9 s;
the 14-class retouch/mask/optical neighbour smoke exited 0 in 39.8 s.
On the integrated master tip the eight touched classes re-ran at exit 0
in 15.5 s. `FujifyEngineByteIdentityTests` ran 3/3 with the six
SHA-256 hashes matching the `M2_MASKS.md` baseline unchanged: D60
neutral `662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2
`21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`. The vendored
snapshot matched 739 files, `greycard_ffi.dll` was rebuilt with
`scripts/build-greycard-ffi.ps1`, and its fingerprint is
`fffb77c…` at ABI 9. This is a targeted gate, not the full `-All`
release run. Visual checks remain: the GreyCard slider at 100/200/400
and the seven calibration sliders on a high-contrast and a saturated
frame, fit/zoom/export parity, and the compare frame clearing both.

Gate record, 2026-12-07, S46 Point Color.
Branch `feat/greycard-point-color` (commits `23884ef`, `38774f7`,
`43db7a3`, `d157291`, `7b56b34`), fast-forwarded as `7b56b34` on top of
master `be4eb19`. The merged tree `c051acde…` is identical to the
`wip/engine-switch` × `master` dry-check (`c051acde…`, clean). The branch
adds Point Color (`point_color`, level 20; patch 0026) as an OkLCh
targeted stage after the look table, the C# mapper writing active
swatches, the C# range preview, the control-support flip and the
supporting locale/XAML wiring. It also repairs a stale viewport ABI-7
probe and the vendor rebase list, which had stopped at 0021.

Native: `cargo test -p greycard-edit` ran 773 tests (764 passed, 9
ignored, 0 failed); `cargo test -p greycard-render s46` ran 6/6; the FFI
suite ran 80/0 (2 ignored) and the patch regression 27/27, including the
0026 markers. C#: the touched four classes (edit mapper, control
support, range visualizer, byte identity) ran 57/57; the compare-native
case ran 1/1 with an active swatch, its neutral frame matching a fresh
default; the 18-class SMOKE set exited 0 in 34.8 s with the native
classes' 18 cases executed and 0 skipped. `FujifyEngineByteIdentityTests`
kept the six hashes unchanged: D60 neutral `662813…` / flog2 `5cb590…`,
X-T4 neutral `828811…` / flog2 `21cb9a…`, Z6 neutral `8094dc…` / flog2
`4cc202…`. The vendored snapshot matched 740 files, `greycard_ffi.dll`
was rebuilt and verified, and the fingerprint is `07b01889…` at ABI 9.
This is a targeted gate, not the full `-All` release run. Visual checks
remain: picking swatches on saturated fabric, foliage and sky, the
range preview's grey-out and the mask overlay over it, multiple swatches
in list order, compare dropping them, and fit/zoom/export parity.

Gate record, 2026-12-07, release gate at master `0c48b22`.
One full-fledged release gate on the current `master` tip
`0c48b22a5824631f4fc4b45d9bda807560f2451d`, with no fixes made. The
tracked tree was clean at start and end (untracked `PROJECT_HANDOFF.md`,
`cpde_review.txt` and `fuji_samples/` only). An active `Fujify.Android`
Debug build and its MSBuild/compiler servers were present at the start;
that build finished on its own, and `dotnet build-server shutdown` then
left no cargo, rustc, rust-analyzer, dotnet or testhost process. The
vendored snapshot matches 740 files; the lensfun snapshot matches 56
files, 1062 cameras, 1580 lenses and 52 mounts.
`verify-greycard-ffi.ps1` found `Fujify/libs/win-x64/greycard_ffi.dll`
stale or missing, rebuilt it with `build-greycard-ffi.ps1`, and then
matched `FINGERPRINT.txt`
`07b01889300c255d98c61a46ddb7450e341fc1c6b119fd04977a52890b211c58` at
ABI 9.

Native (rustc 1.99.1): `cargo test -p greycard-edit` ran 773 tests
(764 passed, 9 ignored, 0 failed) plus one doc-test pass;
`cargo test -p greycard-render` ran 311 passed, 5 ignored, 0 failed in
the test binaries, with two doc-test targets carrying 1 ignored each;
`cargo test` in `native/greycard_ffi` ran the FFI suite 80 passed /
2 ignored / 0 failed and the patch regression 27/27.

C#: `pwsh scripts/run-tests-batched.ps1 -All` exited 1 in 665.2 s across
110 class runs (41 serial, 69 light at 3 parallel; 991 discovered cases
by `--list-tests`): 977 passed, 3 failed, 11 skipped. The only failure
is `GreyCardDynamicRangeStudyTests` (Study, S32), 3 of its 6 cases:
`GreyCardPreviewDoesNotReadDynamicRange` failed for all three RAWs at
`Assert.Equal(dr100, dr200)` (D60 byte 104 blue 203 -> 202; X-T4
position 460 212,209,198 -> 206,203,191; Z6 position 0
240,245,255 -> 224,231,244). The S32 study asserts the GreyCard preview
is byte-identical at DR 100/200/400, but the S45 dynamic-range merge
(`4e74bab`) deliberately made the GreyCard rail honor
`light.tone.dynamic_range`; the study is stale and the owner is S45
dynamic range, not the default engine. On the previous green full gate
(`2b1e6e5`, C4 milestone, 109 class runs, 0 failures) this class existed
with the same `Study` trait and passed; `2b1e6e5` is an ancestor of both
`4e74bab` and `7b56b34`, so the failure is new to this gate (determined
from history and the recorded gate, not by re-running the old checkout).
The 11 skipped cases are the static visual-inspection stubs:
`ScreenshotVerificationTests` 7 (manual artifact generation; headless
rendering deadlocks and runner path issues), `WindowDecorationsTests` 3
and `RightSidebarScrollTests` 1 (need the headless platform runner in
Avalonia 12). No native case was skipped: the DLL and `test_files/` were
present.

`FujifyEngineByteIdentityTests` ran 3/3 and the six SHA-256 hashes
match S33/S14 byte-for-byte: D60 neutral `662813…` / flog2 `5cb590…`,
X-T4 neutral `828811…` / flog2 `21cb9a…`, Z6 neutral `8094dc…` / flog2
`4cc202…`. The `wip/engine-switch` × `master` merge-tree dry check is
clean (tree `d0096bad…`, no conflicts), taken before this docs commit.

Gate record, 2026-12-07, GreyCard FFI platform builds.
Branch `feat/greycard-platforms` from master `239e326`; commits
`8a3276d` (iOS static load, fallback names the RID), `e577cb8` (CI
workflow and fetch helper), `77262a5` (Linux mask-test tolerance,
Windows ARM64 C env), `2a4ba3d` (viewport plan test follows the host
adapter). The required jobs build and verify win-x64, win-arm64,
linux-x64, macOS arm64/x64/universal, iOS device/simulator static
libraries, and the xcframework. Fingerprint
`8b4f641a55894f6ddb347f9c2e0450879b886213e7b34edd766776c4560fa3ce`
at ABI 9; the vendored snapshot matches 740 files. Every artifact passed
`scripts/ci/verify-greycard-library.py` (exports, embedded fingerprint,
and host load where the runner can load it), and
`scripts/fetch-greycard-ci-artifacts.ps1 -RunId 47866678220` re-verified
the downloaded libraries and left them git-ignored.

CI iterations (workflow `.github/workflows/greycard-ffi-platforms.yml`,
runners `ubuntu-24.04`/`macos-15`/`windows-2025`, Rust `1.99.1`):
run `47855565383` failed Linux at
`preview::tests::two_masks_of_a_parameter_add_up_like_one` (1e-6 float
boundary) and Windows at lcms2's ARM64 C compile (a raw `cl.exe`
override without INCLUDE/LIB); run `47858524689` was green on Linux and
Windows but failed the macOS viewport plan test, which assumed a
discrete adapter past the 26 MP integrated source cap; run `47866678220`
is green on all three required jobs and is the run recorded here. The
optional `heads` job is non-required: it publishes the macOS head (the
dylib lands at `publish/osx-arm64/libs/osx-arm64/`, also reproduced
locally) and then fails on the iOS head's pre-existing
`IOSCameraService`/`IMobileCameraService` drift, which is unrelated to
the GreyCard packaging.

Local: `Fujify.Tests` 16/16 for the resolver, engine-switch fallback and
`FujifyEngineByteIdentityTests` (six hashes unchanged); host
`cargo check -D warnings` clean; the release `preview` and `viewport`
tests pass; the rebuilt win-x64 library matches the fingerprint above.
Not verified: loading win-arm64 on Windows ARM64 hardware, a Linux
desktop session, a real Mac, and an iPhone/simulator; linux-arm64 was
not built because fontique's fontconfig headers and lcms2 need an arm64
cross sysroot, so it is not cheap.

Smoke-only gate record, 2026-12-07, C4fg Local Laplacian. Branch
`feat/camera-laplacian` (commit `7eac97e`) from master `0c48b22`,
merged as `a999c05` ("Merge branch 'master' into feat/camera-laplacian").
The camera highlights/shadows lift after the composite cube becomes a
spatial log2-luminance pyramid: the CPU capture pass and the ES2
viewfinder share the `CameraLocalTone` constants and math
(`Fujify/Services/Camera/CameraLocalTone.cs`,
`RealTimeFilmPreviewRenderer.cs`), the GL path builds three levels plus
1x1 stats across ≤16-vec4 programs
(`AndroidCameraPreviewGlView.Tone.cs`, `AndroidCameraPreviewGlView.cs`)
and falls back to the same CPU operator on a cube readback. No native,
ABI, `PhotoEditor*`, or RAW stacker change. Neutral H/S = 0 keeps the
golden cube and frame hashes unchanged. Tier-1 smoke only, not the full
suite: the render-parity class ran 45/45 and the combined smoke filter
61/61; `FujifyEngineByteIdentityTests` ran 3/3 with the six SHA-256
hashes matching the `M2_MASKS.md` baseline unchanged (D60 neutral
`662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2 `21cb9a…`,
Z6 neutral `8094dc…` / flog2 `4cc202…`). The full `-All` gate is at the
next milestone. Owner's on-device check of the H/S lift in the ES2
viewfinder and capture remains.

Smoke-only gate record, 2026-12-07, C6.1 JPEG burst capture contract.
Branch `feat/camera-burst` (commits `b64d185` C4fg docs, `86da3a5`
feature) from master `5c5308f`, merged as `c490a39` on top of master
`e9933b3` (the concurrent test-only S45 dynamic-range study repair,
retained: its file is byte-identical to `e9933b3`). The merge applies
the contract and the Android capture implementation; grading, file
writes, UI, and the trigger are not in this step, and the RAW stacker,
RAW reader, `CaptureRawBurstAsync`, and `PhotoEditor*` are untouched.

Contract: `IMobileCameraService` gains a defaulted
`CaptureJpegBurstAsync(int, CancellationToken)` no-op returning an
empty list, so `IOSCameraService` and `UnsupportedMobileCameraService`
need no implementation; `CameraBurstFrame` carries the source-format
enum (`Yuv420888`, `P010`), width/height, per-plane managed data plus
row/pixel stride, timestamp, and the `CameraBurstAsShot` snapshot (ISO,
exposure ns, neutral RGB, color-correction gains). `MobileCameraCapabilities`
gains `SupportsJpegBurst`, `MaxJpegBurstFrames`, and
`JpegBurstSourceFormat`. Android: YUV_420_888, or P010 on API 31+
when advertised, `ImageReader` sized for 8 frames and added to the
capture session as an optional surface with a burst-free retry; requests
clamp to 1..8 (owner press default 6 at the future caller), AE/AWB lock
only in auto mode when the characteristic is advertised, the first
completed request forms the as-shot snapshot, and an 8 s timeout
returns the frames received. No device run: frame count/rate verification
is deferred to the C6.3 trigger/UI step.

Tier-1 smoke only, not the full suite: `Fujify` Debug win-x64 and
`Fujify.Tests` Release both 0 warnings, 0 errors; `Fujify.Android` Debug
android-arm64 0 errors (4 pre-existing XA4301 packaging warnings: the
three tracked `.so` files plus the local ignored `libgreycard_ffi.so`).
The iOS head does not build in this environment for pre-existing
reasons (`IOSCameraService` has lacked `SetViewfinderHost`,
`LevelAngleChanged`, `UpdatePreviewShader`, `CaptureRawBurstAsync`, and
the video members since `146ce23`; zero local diff), so its compile was
not forced; the new method is default-implemented and a non-implementing
fake compiles in the test project. Filtered run
(`CameraBurstContractTests|CameraModeFixTests|FujifyEngineByteIdentityTests`)
passed 20/20 (3 + 14 + 3), with the six SHA-256 hashes matching the
`M2_MASKS.md` baseline unchanged (D60 neutral `662813…` / flog2
`5cb590…`, X-T4 neutral `828811…` / flog2 `21cb9a…`, Z6 neutral
`8094dc…` / flog2 `4cc202…`). Merge-tree dry checks: `wip/engine-switch`
× `master` clean (tree `56e550f9…`, equal to `e9933b3`'s tree);
`master` × `feat/camera-burst` clean (tree `7c851ae1…`); the actual
merge tree is `7c851ae1…`, identical to the dry run. Next: C6.2 grading
queue/output, then C6.3 hold-to-burst UI.

Smoke-only gate record, 2026-12-07, C6.2 graded JPEG burst processor.
Branch `feat/camera-burst-grading` (commit `3e8cb4e`) from master `d14ff20`,
merged as `98a298d` on top of master `9363ede` (the concurrent GreyCard mask
completion merge; its files are retained and the actual merge tree
`236ed6b…` equals the dry run). This step consumes the existing C6.1
`CameraBurstFrame` planes; Android capture, GL, UI, editor, ABI, GreyCard,
native code, and the RAW stacker are untouched.

`CameraBurstYuvConverter` is a pure row-wise converter to opaque BGRA.
YUV_420_888 defaults to the Android legacy BT.601 full-range matrix; P010
defaults to BT.2020 NCL limited range because C6.1 carries no colour-space
signal (a future signalled HLG transfer is not invented here). P010 10-bit
samples are read from the high bits of little-endian words, range-expanded
from Y=64..940 and C=512+-448, matrixed in float and rounded once to 8-bit;
a plain >>2 is rejected because it would leave limited levels washed out.
Chroma is sampled nearest per 2x2 block using each plane's own row/pixel
stride, covering planar and semi-planar buffers. Black/white stay within
1 LSB and primaries within 2 LSB on the synthetic vectors; on-device
burst-vs-preview colour remains an owner check.

`CameraBurstProcessor` clones the `RawEditParameters` snapshot once, bakes
the composite cube once per burst, then converts, grades, and encodes one
frame at a time with the same post-decode CPU capture path as
`ApplyRecipeToJpegFileAsync` (cube -> Local Laplacian -> flash/sharpness ->
soft light -> optical bloom/halation -> grain -> Skia JPEG). It stages
`FUJI_{group}_{NNN}.jpg` in the output directory, returns the list plus
group id and first-frame main path, and invokes an optional per-frame
callback; gallery registration is deferred to C6.3. No catalog sidecar is
written. The processor owns at most one BGRA frame and returns pooled
buffers; source plane buffers stay caller-owned. A mid-burst recipe
mutation is proven ineffective by test. The renderer gained a prepared-cube
BGRA->JPEG entry point; `ApplyRecipeToJpegFileAsync` now shares the same
post-decode helper with no behaviour change.

Tests: `CameraBurstGradingConverterTests` (5: BT.601 vectors, padded and
pixel-strided planes, BT.2020 vectors, interleaved P010, malformed plane)
and `CameraBurstGradingProcessorTests` (5: per-frame staging/group/main,
frozen recipe, neutral ~ ungraded, exposure lift brightens, one-frame
ownership). Tier-1 smoke only: `Fujify` Debug win-x64 and `Fujify.Tests`
Release 0 warnings; `Fujify.Android` Debug android-arm64 0 errors with the
4 pre-existing XA4301 packaging warnings. Filter
(`CameraBurstGrading|CameraBurstContractTests|CameraRenderParityTests|CameraModeFixTests|FujifyEngineByteIdentityTests`)
ran 75/75, 0 failed, 0 skipped; the six hashes are unchanged (D60 neutral
`662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2 `21cb9a…`, Z6
neutral `8094dc…` / flog2 `4cc202…`). Merge-tree dry checks:
`wip/engine-switch` x `master` clean (`98cd67d…`), `master` x
`feat/camera-burst-grading` clean (`236ed6b…`), equal to the actual merge
tree. Next: C6.3 wires the caller, gallery, and trigger; owner device
checks cover burst JPEG vs preview/still colour and frame count/rate/
memory/thermal.

Android build record, 2026-12-07. The GreyCard FFI is C ABI 9
(`gc_preview_region`, region rail; patches through 0026) at source
fingerprint `26d4ef50…`; the Android `.so` outputs had not been rebuilt
since ABI 8. Toolchain: NDK 27.2.12479018, cargo-ndk 4.1.2, rustc
1.99.1, .NET SDK 10.0.402 with the `android` workload 36.1.2, JDK
17.0.20.1. `pwsh scripts/build-greycard-ffi-android.ps1 -Targets
arm64-v8a,x86_64` produced
`Fujify.Android/libs/arm64-v8a/libgreycard_ffi.so` (15,147,848 bytes)
and `Fujify.Android/libs/x86_64/libgreycard_ffi.so` (17,774,104 bytes),
both git-ignored, in 2m 55s + 2m 21s cold (about 6 min wall; about
2 min warm). The desktop `verify-greycard-ffi.ps1` probe cannot load an
ELF on Windows, so ABI 9 was verified statically with the NDK LLVM
tools: `llvm-nm -D` shows `gc_abi_version`, `gc_build_fingerprint` and
`gc_preview_region`; `llvm-objdump` of `gc_abi_version` is
`mov w0, #0x9` (AArch64) and `movl $0x9, eax` (x86-64); `llvm-strings`
finds the source fingerprint.

`dotnet build Fujify.Android/Fujify.Android.csproj -c Debug
-f net11.0-android36.0` (no `-r`) built one universal Debug APK for
both ABIs at
`Fujify.Android/bin/Debug/net11.0-android36.0/com.ipweb.fujifier-Signed.apk`
(127,684,263 bytes) with `libgreycard_ffi.so` under `lib/arm64-v8a`
and `lib/x86_64`; 0 warnings, 0 errors in 2m 10s warm (3m 59s first).
The explicit `AndroidNativeLibrary Include` items became `Update`
because the SDK's default `**/*.so` glob already includes them; the
duplicate items produced eight XA4301 "APK already contains" warnings,
and the single-ABI `-r android-arm64` CI path is unchanged. The Android
budget `5eb7a73` is unchanged: 192 MiB (201,326,592 bytes) from
`RenderEngineFactory` on Android. `adb devices` listed no device.

Smoke-only gate record, 2026-12-07, C6.3 hold-to-burst trigger and gallery
output. Branch `feat/camera-burst-ui` (commit `97911e6`) from master
`0f84d01`, merged as `fce15a8` on top of master `62a9e79` (the concurrent
Android ABI 9 packaging fix; its `Fujify.Android.csproj` native declarations
and `scripts/build-greycard-ffi-android.ps1` are retained byte-identical).
This step wires the C6.2 processor into the camera UI: a 450 ms shutter hold
starts `CaptureJpegBurstAsync` -> `CameraBurstProcessor` -> per-frame gallery
registration with the first frame as main path, one recipe snapshot frozen
for the whole group, and seven localization keys in all 12 languages. The
trigger is additive, so a short press keeps the still path unchanged. The RAW
stacker, RAW reader, Android capture internals, burst processor internals,
editor (`PhotoEditor*`), GreyCard, native code, and GL are untouched.
`CameraBurstUiTests` (4) covers start-freeze, capture-and-register,
unsupported-capability no-op, and frame-count clamping.

Tier-1 smoke only on the integrated tip, not the full suite: `Fujify` Debug
win-x64 0 warnings, 0 errors; `Fujify.Tests` Release 0 warnings;
`Fujify.Android` Debug android-arm64 0 errors with 0 XA4301 duplicate-native
notices (was 4 pre-existing; the ABI 9 `Update` declarations remove them).
Filter
(`CameraBurstUiTests|CameraBurstContractTests|CameraRenderParityTests|CameraModeFixTests|ObsidianGlassMobileUiTests|FujifyEngineByteIdentityTests`)
ran 78/78, 0 failed, 0 skipped (4 + 3 + 45 + 14 + 9 + 3); the six SHA-256
hashes are unchanged (D60 neutral `662813…` / flog2 `5cb590…`, X-T4 neutral
`828811…` / flog2 `21cb9a…`, Z6 neutral `8094dc…` / flog2 `4cc202…`).
Merge-tree dry checks: `wip/engine-switch` x `master` clean (`32765d6…`);
`master` x `feat/camera-burst-ui` clean (`9f85990…`), equal to the actual
merge tree. Owner device checks remain: hold gesture, burst count/rate,
memory/thermal over a long session, gallery visibility/order/group id, and
burst JPEG vs preview/still colour. The full `-All` gate is at the next
milestone.

Milestone gate record, 2026-12-07, Android camera parity. This is the first
full gate after the C6 burst chain and C4fg Local Laplacian. Preceding it,
the Part A polish (`88b39b5`, merged `--no-ff` as `fb70186`, tree
`6bbd07e…`, equal to the `master` × `chore/c6-polish` dry check) localized
the last four hardcoded camera labels (`EditorHdfBloom`,
`EditorRedHalation` and `EditorMatteFade` added to all 12 dictionaries,
`EditorBleachBypass` reused), put the GPLv3 header on
`Fujify.Android/AndroidCameraService.cs`, and fixed the `PORT_PLAN.md`
"Sab" -> "Sabre" typo; comment- and string-only, no behaviour, math,
renderer, GL, Android capture, GreyCard, editor, or native change. Its own
Tier-1 smoke was green: `Fujify` Debug win-x64 0 warnings, `Fujify.Android`
Debug android-arm64 0 errors, filter 26/26 with the six hashes unchanged.
The gate tip stayed at `fb70186` for the whole run; the
`wip/engine-switch` × `master` merge-tree is clean (`6bbd07e…`,
`wip/engine-switch` at `c526041`, fully merged, tree equal to master).
`pwsh scripts/run-tests-batched.ps1 -All` exited 0: 114 class runs in
738.4 s, 1014 discovered cases by `--list-tests`, 1003 passed, 0 failed,
11 skipped (the static visual-inspection skips: 7
`ScreenshotVerificationTests`, 3 `WindowDecorationsTests`, 1
`RightSidebarScrollTests`). The native category ran 46 cases across 16
classes with 0 skipped, and all 25 Study classes executed for real
(ground truth 40.8 s, retouch latency 29.5 s, viewport host/split timing
24.7 s / 21.3 s). `SpotViewContractTests` is green under the per-class
batching, as is `PhotoEditorRetouchRenderQueueTests`. No run was
discarded: no concurrent merge landed during the gate and no known flake
appeared. `FujifyEngineByteIdentityTests` ran 3/3 with the six SHA-256
hashes matching the `M2_MASKS.md` baseline unchanged (D60 neutral
`662813…` / flog2 `5cb590…`, X-T4 neutral `828811…` / flog2 `21cb9a…`,
Z6 neutral `8094dc…` / flog2 `4cc202…`). C4fg: the camera
highlight/shadow lift is a spatial log2-luminance pyramid shared by the
CPU capture pass and the ES2 viewfinder shader, falling back to the same
CPU operator on a cube readback. C6.1–C6.3: JPEG burst contract plus
Android YUV_420_888/P010 capture, BT.601/BT.2020 grading to
`FUJI_{group}_{NNN}.jpg` staging with a frozen recipe, and the 450 ms
hold-to-burst trigger with gallery registration. Owner device checks
remain: burst gesture/count/rate, memory/thermal over a long session,
gallery visibility/order/group id, burst JPEG vs preview/still colour, and
the C4fg H/S extremes in the viewfinder and capture.

## Commands

| Loop | Command | What runs |
|---|---|---|
| Fast (routine) | `pwsh scripts/run-tests-batched.ps1` | `Fast` + `Native` |
| Pre-merge (before merging a step) | `pwsh scripts/run-tests-batched.ps1 -Category Fast,Native,Slow` | adds real-RAW parity/diagnostics |
| Full gate (merge) | `pwsh scripts/run-tests-batched.ps1 -All` | every category; run twice |
| Study (on request) | `pwsh scripts/run-tests-batched.ps1 -Category Study` | timing/research only |
| One class | `pwsh scripts/run-tests-batched.ps1 -Class GreyCardParityTests -NoBuild` | class filter |
| Trait + class | `pwsh scripts/run-tests-batched.ps1 -Category Slow -Class GreyCardParityTests` | intersection |

Options:

- `-NoBuild` skips `dotnet build` (the native snapshot/fingerprint checks still run).
- `-LightParallel N` sets the number of light classes run at once (default 3).
- `-Serial` runs every class one at a time.
- `-CsvPath <path>` writes the per-class CSV (wall time, managed/LOH/working-set peaks).
- `-HangTimeoutSeconds <n>` is passed to `--blame-hang-timeout`.

Heavy classes always stay serial: every `Slow`/`Study` class plus the `Fast`
classes whose measured peak working set was above ~2 GB
(`FeatureEnhancementsTests`, `MetadataAndConversionTests`,
`ObsidianGlassMobileUiTests`, `PhotoEditorTests`, `RenderEngineContractTests`).
Light classes run in parallel, each in its own `dotnet test` process. The CSV's
working-set peak is sampled from the test host, so it survives the
`MemoryProbe` exit-flush race that produced zero rows in the old runner.

## Measured times

"Before" is the serial one-class-per-process runner (class wall-time sums from
`TestResults/baseline-before.csv`; the whole run measured 493.1 s). "After"
is the runner's measured wall time with the category split, three-way light
parallelism and the shared fixtures.

| Loop | Classes | Before | After | Change |
|---|---:|---:|---:|---:|
| Fast (`Fast`+`Native`) | 35 | 117.7 s | 94.0 s | -20% |
| Pre-merge (`Fast`+`Native`+`Slow`) | 45 | 334.1 s | 301.2 s | -10% |
| Study (`Study`) | 13 | 133.9 s | 136.0 s | serial, unchanged |
| Viewport split Study (1 class) | 1 | — | 20.0 s | serial, research |
| Fast (`Fast`+`Native`, after the V3 host) | 39 | — | 96.4–112.9 s | 2026-12-04, two runs, all exit=0 |
| Fast (`Fast`+`Native`, after the masks) | 40 | — | 87.7 s | 2026-12-04, one run, all exit=0 |
| Fast (`Fast`+`Native`, after S36 custom LUT) | 49 | — | 132.6 s | 2026-12-06, batched one-class-per-process, 0 failures |
| Fast (`Fast`+`Native`, after S37 detail controls) | 53 | — | 122.0 s | 2026-12-06, batched one-class-per-process, 0 failures |
| Fast (`Fast`+`Native`, S37 re-run) | 53 | — | 138.7 s | 2026-12-06, batched one-class-per-process, 0 failures |
| Fast (`Fast`+`Native`, after S40 retouch) | 46 | — | 0.25 s | 2026-12-06, filtered retouch classes, 15 tests, 0 failures |
| Fast (`Fast`+`Native`, after S41 optical) | 59 | — | 140 s | 2026-12-06, 723 total, 710 pass, 11 skip, 2 pre-existing failures (S30 prepared cache, S40 retouch heal) |
| Full gate (`-All`) | 58 (before S32) | 493.1 s | 451.9 s | -8% |
| Full gate (`-All`, after S32) | 63 | — | 459.8 s | — |
| Full gate (`-All`, after S33) | 65 | — | 588.7 s | — |
| Full gate (`-All`, after L5) | 69 | — | 656.8 s | — |
| Full gate (`-All`, after the V2 viewport) | 71 | — | 650.7 s | — |
| Full gate (`-All`, after the V3 host) | 74 | — | 592.1 s | 2026-12-04, 0 failures |
| Full gate (`-All`, after the masks, ABI 8) | 75 | — | 578.3 s | 2026-12-04, one run, 0 failures |
| Full gate (`-All`, after the dispose race fix) | 76 | — | 754.1 s | 2026-12-05, 746 tests, 0 failures (superseded-race fixed) |
| Full gate (`-All`, after the GreyCard decode thread fix) | 77 | — | 639.9 s | 2026-12-05, 747 tests, 0 failures |
| Full gate (`-All`, after the zoom-regenerate fix) | 78 | — | 639.0 s | 2026-12-05, one run, 0 failures |
| Full gate (`-All`, after the Android GreyCard merge) | 78 | — | 606.8 s | 2026-12-05, 758 tests, 0 failures |
| Full gate (`-All`, after the GreyCard compare) | 80 | — | 595.7 s | 2026-12-05, 763 tests, 0 failures |
| Full gate (`-All`, after the masks, S35) | 82 | — | 681.0 s | 2026-12-06, 770 tests, 0 failures |
| Full gate (`-All`, after S36 custom LUT) | 84 | — | 665.3 s | 2026-12-06, 797 tests, 0 failures |
| Full gate (`-All`, S36 re-run) | 84 | — | 721.9 s | 2026-12-06, 797 tests, 0 failures |
| Full gate (`-All`, after C1 + Study repair) | 95 | — | 726.9 s | 2026-12-06, 838 passed, 0 failed, 11 skipped; native 36/0 skipped; six byte-identity hashes unchanged |
| Full gate (`-All`, after the initial-preview fix) | 100 | — | 770.7 s | 2026-12-06, exit 0, 0 failures; initial-preview 12, SpotView 57, retouch view native 6 (executed), retouch native 2; six hashes unchanged |
| Full gate (`-All`, after the retouch latency merge) | 102 | — | 871.7 s | 2026-12-07, exit 0, 0 failures; queue test 1, latency Study 41.4 s, retouch classes green; six hashes unchanged |
| Full gate (`-All`, after C2a camera recipe schema) | 100 | — | 690.7 s | 2026-12-06, exit 0; 883 cases, 872 passed, 0 failed, 11 skipped; native 42/0 skipped; six byte-identity hashes unchanged |
| Full gate (`-All`, after C2b camera recipe mapper) | 103 | — | 837.9 s | 2026-12-07, exit 0, 0 failures; 903 cases (885 + 18 new), 892 passed, 11 skipped; mapper 18, retouch queue + latency retained and green, SpotView 57, native 42/0 skipped; six hashes unchanged |
| Smoke (`SMOKE` + touched retouch/mask/optical, 18 classes) | 18 | — | 58.8 s | 2026-12-07, 182 tests, 182 passed, 0 failed, 0 skipped; native 21/0 skipped; ABI 9 |
| Smoke (18 classes, S46) | 18 | — | 34.8 s | 2026-12-07, 18 class exits 0; native 18/0 skipped; ABI 9 |
| Zoom region (`PhotoEditorZoomRegionTests`) | 1 | — | 4.9 s | 2026-12-05, 11 tests, 0 failures |
| Viewport host status (`GreyCardViewportHostTests`) | 1 | — | 154 ms | 2026-12-05, 15/15 stress runs under `--blame-hang` |
| Full gate (`-All`, C4 camera-core milestone) | 109 | — | 695.0 s | 2026-12-07, exit 0; 972 discovered, 961 passed, 0 failed, 11 skipped; native 45/0 skipped; Study 25 classes executed; six byte-identity hashes unchanged; SpotView green |
| Full gate (`-All`, Android camera parity milestone) | 114 | — | 738.4 s | 2026-12-07, exit 0; 1014 discovered, 1003 passed, 0 failed, 11 skipped; native 46/0 skipped; Study 25 classes executed; six byte-identity hashes unchanged; SpotView green |
| Full gate (`-All`, Fotufilm rendering-engine milestone) | 148 | — | 914.7 s | 2026-12-13, exit 0; 1255 discovered, 1244 passed, 0 failed, 11 skipped; native 58/0 skipped; Study 26 classes executed; `FotufilmRoundTripTests` ran the real FFI 11.7 s; six byte-identity hashes unchanged; SpotView green |

The fast loop is dominated by the five serial heavy `Fast` classes (~37 s);
the other 34 classes finish in about 60 s at three-way parallelism instead of
about 80 s serially.

The full gate passed once at 451.9 s / 0 failures (2026-12-04) before S32,
once at 459.8 s / 0 failures across 63 classes after S32, once at
588.7 s / 0 failures across 65 classes after S33, and once at 650.7 s /
0 failures across 71 classes (715 tests) for the V2 viewport merge, and
once at 592.1 s / 0 failures across 74 classes (733 tests) for the V3
host merge, and once at 754.1 s / 0 failures across 76 classes (746
tests) after the V3 host, with the viewport dispose race fixed (the
pending request could be rendered before `Dispose` set `_disposed`;
`ADisposedHostCompletesPendingRequestsWithoutAFrame` now awaits the
pending task before releasing the render gate, 15/15 stress runs under
`--blame-hang`), and once at 639.9 s / 0 failures across 77 classes (747
tests) after the GreyCard decode thread fix (2026-12-05), and once at
606.8 s / 0 failures across 78 classes (758 tests) after the Android
GreyCard merge (2026-12-05), and once at 681.0 s / 0 failures across 82
classes (770 tests) after the masks merge (S35) (2026-12-06), once at 665.3 s
/ 0 failures across 84 classes (797 tests) after the custom-LUT merge (S36),
and again at 721.9 s / 0 failures across 84 classes (797 tests) for the S36
re-run (2026-12-06). The S36 merge now has both ceremonial passes, and the
C1 camera-attribution merge plus the Study-test repair `15a5823` (merges
`f6659f5` and `278eb0a`) passed once at 726.9 s / 0 failures across 95
classes: 849 cases, 838 passed and the 11 visual-inspection skips
(2026-12-06).

### Slowest classes before

| Class | Category | Wall | Peak WS |
|---|---|---:|---:|
| `GreyCardColorDiagnosticsTests` | Slow | 85.5 s | 6.64 GB |
| `GreyCardParityDiagnosticsTests` | Slow | 63.2 s | 5.22 GB |
| `GreyCardGroundTruthTests` | Study | 35.0 s | 3.20 GB |
| `GreyCardExportMetadataTests` | Slow | 26.9 s | 4.92 GB |
| `GreyCardColorFitTests` | Study | 24.0 s | 2.17 GB |
| `GreyCardGroundTruthCorpusTests` | Study | 21.6 s | 1.66 GB |
| `GreyCardDatasetAuditTests` | Study | 14.1 s | 2.15 GB |
| `RenderEngineContractTests` | Fast | 12.8 s | 2.45 GB |
| `GreyCardShoulderStudyTests` | Study | 12.1 s | 2.40 GB |
| `PhotoEditorTests` | Fast | 9.2 s | 2.47 GB |

The largest working sets are the same diagnostics/ground-truth classes
(`GreyCardColorDiagnosticsTests` 6.64 GB, `GreyCardParityDiagnosticsTests`
5.22 GB, `GreyCardExportMetadataTests` 4.92 GB) plus
`MetadataAndConversionTests` (3.45 GB) and `FeatureEnhancementsTests`
(3.25 GB), which is why they stay serial.

## Shared setup

- `GreyCardPreviewFixture` opens each real RAW once per class (Fujify preview,
  GreyCard preview and the base lift) and shares it across the tests in
  `GreyCardParityTests` and `GreyCardParityDiagnosticsTests`.
- `DecodedRawFixture` caches `DngLabNative.DecodeLinearRgbAsync` per
  `(path, maxEdge)` in `GreyCardColorDiagnosticsTests`; the same RAW was
  previously decoded twice per test.
- `GreyCardDetailCacheTests` uses the 6 MP `Canon-EOS-D60.CRW` instead of the
  26 MP `Fujifilm-X-T4.RAF`; the cache assertions do not depend on resolution.

Measured on the affected classes: parity 8.7 -> 7.7 s, parity diagnostics
63.2 -> 58.2 s, colour diagnostics 85.5 -> 80.6 s, detail cache 6.1 -> 3.7 s
and 2.45 GB -> 0.76 GB peak.

## GreyCard native platform matrix

GreyCard FFI libraries are not committed. Each target is built on GitHub
Actions (`.github/workflows/greycard-ffi-platforms.yml`, run
[47866678220](https://github.com/ip-web/Fujifier/actions/runs/47866678220)),
verified by `scripts/ci/verify-greycard-library.py` (exports, embedded
fingerprint, host load), and fetched locally by
`scripts/fetch-greycard-ci-artifacts.ps1`. Native tests are the crate's
`patch_regression` suite plus the `preview`/`viewport` unit tests.

"Loads in an app head" is the `FUJIFY_NATIVE_SELFTEST=1` startup path in
`Fujify/Services/NativeSelfTest.cs`: the published head calls
`gc_abi_version` and `gc_build_fingerprint` before creating any UI, prints
`FUJIFY_SELFTEST abi=10 fingerprint=<hex> engine=GreyCard` and exits 0.
The workflow asserts that line against `native/greycard_ffi/FINGERPRINT.txt`.

| Target | Built by | Loads in an app head (CI) | Verified | Not verified |
|---|---|---|---|---|
| win-x64 | local + CI `windows` | proven: Windows x64 head, run `48614991012` | symbols, fingerprint, head load, tests | — |
| win-arm64 | CI `windows` | proven: Windows ARM64 head on `windows-11-arm`, run `48614991012` | symbols, fingerprint, head load | — |
| linux-x64 | CI `linux` | proven: Linux head, runs `48614991012` and `48624636325` | symbols, fingerprint, head load, tests | a Linux desktop session with UI |
| macOS arm64 | CI `apple` | proven: macOS head, runs `48685142512`, `48720336436`, `49043629989` | symbols, fingerprint, head load, tests | a real Mac GUI session |
| macOS x64 | CI `apple` | static only: no x64 head run (hosted macOS runners are arm64) | symbols, fingerprint | x64 dylib load |
| macOS universal | CI `apple` (lipo) | static only | symbols, fingerprint | lipo output load |
| iOS device | CI `apple` | built only: no iPhone on a hosted runner | static archive symbols, link | link/run on an iPhone |
| iOS simulator | CI `apple` | not obtained: the app launches (pid reported) then exits ~13 s later with no managed stdout and no result file in its data container (runs `48720336436`, `49043629989`); startup failure not yet diagnosed | symbols, fingerprint, static link | simulator load; static link with the `-u` roots |
| Android arm64-v8a / x86_64 | `build-greycard-ffi-android.ps1`; CI `greycard-android` (tags and `workflow_dispatch`) | built only: no Android device or emulator on the hosted runner | symbols, fingerprint, ABI immediate, APK packaging | load on an Android device with the new `.so` |

The Android row is built in CI by the `greycard-android` job in
`multiplatform.yml` on release tags and `workflow_dispatch` only (not on
normal pushes), verified by `scripts/ci/verify-greycard-android.py` and
embedded into the APK by the `build-android` job. Full details, the manual
dispatch command and the expected duration are in `NATIVE_BUILD.md`.

Risks per platform: wgpu viewport (Metal on Apple, Vulkan/GLES on Linux,
DX12 on Windows ARM64 needs DXC at runtime); rayon/thread pools and
`pollster::block_on` on iOS; iOS memory limits and the static-link symbol
merge with `dnglab_ffi`; App Store review of the GPL-3.0 native code.

## Rust dev test profile

`cargo test` uses `[profile.test]` (inherits `[profile.dev]`). The native
crates set `opt-level = 1`, `lto = false` and `codegen-units = 16` for dev/test
so test builds avoid release LTO while still running at moderate speed.
Release builds keep `opt-level = 3` with thin LTO and one codegen unit for
packaging and measurements.

Run the native test builds with:

```sh
cd native/greycard_ffi && cargo test --no-run
cd ../dnglab_ffi && cargo test --no-run
```

Measured `cargo test --no-run` on 2026-12-04, Windows x64, rustc 1.99.1:

| Crate | Before (unoptimized, warm deps) | After (first build with the profile) |
|---|---:|---:|
| `native/greycard_ffi` | 14.1 s | 1 m 50 s |
| `native/dnglab_ffi` | 20.1 s | 51.9 s |

The "after" column is the one-time rebuild of the dependency graph at
`opt-level = 1`; later test builds are incremental. The profile changes only
dev/test builds: `cargo build --release` still uses `opt-level = 3`, thin LTO
and one codegen unit for packaging and measurements.

## Local build disk budget

Cargo keeps every artifact it ever produced. Measured 2026-12-04 with
`du -sm` over every `target` folder under `D:\Users\isisk\Documents\Dev`:
18 folders, about 116 GB. The main checkout's three folders under `native/`
are 48 GB (`native/vendor/greycard/target` 29.3 GB, `native/greycard_ffi`
13.3 GB, `native/dnglab_ffi` 5.8 GB); the
other checkouts and worktrees are the remaining 65 GB. In the five largest
folders the space is almost entirely `debug/deps` (48 GB) and
`debug/incremental` (22 GB); `release/` is 1.5 GB in the main tree and the
cross-compiled Android/iOS/Windows targets add 3-4 GB.

`scripts/clean-native-targets.ps1` reports every target folder under
`native/` with its total, `debug` (`deps`, `incremental`, `examples`),
`release` and cross-compile triples, and with `-Apply` removes them. Sizes
count a hardlinked file once, as `du` does, so the report is what the
folder occupies rather than the sum of its file lengths. It never touches
manifests, the S29 fingerprint, the vendored snapshot manifests or a
worktree; `tools/Raw2Raf/target` belongs to the separate vendored
repository and is not scanned.

```powershell
pwsh scripts/clean-native-targets.ps1                 # report only
pwsh scripts/clean-native-targets.ps1 -Apply          # remove native/*/target
pwsh scripts/clean-native-targets.ps1 -Sweep          # prune artifacts older than 30 days
```

`-Sweep` needs `cargo-sweep` (`cargo install cargo-sweep`) and is skipped by
`-Apply`, which removes the folders whole.

### Disk hygiene

On 2026-12-04 the finished worktrees and the remaining target folders were
removed: 14 folders, about 96 GB, across the five clean worktrees, the three
folders of the one dirty worktree, `FujifyNET-device-test`,
`greycard-mobile-spike`, `greycard-lens-scratch` and the main tree's four.
Free space on `D:` went from 60.8 GB to 157.8 GB. The next
`run-tests-batched.ps1` found the checked-in DLL already matching the source
fingerprint and skipped the cargo rebuild, so no target folder was recreated.

### User-level cargo config

No `Cargo.toml` in this repository is changed for this: the vendored
workspace stays byte-identical for the snapshot check. Put the profiles in
`%USERPROFILE%\.cargo\config.toml` instead, where they apply to every local
build:

```toml
[profile.dev]
debug = "line-tables-only"

[profile.dev.package."*"]
debug = false

[build]
incremental = false
```

`line-tables-only` keeps file and line in a backtrace of this workspace's
crates and drops locals and types. `debug = false` for every dependency
drops the dependencies' debug info: a panic inside a dependency then shows
no line number. Release builds are unaffected. `profile.test` inherits
`profile.dev`, so the native `cargo test --no-run` builds are covered.

`incremental = false` keeps the incremental cache unwritten; it was 8.5 GB
in the main vendored workspace and 6.4 GB in one worktree's, and a test run
does not reuse it across branches or checkouts. Set `CARGO_INCREMENTAL=1` in
one shell for a long editing session on a single crate, where the cache pays
for itself.

### Measured effect

One clean rebuild of the vendored workspace's test targets: a scratch copy
of `native/vendor/greycard` (tracked files only), `cargo test --no-run` at
the workspace root, rustc 1.99.1, Windows x64, 24 logical cores,
2026-12-04. "Before" is the Cargo default (full debug info, incremental
on); "after" is the config above with `incremental = false`.

| Target tree | Before | After |
|---|---:|---:|
| total | 15,583 MB | 3,366 MB |
| `debug/deps` | 9,572 MB | 2,822 MB |
| `debug/incremental` | 3,489 MB | 0 MB (not written) |
| `debug/examples` | 2,439 MB | 460 MB |
| `debug/build` | 98 MB | 82 MB |
| wall time | 2 m 10 s | 1 m 21 s |

The tree is 12.2 GB (78%) smaller. The folders are measured separately, so
a hardlinked test binary appears in both `deps` and `examples`; the total is
measured once. The "after" build ran second with a warm file cache, so read
the seconds as indicative and the size as the point of the change.

## Removing finished worktrees

Every `git worktree` is a full checkout with its own `native/*/target` and
`native/vendor/greycard/target`. On 2026-12-04 the eight linked worktrees in
`git worktree list` carried about 50 GB in target folders (one alone 28.9 GB;
`FujifyNET-lens-facts` and `FujifyNET-mobile-spike` had none), and the
standalone `greycard-mobile-spike` checkout another 9 GB. When a branch is
merged or abandoned:

1. Run `git status` in the worktree and commit, or move out, anything worth
   keeping.
2. From the main checkout, `git worktree remove <path>`. Git refuses a
   worktree with uncommitted changes; use `--force` only after step 1.
3. `git worktree remove` deletes ignored files with the checkout, target
   folders included. If it fails or leaves the folder behind, run
   `pwsh scripts/clean-native-targets.ps1 -Apply` from that checkout, or
   remove the paths the report lists.

`git worktree list` is the source of truth for what exists; the cleanup
script never removes a worktree.

Smoke-only gate record, 2026-12-07, C7a iOS camera head compile gate.
Branch `feat/ios-camera` (commit `f0fb65d`) from master `239e326`, merged
`--no-ff` as `3edfb4f`; the master tip did not move during the step. The
iOS head had not compiled since `IMobileCameraService` grew the GPU-host,
shader, RAW-burst, video, zoom, and level members: a clean build reported
six CS0535 errors and 0 warnings. Each member is now implemented for the
AVFoundation CPU-preview path. `LevelAngleChanged` uses CMMotionManager
device motion (XArbitraryZVertical), derives the horizon from gravity with
the Android sign convention, smooths at 0.25 per sample, dispatches at a
40 ms threshold, clamps to +-180 degrees, and tolerates a missing motion
sensor. `SetZoomAsync` sets `AVCaptureDevice.VideoZoomFactor` under a
configuration lock, clamped to the device range with the UI cap at 10x,
and returns rebuilt capabilities carrying the new current/min/max zoom.
Video records through `AVCaptureMovieFileOutput` (Photo preset swapped to
High for the duration and restored on stop; audio permission requested and
the audio input added only when granted), and `StopVideoRecordingAsync`
returns the finalized path, with a 10 s guard against a missing finish
callback. RAW burst is an honest empty, logged result; `SetViewfinderHost`
and `UpdatePreviewShader` are documented no-ops because the iOS preview is
the managed CPU path (`PreviewFrameReceived` ->
`RealTimeFilmPreviewRenderer`), not a GPU surface. `Info.plist` gains
`NSMicrophoneUsageDescription`. The pre-existing
`UIWindowScene.EffectiveGeometry` access that raised CA1416 on the iOS 15
minimum is guarded to iOS 16+ with a portrait fallback. No shared core,
editor, GreyCard, native, Android, or test file changed. The burst gap
remains: iOS delivers BGRA preview frames, not the YUV/P010
`CameraBurstFrame` contract, so `CaptureJpegBurstAsync` stays the interface
default no-op.

Tier-1 build-only smoke, no device: `Fujify.iOS` Release ios-arm64 0
errors, 0 warnings (also rebuilt on the integrated tip); `Fujify` Debug
win-x64 0 warnings, 0 errors. `FujifyEngineByteIdentityTests` ran 3/3
(0 failed, 0 skipped) and the renderer source is byte-identical to master
(`git diff 239e326..HEAD -- Fujify/ Fujify.Android/ Fujify.Tests/
native/ tools/ presets/` empty), so the six SHA-256 hashes are unchanged
from the `M2_MASKS.md` baseline (D60 neutral `662813...` / flog2
`5cb590...`, X-T4 neutral `828811...` / flog2 `21cb9a...`, Z6 neutral
`8094dc...` / flog2 `4cc202...`). Merge-tree dry checks: `wip/engine-switch`
x `master` clean (`8e4e1c8...`); `master` x `feat/ios-camera` clean
(`7a6ee23...`), equal to the actual merge tree. Device-unverified for the
owner: zoom factor behaviour across physical lenses, level sign/axis and
smoothing feel, video start/stop/finalize with and without audio, preset
restore after recording, and the whole capture session on real iPhone
hardware.

Smoke-only gate record, 2026-12-07, C7b iOS burst contract and AVFoundation
photo burst. Branch `feat/ios-burst` (commit `eede468`) from master `338c9bb`;
master moved to `b0ec70e` (S48 stage 0 merge, viewport guard) during the step,
and the branch merged `--no-ff` as `707e8ae`. The burst contract is extended
additively for iOS, which delivers BGRA rather than YUV/P010:
`CameraBurstSourceFormat` gains `Bgra8888 = 2` (the existing values 0/1 are
unchanged), `CameraBurstFrame` documents that a BGRA frame is a single packed
plane in `Y` with pixel stride 4 and `RowStride >= Width * 4` (U/V empty), and
`CameraBurstYuvConverter` gains `CopyBgraPassthrough` plus a dispatch branch
in `ConvertToBgra`; alpha is dropped to 255 and no YUV matrix runs.
`CameraBurstProcessor` selects the conversion by each frame's `SourceFormat`.
The YUV_420_888/P010 math is untouched: the BGRA branch early-returns before
`ValidatePlanes`, and the processor's non-BGRA branch is the previous
`ConvertToBgra` call byte-for-byte. No Android capture, editor, GreyCard,
native/ABI, `PhotoCameraViewModel*`/`View.axaml`, or C6.3 camera UI/VM file
changed; Android capabilities still default to
`Yuv420888`/`SupportsJpegBurst=false`.

iOS `IOSCameraService.CaptureJpegBurstAsync` queues up to
`min(frameCount, 8)` `AVCapturePhotoOutput` requests on the session queue.
Each request asks for a packed `kCVPixelFormatType_32BGRA` preview photo
through `PreviewPhotoFormat` (only when `AvailablePreviewPhotoPixelFormatTypes`
lists BGRA), scaled to at most 2016 px on the long side from the active
format's video dimensions to bound per-frame memory. Frames are collected in
the existing `DidFinishProcessingPhoto` delegate with a row-stride-respecting
copy into `CameraBurstFrame(Bgra8888, ...)`; when no preview pixel buffer
arrives the processed JPEG is decoded via SkiaSharp at a bounded power-of-two
scale instead (never fabricated frames). AE/AWB are locked best-effort only
when the device reports support and restored after the burst; an 8 s timeout
(or cancellation, stop, or capture error) returns the frames received so far.
As-shot ISO/exposure come from the photo's Exif (`photo.Properties.Exif`);
neutral RGB is a best-effort inverse of the device WB gains (there is no
sensor neutral point on iOS) and gains are `[R, G, G, B]`. Capabilities now
report `SupportsJpegBurst=true`, `MaxJpegBurstFrames=8`,
`JpegBurstSourceFormat=Bgra8888`; `CaptureRawBurstAsync` keeps its honest
not-supported empty result, and the regular still capture path is unchanged
(burst handling engages only while a burst TCS is active).

Tier-1 build-only smoke, no device: on the integrated tip `Fujify.iOS`
Release ios-arm64 0 errors / 0 warnings and `Fujify` Debug win-x64 0
warnings / 0 errors; Android Debug arm64 built on the branch tip with 0
warnings / 0 errors (no Android file differs from master). Fast headless
filter `CameraBurst|FujifyEngineByteIdentityTests` ran 26/26 (0 failed, 0
skipped) including the six new BGRA tests (passthrough identity with padded
row stride and alpha drop, wrong-stride and short-plane rejection, processor
grading and exposure lift through the shared path, enum numbering stability).
`FujifyEngineByteIdentityTests` stayed 3/3 with the six SHA-256 hashes
identical to the `M2_MASKS.md` baseline, unchanged by the concurrent S48
merge: D60 neutral `662813ef...` / flog2 `5cb59070...`, X-T4 neutral
`82881108...` / flog2 `21cb9ad7...`, Z6 neutral `8094dc71...` / flog2
`4cc2025b...`. Merge-tree dry checks: `wip/engine-switch` x `master` clean
(`8e4e1c8...`); `master` x `feat/ios-burst` clean (`5e43d0dc...`), equal to
the actual merge tree; the concurrent `S48_STAGE0.md` and GreyCard editor
files are retained. Device-unverified for the owner: whether iPhones honour
the BGRA preview photo at the requested size, per-frame callback count and
timing, AE/AWB lock/restore feel, as-shot Exif and WB-gain values, the Skia
JPEG fallback on devices without BGRA preview, and the whole burst ->
grading -> gallery flow on real iPhone hardware.

Camera UX overhaul milestone (2026-12-07). The camera chain landed on
`master` through `b55108b` (options-sheet shell + level sign, video
selector + gallery entry + persisted camera defaults, in-app gallery with
share, camera/LUT/recipe settings on desktop and mobile, pause/resume and
device-lost recovery, in-place pinch zoom, landscape HUD). Headless
verification on the integrated tip: `Fujify` Debug win-x64, the Android
Release android-arm64 APK and `Fujify.iOS` Release ios-arm64 (signing
disabled) all build with 0 warnings / 0 errors. The full canonical gate
`pwsh scripts/run-tests-batched.ps1 -All` ran 125 class processes in
728.9 s: 124 exit 0 (including `CameraLevelMathTests`,
`CameraCaptureGalleryServiceTests`, `PreferencesCameraSettingsTests`,
`CameraLifecycleRecoveryTests`, `CameraZoomPumpTests`,
`CameraBurstUiTests`, `CameraModeFixTests`), and
`FujifyEngineByteIdentityTests` kept the six SHA-256 hashes identical to
the baseline (D60 662813ef.../5cb59070..., X-T4 82881108.../21cb9ad7...,
Z6 8094dc71.../4cc2025b...). One failure is pre-existing and unrelated:
`GreyCardMigrationNoticeTests.InertFieldNamesListsRetiredAndOldOnlyFields`
expects `WbShiftRed` to be inert, but `76113cc` made the Fujifilm R/B fine
shift a supported GreyCard control; the same test fails on the session's
base tree, so it is not a regression from the camera work and is left for
the editor track to update. Device-unverified for the owner: the level
direction on real hardware, the modal sheet and options entry over the
live preview, recording with the Photo/Video selector, gallery share
intent and thumbnail loading, the Android share chooser, camera
settings visuals on a phone, camera defaults taking effect, lock/unlock
and camera-stealing recovery, real pinch-zoom feel (including physical
lens hops), and the landscape HUD on notch phones.

GreyCard FFI platform CI and iOS head (2026-12-07). Branch
`feat/greycard-platforms` merged into `master` as `c19feb7` (merge commit;
`master` had advanced to `ee5a97c` with the camera UX milestone, so a
fast-forward was not possible; the merge tree `4ef6a931...` equals the
dry-run tree and the `wip/engine-switch` x `master` dry-check is clean at
the same tree). The merge brought `master` `5ddfd84`; only
`native/greycard_ffi/FINGERPRINT.txt` and `VENDORED_SNAPSHOT.sha256`
conflicted and both were regenerated with `scripts/update-greycard-*.ps1`
after the source merge rather than hand-merged. The final fingerprint is
`b99ad6dc...` at ABI 9, the vendored snapshot matches 742 files, and the
win-x64 DLL rebuilt with `scripts/build-greycard-ffi.ps1` matches it. The
merge exposed two unused imports in `native/greycard_ffi/src/fill.rs` from
the red-eye/fill port; they moved into the test module so the CI
`RUSTFLAGS=-D warnings` build passes. CI run `47921689900` at `731444f`:
Linux x64, Linux arm64 (native `ubuntu-24.04-arm`, no cross-compile),
macOS/iOS and Windows all green. The optional heads job now builds the
macOS head and both unsigned iOS device and simulator heads after
`Fujify.iOS.csproj` passes `FujifyBundleNativeLibs=false` to the core
project; its final `nm -gU` static-symbol probe remains red (corrected on
2026-12-10: `-U` is llvm-nm's `--defined-only`, so that probe is a true
negative, not a false one), so the job stays
optional. The push-triggered run needed three `gh run rerun --failed`
attempts for macOS runner acquisition (infrastructure) before the heads
job got a runner. Local gate: Debug win-x64 0 warnings, Release test
project 0 warnings, 26 touched/SMOKE classes exit 0 in 45.1 s,
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes identical
to the baseline (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`), and the FFI
crate's 96 lib tests plus 27 patch-regression tests pass locally.
Device-unverified: a real iPhone load of the statically linked `gc_*`
exports, and the camera head on hardware.

Camera UX follow-ups (2026-12-08). Step 0 fixed the pre-existing red
`GreyCardMigrationNoticeTests` fixture (WB fine-shift is a supported
control since `76113cc`; `WbShiftRed` removed from the inert expectation)
without touching production code: `6ec068e`. Step 1 (`30fe960`) keeps
Android camera outputs in the app-private `GetExternalFilesDir(Documents)`
(fallback `files/Documents`) instead of the evictable cache, migrates
legacy `FUJI_*` cache captures via a headless `CameraCaptureStorage`
helper, and proves the default gallery reads the Documents resolver, not
the cache; MediaStore/share/open-RAW paths are unchanged. Step 2/3
(`30067e8`) wires the already-persisted Auto/High/Balanced/Performance
preview quality into the preview only: Android Camera2 preview caps step
to 1280x720/960x540 (GPU) and 512x384/320x240 (YUV) while Auto/High keep
today's 1920x1080/640x480 caps; the CPU path decimates to a 384/256
long edge. GPU stream changes announce `Applies when the camera reopens`;
capture readers, builders and encoding are untouched. `Stabilize burst`
(default off) sets Camera2 video stabilization on the preview, still and
JPEG-burst requests only when the device advertises `ON`; RAW burst is
excluded and iOS reports unsupported, so the row stays hidden there.
Step 4 was not shipped: the camera has no focus peaking (only the vendored
GreyCard viewport does), so an intensity knob would have required a new
Android GL pass plus an iOS CPU overlay with no device verification in
this run; it is escalated as a separate focused workstream. Local gate:
`Fujify` Debug win-x64, Android Release android-arm64 APK and iOS Release
ios-arm64 (signing disabled) all build with 0 warnings / 0 errors. The full
canonical gate `pwsh scripts/run-tests-batched.ps1 -All` ran 128 class
processes in 692.2 s, all exit 0 (including `GreyCardMigrationNoticeTests`,
`CameraCaptureGalleryServiceTests`, `CameraCaptureStorageTests`,
`PreviewQualityTests`, `CameraModeFixTests`, `CameraBurstUiTests`, the
`*NativeTests` classes and the GreyCard `*StudyTests`), and
`FujifyEngineByteIdentityTests` kept the six SHA-256 hashes identical to
the baseline (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`).
Device-unverified for the owner: capture persistence across cache
eviction/reboot, MediaStore/share of Documents-dir files, Balanced/
Performance preview look and frame rate (including nearest-aspect stream
choice on 4:3 sensors), the reopen notice behaviour, and the actual
stabilization crop/effect on supported hardware.

Camera Phase-1 device-bug fixes (2026-12-08). Three workstreams merged on
top of `2ed6aef`: gallery UX (`10c9a52`), landscape viewfinder/level/HUD
(`b4fac0b`) and front-lens switching (`061ff5a`). The gallery is now
inset-aware, has a full-screen viewer with paging, pinch/pan/double-tap
zoom, complete filename chrome, share/open-RAW actions, and closes back to
the live camera instead of the editor; the HUD thumbnail is clipped and
rounded inside its slot. Landscape no longer draws a rotated portrait
strip: the GPU offscreen frame stays in the sensor's natural orientation,
the live display rotation is applied at the final Skia composite with
centre-crop fill, and the level samples the live display rotation (with a
display-rotation snap) instead of the session cache, so 0/90/180/270 all
read zero; iOS subtracts the interface orientation through the same math.
The landscape top actions stack vertically (settings gear removed from the
row), the LUT strip is a fixed vertical left rail, Photo/Video labels are
explicitly centred, and the options sheet docks top with the recipe-panel
blur styling. Front/back flips now share a session gate with
start/stop/pause/resume, stale opens are dropped by generation, a stopped
or lost pipeline is reopened cleanly on switch, and the front preview is
mirrored in the display composite only. Capture JPEG/DNG orientation and
pixels are unchanged (separate live rotation reads). Note: the G2 agent
was cut off by the daily model quota mid-run; its worktree contained a
complete fix which the orchestrator independently verified (31/31 targeted
smoke) and committed before merging. Local gate: Fujify Debug win-x64,
Android Release android-arm64 APK and iOS Release ios-arm64 (signing
disabled) build with 0 warnings / 0 errors. `run-tests-batched.ps1 -All`
ran 130 class processes in 813.3 s, all exit 0 (including
`CameraGalleryViewerTests`, `CameraLensSwitchSerializationTests`,
`CameraLevelMathTests`, `CameraModeFixTests`, `CameraBurstUiTests`, the
native and GreyCard Study classes), and `FujifyEngineByteIdentityTests`
kept the six SHA-256 hashes identical (D60 `662813ef...`/`5cb59070...`,
X-T4 `82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`).
Device-unverified for the owner: landscape fill/uprightness and the
composite rotation direction on the real sensor/HAL, live-rotation
timing while rotating and starting in landscape, level sign in
landscape L/R and upside down (Android and iOS), vertical rails/pill
centring/top-docked sheet, gallery viewer zoom/pan/swipe feel and insets,
front/back flip on cold start and after lock/resume, front-preview mirror,
and thumbnail clipping. Escalations: the options sheet appears by growing
down from the top rather than a timed slide; reverse portrait (display
rotation 180) is centre-fit without the extra rotation/crop applied to
90/270; capture EXIF still uses the session-cached rotation (pre-existing,
kept per the capture-identical guardrail); a narrow stale-device window
remains if a close races the final publish of an in-flight open.

Camera P2a video settings + DNG-to-library (2026-12-08), smoke gate only.
Merged on top of `0a124af` (concurrent perf merge) as `5eb058e`. The camera
settings hub gains a capability-gated Video section (resolution 720p/1080p/4K,
codec H.264/HEVC, frame rate 30/60, bitrate quality High/Medium/Low, video
stabilization, orientation Auto/Portrait/Landscape); only tiers the live
session advertises are listed, and persisted defaults are clamped to them.
Android probes MediaCodec AVC/HEVC encoders (`MediaCodecInfo.VideoCapabilities`
size/frame-rate support) plus `ControlAvailableVideoStabilizationModes`;
iOS probes `AVCaptureDevice.Formats` dimensions/frame-rate ranges,
`AVCaptureMovieFileOutput.AvailableVideoCodecTypes` and the active format's
stabilization support. The selected plan is wired into
`AndroidCameraVideoRecorder` (mime, bitrate, frame rate, muxer rotation hint)
and the iOS movie output (session preset, output codec/bitrate, frame
duration, stabilization mode, connection orientation); still capture is
untouched. Single and stacked DNG captures already called
`PlatformSaveToGalleryCallback` with the platform DNG mime (Android MediaStore
`image/x-adobe-dng`, iOS Photos) and the in-app gallery already classifies
`.dng`; a headless fake-callback regression test now locks the single-DNG
insert path. Local gate: Fujify Debug win-x64, Android Release android-arm64
APK and iOS Release ios-arm64 (signing disabled) build with 0 warnings /
0 errors. Targeted smoke on the integrated tip: 57/57 passed
(`CameraVideoSettingsPlannerTests`, `CameraDngLibraryInsertTests`,
`PreferencesCameraSettingsTests`, `CameraCaptureGalleryServiceTests`,
`CameraBurstUiTests`, `CameraLifecycleRecoveryTests`), and
`FujifyEngineByteIdentityTests` kept the six SHA-256 hashes identical (D60
`662813ef...`/`5cb59070...`, X-T4 `82881108...`/`21cb9ad7...`, Z6
`8094dc71...`/`4cc2025b...`). The full `-All` gate is not run here (next
milestone). Device-unverified for the owner: the real per-device video
matrix (4K/HEVC/60 fps availability), actual recording at each tier, HEVC
playback, stabilization crop/effect, rotation-hint correctness for Auto vs
fixed orientation, audio sync, and DNG visibility in the device Photos app
and the in-app gallery.

Camera P2b shooting settings batch 1 (2026-12-08), smoke gate only.
Merged on top of `333a6a9` as `cab18f2` (no concurrent merge landed, so the
integrated tip equals the tested branch tree `274073c`). Shooting toggles
live in the camera options sheet (quick settings), with WB presets in the
expert panel. Grid overlay (Off/Thirds/Golden, plus Crosshair/Diagonal) and
the digital level already existed and are unchanged. New and persisted in
`CameraSettings`: live luma histogram (wired the existing `_histBins` /
`HistLumaPoints` scaffold through `RealTimeFilmPreviewRenderer.ApplyToPreviewBgra`,
reduced by the new pure `CameraHistogramMath`), self-timer Off/3/5/10 s
(`CameraSelfTimer`) that delays still + burst start with a cancel-on-retap/back
countdown and never delays video, JPEG quality High/Medium/Low
(`CameraJpegQuality` → encoder 92/80/65; encode-only, DNG unaffected),
front-mirror of the graded still JPEG (`CameraCaptureMirror`, flipped after
orientation in `ApplyRecipeToJpegFileAsync`; preview mirroring separate,
RAW/DNG and JPEG-burst frames not mirrored), system shutter sound (Android
`MediaActionSound.ShutterClick`, iOS `AudioServicesPlaySystemSound(1108)`
via P/Invoke; fire-and-forget, gated by `MobileCameraSettings.ShutterSound`),
Android volume-button shutter (activity `DispatchKeyEvent` → `CameraVolumeShutterBridge`,
pure `CameraVolumeShutterPlanner` gates photo/running/not-busy; off by
default), and WB preset chips Auto/Daylight/Cloudy/Shade/Tungsten/Fluorescent
(`CameraWhiteBalancePresets` → Kelvin 5500/6500/7500/3200/4000) that set
`WhiteBalanceAuto`/Kelvin while the custom Kelvin ruler keeps working. All 14
new strings are added to the 12 languages. Local gate: Fujify Debug win-x64,
Android Release android-arm64 APK and iOS Release ios-arm64 (signing
disabled) build with 0 warnings / 0 errors. Targeted smoke on the integrated
tip: 75/75 passed (`CameraShootingSettingsTests`, `PreferencesCameraSettingsTests`,
`CameraVideoSettingsPlannerTests`, `CameraLevelMathTests`,
`FujifyEngineByteIdentityTests`), and the six SHA-256 hashes are identical
to the master baseline (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`). The full `-All`
gate is not run here. Escalations/hidden: iOS volume-button shutter is hidden
(no straightforward public AVFoundation mapping); front-mirror is scoped to
the graded still JPEG only. Device-unverified for the owner: overlay visuals
(histogram/grid/countdown placement and legibility), timer feel and
cancellation on the real shutter/back, actual JPEG-quality file sizes and
artifacts, front-mirror result in the saved photo, shutter-sound on both
platforms, Android volume-key capture, and the WB preset look on real light.

Camera P2c aspect ratio for preview and still/burst JPEG (2026-12-08), smoke
gate only. Merged on top of `bb68851` as `bd91d51` (no concurrent merge
landed; the integrated tree equals the tested branch tree `fe03739`). New
persisted `CameraSettings.AspectRatio` (default "4:3", options 4:3 / 16:9 /
1:1, normalized through the pure `CameraAspectRatio`, long-edge/short-edge so
it applies to portrait and landscape alike). Camera options sheet row cycles
the choice; the label string `CamOptionsAspect` is added to all 12 languages
(the numeric values are not translated). Preview WYSIWYG: the CPU preview
centre-crops the graded frame before the bitmap upload
(`OnCameraFrameReceived`), the Android GL viewfinder applies the same centre
crop at draw time via a new display-only `ICameraViewfinderHost.SetAspectRatio`
(the offscreen composite, video recorder and outputs are untouched), and the
HUD framing overlay computes its box from the same crop so grid/level/
histogram align to the visible frame. Landscape keeps today's aspect-fill only
for the 4:3 default; any crop uses aspect-fit. Capture: the shared grading
seam crops after EXIF orientation + mirror (`ApplyRecipeToJpegFileAsync`) and
the JPEG-burst seam does the same (`ApplyPreparedRecipeToBgraJpegFileAsync` /
`CameraBurstProcessor.ProcessAsync`), so single graded JPEGs and burst frames
share one crop and the encoded JPEG dimensions equal the preview crop. 4:3 /
null is a true no-op (same buffer, no allocation). DNG policy: single and
stacked DNG stay full-frame; no DefaultCropOrigin/DefaultCropSize tag was
added because the editor-side honouring of such tags was not verified here,
so the DNG-aspect decision is escalated, not attempted. Video is unaffected
(video plan/codec untouched). Local gate: Fujify Debug win-x64, Android
Release android-arm64 APK and iOS Release ios-arm64 (signing disabled) build
with 0 warnings / 0 errors. Targeted smoke on the integrated tip: 43/43
passed (`CameraAspectRatioTests`, `CameraBurstGradingProcessorTests`,
`CameraBurstBgraTests`, `CameraBurstGradingConverterTests`,
`CameraModeFixTests`, `FujifyEngineByteIdentityTests`), and the six SHA-256
hashes are identical to master (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`). The full `-All`
gate is not run here. Device-unverified for the owner: preview-vs-captured
JPEG framing per aspect (portrait and landscape), GL crop/mirror/rotation
combination correctness, HUD overlay alignment over the cropped frame,
single and burst JPEG dimensions on real sensors, and front-camera mirror +
aspect together. Escalation: whether DNG should also be cropped by aspect
requires a RAW-writer/editor contract decision.

Camera landscape rotate-layout HUD (2026-12-08), smoke gate only. Branch
`feat/camera-landscape3` (`e2188ac`) merged with `--no-ff` on top of
`8dcff2c` as `c1c31f7`; no concurrent merge landed, so the integrated tree
equals the tested branch tree. The landscape HUD is now the portrait
arrangement rotated: the view sizes `CameraHudOverlayGrid` to portrait
bounds inside a clipped host and rotates it -90 degrees (counter-clockwise)
about its centre, so the portrait bottom edge (shutter deck) lands on the
screen's right edge and the top bar on the left. Elements wrapped in an
`upright` `LayoutTransformControl` are counter-rotated +90 (layout
transform, so their footprint swaps and wide chips/bars cannot overflow):
the back button, format/REC/queue badges, PRO/Recipe/Options actions, the
centre stack (recipe + expert modals, zoom badge, lens row), gallery and
flip buttons, and every film-simulation chip. The Photo|Video switch and
the round shutter intentionally stay at the layout rotation. The LUT rail
container keeps the layout rotation; each chip is counter-rotated and
width-limited to 88 px (`CameraHudLayout.ComputeLutItemWidth` in landscape,
NaN in portrait) with wrapped titles. The camera options modal is now
full-width with a tiled `UniformGrid` (2 columns portrait, 4 landscape) and
no darkening scrim; a transparent backdrop still dismisses on an empty-area
tap. In landscape the viewfinder slot is aspect-fitted to the P2c capture
aspect (letterbox/pillarbox, never stretched) via the new pure
`CameraHudLayout.ComputeViewfinderFitSize`, and the framing overlays use the
same rectangle; portrait keeps the full-bleed host. New headless class
`CameraHudLayoutTests` (10 cases: orientation threshold, rotated frame,
4:3/16:9/1:1 and portrait-frame fits, unmeasured bounds, LUT width rule).
Local gate: Fujify Debug win-x64, Android Release android-arm64 APK and iOS
Release ios-arm64 (signing disabled) build with 0 warnings / 0 errors.
Targeted smoke on the integrated tip: 252/252 passed (all `Camera*` test
classes plus `FujifyEngineByteIdentityTests`), and the six SHA-256 hashes
are identical to master (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`). The full
`-All` gate is not run here. Device-unverified for the owner: landscape
placement/rotation direction (shutter right, top bar left), counter-rotated
element visuals and clipping, LUT rail item order/wrap/legibility, modal
sizing and reachability in landscape, options tile grid density, the GL
viewfinder slot/letterbox mapping, overlay alignment over the letterboxed
frame, and safe-area interaction. Expect one visual iteration.

Camera landscape rotate-layout revert (2026-12-08), smoke gate only. The
rotate-layout landscape merged as `c1c31f7` was broken on device (rotated
viewfinder, invisible HUD). `git revert -m 1 c1c31f7` on branch
`fix/revert-landscape3` (`aebcb2d`) restores the camera UI to the pre-rotate
tree `8dcff2c`: the previous landscape reflow HUD, the full-bleed landscape
viewfinder, the centered 440-px options sheet with its scrim, and the
removal of `CameraHudLayout`/`CameraHudLayoutTests`. No rotation work is
retried here; per-element rotation remains a later step. Local gate: Fujify
Debug win-x64, Android Release android-arm64 APK and iOS Release ios-arm64
(signing disabled) build with 0 warnings / 0 errors. Targeted smoke:
238/238 passed (all `Camera*` classes plus `FujifyEngineByteIdentityTests`),
and the six SHA-256 hashes are identical to master (D60
`662813ef...`/`5cb59070...`, X-T4 `82881108...`/`21cb9ad7...`, Z6
`8094dc71...`/`4cc2025b...`). The full `-All` gate is not run here.
Device-unverified for the owner: that landscape is usable again (upright
viewfinder, visible HUD); the owner confirms on device.

Camera landscape rotate HUD (2026-12-08), smoke gate only. Branch
`feat/camera-landscape-rotate` (`e91784c`) merged with `--no-ff` on top of
`53c0ce6` as `c15b4c4`; master did not move during the work (merge-tree of
`wip/engine-switch` x master and master x the feature was clean), so the
integrated tree equals the tested branch tree. The landscape HUD is again the
portrait arrangement rotated, but the rotation is now layout-aware: the new
`CameraHudRotationHost` measures `CameraHudOverlayGrid` at swapped (portrait)
bounds and rotates it -90 degrees (counter-clockwise) with a render transform
whose matrix maps the overlay rect exactly onto the padded window rect, so the
rotated HUD covers the window and cannot be clipped to a portrait strip (the
previous attempt sized the grid manually inside a clipping host). The host's
padding is screen-space: portrait keeps the classic outer margin, landscape
maps the portrait margins onto the matching screen edges. The live viewfinder
(`ViewfinderRootGrid` and its GPU slot, overlays, level, histogram) was not
modified, stays outside the rotated host and carries no rotation; its P2c
aspect/overlay math is untouched. Label-bearing elements (back, format/REC/
queue badges, PRO/Recipe/Options, recipe and expert panels, zoom badge, lens
chips, every film chip, gallery, flip) are counter-rotated +90 with
`LayoutTransformControl`, so their footprint swaps and they read upright; the
round shutter and the Photo/Video switch intentionally keep the layout
rotation. Result on screen: top bar/actions on the left edge (actions top,
back bottom), shutter mid-right with gallery below and flip above, the
Photo/Video switch on the outer right edge, the LUT rail vertical on the
right and the lens row vertical just inboard of it. LUT chips are counter-
rotated per item, width-limited to 88 px in landscape (`LutItemWidth`, NaN in
portrait) with wrapped titles. The camera options sheet is now a full-width
tile `UniformGrid` (2 columns portrait, 4 landscape) without a dimming scrim;
the close button or a tap on the empty backdrop dismisses it. New headless
`CameraHudLayoutTests` (22 cases) pin: axis/threshold, the counter-clockwise
direction (top bar left, shutter right), matrix coverage of the padded window,
the real host's measure/arrange in both orientations, representative-element
containment/side placement/reading orientation at 2400x1080, 1920x1080 and
1440x1080, viewfinder layer separation and no-clip/no-manual-rotation markup
invariants, and the LUT width/wrap rule (markup + VM). Local gate: Fujify
Debug win-x64, Android Release android-arm64 APK and iOS Release ios-arm64
(signing disabled) build with 0 warnings / 0 errors. Targeted smoke on the
merged tip: 260/260 passed (all `Camera*` test classes plus
`FujifyEngineByteIdentityTests`), and the six SHA-256 hashes are identical
to master (D60 `662813ef...`/`5cb59070...`, X-T4 `82881108...`/`21cb9ad7...`,
Z6 `8094dc71...`/`4cc2025b...`). The full `-All` gate is not run here.
Device-unverified for the owner: landscape placement/rotation direction and
counter-rotated element visuals, touch hit-testing through the rotation,
LUT rail order/wrap/legibility, zoom/lens rail and modal placement, options
tile density and backdrop dismissal, safe-area mapping under a notch, and the
GL viewfinder staying upright with the rotated HUD compositing above it.
Expect one visual iteration.

Camera landscape refinement after the owner device pass (2026-12-08), smoke
gate only. Branch `feat/camera-landscape-refine` (`df270a0`) merged with
`--no-ff` on top of `92ffea7` as `161746a`; master did not move during the
work (merge-tree of `wip/engine-switch` x master and master x the feature
was clean), so the integrated tree equals the tested branch tree. Four
owner-reported quirks fixed. (1) Viewfinder aspect-fit: a new
`ViewfinderFrameSlot` wraps the GPU slot, the fallback image and the framing
overlays (grid/level/histogram); landscape sizes it with the new pure
`CameraHudLayout.ComputeViewfinderFitSize` (full frame, or its capture crop
when the aspect is not 4:3, aspect-fitted inside the window - letterbox/
pillarbox, never full-bleed and never centre-cropped) and the GL surface
fills that box; portrait keeps its full-bleed host and overlay math
numerically unchanged. (2) LUT rail: the landscape rail moved out of the
rotated HUD into screen space - a right-edge vertical `ScrollViewer`
(`CameraLutRailHost`, sibling of the rotation host, just inboard of the
shutter deck: right margin = safe inset + deck strip) that scrolls with
normal unrotated input (a vertical finger drag scrolls the strip); the
in-HUD rail is now portrait-only and both rails share one chip template
(88-DIP width limit in landscape, wrapped titles, no rotation wrapper).
(3) Top icons: the PRO / recipe / options group stacks into a vertical
column in landscape via styles (the local Orientation attribute was removed
because it would beat the style). (4) Sheets: the recipe/expert panels stay
counter-rotated but are anchored flush after the top-bar strip and the
screen bottom, with their host height capped from code-behind to the band
between that strip and the screen-space rail, so both fit the window
instead of sliding off the right edge. New/extended `CameraHudLayoutTests`
(25 cases) pin the viewfinder fit math and frame-slot containment, the
screen-space rail markup (not under the rotating host, no transforms,
vertical scroller, right edge), the shared chip width/wrap rule, the
vertical top-icon style (and the absence of a local Orientation), and a
representative HUD proving element and sheet containment at 2400x1080,
1920x1080 and 1440x1080. Local gate: Fujify Debug win-x64, Android Release
android-arm64 APK and iOS Release ios-arm64 (signing disabled) build with
0 warnings / 0 errors. Targeted smoke on the merged tip: 263/263 passed
(all `Camera*` test classes plus `FujifyEngineByteIdentityTests`), and the
six SHA-256 hashes are identical to master (D60 `662813ef...`/`5cb59070...`,
X-T4 `82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`). The full
`-All` gate is not run here. Device-unverified for the owner: the letterboxed
GL preview mapping (fill vs fit) per aspect and display rotation, rail drag
feel and scrollbar overlap, vertical icon column spacing, sheet cap at
sensor-gesture sizes, safe-area band math under a notch, and touch input on
the counter-rotated sheets. Expect one visual iteration.

Camera landscape fit fix after the owner device pass (2026-12-08), smoke gate
only. Branch `feat/camera-landscape-fit2` (`0058f63`) merged with `--no-ff` on
top of `3aa62bd` as `d2f1fb3`; master did not move during the work
(merge-tree of `wip/engine-switch` x master and master x the feature was
clean). Two follow-ups from the device pass. (1) The camera reports its
preview frame in sensor (portrait) orientation even on a landscape display,
so the new aspect-fit box came out portrait inside the landscape window.
`CameraHudLayout.ComputeViewfinderFitSize` now swaps a frame whose orientation
differs from the window's before fitting, so a 3:4 frame in a landscape
window produces the letterboxed 4:3 landscape box (and the 16:9 crop yields
1440x810 -> 1920x1080 in a 2400x1080 window). (2) Hiding the in-HUD LUT rail
in landscape widened the centre row and slid the rotated lens/zoom row
underneath the screen-space rail; a landscape-only spacer in the HUD rail row
(height bound to `LutItemWidth`, i.e. the strip the rotated rail used)
reserves the band again, so the zoom row ends before the rail. Headless
`CameraHudLayoutTests` extended to 26 cases: swapped-frame fit math (portrait-
reported frame in landscape and portrait), the rail-band spacer markup guard,
and a representative-layout assertion that the zoom row clears the rail at
2400x1080, 1920x1080 and 1440x1080. Real-view headless probe at the device's
2376x968 (with lens chips and a portrait-reported frame) confirmed the
landscape 4:3 box (1291x968 centred) and the zoom row at 2084..2146, clear of
the rail at 2156. Local gate: Fujify Debug win-x64, Android Release
android-arm64 APK and iOS Release ios-arm64 (signing disabled) build with
0 warnings / 0 errors. Targeted smoke on the merged tip: 264/264 passed (all
`Camera*` test classes plus `FujifyEngineByteIdentityTests`), and the six
SHA-256 hashes are identical to master (D60 `662813ef...`/`5cb59070...`, X-T4
`82881108...`/`21cb9ad7...`, Z6 `8094dc71...`/`4cc2025b...`). The full `-All`
gate is not run here. Device-unverified for the owner: the letterboxed GL
preview mapping on real sensors/display rotations, the lens/rail clearance at
other aspect ratios and font scales, and the sheets' cap with the reserved
band. Expect one visual iteration.

Fotufilm foundation, build-only smoke gate (2026-12-09). Branch
`feat/fotufilm-foundation` (`894305b`) merged with `--no-ff` on top of
`1326b39` as `015d86a`; master did not move during the work and merge-tree of
`wip/engine-switch` x master and master x the feature was clean. Vendored the
approved C++ FotufilmCore port and the 47 CC BY-SA 4.0 film profiles from the
Photon Camera source tree (pin `v1.29.2.3`, commit `666fb29ac`) into
`native/vendor/fotufilm/`: 158 core files plus the reference JNI bridge, 47
stock JSONs, the rec2020 reflectance prior, and the upstream LICENSE, NOTICE
and THIRD_PARTY_NOTICES.md. The CC BY-SA 4.0 text was added under `LICENSES/`
and the root `THIRD_PARTY_NOTICES.md` gained the Fotufilm section with the
engine/asset terms, dataset attributions and the Halide note (Halide is not
linked in this build). Added `scripts/build-fotufilm-ffi-android.ps1`, which
finds NDK 27.2, configures the NDK CMake toolchain for arm64-v8a/API 26 with
C++17, no fast-math and no FP contraction, and compiles the vendored core plus
the minimal C-ABI shim `native/vendor/fotufilm/fotufilm_capi.cpp`. The resulting
`libfotufilm_ffi.so` is 30,813,152 bytes, aligned to 16 KB pages, and exports
`ff_abi_version` and `ff_stock_count`; the `.so` and the CMake build directory
are git-ignored and were not committed. Local gate: Fujify Debug win-x64,
Android Release android-arm64 APK and iOS Release ios-arm64 (signing disabled)
build with 0 warnings / 0 errors. `FujifyEngineByteIdentityTests` passed 3/3
and the six SHA-256 hashes are identical to master (D60 `662813ef...` /
`5cb59070...`, X-T4 `82881108...` / `21cb9ad7...`, Z6 `8094dc71...` /
`4cc2025b...`). The full `-All` gate is not run here. This is build-verified
only: the engine is not referenced by the app yet, so no device or runtime path
is exercised. Next step note: the frame round-trip will need the stock-pack and
asset-loader wiring; the current build does not link Halide or any AOT kernel.

Decouple stage 2-4 (2026-12-09), smoke gate only. Branch
`refactor/decouple-stage2` from master `1326b39`. GreyCard is now the default
editor engine; the Fujify GPU pipeline, engine switch and GreyCard migration
notice were removed (see `S51_STAGE2_4.md`). Debug win-x64 app and Release
test builds: 0 warnings, 0 errors. The gate ran each touched class in its own
test-host process (the documented one-class-per-process shape):

- `RenderEngineContractTests` 17/17, `RenderEngineControlSupportTests` 9/9,
  `RenderEngineSeamTests` 3/3, `SpotViewContractTests` 56/56,
  `ObsidianGlassMobileUiTests` 7/7, `NativeLibraryResolverTests` 8/8,
  `MultilingualLocalizationTests` 53/53, `SettingsPersistenceTests` 7/7,
  `GreyCardViewportHostTests` 18/18, `CameraModeFixTests` 14/14,
  `CameraHudLayoutTests` 26/26, `PhotoEditorTests` 63/63 (Library cases
  excluded), all 0 skipped, exit 0.
- Native identity ran, not skipped: `GreyCardByteIdentityTests` 6/6 (the
  asserted GreyCard hashes below) and `FujifyEngineByteIdentityTests` 3/3
  (six Fujify adapter hashes unchanged).
- `PhotoEditorInitialPreviewTests` remains red at 7/10 and the two
  `PhotoEditorTests.Library*` cases remain red; the same failures reproduce
  on a fresh build of unmodified master, so they are pre-existing and not
  caused by this change.

Asserted GreyCard hashes (512 px long edge, `PreviewFrame.BgraBytes`):
D60 neutral `f8f006eb…`, flog2 `35abebdf…`; X-T4 neutral `3b50d575…`,
flog2 `f229fdb2…`; Z6 neutral `83960d97…`, flog2 `1fe739e2…`. Two separate
`dotnet test` processes produced 6/6 each, and the constants match both runs.
The full `-All` gate is not run here.

Fotufilm C-ABI frame round-trip, smoke gate only (2026-12-10). Branch
`feat/fotufilm-cabi-roundtrip` (`e6ee573`) merged with `--no-ff` onto master
`729883d` as `fbebde6`; merge-tree of `wip/engine-switch` x master and master
x the feature was clean. Master moved once during the work (editor/library
fixes), so the smoke tier was re-run on the merged tree. The foundation stub
became ABI v2 in `native/vendor/fotufilm/fotufilm_capi.cpp`: `ff_install`
(stock JSON array, raw reflectance-prior bytes, grain cache directory),
`ff_stocks` and `ff_catalogue` (interned UTF-8 owned by the library for the
process lifetime), and `ff_build_frame`, which fills caller buffers through the
`ff_frame_output` struct: three 33^3 RGBA cubes, 18,271 configuration floats,
feature mask, seed, supports, halation radii, optional grain tiles and their
cache key. Return codes are 0-7; a too-small buffer still reports the required
cube/configuration/grain counts. `ff_abi_version`/`ff_stock_count` stay. The
CMake project now builds the same sources with MSVC (`/O2 /fp:precise`) as well
as the NDK. `scripts/build-fotufilm-ffi-windows.ps1` produced
`fotufilm_ffi.dll` (1,272,832 bytes, six exports) in the git-ignored
`Fujify/libs/win-x64`; the Android script produced `libfotufilm_ffi.so`
(32,866,808 bytes, arm64-v8a) exporting the same six symbols. New
`Fujify/Services/Camera/Fotufilm/FotufilmNative.cs` marshals the ABI
(IsAvailable/LoadError through `NativeLibraryResolver`, no native exception
escapes), and `FotufilmRoundTripTests` exercises install -> 47 stocks -> a
55-control catalogue for `acros100` -> an 8x8 synthetic linear Rec.2020 frame.
Measured cubes: exposure 0..1 (mean 0.638), film output -1.77..1, paper output
-0.117..1.10; configuration 18,271 floats finite; feature mask 0x000200A0.
`.gitattributes` pins only the binary reflectance prior as `-text` (the engine
length-validates its raw RPR1 bytes); the stock JSONs stay `text=auto` because
they are parsed and CRLF-insensitive. The Windows DLL is runtime-verified;
the Android `.so` is build-verified only (load/execute on device not run).
Self-fix: the Android head did not compile at `ae8edac` - the stage 2-4
decouple left `NativeGpuPlatformBridge`/`INativeGpuAndroidSurfaceFactory`
references behind - so the dead assignment in `MainActivity` and
`AndroidNativeGpuSurfaceFactory.cs` were removed. Gate: `FotufilmRoundTripTests`
1/1 and `GreyCardByteIdentityTests` 6/6 (hashes unchanged), 0 skipped; Debug
win-x64, Android Release arm64 APK and iOS Release ios-arm64 unsigned build
with 0 warnings / 0 errors. The full `-All` gate is not run here.

S52 cleanup (2026-12-10), smoke gate only. Branch
`refactor/cleanup-dropped`; removals and the red-test root causes are recorded
in `S52_CLEANUP.md`. Two test-only/environment fixes: the initial-preview fake
seam carries linear pixels again, and `LibraryViewModel` has an internal inline
`UiDispatch` seam so headless tests do not depend on a running dispatcher loop.
Debug win-x64 app and Release test builds: 0 warnings, 0 errors. One class per
test-host process, all 0 skipped:

- `SpotViewContractTests` 56, `ObsidianGlassMobileUiTests` 7,
  `GreyCardViewportHostTests` 18, `CameraModeFixTests` 14,
  `CameraHudLayoutTests` 26, `NativeLibraryResolverTests` 8,
  `SettingsPersistenceTests` 7, `LocExtensionLiveBindingTests` 4,
  `FujifyEngineByteIdentityTests` 3, `GreyCardMaskTests` 6,
  `GreyCardEditMapperTests` 43, `GreyCardMaskRenderTests` 2,
  `RenderEngineContractTests` 17, `RenderEngineSeamTests` 3,
  `RenderEngineControlSupportTests` 9, `PhotoEditorInitialPreviewTests` 10.
- `PhotoEditorTests` 65/65, including both previously red `Library*` cases.
- `GreyCardByteIdentityTests` 6/6 natively, hashes unchanged; the batch of
  131 capability/contract/identity/localization cases was green.

`dotnet test` with two UI classes in one process can still surface the
headless-dispatcher order issue (for example `SpotViewContractTests` after
another class has initialized Avalonia); the per-class runner used above is the
gate shape and is green. The full `-All` gate is not run here.

GreyCard FFI platforms at current master (2026-12-10). Branch
`feat/greycard-platforms` merged current `master` (`c36718a`) as `686a8e2`
with no conflicts; the merge tree `d1651406…` equals both the dry-run tree
and master's tree, so the CI verdict at the branch tip attests the pushed
master content. `FINGERPRINT.txt` is `b99ad6dc…` at ABI 9 and the vendored
snapshot matches 742 files; `verify-greycard-ffi.ps1` rebuilt the win-x64
`greycard_ffi.dll` from the merged sources and loaded it at ABI 9. The iOS
head compile drift (`IOSCameraService` vs `IMobileCameraService`) stays
fixed by the head implementing the current interface; no interface file
changed. CI run `48582878300` at `686a8e2`: Linux x64, Linux arm64
(native `ubuntu-24.04-arm`), macOS/iOS and Windows all green, including
the Apple job. The optional heads job built the macOS head and both
unsigned iOS heads and failed only at its `nm -gU` probe; `-U` is
llvm-nm's `--defined-only`, so this is a true negative — the built app
binary exposes no defined global `gc_*`, and choosing explicit linker
exports versus a bundled framework is a design decision, so the job stays
optional. The branch was then merged into `master` as `d154767`.
Local gate: `Fujify` Debug win-x64 0 warnings, the Fast+Native SMOKE set
ran 103 class processes in 304.5 s, all exit 0; `GreyCardByteIdentityTests`
6/6 and `FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes
unchanged (`662813ef…`/`5cb59070…`, `82881108…`/`21cb9ad7…`,
`8094dc71…`/`4cc2025b…`), `NativeLibraryResolverTests` 8/8. The GreyCard
identity gate asserts only on win-x64 against the Release DLL; on any
other host it returns early and is not a real pass. Device-unverified: a
real iPhone load of the statically linked `gc_*` exports, and the camera
head on hardware.

Fotufilm preview-LUT composer at current master (2026-12-10). Branch
`feat/fotufilm-preview-compose` from `caa58ce`; merged with `--no-ff` as
`a181ad0` (master had not moved, concurrent worktrees retained). Merge-tree
`master x wip/engine-switch` and `master x feat/fotufilm-preview-compose` were
both clean (`eff1e9d1…`). The branch adds one headless service layer only — no
camera, GL, renderer, or GreyCard/editor change.

Local SMOKE gate (smoke-only, not the full `-All` set):
`FotufilmPreviewLutTests` 5/5 (color-contract reference vectors; affine
cross-check of the 33³ tetrahedral sampler against the editor sampler;
47-stock install + catalogue; 65³ compose finite/neutral/rising/deterministic
and cache identity), `FotufilmRoundTripTests` 1/1,
`GreyCardByteIdentityTests` 6/6 and `FujifyEngineByteIdentityTests` 3/3 with
the six SHA-256 hashes unchanged. Composer sanity on `aerocolor2460` (`{}`
document): neutral input 0.25/0.5/0.75 prints 0.178/0.523/0.816, black 0.088,
white 0.948, max neutral tint 0.0386; red input prints 0.868/0.021 (r/b).
Builds: core Debug win-x64, Android Release arm64 APK and iOS Release
unsigned 0 warnings / 0 errors. Runtime-verified on Windows against the local
`fotufilm_ffi.dll` (git-ignored); device/GPU parity of the composed look is
still unverified.

Rendering-engine selector and per-engine LUT rail (2026-12-11). Branch
`wip/engine-selector` from `3fe1996`; merged with `--no-ff` as `71a9b12`
(master had not moved; concurrent worktrees retained). Merge-tree
`master x wip/engine-selector` and `wip/engine-selector x master` were both
clean (`c464f424…`); the concurrent `feat/engine-switch` tree was clean too
(`06df535c…`). This step adds selection and rail binding only — no renderer,
GL, capture, Spektrafilm, GreyCard, or editor-view change.

Recipe: `RawEditParameters` gains `RenderingEngine` (Fujifier = 0 default,
omitted from the JSON while default), `FotufilmStock` and `FotufilmDocument`
(both null and omitted while unset). Clone, `ResetAdjustments` and the
editor-catalog round-trip cover them; older entries deserialize to Fujifier.
`FujifyEngineByteIdentityTests` keeps the six SHA-256 hashes identical
(D60 `662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`, Z6
`8094dc71…`/`4cc2025b…`).

Assets: the 47 vendored stock JSONs and `rec2020-reflectance-prior.coeff`
are `EmbeddedResource`s globbed from `native/vendor/fotufilm/assets` into
the Fujifier assembly; `FotufilmService.InstallOnce` loads them first and
keeps the repository path only as a source-checkout fallback. The camera
options sheet gains a localized 12-language "Rendering engine" row
(Fujifier / Fotufilm / disabled "Spektrafilm (soon)"); selecting Fotufilm
lazily installs behind `FotufilmNative.IsAvailable` and the rail switches
from the Fujifier film simulations to the 47 stocks. Selecting a stock sets
the recipe's `FotufilmStock`. The preview and capture look intentionally
stay on the Fujifier composite path until the render wiring lands (next
step).

Local SMOKE gate (smoke-only, not the full `-All` set): newly added
`CameraEngineSelectionTests` 5/5 (default JSON unchanged; engine/stock/
document clone + catalog round-trip; reset; per-engine rail + refused
Spektrafilm; embedded 47-stock install), plus `FotufilmPreviewLutTests` 5/5,
`FotufilmRoundTripTests` 1/1, `CameraRecipeRoundTripTests` 2/2,
`CameraHudLayoutTests` 25/25 (chip-template type updated to the rail option)
and `FujifyEngineByteIdentityTests` 3/3; 41/41 focused cases green.
Localization dependents `MultilingualLocalizationTests` and
`LocExtensionLiveBindingTests` 57/57. Builds: core Debug win-x64, Android
Release arm64 APK and iOS Release unsigned, 0 warnings / 0 errors.
Runtime-verified on Windows against the local git-ignored `fotufilm_ffi.dll`
(embedded assets install 47 stocks, rail binds 47 chips). Device-unverified:
the Android/iOS embedded-asset load and the selector/rail on hardware.

Fotufilm live preview, CPU + GL (2026-12-11). Branch `wip/fotufilm-preview`
from `941ffea`; merged with `--no-ff` as `3b89b97` (master had not moved;
concurrent worktrees retained). Merge-tree `master x wip/fotufilm-preview`
and the reverse were both clean (`e8514e92…`); the concurrent
`wip/engine-switch` tree was clean too (`9a0d9296…`). This step makes the
live preview show the selected stock when the engine is Fotufilm — CPU
preview and Android GL viewfinder. Capture/burst stay on Fujifier (R3d);
no recipe controls, no Spektrafilm, no PhotoEditor VM/view change.

Engine branch (CPU): `CameraPreviewEngineRouter` sends `engine == Fotufilm`
with a composed LUT to the new `FotufilmPreviewRenderer`, a pointwise
tetrahedral (clamped) BGRA pass over the same `FLog2ColorPipeline`
sampler the editor uses; every other case — including a null or malformed
LUT — takes today's `RealTimeFilmPreviewRenderer.ApplyToPreviewBgra` call
unchanged. Engine, renderer and payload additions are additive; the
Fujifier class body is untouched. `FotufilmPreviewLutTracker` keys the
composed 65³ cube on (stock, document, expansion) and holds a generation
stamp, so the frame loop reuses one instance and a stale compose cannot
overwrite a newer selection.

Async compose and fallback: `PhotoCameraViewModel` composes through
`FotufilmService.TryComposePreviewLut(stock, document,
expandDisplayLinearToSceneLinear: false)` on `Task.Run` when the engine or
stock changes; preview frames only read the cached LUT. A missing native
library or a failed compose clears the look, writes a status line and
keeps the Fujifier preview. Selecting Fujifier restores the composite push.

GL viewfinder: `PreviewLutAtlasPacker` (new, core) generalizes the atlas
tiling to any n and serves both the Fujifier 33³ push and the Fotufilm
65³ atlas (`uLutDim = 65`, 585x520, RGBA16F with RGBA8 fallback).
`CameraGpuPipelinePayload` gains `RenderingEngine`, `FotufilmLutSize` and
`FotufilmLutDataRgb`; the view pushes the composed cube only when the same
array instance was not already uploaded. Under Fotufilm the shader's
`uFotufilm` branch samples the LUT and returns (no flash, sharpness, HDF,
halation or grain), `RenderToneAwarePass` skips the Local Laplacian pass
and `RenderPreviewScene` skips soft-light. The `uFotufilm = 0` path is the
existing code verbatim; rotation/aspect handling is untouched.

Local SMOKE gate (smoke-only, not the full `-All` set): 118/118 focused
cases green, 0 skipped, with the local `fotufilm_ffi.dll` and repo
`test_files/`. New Fast classes: `FotufilmPreviewRendererTests` 6 (grid
points exact, affine probes across the tetrahedral corners, clamp, BGRA
order/alpha, pointwise neighbourhood independence + determinism,
histogram coverage), `FotufilmPreviewLutTrackerTests` 4 (same-key reuse,
stale-generation rejection, failed-compose retry, reset),
`PreviewLutAtlasPackerTests` 4 (33³ and 65³ layout, clamped 65³
round-trip, identity ramp) and `CameraPreviewEngineRouterTests` 4
(Fujifier byte-identical fallback, Fotufilm branch differs and matches the
renderer, engine/LUT guards). Dependents retained green:
`CameraEngineSelectionTests`, `CameraRenderParityTests`,
`FotufilmPreviewLutTests` (install 47, compose, `Assert.Same` cache),
`FotufilmRoundTripTests`, `CameraRecipeRoundTripTests`,
`CameraModeFixTests`, `CameraHudLayoutTests`. `FujifyEngineByteIdentityTests`
3/3 with the six SHA-256 hashes unchanged (D60
`662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`, Z6
`8094dc71…`/`4cc2025b…`). Builds: core Debug win-x64, Android Release
arm64 APK and iOS Release ios-arm64 unsigned, 0 warnings / 0 errors.
Runtime-verified on Windows (CPU routing, composer cache, fallback).
Device-unverified: the Android GL preview look, fps and thermal cost of
the 65³ atlas, and the iOS CPU path on hardware.

Fotufilm capture and burst grading (2026-12-11). Branch
`feat/fotufilm-capture` from `1b6c169`; merged with `--no-ff` as
`25fbea3`. Master had not moved (actual local tip `1b6c169`; `origin/master`
`caa58ce` is an ancestor). Concurrent `wip/engine-switch` retained. Merge-trees
`wip/engine-switch x master` (`5db04ae…`) and `master x feat/fotufilm-capture`
(`baac3f1…`) both clean. This step grades still capture and JPEG bursts with
the same composed 65³ display-sRGB cube the preview samples; the Fujifier
path, DNG output, recipe controls and Spektrafilm are untouched.

Branches: still capture in `PhotoCameraViewModel.CapturePhotoAsync` reads the
recipe snapshot's engine/stock/document; `FotufilmCaptureRenderer.TryResolveLut`
uses the `FotufilmPreviewLutTracker` cube when the key matches, otherwise
composes once through `FotufilmService.TryComposePreviewLut` (the tracker is
read-only here so a queued job cannot retarget the viewfinder). The graded
JPEG takes the same decode → optional mirror → aspect crop → JPEG-quality /
UltraHDR pipeline as Fujifier; a null cube, native failure or grading error
falls back to `RealTimeFilmPreviewRenderer.ApplyRecipeToJpegFileAsync`. Burst:
`CameraBurstProcessor.ProcessAsync` resolves one cube at group start and every
frame goes through `FotufilmCaptureRenderer.ApplyLutToBgraJpegFileAsync`;
frames keep the platform mirror. Burst DNG stacking is unchanged.

Single colour source: `FotufilmCaptureRenderer` delegates every pixel to
`FotufilmPreviewRenderer.ApplyToPreviewBgra` (the
`FLog2ColorPipeline.SampleTetrahedral` step over the composed cube), so
capture is pointwise-identical to the CPU preview for the same input. The
Fujifier capture refactor only extracted `DecodeJpegToBgra` /
`EncodeBgraJpegToFile` (same SKCodec/SKImage calls and order) and is
byte-identical.

Local SMOKE gate (smoke-only, not the full `-All` set) on merged master:
158/158 focused cases green, 0 skipped. New Fast class
`FotufilmCaptureGradingTests` 11 (engine/stock routing, tracker-cube reuse,
one normalized compose, malformed/native-failure fallback, tetrahedral grade
determinism, still mirror/1:1 crop at 16x12→12x12, burst per-frame cube match,
frozen group cube, no-stock Fujifier fallback, platform-mirror preservation).
Dependents retained green: `FotufilmPreviewRendererTests`,
`FotufilmPreviewLutTrackerTests`, `CameraPreviewEngineRouterTests`,
`FotufilmPreviewLutTests`, `CameraBurstGradingProcessorTests`,
`CameraBurstBgraTests`, `CameraBurstContractTests`,
`CameraBurstGradingConverterTests`, `CameraBurstUiTests`,
`CameraAspectRatioTests`, `CameraModeFixTests`, `CameraEngineSelectionTests`,
`CameraRenderParityTests`, `FotufilmRoundTripTests`,
`CameraRecipeRoundTripTests`, `CameraHudLayoutTests`.
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes unchanged
(D60 `662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`, Z6
`8094dc71…`/`4cc2025b…`). Builds: core Debug win-x64, Android Release arm64
APK and iOS Release ios-arm64 unsigned, 0 warnings / 0 errors.
Runtime-verified on Windows CPU (still/burst grading, fallback, cube parity).
Device-unverified: Android/iOS capture colours and JPEG-vs-preview match on
hardware. Deferred: scene metering and grain tiles belong to a later
full-engine capture step; R3c's GL (trilinear) preview can still diverge from
the CPU (tetrahedral) preview.

## Fotufilm catalogue-driven recipe controls (R3e)

The Fotufilm engine now exposes its own recipe controls while a stock is
selected. `FotufilmCatalogue` parses `ff_catalogue` (slider/chips/toggle/menu,
scales with admitted ranges and stops, foldsUnder), `FotufilmEditDocument`
round-trips the sparse document (sorted keys, null = engine default), and
`FotufilmRecipeController` applies edits: a resting value/default choice clears
the field, values clamp to the track, push/pull selects a published stop only
(no interpolation), and a stock change reloads that stock's default document.
`PhotoCameraViewModel.FotufilmControls` (partial; the shared VM file gains only
the `partial` keyword and hook calls) groups the visible controls and persists
each edit into `RawEditParameters.FotufilmDocument`; the preview LUT recompose
is debounced (180 ms) through `FotufilmPreviewLutTracker`, so the live preview
and the capture cube catch up after the drag instead of per tick. Fujifier's
recipe drawer is unchanged (the Fujifilm controls are simply hidden while the
Fotufilm catalogue is shown). `FotufilmService.Catalogue` caches per
(stock, document). A missing `fotufilm_ffi` or failed catalogue hides the
panel. `PhotoEditorViewModel*.cs` / `PhotoEditorView.axaml` untouched; no GL,
capture or vendored Fotufilm changes.

Local SMOKE gate (smoke-only, not `-All`) on merged master (merge
`5b7a4b4`): 373/373 focused cases green, 0 skipped. New Fast class
`FotufilmControlsTests` 10 (catalogue kinds/fields, document round-trip and
sorted JSON, edit persist + recompose callback, stock-change reset, discrete
push stops, grain/light filtering with preflash retained, native-unavailable
hide, real portra400 catalogue, real push edit recomposing a different 65^3
cube, headless camera-VM panel load/edit/reset). Dependents retained green:
`FotufilmPreviewLutTests`, `FotufilmPreviewLutTrackerTests`,
`FotufilmPreviewRendererTests`, `FotufilmCaptureGradingTests`,
`FotufilmRoundTripTests`, `Camera*`, `MultilingualLocalizationTests`,
`LocExtensionLiveBindingTests`, `SettingsPersistenceTests`.
`FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes unchanged
(D60 `662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`, Z6
`8094dc71…`/`4cc2025b…`). Builds: core Debug win-x64, Android Release arm64
APK and iOS Release ios-arm64 unsigned, 0 warnings / 0 errors.
Runtime-verified on Windows: catalogue parse, document persistence, controller
edits, headless camera-VM panel load/edit/stock-reset, and a real push edit
recomposing a different preview cube. Device-unverified: on-device control
rendering and live preview update on hardware (no device run here).

## Fotufilm rendering-engine MILESTONE gate record

Milestone gate record, 2026-12-13, Fotufilm rendering engine. The gate was
blocked by one deterministic failure, `RenderEngineControlSupportTests.
CatalogCoversEverySettableEditField`: the R3b recipe fields `RenderingEngine`,
`FotufilmStock` and `FotufilmDocument` are camera-recipe-only and are never
sent to an editor render engine, exactly like the existing `CameraOnlyFields`
entries. Branch `fix/catalog-fotufilm-camera-only` (commit `6ae14ba`) adds the
three names to that set and touches no production code; it merged `--no-ff`
as `01c65b1` on top of `2504f03` with the concurrent tree retained. The
integrated tip is `01c65b1` (tree `b264e39b…`), byte-identical to the tested
branch tree, and `master` did not move during the gate (verified before and
after). Focused smoke 27/27 green: `RenderEngineControlSupportTests` 9
(including the catalog case), `RecipeSchemaNoOpTests` 4,
`FotufilmControlsTests` 10, `FotufilmRoundTripTests` 1 and
`FujifyEngineByteIdentityTests` 3.

`pwsh scripts/run-tests-batched.ps1 -All` exited 0: 148 class runs in
914.7 s, 1255 discovered cases, 1244 passed, 0 failed, 11 skipped (the static
visual-inspection skips: 7 `ScreenshotVerificationTests`, 3
`WindowDecorationsTests`, 1 `RightSidebarScrollTests`). The Native category
ran 58 cases across 20 classes with 0 skipped; `FotufilmRoundTripTests` ran
the real `fotufilm_ffi` in 11.7 s (not skipped); all 26 Study classes
executed (`GreyCardShoulderStudyTests` 14.3 s, `GreyCardSliderLatencyTests`
13.2 s, viewport host/split 25.7 s / 22.8 s). `SpotViewContractTests` is
green under the per-class batching, as is the retouch render queue.
`FujifyEngineByteIdentityTests` ran 3/3 with the six SHA-256 hashes matching
the baseline unchanged (D60 `662813ef…`/`5cb59070…`, X-T4
`82881108…`/`21cb9ad7…`, Z6 `8094dc71…`/`4cc2025b…`). No run was discarded:
`master` never moved and no class failed. Merge-tree `wip/engine-switch` ×
`master` is clean before and after the record (`wip/engine-switch` at
`c526041`, already an ancestor of `master`), and `master` ×
`feat/engine-switch` is clean too.

Fotufilm end to end: stock catalogue → recipe controls → preview LUT recompose
→ capture/burst grading cube → RAF/DNG recipe JSON, all through
`fotufilm_ffi`; the Fujifier editor and its six byte-identity hashes are
untouched.

## Spektrafilm foundation gate record (build-only)

Foundation gate record, 2026-12-14, Spektrafilm spectral engine. Vendored
the Spektrafilm engine (`spectral_*.cpp/.h`, GPL-3.0), its colour-science
BSD-3 constants and its CC BY-SA 4.0 spectral profiles (28 film/print models
plus the shared basis grid, 3.2 MB) from the Photon Camera tree pin
`v1.29.2.3` / `666fb29` (Spektrafilm `0.3.4` / `3bb2c2d`) into
`native/vendor/spektrafilm/`. Licence discipline: engine GPL-3.0 is
compatible with the GPL-3.0-or-later application; colour-science BSD-3 and
the CC BY-SA 4.0 profiles are recorded in `THIRD_PARTY_NOTICES.md` with the
full texts retained beside the code. `spectral_jni.cpp` is vendored for
reference but not compiled (JNI dependency); the FFI compiles only the six
plain-C++ engine sources.

This step is build-only: a minimal C-ABI stub exposes `spektra_abi_version()`
(1) and `spektra_film_count()` (28, baked from the shipped model files). No
`generate()`/LUT/graph entry point, no render or UI wiring.

Build smoke (`feat/spektrafilm-foundation`, merged `--no-ff` as `78d17f1` on
`27a0891`; merge-tree `master` × `feat/spektrafilm-foundation` and
`master` × `feat/engine-switch` both clean):
- `scripts/build-spektrafilm-ffi-android.ps1`: NDK 27.2, arm64-v8a, API 26,
  C++17, `-fno-fast-math -ffp-contract=off`, 16 KB page align (`LOAD` align
  `0x4000`); produced `Fujify.Android/libs/arm64-v8a/libspektrafilm_ffi.so`
  (1,615,656 bytes); exported `spektra_abi_version` and `spektra_film_count`
  present (llvm-nm); packaged into the arm64 APK.
- `scripts/build-spektrafilm-ffi-windows.ps1`: MSVC host toolchain; produced
  `Fujify/libs/win-x64/spektrafilm_ffi.dll` (22,016 bytes); both symbols
  present (dumpbin).
- Builds: core Debug win-x64, Android Release arm64 APK and iOS Release
  ios-arm64 unsigned, all 0 warnings / 0 errors.
- `FujifyEngineByteIdentityTests` 3/3 with the six SHA-256 hashes unchanged
  (D60 `662813ef…`/`5cb59070…`, X-T4 `82881108…`/`21cb9ad7…`, Z6
  `8094dc71…`/`4cc2025b…`).

Build-verified only; runtime (generate/render round-trip) is a later step.

## Spektrafilm generate round-trip gate record (smoke)

Round-trip gate record, 2026-12-14, Spektrafilm spectral generate. `generate()`
is now a real C-ABI entry point (`spektra_generate`, ABI v2): the two model
payloads travel as (bytes, length) with upstream cache keys, the 25/15/11
option arrays as `const float*`, dye orders as ints, and the 2 (or 9 with the
spatial graph) tables go into caller-provided RGBA float buffers. A non-null
table array reports every required length without copying (size-query mode);
too-small buffers return `SPEKTRA_ERR_BUFFER_TOO_SMALL` after filling
`size_out`; the topology check and model-cache invalidation mirror
`spectral_jni.cpp`. Builds: Windows `spektrafilm_ffi.dll` (127,488 bytes, MSVC,
`spektra_abi_version`/`spektra_film_count`/`spektra_generate` exported) and
Android arm64 `libspektrafilm_ffi.so` (1,906,656 bytes, same three symbols,
packaged in the arm64 APK).

The managed side embeds `assets/manifest.json` and the 28 gzip spectral models
(shared basis + 20 films + 8 prints, 3.2 MB) and re-verifies the compressed
SHA-256 and exact inflated length before generate. Defaults reproduce upstream
`SpectralFilmTuning.DEFAULT` (film 0,1,1,1,1,1,1,0,0,1,0,0,0,1,6 + zero DIR
matrix; print 1,0,1,0…,1,1,1,1,1,1,0; scan 0,0.98,0,0.01,0,0,1,6,0.03×3; CMY
dye order). `SpektrafilmService.TryGenerate(film, paper, …)` returns the film
and print tables (and the seven graph tables when asked) and caches by
film/paper/options; nothing is wired to the camera, renderer or UI.

Smoke (`feat/spektrafilm-roundtrip`, commit `665ce56`, merged `--no-ff` as
`b79945f` on `4876351`; tree `953ff8a…`): 8/8 green, 0 failures.
`SpektrafilmRoundTripTests` 4 — default `kodak_portra_400` +
`kodak_portra_endura`: film rgb range [0.0874, 0.9628], print [0.0426,
0.8437], every alpha 1 and every value finite/in [0,1] (1,098,500 floats per
table); film black `0.0971/0.1009/0.0874` → white `0.7563/0.7580/0.7565`,
print black `0.0431/0.0426/0.0522` → white `0.8232/0.8235/0.8159`. Two direct
native runs are bit-identical (film `23c02aa2…`, print `534e5cb8…`). A
buildGraph run returns 9 tables with every graph value finite. `film_count`
28 = 20 films + 8 prints; embedded manifest schema 4, lattice 65, model
resources present in the assembly. `FotufilmRoundTripTests` 1 (resolver path
still loads the other FFI) and `FujifyEngineByteIdentityTests` 3/3 with the six
SHA-256 hashes unchanged (D60 `662813ef…`/`5cb59070…`, X-T4
`82881108…`/`21cb9ad7…`, Z6 `8094dc71…`/`4cc2025b…`). Builds: core Debug
win-x64, Android Release arm64 APK and iOS Release ios-arm64 unsigned, all
0 warnings / 0 errors. `master` was verified at `4876351` before and after;
merge-tree `wip/engine-switch` × `master` and `master` ×
`feat/spektrafilm-roundtrip` both clean.

Runtime-verified on Windows (real LUT generation through the DLL). Device-
unverified: Android .so generation and iOS linking (the iOS head does not ship
the static archive yet); the camera/GL integration is a later step.
Old editor engine deleted (2026-12-14). Branch `refactor/delete-old-engine`
from `27a0891`. Stage 7-8 removed the CPU Fujify renderer, its adapter, the
fallback wrapper, `RetouchAndLensBlurEngine`/`LocalContrastProcessor`/
`DefringeProcessor`/`OutputSharpener`, and `native/render_gpu_ffi`; details in
`S53_OLD_ENGINE_DELETED.md`. GreyCard is the only editor engine and an
unloadable `greycard_ffi` surfaces the native loader text instead of falling
back.

Local SMOKE gate (`Fast` + `Native`, one class per process, repo `test_files/`
and `fuji_samples/` present): 109 class runs in 248.6 s, 0 failed, 0 skipped. `GreyCardByteIdentityTests` 6/6 ran natively on
win-x64 and the six asserted hashes are unchanged (D60 neutral `f8f006eb…`,
D60 flog2 `35abebdf…`, X-T4 neutral `3b50d575…`, X-T4 flog2 `f229fdb2…`, Z6
neutral `83960d97…`, Z6 flog2 `1fe739e2…`). `NativeLibraryResolverTests` 8/8.
The touched Slow/Study classes also passed: `BaseLiftIdentityTests`,
`GreyCardExportTests`, `GreyCardExportMetadataTests`, `GreyCardScopesTests`,
`GreyCardS15PreviewTests`, `GreyCardSliderLatencyTests`,
`GreyCardCropDevelopTests`, `GreyCardColorDiagnosticsTests`,
`GreyCardNativeContractTests`, `RenderEngineContractTests`,
`RenderEngineControlSupportTests`. `Fujify` Debug win-x64 build: 0 warnings,
0 errors; Release test build: 0 warnings. Class counts after merging current master
(Spektrafilm round-trip included) are 140 total (90 Fast, 20 Native, 8 Slow,
22 Study). `RenderEngineContractTests` left the
serial heavy list (peak ~106 MB); `PhotoEditorTests` stays.

## Spektrafilm display-LUT composer gate record (smoke)

Composer gate record, 2026-12-14, Spektrafilm pointwise preview LUT. The new
`SpektrafilmPreviewComposer` bakes the realtime spectral tone path of
`raw/SpektrafilmToneAlgorithm.kt` over the S2 `spektra_generate` tables into one
65^3 display-sRGB LUT: display sRGB -> sRGB EOTF -> linear sRGB D65 -> linear
ProPhoto D50 (documented sRGB/XYZ + Bradford D65->D50 + ProPhoto D50 product,
exact inverse) -> /2.88 -> ProPhoto encode -> film cube (tetrahedral, RGBA
`((b*65+g)*65+r)*4` layout) -> [/1.5 -> print cube] -> ProPhoto decode -> linear
ProPhoto -> linear sRGB -> clamp [0,1] -> sRGB OETF. The scan/dye/development and
output-gamut mapping are baked into the engine cubes (Scanner::scan with the
default Cam16 gamut, knee {0,1,6}); the other gamut algorithms stay engine-side
and are unverified here. Spatial stages (diffusion, halation, glare, scanner
blur/unsharp, DIR, grain) are excluded, like the Fotufilm preview bake. Output
is RGB `((b*65+g)*65+r)*3`, matching `LutCube3D`/`FotufilmPreviewLut`; nothing
is wired to the camera, renderer or UI.

`SpektrafilmService.TryComposePreviewLut(film, paper?, options?)` caches by
film/paper/options. No version bump, no Fotufilm/Fujifier path touched.

Smoke (`feat/spektrafilm-compose`, commit `102b9b7`, merged `--no-ff` as
`e2378ef` on `be65a05`): 16/16 green, 0 failed, 0 skipped.
`SpektrafilmComposeTests` 6 — sRGB EOTF/OETF vectors (0.04045/0.0031308,
0.5/0.21404114), ProPhoto transfer (2^-9/2^-5 toe, 0.18 -> 0.385662, round
trips), sRGB white -> linear ProPhoto `0.9999999/1.0000001/1.0000000` and the
matrix round trip. `kodak_portra_400` + `kodak_portra_endura` compose to 65^3
RGB, all finite in [0,1], range [0.0000, 0.8940]; neutral axis 0.5 ->
`0.4981/0.5048/0.5042`, black `0.0497/0.0533/0.0659`, white
`0.8173/0.8207/0.8197`, max neutral spread 0.0126, luminance rising 0.0043 ->
0.6381. `fujifilm_velvia_100` direct scan: range [0.0000, 0.8729], neutral 0.5
-> `0.5230/0.5107/0.5136`. Two direct composes are bit-identical
(`2fc8ebab…`) and the service returns the cached instance.
`SpektrafilmRoundTripTests` 4 and `GreyCardByteIdentityTests` 6/6 with the six
asserted hashes unchanged (D60 `f8f006eb…`/`35abebdf…`, X-T4
`3b50d575…`/`f229fdb2…`, Z6 `83960d97…`/`1fe739e2…`). Builds: core Debug
win-x64, Android Release arm64 APK and iOS Release ios-arm64 unsigned, all
0 warnings / 0 errors. `master` verified at `be65a05` before and after;
merge-tree `wip/engine-switch` × `master` and `master` ×
`feat/spektrafilm-compose` both clean.

Runtime-verified on Windows (real tables through the DLL). Device-unverified:
Android composition and iOS linking; camera/GL wiring is a later step.

## Spektrafilm selector gate record (smoke)

Selector gate record, 2026-12-14. The Spektrafilm engine is now selectable: the
`PhotoCameraView` engine pill is enabled, the rail lists the 20 vendored films,
and an 8-paper selector appears in the options sheet only when a negative film
is selected. Selecting a film/paper persists `SpektrafilmFilm`,
`SpektrafilmPaper` (null for direct-scan positives) and leaves `SpektrafilmOptions`
null, then composes `SpektrafilmService.TryComposePreviewLut` into a
`SpektrafilmPreviewLutTracker` cache. No preview/GL/capture path changed and no
Fujifier/Fotufilm rail behavior changed; Fujifier and Fotufilm recipes keep their
exact JSON (three fields are `WhenWritingNull`), and `SpektrafilmPaper` defaults
to `kodak_portra_endura` for negatives (4 positives scan directly, needing none).

Smoke (`feat/spektrafilm-selector`, commit `7ba0e49`, merged `--no-ff` as
`a176876` on `1449fa0`): 44/44 green, 0 failed, 0 skipped.
`SpektrafilmSelectorTests` 5 — catalogue 20 films (4 positive)/8 papers, positive
direct-scan vs negative default-paper, negative selection persists the paper and
shows the selector, positive clears it and hides the selector, and
compose-on-selection yields a finite 65^3 display-sRGB cube for
`kodak_portra_400` + `kodak_portra_endura`. `CameraEngineSelectionTests` (rail
follows all three engines), `CameraRecipeRoundTripTests` (3 new fields),
`RecipeSchemaNoOpTests` (new fields default/reset null, unchanged GreyCard JSON),
`RenderEngineControlSupportTests` (CameraOnlyFields), `PreviewLutAtlasPackerTests`,
and `SpektrafilmComposeTests` stay green. `GreyCardByteIdentityTests` 6/6 with the
six asserted hashes unchanged (D60 `f8f006eb…`/`35abebdf…`, X-T4
`3b50d575…`/`f229fdb2…`, Z6 `83960d97…`/`1fe739e2…`). Builds: core Debug win-x64,
Android Release arm64 APK and iOS Release ios-arm64 unsigned, all 0 warnings /
0 errors. `master` verified at `1449fa0`; merge-tree `wip/engine-switch` ×
`master` and `master` × `feat/spektrafilm-selector` both clean. Found-not-fixed:
`PreviewLutAtlasPacker` reads a red-major cube while the composer record docs
claim blue-major; left as a TODO for the S5 atlas wiring (tests pin the current
order).

Runtime-verified on Windows (real `spektrafilm_ffi.dll` compose). Device-unverified:
Android/iOS composition, the rail interaction, and the capture/GL wiring (S5/S6).

## Spektrafilm live preview gate record (smoke)

Preview-wiring gate, 2026-12-14, Spektrafilm CPU + Android GL. The camera frame
loop now routes `RenderingEngine.Spektrafilm` through
`CameraPreviewEngineRouter.TryApply` into the shared `FotufilmPreviewRenderer`
sampler (65^3 tetrahedral over the S3 display-sRGB cube), and
`SyncGpuPreviewShader` pushes the same cube to the GL viewfinder through the
generalized engine-LUT path (payload `EngineLutSize`/`EngineLutDataRgb`, shader
`uEngineLut`, formerly `FotufilmLutSize`/`uFotufilm`) instead of a second
near-identical branch. Under either engine the shader samples only the atlas:
no flash, sharpness, HDF, halation, grain, Local Laplacian tone or soft-light.
Compose completion now resyncs the shader; a null/failed cube keeps the
Fujifier preview and reports "using the Fujifier preview". Fujifier and
Fotufilm CPU branches are unchanged; the frame loop reads only the cached cube.

Atlas packer order resolved: the Fujifier composite bake writes red-major
`((r*n+g)*n+b)*3` (its CPU sampler uses `strideR = n*n*3`), while the official
`.cube` path and the Fotufilm/Spektrafilm composers are blue-major
`((b*n+g)*n+r)*3`. `Pack` now takes the blue-major native order the composers
emit and `PackCompositeRedMajor` keeps the Fujifier composite push
byte-identical; both write the tile slice=blue / x=red / y=green atlas the
`uLutDim` sampler reads. `PreviewLutAtlasPackerTests` round-trips the atlas
through that shader mapping and the shared CPU sampler, and asserts the
red-major composite packs identically to the blue-major reorder, so the
S4-found red-major/blue-major mismatch is closed.

Smoke (`feat/spektrafilm-preview`, commit `7d58822`, merged `--no-ff` as
`256377e` on `601da3b`): 71/71 green, 0 failed, 0 skipped, including
`CameraPreviewEngineRouterTests` (Spektrafilm uses its cube, Fujifier/Fotufilm
unchanged, null/malformed falls back, each engine uses only its own cube and
lattice points map exactly), `PreviewLutAtlasPackerTests`,
`FotufilmPreviewRendererTests`, `SpektrafilmSelectorTests`/`ComposeTests`/
`RoundTripTests`, `CameraEngineSelectionTests`, `CameraRecipeRoundTripTests`,
`RecipeSchemaNoOpTests`, and the camera VM dependents. `GreyCardByteIdentityTests`
6/6 with the six asserted hashes unchanged (D60 `f8f006eb…`/`35abebdf…`, X-T4
`3b50d575…`/`f229fdb2…`, Z6 `83960d97…`/`1fe739e2…`). Builds: core Debug
win-x64, Android Release arm64 APK and iOS Release ios-arm64 unsigned, all
0 warnings / 0 errors. `master` verified at `601da3b` before and after;
merge-tree `master` × `feat/spektrafilm-preview` and `feat/engine-switch` ×
`master` both clean.

Runtime-verified on Windows (CPU sampler, real `spektrafilm_ffi.dll` compose).
Device-unverified: Android GL Spektrafilm look, fps/thermal, and the iOS
viewfinder (CPU path is shared); capture is S6.

## S54 mask fix, heal size range and right-drag gate record (smoke)

Gate record, 2026-12-14, branch `fix/mask-and-brush` from master `601da3b`.
The new `PhotoEditorMaskVmTests` (`Native`) drives the real Mask commands
through `PhotoEditorViewModel` on the real GreyCard seam and
`test_files/Nikon-Z6.NEF`: brush/linear/radial/luma/colour add, select,
exposure+feather+amount, overlay on/off and delete; overlay token, engine
edit, frame-hash changes and the live proxy render are asserted. Bisect at
`ae8edac^`, `ae8edac`, `c36718a^`, `c36718a`, `be65a05^`, `be65a05`
(same test, local ABI-9 dll): every mask assertion passes except the live
proxy, which fails with the native `Expected a GreyCard image.` — the
proxy passed `MemoryOpenImage` to the GreyCard engine; production broke at
`ae8edac` (GreyCard became the default engine) and became unconditional at
`be65a05` (old engine deleted). The fix renders the proxy on the seam image
with a proxy-sized target and serializes native edit/preview/export passes
behind one engine gate (`Dispose` included). The heal brush is now a
2..150 px radius (quadratic 0..100 slider, default 35 px), and right-drag
on the canvas resizes the heal and mask brushes through the shared
`BrushSizeDrag` session. Details: `S54_MASK_FIX.md`.

Local SMOKE gate (`run-tests-batched.ps1 -Category Fast,Native`): 115
class runs, all exit 0, `PhotoEditorMaskVmTests` native in 15.0 s. Touched
classes 207/207, 0 skipped, `GreyCardByteIdentityTests` 6/6 with the six
hashes unchanged, `MultilingualLocalizationTests` green. `Fujify` Debug
win-x64 0 warnings. Visual verification of masks, heal sizes and right-drag
at fit/100%/zoomed is still owed on Nikon-Z6.NEF.

S54 follow-up, 2026-12-14: the heal brush maximum rose to a 500 px radius
(a 1000 px wide brush; the panel shows the width) and the resize ring stays
visible while a right-drag travels past the viewport edge. The
`PhotoEditorMaskVmTests` now assert on the recording seam instead of the
dispatched `PreviewBitmap`: `Dispatcher.UIThread.RunJobs` belongs to whichever
thread initialized Avalonia first, so a whole-assembly run could pump on the
wrong thread, drop the frame post and wait out its timeout (2-in-8 flake);
eight consecutive 81-test filter runs were green after the change. Touched
battery 207/207, 0 skipped; SMOKE (`Fast,Native`) 115 class runs exit 0,
`PhotoEditorMaskVmTests` native in 9.8 s; Debug win-x64 0 warnings.

## Spektrafilm capture gate record (S6, smoke)

Capture-wiring gate, 2026-12-14, Spektrafilm stills and bursts, Windows CPU.
The capture path is now engine-branched like the preview:
`CameraCaptureEngineRouter.TryResolveLut` picks the cube from the recipe
snapshot — Fotufilm keeps its own resolver, Spektrafilm reuses the preview
tracker's cube when film/paper/options match and composes at most once
otherwise — and the new `EngineCaptureRenderer` grades both stills and burst
frames through that one cube. The colour step is the preview renderer's
tetrahedral sampler over the same 65^3 display-sRGB cube, so a graded pixel is
pointwise-identical to the viewfinder frame. `FotufilmCaptureRenderer` keeps
its Fotufilm-typed surface as a facade over the shared renderer (this commit
also normalises that file's stored line endings to LF; the content change is
19+/52-). The Fujifier path keeps `RealTimeFilmPreviewRenderer` untouched, the
DNG/RAW stack output stays ungraded and full-frame, and a null, failed or
malformed cube falls back to the Fujifier capture path. A burst resolves its
cube once per group, so a mid-burst recipe change cannot retarget queued
frames.

Paper resolution mirrors the preview: a positive film drops the paper and
scans directly, a negative without a selection uses `kodak_portra_endura`.

Smoke (`feat/spektrafilm-capture`, commit `9be70ed`, merged `--no-ff` as
`8060027` on `2f9770d`): 274 camera tests green (0 failed, 0 skipped) before
the merge, including the new `SpektrafilmCaptureGradingTests` 15/15 — per-engine
isolation (a Fotufilm engine never reads a Spektrafilm cube or vice versa),
preview-cube reuse without recompose, compose-once on a key mismatch,
positive/negative paper resolution, null/malformed fallback, preview ⇄ capture
byte equality and lattice determinism, still mirror + aspect crop, burst
determinism, frozen group cube and Fujifier fallback, the Fotufilm facade
parity, and a native-gated real compose. On the merged tree: capture/burst
group 49/49 and the engine/recipe/atlas group 91/91, both with
`GreyCardByteIdentityTests` 6/6 and the six asserted hashes unchanged (D60
`f8f006eb…`/`35abebdf…`, X-T4 `3b50d575…`/`f229fdb2…`, Z6 `83960d97…`/
`1fe739e2…`).

Runtime-verified on Windows with the real `spektrafilm_ffi.dll`: Kodak Portra
400 on Portra Endura composes in 897 ms, routing then reuses that cube in 0 ms,
and a graded frame equals the preview sampler byte for byte (the composed look
changes the probe pixel 150,90,40 → 151,65,15). Device-unverified: Android/iOS
still and burst output on hardware, and capture latency. Builds: core Debug
win-x64, Android Release arm64 APK and iOS Release ios-arm64 unsigned, all
0 warnings / 0 errors.

## Spektrafilm tuning gate record (S7, smoke)

Tuning-panel gate, 2026-12-14, Spektrafilm Film / Print / Scan controls, Windows
CPU. `SpektrafilmTuning` is the sparse, named tuning document behind the
recipe's `SpektrafilmOptions`: upstream field names, defaults and clamps
(`SpectralFilmTuning.kt`, Apache-2.0 pin v1.29.2.3), a document that rests at
the engine defaults encodes to null, and only changed fields are written.
`ToOptions()` is pinned slot for slot against
`SpektrafilmOptions.CreateDefault()` — the DIR flag/amount/layers and the
no-matrix slot 15, the print exposure-compensation, preflash and chemistry
conditionals, the scan white/black flags and levels, and the three grain
defaults. `SpektrafilmCatalogue` is the app-owned Film / Print / Scan catalogue:
the print block exists only for a negative film with a paper, preflash shifts
only above zero, chemistry gammas only when enabled, scanner levels only with
their correction and a direct scan, and the gamut knees follow the chosen
method. `SpektrafilmControlPanel` renders the catalogue as slider/pill/toggle
rows without rebuilding on an edit, so a drag keeps its thumb; edits persist
immediately and a 180 ms debounce coalesces the 65³ recompose. The capture
router now decodes the same document through the same helper, passes the option
arrays into the compose delegate, and only reuses a cached preview cube when its
`OptionsKey` matches. All panel copy is localized in the twelve languages.

Smoke on `feat/spektrafilm-tuning`: 436/436 green (0 failed, 0 skipped) across a
union filter spanning the camera, Spektrafilm/Fotufilm, localization and
engine-control families. That figure is the union, not a `~Camera` count: the
bare `FullyQualifiedName~Camera` filter is 275 tests. The run included the new
`SpektrafilmTuningTests` 10/10 and
`SpektrafilmCatalogueTests` 13/13, `SpektrafilmCaptureGradingTests` 19/19
(a default-options cache entry is not reused for a tuned document, a tuned entry
still is, preview and capture derive the same key through the panel, and the
native-gated tuned compose differs from the default cube), and the narrower
Spektrafilm/recipe/localization tier 131/131.

Orchestrator re-run on merged `34e7a71`: the same narrow tier 125/125 plus the
six byte-identity cases run separately (125 + 6 accounts for the 131 figure
above), `~Camera` 275/275, the capture class 19/19 in 2 s (so the native-gated
compose ran rather than returning early), and the three builds 0/0.
`GreyCardByteIdentityTests` 6/6
with the six asserted hashes unchanged (D60 `f8f006eb…`/`35abebdf…`, X-T4
`3b50d575…`/`f229fdb2…`, Z6 `83960d97…`/`1fe739e2…`). Runtime-verified with the
real `spektrafilm_ffi.dll` from `libs/win-x64`: the tuned compose and the
routing-parity test ran against the native engine. Builds: core Debug win-x64,
Android Release arm64 APK and iOS Release ios-arm64 unsigned, all 0 warnings /
0 errors. Device-unverified: the panel's look and layout on a phone, and the
Android GL viewfinder picking up a replaced tuned cube. No full `-All` gate was
run; this is the milestone smoke.

## Spektrafilm rendering-engine MILESTONE gate record (full `-All`)

Milestone gate record, 2026-12-14, Spektrafilm rendering engine (S1–S7), Windows
CPU. The tip at gate start was `34e7a71` (`merge(camera): Spektrafilm tuning
controls (S7)`). While the gate was in its first minute a docs-only commit
`0627019` (track the workstream handoff and clarify the S7 gate filter) landed on
`master`; `git diff 34e7a71..0627019 -- . ':(exclude)docs'` is empty, so the tested
code tree and the current tip are identical outside `docs/`. The gate ran with
`Fujify/libs/win-x64/{greycard_ffi,fotufilm_ffi,spektrafilm_ffi}.dll`,
`greycard_ffi.dll` fingerprint `b99ad6dc…` verified against its sources, plus
`test_files/` and `fuji_samples/` provisioned locally; all of them stay
gitignored or uncommitted, and none was committed.

Gate command (exact, from the repo root):

```powershell
pwsh scripts/run-tests-batched.ps1 -All
```

Per class the batcher runs `dotnet test Fujify.Tests/Fujify.Tests.csproj -c
Release --no-build --filter FullyQualifiedName~Fujify.Tests.<Class>. --blame-hang
--blame-hang-timeout 120s --blame-hang-dump-type none --
xunit.parallelizeTestCollections=false`, three light classes at a time and the 34
heavy ones (every Slow/Study class plus `FeatureEnhancementsTests`,
`MetadataAndConversionTests`, `ObsidianGlassMobileUiTests` and
`PhotoEditorTests`) one at a time. No union filter is involved in this gate: every
filter is the single-class form above, so no figure below is a "camera group"
union of the S7 kind (the bare `FullyQualifiedName~Camera` filter is 275 tests;
the S7 record's 436 was a wider union).

Result, exit 0: 148 class runs (97 Fast, 21 Native, 8 Slow, 22 Study; 114 light at
3-way parallel, 34 serial), 1312 discovered cases, 1301 passed, 0 failed, 11
skipped. The whole invocation — integrity checks, build, all 148 runs — took
839 s (22:25:15 → 22:39:14 local); summed class wall time is 1441.2 s, the
longest single class being `GreyCardColorDiagnosticsTests` at 107.2 s. Per
category:

- Fast — 97 classes, 1162 cases: 1151 passed, 11 skipped, 0 failed.
- Native — 21 classes, 60 cases: 60 passed, 0 skipped, 0 failed. The real FFIs
  ran rather than returning early: `SpektrafilmComposeTests` 6/6,
  `SpektrafilmRoundTripTests` 4/4, `FotufilmRoundTripTests` 1/1,
  `GreyCardNativeContractTests` 8/8, all in seconds.
- Slow — 8 classes, 54 cases: 54 passed, 0 failed.
- Study — 22 classes, 36 cases: 36 passed, 0 failed. Every Study class executed,
  including `GreyCardSliderLatencyTests` (11.7 s) and
  `GreyCardRetouchLatencyTests` (34.0 s).

Failures: none, so no failure needed the `98d7f15` pre-existing check and nothing
was fixed, skipped or merged. The only skips are the 11 static
`[Fact(Skip = …)]` visual-inspection cases that were already skipped: 7
`ScreenshotVerificationTests`, 3 `WindowDecorationsTests`, 1
`RightSidebarScrollTests`. No class added a Skip in the sprint.

Where the per-class numbers come from: the batcher deletes a green class's log, so
for 28 classes — the 15 it ran first, plus 13 whose log lost the final summary
line to the log watcher — the counts above were re-read by re-running that class
alone with exactly the per-class invocation shown above (`AuditImprovementsTests`,
`BackNavigationTests`, `BackupAndTrashOptionTests`, `BaseLiftIdentityTests`,
`BrushSizeMathTests`, `CameraAspectRatioTests`, `CameraBurstBgraTests`,
`CameraBurstContractTests`, `CameraBurstGradingConverterTests`,
`CameraBurstGradingProcessorTests`, `CameraBurstUiTests`,
`CameraCaptureGalleryServiceTests`, `CameraCaptureStorageTests`,
`CameraDngLibraryInsertTests`, `CameraEngineSelectionTests`,
`CameraZoomPumpTests`, `LutImportPngTests`, `PhotoEditorZoomRegionTests`,
`SpektrafilmCaptureGradingTests`, `GreyCardCropDevelopTests`,
`GreyCardDetailCacheTests`, `GreyCardExportTests`, `GreyCardDetailSampleTests`,
`GreyCardLensFramingTests`, `GreyCardPostLutTimingTests`,
`GreyCardRetouchLatencyTests`, `GreyCardSceneSampleTests`,
`GreyCardSliderLatencyTests`; all 28 exited 0). The gate itself ran all 148
classes — the batch CSV has 148 data rows, every one `ExitCode=0` — so the re-runs
supply counts only, not the pass/fail verdict. The other 120 classes' counts are
the gate's own per-class logs.

Byte identity: `GreyCardByteIdentityTests` 6/6 (0 skipped) with the six asserted
hashes unchanged (D60 `f8f006eb…`/`35abebdf…`, X-T4 `3b50d575…`/`f229fdb2…`, Z6
`83960d97…`/`1fe739e2…`), confirmed independently by re-running the class with
`--filter FullyQualifiedName~Fujify.Tests.GreyCardByteIdentityTests. --logger
"console;verbosity=detailed"`, which lists all six `PreviewHashIsStable` cases
passing against the same expected constants. The class is not in the sprint diff,
so its hashes were never touched.

No test was weakened: `git diff 98d7f15..34e7a71 -- Fujify.Tests` touches only
`CameraRecipeRoundTripTests.cs`, `RecipeSchemaNoOpTests.cs`,
`SpektrafilmCaptureGradingTests.cs` and the new `SpektrafilmCatalogueTests.cs` /
`SpektrafilmTuningTests.cs` (798 insertions, 31 deletions). Every deletion is a
lambda argument list, a brace, a helper line or the `PreFreezeCatalogJson_…`
signature that was split into two tests (its `[Fact]` and body remain, with a new
`DefaultSpectrafilmDocument_…` case added beside it). No `[Fact]` or `[Theory]` is
deleted, no `Skip` is added, and no hash constant changes.

Builds on the merged tree, all 0 warnings / 0 errors: core Debug win-x64
`--no-self-contained` (15.4 s), Android Release `android-arm64` with
`AndroidPackageFormat=apk` (86.9 s, APK repacked), iOS Release `ios-arm64` with
`EnableCodeSigning=false` (2.3 s). No product code changed for this record; the
docs commit is the only change it makes.

Device-unverified: Android and iOS still and burst capture output on hardware,
capture latency on a phone, the tuning panel's look and layout on a device, the
Android GL viewfinder picking up a replaced tuned cube and a live preview update
on hardware. Device behaviour remains user-verified only.

## Camera preview banding gate record (final-quantisation dither)

Camera preview diagnostic + fix, 2026-12-15, Windows CPU and a CPU mirror of the
Android fragment shaders. Numbers are the green centre line of a 4096-step
display-sRGB BGRA grey gradient (8 rows / 8 columns) unless a different channel
or the unclipped interior is named. The recipe is the camera default
ClassicChrome with an isolated empty `OfficialLutService`, so the 33^3 fallback
composite is active. "Longest run" is the longest identical output-byte run.

Phase-1 numbers, before any change: the 8-bit source gradient is 256 distinct
levels, longest run 17. CPU Fujifier 33^3 is 241 distinct, longest 33. The 33^3
trilinear float output has 256 distinct float values for its 256 input levels,
but rounding its output (no display stage) is already 241/33: the collapse is
the final 8-bit round-to-nearest, not cube interpolation. The engine 65^3 with
the same look resampled from that cube is also 241 distinct / longest 33; the
65^3 identity is 256/1. Raising the cube resolution is not the fix (and was not
done). Display stages stay single-rounding on the CPU: Highlights=Shadows=40 is
214 distinct with the clipped-white 555-px plateau and an unclipped longest run
33 (same 33 before the tone); SoftLight=50 is longest 48 green, worst channel
64. The GL single pass is not worse than the CPU path: its existing fixed
hash12 pre+final triangular dither measured 255 distinct / longest 10
horizontal and 9 vertical, and the dither-free GL engine 65^3 is 241/33. The GL
local-tone path was the loss: its tone-cube pass had only the pre-LUT `tri` and
no final write, and the soft-light composite had no final write, so it measured
unclipped interior longest 25 (vs CPU 33). After the shared ordered threshold in
every 8-bit output pass the tone interior is 18 horizontal / 16 vertical (after
only a final dither it was 17/16) and the soft-light path is 17/10.

The fix is `CameraPreviewDither`: an 8x8 Bayer order (a permutation of 0..63,
threshold (index+0.5)/64) applied as `floor(v*255 + threshold)` only at the
preview's 8-bit output writes. It differs from plain round-to-nearest by at
most 1 LSB; an exactly-integer float level stays exact (Neutral 128, the
ClassicChrome pure white 255, and 78 of the 256 Neutral grey inputs are exact;
only white is exact in ClassicChrome). The CPU preview passes the flag
(`ApplyToPreviewBgra(..., dither: true)` from `PhotoCameraViewModel` and through
`CameraPreviewEngineRouter.TryApply`); the default remains undithered, so the
capture seam is unchanged and capture determinism holds. The plain seam SHA-256
is still `f5f7ad40…` horizontal and `7da2734e…` vertical; dithered is
`245a1a70…` / `26fd1827…`. The Android GLSL is emitted from the same C# helper
(`CameraPreviewDither.GlslHelpers`) into the main/engine pass, tone cube, tone
apply, tone display and soft-light composite; hash12 `tri`/`preTri` are gone
from the colour path (grain keeps hash12). GL uses gl_FragCoord.y from the
bottom and the CPU pairs it with top-down `height-1-y`, so the same threshold
index lands on the same visual pixel.

After numbers: CPU Fujifier 254 distinct / longest 18 horizontal and 255/18
vertical (plain 241/33 either way); CPU engine 65^3 same look 254/18 and 255/18
(plain 241/33); source stays 256/17. Tone after dither 254/18 and 255/17
(clipped whites remain clipped); soft-light after 251/17 horizontal and 252/10
vertical. No composite-cube math, engine compose, editor/GreyCard path or cube
resolution was changed; the GreyCard six hashes are unchanged.

Tests: new `CameraPreviewDitherTests` 12/12; dependent tier (new class plus
`CameraPreviewEngineRouterTests`, `CameraRenderParityTests`,
`FotufilmPreviewRendererTests`, `CameraModeFixTests`, `CameraAspectRatioTests`,
`PreviewLutAtlasPackerTests`, `SpektrafilmCaptureGradingTests`,
`PhotoEditorTests`) 169/169; bare `FullyQualifiedName~Camera` group 310/310;
`GreyCardByteIdentityTests` 6/6. Both native sets (Fujify/libs/win-x64 and
Fujify.Android/libs arm64-v8a + x86_64) and `test_files/` were copied into the
worktree from the main tree and are not committed. Builds, both 0 warnings / 0
errors: core Debug win-x64, Android Release android-arm64 APK (with the copied
`.so` set). No full `-All` gate was run; this is the camera smoke.

Files: `Fujify/Services/Camera/CameraPreviewDither.cs` (new),
`Fujify/Services/Camera/RealTimeFilmPreviewRenderer.cs`,
`Fujify/Services/Camera/Fotufilm/FotufilmPreviewRenderer.cs`,
`Fujify/ViewModels/PhotoCameraViewModel.cs`,
`Fujify.Android/AndroidCameraPreviewGlView.cs`,
`Fujify.Android/AndroidCameraPreviewGlView.Tone.cs`,
`Fujify.Tests/CameraPreviewDitherTests.cs` (new), this record.

Device-unverified: the Android GL path was CPU-mirrored, not run on a phone.
The phone look (banding gone on walls/skies, the ordered pattern, tone and
soft-light on hardware) is DEVICE-UNVERIFIED; capture output was only checked
through its unchanged CPU seam, not on device.

## Viewport default gate record (Auto on Windows x64)

Gate record, 2026-12-15, branch `feat/viewport-default-auto` from master
`ebbf9b5`; no Rust, C ABI, native binary, snapshot or fingerprint change.
`ViewportRendering` is now nullable: null means the user never chose a mode
and the platform default applies. It is omitted from settings.json while
null, so opening and saving unrelated preferences does not create a choice.
An explicit stored CPU, Auto or GPU always wins.

| Platform | Never chosen resolves to |
|---|---|
| Windows x64 | Auto |
| Windows ARM64, Windows x86 | CPU |
| macOS (x64 or ARM64) | CPU |
| Linux (x64 or ARM64) | CPU |
| Android, iOS | CPU |
| any other OS/architecture | CPU |

`EditorViewportHost: true` migrates to explicit Auto (and keeps
`EditorViewportHostTwoPass` as the internal two-pass carry-over);
`EditorViewportHost: false` or no legacy key is never chosen. A current
`ViewportRendering` key in the same file wins over the legacy booleans.
`FUJIFY_VIEWPORT_HOST` keeps strict precedence and parsing: `auto`, `gpu`,
`two-pass`, `cpu`, `off`, `0`, `false`; invalid values are ignored. `cpu`
is still an unconditional kill switch over any saved setting or platform
default.

The settings row shows `Auto (default)` on Windows x64 (and `CPU (default)`
where that is the platform default) until a choice is made. The new labels
and the updated description are in all 12 locale files. README documents
the default, forcing CPU through the setting or `FUJIFY_VIEWPORT_HOST=cpu`,
and the rollback: choose Auto or CPU in the row, unset the environment
variable, or restart to clear the session safety fallback. No settings
reset or migration step is needed.

The session safety net uses the fake ABI in
`GreyCardViewportHostTests.ThreeDifferentFailedImagesTripTheSessionSafetyNetToCpu`:
a create failure, device lost or readback timeout counts once per image;
the third different image trips CPU for the rest of the session (process
shared), logs once at the transition and the status strip carries the
reason (`CPU: GPU viewport disabled for this session after device lost,
readback timeout or create failure on 3 images`). Repeated failures on
one image do not advance it; the per-image `_failedReason` latch remains,
and non-qualifying render failures do not trip it. The tripped session is
also turned away at `EnsureViewportHost`/`TryCreate` and by warm/render
admission.

Tests: `Fujify` Debug win-x64 build 0 warnings / 0 errors; Release test
build 0 warnings / 0 errors. The six targeted classes ran together:
125/125 passed, 0 failed, 0 skipped. `GreyCardViewportHostNativeTests`
3/3 ran (not skipped): the software adapter reported CPU and the hardware
adapter printed `viewport: 256x192, mode TwoPass, readback 196608 B, plan
mode TwoPass`. `GreyCardByteIdentityTests` 6/6 with the six asserted
hashes unchanged (D60 `f8f006eb…` / `35abebdf…`, X-T4 `3b50d575…` /
`f229fdb2…`, Z6 `83960d97…` / `1fe739e2…`). `SettingsPersistenceTests`
cover never-chosen omission, explicit CPU round-trip, UI default label
and legacy migration; `GreyCardViewportHostTests` cover platform table,
env precedence and the session fallback. SMOKE
(`run-tests-batched.ps1 -Category Fast,Native`): 120 class runs, all exit
0, 474.1 s. No `-All` gate was run. `test_files/` and the git-ignored
native DLLs were copied into the worktree for the runs and are not
committed.

## Mobile GPU viewport and focal pinch (Android)

Gate record, 2026-12-20, integration branch `feature/mobile-gpu-and-pinch`
(merges `0de0695` for the GPU viewport and `6682141` for focal pinch), from
master `35fcc7f`. No Rust vendor change, no C ABI version change.

**Why mobile slider drags were slow.** The interactive slider path asks the
GPU viewport host first (`TryScheduleHostDragFrame`); with no host it falls
back to a CPU GreyCard develop per tick. `ViewportPlatformDefaults` resolved a
never-chosen preference to Auto only on Windows x64, so Android (and iOS)
never created the host. Android now resolves to Auto like Windows x64; iOS,
macOS, Linux and Windows ARM64 keep the CPU preview. An explicit
`ViewportRendering` setting and `FUJIFY_VIEWPORT_HOST` still win.

**Status and diagnostics.** The desktop EXIF strip and the mobile EXIF
capsule show `ViewportHostStatus`: `GPU: <adapter> · Vulkan · single-pass`
(or `two-pass`), or `CPU: <reason>` (no adapter, software adapter, plan
refusal, device failure, masks/retouch/geometry/compare/crop). On device that
line distinguishes a Vulkan frame from a CPU fallback without a debugger.
`FUJIFY_VIEWPORT_HOST=auto|gpu|two-pass|cpu` forces a mode; invalid values are
ignored.

**Adapter-driven source limit.** The mobile-only 26 MP / 80 MP source refusal
is gone from the host. A developed source past the adapter's
`max_texture_dimension_2d` is reduced by the smallest whole factor (box mean,
aspect kept, never upscaled) before it is charged and uploaded, and the view
is remapped by the exact factor (`zoom * factor`, `center / factor`). Only an
absent/software adapter or a 2D side below the viewport minimum (2048) is
refused. The native plan keeps its measured integrated-mobile 26 MP safety cap
(Adreno 730: 24 MP in 2.6 s against the 10 s frame deadline); the Android
interactive detail budget (192 MiB) keeps the full open under it.

**Mobile memory budget.** On Android the viewport budget reads
`/proc/meminfo` `MemAvailable` (GC memory info when unreadable) and claims
`ViewportMemoryBudget.MobileSharedPoolFraction` (50 %) of the shared CPU/GPU
pool instead of the desktop 87.5 %. Desktop numbers are unchanged; LRU
eviction and the one-retry allocation path are untouched.

**Android native build.** `pwsh scripts/build-greycard-ffi-android.ps1
-Targets arm64-v8a,x86_64` now asks Cargo for the resolved wgpu feature tree of
each Android target (`cargo tree -e features -i wgpu`) and fails before the
compile when `vulkan` is absent. wgpu 30's default features include Vulkan, so
this turns an implicit default into a checked contract. The produced .so
contains `libvulkan.so`, `vkCreateInstance` and `wgpu_hal::vulkan` strings
(arm64-v8a). With no Vulkan adapter the host falls back to the CPU preview and
says so in the status; nothing throws.

**Focal pinch-to-zoom.** The pure math is
`ViewportFrameMath.TryComputeFocalPinch` (`FocalPinchInput`/`FocalPinchResult`):
it anchors the image point under `ScaleOrigin`, clamps user zoom to 0.05..6
(one-way when the gesture starts outside, so the first event is identity),
normalizes the DPI, clamps the origin to the viewport, clamps the pan, snaps it
to whole device pixels with the pan rule and clamps again. In the view, the
pinch recognizer's capture is never released by `EndPan` or a tool end (only an
element capture the viewport itself holds is released); the first `Pinch`
latches the applied transform (never the fit flag), leaves fit once behind a
zoom-sync guard, and each event only sets the pump target. The tick applies the
matrix and notifies the ROI once; `PinchEnded` forces one final flush and one
exact-frame request through the existing one-in-flight/latest-wins ROI lane.
Lifting one finger re-arms pan on the remaining contact from its current point
and pan (no jump). A `ViewportGestureOwner` and touch/pen contact tracking keep
a second contact from starting, moving or ending a pan or tool drag, and a
tunnel press suppresses pinch recognition while a modal tool owns the gesture.
Known limitation: the view-model `ZoomLevel` clamps to 0.05..6 while a
high-DPI fit zoom can exceed 6; the matrix is authoritative during the gesture
and a later sync may step back to the clamped value.

**Gate.** Debug win-x64 build 0 warnings / 0 errors. The named classes ran
16/16 green with 0 skips (`ViewportFrameMathTests` 101,
`ViewportPinchSessionTests` 34, `ViewportGestureOwnerTests` 5,
`PhotoEditorTests` 65, `ViewportPresentationGateTests` 11,
`PhotoEditorViewportFrameTests` 20, `GreyCardViewportHostTests` 76,
`ViewportSourceLimitTests` 26, `ViewportMemoryBudgetTests` 29,
`ViewportMemoryBudgetContractTests` 12, `GreyCardByteIdentityTests` 6 with the
six hashes unchanged, plus `PhotoEditorViewportGreyCardTests`,
`PhotoEditorZoomRegionTests`, `MultilingualLocalizationTests`,
`StaticInstanceRatchetTests`, `SettingsPersistenceTests`). SMOKE
`-Category Fast,Native -RequireNative -Serial`: 183 class runs in 693 s; 174
were green and the 9 red ones were only missing
`fotufilm_ffi.dll`/`spektrafilm_ffi.dll`. After
`scripts/build-fotufilm-ffi-windows.ps1` and
`scripts/build-spektrafilm-ffi-windows.ps1` those 9 ran green (45.3 s, 0 skips,
strict native mode satisfied). `libgreycard_ffi.so` built for arm64-v8a and
x86_64, and the Android APK built (0 warnings / 0 errors, 81.9 MB) with
`lib/{arm64-v8a,x86_64}/libgreycard_ffi.so` inside.

**Device checklist (not run: no Android device/emulator here).** Install the
APK, open a RAW, confirm the capsule shows `GPU: … · Vulkan`, drag
Exposure/Contrast/Halation for live smoothness, pinch in/out around a detail
(the point under the fingers stays fixed), lift one finger and pan immediately
(no jump), and confirm a crisp settle after the gesture. A device without a
Vulkan adapter must show `CPU: …` and keep the editor usable.

## Apple GPU viewport (macOS and iOS)

Recorded 2026-12-21. This section describes the Apple GPU viewport once the
macOS host, iOS host and trackpad-adapter work is integrated on
`feature/apple-gpu-host`; on this branch alone some of the described pieces live
on separate stage branches. Nothing Apple was executed
in this environment (no Mac, iPhone or simulator, and GitHub Actions cannot run
locally): every runtime line below is UNVERIFIED until the first CI run and the
device checklist pass. Only the workflow YAML parse was run here.

### Native library: build, CI artifacts, placement

The head builds target `net11.0` (macOS `Fujify`) and `net11.0-ios`
(`Fujify.iOS`), matching the project files.

Cargo slices (all built on the macOS runners; nothing is committed):

| Slice | Cargo target | CI artifact |
|---|---|---|
| macOS arm64 | `aarch64-apple-darwin` | `greycard-ffi-osx-arm64` |
| macOS x64 | `x86_64-apple-darwin` | `greycard-ffi-osx-x64` |
| macOS universal | `lipo` of the two | `greycard-ffi-osx-universal` |
| iOS device | `aarch64-apple-ios` | `greycard-ffi-ios-arm64` |
| iOS simulator | `aarch64-apple-ios-sim` + `x86_64-apple-ios`, lipo'd | `greycard-ffi-iossim-universal` |

Build one slice locally (install the Rust target first with
`rustup target add <triple>`):

```bash
python3 scripts/ci/build-greycard-target.py \
  --target aarch64-apple-darwin --rid osx-arm64 --family apple --stage stage
```

`--family apple` runs a wgpu backend preflight before cargo: it resolves the
target's feature tree (`cargo tree -e features -i wgpu`) and fails when `metal`
is absent, so an Apple build cannot silently compile without its GPU backend.
The script stages `libgreycard_ffi.dylib`/`.a` under `stage/<rid>/`; it never
copies into the app.

CI: the `apple` job of `greycard-ffi-platforms.yml` produces all five artifacts
above (14-day retention); the `greycard-apple` job of `multiplatform.yml`
produces the macOS arm64/x64, iOS device and iOS simulator archives (7-day
retention).

`scripts/fetch-greycard-ci-artifacts.ps1` downloads the latest successful run
and places the macOS dylibs in `Fujify/libs/osx-<arch>/` (and
`osx-universal/`) and the iOS archives in `Fujify.iOS/Frameworks/` as
`libgreycard_ffi.a` (device) and `libgreycard_ffi_sim.a` (simulator). Every
placed file is verified with `scripts/ci/verify-greycard-library.py`, and the
script fails if anything it wrote is not git-ignored.

Workflow YAML check (there is no actionlint here): the `version` job of
`multiplatform.yml` parses every workflow with python3 when PyYAML is present.
Locally (`python3` on Unix):

```bash
python -c "import yaml,glob; [yaml.safe_load(open(f, encoding='utf-8')) for f in glob.glob('.github/workflows/*.yml')]"
```

Both workflow files parse (PyYAML 6.0.4, Python 3.14.8).

### Status capsule

With Auto as the macOS/iOS default (a saved preference or
`FUJIFY_VIEWPORT_HOST` still wins), the desktop EXIF strip and the mobile EXIF
capsule show `GPU: <adapter> · Metal · single-pass` (or `two-pass`) while the
Metal viewport is active, and `CPU: <reason>` otherwise: no adapter, software
adapter, plan refusal, device failure, or
masks/retouch/geometry/compare/crop.

### Memory source

| Platform | Available-memory source | Viewport share |
|---|---|---|
| macOS | host VM statistics: `host_statistics64`/`HOST_VM_INFO64`, free + inactive pages x page size (source `host-statistics`) | 87.5 % of the pool (`GpuAvailableFraction`) |
| iOS | `os_proc_available_memory()`: the process's headroom before jetsam (source `os-proc-available`) | 50 % of the shared pool (`MobileSharedPoolFraction`) |

When the native figure is unavailable (a failed call, an app extension, a
non-Apple host) both keep the `GC.GetGCMemoryInfo` fallback (source `system`).
The host logs `viewport memory budget <N> MiB from <source> (...)`.

Adapter-driven source reduction: a source past the adapter's
`max_texture_dimension_2d` is reduced by the smallest whole factor (box mean,
aspect kept, never upscaled) and the view is remapped by that factor. Only an
absent/software adapter or a 2D side below 2048 is refused.

### Pinch and trackpad

- macOS trackpad pinch arrives as `PointerTouchPadGestureMagnifyStarted` ->
  `PointerTouchPadGestureMagnify` (an incremental `NSEvent.magnification`) ->
  `PointerTouchPadGestureMagnifyEnded` on a mouse pointer.
  `ViewportTouchPadPinch` folds the deltas into a cumulative scale and the
  view feeds the same `ViewportPinchSession` as touch pinch; the wheel handler
  is suppressed while the gesture is in flight.
- iOS touch pinch keeps the existing `PinchGestureRecognizer` ->
  `Viewport_Pinch` path.
- Two-finger scroll stays `PointerWheelChanged`: over the viewport it zooms
  (Cmd/Ctrl or Alt pans), over the panels it scrolls them.

### The first Apple CI run must prove

What the workflows can observe without a UI:

1. The `apple` job builds every slice with Metal resolved (the preflight passes
   for each Apple target).
2. The `heads` job's macOS native self-test is green
   (`FUJIFY_SELFTEST abi=10 fingerprint=<FINGERPRINT.txt> engine=GreyCard`).
3. The unsigned iOS device and simulator heads build.
4. The simulator app installs and launches (the `simctl` self-test step).

The simulator step runs the native self-test with no RAW open and no UI, so it
does not exercise the viewport: neither the memory-source log nor the capsule
line can appear there. The iOS simulator has been the long-unverified step:
past runs built and installed the app, but it exited about 13 s after launch
with no managed stdout (see the platform matrix above). The first run must
either clear that or record the new failure.

### Manual device checklist (UNVERIFIED)

- macOS: open a RAW, confirm the capsule shows Metal and the host log line
  `viewport memory budget ... from host-statistics`, drag the
  Exposure/Contrast sliders, trackpad-pinch on a detail, and two-finger scroll
  in a panel (the panel scrolls, the image does not zoom).
- iOS: install on a device, confirm the capsule shows Metal and the host log
  line `... from os-proc-available`, drag sliders, pinch around a detail, lift
  one finger and pan without a jump, and open a 60 MP RAW without a memory
  kill.

### Unverified on Apple hardware

None of these has run in this environment (no Mac, iPhone or iPad). Each needs
real hardware; the check is what proves it.

| Needs | Check that proves it |
|---|---|
| Metal adapter up on macOS | Open a RAW in the editor: the capsule reads `GPU: <adapter> · Metal · single-pass` (or `two-pass`) and the host log has `viewport memory budget <N> MiB from host-statistics`. The CI `--family apple` preflight only proves Metal is compiled in. |
| Metal adapter up on iOS | On a device, open a RAW: the capsule shows Metal and the budget line says `from os-proc-available`. |
| `os_proc_available_memory()` returns a sane value on device | The host log `viewport memory budget <N> MiB from os-proc-available`: N > 0 and no larger than the device's installed RAM (it is jetsam headroom, not total RAM). `from system` means the process figure was unavailable (`os_proc_available_memory` returned 0, e.g. in an app extension, or the call failed); the `[IosMemory] os_proc_available_memory failed: ...` log appears only when the call threw. The iOS native self-test does not call this code. |
| Real trackpad magnify delivery | Mac with a trackpad, two-finger pinch over the image: focal zoom around the cursor, one crisp settle on lift, no double zoom (manual checklist item 1 below). |
| Pinch plus two-finger scroll does not double-zoom | Interleave a pinch and a scroll: the wheel handler is suppressed from magnify Started to Ended, so the image zooms once (manual checklist item 2 below). |
| A 60 MP RAW opens on iOS without a memory kill | Open the 60 MP RAW on the device: no jetsam kill in the device log, the budget line appears, and the FFI's integrated-mobile source cap applies before upload. |

## Apple gestures (macOS trackpad, iOS touch)

Avalonia reports the two-finger gesture differently per platform, so the
editor has two pinch sources feeding one focal session:

- **macOS trackpad pinch** arrives as `PointerTouchPadGestureMagnifyStarted` ->
  `PointerTouchPadGestureMagnify` (`PointerDeltaEventArgs`, `Delta.X ==
  Delta.Y == NSEvent.magnification`, an INCREMENTAL delta) ->
  `PointerTouchPadGestureMagnifyEnded`, on a mouse pointer. It is neither
  `Pinch` (that recognizer requires touch/pen contacts) nor Ctrl+wheel.
  `ViewportTouchPadPinch` folds the deltas into the cumulative scale
  `ViewportPinchSession` expects (product of `1 + delta`, clamped, sub-threshold
  jitter carried until it adds up) and the view feeds the same focal apply/end
  path. It begins only on the `Started` event: a phase-None delta stream is
  ignored, because Avalonia raises `MagnifyEnded` only for a gesture it saw
  start. The wheel handler is suppressed from `Started` to `MagnifyEnded` (even
  when the adapter aborts early), so interleaved scroll cannot zoom twice. The
  adapter refuses to begin during a touch pinch or a modal tool drag, and ends
  if a tool becomes active mid-gesture.
- **macOS two-finger scroll** stays `PointerWheelChanged`: over the viewport it
  zooms (Cmd/Ctrl or Alt pans), over panels it scrolls them.
- **iOS touch pinch** keeps the existing `PinchGestureRecognizer` ->
  `Viewport_Pinch` path (touch/pen contacts, cumulative `Scale`). Remaining
  UIKit behavior is documented, not worked around: system edge gestures
  (back/home/app switcher) are OS-owned; three-finger undo is the OS/text-input
  undo gesture and is not handled by Fujify; palm rejection is the OS's.

Manual checklist (not run in this environment; real trackpad hardware is
UNVERIFIED):

1. macOS, open a photo: two-finger pinch in/out over the image zooms around the
   cursor with one crisp settle on lift and no double zoom. This is the check
   that proves the magnify path end to end.
2. Pinch and scroll at the same time: the view must not zoom twice.
3. Two-finger scroll over the image still zooms; over the inspector and
   filmstrip it scrolls those panels.
4. Cmd/Ctrl+scroll and Alt+scroll over the image still pan.
5. Start a mask/spot/crop/brush drag, then pinch: the tool keeps the gesture and
   the viewport does not move.
6. Start a pinch over a panel and move over the image: nothing zooms.
7. iOS device: pinch on the image zooms focally and settles; system edge swipes
   still navigate the OS, not the viewport.
8. Close or switch photo mid-pinch: no stuck zoom or pan.
