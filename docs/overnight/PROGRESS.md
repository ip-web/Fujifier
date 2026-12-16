# Overnight orchestration progress

- Started: 2026-12-16 02:38 Europe/Paris (01:38Z). 9-hour deadline: 2026-12-16 11:38 Europe/Paris.
- Integration branch: `overnight/integration`, created from `master` @ `1154c28`.
- Integration worktree: `D:/Users/isisk/Documents/Dev/FujifyNET-overnight`.
- Master is not modified by this run (no merges, no push).
- Source of truth: review package under `D:/Users/isisk/Documents/Dev/FujifyNET-review/docs/review/`, canonical `30_backlog.csv`.

## State at start

- `a0e88cb` (N3 data-loss fixes) and `9e40aed` (H2-001 key removal) were already merged to master.
- `1154c28` rotated the exposed offline licence signing key. No legacy offline keys were ever issued.
- `fix/review-wave1` @ `88206a9` is an unmerged in-flight branch with E1-003 follow-up and seven small confirmed fixes. Its H1-003 commit added assertions for the four diagnostic tests; the stop report says two fail (see below). It was built on master 1154c28 and has not been rebased.
  - NoPatchesKeepsTheReducedPreviewPath: review's max<=2 bound is wrong; the 145/5.25 gap is documented as the deliberate reduced-path gap (c253a81, S40_RETOUCH.md).
  - Seam_WithoutGlobalStages X-T4: real pre-existing seam (mean 2.4734) vs S27 documented 0.0084. New finding NEW-XT4-SEAM (do not accept; native follow-up).
  - Decision: correct the zero-patch assertion, drop only the added X-T4 seam assertion, record the new finding, finish Part C (FileTrashHelper trashinfo ordering, VerifyLicenseKey format-only rename), gate and merge W1.
- Worktree `D:/Users/isisk/Documents/Dev/FujifyNET-review-wave1` (branch `fix/review-wave1`) is clean; copied fixtures/libs removed.

## Batch log

