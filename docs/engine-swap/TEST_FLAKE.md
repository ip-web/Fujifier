# Test-host abort findings

Status: open. The full sequential suite intermittently aborts the test host at
different tests. The suite passes cleanly on retry, and every suspect test
passes alone.

## Symptoms

- `dotnet test ... -- xunit.parallelizeTestCollections=false` occasionally ends
  with `Test Run Aborted` / `The host process exited unexpectedly`.
- Aborts observed at different tests:
  - `LocalContrastAndDefringeTests.RenderEngine_DetailOps_RenderFiniteAndCacheMatchesUncached`
  - `SingleInstanceIpcTests.SingleInstanceService_ConcurrentPayloads_DeliversAllFilesWithoutLoss`
  - `CameraModeFixTests.RealTimeFilmPreviewRenderer_BuildsLogAndNativeLutGpuPayloads`
- Each of those tests passes when run alone.
- The same build has completed 506/11/0 and 512/11/0 on other full runs.

## Evidence gathered

- Blame-hang dumps from earlier aborts are very large: one 227 MB, two at
  14 GB and 18 GB. That points to a test host under extreme memory/virtual
  address pressure (or a dump taken of such a process), not a normal managed
  assertion failure.
- The Windows Application log had no matching Application Error / .NET Runtime
  crash entry for the test runs inspected. It does contain older kernel
  watchdog/BlueScreen records for the machine, so a driver/OS-level fault
  cannot be excluded.
- No test calls `Environment.Exit` or `Environment.FailFast`, and no test
  constructs `App`/`Program` (the app's `Environment.Exit` paths are not
  reached by the suite).
- xUnit is 2.9.3 with `xunit.runner.visualstudio` 3.1.4. The sequential option
  is accepted by the runner. The contract tests also use a collection with
  `DisableParallelization = true`.

## Shared state reviewed

- `SingleInstanceService` keeps static dictionaries for mutexes, server
  cancellation sources, payload callbacks and debounce timers. `Release`
  cancels and disposes the per-channel state; the IPC test releases its channel.
  No large image buffers are retained there.
- Static platform callbacks exist (`DialogService`, `MainViewModel`,
  `IMobileCameraService`, `LicenseService`, ads). They are small delegates;
  none was found retaining decoded frames or bitmaps across tests.
- Render caches (`RawPhotoRenderEngine` stage caches, `GpuPhotoRenderPipeline`
  static effect, `OfficialLutService` caches, `ExportColorProfiles` ICC cache)
  are per-instance or small. No static full-image cache was found.
- Many tests start fire-and-forget work: render scheduling, LUT prewarm,
  named-pipe listeners, catalog debounce. Sequential test collections do not
  wait for that work, so it can outlive its test and collide with a later test
  or native library.

## Most likely causes, ranked

1. **Test-host memory/native pressure.** Full-suite tests include full-resolution
   RAW decode/export paths and Skia/native allocations. The 14–18 GB dumps
   indicate the host can reach an extreme footprint; if the OS or dump
   collection kills it, the "current test" is only where the process died.
2. **Fire-and-forget work outliving tests.** Render/listener/prewarm tasks from
   one test can still run in the next test. With native Skia/dnglab calls this
   can produce a process-level fault that xUnit reports against an unrelated
   test.
3. **Machine/driver instability.** The machine has kernel watchdog/BlueScreen
   history. A GPU/driver fault during Skia/native work would also present as an
   arbitrary test-host abort.

## Why no fix is applied

There is no deterministic reproduction, and the safe fixes are structural:
sharding the suite into separate processes, cancelling/joining all background
work per test, or reducing full-resolution exports in tests. Those are larger
than a small safe change and would alter test behavior, so they are recorded
rather than applied here.

## Recommended mitigations

- Run the suite in shards (per namespace or per test class) in CI, so one
  process never carries the whole suite's peak.
- Keep `--blame-hang-dump-type none` for routine runs; multi-GB dumps add
  pressure and are not useful for a non-deterministic abort.
- Prefer reduced-resolution RAW fixtures for tests that do not need full
  resolution, to lower the transient native peak.
- Add a shared test fixture that drains/cancels known background work before a
  test class completes.
- Treat a single clean full run as necessary but not sufficient until the
  sharding/fixture work lands; run twice or shard in CI.

## Follow-up attempt

