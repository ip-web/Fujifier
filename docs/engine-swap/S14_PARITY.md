# S14 — Where the GreyCard/Fujify parity gap comes from

Diagnostic only. No rendering behavior, stage order, unit or anchor was
changed. The S14 code adds two diagnostic-only FFI exports and two test
classes; the app never calls the exports and the default Fujify engine is
untouched.

## Method

Two diagnostic exports were added beside the preview ABI:

- `gc_debug_linear` — the developed linear working-space picture
  (linear Rec.2020), optionally cropped to a full-image ROI, with
  `reserved` bit 0 forcing a true bin-1 demosaic on a full open.
- `gc_debug_finish` — GreyCard's `finish_with` over a caller-owned
  linear working picture, sRGB-encoded f32 out. No develop, no resize.

They share `preview::develop_working` / `preview::prepare_working` /
`preview::finish_working` with `gc_preview`, so a measurement cannot
drift from the preview. ABI version stays 1; no existing struct changed.

Tests (`Fujify.Tests/GreyCardParityDiagnosticsTests.cs`):

1. synthetic ColorChecker-like patches + 16-step gray ramp + RGB ramps
   through the LUT finish operator (`gc_fujifilm_apply` vs
   `FLog2ColorPipeline`), and a synthetic 64x48 picture through both
   whole finishes on identical linear input;
2. reduced and full decode comparison for D60, X-T4 and Z6 (full
   demosaic forced for GreyCard), with grey-box conversion to a common
   linear-sRGB space and an 800 px common size for reduced pairs;
3. contact sheets (git-ignored, `TestResults/s14-parity/`) for neutral
   and PROVIA with Fujify, GreyCard and a ΔE00 heat map, plus the top
   hue-error tiles per camera.

## 1. Finish isolation

Identical linear Rec.2020 input.

| Test | Result |
|---|---|
| LUT finish operator (64 patches/ramps) | mean 0.006 code, max 0.052 code |
| Whole finish, PROVIA, all tone sliders 0 | ΔE00 mean 0.25, p95 1.49, p99 1.56; hue mean 0.1°, >15° 0.0% |
| Whole finish, PROVIA, Highlights +10 | ΔE00 mean 0.29, p99 1.64 |
| Real image PROVIA, Highlights 0 vs +10 | D60 2.61/2.61, X-T4 2.61/2.61, Z6 2.32/2.33 (mean ΔE00) |

The finish stage agrees. F-Gamut → F-Log2 → official LUT → sRGB →
linear Rec.2020 is numerically the same curve; the LUT operator is exact
to 1/20 of an 8-bit code. A tone slider set on the Fujify side but not
mapped to GreyCard changes nothing measurable at +10, so it is a latent
mapping gap (S16), not the source of the LUT-mode tail.

## 2. Decode isolation

Common space: GreyCard working linear Rec.2020 converted to linear sRGB
with the inverse F-Gamut matrix, then sRGB-encoded. Reduced pairs are
box-resampled to one 800 px size. ΔE00 and hue are on 8-bit codes.

| Camera | GreyCard reduced | Fujify 1600 | ΔE00 mean | p99 | hue >15° |
|---|---|---|---|---|---|
| D60 | 1029x685 (bin 3) | 1600x1065 | 3.54 | 16.59 | 8.9% |
| X-T4 | 1040x693 (bin 6) | 1600x1067 | 2.04 | 9.88 | 3.6% |
| Z6 | 1512x1006 (bin 4) | 1600x1065 | 1.71 | 3.97 | 1.0% |

| Camera | GreyCard full (bin 1) | ΔE00 mean | p99 | hue >15° | Binning: full→reduced vs reduced |
|---|---|---|---|---|---|
| D60 | 3088x2056 | 2.66 | 14.58 | 9.2% | ΔE00 1.90, hue 4.5° |
| X-T4 | 6240x4160 | 2.04 | 8.94 | 5.5% | ΔE00 0.75, hue 2.1° |
| Z6 | 6048x4024 | 1.68 | 3.71 | 1.5% | ΔE00 0.71, hue 2.3° |

White balance, as each engine's own AsShot→5500 K shift:

| Camera | GreyCard shift ΔE00 (p99) | Fujify matrix shift ΔE00 (p99) | Shifted images agree ΔE00 (p99) |
|---|---|---|---|
| D60 | 2.44 (5.71) | 9.39 (16.88) | 11.33 (23.12) |
| X-T4 | 6.34 (17.26) | 4.64 (12.65) | 3.91 (11.40) |
| Z6 | 12.00 (19.38) | 7.12 (13.04) | 12.93 (17.66) |

The full-resolution hue error tracks the LUT-mode tail almost exactly:

| Camera | Decode full hue >15° | PROVIA LUT hue >15° |
|---|---|---|
| D60 | 9.2% | 5.4% |
| X-T4 | 5.5% | 4.5% |
| Z6 | 1.5% | 1.2% |

