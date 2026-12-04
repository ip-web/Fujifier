# S22 — viewport capability, plan and render attempt

Branch `device/s22-viewport` (from `device/s22-ultra`, merged master
`f9410df`; ABI 8). Device: Samsung Galaxy S22 Ultra SM-S908U1,
Snapdragon 8 Gen 1, Adreno 730, 8 GB, Android 16. USB connection.
Battery was 100 % and 23–25 °C at every stage; uptime went 19:41 →
20:06 with `sys.boot_completed=1` throughout. One device, one driver:
nothing here speaks for other Adreno generations, Mali or Apple GPUs.

The harness gained a third binary, `gc-viewport`
(`native/greycard_device_bench/src/commands/gc-viewport.rs`): `adapter`
calls `gc_viewport_adapter_info`, `plan` calls `gc_viewport_plan`,
`render` drives create/source/view/render with first, pan and develop
frames (one warm-up, five develop repetitions), `cpu` times the CPU
finish (`gc_debug_finish`) on a target-sized picture, and `probe`
rebuilds the renderer outside the FFI to print wgpu's full error. It
was built with `cargo ndk -t arm64-v8a -P 26 build --release` (cargo-ndk
4.1.2, rustc 1.99.1; the cold build took 3 m 14 s). The viewport crates
compile for Android; nothing in the vendored snapshot was changed.

## Capability (`gc_viewport_adapter_info`)

