# S37 — GreyCard's own Detail controls

The GreyCard engine now shows its own output sharpening, profiled noise
reduction and grain in the editor's Detail section. This step is C# only:
no Rust, patch, ABI, fingerprint or snapshot changed, and the default
Fujify engine's six SHA-256 preview hashes are identical. Capture
sharpening is not part of this step (the FFI path does not wire it) and
has no UI.

## The native controls

| UI label | Edit field | UI range | GreyCard JSON | Default |
|---|---|---|---|---|
| Output sharpening · Amount | `GreyCardSharpenAmount` | 0–200 % | `output_sharpen.amount` = value / 100 (0–2) | 0 (off) |
| Output sharpening · Radius | `GreyCardSharpenRadius` | 0.5–3 px | `output_sharpen.radius` | 1.0 |
| Output sharpening · Threshold | `GreyCardSharpenThreshold` | 0–10 % | `output_sharpen.threshold` = value / 100 | 0 (no threshold) |
| Noise reduction · Enabled | `GreyCardNoiseEnabled` | on/off | `noise.enabled`, `noise.profiled` | off |
| Noise reduction · Strength | `GreyCardNoiseStrength` | 0.5–3 | `noise.strength` | 1.5 (0.1 sentinel while off) |
| Grain · Amount | `GreyCardGrainAmount` | 0–2 | `grain.amount` | 0 (off, no grain object) |
| Grain · Size | `GreyCardGrainSize` | 0.5–2 | `grain.size` (thousandths of frame width) | 0.5 |
| Grain · Roughness | `GreyCardGrainRoughness` | 0–1 | `grain.roughness` | 0.5 |
| Grain · Kind | `GreyCardGrainKind` | Cubic / Tabular | `grain.kind` = `"cubic"` / `"tabular"` | Cubic |

- Output sharpening amount is a percentage (0–200 %); the JSON carries
  0–2 as the native op expects. A threshold ≤ 0 is written as 0, the
  native "no threshold" value.
- The profiled denoiser's strength is 0.5–3 in the UI; while the switch
  is off the mapper keeps writing the 0.1 strength sentinel earlier
  edits were written with, so untouched JSON is byte-identical. The
  learned Off/Fast/Balanced/Best tiers need an AI component that is not
  vendored: they are not exposed and never sent.
- Grain amount 0 means off and omits the `grain` block, as before.
  Cubic or tabular crystals are both sent; the earlier mapper hard-coded
  `"cubic"`.
- `EditControlCatalog` lists every new field under the Sharpen,
  NoiseReduction and Grain groups, so the catalog coverage test still
  holds. The groups stay `Approximate` on GreyCard because the Fujify
  sliders no longer map; the native rows are driven by the
  `RenderEngineControls.UsesNativeDetailControls` capability, which the
  GreyCard controls report and the default engine does not.

## How existing Fujify values are treated

The decision: GreyCard reads **only** its own new fields. The old Fujify
detail fields stay in `RawEditParameters`, in the saved edit JSON and in
presets, but the GreyCard mapper no longer sends them. Nothing is
silently rewritten or migrated:

- Existing edits and presets keep every Fujify value and render exactly
  as before on the default engine.
- On GreyCard those values are inert: the old approximate mappings
  (Sharpness/250, NR amount → strength, grain sliders → cubic) are gone.
- Switching back to Fujify restores the values unchanged.
- The new fields default to the values that reproduce the untouched
  GreyCard JSON exactly: sharpen off (amount 0, radius 1, threshold 0),
  noise off (strength 0.1 sentinel), no grain object, cubic kind.

A one-time, dismissible migration notice appears in the editor when
GreyCard is the engine and the current edit carries non-default values
for retired or Fujify-only controls. It lists the field names, rewrites
nothing, and the dismissal is the app setting
`EditorGreyCardMigrationNoticeDismissed`.

## Retired on GreyCard

Hidden or disabled with a one-line reason; stored values are retained
and are not rendered (the engine render copy clears unsupported groups
with `EditControlCatalog.ClearUnsupported`):

- Optical effects: highlight diffusion, halation, bleach bypass, fade.
- Camera calibration.
- Dynamic range.
- White-balance R/B fine shift.
- Point color.
- Red-eye and pet-eye.
- The remove-hot-pixels toggle: repair is always on natively.
- Retouch / spot removal rows (retouch itself is a later step).
- Fujify-only detail rows: sharpen detail, NR detail/contrast, colour
  NR, and the Fujify sharpening, noise and grain sliders (hidden when
  the native Detail rows show).

The capability strings now say "not available with the GreyCard engine"
instead of "Fujify-only" or "not implemented on GreyCard".

## DNG export

With GreyCard as the engine, `GreyCardRenderEngine.ExportAsync` serves
`PhotoExportFormat.Dng` itself through `DngRawExport`: the raw-preserving
container conversion `DngLabNative.ConvertFileAsync(raw, temp,
embedRaw: false, losslessCompression: true)`, then move + the ExifTool
author tag, exactly the old engine's DNG options. No develop runs and no
old-engine render is invoked. `PhotoExportFormat.Dng` is now in the
GreyCard capability's export formats, so `FallbackRenderEngine` routes
DNG to the primary; the Fujify fallback is used only when the GreyCard
engine itself is unavailable. The old engine's own DNG rail is untouched.

## Tests

| Class | Category | Covers |
|---|---|---|
| `GreyCardEditMapperTests` | Fast | New-field defaults/JSON shape, boundaries, old fields inert, round trip |
| `RenderEngineControlSupportTests` | Fast | Native-detail capability, catalog coverage, migration notice in the VM |
| `GreyCardMigrationNoticeTests` | Fast | Inert field list (retired + old-only), neutral edit is empty |
| `RenderEngineSeamTests` | Fast | GreyCard engine and lens rail reached through the Fallback wrapper |
| `GreyCardDngRouteTests` | Fast | DNG goes to the primary, not the fallback; converter gets embedRaw false / lossless true |
| `GreyCardDngNativeTests` | Native | A repo RAW converts to a valid DNG header, size > 0 (skips without DLL/dnglab/RAW) |

## Visual checklist

1. Default engine: the Detail section shows exactly the old rows and
   ranges; nothing new appears.
2. GreyCard engine: the Detail section shows Output sharpening (Amount
   0–200 %, Radius 0.5–3 px, Threshold 0–10 %), Noise reduction
   (Enabled + Strength 0.5–3) and Grain (Amount 0–2, Size 0.5–2,
   Roughness 0–1, Cubic/Tabular). No learned NR tiers.
3. GreyCard engine: the Fujify sharpening/NR/grain, sharpen detail, NR
   detail/contrast and colour NR rows are gone.
4. Retired rows are disabled or hidden with an "not available with the
   GreyCard engine" reason; their values survive a switch to Fujify and
   back.
5. An edit with old values shows the migration notice once; the field
   list matches the stored values; Dismiss hides it and it stays hidden
   after a restart.
6. DNG export under GreyCard writes a `.dng`, shows no old-rail note and
   does not bake the edit (the file is a raw container conversion).
7. Every visible new string follows the active language (12 locales).