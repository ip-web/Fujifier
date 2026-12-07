# S40 — GreyCard retouch on the FFI rail

This note records the retouch (spot removal / healing / clone / fill) port
onto the vendored GreyCard engine. It is the second stage after S38 that
runs in the FFI develop rather than in the finish.

Status: Step 1 schema test, Step 2 native wiring, Step 3 C# mapper,
Step 4 WB fine shift mapping implemented. Fill, Red-eye and Lens blur
remain unsupported and are surfaced with a notice.

## Where the stage runs

The FFI develop order is `preview::apply_detail_stages_for_frame`:

1. denoise (`preview.rs:742-758`)
2. **retouch** — the new stage
3. local contrast (`preview.rs:760`)
4. dehaze
5. defringe
6. masks' develop-side deltas
7. capture sharpening (`preview.rs:804`)

Retouch therefore runs on the scene-linear picture after white balance and
noise reduction and before the detail stages, matching the old engine's
Stage A.2b (`RawPhotoRenderEngine.cs:1144`).

## Coordinates

One helper, `SpotCoordinateMapper`, owns every conversion; the pointer
(`DisplayedNormalizedToUncropped`/`UncroppedToDisplayedNormalized`), the
overlay (`PhotoEditorView.SpotOverlay.cs`) and the native writer
(`GreyCardRetouch.cs`) all call it. Three frames are named:

- **source**: the RAW's own orientation, W over H. The native retouch
  runs here before geometry; native patch points and offsets are both
  over the source **width** (`retouch.rs`, `scale=image.width`).
- **plane**: the display orientation after the edit's quarter turns and
  mirror, before crop. Saved spot `Points` and `SourceOffsetX/Y` are
  normalized here: x over the plane width, y over the plane height.
  `Size` is a fraction of the plane's long edge.
- **canvas**: the plane after the edit's crop and, for a straighten or
  a keystone, the largest upright fit the vendored `Geometry` takes.
  This is the engine's frame and the editor's `ReferencePixelWidth/
  Height`; the pointer and the overlay measure it, and it is what the
  single-source preview renders.

`PlaneToNative` turns a plane point through the turn, mirror, fine angle
and keystone into source width units; `PlaneOffsetToNative` maps both
endpoints so the keystone is exact; `NativeRadius` turns the saved
long-edge fraction into the native width fraction. The canvas is
`CanvasSize`, the fit is the vendored `effective_crop`/`largest_fit`.
Round trips (`screen -> plane -> source -> native` and back) hold to
`1e-4` of the frame in `SpotViewContractTests`.

No stored field is reinterpreted: the saved JSON keeps the same points,
offsets, size, feathers and opacity. The earlier mapper wrote plane
coordinates as if there were no turn, mirror, straighten or keystone;
that writer was wrong, not the stored values.

## Single-source preview

While `Spots.Count > 0` and the GreyCard seam is active (not crop mode,
not compare), the editor renders the engine frame **once** at full
resolution, keyed by the edit (the mapper JSON, the base lift, the
as-shot white balance and the overlay flags), never by the view. The fit
view is that bitmap scaled by the view matrix; a lower zoom is the same;
a higher zoom is a crop of it at 1:1, placed at the ROI. Zooming and
panning make no engine request; an edit replaces the source. Clearing
the last spot releases it.

Memory at 24 MP: the source is one BGRA bitmap, 96 MB (2.4e7 x 4), plus
one view crop bounded by the physical viewport (about 10 MB at 2K). A
fit view no longer copies a second full buffer. Zero spots keep the
reduced preview and the byte identity.

The GreyCard wrapper used to send the display size as the ROI of a
whole-frame request; on a turned canvas the engine measured that rect
against the turned canvas and cut the develop before stretching it. It
now sends a zero ROI, the engine's own "whole picture" (`preview.rs`
`roi_region`). The Fujify Skia GPU finish no longer draws the GreyCard
editor preview while that seam is active, so the shown picture is the
one the ROI and the export develop.

## Old-versus-native differences

- Heal: old `ApplySpots` uses frequency-separation healing with a box blur
  of `round(r*0.6)` and a 12-spoke auto-source search. Native
  `retouch::apply` blurs with sigma `radius/2` and searches a 2.2/3.2
  radius ring. The chosen source and the edge softness can differ; the
  visible result is approximating, not bit-identical.
- Feather: old `inner = r*(1 - feather*0.8)`; native
  `inner = r*(1 - feather).max(0.02)`.
- Remove and Heal are the same old algorithm; both map to native `heal`.
- Fill is a content-aware box fill in the old engine and has no native
  execution; it is skipped.
