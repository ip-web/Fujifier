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

## Gate log: W1 (1154c28..63dac41)

- Debug win-x64 `Fujify` build: 0 warnings / 0 errors. Release test build: 0 warnings.
- 20 touched classes + MultilingualLocalizationTests + GreyCardByteIdentityTests: all exit 0, 88.1 s wall (`TestResults/overnight-w1-targeted.csv`); six byte-identity hashes unchanged.
- SMOKE `scripts/run-tests-batched.ps1 -Category Fast,Native -NoBuild`: 119 class runs, 0 non-zero exits, 254.8 s (`TestResults/overnight-w1-smoke.csv`).
- Native-category direct TRX check after smoke: 42 total, 42 passed, 0 failed, 0 skipped (`TestResults/trx-w1-native/w1-native.trx`) - native tests executed.
- Mandatory independent diff review: SubQ Savant max, PASS WITH COMMENTS (non-blocking): test portability notes for PathAndStagingSafetyTests on case-sensitive hosts; C4-001 test not exercising m12; old duplicate flip conversion remains in SpotViewContractTests oracle (latent, out of scope); FileTrashHelper double-failure leaves a descriptor-less trash file at very low risk; C2-001 residual check-to-warm window; some path-set OrdinalIgnoreCase left for later; dead line in GreyCardRetouchNativeTests.
- Merge `98841cf36070724f88f3e914348dd0fc1670ba81` into overnight/integration (--no-ff), tag `overnight/batch-W1` -> `20b9871`. Dry-check `git merge-tree --write-tree --name-only wip/engine-switch overnight/integration`: exit 0, tree `5aa93e4c923f9f304c125ff7f37458e8b9af1303`.
- H1-003 owner decisions applied: NoPatches asserts the documented binned-preview gap (max > 2, mean 4.0..6.5; measured 145.0000/5.2509) instead of the invalid max<=2 bound; X-T4 Seam assertion is the owner-approved exception (D60 assertion kept, X-T4 diagnostic only, NEW-XT4-SEAM).

## Decisions applied (provisional)

- W1/H1-003: NoPatches parity bound is invalid; assert documented reduced-path gap. X-T4 seam is real (NEW-XT4-SEAM); the newly added X-T4 bound was removed, all other H1-003 assertions kept. (Owner decision, review docs 72.)

## Needs owner

- **NEW-XT4-SEAM** (new, unfixed): GreyCardCropDevelopTests.Seam_WithoutGlobalStages("Fujifilm-X-T4.RAF") - master 1154c28 and 63dac41: dE00 mean 2.4734, p95 8.1714, max 30.646 over 512x384; S27_CROP.md documented 0.0084. Reproduces on unmodified master; disabling capture sharpen still fails (2.3930/7.9615/29.252; D60 0.0000). Likely needs native crop-path investigation; out of the no-Rust rule. The test now records it without a bound (D60 bound kept).
- W1 diff-review non-blocking comments above (mostly test quality; may fold into test-hygiene batch).

## Budget notes

- Start: 02:38 local. Stop starting new batches with <45 min left (after 10:53 local).
