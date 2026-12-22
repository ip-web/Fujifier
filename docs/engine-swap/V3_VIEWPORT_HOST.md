# V3 — the viewport host in the editor preview

Status: implemented on `feature/viewport-host` (worktree
`D:/Users/isisk/Documents/Dev/FujifyNET-viewport-host`), cut from
master `3977951`. The host is commit `68a2fd4`; this report follows
it. No Rust, patch, fingerprint, snapshot or ABI change; the default
Fujify engine and the F-Log2 look are untouched. The host is a
developer setting, off by default.

Measured on Windows x64, RTX 4080 Laptop (Vulkan, NVIDIA driver
32.0.16.2114), .NET SDK 10.0.402, Release. The official PROVIA 65-grid
LUT and the RAW corpus are local-only and were used at run time; they
are not committed. No cargo, rustc or dotnet build was running during
the Study run.

## Integration point

The editor's preview seam is `PhotoEditorViewModel.RenderActivePreviewAsync`
(the whole view) and `RenderRegionPreviewAsync` (the zoomed ROI), both of
which end in `IRenderEngine.RenderPreviewAsync` returning a `PreviewFrame`
(BGRA8, sRGB) that the view turns into a `WriteableBitmap`. With the
setting on, `GreyCardViewportHost` is tried first and produces the same
`PreviewFrame`; the CPU call is the fallback for the same request, so the
display, histogram, scopes and timing strip do not know which path drew.

The host is created per editor session from the seam's wrapped
`GreyCardRenderEngine` and is released on image replacement
(`ReplaceActiveImages`), on leaving the view
(`PhotoEditorView.OnDetachedFromVisualTree`) and on the next image; its
`Dispose` waits for an in-flight frame and destroys the viewport handle.

The viewport source is the engine's developed linear working picture at
the open image's size, read with `gc_debug_linear` (ABI 7 has no
dedicated export for it; V1/V2's gates used the same one) and uploaded
once per develop change. Finish-only edits (exposure, tone, colour,
curves, vignette, grain, Fujifilm strength/Color Chrome) reuse the
uploaded source. White balance, detail stages (`develop_working`),
lens correction and geometry redevelop it.

## Path choice

`PlanViewport(source, view edge)` answers CPU / two-pass before anything
is allocated. The host's rules:

1. `plan.mode == CPU` (no adapter, shader did not compile, short limits,
   or a frame past the adapter/buffer) → **CPU preview**, status carries
   the plan's reason;
2. the plan can run → **single pass** (`create.mode = 1`), which is the
   default and the measured choice;
3. `EditorViewportHostTwoPass` (developer) → **two pass** (`mode = 2`)
   only when the plan offers it; otherwise **CPU preview** (the force is
   strict: a plan that recommends single pass is not upgraded);
4. a create/render refusal, a missing LUT or any other error → **CPU
   preview** for that frame; a device-level failure disables the host
   for the rest of the image; a missing-LUT/edit refusal is retried on
   the next frame.

The plan is called before a viewport exists and again when the source or
the view's long edge changes. One request renders at a time; a request
that arrives while a frame is in flight replaces the pending one, so
only the newest renders. Requests are rendered off the UI thread.

Host eligibility is deliberately narrow: the GreyCard engine, identity
geometry (no crop/turn/flip/straighten/perspective), no masks or
retouch/lens-blur, no compare, no mask/point-colour/spot overlay. The
ROI path also requires the GreyCard full open to match the Fujify full
decode's dimensions. Everything else stays on the CPU path.

## Default and why

Single pass. V2 measured two-pass's view-only gain at 6 % at 26 MP and
7 % at 61 MP for 55–66 % more GPU memory; the ABI's full-frame read back
dominates either mode. The two-pass switch exists for experiments only
and is off by default.

## Measurements (desktop, 26 MP)

`GreyCardViewportHostTimingTests`, X-T4 `6240×4160` opened full, PROVIA
65-grid LUT with Color Chrome 1.0, one run, no build in flight. "Frame"
is request → frame bytes in hand (the same scope for both paths), the
median of seven repetitions; the host first frame is separate.

