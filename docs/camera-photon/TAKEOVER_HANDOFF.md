# Fujifier Camera Workstream — Takeover Handoff

_Last updated 2026-12-14. Supersedes conversation context for a new (DeepSeek) orchestrator agent._

## 0. How to use this file
Read this, verify the live repo state (it changes constantly), then continue the roadmap in §7 using the
conventions in §2. Do not rename anything ("Fujify" in code/folders, product "Fujifier").

## 1. Project
Fujifier: unreleased RAW editor + camera app. C#/.NET 11, Avalonia 12.2.2, Android + iOS, Rust FFI. GPL-3.0-or-later.
Repo `D:/Users/isisk/Documents/Dev/FujifyNET`, branch `master`. Editor = vendored GreyCard engine. Camera
workstream ports Photon Camera (pinned `v1.29.2.3 / 666fb29`, read-only copy at
`D:/Users/isisk/Documents/Dev/PhotonCamera-main`). One solution `FujifyNET.sln`. Nested `AGENTS.md` files exist
(root, Fujify/, Fujify.Android/, Fujify.iOS/, Fujify.Tests/, Fujify/Services/PhotoEditor/, Fujify/Services/Camera,
native/) — read the relevant one before editing.

## 2. Working method (user-set; must be followed)
- **Orchestrator writes single-agent prompts** (NO subagents — user ended sub-orchestrator mode to save tokens).
  Each side task: own worktree + branch from **CURRENT master**, implement, **self-fix small in-scope errors**,
  **self-merge on green** (no separate merge-and-gate). Master MOVES constantly (concurrent editor agents).
- **Tiered tests:** per change = changed/new classes + direct dependents + **`GreyCardByteIdentityTests` (6/6,
  six SHA-256 hashes UNCHANGED; current baseline `f8f006eb…`; test was renamed from
  DefaultEngine/FujifyEngineByteIdentity)** fast smoke. **Full gate** `pwsh scripts/run-tests-batched.ps1 -All`
  (canonical per-class; NOT single-process `dotnet test --filter Category=Fast`) ONLY at milestones. 11
  `[Fact(Skip)]` visual-inspection tests stay skipped.
- **Guardrails:** never push; never merge on red; never weaken/delete/skip tests; keep
  `PhotoEditorViewModel*.cs` / `PhotoEditorView.axaml` untouched unless a task scopes it; do not change the
  Fujifier/composite render math when adding engines; never commit binaries; no secrets; localize all 12
  languages; no version bumps; leave `PROJECT_HANDOFF.md`, `cpde_review.txt`, `fuji_samples/` untouched.
- **Git discipline:** verify tip before merge; 3-way merge retaining concurrent files; re-run smoke if master
  moved mid-run; dry-check `git merge-tree --write-tree --name-only wip/engine-switch master`. Destructive git
  (`worktree remove`, `branch -D`, reset) may be **blocked by the sandbox classifier in auto mode** → give the
  user PowerShell commands to run instead (§11).
- **Expensive decisions** (licence, architecture, data format) go to the user first. **Device/visual features are
  verified only by the user on a phone** — never claim a camera feature works before that.
- **Verify every side-agent report against the code** — this repeatedly caught real gaps (CameraOnlyFields red,
  stale ABI-version asserts, stale greycard manifest, broken Android head, atlas transposition).

## 3. Live state (verify; snapshot 2026-12-14)
- Mirror of master here used tip `3e87653` (gallery UX pass, feat `2fea508` on `a47b8f9`); before it
  `5a59ea3` (three-way flash + portrait preview below the top bar, feats `cd4770e`/`31ba65c` on `ebbf9b5`),
  `9bb4af4` (preview dither), `e643ed4` (portrait preview + look persistence), `5bc5cea` (recipe drawer),
  `af4ceb2` (Spektrafilm milestone gate), S7 `34e7a71`, S6 `8060027`/`98d7f15`, S5 `256377e`/`9cb9413`.
  The full `-All` gate is green (§7 item 3); the camera UI, banding fix, flash modes and gallery UX are
  code-complete, so every remaining camera item needs the owner's phone check. Concurrent viewport/review
  worktrees are not mine — leave them.
