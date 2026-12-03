# S20 — Camera colour: finding the lever

Diagnostic only. No default pipeline changed. The Fujify engine is
byte-identical (hashes at the end), and GreyCard's default profile is
not replaced on the app path: the profile override is a diagnostic
export that the app never calls.

## 1. Which camera transform each engine uses

**GreyCard** develops with the file's own calibrations, read by rawler
and resolved by `color::profile_from_frame`:

| Calibration | Illuminant | XYZ → camera (row-major) |
|---|---|---|
| 1 | 17 (Standard A) | `1.606400 -0.994200 0.112000` · `-0.376000 1.209600 0.185300` · `-0.000700 0.054500 0.665400` |
| 2 | 21 (D65) | `1.342600 -0.633400 -0.117700` · `-0.424400 1.213600 0.237100` · `-0.058000 0.130300 0.598000` |

Because the file carries two calibrations, rawcolor blends them in
reciprocal temperature at the scene's as-shot CCT. Neither calibration
has a forward matrix. The working space is linear Rec.2020 D65.

**Fujify** decodes through `dnglab_ffi`, which calls rawler's
`color_matrix_find_first([D65, A, B, C, D50, …])`, adapts the chosen
matrix to D65 with Bradford, and inverts the row-normalised
`xyz2cam × sRGB→XYZ(D65)`:

| Item | Value |
|---|---|
| Illuminant | 21 (D65), the first available in rawler's preference order |
| Effective camera → linear sRGB | `1.238424 0.031490 -0.269914` · `-0.146979 1.557010 -0.410031` · `0.003726 -0.395366 1.391639` |

The effective matrix is exposed as `DecodedLinearRaw.CamToSrgb`. It is
row-normalised, so it cannot be fed back as a DNG matrix without
recovering the camera's channel scale. For the experiment the file's
own D65 calibration (illuminant 21 above) is used instead: it is the
matrix rawler hands Fujify, in rawler's camera units.

So the two engines use the same D65 matrix; the difference is that
GreyCard *interpolates it with Standard A* at the shot CCT, while
Fujify uses D65 alone.

## 2. Can GreyCard take an external matrix or profile?

Yes, at the develop boundary. `greycard_core::develop::DevelopSettings`
already has `profile: Option<Arc<color::Profile>>`, documented as "the
camera profile to develop with, in place of the frame's own
calibrations". `graycard-edit` can also name a DCP file through its
`Camera` section and a `Loader`. The vendored crates need no change.

The FFI did need a small patch: `preview::develop_working` built its
`DevelopSettings` with `profile: None`, and the reduced open in
`gc_image_open` used `DevelopSettings::default()`. Patch
`patches/0003-ffi-profile-override.patch` adds three diagnostic exports
and plumbs the override into both develops:

- `gc_debug_profile_set(engine, xyz_to_camera[9], forward, illuminant)`
  builds a `Profile` from one DNG calibration with
  `profile_from_calibrations` + `Profile::embedded`;
- `gc_debug_profile_clear(engine)`;
- `gc_debug_camera_profile_json(image, …)` returns the file's
  calibrations so the numbers above are read from the engine, not from
  a separate build.

No vendored GreyCard crate is patched by 0003, and the edit schema is
untouched. The app never calls these exports.

## 3. Experiment

One X-T4 RAF is the only Fujifilm original in `test_files/`; the other
Fujifilm files there are converter output and are excluded.

Every case goes through the same path, so framing is identical:

1. full open (`decode_full = 1`), full bin-1 demosaic, AsShot WB,
   base lift 1.050000 EV from Fujify's normalised lift, Exposure 0,
   `DynamicRange` 100, the official `provia.cube` verified by SHA-256,
   noise reduction 0, hot-pixel removal off;
2. `gc_debug_linear` returns the developed linear Rec.2020 picture;
3. a box resize to the embedded JPEG's 4416 × 2944;
4. `gc_debug_finish` applies GreyCard's scene placement, the Fujifilm
   stage and the output transform.

**Lens auto-scale is off in every case.** The FFI preview applies no
lens profile: `edit.lens` is read only for defringe, and the geometry
is the identity. GreyCard's desktop `lens` section (the source of the
3–4 % tighter framing in S17) is not on this path. All three cases
therefore share one frame and one resize, and registration cannot
decide the ranking.

| Case | Matrix |
|---|---|
| (a) | GreyCard's file profile, dual illuminant interpolation |
| (b) | Fujify's matrix: the file's D65 calibration alone |
| (c) | a colour-only 3×3 fitted to the 24 chart patches through case (a)'s finish and the verified PROVIA LUT |

The fit is done in linear Rec.2020 after the develop, before the
finish. Each row sums to one, so grey and brightness cannot be absorbed
by the fit. It is the same lever a camera-profile change acts on; it is
not a claim that the engine's matrix pipeline is being replaced.

### Results — X-T4, PROVIA, 4416 × 2944

