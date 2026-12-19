# Area 2 — the linear-light film effects

Halation, diffusion and the white-balance crossover, in one stage on the
developed picture. The controls live in the editor's **Film Effects**
section; every value is stored on `RawEditParameters.Film`
(`FilmEffectsSettings`) and written into the GreyCard edit's nested
`film` object.

## Where the stage runs

The develop produces the picture in linear light. At the very start of
the display finish (`greycard-render`'s `finish_pixel_display`, before
the detail bands, the tone curve, the look table and the display curve)
the film stage reads that linear picture, screens the glows onto it and
applies the crossover. It is a scene-referred effect: the halo is
exposed and shaped with the scene it came from, not with the displayed
picture.

The glow pass is whole-frame at half of each side (a 2x2 mean per
sample). A 100 % ROI render therefore runs it over the whole picture and
crops afterwards, exactly as the S41 optical finish does.

## The controls

Halation (`FilmEffectsSettings.Halation*`):

| Control | Range | What it does |
|---|---|---|
| Amount | 0..100 | How much of the halo is screened onto the picture. Zero is off. |
| Threshold | 0..100 | The luminance at which the halo starts to seed; a soft knee follows it, so only highlights glow. |
| Radius | 0..100 | How far the halo spreads: the tight blur plus a wider one at three times it. |
| Tint | 0..360 | The hue the halo takes (red at 0, warmer at 20, etc.). |
| Core | 0..100 | Takes the glow back out where the seeding highlight is strongest, so a bright point still reads as a point. |

Diffusion (`FilmEffectsSettings.Diffusion*`):

| Control | Range | What it does |
|---|---|---|
| Amount | 0..100 | How much of the diffused glow is screened onto the picture. Zero is off. |
| Threshold | 0..100 | The luminance at which the diffusion seeds; a soft knee follows it. |
| Radius | 0..100 | The spread of the diffusion's own tight and wide blurs. |
| Rolloff | 0..100 | Pulls the brightest glow back as its luminance rises above the threshold, so highlights bloom without clipping to a flat white. |
| Midtone Lift | 0..100 | Lifts the midtones by a bell over the original pixel's luma; zero at black and at white. |
| Reuse Halation Mask | on/off | Seeds the diffusion from the halation's mask instead of its own. It has effect only while the halation amount is above zero. |

White-balance crossover (`FilmEffectsSettings.Wb*`):

| Control | Range | What it does |
|---|---|---|
| Amount | 0..100 | The crossover's strength. Zero is off. |
| Shadow | -100..100 | The tint of the shadow end (two stops under mid grey and below): positive warms it (red up, blue down), negative cools it. |
| Highlight | -100..100 | The same for the highlight end (two stops over and above). |

The crossover is a red/blue split weighted by the pixel's log2
luminance about mid grey, applied as a gain normalised to the pixel's own
luminance. For a color of positive luminance it preserves luminance
exactly; a black (or non-positive-luminance) pixel falls back to the
gain's weighted mean, which does not preserve it. It composes with the
global white balance instead of replacing it, and the Fujifilm
`WbShiftRed/Blue` recipe shift stays a separate control.

## Neutral is a no-op

The native plan is neutral when every amount is at or under 0.005, and a
neutral plan returns the pixel unchanged, bit for bit. The C# mapper
omits the `film` section entirely at neutral, so an edit that never used
the panel writes the JSON it always wrote. The shaping fields (threshold,
radius, tint, core, rolloff, mid lift and the two crossover tints) act
only through their amount. `GreyCardFilmNativeTests` holds a fully
specified neutral film to the default render byte for byte.

## CPU-only viewport

The WGSL viewport has no film stage, so `GreyCardViewportHost`'s
`FinishIsGpuCompatible` is false while the film section is non-neutral and
the GPU host is bypassed: the frame comes from the CPU finish. During an
explicit slider drag the editor schedules an interactive CPU draft and a
debounced full settle (`PhotoEditorViewModel.ScheduleRender`); a
film edit takes that CPU draft path with the status reason "…or film
effects", and the settle runs after the drag. Request-to-frame is
therefore the CPU draft's latency, not the GPU's, and the presented
cadence is one coalesced draft at a time: a new tick marks the loop dirty
and only the latest edit is drawn.

## Radius at a small preview

The blur radius is a fraction of the finished frame's short edge:
`((0.25 + r) * short / 400)` in half-resolution samples, clamped to 1..8
(wide: three times that, at most 24). On a 1600 px preview of a 3:2 frame
the whole slider spans about 1–3 samples, so radius changes are barely
visible there; judge the radius at 100 % or on an export, where a 61 MP
frame reaches the 8-sample clamp.

## Memory

One channel is processed at a time, so the glow pass holds one work plane
plus one output plane per acting effect, plus a scratch row: 16 bytes per
half-resolution sample for one effect, 28 for both. A 60 MP frame
(9504x6336) is 15.05 M samples at half resolution: about 241 MB for one
effect and 421 MB for both. The crossover is pointwise and allocates
nothing.

## Measured latency

`GreyCardFilmTimingTests` (Study) opens `DSC00381.ARW` (61 MP Sony,
preview 1056x1584 after `MaxEdge: 1600`) and times
`RenderPreviewAsync` at a 1600x1000 target with the ROI equal to the
image, one warmup plus three runs per case, median:

| Case | Median |
|---|---|
| neutral (CPU finish baseline) | 99.6 ms |
| halation 50 | 226.7 ms |
| diffusion 50 | 183.2 ms |
| halation + diffusion 50 | 330.6 ms |
| halation + diffusion 100 | 325.4 ms |
| WB crossover 50 (shadow 60, highlight 60) | 106.9 ms |

Measured 2026-12-19 on this machine: Intel Core i7-13700HX (16 cores, 24
logical processors), .NET 11.0.1, CPU finish only - no GPU or viewport
adapter is involved. Research numbers, not a gate.

The crossover is nearly free against the baseline. The two glows are the
stage's cost - roughly two to three times the rest of the CPU frame - so
they are the part worth watching, but they do not prove a new scheduling
mechanism necessary: the drag's CPU draft renders at a reduced draft edge
(0.55–1.0 of the fit preview's long edge), which cuts the glow's sample
count quadratically, and the existing draft-plus-settle already keeps
full quality off the interactive frame. A future WGSL film stage, or a
lower draft scale, is the improvement path.

## Presets

Three built-in presets are seeded once into the saved recipes
(`FilmStockPresets`, marked by `AppSettings.FilmPresetsSeeded`):

| Id | Name | Character |
|---|---|---|
| `fujify-film-night-halation` | Night Halation | Strong warm halo, a little diffusion, warm shadows. |
| `fujify-film-soft-portrait` | Soft Portrait | Diffusion-led with reused halation mask and mid lift, mild crossover. |
| `fujify-film-cinema-diffuse` | Cinema Diffuse | Wide, rolled-off diffusion with a shadow/highlight split. |

Each preset carries all three groups and a sparse mask that applies only
the film section, so it layers over a photo's film simulation, tone and
white balance instead of replacing them. The preset amount slider scales
the three strengths; the shaping fields keep their preset values.
