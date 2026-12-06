# S36 — User .cube LUTs on the GreyCard finish

The GreyCard engine now applies a user's own 3D `.cube` LUT in the
film-simulation slot. The work is C# only: no Rust, patch, ABI,
fingerprint or snapshot changed, and the default Fujify engine's six
SHA-256 preview hashes are identical.

## The two pipelines, end to end

### Fujify (default engine), custom LUT

1. **Import.** `ImportCustomLutCommand` opens the multi-select picker
   with `*.cube` (`DialogService.ShowOpenCustomLutFilesDialogAsync`).
   `OfficialLutService.ImportCustomLutFile` caps the file at 32 MB,
   parses it, detects the input space from the file name / title, and
   copies it verbatim to `<LocalAppData>/Fujifier/luts/custom/<id>.cube`;
   `custom_luts.json` keeps Id, display name, file name, input space and
   grid size. Drag-and-drop does not accept `.cube` in Fujify either.
2. **Parser.** `OfficialLutService.ParseAnyCube`: `LUT_3D_SIZE` 2–256,
   exactly `size³` rows, `DOMAIN_MIN/MAX` remapped to 0–1, `TITLE`
   read, comments skipped. `LUT_1D_SIZE` alone is rejected as
   `Unsupported LUT_3D_SIZE=0.`. Values are stored red-fastest.
3. **Input space.** Rec.709 sRGB (the default), Standard Cineon Log, or
   F-Log2, auto-detected from the file name / title.
4. **Placement.** In `RawPhotoRenderEngine` Stage B, after white
   balance, exposure, NR, retouch, calibration and the scene tone, and
   before display contrast, curves, colour ops and grain. A custom LUT
   **replaces** the film simulation (one `FilmProfileId` is active).
5. **Math.** Rec.709: `LinearToSrgbChannel` on the linear-sRGB working
   value, tetrahedral sample, output treated as display sRGB, strength
   lerp against the encoded input. Standard Log: `EncodeStandardLog`
   input, display-sRGB output, lerp against neutral sRGB. F-Log2:
   linear sRGB → F-Gamut matrix → `FastEncodeFLog2`, gamma-2.2 → sRGB
   output, hue-preserving path. `LutStrength` 0–100 is the lerp
   fraction in display space.
6. **Persistence.** `RawEditParameters.FilmProfile`, `CustomLutId` and
   `LutStrength` are stored in `editor-catalog.json`; a
   `SavedFilmRecipe` copies the same fields into `settings.json`, and
   preset amounts scale `LutStrength`. A missing file at render leaves
   `lut == null` and Fujify renders neutral.

### GreyCard, custom LUT

1. **Same import and storage.** `OfficialLutService` is untouched: the
   cube is copied into the same app-data `custom` directory, and on
   Android that is the existing `LocalApplicationData/Fujifier/luts`
   path. The picker's non-local file is copied to a local staging file
   first, so no `content://` URI reaches native code.
2. **Conversion (new).** `GreyCardCustomLutAdapter` reads and parses the
   cube with the same `ParseAnyCube`, then writes the table the native
   finish expects (`gc_lut_set`):
   - input is F-Log2-encoded F-Gamut (linear Rec.2020), output is read
     as gamma-2.2 display;
   - for Rec.709 / Standard Log cubes it resamples to a **97-node**
     grid: F-Log2 decode → linear Rec.2020 → linear sRGB → the cube's
     input space → the cube → display sRGB → `pow(srgb_to_linear(y),
     1/2.2)`;
   - an F-Log2 cube of ≤ 65 nodes is passed through unchanged (exact);
     a larger F-Log2 cube is resampled to 97 nodes;
   - the 97-node choice keeps the composition within the existing
     2-code LUT tolerance; at 65 nodes the worst deep-shadow sample
     missed by about 2.6 codes.
