# The film effects on the GPU viewport

Design note for the WGSL film stage (patch `0034-film-gpu-stage.patch`):
the glows, the crossover and the region they are valid over.
`AREA2_FILM_EFFECTS.md` is user-facing; this is design and numbers.

## Where it sits

Pass A of the two-pass viewport, above the `[develop-end]` marker, in the
CPU finish's order: after the masks read the source, before the detail
bands, the white balance and the exposure. Reference: `film_pixel` in
`greycard-render/src/finish.rs`; port: `film_pixel` in `viewport.wgsl`.

## Dispatches

Each acting effect is ten full-screen-triangle draws: one **seed/mask**
draw (the admitted 2x2 mean through the highlight mask), eight **box**
draws (twice per axis at the tight scale and at the wide, three times it,
ping-ponging between planes), and one **mix/down** draw (0.6 tight and 0.4
wide, then the halation's core and tint or the diffusion's roll-off). The
box runs as separate passes so each clamps at the plane's edge exactly as
the CPU's `box_blur` does between its two applications. Both effects is
twenty draws, one ten, a neutral plan none; the diffusion runs first.

## Textures, formats and memory

Four pooled `Rgba16Float` planes - the seed, two ping-pong planes and the
halation's result - in the source's format, one every adapter renders and
filters. A half-resolution sample is 8 bytes, so the set is 32 bytes a
sample: 8 bytes a source pixel at a whole-frame draw, about 481 MB at 60 MP
and 14 MB at a 1600 px preview; the draw is ROI-limited in practice, so a
1600x1000 view holds its region's planes. They are made at the region's
size, reused while it holds, and a 1x1 texel of nothing is bound when an
effect does not act. `gc_viewport_memory` reports the cost as `film_bytes`
(included in `total_bytes`), charged to the viewport's budget by the host; a
neutral plan releases it.

## ROI growth

The glow is non-local, so pass A's region grows by the stage's reach,
derived from the kernel rather than guessed:

```
film_reach = 2 * (2r + 1) + 2  source pixels
```

The box twice an axis has support `2r` half-resolution samples (`r` is the
tight or wide radius); the composite adds one sample for its bilinear tap;
a sample is a 2x2 block of source pixels; and the grid can put a block's
edge two pixels past the pixel's own. The region is clamped at the
picture's edges, and the overscan margin is never less than this reach. The
planes are cached on the source size, the `FilmPlan` and the develop
generation, so a pan inside the region neither recomputes nor shifts the
glow (the grid is the full frame's), while a film change or a new develop
redraws it.

## Neutral bypass

A neutral plan leaves `filmed = t` and skips the composite (`p.film.x`),
so the pixel is returned bit for bit: no plane is allocated, no pass is
drawn, and the held planes are released. `FilmIsGpuCompatible` keeps the
film on the GPU viewport only where the stage covers it.

## The diffusion peak

The diffusion clamps to the picture's peak channel, which is whole-frame
and not local: it is scanned once when the picture is uploaded (the FFI
pre-scans it), cached as `source_peak`, carried in the draw's uniform: no
frame re-reads the source for it.

## The path switch and the CPU fallback

`FUJIFY_VIEWPORT_FILM` (internal: `auto`, `gpu`, `cpu`) selects the path;
there is no user-facing setting: `auto` takes the GPU stage for the effects
it covers, `cpu` keeps every film edit on the CPU finish, which stays the
reference and fallback (whole-frame glow, ROI cropped; the interactive CPU
draft renders the whole film when the host cannot draw).

## Parity and identity

The parity oracle is the CPU `film_glow`/`film_pixel`; the gate is max 2
codes and mean 0.5 in 8-bit code values (`GreyCardViewportFilmParityTests`,
`film_tests.rs`). The measured result is max 1 code and mean at most 0.14.

The six CPU-preview SHA-256 hashes in `GreyCardByteIdentityTests` must not
move (the GPU stage does not change the CPU path):

| RAW | Mode | SHA-256 |
|---|---|---|
| Canon-EOS-D60.CRW | neutral | `f8f006eba3e601f016b098e968068d72d6cfe7e59c94bdccb81e921f192fefcf` |
| Canon-EOS-D60.CRW | flog2 | `35abebdf4beddbb9f449af593746497ce86cf981d154eb36626fe87588a911bb` |
| Fujifilm-X-T4.RAF | neutral | `3b50d5751ceed8d935d744fef370d996198a10ab40257b4dbb0586c74f9e0845` |
| Fujifilm-X-T4.RAF | flog2 | `f229fdb228b09e984c436c4e505d5d0ef6221c4c621025773194aff4bf939a89` |
| Nikon-Z6.NEF | neutral | `83960d9711abbbf6286ad190607cf03d2b812779f307bc376ca0cbb205c486fd` |
| Nikon-Z6.NEF | flog2 | `1fe739e2a232f5753ba9b217ed951cff00e1ce2c0f22d4b23f717f8774fe0d86` |

## Reference paths

- `native/vendor/greycard/crates/greycard-viewport/src/render/film.rs` - plan, planes, region, cache; `src/film.wgsl` - the seed, box and mix passes; `src/viewport.wgsl` - the composite; `src/render/draw.rs` - pass A region, reach and peak.
- `native/greycard_ffi/src/viewport.rs` - the peak scan and the `film_bytes` report; `native/greycard_ffi/patches/0034-film-gpu-stage.patch` - the vendored change; `Fujify/Services/PhotoEditor/GreyCardViewportHost.cs` - path gating and memory accounting; `Fujify.Tests/GreyCardViewportFilmParityTests.cs` and `Fujify.Tests/GreyCardByteIdentityTests.cs` - the gates.