| Path | View | First frame | Steady frame | Read back |
|---|---:|---:|---:|---:|
| Host, single pass | 1600×1067 | 2384.5 ms | **15.2 ms** | 6.5 MiB |
| Host, single pass | 6240×4160 | (source resident) | **292.6 ms** | 99.0 MiB |
| CPU preview | 1600×1067 | 464.7 ms | **474.5 ms** | 6.5 MiB output |
| CPU preview | 6240×4160 | 1573.0 ms | **1634.7 ms** | 99.0 MiB output |

The first host frame is the one-off develop of the 26 MP source
(297 MiB of f32), its upload and the first draw. The steady view frame
is 15.2 ms because only the display-sized frame (6.5 MiB) is read back;
the CPU re-finishes the full source and resizes it each request. The
same host at the full frame reads back 99.0 MiB and pays 292.6 ms; part
of that is the host's RGBA→BGRA pass (V2's render + read back was
159.6 ms at 26 MP, so the extra copy and allocation are visible). For
the editor's normal fit view the source is the display proxy (a
1600–3200-edge open); V2 measured 11.4 ms for that frame.

## H2 — zero-copy, read-only

Avalonia 12.1.2 exposes the compositor's GPU interop as
`Compositor.TryGetCompositionGpuInterop()` → `ICompositionGpuInterop`
(`Avalonia.Base`):

- `SupportedImageHandleTypes` / `SupportedSemaphoreTypes`,
  `GetSynchronizationCapabilities(handleType)`, `DeviceLuid`,
  `DeviceUuid`, `IsLost`;
- `ImportImage(IPlatformHandle, PlatformGraphicsExternalImageProperties)`
  and `ImportImage(ICompositionImportableSharedGpuContextImage)`,
  `ImportSemaphore(...)`;
- `KnownPlatformGraphicsExternalImageHandleTypes`:
  `D3D11TextureGlobalSharedHandle`, `D3D11TextureNtHandle`,
  `VulkanOpaquePosixFileDescriptor`, `VulkanOpaqueNtHandle`,
  `VulkanOpaqueKmtHandle`, `IOSurfaceRef`;
- `PlatformGraphicsExternalImageProperties` (`Width`, `Height`,
  `Format` `R8G8B8A8UNorm`/`B8G8R8A8UNorm`, `MemorySize`,
  `MemoryOffset`, `TopLeftOrigin`, `VulkanProperties.Layout`);
- the image is shown through a `CompositionDrawingSurface`
  (`Compositor.CreateDrawingSurface()`, surface on a
  `CompositionSurfaceVisual`) updated with `UpdateAsync(image)` or
  `UpdateWithSemaphoresAsync` / `UpdateWithTimelineSemaphoresAsync` /
  `UpdateWithKeyedMutexAsync`;
- backend features: `Avalonia.OpenGL.IGlExternalImageTexture` and
  `ICompositionImportableOpenGlSharedTexture`; Vulkan's
  `IVulkanExternalImage` → `VulkanImageInfo` (`Handle`, `Layout`,
  `Tiling`, `UsageFlags`, `MemoryHandle`, `ViewHandle`, `MemorySize`,
  `PixelSize`, `Format`); Skia's `VulkanSkiaExternalObjectsFeature`.

Platforms: Windows (D3D11 via ANGLE — the default `AngleEgl` — or
`Vulkan`, both with software fallback), Linux/Android (GL/Vulkan
handles), macOS/iOS (Metal `IOSurfaceRef`/shared events). The backend
sets `SupportedImageHandleTypes`: the default Windows compositor imports
D3D11 shared handles; a `VulkanOpaqueNtHandle` requires
`Win32PlatformOptions.RenderingMode` = `Win32RenderingMode.Vulkan` for
the whole app.

Can the viewport's wgpu device on the RTX 4080 export a texture Avalonia
can import? The viewport is Vulkan (wgpu picks it here). The safe wgpu
API has no external-memory export (no `VK_EXTERNAL_MEMORY` allocation
flag, no handle export call); `wgpu-hal`'s raw Vulkan path could, but
the FFI uses safe wgpu and exposes no device UUID/LUID to match
Avalonia's. So: **not with the current FFI, and enabling it would mean
Rust/ABI work plus an app-wide switch to the Vulkan compositor** — out
of scope, and a risky change for every other UI path.

