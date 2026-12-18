# AGENTS.md — Fujify.Tests/ (xUnit suite)

Extends root. xUnit on net11.0; references `Fujify` as `Library` with `InternalsVisibleTo("Fujify.Tests")`. Native libs are copied from `Fujify/libs/**` to the output, so native-dependent tests run on win-x64.

## Run
- Default loop: `pwsh scripts/run-tests-batched.ps1` — Fast+Native, one test class per test-host process. Add `-NoBuild` after a build, `-Class Name1,Name2` for a targeted class run, `-Serial` to get true per-class timings.
- Pre-merge: `pwsh scripts/run-tests-batched.ps1 -Category Fast,Native,Slow`.
- Full gate: `pwsh scripts/run-tests-batched.ps1 -All`.
- Strict native mode: `pwsh scripts/run-tests-batched.ps1 -RequireNative` (or `FUJIFY_REQUIRE_NATIVE=1`). A missing native library/engine then fails its test instead of skipping; fixture/platform/GPU skips stay skips. The Windows CI test job builds the native libraries and sets it.
- Skip ledger: each class process writes its skipped checks to `FUJIFY_SKIP_LEDGER`, and the runner aggregates and prints totals at the end (plus a `SkipCount` CSV column). A fully skipped run still shows what did not run.
- Study is opt-in: `pwsh scripts/run-tests-batched.ps1 -Category Study -NoBuild`. These are timing/research measurements, not gates; CI runs `pwsh scripts/run-tests-batched.ps1 -Category Fast,Native,Slow` (one class per process, strict native mode). `test_files/` is gitignored but three CC0 RAW samples are committed (see `test_files/README.md`), so tests using Canon-EOS-D60.CRW, Fujifilm-X-T4.RAF and Nikon-Z6.NEF run in CI; tests needing the other samples return early there.
- Do not run the whole suite in one `dotnet test` process when local `test_files/`/`fuji_samples/` exist: Avalonia/static state leaks between classes (observed: `PhotoEditorInitialPreviewTests` timeouts and a hung `LicensingAndTierGatingTests`). The per-class runner is the reliable shape.
- Always use `--blame-hang`; the runner passes it, and a targeted `dotnet test` needs `--blame-hang --blame-hang-timeout 2m`.

## Conventions & caveats
- Tests are headless: no real `Dispatcher.UIThread` message loop. Avoid code that blocks on UI dispatch under test (see `PhotoCameraViewModel` guards). 11 visual-inspection tests are `[Fact(Skip=…)]` (WindowDecorations/ScreenshotVerification/RightSidebarScroll) — they need a platform runner / manual artifacts; do not unskip in CI.
- Optional dependencies must go through `TestRequirements` (`Native`, `Fixture`, `RepoRoot`, `DirectoryExists`, `Platform`, `Gpu`) instead of a silent `return;`. Each call records a reason in the process ledger and writes `SKIP: …` when the class has an `ITestOutputHelper`. xUnit 2 has no dynamic skip, so this is the only way to tell "passed" from "never ran"; real `[Fact(Skip=…)]` stays reserved for manual visual tests.
- `SettingsService` has a custom-path ctor for isolated persistence tests. Use it; never write to the real `{AppData}/Fujifier`.
- Add tests beside the relevant area (`PhotoEditorTests`, `MetadataAndConversionTests`, `CameraModeFixTests`, `SettingsPersistenceTests`, …). Match existing naming `Feature_ShouldExpectation`.
- Static `.Instance` singletons are ratcheted: `StaticInstanceRatchetTests` counts `Type.Instance` references in the production sources against `Baselines/static-instance-baseline.json`. Do not add new `.Instance` usages - pass dependencies explicitly. When you remove references, regenerate the baseline with `FUJIFY_UPDATE_BASELINE=1 pwsh scripts/run-tests-batched.ps1 -Class StaticInstanceRatchetTests`; the test fails on growth and names the type, counts and files.
- No `.runsettings`/`xunit.runner.json`; configuration is via the CLI args above.

## Boundaries
- `TestResults/`, `bin/`, `obj/` are generated (blame collector writes `TestResults/`) — never commit.
- Do not modify `Fujify/libs` binaries from tests. Clean up any temp files a test creates.
