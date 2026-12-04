# V1 — Fujifilm stage and ABI in the native GPU viewport

Status: implemented on `feature/gpu-viewport` (worktree
`D:/Users/isisk/Documents/Dev/FujifyNET-viewport-native`), then rebased
onto master at `229716c` as `feature/gpu-viewport-rebased`. The rebased
implementation is commit `cf052a7` (the report and patch-path fix are the
commits after it). No Avalonia control, no native window handle, no change to
the default Fujify engine or the F-Log2 look. Android and iOS are
future targets.

Measured on Windows x64, RTX 4080 Laptop (Vulkan, NVIDIA driver
32.0.16.2114), rustc 1.99.1, .NET SDK 10.0.402. The corpus (`test_files/`)
and the official PROVIA LUT (`fuji_samples/…65Grid…PROVIA…cube`) are
local-only and were used at run time; neither is committed. No cargo,
rustc or dotnet build was running during the timing runs.

## Patches, ABI and commit

| Patch | Kind | What |
|---|---|---|
| `0014-fujifilm-viewport.patch` (was `0009`) | vendored crate | Fujifilm's finish in `viewport.wgsl`: F-Gamut/F-Log2 → official 65³ LUT (tetrahedral by node) → gamma-2.2 → sRGB, strength and hue preservation, Color Chrome/FX Blue on the encoded LUT output, back to linear Rec.2020; `View.fujifilm`, the LUT upload and the CPU transfer tables |
| `0015-viewport-abi.patch` (was `0010`) | FFI only | ABI 6: capability, create/destroy, source, view, render-to-RGBA8, memory; no window handle |
| `0016-vendored-golden-crlf.patch` (was `0011`) | vendored test harness | the sidecar golden and sparse-defaults fixtures are normalized to LF, so the byte-for-byte tests pass on a Windows CRLF checkout (no product bytes change) |

Commit: the rebased implementation is `cf052a7` on
`feature/gpu-viewport-rebased`; the original branch commits were
`2d75640` (implementation) and `506603f` (report).
`scripts/rebase-greycard-patches.ps1` applies `0014` and `0016`;
`0015` is the FFI's own source. The fingerprint is
`3ffb1cac…33c3`, the snapshot 722 vendored files.

## Default engine

