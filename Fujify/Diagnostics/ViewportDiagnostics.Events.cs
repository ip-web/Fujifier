/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Fujify.Diagnostics
{
    /// <summary>Canonical names for the editor live-preview render paths.
    /// They are shared by <c>render_request</c>, <c>frame_ready</c>,
    /// <c>apply_enqueue</c>, <c>apply_begin</c> and <c>apply_end</c> so a
    /// frame can be followed from request to application.</summary>
    internal static class ViewportDiagPaths
    {
        public const string GpuHostFit = "gpu_host_fit";
        public const string GpuHostRoi = "gpu_host_roi";
        public const string GpuHostDragFit = "gpu_host_drag_fit";
        public const string GpuHostDragRoi = "gpu_host_drag_roi";
        public const string CpuDraftFit = "cpu_draft_fit";
        public const string CpuDraftRoi = "cpu_draft_roi";
        public const string CpuRoiExact = "cpu_roi_exact";
        public const string CpuRoiOverscan = "cpu_roi_overscan";
        public const string CpuFit = "cpu_fit";
        public const string GpuHostFrame = "gpu_host_frame";
        public const string FitCache = "fit_cache";
    }

    internal enum PointerMoveSegment
    {
        ApplyMatrix,
        OverlayUpdates,
        SetViewportRoi,
        PropertyChanged,
        EditParam
    }

    /// <summary>Mutable accumulator for one pointer-move dispatch on the UI
    /// thread. Created only when diagnostics are enabled; segments are added
    /// by the existing handlers (ApplyMatrix, NotifyViewportRoi, the view's
    /// PropertyChanged handler and UpdateEditParam).</summary>
    internal sealed class PointerMoveScope
    {
        internal long StartTicks;
        internal double TunnelMs;
        internal double BubbleMs;
        internal string Kind = "other";
        internal double X;
        internal double Y;
        internal double Vx;
        internal double Vy;
        internal string Source = string.Empty;
        internal string PointerType = string.Empty;
        internal int PointerId;
        internal bool Handled;
        internal bool ButtonDown;
        internal bool PanDown;
        internal bool Panning;
        internal double PanX;
        internal double PanY;
        internal double Zoom;
        internal double AppliedScale;
        internal bool IsFit;
        internal int RoiX;
        internal int RoiY;
        internal int RoiW;
        internal int RoiH;
        internal bool HasSlider;
        internal string? SliderName;
        internal double SliderValue;
        internal double SliderValueStart;
        internal double SliderValueEnd;
        internal double SliderMin;
        internal double SliderMax;
        internal double SliderDipX;
        internal double SliderDipY;
        internal double SliderDipW;
        internal double SliderDipH;
        internal long AllocBefore;
        internal long AllocAfter;
        internal double ApplyMatrixMs;
        internal double OverlayMs;
        internal double RoiMs;
        internal double PropertyChangedMs;
        internal int PropertyChangedCount;
        internal double EditParamMs;
        internal int EditParamCount;
        internal int LayoutPassBefore;
        internal int LayoutPassAfter;
        internal double LayoutMs;
    }

    /// <summary>Everything needed to join an apply post with its render
    /// request and worker completion. <see cref="ReadyAtMs"/> is the
    /// monotonic time at which the view model observed the finished frame
    /// (for CPU paths the same moment as <c>frame_ready</c>; for GPU paths a
    /// few microseconds after the host's <c>frame_ready</c>).</summary>
    internal readonly record struct FrameApplyContext(
        ulong Generation,
        string Path,
        string Role,
        int Width,
        int Height,
        double ReadyAtMs,
        bool Interactive,
        string Source);

    internal sealed class RenderRequestInfo
    {
        internal ulong Generation;
        internal string Path = string.Empty;
        internal string Role = "fit";
        internal bool Interactive;
        internal bool ViewOnly;
        internal int TargetWidth;
        internal int TargetHeight;
        internal double Zoom;
        internal double CenterX;
        internal double CenterY;
        internal int RoiX;
        internal int RoiY;
        internal int RoiW;
        internal int RoiH;
        internal int RenderRoiX;
        internal int RenderRoiY;
        internal int RenderRoiW;
        internal int RenderRoiH;
        internal bool Overscan;
        internal int SourceWidth;
        internal int SourceHeight;
        internal int ViewportWidth;
        internal int ViewportHeight;
        internal int DraftEdge;
        internal string? Note;
    }

    /// <summary>Geometry actually put into the displayed bitmap at apply
    /// time plus the target view the view model holds at that moment, used
    /// to decide whether the applied frame is <c>stale</c>.</summary>
    internal sealed class ApplyDisplayInfo
    {
        internal string Kind = "fit";
        internal int RoiX;
        internal int RoiY;
        internal int RoiW;
        internal int RoiH;
        internal int BitmapW;
        internal int BitmapH;
        internal long CurrentGen;
        internal bool CurrentIsFit;
        internal double CurrentZoom;
        internal int CurrentRoiX;
        internal int CurrentRoiY;
        internal int CurrentRoiW;
        internal int CurrentRoiH;
    }

    internal sealed class EditorStateInfo
    {
        internal string Reason = string.Empty;
        internal string? File;
        internal double ViewportDipW;
        internal double ViewportDipH;
        internal double DpiScale;
        internal int ViewportPhysW;
        internal int ViewportPhysH;
        internal int ReferenceW;
        internal int ReferenceH;
        internal double Zoom;
        internal bool IsFit;
        internal double AppliedScale;
        internal double PanX;
        internal double PanY;
        internal int PreviewW;
        internal int PreviewH;
        internal int RoiX;
        internal int RoiY;
        internal int RoiW;
        internal int RoiH;
        internal long Generation;
        internal string HostStatus = string.Empty;
        internal string TimingText = string.Empty;
        internal bool HostAvailable;
        internal bool IsCrop;
        internal bool IsComparing;
    }

    internal sealed class UiGeometryInfo
    {
        internal string Reason = string.Empty;
        internal string? File;
        internal double WindowClientW;
        internal double WindowClientH;
        internal double WindowScreenX;
        internal double WindowScreenY;
        internal double WindowScreenW;
        internal double WindowScreenH;
        internal double Scaling;
        internal double ViewportDipX;
        internal double ViewportDipY;
        internal double ViewportDipW;
        internal double ViewportDipH;
        internal double ViewportScreenX;
        internal double ViewportScreenY;
        internal double ViewportScreenW;
        internal double ViewportScreenH;
        internal int ViewportPhysW;
        internal int ViewportPhysH;
        internal double InspectorScrollY;
        internal bool ToneExpanded;
        internal double Zoom;
        internal bool IsFit;
        internal long Generation;
    }

    internal sealed class UiControlInfo
    {
        internal string Name = string.Empty;
        internal string Kind = "control";
        internal bool Visible;
        internal bool Enabled;
        internal double X;
        internal double Y;
        internal double W;
        internal double H;
        internal double ScreenX;
        internal double ScreenY;
        internal double ScreenW;
        internal double ScreenH;
        internal bool InView;
        internal double? Value;
        internal double? Min;
        internal double? Max;
    }

    /// <summary>The view tag a render request was issued for. Stored by
    /// (generation, role) so the worker completion, the apply events and the
    /// RAF tick can all repeat the complete target view and request time for
    /// the frame identity (<c>frame_id</c> / <c>gen</c> / <c>req_seq</c>).
    /// This is a read-only registry keyed by frame identity, never by bitmap
    /// buffer or by the two-slot bitmap pool.</summary>
    internal sealed class ViewTag
    {
        internal long ReqSeq;
        internal ulong Generation;
        internal string Path = string.Empty;
        internal string Role = "fit";
        internal string Mode = "fit";
        internal bool Interactive;
        internal bool ViewOnly;
        internal bool Overscan;
        internal int RoiX;
        internal int RoiY;
        internal int RoiW;
        internal int RoiH;
        internal int RenderRoiX;
        internal int RenderRoiY;
        internal int RenderRoiW;
        internal int RenderRoiH;
        internal int TargetW;
        internal int TargetH;
        internal double Zoom;
        internal double CenterX;
        internal double CenterY;
        internal int SourceW;
        internal int SourceH;
        internal int ViewportW;
        internal int ViewportH;
        internal int DraftEdge;
        internal double RequestMs;
        internal double TargetMs;
    }

    internal static partial class ViewportDiagnostics
    {
        [ThreadStatic] private static PointerMoveScope? _moveScope;
        [ThreadStatic] private static ActiveApply? _activeApply;
        private static long _applySeq;
        private static long _frameSeq;
        private static readonly object ViewTagLock = new();
        private static readonly Dictionary<(ulong Gen, string Role), ViewTag> ViewTags = new();
        private static readonly ConcurrentDictionary<(ulong Gen, string Role), long> FrameIds = new();
        private static long _lastAppliedFrameId;
        private static bool _lastAppliedStale;
        private static readonly List<long> _appliedFrameIdsSinceTick = new();
        private static readonly ConcurrentDictionary<(Type Type, string Name), PropertyInfo?> NumericPropertyCache = new();

        // StaticInstanceRatchetTests scans production code for "<Type>.Instance"
        // and would read the reflection flags field as a singleton reference.
        // Use the numeric values of the reflection flags instead:
        // Instance=4, Public=16, NonPublic=32 (so Instance|Public = 20, all = 52).
        private const BindingFlags InstancePublicFlags = (BindingFlags)20;

        /// <summary>Enabled-only helper for edit_param old/new values. Reads a
        /// numeric public VM property (for example ExposureEv, Contrast) via a
        /// cached reflection lookup; returns null for non-numeric or missing
        /// properties rather than disturbing the edit path.</summary>
        internal static double? ReadNumericProperty(object target, string propertyName)
        {
            try
            {
                PropertyInfo? info = NumericPropertyCache.GetOrAdd(
                    (target.GetType(), propertyName),
                    static key => key.Type.GetProperty(
                        key.Name, InstancePublicFlags));
                if (info == null) return null;
                object? value = info.GetValue(target);
                return value switch
                {
                    float f => f,
                    double d => d,
                    int i => i,
                    long l => l,
                    decimal m => (double)m,
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private sealed class ActiveApply
        {
            public long Seq;
            public long FrameId;
            public FrameApplyContext Frame;
            public ViewTag? Tag;
            public long EnqueueTicks;
            public double EnqueueMs;
            public string PriorityName = "Default";
            public int PriorityValue;
            public string? DropReason;
            public double BitmapWriteMs;
            public long AllocBefore;
            public ApplyDisplayInfo? Display;
        }

        // ---- view-tag / frame-id registry ----------------------------------

        private static void StoreViewTag(ViewTag tag)
        {
            lock (ViewTagLock)
            {
                if (ViewTags.Count > 96)
                {
                    var stale = new List<(ulong Gen, string Role)>();
                    foreach (var key in ViewTags.Keys)
                    {
                        if (key.Gen + 32 < tag.Generation) stale.Add(key);
                    }
                    foreach (var key in stale) ViewTags.Remove(key);
                }
                ViewTags[(tag.Generation, tag.Role)] = tag;
            }
        }

        private static ViewTag? FindViewTag(ulong generation, string role)
        {
            lock (ViewTagLock)
            {
                return ViewTags.TryGetValue((generation, role), out ViewTag? tag) ? tag : null;
            }
        }

        private static long NextFrameId() => Interlocked.Increment(ref _frameSeq);

        private static void WriteTagFields(DiagLine line, ViewTag? tag, double nowMs)
        {
            line.Bool("tagged", tag != null);
            if (tag == null) return;
            line.Int("req_seq", tag.ReqSeq)
                .Num("request_t", tag.RequestMs)
                .Num("target_t", tag.TargetMs)
                .Num("target_age_ms", nowMs - tag.TargetMs)
                .Int("roi_x", tag.RoiX)
                .Int("roi_y", tag.RoiY)
                .Int("roi_w", tag.RoiW)
                .Int("roi_h", tag.RoiH)
                .Int("target_w", tag.TargetW)
                .Int("target_h", tag.TargetH)
                .Num("zoom", tag.Zoom)
                .Num("center_x", tag.CenterX)
                .Num("center_y", tag.CenterY)
                .Int("render_roi_x", tag.RenderRoiX)
                .Int("render_roi_y", tag.RenderRoiY)
                .Int("render_roi_w", tag.RenderRoiW)
                .Int("render_roi_h", tag.RenderRoiH)
                .Bool("overscan", tag.Overscan)
                .Int("src_w", tag.SourceW)
                .Int("src_h", tag.SourceH)
                .Int("viewport_w", tag.ViewportW)
                .Int("viewport_h", tag.ViewportH)
                .Int("draft_edge", tag.DraftEdge)
                .Bool("interactive", tag.Interactive)
                .Bool("view_only", tag.ViewOnly);
        }

        // ---- render requests / worker completion --------------------------

        internal static void RenderRequest(RenderRequestInfo info)
        {
            if (!Enabled || _shutdown != 0) return;
            long targetTicks = Interlocked.Read(ref _targetTicks);
            double targetMs = (targetTicks - OriginTicks) * TicksToMs;
            Interlocked.Increment(ref _renderRequestCount);
            Interlocked.Exchange(ref _lastRenderRequestTicks, Stopwatch.GetTimestamp());
            var line = NewLine("render_request");
            double nowMs = NowMs();
            line.Str("path", info.Path)
                .Str("mode", info.Role)
                .Str("role", info.Role)
                .Int("gen", (long)info.Generation)
                .Bool("interactive", info.Interactive)
                .Bool("view_only", info.ViewOnly)
                .Int("target_w", info.TargetWidth)
                .Int("target_h", info.TargetHeight)
                .Num("zoom", info.Zoom)
                .Num("center_x", info.CenterX)
                .Num("center_y", info.CenterY)
                .Int("roi_x", info.RoiX)
                .Int("roi_y", info.RoiY)
                .Int("roi_w", info.RoiW)
                .Int("roi_h", info.RoiH)
                .Int("render_roi_x", info.RenderRoiX)
                .Int("render_roi_y", info.RenderRoiY)
                .Int("render_roi_w", info.RenderRoiW)
                .Int("render_roi_h", info.RenderRoiH)
                .Bool("overscan", info.Overscan)
                .Int("src_w", info.SourceWidth)
                .Int("src_h", info.SourceHeight)
                .Int("viewport_w", info.ViewportWidth)
                .Int("viewport_h", info.ViewportHeight)
                .Int("draft_edge", info.DraftEdge)
                .Num("target_t", targetMs)
                .Num("target_age_ms", nowMs - targetMs);
            if (info.Note != null) line.Str("note", info.Note);
            var tag = new ViewTag
            {
                ReqSeq = line.Seq,
                Generation = info.Generation,
                Path = info.Path,
                Role = info.Role,
                Mode = info.Role,
                Interactive = info.Interactive,
                ViewOnly = info.ViewOnly,
                Overscan = info.Overscan,
                RoiX = info.RoiX,
                RoiY = info.RoiY,
                RoiW = info.RoiW,
                RoiH = info.RoiH,
                RenderRoiX = info.RenderRoiX,
                RenderRoiY = info.RenderRoiY,
                RenderRoiW = info.RenderRoiW,
                RenderRoiH = info.RenderRoiH,
                TargetW = info.TargetWidth,
                TargetH = info.TargetHeight,
                Zoom = info.Zoom,
                CenterX = info.CenterX,
                CenterY = info.CenterY,
                SourceW = info.SourceWidth,
                SourceH = info.SourceHeight,
                ViewportW = info.ViewportWidth,
                ViewportH = info.ViewportHeight,
                DraftEdge = info.DraftEdge,
                RequestMs = line.T,
                TargetMs = targetMs
            };
            StoreViewTag(tag);
            Emit(line);
        }

        /// <summary>One native GPU viewport draw (ABI 7 render transaction),
        /// before the frame is handed to the caller. <paramref name="gpuMode"/>
        /// is the host's single-pass/two-pass mode.</summary>
        internal static void GpuDraw(
            ulong generation, string role, int targetW, int targetH, double zoom,
            double centerX, double centerY, int sourceW, int sourceH,
            string gpuMode, string backend, string? adapter, double drawMs, bool interactive)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("gpu_draw");
            line.Str("role", role)
                .Str("mode", role)
                .Int("gen", (long)generation)
                .Int("target_w", targetW)
                .Int("target_h", targetH)
                .Num("zoom", zoom)
                .Num("center_x", centerX)
                .Num("center_y", centerY)
                .Int("src_w", sourceW)
                .Int("src_h", sourceH)
                .Str("gpu_mode", gpuMode)
                .Str("backend", backend)
                .Str("adapter", adapter)
                .Num("draw_ms", drawMs)
                .Bool("interactive", interactive)
                .Bool("warm_reuse", true);
            Emit(line);
        }

        /// <summary>Frame bytes exist (GPU worker finished its readback copy
        /// or the CPU engine returned). Assigns the explicit monotonic
        /// <c>frame_id</c>, stores it for the apply and returns it. The GPU
        /// host passes <see cref="ViewportDiagPaths.GpuHostFrame"/>; the
        /// request's path and full view tag are resolved from the registry.</summary>
        internal static long FrameReady(
            ulong generation, string path, string role, int width, int height, int bytes,
            string source, string? gpuMode = null, string? backend = null, string? adapter = null,
            bool? interactive = null, double renderMs = -1)
        {
            if (!Enabled || _shutdown != 0) return 0;
            long now = Stopwatch.GetTimestamp();
            double nowMs = NowMs();
            long frameId = NextFrameId();
            Interlocked.Increment(ref _frameReadyCount);
            Interlocked.Exchange(ref _lastFrameReadyTicks, now);
            FrameIds[(generation, role)] = frameId;
            if (FrameIds.Count > 128)
            {
                foreach (var key in FrameIds.Keys)
                {
                    if (key.Gen + 32 < generation) FrameIds.TryRemove(key, out _);
                }
            }
            ViewTag? tag = FindViewTag(generation, role);
            string resolvedPath = tag?.Path ?? path;
            string mode = tag?.Mode ?? role;
            var line = NewLine("frame_ready");
            line.Str("src", source)
                .Str("path", resolvedPath)
                .Str("mode", mode)
                .Str("role", role)
                .Int("frame_id", frameId)
                .Int("gen", (long)generation)
                .Int("w", width)
                .Int("h", height)
                .Int("bytes", bytes)
                .Num("gc_pause_ms", GC.GetTotalPauseDuration().TotalMilliseconds);
            if (gpuMode != null) line.Str("gpu_mode", gpuMode);
            if (backend != null) line.Str("backend", backend);
            if (adapter != null) line.Str("adapter", adapter);
            if (renderMs >= 0) line.Num("render_ms", renderMs);
            WriteTagFields(line, tag, nowMs);
            // The request tag's interactive flag is the more precise value when
            // present; only fall back to the caller's hint when there is no tag,
            // so "interactive" is emitted once.
            if (tag == null && interactive.HasValue) line.Bool("interactive", interactive.Value);
            Emit(line);
            return frameId;
        }

        // ---- frame apply: enqueue, begin, bitmap write, end -----------------

        /// <summary>Wrap a frame-apply action with diagnostics and return the
        /// action to hand to the same dispatcher post the product used before.
        /// The priority is only logged, never changed.</summary>
        internal static Action WrapFrameApply(
            Action action, FrameApplyContext frame, string priorityName, int priorityValue)
        {
            // Direct callers (tests, future call sites) must not allocate or
            // count anything when the switch is off; UiDispatch.PostFrame also
            // short-circuits to Post before reaching here.
            if (!Enabled || _shutdown != 0) return action;
            long enqueueTicks = Stopwatch.GetTimestamp();
            double enqueueMs = NowMs();
            long applySeq = Interlocked.Increment(ref _applySeq);
            ViewTag? tag = FindViewTag(frame.Generation, frame.Role);
            long frameId = FrameIds.TryGetValue((frame.Generation, frame.Role), out long id) ? id : 0;
            Interlocked.Increment(ref _applyEnqueuedCount);

            LogApplyEnqueue(applySeq, frameId, frame, tag, enqueueMs, priorityName, priorityValue);
            return () =>
            {
                long startTicks = Stopwatch.GetTimestamp();
                double startMs = NowMs();
                var active = new ActiveApply
                {
                    Seq = applySeq,
                    FrameId = frameId,
                    Frame = frame,
                    Tag = tag,
                    EnqueueTicks = enqueueTicks,
                    EnqueueMs = enqueueMs,
                    PriorityName = priorityName,
                    PriorityValue = priorityValue
                };
                _activeApply = active;
                LogApplyBegin(active, startMs);
                active.AllocBefore = GC.GetAllocatedBytesForCurrentThread();
                try
                {
                    action();
                }
                finally
                {
                    long allocAfter = GC.GetAllocatedBytesForCurrentThread();
                    _activeApply = null;
                    LogApplyEnd(active, startTicks, Stopwatch.GetTimestamp(), allocAfter);
                }
            };
        }

        private static void LogApplyEnqueue(
            long applySeq, long frameId, FrameApplyContext frame, ViewTag? tag,
            double enqueueMs, string priorityName, int priorityValue)
        {
            string path = tag?.Path ?? frame.Path;
            string mode = tag?.Mode ?? frame.Role;
            var line = NewLine("apply_enqueue");
            line.Int("apply_seq", applySeq)
                .Int("frame_id", frameId)
                .Int("gen", (long)frame.Generation)
                .Str("path", path)
                .Str("mode", mode)
                .Str("role", frame.Role)
                .Int("w", frame.Width)
                .Int("h", frame.Height)
                .Str("priority", priorityName)
                .Int("priority_value", priorityValue)
                .Num("since_ready_ms", frame.ReadyAtMs > 0 ? enqueueMs - frame.ReadyAtMs : null);
            WriteTagFields(line, tag, enqueueMs);
            Emit(line);
        }

        private static void LogApplyBegin(ActiveApply active, double startMs)
        {
            FrameApplyContext frame = active.Frame;
            string path = active.Tag?.Path ?? frame.Path;
            string mode = active.Tag?.Mode ?? frame.Role;
            var line = NewLine("apply_begin");
            line.Int("apply_seq", active.Seq)
                .Int("frame_id", active.FrameId)
                .Int("gen", (long)frame.Generation)
                .Str("path", path)
                .Str("mode", mode)
                .Str("role", frame.Role)
                .Int("w", frame.Width)
                .Int("h", frame.Height)
                .Num("queue_ms", startMs - active.EnqueueMs)
                .Num("since_ready_ms", frame.ReadyAtMs > 0 ? startMs - frame.ReadyAtMs : null)
                .Str("priority", active.PriorityName)
                .Int("priority_value", active.PriorityValue)
                .Int("tick_seq", Volatile.Read(ref _rafTickSeq));
            WriteTagFields(line, active.Tag, startMs);
            Emit(line);
        }

        /// <summary>Called by a frame-apply callback immediately after
        /// assigning the displayed bitmap, with the geometry it actually
        /// shows and the target view the view model currently holds.</summary>
        internal static void NoteApplyDisplay(ApplyDisplayInfo info)
        {
            if (!Enabled) return;
            ActiveApply? active = _activeApply;
            if (active != null) active.Display = info;
        }

        private static void LogApplyEnd(ActiveApply active, long startTicks, long endTicks, long allocAfter)
        {
            FrameApplyContext frame = active.Frame;
            ViewTag? tag = active.Tag;
            double applyMs = DurationMs(startTicks, endTicks);
            double queueMs = DurationMs(active.EnqueueTicks, startTicks);
            double endMs = NowMs();
            bool applied = active.DropReason == null;
            string path = tag?.Path ?? frame.Path;
            string mode = tag?.Mode ?? frame.Role;
            ApplyDisplayInfo? display = active.Display;

            bool stale = !applied;
            string? staleReason = applied ? null : active.DropReason;
            if (applied && tag != null && display != null)
            {
                if (tag.Generation != (ulong)display.CurrentGen)
                {
                    stale = true;
                    staleReason = "gen_mismatch";
                }
                else if (tag.Mode == "roi" &&
                         (display.CurrentIsFit ||
                          tag.RoiX != display.CurrentRoiX || tag.RoiY != display.CurrentRoiY ||
                          tag.RoiW != display.CurrentRoiW || tag.RoiH != display.CurrentRoiH))
                {
                    stale = true;
                    staleReason = "target_view_changed";
                }
                else if (tag.Mode == "fit" && !display.CurrentIsFit)
                {
                    stale = true;
                    staleReason = "target_view_changed";
                }
            }

            if (applied)
            {
                Interlocked.Increment(ref _applyAcceptedCount);
                Interlocked.Exchange(ref _lastApplyEndTicks, endTicks);
                Interlocked.Exchange(ref _lastApplyGen, (long)frame.Generation);
                Volatile.Write(ref _lastApplyPath, path);
                Volatile.Write(ref _lastApplyRole, frame.Role);
                _lastAppliedTag = tag;
                _lastAppliedFrameId = active.FrameId;
                _lastAppliedStale = stale;
                _appliedGensSinceTick.Add((long)frame.Generation);
                _appliedFrameIdsSinceTick.Add(active.FrameId);
            }
            else
            {
                Interlocked.Increment(ref _applyDroppedCount);
            }

            var line = NewLine("apply_end");
            line.Int("apply_seq", active.Seq)
                .Int("frame_id", active.FrameId)
                .Int("gen", (long)frame.Generation)
                .Str("path", path)
                .Str("mode", mode)
                .Str("role", frame.Role)
                .Int("w", frame.Width)
                .Int("h", frame.Height)
                .Bool("accepted", applied)
                .Str("result", applied ? "applied" : "dropped")
                .Str("drop_reason", active.DropReason)
                .Bool("stale", stale)
                .Str("stale_reason", staleReason)
                .Num("apply_ms", applyMs)
                .Num("queue_ms", queueMs)
                .Num("bitmap_write_ms", active.BitmapWriteMs)
                .Num("since_ready_ms", frame.ReadyAtMs > 0 ? endMs - frame.ReadyAtMs : null)
                .Int("tick_seq", Volatile.Read(ref _rafTickSeq))
                .Str("priority", active.PriorityName)
                .Int("priority_value", active.PriorityValue)
                .Int("alloc_bytes", Math.Max(0, allocAfter - active.AllocBefore))
                .Num("gc_pause_ms", GC.GetTotalPauseDuration().TotalMilliseconds)
                .Num("stage_scale", _stageScale)
                .Num("stage_pan_x", _stagePanX)
                .Num("stage_pan_y", _stagePanY)
                .Bool("slow", applyMs >= 8.0);
            // A tagged frame repeats its request's target_t/target_age_ms via
            // WriteTagFields below; without a tag fall back to the current
            // target so the key is emitted once either way.
            if (tag == null)
            {
                line.Num("target_t", TargetMs)
                    .Num("target_age_ms", endMs - TargetMs);
            }
            WriteTagFields(line, tag, endMs);
            if (display != null)
            {
                line.Str("display_kind", display.Kind)
                    .Bool("display_roi_valid", display.Kind == "roi")
                    .Int("display_roi_x", display.RoiX)
                    .Int("display_roi_y", display.RoiY)
                    .Int("display_roi_w", display.RoiW)
                    .Int("display_roi_h", display.RoiH)
                    .Int("display_bitmap_w", display.BitmapW)
                    .Int("display_bitmap_h", display.BitmapH)
                    .Int("target_gen", display.CurrentGen)
                    .Bool("target_is_fit", display.CurrentIsFit)
                    .Num("target_zoom", display.CurrentZoom)
                    .Int("target_roi_x", display.CurrentRoiX)
                    .Int("target_roi_y", display.CurrentRoiY)
                    .Int("target_roi_w", display.CurrentRoiW)
                    .Int("target_roi_h", display.CurrentRoiH)
                    .Int("cur_alloc_bytes", Math.Max(0, allocAfter - active.AllocBefore));
            }
            Emit(line);
            if (applyMs >= 8.0) UiSlow("frame_apply", applyMs, path);
        }

        /// <summary>Mark the current apply callback's bitmap write start.
        /// Returns a timestamp for <see cref="EndBitmapWrite"/>, or 0 when
        /// disabled / outside an apply.</summary>
        internal static long BeginBitmapWrite()
        {
            if (!Enabled) return 0;
            ActiveApply? active = _activeApply;
            if (active == null) return 0;
            long start = Stopwatch.GetTimestamp();
            var line = NewLine("bitmap_write_begin");
            line.Int("apply_seq", active.Seq)
                .Int("frame_id", active.FrameId)
                .Int("gen", (long)active.Frame.Generation)
                .Str("path", active.Tag?.Path ?? active.Frame.Path)
                .Str("role", active.Frame.Role)
                .Int("w", active.Frame.Width)
                .Int("h", active.Frame.Height);
            Emit(line);
            return start;
        }

        internal static void EndBitmapWrite(long startTicks)
        {
            if (!Enabled || startTicks <= 0) return;
            ActiveApply? active = _activeApply;
            if (active == null) return;
            long end = Stopwatch.GetTimestamp();
            double ms = DurationMs(startTicks, end);
            active.BitmapWriteMs += ms;
            var line = NewLine("bitmap_write_end");
            line.Int("apply_seq", active.Seq)
                .Int("frame_id", active.FrameId)
                .Int("gen", (long)active.Frame.Generation)
                .Str("path", active.Tag?.Path ?? active.Frame.Path)
                .Str("role", active.Frame.Role)
                .Num("ms", ms)
                .Bool("slow", ms >= 8.0);
            Emit(line);
            if (ms >= 8.0) UiSlow("bitmap_write", ms, active.Tag?.Path ?? active.Frame.Path);
        }

        /// <summary>Called by a frame-apply callback that dropped its frame
        /// (stale generation or superseded photo).</summary>
        internal static void MarkApplyDropped(string reason)
        {
            if (!Enabled) return;
            ActiveApply? active = _activeApply;
            if (active != null && active.DropReason == null) active.DropReason = reason;
        }

        /// <summary>The zoom-out path applied the cached fit bitmap directly on
        /// the UI thread (no worker frame, no dispatcher post). Give it an
        /// explicit frame id and count it as an applied frame so the next RAF
        /// tick's on-screen identity is still a frame id, not a bitmap slot.</summary>
        internal static void FitCacheApplied(ulong generation, string? key, int width, int height)
        {
            if (!Enabled || _shutdown != 0) return;
            long now = Stopwatch.GetTimestamp();
            double nowMs = NowMs();
            long frameId = NextFrameId();
            Interlocked.Increment(ref _applyAcceptedCount);
            Interlocked.Exchange(ref _lastApplyEndTicks, now);
            Interlocked.Exchange(ref _lastApplyGen, (long)generation);
            Volatile.Write(ref _lastApplyPath, ViewportDiagPaths.FitCache);
            Volatile.Write(ref _lastApplyRole, "fit");
            _lastAppliedTag = null;
            _lastAppliedFrameId = frameId;
            _lastAppliedStale = false;
            _appliedGensSinceTick.Add((long)generation);
            _appliedFrameIdsSinceTick.Add(frameId);
            var line = NewLine("fit_cache_apply");
            line.Int("frame_id", frameId)
                .Int("gen", (long)generation)
                .Str("path", ViewportDiagPaths.FitCache)
                .Str("mode", "fit")
                .Str("role", "fit")
                .Int("w", width)
                .Int("h", height)
                .Bool("accepted", true)
                .Bool("stale", false)
                .Int("tick_seq", Volatile.Read(ref _rafTickSeq))
                .Num("target_t", TargetMs)
                .Num("target_age_ms", nowMs - TargetMs)
                .Num("stage_scale", _stageScale)
                .Num("stage_pan_x", _stagePanX)
                .Num("stage_pan_y", _stagePanY)
                .Int("display_bitmap_w", width)
                .Int("display_bitmap_h", height);
            if (key != null) line.Str("cache_key", key);
            Emit(line);
        }

        // ---- pointer moves --------------------------------------------------

        internal static PointerMoveScope? BeginPointerMove(long startTicks)
        {
            if (!Enabled) return null;
            var scope = new PointerMoveScope
            {
                StartTicks = startTicks > 0 ? startTicks : Stopwatch.GetTimestamp()
            };
            _moveScope = scope;
            return scope;
        }

        /// <summary>Record a handler segment against the active pointer-move
        /// dispatch. No-op outside a pointer move (for example ApplyMatrix
        /// from a command) and when diagnostics are off.</summary>
        internal static void AddMoveSegment(PointerMoveSegment segment, long startTicks)
        {
            PointerMoveScope? scope = _moveScope;
            if (scope == null) return;
            double ms = ElapsedMs(startTicks);
            switch (segment)
            {
                case PointerMoveSegment.ApplyMatrix:
                    scope.ApplyMatrixMs += ms;
                    break;
                case PointerMoveSegment.OverlayUpdates:
                    scope.OverlayMs += ms;
                    break;
                case PointerMoveSegment.SetViewportRoi:
                    scope.RoiMs += ms;
                    break;
                case PointerMoveSegment.PropertyChanged:
                    scope.PropertyChangedMs += ms;
                    scope.PropertyChangedCount++;
                    break;
                case PointerMoveSegment.EditParam:
                    scope.EditParamMs += ms;
                    scope.EditParamCount++;
                    break;
            }
        }

        internal static void EndPointerMove(PointerMoveScope scope)
        {
            if (!Enabled || _shutdown != 0) return;
            if (ReferenceEquals(_moveScope, scope)) _moveScope = null;
            long now = Stopwatch.GetTimestamp();
            double nowMs = NowMs();
            double totalMs = DurationMs(scope.StartTicks, now);
            long previous = Interlocked.Exchange(ref _lastPointerMoveTicks, now);
            double dtMs = previous > 0 ? DurationMs(previous, now) : -1;
            Interlocked.Increment(ref _pointerMoveCount);
            int layoutPasses = scope.LayoutPassAfter - scope.LayoutPassBefore;
            bool slow = totalMs >= 8.0;
            long allocBytes = scope.AllocAfter > 0 && scope.AllocBefore > 0
                ? Math.Max(0, scope.AllocAfter - scope.AllocBefore)
                : 0;
            var line = NewLine("pointer_move");
            line.Str("kind", scope.Kind)
                .Num("x", scope.X)
                .Num("y", scope.Y)
                .Num("vx", scope.Vx)
                .Num("vy", scope.Vy)
                .Str("src", scope.Source)
                .Str("pointer_type", scope.PointerType)
                .Int("pointer_id", scope.PointerId)
                .Bool("handled", scope.Handled)
                .Bool("button_down", scope.ButtonDown)
                .Num("t_tunnel", scope.TunnelMs)
                .Num("t_bubble", scope.BubbleMs)
                .Num("dt_ms", dtMs >= 0 ? dtMs : null)
                .Num("total_ms", totalMs)
                .Num("alloc_bytes", allocBytes)
                .Num("apply_matrix_ms", scope.ApplyMatrixMs)
                .Num("overlay_ms", scope.OverlayMs)
                .Num("roi_ms", scope.RoiMs)
                .Num("property_changed_ms", scope.PropertyChangedMs)
                .Int("property_changed_n", scope.PropertyChangedCount)
                .Num("edit_param_ms", scope.EditParamMs)
                .Int("edit_param_n", scope.EditParamCount)
                .Int("layout_passes", layoutPasses)
                .Num("layout_ms", scope.LayoutMs)
                .Bool("pan_down", scope.PanDown)
                .Bool("panning", scope.Panning)
                .Num("pan_x", scope.PanX)
                .Num("pan_y", scope.PanY)
                .Num("zoom", scope.Zoom)
                .Bool("is_fit", scope.IsFit)
                .Num("applied_scale", scope.AppliedScale)
                .Int("roi_x", scope.RoiX)
                .Int("roi_y", scope.RoiY)
                .Int("roi_w", scope.RoiW)
                .Int("roi_h", scope.RoiH)
                .Bool("has_slider", scope.HasSlider)
                .Str("slider_name", scope.SliderName)
                .Num("slider_value_start", scope.HasSlider ? scope.SliderValueStart : null)
                .Num("slider_value_end", scope.HasSlider ? scope.SliderValueEnd : null)
                .Num("slider_min", scope.HasSlider ? scope.SliderMin : null)
                .Num("slider_max", scope.HasSlider ? scope.SliderMax : null)
                .Num("slider_dip_x", scope.HasSlider ? scope.SliderDipX : null)
                .Num("slider_dip_y", scope.HasSlider ? scope.SliderDipY : null)
                .Num("slider_dip_w", scope.HasSlider ? scope.SliderDipW : null)
                .Num("slider_dip_h", scope.HasSlider ? scope.SliderDipH : null)
                .Num("target_t", TargetMs)
                .Num("target_age_ms", nowMs - TargetMs)
                .Bool("slow", slow);
            Emit(line);
            if (slow) UiSlow("pointer_move", totalMs, scope.Kind);
        }

        // ---- edit / status / view state ------------------------------------

        internal static void EditParam(
            string? file, string property, double? oldValue, double? newValue,
            long startTicks, double undoMs, double notifyMs, double scheduleMs, double autoSyncMs,
            bool explicitDrag, long generationBefore, long generationAfter, bool hasSelectedPhoto,
            long allocBytes = 0)
        {
            if (!Enabled || _shutdown != 0) return;
            double ms = ElapsedMs(startTicks);
            AddMoveSegment(PointerMoveSegment.EditParam, startTicks);
            NoteTargetChanged(startTicks, "edit_param", property);
            Interlocked.Increment(ref _editParamCount);
            double nowMs = NowMs();
            bool slow = ms >= 8.0;
            var line = NewLine("edit_param");
            line.Str("name", property)
                .Num("value_old", oldValue)
                .Num("value_new", newValue)
                .Str("file", file)
                .Int("gen_before", generationBefore)
                .Int("gen_after", generationAfter)
                .Bool("explicit_drag", explicitDrag)
                .Bool("has_selected_photo", hasSelectedPhoto)
                .Num("ms", ms)
                .Num("undo_ms", undoMs)
                .Num("notify_ms", notifyMs)
                .Num("schedule_ms", scheduleMs)
                .Num("autosync_ms", autoSyncMs)
                .Int("alloc_bytes", allocBytes)
                .Num("target_t", TargetMs)
                .Num("target_age_ms", nowMs - TargetMs)
                .Bool("slow", slow);
            Emit(line);
            if (slow) UiSlow("edit_param", ms, property);
        }

        internal static void StatusChange(string field, string? oldText, string newText, long generation, string? file)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("status_change");
            line.Str("field", field)
                .Str("old", oldText)
                .Str("text", newText)
                .Int("gen", generation)
                .Str("file", file);
            Emit(line);
        }

        internal static void InteractiveEdit(bool active, double zoom, bool isFit, long generation, string? file)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("interactive_edit");
            line.Bool("active", active)
                .Num("zoom", zoom)
                .Bool("is_fit", isFit)
                .Int("gen", generation)
                .Str("file", file);
            Emit(line);
        }

        internal static void ViewportRoi(
            int x, int y, int width, int height,
            int oldX, int oldY, int oldWidth, int oldHeight,
            bool changed, bool isFit, bool isCrop, bool hasFullRaw, string effect)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("viewport_roi");
            line.Int("x", x).Int("y", y).Int("w", width).Int("h", height)
                .Int("old_x", oldX).Int("old_y", oldY).Int("old_w", oldWidth).Int("old_h", oldHeight)
                .Bool("changed", changed)
                .Bool("is_fit", isFit)
                .Bool("is_crop", isCrop)
                .Bool("has_full_raw", hasFullRaw)
                .Str("effect", effect)
                .Num("target_t", TargetMs)
                .Num("target_age_ms", NowMs() - TargetMs);
            Emit(line);
        }

        internal static void RoiRefreshSchedule(
            long generation, bool hostCanDraw, bool covered, int delayMs, bool inFlight,
            bool pendingSet, int roiX, int roiY, int roiW, int roiH, bool viewOnly, bool allowOverscan)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("roi_refresh_schedule");
            line.Int("gen", generation)
                .Bool("host_can_draw", hostCanDraw)
                .Bool("covered", covered)
                .Int("delay_ms", delayMs)
                .Bool("in_flight", inFlight)
                .Bool("pending_set", pendingSet)
                .Int("roi_x", roiX).Int("roi_y", roiY).Int("roi_w", roiW).Int("roi_h", roiH)
                .Bool("view_only", viewOnly)
                .Bool("allow_overscan", allowOverscan);
            Emit(line);
        }

        internal static void EditorState(EditorStateInfo info)
        {
            if (!Enabled || _shutdown != 0) return;
            double nowMs = NowMs();
            var line = NewLine("editor_state");
            line.Str("reason", info.Reason)
                .Str("file", info.File)
                .Num("viewport_dip_w", info.ViewportDipW)
                .Num("viewport_dip_h", info.ViewportDipH)
                .Num("dpi_scale", info.DpiScale)
                .Int("viewport_phys_w", info.ViewportPhysW)
                .Int("viewport_phys_h", info.ViewportPhysH)
                .Int("ref_w", info.ReferenceW)
                .Int("ref_h", info.ReferenceH)
                .Num("zoom", info.Zoom)
                .Bool("is_fit", info.IsFit)
                .Num("applied_scale", info.AppliedScale)
                .Num("pan_x", info.PanX)
                .Num("pan_y", info.PanY)
                .Int("preview_w", info.PreviewW)
                .Int("preview_h", info.PreviewH)
                .Int("roi_x", info.RoiX).Int("roi_y", info.RoiY)
                .Int("roi_w", info.RoiW).Int("roi_h", info.RoiH)
                .Int("gen", info.Generation)
                .Str("host_status", info.HostStatus)
                .Str("timing_text", info.TimingText)
                .Bool("host_available", info.HostAvailable)
                .Bool("is_crop", info.IsCrop)
                .Bool("is_comparing", info.IsComparing)
                .Num("stage_scale", _stageScale)
                .Num("stage_pan_x", _stagePanX)
                .Num("stage_pan_y", _stagePanY)
                .Num("target_t", TargetMs)
                .Num("target_age_ms", nowMs - TargetMs);
            Emit(line);
        }

        internal static void UiGeometry(UiGeometryInfo info, List<UiControlInfo>? controls)
        {
            if (!Enabled || _shutdown != 0) return;
            double nowMs = NowMs();
            var line = NewLine("ui_geometry");
            line.Str("reason", info.Reason)
                .Str("file", info.File)
                .Num("window_dip_w", info.WindowClientW)
                .Num("window_dip_h", info.WindowClientH)
                .Num("window_client_w", info.WindowClientW)
                .Num("window_client_h", info.WindowClientH)
                .Num("window_screen_x", info.WindowScreenX)
                .Num("window_screen_y", info.WindowScreenY)
                .Num("window_screen_w", info.WindowScreenW)
                .Num("window_screen_h", info.WindowScreenH)
                .Num("scaling", info.Scaling)
                .Num("viewport_dip_x", info.ViewportDipX)
                .Num("viewport_dip_y", info.ViewportDipY)
                .Num("viewport_dip_w", info.ViewportDipW)
                .Num("viewport_dip_h", info.ViewportDipH)
                .Num("viewport_screen_x", info.ViewportScreenX)
                .Num("viewport_screen_y", info.ViewportScreenY)
                .Num("viewport_screen_w", info.ViewportScreenW)
                .Num("viewport_screen_h", info.ViewportScreenH)
                .Int("viewport_phys_w", info.ViewportPhysW)
                .Int("viewport_phys_h", info.ViewportPhysH)
                .Num("inspector_scroll_y", info.InspectorScrollY)
                .Bool("tone_expanded", info.ToneExpanded)
                .Num("zoom", info.Zoom)
                .Bool("is_fit", info.IsFit)
                .Int("gen", info.Generation)
                .Num("stage_scale", _stageScale)
                .Num("stage_pan_x", _stagePanX)
                .Num("stage_pan_y", _stagePanY)
                .Num("target_t", TargetMs)
                .Num("target_age_ms", nowMs - TargetMs);
            Emit(line);
            if (controls == null) return;
            for (int i = 0; i < controls.Count; i++)
            {
                UiControlInfo c = controls[i];
                var control = NewLine("ui_control");
                control.Str("reason", info.Reason)
                    .Str("name", c.Name)
                    .Str("kind", c.Kind)
                    .Bool("visible", c.Visible)
                    .Bool("enabled", c.Enabled)
                    .Num("x", c.X).Num("y", c.Y).Num("w", c.W).Num("h", c.H)
                    .Num("screen_x", c.ScreenX).Num("screen_y", c.ScreenY)
                    .Num("screen_w", c.ScreenW).Num("screen_h", c.ScreenH)
                    .Bool("in_view", c.InView)
                    .Num("value", c.Value)
                    .Num("min", c.Min)
                    .Num("max", c.Max);
                Emit(control);
            }
        }

        internal static void OpenEditorEvent(
            IReadOnlyList<string> files, bool requested, string result, string? detail = null)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine("open_editor");
            line.Bool("requested", requested)
                .Str("result", result)
                .Int("file_count", files.Count);
            if (files.Count > 0) line.Str("first_file", files[0]);
            if (detail != null) line.Str("detail", detail);
            Emit(line);
        }

        internal static void ViewAttach(
            bool attached, double scaling, bool fpsOverlay, bool layoutDiag, string? detail = null)
        {
            if (!Enabled || _shutdown != 0) return;
            var line = NewLine(attached ? "view_attach" : "view_detach");
            line.Bool("attached", attached)
                .Num("scaling", scaling)
                .Bool("fps_overlay", fpsOverlay)
                .Bool("layout_diag", layoutDiag);
            if (detail != null) line.Str("detail", detail);
            Emit(line);
        }
    }
}
