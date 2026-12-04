# S18 — Honest controls

> This is the S18 snapshot. S19–S32 have since mapped more groups
> (dehaze, grading, black and white, straighten and keystone); see
> `S32_CONTROLS.md` for the current control table.

GreyCard now reports which editor controls it honors, and every control
it does not honor is disabled or visibly marked. The edit object keeps
its values so switching back to Fujify restores them; the GreyCard
engine is sent a sanitized copy with unsupported fields at their
defaults. The default Fujify engine is byte-identical.

## One table for every control

`EditControlCatalog` owns this table. The engine reports a capability
per group through `RenderEngineCapabilities.Controls`; the view model
turns that into bound properties. Views never inspect the engine kind.

| Control group | `RawEditParameters` fields | GreyCard | What happens |
|---|---|---|---|
| Film simulation | `FilmProfile`, `LutStrength` | **Mapped** | Official Fujifilm LUT only, verified by SHA-256. |
| Custom LUT | `FilmProfile`, `CustomLutId` | **Unmapped** | A custom LUT has no GreyCard input space. The preview degrades to Neutral, the banner names it, and the original selection is kept for Fujify. |
| ACROS filter | `MonoFilter` | **Unmapped** | The ACROS LUT is monochrome; the colour filter is not sent. |
| White balance | `WhiteBalance`, `TemperatureKelvin`, `Tint` | **Mapped** | As-shot and custom temperature/tint. |
| WB fine shift | `WbShiftRed`, `WbShiftBlue` | **Unmapped** | No GreyCard field; disabled in the UI. |
| Light | `ExposureEv`, `Contrast`, `Highlights`, `Shadows`, `Whites`, `Blacks` | **Mapped** | Scene tone; contrast is a slope about mid grey, whites/blacks fold into the same scene tone. |
| Dynamic range | `DynamicRange` | **Unmapped** | No GreyCard control. The setting is reset on the preview copy and no longer affects `preserve_hue`. |
| Color | `Saturation`, `Vibrance` | **Mapped** | Scene-linear Oklab pass. |
| HSL mixer | `ColorMixer` | **Approximate** | Hue and saturation map; band luminance is a ±1 stop approximation of Fujify's Oklab L. The section shows the approximation note. |
| Texture, clarity & structure | `Clarity`, `Texture`, `Structure` | **Mapped** | GreyCard's three scene-linear local-contrast bands. |
| Defringe | `Defringe` | **Approximate** | One amount drives both GreyCard hue windows; radius, threshold and window widths stay at their defaults. |
| Sharpening | `Sharpness`, `SharpenRadius`, `SharpenMasking` | **Approximate** | Maps to GreyCard's display-referred output unsharp mask; halos differ from Fujify's scene-light sharpening. |
| Sharpen detail | `SharpenDetail` | **Unmapped** | No GreyCard equivalent; disabled. |
| Luminance NR | `NoiseReduction` | **Approximate** | Maps to the profiled denoiser's one strength; no detail/contrast. |
| NR detail & contrast | `NoiseReductionDetail`, `NoiseReductionContrast` | **Unmapped** | No GreyCard equivalent; disabled. |
| Colour NR | `ColorNoiseReduction`, `ColorNoiseReductionDetail`, `ColorNoiseReductionSmoothness` | **Unmapped** | No separate chroma strength; disabled. |
| Remove hot pixels | `RemoveHotPixels` | **Unmapped** | No FFI preview equivalent; disabled. |
| Dehaze | `Dehaze` | **Unmapped** | Not mapped to a GreyCard stage. |
| Color Chrome | `ColorChrome`, `ColorChromeBlue` | **Unmapped** | Not a GreyCard look stage. |
| Tone curve | `ParametricCurve`, `CurveRgb`, `CurveRed`, `CurveGreen`, `CurveBlue` | **Unmapped** | Point and parametric curves are post-LUT. |
| Point color | `PointColors` | **Unmapped** | Targeted ranges are not implemented. |
| Color grading | `ColorGrading` | **Unmapped** | Three-way grading is not implemented. |
| Calibration | `Calibration` | **Unmapped** | Camera calibration is not implemented. |
| Black & white | `ConvertToGrayscale`, `GrayscaleMix` | **Unmapped** | Conversion and the grayscale mixer are not mapped; the ACROS LUT gives monochrome. |
| Vignette | `Vignette`, `VignetteMidpoint`, `VignetteRoundness`, `VignetteFeather`, `VignetteHighlights`, `VignetteStyle` | **Unmapped** | Post-LUT effect. |
| Grain | `Grain`, `GrainSize`, `GrainAmount`, `GrainSizeNumeric`, `GrainRoughness` | **Unmapped** | Post-LUT effect. |
| Optical effects | `HighlightDiffusion`, `Halation`, `BleachBypass`, `Fade` | **Unmapped** | Post-LUT effects. |
| Geometry | `Rotation90Steps`, `FlipHorizontal`, `FlipVertical`, `CropLeft`, `CropTop`, `CropWidth`, `CropHeight`, crop aspect fields | **Mapped** | Crop, quarter turns and flips. |
| Straighten & perspective | `StraightenAngleDeg`, `UprightMode`, `PerspectiveGuides`, `UprightHomography`, `PerspectiveVertical`, `PerspectiveHorizontal`, `PerspectiveRotate`, `PerspectiveAspect`, `PerspectiveScale`, `PerspectiveOffsetX`, `PerspectiveOffsetY`, `PerspectiveConstrainCrop` | **Unmapped** | Not mapped to GreyCard geometry; the straighten slider is disabled. |
| Lens correction | all `Lens*` fields | **Approximate** | S-L4 maps Off/Auto/Manual, the three switches, manual distortion/CA, and an imported `.lcp`; an exact or body-derived match applies automatically, an approximate one only after the picker accepts it. Auto scale is GreyCard's framing. |
| Masks | `Masks` | **Unmapped** | Local masks are Fujify-only; the mask tool is disabled. |
| Retouch | `Spots`, `RedEyes` | **Unmapped** | Healing, clone and red-eye are Fujify-only; the tools are disabled. |
| Lens blur | `LensBlur` | **Unmapped** | Disc bokeh is Fujify-only. |

