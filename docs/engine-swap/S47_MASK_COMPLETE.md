# S47 — completing masks on the GreyCard engine

Branch `feat/greycard-mask-complete` from master `c490a39`. S35 mapped
the five mask shapes and the first local-look controls; this step closes
the per-mask controls that the old engine has and GreyCard still
dropped, and adds one mask control that both engines gain together.

The native mask-set document stays version 1. No C ABI export changed,
so `GC_ABI_VERSION` stays 9. New fields are omitted at their identity,
so a mask set written before this step serializes byte-for-byte as it
did (the look's existing `vibrance` field is the one exception: it was
already written at zero, and now carries a non-zero value when the new
mask slider moves).

## Gap list and decisions

| Old-engine mask capability | GreyCard before | Decision | Where |
|---|---|---|---|
| `ImageMask.RefineEdges` guided edge snap | Silently dropped (native `Mask.refine` existed but the JSON schema did not expose it) | **Ported** | native schema + `Local::refine`, converter, overlay |
| `MaskAdjustments.HueShiftDeg` HSL hue rotate | Silently dropped | **Ported** as a uniform Oklab mixer rotation | native `hue_shift`, converter |
| `MaskAdjustments.ColorHue` / `ColorSat` colorize | Silently dropped | **Ported** as the vendored Oklab tint | native `colorize_*`, converter |
| Per-mask vibrance | **No old-engine field**; the GreyCard native local look already had `vibrance` | **Added on both engines** (default 0, so existing edits and JSON are unchanged) | `MaskAdjustments.Vibrance`, old-engine formula, converter, UI |
| `MaskAdjustments.Amount` 0–200% weight scale | Reported unsupported | **Ported up to 100%**; above 100% clamped to the mask opacity and reported in the row | converter |
| Per-mask dynamic range | Not an old-engine mask field | **Not a gap**; the vendored local tone can carry `dynamic_range` but the finish's locals loop never merges it, so a per-mask DR would need a vendored patch and a new control on both engines | — |
| Point Color inside masks | Not an old-engine mask field (mask colorize is the old local color op; it is ported above) | **Not a gap** at mask scope | — |
| Camera calibration inside masks | Not an old-engine mask field; both engines apply it globally | **Not a gap** at mask scope | — |
| Blend/Add law | Old combines components with `max`; GreyCard uses the vendored `add = a + s - a·s` union | Kept and documented; changing it would move every existing GreyCard mask and the vendored join tests | S35 stage-order note |
| Overlay footprint | GreyCard overlay evaluated raw shapes only | **Ported** for refine masks: the overlay builds the same guided plane from the preview's display pixels; the plain tint cap now matches the old engine (0.55) | `GreyCardMaskOverlay` |
| Brush `Density`, `Pressures`, `AutoMask` | Silently dropped | **Left later** | see below |
| Semantic shapes Subject/Sky/Background/ObjectSelection | Reported unsupported | **Left later** | see below |
| `Moire`, lens blur, local curves/grain/midtones | Reported unsupported or no old mask field | **Left later** | see below |

S35's unsupported list is superseded for refine, hue, colorize and
amount; the mask row no longer claims those are skipped.

## Formulas ported

### Refine edges

- `GreyCardMask.Refine = clamp(ImageMask.RefineEdges / 100, 0, 1)`.
- The FFI copies `refine` into the vendored `greycard_edit::mask::Mask`.
- A guide picture is built once per render from the developed source
  (`greycard_render::refine::mask_picture`), which is linear and
  pre-geometry, as the range masks' coordinates are. Each local with
  `refine > 0` then calls `Local::refine(picture, aspect, exposure,
  stops)` with `aspect = h/w`, `exposure = stops = edit exposure + base
  lift`, the values the finish itself uses.
- The vendored guided filter's regularizer and edge model are used
  unchanged; there is no second C# implementation in the render rail.
  The overlay is the one display-side plane: it refines the mask's raw
  display alpha against the preview's own log luma, because the
  developed linear picture is not available to the overlay.
- A refine mask forces the whole develop to exist: the ROI crop branch
  in `preview::render` is skipped when any live mask refines. This is
  correctness, not a cache rule; a region develop has no full-frame
  guide.

### Hue shift

