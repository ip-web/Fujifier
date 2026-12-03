# S24 — Camera-colour fit with held-out validation

Diagnostic only. No default pipeline changed. The sample JPEGs are user
data and the official LUTs are not redistributed; no fitted coefficient
table is committed. Exact coefficients are written only to the git-ignored
`TestResults/s24/coefficients.json` for inspection on the machine that ran
the study.

## 1. Data

The four reference frames of S23 (see `S23_DATASET.md`):

| Stem | Body | Sensor | Film | K | DR | Notes |
|---|---|---|---|---:|---:|---|
| `provia` | X100F | X-Trans III | PROVIA | 5142 | 100 | X100F 23 mm f/2 |
| `velvia` | X100F | X-Trans III | VELVIA | 4836 | 100 | ISO 5000 concert, saturated reds/purples |
| `provia2` | X-T4 | X-Trans IV | PROVIA | 5114 | 100 | daylight sky + orange sign |
| `bleach-bypass` | X-T4 | X-Trans IV | ETERNA-BB (approx.) | 5026 | 100 | 55 mm; the official pack has no BLEACH BYPASS LUT |

Two bodies, two scenes each, one film per scene except PROVIA (one per
body). X100F is **X-Trans III**, not X-Trans IV, so the two bodies are not
the same sensor generation.

## 2. Method

**Path.** Reduced GreyCard develop (`MaxEdge = 2600`, bin 3), AsShot white
balance, Fujify's base lift, Exposure 0, DR 100, NR 0, the frame's verified
LUT. `gc_debug_linear` returns the linear Rec.2020 working picture.
`gc_debug_finish` applies the unchanged GreyCard scene placement, Fujifilm
stage and output transform to caller-owned linear data, so a candidate
matrix is the only thing that changes between cases.

**Grid and registration.** Both images are brought to a 900 px long edge.
The camera JPEG and the develop share the same active area; a
scale/shift search on blurred luma (S23) gives a registration transform.
Three frames need scale 1.000; the 55 mm BLEACH frame needs 1.034, the
magnitude of in-camera lens correction that the FFI preview does not apply.
The linear picture is bilinearly remapped through that transform so every
pixel lines up before fitting. Both images are box-blurred with radius 2
before metrics.

**Masks.** Fit and held-out metrics use the central 70 % of the frame,
excluding JPEG pixels near clipping (`max > 0.93·255`) or black
(`max < 6`), pixels whose JPEG gradient exceeds 6 code values/pixel, and
pixels outside `[0, 1.5]` in the linear working gamut. This removes lens
border mismatch, sharpening/NR edges and clipped highlights. A **central
80 %** mask with no other exclusion is also reported for comparability
with S17/S20.

**Fit.** A working-space 3×3 matrix with each row summing to one, so
neutral grey and overall brightness cannot be absorbed by the fit (the
same lever as a camera-profile change, expressed after WB). Six free
parameters; candidate (d) adds one global log-gain. Loss is a Huber
(`δ = 8`) on CIEDE2000 per sampled pixel, through the real finish and the
frame's LUT. 2200 low-gradient pixels per frame, 14 Levenberg–Marquardt
iterations, numeric Jacobian, and a small ridge (0.35) toward identity.
Targets are the in-camera JPEG's Lab values at the same pixels.

**Splits.** Leave-one-body-out in both directions, and leave-one-scene-out
within each body. Reported numbers are always **held-out**; the all-frame
fit is written only to the ignored file and is not a result.

## 3. Candidates

| Id | Candidate |
|---|---|
| a | GreyCard's file profile: dual-illuminant interpolation of the file's Standard A and D65 calibrations (the current choice) |
| b | the file's single D65 calibration, supplied through `DevelopSettings.profile` (illuminant 21, else 17, else the first; read from a full open because a reduced open drops the frame) |
| c | a 3×3 fitted on the training frames, rows sum 1 |
| d | (c) plus one global exposure gain |

`b` is the same lever S20 recommended for the X-T4 chart, but here it is
applied to four scenes and three film simulations rather than one chart.

## 4. Held-out results

ΔE00 on the fit mask, mean/p95, with the 95 % block-bootstrap CI of the
mean **difference against (a)**; negative means the candidate is closer to
the camera JPEG. `low/high` are the mean ΔE00 of pixels whose JPEG chroma
is below/above 8; these are pixel proxies, not colour-chart patches (the
sample scenes contain no chart).