- Red-eye and Lens blur are skipped. The mapper writes no patch for them.

## WB fine shift

`GreyCardEditMapper` now takes optional `asShotKelvin`/`asShotTint` and,
when `WbShiftRed` or `WbShiftBlue` is non-zero, writes a custom white
balance:

```
targetK   = clamp(baseK - Blue*150 + Red*75, 2000, 10000)
targetTint= clamp(baseT + Red*3.5 - Blue*1.0, -100, 100)
```

For `WhiteBalancePreset.AsShot`, `base` is the image's as-shot
Kelvin/tint; otherwise it is resolved with
`WhiteBalanceMath.PresetToTemperatureAndTint`. Zero shift keeps the old
JSON byte-identical. When the as-shot values are unknown the shift is
skipped and the engine raises a notice.

## Cache and ROI

Retouch bypasses the S22 detail cache while patches exist; the cache key
also carries the retouch object. The ROI rail takes the full develop
(`crop_path_wanted` returns false with patches), so the 100 % view and the
export share one developed picture.

## Tests

- Rust: `edit_round_trips_retouch_patch`,
  `edit_retouch_patch_rejects_unknown_method`,
  `gc_edit_set_json_round_trips_retouch`,
  `retouch_patch_applies_and_opacity_zero_is_no_patch`,
  `retouch_patch_is_deterministic`,
  `retouch_moves_the_detail_cache_key`.
- C#: `GreyCardRetouchMapperTests` and `PhotoEditorRetouchVmTests`.
- Native: `GreyCardRetouchNativeTests` skips without a RAW.

## ABI, fingerprint and snapshots

The C ABI surface is unchanged (`GC_ABI_VERSION` stays 8). The FFI source
fingerprint changed and `native/greycard_ffi/FINGERPRINT.txt` was
refreshed. Vendored code is unchanged, so
`VENDORED_SNAPSHOT.sha256` is unchanged but re-checked. Android `.so`
files must be rebuilt with `scripts/build-greycard-ffi-android.ps1` before
testing on a phone.

## Preview parity (diagnosis)

The fit preview and the zoomed ROI must show the same retouch as the
full-resolution develop, which is the export's reference. Measured on
master with `GreyCardRetouchParityTests` (Canon-EOS-D60.CRW, one heal
and one clone): the fit preview differs from a downscale of the full
develop by max 192.0 and mean 5.64 per channel, while the ROI at 2x, 4x
and 8x equals the matching crop of the full develop exactly (0.0).

The cause is the fit path's source, not the ROI rail:

- the editor opens the preview at `MaxEdge` as a reduced, binned
  demosaic (`GcImageData::Reduced`, `lib.rs`), and the fit preview
  renders that picture (`PhotoEditorViewModel.RenderActivePreviewAsync`),
  so the retouch runs at the binned width (about one third here);
- the retouch parameters already scale with the working width
  (`greycard-edit/src/retouch.rs`: radius × width, heal sigma = r/2,
  rings 2.2r/3.2r, feather), but the binned demosaic carries different
  pixels and the integer kernel rounding differs, so the automatic heal
  source and the patch edge land differently;
- the ROI rail is already exact: `crop_path_wanted` returns false with
  patches and the full develop is cropped (`preview.rs`);
- zero patches show the same fit-vs-downscale gap (max 145.0, mean
  5.25), which is the inherent binned-decode difference; the retouch
  adds the remaining ~47 max.

### Parity rule and tolerance

The fix routes the fit preview through the full-resolution develop:
`PhotoEditorViewModel.RenderActivePreviewAsync` asks for the full image
when `HasRetouchOrLensBlurModifications` is set, so the fit preview
renders the same full develop as the ROI and the export and is resized
by the engine's own Lanczos kernel. Measured after the fix: fit vs
downscale max 0.0 / mean 0.0 at 1600x1065, and ROI max 0.0 at 2x, 4x
and 8x. Zero patches keep the reduced preview path byte-identical
(still max 145 / mean 5.25, the inherent binned-decode gap). Tolerance:
max <= 2 per channel at the same output size; the remaining variation
is decide-order rounding, not the retouch.

The follow-up (`fix/retouch-view-parity`) measured the remaining app
path: the fit render set the reference from its 1600-wide output while
the ROI was read as source pixels, the mapper ignored orientation, and
the wrapper's whole-frame ROI cut a turned canvas. After the coordinate
contract and the single-source preview: the fit request targets the
canvas exactly, a zoom makes no second engine request, the mapper
matches the geometry oracle to `1e-4`, and the real-RAW changed-pixel
box/centroid sits -0.6..3.7 px from the contract point with a radius
ratio 0.98..1.01 (was 1973 px and 0.674 for a quarter turn). The
contract gates are `SpotViewContractTests` (Fast, 57 cases) and
`GreyCardRetouchViewNativeTests` (Native, 6 cases).
## Retouch latency (S42 measurement)