- `hue_shift = clamp(HueShiftDeg, -180, 180)` in the look.
- The native look builds `Mixer { enabled: |hue_shift| > 0, hue:
  [hue_shift; 8] }`. The vendored mixer's band weights sum to one, so
  all eight bands turning by the same angle is a uniform Oklab hue
  rotation. The old engine rotates HSL hue; the angle agrees, the
  color space does not.

### Colorize

- `colorize_hue = ColorHue mod 360` (zero when `ColorSat <= 0.1`),
  `colorize_amount = clamp(ColorSat / 100, 0, 1)`.
- The native look builds the vendored `Tint` with that hue and amount.
  Tint pulls the Oklab a/b vector toward the hue, gated by scene
  lightness; the old engine blends toward `HSL(hue, 1, 0.5)` scaled to
  the region luma. Approximate but the same edit direction and
  strength.

### Vibrance (new on both engines)

- `MaskAdjustments.Vibrance` is -100..100, default 0, omitted from saved
  edits at zero.
- GreyCard receives `look.vibrance = Vibrance / 100`; the vendored local
  color pass applies it after the exposure and before the scene tone,
  as the global slider does.
- The old engine's local pixel stage now extends its saturation block
  with the old global vibrance formula:

  ```text
  luma      = 0.2126 r + 0.7152 g + 0.0722 b
  chroma    = max(r,g,b) - min(r,g,b)
  curSat    = chroma / max(r,g,b)
  room      = (1 - curSat)^2 * 1.35
  skin      = 1 - 0.58 * exp(-dHue^2 / 0.20)     (positive vibrance only)
  effective = 1 + Saturation/100 + Vibrance/100 * room * skin
  rgb       = luma + (rgb - luma) * max(0, effective)
  ```

  At `Vibrance = 0` this is the previous saturation arithmetic bit for
  bit.

### Amount

- `amount = clamp(Amount / 100, 0, 2)`.
- The old engine multiplies the mask weight by `amount` after the mask
  opacity, then clamps. Up to `amount = 1`, folding it into the converted
  mask opacity is the same multiplication at the same ends:
  `opacity' = clamp(opacity * amount, 0, 1)`.
- Above 100%, the old engine can lift a soft edge's weight; the native
  look multiplies only by an opacity that clamps at one. The converter
  clamps to the mask opacity and names that in the row.

## Schema and compatibility

- New native mask fields: `mask.refine`, `look.hue_shift`,
  `look.colorize_hue`, `look.colorize_amount`. The old document is
  unchanged; every new field reads as its identity when absent and is
  omitted when zero on the C# side.
- `MaskAdjustments.Vibrance` is a new saved-edit field with
  `WhenWritingDefault`, so a saved edit without it stays byte-identical.
- No `GC_ABI_VERSION` bump: the ABI exports, structs and op codes are
  untouched. The FFI fingerprint and vendored snapshot were refreshed
  for the changed Rust sources and the DLL was rebuilt.

## Differences from the old engine (kept, not hidden)

- Mask look still applies **before** the Fujifilm stage on GreyCard and
  **after** the LUT/display encode on the old engine (S35).
- Refine's guide is the linear developed scene on GreyCard and the
  display-encoded pixel buffer on the old engine. The vendored ideal is
  the developed picture before the Detail stages; the FFI guide is the
  post-detail developed picture it has, so a strong local-detail edit
  can shift the guide's texture, not the mask geometry.
- Hue is rotated in Oklab (GreyCard) vs HSL (old); colorize pulls in
  Oklab vs HSL. Both are named approximate in the mask row.
- Vibrance is new on both; the old engine's pixel formula and the
  vendored Oklab formula are different functions of the same slider.
- `Amount > 100%` is clamped on GreyCard and reported.
- The Add component law is the vendored union, not the old `max`.
- A mask's look still blends per mask on GreyCard while the old engine
  composites each mask's result sequentially; the S35 note stands.

## Retouch region rail

The S43 dirty-region rail composites retouch patches into a cached
developed base and finishes the region with **no** finish locals. It
already returns "cannot serve" whenever the engine has any mask
(`GreyCardRenderEngine.RenderRetouchRegionAsync` checks `HasMasks`), so
no new per-effect fallback rule is needed. Refine is spatial and needs
the whole guide; vibrance, hue, colorize and amount are pointwise in
the finish, but the existing any-mask gate keeps all five off the
region rail. A masked spot edit therefore re-renders the whole frame.

## Tests

