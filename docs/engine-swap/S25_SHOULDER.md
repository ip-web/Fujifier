# S25 — Highlight shoulder: analysis only

Diagnostic only. Nothing is applied by default and no production code
changed. The candidate shoulder is fitted and evaluated in test code over
caller-owned linear data; the app never runs it. Intermediates are in the
git-ignored `TestResults/s25/`.

## 1. Question and method

The S17/S20 chart showed both engines 4–10 L\* below the camera JPEG on the
top neutral steps, and a +0.25 EV lift could not close it without breaking
the midtones. S25 asks whether the shortfall is a scene tone shoulder
(before F-Log2), something the LUT carries, or a camera setting such as DR
priority — and tests a candidate correction on held-out frames.

- **Frames:** the four S23 reference frames (PROVIA ×2, VELVIA, ETERNA-BB
  approximate; K 4836–5142; all DR 100).
- **Neutral pixels:** inside the S24 fit mask, JPEG chroma C\* < 7,
  12 < L\* < 99. No chart exists in the sample set.
- **Pre-finish luminance:** Y = 0.2627 R + 0.6780 G + 0.0593 B of the linear
  Rec.2020 working picture (after decode, AsShot WB and profile, before
  GreyCard's scene tone / F-Log2 / LUT). Finished L\* comes from the
  unchanged finish, JPEG L\* from the camera JPEG, both at 900 px long edge
  and blurred with radius 2.
- **Bins:** equal-count neutral pixels ordered by log2 Y, 8 bins per frame.
- **Candidate shoulder:** `rgb *= 1 + k·s²`, `s = clamp((Y−0.25)/(0.90−0.25))`,
  applied per pixel before the finish. It preserves hue and acts only in
  the upper scene range. `k` is fitted by golden section on the training
  frames' neutral pixels with scene Y > 0.25, minimizing the squared
  finished-L\* error against the JPEG. Held-out frames are never used in
  the fit.

## 2. Transfer on neutral pixels (render L\* vs JPEG L\*)

`gap = JPEG L* − render L*`; a positive gap is the render being darker than
the camera. `n` is the number of neutral pixels in the bin. The bins are
equal-count, so a bin can be wide where the neutral distribution is sparse;
scene Y is the engine's linear working value (not a physical reflectance),
and the paired medians are what carry the transfer. A bin with fewer than
~100 pixels is not reliable.

### X-T4 PROVIA (`provia2`)

| bin | log2 Y | n | JPEG L\* | render L\* | gap |
|---:|---:|---:|---:|---:|---:|
| 0 | −4.47 | 797 | 62.6 | 62.6 | 0.0 |
| 1 | −2.67 | 796 | 65.3 | 65.8 | −0.5 |
| 2 | −2.56 | 796 | 67.1 | 67.6 | −0.5 |
| 3 | −2.42 | 796 | 69.0 | 69.5 | −0.5 |
| 4 | −2.11 | 796 | 77.7 | 75.5 | +2.1 |
| 5 | −1.83 | 796 | 80.5 | 78.5 | +2.0 |
| 6 | −1.68 | 796 | 82.9 | 80.2 | +2.7 |
| 7 | −1.12 | 796 | 86.1 | 82.3 | **+3.9** |

### X-T4 ETERNA-BB (`bleach-bypass`)

| bin | log2 Y | n | JPEG L\* | render L\* | gap |
|---:|---:|---:|---:|---:|---:|
| 0 | −5.72 | 2201 | 13.8 | 12.3 | +1.5 |
| 1 | −5.13 | 2200 | 16.1 | 15.2 | +0.9 |
| 2 | −4.98 | 2201 | 17.6 | 17.2 | +0.4 |
| 3 | −4.84 | 2200 | 19.5 | 19.5 | 0.0 |
| 4 | −4.72 | 2200 | 21.4 | 21.8 | −0.4 |
| 5 | −4.49 | 2201 | 23.8 | 24.6 | −0.8 |
| 6 | −3.38 | 2200 | 65.9 | 67.5 | −1.6 |
| 7 | −1.61 | 2201 | 88.3 | 86.2 | **+2.1** |

### X100F PROVIA (`provia`)

| bin | log2 Y | n | JPEG L\* | render L\* | gap |
|---:|---:|---:|---:|---:|---:|
| 0 | −5.62 | 341 | 13.2 | 14.8 | −1.6 |
| 1 | −5.29 | 341 | 15.8 | 17.4 | −1.6 |
| 2 | −5.13 | 340 | 18.2 | 20.1 | −1.9 |
| 3 | −4.96 | 341 | 20.9 | 22.8 | −1.8 |
| 4 | −4.73 | 341 | 25.2 | 27.0 | −1.8 |
| 5 | −4.40 | 340 | 31.8 | 33.2 | −1.4 |
| 6 | −4.03 | 341 | 38.9 | 40.6 | −1.8 |
| 7 | −1.96 | 341 | 46.0 | 48.9 | **−2.8** |

### X100F VELVIA (`velvia`)

The concert has almost no neutral pixels: 8–9 per bin, all in deep shadow,
so these rows are not reliable.

| bin | log2 Y | n | JPEG L\* | render L\* | gap |
|---:|---:|---:|---:|---:|---:|
| 0 | −5.50 | 9 | 12.6 | 13.7 | −1.0 |
| 1 | −5.40 | 8 | 12.8 | 15.3 | −2.5 |
| 2 | −5.37 | 9 | 13.3 | 15.3 | −2.0 |
| 3 | −5.34 | 8 | 12.7 | 16.1 | −3.4 |
| 4 | −5.30 | 8 | 12.7 | 16.5 | −3.7 |
| 5 | −5.25 | 9 | 13.2 | 17.2 | −3.9 |
| 6 | −5.22 | 8 | 13.8 | 18.1 | −4.3 |
| 7 | −4.06 | 9 | 14.3 | 19.2 | **−4.9** |

**Reading.** Only `provia2` and `bleach-bypass` reach the bright neutral
range (top bins at 86–88 L\*). Both show the camera brighter than the
render there (+3.9 and +2.1 L\*). `provia`'s brightest neutral bin is only
46 L\* and `velvia`'s is 14 L\*, so neither can measure the highlight
shortfall at all. The common shape where it is observable is a steeper
camera curve: brighter than the render in the top bins, slightly darker in
the midtones (bleach −1.6 at 66 L\*, provia −2.8 at 46 L\*). That is a tone
curve, not an exposure offset, and it is consistent with S20's chart in
direction — but much smaller than the chart's 4–10 L\* at 95–99 L\*.

## 3. Held-out shoulder

The optimizer always drives `k` to its upper bound (3.0). With only
`provia2` and `bleach` having pixels above the shoulder start, the loss is
identified by one or two frames; this is a fit degeneracy, not a converged
correction.

| Held-out | k | ΔE00 base → shoulder | 95 % CI of difference | top-2-bin neutral gap base → shoulder |
|---|---:|---|---|---|
| bleach-bypass | 3.00 | 1.41 → 1.39 | −0.02…−0.01 | +0.3 → +0.2 L\* |
| provia | 3.00 | 2.35 → 2.35 | 0.00…0.00 | −2.3 → −2.3 L\* |
| provia2 | 3.00 | 4.01 → 3.97 | −0.05…−0.03 | +3.3 → +2.6 L\* |
| velvia | 3.00 | 2.61 → 2.61 | 0.00…0.00 | −4.6 → −4.6 L\* |

The shoulder is harmless but not a validated fix: the largest held-out
improvement is 0.05 ΔE00, and it closes 0.7 L\* of a 3.3 L\* gap on the one
frame with a usable highlight ramp. Training highlights above Y = 0.25
were 1739–4473 pixels per split, almost all from `provia2`/`bleach`.

Why the bound: a squared shoulder that starts at Y = 0.25 is nearly flat at
provia's 46 L\* and below, so it cannot lower the render there, and it is
steepest exactly at provia2's 86 L\* bin where the camera is brighter. The
optimizer therefore keeps increasing `k`; there is no data to stop it.

## 4. Where does the shortfall belong?

- **Not DR priority.** All four reference frames are DR 100; the only
  DR200 frame was excluded in S23 because the pipeline reads DR as 100.
  Raising DR would compress highlights further, not lift them.
- **Not a single LUT defect.** The LUT is a fixed transform per film; the
  residual changes sign between frames at lower L\* and is positive at the
  bright end of both frames that have one. A LUT-only defect would have to
  be luminance-dependent in a way the same LUT shows on every film.
- **Consistent with a scene-referred tone curve.** A gain that rises with
  scene luminance, applied before the finish (and therefore before
  F-Gamut/F-Log2), reduces the measured gap on `provia2` and `bleach`; a
  constant exposure cannot, and S20 showed it breaks the midtones. The
  camera curve is steeper than the render's: higher in the top bins,
  slightly lower in the midtones.

The honest conclusion is therefore: **the evidence points to the tone
shoulder being scene-side, before F-Log2, but the S23 reference frames do
not contain enough bright neutral content to fit or validate a correction.**
The strong evidence remains the S17/S20 chart frame, which is outside this
sample set.

## 5. Candidate correction and cost

No correction is recommended for adoption. For completeness, the tested
candidate is a per-pixel luminance-dependent gain before the finish. Its
cost at 12/24/45 MP, measured in this step's Release suite, single-thread,
in place (the pipeline already owns the float picture):

| Pixels | Time | Extra bytes in place | Extra bytes out of place |
|---|---:|---:|---:|
| 12 MP | 116 ms | 0 | 137 MB |
| 24 MP | 238 ms | 0 | 274 MB |
| 45 MP | 475 ms | 0 | 514 MB |

Measured in the Release test build, single-thread, in place (the pipeline
already owns the float picture). The operation is memory-bound and linear;
mobile time will be larger and is not measured here. In place it adds no
buffer, but the finish still allocates its own sRGB output (12 bytes per
pixel), which the pipeline already pays.

## 6. Recommendation

- **Do not apply a shoulder by default.** The candidate is not validated, the
  fit is at its bound, and the held-out gain is within noise.
- **Next step:** add reference frames that contain bright, neutral highlights
  at DR 100 on both bodies (a grey card in sun, a white object clipping, or a
  chart frame), so a shoulder can be fitted on a real ramp and tested on a
  different one. Without that, the S20 chart remains the only evidence.
- If a correction is ever pursued, test a full scene-curve match (highlight
  lift plus a small midtone tie-down), not a highlight gain alone, because
  the observed residual is a curve-shape difference.

## 7. Licensing and limits

- No coefficient is committed. The shoulder is a diagnostic in test code;
  the sample JPEGs and the official LUTs are not redistributed. A committed
  `k` would be fitted data derived from a camera JPEG and official-LUT
  output and would need a licensing review.
- Four frames, no chart, no bright neutral content in three of them, no DR
  contrast, and a confound between film simulation and colour temperature.
- The neutral selection (JPEG C\* < 7) is a pixel proxy, not a chart.
- Timings are desktop; mobile is not measured.

## 8. Files and tests

- `Fujify.Tests/GreyCardShoulderStudyTests.cs` — this study; writes
  `TestResults/s25/transfer.csv`, `heldout.csv`, `cost.csv`.
- `Fujify.Tests/GreyCardDatasetSupport.cs` — shared S23–S25 diagnostics.
- No production code changed.

## 9. Default engine

No Fujify render code changed. The default-engine hashes in
`DefaultEngineByteIdentityTests` are unchanged:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```

## 10. Consolidated S23–S25 verdict

**Held-out comparison.** The S24 tables are the held-out result: no fitted
matrix or gain beats GreyCard's current dual-illuminant file profile on any
held-out frame; every fitted matrix is worse, and one cross-scene case
(PROVIA → VELVIA) is catastrophic. The file's single D65 calibration helps
both PROVIA frames (0.45–0.47 ΔE00, CI excludes 0) and harms VELVIA and
ETERNA-BB (0.08–0.25 ΔE00, CIs exclude 0), so it fails the "no film
simulation harmed" rule.

**Does any candidate beat the current choice with confidence?** No. The
only confident improvements are film/CCT-specific and trade one simulation
for another. GreyCard's file profile stays; no default change is
recommended. The shoulder candidate is not identified on this data and its
largest held-out gain is 0.05 ΔE00.

**Licensing and redistribution.** All fitted coefficients, LUT-derived
images and sample-derived tables are kept in the git-ignored
`TestResults/` and are not committed or shipped. The committed documents
contain aggregate metrics only. Any future decision to ship a fitted
profile must first clear the fact that it is derived from official
Fujifilm LUT output and the camera's private JPEG processing; the official
LUTs themselves remain user-installed and SHA-256-verified.

**Remaining risks.** Four reference frames, no colour chart, no
tungsten/shade reference, no DR contrast, an approximate ETERNA-BB LUT,
and X100F (X-Trans III) standing in for a second X-Trans IV body. Film
simulation and colour temperature are confounded, so the apparent CCT
trend in S24 cannot be separated from the film LUT. Bootstrap intervals
cover pixel blocks, not frames. Mobile timing of a shoulder is unmeasured.

**Recommended next step.** Collect reference frames that this set lacks:
a colour chart and a bright neutral highlight ramp at DR 100, under at
least two illuminants (daylight and tungsten/shade), with PROVIA plus at
least one non-PROVIA simulation on *both* bodies. Then repeat S24's
held-out body/scene splits and S25's shoulder fit. Only if that data shows
a per-body or per-CCT rule that beats the current profile on both bodies
without harming any simulation should a default change be proposed.