# S15 — Interactive preview: ROI, draft, and display-linear consumers

GreyCard now serves ROI crops, interactive draft targets, and the
display-linear consumers behind the seam. The default Fujify engine is
unchanged.

## Rule: reduced develop or full-resolution develop

The caller makes the open decision; GreyCard never opens a hidden full
decode.

- **Reduced open** (`RenderOpenOptions.MaxEdge`): `gc_image_open`
  keeps only the binned working picture caught by the memory rule
  (bin 3–6 in practice, 1.0–1.5 MP). ROI crops that picture. It cannot
  invent pixels the bin dropped, so 100% on a reduced open is 100% of
  the binned picture.
- **Full open** (`DecodeFullResolution`): the first preview develops the
  frame once at **bin 1** (a true full demosaic, not the memory-rule
  bin), caches it in the open image, and every later preview borrows it.
  ROI crops the full working picture; a finish-only edit reuses the
  cache and does not demosaic again.
- **Interactive draft**: the same working picture at a target long edge
  capped by `DraftMaxEdge` (and the viewport). Draft never re-develops.
- **ROI coordinates** are in the opened image's display canvas, the same
  space the Fujify adapter uses: display pixels for a reduced open, full
  pixels for a full open. The canvas is reduced by the edit's crop and
  swapped for 90°/270° turns before the ROI is scaled to working pixels.
- **Target size**: an explicit `TargetWidth`/`TargetHeight` wins;
  otherwise the ROI size is reduced to fit the viewport (1.2×) and
  capped at the ROI itself, then capped by `DraftMaxEdge` for a draft.

`GetPreviewSizeAsync` now reports the display size for a reduced open
even when `useFullResolution` is requested (it has no full pixels), and
swaps width/height for quarter turns.

## Capabilities

With the native library present:

| Capability | Value |
|---|---|
| `SupportsPreview` | true |
| `SupportsRoi` | true |
| `SupportsDraft` | true |
| `SupportsCompare` | false |
| `SupportsMaskOverlay` | false |
| `SupportsScopes` | false |
| `SupportsExport` | false |

Unsupported operations keep the S8 rule: they route to Fujify or degrade
through `ApplyPreviewCapabilities`, with `FallbackReason` visible. A
missing native library still reports the Fujify fallback and preview
false.

## Display-linear consumers

`GreyCardRenderEngine.RenderDisplayLinearAsync` serves the shown picture
as sRGB-encoded floats (the format spot detection and retouch detection
read). `FallbackRenderEngine` now asks an available primary first and
falls back only when the primary is unavailable, so a GreyCard image is
never handed to the Fujify adapter.

The view model previously refused any open that was not a
`FujifyOpenImage`, so GreyCard could not be selected in the editor at
all. It now takes the edit/geometry/lens/display-linear pixels from a
short-lived Fujify proxy decode while the selected engine keeps its own
open image for preview. The full-resolution path does the same split.

Retouch **rendering** (spots, masks) is still a Fujify-only port and is
out of this step; the overlay capability stays false, so the view model
clears mask/spot overlays. Detection itself is served.

## Latency (Debug test host, win-x64, one run)

| Camera | Open | Base preview | Draft | ROI | Finish-only edit |
|---|---|---|---|---|---|
| D60 | full, bin 1 | 475 ms (first develop + finish) | — | — | 15 ms (`ExposureEv` change, cache hit) |
| X-T4 | reduced 1600 (1040x693) | 10 ms @512 | 15 ms @640x426 | 10 ms @520x346 | 10 ms |
| Z6 | reduced 1600 (1512x1006) | 11 ms @512 | 17 ms @640x426 | 19 ms @640x426 | 15 ms |

The D60 full open grew from 13.0 MB (mosaic) to 89.2 MB after the first
preview: the cached bin-1 working picture. A finish-only change was 31×
faster than the first develop and did not touch the mosaic. X-T4/Z6
numbers are reduced opens, where no demosaic runs at all; the draft and
ROI costs are the finish over more pixels.

These are desktop Debug numbers, not mobile Release measurements. The
mobile constraint is unchanged: a reduced open stays at 1.0–1.5 MP.

## Tests

`GreyCardS15PreviewTests`:

- capabilities report ROI/draft;
- `gc_debug_linear` and `gc_preview` read the same ROI rectangle;
- an ROI frame equals the same crop of the whole frame at equal pixel
  density (ΔE00 0.000 on D60 and X-T4);
- a full open keeps its develop: first 475 ms, finish-only 15 ms, memory
  grows by the cached picture;
- draft and ROI latency on X-T4 and Z6;
- display-linear is served by both the GreyCard engine and
  `FallbackRenderEngine`.

`RenderEngineContractTests` now expects `SupportsRoi`/`SupportsDraft`.

## Limits

- A full open caches a bin-1 f32 picture: 89 MB for the 10 MP D60, about
  312 MB for the 26 MP X-T4. Reduced opens remain the mobile route.
- Retouch rendering and masks stay on Fujify; only detection and the
  display-linear surface are served.
- GreyCard does not crop the raw mosaic before demosaic, so a 100% ROI
  on a full open costs the full-frame develop once, then only crops and
  finishes.

## Default engine

Fujify-only changes: none. Default preview hashes are unchanged (see
S14_PARITY.md), and the hashes were re-checked against the pre-S14
worktree.