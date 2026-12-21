# Library viewer, mobile settings and camera notes

Short notes on the screens changed by the `feature/library-viewer-mobile-settings`
batch. Version/build details stay in `Fujify/Fujify.csproj` and `AppInfo`.

## Library entry point and viewer

- The camera's gallery button no longer opens a camera-owned gallery. It opens the
  Library scoped to the camera capture folder (`LibraryViewModel.OpenScoped` with
  `LibraryScope.CameraFolder`), including camera media (JPEG/DNG/MP4/MOV/M4V),
  newest first. Back returns to the live camera, not the Library root.
- The camera folder comes from `DialogService.PlatformStagingDirectoryResolver`
  (Android: app-private external Documents; iOS: temp staging; desktop: temp
  staging). A missing folder shows the empty state; an unreadable folder or a
  failing resolver shows the permission-denied state.
- The full-screen viewer (`PhotoViewerView` + `PhotoViewerViewModel`) is shared by
  the Library and the camera path: swipe/keyboard paging, pinch/pan/double-tap zoom
  through `ViewportPinchSession`/`ViewportFrameMath`, info sheet, delete with
  confirmation, share, open in editor.
- The Library grid decodes thumbnails lazily for realized tiles only, through
  `GenerateThumbnailEmbeddedOnly` (never a full RAW decode), with an LRU byte
  budget (`ThumbnailCache`, 64 MB default).

## Mobile settings

- Settings on mobile is now a section list that opens one section detail at a
  time, using the same `PreferencesSection` descriptors as the desktop sidebar
  (`PreferencesViewModel.SettingsSections`, built from `PreferencesTab`). Titles,
  icons and order cannot drift between platforms.
- Back from a detail returns to the list; Back from the list closes Settings with
  the usual save semantics. Deep links can open a section by id (`ShowPreferencesModal("editor")`).
- No setting behavior, default or storage key changed; the same
  `PreferencesViewModel` backs desktop and mobile.

## Dynamic range

- The editor's continuous DR slider is gone. Dynamic range is one of DR100, DR200
  or DR400 (`DynamicRangeChoice`), shown as the segmented control used elsewhere.
- The stored JSON key is unchanged (`DynamicRange`, written as the number
  100/200/400; the legacy `GreyCardDynamicRange` float is still read). On load, a
  legacy numeric value migrates to the nearest choice with ties rounding down:
  `<=150` DR100, `<=300` DR200, otherwise DR400 (so 250 becomes DR200). The
  migration is in memory; the file is only rewritten when the document is saved,
  and DR100 stays omitted from the engine edit JSON.
- DR200/DR400 map to the exact engine value the slider produced at those
  positions, proven by `GreyCardDynamicRangeParityTests`.

## Camera histogram

- The camera histogram now uses the same 256-bin R/G/B/luma binner as the editor
  (`HistogramMath`; `GreyCardRenderEngine.BuildHistogram` delegates to it) and is
  computed from the displayed, graded preview (including the film look), before
  the centre aspect crop.
- Sampling is strided to a ~384 px long edge, so cost is independent of sensor
  resolution. UI updates are throttled to 12.5 Hz with a latest-wins slot; the
  binning runs on the existing single-flight frame worker and reuses buffers.
- The overlay is optional (`ShowHistogram`, persisted and localized), sits inside
  the safe-area HUD row and does not cover the shutter, focus or exposure
  controls. The editor histogram has no clipping indicators, so none were added.
- Limitation: with the Android GL viewfinder there is no managed preview buffer,
  so the histogram only updates on the CPU/YUV preview path (and on iOS).

## Manual checks for this batch

- Desktop: the camera button opens the Library at the camera folder; the viewer
  swipes/zooms; Back returns to the camera; About lives only in Settings; DR shows
  three options.
- Android: settings section list, entering a section, Back, safe area on a
  notched device, film recipe mode showing one panel, a large DCIM folder staying
  responsive.
- Camera: histogram on/off with the preview still smooth.
