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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Fujify.Diagnostics;
using Fujify.Services.PhotoEditor;

namespace Fujify.Views
{
    /// <summary>
    /// Display-refresh pump for pan gestures. Pointer moves only update the
    /// target pan; the stage matrix and the viewport ROI are advanced once per
    /// composition tick. Slider drag frames run their own host latest-wins loop
    /// and do not use this pump.
    /// </summary>
    public partial class PhotoEditorView
    {
        private bool _viewportStageDirty;
        private bool _viewportRafQueued;
        private bool _viewportPumpPosted;
        private bool _viewportPumpActive;

        internal bool IsViewportStageDirty => _viewportStageDirty;

        /// <summary>Called while a pan/zoom target needs the refresh pump.
        /// Idempotent; arms at most one callback.</summary>
        private void RequestViewportRefresh()
        {
            if (_boundVm == null || !IsEffectivelyVisible)
            {
                return;
            }
            // RequestAnimationFrame is delivered by a render pass. Wake one
            // light invalidation only when the pump goes from idle to active;
            // after that the matrix/bitmap changes themselves schedule the
            // next pass. Invalidating on every tick would make the compositor
            // compete with the host's own GPU draw.
            if (!_viewportPumpActive)
            {
                _viewportPumpActive = true;
                _viewportHost?.InvalidateVisual();
            }
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top == null)
            {
                // Headless/no visual tree: keep a deterministic inline path.
                _viewportPumpActive = false;
                FlushViewportStageTarget();
                return;
            }
            // The diagnostics build already owns a continuous display-refresh
            // loop (a TopLevel has a single animation-frame callback slot);
            // it calls OnDiagViewportTick on every tick, so do not compete for
            // the slot. Without diagnostics the pump owns the slot while a
            // gesture is active.
            if (ViewportDiagnostics.Enabled && _diagViewAttached) return;
            if (_viewportRafQueued)
            {
                return;
            }
            _viewportRafQueued = true;
            top.RequestAnimationFrame(OnViewportRefreshFrame);
        }

        private void OnViewportRefreshFrame(TimeSpan _)
        {
            _viewportRafQueued = false;
            PostViewportPump();
        }

        /// <summary>Runs the pan pump after the animation-frame callback
        /// returns, below the Render priority so it does not start host work
        /// in the middle of the compositor's pass.</summary>
        private void PostViewportPump()
        {
            if (_viewportPumpPosted) return;
            _viewportPumpPosted = true;
            void Run()
            {
                _viewportPumpPosted = false;
                PumpViewportFrame();
            }
            Dispatcher.UIThread.Post(Run, DispatcherPriority.Loaded);
        }

        private void PumpViewportFrame()
        {
            if (_boundVm == null)
            {
                _viewportPumpActive = false;
                return;
            }

            FlushViewportStageTarget();
            // Pan needs one render pass per refresh even while the pointer is
            // held still, otherwise the next animation-frame callback has no
            // pass to ride on. Slider ticks do not invalidate: their host
            // frame applies already schedule the compositor, and waking the
            // compositor on every slider tick competes with host GPU work.
            if (_panGesture.IsPointerDown)
            {
                _viewportHost?.InvalidateVisual();
            }

            // The pump belongs to pan only. Slider drags run their own host
            // latest-wins loop; keeping a refresh-frame pump alive during a
            // slider added dispatcher work and made the thumb itself lag.
            bool keep = _viewportStageDirty || _panGesture.IsPointerDown;
            if (!keep)
            {
                _viewportPumpActive = false;
                return;
            }
            RequestViewportRefresh();
        }

        /// <summary>One display-refresh tick from the diagnostics RAF loop.
        /// Runs the same pan pump as the production callback so pan stays
        /// tick-driven when the live trace is enabled.</summary>
        private void OnDiagViewportTick()
        {
            if (!_diagViewAttached || _boundVm == null) return;
            if (!_viewportPumpActive && !_panGesture.IsPointerDown &&
                !_viewportStageDirty)
            {
                return;
            }
            _viewportPumpActive = true;
            _viewportRafQueued = false;
            PostViewportPump();
        }

        /// <summary>Applies the latest target pan to the stage transform and
        /// requests the matching ROI once. Only the refresh tick and EndPan
        /// call this; a pointer move never applies the matrix on its own.
        /// <paramref name="force"/> is the pinch-end flush: one last apply and
        /// notify even when the pump is no longer dirty.</summary>
        private void FlushViewportStageTarget(bool force = false, bool pinchFlush = false)
        {
            if ((!force && !_viewportStageDirty) || _boundVm == null || _viewportHost == null) return;
            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0 || _appliedScale <= 0) return;

            double vpW = Math.Max(100.0, _viewportHost.Bounds.Width);
            double vpH = Math.Max(100.0, _viewportHost.Bounds.Height);
            double dpi = GetRenderScaling();
            _viewportStageDirty = false;
            _panX = ViewportFrameMath.SnapPan(_panX, dpi);
            _panY = ViewportFrameMath.SnapPan(_panY, dpi);
            ClampPan(vpW, vpH, refW, refH, _appliedScale);
            bool pinchActive = pinchFlush || _pinchSession is { IsActive: true };
            // A pinch changes the scale, so the image-space overlays (crop
            // grid, mask pins, brush rings) need rebuilding; a pan does not.
            ApplyMatrix(_appliedScale, _panX, _panY, refreshImageOverlays: pinchActive);
            NotifyViewportRoi(vpW, vpH, refW, refH, _appliedScale);
            if (pinchActive && _pinchSession is { HasTarget: true } pinch)
            {
                // Keep the view model in step with the pinch so SetViewportRoi
                // sees IsFitZoom == false and the ROI lane keeps running.
                // Guarded: this property change must not re-apply the matrix.
                // Known limitation: ZoomLevel clamps to 0.05..6, so a high-DPI
                // fit zoom above 6 is mirrored clamped; the stage matrix stays
                // authoritative for this gesture and a later SyncViewportTransform
                // may step back to the clamped value.
                _suppressZoomSync = true;
                try
                {
                    _boundVm.ZoomLevel = pinch.Target.Zoom;
                }
                finally
                {
                    _suppressZoomSync = false;
                }
            }
        }

        /// <summary>Updates the pan target without touching the stage matrix.
        /// The active pan / wheel gesture is flushed on the next refresh tick.</summary>
        private void MarkViewportPanTarget(double panX, double panY)
        {
            _panX = panX;
            _panY = panY;
            _viewportStageDirty = true;
            RequestViewportRefresh();
        }

        private void MarkViewportTransformChanged()
        {
            _viewportStageDirty = true;
            RequestViewportRefresh();
        }
    }
}
