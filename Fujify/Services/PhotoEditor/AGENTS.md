# AGENTS.md — Fujify/Services/PhotoEditor/ (render, color, export)

Extends root + Fujify/AGENTS.md. High-risk subsystem: color science, orientation, large-image memory. Changes must keep CPU, GPU, and Android GLSL previews visually identical.

## Engines & decode
- Decode: `DngLabNative.DecodeLinearRgbAsync` → `DecodedLinearRaw` = unclipped float32 **linear sRGB D65**, already oriented + cropped (orientation applied in Rust). SkiaSharp is only for encode/reference previews.
- CPU: `RawPhotoRenderEngine.cs` — `Render`, `RenderRegion` (ROI + halo), `RenderToDisplaySrgbFloat`, `ExportImageAsync`, `PrepareGpuBaseSnapshot`, `DownsampleLinearRaw`.
- GPU: `GpuPhotoRenderPipeline.cs` (Skia SKSL `SKRuntimeEffect`) and `RenderGpuNative.cs` → Rust `render_gpu_ffi`. `NativeGpuUniforms` must mirror `native/render_gpu_ffi/src/types.rs` byte-for-byte.

## Stage order (do not reorder)
WB/exposure/ACROS → hot-pixel → 2-stage NR → scene-linear retouch/lens blur → defringe → guided-filter Texture/Clarity/Structure → calibration + scene tone (highlights/shadows) → F-Gamut → F-Log2 → official 3D LUT (tetrahedral) → display Blacks/Whites/Contrast → tone curves → dehaze → local masks → HSL/Point Color/grading → vignette/sharp → optical FX (bleach/fade/diffusion/halation) → grain. Scene tone precedes F-Log2; display tone follows the LUT. Texture/Clarity/Structure are scene-linear bands of log luminance (GreyCard `local_contrast.rs` port); per-mask Texture/Clarity remain display-referred.

## CPU/GPU selection & fallback
- `PhotoEditorViewModel.CanUseGpuInteractivePreview` / `CanUseGpuFastPath` gate the GPU path (fast path excludes dehaze, defringe, Texture/Clarity/Structure, calibration, grayscale, enabled masks, >4 point colors, overlays).
- If `render_gpu_ffi` is missing/ABI-mismatched, `NativeGpuSession.Create` returns false → fall back to Skia GPU or CPU draft + debounced full settle. Never hard-require the GPU lib.

## Color math
- `FLog2ColorPipeline.cs` (F-Log2 Data Sheet v1.1; BT.709→BT.2020 F-Gamut; tetrahedral LUT sampling), `OkLabColorMath.cs` (HSL/Point Color/grading), `WhiteBalanceMath.cs` (Bradford CAT, McCamy CCT). Keep constants exact; CPU/GPU/GLSL transfer functions must match.

## LUTs
- `OfficialLutService.cs`: official Fujifilm `.cube` LUTs are NOT bundled (licensing). User-installed to `{LocalAppData}/Fujifier/luts` (or `~/.local/share/fujifier/luts`), verified by SHA-256 (`OfficialSpecs.Sha256Hex`). Custom LUTs in `luts/custom` + `custom_luts.json` (32 MB limit). Do not commit `.cube` files.

## Export
- `ExportImageAsync(..., PhotoExportSettings, ...)`: full-res decode → lens correction + `ImageGeometryTransform` → render → optional linear-light `ExportResampler` Lanczos long-edge resize → optional `OutputSharpener` RL deconvolution → `ExportColorProfiles` matrix/TRC conversion + ICC → `ImageExportEncoders` (16-bit TIFF with ICC tag 34675, JPEG/PNG with injected ICC, HEIC sRGB only) / DNG via dnglab; `UltraHdrJpegEncoder` (ISO 21496-1 gain map + hdrgm XMP + MPF, full-size sRGB JPEG only).
- Output spaces: sRGB, Display P3, Adobe RGB, Rec.2020, ProPhoto (D50). Profiles are v2 matrix/TRC, cache-built in `ExportColorProfiles.GetIcc`; gamma spaces use a count=1 `curv` (Skia rejects 16-bit gamma tables with rounded plateaus). 8-bit export is TPDF-dithered (JPEG only at q≥95); 16-bit TIFF is rounded.
- Working space stays linear sRGB D65 inside the engine; conversion to the output space happens at the very end. EXIF orientation normalized to 1 on export; ExifTool metadata copy is a legacy fallback and must preserve the ICC APP2 chunk.

## Scopes
- `ScopeRenderer.cs` renders waveform, RGB parade and vectorscope (Cb/Cr) from the last preview BGRA on demand; `PhotoEditorViewModel.ScopeMode`/`ScopeBitmap` swap the histogram polygons for a `WriteableBitmap` in the desktop hist card. Histogram keeps its polygon path.

## Geometry / masks / retouch
- `ImageGeometryTransform.cs`, `PerspectiveSolver.cs` (homography/upright), `ImageMask.cs` (normalized pre-crop coords), `LocalMaskEnhancements.cs` (subject/sky, guided filter), `RetouchAndLensBlurEngine.cs` (spots/dust/red-eye/bokeh).

## Non-destructive edits & memory
- `RawEditParameters.cs` = JSON POCO (`Clone`, `CloneLightweightForGpu`). Edits persist in `PhotoCatalogService` `editor-catalog.json` (debounced, portable paths) — NOT sidecars. `FujifilmRecipeParser`/`LightroomPresetImporter` import recipes/presets.
- Use `ArrayPool<float>` rent/return, `Parallel.For` rows with per-row `ct` check, and the locked draft/display/full stage caches (film-sim swaps skip WB/NR/tone). Avoid full-image copies.

## Validate
- Run `Fujify.Tests` (`PhotoEditorTests`). Color/geometry changes need visual comparison on a real RAW; headless tests do not verify pixels.