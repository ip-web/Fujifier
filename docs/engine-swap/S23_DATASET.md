# S23 — Dataset audit of `fuji_samples/`

Diagnostic only. No default pipeline changed. `fuji_samples/` is user data:
this step reads it, never writes it, and nothing derived from it or from an
official LUT is committed. Intermediates live in the git-ignored
`TestResults/s23/`.

## 1. Method

- **Pairs** — `fuji_samples/*.raf` with the matching `*.jpg`. One JPEG name
  is transposed (`classic-chorme.jpg` vs `classic-chrome.raf`); it is paired
  by a distance-2 name match, not by a wildcard. Seven pairs, seven JPEGs.
- **Maker-note settings** — ExifTool 13.64 (the repo's legacy metadata tool,
  downloaded to `TestResults/tools/`, not committed) over the RAF. The
  in-engine audit (`GreyCardDatasetAuditTests`) re-reads FilmMode (`0x1401`),
  `DevelopmentDynamicRange` (`0x1403`), `DynamicRangeSetting` (`0x1402`) and
  `AutoDynamicRange` (`0x140b`) in-process so the valid/invalid decision does
  not depend on the external tool.
- **As-shot colour temperature** — `GcImageInfo.AsShotKelvin` from a
  metadata-only `gc_image_open`; i.e. the value the developing engine itself
  resolves from the file's AsShotNeutral.
- **LUT availability** — `OfficialLutService` over the official
  `gfx-eterna-55-3d-lut-v110/65Grid/F-Log2` pack under `fuji_samples/`.
  Every file is accepted only after the built-in SHA-256 check.
- **Pairing check** — the RAF's embedded JPEG and the full-size JPEG are
  decoded with their EXIF orientation, box-resized to a common 640 px long
  edge, and compared by normalized cross-correlation (NCC) with a
  scale/shift search. This tests the pair without involving the renderer.
- **Render registration** — a reduced GreyCard develop (bin 4) and the
  unchanged finish at 800 px long edge, against the JPEG at the same grid:
  same NCC/scale/shift search. The transform is scale + integer shift on a
  blurred luma pyramid; it does **not** model barrel distortion.

## 2. Inventory

`WB` is the Fujifilm WhiteBalance mode; `K` is the engine's as-shot CCT.
`Color` is Fuji's Saturation tag. Sharpness `Normal`, tone `0`, grain/color
chrome `Off`, WB shift `+0/+0` and Clarity `0` wherever a tag exists.

| Pair | Body | ISO | Exposure | WB | K | Film sim | DR | DR priority | HL/SH | Color | Sharp | NR | Clarity | Grain | Chrome / FX Blue | Lens corr. | JPEG |
|---|---|---:|---|---:|---|---|---|---|---|---:|---|---|---|---|---|---|
| `provia` | X100F | 200 | 1/80 f/8 | Auto | 5142 | PROVIA | 100 | Manual | 0/0 | 0 | Normal | 0 | — | Off | — | LM Opt. On | camera, 6000×4000 |
| `velvia` | X100F | 5000 | 1/125 f/2 | Auto | 4836 | VELVIA | 100 | Manual | 0/0 | 0 | Normal | 0 | — | Off | — | LM Opt. On | camera, 6000×4000 |
| `astia` | X100F | 320 | 1/100 f/2, −⅔ EV | Auto | 3762 | ASTIA | 100 | Manual | 0/0 | 0 | Normal | +4 | — | Off | — | LM Opt. On | **Lightroom 6.9**, 3479×5218 |
| `classic-chrome` (JPEG `classic-chorme`) | X100F | 2500 | 1/125 f/4 | Auto | 4821 | CLASSIC CHROME | 100 | Manual | 0/0 | 0 | Normal | +4 | — | Off | — | LM Opt. On | **Lightroom 6.9**, 6000×4000 |
| `provia2` | X-T4 | 160 | 1/750 f/5.6 | Auto | 5114 | PROVIA | 100 | Manual | 0/0 | 0 | Normal | 0 | 0 | Off | Off / Off | LM Opt. Off | camera, 6240×4160 |
| `bleach-bypass` | X-T4 | 160 | 1/105 f/7.1 | Auto | 5026 | BLEACH BYPASS | 100 | Manual | 0/0 | 0 | Normal | 0 | 0 | Off | Off / Off | LM Opt. Off | camera, 6240×4160 (portrait) |
| `astia2` | X-T4 | 320 | 1/4400 f/2.8 | Auto | 5372 | ASTIA | **200 (Auto)** | Auto | 0/0 | 0 | Normal | 0 | 0 | Off | Off / Off | LM Opt. Off | camera, 6240×4160 |

