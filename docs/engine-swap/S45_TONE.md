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

## Camera calibration

### What the old engine does

`CameraCalibrationSettings` is seven sliders, each −100..100, neutral
when every value is under 0.05:

```
for primary p in {R, G, B}:
    e_p = unit axis
    L_p = 0.2126 e_R + 0.7152 e_G + 0.0722 e_B
    c_p = e_p − L_p · (1,1,1)
    o_R = (0, 0.75, −0.75)   o_G = (−0.70, 0, 0.70)   o_B = (0.75, −0.75, 0)
    sat = 1 + clamp(s_p/100) · 0.45        (0.55..1.45)
    hue = clamp(h_p/100) · 0.35
    v_p = L_p + sat · (c_p + hue · o_p)
M = columns v_R, v_G, v_B; every row divided by its row sum (white stays neutral)

nr,ng,nb = M · (r,g,b)
t  = clamp(ShadowTint/100) · 0.045
L  = max(0, 0.2126 nr + 0.7152 ng + 0.0722 nb)
st = t / (1 + 8L)
r' = max(0, nr · (1 + 0.5 st))
g' = max(0, ng · (1 − st))
b' = max(0, nb · (1 + 0.5 st))
```

It is pointwise, in linear sRGB, after the exposure/detail stages and
before the scene contrast/tone and the LUT, in the same loop for
preview, ROI and export. The old GPU fast path is bypassed for any
non-neutral calibration; there is no shader.

### What GreyCard does

`Edit.calibration` is a `CameraCalibration` with the same seven fields,
neutral within 0.05 and omitted from the sidecar at neutral. The finish
applies it once per pixel after the exposure gain and before the Oklab
mixer and the scene tone, i.e. the old engine's pre-tone slot. The
matrix is built in linear sRGB, then conjugated into the working space
(`from_srgb · M · to_srgb`); the shadow tint keeps the sRGB luma and
per-channel gains the old formula defines, with the pixel converted to
sRGB for that step and back. The seven sliders already existed in the
editor; GreyCard now reports the group as supported, and the section
title and labels are localized.

### Differences from the old engine

- The matrix is the old one, but applied through the working-space
  conversion: a Rec.2020 pixel becomes linear sRGB, takes the matrix
  and tint, and returns. A neutral grey stays neutral; a saturated
  colour follows the same sRGB-basis geometry the old engine used.
- The old GPU viewport is bypassed; GreyCard's viewport host keeps the
  CPU finish while calibration acts, as it does for the DR shoulder.
  The region rail stays valid: the stage is pointwise and runs after
  the retouch, so a dirty rectangle matches the whole develop's crop.
- The stage runs before GreyCard's mixer, whereas Fujify's HSL mixer
  is post-LUT. That ordering was already accepted for the Oklab mixer;
  calibration itself is in the old pre-LUT slot.
- A mask's look can carry the same `Tone.dynamic_range` field, but the
  finish reads the shoulder from the global tone only; a mask's copy
  is ignored. The C# mapper never writes it for masks.

### Schema levels and the census

The DR and calibration fields are new since schema 10, so `levels.rs`
gains levels 14–19. Levels 14–17 also record the S41 optical fields,
which had been written without a level; without them a build at 13
would drop them from a state it rewrites. Level 18 covers the tone
shoulder on the global tone and a mask's copy; 19 covers calibration.
The `sparse/census.rs` tree, LATER list, and golden edits are extended
accordingly. No schema version bump and no C ABI change.

## Localization keys

Added to every locale file (English text; translation pending):

- `EditorCalibration` — "CALIBRATION"
- `EditorCalShadowTint` — "Shadow Tint"
- `EditorCalRedHue` / `EditorCalRedSat` — "Red Primary Hue" / "Red Primary Sat"
- `EditorCalGreenHue` / `EditorCalGreenSat` — "Green Primary Hue" / "Green Primary Sat"
- `EditorCalBlueHue` / `EditorCalBlueSat` — "Blue Primary Hue" / "Blue Primary Sat"

`EditorDynamicRange` (the label shared by the Fujify buttons and the
GreyCard slider) is now present in all twelve languages as "DRange"
instead of falling back to English.

### Tests

- `cargo test -p greycard-render s45_calibration` — neutral absence,
  white/grey neutrality under a strong hue/saturation matrix, the
  shadow tint's magenta direction and luma falloff, exact parity with
  the old sRGB formula on four colours and determinism (3 cases).
- `GreyCardEditMapperTests.CalibrationRoundTripsAndIsOmittedWhenNeutral`.
- `PhotoEditorOpticalVmTests` — the sliders reach the engine, the reset
  command neutralises them, and the catalogue reset clears the group.
- `cargo test -p greycard-edit` — 763 passed, 9 ignored, including the
  census tree/default/level tests and the sidecar floor tests.

### Visual checklist

- A saturated frame (red fabric, green foliage, blue sky): move each
  primary hue and saturation one at a time; the named primary moves,
  neutrals stay neutral.
- Shadow tint −100 → +100 on a dark frame: green → magenta, strongest
  at black and fading through the midtones.
- Reset returns neutral; compare view drops the matrix and tint; the
  100 % view matches the export.