Is the display-sized read back already cheap enough? **Yes.** At a
1600-wide view the whole host frame is 15.2 ms including a 6.5 MiB read
back; the same 1600×1067 frame was ~3 ms of read back in V2. The
full-frame read back (99 MiB, 292.6 ms) is what a zero-copy path would
remove, and the editor does not need a full-frame read back for the
display view. Verdict: keep the read back; the zero-copy work is a
full-frame/loupe optimisation, not a prerequisite for the viewport.

## Risks

- **Developer path only.** The setting is off by default and no UI
  exposes it; the VM only enters the host branch when the host exists.
  The default engine's six S14 hashes were reprinted after the change
  and are unchanged.
- **The source export is diagnostic.** `gc_debug_linear` is documented
  as diagnostic; ABI 7 has no production export for the developed
  picture. A future GreyCard change that removes or redefines it would
  break the host (it would fall back to CPU, not crash).
- **Eligibility is narrow.** Crop/turn/straighten/perspective, masks,
  retouch, compare and overlays stay in the CPU path. A crop edit
  renders on the CPU while the host idles until the next image.
- **Develop changes are expensive at 26 MP.** A white-balance or detail
  change redevelops and re-uploads the full source (first-frame cost);
  finish-only edits, pans and zooms are cheap.
- **The channel swap.** The ABI returned RGBA8 and the host converted to
  the editor's BGRA8, a full-frame copy (visible in the 292.6 ms
  full-frame figure). Stage 3 moved the swap into the shader's final
  writes: `GcViewportInfo.format` is now 2 (BGRA8), the host copies the
  frame into its bitmap once and never swaps it on the CPU. The ABI
  version is unchanged (10); a host that ignores `format` and treats the
  bytes as RGBA would show red and blue exchanged, so the C# mirror
  refuses any other format.
- **Two-pass is experimental.** Off by default; V2's 6–18 % view-only
  gain does not pay for 55–66 % more memory here.
- **Phone.** The Galaxy S22 Ultra (Adreno 730) rebooted once under a
  24 MP GPU probe. The host's plan answers CPU when the adapter is
  unusable, a refusal is contained to a failed frame, and the setting is
  off by default, so the CPU preview stays reachable. Nothing was
  measured on the phone in this step (no device attached).

## Android: the GPU viewport stays off on Adreno

On a Galaxy Z Fold6 (Snapdragon 8 Elite, Adreno 830, Android 17) every
pipeline compiled from `viewport.wgsl` kills the process: the single-pass
`fs_main` pipeline first (`Renderer::build` at `render/mod.rs:829`), and
after skipping that the split module's `fs_develop` pass too
(`mod.rs:855`). The SIGSEGV is inside the vendor compiler
`libllvm-qgl.so` from `vkCreateGraphicsPipelines`
(`gc_viewport_adapter_info` -> `Renderer::new`). The Adreno 730 refused
the same shader as a validation error (`device/S22U_VIEWPORT.md`); a
driver crash cannot be caught the way wgpu's error scopes catch a
refusal, so the single-pass-then-split fallback never runs.

`greycard_ffi` therefore reports `shader_compiled = 0` for an Adreno
adapter on Android without compiling anything
(`viewport::driver_can_compile_viewport`); `probe`,
`gc_viewport_capability` and `gc_viewport_create` all respect it. The
plan answers CPU and the CPU finish draws the preview, as it already did
on the Adreno 730. Other adapters are unchanged (try the single pass,
then the split module on a fresh device). Treat the Adreno-Android GPU
viewport as unavailable until the shader is compatible with Adreno's
compiler; no ABI change.

## Still unmeasured / next step

Unmeasured on the phone: the capability query and plan on the Adreno
730, the display-size frame times, resident GPU memory, and the 24 MP
rewarm behaviour. On the desktop, the app was not driven by hand with
the setting on; the service, the ABI path and the 26 MP Study are the
evidence.

Next: run the capability query and then the frame times on the S22
(before any default-on decision); separately, if a full-frame loupe
needs to be cheap, investigate Vulkan external-memory export in the
FFI together with `Win32RenderingMode.Vulkan`. The RGBA→BGRA swap is no
longer a reason to do so: Stage 3 moved it into the shader and made the
read-back staging buffer persistent.
