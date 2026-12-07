# S49 — retouch and brush ports to the GreyCard engine

This note records the port of the old engine's red-eye / pet-eye, spot
fill and brush pressure / density onto the vendored GreyCard engine. One
feature per commit; the native work stays in the FFI crate (the vendored
crates are unchanged, so no patch is added to the 0027 slot).

## Red-eye / pet-eye

### Where it runs

`preview::apply_detail_stages_from_noise`, immediately after the retouch
patches and before local contrast / dehaze / defringe / the capture
sharpen — the old engine's `Spots → RedEyes` order in stage A.2b. The
eyes are part of the retouch cache rules: any eye forces the whole-frame
develop and the S43 pre-retouch base, exactly as a patch does.

### Formulas (old `RetouchAndLensBlurEngine.ApplyRedEyes`, ported to
`native/greycard_ffi/src/redeye.rs`)

- The user places an ellipse; center and both radii are saved as
  fractions of the plane's long edge, and the mapper writes them in the
  native width units (`PlaneToNative`, `NativeRadius`) as a patch's are.
- Detection: a 24 × 24 disk grid inside the ellipse, bilinear samples;
  luminance is `0.2126 R + 0.7152 G + 0.0722 B`.
  - Human weight: `Smooth(0.20, 0.42, (R - max(G,B)) / (R+G+B+1e-6))`
    for `R > 1e-3`.
  - Pet weight: `Smooth(0.50, 0.80, L / Lmax)`, only when
    `Lmax ≥ 1.45 × meanL`.
  - The weighted centroid is accepted at `wSum ≥ 2.5`; the pupil radius
    is `sqrt(wSum / samples × rx × ry)`, else `0.55 × min(rx, ry)` at
    the ellipse center.
- `finalR = max(1.5, min(pupR × (0.5 + PupilSize/100), max(rx,ry) × 1.15))`,
  box `pupil ± 1.4 finalR`.
- Human law: `a = m × Smooth(0.22, 0.48, (R - max(G,B)) / max(1e-6,R))`,
  `neutral = 0.5 (G+B) (1 - 0.90 × darken)`, each channel moves to
  `neutral` by `a`; `m` falls off with `Smooth(1.00, 1.35, d/finalR)`.
- Pet law: target `min(L, 0.04) × (1 - 0.85 × darken)`, falloff
  `Smooth(0.95, 1.20, d/finalR)`.
- Pet catchlight: center `pupil + offset × finalR`, radius
  `max(0.8, 0.22 × finalR)`, blend toward 0.85 with
  `1 - Smooth(0.5, 1.0, d/cR)`, drawn after the darkening and never
  through the darkening gate, as the old engine.

### Differences from the old engine

- The old buffer is scene-linear sRGB and GreyCard's working space is
  linear Rec.2020; the two laws are relative, so the same red cast is
  neutralised, but channel ratios and the Rec.709 luma weights read
  slightly differently. The constants are the old ones.
- The old radius floor is 1.5 px; the native cover floor is 0.5 px.
  The UI's minimum radius is far above both.
- The mapper writes the old per-eye fields verbatim; the old
  `CatchlightOffsetX/Y` defaults (-0.32) travel in the block.

### Region rail

Stays on the dirty-region path. `redeye::window` gives the detection,
darkening and catchlight reach; the region crop grows to every eye
window that meets it, and `redeye::apply_at` subtracts the crop origin
so the samples and pixels are the whole frame's. `region_eligible`
serves an eye-only edit and keeps every existing fallback (masks,
geometry, dehaze, glow, an upstream change, a region past 35 %). The
C# dirty rectangle grows to the eye's window, so a drag re-renders only
that rectangle. Masks still refuse the rail, which is the brush rule.

### Tests

- Rust `redeye::tests`: a human eye neutralises a red pupil and leaves
  the corner; a pet eye darkens and its catchlight adds light over the
  same eye without one; a crop carrying the window makes the whole
  frame's pixels to the bit; the window holds the box and clamps; both
  are deterministic.
- C# `GreyCardRetouchMapperTests`: the block is omitted at zero, writes
  width units at 3:2 and portrait, and is deterministic.
- C# `GreyCardRetouchNativeTests.PetEyeDarkensTheCentreAndCompareDropsIt`:
  a pet eye changes pixels, and two different eyes compare byte-identical
  (compare drops the before-state corrections).
- C# `GreyCardRetouchRegionParityTests.ARedEyeEditServesItsRegionAndMasksRefuseIt`:
  the region equals the full develop within 2 codes; a mask refuses it.
- `DefaultEngineByteIdentityTests`: the six hashes unchanged.

### ABI

The C ABI stays 9: the eye block travels in the edit JSON, and no struct
layout or export changed.

## Spot fill

### Where it runs

The same scene-linear retouch, through the vendored `Retouch::apply_with`
fill hook: the closure is `native/greycard_ffi/src/fill.rs`, which
returns the replacement for the patch's region window. Sourced patches
keep `retouch::apply`/`apply_at`. The C# mapper writes `method: "fill"`
with no source; the vendored model already had `Method::Fill`.

### Formulas (old `RetouchAndLensBlurEngine.ContentAwareFillBox` and
`ApplySpots`' fill branch)

- The box is every stroke's point extent plus its radius, then 2.2 more
  radii of surroundings, clamped at the frame.
- Each box pixel's coverage is
  `1 - Smooth(inner, r, distance_to_polyline)`, `inner = r (1 - feather)`,
  and `alpha = cover × opacity`; a pixel is a seed when
  `alpha ≤ 0.005`.
