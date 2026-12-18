# V2 — GPU capability query and the two-pass viewport

Status: implemented on `feature/viewport-split` (worktree
`D:/Users/isisk/Documents/Dev/FujifyNET-viewport-split`), cut from
master `393d1e2`. Step 1 (capability and plan, ABI 7) is commit
`d5cfccf`; this report ships with Step 2 (the two-pass renderer). No
Avalonia control, no native surface, no change to the default Fujify
engine or the F-Log2 look. Android and iOS remain future targets.

Measured on Windows x64, RTX 4080 Laptop (Vulkan, NVIDIA driver
32.0.16.2114), rustc 1.99.1, .NET SDK 10.0.402. The official PROVIA
65-grid LUT is local-only and was used at run time; it is not
committed. No cargo, rustc or dotnet build was running during the
timing runs.

## Patches, ABI and commits

| Patch | Kind | What |
|---|---|---|
| `0017-viewport-plan.patch` | FFI only | ABI 7: `gc_viewport_adapter_info` (initialize adapter + pipelines, no draw) and `gc_viewport_plan` (mode for a source size and preview edge, with a reason); a cached probe |
| `0018-viewport-two-pass.patch` | vendored + FFI | `viewport.wgsl`'s tap 5 and `fs_split`; `Renderer::render_split`, the `Rgba16Float` intermediate and its cache; the output-sharpen split luminance pass; `split_tests.rs`; ABI 7's create mode, view blocks flag and memory field |

ABI 7 (`gc_abi_version() == 7`): `GC_ABI_VERSION`, the C#
`AbiVersion`, `verify-greycard-ffi.ps1` and every export list move
together. The V1 `gc_viewport_create` signature changes (adds a
`GcViewportCreate` mode); backward compatibility is not required.
Fingerprint `4222eccd…406d`; snapshot **725** vendored files (722 at
V1 + `0017`, `0018` and `split_tests.rs`). `check-greycard-snapshot` and
`verify-greycard-ffi` pass; the rebase script applies `0018` and lists
`0017` as FFI-only.

## Step 1 — the adapter and the plan

`gc_viewport_adapter_info` initializes an adapter and the viewport's
pipelines without rendering a picture and reports:

| Field | Desktop (this machine) | Software adapter |
|---|---|---|
| adapter present | 1 | 1 |
| backend | Vulkan | DX12 |
| adapter type | discrete | CPU (software) |
| adapter name | NVIDIA GeForce RTX 4080 Laptop GPU | Microsoft Basic Render Driver |
| 2D / 3D texture side | 8192 / 2048 | — |
| max buffer | 268,435,456 B | — |
| uniform binding | 65,536 B | — |
| storage buffers / bindings | 8 / — | — |
| `Rgba32Float` filterable / renderable | 1 / 1 | — |
| `Rgba16Float` renderable / filterable | 1 / 1 | — |
| limits adequate (2048 2D, 65 3D, 5 storage, 16 KiB uniform) | 1 | 0 |
| shader compiled | 1 | **0** |

`GcViewportAdapterInfo` carries the same fields plus the two name
buffers. C# reads it as `GreyCardViewportAdapter` (`QueryViewportAdapter`).

`gc_viewport_plan` answers "can the viewport run a W×H source at preview
edge E, and in which mode?" without allocating anything for a picture.
The display size is the CPU develop's (long edge at E, E = 0 keeps the
source). The decision is the fallback order:

1. no adapter, shader did not compile, or the shader's limits are short
   → **CPU** (the existing finish stays), with the compile error or the
   short limit in the reason;
2. the display source is past the adapter's 2D side, or the RGBA8 read
   back is past its buffer, → **CPU** with the size in the reason;
3. a 16-bit float intermediate is renderable and filterable → **two
   pass** (intermediate `Rgba16Float`, 8 B/px);
4. otherwise → **single pass**, with a reason.

A two-pass create on an adapter that cannot hold the intermediate is
refused with that reason; mode 0 (auto) chooses two-pass when it can
and single-pass otherwise and never fails for want of it. The software
adapter (WARP) reports *adapter present, shader not compiled*, the plan
says CPU with the compile error, `gc_viewport_create` refuses with
`GC_ERR_VIEWPORT_UNAVAILABLE`, and the CPU finish still runs — the same
V1 contract, now with the decision in front of it.

Plans measured on the desktop (`gc_viewport_plan`):