- Canonical byte-identity test: `Fujify.Tests/GreyCardByteIdentityTests.cs` (baseline `f8f006eb…`). Keep 6/6.
- Untracked-but-protected in main tree: `PROJECT_HANDOFF.md`, `cpde_review.txt`, `fuji_samples/`; user tooling
  `scripts/build-android-signed.cmd` (Debug-key signed Release APK quick action → `dist/Fujifier-android-arm64-
  debugsigned.apk`). `refactor/delete-old-engine` worktree is CRLF-only noise (no real diff) and harmless.

## 4. Completed inventory (all merged to master)
Editor (GreyCard) earlier: C0 provenance audit (GREEN/RED/AMBER of Photon), C1 attribution +
`docs/camera-photon/PORT_PLAN.md`, C2a additive camera recipe fields + `CameraOnlyFields`, C2b
`PhotonRecipeMapper`, C3a PNG-HALD / C3b XMP LUT import, C4a–e + C4fg engine-branched effect parity (contrast
sigmoid, 3-way grading, LCH/skin, flash, sRGB sharpness, soft-light, **Local Laplacian H/S** via
`CameraLocalTone`), C4-core milestone gate.
Camera: C6 burst+LUT (capture contract, grading processor, hold-to-burst UI + gallery). Big **camera UX
overhaul A–H** (shell modal + settings link, Photo/Video sliding mode, level sign, lifecycle recovery [lock/steal/
resume → re-open Camera2], in-app gallery [viewer/pinch/share/open-RAW], settings hub [camera section, LUT/recipe
manager, video settings, shooting settings], pinch-zoom perf, landscape HUD). Phase-1 device fixes (gallery
insets/viewer/back-to-camera, front-lens switch serialization, landscape/level/viewfinder). Camera recipe
drawer unified (`59e681a`/`5bc5cea`): one foldable CAMERA FILM RECIPE header, engine controls (Fotufilm
catalogue, Spektrafilm paper + tuning) live in the drawer, the Fujifier look block hides for engine modes,
recipe Reset preserves the engine, discrete pills repaint on click, the duplicate Fotufilm gauge picker is
filtered out, and the portrait chip rail no longer draws a scrollbar. A rotate-layout
landscape was reverted (`c1c31f7`) and then re-landed with fixes (`e91784c`/`c15b4c4` rotate HUD + upright
labels, `df270a0`/`161746a` aspect-fit viewfinder + screen-space vertical LUT rail + vertical top icons +
panel fit, `0058f63`/`d2f1fb3` frame normalised + rail band reserved, gate `03f01bd`): the §7 landscape spec is
implemented in code and only device verification is owed.
Fotufilm (complete, milestone gate GREEN `7d23a40`: 1244 passed/0 failed/11 skipped, native 58/0, Fotufilm native
ran, six hashes unchanged): vendor+licences `015d86a`; C-ABI v2 round-trip `fbebde6`; R3a composer `a181ad0`;
R3b selector+rail+embedded assets `71a9b12`; R3c preview CPU+GL `3b89b97`; R3d capture+burst `25fbea3`; R3e
catalogue controls `5b7a4b4`; milestone unblock `6ae14ba`/`01c65b1`.
Spektrafilm (in progress): S1 foundation `4876351` (vendor GPL-3.0 engine + BSD-3 colour-science + CC BY-SA 4.0
model; NDK `.so` + Windows DLL + stub); S2 `generate()` C-ABI v2 round-trip `9cd53ce` (film+print LUTs 65³ RGBA
linear ProPhoto, 9 graph tables, defaults/keys, 28 embedded SHA-verified `.spkm`); S3 65³ display-LUT composer
`1449fa0`; S4 selector enable + film/paper rail + recipe fields `a176876`/`c07a560`; S5 live preview CPU+GL +
atlas-layout fix `256377e`/`9cb9413`; S6 still+burst capture + shared engine-capture path `9be70ed`/`8060027`,
gate `98d7f15`; S7 named Film/Print/Scan tuning document + catalogue + panel + preview/capture options parity
`5dcab98`/`34e7a71` (gate record in `docs/engine-swap/TESTING.md`).

