# S30 — Memory under real conditions

The prepared-mosaic cache now uses the S22 interactive budget and is
released when a full develop or export supersedes it. Real-RAW export
peaks with every detail stage acting put the 26 MP frame at 1.22 GiB and
the 61 MP frame at 2.71 GiB on this desktop; no export-only tiled detail
path is needed for a 3–5 GiB mobile cap at 24–26 MP.

The default Fujify engine is unchanged and byte-identical.

## Cache policy

`crop::full_prepared` admits the prepared mosaic only when its bytes fit
the engine's `detail_budget` — the same capability the S22 detail cache
uses. Over budget it still serves the crop, but does not keep the mosaic;
the next ROI prepares again rather than holding a full-frame buffer the
policy did not allow. `crop::release_prepared` clears it when
`develop_working` makes a full develop and when `gc_export` starts, so
the full-frame working and finished pictures get the room.

`gc_image_prepared_cache_info(engine, image, ...)` reports held bytes,
hits, misses, evictions and the budget. `gc_image_memory` continues to
include the prepared bytes.

### Tests

`GreyCardPreparedCacheTests`:

- a 1 MiB budget on the D60 full open keeps 0 bytes, misses once and
  evicts once; a second ROI misses again (no cache);
- the default 512 MiB budget keeps the D60 prepared mosaic, serves the
  second ROI as a hit, and a full develop releases it (bytes 0,
  eviction recorded).

Measured on the X-T4 during the memory run: **103,833,600 bytes
(99.0 MiB)**, 0 hits, 1 miss, 0 evictions after the first full-open ROI.
The A7R IV is orientation-transposed, so its crop path declines and no
prepared cache is kept.

## Measured peaks

`GreyCardMemoryReportTests`, gated by `FUJIFY_S30_MEASURE=1`, Release,
Windows x64. A full open; Texture 60, Clarity 40, Structure 30, Defringe
40, Luminance NR 50, sharpen radius 1.0/detail 50/masking 25; JPEG,
quality 90, no output sharpening. Working set sampled every 5 ms after a
trim; “peak” is the delta over the post-open baseline, “absolute” the
process peak. “Preview yes” holds a full-resolution preview open and one
512×384 ROI render; the export releases only its own prepared cache, so
the preview's holds stay in the baseline.

### Largest real RAW — Sony ILCE-7RM4, 61 MP (61.2 MP, 9504×6336)

| Output | Preview | Peak delta | Absolute peak | Seconds | Prepared |
|---|---|---:|---:|---:|---:|
| Full | no | 2704 MB | 2712 MB | 11.8 | 0 |
| 4096 | no | 2681 MB | 2683 MB | 9.6 | 0 |
| 2048 | no | 2676 MB | 2681 MB | 9.2 | 0 |
| Full | yes | 2680 MB | 2682 MB | 11.6 | 0 |
| 4096 | yes | 2680 MB | 2683 MB | 9.5 | 0 |
| 2048 | yes | 2683 MB | 2685 MB | 10.7 | 0 |

The 42 MP frame named in earlier notes is not in the tracked
`test_files/` corpus. `DSC00381.ARW` is the largest real RAW available
and is an ILCE-7RM4 at 61.2 MP; it is used as the upper bound. Its
orientation declines the mosaic crop, hence no prepared cache.

### 26 MP — Fujifilm X-T4 (6240×4160)

| Output | Preview | Peak delta | Absolute peak | Seconds | Prepared |
|---|---|---:|---:|---:|---:|
| Full | no | 1109 MB | 1115 MB | 4.7 | 0 |
| 4096 | no | 1198 MB | 1203 MB | 4.3 | 0 |
| 2048 | no | 1181 MB | 1191 MB | 3.7 | 0 |
| Full | yes | 1200 MB | 1202 MB | 4.8 | 99.0 MiB |
| 4096 | yes | 1220 MB | 1223 MB | 3.8 | 99.0 MiB |
| 2048 | yes | 1210 MB | 1212 MB | 3.7 | 99.0 MiB |

Measured, one run per cell. The 4096 cells are slightly above Full
because the Lanczos vertical intermediate is wider than the output.

## Estimated figures (clearly not measured)

Scaling the measured X-T4 per-pixel peak (not a second measurement):

| Frame | Estimated peak with preview |
|---|---:|
| 24 MP | ≈1.13 GiB |
| 26 MP | 1.22 GiB measured |
| 45 MP | ≈2.11 GiB |
| 61 MP | 2.71 GiB measured |

A mobile head adds its app baseline (UI, catalog, managed heap) to these
host peaks; that baseline was not measured in this step. Even so, the
26 MP export is 1.22 GiB on the host and leaves more than 1.7 GiB under
a 3 GiB cap, so the export does not require a tiled detail path at the
binding mobile sizes.

## Mobile conclusion

No export-only banded or tiled detail prototype was added. At the
binding 24–26 MP sizes the measured peak is 1.1–1.3 GiB; the 61 MP
desktop export is 2.7 GiB, under 3 GiB but with less margin. If a 45 MP+
mobile export becomes a target, the next lever is the detail stages'
full-frame intermediates (defringe and the local-contrast bands), which
are the same buffers S19 identified; the finish is already banded.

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