| Source | Edge | Mode | Display | Intermediate |
|---|---:|---|---|---:|
| 1029×685 | 1600 | two-pass | 1029×685 | 5,638,920 B |
| 6000×4000 | 1600 | two-pass | 1600×1067 | 13,657,600 B |
| 8192×5464 | 1600 | two-pass | 1600×1067 | 13,657,600 B |
| 8192×5464 | 0 | two-pass | 8192×5464 | 358,088,704 B |
| 12000×8000 | 3000 | two-pass | 3000×2000 | 48,000,000 B |
| 1029×685 (software) | 1600 | **CPU** | — | — |

## Step 2 — the cut

The viewport's source is already the CPU-developed working picture; its
shader is the finish. The two passes split the finish at the point
where the look stops depending on the picture beyond a pixel:

- **Pass A** (source pixels, identity geometry, `Rgba16Float`):
  masks/guide/detail → white balance → exposure → mixer, colour,
  black & white, tint → tone shaping → **the display transform**: the
  Fujifilm stage (F-Log2, the official LUT, strength, hue preservation,
  Color Chrome and FX Blue), or AgX, or the camera profile's curve, or
  the per-channel display curve. It writes the linear working colour
  the point curves take in, and keeps the source's alpha (the sharpen's
  blend mask) for the overlay.
- **Pass B** (target pixels, every frame): the view's sampling of
  that intermediate (bilinear, cubic, or the minify footprint), the
  point curves, the colour curves, the look table, the vignette on the
  display, the output sharpen, the output matrix and gamut/AgX rail, the
  sRGB encoding, grain, the display table and its gamut marks, and the
  overlays.

Why the Fujifilm stage is in A, not B: `fuji_preserve_hue` reads the
scene *before* the tone shifts, and the stage must run before the point
curves. Keeping it in A keeps the reference local and the look order
byte-for-byte the single pass's. The colour-curve shade and the look
table stay in B, so a curve, look-table, vignette, grain or output
sharpen move re-runs only B; a tone, white balance, colour or Fujifilm
(including LUT strength and Color Chrome) move re-runs A and B.

Pass A draws only when its key changes. The key is the view with the
geometry set to the identity and the fields only pass B reads cleared
(curves, grain, output sharpen, warn, canvas, masks, a display-place
vignette), plus a generation of the renderer state pass A reads (source,
guide, detail planes, range sample, Fujifilm table): a pan, a zoom, a
curve, the look table, the display table or the output matrix does not
draw it again, and a source upload does even under an unchanged view.
The `redraw` flag still redraws pass B; it no longer drops pass A.

Stage 2 also limits pass A's draw to the source the target shows, plus a
halo derived from the reads' kernels and some overscan: at 100 % in a
1600x1000 window on a 60 MP source, pass A shades about 2.54 MP (2012x1262) instead of
60 MP. The region is cached, so a small pan draws nothing and a far one
redraws only the new region. Fit views (the whole source shown) keep the
full-source path. Pass A's draw count is exposed for the tests.

The split refuses, and the caller draws the single pass, when the
view has local adjustments, a shown mask, a crop/turn/perspective
(the FFI bakes those into the source, so the editor never does), an
encoded source, or a reduced source (the texture smaller than the
picture). Those are the V1 frozen cases anyway.

**Intermediate format.** `Rgba16Float`, renderable and filterable in
core WebGPU. Half floats hold the post-display linear colour to a
relative 2⁻¹¹ (≈ 0.05 %), under a tenth of an 8-bit code; the measured
worst against the single pass is one code. Where an adapter cannot
render/filter 16-bit float the plan answers **single pass** (the
documented fallback; `Rgba32Float` is reported but not used by
default). The intermediate is source-sized: 8 B/px.

## Parity

Two-pass against the CPU finish, X-T4 reduced 1040×693, the official
PROVIA 65-grid LUT, the existing four cases (unchanged tolerance):

| Case | mean ΔE00 | max ΔE00 | ch max |
|---|---:|---:|---:|
| Color Chrome 1.0 (0.437) | 0.0404 | 1.7541 | 1 |
| FX Blue 1.0 | 0.0406 | 1.7595 | 1 |
| Color Chrome 0.5 + FX Blue 0.5 | 0.0405 | 1.6303 | 1 |
| edited + Color Chrome 1.0 | 0.0373 | 1.7348 | 1 |

Two-pass against single-pass (same device, same view, synthetic table
with Color Chrome/FX Blue, tone, curves, vignette, grain, output
sharpen), from `split_tests`:

| View | max codes | mean |
|---|---:|---:|
| 1:1 | 1 | 0.0283 |
| whole-pixel pan (view only) | 1 | 0.0256 |
| 2:1 magnified block (view only) | 1 | 0.0336 |
| exposure +0.25 (develop only) | 1 | 0.0278 |
| half-pixel pan | 4 | 0.0559 |
| 2:1 bilinear | 4 | 0.0517 |
| 0.75:1 minified | 4 | 0.0289 |