| Class / command | Category | What it covers |
|---|---|---|
| `cargo test --lib mask::` | Rust | 37 mask/shape/join/schema tests, including the refine round trip and zero-omission |
| `cargo test` | Rust | the whole FFI suite (86 passed, 2 opt-in ignored) and patch regression 27 passed |
| `cargo test --lib preview::tests::a_refine` | Rust | the refined edge moves toward the picture boundary; at zero there is no refined raster; the render is deterministic and changes pixels |
| `cargo test --lib preview::tests::a_local_hue_shift` | Rust | zero is the plain finish; 60° changes it; the look builds a uniform 8-band mixer |
| `cargo test --lib preview::tests::a_local_colorize` | Rust | zero is the plain finish; 0.6 changes it; the look builds the tint |
| `cargo test --lib preview::tests::a_local_vibrance` | Rust | zero is the plain finish; 0.6 changes it |
| `GreyCardMaskConverterTests` | Fast | refine, hue, colorize, vibrance and amount mappings; zero fields stay out of the JSON; approximations reported |
| `GreyCardMaskTests` | Fast | the typed model round-trips every new field; JSON field names match the Rust schema; the ABI accepts the set |
| `GreyCardMaskRenderTests` | Native (skips without DLL/RAW) | a refine edit reaches the render, is deterministic, changes pixels and keeps the dirty-region rail off; the existing masked-quarter/neutral cases still pass |
| `DefaultEngineByteIdentityTests` | Fast | the six default-engine hashes are unchanged |

The full `-All` gate is a release gate and was not run for this branch.
Recorded at the branch tip, Windows x64:

- `cargo test` in `native/greycard_ffi`: FFI unit 86 passed, 2
  ignored, 0 failed; patch regression 27 passed. The ignored cases are
  the two opt-in measurement tests.
- The 20-class smoke set (the mask/byte-identity classes, the retouch
  region/native/parity classes, the viewport-host, localization,
  control-support, optical-native, initial-preview, spot and full
  `PhotoEditorTests` neighbours) ran 20/20 class exits 0 in 67.8 s.
- `GreyCardMaskTests` + `GreyCardMaskConverterTests` +
  `GreyCardMaskRenderTests` + `DefaultEngineByteIdentityTests` ran
  22 tests, 22 passed, 0 skipped: the two native mask renders executed
  on the D60 RAW with the rebuilt DLL, and the six default-engine
  hashes are unchanged.
- The vendored snapshot matches 740 files; `greycard_ffi.dll` matches
  the source fingerprint
  `26d4ef503c4cab5d21e0d5acc9b96b3d816bcedd4dbbf409e766eb3e40777513`
  at ABI 9 (no C ABI bump).

Visual checks remain: masked refine edges on a textured real RAW at
fit and zoom, a hue-shift and a colorize mask, the new vibrance slider
on both engines, amount 50/150, and the overlay footprint following the
refined edge.

## Left for later, with reasons

- **Brush Density / Pressures / AutoMask.** The old engine's enhanced
  plane painter dabs along the path with pressure-scaled radius, flow
  and a density cap, and gates AutoMask dabs by log-luma/chroma. The FFI
  painter uses the vendored disc raster; porting the dab painter would
  change every existing brush mask (including ones that never set
  density or pressure, because the UI writes pressure lists), and
  AutoMask is a spatial image-gated enhancement with no native field.
  This is a separate brush-parity step.
- **Semantic shapes (Subject, Sky, Background, ObjectSelection).** They
  are C# heuristic planes with guided refinement, stroke hints and an
  edge parameter. The FFI has no shape for a learned raster; carrying
  them would need a bitmap mask ABI and cache, not a mapping.
- **Moire reduction.** A local 4-neighbour display op; no local field in
  the vendored look and no GreyCard global equivalent to share.
- **Per-mask lens blur.** GreyCard has no lens-blur stage at all
  (`LensBlur` is unsupported globally), and the old masks also act as
  the global lens-blur focus plane. Not a mask mapping.
- **Local curves, grain, midtones, structure.** The vendored local look
  can carry them, but the old mask model has no such controls; adding
  them is a new product capability, not parity.
- **Per-mask dynamic range.** Needs a vendored locals-loop merge plus a
  new control on both engines; no old mask field to port.
- **Point Color and calibration inside masks.** Whole-picture plans in
  both engines; not mask-level capabilities in the old model.