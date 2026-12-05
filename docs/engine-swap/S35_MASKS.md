# S35 — masks on the GreyCard engine

The old engine kept Lightroom-style local masks in
`RawEditParameters.Masks` (`ImageMask` with components and
`MaskAdjustments`) and applied them inside its own render, after the
Fujifilm LUT and display encode. GreyCard has a native mask ABI
(`gc_masks_set_json` / `gc_masks_clear`, mask set version 1) and applies
the masks as finish locals **before** the Fujifilm look. The two engines
therefore agree on where a mask is but not on the picture a masked pixel
gets; the difference is kept and documented here, never hidden.

## Wiring

- `GreyCardMaskConverter` turns the edit's `ImageMask` list into a
  `GreyCardMaskSet` on every GreyCard render request. The engine keeps a
  hash of the serialized set and resends only when it changed; an empty
  usable set clears the native masks.
- The preview rail (`RenderPreviewAsync`, whole frame, ROI/zoom and
  draft), the display-linear rail and the export rail (including batch,
  which calls `ExportAsync` per file) all derive the set from the edit
  they are given. A neutral compare request (`ForceNeutralCompare`)
  clears the native masks so the before frame is unmasked.
- `SupportsMaskOverlay` is true while the native engine is available.
  The native preview has no overlay frame; the overlay tint is
  composited in C# over the returned BGRA from the same mask geometry
  (`GreyCardMaskOverlay`), in the three styles the old engine draws.