3. **Binding.** `GreyCardRenderEngine.SyncEdit` uploads through
   `GreyCardCustomLutBinder` → `GreyCardFujifilmStage.SetLut` →
   `gc_lut_set`. One upload per selection/file stamp/input space; the
   table stays cached for ROI, zoom, viewport and export. The JSON
   `fujifilm.lut_kind/strength` comes from `GreyCardEditMapper`, with
   the custom kind overridden to the native slot and `preserve_hue`
   forced off for Rec.709 / Standard Log cubes (as Fujify does).
4. **Compare.** The neutral frame is still `NeutralOf(edit)`:
   `FilmProfile.Neutral`, no `CustomLutId`, strength 0. The binder is
   neither bound nor cleared on that frame, so the cached table stays
   resident but `parse_fujifilm` is inactive. Compare-off re-uses the
   binding; there is no re-upload.
5. **Export.** `ExportAsync` calls the same `SyncEdit` on the same
   engine before `gc_export`, so full-resolution and batch exports use
   the bound table; no extra LUT parameter is passed to `gc_export`.
6. **Strength.** `LutStrength` 0–100 travels as
   `fujifilm.strength = LutStrength / 100` and blends the LUT output
   against GreyCard's neutral in sRGB-encoded space, the same blend
   point as Fujify. At 0 the native finish is inactive.
7. **Missing / invalid.** The engine does not throw and does not fall
   back to an official LUT: it clones the edit to `Neutral`, renders
   without a LUT, and raises `CustomLutError` with a specific message.
   The editor's constructor subscribes and posts it to `StatusMessage`;
   `RebuildCustomLutOptions` now falls back to `Neutral` on GreyCard
   (the default engine keeps its old fallback).

## Same cube, different engines: the differences

| Aspect | Fujify custom LUT | GreyCard custom LUT | Effect |
|---|---|---|---|
| Input space | Rec.709 sRGB / Standard Log / F-Log2, auto-detected | always F-Log2 F-Gamut | adapter resamples; raw pass-through would look very wrong |
| Output interpretation | display sRGB (Rec.709 / StdLog), gamma-2.2 (F-Log2) | gamma-2.2 display | adapter pre-encodes; otherwise a curve shift |
| Grid | 2–256, tetrahedral | 2–256 native, adapter hands 97 (or FLog2 ≤65 exact) | resampling error kept under 2 codes |
| Filters | applied before F-Log2 | same (mandatory F-Gamut path) | parity |
| Strength blend | display sRGB, against encoded input / neutral | sRGB-encoded, against neutral | same point |
| Hue preservation | off for Rec.709 / StdLog custom | adapter forces `preserve_hue=false` there | same |
| Film slot | replaces film simulation | replaces film simulation | same; never combined |
| Stage position | after scene tone, before display contrast/curves; masks after LUT | finish after scene tone, before curves; masks/dehaze before LUT | pre-existing S21/S33/S35 difference |
| Neutral frame | no LUT, linear→sRGB | no LUT, GreyCard's own neutral develop/profile | compare frames both mean "no film look", small engine residuals |
| Native kind | n/a | custom shares PROVIA's kind 2 (native activates 2..11) | see limitation below |

The identity-LUT check is made against the **LUT stage's** sRGB oracle,
not GreyCard's Neutral preview: an active Fujifilm finish replaces
GreyCard's camera profile curve, so "identity LUT vs Neutral" would
measure that display transform, not the LUT. Through
`gc_fujifilm_apply`, the 97-node Rec.709 identity cube agrees with the
Fujify Stage-B oracle to **0 codes** on the test grid.

## Supported cube features

- 3D `LUT_3D_SIZE` 2–256; `DOMAIN_MIN/MAX` (and non-unit domains)
  normalized like Fujify; `TITLE`; `#` comments; CRLF/LF.
- Rejected with a message: 1D/2D-only files (`LUT_1D_SIZE`),
  non-finite values, wrong row count, size outside 2–256, files over
  32 MB.
