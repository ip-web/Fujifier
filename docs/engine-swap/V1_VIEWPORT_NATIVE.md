# V1 — Fujifilm stage and ABI in the native GPU viewport

Status: implemented on `feature/gpu-viewport` (worktree
`D:/Users/isisk/Documents/Dev/FujifyNET-viewport-native`). No Avalonia
control, no native window handle, no change to the default Fujify
engine or the F-Log2 look. Android and iOS are future targets.

Measured on Windows x64, RTX 4080 Laptop (Vulkan, NVIDIA driver
32.0.16.2114), rustc 1.99.1, .NET SDK 10.0.402. The corpus (`test_files/`)
and the official PROVIA LUT (`fuji_samples/…65Grid…PROVIA…cube`) are
local-only and were used at run time; neither is committed. No cargo,
rustc or dotnet build was running during the timing runs.

## Patches, ABI and commit

| Patch | Kind | What |
|---|---|---|
| `0009-fujifilm-viewport.patch` | vendored crate | Fujifilm's finish in `viewport.wgsl`: F-Gamut/F-Log2 → official 65³ LUT (tetrahedral by node) → gamma-2.2 → sRGB, strength and hue preservation, back to linear Rec.2020; `View.fujifilm`, the LUT upload and the CPU transfer tables |
| `0010-viewport-abi.patch` | FFI only | ABI 4: capability, create/destroy, source, view, render-to-RGBA8, memory; no window handle |
| `0011-vendored-golden-crlf.patch` | vendored test harness | the sidecar golden and sparse-defaults fixtures are normalized to LF, so the byte-for-byte tests pass on a Windows CRLF checkout (no product bytes change) |

Commit: the V1 commit on `feature/gpu-viewport` (see
`git log --oneline -1`; this report is committed beside it).
`scripts/rebase-greycard-patches.ps1` applies `0009` and `0011`;
`0010` is the FFI's own source. The fingerprint is
`472bed13…f81f50`, the snapshot 711 vendored files.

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
`hot pixels`, `capture sharpen`, `lens correction`, `masks`, `retouch`.

**Live during a drag**: `exposure`, `tone (contrast/highlights/shadows/
whites/blacks)`, `white balance`, `saturation/vibrance`, `HSL mixer`,
`curves`, `colour grading`, `black & white`, `vignette`, `grain`,
`crop/turn/flip` (baked in the source), `output sharpen`. The masks are
`GC_VIEWPORT_LIVE_*` (12 bits) and `GC_VIEWPORT_FROZEN_*` (11 bits) in
`GcViewportCaps`; the C# host maps them to `RenderEngineCapabilities`.

## V1.4 — the ABI

ABI 4 (`gc_abi_version() == 4`), six exports and no window handle:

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
  0.022) with a synthetic 17-grid LUT, no official file read.
- C# (`GreyCardViewportTests`, `Native`): ABI 4, category masks,
  capability and WARP fallback, CPU finish still working; on D60 + the
  local official LUT the viewport against `gc_preview` is
  **mean ΔE00 0.0363, p95 0.3571, p99 0.6701, max 1 code, SSIM 0.99989**,
  and the CPU frame is byte-identical before and after the viewport use.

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