- The `Masks` control group is marked supported in
  `GreyCardEditControls`. A mask with a component or field GreyCard
  cannot carry shows `Not supported on this engine: …` in its row in the
  existing mask list (from the converter's unsupported report) and that
  part is skipped in the render.
- When GreyCard is unavailable the `FallbackRenderEngine` routes every
  call to the old engine and masks behave exactly as before.

## Coordinates

The old model stores positions in the oriented, uncropped display
picture, normalised per axis: `u = x / W`, `v = y / H`, both 0..1.
GreyCard stores both axes in units of the developed picture's width:
`u = x / W`, `v = y / W`, so `v` runs 0..(H/W). The converter scales
every old vertical coordinate by `H/W` (the reciprocal of the frame
aspect the edit mapper is handed). Quarter turns are already baked into
the old coordinates by `MaskEvaluator.RotateMasks90`; crop and straighten
are mapped by the native `mask_position` at render time, so the same
shapes follow the same pixels. The native mask set is not rescaled for a
preview target or an export long edge.

## Field mapping

| Fujify (`ImageMask` / `MaskAdjustments`) | GreyCard (`GreyCardMaskSet`) | Kind |
|---|---|---|
| `Id` (string) | `Id` (FNV-1a 64 of the string) | stable panel id |
| `Name` | `Name` | exact |
| `IsEnabled` | `Enabled` | exact |
| `Opacity` 0..100 | `Opacity` 0..1 (`/100`) | exact scale |
| `IsInverted` | `Mask.Invert` | exact |
| component `Operation` Add/Subtract/Intersect | `Mode` add/subtract/intersect | exact |
| component `IsInverted` / `IsEnabled` | `Component.Invert` / `Enabled` | exact |
| `LinearGradient` Start/End | `linear` from/to, `y * H/W` | exact geometry |
| `RadialGradient` center/radius/angle/feather | `radial` center, eigen radii, angle, `Feather/100` | exact geometry up to the native edge easing |
| `Brush` strokes (points, `RadiusNorm`, `Feather`, `Flow`, `IsEraser`) | `brush` strokes (`y * H/W`, radius in width units, `Feather/100`, `Flow/100`, Erase/Add) | exact geometry |
| `ExposureEv` stops | `Look.Exposure` | exact |
| `Contrast` -100..100 | `Look.Contrast` = `1 + c/100 * 0.20` | same scale as the global mapper |
| `Highlights`, `Shadows`, `Whites` -100..100 | `Look.*` = `v/100 * 2` stops | same scale as the global mapper |
| `Blacks` -100..100 | `Look.Blacks` = `v/100 * 0.3` | same scale as the global mapper |
| `Saturation` -100..100 | `Look.Saturation` = `v/100` | scale |
| `TemperatureShift`, `TintShift` | `Look.Temperature` = `5500 + shift*10` K, `Look.Tint` = `t/100 * 0.05` Duv | approximate (relative vs absolute) |
| `Clarity`, `Texture`, `Dehaze`, `Defringe`, `NoiseReduction`, `Sharpness` | the same-named `Look` fields (`/100`, sharpen `/100*2`) | approximate scales; GreyCard runs them in the finish before the LUT |
| `LuminanceRange` | `luminance` window | approximate (display luma vs Oklab L) |
| `ColorRange` | `color` window | approximate (HSL vs Oklch) |

## Unsupported on GreyCard (reported per mask, skipped in the render)

- components `Subject`, `Sky`, `Background`, `ObjectSelection` — GreyCard has no shape for them.
- `MaskAdjustments.Moire`, `LensBlur`, `LensBlurOutside`, `LensBlurBoost`, `LensBlurTransition` — no native local field.
- `MaskAdjustments.Amount` — GreyCard blends by mask weight and mask opacity only.
- `MaskAdjustments.ColorHue`, `ColorSat` — no native local HSL op.
- `MaskAdjustments.HueShiftDeg`, `Vibrance` — no native local field.
- `ImageMask.RefineEdges` — the native guided refine is not wired through the ABI's mask set (the native `Mask` has `refine`, the JSON does not).
- brush `Density`, `AutoMask`, `Pressures` — the native stroke carries radius, feather and flow only.
- component `ObjectHints`, `ObjectEdge` — no native shape.

Fields with an approximate mapping above are also named in the
unsupported report, so the row says the result will not be exactly the
old engine's.

## Stage-order difference

- **Old engine:** mask look is applied per pixel in display space, after
  the Fujifilm LUT and display encode (`RawPhotoRenderEngine.ApplyLocalMasks`),
  then the overlay tint.
- **GreyCard:** the mask's look is a finish local, blended in the scene
  before the Fujifilm stage (`native/greycard_ffi/src/mask/convert.rs`
  `look()` / `locals()`); the LUT sees the adjusted scene.

Consequences: an exposure or saturation change inside a mask is not
re-shaped by the LUT in GreyCard the way it is in the old engine; a
`Clarity`/`Texture`/`Dehaze` mask value, if mapped, acts before the LUT.
Pixels outside every mask are unaffected by either order.

## Comparing the two engines

1. Open the same RAW in the editor.
2. Add one mask with a linear or radial component and a visible
   adjustment (for example +1 EV, or saturation +50) and save nothing.
3. Switch the engine (`FUJIFY_RENDER_ENGINE=Fujify` / `GreyCard` or the
   engine setting) and compare the masked region: the unmasked picture
   and the mask footprint agree; the masked region's colour/tone differ
   because of the stage order above.
4. A neutral compare (`before`) frame must show no mask effect on either
   engine; the GreyCard path clears the native mask set for that frame.

## Tests

| Class | Category | What it covers |
|---|---|---|
| `GreyCardMaskConverterTests` | Fast | linear/radial/brush geometry, opacity/invert, unsupported report, stable serialization |
| `GreyCardMaskRenderTests` | Native (skips without the DLL/RAW) | edit masks reach the render; left quarter changes, the rest is byte-identical, neutral compare is unmasked |
| `GreyCardCropDevelopTests.MaskedGeometryRoiMatchesTheWholeFrame` | Slow (skips without the DLL/RAW) | masked geometry ROI against the whole frame and a masked export, now driven by the edit's masks |
| `DefaultEngineByteIdentityTests` | Fast | the six non-mask default hashes are unchanged |