Bodies are **X100F** (X-Trans III) and **X-T4** (X-Trans IV); the two are not
the same sensor generation. The X100F files have no Clarity, GrainEffectSize
or ColorChrome tags at all; those are default/absent, not values to match.

## 3. Validity

A pair is a reference frame only if the JPEG is the camera's own rendering
and every setting that changes the camera render is reproducible by the
pipeline: tone, colour, clarity, grain, colour chrome and WB shift at
default, DR 100, and a verified official LUT for the film simulation.

| Pair | Verdict | Reason |
|---|---|---|
| `provia` | **reference** | camera JPEG; defaults; PROVIA LUT verified |
| `velvia` | **reference** | camera JPEG; defaults; VELVIA LUT verified |
| `provia2` | **reference** | camera JPEG; defaults; PROVIA LUT verified |
| `bleach-bypass` | **reference, approximate LUT** | camera JPEG; defaults, DR100. The official pack has no BLEACH BYPASS LUT; the app maps the sim to ETERNA Bleach Bypass, so the finish is the closest installed LUT, not the camera's own sim |
| `astia2` | **tagged, excluded** | DR is `Auto` at 200 %. `RawMetadataReader` reads only `0x1403` and returns 100 here, so the pipeline cannot even reproduce the DR priority |
| `astia` | **excluded** | JPEG exported by Lightroom 6.9, not the camera |
| `classic-chrome` | **excluded** | JPEG exported by Lightroom 6.9, not the camera |

Counts: **4 reference frames**, by body X-T4 2 / X100F 2; by film
PROVIA 2, VELVIA 1, ETERNA-BB (approximate) 1. No ASTIA reference, no
CLASSIC CHROME reference.

### Official LUTs installed

All ten official specs resolve from the local pack and pass SHA-256:

| Film | File | SHA-256 (prefix) |
|---|---|---|
| PROVIA | `FLog2_to_PROVIA_65grid_V.1.00.cube` | `322d1fc8…` |
| Velvia | `FLog2_to_Velvia_65grid_V.1.00.cube` | `80a9ac21…` |
| ASTIA | `FLog2_to_ASTIA_65grid_V.1.00.cube` | `16487190…` |
| CLASSIC CHROME | `FLog2_to_CLASSIC-CHROME_65grid_V.1.00.cube` | `43f7fc5f…` |
| CLASSIC Neg. | `FLog2_to_CLASSIC-Neg._65grid_V.1.00.cube` | `f890a58d…` |
| PRO Neg. Std | `FLog2_to_PRO-Neg.Std_65grid_V.1.00.cube` | `3cf53116…` |
| ETERNA | `FLog2_to_ETERNA_65grid_V.1.00.cube` | `5c0a909c…` |
| ETERNA BB | `FLog2_to_ETERNA-BB_65grid_V.1.00.cube` | `367024b3…` |
| REALA ACE | `FLog2_to_REALA-ACE_65grid_V.1.00.cube` | `a57a8473…` |
| ACROS | `FLog2_to_ACROS_65grid_V.1.00.cube` | `1e7b6c1b…` |

The BLEACH BYPASS film simulation has **no** matching official LUT; only
ETERNA Bleach Bypass exists.

## 4. Pairing and registration

### Embedded preview vs full JPEG (pairing only)

