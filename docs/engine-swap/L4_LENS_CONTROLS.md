# L4 — Lens controls, picker and framing

GreyCard's lens rail is now wired end to end: its own database resolves
the file's body and lens, the edit mapper carries the section, the UI
uses the same controls as before but enabled, and an approximate name is
offered rather than applied. The default Fujify engine is unchanged.

## What maps

| Fujify control | GreyCard field | Conversion |
|---|---|---|
| Lens correction Off / Auto / Manual | `lens.enabled`, `lens.chosen` | Off writes `enabled:false`; Auto leaves `chosen` out (the file's lens); Manual writes `{"database": name}` or `{"lcp": file}` |
| Distortion | `lens.distortion` | switch |
| Chromatic aberration | `lens.chromatic_aberration` | switch |
| Vignetting | `lens.vignetting` | switch |
| Manual distortion | `lens.manual` | `v / 200` (Fujify ±100 → GreyCard poly3 k1 ±0.5) |
| Manual red / blue CA | `lens.ca_red`, `lens.ca_blue` | `v / 10000` (Fujify ±100 → radius fraction ±0.01) |
| Auto scale | `lens.auto_scale` | always on: GreyCard's framing is accepted |
| Constrain crop | — | no separate field; auto scale is the framing |
| Defringe | `lens.defringe*` | unchanged from S18 |
| Adobe .lcp | `lens.chosen` `{"lcp": file}` | imported into the profile folder, named by its file |

`RawEditParameters` gains `LensLcpFile`; the capability catalog covers
it, the catalog reset clears it, and `GreyCardEditMapper` round-trips
every value. The manual distortion and CA are on top of the profile's,
as GreyCard defines them; Fujify's distortion/vignette *amount* sliders
have no GreyCard equivalent and are not sent.

## Automatic, approximate and manual

`greycard_ffi` resolves the file with `Database::lookup`. The automatic
path (`lens.chosen` omitted) corrects only:

- an **exact** name: the file's lens and the database entry have the
  same tokens in the same order after the maker is dropped, or
- a **body-derived** lens: a compact's fixed lens taken from its body.

An **approximate** name (a different generation, a spelling the matcher
accepts) is returned with its matched name, quality and offered
corrections, but `automatic_correction` returns none, so nothing is
corrected until the user accepts it. Accepting is a manual choice: the
picker row sets `LensCorrectionMode.Manual` and the database name, which
the mapper writes as `{"database": name}`.

The UI adds "Import Adobe .lcp" (GreyCard only) and the existing
"Use EXIF" now accepts the matched lens as a manual choice on GreyCard.
The badge reads `Approximate: <lens> (pick to apply)`, `From body:
<lens>`, or the exact `Lensfun EXIF: <lens>` line.

## No Fujify lens code on the GreyCard rail

The view model branches on the active engine. With GreyCard it calls
`GreyCardRenderEngine.ResolveLens`/`ListLenses`/`ImportLcp` (the FFI's
`gc_lens_*`), never `DngLabNative.MatchLensfunProfile` or
`SearchLensfunProfiles`. Fujify's lens fields and native code remain for
the default engine and are deleted with it.

## Framing

The automatic scale is the smallest magnification that leaves no empty
edge after distortion correction. The picture keeps the full sensor
frame; the crop and geometry run afterwards. Measured with
`GreyCardLensFramingTests` (Study), reduced open, Release:

| Body | Frame | Lens | Quality | Auto scale |
|---|---|---|---:|---:|
| X-T4 | 1040×693 | XF16-55mmF2.8 R LM WR | exact | 1.0003 |
| X100F | 666×1000 | X100 & compatibles (Standard) | from body | 1.0007 |
| D60 | 1029×685 | — | none | — |
| Z6 | 1512×1006 | Nikkor Z 24-70mm f/4 S | exact | 1.0381 |

The Z6's wider distortion needs the most magnification; the Fujifilm
lenses are nearly distortion-free at these focals. The D60 file names no
lens and the snapshot has no fixed lens for it, so its framing is
unchanged. `gc_lens_resolve` returns the resolved scale, so a later UI
can show the exact magnification.

## Baselines and the crop path

No GreyCard-rail numeric baseline was pinned to the uncorrected framing:
the S15 parity, geometry-sample, detail-sample and export tests compare
within a run (or against the default engine), and they passed with the
lens active. The default-engine S14 hashes are unchanged.

Two behaviours changed deliberately:

- **ROI crop develop**: a lens correction resamples the whole frame, so
  a mosaic crop cannot see across its margin. `crop_path_wanted` now
  falls back to the full develop whenever the lens acts (an exact match
  or manual values), and the S27 crop test turns the lens off because it
  measures that seam. This is a performance choice, not a pixel change:
  the full develop and the ROI's full path remain identical.
- **Defringe**: still applied after the lens, as GreyCard's develop
  order has it.

## Tests

- `GreyCardEditMapperTests.LensControlsMapChoicesUnitsAndRoundTrip`
  checks Auto has no `chosen`, Manual's database and LCP choices, the
  unit conversions, `auto_scale`, Off, and the round trip.
- `GreyCardLensTests` (Slow) covers the exact match and its applied
  correction, the approximate name not applied until picked, the manual
  override, correction off, a file the snapshot lacks, the D60/60D
  collision, and crop + rotation + straighten + keystone with the lens.
- `GreyCardLensFramingTests` (Study) produces the framing table.
- `RenderEngineControlSupportTests` moves Lens correction to the
  approximate set and checks it changes the JSON.

## Capability flags

`GreyCardEditControls` reports `LensCorrection` as **Approximate** with
the automatic/approximate rule in its reason; the group leaves the
disabled banner. The S18/S32 tables record the change.

## Default engine

No Fujify render code changed. The S14 hashes were reproduced by the
pre-merge runs.