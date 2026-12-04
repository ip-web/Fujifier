# Test loops: fast, pre-merge and full gate

The suite runs one test class per test-host process
(`scripts/run-tests-batched.ps1`). That keeps one class's native/managed peak
from accumulating into the next and makes abort attribution obvious (see
`TEST_FLAKE.md`).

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
| Fast (32) | `AuditImprovementsTests`, `BackNavigationTests`, `BackupAndTrashOptionTests`, `CameraModeFixTests`, `CaptureOneIntegrationTests`, `ContextMenuAndCommandLineTests`, `DefaultEngineByteIdentityTests`, `ExportPipelineTests`, `FeatureEnhancementsTests`, `FileIntegrityTests`, `GreyCardEditMapperTests`, `LicensingAndTierGatingTests`, `LightroomPresetServiceTests`, `LocExtensionLiveBindingTests`, `LocalContrastAndDefringeTests`, `MacOsDngLabPathResolutionTests`, `MacQuickActionTests`, `MetadataAndConversionTests`, `MultilingualLocalizationTests`, `ObsidianGlassMobileUiTests`, `PhotoEditorTests`, `RenderEngineContractTests`, `RenderEngineControlSupportTests`, `RightSidebarScrollTests`, `ScopeRendererTests`, `ScreenshotVerificationTests`, `SettingsPersistenceTests`, `SingleInstanceIpcTests`, `SubfolderAndLightroomOptionsTests`, `ThumbnailExtractionTests`, `UpdateServiceTests`, `WindowDecorationsTests` |
| Native (5) | `GreyCardFujifilmTests`, `GreyCardLensSnapshotTests`, `GreyCardPreparedCacheTests`, `GreyCardScopesTests`, `GreyCardViewportTests` |
| Slow (11) | `GreyCardColorDiagnosticsTests`, `GreyCardCropDevelopTests`, `GreyCardLensTests`, `GreyCardDetailCacheTests`, `GreyCardExportMetadataTests`, `GreyCardExportParityTests`, `GreyCardExportTests`, `GreyCardNativeContractTests`, `GreyCardParityDiagnosticsTests`, `GreyCardParityTests`, `GreyCardS15PreviewTests` |
| Study (22) | `GreyCardColorFitTests`, `GreyCardCropTimingTests`, `GreyCardDatasetAuditTests`, `GreyCardDetailCacheTimingTests`, `GreyCardDetailSampleTests`, `GreyCardDetailTimingTests`, `GreyCardDynamicRangeStudyTests`, `GreyCardExportTimingTests`, `GreyCardFujifilmFilterStudyTests`, `GreyCardFujifilmStageTimingTests`, `GreyCardLensFramingTests`, `GreyCardLensStudyTests`, `GreyCardGeometrySampleTests`, `GreyCardGeometryTimingTests`, `GreyCardGroundTruthCorpusTests`, `GreyCardGroundTruthTests`, `GreyCardMemoryReportTests`, `GreyCardPostLutSampleTests`, `GreyCardPostLutTimingTests`, `GreyCardSceneSampleTests`, `GreyCardSceneTimingTests`, `GreyCardShoulderStudyTests` |

Coverage check, 2026-12-04, after S-L4 and the viewport: 581 Fast + 73 Slow +
45 Study + 13 Native = 712 tests, no overlap. S-L3 added four Native cases (the
snapshot contract) and one Study case (the load measurement); S-L4 adds one
Fast mapper case, seven Slow lens cases and four Study framing cases; the
viewport adds two Native cases.

The V1 viewport adds `GreyCardViewportTests` to Native: a capability and
fallback check (ABI 6, live/frozen masks), and 1:1 render parity against
the CPU finish on X-T4 + the local official PROVIA LUT for Color Chrome
1.0, FX Blue 1.0, both at 0.5 and an edited case, each within one 8-bit
code. The render test skips with a printed message without a usable
adapter or the local-only LUT; it never fails for want of a GPU. The
rebased Fast+Native loop measured 101.6 s across 37 class runs (the
viewport class 15.3 s on the RTX 4080).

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
| Full gate (`-All`) | 58 (before S32) | 493.1 s | 451.9 s | -8% |
| Full gate (`-All`, after S32) | 63 | — | 459.8 s | — |
| Full gate (`-All`, after S33) | 65 | — | 588.7 s | — |

The fast loop is dominated by the five serial heavy `Fast` classes (~37 s);
the other 30 classes finish in about 50 s at three-way parallelism instead of
about 80 s serially.

The full gate passed once at 451.9 s / 0 failures (2026-12-04) before S32,
once at 459.8 s / 0 failures across 63 classes after S32, and once at
588.7 s / 0 failures across 65 classes after S33. The second ceremonial
pass is still required before a release merge.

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
cd ../render_gpu_ffi && cargo test --no-run
```

Measured `cargo test --no-run` on 2026-12-04, Windows x64, rustc 1.99.1:

| Crate | Before (unoptimized, warm deps) | After (first build with the profile) |
|---|---:|---:|
| `native/greycard_ffi` | 14.1 s | 1 m 50 s |
| `native/dnglab_ffi` | 20.1 s | 51.9 s |
| `native/render_gpu_ffi` | 26.6 s | 31.3 s |

The "after" column is the one-time rebuild of the dependency graph at
`opt-level = 1`; later test builds are incremental. The profile changes only
dev/test builds: `cargo build --release` still uses `opt-level = 3`, thin LTO
and one codegen unit for packaging and measurements.