## 5. Key technical contracts
Camera frames are **display-sRGB BGRA** (YUV BT.601 full / P010 BT.2020 limited). Fujifier path:
`RealTimeFilmPreviewRenderer` bakes a **33³ composite cube** (red-major `((r*n+g)*n+b)*3`) + display stages,
applied CPU + Android GL. Engine engines replace that with a **65³ display-sRGB LUT** (blue-major
`((b*n+g)*n+r)*3`), sampled pointwise; preview + capture share it.
**Engine model** (`RawEditParameters`, additive, JSON-omitted at default): `RenderingEngine {Fujifier(0),
Fotufilm, Spektrafilm}`, `FotufilmStock`, `FotufilmDocument` (JSON), `SpektrafilmFilm`, `SpektrafilmPaper`,
`SpektrafilmOptions` (JSON). **Every new such field must be added to `CameraOnlyFields` in
`RenderEngineControlSupportTests.cs`** or the catalog-coverage test goes red.
**Fotufilm:** linear Rec.2020 in → 3×33³ cubes (exposure/film/paper) → linear Display P3 SDR out. Composer
(`FotufilmPreviewComposer`) bakes pointwise into 65³ display-sRGB. Capture/burst reuse the same LUT
(`FotufilmCaptureRenderer`). Deferred: per-frame scene metering + grain tiles. GL uses trilinear; CPU tetrahedral.
**Spektrafilm:** `spektra_generate(...)` (C-ABI v2) → film LUT + print LUT 65³ RGBA linear ProPhoto clamped [0,1]
(1,098,500 floats each; slot0 film, slot1 print, 2–8 spatial graph) + buffer-size query; input linear ProPhoto
(inputScale film 2.88 / print 1.5; D55 ref / D50 viewing; float64); model `.spkm` 3.2 MB embedded (28 models = 20
films + 8 papers; positives direct-scan no paper; negatives default paper `kodak_portra_endura`). Composer
(`SpektrafilmColorContract`/`SpektrafilmService.TryComposePreviewLut`) composes into 65³ display-sRGB (default
options/gamut only — other gamut algos documented unsupported). Preview router:
`CameraPreviewEngineRouter.TryApply` (Fujifier/Fotufilm/Spektrafilm); GL single generalized "engine LUT only" path
(`uEngineLut`, payload `EngineLutSize/EngineLutDataRgb`). **Atlas packer:** `Pack` is canonical **blue-major**;
`PackCompositeRedMajor` keeps the Fujifier 33³ composite byte-identical — never revert the packer to red-major.

## 6. Licence obligations (keep travelling)
Fotufilm: engine Apache-2.0; 47 profiles **CC BY-SA 4.0** (attribute Fotufilm + link, retain notices, indicate
changes, adaptations CC BY-SA; **commercial OK; rendered photos NOT ShareAlike**; film names are trademarks);
reflectance prior + dataset notices (USGS CC0, rawtoaces Apache-2.0, CC BY 4.0, Halide MIT). Spektrafilm: engine
**GPL-3.0** (compatible), colour-science **BSD-3**, model/data **CC BY-SA 4.0** (Andrea Volpato). All recorded in
root `THIRD_PARTY_NOTICES.md` + `LICENSES/`. **Never** ship extracted third-party assets (MGC/Google,
Hasselblad Phocus `research/phocus_glsl`, Snapseed, Oplus, Apple Depth Pro, brand LUTs) — RED per C0 audit.

## 7. Remaining roadmap
1. ~~**S6 — Spektrafilm capture + burst grading**~~ **DONE** (`9be70ed`, merge `8060027`, gate `98d7f15`):
   stills/bursts grade with the same 65³ Spektrafilm LUT through the generalized engine-capture plumbing
   (`CameraCaptureEngineRouter` + `EngineCaptureRenderer`); DNG stays ungraded, Fujifier/Fotufilm untouched,
   preview↔capture byte parity, 274 camera tests green + GreyCardByteIdentity 6/6 + three builds 0/0.
