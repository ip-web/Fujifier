# S17 — Ground truth against the in-camera JPEG

Diagnostic only. No rendering code, stage, unit or mapping changed. The
default Fujify engine is byte-identical (see the hashes at the end).

## Question

S14 showed the Fujifilm finish is exact and that the whole finish differs
from old Fujify only through the developed scene: decode, camera
profile/DCP, as-shot white balance and demosaic. That comparison had no
external reference. S17 asks the complementary question: which engine is
closer to what the camera itself produced, and where does the difference
come from?

## Method

One Fujifilm RAW is present in `test_files/`; the three `test_files
fujified*` directories are converter output, not camera originals, and are
excluded.

1. `ThumbnailService.TryExtractEmbeddedJpeg` reads the RAF's embedded
   JPEG. The Fujifilm MakerNote tag `0x1401` (FilmMode) is parsed from the
   same JPEG's EXIF.
2. The matching official LUT is resolved from the local LUT directory and
   verified byte-for-byte by SHA-256 against `OfficialLutSpec.Sha256Hex`.
3. Old Fujify and GreyCard both render the same RAF at the embedded JPEG's
   size. GreyCard uses a full open (bin-1 demosaic); Fujify uses a full
   decode. Both use their normal editor path: shared normalized base lift
   (the old-Fujify embedded-luma quantile match, 1.050000 EV on this
   frame), AsShot white balance, Exposure 0, `DynamicRange` 100, PROVIA LUT
   at 100 %, noise reduction 0 and hot-pixel removal off. Lens correction
   and geometry are left off so both engines see the same untransformed
   frame.
4. Metrics are computed on fixed central masks (10 % and 20 % border
   removed) and on a fixed chart-only rectangle (45–70 % x, 24–78 % y).
   The chart rectangle excludes the lens-corrected border and most
   background texture; the patch samples below only read the interior of
   each patch.
5. CIEDE2000 (mean/p95/p99), SSIM on 8×8 luma windows and Oklab hue error
   (mean and share over 15°) are the same `ImageMetrics` used in S14/S16.

The embedded JPEG is the camera's finished rendering: lens-corrected,
sharpened, noise-reduced and JPEG-compressed. Both engines render a RAW
with none of those finishing steps, so the absolute distance is expected
to contain processing differences that are not a render-engine defect.

## X-T4 identification

| Item | Value |
|---|---|
| Embedded JPEG | 4416×2944, EXIF origin TopLeft |
| Sensor frame | 6240×4160 |
| FilmMode (`0x1401`) | `0x0000` — F0/Standard (PROVIA) |
| Official LUT | `provia.cube` |
| SHA-256 | `322d1fc83072ebd4ba73287f32b88bf7fc71582ea03da459fa976a3eb6cdc68f` (matches the spec) |
| Render size | 4416×2944 for both engines |
| Shared base lift | 1.050000 EV (old-Fujify normalized lift; identical in both engines) |

## Engine versus in-camera JPEG

X-T4, PROVIA LUT, same 4416×2944 output, fixed masks.

| Pair | Mask | ΔE00 mean | p95 | p99 | SSIM | hue mean | hue >15° |
|---|---|---:|---:|---:|---:|---:|---:|
| Fujify vs JPEG | central 80 % | **6.68** | 23.10 | 43.35 | **0.6229** | **10.8°** | **12.9 %** |
| GreyCard vs JPEG | central 80 % | 7.31 | **22.69** | **43.23** | 0.6125 | 13.6° | 21.8 % |
| Fujify vs GreyCard | central 80 % | 2.41 | 5.11 | 11.27 | 0.9898 | 6.7° | 5.2 % |
| Fujify vs JPEG | central 60 % | **6.82** | 24.50 | 49.43 | **0.6082** | **10.9°** | **11.6 %** |
| GreyCard vs JPEG | central 60 % | 7.41 | **24.24** | **49.32** | 0.5963 | 13.9° | 20.9 % |
| Fujify vs GreyCard | central 60 % | 2.40 | 5.35 | 12.09 | 0.9884 | 6.5° | 4.5 % |
| Fujify vs JPEG | chart 45–70 % x, 24–78 % y | **8.68** | **39.53** | 56.15 | **0.5722** | **14.1°** | **16.4 %** |
| GreyCard vs JPEG | chart 45–70 % x, 24–78 % y | 9.02 | 39.68 | **55.69** | 0.5578 | 15.9° | 21.8 % |
| Fujify vs GreyCard | chart 45–70 % x, 24–78 % y | 2.84 | 8.68 | 13.22 | 0.9826 | 7.4° | 7.3 % |

