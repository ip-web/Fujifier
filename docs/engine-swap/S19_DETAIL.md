# S19 — Detail stage mapping

Texture, Clarity, Structure, Defringe, sharpening and luminance noise
reduction now map to GreyCard's detail, lens-defringe, output-sharpen
and profiled-denoise stages. The default Fujify engine is byte-identical
and the S14–S17 GreyCard baseline is unchanged: with every detail control
at zero the edit sends no active stage, so the preview renders as it did.

## Mapping table

| Fujify control | Fujify range | GreyCard field | GreyCard unit/range | Conversion | Kind |
|---|---|---|---|---|---|
| Texture | −100…100 | `detail.texture` | −1…1 | `T / 100` | exact |
| Clarity | −100…100 | `detail.clarity` | −1…1 | `C / 100` | exact |
| Structure | −100…100 | `detail.structure` | −1…1 | `S / 100` | exact |
| Defringe | 0…100 | `lens.defringe`, `lens.defringe_purple_amount`, `lens.defringe_green_amount` | bool, 0…1 | on above 0.5; both amounts `D / 100` | approximate: one amount drives both hue windows; radius, threshold and window centres/widths stay GreyCard defaults |
| Sharpness (amount) | 0…100 | `output_sharpen.enabled`, `output_sharpen.amount` | bool, 0…2 | on above 0.5; `A / 50` | approximate: GreyCard's output unsharp mask is display-referred, Fujify's is a scene-linear log sharpening |
| Sharpen Radius | 0.5…3 px | `output_sharpen.radius` | 0.5…3 px | identity | exact unit |
| Sharpen Masking | 0…100 | `output_sharpen.threshold` | 0…0.1 | `M / 1000` | approximate: edge masking becomes the low-contrast protection threshold |
| Luminance NR | 0…100 | `noise.enabled`, `noise.profiled`, `noise.strength` | bool, bool, 0.1…3 | on above 0.5; `0.1 + 2.9 · N / 100` | approximate: one strength, no detail/contrast controls |
| Sharpen Detail | 0…100 | — | — | — | **no equivalent**; stays at 25 |
| NR Detail / NR Contrast | 0…100 | — | — | — | **no equivalent** |
| Color NR, Color Detail, Color Smoothness | 0…100 | — | — | — | **no separate equivalent**; GreyCard's profiled denoiser handles chroma as part of its one strength |
| Remove Hot Pixels | bool | — | — | — | **no FFI preview equivalent** |
| Dehaze | −100…100 | `detail.dehaze` exists | −1…1 | not sent | out of S19 scope; remains unmapped in S18's table |

The S18 capability table is split alongside this mapping, so the
controls with no equivalent (Sharpen Detail, NR detail/contrast, colour
NR and hot-pixel removal) are disabled individually rather than hidden
inside a whole-section switch. The approximate controls carry their
reason as a tooltip and the Detail section shows the combined note.

Two placement decisions:

- GreyCard's **capture** deconvolution (`sharpen`) is not written by the
  mapper. Fujify has no separate capture-sharpen control and the
  earlier steps' preview baseline was made with GreyCard's default
  capture stage; leaving it untouched keeps that baseline. Fujify's
  Sharpness control maps to GreyCard's **output** unsharp mask on top.
- The FFI preview applies noise, local contrast and defringe to the
  developed working picture after white balance and before geometry. The
  desktop GreyCard pipeline places noise earlier and defringe after
  geometry; the preview is directionally the same and the difference is
  stated rather than hidden.

## Round-trip, units and monotonic response

`GreyCardEditMapperTests`:

- `DetailUnitsAndRoundTrip` checks the exact JSON units (Texture 50 →
  0.5, Clarity −25 → −0.25, Structure 80 → 0.8, Defringe 40 → 0.4 for
  both windows, Sharpness 50 → amount 1.0, Radius 2 → 2, Masking 50 →
  threshold 0.05, NR 75 → strength 2.275), that `sharpen` is absent, and
  that `FromJson(ToJson(edit))` recovers every value.
- `DetailControlsAreMonotonic` checks strict monotonic JSON output for
  Texture, Clarity, Structure, Defringe, Sharpness amount, Radius,
  Masking threshold and NR strength over their slider ranges.
- `JsonIsAcceptedByGreyCardItself` feeds the full edit, including the new
  `detail`, `noise`, `lens`, `output_sharpen`, to GreyCard's own parser.

The Rust stage tests (`cargo test` in `native/greycard_ffi`) check the
copy baseline round trip, the fine-grating lift of Texture, and that the
profiled denoiser lowers a noisy flat field.

