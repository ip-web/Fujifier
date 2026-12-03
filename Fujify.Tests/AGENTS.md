# AGENTS.md — Fujify.Tests/ (xUnit suite)

Extends root. xUnit on net10.0; references `Fujify` as `Library` with `InternalsVisibleTo("Fujify.Tests")`. Native libs are copied from `Fujify/libs/**` to the output, so native-dependent tests run on win-x64.

## Run
- Canonical (CI): `dotnet test Fujify.Tests/Fujify.Tests.csproj -c Release --blame-hang --blame-hang-timeout 2m`.
- Full sequential (handoff): `dotnet test Fujify.Tests/Fujify.Tests.csproj --filter "FullyQualifiedName!~Concurrent_NativeConversions_ShouldNotCrash" --blame-hang-timeout 90s --blame-hang-dump-type none -- xunit.parallelizeTestCollections=false`.
- Targeted example: `--filter "FullyQualifiedName~CameraModeFixTests|FullyQualifiedName~ObsidianGlassMobileUiTests"`.
- Always use `--blame-hang` (late tests + `SingleInstanceIpcTests` can exceed 45s). Disable collection parallelism for headless UI stability.

## Conventions & caveats
- Tests are headless: no real `Dispatcher.UIThread` message loop. Avoid code that blocks on UI dispatch under test (see `PhotoCameraViewModel` guards). 11 visual-inspection tests are `[Fact(Skip=…)]` (WindowDecorations/ScreenshotVerification/RightSidebarScroll) — they need a platform runner / manual artifacts; do not unskip in CI.
- `SettingsService` has a custom-path ctor for isolated persistence tests. Use it; never write to the real `{AppData}/Fujifier`.
- Add tests beside the relevant area (`PhotoEditorTests`, `MetadataAndConversionTests`, `CameraModeFixTests`, `SettingsPersistenceTests`, …). Match existing naming `Feature_ShouldExpectation`.
- No `.runsettings`/`xunit.runner.json`; configuration is via the CLI args above.

## Boundaries
- `TestResults/`, `bin/`, `obj/` are generated (blame collector writes `TestResults/`) — never commit.
- Do not modify `Fujify/libs` binaries from tests. Clean up any temp files a test creates.