Measured on `Canon-5D-Mark-IV.CR2` (6720x4480, 30.1 MP), GreyCard,
through `GreyCardRetouchLatencyTests` and the editor's real
single-source path:

| step | time |
|---|---:|
| engine, plain cold / plain again (S22 cache) | 4118 / 1311 ms |
| engine, spot / spot again | 2563 / 2430 ms |
| editor to 30 MP bitmap: first / second / move / opacity / radius / toggle | 2437 / 2929 / 2966 / 2921 / 3588 / 2647 ms |

Decode and demosaic are cached at open and do not repeat. The default
noise stage is off (~0-40 ms), so a frame cache just before the retouch
saves little; every spot edit bypasses the S22 entry and repeats the
whole develop. Capture sharpen measures ~0.5-0.7 s and the full-frame
finish, encode and 30 MP bitmap ~1.3 s + 0-1 s, so those dominate.

A pre-retouch cache would key the post-denoise frame on the edit with
the retouch and the post-retouch stages cleared (white balance,
exposure, lens, mono filter, noise) plus the image handle, and would be
invalidated by any upstream change; its value is one 12-byte-per-pixel
working frame, 365 MB at 30.1 MP. It does not address the measured
bottleneck and is not added here.

The next step is a dirty-region update after retouch: re-render the
changed spot's box plus the spatial stages' kernels through the ROI
path and composite it into the single source. It must fall back to the
whole frame when diffusion/halation glow, a local-contrast or dehaze
radius larger than the margin, geometry, or any non-spot upstream edit
can change pixels outside the box, and when capture sharpen's
whole-frame automatic threshold/blend is not available from a cached
full-frame pass. Until that lands, the queue is single-flight and the
editor shows the refining chip while the old picture stays visible.

## Dirty-region spot updates (S43)

Status: implemented on branch `perf/retouch-dirty-region`. A spot edit
still renders one full-resolution develop the first time; every later
add, move, resize, opacity change, mode toggle or delete re-renders
only the pixels it can change and composites them into the one source
bitmap. The coordinate contract, the single-source zoom, the initial
preview fix and the single-flight gate are unchanged. Zero-patch output
and the saved edit JSON are unchanged.

### What is cached and what re-runs

While a retouch is active, the whole-frame develop keeps, on the open
GreyCard image:

- the scene-linear working picture **before the retouch** (after white
  balance, lens, mono filter and noise; 12 bytes a pixel);
- the capture sharpen's whole-frame **L\* plane**, when its automatic
  threshold is on (4 bytes a pixel);
- the patches with the sources the whole-frame pass chose.

