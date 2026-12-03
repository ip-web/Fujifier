# S31 — Scopes and display-linear from GreyCard

GreyCard now reports `SupportsScopes` and serves waveform, RGB parade and
vectorscope from the picture it previews. There is no native scope
binning in the vendored GreyCard crates (`gc_scopes` remains an
unimplemented FFI stub), so the engine uses the existing C#
`ScopeRenderer` on the GreyCard BGRA preview. The histograms already come
from the same preview (`PreviewFrame.Histogram`), and display-linear
consumers (spot detection, retouch) already read
`RenderDisplayLinearAsync`, which is the GreyCard preview converted to
sRGB floats.

The default Fujify engine is unchanged and byte-identical.

## Behavior

| Consumer | GreyCard source |
|---|---|
| Waveform | `ScopeRenderer.Render(Waveform)` on the GreyCard preview BGRA |
| RGB parade | `ScopeRenderer.Render(Parade)` on the same buffer |
| Vectorscope | `ScopeRenderer.Render(Vectorscope)` on the same buffer |
| Histogram | `PreviewFrame.Histogram` from the GreyCard preview |
| Spot/blemish detection | `RenderDisplayLinearAsync` (GreyCard preview) |
| Display-linear retouch/overlay | `RenderDisplayLinearAsync` |

`ComputeScopesAsync` runs on `Task.Run`, checks cancellation, and
returns `ScopeData` with a BGRA stride of `width * 4`; a kind the
renderer does not draw (histogram) returns null, which is the same
behavior as the Fujify adapter.

`FallbackRenderEngine` already chooses by capability: an available
GreyCard primary is used for scopes, and an unavailable primary falls
back to the Fujify adapter. No view checks the engine kind.

## Tests

`GreyCardScopesTests` opens the D60 at full resolution, renders a
256×170 GreyCard preview, and for waveform, parade and vectorscope:

- asserts `Capabilities.SupportsScopes`;
- compares the returned bytes with `ScopeRenderer.Render` on the same
  preview BGRA (byte-for-byte), including dimensions and stride;
- checks the preview histogram counts the pixels;
- checks `RenderDisplayLinearAsync` returns a full RGB float frame;
- checks `FallbackRenderEngine.ComputeScopesAsync` routes to the same
  GreyCard result while its capability says scopes are supported.

Measured: all three scope images match exactly; the histogram is the
preview's; the fallback returns identical waveform bytes.

## Risks and limits

- Scope work is CPU on the preview buffer; it is not a GPU/native scope
  path. The preview is already the interactive resolution, so this is
  the same cost as the Fujify adapter.
- The histogram remains the preview's polygon path; `ComputeScopesAsync`
  does not redraw it.
- A future GreyCard viewport scope implementation can replace
  `ScopeRenderer` behind the same `IRenderEngine` method without a view
  change.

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