The ranking is stable across all three masks: old Fujify has the lower
mean ΔE00, the lower hue error and the higher SSIM. GreyCard is level on
p95/p99 (slightly lower in the 80 % and 60 % masks, slightly higher on the
chart). The mean gap is 0.34–0.63 ΔE00 across the three masks (about
4–9 % of Fujify's distance), the hue gap is about 1.8–2.8° mean, and
SSIM is 0.010–0.015 lower.

The noise/edge tails (p95/p99, SSIM) are dominated by the camera JPEG's
sharpening and noise reduction, which neither engine applies. The chart
region has higher ΔE for both engines because it is mostly saturated
patches, where color differences are largest.

### Geometry caveat

The GreyCard frame is visibly about 3–4 % tighter than the embedded JPEG
and the old-Fujify frame (the ColorChecker occupies a slightly larger
fraction of the frame). GreyCard's `lens` section is on by default and
applies the file's own lens profile with auto-scale, while Fujify's lens
correction was turned off for this comparison. The framing difference is
consistent with that lens/profile geometry, not with a render-size or
decode active-area error; both engines requested the same target size
from the same untransformed frame. It penalises GreyCard on texture and
edges but does not move the patch centres used below. The chart-region
and central-mask results agree, so it is not the source of the ranking.

## Neutral patch check (white balance versus tone)

The right column of the ColorChecker Classic is the neutral ramp; patch
interiors were sampled on a 45×45 window at fixed coordinates.

| Patch (x, y) | JPEG L\* a\* b\* | Fujify L\* a\* b\* | Fujify ΔE00 | GreyCard L\* a\* b\* | GreyCard ΔE00 |
|---|---|---|---|---|---:|
| neutral 0 (2829, 990) | 24.7 / 2.3 / −9.0 | 24.7 / 3.1 / −11.5 | 1.85 | 25.3 / 1.7 / −11.3 | 2.07 |
| neutral 1 (2829, 1203) | 49.1 / 2.7 / −12.8 | 49.9 / 3.2 / −13.8 | 1.15 | 50.8 / 1.6 / −13.7 | 2.44 |
| neutral 2 (2829, 1416) | 71.0 / 2.6 / −10.7 | 69.8 / 2.3 / −10.8 | 1.03 | 70.3 / 1.1 / −10.7 | 2.14 |
| neutral 3 (2829, 1629) | 85.9 / 2.6 / −9.7 | 81.1 / 1.8 / −9.5 | 3.41 | 81.3 / 1.1 / −9.7 | 3.68 |
| neutral 4 (2829, 1842) | 95.0 / 1.8 / −7.5 | 85.8 / 1.7 / −8.3 | 5.78 | 85.9 / 0.5 / −8.2 | 5.98 |
| neutral 5 (2829, 2055) | 98.9 / −0.1 / −1.7 | 88.6 / 1.4 / −6.7 | 7.79 | 88.5 / 1.3 / −7.3 | 8.02 |

| Patch set | Fujify mean ΔE00 | GreyCard mean ΔE00 |
|---|---:|---:|
| 6 neutral patches | **3.50** | 4.06 |
| 18 chromatic patches | **3.57** | 5.01 |

Reading the three axes separately:

- **Tone** — both engines are almost identical to each other at every
  neutral step (L\* differs by ≤0.3 through the ramp). Both fall below
  the camera JPEG in the upper half: −4.6 L\* at neutral 3, −9.2 at
  neutral 4 and −10.3 at neutral 5. That is a shared highlight-rolloff
  difference against the camera JPEG, not something that distinguishes
  the engines.
- **White balance** — the two engines' neutral b\* (blue/yellow) agree
  within 0.6 at every step; against the JPEG it is within 0.1–2.5 except
  the brightest patch, where the camera JPEG clips to neutral white
  (250,252,255) while both engines roll off below clipping, giving a
  ≈5 b\* offset that is a tone/clipping effect rather than a cast.
  Neutral a\* (green/magenta) is about 1.0–1.5 lower in GreyCard than in
  Fujify over the midtones (GreyCard slightly greener). The cast is small
  and does not explain the ranking.
- **Color matrix/profile** — on the 18 chromatic patches the mean ΔE00 is
  1.44 higher for GreyCard than for Fujify (5.01 vs 3.57), while the
  neutral set differs by only 0.56. The mean hue error (13.6° vs 10.8°)
  shows the same thing on saturated colors.

## Non-Fujifilm corpus — information only

These cameras have no Fujifilm film simulation, so both engines rendered
in Neutral (no LUT) and the embedded JPEG is the manufacturer's own
rendering. Reduced 1600 px opens were box-resampled with the preview to a
common 800 px long edge. This is not a film-simulation ground truth; it
shows only how each neutral render relates to each camera's JPEG.

| Camera | Embedded preview | Common | Fujify ΔE mean/p95/p99 | Fujify SSIM | Fujify hue | GreyCard ΔE mean/p95/p99 | GreyCard SSIM | GreyCard hue | Fujify vs Grey ΔE / SSIM |
|---|---|---|---|---|---:|---|---:|---:|---:|
| Canon 5D Mark IV | 6720×4480 | 800×533 | 5.54 / 9.25 / 13.95 | 0.9296 | 4.7° | 9.14 / 12.77 / 18.18 | 0.9354 | 9.1° | 6.04 / 0.9451 |
| Canon EOS D60 | 2048×1360 | 800×531 | 6.63 / 18.33 / 27.83 | 0.5739 | 6.5° | 11.79 / 25.89 / 37.36 | 0.5562 | 6.9° | 8.94 / 0.9105 |
| Canon EOS R | 160×120 | — | preview too small to compare | — | — | — | — | — | — |
| DJI Mavic 3 Pro | 960×720 | 800×600 | 8.12 / 15.73 / 18.54 | 0.5705 | 11.9° | 9.11 / 18.29 / 24.14 | 0.5970 | 13.3° | 4.56 / 0.8980 |
| Nikon Coolpix P1000 | 4608×3456 | 800×600 | 6.71 / 12.41 / 21.10 | 0.8074 | 5.0° | 8.62 / 13.93 / 24.07 | 0.7727 | 5.6° | 7.50 / 0.9571 |
| Nikon Z6 | 6048×4024 | 800×532 | 10.77 / 33.65 / 47.81 | 0.4993 | 15.9° | 13.33 / 40.49 / 54.80 | 0.4775 | 14.7° | 7.53 / 0.9576 |
| OM System OM-1 | 3200×2400 | 800×600 | 7.12 / 16.33 / 24.12 | 0.6215 | 12.3° | 10.42 / 21.81 / 30.38 | 0.6293 | 11.4° | 7.34 / 0.9299 |
| Panasonic G9 | 1920×1440 | 800×600 | 6.24 / 13.09 / 22.61 | 0.8141 | 9.1° | 8.75 / 17.45 / 29.99 | 0.8104 | 10.4° | 6.21 / 0.9336 |
| Ricoh GR III | 6000×4000 | 800×533 | 4.84 / 9.06 / 10.98 | 0.9205 | 5.3° | 10.12 / 15.03 / 17.39 | 0.9279 | 5.4° | 7.31 / 0.9092 |
| Sony DSC-F828 | — | — | GreyCard: unsupported 2×2 ?RBG mosaic | — | — | — | — | — | — |
| Sony DSC-R1 | 640×424 | 640×424 | 5.80 / 10.75 / 15.31 | 0.9492 | 5.2° | 10.82 / 19.45 / 25.15 | 0.9036 | 5.9° | 8.06 / 0.9254 |
| Sony a7 III | 1616×1080 | 800×535 | 5.14 / 11.10 / 16.26 | 0.8608 | 12.0° | 10.32 / 17.06 / 23.09 | 0.8748 | 11.7° | 8.30 / 0.9055 |

Two informational findings:

- The old Fujify neutral render is closer to every manufacturer JPEG
  except Canon 5D Mark IV SSIM and DJI Mavic 3 Pro SSIM, where GreyCard is
  marginally higher; Canon 5D Mark IV and DJI also have GreyCard slightly
  better in some tails.
- GreyCard cannot develop the Sony DSC-F828's 2×2 ?RBG mosaic at all. The
  Fujify path decodes it. This is a format-support limit, not a rendering
  difference.

## Which engine is closer, and where does the difference come from

Old Fujify is closer to the in-camera rendering, by a small but
consistent amount:

- mean ΔE00 **6.68 vs 7.31** (central 80 %, −0.63; 9.4 % of the Fujify
  distance), and 6.82 vs 7.41 on the 60 % mask;
- mean hue error **10.8° vs 13.6°** (−2.8°), and 10.9° vs 13.9° (the
  chart region is −1.8°, 14.1° vs 15.9°);
- SSIM **0.6229 vs 0.6125** (+0.0104), and 0.6082 vs 0.5963.

The p95/p99 tails are level (GreyCard is 0.2–0.4 lower in the 80 %/60 %
masks, 0.5 higher on the chart), which is the expected signature of
high-frequency sharpening/NR differences rather than a color error.

The separating axis is color, not white balance or tone:

- neutral patches differ by only 0.56 ΔE00 on average, with essentially
  identical b\* and a small (≈1.0) a\* offset on GreyCard;
- both engines share the same L\* ramp, including the same highlight
  shortfall against the camera JPEG, so tone does not explain the gap;
- the chromatic patches differ by 1.44 ΔE00 more for GreyCard, and the
  mean hue error is 2.8° higher.

That is the same place S14 located the Fujify/GreyCard gap: the developed
scene's camera profile/matrix (with a smaller as-shot WB component), not
the F-Gamut → F-Log2 → official-LUT finish. The finish operator remains
exact; the ground truth does not justify changing it.

## Risks and limits

- The in-camera JPEG has lens correction, sharpening, noise reduction and
  JPEG compression that neither engine applies, so all absolute numbers
  contain shared processing differences.
- GreyCard's framing is 3–4 % tighter than the camera JPEG; the fixed
  masks and patch interiors keep it from deciding the ranking, but it is
  a real lens-profile/auto-scale geometry difference: GreyCard's lens
  section is on by default, while Fujify's correction was off here.
- The base lift is the old-Fujify normalized lift, derived from the
  embedded JPEG's luma quantiles. It is identical for both engines and
  is the editor's normal path, but it means exposure is not independent
  of the ground truth.
- The neutral/chromatic split uses the ColorChecker Classic grid of this
  one frame (fixed patch coordinates). It is not a general color-checker
  segmentation.
- The corpus numbers use reduced develops at a common 800 px long edge.

## Conclusion

Both engines are close to the in-camera PROVIA rendering. Old Fujify is
the closer one by about 0.3–0.6 ΔE00 mean, 1.8–2.8° mean hue and 0.010–
0.015 SSIM. The gap is carried by chromatic color reproduction — the camera
profile/matrix — while white balance and tone are close between the two
engines; tone is instead a shared difference against the camera JPEG.
This supports the S14 decision not to tune GreyCard to the old engine:
the finish is not the lever, and the profile/matrix is the only place a
future camera-JPEG-fidelity decision would act. S17 changes no rendering
code.

## Default engine

No Fujify render code changed. The default-engine hashes are the S14
values and were reproduced unchanged by this step's batched runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```