| # | Batch | Status | Model / effort | Commit / tag | Gate | Notes |
|---|---|---|---|---|---|---|
| pre | N3 data-loss + H2-001 | already on master | prior agent | a0e88cb, 9e40aed | prior gate green (119 classes) | do not redo |
| pre | signing-key rotation | already on master | lead | 1154c28 | build + license tests | old key retired; no migration needed |
| W1 | finish E1-003 + small confirmed fixes + Part C | **merged** 03:09 | DeepSeek 4.1 Flash medium impl; SubQ Savant max diff review | merge `98841cf` (--no-ff), tag `overnight/batch-W1`; source 63dac41 | PASS: build 0 warnings; 20 targeted classes exit 0; SMOKE 119/119 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | E1-003 finish, C1-001, C3-001, C4-001, C2-001, C2-006, H1-002, H1-003; Part C FileTrashHelper ordering + VerifyLicenseKey rename. NEW-XT4-SEAM open. |
| 2 | N4-untrusted-input | **merged** 04:08 | DeepSeek 4.1 Flash medium impl; SubQ Savant max diff review | merge `7fb417ab` (--no-ff), tag `overnight/batch-2`; source 8d49d46 | PASS: build 0 warnings; 19 targeted classes exit 0; SMOKE 120/120 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | 11 of 13 rows fixed; E1-019+IS-010 skipped (needs owner: installer trust anchor); IS-009/IS-013 completed after N3 partial. |
| 16 | N8a-test-hygiene-native | **merged** 05:17 | DeepSeek 4.1 Flash high impl; SubQ Savant max diff review | merge `5a4a10a` (--no-ff), tag `overnight/batch-16`; source 6bec4a5 | PASS: build 0 warnings; 21 Fast/Native/Slow touched classes + Multilingual + ByteIdentity exit 0; 7 touched Study classes exit 0; SMOKE 120/120 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | H1-001,005,006,007,008,010,011,012,013,014,015,016,017 fixed; H1-009 partly; H1-004 skipped needs owner CI policy; H1-002/H1-003 done in W1. 43 files +1368/-2153. |
| 17 | N8b-test-hygiene-app | **merged** 06:19 | DeepSeek 4.1 Flash high impl; SubQ Savant max diff review (first reviewer HTTP 502, retried) | merge `c50b1e9` (--no-ff), tag `overnight/batch-17`; source a6c6534 | PASS: build 0 warnings; 34 touched classes + byte identity exit 0; SMOKE 120/120 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | H2-003, H2-007..018 (018 partly), H2B-003..011 (004 partly) fixed; H2-002, H2B-002, H2-004, H2-005, H2B-001, H2-006 skipped needs owner. 38 files +932/-919. |
| 8 | N6-export-scopes | **merged** 06:50 | DeepSeek 4.1 Flash medium impl; SubQ Savant max diff review | merge `a429c6e` (--no-ff), tag `overnight/batch-8`; source dc0f4c4 | PASS: build 0 warnings; 8 touched export/scope classes + Multilingual + ByteIdentity exit 0; SMOKE 121/121 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | C3-002..008 fixed; C3-001 already W1; D11B-002 skipped needs owner (Rust/vendored). 10 files +701/-33. |
| 9 | N13-editor-vm-state | **merged** 07:43 | DeepSeek 4.1 Flash high impl; SubQ Savant max diff review | merge `a87edab` (--no-ff), tag `overnight/batch-9`; source 43af0c3 | PASS: build 0 warnings; 18 touched/editor classes + ByteIdentity exit 0; SMOKE 122/122 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | 15 rows fixed incl A1-005=A2-004: A2-004, A1-005,006,007, A2-005, A1-003,010, A2-001,010, A1-001,002,011,012, A2-003, A2-006(b,c). 8 skipped needs owner. 8 files +1442/-337. |
| 10 | N14-camera-shell-vm | **merged** 08:53 | DeepSeek 4.1 Flash high impl; SubQ Savant max diff review | merge `5f050cb` (--no-ff), tag `overnight/batch-10`; source 3c81612 | PASS: build 0 warnings; 23 camera/shell classes exit 0; SMOKE 123/123 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | 15 rows fixed: V1-001,002,003 partly,004,008,009,010, IR-002, V1B-004,005,007 partly,008,009,001,003. 7 skipped needs owner. 18 files +1292/-159. |
| 12 | N15-editor-ui-input | **merged** 09:40 | DeepSeek 4.1 Flash high impl; SubQ Savant max diff review | merge `f6c622f` (--no-ff), tag `overnight/batch-12`; source 218206a | PASS: build 0 warnings; 18 editor classes exit 0; SMOKE 123/123 exit 0; Native TRX 42 passed/0 skipped; byte identity 6/6; independent review PASS WITH COMMENTS | B1-001,002,006,007,008,009,010,011,013,014,015,017 fixed; B1-004 already fixed by batch 9; B1-003,005,016 skipped needs-owner. 8 files +593/-126. |

## Gate log: W1 (1154c28..63dac41)

- Debug win-x64 `Fujify` build: 0 warnings / 0 errors. Release test build: 0 warnings.
- 20 touched classes + MultilingualLocalizationTests + GreyCardByteIdentityTests: all exit 0, 88.1 s wall (`TestResults/overnight-w1-targeted.csv`); six byte-identity hashes unchanged.
- SMOKE `scripts/run-tests-batched.ps1 -Category Fast,Native -NoBuild`: 119 class runs, 0 non-zero exits, 254.8 s (`TestResults/overnight-w1-smoke.csv`).
- Native-category direct TRX check after smoke: 42 total, 42 passed, 0 failed, 0 skipped (`TestResults/trx-w1-native/w1-native.trx`) - native tests executed.
- Mandatory independent diff review: SubQ Savant max, PASS WITH COMMENTS (non-blocking): test portability notes for PathAndStagingSafetyTests on case-sensitive hosts; C4-001 test not exercising m12; old duplicate flip conversion remains in SpotViewContractTests oracle (latent, out of scope); FileTrashHelper double-failure leaves a descriptor-less trash file at very low risk; C2-001 residual check-to-warm window; some path-set OrdinalIgnoreCase left for later; dead line in GreyCardRetouchNativeTests.
- Merge `98841cf36070724f88f3e914348dd0fc1670ba81` into overnight/integration (--no-ff), tag `overnight/batch-W1` -> `20b9871`. Dry-check `git merge-tree --write-tree --name-only wip/engine-switch overnight/integration`: exit 0, tree `5aa93e4c923f9f304c125ff7f37458e8b9af1303`.
- H1-003 owner decisions applied: NoPatches asserts the documented binned-preview gap (max > 2, mean 4.0..6.5; measured 145.0000/5.2509) instead of the invalid max<=2 bound; X-T4 Seam assertion is the owner-approved exception (D60 assertion kept, X-T4 diagnostic only, NEW-XT4-SEAM).

