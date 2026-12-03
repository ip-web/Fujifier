# S26 — Export rail through GreyCard

GreyCard now writes the export: a full-resolution finish (Fujifilm finish
and LUT, curves, vignette, grain), then a linear-light Lanczos resize,
output sharpening on a downsize, the output space's primaries and curve,
TPDF dither at eight bits and ICC embedding. JPEG, PNG and TIFF 16/8-bit
are written by GreyCard; HEIC and UltraHDR come back as RGB16 for the C#
encoders; DNG stays on the Fujify rail and falls back per capability.
The default Fujify engine is byte-identical.

## ABI (version 2)

`gc_export(engine, image, *GcExportDesc, *GcExportInfo, error, error_len)`
takes a full-resolution open and the engine's current edit. The
descriptor carries the format, JPEG quality, long side, colour space,
sharpen level, flags (embed profile, dither), a generation, a progress
callback and either a destination path or a caller buffer.

- **Progress** is called at `decode`, `develop`, `finish`, `resize`,
  `sharpen`, `convert` and `encode`, with a fraction; the C# side maps
  it to `RenderProgress`.
- **Cancellation** is by generation: `gc_cancel(engine, g)` stops an
  export whose generation is `g` or lower. `CancellationToken`
  registration calls it, and the rail checks at every stage boundary.
- **Errors** are written to the caller's buffer; the return code is
  `GC_ERR_*` (`GC_ERR_CANCELLED` is 7).
- **Pixel formats** `GC_EXPORT_RGB16` (100) and `GC_EXPORT_RGBA16` (101)
  write 16-bit samples into `dst_pixels`. A null destination or a short
  one returns `GC_ERR_BUFFER_TOO_SMALL` with the size in `GcExportInfo`.

ABI 2 was a breaking change from ABI 1: the export descriptor grew.
S28 grew it again (ABI 3) with the author and copyright; the current
`GreyCardNative.AbiVersion` and Rust `GC_ABI_VERSION` are both 3.

## Stage order and the vendored patch

`native/greycard_ffi/patches/0004-export-finish-first.patch` adds to
`greycard-render`:

- `export::render_finish_first` — the finish at the picture's own size
  (through `finish_in_bands`, whose output sharpen works in 256-row
  bands), decoded back to linear light, then `render_from_linear`;
- `export::render_from_linear` — the linear-sRGB picture resized by the
  Lanczos-3 filter if the long side shrinks, sharpened after the resize
  (a downsize only), taken into the output space's primaries, encoded
  with the space's curve, dithered at eight bits and rounded at sixteen.

GreyCard's own `export::render` resizes before the finish. This is the
order Fujify's export uses and the order the step asks for:

```text
scene stages -> Fujifilm finish with LUT -> curves, vignette, grain
             -> Lanczos resize (linear light)
             -> output sharpen (downscale only)
             -> output matrix/TRC (five spaces) -> dither -> encode + ICC
```

The finish's internal output sharpen (GreyCard's `output_sharpen`, which
S19 maps from Fujify's Sharpness) still runs in the finish at full size;
the export's own `OutputSharpening` setting is the post-resize stage.
With Sharpness 0 the finish sharpen is off, so the default render is
unaffected.

## Field mapping

| `PhotoExportSettings` | GreyCard field | Conversion | Equivalent? |
|---|---|---|---|
| `Format` | `export::Format` | JPEG→Jpeg, PNG→Png, TIFF→Tiff, HEIC→RGB16 | native for JPEG/PNG/TIFF; HEIC via pixels |
| `Quality` | `Settings.quality` | identity, clamped 1…100 (Fujify uses 50…100) | exact for JPEG |
| `LongEdge` | `Settings.long_edge` | 0 → full size; never enlarges | exact |
| `ColorSpace` | `export::Space` | five spaces, same primaries/curves | exact units |
| `OutputSharpening` | `export::Sharpen` | Low/Standard/High → 0.45/0.55/0.65, 20 iterations; Off → none | approximate: GreyCard's RL blend is not Fujify's `OutputSharpener` |
| `EmbedProfile` | `Settings.embed_profile` | identity | exact |
| `UltraHdr` | `GC_EXPORT_RGB16`, full size, sRGB | C# `EncodeFromSdrBytes` pseudo-HDR gain map | **no exact equivalent**: the true scene-linear gain map is Fujify's; GreyCard returns the SDR picture |
| `Author` | — | JPEG Artist injected after the write | **no GreyCard equivalent**; PNG/TIFF/HEIC leave it out |
| DNG (`Format`) | — | — | **no GreyCard equivalent**; falls back to Fujify |

The GreyCard path writes no camera EXIF: `export::write` is called with
`Metadata::None`, so only the ICC profile is embedded. Fujify's
best-effort ExifTool copy is not run on this rail.

`RenderEngineCapabilities.ExportFormats` reports JPEG, PNG, TIFF and
HEIC. `FallbackRenderEngine.CanPrimaryExport` routes a request outside
that set (DNG) to Fujify and `ExportFallbackReason` gives the view a
visible reason, shown in the export modal. The modal also states the
wide-gamut limitation in every language: wide-gamut exports convert
pixels from a display-sRGB-limited result, so new colour outside sRGB is
not recovered.

## Memory