| Case | Mask | ΔE00 mean | p95 | p99 | SSIM | hue mean | hue >15° | neutral patches | chromatic patches |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| (a) file profile | central 80 % | 7.32 | 22.78 | 43.20 | 0.6112 | 13.6° | 21.8 % | 4.06 | 5.01 |
| (b) Fujify D65 | central 80 % | **6.75** | 22.80 | 43.16 | 0.6111 | **11.3°** | **11.7 %** | 3.57 | 3.62 |
| (c) fitted 3×3 | central 80 % | **5.98** | 23.10 | 43.28 | **0.6116** | **7.1°** | **9.4 %** | **3.49** | **1.97** |
| (a) file profile | chart region | 9.06 | 39.74 | 55.68 | — | 16.1° | — | — | — |
| (b) Fujify D65 | chart region | **8.57** | 39.58 | 55.84 | — | **13.6°** | — | — | — |
| (c) fitted 3×3 | chart region | **8.21** | 39.81 | 55.84 | — | **12.4°** | — | — | — |
| (a) vs (b) | central 80 % | 1.14 | 1.81 | 3.40 | 0.9989 | 3.2° | 0.0 % | — | — |
| (a) vs (c) | central 80 % | 3.06 | 4.71 | 6.23 | 0.9986 | 9.3° | 0.7 % | — | — |

The fitted correction in linear Rec.2020 (rows sum to 1):

```text
[ 1.251609 -0.348781  0.097172 ]
[-0.004728  1.058397 -0.053669 ]
[ 0.073395 -0.051579  0.978183 ]
```

(b) reproduces old Fujify's S17 colour almost exactly (S17: mean 6.68,
chromatic 3.57, neutral 3.50), which confirms that the separating axis
was GreyCard's dual-illuminant interpolation, not the matrix data and
not the finish. The fitted matrix improves the chart patches further,
but its coefficient pattern is mostly a saturation/red-reproduction
boost and is fitted to one frame's 18 chromatic patches.

### Other bodies

| Camera | Profile | (a) file profile | (b) single D65 | Δ(a,b) |
|---|---|---|---|---|
| Canon EOS D60 (neutral) | single A? D65 | 12.06 / 28.54 / 42.12, SSIM 0.4295, hue 6.5° | 12.03 / 28.43 / 42.00, SSIM 0.4296, hue 6.5° | 0.03 |
| Nikon Z6 (neutral) | — | 13.32 / 40.75 / 54.88, SSIM 0.7379, hue 15.1° | 13.31 / 40.68 / 54.89, SSIM 0.7369, hue 14.5° | 0.01 |

Both are information only: no Fujifilm LUT and no chart fit. Their
file profiles are effectively single-illuminant, so replacing them
with a D65 calibration changes almost nothing. This does not make a
general claim about "cameras"; it says the dual-pair interpolation is
the X-T4 lever, and a single camera cannot support more than that.

## 4. Why both engines fall short in the highlights

The neutral ramp (right-hand column, L\* render / JPEG):

```text
lift +0.00 EV: 25.3/24.7  50.8/49.1  70.3/71.0  81.3/85.9  85.9/95.0  88.5/98.9
lift +0.25 EV: 30.2/24.7  55.4/49.1  73.9/71.0  83.1/85.9  87.3/95.0  89.6/98.9
lift +0.50 EV: 35.2/24.7  59.7/49.1  77.6/71.0  84.8/85.9  88.4/95.0  90.6/98.9
```

The base lift is a median match (1.05 EV, from the embedded JPEG's luma
quantiles), not a highlight match. Adding exposure lifts the top patch
from 88.5 to only 90.6 at +0.5 EV, while the midtones overshoot the
JPEG by 10 L\*. Exposure cannot fix the shoulder without breaking the
midtones. `DynamicRange` is 100 on this frame; Fujify's `drK` is zero
unless DR is 200 or 400, so the DR setting cannot explain the shortfall
and would only compress the highlights further if raised. The cause is
the tone curve: both engines' shared roll-off through F-Log2 and the
official LUT lands the top steps 4–10 L\* below a camera JPEG that
clips toward 99. Fixing it needs a camera-matching shoulder or a
highlight-lift stage before F-Log2, not a different exposure anchor or
DR value.

## 5. Recommendation

**Use Fujify's matrix for Fujifilm bodies that carry a dual
calibration: develop with the file's D65 calibration alone instead of
interpolating Standard A with it.** It recovers the old engine's
chromatic accuracy (5.01 → 3.62 ΔE00 on the chart patches, 13.6° →
11.3° mean hue) and is a one-field change at the develop boundary, not
a new stage. Do not apply it in this step.

**Ship a per-camera fitted matrix** only as a later, validated option.
It is the best number here (chromatic 1.97), but one frame, one
illuminant and 18 patches overfit easily; the fit also absorbs some of
whatever processing the camera JPEG contains.

### Risks

| Option | Risks |
|---|---|
| Keep GreyCard's profile | Leaves the X-T4 ~0.6 ΔE00 mean and 1.4 ΔE00 chromatic behind the old engine; no new maintenance, no new data. |
| Use Fujify's matrix (recommended) | A single matrix is less accurate away from D65 for a genuinely dual-illuminant body; the D65 preference is a heuristic. Applies only where a D65 calibration exists; other bodies keep their file profile. Needs a per-body regression pass when rawler's tables change. |
| Ship per-camera fitted matrices | Maintenance per body and per illuminant; overfit risk; the fit is derived from the camera JPEG, whose processing is unknown. A matrix fitted through an official Fujifilm LUT is derived from that LUT: the numeric coefficients are measurements, but redistribution of anything that embeds LUT-derived image data should be reviewed before release. Keep fits as data, not as LUT-derived images. |
| Rework the tone shoulder (not in S20) | Changes both engines' look and the default Fujify output; needs its own ground-truth step and mobile cost measurement. |

## 6. Default engine

No Fujify render code changed. Hashes reproduced by this step:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```