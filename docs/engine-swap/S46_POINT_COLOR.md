# S46 — Point Color on GreyCard

Point Color is the last old-engine colour control on the GreyCard rail.
GreyCard has no selective-colour stage, so this is a native port, not a
mapping: the vendored edit schema gains `point_color`, and the finish
applies Fujify's OkLCh targets after the look table. `RawEditParameters`
remains the single source of truth; the C# mapper writes the active
swatches; none active serialises nothing.

## What the old engine does

`RawEditParameters.PointColors` is a list of `PointColorTarget`: the
sampled Oklab colour, `Lum`, `Chroma`, `HueDeg` (degrees, −180..180),
the UI label `SwatchHex`, four shifts, each −100..100 — `HueShift`,
`SatShift`, `LumShift`, `Variance` — and four ranges, 0..100 — `Range`,
`HueRange`, `SatRange`, `LumRange`, defaulting to 50. A swatch is
neutral, and skipped, when all four shifts are under 0.05 in magnitude.
The compiler acts on the first eight non-neutral swatches, in list order.

Per target, with the sliders clamped:

```
k   = max(0.05, Range / 50)
Dh  = HueShift / 100 · 0.50                       (radians)
Sat = SatShift / 100
Dl  = LumShift / 100 · 0.20
Var = Variance / 100 · 0.80
Wh  = (0.10 + 0.60 · HueRange / 100) · k          (radians)
Wc  = (0.02 + 0.12 · SatRange / 100) · k
Wl  = (0.05 + 0.40 · LumRange / 100) · k

wh = C_target < 0.02 ? 1
     : (1 − smoothstep(Wh/2, Wh, |wrap(h − H)|)) · smoothstep(0.005, 0.025, c)
wc = 1 − smoothstep(Wc/2, Wc, |c − C|)
wl = 1 − smoothstep(Wl/2, Wl, |l − L|)
w  = wh · wc · wl

h += w · (Var · wrap(h − H) + Dh)
c += w · Var · (c − C)
c  = max(0, c · (1 + w · Sat))
l += w · (Var · (l − L) + Dl)
```

`smoothstep(t) = t²(3 − 2t)` on the clamped 0..1 position; the hue is
wrapped to (−π, π]. Each swatch sees the previous swatch's L, C and
hue, so overlapping targets compose in list order.

The stage runs on display-encoded sRGB in OkLab, after the Fujifilm LUT,
the tone and the point curves, and before grading, saturation/vibrance,
the vignette, the sharpen, the optical effects and the grain. It is
pointwise, global only (a mask carries no Point Color), and the CPU
reference caps at eight swatches; the old GPU viewport caps at four and
is bypassed above four or with the range preview on.

**Range preview.** `VisualizePointColorRange` compiles the selected
target, computes its weight at each pixel after every swatch has been
applied, and multiplies the pixel's chroma by that weight: colours in
range keep theirs, the rest go grey at their own lightness. It is a
preview-only flag; the export is never visualised. The eyedropper
samples the rendered preview bitmap and stores the sampled sRGB colour's
OkLab target and hex.

## What GreyCard does

`Edit.point_color` is a `PointColor` of `swatches`, each a `PointSwatch`
with `lum`, `chroma`, `hue` (degrees), `hue_shift`, `sat_shift`,
`lum_shift`, `variance`, and `range`, `hue_range`, `sat_range`,
`lum_range`. The native compiler reproduces the block above field for
field and applies the first eight non-neutral swatches in list order.

The stage is in `finish_pixel_display` after the look table and before
the vignette shown — the old engine's post-LUT slot, and before the
output sharpen, the optical finish and the grain. It is global only and
pointwise. The working space's Oklab (`greycard_render::finish::oklab`,
Ottosson's matrices composed with the space's) is colorimetric, so a
physical colour reads the same L, C and hue the old engine's sRGB Oklab
read; the sampled targets carry over unchanged. The stage edits L, C and
hue in place and returns to the working space with the same Oklab.

The C# mapper writes `point_color.swatches` with the active swatches'
target and sliders, clamped as the native compiler clamps them. The
section is left out when the list is empty or every swatch is neutral,
so an edit that never used Point Color writes the JSON it always wrote.
The editor's Point Color section is already visible; GreyCard now
reports the group as supported, so the section enables and the existing
picker, swatch list and sliders work unchanged.

The eyedropper still samples the preview bitmap. Because the stage runs
after the look and the curves, the sampled target describes the colour
the user sees, the same relationship the old engine has.

**Range preview.** GreyCard composites the visualisation on the C#
preview, after the native render and before the mask overlay
(`GreyCardPointColorVisualizer`): the selected target's weight
multiplies each BGRA pixel's OkLab chroma, in-range pixels are left
byte-identical. The native edit JSON carries no preview-only field, and
the export never gets a visualisation target.

