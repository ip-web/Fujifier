# S45 — Dynamic range and Camera calibration on GreyCard

The last two old-engine editor controls now reach the GreyCard rail:
Dynamic range as GreyCard's continuous 100–400 highlight shoulder
(Fujify keeps its DR100/200/400 steps), and Camera calibration as an
exact native stage. `RawEditParameters` remains the single source of
truth; the C# mapper writes the native fields; zero/neutral defaults
serialise nothing.

## Dynamic range

### What the old engine does

`RawEditParameters.DynamicRange` is 100, 200 or 400 and only those
three values are accepted by the editor setter. The **base exposure
lift is not driven by this field**: `RenderSupport.ComputeBaseLiftEv`
adds `log2(dr/100)` to the frame's `BaselineExposureEv` from the file's
EXIF DR (`RawMetadataReader.TryGetFujiDevelopmentDynamicRange`), so a
DR200/400 RAF opens one/two stops brighter whether or not the slider
moved. The slider drives the shoulder alone:

```
ratio = dr / 100
drK   = (ratio - 1) / ((ratio - 0.18) · (1 - 0.18))     (0, 0.6701, 0.9578)
L     = 0.2126 R + 0.7152 G + 0.0722 B                   (linear sRGB)
L'    = 0.18 + (L - 0.18) / (1 + drK · (L - 0.18))       only for L > 0.18
C'    = C · L' / L                                        (R, G, B alike)
```

It is pointwise, luminance-preserving and highlight-only: nothing at
or below middle grey changes. It runs after the scene contrast, shadows
and highlight curve, and before F-Gamut/F-Log2/the LUT, in the same
pixel loop for preview, ROI and export. The old GPU viewport is a
per-channel variant; the CPU formula is the reference here.

### What GreyCard does

`Tone` gains an optional `dynamic_range` (100..400); absent or 100 is
off and is left out of the sidecar. The stage is inside `shape_rolled`
in `greycard-render`'s `finish.rs`, after the scene highlights and
before the white point, i.e. the old engine's pre-LUT slot. It uses the
working space's luminance (`0.2627, 0.6780, 0.0593`); the same physical
colour has the same luminance in linear Rec.2020 and linear sRGB, so
the scale is the same one the old sRGB weights produced.

The editor shows:

- **Fujify** — the existing DR100/200/400 segmented buttons, writing
  `RawEditParameters.DynamicRange`.
- **GreyCard** — a continuous 100–400 slider, writing
  `RawEditParameters.GreyCardDynamicRange` (nullable). Null means
  *inherit*: the mapper uses `DynamicRange` while the new field is
  unset, so a DR200/400 recipe still acts after the engine switch.
  Moving the slider makes the value explicit; an explicit 100 turns
  the shoulder off even on a DR400 recipe. The nullable field is left
  out of the saved editor JSON at null.

The mapper writes `light.tone.dynamic_range` (omitted at ≤100). Zero
defaults therefore leave the native JSON and the rendered picture
byte-identical; the DR100 default and legacy DR200/400 behaviour are
the old engine's own shoulder values at the continuous scale's 200 and
400 points.

### Differences from the old engine

- The old control is discrete; GreyCard is continuous. 200 and 400 are
  the old DR200/DR400 curves; 137 is a new interpolation, not a Fuji
  setting.
- The shoulder is placed before GreyCard's whites (the old engine has
  no separate post-highlight whites stage). GreyCard's whites therefore
  shape the already-shouldered top.
- The base lift remains the frame's EXIF fact on both engines; the
  control never adds another lift. This corrects S32's "coupled"
  wording: the coupling is EXIF→EXIF, not slider→exposure.
- The old GPU viewport's per-channel shoulder is not reproduced.
  GreyCard's GPU viewport has no shoulder at all, so the host keeps the
  CPU finish while the shoulder (or calibration) acts. The region rail
  (`gc_preview_region`) stays valid: the stage is pointwise and runs
  after the retouch, so a dirty rectangle gets the same pixels as the
  crop of the whole develop.

## Measured and visual checks

- `cargo test -p greycard-render s45` — identity at absent/100/NaN,
  highlight-only movement, hue preservation, the exact knee and
  determinism (3 cases).
- `cargo test -p greycard-edit dynamic_range` — absent at default,
  written/read at 250 (1 case).
- `GreyCardEditMapperTests.ContinuousDynamicRangeInheritsAndRoundTrips`
  — omission at neutral, DR200 inheritance, an explicit 137, and an
  explicit 100 overriding DR400.
- `PhotoEditorOpticalVmTests` — slider inheritance/clamping, the
  catalogue reset clearing both fields, and the compare frame dropping
  the shoulder.
- Visual: a high-contrast frame (bright sky, textured shadows); drag
  the GreyCard slider 100 → 200 → 400; the brightest quarter should
  compress, shadows stay put, hue stay; compare view must show the
  un-shouldered frame; the 100 % view must match the export crop.