## Before/after samples

Reduced 1600 px opens, Neutral, AsShot, 1024 px target. Metrics on the
central 80 %: `hf` is fine-band luma standard deviation (3×3), `mid` the
mid-scale band (Radius 15), `broad` the wide band (fine minus Radius 50),
and `fringe` the weighted purple/green chroma deviation from a Radius-8
local mean.

| Camera | Control | hf | mid | broad | fringe |
|---|---|---:|---:|---:|---:|
| D60 | baseline | 0.0425 | 0.0989 | 0.1134 | 0.0273 |
| D60 | Texture +80 / −80 | **0.0487 / 0.0367** | 0.1055 / 0.0929 | 0.1153 / 0.1116 | 0.0277 / 0.0270 |
| D60 | Clarity +80 / −80 | 0.0424 / 0.0425 | **0.1200 / 0.0807** | 0.1422 / 0.0868 | 0.0276 / 0.0270 |
| D60 | Structure +80 / −80 | 0.0423 / 0.0427 | 0.1019 / 0.0960 | **0.1197 / 0.1072** | 0.0273 / 0.0273 |
| D60 | Sharpness +80 | **0.0948** | 0.1478 | 0.1245 | 0.0328 |
| D60 | Luminance NR +80 | 0.0425 | 0.0989 | 0.1134 | 0.0273 |
| D60 | Defringe +80 | 0.0427 | 0.0992 | 0.1135 | **0.0153** |
| X-T4 | baseline | 0.0322 | 0.1143 | 0.1566 | 0.0211 |
| X-T4 | Texture +80 / −80 | **0.0349 / 0.0300** | 0.1175 / 0.1115 | 0.1578 / 0.1554 | 0.0213 / 0.0210 |
| X-T4 | Clarity +80 / −80 | 0.0324 / 0.0319 | **0.1314 / 0.0974** | 0.1816 / 0.1317 | 0.0218 / 0.0206 |
| X-T4 | Structure +80 / −80 | 0.0322 / 0.0321 | 0.1168 / 0.1117 | **0.1614 / 0.1516** | 0.0211 / 0.0210 |
| X-T4 | Sharpness +80 | **0.0595** | 0.1368 | 0.1631 | 0.0230 |
| X-T4 | Luminance NR +80 | 0.0322 | 0.1143 | 0.1566 | 0.0211 |
| X-T4 | Defringe +80 | 0.0322 | 0.1143 | 0.1565 | **0.0151** |
| Z6 | baseline | 0.0129 | 0.0741 | 0.1199 | 0.0053 |
| Z6 | Texture +80 / −80 | **0.0152 / 0.0111** | 0.0763 / 0.0723 | 0.1206 / 0.1191 | 0.0055 / 0.0052 |
| Z6 | Clarity +80 / −80 | 0.0132 / 0.0127 | **0.0915 / 0.0584** | 0.1442 / 0.0974 | 0.0062 / 0.0046 |
| Z6 | Structure +80 / −80 | 0.0128 / 0.0130 | 0.0765 / 0.0717 | **0.1248 / 0.1149** | 0.0054 / 0.0052 |
| Z6 | Sharpness +80 | **0.0263** | 0.0856 | 0.1235 | 0.0054 |
| Z6 | Luminance NR +80 | 0.0129 | 0.0741 | 0.1199 | 0.0053 |
| Z6 | Defringe +80 | 0.0129 | 0.0741 | 0.1199 | **0.0048** |

Every mapped control moves the intended metric in the intended
direction on all three cameras: Texture changes the fine band, Clarity
the mid band, Structure the wide band, Sharpness the fine band, and
Defringe reduces the purple/green deviation metric by 44 % (D60), 28 %
(X-T4) and 9 % (Z6).

Luminance NR is a no-op on these three low-ISO frames: GreyCard's
profiled denoiser estimates no noise and correctly leaves them alone.
The stage itself is not a no-op: the Rust noisy-flat-field test and the
timing buffer below exercise a 2.5 strength and reduce fine-band energy.
A noisy corpus frame is not present, so the real-image NR sample is
reported as "no change", not as a failure.

## Time and peak memory

`gc_debug_stage` (diagnostic only; the app never calls it) runs one stage
over a caller-owned f32 working-space buffer. Release build, Windows
x64 desktop, one run, `FUJIFY_S19_TIMING=1`. Peak working-set delta is
sampled every 2 ms, measured after the caller buffer is allocated, so
it excludes that buffer and includes the stage's copy/scratch.