**Viewport.** The WGSL viewport has no Point Color stage, so the host
keeps the CPU finish while any non-neutral swatch acts
(`FinishIsGpuCompatible`), as it does for the DR shoulder and
calibration. The stage is pointwise, so this is a coverage fallback.

## Differences from the old engine

- The old engine applies Point Color before grading and before
  saturation/vibrance. GreyCard's grading is baked into the post-tone
  curves and its vibrance/saturation run in the pre-tone Oklab pass, so
  the ported stage comes after both. The targets were sampled from the
  displayed picture, which is why the stage sits after the look and the
  curves rather than in the pre-tone Oklab pass.
- The old engine applies the formula on display-encoded sRGB with its
  fast cube-root/atan2 approximations and clamps the linear sRGB result
  to 0..1 at the stage end. GreyCard applies it on the working space's
  Oklab and clamps only at the output transform. In-gamut colours follow
  the same formula; an out-of-gamut overshoot is gamut-handled by
  GreyCard's output rail rather than clipped to sRGB at the stage.
- The old CPU reference caps at eight swatches (the old GPU at four);
  GreyCard caps at eight, the CPU reference's number.
- The old range preview runs inside the colour stage, before grading,
  saturation and the vignette; GreyCard's runs after the whole finish on
  the 8-bit preview. The selection shape (chroma × weight, lightness
  kept) is the same; the preview may differ by a code from an 8-bit
  round trip, and it is display-only.
- The old engine drops Point Color for the GPU viewport above four
  swatches or with the preview on; GreyCard keeps the CPU finish for any
  active swatch, so all eight act in the viewport too.
- Masks and the compare frame are unchanged: a mask carries a look, not
  Point Color, and the existing neutral-compare clone clears the list.

## ROI and retouch region rail

The stage is pointwise and runs inside `finish_pixel_display`, which the
whole-frame, banded, ROI and export paths share; the region rail
(`gc_preview_region`) finishes its dirty region through the same
`Baked::global`, so a region's pixels are the crop of the whole develop.
No C ABI change: `GC_ABI_VERSION` stays 9.

## Schema levels and the census

`point_color` is level 20 in `levels.rs`. It is a section added whole,
so `sparse/census.rs`'s `LATER` holds one line; the census tree takes
the section and its swatches apart, and the census edit sets an active
swatch so the field is written and read back. A build at 19 has no
stage and would drop the swatches from every state it writes. The sidecar
write floor test uses `KNOWN + 1`, so the new level needs no change
there. No schema version bump and no C ABI change.

## Localization keys

Added to every locale file (English text; translation pending):
`EditorPointColor`, `EditorPointColorPick`, `EditorPointColorPicking`,
`EditorPointColorVisualize`, `EditorPointColorRemove`,
`EditorPointColorHueShift`, `EditorPointColorSatShift`,
`EditorPointColorLumShift`, `EditorPointColorVariance`,
`EditorPointColorRange`, `EditorPointColorHueRange`,
`EditorPointColorSatRange`, `EditorPointColorLumRange`. The section's
slider labels, Remove and the pick button now bind them instead of
hardcoded English; the four keys that existed only in English are now in
all twelve languages.

### Tests

- `cargo test -p greycard-render s46` — neutral/empty absence, parity
  with the old formula on four colours and two swatches, a target moving
  its colour and leaving a far hue, list order, the eight cap, and the
  banded finish agreeing with the whole frame and the direct pixel
  (6 cases).
- `cargo test -p greycard-edit` — the schema test writes no section at
  none or all-neutral, writes and reads an active swatch, and the write
  floor is 20; the census tree, default and level tests cover the rest.
- `GreyCardEditMapperTests.PointColorRoundTripsAndIsOmittedWhenEmptyOrNeutral`
  — omission, two swatches' fields and order, and the round trip.
- `RenderEngineControlSupportTests` — Point Color reported supported on
  GreyCard and a mutator changes the edit.
- `GreyCardPointColorVisualizerTests` — in-range bytes kept, a far hue
  goes grey at its lightness.
- `GreyCardCompareNativeTests` — with an active swatch in the edit, the
  edited preview differs and the neutral compare still matches a fresh
  default, through the mapper's JSON and the real FFI.
- `DefaultEngineByteIdentityTests` — the six old-engine hashes unchanged.

### Visual checklist

- A saturated frame (red fabric, green foliage, blue sky): pick the red
  fabric, shift hue and saturation strongly; only the fabric family
  should move. Widen and narrow the ranges and watch the selection
  spread. Add a second green swatch and check the order in the list does
  not visibly reorder the two families.
- Pick a skin tone, lower saturation and raise lightness; the face
  should soften without the background shifting. Compare view must drop
  the effect; the 100 % view and the export must match.
- Turn Visualize Range on: in-range pixels keep their colour, the rest
  go grey preserving brightness; the mask overlay must still draw on
  top. The export must never show the grey preview.
- On a GreyCard edit, switch the engine from Fujify and back: the
  swatches and sliders are kept and act on both.