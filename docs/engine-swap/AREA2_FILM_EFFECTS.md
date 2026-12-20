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
sample). On the CPU finish a 100 % ROI render therefore runs it over the
whole picture and crops afterwards, exactly as the S41 optical finish
does; the GPU viewport draws it over pass A's region instead (see "The
viewport").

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
global white balance instead of replacing it. The Fujifilm
`WbShiftRed/Blue` fine shift stays a separate control: its editor sliders
were retired in Stage 4 (see "Retired controls"), but the fields are
still mapped into the develop's white-balance target and are still used
by the camera HUD and recipe import.

## Retired controls

Stage 4 moved the overlapping sliders out of the editor inspector
(`DECISIONS.md` D14). Three controls are no longer shown there:

- **Optical Effects - Halation** and **Highlight Diffusion**, the S41
  display-referred stage (`S41_OPTICAL_EFFECTS.md`). Bleach Bypass and
  Fade stay visible in that group.
- **Fujifilm R/B shift** (`WbShiftRed`/`WbShiftBlue`) in the film-recipe
  white-balance block.

An old edit does not change: the fields stay in `RawEditParameters`,
stay saved, and still render. The CPU finish still applies the S41
halation and highlight diffusion, the R/B shift still moves the
white-balance target, and the camera HUD and recipe import still read and
write the shift.

The **Film Effects** group is the one place to adjust halation,
diffusion and red/blue crossover now. Its Halation, Diffusion and
White-balance crossover controls are the visible versions of the same
three ideas; they are different maths, not converted values, so an old
value is never moved into them.

## Neutral is a no-op

The native plan is neutral when every amount is at or under 0.005, and a
neutral plan returns the pixel unchanged, bit for bit. The C# mapper
omits the `film` section entirely at neutral, so an edit that never used
the panel writes the JSON it always wrote. The shaping fields (threshold,
radius, tint, core, rolloff, mid lift and the two crossover tints) act
only through their amount in the native plan. The C# side's
`FilmEffectsSettings.IsNeutral` is stricter: it also requires every
shaping field at its default, so a zero-amount film with a moved radius
counts as non-neutral to the mapper - it writes a `film` block that
changes nothing and keeps the viewport on the CPU finish. That is a
conservative test, not a render difference. `GreyCardFilmNativeTests`
holds a fully specified neutral film to the default render byte for byte.

## The viewport

