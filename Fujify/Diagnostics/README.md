# Live viewport diagnostics (Stage 1)

Read-only instrumentation for the photo editor's live preview. It changes no
render decisions, no dispatcher priorities, no view state and no C ABI. With
the switch off every hook is a single static `bool` read: no threads, timers,
handlers, files or allocations are created and rendering is unchanged.

## Switch and files

| Environment variable | Meaning |
|---|---|
| `FUJIFY_VIEWPORT_DIAG=<dir>` | Enable; log appended to `<dir>/viewport-diag.jsonl`, control file defaults to `<dir>/viewport-diag-control.txt`. Directory is created. |
| `FUJIFY_VIEWPORT_DIAG=<file>.jsonl` | Enable; log appended to that file; control file defaults to `<file-without-ext>.control.txt`. |
| `FUJIFY_VIEWPORT_DIAG=1` | Enable with default directory `%LOCALAPPDATA%/Fujifier/viewport-diag`. |
| `FUJIFY_VIEWPORT_DIAG_MARKERS=<path>` | Override the control file; `0`/`off` disables the watcher. |
| `FUJIFY_VIEWPORT_DIAG_OPEN_EDITOR=1` | Diagnostic convenience: after startup set the Editor workspace and call `PhotoEditor.OpenPaths` for the startup files (or `FUJIFY_VIEWPORT_DIAG_FILES`). Without this, command-line files only enter the conversion queue and the Editor does **not** open automatically. |
| `FUJIFY_VIEWPORT_DIAG_FILES=<a.raw;b.raw>` | Semicolon-separated files used by `OPEN_EDITOR`. |
| `FUJIFY_VIEWPORT_DIAG_FPS=1` | Also show Avalonia's `RendererDebugOverlays.Fps` overlay. |
| unset / `0` / `false` / `off` / `no` | Off (default). Nothing is allocated or logged. |

Log is JSON Lines (one event per line, UTF-8, appended). Every run starts with
`diag_start` and ends with `diag_stop`; `run` (UTC + pid) and `seq` separate
runs in the same file. Start each probe in a fresh directory, or delete the old
log for a clean file.

Every line begins with `run`, `seq`, `t`, `utc`, `tid`, `ev`:

- `t` — monotonic milliseconds since diagnostics started, from
  `Stopwatch.GetTimestamp()` (`stopwatch_freq` is in `diag_start`).
- `utc` — wall-clock UTC ISO-8601 at event formatting time.
- `tid` — managed thread id (apply/pointer/tick events are on the UI thread).

Final formatting and all file I/O run on a background writer thread
(`Fujify.ViewportDiagWriter`); helpers build a small `StringBuilder` payload on
the calling thread and enqueue it. Nothing blocks the UI thread on disk. A
20 ms control-file watcher thread is separate.

## Launch

```powershell
$env:FUJIFY_VIEWPORT_DIAG = 'D:\diag\run1'
$env:FUJIFY_VIEWPORT_DIAG_OPEN_EDITOR = '1'
$env:FUJIFY_VIEWPORT_DIAG_FILES = 'D:\test_files\Canon-EOS-D60.CRW;D:\test_files\Fujifilm-X-T4.RAF;D:\test_files\Nikon-Z6.NEF'
$env:FUJIFY_VIEWPORT_HOST = 'auto'   # or 'gpu', 'two-pass', 'cpu'
& 'Fujify\bin\Debug\net11.0\win-x64\Fujifier.exe' 'D:\test_files\Fujifilm-X-T4.RAF'
```