The FFI's own view/develop test (X-T4 + the official LUT) reads
two-pass against single-pass at the base view, a whole-pixel pan, a
2:1 magnified block and an exposure step at **1 code** each. The
single pass stays selectable (`GcViewportCreate.mode = 1`) and is the
gate for the CPU parity above; the base view was rendered both ways.

The rows with four codes are the views whose sampling is not exact:
the single pass resamples the source *before* the look, the two pass
resamples the looked colour *after* it, and a subpixel or minified
footprint sees the difference. Mean is under 0.06 of a code; the worst
is four. This is inherent to any split that does not recompute the
look per target pixel. The parity gate for pan/zoom is the exact
sampling (1:1, whole-pixel pan, magnified blocks); the release frame
remains the CPU render.

## Measurements (desktop)

Release, Study category, `GreyCardViewportSplitTimingTests`, one run,
no build in flight. Source uploaded once; "first frame" includes
create + upload + first draw + read back; frame times are the median of
seven changes, render + read back through the ABI. GPU memory from
`gc_viewport_memory`.

| Source | Mode | First frame | View-only | Develop | GPU source | Intermediate | Target | Total |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| 1600×1067 | single | 451.9 ms | 11.4 ms | 10.8 ms | 13.0 MiB | — | 6.5 MiB | 23.8 MiB |
| 1600×1067 | two-pass | 361.9 ms | 9.3 ms | 9.5 ms | 13.0 MiB | 13.0 MiB | 6.5 MiB | 36.8 MiB |
| 6240×4160 (26 MP) | single | 661.3 ms | 159.6 ms | 158.0 ms | 198.0 MiB | — | 99.0 MiB | 301.3 MiB |
| 6240×4160 (26 MP) | two-pass | 713.4 ms | 150.1 ms | 163.0 ms | 198.0 MiB | 198.0 MiB | 99.0 MiB | 499.4 MiB |
| 8192×7448 (61 MP) | single | 1463.0 ms | 342.3 ms | 332.7 ms | 465.5 MiB | — | 232.8 MiB | 702.5 MiB |
| 8192×7448 (61 MP) | two-pass | 1154.4 ms | 319.2 ms | 340.3 ms | 465.5 MiB | 465.5 MiB | 232.8 MiB | 1168.0 MiB |

61 MP is the largest 1:1 the desktop adapter's 8192 texture side
holds (8192×7448); a 9568-wide 61 MP picture would exceed it and the
renderer would reduce it, which the split refuses (single pass). The
LUT is 4.2 MiB, once per viewport, in both modes.

**The two-pass view-only frame is not clearly cheaper end-to-end, and
this is said plainly.** Skipping pass A saves its GPU work — the
two-pass develop frame minus its view frame is 0.2 ms at 1600 (within
the noise), 12.9 ms at 26 MP and 21.1 ms at 61 MP — but the ABI reads
the whole RGBA8 target back to the CPU every frame (99 MiB at 26 MP,
233 MiB at 61 MP), and that copy dominates. So the end-to-end view-only
gain is about 18 % at 1600, 6 % at 26 MP and 7 % at 61 MP, and a
develop frame is slightly *slower* two-pass (the intermediate write and
read). The mechanism works; the presentation is the bottleneck. A
native surface or shared texture (out of scope for V2) would remove the
read back and expose the pass A saving. The first-frame column is the
upload plus the first draw and carries run-to-run variance; it is not a
mode comparison.

Memory grows by the intermediate: +13 MiB at 1600×1067 (+55 %), +198
MiB at 26 MP (+66 %), +466 MiB at 61 MP (+66 %). On a phone the
display-size source keeps this small (a 1080×2000 intermediate is
16.5 MiB); a 26/61 MP source is not the editor's input.

## Step 3 — device

