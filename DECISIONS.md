# DECISIONS

Decisions taken while executing the ColorAndDetail extraction + Area 2 film
effects plan. Each entry records the repo fact, the decision, and why.

## D1 - No repo plan document defines "Area 1", "Area 2" or the ColorAndDetail extraction

`docs/`, `engine-swap/`, `artifacts/` and the history contain no
`part*-implementation.md`, no `artifacts/` folder, and no "Area 1/Area 2"
document (`git log --all -- artifacts/` and a grep for the terms return
nothing). `PROJECT_HANDOFF.md` only lists `PhotoEditorViewModel.ColorAndDetail.cs`
among the VM partials.

**Decision:** the stage definitions in the task prompt are the plan. Repo
conventions fill in the mechanics: a VM concern is extracted verbatim into a
flat `Fujify/ViewModels/PhotoEditorViewModel.<Concern>.cs` partial (precedent
`0c62cd1`, `2cfcf7d`), and standalone helper types may get their own file.
No `DECISIONS.md` existed before this one.

## D2 - The repo already has display-referred diffusion and halation

`docs/engine-swap/S41_OPTICAL_EFFECTS.md` documents the existing optical
finish: `highlight_diffusion`, `halation`, `bleach_bypass`, `fade`, applied on
the encoded display picture in `greycard-render`'s `finish_in_bands` (after the
look table/vignette/output sharpen, before grain). The UI already has
"Highlight Diffusion" and "Halation" sliders.

**Decision:** the new Area 2 effects are a separate, linear-light block with
distinct names and a separate UI group ("Film Effects"). The existing optical
finish is left byte-for-byte untouched (no renames, no re-routing), because
changing it would break S41 parity and the six byte-identity hashes. The final
report calls out the overlap for the maintainer.

## D3 - The repo already has a red/blue white-balance shift

`RawEditParameters.WbShiftRed/WbShiftBlue` (-9..+9, Fujifilm recipe shift) is
folded into a temperature/tint target by `GreyCardEditMapper.WriteWhiteBalance`
and is already in the C# `ViewportEditKeys.DevelopKey`. It has no native field.

**Decision:** the new red/blue crossover is a distinct control (shadow and
highlight amounts, native linear-light stage after global WB), not a second
mapping of `WbShiftRed/Blue`. `WbShiftRed/Blue` keeps its K/tint mapping, so
nothing is double-applied.

## D4 - The C ABI is JSON-based and its version is a lockstep equality handshake

`gc_abi_version()` / `GC_ABI_VERSION` (10) guards the `#[repr(C)]` descriptors
(`GcPreviewDesc`, ...), each carrying `struct_size` + `abi_version`; the check
is equality, and a smaller struct is rejected (`GC_ERR_ABI`). The **edit** is
not a struct: it is UTF-8 JSON through `gc_edit_set_json`. `native/AGENTS.md`
says to bump the Rust and C# ABI constants together, and the edit schema has
its own `VERSION` (10) plus per-field feature levels.

The task asks for "ABI v11 with a new struct field ... and ABI 10 callers keep
working". Under this ABI those two are mutually exclusive: bumping the version
makes every v10 caller fail the equality handshake.

**Decision (follow the repo):** keep `GC_ABI_VERSION = 10`. Realise the
additive change where the edit actually crosses the ABI:

- append a neutral-default `film` block to the edit JSON (old JSON loads
  neutral, new JSON is ignored by old readers),
- add a new capability export `gc_film_effects_capability() -> u32` with a
  matching C# mirror,
- give the block the next edit feature level (21) in `levels.rs`.

This keeps every ABI-10 caller working *unchanged*, which is the stated goal.
A true `GC_ABI_VERSION` bump is recorded as a deferred decision for the
maintainer (it would touch ~22 files, every RID binary and the CI pins).

## D5 - Branch base and topology

- Base: `master` @ `7b922a5` ("merge(platform): checkpoint dotnet11"). It
  contains `94e1074` and the platform-upgrade merges.
- The tag `checkpoint/dotnet11` points at `e8ff56c`, an ancestor of master
  (not the tip); master is the newer checkpoint. Recorded because the task
  named the tag as the base.