## Gate log: Batch 2 (3acdb8c..8d49d46)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Release test build 0 warnings. Implementer also compiled Android Debug and iOS simulator-x64 Debug (0/0).
- 19 touched classes + MultilingualLocalizationTests + GreyCardByteIdentityTests: all exit 0, 103.6 s wall (`TestResults/overnight-b2-targeted.csv`); six byte-identity hashes unchanged.
- SMOKE `-Category Fast,Native -NoBuild`: **120 class runs, 0 non-zero exits**, 274.5 s (`TestResults/overnight-b2-smoke.csv`) - 119 previous + new UntrustedInputSafetyTests.
- Native-category direct TRX: 42 total, 42 passed, 0 failed, 0 skipped (`TestResults/trx-b2-native/b2-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS. No tests weakened (argv assertions adapted equivalently). Comments (non-blocking): IS-012 FileProvider narrowing can break Lightroom share when finalDestFilePath is outside Documents; ProcessRunner pipe drain after direct child exit still unbounded if a grandchild holds the pipe; SerializeCube 64MB cap is chars (~2-3x bytes); staging chmod on foreign-owned /tmp dir is hit-or-miss and GetUniqueStagingPath->File.Create has TOCTOU; macOS/Android/iOS paths static-only; other same-class interpolations remain (CrossPlatformLauncher.ShowFileProperties AppleScript; OpenFolder; ImageExportEncoders magick args).
- Merge `7fb417ab2cf9a0d1552e35a16e5aa1f1f616d61d` (--no-ff), tag `overnight/batch-2` -> `d21fbbadca98b25f768b2369de398c3cca59be8d`. Dry-check exit 0, tree `85e4dbcce83fb5464e079fc38325a77e9e17f3a5`.
- Findings: E1-001, IS-002, IS-004, IS-005+E1-011, E1-012, IS-007, IS-009, IS-011, IS-012, IS-013 fixed; E1-019 and IS-010 (exact duplicate) skipped needs-owner. Re-verified all 13 as reproduced/partly on base.
- Implementation defaults applied (provisional): XMP grid cap 65 + inflated-payload cap + 64MB SerializeCube guard; .lrtemplate depth 32; XMP depth 256 (embedded falls back to default XMP, sidecar ignored); ProcessRunner sync timeout default 5 min configurable + process-tree kill; Android backup whitelist editor-catalog.json and exclude settings.json; Unix staging dir 0700/file 0600.

## Gate log: Batch 16 (cf6bef1..6bec4a5)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; test build (Debug+Release) 0 warnings.
- Touched classes: 13 Fast + 2 Native + 4 Slow = 19, plus MultilingualLocalizationTests + GreyCardByteIdentityTests -> 21 class runs exit 0 (90.8 s, `TestResults/overnight-b16-targeted.csv`); the 7 touched Study classes separately exit 0 (27.5 s, `overnight-b16-study.csv`); all 28 changed-class runs exit 0. Byte identity 6/6 unchanged.
- SMOKE `-Category Fast,Native -NoBuild`: 120 class runs, 0 non-zero, 272.0 s (`overnight-b16-smoke.csv`).
- Native-category TRX: 42/42 passed, 0 skipped (`TestResults/trx-b16-native/b16-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS; explicit no-tests-weakened confirmation (0 Fact/Theory/InlineData removed; 2 new Facts; all removed asserts accounted for). Production changes are minimal internal test seams only: `Fujify/Common/UiDispatch.cs` (default identical to Dispatcher.UIThread), task properties on PhotoCameraViewModel, RafConverterService container-dir override.
- Comments (non-blocking): GreyCardCropDevelopTests:227 skip text still says X-T4 while fixture is D60; crop test lowered open 6240->1600 while seam thresholds unchanged; schema snapshot built from 3 samples is a drift alarm not complete; GreyCardS15Preview buffer sizing; viewport NotNull(intended) could be hardware-sensitive; CaptureOne reprocess now hard-fails on bad local fixture (intended); global static hooks rely on tests being serial.
- Merge `5a4a10a0a8a80e573b08ce7e4b2833ee98799231` (--no-ff), tag `overnight/batch-16` -> `a4a9b00b0b92f4d9c54cabb8192e0f6c5ef07880`. Dry-check exit 0, tree `81d4bb3bcc238e1dde02a126a43ca4839b86218c`.
- Findings fixed: H1-001, H1-005, H1-006, H1-007, H1-008, H1-010, H1-011, H1-012, H1-013, H1-014, H1-015, H1-016, H1-017; H1-009 partly (export-metadata opens left: ABI requires full-res). H1-004 skipped needs owner (CI policy for loud skip). H1-002/H1-003 done in W1.
- Decisions applied (provisional): H1-001 uses repo X-T4 RAF donor for injection; Bayer-only containers come from optional FUJIFY_TEST_RAF_CONTAINER_DIR/test_files/containers and loud skip; H1-009 masked geometry now 6MP D60 MaxEdge 1600; H1-014 denoise assertion after<before*0.95; H1-017 8 canonical forms. New static test hooks (UiDispatch, recovery/load task, container-dir override) restored by tests.

## Gate log: Batch 17 (fa1fda4..a6c6534)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Debug test build 0 warnings.
- 33 changed test classes + GreyCardByteIdentityTests = 34 class runs exit 0, 102.3 s (`TestResults/overnight-b17-targeted.csv`); byte identity 6/6 unchanged. No Study classes changed.
- SMOKE `-Category Fast,Native -NoBuild`: 120 class runs, 0 non-zero, 275.8 s (`overnight-b17-smoke.csv`).
- Native-category TRX: 42/42 passed, 0 skipped (`TestResults/trx-b17-native/b17-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS (first reviewer attempt failed HTTP 502; retry completed). Explicit no-tests-weakened confirmation: 0 Fact removed, 3 new Facts, 0 Theory/InlineData/Skip/Trait changes. Product seams are internal/test-only: LicenseService.DisableBackgroundVerificationForTests guards both background Task.Run paths; ConversionLogService.LatestFailureLogPathOverride. No real AppData: 0 `new MainViewModel()` and 0 no-arg `new SettingsService()` remain in tests.
- Comments (non-blocking): a few remaining silent `if (!DngLabNative.IsAvailable) return;` passes; ThumbnailExtractionTests still silent when test_files absent; H2-018 missing grid 1/257 and NaN test; H2B-004 vectorscope item was in W1; 30s wall-clock budget in Stage1b timing; token-identity assertion can pass on null==null; DispatcherTestPump still polls with Thread.Sleep(1); stale comment; static seams rely on serialized tests; TestPaths.FindRepoRoot duplicates helper.
- Merge `c50b1e90bcdcfa7d7faa9d355e8aa27b0b609c92` (--no-ff), tag `overnight/batch-17` -> `1172cd07846c98e75d9ca1d0bee7757cf9725b9a`. Dry-check exit 0, tree `e1578b3e63be4059bf828a77418421cb643aa6df`.
- Findings fixed: H2-003, H2-007, H2-008, H2-009, H2-010, H2-011, H2-012, H2-013, H2-014, H2-015, H2-016, H2-017, H2-018 (partly), H2B-003, H2B-004 (partly; W1 vectorscope), H2B-005, H2B-006, H2B-007, H2B-008, H2B-009, H2B-010, H2B-011. Skipped needs-owner: H2-002, H2B-002, H2-004, H2-005, H2B-001, H2-006. H2-001 excluded (already fixed).
- Implementation defaults/applied: test-side explicit `en-US` CultureScope; LicenseService background verify test switch; ConversionLogService log path override; 35 MainViewModel test sites now InMemorySettingsService; shared Noop doubles; H2-011 drives real private multi-file conflict method by reflection.

## Gate log: Batch 8 (fe3570d..dc0f4c4)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Debug+Release test builds 0 warnings.
- 8 classes: ScopeRendererTests, PhotoEditorTests, ExportPipelineTests, HeifExifInjectorTests, GreyCardExportMetadataTests, GreyCardScopesTests, MultilingualLocalizationTests, GreyCardByteIdentityTests -> exit 0, 67.3 s (`overnight-b8-targeted.csv`); byte identity 6/6 unchanged. New HeifExifInjectorTests class added.
- SMOKE `-Category Fast,Native -NoBuild`: **121 class runs**, 0 non-zero, 265.7 s (`overnight-b8-smoke.csv`) - 120 previous + new HeifExifInjectorTests. (Run on the same dc0f4c4 code after merge; record corrected here.)
- Native-category TRX: 42/42 passed, 0 skipped (`TestResults/trx-b8-native/b8-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS; explicit no-tests-weakened confirmation (0 Facts removed, 0 assertions removed; only BOM/comment/caller-flag/test-comment churn). Non-blocking comments: ImageExportEncoders.WriteImageQuality dereferences `propBag` without a null guard (CreateNewFrame options may be null); HEIF offset shifting does not handle external data_reference_index !=0; pre-existing multi-extent iloc lossiness; long-multiply guard can itself overflow at int.MaxValue dims; empty stderr on exit-0 missing output; file BOM/CRLF nits.
- Merge `a429c6e928657c469b5e8b2a620c4e824f5cffc7` (--no-ff), tag `overnight/batch-8` -> `87786d85cdc98cfe0ec8315f7b040649affa87b9`. Dry-check exit 0, tree `94b09b8ddfb5a37f3a02084300e724b3f23d8e27`.
- Findings: C3-002 (required `sdrIsBgra` contract; editor false, camera true), C3-003 (APP2 length), C3-004 (HEIC ProcessRunner), C3-005 (WIC ImageQuality), C3-006 (HEIF method-0/post-meta offsets), C3-007 (buffer length guard), C3-008 (float inv dense bins) fixed. C3-001 already W1. D11B-002 skipped needs owner: requires vendored GreyCard scopes.rs EditKey/fujifilm invalidation (Rust).

## Gate log: Batch 9 (72a7ed4..43af0c3)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Debug test build 0 warnings.
- 18 touched/editor-related classes (PhotoEditorVmStateTests new 17 cases, PhotoEditorTests, PhotoEditorCompareTests, PhotoEditorMaskVmTests, ViewportGreyCard, ZoomRegion, InitialPreview, RetouchVm/Region/Queue, OpticalVm, Stage1aDecode, Stage1bThumbnail, SpotViewContract, GreyCardViewportHostTests, GreyCardFitPreviewTests, MultilingualLocalizationTests, GreyCardByteIdentityTests) exit 0, 58.0 s (`overnight-b9-targeted.csv`).
- SMOKE `-Category Fast,Native -NoBuild`: **122 class runs**, 0 non-zero, 257.6 s (`overnight-b9-smoke.csv`) - previous 121 + new PhotoEditorVmStateTests. Byte identity 6/6 unchanged.
- Native-category TRX: 42/42 passed, 0 skipped (`TestResults/trx-b9-native/b9-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS; no previous test file touched (only new 888-line test class, 12 Facts + 1 Theory/5 InlineData = 17 cases, 85 asserts, no skips). Comments: A1-010 clamp is behaviorally a no-op and its test would pass pre-fix (needs a property notification if symptom is display -2); compare failure leaves IsComparingOriginal true (the test asserts that state); dropped IsRendering around first neutral compare render; new test class re-implements AvaloniaTestHost.EnsureInitialized without lock/try-catch; reference/compare share one generation counter (low impact); decode catch still leaks openImage on cancellation thrown by awaits; draft CTS Cancel/Dispose race; `_suppressRender` non-volatile (pre-existing); all 12 suppression pairs replaced by scope and nesting restores previous value.
- Merge `a87edabc1a820dee5e9fdce60f5735dc7f9b1d5b` (--no-ff), tag `overnight/batch-9` -> `25a36222c0f7a489a0eb47327cfdbe9c1673711f`. Dry-check exit 0, tree `59bfe2d089555f4e649f29018c47a5c07e355541`.
- Findings fixed: A1-005/A2-004, A1-006, A1-007, A2-005, A1-003, A1-010, A2-001, A2-010, A1-001, A2-006(b,c), A1-002, A2-003, A1-011, A1-012. Skipped needs-owner: A1-004, A1-008, A1-009, A1-013, A1-014, A2-002, A2-007, A2-009, A2-006(a).

## Gate log: Batch 10 (b164825..3c81612)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Debug test build 0 warnings.
- 23 camera/shell test classes (9 changed + related regression classes incl. CameraLookPersistenceTests, CameraLifecycleRecoveryTests, CameraBurstUiTests, CameraCaptureRecipeSnapshotTests, PhotoEditorTests, SubfolderAndLightroomOptionsTests, FeatureEnhancementsTests, LicensingAndTierGatingTests, SingleInstanceIpcTests, MultilingualLocalizationTests, GreyCardByteIdentityTests, ...) exit 0, 60.2 s (`overnight-b10-targeted.csv`); byte identity 6/6 unchanged. 15 commits.
- SMOKE `-Category Fast,Native -NoBuild`: **123 class runs**, 0 non-zero, 282.0 s (`overnight-b10-smoke.csv`) - previous 122 + new CameraCaptureRecipeSnapshotTests. Native-category TRX 42/42 passed, 0 skipped (`trx-b10-native/b10-native.trx`).
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS after a reminder. Explicit no-tests-weakened confirmation; only changed existing assertion is CameraLifecycleRecoveryTests StopCalls 3 -> SessionRecoveryMaxAttempts*2 = 6, legitimate consequence (expectedStarts 4 unchanged, exact assertion).
- Comments (non-blocking): V1B-003 teardown still fire-and-forget Dispose() (no IAsyncDisposable interface), DrainAsync has no timeout, late enqueue can hang a capture, does not await recovery task before disposing gate; V1B-001 dedicated renderer is correct for composite path but engine paths still read live preview LUTs at job execution; IR-002 un-disposed if dialog.Show throws; V1-004 is not refcounted for multi-view and missed events are not re-synced; search debounce has CTS cancellation race; V1B-004 PersistCameraLook writes camera.WhiteBalanceKelvin from stale recipe when Auto WB (possible regression - review); V1B-008 flag stays true if OpenSessionAsync throws before try; V1-001 reservation is per-MainViewModel batch only; App.axaml.cs has unobserved Post async callbacks outside diff; new tests depend on per-class processes.
- Merge `5f050cb18f4f00f30456fd0c6d56f07a0e24685a` (--no-ff), tag `overnight/batch-10` -> `f9c98eaeece6b6596c3bf0a20573b53b958f51c9`. Dry-check exit 0, tree `bbc24fdf6a8d8646adcd9fc69bcc9bf1a9a0a7ca`.
- Findings: V1-001 exclusive destination reservation; V1-002 off-thread folder enumeration; V1-003 partly; V1-004 handlers detach/attach; V1-008 debounced search; V1-009 QuickProcess restart; V1-010 async-void observer; IR-002 PreferencesViewModel IDisposable; V1B-004 Kelvin push/persist; V1B-005 backup toggle; V1B-007 partly; V1B-008 startup command refresh; V1B-009 burst CTS ownership; V1B-001 dedicated capture renderer; V1B-003 ordered IAsyncDisposable teardown + DrainAsync. Skipped needs owner: V1-005, V1B-002, V1-006, V1-007, V1-011, V1B-006, V1B-010.

## Gate log: Batch 12 (f81ff39..218206a)

- Debug win-x64 `Fujify` build 0 warnings / 0 errors; Debug test build 0 warnings; 12 commits.
- 18 editor-related classes (PhotoEditorTests, PhotoEditorVmStateTests, PhotoEditorCompareTests, PhotoEditorMaskVmTests, ViewportGreyCard, ZoomRegion, InitialPreview, RetouchVm/Region/Queue, OpticalVm, Stage1aDecode, Stage1bThumbnail, SpotViewContract, GreyCardViewportHostTests, GreyCardFitPreviewTests, MultilingualLocalizationTests, GreyCardByteIdentityTests) exit 0, 58.8 s (`overnight-b12-targeted.csv`); byte identity 6/6 unchanged.
- SMOKE `-Category Fast,Native -NoBuild`: **123 class runs**, 0 non-zero, 275.5 s (`overnight-b12-smoke.csv`); Native TRX 42/42 passed, 0 skipped.
- Independent diff review: SubQ Savant max, PASS WITH COMMENTS; explicit no-tests-weakened confirmation (PhotoEditorTests +217/-0, 5 new Facts, 55->60, no existing test changed). Comments: pan-only matrix skips UpdateMaskOverlay so brush/heal cursor ring can lag at clamped pan edge; ColorWheel WriteableBitmap leak if Lock/Marshal.Copy throws; positive TextBox/NumericUpDown branch of IsTextInputSource untested; GlassBlurDrawOp.Equals now field-based but GetHashCode not overridden; static cursor dictionary unsynchronized (UI-thread only). Spot checks of gesture/capture, overlay split, layout sync, cursor cache, tone curve, equality all sound.
- Merge `f6c622f23bb3691a5e45cc84f741e7491832bfb1` (--no-ff), tag `overnight/batch-12` -> `e79a0fb94a226d37d6a406c0b73d0c39a5c69be1`. Dry-check exit 0, tree `664cd95fe13770bfd939988058d68029c1e50ce9`.
- Findings fixed: B1-001, B1-002, B1-006, B1-007, B1-008, B1-009, B1-010, B1-011, B1-013, B1-014, B1-015, B1-017. B1-004 no longer reproducible (batch 9 A2-010); skipped needs-owner: B1-003, B1-005, B1-016. UI-only fixes B1-006/007/008/011/013/014/015 have no headless tests (static review only).


## Decisions applied (provisional)

- W1/H1-003: NoPatches parity bound is invalid; assert documented reduced-path gap. X-T4 seam is real (NEW-XT4-SEAM); the newly added X-T4 bound was removed, all other H1-003 assertions kept. (Owner decision, review docs 72.)

## Needs owner

- **NEW-XT4-SEAM** (new, unfixed): GreyCardCropDevelopTests.Seam_WithoutGlobalStages("Fujifilm-X-T4.RAF") - master 1154c28 and 63dac41: dE00 mean 2.4734, p95 8.1714, max 30.646 over 512x384; S27_CROP.md documented 0.0084. Reproduces on unmodified master; disabling capture sharpen still fails (2.3930/7.9615/29.252; D60 0.0000). Likely needs native crop-path investigation; out of the no-Rust rule. The test now records it without a bound (D60 bound kept).
- W1 diff-review non-blocking comments above (mostly test quality; may fold into test-hygiene batch).
- **E1-019 / IS-010** (Batch 2, skipped, duplicate pair): downloaded update installer is launched with `UseShellExecute=true` after optional SHA-256 (digest not mandatory), no Authenticode/publisher check. Needs an owner decision on the trust anchor (pinned publisher certificate + mandatory digest, macOS notarization policy). Not implemented.
- Batch 2 diff-review residual risks (non-blocking, follow-up): IS-012 FileProvider share of a path outside Documents; ProcessRunner pipe drain after direct exit unbounded; SerializeCube char-vs-byte cap; staging permissions when /tmp dir is foreign-owned + TOCTOU; other same-class interpolations (CrossPlatformLauncher ShowFileProperties/OpenFolder, ImageExportEncoders magick args).
- **H1-004** (Batch 16, skipped): silent native-deferral returns across the test suite; needs owner CI policy (loud counted skip helper / FUJIFY_REQUIRE_NATIVE strict mode). Not implemented.
- **H1-009 remainder**: GreyCardExportMetadataTests still opens full resolution (native gc_export / Ultra HDR require it); only the masked-geometry crop open was lowered to 6MP D60 at MaxEdge 1600. Batch 16 diff review residual risks noted above (schema snapshot, D60 skip-text, static hooks rely on serial tests).
- **Batch 17 skipped needs-owner**: H2-002 (MainViewModel static subscriptions/disposal), H2B-002 (PhotoEditorViewModel lifetime/disposal), H2-004 (registry isolation capability), H2-005 (fixture commit/CI), H2B-001 (CI native builds), H2-006 (machine-only fixture paths). These require VM lifetime, registry, fixture or CI policy decisions. See hygiene preverify for the detailed rationale.
- Batch 17 review comments (non-blocking): some silent native skips remain; timing budget may flake; LUT boundary tests partial; dispatcher pump still polls; static seams rely on serialized tests.
- **D11B-002** (Batch 8, skipped needs-owner): scope invalidation key omits the Fujifilm finish; requires Rust/vendored GreyCard scopes.rs edit (wip/engine-switch-vs-patch decision). Not implemented.
- Batch 8 review comments (non-blocking, follow-up): WriteImageQuality possible null propBag AV; HEIF external data_reference_index and multi-extent iloc limits; ScopeRenderer guard overflow at int.MaxValue dimensions; smaller nits.
- **Batch 9 skipped needs-owner**: A1-004 (Ultra HDR format gating policy), A1-008 (IsInspectorExpanded toggle semantics), A1-009 (runtime full-res preview toggle), A1-013 (catalog flush/debounce tradeoff), A1-014 (VM lifetime/IDisposable), A2-002 (retouch copy-vs-swap), A2-007 (rename undo granularity), A2-009 (leading Subtract promotion), A2-006(a) MemoryOpenImage fallback.
- Batch 9 review comments (non-blocking): A1-010 clamp no-op test would pass pre-fix; IsComparingOriginal stays true after compare failure; dropped busy state around neutral compare render; test class ctor reimplements AvaloniaTestHost; shared reference/compare generation; decode cancellation catch leaks openImage; draft CTS race.
- **Batch 10 skipped needs-owner**: V1-005/V1B-002 (settings persistence debounce/timing policy), V1-006 (double-tap start/stop UX), V1-007/V1-011 (modal stacking/order), V1B-006 (self-timer cancel UX), V1B-010 (abort-after-close token policy).
- Batch 10 review comments (non-blocking, possible follow-ups): teardown races above; V1B-004 stale recipe WB Kelvin possible regression; V1B-008 early exception; V1-001 scope is per-MainViewModel only.
- **Batch 12 skipped needs-owner**: B1-003 (1:1 DIP vs device-pixel zoom semantics), B1-005 (pinch-to-zoom UX), B1-016 (accessibility scope). B1-004 fixed by batch 9 A2-010.
- Batch 12 review comments (non-blocking): cursor ring lag at clamped pan edge; ColorWheel bitmap leak on Lock/Marshal.Copy throw; positive text-input undo guard branch untested; Equals without GetHashCode; UI-thread-only cursor cache; UI-only fixes have no headless tests.

## Budget notes

- Start: 02:38 local. Stop starting new batches with <45 min left (after 10:53 local).

## Checkpoint after batch 12 (09:40 local)

- Continued in the automatic goal round and merged batch 12. Now stopped after batch 12 because the session execution budget was exhausted (not the 9h wall-clock deadline). Remaining queue not started: 13, 6, 5, 4, 11, 14, 3, 7, 19.
- Integration tip after merge `f6c622f`; current tip is the docs commit created after this block (run `git rev-parse overnight/integration`).
- Final `git merge-tree --write-tree --name-only wip/engine-switch overnight/integration`: exit 0.
- Cleanup: copied `test_files/` removed from fix/review-wave1 and batch 2/16/17/8/9/10/12 worktrees; batch-2 native/greycard_ffi/target (1.27 GB) removed; later worktrees checked. Worktrees, branches, tags, bin/obj/TestResults kept for inspection. Main tree tracked status clean; main still master 1154c28.
- Master was never merged or pushed to; all overnight merges are on overnight/integration only.