**Skipped: `adb devices` shows no attached device.** The S22 Ultra
capability values could not be queried and the harness could not run,
so there are no Adreno 730 numbers. From the existing read-only S22
report the adapter reports Vulkan 1.1, `deviceType = IntegratedGpu`,
`maxTextureDimension2D` 16384 (wgpu's default request, and patch
0002's clamp, is 8192), and `rgba16float` as a storage-image format, so
the plan would most likely answer two-pass at 8192; the 16 KiB uniform
binding and the 65-node 3D LUT limits hold. That is an expectation,
not a measurement. The same report notes one spontaneous reboot during
a 24 MP GPU probe (Adreno driver), which is why the split's refusal
cases and the CPU fallback matter on device.

## Tests

| Run | Result |
|---|---|
| `cargo test -p greycard-viewport split_tests` | 2 pass |
| `cargo test -p greycard-viewport fujifilm_tests` | 5 pass |
| `cargo test --lib viewport::tests` (`native/greycard_ffi`) | 4 pass |
| `cargo test --test patch_regression` | 19 pass (0017 and 0018 markers) |
| C# `GreyCardViewportTests` | 4 pass (adapter/plan, capability, CPU parity two-pass, two-pass vs single-pass) |
| C# `GreyCardViewportSplitTimingTests` (Study) | 1 pass (the table above) |
| Fast+Native (`run-tests-batched.ps1 -Category Fast,Native`) | 94.5 s, 37 classes, 0 failures |
| Debug and Release builds | 0 warnings |

`DefaultEngineByteIdentityTests` (Fast) passes; no default-engine code
changed. The C# render test still asserts the CPU release frame is
byte-identical before and after a viewport use.

## Before / after

| | V1 (single pass) | V2 |
|---|---|---|
| Path choice | capability only (adapter/shader/limits) | adapter fields + a per-size plan (CPU / single / two-pass) with a reason, before create |
| Viewport modes | single | single and two-pass, both selectable; two-pass refused cleanly when unsupported |
| ABI | 6 | 7 |
| Pass A cache | — | develop-keyed; a pan/zoom does not redraw it |
| Intermediate | — | `Rgba16Float`, 8 B/px, source-sized |
| CPU parity (X-T4, Color Chrome/FX Blue) | max 1 code | max 1 code (unchanged) |
| Two-pass vs single, exact-sampling views | — | max 1 code |
| Two-pass vs single, subpixel/minified | — | max 4 codes (mean < 0.06), documented |
| View-only frame, 1600×1067 | 11.4 ms | 9.3 ms (−18 %) |
| View-only frame, 26 MP / 61 MP | 159.6 / 342.3 ms | 150.1 / 319.2 ms (−6 % / −7 %) |
| Develop frame, 26 MP / 61 MP | 158.0 / 332.7 ms | 163.0 / 340.3 ms (+3 % / +2 %) |
| GPU memory, 1040×693 source | 8.70 MB | 14.46 MB |
| Default engine hashes | S14 six | S14 six, identical |

## Risks

- **Composition order at non-exact sampling.** Subpixel pans and
  minified views differ by up to four codes (mean < 0.06). Do not make
  those the parity gate; if a future presentation zoom-minifies while
  editing, prefer the single pass there or accept the residual. A
  look-in-B split cannot remove it without recomputing the look.
- **The read back is the frame budget.** The ABI's full-frame read back
  dominates at large sources; two-pass cannot be "clearly cheaper"
  end-to-end until a native surface or shared texture replaces it.
- **Memory.** The intermediate doubles the source-sized GPU holding
  (+55–66 % measured). A phone at display size pays ~16 MiB; a
  full-resolution source is not the viewport's input.
- **Cache invalidation.** Pass A must redraw on every develop or guide
  change. The trimmed view key plus `redraw` covers the tests' develop
  move; a missed invalidation would show a stale develop, so keep the
  exposure-change case in `split_tests` and the FFI view test.
- **Fujifilm in pass A.** A LUT-strength, hue-preservation or Color
  Chrome/FX Blue move re-runs pass A as well as B. That is required for
  the look's order and the pre-tone reference; it is not the "strength
  is a uniform write" of the single pass.
- **ABI 7 breaks V1's create signature.** Expected (no backward
  compatibility); the C# wrapper and tests move with it. The rebase
  script must keep applying `0018`; the patch regression marker fails
  if a hunk is dropped.
- **Device.** The Adreno 730 has rebooted once under a 24 MP GPU probe.
  Two-pass allocates nearly double the source; the plan's CPU fallback
  and the split's refusals contain a failure to one mode, and the CPU
  release frame does not depend on the viewport.

## Recommended next step

Build the C# viewport host against ABI 7: call `QueryViewportAdapter` /
`PlanViewport` before creating a viewport, create with the planned
mode, feed the CPU-developed display-size picture, and swap the 100 ms
crossfade on release. Pair it with a native surface or shared texture
for presentation — that, not the pass split, is what makes view-only
frames clearly cheaper. Then re-measure on the desktop and on the S22
Ultra (the capability query first, then the frame times) before
deciding whether a look-in-B refinement (with the hue-preservation
reference carried through) is worth re-running only pass B on a LUT
strength move.