2. ~~**S7 — Spektrafilm tuning controls**~~ **DONE** (`5dcab98`, merge `34e7a71`): named film[25]/print[15]/
   scan[11] document (`SpektrafilmTuning`), 41-control catalogue, panel, 180 ms recompose, preview⇄capture
   options parity; 50 localization keys × 12 languages. Orchestrator re-run on merged master: `~Camera`
   275/275, narrow tier 125/125 + byte identity 6/6, three builds 0/0 (see note below on the record's
   "436 camera-group" figure, which is a broader union filter).
3. ~~**Spektrafilm milestone full `-All` gate**~~ **DONE** (`af4ceb2`): `pwsh scripts/run-tests-batched.ps1 -All`
   → 148 class runs, 1312 cases, 1301 passed, 0 failed, 11 known visual-inspection skips; Native 60/60 with the
   real FFIs; `GreyCardByteIdentityTests` 6/6 unchanged; three builds 0/0.
4. ~~**Camera UX landscape refinements**~~ **IMPLEMENTED IN CODE — DEVICE VERIFICATION OWED.** Keep this spec as
   the device checklist: scene upright; portrait layout rotated 90° CCW; labels counter-rotated upright
   **except** Photo/Video switch + shutter; LUT rail vertical, screen-space scroller following the finger and
   outside the rotation; top icons vertical; viewfinder **aspect-fit (no crop)**; Pro/film panels fit. Code:
   `e91784c`/`c15b4c4`, `df270a0`/`161746a`, `0058f63`/`d2f1fb3`, gate `03f01bd`. Do not re-issue the old prompt.
5. **P2d pro controls — audit before building.** EV compensation and manual ISO/shutter already exist
   (`SupportsExposureCompensation`, `ExposureCompensationEv`, `SupportsManualIso/Shutter`, the exposure ruler
   deck at `PhotoCameraView.axaml:623-692`), and Camera2 sets AE lock (`AndroidCameraService.cs:2348`, `:2420`).
   Verify AF lock and any AE/AF-lock UI against the spec and implement only the gaps.
6. **Deferred (tracked):** Fotufilm per-frame metering + grain tiles; GL trilinear↔tetrahedral parity; Spektrafilm
   graph/spatial tables usage; iOS native archives/linking (only Android `.so` built; iOS managed builds 0/0);
   Fotufilm `Reset` returns engine to Fujifier.
7. **P2 MGC reimplementation** (HDRnet/RAISR/Sabre/LTM/denoise from public math; NO extracted assets) — parked;
   additive effects (Bloom/Dispersion/AddedNoise/LowRes/Tonality/Clarity) await independent reimplementation.
8. **Owner device checks owed:** Fotufilm preview/capture/controls; Spektrafilm preview/capture/controls after S6/S7;
   landscape re-test; APK install.

## 8. Traps & lessons
- Add every new camera-only `RawEditParameters` field to `CameraOnlyFields` (recurring catalog red).
- ABI bumps leave stale version asserts (GreyCard viewport ABI-8 → 9) and stale greycard manifests
  (`check-greycard-snapshot.ps1`).
- Single-process Fast leaks SpotView (use per-class gate); retouch render queue flakes under parallel load.
- Worktrees need gitignored inputs: `greycard_ffi.dll`, `fotufilm_ffi.dll`, `spektrafilm_ffi.dll`, `test_files/`.
- Vendored JSON under `* text=auto` → CRLF; pin binary assets `-text` (e.g. `rec2020-reflectance-prior.coeff`).
- `.so`/`.dll` natives are gitignored; rebuild via scripts (`build-greycard-ffi-android.ps1`,
  `build-fotufilm-ffi-android/-windows.ps1`, `build-spektrafilm-ffi-android/-windows.ps1`). Windows test DLLs live
  in `Fujify/libs/win-x64/`.
- Destructive git may be sandbox-classifier-blocked in auto mode → hand the user a PowerShell block.
- Verify reports after merge; concurrent editor agents change master + may rename tests/baselines.
- Roadmap rows go stale: before issuing a prompt for a "remaining" item, run `git log --grep` and read the
  current code. The landscape spec and most of P2d were already implemented on master when §7 still listed
  them as pending (2026-12-14).