- Integration branch `feature/color-detail-area2`, one stage branch per stage,
  each merged `--no-ff` into the integration branch, which is then merged
  `--no-ff` into master and tagged.

## D6 - One reusable worktree instead of one per stage

`D:` has ~6.9 GB free and a checkout plus build output is ~4 GB
(`Fujify.Tests/bin` alone is ~2 GB). Worktrees are therefore created
sequentially under `D:/Users/isisk/Documents/Dev/FujifyNET-<stage>` and
removed after their stage is merged, rather than keeping one per stage.

## D7 - Toolchain

The machine-wide `dotnet` is SDK 10.0.402 and cannot build the repo
(`global.json` pins 11.0.101). The .NET 11 SDK is the user-local install at
`C:\Users\isisk\.dotnet\dotnet.exe`; every build/test command uses it
explicitly.

## D8 - Native changes go through the patch series

The vendored GreyCard tree is GreyCard 0.13.0 + numbered patches, pinned by
`GREYCARD_PIN.md`, `VENDORED_SNAPSHOT.sha256` and `FINGERPRINT.txt`
(`docs/engine-swap/PATCH_REBASE.md`). A native change therefore also adds a
`native/greycard_ffi/patches/00xx-film-effects.patch` and regenerates the
snapshot and fingerprint with the repo scripts. `Fujify/libs/*/greycard_ffi.*`
is git-ignored, so the rebuilt win-x64 DLL is a local build product, not a
committed binary.

## D9 - The Area 2 stage placement

The film effects run in linear light at the start of the display finish
(`finish_pixel_display`, right after `admit`), before the detail bands,
exposure, calibration, Oklab pass, tone and display curve. The glow pre-pass
reads the developed linear `WorkingImage` at half resolution, once per
render, beside the existing S41 optical glow pre-pass (which is
display-referred and was left untouched). A spatial film edit is routed
through the whole-frame finish and cropped afterwards, exactly as S41's
glow is, so a 100 % ROI tile equals the crop of the full render.

## D10 - ABI: no GC_ABI_VERSION bump

See D4. Implemented: the edit's `film` JSON block (feature level 21), the
`gc_film_effects_capability()` export and its C# mirror. A true ABI 11
bump remains a maintainer decision because the repo's handshake is
equality-based and would break ABI 10 callers.

## D11 - WB crossover normalization

The plan specified `gain /= LUMA·gain`, which does not preserve a coloured
pixel's luminance. The implementation normalizes by the pixel's own
gained/source luminance instead, which preserves luminance exactly, composes
exactly (`T(a)T(b)=T(a+b)`) and inverts exactly, as the independent review
verified numerically. The literal form was rejected and the deviation is
documented in `wb_crossover`.

## D12 - Interactive cost and the draft bypass

Measured at 1600x1000 on the 61 MP Sony (CPU finish): neutral 99.6 ms,
halation+diffusion at 50 330.6 ms, WB crossover 106.9 ms. Draft scale barely
helps because the per-output-pixel stages dominate. During an explicit
slider drag that moves the film's spatial block, the interactive draft now
renders a copy of the edit with the halation/diffusion amounts at zero (the
WB crossover stays live), and the 200 ms debounced settle paints the glow.
A drag that leaves the spatial block alone keeps the glow. Trade-off: the
halo is not live while its spatial controls are dragged; it lands at settle.

Superseded by the GPU film stage: a film-spatial drag is now drawn by the
viewport host on every interactive frame, and the CPU draft (used only when
the host cannot draw) renders the whole film. The measurements above are why
the GPU stage was built; the draft no longer drops the glow.

## D13 - The primary worktree had uncommitted platform edits

`AGENTS.md`, `Directory.Build.props`, `Fujify.Android/AGENTS.md`,
`Fujify.Android/Fujify.Android.csproj` and `build_mobile.ps1` carried
uncommitted JDK 21 / Android 37 edits in the primary worktree. They were
never discarded: every merge was done with them in place (none of the merged
paths overlap) and their SHA-256 was verified unchanged before and after
each merge.
