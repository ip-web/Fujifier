# S27 — Mosaic-crop develop for 100 % zoom

A 100 % view no longer demosaics the whole frame. The frame is prepared
once — levels, white balance, hot pixels, the CA correction, the
highlight reconstruction and the noise model — and that prepared mosaic
is cached. A view crops the prepared mosaic with a margin, demosaics
only the crop, finishes it with the same matrix and profile, and
returns the interior. The crop equals the same region of a full-frame
develop because every frame-global measurement is the whole frame's and
the margin covers every stage that reads only its neighborhood.

The default Fujify engine is byte-identical.

## Why the prepared mosaic, not a raw cut

The first version cut the raw mosaic before `prepare`. It was seam-free
once the frame's CA correction, hot-pixel repair and highlight
reconstruction were disabled, but with the default stages it measured a
ΔE00 mean of 0.84 (D60) and 0.64 (X-T4): those stages are global
measurements. The dual Bayer demosaic's threshold is also a whole-frame
decision (measured noise, or the flattest tile), and a crop's own
threshold changed the AMaZE/VNG4 blend across the region. Preparing the
whole frame and demosaicing the crop removes all of it at once.

The prepared cache is `Prepared::samples`: 4 bytes a sample, the active
area's. It is not the working picture (12 bytes a pixel) and there is no
whole-frame demosaic. At 26 MP it holds 104 MB; the full develop holds
312 MB.

## Crop and margin

`crop_margin(edit, width, height, cell)` is the largest of:

| Source | Reach |
|---|---|
| demosaic | 32 px (direction search and color interpolation) |
| denoise (NL-means), when it runs | search radius 7 + largest patch 8 |
| defringe, when it runs | its radius + 2 |
| Texture / Clarity / Structure, when they run | the full frame's radii (`radii`, `structure_radius`) |
| allowance | + 4 |

The result is rounded up to the mosaic cell (2 for Bayer, 6 for X-Trans)
and capped at 1024 px. The crop is the ROI plus the margin each side,
aligned to the cell so the CFA phase survives. The detail stages run on
the crop with the **full frame's** radii through
`local_contrast_reaching` (patch 0005); a crop's own radii would be the
crop's fractions of its long edge.

The crop path is used only for an unrotated full open with no geometry,
no DNG mosaic opcodes or warps, and no column/row black deltas. Anything
else develops whole.

## The S22 cache policy

`preview::crop_path_wanted` keeps the S22 behaviour:

- a cached detail result for the current edit is used and no crop runs;
- with no detail stage acting, a cached full develop is used and no crop
  runs;
- otherwise (no develop cache yet, or the detail result was not kept
  because it was over budget) the crop path runs.

The full-open detail cache and its budget are unchanged. The prepared
mosaic is a separate cache, measured once and kept for the life of the
open; `gc_set_crop_develop(engine, 0)` turns the crop path off, which
the timing test uses for the comparison.

## Seam

`GreyCardCropDevelopTests` develops a 512×384 centre region both ways
and compares the linear working pictures after a Rec.2020→sRGB
conversion, in CIEDE2000. ΔE00 is reported on means over the region.

| Camera | Edit | ΔE00 mean | p95 | max |
|---|---|---:|---:|---:|
| Canon EOS D60 | neutral | 0.0000 | 0.0000 | 0.007 |
| Canon EOS D60 | Texture 60, Clarity 40, Structure 30, NR 50, Defringe 40 | 0.0715 | 0.5644 | 2.942 |
| Fujifilm X-T4 | neutral | 0.0086 | 0.0000 | 4.630 |

Measured, Release, one run. The detail edit's p95 (0.56) and the X-T4
maximum (4.63) are a few pixels; the means are far under the 0.5 target.
The residual is the demosaic's border inside the 32-px halo and, for the
detail edit, the denoiser's own noise model measured on the crop. With
every global stage turned off, the dual threshold pinned and lens
correction off, the same comparison is 0.0463 mean (D60) and 0.0176
(X-T4), so the margin and the demosaic carry no seam of their own. Lens
correction must be off here: its resampling is whole-frame, so the crop
develop cannot reproduce it and a lens-corrected full develop is not a
seam measurement.

