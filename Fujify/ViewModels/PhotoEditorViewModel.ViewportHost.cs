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
using Avalonia.Threading;
using Fujify.Common;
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
        private string _viewportHostStatus = string.Empty;
        private string? _viewportHostCpuReason;
        private bool _viewportHostSuspended;
        private string _viewportHostSuspendedReason = "viewport suspended";

        /// <summary>The host's path and its fallback, shown in the
        /// timing strip. Empty when the developer setting is off.</summary>
        public string ViewportHostStatus
        {
            get => _viewportHostStatus;
            private set
            {
                if (SetProperty(ref _viewportHostStatus, value))
                {
                    OnPropertyChanged(nameof(HasViewportHostStatus));
                }
            }
        }

        public bool HasViewportHostStatus => !string.IsNullOrEmpty(_viewportHostStatus);

        internal GreyCardViewportHost? ViewportHostForTests => _viewportHost;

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
                _renderEngineSeam, _settingsService?.Settings);
            if (host == null)
            {
                _viewportHostCpuReason = "GreyCard engine unavailable";
                return false;
            }

            _viewportHost = host;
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
            GreyCardViewportHost? host = _viewportHost;
            _viewportHost = null;
            _viewportHostResolved = false;
            _viewportHostCpuReason = null;
            if (host == null) return Task.CompletedTask;
            host.Dispose();
            return host.TeardownTask;
        }

        public void SuspendViewportHost(string reason = "viewport suspended")
        {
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
            GreyCardViewportHost host, ViewportHostRequest request)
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
            ViewportHostRole role = ViewportHostRole.Fit)
        {
            GreyCardViewportHost host = _viewportHost!;
            string identity = string.Create(
                CultureInfo.InvariantCulture,
                $"{_activeDecodedPath}|{image.Handle.ToInt64()}");
            var request = new ViewportHostRequest(
                image.Handle, identity,
                image.Metadata.DisplayWidth, image.Metadata.DisplayHeight,
                edit, baseLiftEv, targetWidth, targetHeight, zoom, centerX, centerY,
                generation, role, _activeDecodedPath);
            ViewportHostResult result = await host.RenderAsync(request, ct).ConfigureAwait(false);
            if (result.Superseded)
            {
                return new ViewportHostAttempt(null, true, null);
            }
            if (result.Frame != null)
            {
                SetViewportHostStatus(result.Status);
                return new ViewportHostAttempt(result.Frame, false, null);
            }
            string reason = result.FallbackReason ?? "the viewport is unavailable";
            SetViewportHostStatus(result.Status);
            return new ViewportHostAttempt(
                null, false, reason, result.Warming, result.Warming ? request : null, host);
        }
    }
}
