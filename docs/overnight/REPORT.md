# Overnight fix report - FujifyNET code-review plan

Status: **owner-decision implementation complete** at 2026-12-17 16:46 Europe/Paris. All accepted batches and all four named IX-001 class-level slices (Export, Sections, Retouch, Masking) are merged. Owner-blocked certificates/manifest/branch protection/Android GreyCard CI remain as documented. Current tip: overnight/integration after docs commits.

Master was **not** modified (still `1154c28`); nothing was pushed. `overnight/integration` branches from `master` @ `1154c28` and every merged batch is a `--no-ff` merge tagged `overnight/batch-<id>`.

## Batch table

| Batch | Status | Model / effort | Findings fixed | Skipped / needs owner | Merge and tag |
|---|---|---|---|---|---|
| pre: N3 + H2-001 | already on master before overnight | prior agents | IS-001/E1-002, E1-004, E1-005, E1-006, E1-016, IE-010, H2-001 | - | a0e88cb, 9e40aed |
| pre: key rotation | already on master | lead | old key retired; new public key (1154c28) | legacy reissue not needed (owner confirmed no legacy keys issued) | 1154c28 |
| W1 | merged 03:09 | DeepSeek 4.1 Flash medium; SubQ Savant max review | E1-003 finish; C1-001; C3-001; C4-001; C2-001; C2-006; H1-002; H1-003 (3/4; X-T4 deferred); Part C: FileTrashHelper descriptor ordering, VerifyLicenseKey -> IsLicenseKeyFormatValid | NEW-XT4-SEAM (new); H1-004 CI policy (later batch 16) | merge `98841cf`, tag `overnight/batch-W1` -> `20b9871` |
| 2 (N4-untrusted-input) | merged 04:08 | DeepSeek 4.1 Flash medium; SubQ Savant max review | E1-001, IS-002, IS-004, IS-005+E1-011, E1-012, IS-007, IS-009, IS-011, IS-012, IS-013 | E1-019 + IS-010 (duplicate) skipped needs-owner update trust anchor | merge `7fb417a`, tag `overnight/batch-2` -> `d21fbba` |
| 16 (N8a test-hygiene-native) | merged 05:17 | DeepSeek 4.1 Flash high; SubQ Savant max review | H1-001,005,006,007,008,010,011,012,013,014,015,016,017; H1-009 partly; H1-002/H1-003 done in W1 | H1-004 skipped needs-owner CI skip policy | merge `5a4a10a`, tag `overnight/batch-16` -> `a4a9b00` |
| 17 (N8b test-hygiene-app) | merged 06:19 | DeepSeek 4.1 Flash high; SubQ Savant max review (retry after HTTP 502) | H2-003, H2-007..H2-018 (018 partly), H2B-003..H2B-011 (004 partly); H2-001 excluded | H2-002, H2B-002, H2-004, H2-005, H2B-001, H2-006 skipped needs-owner | merge `c50b1e9`, tag `overnight/batch-17` -> `1172cd0` |
| 8 (N6-export-scopes) | merged 06:50 | DeepSeek 4.1 Flash medium; SubQ Savant max review | C3-002..C3-008 (C3-001 already W1) | D11B-002 skipped needs-owner (Rust/vendored scopes key) | merge `a429c6e`, tag `overnight/batch-8` -> `87786d8` |
| 9 (N13 editor VM state) | merged 07:43 | DeepSeek 4.1 Flash high; SubQ Savant max review | A2-004/A1-005, A1-006, A1-007, A2-005, A1-003, A1-010, A2-001, A2-010, A1-001, A2-006(b,c), A1-002, A2-003, A1-011, A1-012 | A1-004, A1-008, A1-009, A1-013, A1-014, A2-002, A2-007, A2-009, A2-006(a) skipped needs-owner | merge `a87edab`, tag `overnight/batch-9` -> `25a3622` |
| 10 (N14 camera/shell VM) | merged 08:53 | DeepSeek 4.1 Flash high; SubQ Savant max review | V1-001, V1-002, V1-003 partly, V1-004, V1-008, V1-009, V1-010, IR-002, V1B-004, V1B-005, V1B-007 partly, V1B-008, V1B-009, V1B-001, V1B-003 | V1-005, V1B-002, V1-006, V1-007, V1-011, V1B-006, V1B-010 skipped needs-owner | merge `5f050cb`, tag `overnight/batch-10` -> `f9c98ea` |
| 12 (N15 editor UI input) | merged 09:40 | DeepSeek 4.1 Flash high; SubQ Savant max review | B1-001, 002, 006, 007, 008, 009, 010, 011, 013, 014, 015, 017 | B1-003, B1-005, B1-016 skipped needs-owner; B1-004 already fixed by batch 9 A2-010 | merge `f6c622f`, tag `overnight/batch-12` -> `e79a0fb` |
| 13 (N16 shell UI dialogs) | merged 10:27 | DeepSeek 4.1 Flash medium; SubQ Savant max review | B3-001, B3-002, B2-005, B2-007, B2-010, B3-004 | B2-002, B2-003, B2-006 (partly), B2-008, B2-009, B2-013, B3-003, B3-005 skipped needs-owner; B2-001 already fixed batch 10 | merge `f884f59`, tag `overnight/batch-13` -> `f8011d5` |
| 6 (N12 settings/license) | merged 11:16 | DeepSeek 4.1 Flash medium; SubQ Savant max review | E1-017, E1-018, E1-021, E1-022, E1-023, E1-031 | E1-020 skipped needs-owner (last-writer-wins with reload chosen but not implemented) | merge `9028b17`, tag `overnight/batch-6` -> `deea213` |
| 5 (N9 observability) | merged 12:56 | SubQ Savant max; SubQ Savant max review | IE-001, IE-004, IE-005 partly, IE-008, IE-009, IE-014, IE-015, IE-016, IE-017, E1-028, E1-030 | IE-002, IE-003, IE-006, IE-007, IE-011, IE-012, IE-013, IE-018 skipped needs-owner | merge `fb8af25`, tag `overnight/batch-5` -> `0393efb` |
| 4 (N2 mask geometry) | merged 15:10 | SubQ Savant max; SubQ Savant max review | C4-002, C4-003, C4-004, C4-005, C4-006, C4-007, C4-008, C4-009; C4-001 already W1 + rotated-ellipse test | none skipped; review initially FAIL then PASS after Jacobian fix | merge `0228074`, tag `overnight/batch-4` -> `1fced07` |
| 11 (N10 performance) | merged 17:27 | SubQ Savant max; SubQ Savant max review | IP-001, IP-003, IP-007 partly, IP-008, IP-009 remainder, E1-010, E1-013, E1-014, E1-024, E1-027 | IP-002, IP-004, IP-005, IP-010, IP-006 skipped needs-owner/native | merge `1821030`, tag `overnight/batch-11` -> `1d80498` |
| 14 (N5 raw writers) | merged 17:28 | SubQ Savant max; SubQ Savant max review | IS-003+E1-032, IS-006, E1-007, E1-008, E1-009, E1-015+IS-008, E1-029 | none skipped | merge `bb0c4ca`, tag `overnight/batch-14` -> `93a7b00` |
| 3 (N1a native lifetime) | merged 19:02 | SubQ Savant max; SubQ Savant max review | C1-002, C1-003, C1-004, C1-007, C1-008, C1-009, C1-010, C1-011, IR-001; C1-001 already W1 | C1-005, C1-006, IR-003, IR-004, IR-005 skipped needs-owner | merge `ef42f3e`, tag `overnight/batch-3` -> `1aebdb3` |
| 7 (N1b native gating/async) | merged 20:06 | SubQ Savant max; SubQ Savant max review | C2-002, C2-004, C2-007, C2-008 partly, C2-009, C2-010, IA-004; C2-001/006, IA-003/005/006, D1-004 already fixed | C2-003+IA-002, IA-001, C2-005, D1-001/002-Rust/003/005/006 skipped needs-owner/Rust | merge `99424ec`, tag `overnight/batch-7` -> `0f97dfd` |
| 19 (R1 dead code) | merged 16:07 (safe subset, parallel with 11/14) | SubQ Savant max; SubQ Savant max review | IC-001, IC-002, IC-003, IC-005, IC-006, IC-010, IC-011, IC-016, B2-012 | 12 rows deferred (IC-004/007/008/009/013/014/015/017, IX-013/014/016, B2-011) | merge `32326af`, tag `overnight/batch-19` -> `d7c6079` |