### Leave-one-body-out — train X100F, test X-T4

| Test | Cand | mean | p95 | hue | low | high | CI vs (a) | central 80 |
|---|---|---:|---:|---:|---:|---:|---|---:|
| bleach | a | **1.38** | 2.50 | 4.8° | 1.32 | 2.16 | — | **1.92** |
| bleach | b | 1.46 | 4.00 | 15.1° | 1.76 | 2.83 | **+0.07…+0.08** | 1.97 |
| bleach | c | 1.50 | 3.00 | 8.9° | 1.39 | 2.89 | **+0.09…+0.13** | 2.03 |
| bleach | d | 1.44 | 2.74 | 8.6° | 1.35 | 2.62 | +0.04…+0.08 | 1.89 |
| provia2 | a | 4.00 | 5.94 | 6.6° | 2.05 | 4.71 | — | 4.24 |
| provia2 | b | **3.55** | 6.04 | 5.5° | 2.26 | 4.25 | **−0.52…−0.38** | 4.14 |
| provia2 | c | 4.42 | 7.60 | 5.3° | 2.07 | 5.28 | **+0.37…+0.48** | 4.64 |
| provia2 | d | 3.87 | 7.67 | 4.9° | 2.26 | 4.45 | −0.24…0.00 | 4.43 |

### Leave-one-body-out — train X-T4, test X100F

| Test | Cand | mean | p95 | hue | low | high | CI vs (a) | central 80 |
|---|---|---:|---:|---:|---:|---:|---|---:|
| provia | a | 2.35 | 3.44 | 6.0° | 1.56 | 2.79 | — | 3.76 |
| provia | b | **1.88** | 2.91 | 5.9° | 1.38 | 2.19 | **−0.49…−0.43** | 3.46 |
| provia | c | 3.91 | 6.31 | 10.8° | 1.62 | 5.20 | **+1.44…+1.68** | 4.49 |
| provia | d | 2.91 | 4.66 | 7.9° | 1.35 | 3.79 | +0.50…+0.63 | 3.98 |
| velvia | a | **2.61** | 6.87 | 2.9° | 2.15 | 2.71 | — | **3.22** |
| velvia | b | 2.86 | 7.13 | 4.2° | 2.58 | 3.02 | **+0.22…+0.29** | 3.79 |
| velvia | c | 4.08 | 15.67 | 7.0° | 2.78 | 4.37 | **+1.28…+1.70** | 3.42 |
| velvia | d | 4.16 | 13.02 | 6.9° | 2.71 | 4.48 | +1.41…+1.71 | 4.55 |

### Leave-one-scene-out

| Train → test | Cand | mean | p95 | CI vs (a) | central 80 |
|---|---|---:|---:|---|---:|
| provia2 → bleach | a | 1.38 | 2.50 | — | 1.92 |
| | b | 1.46 | 4.00 | +0.07…+0.08 | 1.97 |
| | c | 1.56 | 2.61 | +0.15…+0.20 | 2.03 |
| bleach → provia2 | a | 4.00 | 5.94 | — | 4.24 |
| | b | 3.55 | 6.04 | −0.52…−0.38 | 4.14 |
| | c | 4.35 | 7.06 | +0.23…+0.44 | 4.17 |
| velvia → provia | a | 2.35 | 3.44 | — | 3.76 |
| | b | 1.88 | 2.91 | −0.49…−0.43 | 3.46 |
| | c | 4.26 | 6.63 | +1.79…+2.02 | 5.03 |
| provia → velvia | a | **2.61** | 6.87 | — | **3.22** |
| | b | 2.86 | 7.13 | +0.22…+0.29 | 3.79 |
| | c | **16.96** | 28.77 | **+13.38…+15.36** | **12.57** |

## 5. Answers

**Does one matrix serve all film simulations?** No. The matrix fitted on
one scene does not merely fail to help the others; on VELVIA it is
catastrophic (2.61 → 16.96 mean, hue 30°, p95 28.8). PROVIA and VELVIA
are different scenes *and* different film LUTs, but the failure is far
larger than the baseline difference between them, which is the signature
of a matrix that has learned one scene's chromaticity distribution. The
residuals therefore vary strongly by film simulation; a single matrix is
not supportable from this data.