| Field | Value |
|---|---|
| adapter present | 1 |
| backend / type | Vulkan / integrated |
| adapter name | Adreno (TM) 730 |
| 2D / 3D texture side | 8192 / 2048 |
| max buffer size | 268,435,456 B |
| bindings / storage buffers / uniform binding | 1000 / 8 / 65,536 B |
| `Rgba32Float` filterable / renderable | **0** / 1 |
| `Rgba16Float` renderable / filterable | 1 / 1 |
| limits adequate (the viewport's own set) | 1 |
| **shader compiled** | **0** (`viewport pipeline: Validation Error`) |

The failure is reproducible across runs and processes. The FFI's error
scopes keep only the first `wgpu::Error`, whose `Display` is the bare
`Validation Error`; the harness probe reproduces the build and prints
the detail:

```
In Queue::write_buffer
  Buffer with 'fujifilm transfer tables' label is invalid
```

A standalone buffer with the same descriptor (49,164 B,
`STORAGE | COPY_DST`) creates and writes cleanly on the same device, and
one created after the renderer attempt is valid too, so the device is
not lost: the renderer's own buffer is registered invalid during its
construction. The 2-node `Rgba32Float` 3D LUT upload used by the same
constructor was also exercised standalone and wrote cleanly. The
`Rgba32Float` filterable=0 line above is the other known difference from
the desktop adapter and is the first thing to check in the bind group.

## Plan (`gc_viewport_plan`, max edge 1600)

| Source | Mode | Display | Reason |
|---|---|---|---|
| 4000×3000 (12 MP) | **CPU** | 1600×1200 | `shader not compiled: viewport pipeline: Validation Error` |
| 6000×4000 (24 MP) | **CPU** | 1600×1067 | same |
| 6240×4160 (26 MP) | **CPU** | 1600×1067 | same |

## Render ramp

Every size is refused by the plan before any GPU allocation, and
`gc_viewport_create` would refuse with `GC_ERR_VIEWPORT_UNAVAILABLE`; the
ramp was therefore not run. Nothing drew, so no stage could reboot,
hang or lose the device.

| Size | Mode | First | View-only | Develop (median of 5) | GPU memory | Process memory |
|---|---|---|---|---|---|---|
| 6 MP (3000×2000) | CPU plan — not run | — | — | — | — | — |
| 12 MP (4000×3000) | CPU plan — not run | — | — | — | — | — |
| 24 MP (6000×4000) | CPU plan — not run | — | — | — | — | — |

## CPU path

The CPU finish at the 12 MP display size (1600×1200, neutral, one
warm-up and five timed calls): median **292.9 ms** (276.0, 281.5, 292.9,
297.4, 302.3), `VmHWM` 149.1 MiB, `VmRSS` 83.1 MiB, `Pss` 71.6 MiB.
The S22 CPU report's 1440-edge preview at 24 MP was 399 ms neutral and
901 ms with detail on (Z6); that figure includes the develop and uses a
slightly smaller edge, so it is a reference, not a like-for-like frame.
Either way the CPU path is usable at the sizes planned here, and the GPU
path currently has nothing to compare against.

## Outcome and recommendation

- **Failure:** the viewport pipeline does not build on the Adreno 730
  with this snapshot (ABI 8). The plan correctly answers **CPU** for
  every size, so the host's existing fallback is the only safe path.
- **Reboot/hang:** none. No device-lost or timeout appeared; the phone
  stayed responsive, and the run never reached sustained GPU work (the
  earlier reboot was at 24 MP GPU work).
- **Recommendation:** CPU fallback only on this device for now. Do not
  enable single pass or two pass on Adreno 730 until the renderer build
  is fixed; no size limit is meaningful yet.

**Next step:** reproduce `Renderer::new` step by step on Android (or a
Vulkan software/validation run) to find which resource first goes
invalid. Prime suspects are the transfer-table buffer path and the
`Rgba32Float` LUT binding with `float32_filterable=0` (Adreno reports
the format not filterable, while the layout asks for a filterable float
texture). Once the pipeline compiles, re-run `gc-viewport adapter`,
`plan` and the 6/12/24 MP ramp in that order, checking battery and
temperature between stages. Pushed files were removed; no app was
installed.
## 2026-12-04 — root cause, fix (patch 0020) and the two-pass ramp

Supersedes the recommendation above: the GPU path now builds and runs
on this phone, through the two passes.

### Root cause

The FFI's first captured error — `Queue::write_buffer` on the label
`fujifilm transfer tables` — was a red herring. `Queue::write_buffer`
looks the buffer up in wgpu's registry *before* it checks the device,
so the first report of a dead device is whichever invalid buffer a
write touches. The FFI now returns the `Debug` form of the error, and
the probe (bisected with labelled copies of that buffer at each
construction phase) showed:

- The transfer-table buffer's creation is fine; the buffer was made on
  a device that had already been lost.
- The device is lost at the **first `create_render_pipeline`**,
  `vkCreateGraphicsPipelines` returning an unexpected `VkResult`
  (`VK_ERROR_UNKNOWN`); Adreno logs `Failed to link shaders.` and
  wgpu maps the HAL error to `DeviceError::Unexpected`, i.e. a lost
  device. A lost device is surfaced only through the lost callback —
  not error scopes — which is why the FFI saw a bare
  `Validation Error` and the probe saw a bare `write_buffer`.
- Stubbing `fs_main` made the module build; removing `fs_split` did
  not help. The driver compiles every entry point of the module, and
  the single-pass stage — the develop and the finish in one fragment
  shader, ~550 lines with the Fujifilm stage — is past this compiler's
  limit. The two halves each link. It is not the `Rgba32Float` table,
  not a buffer size or usage limit, and not a binding-count limit: the
  limits and formats in the report are within the viewport's needs.

### Fix

`0020-viewport-split-only.patch`: the source marks the single-pass
entry and where its develop ends. `Renderer::new_split` cuts the entry
there, renames it `fs_develop` and returns the develop's color; the
module it builds has no `fs_main`, and pass A (`fs_develop`) plus pass B
(`fs_split`) link. The full renderer keeps the single pass for drivers
that link it. `OutputSharpen` builds its plain luminance pipeline only
when the single pass exists. The FFI's capability probe, plan and
`gc_viewport_create` try the single pass and, when it is refused, build
the two passes on a fresh device (a refused pipeline takes its device
with it); a requested single pass then answers the reason instead of
drawing. ABI stays 8.

### Capability and plan after the fix

`gc_viewport_adapter_info`: same adapter, limits and format bits as
above; **`shader_compiled=1`**. The plan at edge 1600:

| Source | Mode | Display | Intermediate |
|---|---|---|---|
| 4000×3000 (12 MP) | **two pass** | 1600×1200 | 15,360,000 B |
| 6000×4000 (24 MP) | **two pass** | 1600×1067 | 13,657,600 B |
| 6240×4160 (26 MP) | **two pass** | 1600×1067 | 13,657,600 B |

The single pass is refused by this driver: `gc_viewport_create` with
mode 1 answers "the adapter cannot link the single-pass stage; the two
passes are available" and does not draw.

### Render ramp (two pass)

Battery 100 % and thermal zone 37.0–43.6 °C over the run; the phone
stayed responsive (`adb get-state`, `sys.boot_completed=1`, uptime
20:59). USB connection. No app installed; the pushed binary was removed.

| Source | First | View-only | Develop (median of 5) | GPU memory | Process memory |
|---|---|---|---|---|---|
| 3000×2000 (6 MP) | 696.0 ms | 19.7 ms | **644.7 ms** (643.1–652.2) | 102,877,964 B | VmHWM 353.2 MiB, RSS 247.7 MiB, Pss 236.6 MiB |
| 4000×3000 (12 MP) | 1328.0 ms | 17.0 ms | **1242.7 ms** (1241.7–1246.2) | 199,729,164 B | VmHWM 582.8 MiB, RSS 273.4 MiB, Pss 262.2 MiB |
| 6000×4000 (24 MP) | — | — | — | — | — |

The 24 MP stage did not complete: the process was still in the first
frame after more than five minutes, with no `VP` line, and was killed
(`kill -9`). The phone was responsive throughout; logcat held no
device-lost or timeout from the Adreno driver, and no reboot or hang of
the system. Per the run's safety rule the stage was recorded and not
retried at any size. Its cost is unknown; the 12 MP develop is 1.24 s,
so 24 MP is past the 2 s per-frame bar this run set even before the
non-completion.

### GPU output against the CPU finish

A 3000×2000 working picture finished at 1:1 through the two passes and
through the phone's `gc_debug_finish`: **max 1 code, mean 0.060 code**
over all channels. The Adreno output is the finish, not only a frame
that runs.

### Desktop

The split-only renderer is covered by new tests under the device's
default limits: it draws the full renderer's split within 1 code
(mean 0.03), `render` falls back to the two passes, and the cut module
keeps `fs_develop`, `fs_split` and `vs_main` and drops `fs_main`. The
existing split parity gate still passes (single vs two pass at exact
views max 1 code), as do the Color Chrome and FX Blue finish tests.

## 2026-12-04 — the 24 MP stall: pass-A strips, a frame deadline, and a size cap (patch 0021)

### Root cause

The 24 MP first frame was not slow: it never completed. Instrumenting
the frame showed upload finished in 0.3 s, **both** `render_split`
submissions returned, and `device.poll(wait_indefinitely)` in the
read-back never returned: the GPU command stream for pass A wedged,
with no device loss, no timeout and no driver line in logcat. The
earlier 24 MP reboot (S22U_REPORT) was the same class of failure on a
previous GPU workload.

The sweep located the cliff at the **size of one pass-A submission**:

| Source | Frame | Upload | GPU bytes | VmHWM |
|---|---|---|---|---|
| 4583×3055 (14.0 MP), single submission | 1555.1 ms | 244.6 ms | 230,895,004 | 649.2 MiB |
| 4900×3267 (16.0 MP), single submission | 1727.3 ms | 210.6 ms | 263,010,764 | 725.5 MiB |
| 5200×3467 (18.0 MP), single submission | 1947.9 ms | 391.4 ms | 295,332,364 | 802.3 MiB |
| 5343×3562 (19.0 MP), single submission | 2039.6 ms | 231.5 ms | 311,386,220 | 840.2 MiB |
| 5477×3651 (20.0 MP), single submission | **stalled >30 s** | 236–279 ms | 326,822,396 | 877.0 MiB |
| 5477×3651 (20.0 MP), pass A in 512-row strips | 2225.5 ms | 278.9 ms | 326,822,396 | 877.3 MiB |
| 6000×4000 (24.0 MP), strips | 2611.9 ms | 356.9 ms | 390,877,964 | 1029.0 MiB |
| 6240×4160 (26.0 MP), strips | 2742.5 ms | 961.2 ms | 422,212,364 | 1102.1 MiB |

A 30 s harness deadline (heartbeat every 2 s) killed the 20 MP run with
RSS flat at 507 MB: the process was alive and waiting, not allocating.
Flushing the upload so its staging buffer is freed before the first
frame did **not** fix it; the texture sizes are unchanged by the strips
and 26 MP then completed 208 MB per texture. The cause is one very
large pass-A draw hitting the Adreno 730's command stream, not GPU
memory, a texture limit or an upload. 22 MP was not run before the fix
(the 20 MP stall stopped the sweep); after the fix 24 and 26 MP ran.

### Fix (patch 0021)

- Pass A draws in `PASS_A_STRIP` (512) rows, one submission per strip,
  through the existing `Part` rect, with the strip's view left the
  whole target's and no tile origin so `frame_at` maps absolute
  framebuffer pixels. The strips are the untiled arithmetic: a 300×1100
  frame (3 strips) is within 1 code of the single pass on the desktop
  (mean 0.03).
- The upload is submitted and waited for, so the staging buffer of a
  large picture is released before the first frame's textures.
- A frame waits at most `GC_VIEWPORT_FRAME_DEADLINE` (10 s). Past it the
  FFI answers `GC_ERR_VIEWPORT_TIMEOUT` (8); a device lost while
  waiting answers `GC_ERR_VIEWPORT_DEVICE_LOST` (9), with the driver's
  callback message. The viewport is failed and every later render
  returns the same status; C# maps both to the CPU fallback.
- The plan caps integrated adapters at
  `GC_VIEWPORT_SAFE_INTEGRATED_PIXELS` (26,000,000 source pixels) and
  answers CPU with "exceeds the safe GPU source size for this adapter;
  the CPU path is used". Discrete adapters keep the uncapped plan.
  Margin: 26 MP completed in 2.69 s against the 10 s deadline, 3.7×.

### Device results (final build)

Battery 100 % throughout; thermal zone 37.0–55.3 °C, cooled between
stages; the phone stayed responsive (`adb get-state`,
`sys.boot_completed=1`, uptime 22:51), no reboot, no device-lost and no
GPU timeout in logcat. USB. The harness binary was removed afterwards.

| Source | First | View-only | Develop (median of 5) | GPU bytes | Process (VmHWM / RSS / Pss) |
|---|---|---|---|---|---|
| 4000×3000 (12 MP) | 1317.9 ms | 20.9 ms | **1248.6 ms** (1244.2–1259.5) | 199,729,164 | 571.2 / 263.2 / 246.3 MiB |
| 5200×3467 (18 MP) | 1969.2 ms | 13.1 ms | **1927.7 ms** (1910.9–1999.6) | 295,332,364 | 800.5 / 330.8 / 314.7 MiB |
| 6000×4000 (24 MP) | 2559.0 ms | 14.3 ms | **2530.1 ms** (2518.6–2591.0) | 390,877,964 | 1029.0 / 400.0 / 384.1 MiB |
| 6240×4160 (26 MP) | 2715.8 ms | 13.7 ms | **2690.4 ms** (2679.1–2726.0) | 422,212,364 | 1103.2 / 423.4 / 407.7 MiB |

GPU against the phone's CPU finish at 26 MP, 1:1: **max 1 code, mean
0.060**. The CPU finish at the 1600×1067 display size is 267.1 ms
(249.5–268.2), against a 2690.4 ms GPU develop at 26 MP; a pan or zoom
is 13.7 ms on the GPU.

**Recommendation:** enable the GPU viewport on this class for **pan and
zoom only** (13–21 ms, against 267+ ms for a CPU finish). A develop
change (exposure, tone, color, a slider) redraws pass A at the source
size: 1.25 s at 12 MP and 2.69 s at 26 MP, slower than the CPU
develop+finish at the display size (~0.4–0.9 s in the S22 report), so
slider moves should stay on the CPU path. The plan cap keeps sources
past 26 MP on the CPU.

### Desktop verification

Patch 0021's tests: the strips of a 300×1100 frame are within 1 code of
the single pass (mean 0.03); the split, split-only and tall-frame tests
pass; the finish tests (Color Chrome, FX Blue) pass; the 22 patch
markers are present; the fingerprint test matches the rebuilt library;
`GreyCardViewportStatusTests` passes. `Fast,Native` ran 41 classes with
no failures, and the six default-engine hashes are untouched. The full
viewport crate suite has one pre-existing failure on this desktop —
`the_gamut_op_on_the_gpu_is_the_cpus_on_any_color` reads 2 codes where
it allows 1 on the RTX 4080 — and fails identically at the commit
before 0021; it is not caused by this change.