## Gate results (per merged batch)

| Batch | Debug build | Touched classes | SMOKE Fast+Native | Native TRX | Byte identity | Dry-check |
|---|---|---|---|---|---|---|
| W1 | 0 warnings | 20 + 2 standard classes exit 0 | 119/119 exit 0 (254.8 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `5aa93e4c...` |
| 2 | 0 warnings | 19 + 2 class runs exit 0 | 120/120 exit 0 (274.5 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `85e4dbcc...` |
| 16 | 0 warnings | 21 + 7 Study runs exit 0 | 120/120 exit 0 (272.0 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `81d4bb3b...` |
| 17 | 0 warnings | 34 classes exit 0 | 120/120 exit 0 (275.8 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `e1578b3e...` |
| 8 | 0 warnings | 8 classes exit 0 | 121/121 exit 0 (265.7 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `94b09b8d...` |
| 9 | 0 warnings | 18 editor-related classes exit 0 | 122/122 exit 0 (257.6 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `59bfe2d0...` |
| 10 | 0 warnings | 23 camera/shell classes exit 0 | 123/123 exit 0 (282.0 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `bbc24fdf...` |
| 12 | 0 warnings | 18 editor-related classes exit 0 | 123/123 exit 0 (275.5 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `664cd95f...` |
| 13 | 0 warnings | 18 related classes exit 0 after flake fix | 127/127 exit 0 (286.1 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `a73546a4...` |
| 6 | 0 warnings | 9 related classes exit 0 | 127/127 exit 0 after test-only fix (295.9 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `fab72dfe...` |
| 5 | 0 warnings | 19 related classes exit 0 | 129/129 exit 0 (519.2 s) | 42/42 passed, 0 skipped | 6/6 unchanged | exit 0, tree `1e1d33c8...` |
| 4 | 0 warnings | 15 related classes exit 0 | 132/132 exit 0 (461.3 s) | 43/43 passed, 0 skipped | 6/6 unchanged | exit 0, tree `a496f275...` |
| 19 | 0 warnings | 9 related classes exit 0 | 133/133 exit 0 (420.6 s) | 43/43 passed, 0 skipped | 6/6 unchanged | exit 0, tree `52ad66c1...` |
| 11 | 0 warnings | 12 related classes exit 0 | 133/133 exit 0 (564.3 s) | 43/43 passed, 0 skipped | 6/6 unchanged | exit 0, tree `517a7e21...` |
| 14 | 0 warnings | 11 related classes exit 0 | 133/133 exit 0 (857.9 s) | 43/43 passed, 0 skipped | 6/6 unchanged | exit 0, tree `aa0b6651...` |
| 3 | 0 warnings | 17 related classes exit 0 | 135/135 exit 0 (291.4 s) | 44/44 passed, 0 skipped | 6/6 unchanged | exit 0, tree `bc8b4fb2...` |
| 7 | 0 warnings | 15 related classes incl Study exit 0 | 135/135 exit 0 (312.2 s) | 44/44 passed, 0 skipped | 6/6 unchanged | exit 0, tree `3733985e...` |

All SMOKE runs are `scripts/run-tests-batched.ps1 -Category Fast,Native` (the documented default loop), with `--no-build` after the touched-class build. Native category was separately checked with a TRX per batch (42 passed, 0 skipped; 43 from batch 4 onward). Independent diff review for every merged batch was done by a SubQ Savant max-effort subagent; all returned PASS WITH COMMENTS (non-blocking notes recorded in `PROGRESS.md`), with explicit no-tests-weakened confirmations.

**Final full-gate result on the final integration tip:** the tip is code-identical to the Batch 7 source commit `e761eaa` plus `docs/overnight` commits only. Debug win-x64 build 0 warnings/0 errors; 15 related classes incl Study exit 0; SMOKE Fast+Native 135 class runs, all exit 0 (291.3 s); Native-category TRX 44 passed, 0 skipped; six byte-identity hashes unchanged; independent SubQ Savant max review PASS WITH COMMENTS; dry-check exit 0, tree `3733985e...`. Full gate run again on the integration tip after the last merge passed with the same counts. The final `git merge-tree --write-tree --name-only wip/engine-switch overnight/integration` was rerun after docs commits (see PROGRESS.md).




## Pre-made decisions applied

- Re-convert + backup conflict: unique timestamped backup, never delete an existing backup (already implemented in a0e88cb; not re-opened).
- OS trash unavailable: fail with visible localized error, never permanently delete (a0e88cb); W1 strengthened the portable-trash descriptor ordering.
- W1/H1-003 owner decision: NoPatches asserts the documented 145/5.25 binned gap (not the invalid parity bound); X-T4 seam assertion dropped, recorded as NEW-XT4-SEAM.
- Implementation defaults applied (provisional; list for confirmation): XMP grid cap 65 + inflated cap + 64 MB SerializeCube guard; .lrtemplate depth 32; XMP depth 256; ProcessRunner sync timeout 5 min; Android backup whitelists only editor-catalog.json; Unix staging 0700/0600; `sdrIsBgra` required channel-order contract; tests/CI culture handled test-side with CultureScope en-US; test static seams closed after tests.
- No provisional decisions for native handle ownership, logging, settings multi-instance, RAW writer rollback or mask canonical space were applied because those batches were not reached.

## Needs owner

1. **NEW-XT4-SEAM** (new bug, unfixed): X-T4 `Seam_WithoutGlobalStages` dE00 mean 2.4734, p95 8.1714, max 30.646 vs documented S27 0.0084; reproduces on unmodified master; capture-sharpen off still 2.3930; D60 0.0000. Likely native crop path.
2. **E1-019 / IS-010** (Batch 2 skipped): installer launched via UseShellExecute with optional digest, no Authenticode/publisher check. Needs trust-anchor decision.
3. **D11B-002** (Batch 8 skipped): vendored scopes.rs EditKey omits Fujifilm finish; needs Rust/vendored change and upstream-vs-patch policy.
4. **H1-004** (Batch 16 skipped): loud counted skip helper / FUJIFY_REQUIRE_NATIVE CI policy.
5. **H1-009 remainder** (Batch 16): export-metadata tests still use full-res open because the export ABI requires it.
6. **Batch 17 skipped needs-owner**: H2-002 MainViewModel static subscriptions/disposal; H2B-002 PhotoEditorViewModel lifetime; H2-004 registry isolation; H2-005 fixture commit/CI; H2B-001 CI native builds; H2-006 machine-only fixture paths.
7. **Batch 9 skipped needs-owner**: A1-004 Ultra HDR format-gating policy; A1-008 IsInspectorExpanded toggle semantics; A1-009 runtime full-res preview toggle; A1-013 catalog flush/debounce tradeoff; A1-014 VM lifetime/IDisposable; A2-002 retouch copy-vs-swap; A2-007 rename undo granularity; A2-009 leading-Subtract promotion; A2-006(a) MemoryOpenImage fallback.
7b. **Batch 10 skipped needs-owner**: V1-005/V1B-002 settings persistence debounce/timing policy; V1-006 double-tap start/stop UX; V1-007/V1-011 modal stacking/order; V1B-006 self-timer cancel UX; V1B-010 abort-after-close token policy.
7c. **Batch 12 skipped needs-owner**: B1-003 (1:1 DIP vs device-pixel zoom semantics), B1-005 (pinch-to-zoom UX), B1-016 (accessibility scope). B1-004 was already fixed by batch 9 A2-010.
7d. **Batch 13 skipped needs-owner**: B2-002 (Cancel/prefs immediate-save semantics), B2-003 (settings debounce timing; dup V1-005), B2-006 partly (accessibility), B2-008 (12-language localization content), B2-009 (modal ordering; dup V1-011), B2-013 (cross-process settings merge), B3-003 (tablet gallery presentation), B3-005 (viewer keyboard/a11y scope). B2-001 was already fixed by batch 10.
7e. **Batch 6 skipped needs-owner**: E1-020 multiple SettingsService instances overwrite each other. User pre-made policy is "last-writer-wins with reload", but a safe implementation needs per-instance baseline/delta tracking plus a cross-process lock (M/risky; 72 Save call sites) and was not attempted.
7f. **Batch 5 skipped needs-owner**: IE-002 / IE-003 (UI warning channel for catalog/settings save failures), IE-006 (export metadata warning surface), IE-007 / IE-011 / IE-012 / IE-013 / IE-018 (Rust/native ABI changes; IE-018 needs warn-vs-fail choice). Logging policy was pre-made: rolling app logs with 14-day retention in the AppData logs directory; implemented (AppLog).
8. **Remaining pre-made decision points** from 60_rejected_and_open_questions.md (mask canonical space, logging policy, settings merge, virtualization, god-object split, vendored upstream, release pipeline ownership, signing, translation) - not yet applied because batches 4/5/6/9/10/11/12/13/14/3/7/19 were not reached.
9. **Key rotation**: old private key is still in git history (files that depended on it: Fujify/Services/LicenseService.cs and Fujify.Tests/LicensingAndTierGatingTests.cs). Rotation 1154c28 retired it; no legacy offline keys were issued; website FUJI- keys/account licences unaffected. New private key is outside the repo at C:/Users/isisk/.fujifier-license-signing/fujifier-license-signing-private-key.xml (user-only ACL). Do not rewrite history as a substitute; if the repo becomes public, purge history separately.

## Suspicious / noticed

- Reviewer-process issues: one diff-review subagent failed with HTTP 502 and was retried successfully; one implementer briefly applied five test edits via a relative path to the main tree and immediately reverted them; main tracked status was verified clean after each batch.
- Batch comments recorded in PROGRESS: W1 test portability notes; batch 2 FileProvider narrowed roots may break Lightroom share for outside-Documents paths; ProcessRunner pipe drain after direct exit still unbounded; SerializeCube cap chars not bytes; staging perms when /tmp is foreign-owned; batch 8 WriteImageQuality null `propBag` guard; HEIF multi-extent/external dref; batch 16 schema snapshot drift and hardware-sensitive asserts; batch 17 several silent skips remain, 30s timing budget may flake.
- W1 hashes now include code that could affect byte identity? All six hashes stayed unchanged after every batch.
- Test suite changes (batch 16/17) need a fresh full walkthrough; headless-only. Manual visual checks listed below remain.

## How to promote / revert

Fast-forward master to integration (run only when the working tree is clean; current master is `1154c28`):

```powershell
git -C D:/Users/isisk/Documents/Dev/FujifyNET status --porcelain --untracked-files=no   # must be empty
git -C D:/Users/isisk/Documents/Dev/FujifyNET merge --ff-only overnight/integration
```

Revert one batch by its tag (revert later batches first to avoid conflicts; `-m 1` selects the integration parent of the no-ff merge):

```powershell
git -C D:/Users/isisk/Documents/Dev/FujifyNET revert -m 1 overnight/batch-2
# tags: overnight/batch-W1, overnight/batch-2, overnight/batch-16, overnight/batch-17, overnight/batch-8
```

## Manual visual/test checklist (Nikon-Z6.NEF first)

- W1: rotate 90° + horizontal flip in preview and export (check both odd-step flip cases); vectorscope on a normal saturated frame (no longer only grey); radial mask on a 3:2 frame; minimap/warm viewport during a photo switch; re-convert same DNG twice with backup ON (existing XORIG byte-identical, new timestamped backup). Also verify WebP/AVIF? no - use existing export formats.
- Batch 2: trash a file from a path containing a quote/backslash on macOS; import an XMP LUT with grid 65 and with a 256-grid (reject, no OOM); import deeply nested .lrtemplate; convert from a path with quotes/backslashes (no argument injection); verify Android auto-backup skips settings.json and FileProvider sharing still works for camera/converted files; share/Lightroom path outside Documents; Unix staging permissions.
- Batch 16/17: run the edited tests on a clean checkout with test_files absent/present; confirm no real `%AppData%/Fujifier` writes (settings/logs); recheck `ContextMenuAndCommandLineTests` does not touch the installed machine's registry (H2-004 not fixed - avoid on installed machine); watch for 30s timing-budget flake.
- Batch 8: export Ultra HDR from a red/blue frame, inspect gain map; JPEG ICC embedded full profile; HEIC export via external tool with noisy stderr; WIC HEIC quality; HEIF Exif on idat item; dense-bin vectorscope.

7g. **Batch 11 skipped needs-owner**: IP-002 virtualization decision (60 Q8); IP-004 duplicate A1-013 (owner); IP-005 needs ownership/render redesign; IP-010 mask revision redesign; IP-006 Rust/native. E1-027 fixed after review fix.
7h. **Batch 14 review comments (non-blocking)**: DNG writers can race (no exclusive lock); atomic replace loses attributes/hardlinks; Warning not shown in UI; old appended DNG data still grows; some non-cited uint patterns remain; MetadataService fallback untouched (Batch 11 carve-out).

7i. **Batch 3 skipped needs-owner**: C1-005 (honour request flags vs document/remove); C1-006 (preview cancellation; Rust + design); IR-003/IR-004 (bitmap retirement strategy); IR-005 (VM teardown ownership / IAsyncDisposable).

7j. **Batch 7 skipped needs-owner/Rust**: C2-003+IA-002 (Dispose waiting on _renderLock), IA-001 (render lease ownership), C2-005 (budget policy), D1-001, D1-002 Rust half, D1-003, D1-005, D1-006.

## Pending queue at session end

All queue batches processed. Outstanding needs-owner/deferred items only. Batch 9 review comments to consider before relying on A1-010/A1-011 tests: the A1-010 clamp is a behavioural no-op and its test passes pre-fix (needs a property notification if the symptom is a displayed -2); IsComparingOriginal stays true after a compare failure; the neutral compare render lost its IsRendering busy state; the new test class ctor re-implements AvaloniaTestHost; reference/compare share one generation counter; a decode cancellation catch still leaks openImage; a draft CTS Cancel/Dispose race. Batch 10 review comments: V1B-003 teardown still has fire-and-forget Dispose/DrainAsync no timeout and late-enqueue hang; V1B-004 may save a stale WB Kelvin under Auto WB; V1B-008 exception path; V1B-001 capture uses dedicated renderer but engine LUT paths still live; V1-001 reservation is per-MainViewModel only.
 Batch 12 review comments: pan-only matrices can lag the brush cursor ring at a clamped edge; ColorWheel bitmap leak if Lock/Marshal.Copy throws; positive text-input guard branch untested; Equals without GetHashCode; cursor cache UI-thread only; several UI-only fixes rely on static review.
Batch 13 review comments: MainView lifecycle coverage is static after the thread fix; duplicated TapMovementTolerance; unformatted placeholder template cosmetic; disposed-bitmap assumption; Avalonia thread-affinity risk in two new test classes; gesture-test nits.
 Batch 6 review comments: E1-031 has no order-specific regression test; OfflineTokenExpires not cleared after definitive rejection; directory fsync/.bak durability not covered; tolerant recovery is per top-level property; no-UI Dialog test assumes Application.Current==null; save test is not a durability proof.
 Batch 5 review comments: AppLog.Redact lacks RegexOptions.CultureInvariant (tr-TR misses API_KEY/AUTHORIZATION/BASIC); cookie/session/URL-userinfo redaction gaps; multi-instance append loss and racy length check; prune failure swallowed; HttpClient timeout now OCE; shared error-field race; eager native version loads; failure details hidden in some post-export modes; Hijri regex test weakness; log file permissions; several fixed rows lack dedicated tests; mobile edits unverified.
 Batch 4 review comments: projective mask maps are first-order (Jacobian at center/one brush radius; exact for affine quarter turns); native-backed tests early-return without native/test RAW; LocalMaskEnhancements allocation assert can flake; overlay clamp and MaxMasks=16 applied.
 Batch 19 review comments: TESTING.md disk arithmetic mismatch; stale pixel-format comment; trailing whitespace; stale OkLabColorMath summary; dead render_gpu binaries remain committed; AppInfo uses AssemblyVersion; 12 rows deferred. Batch 11 comments: XMP cache overflow clear-all/same-tick miss; 5000-file cap silent to user; WaitAsync ODE window; no export byte-exact assertion; no symlink-file retention test. Batch 14 comments as above. Batch 3 review comments: overlapping export generation clobber; ReleaseRetouchSourceForImage gated sync; Capabilities/NativeHandle gate-block; viewport NativeHandle escape not lease-protected; ProbeSize release outside gate; test fidelity changes. Batch 7 review comments: IA-004 IsRendering save/restore race; concurrent detection commands; generation read order; catch scope around SetView/Render; Fail waits for render lock and gate-held render can block UI; scratch pool retention; Study timing includes render; coverage gaps.

## Owner-decision implementation phase

The user accepted all owner-choice recommendations on 2026-12-16 and authorised starting the work in the order: **lifetime and ABI batches → UX → CI/release → flagged follow-ups**.

### Lifetime L3 (accepted decisions) — merged 22:55

- **C2-003 / IA-002** non-blocking viewport Dispose (cancel/detach, deferred handle release via TeardownTask; ReplaceActiveImages chains it); **C2-005** single oversized viewport slot allowed as sole resident (logged once); **C1-005** unused request flags removed and documented. C1-006 deferred.
- Source `7cf4910`, merge `1667f94`, tag `owner/lifetime-l3` -> `dca9739`; dry-check exit 0, tree `139799da...`. 28 files +362/-107.
- Gate: Debug 0 warnings, 18 changed Fast/Native/Slow classes exit 0 (184.9 s) + changed Study class exit 0 (43.5 s), SMOKE 135/135 exit 0 (283.9 s), Native TRX 44/44, byte identity 6/6; independent review PASS WITH COMMENTS.
- Review comments: TeardownTask/concurrent-Dispose edge cases; teardown TCS in finally even if Destroy throws; detach discards teardown task; stale comments; AppLog.Warn under render lock; test sync context not restored; LENS_MAINTENANCE leftover flag references.

### Lifetime L2 (accepted decisions) — merged 23:54

- **IR-003 / IR-004** bitmap retirement via new `BitmapRetiree`: Background dispatcher turn, owner rechecks, dedupe; routes previews/ROI/scope, caches, panes, scope slots, drag pool, film thumbnails, retouch source after rebind. New BitmapRetirementTests 12 tests; DisposeAll ready for L1.
- Source `50daf9b`, merge `b5a4409`, tag `owner/lifetime-l2` -> `7c3326c`; dry-check exit 0, tree `7c04591b...`. 5 files, 3 commits.
- Gate: Debug 0 warnings, 15 changed/related classes exit 0 (49.4 s), SMOKE 136/136 exit 0 (338.6 s), Native TRX 44/44, byte identity 6/6; independent review PASS WITH COMMENTS.
- Comments: retouch source background reader race; missed `_cachedGradedBitmap = null` retire; custom LUT thumbnails clear unretired; DisposeAll requires owners cleared; presentation guarantee approximate; test gaps.
### Additive ABI v10 (accepted decisions) — merged 00:06 (17 Dec)

- **IE-013** cancel by hook flag, not text; **IE-007** lensfun -2/-3/-4 skip statuses + C# StatusMessage warning; **IE-011/D1-005** concise panic notice; **D1-003** checked flush/sync_all with partial-file cleanup; **D1-002** `gc_debug_finish` byte lengths. **ABI 9→10** lockstep incl. C#, tests/source pins, CI script + workflow greps, docs, fingerprint/snapshot. Guard tests added. IE-012/D1-001/D1-006 not in accepted scope.
- Source `253ad7c`, merge `e012024`, tag `owner/abi-v10` -> `b1d64d4`; dry-check exit 0, tree `daaaa2f4...`. 22 files, 2 commits; four rebuilt tracked dnglab_ffi binaries included; greycard dll local only, fingerprint fc4c0037.
- Gate: cargo tests (dnglab 3; greycard 99 + patch 27), verify fingerprint PASS, snapshot 742 files, Debug 0 warnings, 12 targeted classes exit 0, branch SMOKE 135/135, post-merge integration SMOKE 136/136 exit 0 (306.4 s), Native TRX 44/44, byte identity 6/6; independent review PASS WITH COMMENTS.
- Comments: panic unhook stderr write could panic; win-arm64 DLL unstripped (12.24 MB); retry flush error masked; cosmetic warning text; zero-amount -3 warning; sync_all failure deletes otherwise valid DNG on unsupported FS.

### Lifetime L1 (accepted decisions) — merged 01:25 (17 Dec)

- **H2-002 / H2B-002 / A1-014 / IR-005** view-model disposal: `PhotoEditorViewModel : IAsyncDisposable`, idempotent teardown chaining viewport teardown, draining tasks, releasing images/bitmaps, disposing the engine last; ctor seam no longer double-creates an engine; `MainViewModel : IAsyncDisposable` detaches events, disposes editor, clears Instance; MainWindow/Program shutdown wiring. ViewModelLifetimeTests 7 tests.
- Source `1f59695`, merge `05f0b5b`, tag `owner/lifetime-l1` -> `4c22010`; dry-check exit 0, tree `e1b5882d...`. 8 files, 3 commits.
- Gate: Debug 0 warnings, 36 changed/related classes exit 0, first smoke had only environmental missing native DLL (fixed by Release rebuild), rerun SMOKE 137/137 exit 0 (272.8 s), post-merge integration SMOKE 137/137 exit 0 (319.3 s), Native TRX 44/44, byte identity 6/6; independent review PASS WITH COMMENTS.
- Comments: scope CTS not cancelled; untracked render can ensure viewport after dispose; import semaphore/processing task shutdown race; AttachEvents visibility; OSShutdown/MainWindow close edge cases; App static roots remain; existing 42/79 test VM sites still undisposed (H2-002 leak not fully closed); test robustness. Deviations: camera/semaphore gates not disposed, no mobile exit hook, no test-site migration.

### UX1 (accepted decisions) — merged 02:37 (17 Dec)

- Debounced settings (400 ms timer, flush on close/focus/suspend); Preferences Close = PersistAll (no revert); one SettingsService.Shared in-process; UserAlerts + WarningToastHost for settings/catalog/export-metadata save failures; catalog debounce 1500 ms, flush on close/mobile suspend.
- Source `3a43003`, merge `16c64f4`, tag `owner/ux1` -> `8a957b9`; dry-check exit 0, tree `0fef6897...`. 39 files, 3 commits.
- Gate: Debug 0 warnings, 17 targeted classes, full SMOKE 138/138 exit 0 (557.3 s), byte identity 6/6; independent review PASS WITH COMMENTS.
- Comments: toast below modal/panel z-order; catalog save race with debounce; non-zero ExifTool exit not warned; OS close flush doesn't PersistAll; UI-thread test order dependence; global Shared test isolation; SaveFailed no production subscriber; alerts before host attach suppressed; redundant flushes; iOS suspend guard.

### Vendored D6-002 (accepted, live path only) — merged 02:42 (17 Dec)

- New patch 0027 validates lensfun cropfactor/focal/calibration/ratios and LCP crop/aspect/scales; fingerprint 9f3e346a/snapshot 743 updated; ABI stays 10. D11B-002 (scopes key) and D5-001 (DNG preview allocation) are latent -> deferred per owner's only-live-paths condition.
- Source `cbb259f`, merge `b91f689`, tag `owner/vendor-d6` -> `6613821`; dry-check exit 0, tree `768162c9...`. 12 files, 1 commit.
- Gate: 54 greycard-lens tests; greycard_ffi 100 passed/2 ignored + patch_regression 28; lens snapshot counts unchanged; 8 targeted classes exit 0; SMOKE 137/137 (318.4 s); byte identity 6/6; independent review PASS WITH COMMENTS.
- Comments: LCP parse still accepts some non-finite dims/factor; unreachable crop_factor fallback; brittle fixture equalities; pre-existing greycard-viewport test target compile break (unrelated).

### UX2 (accepted decisions) — merged 03:55 (17 Dec)

- B1-003 device-pixel zoom, B1-005 pinch; A1-004 Ultra HDR format gating + effective export settings; A1-008 remove dead inspector state; A1-009 honor full-res preview toggle; A1-010 sharpness clamp notify; V1B-004 Auto WB Kelvin; A2-009 leading Subtract promotion; A2-007 rename undo; A2-002 retouch double-buffer.
- Review failed once on Ultra HDR + preserved 2048/P3 causing export throw; fix 4e64ee2 forces effective 0/Srgb in BuildExportSettings and preserves user choices; re-review PASS WITH COMMENTS. Also fixed pinch re-anchor, zoom ceiling direction, ROI/retouch proxy gates, swap guards, rename undo ids.
- Source `4e64ee2`, merge `052df63`, tag `owner/ux2` -> `f060e06`; dry-check exit 0, tree `e3294326...`. 14 files, 10 commits, +833/-93.
- Gate: Debug 0, 12 affected classes exit 0, SMOKE 138/138 exit 0 (317.3 s), post-merge integration SMOKE 138/138 (341.7 s) + Native TRX 44/44, byte identity 6/6.
- Comments: S40 retouch path full raw vs Proxy label; ReleaseRetouchSource UI gate; in-flight retouch source reassign; pinch test manual only; Ultra HDR settings tested not export.

### Follow-up NEW-XT4-SEAM — merged 04:56 (17 Dec)

- Bisect showed the 0.0084 record predates lens mapping; test now uses lens-off ApplyEditWithoutLens with strict mean<0.5 for both rows; re-measured D60 0.0463 / X-T4 0.0176; S27_CROP.md corrected. Source `2d32e2c`, merge `720344c`, tag `owner/xt4-seam` -> `ba6f594`, dry tree `1179360d...`. 1 commit, 2 files. Gate: 2 classes + byte 6/6, review PASS WITH COMMENTS.

### UX3 (accepted decisions) — merged 05:03 (17 Dec)

- V1-006 start-only Process + Cancel button; V1B-006 self-timer cancellable on second tap/stop/pause; V1-007/V1-011/B2-009 modal queue; B3-003 tablet gallery; accessibility baseline (63 names on icon-only buttons, viewer prev/next + keyboard paging, static XAML test).
- Source `163714b`, merge `18d3138`, tag `owner/ux3` -> `97bef595...`, dry tree `15d0bc06...`. 16 files, 3 commits +629/-141.
- Gate: Debug 0, 13 affected classes, SMOKE 139/139 (305.1 s; post-merge 330.9 s), Native 44/44, byte 6/6; independent review PASS WITH COMMENTS.
- Comments: queue advancement only CloseModal; posted-show race; CloseModal license instance; English-only a11y names; partial XAML test; CancelButtonContent language change; rapid third shutter; ad still between summary/cooldown. Deviations: six view files only, no new loc keys, queue only summary/cooldown.

### UX4 (accepted decisions) — merged 05:55 (17 Dec)

- IP-002 virtualization: all five photo grids now ItemsRepeater + UniformGridLayout (filmstrip horizontal StackLayout). Deviation: added official Avalonia.Controls.ItemsRepeater 12.0.0 NuGet package because ItemsRepeater is not in Avalonia 12.1.2 core.
- Source `2a8137b`, merge `67f61ec`, tag `owner/ux4` -> `0a0eb24`, dry tree `81c3c6fb...`. 9 files, 5 commits +170/-50.
- Gate: Debug 0, 10 affected classes, SMOKE 140/140 (304.8 s), Native 44/44, byte 6/6; review PASS WITH COMMENTS.
- Comments: gallery MinItemHeight 112 may clip ~120 tile; sizing changes; static-only tests; package semver assumption; scroll anchoring; manual visual check needed.

### Installer trust (accepted, fail closed) — merged 06:26 (17 Dec)

- Own-domain HTTPS manifest + strict parser/limits; mandatory SHA-256 + streaming/size checks; random temp dir/stale cleanup. Seam-based verification: Windows WinVerifyTrust + signer cert SHA-256 pin, macOS codesign/spctl/stapler + TeamID pin; archives/Linux reveal only; exit only when Launched; dialog and 12-language strings; generator + docs/UPDATE_TRUST.md; 60 UpdateTrustTests.
- Source `7cea1f5`, merge `b40b61f`, tag `owner/installer-trust` -> `463c49f`, dry tree `a3d6d5f0...`; 30 files, +3028/-262.
- Gate: Debug 0, 8 affected classes exit 0, SMOKE 140/140 (295.9 s), Native 44/44, byte6/6; review PASS WITH COMMENTS.
- Comments: temp dir permissions, final-hash TOCTOU, signer extraction/WinVerifyTrust dual-signature nuance, evaluator default arm, ParseVersion negatives, macOS hardening, generator limit divergence. Owner-blocked: manifest hosting, Windows cert/publisher pin, Apple cert/TeamID (empty pins block launch by design).

### Follow-up Android FileProvider sharing — merged 07:35 (17 Dec)

- Narrow roots kept; FileSharePreparation (served-root predicate, collision-safe copy, age/size cleanup with 10-min min-age) + MainActivity share preparation for all 4 sites; failure Toast; camera fallback Documents; live-list snapshot; 19 tests. Source `a66c62a`, merge `45d08b8`, tag `owner/fileprovider-share` -> `0865df1`, dry tree `1794dfea...`. 7 files, +1244/-168.
- Gate: core + Android Debug 0 warnings; 8 targeted classes exit0; SMOKE 141/141 (316.4s); post-fix targeted 8 classes exit0; byte6/6. Review PASS after min-age floor fix; remaining comments retention heuristic/10min edge, minor race, English-only new key, device verification manual.

### Release pipeline non-signing fixes (accepted) — merged 08:11 (17 Dec)

- Single version source in Directory.Build.props (2.2.1/11/6), scripts/projects/workflow derive, VersionSingleSourceTests; GreyCard required Windows/Linux/Apple jobs with artifact paths + desktop abi10 fingerprint self-test + iOS symbol + Android tag fail-closed; local packaging guards; SHA-pinned actions, permissions contents:read, dependabot, WorkflowHygieneTests. Source `982f470`, merge `01b9259`, tag `owner/release-pipeline` -> `ab40541`, dry tree `f4db60c2...`; 23 files +894/-128, 3 commits.
- Review FAIL->fix PASS: Windows WinExe self-test & invocation did not wait and $LASTEXITCODE unset -> Start-Process -Wait -PassThru + guard; iOS artifact copies only .a; version guard excludes Directory.Packages.props.
- Gate: 8 affected classes, SMOKE 143/143 branch (303.2 s), post-merge 144/144 (322.4 s), Native 44/44, byte 6/6, Debug 0.
- Owner-blocked: branch protection/release publishing; no Android GreyCard CI build job (cargo-ndk owner decision), artifact retention 14d, heads continue-on-error, CI test job still bypasses run-tests-batched.
### Accepted follow-on work — merged 08:57–09:36 (17 Dec)

- **IX-001 first slice** (owner/refactor-export): Export moved to PhotoEditorViewModel.Export.cs; same partial, no behavior change. Source 85d5d72, merge 2cfcf7d, tag 2693b7d. Remaining: Sections/Retouch/Masking and class extraction.
- **H2-004 registry isolation** (owner/registry-isolation): IRegistryProvider + Win32/InMemory providers; tests use fake; 56 accesses routed. Source 13c9c84, merge 7062261, tag 6d92701. PASS WITH COMMENTS.
- **F-005/F-007 signing policy** (owner/signing-policy): Android secrets fail closed/named debug-signed/cert guard; macOS Developer ID inside-out signing + entitlements allow-jit + notary/stapler, no --deep, no || true; unsigned labeled; upload guards. Source b4bfb3d, merge 7664913, tag 5fd908f. PASS after entitlements HIGH fix. Owner-blocked: certificates/secrets.
- **G-001/B2-008 translations** (owner/translations): 2230 machine entries across 11 locales, all keys resolved, review manifest + MT badges + localized tooltip, README pending-review wording; source de79042, merge a574915, tag 2dddbb0. PASS after tooltip/test fixes. Full gate to follow.
### H1-004 loud skips — merged 10:54 (17 Dec)

- TestRequirements helper + counted skip ledger; FUJIFY_REQUIRE_NATIVE=1 fails missing native (not skip); 355 guard sites converted; runner aggregate + SkipCount CSV; TestRequirementsTests 11. First review FAIL on bulk Path test_files regression, fixed 6344b4e; PASS. Source 6344b4e, merge c066ada, tag owner/loud-skips -> cf9fdd5; 78 files +1132/-755. Gate: 146 branch / 147 merged SMOKE all exit 0, 15 skip ledger checks on merged with local fixtures, Native 44/44. CI strict switch pending H2B-001 native build.

### H2-005/H2-006/H2B-001 fixtures and native CI — merged 12:24 (17 Dec)

- 3 CC0 RAW samples committed under test_files (D60 8.59MB, X-T4 26.97MB, Z6 25.99MB; hashes match raw.pixls.us CC0 rows), provenance README, binary gitattributes, provenance tests; skip ledger 77->27. Source af08f24, merge 1e8b1cb, tag owner/fixtures-ci -> 5c7b6c4. 8 commits, 11 files +256/-21 + 61.5MB.
- CI test-and-desktop now builds Fotufilm+Spektrafilm (and existing GreyCard artifact), asserts native set, enables FUJIFY_REQUIRE_NATIVE=1, runs batched runner Fast,Native,Slow with 30-min timeout and per-class TRX upload. Strict runner now exits 1 if any native skip remains. Review PASS after follow-up. Gate: post-merge strict 161/161 exit0, 27 fixture/platform/GPU skips, no native skip; byte 6/6. CI itself not executed locally.
### IX-001 further slices — merged 13:11 (17 Dec)

- Sections split, Retouch split, mask item VMs/CopySettingsMask/MaskingRender own files, export notification cleanup. 6 commits, 12 files +1641/-1461; source a35c613, merge 0c62cd1, tag owner/refactor-slices -> 1d8d3f2. Review PASS WITH COMMENTS (cosmetic EOF braces, stale doc name). Affected 10 classes + byte identity green. Class-level extraction continues to be deferred; this remains incremental progress, not complete god-object dissolution.
### Final gate after IX-001 slices — 13:36 (17 Dec)

- Strict Fast+Native+Slow after merge: 161/161 classes exit 0, 27 fixture/platform/GPU skips, 0 native skips (owner-refactor2-final-strict.csv). Native TRX 44/44. Debug/Release 0 warnings; byte 6/6; dry-check exit 0; main clean at 1154c28.
- Remaining accepted direction: class-level IX-001 extraction beyond mechanical slices (main partial 6795 lines, Masking 1166); all other accepted decisions merged, plus owner-blocked certificates/manifest/branch protection/Android GreyCard CI.
### IX-001 Export controller extraction — merged 14:22 (17 Dec)

- First class-level split: EditorExportController (927 lines, 13-member host interface) owns export state/settings/commands/operations; VM export partial is 257 lines of forwarders; main 6797. 3 files +1061/-769; source 541cc8b, merge 1870cdb, tag owner/export-controller -> f678d3d; review PASS. 7 export classes exit0; byte6. Remaining Sections/Retouch/Masking class-level extraction.
Post-merge strict gate after Export controller: 161/161 classes exit 0, 27 fixture/platform/GPU skips, no native skips.

### IX-001 Sections controller extraction — merged 15:19 (17 Dec)

- EditorSectionsController (764 lines, 18-member host interface) owns accordion/inspector/mobile layout/tab state, 11 commands and notification helpers; Sections.cs 344→232, MobileLayout 407→132 forwarders, main 6785. 4 files +947/-582; source 1b7283d, merge d37f858, tag owner/sections-controller -> cf7666f; review PASS WITH COMMENTS (surface/forwarder notes). Targeted 12 classes exit0; byte6. Remaining: Retouch, Masking.
Post-merge strict gate after Sections controller: 161/161 classes exit 0, 27 fixture/platform/GPU skips, no native skips.

### IX-001 Retouch controller extraction — merged 16:06 (17 Dec)

- EditorRetouchController 360 lines (17-member host) owns heal/red-eye tool state/commands; RetouchRegionMath 248 pure region helpers; Retouch.cs 487→285, RetouchAndBlur 393→246; RetouchRender unchanged. 6 files +713/-452; source 3cc67c6, merge 478cc03, tag owner/retouch-controller -> 4f2e462. Review PASS WITH COMMENTS. 10 targeted classes exit0; byte6. Remaining: Masking.

### IX-001 Masking controller extraction — merged 16:46 (17 Dec)

- EditorMaskController 1087 lines (19-member host) owns mask editing state/commands; Masking.cs 1166→540 forwarders/host/geometry; main 6789; MaskingRender 264 untouched. 3 files +1294/-831; source 8f89975, merge 4b60d4b, tag owner/masking-controller -> 499912e. Review PASS WITH COMMENTS. Targeted 14 classes exit0; byte6. With Export/Sections/Retouch/Masking controllers all present, the four named IX-001 class-level slices are complete.
Final strict gate after Masking controller: 161/161 classes exit 0, 27 fixture/platform/GPU skips, no native skips; Native TRX 44/44; byte 6/6; dry-check exit 0.