The region rail (FFI `gc_preview_region`, ABI 9) crops that base at the
dirty rectangle plus the reach of everything after the retouch, applies
every patch whose window meets the crop with `retouch::apply_at` (the
full frame's window, cover and ring, indexed into the crop), then runs
local contrast, defringe and capture sharpen on the crop with the
frame's own radii and L\* threshold, finishes it with the frame's
vignette/grain positions, and returns BGRA of the requested rectangle.
The source windows of heal/clone are carried only for the retouch read;
the stages and finish run on the ROI and its margin after a shrink.

Exactness measures:

- `retouch::apply_at` computes the same cover, ring, source window and
  box blurs as the whole-frame `apply`, so the retouch pixels are the
  full develop's, to the bit.
- capture sharpen tiles start at the crop's edge; the crop is aligned
  to the frame's tile grid (`tile_for(frame height)`, 16 at least), and
  its margin is `border + iterations × kernel half + 8`, so the padded
  tiles and the blend mask are the frame's.
- the automatic threshold is recomputed from the cached L\* plane with
  the region's pixels spliced in, so it is the current edit's, not the
  previous edit's.
- sources are chosen on the whole frame for a moved/resized/added
  patch; unchanged patches keep the full pass's chosen source.

### Tolerance and the eventual full render

The region result is held to the full develop within **2 codes of 255
per channel**. Measured on `Canon-EOS-D60.CRW` with the default capture
sharpen (auto radius, auto threshold) and local contrast off or at
texture/clarity/structure: max **1 code**, every scenario (add, move,
resize, opacity, toggle heal/clone, delete, two overlapping spots, a
spot at the frame edge). With local contrast on, every band and all
three at once also measured 1 code.

Any difference is closed by one low-priority whole-frame render 450 ms
after the last spot edit; if its bytes are the same as the shown
bitmap it is kept, otherwise the bitmap is replaced silently. Export
always uses the full develop.

### Fallbacks (whole-frame render)

- a crop, a quarter turn, a mirror, a straighten or a keystone
  (`geometry_is_identity` false);
- dehaze (its whole-frame transmission model is fitted on the picture
  the edit makes; a region would reuse a stale airlight);
- diffusion or halation glow (the whole-frame glow pre-pass);
- any mask (the mask finish and develop deltas are not region-shaped
  yet);
- an edit whose upstream fields changed (white balance, exposure,
  lens, noise, detail, sharpen, geometry, base lift, as-shot, overlays);
- a missing whole-frame base or L\* plane (reduced open, over budget,
  first edit, or a full render with a different upstream);
- a region past 35% of the frame, or a stage reach past 2048 px;
- a fixed capture-sharpen threshold needs no plane, but an automatic
  one without the cached plane is refused.

Masks and glow are also what the old S42 note expected the next step
to fall back on; dehaze is refused rather than approximated because its
airlight is a whole-frame statistic that a spot can move.

### Measurements (30.1 MP, Canon-5D-Mark-IV.CR2, Release)

Same RAW and scenarios as the S42 table, through the editor's real
single-source path (`GreyCardRetouchLatencyTests`, run 2026-12-07):

| editor step | S42 (full develop) | S43 |
|---|---:|---:|
| add first spot (whole develop, fills the caches) | 2437 ms | 2580 ms |
| add second spot | 2929 ms | 483 ms |
| move second spot | 2966 ms | 533 ms |
| opacity change | 2921 ms | 494 ms |
| radius change (0.05 → 0.08) | 3588 ms | 1551 ms |
| toggle heal/clone (at 0.08) | 2647 ms | 641 ms |

The first add is the same whole develop plus filling the caches
(about +0.1-0.2 s). At a 0.05 spot the add, move and opacity edits are
483-533 ms, 5.6-6.1× faster; the toggle at 0.08 is 641 ms (4.1×). A
0.08-of-long-edge spot (radius 537 px) is 2.3× faster at 1.55 s
because its region is 0.35 of the frame; larger spots fall back. A directly timed engine region for a new 0.05 spot
measured 812 ms, the source search included; the editor's adds/moves
measured 483-533 ms. The remaining region cost is the heal source
search on the whole frame and the whole-frame L\* threshold scan;
neither is approximated.

### Memory and release

The extra cache at 30.1 MP is 361.3 MB (pre-retouch linear base,
6720×4480×12 B) plus 120.4 MB (L\* plane, 4 B a pixel), 481.7 MB in
total, held only while it fits the engine's 512 MiB interactive detail
budget. At 45 MP (542 MB + 181 MB) it does not fit and the rail is not
used. The shown BGRA bitmap remains 120.4 MB. The cache is released
when the last spot is cleared, when the image is replaced or disposed,
and whenever a whole-frame develop runs without a retouch.

### ABI, vendoring and builds

ABI 9 adds `gc_preview_region` and `gc_retouch_cache_clear`; the C#
binding, `GreyCardMaskTests`'s ABI check and `verify-greycard-ffi.ps1`
(now reads the ABI from `lib.rs`) moved together. Vendored changes are
`native/greycard_ffi/patches/0023-retouch-dirty-region.patch`:
`greycard-core`'s sharpen keeps/returns its L\* plane and its retouch
applies a full-frame region to a crop. `FINGERPRINT.txt` and
`VENDORED_SNAPSHOT.sha256` are refreshed; the DLL was rebuilt with
`scripts/build-greycard-ffi.ps1`. Android `.so` files must be rebuilt
with `scripts/build-greycard-ffi-android.ps1` before phone testing.

### Tests

- Rust (`cargo test --lib region`): the dirty region against the full
  develop for add, move, resize, opacity, toggle, delete, two
  overlapping spots and an edge spot; local contrast tolerance; the
  fallback refusals (dehaze, glow, geometry, a missing measurement,
  and a fixed threshold needing none). `patch_regression` holds 0023's
  markers.
- C# `GreyCardRetouchRegionParityTests` (Native, real D60): the same
  scenarios against a from-scratch full render, within 2 codes, and
  each fallback case (geometry, glow, dehaze, masks, upstream edit, no
  base).
- C# `PhotoEditorRetouchRegionVmTests` (Native, real D60): moving a
  spot keeps the same bitmap, serves one region render, and changes
  zero pixels outside the composited rectangle (measured: 45,040
  changed pixels inside, 0 outside, 68 ms).