- Added a test-only `xunit.runner.json` forcing `parallelizeAssembly: false`,
  `parallelizeTestCollections: false` and `maxParallelThreads: 1`, and copied
  it to the output. Two full runs still did not stabilize: one aborted at
  `MetadataAndConversionTests.DngLabNative_ConvertFile_ShouldSucceedForMinolta5D`;
  the other completed at 513 passed / 1 failed / 11 skipped, the failure being
  the unrelated network-backed
  `LicensingAndTierGatingTests.LicenseService_FetchRegisteredDevicesAsync_OnlineApi_ParsesDevices`.
- The config was reverted because it did not address the abort. The remaining
  suspects are host-level memory/native pressure and fire-and-forget work, as
  above.
## S5.5 measurement, fixes and batch runs

### Method

- `Fujify.Tests/MemoryProbe.cs` samples managed heap and LOH every 100 ms and
  writes peaks on process exit when `FUJIFY_TEST_MEMORY_LOG` is set. It is
  inert otherwise.
- `scripts/run-tests-batched.ps1` runs one test class per test-host process and
  records the probe peaks plus the OS working set in
  `TestResults/batch-memory-*.csv`.
- Peak working set was also read from the OS; managed/LOH figures below come
  from the probe.

### Top offenders before fixes

| Class | Managed peak | LOH peak | Working set |
|---|---:|---:|---:|
| PhotoEditorTests (single full-LUT export) | 2.23 GB | ~2.0 GB | 3.36 GB |
| ExportPipelineTests | 2.02 GB | 2.01 GB | 3.07 GB |
| FeatureEnhancementsTests | 2.77 GB | 2.17 GB | 3.99 GB |
| RenderEngineContractTests | 2.59 GB | 1.99 GB | 3.47 GB |
| MetadataAndConversionTests | 0.51 GB | 0.30 GB | 4.07 GB |
| ObsidianGlassMobileUiTests | 1.06 GB | 0.93 GB | 2.00 GB |

The single worst test was
`PhotoEditorTests.RealRawFiles_DecodeApplyFLog2LutAndExportJpeg`: its 42 MP Sony
full-resolution export alone reached 3.36 GB working set.

### Fixes applied (test-only)

- The three heavy export tests now use the 6 MP `Canon-EOS-D60.CRW` instead of
  the 42 MP Sony ARW / 26 MP X-T4. The same `ExportImageAsync` path and
  assertions are exercised.
- `GcAfterClassFixture` forces a full blocking collection after the heaviest
  classes (PhotoEditor, FeatureEnhancements, Metadata, ExportPipeline,
  BackNavigation, ObsidianGlass, RenderEngineContract, CaptureOne).
- The batch runner and memory probe are the documented way to run the suite in
  class-sized processes.

### After fixes

| Class | Managed peak | LOH peak | Working set |
|---|---:|---:|---:|
| PhotoEditorTests | 1.94 GB | 1.58 GB | 3.33 GB |
| ExportPipelineTests | 0.53 GB | 0.53 GB | 0.90 GB |
| FeatureEnhancementsTests | 2.03 GB | 1.83 GB | 3.43 GB |
| RenderEngineContractTests | 1.43 GB | 0.52 GB | 2.50 GB |
| MetadataAndConversionTests | 0.45 GB | 0.32 GB | 4.32 GB |
| ObsidianGlassMobileUiTests | ~1.05 GB | ~1.0 GB | 1.95 GB |

The isolated full-LUT export dropped from 3.36 GB to ~1.31 GB working set.

### Five class-sized batch runs

Each run is the full suite split into one process per class:

```powershell
pwsh scripts/run-tests-batched.ps1 -NoBuild -Configuration Release
```

| Run | Result |
|---|---|
| 1 | exit 0, no aborted/failed class |
| 2 | exit 0, no aborted/failed class |
| 3 | exit 0, no aborted/failed class |
| 4 | exit 0, no aborted/failed class |
| 5 | exit 0, no aborted/failed class |

### Finding on the full-suite process

A single whole-suite test host still grew to ~19 GB and hung during this
measurement, despite the GC fixture. Per-class peaks are now at most ~4.3 GB,
so the growth is cumulative mixed/native retention across classes, not one
remaining fixture: Skia/dnglab native allocations and undisposed view-model
native resources are not returned promptly, and LOH from earlier classes stays
resident. No static full-image cache was found in product code.

This is a test-host/harness finding, not a product rendering leak. The batch
runner is the supported mitigation: it keeps every class under a fresh
process and removed the aborts across five complete passes.