`EditControlCatalog.CatalogCoversEverySettableEditField` reflects over
every settable `RawEditParameters` property and fails if a field is not
in this table, so the table cannot silently drift from the model.

## What the UI does

- The top toolbar shows an **Engine** chip with `Fujify` or `GreyCard`
  and, for a limited engine, a `N not applied` badge.
- The inspector starts with a banner listing every disabled group for
  the active engine. When the current photo actually sets a disabled
  group, a second line names those groups.
- Every unmapped control is disabled through
  `Controls.<Group>Enabled`; its tooltip carries the engine's reason.
  Mask, heal and red-eye cannot be entered: the toolbar toggles use
  `CanUseMasks`/`CanUseRetouch`, and the mode setters refuse them.
- The HSL mixer stays enabled but shows the approximation note.
- A custom LUT is visibly unsupported; an existing custom selection
  renders Neutral and is named in the banner rather than failing the
  preview.

The bindings are to capability-derived properties, not to
`RenderEngineKind`; adding another engine only requires it to report
its `Controls` set.

## Mapper and engine guarantees

- `GreyCardEditMapper.ToJson` no longer lets `DynamicRange` change
  `preserve_hue`. `HasToneModifications` still includes DR for the
  Fujify path; the mapper now checks only the mapped tone sliders.
- `GreyCardRenderEngine.SyncEdit` sends
  `EditControlCatalog.ClearUnsupported(edit, controls)`: a clone with
  every unsupported group reset. The caller's edit is untouched, so
  values survive a switch back.
- Unsupported fields do not change the JSON sent to GreyCard. The one
  deliberate exception is a custom LUT, which becomes Neutral because
  GreyCard has no custom-LUT input space; that degrade is reported as
  unapplied.

## Tests

`RenderEngineControlSupportTests`:

1. every settable `RawEditParameters` field is in the catalog;
2. GreyCard reports exactly the mapped/approximate groups and a reason
   for every disabled one;
3. Fujify reports every group;
4. each unsupported group leaves the GreyCard JSON byte-identical
   (custom LUT is asserted as the documented Neutral degrade and is
   listed as unapplied);
5. each mapped/approximate group does change the JSON;
6. clearing unsupported fields works on a copy while the original edit
   keeps its values and Fujify re-enables them;
7. a GreyCard view model reports `GreyCard`, reports the detail
   sub-groups with their own support (mapped, approximate or disabled),
   disables Grain and the HSL approximation, names the groups a photo
   uses, and a Fujify view model re-enables them.

The existing GreyCard mapper, parity, S15 and native-contract tests and
`DefaultEngineByteIdentityTests` still pass with the same hashes.

## Remaining work

- S19 has split the old Detail row into Texture/Clarity/Structure,
  Defringe, Sharpening, Sharpen detail, Luminance NR, NR detail/contrast,
  Colour NR and hot pixels, so the controls with no equivalent are
  disabled individually.
- The engine's reason strings are English; the localized banner and
  badge use the new `EditorEngine*` keys, and the reason tooltips are
  developer-facing until they are localized.
- Fujify's lens-correction controls are mapped as of L4; the group is
  approximate because an approximate database name is offered rather
  than applied silently.

## Default engine

No Fujify render code changed. The S14/S17 hashes are unchanged and
were reproduced by this step's runs.