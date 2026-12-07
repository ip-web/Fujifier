# S44 — live engine switch in the editor

The editor header now switches between the Fujify engine and the GreyCard
engine without closing the photo. Before S44 the choice lived only in
Preferences (`EditorRenderEngine`), and its own hint said the engine applied
"the next time a photo is opened or the app restarts".

## Behaviour

- The engine badge shows two segmented buttons, **Fujify** and **GreyCard**;
  the active one is highlighted from `ActiveEngineKind`. The tooltip still
  explains the active engine and any controls it cannot apply.
- Clicking the inactive engine runs `SwitchRenderEngineCommand`:
  1. `RenderEngineFactory.TryParseKind` ignores an unknown parameter, and the
     current kind is a no-op.
  2. `EditorRenderEngine` is written to `settings.json` immediately, so a
     restart keeps the user's choice.
  3. The decode, render, retouch-preview and retouch-settle cancellations are
     issued, and the tracked decode and whole-frame retouch-settle tasks are
     awaited before the old native engine is released (the FFI destroy has no
     global lock).
  4. The scope bitmap, viewport host and open images are cleared, the seam is
     replaced and the old seam is disposed.
  5. `InitializeControlSupport` refreshes the capability table and notifies
     `ActiveEngineKind`, the two active flags, `CanUseMasks`, `CanUseRetouch`,
     `SupportsLcpImport` and the fallback properties, then the selected photo
     is reopened through the new engine.
- A target that is not available (missing GreyCard DLL) still swaps to the
  `FallbackRenderEngine`: the status line names the fallback reason and
  `ActiveEngineKind` stays Fujify, so the highlighted button matches what is
  actually rendering.

## Unchanged

- The default engine stays Fujify. `RenderEngineFactory.ResolveKind` still
  reads `FUJIFY_RENDER_ENGINE` over `EditorRenderEngine`, and nothing writes
  the setting unless the user clicks a button or the Preferences toggle.
- The edit JSON, catalog entries and export settings are not touched; the
  same edit is reopened on the other engine.
- Thumbnails keep the Fujify seam, as on master.
- The six default-engine preview hashes are unchanged.

## Localization

Four status keys are added to all twelve languages:
`EditorEngineSwitching`, `EditorEngineActive`, `EditorEngineUnavailable`
and `EditorEngineSwitchFailed`. The two button labels are product names and
stay literal.

## Tests

`PhotoEditorEngineSwitchTests` (Fast, five cases) uses fake seams and the
`RenderEngineFactoryOverride` hook: persist + swap + capability refresh,
same-kind no-op, unknown parameter, unavailable target fallback, and the
property-change notifications. See `TESTING.md` for the gate record.

## Manual checks (desktop)

1. Open a RAW, switch Fujify → GreyCard: the preview reloads with the GreyCard
   look, the button highlights GreyCard, the mask and retouch rows become
   available with GreyCard controls, and the lens rail offers the GreyCard
   database.
2. Switch back: the Fujify look returns; spots and masks survive in the edit
   JSON, and the GreyCard-only native rows disappear.
3. Switch during a spot drag/zoom render and during the first decode: the app
   must not crash and the final frame must match the new engine.
4. Restart: the last selected engine is used.
5. Without `greycard_ffi.dll` (or on a platform without it), clicking
   GreyCard keeps Fujify highlighted and the status line explains the
   fallback.