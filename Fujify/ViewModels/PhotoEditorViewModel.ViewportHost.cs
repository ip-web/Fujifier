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
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Common;
using Fujify.Diagnostics;
using Fujify.Services.PhotoEditor;
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.ViewModels
{
    /// <summary>
    /// V3: the GPU viewport host in the editor preview. Auto is the
    /// platform default on Windows x64; every other platform defaults to
    /// CPU. When CPU is effective nothing here runs. When enabled the whole
    /// view and the zoomed ROI ask the host first;
    /// a plan that says CPU, a refused create, a lost device or any
    /// render error returns no frame, the CPU preview draws the same
    /// generation and the status strip says why.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        private GreyCardViewportHost? _viewportHost;
        private bool _viewportHostResolved;
        // Stage 4c: developed sources survive image switches (the host does
        // not), so the previous/next filmstrip images can be warmed from it.
        private readonly ViewportSourceCache _viewportSourceCache = new();
        private string _viewportHostStatus = string.Empty;
        private string? _viewportHostCpuReason;
        private bool _viewportHostSuspended;
        private string _viewportHostSuspendedReason = "viewport suspended";
        private Action? _viewportRefreshRequester;
        private long _viewportEpoch;
        private readonly ViewportPresentationGate _viewportPresentationGate = new();

        /// <summary>The view installs its display-refresh pump here. While it
        /// is present, interactive host-drag requests are started from the
        /// refresh tick instead of a background loop; headless tests leave it
        /// null and keep the deterministic inline pump.</summary>
        internal void SetViewportRefreshRequester(Action? requester)
        {
            _viewportRefreshRequester = requester;
        }

        internal bool IsInteractiveViewportActive => _isExplicitSliderDrag;

        internal bool HasPendingViewportRefreshWork =>
            _isExplicitSliderDrag ||
            (_hostDragActive && (_hostDragDirty || _hostDragRunning));

        internal void ResetViewportPresentationEpoch()
        {
            _viewportEpoch++;
            _viewportPresentationGate.BeginEpoch(_viewportEpoch);
        }

        internal void OnViewportRefreshTick()
        {
            Interlocked.Increment(ref _hostDragTickCount);
            TaskCompletionSource<bool>? waiter;
            lock (_hostDragTickLock)
            {
                waiter = _hostDragTickWaiter;
                _hostDragTickWaiter = null;
            }
            waiter?.TrySetResult(true);
            if (!_isExplicitSliderDrag || !_hostDragActive || _hostDragRunning || !_hostDragDirty)
            {
                return;
            }
            StartHostDragLoopCore();
        }

        /// <summary>The host's path and its fallback, shown in the
        /// timing strip. Empty when the developer setting is off.</summary>
        public string ViewportHostStatus
        {
            get => _viewportHostStatus;
            private set
            {
                string old = _viewportHostStatus;
                if (SetProperty(ref _viewportHostStatus, value))
                {
                    if (ViewportDiagnostics.Enabled)
                    {
                        ViewportDiagnostics.StatusChange(
                            "host", old, value,
                            Interlocked.Read(ref _renderGeneration), SelectedPhoto?.FilePath);
                    }
                    OnPropertyChanged(nameof(HasViewportHostStatus));
                }
            }
        }

        public bool HasViewportHostStatus => !string.IsNullOrEmpty(_viewportHostStatus);

        internal GreyCardViewportHost? ViewportHostForTests => _viewportHost;
        internal ViewportSourceCache ViewportSourceCacheForTests => _viewportSourceCache;

        private bool EnsureViewportHost()
        {
            if (_viewportHostResolved) return _viewportHost != null;
            _viewportHostResolved = true;

            ViewportHostOptions options = ViewportHostOptions.Resolve(_settingsService?.Settings);
            if (!options.Enabled)
            {
                _viewportHostCpuReason = options.FromEnvironment
                    ? "disabled by FUJIFY_VIEWPORT_HOST"
                    : "selected in settings";
                return false;
            }
            if (ViewportSessionSafety.Shared.IsTripped)
            {
                _viewportHostCpuReason = ViewportSessionSafety.CpuReason;
                return false;
            }

            GreyCardViewportHost? host = GreyCardViewportHost.TryCreate(
                _renderEngineSeam, _settingsService?.Settings,
                sourceCache: _viewportSourceCache);
            if (host == null)
            {
                _viewportHostCpuReason = "GreyCard engine unavailable";
                return false;
            }

            _viewportHost = host;
            Action<HistogramData, ulong, ViewportHostRole> handler =
                (histogram, generation, role) =>
                    OnViewportHistogramReady(host, histogram, generation, role);
            _viewportHistogramHandler = handler;
            host.HistogramReady += handler;
            _viewportHostCpuReason = null;
            return true;
        }

        private void SetViewportHostStatus(string text)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                ViewportHostStatus = text;
            }
            else
            {
                UiDispatch.Post(() => ViewportHostStatus = text);
            }
        }

        /// <summary>Release the native device deterministically: the
        /// editor closed, the image changed or the mode switched. Returns the
        /// teardown task so a caller that owns the source image can release it
        /// only after the viewport device is gone; the view detach ignores it.</summary>
        public Task DisposeViewportHost()
        {
            CancelIdleWarm(abortHostWarm: true);
            GreyCardViewportHost? host = _viewportHost;
            _viewportHost = null;
            _viewportHostResolved = false;
            _viewportHostCpuReason = null;
            if (host == null) return Task.CompletedTask;
            if (_viewportHistogramHandler != null)
            {
                host.HistogramReady -= _viewportHistogramHandler;
                _viewportHistogramHandler = null;
            }
            host.Dispose();
            return host.TeardownTask;
        }

        /// <summary>One histogram from the viewport host's worker. The frame
        /// it is of has already been posted, so this only updates the display
        /// a frame later. Bins from a host the editor has left are dropped;
        /// during a drag a slightly older frame's bins are still the newest
        /// ones made and replace the capped reuse.</summary>
        private void OnViewportHistogramReady(
            GreyCardViewportHost host,
            HistogramData histogram, ulong generation, ViewportHostRole role)
        {
            Points histL = BuildHistogramPolygon(histogram.Luma);
            Points histR = BuildHistogramPolygon(histogram.R);
            Points histG = BuildHistogramPolygon(histogram.G);
            Points histB = BuildHistogramPolygon(histogram.B);
            UiDispatch.Post(() =>
            {
                if (!ReferenceEquals(_viewportHost, host))
                {
                    return;
                }
                // The worker is FIFO, but "newest queued" is not necessarily
                // the current view: a superseded frame's bins must never
                // overwrite a newer frame's. Generations only go forward, so
                // an older event is dropped.
                if (generation < _lastHistogramGeneration)
                {
                    return;
                }
                _lastHistogramGeneration = generation;
                HistLumaPoints = histL;
                HistRedPoints = histR;
                HistGreenPoints = histG;
                HistBluePoints = histB;
                // The fit frame cache is what a zoom-out shows: its
                // histogram is only replaced when it is the same frame's,
                // so a later view's bins never land in it.
                if (role == ViewportHostRole.Fit && _fitFrameKey != null &&
                    generation == (ulong)Interlocked.Read(ref _renderGeneration))
                {
                    _fitFrameHistL = histL;
                    _fitFrameHistR = histR;
                    _fitFrameHistG = histG;
                    _fitFrameHistB = histB;
                }
            });
        }

        private Action<HistogramData, ulong, ViewportHostRole>? _viewportHistogramHandler;
        private ulong _lastHistogramGeneration;

        public void SuspendViewportHost(string reason = "viewport suspended")
        {
            CancelIdleWarm(abortHostWarm: true);
            string nextReason = string.IsNullOrWhiteSpace(reason)
                ? "viewport suspended"
                : reason;
            if (_viewportHostSuspended && _viewportHostSuspendedReason == nextReason)
            {
                return;
            }
            _viewportHostSuspended = true;
            _viewportHostSuspendedReason = nextReason;
            _viewportHost?.Suspend();
        }

        public void ResumeViewportHost()
        {
            if (!_viewportHostSuspended) return;
            _viewportHostSuspended = false;
            _viewportHostSuspendedReason = "viewport suspended";
            _viewportHost?.Resume();
            NoteIdleWarmActivity(abortHostWarm: false);
            if (SelectedPhoto != null && !_suppressRender && !IsDecoding)
            {
                ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
            }
        }

        private readonly record struct ViewportHostAttempt(
            PreviewFrame? Frame, bool Superseded, string? Fallback,
            bool Warming = false, ViewportHostRequest? WarmRequest = null,
            GreyCardViewportHost? Host = null);

        private int _viewportWarmWaiterActive;

        /// <summary>Warm the viewport the CPU fallback just covered. The
        /// editor calls this only after the CPU frame is in hand, so the
        /// first zoom never waits for the GPU develop; when the warm
        /// completes a settle render draws the GPU frame.</summary>
        private void WarmViewportInBackground(
            GreyCardViewportHost host, ViewportHostRequest request,
            bool refineViewOnly = false)
        {
            host.WarmInBackground(request);
            if (Interlocked.CompareExchange(ref _viewportWarmWaiterActive, 1, 0) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await host.WaitForWarmAsync().ConfigureAwait(false);
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _viewportWarmWaiterActive, 0);
                }
                UiDispatch.Post(() =>
                {
                    if (!ReferenceEquals(_viewportHost, host) || _viewportHostSuspended ||
                        SelectedPhoto == null || IsDecoding || _suppressRender || _isExplicitSliderDrag)
                    {
                        return;
                    }
                    if (refineViewOnly)
                    {
                        // A pan only needs the current view refined; a whole
                        // settle would supersede the in-flight pan frame.
                        ScheduleZoomedRegionRefreshIfNeeded();
                        return;
                    }
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                });
            });
        }

        /// <summary>The whole view is the editing picture scaled to the
        /// physical viewport long edge, as the CPU whole-image target is,
        /// drawn 1:1 at the centre.</summary>
        internal static void WholeHostView(
            int sourceWidth, int sourceHeight, int viewportWidth, int viewportHeight,
            out int targetWidth, out int targetHeight, out float zoom)
        {
            int viewportLong = Math.Max(viewportWidth, viewportHeight);
            if (viewportLong <= 100) viewportLong = 1600;
            int longEdge = Math.Min(viewportLong, Math.Max(1, Math.Max(sourceWidth, sourceHeight)));
            double scale = longEdge / (double)Math.Max(1, Math.Max(sourceWidth, sourceHeight));
            targetWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
            targetHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
            zoom = (float)(targetWidth / (double)Math.Max(1, sourceWidth));
        }

        /// <summary>The zoomed view is the ROI the CPU region render
        /// would ask for, at the viewport's pixel cap, with the source
        /// centre at the ROI's centre.</summary>
        private void RoiHostView(
            int roiWidth, int roiHeight,
            out int targetWidth, out int targetHeight, out float zoom)
        {
            int viewportWidth, viewportHeight;
            lock (_ctsLock)
            {
                viewportWidth = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                viewportHeight = _viewportPhysH > 100 ? _viewportPhysH : 1000;
            }

            int dstWidth = Math.Max(1, roiWidth);
            int dstHeight = Math.Max(1, roiHeight);
            long maxTargetPixels = (long)(viewportWidth * 1.25) * (long)(viewportHeight * 1.25);
            if ((long)roiWidth * roiHeight > Math.Max(maxTargetPixels, 1_800_000L) &&
                (roiWidth > viewportWidth || roiHeight > viewportHeight))
            {
                double scale = Math.Min(viewportWidth * 1.20 / roiWidth, viewportHeight * 1.20 / roiHeight);
                if (scale < 0.85)
                {
                    dstWidth = Math.Max(32, (int)Math.Round(roiWidth * scale));
                    dstHeight = Math.Max(32, (int)Math.Round(roiHeight * scale));
                }
            }
            dstWidth = Math.Min(dstWidth, Math.Max(1, roiWidth));
            dstHeight = Math.Min(dstHeight, Math.Max(1, roiHeight));

            targetWidth = dstWidth;
            targetHeight = dstHeight;
            zoom = dstWidth / (float)Math.Max(1, roiWidth);
        }

        internal static string? CpuGateReason(
            bool isGreyCardImage,
            bool compareOriginal,
            bool isCropMode,
            bool beforeAfter,
            EditorViewportMode viewportMode,
            bool hasOverlayMask,
            bool visualizePointColor,
            bool visualizeSpots,
            bool geometryIsIdentity,
            bool hasMaskModifications,
            bool hasRetouchOrLensBlur)
        {
            if (!isGreyCardImage) return "GreyCard image required";
            if (isCropMode) return "crop active";
            if (compareOriginal) return "compare original";
            if (beforeAfter) return "before/after view";
            if (viewportMode != EditorViewportMode.Loupe)
            {
                return viewportMode switch
                {
                    EditorViewportMode.Compare => "compare view",
                    EditorViewportMode.Reference => "reference view",
                    EditorViewportMode.Survey => "survey view",
                    _ => "alternate viewport mode"
                };
            }
            if (hasOverlayMask) return "mask overlay";
            if (visualizePointColor) return "point colour preview";
            if (visualizeSpots) return "spot overlay";
            if (!geometryIsIdentity) return "geometry active";
            if (hasMaskModifications) return "masks";
            if (hasRetouchOrLensBlur) return "retouch or lens blur";
            return null;
        }

        private string? ViewportHostCpuReason(
            IOpenImage? image,
            RawEditParameters edit,
            bool compare,
            string? overlayMaskId,
            PointColorTarget? visualizePointColor,
            bool visualizeSpots)
        {
            if (_viewportHostSuspended) return _viewportHostSuspendedReason;
            if (_viewportHost == null) return _viewportHostCpuReason ?? "GPU viewport unavailable";
            return CpuGateReason(
                image is GreyCardOpenImage,
                compare,
                IsCropMode,
                IsBeforeAfterActive,
                ViewportMode,
                overlayMaskId != null,
                visualizePointColor != null,
                visualizeSpots,
                GreyCardViewportHost.GeometryIsIdentity(edit),
                edit.HasAnyMaskModifications,
                edit.HasRetouchOrLensBlurModifications);
        }

        private async Task<ViewportHostAttempt> RenderViewportHostAsync(
            GreyCardOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            int targetWidth,
            int targetHeight,
            float zoom,
            float centerX,
            float centerY,
            ulong generation,
            CancellationToken ct,
            ViewportHostRole role = ViewportHostRole.Fit,
            bool viewOnly = false)
        {
            GreyCardViewportHost host = _viewportHost!;
            ViewportHostRequest request = BuildHostRequest(
                image, edit, baseLiftEv, targetWidth, targetHeight, zoom,
                centerX, centerY, generation, role, interactive: false);
            if (ViewportDiagnostics.Enabled)
            {
                bool isRoi = role == ViewportHostRole.Roi;
                var physical = ViewportPhysicalSizeForDiag;
                var roi = ViewportRoiForDiag;
                ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                {
                    Generation = generation,
                    Path = isRoi ? ViewportDiagPaths.GpuHostRoi : ViewportDiagPaths.GpuHostFit,
                    Role = isRoi ? "roi" : "fit",
                    Interactive = false,
                    ViewOnly = viewOnly,
                    TargetWidth = request.TargetWidth,
                    TargetHeight = request.TargetHeight,
                    Zoom = request.Zoom,
                    CenterX = request.CenterX,
                    CenterY = request.CenterY,
                    RoiX = isRoi ? roi.X : 0,
                    RoiY = isRoi ? roi.Y : 0,
                    RoiW = isRoi ? roi.Width : 0,
                    RoiH = isRoi ? roi.Height : 0,
                    SourceWidth = request.SourceWidth,
                    SourceHeight = request.SourceHeight,
                    ViewportWidth = physical.Width,
                    ViewportHeight = physical.Height
                });
            }
            ViewportHostResult result = await host.RenderAsync(request, ct).ConfigureAwait(false);
            if (result.Superseded)
            {
                return new ViewportHostAttempt(null, true, null);
            }
            if (result.Frame != null)
            {
                SetViewportHostStatus(result.Status);
                return new ViewportHostAttempt(result.Frame, false, null, Host: host);
            }
            string reason = result.FallbackReason ?? "the viewport is unavailable";
            SetViewportHostStatus(result.Status);
            return new ViewportHostAttempt(
                null, false, reason, result.Warming, result.Warming ? request : null, host);
        }

        private ViewportHostRequest BuildHostRequest(
            GreyCardOpenImage image,
            RawEditParameters edit,
            float baseLiftEv,
            int targetWidth,
            int targetHeight,
            float zoom,
            float centerX,
            float centerY,
            ulong generation,
            ViewportHostRole role,
            bool interactive)
        {
            string identity = string.Create(
                CultureInfo.InvariantCulture,
                $"{_activeDecodedPath}|{image.Handle.ToInt64()}");
            return new ViewportHostRequest(
                image.Handle, identity,
                image.Metadata.DisplayWidth, image.Metadata.DisplayHeight,
                edit, baseLiftEv, targetWidth, targetHeight, zoom, centerX, centerY,
                generation, role, _activeDecodedPath, interactive);
        }

        // ---- Finish-only drags on the viewport host ---------------------
        //
        // A slider drag normally goes to the CPU draft loop, which develops
        // the whole picture for every frame. When the changed controls are
        // finish-only (the host's DevelopKey is unchanged) the host can draw
        // the same frame from its warm source, so the drag is routed there:
        // one request in flight, a dirty flag for the latest edit, and the
        // CPU draft only when the host refuses or cannot follow the change.

        private RawEditParameters? _hostDragReferenceEdit;
        private volatile bool _hostDragActive;
        private volatile bool _hostDragDirty;
        private volatile bool _hostDragRunning;
        private bool _hostDragUsed;
        private CancellationTokenSource? _hostDragCts;
        private volatile Task? _hostDragTask;
        private volatile string? _interactiveCpuReason;
        private long _hostDragTickCount;
        private readonly object _hostDragTickLock = new();
        private TaskCompletionSource<bool>? _hostDragTickWaiter;
        private long _lastHostDragChromeTicks;
        private long _latestCompletedHostDragGeneration = long.MinValue;

        internal bool HostDragActiveForTests => _hostDragActive;
        internal bool HostDragUsedForTests => _hostDragUsed;
        internal Task? HostDragTaskForTests => _hostDragTask;
        internal string? InteractiveCpuReasonForTests => _interactiveCpuReason;

        /// <summary>The clamped ROI rect of the last host drag frame that was
        /// posted: the overlay and the drawn pixels describe the same source
        /// region. Null until a host ROI frame has been shown.</summary>
        internal (int X, int Y, int Width, int Height)? LastHostDragRoiForTests { get; private set; }

        /// <summary>Starts a drag: the reference edit every frame is
        /// classified against, and a clean host-drag state.</summary>
        private void BeginHostDragTracking()
        {
            _hostDragReferenceEdit = SelectedPhoto?.EditParameters.Clone();
            _hostDragUsed = false;
            _hostDragDirty = false;
            _hostDragActive = true;
            Interlocked.Exchange(ref _lastHostDragChromeTicks, 0);
            Interlocked.Exchange(ref _hostDragTickCount, 0);
            Interlocked.Exchange(ref _latestCompletedHostDragGeneration, long.MinValue);
            lock (_hostDragTickLock)
            {
                _hostDragTickWaiter = null;
            }
        }

        /// <summary>Ends a drag: no more host drag requests are submitted,
        /// and an in-flight one is cancelled (the settle request that
        /// follows supersedes it anyway).</summary>
        private void EndHostDragTracking()
        {
            _hostDragActive = false;
            _hostDragDirty = false;
            _hostDragReferenceEdit = null;
            CancellationTokenSource? cts;
            lock (_ctsLock)
            {
                cts = _hostDragCts;
                _hostDragCts = null;
            }
            try { cts?.Cancel(); } catch { }
        }

        /// <summary>Decides whether one interactive frame can be drawn by the
        /// host. Returns false with <see cref="_interactiveCpuReason"/> set to
        /// the reason the CPU draft is used instead.</summary>
        private bool TryScheduleHostDragFrame()
        {
            if (!_isExplicitSliderDrag || _suppressRender || SelectedPhoto == null)
            {
                return false;
            }
            if (!EnsureViewportHost() || _viewportHost == null)
            {
                _interactiveCpuReason = _viewportHostCpuReason ?? "GPU viewport unavailable";
                return false;
            }

            EditorPhotoItem photo = SelectedPhoto;
            RawEditParameters edit = photo.EditParameters;
            _hostDragReferenceEdit ??= edit.Clone();
            ViewportEditStage stage = ViewportStageClassifier.Classify(_hostDragReferenceEdit, edit);
            bool finishCompatible = GreyCardViewportHost.FinishIsGpuCompatible(edit);
            string? gate = HostViewGateReason(edit);
            if (!ViewportStageClassifier.ShouldRouteInteractiveFrameToHost(
                    stage, hostAvailable: true, finishCompatible, gate))
            {
                _interactiveCpuReason = stage == ViewportEditStage.DevelopAffecting
                    ? "develop-affecting control"
                    : !finishCompatible
                        ? "dynamic-range shoulder, camera calibration or point colour"
                        : gate ?? "the viewport is unavailable";
                return false;
            }

            _interactiveCpuReason = null;
            _hostDragUsed = true;
            ScheduleHostDragFrame();
            return true;
        }

        /// <summary>Everything that keeps a frame on the CPU preview, for the
        /// view the drag is currently in.</summary>
        private string? HostViewGateReason(RawEditParameters edit)
        {
            if (_viewportHostSuspended) return _viewportHostSuspendedReason;
            bool zoomed = TryGetZoomRoi(out _, out _, out _, out _);
            IOpenImage? image = zoomed ? _activeSeamFullImage : _activeSeamDisplayImage;
            if (image == null) return "no open image";
            string? gate = ViewportHostCpuReason(
                image, edit, IsComparingOriginal, GetActiveMaskOverlayId(),
                GetVisualizePointColorTarget(), false);
            if (gate != null) return gate;
            if (zoomed)
            {
                // The host develops its source at the open image's display
                // size, so a true 100 % view (full-resolution ROI) needs a
                // full-resolution develop the ABI does not expose.
                if (_activeSeamFullImage is not GreyCardOpenImage greyFull ||
                    greyFull.Width != _activeFullRaw!.Width)
                {
                    return "full-resolution GreyCard image unavailable";
                }
                return null;
            }
            if (ReferenceEquals(GetEffectiveDisplayRaw(), _activeFullRaw))
            {
                return "full-resolution fit uses CPU";
            }
            return image is GreyCardOpenImage ? null : "GreyCard image required";
        }

        /// <summary>Whether the host can draw the current view: it exists,
        /// the image is a GreyCard open and no view/edit gate refuses it.
        /// Used by the pan path to choose an exact host frame over a CPU
        /// overscan render.</summary>
        private bool CanDrawCurrentViewThroughHost(EditorPhotoItem photo)
        {
            if (!EnsureViewportHost() || _viewportHost == null)
            {
                return false;
            }
            return HostViewGateReason(photo.EditParameters) == null;
        }

        private bool TryGetZoomRoi(out int x, out int y, out int width, out int height)
        {
            x = y = width = height = 0;
            if (IsFitZoom || IsCropMode || !IsFullResolutionPreview || _activeFullRaw == null)
            {
                return false;
            }
            lock (_ctsLock)
            {
                x = _roiPxX;
                y = _roiPxY;
                width = _roiPxW;
                height = _roiPxH;
            }
            return width > 8 && height > 8 &&
                ((double)width * height) < (_activeFullRaw.Width * (double)_activeFullRaw.Height * 0.72);
        }

        private void ScheduleHostDragFrame()
        {
            _hostDragDirty = true;
            if (_hostDragRunning) return;
            StartHostDragLoopCore();
        }

        private void StartHostDragLoopCore()
        {
            if (_hostDragRunning) return;
            _hostDragRunning = true;
            var cts = new CancellationTokenSource();
            lock (_ctsLock)
            {
                _hostDragCts = cts;
            }
            _hostDragTask = Task.Run(() => RunHostDragLoopAsync(cts));
        }

        private async Task WaitForHostDragTickAsync(CancellationToken ct)
        {
            TaskCompletionSource<bool> waiter;
            lock (_hostDragTickLock)
            {
                _hostDragTickWaiter = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                waiter = _hostDragTickWaiter;
            }
            await waiter.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        /// <summary>One request in flight at a time; a frame that arrives
        /// while one is running only marks the loop dirty, so the next
        /// iteration submits the latest edit and no queue can grow.</summary>
        private async Task RunHostDragLoopAsync(CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    _hostDragDirty = false;
                    if (!_hostDragActive || _suppressRender || SelectedPhoto == null)
                    {
                        break;
                    }
                    if (!TryBuildHostDragRequest(
                            out ViewportHostRequest request, out bool roiBitmap,
                            out (int X, int Y, int Width, int Height) roiRect,
                            out EditorPhotoItem? photo, out long generation))
                    {
                        break;
                    }
                    GreyCardViewportHost? host = _viewportHost;
                    if (host == null)
                    {
                        break;
                    }

                    long start = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (ViewportDiagnostics.Enabled)
                    {
                        bool isRoiRequest = request.Role == ViewportHostRole.Roi;
                        var physical = ViewportPhysicalSizeForDiag;
                        ViewportDiagnostics.RenderRequest(new RenderRequestInfo
                        {
                            Generation = request.Generation,
                            Path = isRoiRequest ? ViewportDiagPaths.GpuHostDragRoi : ViewportDiagPaths.GpuHostDragFit,
                            Role = isRoiRequest ? "roi" : "fit",
                            Interactive = true,
                            TargetWidth = request.TargetWidth,
                            TargetHeight = request.TargetHeight,
                            Zoom = request.Zoom,
                            CenterX = request.CenterX,
                            CenterY = request.CenterY,
                            RoiX = roiBitmap ? roiRect.X : 0,
                            RoiY = roiBitmap ? roiRect.Y : 0,
                            RoiW = roiBitmap ? roiRect.Width : 0,
                            RoiH = roiBitmap ? roiRect.Height : 0,
                            SourceWidth = request.SourceWidth,
                            SourceHeight = request.SourceHeight,
                            ViewportWidth = physical.Width,
                            ViewportHeight = physical.Height,
                            Note = "interactive_host_drag"
                        });
                    }
                    ViewportHostResult result;
                    try
                    {
                        result = await host.RenderAsync(request, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    double elapsedMs =
                        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                        System.Diagnostics.Stopwatch.Frequency;

                    if (result.Superseded)
                    {
                        if (!_hostDragDirty) break;
                        continue;
                    }
                    SetViewportHostStatus(result.Status);
                    if (result.Frame != null)
                    {
                        double diagReadyMs = ViewportDiagnostics.Enabled ? ViewportDiagnostics.NowMs() : 0;
                        PostHostDragFrame(
                            host, result.Frame, roiBitmap, roiRect, photo!, generation, elapsedMs, diagReadyMs);
                        if (!_hostDragDirty) break;
                        continue;
                    }
                    if (result.Warming)
                    {
                        WarmViewportInBackground(host, request);
                        // The frame is the warm's own target: wait for it in
                        // the background instead of dropping to a slow CPU
                        // draft, then draw the latest edit. The UI thread is
                        // not blocked; it keeps the last frame meanwhile.
                        try
                        {
                            await host.WaitForWarmAsync().WaitAsync(ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        if (ct.IsCancellationRequested)
                        {
                            break;
                        }
                        _hostDragDirty = true;
                        continue;
                    }
                    // The host refuses this frame (a failure or a gate): the
                    // CPU draft loop draws it while the status says why.
                    _interactiveCpuReason = result.FallbackReason ?? "the viewport is unavailable";
                    ScheduleInteractiveDraftRender();
                    break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[PhotoEditor] host drag frame failed: {ex.Message}");
            }
            finally
            {
                lock (_ctsLock)
                {
                    if (ReferenceEquals(_hostDragCts, cts))
                    {
                        _hostDragCts = null;
                    }
                }
                cts.Dispose();
                _hostDragRunning = false;
                if (_hostDragDirty && _hostDragActive)
                {
                    ScheduleHostDragFrame();
                }
            }
        }

        private bool TryBuildHostDragRequest(
            out ViewportHostRequest request,
            out bool roiBitmap,
            out (int X, int Y, int Width, int Height) roiRect,
            out EditorPhotoItem? photo,
            out long generation)
        {
            request = null!;
            roiBitmap = false;
            roiRect = default;
            photo = null;
            generation = 0;
            EditorPhotoItem? item = SelectedPhoto;
            if (item == null ||
                !string.Equals(_activeDecodedPath, item.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int viewportWidth, viewportHeight;
            lock (_ctsLock)
            {
                viewportWidth = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                viewportHeight = _viewportPhysH > 100 ? _viewportPhysH : 1000;
            }
            long gen = Interlocked.Read(ref _renderGeneration);
            RawEditParameters edit = item.EditParameters.Clone();
            float baseLift = item.BaseLiftEv;

            if (TryGetZoomRoi(out int roiX, out int roiY, out int roiW, out int roiH))
            {
                if (_activeSeamFullImage is not GreyCardOpenImage greyFull ||
                    greyFull.Width != _activeFullRaw!.Width)
                {
                    return false;
                }
                // The same clamp the settle path applies (RenderRegionPreviewAsync):
                // the overlay rect and the drawn frame must describe the same
                // source region.
                int x0 = Math.Clamp(roiX, 0, Math.Max(0, _activeFullRaw.Width - 1));
                int y0 = Math.Clamp(roiY, 0, Math.Max(0, _activeFullRaw.Height - 1));
                int wOut = Math.Clamp(roiW, 1, _activeFullRaw.Width - x0);
                int hOut = Math.Clamp(roiH, 1, _activeFullRaw.Height - y0);
                RoiHostView(wOut, hOut, out int targetWidth, out int targetHeight, out float zoom);
                request = BuildHostRequest(
                    greyFull, edit, baseLift, targetWidth, targetHeight, zoom,
                    x0 + wOut / 2f, y0 + hOut / 2f, (ulong)gen,
                    ViewportHostRole.Roi, interactive: true);
                roiBitmap = true;
                roiRect = (x0, y0, wOut, hOut);
            }
            else
            {
                if (ReferenceEquals(GetEffectiveDisplayRaw(), _activeFullRaw) ||
                    _activeSeamDisplayImage is not GreyCardOpenImage greyFit)
                {
                    return false;
                }
                WholeHostView(
                    greyFit.Metadata.DisplayWidth, greyFit.Metadata.DisplayHeight,
                    viewportWidth, viewportHeight,
                    out int targetWidth, out int targetHeight, out float zoom);
                request = BuildHostRequest(
                    greyFit, edit, baseLift, targetWidth, targetHeight, zoom,
                    greyFit.Metadata.DisplayWidth / 2f,
                    greyFit.Metadata.DisplayHeight / 2f, (ulong)gen,
                    ViewportHostRole.Fit, interactive: true);
            }
            photo = item;
            generation = gen;
            return true;
        }

        private void PostHostDragFrame(
            GreyCardViewportHost host, PreviewFrame frame, bool roiBitmap,
            (int X, int Y, int Width, int Height) roiRect, EditorPhotoItem photo,
            long generation, double elapsedMs, double readyAtMs)
        {
            RenderedPhotoResult rendered = frame.ToRenderedPhotoResult();
            // Histogram polygons/scope/status are heavy and are not visible
            // per-frame while dragging: update them at most ten times a second
            // during the gesture and once more for the last frame. The settle
            // that follows always updates them exactly.
            long nowTicks = Environment.TickCount64;
            long previousChrome = Interlocked.Read(ref _lastHostDragChromeTicks);
            bool updateChrome = !_hostDragActive || previousChrome == 0 ||
                                nowTicks - previousChrome >= 100;
            Points? histL = null, histR = null, histG = null, histB = null;
            if (updateChrome)
            {
                histL = BuildHistogramPolygon(rendered.HistLuma);
                histR = BuildHistogramPolygon(rendered.HistR);
                histG = BuildHistogramPolygon(rendered.HistG);
                histB = BuildHistogramPolygon(rendered.HistB);
                Interlocked.Exchange(ref _lastHostDragChromeTicks, nowTicks);
            }
            int ms = (int)Math.Round(elapsedMs);
            ViewportHostRole role = roiBitmap ? ViewportHostRole.Roi : ViewportHostRole.Fit;
            // Keep only the newest completed frame among those waiting for
            // the UI thread. Older queued callbacks skip the bitmap copy and
            // release their buffer immediately; this prevents a burst of
            // stale applies between two render passes (which made the slider
            // thumb and the image stutter once every frame was accepted).
            Interlocked.Exchange(ref _latestCompletedHostDragGeneration, generation);
            FrameApplyContext diagApply = default;
            if (ViewportDiagnostics.Enabled)
            {
                diagApply = new FrameApplyContext(
                    (ulong)generation,
                    roiBitmap ? ViewportDiagPaths.GpuHostDragRoi : ViewportDiagPaths.GpuHostDragFit,
                    roiBitmap ? "roi" : "fit",
                    frame.Width, frame.Height, readyAtMs, true, "gpu_host");
            }
            UiDispatch.PostFrame(() =>
            {
                if (generation < Volatile.Read(ref _latestCompletedHostDragGeneration))
                {
                    ViewportDiagnostics.MarkApplyDropped("superseded_completed");
                    host.ReleaseFrame(frame, interactive: true, role);
                    return;
                }
                // An interactive tick bumps the content generation before the
                // frame completes; that is expected. Accept the newest completed
                // frame instead of discarding it, and let a newer presentation
                // (a later drag frame or the settle) supersede it monotonically.
                if (SelectedPhoto != photo ||
                    !_viewportPresentationGate.TryAccept(
                        Volatile.Read(ref _viewportEpoch), generation))
                {
                    ViewportDiagnostics.MarkApplyDropped("stale_generation");
                    host.ReleaseFrame(frame, interactive: true, role);
                    return;
                }
                long diagBmpStart = ViewportDiagnostics.BeginBitmapWrite();
                WriteableBitmap bitmap = GetOrCreateDragWriteableBitmap(rendered);
                ViewportDiagnostics.EndBitmapWrite(diagBmpStart);
                if (roiBitmap)
                {
                    RoiLeft = roiRect.X;
                    RoiTop = roiRect.Y;
                    RoiWidth = roiRect.Width;
                    RoiHeight = roiRect.Height;
                    LastHostDragRoiForTests = roiRect;
                    RoiPreviewBitmap = bitmap;
                }
                else
                {
                    PreviewBitmap = bitmap;
                    RoiPreviewBitmap = null;
                }
                if (ViewportDiagnostics.Enabled)
                {
                    ViewportDiagnostics.NoteApplyDisplay(CreateApplyDisplayInfo(
                        roiBitmap ? "roi" : "fit",
                        roiBitmap ? roiRect.X : 0, roiBitmap ? roiRect.Y : 0,
                        roiBitmap ? roiRect.Width : 0, roiBitmap ? roiRect.Height : 0,
                        frame.Width, frame.Height));
                }
                if (histL != null && histR != null && histG != null && histB != null)
                {
                    HistLumaPoints = histL;
                    HistRedPoints = histR;
                    HistGreenPoints = histG;
                    HistBluePoints = histB;
                    UpdateScopeSourceThrottled(rendered, interactive: true);
                }
                // The bytes are in the bitmap (and the scope source, if it
                // kept them): the frame buffer can go back, and its exact
                // histogram is made from it off this thread.
                host.ReleaseFrame(frame, interactive: true, role);
                if (updateChrome)
                {
                    RenderTimingText = $"{ActiveFilmName} • GPU viewport {ms} ms";
                }
            }, diagApply);
        }
    }
}