The rail holds the developed working picture, the finished f32 picture
and, on a resize, the Lanczos vertical pass's intermediate. It never
holds a second full-resolution working picture beyond that. Peak
working-set delta measured over a synthetic 12-byte-a-pixel source, RGB16
output, Standard sharpen (includes the caller's source and the output):

| Size | Full | 4096 | 2048 |
|---|---:|---:|---:|
| 12 MP (4000×3000) | 207 MB, 432 ms | 204 MB, 411 ms | 223 MB, 188 ms |
| 24 MP (6000×4000) | 412 MB, 866 ms | 581 MB, 626 ms | 300 MB, 222 ms |
| 45 MP (8192×5472) | 751 MB, 1626 ms | 870 MB, 828 ms | 664 MB, 320 ms |

Measured: `GreyCardExportTimingTests`, Release, Windows x64, one run per
cell, working set sampled every 5 ms, baseline after the source picture
is allocated. Source pictures are 137 / 275 / 513 MB. The 4096 cells are
larger than Full because the vertical intermediate is wider than the
output; a 2048 export is cheaper because the intermediate is narrow.
These are desktop numbers; no mobile build is attempted. The estimated
peak for a real RAW export adds the decoder's frame (reported separately
in S10/S11).

## Tests and measurements

### ICC

`GreyCardExportTests.Icc_TagContentIsIndependentForEverySpaceAndFormat`
exports an 8×8 neutral linear picture to JPEG, PNG and TIFF for all five
spaces, extracts the embedded profile independently (APP2 chunks, `iCCP`
zlib, TIFF tag 34675) and checks: the header size and `acsp`, `RGB `
data / `XYZ ` PCS, at least eight tags, a `desc` tag naming the space,
the `rXYZ`/`gXYZ`/`bXYZ`, `rTRC`/`gTRC`/`bTRC` and `wtpt` tags, and that
Skia parses the bytes. Measured, all 15 combinations pass. The
descriptions are `sRGB`, `Display P3`, `Adobe RGB (compatible)`,
`Rec.2020` and `ProPhoto RGB (compatible)`.

### Dither and rounding

- PNG with dither on is deterministic across runs and differs from
  dither off.
- 16-bit TIFF is identical with and without the dither flag (rounded).
- JPEG at quality 90 is identical with and without the flag; at 95 it
  differs. This is GreyCard's rule (`DITHER_JPEG_QUALITY = 95`).
- UltraHDR with a size or a non-sRGB space is refused before any work.

### Rail agreement (same linear picture)

`Rail_PostFinishStagesAgreeWithFujify` feeds the same neutral linear
picture to GreyCard's `render_from_linear` and to Fujify's
`ExportResampler` → `OutputSharpener` → `ExportColorProfiles`, 240×180
to a 120 px long side, 8-bit codes over 3 channels:

| Stages | Mean | p95 | Max | SSIM |
|---|---:|---:|---:|---:|
| resize + matrix/TRC | 0.001 | 0.002 | 0 | 1.0000 |
| resize + sharpen + matrix | 3.355 | 22.342 | 28.5 | 0.9618 |

Measured. The Lanczos and the matrix agree to the code; the difference
is the two output-sharpen implementations (both RL under a 0.55 sigma,
different blend and threshold). The dither hashes differ by design, so
dither is compared by determinism and mean, not per pixel.

### Camera parity at 2048 px

`GreyCardExportParityTests`, sRGB PNG, OutputSharpening Off, 2048 px,
AsShot, Exposure 0. ΔE00 is CIEDE2000 on 8-bit sRGB; the channel columns
are absolute code differences over R, G and B. Expected differences come
from the decode and camera-profile gap.

| Camera | Render | ΔE00 mean | p95 | max | SSIM | channel mean | p95 | max |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| Canon EOS D60 | neutral | 7.627 | 10.892 | 43.59 | 0.9456 | 18.452 | 34.0 | 151 |
| Canon EOS D60 | PROVIA | 2.012 | 6.399 | 42.20 | 0.9916 | 2.833 | 11.0 | 131 |
| Fujifilm X-T4 | neutral | 4.667 | 8.928 | 56.93 | 0.9330 | 9.931 | 23.0 | 164 |
| Fujifilm X-T4 | PROVIA | 1.720 | 3.347 | 46.51 | 0.9953 | 1.876 | 4.0 | 138 |
| Nikon Z6 | neutral | 6.474 | 9.464 | 20.95 | 0.9579 | 13.964 | 31.0 | 45 |
| Nikon Z6 | PROVIA | 1.717 | 3.343 | 18.28 | 0.9951 | 2.001 | 6.0 | 29 |

Measured, Release, one run, with the official LUT installed locally. The
PROVIA pairs agree more closely than neutral because the finish and LUT
shared by both rails dominate the difference; the neutral pair exposes
the camera-calibration gap. The gated test skips PROVIA where the LUT is
not installed; official LUTs are never committed.

### Cancellation

`Cancellation_MidExportAtEachStageLeavesNoFile` cancels when each stage
begins (`finish`, `resize`, `sharpen`, `convert`, `encode`) through the
progress callback. Measured: all five return `GC_ERR_CANCELLED` and leave
no output file. A generation cancelled before the export starts also
stops at the first stage. The rail holds no resources across the call;
the only file is written by `export::write` after the last stage, so a
cancel at or before `encode` leaves nothing behind.

## Risks and limits

- DNG is not on this rail; it falls back to Fujify with a reason.
- UltraHDR from GreyCard has the pseudo-HDR gain map
  (`EncodeFromSdrBytes`), not Fujify's scene-linear gain map. The true
  scene-linear path remains on the Fujify rail.
- No camera EXIF is carried; the file has its ICC profile only.
- The author is injected into JPEG but not PNG/TIFF/HEIC.
- Output sharpening is GreyCard's RL blend, not Fujify's exact one; the
  rail agrees to 0.001 codes without sharpen and 3.4 codes mean with it.
- Cancellation is checked at stage boundaries; a cancel during the
  finish takes effect when the finish returns.
- Peak working set at 45 MP is 751 MB (Full) to 870 MB (4096); export is
  a full-resolution desktop path, not an interactive one.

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