- A worktree build produces a **crippled APK**: `Fujify.Android/libs/{arm64-v8a,x86_64}/*.so` for greycard,
  fotufilm and spektrafilm are gitignored, so an APK built in a fresh worktree is ~47.6 MB and has no engine
  native, while the main tree builds ~61.5 MB with all four. Always build the APK in the main tree, or copy
  the `.so` files into the worktree first; check the size before handing a device build over.
- The Android GL viewfinder has **no histogram feed**: `HistLumaPoints` comes only from the CPU frame loop,
  so the histogram overlay is gated by `HasHistogramData` and stays hidden on device until a GL histogram
  exists. (Deferred item — do not "fix" the empty box by showing fake data.)
- Portrait preview is top-aligned and capped above the chrome band (`CameraHudLayout.ComputePreviewRect`), and
  every overlay (frame slot, GPU surface, framing grid) reads that one rect. The grid must stay tied to it.
- Camera engine + look now persist in `CameraSettings` (`RenderingEngine`, stock/film/paper/options, look
  sliders) through `PersistCameraLook`, restored by `ApplyPersistedCameraLook` at camera start.
- Camera preview banding **was** the final 8-bit round-to-nearest (241 levels / 33-run on a 4096-step grey
  gradient), not cube size: 33³ and 65³ both gave 241/33. `CameraPreviewDither` (8×8 Bayer, `floor(v*255 +
  threshold)`, fixed per pixel) is applied at preview 8-bit writes only — CPU via the router's `dither:true`
  and the Android GLSL helpers emitted from the same C# source (main/engine, tone cube/apply/display,
  soft-light). Capture stays undithered (seam SHA `f5f7ad40…`/`7da2734e…`); GL bottom-up `gl_FragCoord.y`
  pairs with CPU top-down `height-1-y`. Do NOT raise cube size to fix banding.
- **Flash bug root cause**: `ConfigureBuilder` set `CaptureRequest.FlashMode = FlashMode.Single` on the
  repeating preview request too → one flash when enabling, then none. Fixed by the three-way
  `CameraFlashMode { Off, Auto, On }`: `CameraFlashPolicy` + `CONTROL_AE_MODE` (`ON_AUTO_FLASH` /
  `ON_ALWAYS_FLASH`) + an AE precapture trigger (1500 ms timeout), NEVER FLASH_MODE.SINGLE. The preview
  repeating request sets AE flash mode but never a one-shot flash. RAW/JPEG bursts resolve Off. Legacy
  `CameraSettings.Flash` bool migrates to `FlashMode = "On"` when true.
- Portrait preview top is now the measured bottom of `CameraHudTopBar` (top band, optional
  `ComputePreviewRect` param default 0) + 8 DIP; the top bar's SizeChanged re-runs the geometry.
- Gallery: arrows removed (swipe only), 200 ms slide via separate outer transform (zoom stays inner),
  one glass bottom action panel (Open in Editor / Share / Delete / Info sheet), glass top bar, full-bleed
  viewer, grid tile MinHeight (no fixed 112 height), 480 ms long-press selection bar with select-all,
  multi-share (`PlatformShareFilesCallback`, Android ActionSendMultiple) and multi-delete
  (`FileTrashHelper`). iOS has no share hook.

## 9. Commands
- Default loop (Fast+Native, per class): `pwsh scripts/run-tests-batched.ps1`; `-Class Name1,Name2` for a
  targeted class run, `-NoBuild` after a build. Do NOT run the whole suite in one `dotnet test` process.
- Full gate (milestones only): `pwsh scripts/run-tests-batched.ps1 -All`
- Focused single class: `dotnet test Fujify.Tests/Fujify.Tests.csproj -c Release --filter "FullyQualifiedName~<Class>" --blame-hang --blame-hang-timeout 2m`
- Builds: core `dotnet build Fujify/Fujify.csproj -c Debug -f net11.0 -r win-x64 --no-self-contained`; Android APK
  via the quick action `scripts/build-android-signed.cmd`; iOS `dotnet build Fujify.iOS -f net11.0-ios -c Release -r ios-arm64 -p:EnableCodeSigning=false`.
