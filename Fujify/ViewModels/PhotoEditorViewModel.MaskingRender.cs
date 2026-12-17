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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Common;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed partial class PhotoEditorViewModel
    {

        private CancellationTokenSource? _maskRefineCts;
        private DecodedLinearRaw? _maskInteractiveSrcRaw;
        private DecodedLinearRaw? _maskInteractiveProxyRaw;

        private DecodedLinearRaw GetOrBuildMaskInteractiveRaw(DecodedLinearRaw effectivePreviewRaw)
        {
            int targetEdge = Math.Clamp(Math.Max(GetDisplayTargetLongEdge(), 1100), 960, 1440);
            if (Math.Max(effectivePreviewRaw.Width, effectivePreviewRaw.Height) <= targetEdge)
            {
                return effectivePreviewRaw;
            }
            if (ReferenceEquals(_maskInteractiveSrcRaw, effectivePreviewRaw) &&
                _maskInteractiveProxyRaw != null &&
                Math.Max(_maskInteractiveProxyRaw.Width, _maskInteractiveProxyRaw.Height) == targetEdge)
            {
                return _maskInteractiveProxyRaw;
            }
            var down = RenderSupport.DownsampleLinearRaw(effectivePreviewRaw, maxEdge: targetEdge);
            _maskInteractiveSrcRaw = effectivePreviewRaw;
            _maskInteractiveProxyRaw = down;
            return down;
        }

        private void ScheduleMaskRender()
        {
            if (!_suppressRender && SelectedPhoto != null)
            {
                _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            }

            if (_suppressRender || (_activePreviewRaw == null && _activeDecodedRaw == null) || SelectedPhoto == null)
            {
                return;
            }

            if (!IsComparingOriginal)
            {
                _cachedGradedBitmap = null;
            }

            // Instant coalesced ~680px proxy pass (pre-mask cache hit -> ~3-6ms) while dragging sliders
            ScheduleMaskDragPreviewRender();
            ScheduleDebouncedMaskRefine();
        }

        private void ScheduleDebouncedMaskRefine()
        {
            var nextCts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _maskRefineCts, nextCts);
            try { prev?.Cancel(); } catch { }
            var ct = nextCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || !IsMaskMode) return;
                    UiDispatch.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && IsMaskMode)
                        {
                            ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                        }
                    });
                }
                catch (OperationCanceledException) { }
            }, ct);
        }

        private int _maskDragRenderRunning;
        private int _maskDragRenderDirty;

        /// <summary>
        /// Coalescing, non-cancelling proxy render for smooth live overlay/adjustment feedback
        /// while dragging linear/radial gradient handles, brushing, or sliding mask controls.
        /// </summary>
        public void ScheduleMaskDragPreviewRender()
        {
            if (_suppressRender || (_activePreviewRaw == null && _activeDecodedRaw == null) || SelectedPhoto == null)
            {
                return;
            }

            Volatile.Write(ref _maskDragRenderDirty, 1);
            if (Interlocked.CompareExchange(ref _maskDragRenderRunning, 1, 0) != 0)
            {
                return;
            }

            _ = Task.Run(RunMaskDragPreviewLoop);
        }

        private void RunMaskDragPreviewLoop()
        {
            bool ownsRunning = true;
            try
            {
                while (true)
                {
                    Volatile.Write(ref _maskDragRenderDirty, 0);
                    bool keepGoing;
                    try
                    {
                        keepGoing = RenderMaskDragPreviewFrameOnce();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[PhotoEditor] mask drag preview failed: {ex}");
                        keepGoing = true;
                    }

                    if (!keepGoing)
                    {
                        Volatile.Write(ref _maskDragRenderDirty, 0);
                        break;
                    }

                    if (Volatile.Read(ref _maskDragRenderDirty) != 0) continue;

                    // Clear running before the final check so a producer
                    // that set dirty after the loop test cannot see
                    // running=1 and be dropped.
                    Interlocked.Exchange(ref _maskDragRenderRunning, 0);
                    ownsRunning = false;
                    if (Volatile.Read(ref _maskDragRenderDirty) == 0) break;
                    if (Interlocked.CompareExchange(ref _maskDragRenderRunning, 1, 0) != 0) break;
                    ownsRunning = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[PhotoEditor] mask drag preview loop failed: {ex}");
            }
            finally
            {
                if (ownsRunning)
                {
                    Interlocked.Exchange(ref _maskDragRenderRunning, 0);
                }
                // A request that arrived while running was being cleared
                // returned early; re-arm so the last frame is not lost.
                if (Volatile.Read(ref _maskDragRenderDirty) != 0 &&
                    !_suppressRender &&
                    (_activePreviewRaw != null || _activeDecodedRaw != null) &&
                    SelectedPhoto != null)
                {
                    ScheduleMaskDragPreviewRender();
                }
            }
        }

        private bool RenderMaskDragPreviewFrameOnce()
        {
            var raw = _activePreviewRaw ?? _activeDecodedRaw;
            var photo = SelectedPhoto;
            if (_suppressRender || raw == null || photo == null ||
                !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            long gen = Volatile.Read(ref _renderGeneration);
            var snapshot = photo.EditParameters.Clone();
            bool compare = IsComparingOriginal;
            string? overlayMaskId = !compare ? GetActiveMaskOverlayId() : null;
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;
            bool applyCrop = !IsCropMode;

            // Mask components are stored in the framed (post-crop/rotate)
            // canvas, so the geometry has to be applied before the mask
            // proxy is built. The render itself still goes through the seam.
            var effectivePreview = compare
                ? ImageGeometryTransform.ApplyTransform(raw, snapshot, applyCrop, CancellationToken.None)
                : GetOrComputeTransformedRaw(photo, raw, snapshot, isFull: false, applyCrop: applyCrop);
            var fastMaskRaw = GetOrBuildMaskInteractiveRaw(effectivePreview);

            // The GreyCard engine only renders the image it opened, so
            // the proxy keeps that image and asks for a proxy-sized
            // target; handing it pixels threw and killed the live frame.
            IOpenImage proxyImage = _activeSeamDisplayImage
                ?? MemoryOpenImage.Wrap(fastMaskRaw, fastMaskRaw, hasFullResolution: false, sourcePath: null);
            bool proxyTargetSize = proxyImage is GreyCardOpenImage;

            var maskFrame = _renderEngineSeam.RenderPreviewAsync(
                proxyImage,
                snapshot, baseLift, asShotK, asShotTint,
                ApplyPreviewCapabilities(new RenderPreviewRequest(
                    TargetWidth: proxyTargetSize ? fastMaskRaw.Width : 0,
                    TargetHeight: proxyTargetSize ? fastMaskRaw.Height : 0,
                    ForceNeutralCompare: compare,
                    OverlayMaskId: overlayMaskId,
                    OverlayStyle: MaskOverlayStyleMode)),
                CancellationToken.None).GetAwaiter().GetResult();
            var rendered = maskFrame.ToRenderedPhotoResult();

            if (Volatile.Read(ref _renderGeneration) != gen)
            {
                return false;
            }

            var histL = BuildHistogramPolygon(rendered.HistLuma);
            var histR = BuildHistogramPolygon(rendered.HistR);
            var histG = BuildHistogramPolygon(rendered.HistG);
            var histB = BuildHistogramPolygon(rendered.HistB);

            UiDispatch.Post(() =>
            {
                if (!IsMaskMode || Volatile.Read(ref _renderGeneration) != gen || SelectedPhoto != photo) return;

                var wb = CreateWriteableBitmap(rendered);
                PreviewBitmap = wb;
                RoiPreviewBitmap = null;
                // Keep ReferencePixelWidth/Height untouched during low-res mask proxy frames
                // so Stretch="Fill" maintains exact zoom & handle alignment without jumping.
                if (ReferencePixelWidth <= 0 || ReferencePixelHeight <= 0)
                {
                    ReferencePixelWidth = rendered.Width;
                    ReferencePixelHeight = rendered.Height;
                }
                HistLumaPoints = histL;
                HistRedPoints = histR;
                HistGreenPoints = histG;
                HistBluePoints = histB;
            });
            return true;
        }
    }
}