`OPEN_EDITOR=1` only opens the files; wait for the status strip to reach the
warm GPU state (baseline can take tens of seconds) before starting a scenario.
Without `OPEN_EDITOR`, drive the UI normally (Editor nav / "Open in Photo
Editor"); use `ui_geometry` or UIA bounds for the viewport and sliders.

### Control file (scenario markers)

Append newline-terminated commands to the control file (created empty at
startup). It is polled every 20 ms, so timestamps are poll-time accurate. Only
lines ending in `\n` execute.

```
scenario_start pan100
mark before-drag
dump_ui pan100
scenario_end pan100
flush
exit
```

| Command | Effect |
|---|---|
| `scenario_start <name>` / `start <name>` | Logs `scenario_start` with GC/counter snapshots. A repeated active name auto-ends it first. |
| `scenario_end <name>` / `end <name>` | Logs `scenario_end` with duration, GC gen0/1/2 + pause + allocated-bytes deltas, and deltas for render requests, frame ready, applies enqueued/applied/dropped, pointer moves, edit params, RAF ticks, layout passes, UI gaps, UI slow jobs. |
| `mark <name>` | Logs a `marker`. |
| `dump_ui [reason]` | On the UI thread logs `editor_state`, `ui_geometry`, `ui_control`. |
| `flush` | Logs a marker and waits up to 900 ms for the writer to flush. |
| `exit` | Logs `marker`, closes the main window (writing `diag_stop`) and lets the process exit. |

The trace also auto-emits `gesture_start` / `gesture_end` around every real
left-button/touch pointer gesture on the editor view: `kind` is
`viewport_drag`, `slider_drag` (target = slider automation name) or `other`,
with the same GC/counter deltas. You can aggregate per gesture even without
control-file markers.

## Frame identity and timing model

Four identities, none a bitmap buffer or two-slot pool index:

- `gen` — render generation from `_renderGeneration`.
- `frame_id` — explicit monotonic id assigned when frame bytes are ready
  (`frame_ready`) or the cached fit bitmap is applied (`fit_cache_apply`).
  Repeated by every apply event and by the RAF tick as `on_screen_frame_id` /
  `applied_frame_ids`.
- `req_seq` — `seq` of the `render_request`; its full view tag is registered by
  `(gen, role)` and repeated on `frame_ready`, `apply_*` and in `raf_tick`.
- `apply_seq` — id of one dispatcher apply post (`apply_enqueue` →
  `apply_begin` → `apply_end`).

### Full view tag (`render_request`, `frame_ready`, `apply_*`; `on_screen_*` in `raf_tick`)

`path` (`gpu_host_fit`, `gpu_host_roi`, `gpu_host_drag_fit`,
`gpu_host_drag_roi`, `cpu_draft_fit`, `cpu_draft_roi`, `cpu_roi_exact`,
`cpu_roi_overscan`, `cpu_fit`, `fit_cache`), `mode` (`fit`/`roi`), `role`,
`gen`, `roi_x/y/w/h` (visible view ROI; 0 for fit), `render_roi_x/y/w/h`
(rect the CPU call actually renders; differs only when `overscan=true`),
`overscan`, `target_w/h`, `zoom`, `center_x/y`, `src_w/h`, `viewport_w/h`,
`draft_edge`, `interactive`, `view_only`, `request_t` (monotonic time the
request was issued), `target_t`, `target_age_ms = now - target_t`.

`target_t` is the monotonic timestamp of the pointer move or edit that set the
current target view. `SetViewportRoi` records it on every changed view target
(a pan/zoom inside a pointer move uses that pointer move's tunnel start time);
`UpdateEditParam` records it as the edit start time. Frame age at any event is
`t - target_t` (`target_age_ms`).

### Per-frame lifecycle

1. `render_request` — issued; complete view tag, `gen`, `target_t`, own `t`.
2. `gpu_draw` — optional host draw duration (`draw_ms`, `gpu_mode`,
   backend/adapter, target, zoom, center, warm reuse).
3. `frame_ready` — bytes exist: GPU host worker after native draw
   (`src="gpu_host"`, true worker completion) or CPU engine return
   (`src="cpu"`). Assigns `frame_id`, logs `render_ms`, `w/h/bytes`, view tag.
4. `apply_enqueue` — `PostFrame` queued the apply: `frame_id`, `gen`, view tag,
   `priority`, `priority_value`, `since_ready_ms`.
5. `apply_begin` — dispatcher ran the apply: `queue_ms`
   (`apply_begin.t - apply_enqueue.t`, includes dispatcher queueing and time
   the UI thread spent in earlier jobs), `since_ready_ms`, `tick_seq`.
6. `bitmap_write_begin` / `bitmap_write_end` — around the real
   `WriteableBitmap.Lock`/`Marshal.Copy`/pool-bitmap write (`ms`).
7. `apply_end` — end of callback: `apply_ms`, `queue_ms`, `bitmap_write_ms`,
   `since_ready_ms`, `accepted`, `drop_reason`, `stale`, `stale_reason`,
   `alloc_bytes` (`GC.GetAllocatedBytesForCurrentThread` across the callback
   excluding the end-event formatting), `gc_pause_ms`, `priority` /
   `priority_value`, `tick_seq`, `target_t`/`target_age_ms`, plus:
   - displayed geometry: `display_kind` (`fit`/`roi`), `display_roi_x/y/w/h`
     (RoiLeft/Top/Width/Height assigned; 0 for fit), `display_bitmap_w/h`;
   - current target view: `target_gen`, `target_is_fit`, `target_zoom`,
     `target_roi_x/y/w/h`;
   - stage matrix: `stage_scale`, `stage_pan_x`, `stage_pan_y`.

   `stale=true` when the apply was dropped (generation/photo mismatch), when
   the frame tag's view no longer matches the target view at apply time
   (`target_view_changed`: ROI or fit/ROI mismatch), or when
   `tag.gen != target_gen` (gen_mismatch). A stale accepted frame is still
   applied (product decision; usually the old frame translated by the new
   matrix) and the trace says so.

   `UiDispatch.PostFrame` posts with the exact call the product always used:
   `Dispatcher.UIThread.Post(action)` with its optional
   `default(DispatcherPriority)`. In Avalonia 12.1.2 that is
   `DispatcherPriority.Default` (value 0 — the lowest foreground priority,
   *not* `Normal`). Priority is only logged; the dispatch is unchanged.
   Apply posts that previously used `UiDispatch.Post` now use `PostFrame`,
   which delegates to the same `Post` when diagnostics are off.
8. `fit_cache_apply` — zoom-out applied the cached fit bitmap synchronously on
   the UI thread (no worker frame, no dispatcher post). Gets its own `frame_id`
   and counts as an applied frame for the next tick.

### RAF ticks vs presentation

`raf_tick` comes from a continuous `TopLevel.RequestAnimationFrame` loop while
the editor view is visible and diagnostics are on. In Avalonia 12
(`MediaContext`) the callback runs inside `RenderCore → clock.Pulse`, i.e. at
the **start of a render pass**, not at presentation. There is no public
presentation-ack callback, so:

- `applied_since_prev_tick` / `applied_frame_ids` list accepted applies since
  the previous tick; `applied_before_tick` is true when any exists.
- `on_screen_frame_id` (and `on_screen_gen/path/mode/req_seq/roi/target/zoom/
  center/target_t/target_age_ms/t/stale`) identify the last accepted apply
  before this tick — the frame expected to be on screen at this render pass.
  If several applies happened before one tick, `applied_frame_ids` names all
  and `on_screen_frame_id` is the one actually on screen.
- `interval_ms` / `dt_ms` is logged on every tick. RAF tick rate is an **upper
  bound** on distinct presented frames, not a presentation measurement.
  Actual presentation can lag or be dropped by the compositor/OS; only a
  distinct `frame_id` as `on_screen_frame_id` is evidence that a new frame was
  eligible at that pass.

The continuous RAF loop and heartbeat timer are diagnostic overhead: they keep
a render-pass tick alive and exist only while the view is visible and the
switch is on.

## Other events

| Event | Content |
|---|---|
| `diag_start` | App version/build (Debug/Release), runtime, OS/arch, machine, user, CPU count, pid, run, UTC, stopwatch frequency, log/control paths, command line, working set, settings editor mode, raw `FUJIFY_VIEWPORT_HOST`, resolved viewport preference (requested/force-two-pass/from-env/enabled), initial GC counters. |
| `diag_stop` | Shutdown reason, cumulative GC/event counters. Auto-closes open scenarios/gestures. |
| `view_attach` / `view_detach` | TopLevel scaling, FPS/layout diagnostics active. Only the effectively visible editor view attaches (the hidden mobile/desktop duplicate does not). |
| `editor_state` | `reason` (`editor_ready`, `file_changed`, `zoom_changed`, `viewport_resized`, `reference_changed`, `view_attached`, `dump_ui:*`), file, viewport DIP size + DPI scale + physical size, reference size, zoom/fit/applied scale/pan, preview bitmap size, VM ROI, generation, host status + timing text, stage matrix, `target_t`. `editor_ready` is emitted once per file when the first PreviewBitmap arrives. |
| `target_change` | Pointer/edit that set the target: `source` (`viewport_roi`, `edit_param`), `detail`, `target_t`, `gen`, fit/zoom/ROI, stage matrix. |
| `pointer_move` | `kind` (`pan`, `slider`, `slider_hover`, `viewport`, `other`), pointer `x/y` in view and `vx/vy` in viewport (DIP), source type, pointer type/id, `handled`, `button_down`, `t_tunnel` (tunnel entry monotonic ms), `t_bubble` (bubble exit), `dt_ms` since previous move, `total_ms` (tunnel→bubble dispatch), `alloc_bytes` (UI-thread handler allocation via `GC.GetAllocatedBytesForCurrentThread`, excluding this event), segments `apply_matrix_ms`, `overlay_ms`, `roi_ms` (`SetViewportRoi` + scheduling), `property_changed_ms` + `_n` (view PropertyChanged handler), `edit_param_ms` + `_n`, `layout_passes` + `layout_ms`, pan state/target `pan_down`, `panning`, `pan_x/y`, `zoom`, `is_fit`, `applied_scale`, ROI x/y/w/h, slider fields (`slider_name`, `slider_value_start/end`, `slider_min/max`, `slider_dip_x/y/w/h`), `target_t`/`target_age_ms`, `slow` (total ≥ 8 ms). |
| `edit_param` | Slider value/edit path: `name`, `value_old`, `value_new` (numeric VM property before/after), `file`, `gen_before/after`, `explicit_drag`, `ms` (whole `UpdateEditParam`), `undo_ms`, `notify_ms` (property notifications), `schedule_ms` (`ScheduleRender`), `autosync_ms`, `alloc_bytes`, `target_t`, `slow` (≥ 8 ms). |
| `interactive_edit` | `BeginInteractiveEdit` / `EndInteractiveEdit`, with zoom/fit/gen/file. |
| `viewport_roi` | `SetViewportRoi` old/new ROI, changed, fit/crop/has-full-raw, `effect` (`scheduled_roi_refresh`, `ignored_fit`, `ignored_crop`, `ignored_no_full_raw`), `target_t`. |
| `roi_refresh_schedule` | Pan/zoom region refresh decisions (host-can-draw/covered/delay/in-flight/pending; emitted from `ScheduleZoomedRegionRefreshIfNeeded`). |
| `layout_pass` | `RendererDiagnostics.LastLayoutPassTiming` via reflection (`LayoutPassTiming` is internal in Avalonia 12.1.2): `pass_counter`, `elapsed_ms`, `since_prev_layout_ms`, `source` (`event` from PropertyChanged or `raf` poll), `slow` (≥ 8 ms). |
| `status_change` | Status strip text changes: `field` `host` (`ViewportHostStatus`: `CPU: reason`, `GPU: adapter · backend · mode`) or `timing` (`RenderTimingText`), `old`, `text`, `gen`, `file`, when the property changes on the UI thread. |
| `ui_geometry` / `ui_control` | UI layout dump (below). |
| `gc_sample` | When gen0/1/2 or ≥1 MB allocation changed, sampled at RAF ticks: cumulative `gc0/1/2`, `gc_pause_ms` (`GC.GetTotalPauseDuration`), `alloc_bytes` (`GC.GetTotalAllocatedBytes(false)`) and deltas. Scenario/gesture end gives exact deltas over the interval. `frame_ready`/`apply_end` also carry cumulative `gc_pause_ms`. |
| `ui_gap` | Dispatcher heartbeat (`DispatcherTimer`, 10 ms): gap with `over_ms = gap_ms - expected_ms > 8 ms` (gap > 18 ms): `gap_ms`, `expected_ms`, `over_ms`, `tick`. `ui_heartbeat` summarises each ~1 s window (`ticks`, `max_gap_ms`, `avg_gap_ms`, `gaps_over_8ms`, `raf_ticks`). |
| `ui_slow` | Any measured UI job ≥ 8 ms: `job` (`pointer_move`, `edit_param`, `frame_apply`, `bitmap_write`, `layout_pass`), `ms`, `detail`. |
| `gesture_start` / `gesture_end` | Automatic per-pointer-gesture interval: kind/target, duration, GC/counter deltas. |
| `scenario_start` / `scenario_end` | Control-file scenario interval: duration, GC/counter deltas. |
| `open_editor` | Result of the `OPEN_EDITOR` convenience. |
| `diag_warn` | Non-fatal diagnostic issue (`layout_timing_unavailable`, `ui_dump_unavailable`, unknown control command/scenario, ...). |

### `ui_geometry` and `ui_control`

Emitted on `editor_ready`, on file change (next ready), on viewport resize
(throttled 250 ms), and on `dump_ui`. DIP coordinates are relative to the
top-level client area; `*_screen_*` are physical screen pixels
(`Visual.PointToScreen` at the current scaling), suitable for Win32
`SendInput`/UIA. `ui_control` rows cover:

- `Exposure slider` (Tone section, -5..5), `Contrast slider` (Tone section,
  -100..100), `Recipe exposure slider` (Recipe tone section, -3..3): each has
  `visible`/`enabled` (a collapsed Tone section still lists the control with
  `visible=false`), DIP and screen rects, `in_view` (intersects client area),
  `value`, `min`, `max`. Tone is expanded by default; `tone_expanded` reports
  the state; scroll the inspector so the slider rect is inside the client rect
  before clicking.
- `Zoom fit`, `Zoom 100%`, `Zoom in`, `Zoom out` buttons (visible ones).

`ui_geometry` also has window client DIP + screen rect, scaling, viewport DIP
rect + screen rect + physical pixel size (`_viewportPhysW/H`, which drives the
GPU target cap), inspector scroll offset, zoom/fit, stage matrix, `target_t`.
For the baseline 2560×1440 screen with a ~2090×1325 outer window the viewport
is ~1600×1000 physical px; read the real numbers from this event.

## Overhead and limitations

- **Off switch**: static `Enabled` read; no timers, threads, handlers, files,
  `Stopwatch` calls or allocations. `PostFrame` defers to `UiDispatch.Post`.
- **On switch expected overhead** (not measured against a no-diag baseline in
  Stage 1): a continuous `RequestAnimationFrame` callback (one per render
  pass, keeps Avalonia's render loop ticking), a 10 ms `DispatcherTimer`
  heartbeat, `RendererDiagnostics.PropertyChanged` + reflection layout reads,
  two extra pointer handlers per pointer event, per-event JSON `StringBuilder`
  building on the calling thread (final string allocation and file I/O happen
  on the writer thread), and a 20 ms control-file poll thread. `apply_ms`
  includes histogram/scope/property-binder work inside the callback;
  `alloc_bytes` there excludes the end-event formatting but includes
  diagnostic helpers called inside the callback (`BeginBitmapWrite` events are
  built inside the timed window).
- **No presentation acknowledgement**: RAF tick is the start of a render pass.
  `on_screen_frame_id` is inference, not vsync/present proof. RAF fps is an
  upper bound; use distinct `on_screen_frame_id` values for distinct frames
  inferred on screen.
- **Coverage**: instrumented are the paths the live scenarios use — GPU host
  fit/ROI settle and host drag fit/ROI, CPU draft fit/ROI, CPU ROI
  exact/overscan, CPU fit, cached fit zoom-out. Compare/original, retouch,
  film-thumbnail, export and initial decode paths are not separately
  instrumented (their status/layout/GC is still globally visible).
- **Frame ready timing**: GPU `frame_ready` is the host worker's completion;
  `apply_enqueue.since_ready_ms` for GPU is measured from when the view model
  observed the result, a few µs after that worker timestamp.
- **Pointer coverage**: `pointer_move` covers all moves routed through the
  visible `PhotoEditorView` (hover included). `alloc_bytes` is current-thread
  allocation during the real handler path only; it excludes the event itself
  and the tunnel-scope object.
- **Marker latency**: control-file commands are picked up within ~20 ms, so
  timestamps are poll-time accurate, not write-time.
- **Threads**: `layout_pass`/`raf_tick`/`apply_*`/`pointer_move`/`edit_param`/
  `status_change` are UI-thread; `render_request` is logged on the issuing
  thread (worker for settle/host drag/CPU); `frame_ready` GPU is the host
  worker.
- **BitmapRetiree** (Background-priority old-bitmap release) is not separately
  instrumented in this pass; use `ui_gap`/`ui_heartbeat` and `apply_ms` for
  UI-thread pressure.

## Default-off check

Run without `FUJIFY_VIEWPORT_DIAG`: no `viewport-diag.jsonl` or control file is
created, no diagnostic threads/timers exist, and applies go through
`UiDispatch.Post` exactly as before. Product code only reads
`ViewportDiagnostics.Enabled` (a `static readonly bool` resolved once from the
environment).
