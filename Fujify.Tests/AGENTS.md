# AGENTS.md — Fujify.Tests/ (xUnit suite)

Extends root. xUnit on net10.0; references `Fujify` as `Library` with `InternalsVisibleTo("Fujify.Tests")`. Native libs are copied from `Fujify/libs/**` to the output, so native-dependent tests run on win-x64.

## Run
- Default loop: `pwsh scripts/run-tests-batched.ps1` — Fast+Native, one test class per test-host process. Add `-NoBuild` after a build, `-Class Name1,Name2` for a targeted class run, `-Serial` to get true per-class timings.
- Pre-merge: `pwsh scripts/run-tests-batched.ps1 -Category Fast,Native,Slow`.
- Full gate: `pwsh scripts/run-tests-batched.ps1 -All`.
- Study is opt-in: `pwsh scripts/run-tests-batched.ps1 -Category Study -NoBuild`. These are timing/research measurements, not gates; CI runs `dotnet test Fujify.Tests/Fujify.Tests.csproj -c Release --filter "Category!=Study" --blame-hang --blame-hang-timeout 2m` and has no local `test_files/`, so most real-RAW tests return early there.
- Do not run the whole suite in one `dotnet test` process when local `test_files/`/`fuji_samples/` exist: Avalonia/static state leaks between classes (observed: `PhotoEditorInitialPreviewTests` timeouts and a hung `LicensingAndTierGatingTests`). The per-class runner is the reliable shape.
- Always use `--blame-hang`; the runner passes it, and a targeted `dotnet test` needs `--blame-hang --blame-hang-timeout 2m`.

## Conventions & caveats
- Tests are headless: no real `Dispatcher.UIThread` message loop. Avoid code that blocks on UI dispatch under test (see `PhotoCameraViewModel` guards). 11 visual-inspection tests are `[Fact(Skip=…)]` (WindowDecorations/ScreenshotVerification/RightSidebarScroll) — they need a platform runner / manual artifacts; do not unskip in CI.
- `SettingsService` has a custom-path ctor for isolated persistence tests. Use it; never write to the real `{AppData}/Fujifier`.
- Add tests beside the relevant area (`PhotoEditorTests`, `MetadataAndConversionTests`, `CameraModeFixTests`, `SettingsPersistenceTests`, …). Match existing naming `Feature_ShouldExpectation`.
- No `.runsettings`/`xunit.runner.json`; configuration is via the CLI args above.

## Boundaries
- `TestResults/`, `bin/`, `obj/` are generated (blame collector writes `TestResults/`) — never commit.
- Do not modify `Fujify/libs` binaries from tests. Clean up any temp files a test creates.
