# S21 — Post-LUT stages

Point curves, vignette and grain now run after the Fujifilm finish. They
map to GreyCard's own post-LUT stages, are reported as approximate or
supported through the capability table, and are gated and tested like
S18/S19. The default Fujify engine is byte-identical.

## Stage order

The FFI preview's finish is

```text
scene develop -> Fujifilm finish (F-Gamut -> F-Log2 -> official LUT)
              -> point/parametric curves -> vignette -> grain -> sRGB output
```

`finish_working` in `native/greycard_ffi/src/preview.rs` builds one
`Baked::global(edit, …)` from the mapped edit and passes a frame closure
that returns, per pixel, the vignette's exposure stops and the grain
sample. GreyCard's `finish_with` places the curves after its display
curve and look, the display vignette after the curves, and the grain at
the output, which is the required order.

## Mapping

| Fujify control | Fujify range | GreyCard field | GreyCard unit/range | Conversion | Kind |
|---|---|---|---|---|---|
| Parametric highlights/lights/darks/shadows | −100…100 | `curves.parametric.*` | −1…1 | `v / 100` | exact unit |
| Parametric splits | 0…100 | `curves.parametric.splits` | 0…1 | `s / 100`, passed as shadow/midtone/highlight | exact unit |
| Master curve | points 0…1 | `curves.rgb` | points 0…1 | identity, sorted by x | exact unit, order approximate |
| Red / Green / Blue curves | points 0…1 | `curves.red/green/blue` | points 0…1 | identity | exact unit, order approximate |
| Color curves (R/G, B/Y) | — | `curves.red_green/blue_yellow` | flat 0.5 | not mapped; flat | no Fujify equivalent |
| Vignette amount | −100…100 | `vignette.amount` | stops | negative `log2(1 + a/100)`, positive `log2(1 + 0.85a/100)` | approximate |
| Vignette midpoint | 0…100 | `vignette.midpoint` | 0…1 | `(0.15 + 0.95m/100) / √2` | approximate |
| Vignette feather | 0…100 | `vignette.feather` | 0…1 | `(0.05 + 1.10f/100) / √2` | approximate |
| Vignette roundness | −100…100 | `vignette.roundness` | −1…1 | `r / 100` | exact unit |
| Vignette style, highlights | — | — | — | every style becomes one display exposure falloff | **no equivalent** |
| Grain amount | resolved 0…100 | `grain.amount` | 0…2 | `a / 100` | approximate |
| Grain size | resolved 0…100 | `grain.size` | 0.1…2.0 | `0.1 + 1.9·s/100` | approximate, monotonic |
| Grain roughness | 0…100 | `grain.roughness` | 0…1 | `r / 100` | exact unit, different crystals |
| Grain kind | — | — | — | cubic only | tabular **no equivalent** |

Why the curve order is approximate: Fujify composes the parametric curve
and the master together, then applies each channel's curve; GreyCard
applies the parametric curve, then each channel's curve, then the
master. With only a master or only a channel curve the two agree in
order; with both set they do not. The mapper says so in the capability
reason shown by the UI.

The vignette place is `display`, matching Fujify's post-LUT vignette.
The midpoint and feather divide by √2 because GreyCard normalises the
corner distance to one while Fujify's runs to √2. Fujify's positive
vignette lifts toward white; GreyCard's positive stops brighten
multiplicatively, so the positive direction is the least exact part of
the map. `VignetteHighlights` and the four styles are not sent.

## Capability and UI

`GreyCardEditControls` reports Tone curve, Vignette and Grain as
`Approximate` (they were `Unsupported` in S18) with the reasons above.
Everything else in S18 is unchanged. The controls are enabled through
the capability-derived bindings; the view still never inspects the
engine kind. The S18 tests were updated to the new support set, and the
view-model test now expects Grain to be enabled and absent from the
limitation banner.

## Tests

`GreyCardEditMapperTests`:

- `PostLutUnitsAndRoundTrip`: the exact JSON units above (parametric
  highlights 20 → 0.2, splits 20/50/80 → 0.2/0.5/0.8, a point at
  y = 0.25, vignette −50 → −1 stop, midpoint 0.625/√2, feather
  0.60/√2, roundness 0.25, grain amount 0.5, size 1.05, roughness 0.75)
  and `FromJson(ToJson(edit))` recovery.
- `PostLutControlsAreMonotonic`: strictly monotonic JSON for the
  vignette stops on both sides of zero, grain amount/size/roughness and
  the parametric highlights over their slider ranges.
- `JsonIsAcceptedByGreyCardItself` now includes curves, vignette and
  grain.

`GreyCardPostLutSampleTests`, reduced 1600 px opens at 1024 px target,
Neutral/AsShot. `mean` is the central 80 % luma, `corner/centre` the
10 % border mean over the central mean, `hf` the 3×3 fine-band standard
deviation.