The film has a WGSL stage in pass A of the two-pass viewport, above the
develop marker and in the CPU's order: after the masks read the source,
before the detail bands, the white balance and the exposure. The two glows
are drawn first, at half of each side, into four `Rgba16Float` planes (the
seed, two ping-pong planes, and the halation's result; the diffusion's
takes the seed's place once its blurs have read it): the seed is the
admitted 2x2 mean through the highlight mask, each scale is the box blur
applied twice an axis - clamping between passes exactly as the CPU's
`box_blur` does, so the picture's edge matches and not only the interior -
and a mix takes 0.6 of the tight scale and 0.4 of the wide, then the
halation's core and tint or the diffusion's roll-off. The composite in
`fs_main` screens them on, lifts the midtones, clamps to the picture's peak
and applies the crossover: the CPU's `film_pixel` arithmetic.

The glow's region is the pass A region on the full frame's
half-resolution grid, so a pan inside the region neither recomputes nor
shifts it; a film change or a new develop does. Pass A's region grows by
the kernel's reach, derived from the same radius formula the CPU glow uses
(`2 * (2r + 1) + 2` source pixels: the tent's support, the composite's
bilinear tap, and the half-resolution grid's alignment).

The diffusion clamps to the whole-frame picture peak, which is
non-local: it is the largest admitted channel, scanned once when the
picture is uploaded and carried in the draw's uniform, so no frame reads
the source again for it.

Memory is 32 bytes a half-resolution sample while the film acts (8 bytes a
source pixel: about 481 MB at 60 MP, 14 MB at a 1600 px preview). It is
reported by `gc_viewport_memory` as `film_bytes` and charged to the
viewport's budget. A neutral plan allocates nothing, draws nothing and
returns the pixel bit for bit.

The planes are keyed on the source size, the film plan and the develop
generation, and are reused while their size holds: a film edit misses the key
and redraws the glow into the planes it already has, it does not make new
ones. The pass A intermediate and the read-back staging buffer are reused the
same way. Each redraw submits a fixed number of small passes - twenty with
both effects acting, ten for one - and each pass creates its own 96-byte
uniform buffer, bind group and four texture views, exactly as the
output-sharpen passes beside it do. The per-frame count is fixed but not
zero: a film frame with both effects makes twenty uniform buffers, twenty
bind groups and about eighty views. They are host-side transients, not
textures, not reported by `gc_viewport_memory`, and released with the command
encoder; pooling them is a possible future improvement. The large
allocations - the glow planes, the pass A intermediate and the read-back
staging buffer - are the ones that are reused.

The CPU finish stays the reference and the fallback. `FUJIFY_VIEWPORT_FILM`
(internal: `auto`, `gpu` or `cpu`) selects the path for the tests; there is
no user-facing setting. In `auto` the host takes the GPU stage for the
effects it covers and the CPU finish otherwise.

During an explicit slider drag the editor draws finish-only changes on the
warm viewport host and keeps a debounced full settle behind the gesture
(`PhotoEditorViewModel.ScheduleRender`). A film edit is finish-only - the
film is not in the develop key - so while the GPU stage is available a
halation or diffusion drag is drawn by the host from its warm source on every
tick, with the same latest-wins rule as any other finish control: one request
in flight, a new tick only marks the loop dirty, and the latest edit is the
one drawn.

With `FUJIFY_VIEWPORT_FILM=cpu`, or when the host cannot draw the view, a film
edit takes the interactive CPU draft path with the status reason "…or film
effects", and that draft renders the whole film: both glows and the
crossover. There is no glow-less draft. The settle after the drag still runs
for what needs it (a reduced draft, noise reduction, hot pixels, a zoomed ROI
draft), and an explicit host drag always settles once at its end; the settle
paints the full film too. The draft is one coalesced frame at a time, and it
works on its own copy: the photo's edit and the catalog are never mutated.

## Radius at a small preview

The blur radius is a fraction of the finished frame's short edge:
`((0.25 + r) * short / 400)` in half-resolution samples, clamped to 1..8
(wide: three times that, at most 24). On a 1600 px preview of a 3:2 frame
the whole slider spans about 1–3 samples, so radius changes are barely
visible there; judge the radius at 100 % or on an export, where a 61 MP
frame reaches the 8-sample clamp.

## Memory (CPU finish)

One channel is processed at a time: the glow pass holds one shared work
plane plus three channel output planes per acting effect, plus a scratch
row. That is 16 bytes per half-resolution sample for one effect (4 for the
work plane + 3x4 for its output) and 28 for both (4 + 6x4). A 60 MP frame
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

A second run of the same test added the interactive draft scale
(`MaxEdge: 960`, a 0.6 edge; source 633x950, same target):

| Case | Draft-scale median |
|---|---|
| neutral | 94.7 ms |
| halation 50 | 195.2 ms |
| diffusion 50 | 174.4 ms |
| halation + diffusion 50 | 265.5 ms |
| halation + diffusion 100 | 257.1 ms |
| WB crossover 50 | 93.4 ms |

The draft scale barely moves the film cost: the half-resolution glow
shrinks with the source, but the screening and the crossover run per
output pixel at the 1600x1000 target. Halation + diffusion stays about
2.7x the neutral draft on the CPU path.

The crossover is nearly free against the baseline. The two glows are the
stage's cost - up to 3.3x the CPU finish baseline - and the draft table
shows the draft edge alone does not fix that. These are CPU-path numbers:
on the GPU stage a film drag is drawn by the warm viewport host (see "The
viewport"), so the interactive frame no longer pays the CPU glow cost. The
CPU finish keeps them as its reference and fallback.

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
