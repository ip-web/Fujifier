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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Fujify.Common;
using Fujify.Diagnostics;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Part 4a: the speculative viewport warm that follows a settled edit or
    /// view. After <see cref="ViewportWarmPolicy.IdleDelayMs"/> of quiet the
    /// editor warms both host slots (the reduced fit source and the existing
    /// full-resolution ROI source) and draws the fit view into a cache keyed
    /// by the whole edit, so zooming out shows a current frame instantly.
    /// Every interaction cancels the pending warm; the warm itself runs on a
    /// background task and only assigns UI bitmaps through the dispatcher.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        private CancellationTokenSource? _idleWarmCts;
        private Task? _idleWarmTask;
        private long _idleWarmActivityTicks;
        private int _idleWarmRuns;
        private int _idleWarmSkips;
        private int _idleWarmRunning;
        private long _neighborPrefetchTouches;

        // The last fit-view frame and the exact state it was drawn for. The
        // bitmap is an owner like the preview: the retiree never releases it
        // while the cache holds it.
        private WriteableBitmap? _fitFrameBitmap;
        private string? _fitFrameKey;
        private Points _fitFrameHistL = new();
        private Points _fitFrameHistR = new();
        private Points _fitFrameHistG = new();
        private Points _fitFrameHistB = new();

        internal const int IdleWarmDelayMs = ViewportWarmPolicy.IdleDelayMs;

        internal bool IsIdleWarmPendingForTests
        {
            get
            {
                CancellationTokenSource? cts = Volatile.Read(ref _idleWarmCts);
                return cts is { IsCancellationRequested: false };
            }
        }

        internal Task? IdleWarmTaskForTests => _idleWarmTask;
        internal int IdleWarmRunsForTests => Volatile.Read(ref _idleWarmRuns);
        internal int IdleWarmSkipsForTests => Volatile.Read(ref _idleWarmSkips);
        internal long NeighborPrefetchTouchesForTests =>
            Interlocked.Read(ref _neighborPrefetchTouches);
        internal string? FitFrameKeyForTests => _fitFrameKey;
        internal WriteableBitmap? FitFrameBitmapForTests => _fitFrameBitmap;

        /// <summary>True when the cached fit frame was drawn for the current
        /// image, edit, base exposure and viewport. A false value is the
        /// "stale" state: the next zoom-out re-renders instead of showing it.</summary>
        internal bool IsFitFrameCacheValidForTests => IsFitFrameCacheValid(CurrentFitFrameKey());

        private bool IsFitFrameCacheValid(string? key) =>
            key != null && _fitFrameBitmap != null &&
            string.Equals(_fitFrameKey, key, StringComparison.Ordinal);

        private string? CurrentFitFrameKey()
        {
            EditorPhotoItem? photo = SelectedPhoto;
            string? imageKey = _activeDecodedPath;
            if (photo == null || string.IsNullOrEmpty(imageKey))
            {
                return null;
            }
            int viewportWidth, viewportHeight;
            lock (_ctsLock)
            {
                // The same default the fit render uses before the view has
                // measured itself, so a frame drawn then still matches.
                viewportWidth = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                viewportHeight = _viewportPhysH > 100 ? _viewportPhysH : 1000;
            }
            return ViewportWarmPolicy.FitFrameKey(
                imageKey!, photo.EditParameters, photo.BaseLiftEv,
                viewportWidth, viewportHeight, FitDisplayStateKey());
        }

        /// <summary>
        /// Everything besides the edit and the viewport size that changes the
        /// fit bitmap: a mask overlay, the point-colour preview, compare,
        /// before/after and crop. The same values are captured when a frame is
        /// rendered and compared when it is stored or applied, so a cached
        /// frame can never be shown for a different overlay.
        /// </summary>
        private string FitDisplayStateKey()
        {
            bool compare = IsComparingOriginal;
            return ViewportWarmPolicy.DisplayStateKey(
                compare,
                compare ? null : GetActiveMaskOverlayId(),
                compare ? null : GetVisualizePointColorTarget(),
                MaskOverlayStyleMode,
                IsBeforeAfterActive,
                IsCropMode);
        }

        /// <summary>
        /// Records editor activity for the idle timer. <paramref name="abortHostWarm"/>
        /// is set when the activity makes the warm in flight obsolete (an edit,
        /// a selection, a suspend, a teardown); a pan or a zoom only restarts
        /// the quiet period, because the warm source is what makes that
        /// interaction fast.
        /// </summary>
        private void NoteIdleWarmActivity(bool abortHostWarm)
        {
            MarkInteraction();
            if (abortHostWarm)
            {
                CancellationTokenSource? cts = Interlocked.Exchange(ref _idleWarmCts, null);
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                }
                _viewportHost?.CancelWarm();
            }
            ScheduleIdleWarm();
        }

        private void MarkInteraction() =>
            Interlocked.Exchange(ref _idleWarmActivityTicks, Environment.TickCount64);

        /// <summary>Starts the quiet-period timer unless one is already
        /// pending. The timer re-checks the activity timestamp when it fires,
        /// so a continuous pan keeps pushing the warm out without creating a
        /// task per pointer move.</summary>
        private void ScheduleIdleWarm()
        {
            if (IsDisposed)
            {
                return;
            }
            if (Volatile.Read(ref _idleWarmCts) is { IsCancellationRequested: false })
            {
                return;
            }
            var next = new CancellationTokenSource();
            if (Interlocked.CompareExchange(ref _idleWarmCts, next, null) != null)
            {
                next.Dispose();
                return;
            }
            CancellationToken ct = next.Token;
            _idleWarmTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(IdleWarmDelayMs, ct).ConfigureAwait(false);
                    if (Interlocked.CompareExchange(ref _idleWarmCts, null, next) != next)
                    {
                        return;
                    }
                    long idleFor = Environment.TickCount64 -
                        Volatile.Read(ref _idleWarmActivityTicks);
                    if (idleFor < IdleWarmDelayMs)
                    {
                        // Something moved during the wait: start the quiet
                        // period again instead of warming a stale view.
                        ScheduleIdleWarm();
                        return;
                    }
                    await WarmViewportSlotsAtIdleAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[PhotoEditor] idle warm failed: {ex.Message}");
                }
            }, ct);
        }

        /// <summary>Cancels the pending idle warm. Used by teardown and by
        /// anything that must not be followed by speculative GPU work.
        /// <paramref name="abortHostWarm"/> also stops the host warm in
        /// flight (see <see cref="GreyCardViewportHost.CancelWarm"/>).</summary>
        private void CancelIdleWarm(bool abortHostWarm)
        {
            CancellationTokenSource? cts = Interlocked.Exchange(ref _idleWarmCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            if (abortHostWarm)
            {
                _viewportHost?.CancelWarm();
            }
        }

        /// <summary>The warm work itself: both slots, then the fit frame.
        /// Snapshot the state first, never touch UI properties off the UI
        /// thread, and stop at every checkpoint when the caller cancelled.</summary>
        private async Task WarmViewportSlotsAtIdleAsync(CancellationToken ct)
        {
            // One warm at a time: a cancelled timer can leave a develop in
            // flight while the next quiet period starts another.
            if (Interlocked.CompareExchange(ref _idleWarmRunning, 1, 0) != 0)
            {
                Interlocked.Increment(ref _idleWarmSkips);
                return;
            }
            try
            {
                await WarmViewportSlotsCoreAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _idleWarmRunning, 0);
            }
        }

        private async Task WarmViewportSlotsCoreAsync(CancellationToken ct)
        {
            long startedAtActivity = Volatile.Read(ref _idleWarmActivityTicks);
            bool IsStale() =>
                ct.IsCancellationRequested ||
                Volatile.Read(ref _idleWarmActivityTicks) != startedAtActivity;
            GreyCardViewportHost? host = _viewportHost;
            EditorPhotoItem? photo = SelectedPhoto;
            if (host == null || photo == null ||
                !ViewportWarmPolicy.ShouldStartIdleWarm(
                    hostAvailable: true,
                    suspended: _viewportHostSuspended,
                    hasPhoto: true,
                    decoding: IsDecoding,
                    suppressed: _suppressRender,
                    dragging: _isExplicitSliderDrag,
                    cropMode: IsCropMode,
                    comparing: IsComparingOriginal,
                    beforeAfter: IsBeforeAfterActive,
                    disposed: IsDisposed))
            {
                Interlocked.Increment(ref _idleWarmSkips);
                return;
            }
            if (ViewportMode != EditorViewportMode.Loupe ||
                !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _idleWarmSkips);
                return;
            }
            if (_activeSeamDisplayImage is not GreyCardOpenImage display ||
                display.Metadata.DisplayWidth <= 0 || display.Metadata.DisplayHeight <= 0)
            {
                Interlocked.Increment(ref _idleWarmSkips);
                return;
            }

            int viewportWidth, viewportHeight;
            lock (_ctsLock)
            {
                viewportWidth = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                viewportHeight = _viewportPhysH > 100 ? _viewportPhysH : 1000;
            }
            RawEditParameters edit = photo.EditParameters.Clone();
            float baseLift = photo.BaseLiftEv;
            string path = photo.FilePath;
            ulong generation = (ulong)Interlocked.Read(ref _renderGeneration);
            Interlocked.Increment(ref _idleWarmRuns);

            try
            {
                // 1. Fit slot: the reduced display open is the fit source (the
                //    reduced-open display seam of 0a124af is preserved).
                WholeHostView(
                    display.Metadata.DisplayWidth, display.Metadata.DisplayHeight,
                    viewportWidth, viewportHeight,
                    out int fitWidth, out int fitHeight, out float fitZoom);
                ViewportHostRequest fitRequest = BuildHostRequest(
                    display, edit, baseLift, fitWidth, fitHeight, fitZoom,
                    display.Metadata.DisplayWidth / 2f,
                    display.Metadata.DisplayHeight / 2f,
                    generation, ViewportHostRole.Fit, interactive: false);
                host.WarmInBackground(fitRequest);
                await host.WaitForWarmAsync().WaitAsync(ct).ConfigureAwait(false);
                if (IsStale()) return;

                // 2. Fit frame, cached for the zoom-out. At fit the settle
                //    already drew it; while zoomed it is the base layer the
                //    ROI overlay sits on, so refreshing it is invisible.
                if (!IsFitZoom)
                {
                    await RenderFitFrameForCacheAsync(
                        host, fitRequest, path, edit, baseLift,
                        viewportWidth, viewportHeight, ct).ConfigureAwait(false);
                    if (IsStale()) return;
                }

                // 3. ROI slot: the existing full open, developed at full
                //    resolution. No second open and no export OpenFullAsync.
                IOpenImage? full = _activeSeamFullImage;
                DecodedLinearRaw? fullRaw = _activeFullRaw;
                if (full is not GreyCardOpenImage greyFull || fullRaw == null ||
                    greyFull.Metadata.DisplayWidth != fullRaw.Width ||
                    greyFull.Metadata.DisplayHeight != fullRaw.Height)
                {
                    return;
                }

                int roiX, roiY, roiWidth, roiHeight;
                if (!TryGetZoomRoi(out roiX, out roiY, out roiWidth, out roiHeight))
                {
                    roiWidth = Math.Min(fullRaw.Width, Math.Max(64, viewportWidth));
                    roiHeight = Math.Min(fullRaw.Height, Math.Max(64, viewportHeight));
                    roiX = Math.Max(0, (fullRaw.Width - roiWidth) / 2);
                    roiY = Math.Max(0, (fullRaw.Height - roiHeight) / 2);
                }
                RoiHostView(
                    roiWidth, roiHeight,
                    out int roiTargetWidth, out int roiTargetHeight, out float roiZoom);
                ViewportHostRequest roiRequest = BuildHostRequest(
                    greyFull, edit, baseLift, roiTargetWidth, roiTargetHeight, roiZoom,
                    roiX + roiWidth / 2f, roiY + roiHeight / 2f,
                    generation, ViewportHostRole.Roi, interactive: false);
                host.WarmInBackground(roiRequest);
                await host.WaitForWarmAsync().WaitAsync(ct).ConfigureAwait(false);

                // Stage 4c: the neighbours' already-developed sources are
                // kept resident (and evicted first under pressure) while
                // the user stays idle.
                RetainNeighborViewportSources(host, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PhotoEditor] idle warm failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Stage 4c: marks the previous and next filmstrip images' cached
        /// developed sources as recently used, so switching to a neighbour
        /// finds its source resident instead of re-developing it. Only what
        /// was already developed can be prefetched: a neighbour is not open,
        /// and opening/decoding it on the idle path would compete with the
        /// slider frames for the native gate. The touch runs inside the idle
        /// warm task, so any interaction cancels it through the warm token.
        /// </summary>
        private void RetainNeighborViewportSources(
            GreyCardViewportHost host, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return;
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null) return;
            int index = Photos.IndexOf(photo);
            if (index < 0) return;
            if (!ViewportPrefetchPolicy.ShouldRetainNeighbors(
                    hostAvailable: true,
                    suspended: _viewportHostSuspended,
                    hasSelection: true,
                    decoding: IsDecoding,
                    dragging: _isExplicitSliderDrag,
                    cropMode: IsCropMode,
                    comparing: IsComparingOriginal,
                    beforeAfter: IsBeforeAfterActive,
                    disposed: IsDisposed))
            {
                return;
            }
            var keys = new List<string>(Photos.Count);
            foreach (EditorPhotoItem item in Photos) keys.Add(item.FilePath);
            IReadOnlyList<string> neighbors =
                ViewportPrefetchPolicy.NeighborImageKeys(keys, index);
            if (neighbors.Count == 0) return;
            // No live budget, no prefetch: the retention never outgrows what
            // the host's memory query allowed the cache.
            ViewportSourceCache? cache = host.SourceCacheForTests;
            if (cache == null || cache.BudgetBytes <= 0) return;
            int touched = cache.TouchImages(neighbors);
            if (touched > 0) Interlocked.Add(ref _neighborPrefetchTouches, touched);
        }

        /// <summary>Renders the fit view through the host and stores it in the
        /// fit-frame cache. Retries once when a warm held the render lock.</summary>
        private async Task RenderFitFrameForCacheAsync(
            GreyCardViewportHost host, ViewportHostRequest fitRequest,
            string path, RawEditParameters edit, float baseLift,
            int viewportWidth, int viewportHeight, CancellationToken ct)
        {
            string displayState = FitDisplayStateKey();
            string key = ViewportWarmPolicy.FitFrameKey(
                path, edit, baseLift, viewportWidth, viewportHeight, displayState);
            if (IsFitFrameCacheValid(key))
            {
                return;
            }
            // Never supersede a settle or a pan frame that is already in
            // flight: the cache can wait for the next idle period, the user's
            // frame cannot.
            if (IsViewportRenderBusy())
            {
                return;
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ViewportHostResult result = await host.RenderAsync(fitRequest, ct).ConfigureAwait(false);
                PreviewFrame? frame = result.Frame;
                try
                {
                    if (result.Superseded || ct.IsCancellationRequested)
                    {
                        return;
                    }
                    if (result.Warming)
                    {
                        host.WarmInBackground(fitRequest);
                        await host.WaitForWarmAsync().WaitAsync(ct).ConfigureAwait(false);
                        continue;
                    }
                    if (frame == null)
                    {
                        return;
                    }
                    RenderedPhotoResult rendered = frame.ToRenderedPhotoResult();
                    Points histL = BuildHistogramPolygon(rendered.HistLuma);
                    Points histR = BuildHistogramPolygon(rendered.HistR);
                    Points histG = BuildHistogramPolygon(rendered.HistG);
                    Points histB = BuildHistogramPolygon(rendered.HistB);
                    await UiDispatch.InvokeAsync(() =>
                    {
                        if (IsDisposed || ct.IsCancellationRequested ||
                            !string.Equals(CurrentFitFrameKey(), key, StringComparison.Ordinal))
                        {
                            return;
                        }
                        WriteableBitmap bitmap = CreateWriteableBitmap(rendered);
                        StoreFitFrame(bitmap, key, histL, histR, histG, histB);
                        if (IsFitZoom)
                        {
                            PreviewBitmap = bitmap;
                            HistLumaPoints = histL;
                            HistRedPoints = histR;
                            HistGreenPoints = histG;
                            HistBluePoints = histB;
                        }
                    }).ConfigureAwait(false);
                    return;
                }
                finally
                {
                    // RenderAsync can hand back a frame just before ct is
                    // cancelled, and the UI callback may return early or
                    // throw: the pooled buffer is returned exactly once,
                    // here.
                    if (frame != null)
                    {
                        host.ReleaseFrame(frame, interactive: false, ViewportHostRole.Fit);
                    }
                }
            }
        }

        private bool IsViewportRenderBusy()
        {
            if (_roiRefreshClaim.IsHeld)
            {
                return true;
            }
            lock (_ctsLock)
            {
                return _renderCts != null;
            }
        }

        /// <summary>Keeps the fit frame and its identity. The replaced bitmap
        /// is retired only when no other owner references it.</summary>
        private void StoreFitFrame(
            WriteableBitmap bitmap, string key,
            Points histL, Points histR, Points histG, Points histB)
        {
            WriteableBitmap? old = _fitFrameBitmap;
            _fitFrameBitmap = bitmap;
            _fitFrameKey = key;
            _fitFrameHistL = histL;
            _fitFrameHistR = histR;
            _fitFrameHistG = histG;
            _fitFrameHistB = histB;
            if (!ReferenceEquals(old, bitmap))
            {
                _bitmapRetiree.RetireIfUnreferenced(old);
            }
        }

        /// <summary>
        /// On zoom-out: show the cached fit frame when it was drawn for the
        /// current state, so leaving 100 % is instant. Returns whether it
        /// was applied; the caller re-renders when it was not.
        /// </summary>
        private bool ApplyCachedFitFrameIfValid()
        {
            if (!IsFitFrameCacheValid(CurrentFitFrameKey()))
            {
                return false;
            }
            PreviewBitmap = _fitFrameBitmap;
            HistLumaPoints = _fitFrameHistL;
            HistRedPoints = _fitFrameHistR;
            HistGreenPoints = _fitFrameHistG;
            HistBluePoints = _fitFrameHistB;
            _viewportPresentationGate.MarkPresented(
                Volatile.Read(ref _viewportEpoch),
                Interlocked.Read(ref _renderGeneration));
            if (ViewportDiagnostics.Enabled)
            {
                ViewportDiagnostics.FitCacheApplied(
                    (ulong)Interlocked.Read(ref _renderGeneration),
                    CurrentFitFrameKey(),
                    _fitFrameBitmap?.PixelSize.Width ?? 0,
                    _fitFrameBitmap?.PixelSize.Height ?? 0);
            }
            return true;
        }

        /// <summary>Drops the cached fit frame (image change, teardown).</summary>
        private void InvalidateFitFrame()
        {
            WriteableBitmap? old = _fitFrameBitmap;
            _fitFrameBitmap = null;
            _fitFrameKey = null;
            _fitFrameHistL = new Points();
            _fitFrameHistR = new Points();
            _fitFrameHistG = new Points();
            _fitFrameHistB = new Points();
            _bitmapRetiree.RetireIfUnreferenced(old);
        }

        /// <summary>Deterministic entry for tests: runs the warm work now,
        /// without the quiet-period timer.</summary>
        internal Task WarmViewportSlotsAtIdleForTestsAsync(CancellationToken ct = default) =>
            WarmViewportSlotsAtIdleAsync(ct);
    }
}