- Up to `clamp(max(box_w, box_h), 8, 64)` onion passes: each invalid
  interior pixel takes the mean of its four valid neighbours; the pass's
  computed pixels are committed and become valid. Pixels no pass reaches
  keep the target.
- The replacement is blended under the region cover and opacity, after
  the earlier patches in list order; the region's cover uses the patch's
  native feather, which the mapper writes as `0.8 × Feather/100` so it
  equals the old `r (1 - 0.8 × feather)` inner edge.

### Difference from the old engine

The old commit scan set `valid` as it walked, so a pixel whose neighbour
was committed earlier in the *same* pass committed the stale `temp` it
held from the previous pass (or the target). The whole invalid region
therefore became valid in the first pass, only the outermost layer ever
received neighbour means, and a hole deeper than one texel kept its
blemish. The port keeps the formula and constants but commits only the
pixels whose neighbour mean this pass computed, so the onion reaches the
centre. This is deliberate and the only behavioural change; a literal
port would make Fill a no-op for real blemishes.
As with heal and clone, the old radius floor is 1.5 px against the
native 0.5 px, and the working space is linear Rec.2020 rather than the
old scene-linear sRGB.

### Region rail

Stays on the dirty-region path while the box fits: the C# dirty
rectangle is the patch's cover footprint, and the native crop grows to
the fill box (the seeds' read window) before applying it in patch order.
A box that pushes the crop past 35 % of the frame falls back to the
whole develop, as every other oversized region does. Masks, geometry,
dehaze, glow and an upstream change keep their existing fallbacks.

### Tests

- Rust `fill::tests`: the fill equals the old neighbour-mean formula on
  a synthetic blemish (max difference < 1e-6) and heals its centre; a
  crop carrying the box makes the whole frame's pixels to the bit;
  deterministic, and a stroke's line and `more` strokes are accepted.
- C# `GreyCardRetouchMapperTests`: the mode maps to `fill`, the feather
  is written at 0.8 ×, a source is never written, and the notice no
  longer names Fill.
- C# `GreyCardRetouchRegionParityTests.AFillSpotServesItsRegionAtTheCentreAndAnEdge`:
  centre and edge fills equal the full develop within 2 codes (measured
  1); a fill past the region share falls back.
- `DefaultEngineByteIdentityTests`: the six hashes unchanged.

### ABI

The C ABI stays 9: the fill travels as the vendored patch method, and no
struct layout or export changed.

## Brush pressure and density

### Where it runs

The FFI mask raster, `native/greycard_ffi/src/mask/brush.rs` (the
vendored `greycard-edit/src/brush.rs` is unchanged). A stroke's
`pressures` and `density` are additive fields on the mask JSON; the FFI
deserializer defaults them to empty and 1.0, and the C# writer omits
them at those defaults, so a pre-port mask document keeps its bytes.

### Formulas (old `LocalMaskEnhancements`, dab painter)

- Points densify at `dabStep = max(0.0015 × width, 0.25 × radius)`; the
  position and the pressure lerp linearly along each segment, up to 256
  steps.
- Per dab: pressure `p` (0.05..1), radius
  `dr = max(floor, r × (0.1 + 0.9 p))`, feather band
  `dh = hard × dr / r` with `hard = r (1 - Feather/100)`, flow
  `flow × p`.
- Coverage `a = 1 - Smooth(dh, dr, distance)` (Hermite smoothstep); per
  texel `next = min(density, prev + a × (flow × p) × (1 - prev))`, so
  overlapping dabs compound up to the stroke's density ceiling.
- An add takes `plane = max(plane, strokeCov)`; an erase keeps
  `plane × (1 - strokeCov)`. Feather and flow apply to the eraser in
  this path.
- The old painter runs whenever a stroke carries a non-full pressure
  list or a density below 100 %; the fast painter (spacing radius/6,
  per-stroke max cover, one flow blend) remains for every other stroke.

### Footprint differences from the previous GreyCard behavior

A pressure-sensitive or density-capped stroke now paints through the
old painter: its dabs sit closer (0.25 r against r/6), its flow
accumulates per dab instead of once per stroke, its eraser honours
feather and flow instead of the hard full-flow cut, and its radius
shrinks with pressure. A mouse stroke — every pressure 1.0 — and a
density of 100 keep the old GreyCard painter and its exact bytes; the
converter writes neither field then. Auto mask has no native field: the
stroke paints without it and the mask panel says so.

### Region rail

Masks are outside the retouch rail: any mask already forces the
whole-frame preview and makes `region_eligible` fall back, so brush
pressure and density inherit that rule unchanged. The fallback test is
the existing `TheRegionRailRefusesEachFallbackCase` masks case.

### Tests

- Rust `mask::brush::tests`: the dab painter equals a transcribed old
  painter on a pressured, density-capped stroke; density caps a stroke
  at 0.35; a 0.2 pressure shrinks the radius and flow; a default stroke
  still takes the fast plane.
- C# `GreyCardMaskConverterTests`: pressures and density are omitted at
  their defaults, written when they change the footprint, survive the
  mask-set round trip, and the notice names auto mask only.
- `GreyCardMaskTests`, `GreyCardMaskRenderTests`: the mask document and
  its render are unchanged for default strokes.
- `DefaultEngineByteIdentityTests`: the six hashes unchanged.

### ABI

The C ABI stays 9: the fields travel in the mask-set JSON (version 1),
and no struct layout or export changed.