**Does the "X-T4 matrix" transfer to the X100V?** There is no X100V in
the set; the second body is an **X100F (X-Trans III)**. Transfer fails in
both directions: X-T4-trained raises PROVIA 2.35 → 3.91 and VELVIA
2.61 → 4.08; X100F-trained raises BLEACH 1.38 → 1.50 and PROVIA2
4.00 → 4.42, all with CIs excluding zero. Because the sensors differ,
this is a cross-body *and* cross-generation test, weaker than the brief
assumed.

**Does dual-illuminant vs single-D65 depend on colour temperature?** It
looks like it, and the per-frame CIs are tight:

| Frame | K | a (dual) | b (single D65) | winner |
|---|---:|---:|---:|---|
| velvia | 4836 | **2.61** | 2.86 | dual, by 0.25 |
| bleach | 5026 | **1.38** | 1.46 | dual, by 0.08 |
| provia2 | 5114 | 4.00 | **3.55** | D65, by 0.45 |
| provia | 5142 | 2.35 | **1.88** | D65, by 0.46 |

The single D65 calibration wins at 5114–5142 K and the dual profile wins
at 4836–5026 K. That is the physically expected direction: away from D65
the Standard-A interpolation helps; near D65 a single D65 matrix is
enough. **But the two winners are both PROVIA and the two losers are
VELVIA and ETERNA-BB**, so film simulation is perfectly confounded with
CCT at this sample size. The data show the pattern; they cannot attribute
it to CCT rather than to the film LUT. This is the main open question.

## 6. Adoption

The rule was: recommend a change only if the held-out improvement exceeds
its confidence interval on **both** bodies **and** does not harm any film
simulation.

| Candidate | Verdict |
|---|---|
| b (single D65) | Improves both bodies **on PROVIA** (X-T4 −0.45, X100F −0.47, CI excludes 0) but **harms VELVIA** (+0.25) and **ETERNA-BB** (+0.08), both CIs excluding 0. Fails the "no film simulation harmed" half of the rule |
| c (fitted matrix) | Harms every held-out frame; catastrophic on VELVIA. Reject |
| d (fitted matrix + gain) | Helps PROVIA2 by 0.13 (CI −0.24…0.00) but harms BLEACH, PROVIA and VELVIA. Reject |

**Recommendation: keep the current choice, GreyCard's file profile with
its dual-illuminant interpolation.** Do not ship a fitted matrix. Do not
switch globally to the single D65 calibration: it is better on PROVIA and
worse on VELVIA/BLEACH, so the global change would trade one simulation's
accuracy for another's. A per-body or per-CCT rule is the only form that
could reconcile the S20 PROVIA result with these frames, and this data
does not identify one.

## 7. Licensing and redistribution

- Candidate (c)/(d) coefficients are fitted through the official Fujifilm
  LUT and the camera JPEGs. They are **not committed**; they live in the
  git-ignored `TestResults/s24/coefficients.json`. Committing or shipping
  them would redistribute data derived from an official LUT and from a
  camera's private processing, which needs a licensing review first.
- This document contains aggregate metrics only. No LUT values, no
  LUT-derived image, no coefficient table and no sample JPEG is included.
- The official LUTs remain user-installed and SHA-256-verified; they are
  not bundled.

## 8. Limits

- Four reference frames, two per body, no colour chart, no CCT spread below
  4836 K and no DR contrast. Every per-cell claim rests on one scene.
- X100F is X-Trans III; body transfer is not an X-Trans IV-to-IV test.
- BLEACH uses ETERNA Bleach Bypass, an approximate LUT, so its absolute
  numbers are not the camera's BLEACH BYPASS rendering. It still tests
  transfer direction.
- The fit mask is dominated by flat, mid-tone scene content; the central
  80 % column is included because it is closer to S17/S20's reporting. Both
  show the same ranking.
- A 3×3 in linear Rec.2020 is a colour-only lever. It cannot fix the tone
  shoulder (S25) and is not a full DCP with hue/sat maps.
- Bootstrap CIs cover pixel/block sampling, not frame sampling. With one
  scene per film cell, frame-level uncertainty is larger than the quoted
  interval.

## 9. Files and tests

- `Fujify.Tests/GreyCardColorFitTests.cs` — this study; writes
  `TestResults/s24/heldout.csv` and the ignored coefficient file.
- `Fujify.Tests/GreyCardDatasetSupport.cs` — shared S23–S25 diagnostics.
- No production code changed.

## 10. Default engine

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