Texture/Clarity/Structure/Defringe take a `WorkingImage`, so their row
includes a full copy of the caller buffer; the copy-only row is the
baseline to subtract. Denoise and output sharpen work in place.

| Size | Stage | Time | Peak WS delta | Incremental over copy |
|---|---|---:|---:|---:|
| 12 MP (4000×3000) | copy baseline | 35.9 ms | 137.3 MB | — |
| 12 MP | Texture | 107.2 ms | 323.0 MB | 71.3 ms / 185.7 MB |
| 12 MP | Clarity | 80.3 ms | 290.6 MB | 44.4 ms / 153.3 MB |
| 12 MP | Structure | 94.8 ms | 285.7 MB | 58.9 ms / 148.4 MB |
| 12 MP | Defringe | 166.2 ms | 366.3 MB | 130.3 ms / 229.0 MB |
| 12 MP | Denoise | 487.4 ms | 183.9 MB | 487.4 ms / 183.9 MB |
| 12 MP | Output sharpen | 91.0 ms | 229.0 MB | 91.0 ms / 229.0 MB |
| 24 MP (6000×4000) | copy baseline | 73.3 ms | 274.7 MB | — |
| 24 MP | Texture | 192.9 ms | 641.4 MB | 119.6 ms / 366.7 MB |
| 24 MP | Clarity | 145.4 ms | 550.4 MB | 72.1 ms / 275.7 MB |
| 24 MP | Structure | 183.0 ms | 549.9 MB | 109.7 ms / 275.2 MB |
| 24 MP | Defringe | 327.3 ms | 732.4 MB | 254.0 ms / 457.7 MB |
| 24 MP | Denoise | 963.1 ms | 375.2 MB | 963.1 ms / 375.2 MB |
| 24 MP | Output sharpen | 174.5 ms | 457.8 MB | 174.5 ms / 457.8 MB |
| 45 MP (8192×5472) | copy baseline | 135.1 ms | 513.0 MB | — |
| 45 MP | Texture | 350.6 ms | 1197.9 MB | 215.5 ms / 684.9 MB |
| 45 MP | Clarity | 275.9 ms | 1080.8 MB | 140.8 ms / 567.8 MB |
| 45 MP | Structure | 333.7 ms | 1057.0 MB | 198.6 ms / 544.0 MB |
| 45 MP | Defringe | 655.4 ms | 1368.0 MB | 520.3 ms / 855.0 MB |
| 45 MP | Denoise | 1850.1 ms | 684.8 MB | 1850.1 ms / 684.8 MB |
| 45 MP | Output sharpen | 346.3 ms | 806.1 MB | 346.3 ms / 806.1 MB |

The synthetic scene is a mid-grey field with a fine grating, a broad
grating, a square edge and deterministic noise; stage strengths are
Texture/Clarity/Structure 0.8, Defringe 0.8, Denoise 2.5, Output sharpen
1.5 at radius 1.2. These are desktop numbers and are separate from the
S11/S13/S15 memory numbers. The binding mobile constraint is unchanged:
a reduced open stays at 1.0–1.5 MP, where these costs scale roughly with
pixels (Texture at 1.5 MP is about a 17 MB copy plus roughly 23 MB of
bands, about 40 MB in all; Denoise is the most expensive stage per
pixel).

## Risks and limits

- The preview's stage order (white balance → noise → local contrast →
  defringe → geometry) is an approximation of GreyCard's develop order.
- Texture/Clarity/Structure map the slider values directly, but the
  local-contrast operator is GreyCard's guided-filter band model, not
  Fujify's Phase 2 implementation; direction and scale are aligned, pixel
  parity is not claimed.
- Output sharpening is display-referred; Fujify's Sharpness runs in the
  scene-light log domain. Halos and radius behaviour differ.
- Capture sharpening stays at GreyCard's engine default; Sharpness 0
  does not remove it. Fujify's Sharpness control acts on top through
  output sharpening.
- Defringe drives both hue windows from one amount; radius, threshold and
  window widths are not exposed.
- Colour NR, NR detail/contrast and Sharpen Detail have no equivalent and
  are reported as approximate by the S18 capability table.
- A detail change clones the working picture each preview. At a reduced
  mobile open (1.0–1.5 MP) that is small; a full 26 MP open pays a
  312 MB clone before the stage, and a custom white balance can add a
  second copy for the shift. The finish-only cache still skips the
  develop when all detail controls are zero.
- A full 45 MP defringe peaks at about 1.37 GB incremental in this
  measurement, far outside a mobile budget.

## Default engine

No Fujify render code changed. The default-engine hashes are the S14
values and were reproduced unchanged by this step's runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```