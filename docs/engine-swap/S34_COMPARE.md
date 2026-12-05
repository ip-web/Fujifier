# S34 — Before/after compare on GreyCard

The editor's Compare toggle previously refused GreyCard because the
capability said `SupportsCompare=false`, and the view model cleared
`ForceNeutralCompare` for that engine. GreyCard now serves the before
frame through the existing `gc_preview` route; no Rust, patch, ABI,
fingerprint or snapshot changed.

## What "before" means

Both engines show the same reference: the camera's white balance and the
exposure, with the film look and everything after it removed.

- **Fujify** (`RawPhotoRenderEngine`, `forceNeutralCompare`): keeps the
  as-shot/preset Temperature–Tint and the base lift + `ExposureEv`; skips
  the WB R/B fine shift, ACROS filter, film LUT, calibration, scene tone,
  DR, NR, hot-pixel repair, retouch/lens blur, local contrast, defringe,
  and then returns right after linear→sRGB. Curves, dehaze, colour,
  vignette, sharpening, grain and optical effects never run. Lens
  correction is off; crop/rotate/straighten stay.
- **GreyCard** (`GreyCardRenderEngine.NeutralOf`): clamps to
  `FilmProfile.Neutral`, LUT strength 0, no custom LUT, and resets the
  film, tone, detail, NR, curve, colour, vignette, grain, optical,
  calibration, lens-correction and mono fields on a clone. White balance,
  Temperature/Tint, `ExposureEv`, the base lift and geometry are kept.
  The cloned edit is sent as the normal edit-set JSON; the neutral frame
  is therefore one `gc_preview` call, never a second decode.

Known residual: GreyCard's own develop applies its lensfun profile and
its fixed develop stages at open time, and its neutral develop is not
Fujify's linear pipeline; small pixel differences remain, as with every
GreyCard preview.

## How compare is rendered

- `GreyCardRenderEngine.Capabilities.SupportsCompare` is true whenever
  the native engine exists. `FallbackRenderEngine` passes that through,
  and keeps the Fujify capabilities when GreyCard is unavailable, so the
  old-engine compare is unchanged.
- Compare-on on GreyCard schedules one normal preview or region render
  (`PhotoEditorViewModel.HandleCompareToggleAsync`) with
  `ForceNeutralCompare=true`, using `_activeSeamDisplayImage` /
  `_activeSeamFullImage`. It therefore shares the normal generation,
  cancellation and ROI path — one region render for a zoomed view, no
  refresh loop.
- The prewarm renders the same neutral frame from the seam image. The
  existing bitmap/JPEG caches still serve later toggles; compare-off
  restores the graded snapshot or asks for a graded render.
- Selecting another photo clears compare before the new photo loads.

Tests: `PhotoEditorCompareTests` (Fast, GreyCard-shaped fake seam) and
`GreyCardCompareNativeTests` (Native; neutral equals a fresh default open
and differs from an edited render). The six `DefaultEngineByteIdentity`
hashes are unchanged.