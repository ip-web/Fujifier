# S38 — GreyCard capture sharpening on the FFI rail

GreyCard's capture sharpening (the Richardson–Lucy deconvolution in
`greycard-core::develop::sharpen`) now runs in the FFI develop, so the
preview, the zoom ROI, the compare frame and the export all carry the
sharpening the engine is designed to have. Before this step the FFI
parsed `edit.sharpen` but never applied it: `greycard-render::export`
calls `sharpen::sharpen` for its own export setting, and the FFI rail
bypassed that call.

The default Fujify engine is untouched; its six
`DefaultEngineByteIdentity` hashes are unchanged.

## Where the stage runs

The engine's own order (`greycard-engine/src/stages.rs`, and
`docs/architecture.md`) puts the capture sharpen after the Detail
section's local contrast and the dehaze, and before the Finish; the
profiled denoise runs much earlier, right after the demosaic. The FFI
approximates that order inside `preview::apply_detail_stages_for_frame`:

1. profiled noise reduction (the edit's `noise` section);
2. local contrast (Texture / Clarity / Structure);
3. dehaze;
4. defringe;
5. the masks' develop-side deltas (M2);
6. **capture sharpen (`edit.sharpen`)** — the last stage before the
   finish.

The stage is in the develop, not the finish, so `gc_preview` (fit and
ROI), `gc_export` (path and pixel formats), `gc_debug_linear`,
`gc_debug_develop_crop` and the CPU picture the GPU viewport uploads
all share one deconvolution. `gc_debug_finish` takes a caller-owned
linear picture and therefore does not sharpen it, and
`gc_debug_export_linear` starts from caller pixels, so neither invents
a capture stage.

A reduced open (a binned picture) skips the stage, as the engine's
`Skip::Reduced` does: the radius is in sensor pixels and the binned
picture has no meaning for it. The GPU viewport does not develop — it
draws the CPU-developed picture — so it inherits the stage with no
shader change; `GC_VIEWPORT_FROZEN_CAPTURE_SHARPEN` is the existing
drag-freeze bit the host already uses for develop-stage changes.

## Parameters and ranges

| JSON field (`sharpen`) | Edit field (C#) | UI | Range | Default |
|---|---|---|---|---|
| `enabled` | `GreyCardCaptureSharpenEnabled` | toggle | on/off | true |
| `auto_radius` | `GreyCardCaptureSharpenAutoRadius` | toggle | on/off | true |
| `radius` | `GreyCardCaptureSharpenRadius` | slider (advanced) | 0.4–2 px | 0.75 |
| `iterations` | `GreyCardCaptureSharpenIterations` | slider (advanced) | 1–20 | 10 |
| `auto_threshold` | `GreyCardCaptureSharpenAutoThreshold` | toggle | on/off | true |
| `threshold` | `GreyCardCaptureSharpenThreshold` | slider (advanced) | 0–100 % | 0 |

The defaults are the engine's `Sharpen::default()`, so a new edit
sharpens as GreyCard's own new edit does. The radius and iterations
sliders and the threshold slider appear only when their auto switch is
off ("advanced" reveal). A JSON state that leaves `sharpen` out is read
by serde as `Sharpen::left_out()` (enabled, 20 iterations), the
engine's rule for older states.

## Cache keys and caches

| Cache | What it holds | Key |
|---|---|---|
| `GcImage::developed` | the full open's demosaic + matrix + orientation | none; made once at AsShot (diagnostics only) |
| `GcImage::detail_cache` | the developed picture after the detail stages **including the capture sharpen** | `detail_cache_key`: white balance, noise, detail, `sharpen`, lens, mono filter |
| `GcImage::prepared` | the prepared mosaic for crop develops | none (one entry, S30 budget) |
| `GcEngine::mask_cache` | painted brush rasters | mask-set hash + frame aspect |

The S22 detail-cache key now carries every `sharpen` parameter, so
moving the switch, radius, iterations or threshold evicts the result
and reruns the stage. The developed cache is untouched: it is before
the white shift and the detail stages.

## ROI correctness and padding

A deconvolution has a spatial support, so a crop develop must carry a
margin. `crop::crop_margin` now adds the sharpen's radius perimeter plus
the kernel's border (`radius.ceil() + 6`) on top of the demosaic,
denoise, defringe and local-contrast reaches, and `crop::develop_crop`
runs the capture sharpen on the padded crop and returns the interior.

The ROI render itself does not take the mosaic-crop path when the
capture sharpen is on (`crop_path_wanted` returns false): the engine's
automatic threshold and blend are measured over the whole picture, and a
crop cannot reproduce a whole-frame threshold. The full develop (kept
by the S22 cache while it is inside the budget) then serves the ROI, so
the 100 % view is exactly the corresponding crop of the full render,
and the export is exactly what the 100 % view shows.

Rust test `preview::tests::capture_sharpen_roi_equals_the_crop_of_the_full_develop`
holds the padded crop of the stage to the full develop's interior
(worst < 1e-2), beside the existing mask crop test.

## Performance policy and measurements

The stage is expensive at full resolution; measured in the Rust test
profile (`opt-level = 1`), best of one, 10 iterations, auto radius
(DEFAULT_RADIUS 0.75 because the FFI has no mosaic measurement), fixed
threshold 0:

| Picture | Pixels | Capture sharpen, 10 iterations |
|---|---:|---:|
| Full 24 MP | 6000 × 4000 | 747 ms |
| Preview | 1600 × 1067 | 72 ms |

Run: `cargo test capture_sharpen_timing -- --ignored --nocapture` in
`native/greycard_ffi`.

Policy (the least risky):

- **Full opens** (desktop preview, ROI, export) sharpen at the edit's
  strength, at sensor resolution, once per develop. The S22 detail
  cache keeps the result (274 MB at 24 MP, inside the 512 MiB default),
  so a drag reuses it instead of paying the 747 ms per tick. At 45 MP
  the entry is over the budget; the drag pays the stage again, the
  same trade the cache already documents for the other detail stages.
- **Fit-to-screen** is the full develop resized by the existing Lanczos
  path (`encode_finished`), never a separately sharpened small develop:
  the same pixels as the export, so zooming from fit to 100 % does not
  jump.
- **Reduced opens** (mobile live preview and any open over the
  interactive budget) skip the stage, as the engine does; the phone's
  export opens full resolution and sharpens there.
- **Export** applies the capture sharpen at full resolution before the
  output sharpen and the resize, so a downscaled export equals the
  100 % view plus the export's own output sharpening.

## Parameters that changed with the C# mapper

`GreyCardEditMapper` writes a `sharpen` object beside `output_sharpen`
from the six new additive `RawEditParameters` fields. The old Fujify
fields and the old `output_sharpen` JSON are unchanged. `NeutralOf`
(compare's before frame) sets `GreyCardCaptureSharpenEnabled = false`,
so the before frame stays unsharpened like the old engine's. The
`RenderEngineControls` Sharpen group lists the fields for the
neutral-clone/clear path and the modified test, and the selective copy
copies them with the other Detail fields.

The UI adds a "Capture sharpening" group to the GreyCard Detail
section: enabled and the two auto switches, with radius, iterations and
threshold revealed only when the matching auto switch is off.
Localization keys added to every locale: `EditorGcCaptureSharpen`,
`EditorGcCaptureEnabled`, `EditorGcAutoRadius`, `EditorGcAutoThreshold`,
`EditorGcIterations` (English in the non-English files until
translated).

## ABI, fingerprint and snapshots

The C ABI surface is unchanged: no export, struct or field changed, so
`GC_ABI_VERSION` stays 8. The change is JSON interpretation and develop
behavior. The source fingerprint changed because `native/greycard_ffi/src`
changed; `native/greycard_ffi/FINGERPRINT.txt` was updated to
`5fafc21e57c152c4ae576a712084bbef8a93e2b942e75dc4997ea700de3f1ac3`
and the DLL rebuilt.

No GreyCard golden pixel snapshot exists that needed updating. The six
default-engine `DefaultEngineByteIdentity` hashes are the S14 values and
are unchanged.

## Android

The arm64-v8a and x86_64 `.so` files must be rebuilt with
`scripts/build-greycard-ffi-android.ps1` before testing on a phone; the
committed Android libraries are stale relative to this source. Not built
here.

## Visual checklist

1. GreyCard engine: Detail → Capture sharpening shows the enabled
   toggle and the two auto switches; radius, iterations and threshold
   are hidden while both autos are on.
2. Turning an auto switch off reveals its slider; the default values
   are radius 0.75 px and 10 iterations.
3. Capture off renders exactly as before S38 (no deconvolution); capture
   on visibly steepens edges at 100 %.
4. Zoom from fit to 100 % does not jump: the fit view is the full
   develop downscaled.
5. A downscaled export matches the 100 % view plus the export's own
   output sharpening.
6. Compare's before frame has no capture sharpening.
7. Every new string follows the active language.