That is the central result: once the finish operator is proven equal, a
hue tail of the LUT-mode size already exists in the developed pictures,
before any LUT.

## 3. Contact sheets and regions (git-ignored)

`TestResults/s14-parity/{Canon-EOS-D60,Fujifilm-X-T4,Nikon-Z6}.png`.

Largest PROVIA hue tiles, 8x8 grid on the 512 px preview:

| Camera | Tile | Location | Hue | ΔE00 | L / chroma / edge | Likely cause |
|---|---|---|---|---|---|---|
| D60 | (0,2) | x0-64, y85-127 | 18.2° | 5.07 | 42 / 9 / 51 | left vegetation/ground; low-chroma foliage where profile+WB offsets pass through the LUT |
| D60 | (0,1) | x0-64, y42-85 | 17.8° | 4.74 | 26 / 11 / 50 | shadowed tree line; decode/WB offset amplified in shadow chroma |
| D60 | (7,0) | x448-512, y0-42 | 17.0° | 5.53 | 59 / 10 / 53 | right tree edge; high edge energy, plus profile |
| X-T4 | (4,4) | x256-320, y170-213 | 10.5° | 4.58 | 54 / 34 / 18 | ColorChecker + bark; saturated patches fed slightly different scene values |
| X-T4 | (4,2) | x256-320, y85-127 | 9.4° | 4.15 | 53 / 26 / 23 | ColorChecker upper patches |
| X-T4 | (4,5) | x256-320, y213-255 | 9.0° | 5.05 | 45 / 33 / 15 | ColorChecker lower patches/bark |
| Z6 | (5,4) | x320-384, y170-213 | 7.8° | 3.19 | 52 / 27 / 14 | origami spikes; saturated orange/blue |
| Z6 | (2,4) | x128-192, y170-213 | 7.7° | 4.72 | 45 / 52 / 25 | globe; saturated blue/green |
| Z6 | (2,5) | x128-192, y213-255 | 7.5° | 4.55 | 44 / 50 / 21 | globe lower half |

D60's worst tiles are low-chroma vegetation; X-T4 and Z6's are the most
saturated objects in the frame. Both patterns fit a small input-chroma
difference being magnified by a strongly saturated LUT, not an
interpolation error.

Neutral-mode sheets show a uniform warm/green cast (ΔE00 mean 6.82–8.50)
and are dominated by the different display curves: GreyCard's scene tone
and output curve vs Fujify's neutral/display tone path. That is a look
difference, not a finish defect.

## 4. Ranked causes

| Rank | Cause | Evidence | Verdict |
|---|---|---|---|
| 1 | Camera profile / DCP + AsShot WB in decode | Full-resolution hue >15° is 9.2/5.5/1.5%, matching the LUT tail 5.4/4.5/1.2%; finish operator max 0.05 code | Acceptable new-engine look. Not a stage-order, unit or anchor defect in our stage, so do not tune GreyCard. |
| 2 | Reduced develop binning (bin 3–6 driven by the memory rule) | Full→reduced vs reduced: ΔE00 0.71–1.90, hue 2.1–4.5° | Acceptable for draft/mobile memory, but it is the second-largest input difference. S15 should let a quality ROI use bin 1 or a crop develop. |
| 3 | Demosaic algorithm (PPG/Markesteijn vs GreyCard) | Entangled with #1; full-res residual persists at bin 1 | Acceptable new-engine look. |
| 4 | AsShot WB implementation (GreyCard profile-ordered vs Fujify Bradford on decoded linear sRGB) | Same-target shifted images agree only ΔE00 3.9–12.9; as-shot shift magnitudes differ up to 4x on D60 | Keep on the risk list; it is a real input difference but not demonstrably a defect. |
| 5 | Unmapped Fujify tone controls | Highlights +10 changes nothing measurable in LUT mode today; no other tone control is written | Latent; S16 maps them. |
| 6 | Neutral display tone curve | Neutral ΔE00 mean 6.82–8.50 with uniform cast | Acceptable new-engine look. |
| 7 | Hue preservation reference | Both off with neutral tone; both on when tone is modified, but reference scenes differ if tone differs | Latent; re-check after S16. |

## Conclusion

The finish stage is not the cause. The parity tail is carried by the
developed scene: camera profile/DCP and AsShot WB first, reduced-develop
binning second. None of these is a defect in Fujify's own stage ordering,
units or F-Log2 anchor; the anchor and transfer curve are exact. GreyCard
should not be tuned to Fujify. The actionable quality lever is the
reduced develop resolution (S15), not the LUT finish.

## Default engine

`DefaultEngineByteIdentityTests` now also covers Z6. Hashes captured on
this step's code (Debug, 512 px):

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```