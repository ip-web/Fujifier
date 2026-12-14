# S54 — Mask tool fix, heal brush range, right-drag resize

## Reported symptom and reproduction

The Mask tool was reported broken on the current master: no overlay, no
effect from the mask sliders, and no way to add or remove masks. A new
VM-level regression test, `PhotoEditorMaskVmTests`, drives the real Mask
commands through `PhotoEditorViewModel` on the **real** GreyCard seam and
`test_files/Nikon-Z6.NEF` (native, not a fake). It adds a brush, linear,
radial, luma and colour mask, selects one, changes exposure, feather and
amount, toggles the overlay, and removes a mask. It asserts the `Masks`
collection and selection, that every engine request carries the mask
overlay token, that the edit handed to the native engine carries the mask
and its adjustment, that the returned frame hash changes with the
adjustment and with the overlay, and that the live drag-proxy render
reaches the engine.

On master before the fix every assertion passed except the last one: the
live mask/brush proxy render. The panel and strip symptoms came from the
editor UI redesign train and were fixed there by `483e4c6` ("the tool
cards' computed visibility only notified from another tool's switched-off
branch, so Mask/Heal opened nothing on the first click") and `601da3b`
("`ActivateEditorToolCommand` snapshotted `CanExecute = HasSelectedPhoto`
at construction, so Avalonia kept all five strip buttons disabled"). Both
fixes are in master and covered by `PhotoEditorRetouchVmTests`
(`ActivatingMaskFromEdit_ShowsTheMaskCardOnTheFirstClick`,
`ToolStripCommand_IsNotGatedBeforeAPhotoLoads`); the Done button
(`ToggleMaskModeCommand`) closes the mode and the overlay.

## Root cause and offending commit

`PhotoEditorViewModel.RunMaskDragPreviewLoop` (the coalesced live mask
proxy) handed a `MemoryOpenImage` of the downsampled linear raw to the
render seam. `GreyCardRenderEngine.RenderPreviewAsync` only accepts the
`GreyCardOpenImage` it opened and throws `ArgumentException("Expected a
GreyCard image.")` otherwise; the loop's bare `catch` swallowed it, so
every brush stroke, gradient drag and mask-slider drag produced no live
frame.

Bisect with temporary worktrees at `ae8edac^`, `ae8edac`, `c36718a^`,
`c36718a`, `be65a05^` and `be65a05` (same test, local ABI-9
`greycard_ffi.dll`, Nikon-Z6.NEF): mask commands, overlay tokens, edits
and pixel changes pass at every commit; only the proxy assertion fails,
with the native `Expected a GreyCard image` error. In production the
proxy worked while the default engine was Fujify (the old engine accepted
its own `FujifyOpenImage`). **`ae8edac` (merge, stage 2-4 "default engine
and GPU removal") made GreyCard the default** — the factory default flips
from `RenderEngineKind.Fujify` to `GreyCard` in that commit — and
**`be65a05` (old engine deleted) made it unconditional** by deleting the
engine that accepted memory pixels.

## Fix

- `PhotoEditorViewModel.Masking.cs`: the drag proxy keeps the seam image
  (`_activeSeamDisplayImage`) and asks for a proxy-sized
  `TargetWidth`/`TargetHeight` from the downsampled raw, instead of
  passing pixels the GreyCard engine rejects.
- `GreyCardRenderEngine.cs`: one `_nativeGate` serializes edit upload,
  mask set, preview, retouch-region and export native passes (the LUT set
  is not thread-safe; the now-live proxy runs beside the settle render),
  and `Dispose` takes the same gate so a final in-flight frame cannot run
  against a destroyed handle.

`PhotoEditorMaskVmTests` also covers the Heal path (add a spot, see it in
the next edit, preview hash change, undo) because both tools share the
canvas overlay. The class is `[Trait("Category","Native")]`, so it runs
in the default SMOKE set (`-Category Fast,Native`).

Why the 1,244 existing tests missed it: the mask suites were model/JSON
and native-ABI level (`GreyCardMaskTests`, `GreyCardMaskConverterTests`,
`GreyCardMaskRenderTests`) and the VM suites used fake seams whose
`RenderPreviewAsync` does not type-check the image, so a mask could reach
the fake while the real engine rejected the proxy. Nothing drove the mask
commands through the VM against the real engine.

## Heal brush size range

`SpotSize` is now the heal brush **radius in image pixels**:

- range 2..500 px radius, i.e. a brush up to **1000 px wide**;
- default 35 px radius (was ~133 px at full resolution on the test Z6);
- the UI slider is a 0..100 position with a quadratic mapping
  (`BrushSizeMapping`, `px = 2 + 498·t²`), so a quarter of the travel
  covers 2..33 px and small dust radii are easy to hit. The value label
  shows the brush width in `px` (the radius doubled).

The stored spot data is unchanged: `StartSpotAtNormalized` still writes
`SpotAdjustment.Size` as a fraction of the plane's long edge
(`SpotRadiusNorm` = px / max(source width, source height)), which is what
`SpotCoordinateMapper` / `GreyCardRetouch` read; saved spots stay valid.
`PhotoEditorRetouchVmTests` asserts the placement fraction and the
mapping.

## Right-drag brush resize

Pressing the **right mouse button** on the canvas with Heal active (or
Mask with the Brush tool) starts a resize gesture and captures the
pointer; moving horizontally grows (right) or shrinks (left) the brush
live. The travel is divided by the viewport zoom and scaled by
`BrushSizeDrag.SensitivityPerImagePixel = 0.5` slider units per image
pixel, so ~200 screen px crosses the whole slider at 1:1. Heal drives
`SpotSizeSlider` (2..500 px radius), Mask drives `BrushSize` (4..100,
unchanged); both clamp to their range. The cursor ring stays centred on
the press point, drawn from the same radius the slider now carries, and
the slider, the number label and the ring update live; the ring survives
the pointer leaving the viewport mid-drag (the captured pointer often
travels past the edge while growing a large brush). Release (or losing
capture) ends the gesture. Only `PointerType.Mouse` starts it, so pen and
touch keep their behavior.

Existing right-click behavior: the viewport canvas had none — right
presses were ignored by `Viewport_PointerPressed` (context menus are
attached to the filmstrip tiles, not the canvas) — so a right-click with
no brush active still does nothing, and no pan or context menu opens
during the gesture.

## Verification (2026-12-14)

- `Fujify` Debug win-x64: 0 warnings, 0 errors; tests Release build 0
  warnings.
- Touched/native classes: 207 passed, 0 skipped (`PhotoEditorTests`,
  `PhotoEditorMaskVmTests`, `PhotoEditorRetouchVmTests`,
  `BrushSizeMathTests`, `SpotViewContractTests`, `GreyCardMask*`,
  `MultilingualLocalizationTests`, `GreyCardByteIdentityTests` — six
  hashes unchanged).
- SMOKE set (`run-tests-batched.ps1 -Category Fast,Native`): 115 class
  runs, all exit 0; `PhotoEditorMaskVmTests` ran natively (15.0 s).
- Visual checks still owed: Nikon-Z6.NEF first — add/remove brush,
  linear, radial, luma and colour masks; overlay visible; every mask
  setting changes the preview; heal spots with small and large brushes;
  right-drag at fit, 100% and zoomed; right-click elsewhere unchanged.