- Input spaces detected as Fujify detects them; Rec.709 and Standard
  Log are resampled, F-Log2 ≤65 passed through.

## Error messages (shown in the editor StatusMessage)

| Case | Message |
|---|---|
| selection cleared / no id | `No custom LUT is selected. Choose a .cube LUT or a film simulation.` |
| index entry gone | `Custom LUT '<id>' was not found. It may have been deleted; choose another LUT or a film simulation.` |
| file gone | `Custom LUT file '<file>' was not found.` |
| oversized file | `Custom LUT file '<file>' exceeds the 32 MB limit.` (import and load) |
| invalid cube | `Custom LUT '<name>' is invalid: <parser message>` |
| native rejection | `Custom LUT not applied: GreyCard rejected the custom LUT: <native text>` |

All are prefixed `Custom LUT not applied: ` when raised through the event
except the import-time dialog, which keeps `Custom LUT Import Failed`.

## Native limitation and the smallest fix

`parse_fujifilm` activates only `lut_kind` 2..11
(`native/greycard_ffi/src/preview.rs`, `active = strength > 0 &&
(2..=11).contains(&kind)`), and `CustomLut` is 12. Without an ABI change
the C# side binds the custom cube under PROVIA's kind 2, invalidates the
official PROVIA upload whenever custom takes the slot, and clears the
slot when the selection leaves custom. The two profiles are mutually
exclusive, so the shared slot is safe, but it couples the caches. The
smallest future ABI change is widening that range to `2..=12`; then the
custom cube can keep kind 12 and PROVIA's cache no longer needs
invalidation.

## Tests

`GreyCardCustomLutTests` (Fast, no native): parser grid sizes 2/3/5/17/65,
1D rejection, size 1/257 rejection, short grid, non-finite values, domain
normalization, title; F-Log2 encode/decode round trip; 97-node identity
composition within two codes; channel-swap movement; missing and invalid
indexed files; 32 MB import cap; binder upload-once / rebind-on-change /
clear, failed-upload retry policy and neutral compare policy; and preset
selection/strength carry.

`GreyCardCustomLutNativeTests` (Native; skipped without the DLL or
`test_files/`): a 97-node Rec.709 identity cube through
`gc_fujifilm_apply` agrees with the Fujify Stage-B sRGB oracle to 0
codes; a channel-swap cube changes the 512-px render (mean 25.3 codes,
ΔE00 mean 37.6); a missing LUT raises the message and renders the Neutral
frame; ROI at half size matches the full crop exactly (ΔE00 0.000);
compare equals the Neutral frame (ΔE00 0.000) and differs from the graded
frame, and the LUT is bound again after compare.

## Visual comparison

1. Install/import one `.cube` in the editor (both engines use the same
   picker), select it in the film list, and set the LUT strength.
2. With the default engine, capture the preview; switch the selected
   render engine to GreyCard and compare at the same zoom. The look
   direction and strength should match; residual differences are the
   engine's documented develop/tone/mask-order differences (S21/S33/S35),
   largest in masks and deep shadows.
3. Toggle Compare: both engines show the camera white balance/exposure
   with no film look and no custom LUT.
4. Zoom into a region: GreyCard applies the same bound table to the ROI;
   its crop should match the full render.
5. Export the same edit: the custom LUT is applied to the exported file.

## Android notes (not built or verified here)

The custom LUT uses the same app-data mechanism as official LUTs:
`Environment.SpecialFolder.LocalApplicationData/Fujifier/luts/custom`
plus `custom_luts.json`. Import copies the picked file into that
directory before any native call, so no `content://` path is handed to
`greycard_ffi`. The conversion allocates a ~20 MB text table and a
~11 MB float table once per selection; that peak was measured on Windows
only. The Android GreyCard head was not built for this change; the
picker flow, SAF persistence and native load of the generated table
remain unverified on device.