| Camera | Control | mean | corner/centre | hf |
|---|---|---:|---:|---:|
| D60 | baseline | 0.6159 | 0.7590 | 0.0425 |
| D60 | curve + (0.5 → 0.62) | **0.6991** | 0.7895 | 0.0426 |
| D60 | curve − (0.5 → 0.38) | **0.5323** | 0.7192 | 0.0438 |
| D60 | parametric highlights +60 | **0.6283** | 0.7537 | 0.0444 |
| D60 | vignette −70 | 0.5813 | **0.5426** | 0.0407 |
| D60 | grain 80 | 0.6159 | 0.7591 | **0.0463** |
| X-T4 | baseline | 0.4042 | 0.9468 | 0.0322 |
| X-T4 | curve + | **0.4912** | 0.9617 | 0.0331 |
| X-T4 | curve − | **0.3169** | 0.9242 | 0.0323 |
| X-T4 | parametric highlights +60 | **0.4060** | 0.9452 | 0.0331 |
| X-T4 | vignette −70 | 0.3811 | **0.6718** | 0.0316 |
| X-T4 | grain 80 | 0.4041 | 0.9470 | **0.0365** |
| Z6 | baseline | 0.5304 | 1.1632 | 0.0129 |
| Z6 | curve + | **0.6125** | 1.1277 | 0.0144 |
| Z6 | curve − | **0.4479** | 1.2122 | 0.0121 |
| Z6 | parametric highlights +60 | **0.5374** | 1.1693 | 0.0129 |
| Z6 | vignette −70 | 0.4958 | **0.8511** | 0.0127 |
| Z6 | grain 80 | 0.5304 | 1.1632 | **0.0220** |

Every control moves the intended metric in the intended direction on
all three cameras. The parametric highlights lift is small on X-T4
(+0.0018 mean) because that frame is already bright; it is still
positive and monotonic. Z6's corners are brighter than its centre, so
its corner/centre ratio starts above one; the vignette still lowers it
by 27 %.

## Time and peak memory

`gc_debug_stage` stages 7–9 (diagnostic only; the app never calls them).
Release, Windows x64, one run per cell, single-threaded stage code. Peak
working-set delta is sampled every 2 ms and excludes the caller buffer,
which is allocated before sampling. Tone curves, vignette and grain work
in place, so their peak delta is their scratch.

| Size | Stage | Time | Peak WS delta |
|---|---|---:|---:|
| 12 MP (4000×3000) | copy baseline | 38.0 ms | 137.3 MB |
| 12 MP | tone curves | 96.3 ms | 0.8 MB |
| 12 MP | vignette | 147.5 ms | 0.2 MB |
| 12 MP | grain | 8162.7 ms | 1.4 MB |
| 24 MP (6000×4000) | copy baseline | 95.7 ms | 274.7 MB |
| 24 MP | tone curves | 196.7 ms | 0.0 MB |
| 24 MP | vignette | 293.4 ms | 0.0 MB |
| 24 MP | grain | 16425.0 ms | 0.7 MB |
| 45 MP (8192×5472) | copy baseline | 171.0 ms | 513.1 MB |
| 45 MP | tone curves | 369.4 ms | 0.0 MB |
| 45 MP | vignette | 550.2 ms | 0.1 MB |
| 45 MP | grain | 29312.0 ms | 0.0 MB |

The grain is the outlier: `Grain::at` evaluates a lattice of crystals per
pixel and this diagnostic stage runs it on one thread. The real finish
parallelises across rows, but grain remains the dominant post-LUT cost
per pixel. On a 1024 px preview it is small; at full resolution it is
seconds of work. A mobile interactive path should draw grain on the
reduced preview and leave the full-size grain to export.

## Risks and limits

- Curve order differs when a master and a channel curve are both set.
- Vignette styles, highlight protection and the positive lift law have
  no exact equivalent; one display exposure falloff represents them.
- Grain's tabular crystals and Fujify's grain law are not reproduced;
  only direction and monotonicity are claimed.
- The timing numbers are the isolated single-thread stages, not the
  whole finish (which also does the LUT and the output transform).

## Default engine

No Fujify render code changed. The S14/S17/S19 hashes are unchanged and
were reproduced by the final runs:

```text
Canon-EOS-D60.CRW neutral 662813ef8af9b05a5520f17bf00519529a98866962d50e0dda8d344b0fa638d3
Canon-EOS-D60.CRW flog2  5cb590704ad12a12a633fc67dcbee2f0e38c543012fd79bf035ef1575f060121
Fujifilm-X-T4.RAF neutral 82881108538a9e343e8912ea48e171e72be4687600f184514e15f7e37edb0557
Fujifilm-X-T4.RAF flog2  21cb9ad7bd29429c7d1aff8d62272e3e02e1aac60b9ff4abc9f61cb1939e2fe1
Nikon-Z6.NEF neutral 8094dc718e868ac954eef5310600240d2595d8bfe89c0fce9ef42b2d1dd40d5f
Nikon-Z6.NEF flog2  4cc2025bb299926234b88e6d13ff6126df235ecf34927813643c0bad362c157f
```