## First-ROI latency and peak

`GreyCardCropTimingTests`, gated by `FUJIFY_S27_TIMING=1`. Full open,
neutral edit, 512×384 ROI at 512×384, one run per cell; the working set
is sampled every 5 ms from after the open. "Image holds" is
`gc_image_memory` after the first ROI (mosaic + prepared cache or
developed picture). Sizes are the held-out frames, not synthetic.

| Camera | MP | Crop first ROI | Crop peak | Crop holds | Full first ROI | Full peak | Full holds |
|---|---:|---:|---:|---:|---:|---:|---:|
| Canon EOS D60 | 6.3 | 234 ms | 89 MB | 37 MB | 449 ms | 152 MB | 85 MB |
| Nikon Z6 | 24.3 | 959 ms | 380 MB | 140 MB | 1811 ms | 545 MB | 325 MB |
| Fujifilm X-T4 | 26.0 | 687 ms | 613 MB | 150 MB | 1051 ms | 610 MB | 348 MB |

Second ROI, same request: crop 45 / 39 / 23 ms (D60 / Z6 / X-T4); full
10 / 12 / 8 ms. The full path reuses its developed picture; the crop
path re-crops and demosaics a small region each time.

Measured. The first ROI is 1.5–1.9× faster and holds 2.1–2.3× less
afterwards. The 26 MP peak is not lower: X-Trans preparation allocates
full-frame f32 buffers (normalize, CA, the prepared mosaic) whose peak
is close to the full develop's; the Z6 and D60 peaks are lower. The
first ROI still pays one full-frame prepare for the global measurements;
what it skips is the whole-frame demosaic and the 12-byte working
picture.

Estimated for 12 MP and 45 MP, scaling the measured per-pixel costs
(not measured: no such frames are in the corpus): 12 MP first ROI
≈ 0.45–0.6 s crop against 0.9–1.1 s full, holding ≈ 60 MB against
≈ 150 MB; 45 MP ≈ 1.7–2.0 s crop against 3.3–3.7 s full, holding
≈ 260 MB against ≈ 600 MB. These are estimates only.

## Tests

- `CropRegionMatchesTheFullDevelop` — the seam table, D60 neutral and
  detail, X-T4 neutral.
- `Seam_WithoutGlobalStages` — the same comparison with CA, hot pixels,
  highlight reconstruction and lens correction off and the dual
  threshold pinned, to show the border itself carries no seam. Lens
  correction stays out because it resamples the whole frame, which the
  crop develop cannot reproduce.
- `CropPathIsChosenForAnUncachedRoi` — an uncached ROI renders at the
  requested size, leaves the full develop cache empty (detail cache 0
  bytes, 0 hits, 0 misses) and the image holds the prepared mosaic.
- `GreyCardCropTimingTests` — the latency and peak table, gated.

## Risks and limits

- The crop path holds a prepared full-frame mosaic (4 B/sample). On a
  mobile budget that is still a full-frame buffer; it is smaller than
  the working picture but not free.
- The first ROI pays one full-frame prepare (all global stages). It
  avoids the demosaic and the working picture, not every full-frame
  read.
- Geometry (crop, turn, straighten) and DNG opcodes or black deltas
  develop whole; the crop path is for the common unrotated 100 % view.
- The prepared mosaic is measured at AsShot and without the edit's
  white balance (applied to the crop afterwards). A diagnostic profile
  override set after the first crop is not reflected in the cache.
- The detail edit's p95 is 0.56 and the X-T4 maximum 4.63; the means are
  0.07 and 0.009.

## Default engine

No Fujify render code changed. The S14 hashes were reproduced by this
step's runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```