No Fujify render code changed. `DefaultEngineByteIdentityTests`
reproduced the S14 hashes:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```

## V1.1 — the Fujifilm stage in the vendored viewport

`greycard-viewport` 0.13.0 drew GreyCard's own display curve. The patch
adds, in the display curve's place when a `View` names a
`FujifilmFinish`:

- the F-Log2 OETF constants of the F-Log2 Data Sheet v1.1, the same as
  `greycard_render::fujifilm`;
- the official 65³ table as an `Rgba32Float` 3D texture, read by
  `textureLoad` at the node, sampled with the CPU's tetrahedral six-cell
  walk (no sampler, no hardware filtering);
- the LUT's gamma-2.2 output converted through the CPU's own 4097-entry
  table (linear→sRGB, sRGB→linear, gamma-2.2→sRGB) uploaded once per
  renderer, so the GPU is the CPU's arithmetic and not an analytic
  near-miss;
- the strength blend in sRGB-encoded space and `preserve_film_hue`, with
  the reference taken before the tone shifts as the CPU does;
- back to linear Rec.2020, then the existing curves, colour curves,
  look, vignette, output sharpen and output matrix.

The table is re-uploaded only when the allocation changes, so a
strength or hue-preservation move is a uniform write.

Parity: the real shader against `preview.rs`'s CPU finish
(`finish_with` with `Baked::global(...).with_fujifilm`), the same
developed picture at 1:1, the official PROVIA 65-grid LUT. One run per
cell. `mean/p95/max` are ΔE00; `ch max` is the largest 8-bit channel
difference.

### D60, 1029×685 working picture

| Case | mean | p95 | max | ch max |
|---|---:|---:|---:|---:|
| F-Log2 + LUT | 0.0369 | 0.3702 | 1.7963 | 1 |
| F-Log2 + LUT, +1 EV | 0.0376 | 0.3601 | 1.6909 | 1 |
| F-Log2 + LUT, strength 0.6 | 0.0373 | 0.3758 | 1.6855 | 1 |
| F-Log2 + LUT, hue preserve + tone | 0.0377 | 0.3808 | 1.7880 | 1 |
| F-Log2 + LUT, mixed edit | 0.0358 | 0.3470 | 1.6194 | 1 |

### X-T4, 1040×693

| Case | mean | p95 | max | ch max |
|---|---:|---:|---:|---:|
| F-Log2 + LUT | 0.0373 | 0.4007 | 1.7962 | 1 |
| F-Log2 + LUT, +1 EV | 0.0341 | 0.3532 | 1.8107 | 1 |
| F-Log2 + LUT, strength 0.6 | 0.0342 | 0.3900 | 1.7768 | 1 |
| F-Log2 + LUT, hue preserve + tone | 0.0335 | 0.3866 | 1.7321 | 1 |
| F-Log2 + LUT, mixed edit | 0.0334 | 0.3676 | 1.6957 | 1 |

### Z6, 1512×1006

| Case | mean | p95 | max | ch max |
|---|---:|---:|---:|---:|
| F-Log2 + LUT | 0.0379 | 0.4158 | 1.6753 | 1 |
| F-Log2 + LUT, +1 EV | 0.0429 | 0.4150 | 1.9392 | 1 |
| F-Log2 + LUT, strength 0.6 | 0.0422 | 0.4508 | 1.8490 | 1 |
| F-Log2 + LUT, hue preserve + tone | 0.0381 | 0.4276 | 1.8223 | 1 |
| F-Log2 + LUT, mixed edit | 0.0387 | 0.3979 | 1.6637 | 1 |

Every row is within one 8-bit code per channel. The residual is the
final 8-bit read back and the display table's identity sample; no case
exceeds 2 ΔE00 at any pixel. The vendored crate's own tests hold the
stage and a finish with tone, curves, colour, vignette and grain to one
code with a synthetic 17/33-grid table, and skip with a printed message
without a usable adapter.

## V1.2 — source and swap policy

The viewport source is the CPU-developed picture **at the display
size** (or the 100 % ROI tile), never the full-resolution image. The
CPU finish over that same picture is the release frame; the viewport
draws it 1:1. This removes resampling from the comparison.

Route A: the CPU-developed picture Lanczos-resized to the display size,
uploaded once, drawn 1:1. Route B: the previous footprint-minify route,
the full picture drawn into the same target with the shader's minify.
ΔE00 is A against the CPU release frame; SSIM on 8×8 luma windows.
1440 long edge, D60/X-T4/Z6.

| Camera | Case | A mean ΔE00 | A ch max | A SSIM | B mean ΔE00 | B ch max | B SSIM | A/B mean codes |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| D60 | neutral | 0.0378 | 1 | 0.99988 | 1.3348 | 143 | 0.97942 | 2.53 |
| D60 | grain 1.0 | 0.0374 | 1 | 0.99994 | 2.4665 | 150 | 0.83046 | 6.07 |
| D60 | output sharpen | 0.0389 | 1 | 0.99988 | 1.5646 | 125 | 0.97710 | 3.15 |
| D60 | mixed edit | 0.0360 | 1 | 0.99991 | 1.8001 | 141 | 0.92173 | 3.90 |
| D60 | F-Log2 + tone | 0.0364 | 1 | 0.99988 | 1.1796 | 98 | 0.98126 | 1.99 |
| X-T4 | neutral | 0.0337 | 1 | 0.99988 | 0.6080 | 163 | 0.99029 | 0.99 |
| X-T4 | grain 1.0 | 0.0335 | 1 | 0.99992 | 1.9352 | 166 | 0.79891 | 4.87 |
| X-T4 | F-Log2 + tone | 0.0356 | 1 | 0.99984 | 0.5121 | 132 | 0.99191 | 0.77 |
| Z6 | neutral | 0.0438 | 1 | 0.99982 | 0.3975 | 72 | 0.99554 | 0.46 |
| Z6 | grain 1.0 | 0.0430 | 1 | 0.99990 | 0.9312 | 72 | 0.95380 | 1.94 |
| Z6 | F-Log2 + tone | 0.0399 | 1 | 0.99982 | 0.3521 | 46 | 0.99614 | 0.39 |

Route A is the CPU finish to one code and SSIM ≥ 0.9998 on every case.
Route B reproduces the M2 finding (mean 0.4–2.5 ΔE00, SSIM 0.80–0.996,
edge outliers of 46–166 codes), which is what the hard swap showed.

**Grain.** At the display-size source the GPU's grain is the CPU's
lattice at the same normalized positions: route A with grain 1.0 is one
code and SSIM 0.99994/0.99992/0.99990, while route B is 1.9–6.1 codes
and SSIM 0.80–0.95. Decision: **keep grain live during the drag and
match the CPU lattice**; no grain skip is needed. Grain is computed
per pixel and is cheap at display size (the expensive case is full-size
CPU grain, which the release pass already owns).

**Crossfade.** The release swap is one visibility change with a
**100 ms crossfade** (about six frames at 60 Hz; the old settle waited
45 ms). It is long enough to hide the residual resampling difference of
a mismatched size and short enough not to read as a dissolve. The final
CPU frame is the CPU render: `GreyCardViewportTests` renders the CPU
preview before and after the viewport use and asserts the BGRA bytes
are identical.

## V1.3 — one parameter set for both paths

Both paths take one derivation from the engine's edit and Fujifilm
request: `preview::current` + `preview::fujifilm_finish`, the base lift
added to the light's exposure, the working picture as the source. The
CPU preview builds `Baked::global(edit, …).with_fujifilm(...)`; the
viewport builds `View::with_look(edit)` plus the same finish. The C#
mapper produces the single edit JSON both read. The picture the CPU
finish would take at the display size is the viewport's source, so the
two compare 1:1.

Sweep: one developed display-size picture per camera, the viewport at
1:1 against the CPU finish. Every control is within one code on all
three cameras; the table gives the ΔE00 mean range over D60/X-T4/Z6.

| Control | mean ΔE00 (D60 / X-T4 / Z6) | ch max |
|---|---|---:|
| Exposure | 0.0366 / 0.0337 / 0.0452 | 1 |
| Contrast | 0.0360 / 0.0337 / 0.0409 | 1 |
| Highlights | 0.0355 / 0.0336 / 0.0427 | 1 |
| Shadows | 0.0372 / 0.0333 / 0.0416 | 1 |
| Whites | 0.0369 / 0.0340 / 0.0451 | 1 |
| Blacks | 0.0336 / 0.0252 / 0.0303 | 1 |
| White balance (4500 K) | 0.0321 / 0.0280 / 0.0301 | 1 |
| Saturation | 0.0348 / 0.0328 / 0.0417 | 1 |
| Vibrance | 0.0344 / 0.0326 / 0.0428 | 1 |
| HSL mixer | 0.0357 / 0.0335 / 0.0440 | 1 |
| Point curve | 0.0375 / 0.0348 / 0.0415 | 1 |
| Parametric curve | 0.0371 / 0.0326 / 0.0436 | 1 |
| Colour grading | 0.0409 / 0.0316 / 0.0321 | 1 |
| Black & white | 0.0201 / 0.0199 / 0.0213 | 1 |
| Vignette | 0.0378 / 0.0340 / 0.0426 | 1 |
| Grain | 0.0372 / 0.0335 / 0.0429 | 1 |
| Output sharpen | 0.0397 / 0.0344 / 0.0445 | 1 |
| Mixed | 0.0362 / 0.0330 / 0.0415 | 1 |
| F-Log2 + tone | 0.0365 / 0.0357 / 0.0395 | 1 |

Crop, quarter turns and flips are baked into the CPU-developed display
picture the source is, so the viewport never re-resamples geometry; the
release pass and the source agree by construction. The edits' geometry
is applied by `gc_debug_linear`/`prepare_working` before the source is
handed over.

**Frozen during a drag** (the last cached detail result is shown; the
release pass refreshes it), listed in the capability data, not in the
UI:

`texture`, `clarity`, `structure`, `dehaze`, `defringe`, `denoise`,
`hot pixels`, `capture sharpen`, `lens correction`, `masks`, `retouch`,
and the `ACROS` R/Ye/G colour filter. The filter is a develop-time
matrix applied before the source is uploaded, so the drag keeps the
last developed source; it is `GC_VIEWPORT_FROZEN_ACROS`.

**Live during a drag**: `exposure`, `tone (contrast/highlights/shadows/
whites/blacks)`, `white balance`, `saturation/vibrance`, `HSL mixer`,
`curves`, `colour grading`, `black & white`, `vignette`, `grain`,
`crop/turn/flip` (baked in the source), `output sharpen`, and
`Color Chrome/FX Blue`. The two chroma densities ride the shader's
Fujifilm stage on the encoded LUT output, so they are
`GC_VIEWPORT_LIVE_COLOR_CHROME`. The masks are `GC_VIEWPORT_LIVE_*`
(13 bits) and `GC_VIEWPORT_FROZEN_*` (12 bits) in `GcViewportCaps`.

## V1.4 — the ABI

ABI 6 (`gc_abi_version() == 6`; ABI 5 is the lens database, ABI 4 was
the original viewport branch's number), six exports and no window
handle:

| Export | What |
|---|---|
| `gc_viewport_capability` | adapter present, limits adequate, shader compiled, adapter/backend name, the live/frozen control masks; a request flag asks for the software adapter |
| `gc_viewport_create` / `gc_viewport_destroy` | a viewport's own device and renderer |
| `gc_viewport_set_source` | the CPU-developed linear Rec.2020 f32 RGB picture at the display size, or the 100 % ROI tile; uploaded once and resident |
| `gc_viewport_set_view` | target size, zoom, center; 1:1 by default |
| `gc_viewport_render` | the engine's edit and Fujifilm table drawn into a caller-owned RGBA8 buffer through a read back; every error, including a lost device, is returned |
| `gc_viewport_memory` | source, target, LUT and transfer-table bytes |

The capability on this machine: NVIDIA RTX 4080 Laptop, Vulkan, limits
adequate, shader compiled, 2D/3D texture limits 8192/2048. The software
adapter (Microsoft Basic Render Driver, WARP) reports **adapter present,
shader not compiled**; `gc_viewport_create` refuses with
`GC_ERR_NOT_IMPLEMENTED` and the CPU finish still runs. A machine with
no adapter reports `adapter_present = 0` the same way; a render test
skips with a printed message rather than failing.

Memory, D60 1029×685 display source (from `gc_viewport_memory`):

| Item | Bytes |
|---|---:|
| Source texture (`Rgba16Float`, 8 B/px) | 5 638 920 |
| Target (RGBA8, 4 B/px) | 2 819 460 |
| Fujifilm LUT (65³ `Rgba32Float`) | 4 394 000 |
| Transfer tables (3 × 4097 f32) | 49 164 |
| **Total** | **12 901 544 (12.3 MiB)** |

A 100 % ROI tile holds only its own source and target; the LUT and the
tables are once per viewport.

### Per change, render + read back

D60 1600 preview, real shader with Fujifilm, source at the display
size, 15 changes, one run, no build in flight. "render" includes
submit and a device wait; "read back" is the CPU copy.

| Target | Upload | Render median (first) | Read back median | Per change |
|---|---:|---:|---:|---:|
| 1440×959 | 6.33 ms | 6.00 ms (6.15) | 2.62 ms | 8.62 ms |
| 1080×720 | 4.36 ms | 3.69 ms (3.78) | 1.62 ms | 5.31 ms |
| 1080×1620 | 6.60 ms | 6.04 ms (6.03) | 3.37 ms | 9.42 ms |

The upload is paid once per source (or per new detail result), not per
tick. The ABI's read back is the presentation V1 chose; a native child
surface is a later fallback/alternative and would drop the 1.6–3.4 ms
read back.

### Contract tests

- Rust (`native/greycard_ffi`): capability/ABI/fallback; a synthetic
  scene through the ABI against `gc_debug_finish` to one code (mean
  0.022) with a synthetic 17-grid LUT and Color Chrome/FX Blue in the
  edit, no official file read.
- Rust (`greycard-viewport`): the S33 Color Chrome reference vectors
  through the shader, one code, plus the whole Color Chrome finish
  against the CPU's on neutral and mixed edits (max 1 code, mean
  0.022–0.024).
- C# (`GreyCardViewportTests`, `Native`): ABI 6, category masks,
  capability and WARP fallback, CPU finish still working; on X-T4 + the
  local official PROVIA LUT, four Color Chrome cases against
  `gc_preview`, max 1 code each (table in the rebase section below), and
  the CPU frame is byte-identical before and after the viewport use.

### Test results

| Run | Result |
|---|---|
| `cargo test -p greycard-viewport` | 150 pass, 0 fail, 9 ignored (adapter-sensitive) |
| `cargo test` (`native/greycard_ffi`) | 18 crate tests + 17 patch-regression tests pass; viewport capability/render pass, WARP shader compile refused as designed |
| Targeted C# (`GreyCardViewportTests`, `GreyCardFujifilmTests`, `DefaultEngineByteIdentityTests`) | 10 pass, 0 fail |
| Fast+Native (`run-tests-batched.ps1 -Category Fast,Native`) | see the rebase section; the full gate is left to the merge |

The original branch's pre-merge and full-gate timings are not repeated
on the rebased branch; the merge run owns them.

## V1.5 — device

The Galaxy S22 Ultra is not attached to this workstation (`adb devices`
is empty), so the aarch64-linux-android probe, the 1080×2000/1440
timings and the resident memory on the Adreno 730 were not measured.
The 24 MP GPU sharpen that rebooted the device was not repeated. This
is a skip, not a result; the device figures remain the M2 CPU-rail
numbers.

## Risks and decisions

- **The viewport is only as exact as the source.** Route A needs the
  CPU-developed display picture, produced once per detail result; the
  host must not hand over the full-resolution image and let the shader
  minify (route B), which is the 0.4–2.5 ΔE00, 46–166-code edge
  difference the M2 report measured.
- **The CPU's transfer tables are the precision contract.** An analytic
  sRGB/gamma curve was one to four codes off through F-Log2; the 49 KB
  table run removes that. A future shader edit must keep the table
  upload or the parity gate will catch it.
- **Two renderers can drift.** The parity test is only on synthetic
  scenes in CI when the official LUT is absent; the local D60 test and
  the probe are the real-LUT gate. Keep both.
- **Read back is 1.6–3.4 ms a frame**, paid on every drag tick. It is
  small beside the CPU finish it replaces, but a native surface or a
  shared texture would remove it; neither is in V1.
- **Device risk unchanged:** Adreno 730 Vulkan limits are clamped by
  patch 0002; the 24 MP driver reboot is unresolved for a future GPU
  workload. The viewport's device is its own, so a device lost is
  contained to a failed viewport, not the CPU rail.
- **Memory:** 12.3 MiB for a 1029×685 source; the source texture scales
  with the display-size picture, not the 24/45 MP frame. A 45 MP
  source is deliberately not the viewport's input.

## Reproduction

```sh
cd native/greycard_viewport_probe
cargo build --release
BIN=./target/release/gc-viewport-probe
RAW=D:/Users/isisk/Documents/Dev/FujifyNET/test_files
LUT=D:/Users/isisk/Documents/Dev/FujifyNET/fuji_samples/gfx-eterna-55-3d-lut-v110/65Grid/F-Log2/FLog2_to_PROVIA_65grid_V.1.00.cube
$BIN parity $RAW/Canon-EOS-D60.CRW $LUT 1600
$BIN parity $RAW/Fujifilm-X-T4.RAF $LUT 1600
$BIN parity $RAW/Nikon-Z6.NEF $LUT 1600
$BIN swap   $RAW/Canon-EOS-D60.CRW $LUT
$BIN sweep  $RAW/Canon-EOS-D60.CRW $LUT
$BIN timing $RAW/Canon-EOS-D60.CRW $LUT
```

`parity` keeps the probe's own stage shader row for the historical
stage-only comparison; the F-Log2 rows use the real vendored shader.

## Next step

The C# host is the next task: a `GreyCardViewport` that owns the
viewport handle, feeds it the CPU-developed display picture and the
mapper's edit, swaps the 100 ms crossfade on release, and falls back to
the CPU draft when the capability says no adapter or no shader. No
Avalonia control, native surface or mask/retouch overlay is part of V1.
## V1.6 — rebase onto master, Color Chrome and FX Blue

The branch was cut from `379760c`; master has since added ACROS
(`0009`), Color Chrome and FX Blue (`0010`, `0011`), the timing stages
(`0012`), then the lens work (`0013`, ABI 5), and the lens controls and
`.lcp` picker (L4, no new patch or ABI). The viewport work is
re-applied on master `229716c` as `feature/gpu-viewport-rebased`:

- Viewport patches: `0009-fujifilm-viewport` → **`0014`**,
  `0010-viewport-abi` → **`0015`**, `0011-vendored-golden-crlf` →
  **`0016`**. The first rebase took `0013`–`0015` on `4b3229f`; the
  lens L3 commit then claimed `0013` and ABI 5, so this rebase moves
  the viewport one place again.
- ABI: master's **5** → **6**. `GC_ABI_VERSION`, the C# `AbiVersion`,
  `verify-greycard-ffi.ps1` and every ABI mention in the report and
  patch notes are 6.
- `0014` is regenerated against master's `fujifilm.rs` (which already
  carries `apply_color_chrome`); it adds the transfer tables, the
  shared-LUT/matrix/strength accessors and the new Color Chrome
  accessors. `0016` is unchanged in content.
- `patch_regression.rs` gains `0014`, `0015` and `0016` markers beside
  the lens `0013` ones; the rebase script, `PATCH_REBASE.md`,
  `GREYCARD_PIN.md`, the patch README and the S29 notes carry the new
  numbers.
- Fingerprint `3ffb1cac…33c3`; snapshot **722** vendored files. The
  release DLL is rebuilt; `verify-greycard-ffi.ps1` passes at ABI 6.
- The research probe (`native/greycard_viewport_probe`) is **not**
  ported: master never had it, and `2d75640`'s probe diff depends on
  the earlier `b676345` file. The C# test and the FFI crate tests are
  the parity gate on the rebased branch.

### Color Chrome and FX Blue in the shader

`fuji_pixel` now applies `apply_color_chrome(out, chrome, blue)` to the
sRGB-encoded LUT output after the strength blend and before
`fuji_decode_srgb`, exactly as `FujifilmFinish::pixel` does. The two
densities ride `p.fuji_cc` (chrome in x, blue in y); the WGSL is a line
port of the CPU op, including the sequential FX-Blue-sees-Color-Chrome
order. `preview::fujifilm_finish` now builds the CPU finish with
`.with_color_chrome(request.color_chrome, request.fx_blue)`, so the
viewport and the CPU take one parameter set.

Capability bits: `GC_VIEWPORT_LIVE_COLOR_CHROME` (bit 12) and
`GC_VIEWPORT_FROZEN_ACROS` (bit 11); live 13 bits, frozen 12. The
ACROS R/Ye/G filter is a develop-time matrix, so its changes wait for
the release develop; Color Chrome/FX Blue draw live in the shader.

X-T4, 1040×693 reduced open, official PROVIA 65-grid LUT, viewport at
1:1 against `gc_preview` on the same developed picture:

| Case | mean ΔE00 | max ΔE00 | ch max |
|---|---:|---:|---:|
| Color Chrome 1.0 (0.437) | 0.0367 | 1.7541 | 1 |
| FX Blue 1.0 | 0.0367 | 1.7595 | 1 |
| Color Chrome 0.5 + FX Blue 0.5 (0.2185 / 0.5) | 0.0367 | 1.9329 | 1 |
| edited (exposure/contrast/highlights/saturation/vignette) + Color Chrome 1.0 | 0.0340 | 1.7426 | 1 |

Every case is within one 8-bit code per channel. The S33
`color_chrome_reference_vectors` run through the shader (a constant
table puts each vector at the encoded LUT output) match the CPU finish
at **0 codes** on all six vectors; the CPU op on the same inputs
reproduces the published numbers to 2e-5. The synthetic Color Chrome
finish on neutral and mixed edits is max 1 code (mean 0.022–0.024).

### Rebased test results

| Run | Result |
|---|---|
| `cargo test -p greycard-viewport` | 150 pass, 9 ignored, 0 fail |
| `cargo test` (`native/greycard_ffi`) | 18 crate + 17 patch-regression pass |
| `cargo test -p greycard-render fujifilm` | 11 pass |
| Targeted C# (`GreyCardViewportTests`, `GreyCardFujifilmTests`, `DefaultEngineByteIdentityTests`) | 10 pass |
| Fast+Native (`run-tests-batched.ps1`) | 101.6 s, 37 classes, 0 failures (viewport class 15.3 s) |
| Debug and Release builds | 0 warnings |

`DefaultEngineByteIdentityTests` reproduced the six S14 hashes above,
so the default Fujify engine is byte-identical. The full gate and the
pre-merge loop are deliberately left to the merge run.

### Conflicts and risks

- **Number collisions were the only real conflict.** Patch 0009–0011
  and ABI 4 on the branch are 0012's and S33's on master, and the lens
  work then took 0013 and ABI 5; the rebase moves the viewport to
  0014–0016 and ABI 6. Re-check both at merge time if another lens
  patch or ABI bump lands first.
- **Master changed `fujifilm.rs`.** `0014` was regenerated rather than
  reapplied so its hunks sit on the Color Chrome code; the regression
  marker checks the accessors and the shader's CC op.
- **The probe is dropped** (see above); its reproduction commands are
  historical. X-T4 parity now lives in `GreyCardViewportTests`.
- **The official LUT and corpus are local-only.** Without
  `FUJIFY_LUT_PATH`/`FUJIFY_ASSET_ROOT` (or an installed PROVIA LUT) the
  C# render test skips with a printed message; the Rust vector/finish
  tests use a synthetic table and always run.
- **The vendored snapshot grew** from master's 717 to 722 files (the
  viewport test file and the three patches); `check-greycard-snapshot.ps1`
  passes.