| Pair | Displayed size | NCC | Scale | Shift (px) |
|---|---|---:|---:|---:|
| provia | 6000×4000 | 1.0000 | 1.000 | 0.0, 0.0 |
| velvia | 6000×4000 | 0.9999 | 1.000 | 0.0, 0.0 |
| provia2 | 6240×4160 | 1.0000 | 1.000 | 0.0, 0.0 |
| bleach-bypass | 4160×6240 | 1.0000 | 1.000 | 0.0, 0.0 |
| astia2 | 6240×4160 | 1.0000 | 1.000 | 0.0, 0.0 |
| classic-chrome | 6000×4000 | 1.0000 | 1.000 | 0.0, 0.0 |
| astia (Lightroom) | 3479×5218 | 0.9864 | 1.144 | −2.9, 37.8 |

The camera JPEGs reproduce the RAF's embedded preview at the same size; the
only pair that does not is the Lightroom-resized ASTIA, which is already
excluded. Pairing is real.

### Render vs JPEG (what a fit would see)

Reduced GreyCard develop (bin 4), unchanged finish, 800 px long edge:

| Frame | Grid | NCC | Scale | Shift (px) | Develop |
|---|---|---:|---:|---:|---:|
| provia | 800×533 | 0.9978 | 1.000 | 0, 0 | 0.76 s |
| velvia | 800×533 | 0.9614 | 1.000 | 0, 0 | 0.83 s |
| provia2 | 800×533 | 0.9831 | 1.000 | 0, 0 | 0.87 s |
| bleach-bypass | 533×800 | 0.9942 | 1.034 | 0, 0 | 0.86 s |

The full-size camera JPEG and GreyCard's display size are the same active
area for every reference frame, so no crop is needed. Three frames register
at scale 1.000; the 55 mm BLEACH frame needs 1.034, the expected magnitude
of an in-camera lens correction the FFI preview does not apply. The
velvia NCC is lowest because the scene is a high-ISO concert with saturated
lighting, not because of geometry.

Consequently S24/S25 use a central 70 % window, exclude high-gradient JPEG
edges, and box-blur both images before fitting. That removes the border
scale difference and most sharpening/NR differences. It does not remove
barrel distortion in the outer frame; the central window is the mitigation.

## 5. Distribution and what it can support

| Axis | Reference frames | Verdict |
|---|---|---|
| Colour temperature | 4836 K (velvia), 5026 K (bleach), 5114 K (provia2), 5142 K (provia) | **Narrow daylight only.** No tungsten or shade reference. The excluded ASTIA is the only 3762 K frame. The data **cannot** test whether the dual-illuminant vs single-D65 difference depends on CCT |
| Dynamic range | 100 on all four; the only DR200 frame is excluded | No DR contrast |
| Colour content | saturated stage reds/purples (velvia), green/grey field (provia), blue sky + orange sign (provia2), black clothing + neutral background (bleach) | Some saturated and some neutral content, but no colour chart and no controlled illuminant |
| Bodies | X100F ×2, X-T4 ×2 | One scene per film; body-out and scene-out splits each leave one test scene per body |

**Flag:** four reference frames, two per body and two film simulations per
body at best, no colour chart, no CCT spread and no DR spread. The sample set
can locate a direction and an approximate size, but it cannot support
per-film or per-CCT-bucket claims with confidence, and a body-out test is
not independent because X100F and X-T4 differ in sensor generation.

## 6. Files and tests

- `Fujify.Tests/GreyCardDatasetSupport.cs` — sample discovery, LUT
  resolution, reduced develop/finish, JPEG decode, registration, masks and
  block-bootstrap metrics.
- `Fujify.Tests/GreyCardDatasetAuditTests.cs` — this audit; writes
  `TestResults/s23/dataset.csv` and prints the tables above.
- No production code changed.

## 7. Default engine

No Fujify render code changed. The default-engine hashes in
`DefaultEngineByteIdentityTests` are unchanged by this step:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```