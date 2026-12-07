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