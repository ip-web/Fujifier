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
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Common;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed partial class PhotoEditorViewModel
    {
        /// <summary>S43: one low-priority whole-frame render once the
        /// editor rests, replacing an incremental result that a fresh
        /// develop makes differently.</summary>
        private void ScheduleRetouchFullSettle()
        {
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prev = Interlocked.Exchange(ref _retouchSettleCts, cts);
            try { prev?.Cancel(); } catch { }
            CancellationToken ct = cts.Token;
            _retouchSettleTask = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || _retouchSource?.NeedsFullSettle != true)
                    {
                        return;
                    }
                    CancelInteractiveDraftRender();
                    long gen = Interlocked.Increment(ref _renderGeneration);
                    if (IsFitZoom || IsCropMode)
                    {
                        await RenderActivePreviewAsync(gen, useFullRes: false, forceRetouchFull: true)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        int rx, ry, rw, rh;
                        lock (_ctsLock)
                        {
                            rx = _roiPxX; ry = _roiPxY; rw = _roiPxW; rh = _roiPxH;
                        }
                        await RenderRegionPreviewAsync(gen, rx, ry, rw, rh, forceRetouchFull: true)
                            .ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    if (ReferenceEquals(Interlocked.CompareExchange(ref _retouchSettleCts, null, cts), cts))
                    {
                        cts.Dispose();
                    }
                }
            }, ct);
        }

        private async Task<(RetouchSourceFrame? Source, WriteableBitmap? Replaced)> EnsureRetouchSourceAsync(
            EditorPhotoItem photo, RawEditParameters snapshot, float baseLift,
            float asShotKelvin, float asShotTint, bool forceFull, CancellationToken ct)
        {
            DecodedLinearRaw raw = _activeFullRaw!;
            string key = BuildRetouchSourceKey(photo, snapshot, baseLift, asShotKelvin, asShotTint);
            if (!forceFull && _retouchSource != null &&
                string.Equals(_retouchSource.Key, key, StringComparison.Ordinal))
            {
                return (_retouchSource, null);
            }

            await _retouchSourceGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
            // A render that was already running may have filled the entry
            // while this call waited for the gate.
            if (!forceFull && _retouchSource != null &&
                string.Equals(_retouchSource.Key, key, StringComparison.Ordinal))
            {
                return (_retouchSource, null);
            }

            // S43: a spot edit at the same upstream edit updates only the
            // dirty region of the one source. Anything the region rail
            // cannot reproduce falls through to the whole develop, which
            // also refreshes the engine's base and measurements.
            if (!forceFull && _retouchSource != null &&
                CanUpdateRetouchIncrementally(snapshot, out _) &&
                string.Equals(
                    BuildRetouchUpstreamKey(photo, snapshot, baseLift, asShotKelvin, asShotTint),
                    _retouchSource.UpstreamKey,
                    StringComparison.Ordinal) &&
                TryComputeRetouchDirtyRect(
                    _retouchSource.Edit, snapshot, raw.Width, raw.Height, out var dirty))
            {
                GreyCardRenderEngine? grey = RenderEngineSeam.GreyCardEngine(_renderEngineSeam);
                if (grey != null && _activeSeamFullImage != null)
                {
                    byte[]? region = await grey.RenderRetouchRegionAsync(
                        _activeSeamFullImage, snapshot, baseLift, asShotKelvin, asShotTint,
                        dirty.X, dirty.Y, dirty.W, dirty.H, ct).ConfigureAwait(false);
                    if (region != null && region.Length == dirty.W * dirty.H * 4)
                    {
                        // Double-buffer: composite into a back bitmap seeded from the
                        // shown one, then swap on the UI thread. The shown bitmap is
                        // never written here, so a frame being presented cannot tear.
                        RetouchSourceFrame retouch = _retouchSource;
                        WriteableBitmap back = new(
                            retouch.Bitmap.PixelSize,
                            retouch.Bitmap.Dpi,
                            retouch.Bitmap.Format,
                            retouch.Bitmap.AlphaFormat);
                        RetouchRegionMath.CopyBitmap(retouch.Bitmap, back);
                        RetouchRegionMath.CompositeRegion(
                            back, dirty.X, dirty.Y, dirty.W, dirty.H, region);
                        await PublishRetouchSourceBitmapAsync(
                            retouch, back, Interlocked.Read(ref _renderGeneration), ct)
                            .ConfigureAwait(false);
                        LastRetouchDirtyRect = dirty;
                        retouch.Key = key;
                        retouch.Edit = snapshot.Clone();
                        retouch.NeedsFullSettle = true;
                        ScheduleRetouchFullSettle();
                        return (retouch, null);
                    }
                }
            }

            (int canvasW, int canvasH) = SpotCoordinateMapper.CanvasSize(
                snapshot, raw.Width, raw.Height);
            var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                ForceNeutralCompare: false,
                OverlayMaskId: GetActiveMaskOverlayId(),
                VisualizePointColor: GetVisualizePointColorTarget(),
                OverlayStyle: MaskOverlayStyleMode,
                VisualizeSpots: false,
                IsInteractiveDraft: false,
                TargetWidth: canvasW,
                TargetHeight: canvasH,
                Generation: (ulong)Interlocked.Read(ref _renderGeneration)));

            var sw = Stopwatch.StartNew();
            PreviewFrame frame = await _renderEngineSeam.RenderPreviewAsync(
                _activeSeamFullImage!, snapshot, baseLift, asShotKelvin, asShotTint, request, ct)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            sw.Stop();

            RenderedPhotoResult rendered = frame.ToRenderedPhotoResult();
            var bitmap = CreateWriteableBitmap(rendered);
            string upstreamKey = BuildRetouchUpstreamKey(
                photo, snapshot, baseLift, asShotKelvin, asShotTint);
            RetouchSourceFrame? old = _retouchSource;
            if (old != null && old.NeedsFullSettle && RetouchRegionMath.BitmapsEqual(old.Bitmap, bitmap))
            {
                // The incremental result was already the fresh develop's:
                // keep the shown bitmap and only retire the settle flag.
                bitmap.Dispose();
                old.Key = key;
                old.Edit = snapshot.Clone();
                old.UpstreamKey = upstreamKey;
                old.NeedsFullSettle = false;
                return (old, null);
            }
            var source = new RetouchSourceFrame
            {
                Bitmap = bitmap,
                Width = frame.Width,
                Height = frame.Height,
                Key = key,
                Histogram = frame.Histogram,
                ElapsedMs = sw.ElapsedMilliseconds,
                Edit = snapshot.Clone(),
                UpstreamKey = upstreamKey
            };
            LastRetouchDirtyRect = null;
            _retouchSource = source;
            // The caller retires the replaced bitmap from the UI post that
            // rebinds PreviewBitmap, never before that rebind.
            return (source, old?.Bitmap);
            }
            finally
            {
                _retouchSourceGate.Release();
            }
        }

        private async Task<bool> TryRenderRetouchFitPreviewAsync(long gen, bool forceRetouchFull = false)
        {
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null)
            {
                return false;
            }
            if (!CanUseSingleSourceRetouch(photo))
            {
                if (photo.EditParameters.Spots.Count == 0 || !IsFullResolutionPreview)
                {
                    ReleaseRetouchSource();
                }
                else if (IsComparingOriginal)
                {
                    RetouchSourceFrame? oldSource = _retouchSource;
                    _retouchSource = null;
                    _bitmapRetiree.RetireIfUnreferenced(oldSource?.Bitmap);
                }
                return false;
            }
            if (!string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            RawEditParameters snapshot = photo.EditParameters.Clone();
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prev;
            lock (_ctsLock)
            {
                if (Interlocked.Read(ref _renderGeneration) != gen)
                {
                    cts.Dispose();
                    return true;
                }
                prev = _retouchPreviewCts;
                _retouchPreviewCts = cts;
            }
            try { prev?.Cancel(); } catch { }

            CancellationToken ct = cts.Token;
            UiDispatch.Post(() => IsRendering = true);
            UiDispatch.Post(() => IsRetouchRefining = true);
            try
            {
                var (source, replaced) = await EnsureRetouchSourceAsync(
                    photo, snapshot, baseLift, asShotK, asShotTint, forceRetouchFull, ct)
                    .ConfigureAwait(false);
                if (source == null || ct.IsCancellationRequested ||
                    Interlocked.Read(ref _renderGeneration) != gen)
                {
                    _bitmapRetiree.RetireIfUnreferenced(replaced);
                    return true;
                }

                var histL = BuildHistogramPolygon(source.Histogram.Luma);
                var histR = BuildHistogramPolygon(source.Histogram.R);
                var histG = BuildHistogramPolygon(source.Histogram.G);
                var histB = BuildHistogramPolygon(source.Histogram.B);
                UiDispatch.Post(() =>
                {
                    if (!IsFullResolutionPreview || ct.IsCancellationRequested ||
                        Interlocked.Read(ref _renderGeneration) != gen)
                    {
                        _bitmapRetiree.RetireIfUnreferenced(replaced);
                        return;
                    }
                    // S43: an in-place region update keeps the same
                    // bitmap; the notification is what redraws it.
                    if (ReferenceEquals(PreviewBitmap, source.Bitmap))
                    {
                        OnPropertyChanged(nameof(PreviewBitmap));
                    }
                    else
                    {
                        PreviewBitmap = source.Bitmap;
                    }
                    RoiPreviewBitmap = null;
                    // The reference is the full canvas, not the fit target:
                    // the pointer, the overlay and the ROI all measure it.
                    if (ReferencePixelWidth != source.Width) ReferencePixelWidth = source.Width;
                    if (ReferencePixelHeight != source.Height) ReferencePixelHeight = source.Height;
                    ImageDimensionsText = $"{source.Width}×{source.Height} px";
                    HistLumaPoints = histL;
                    HistRedPoints = histR;
                    HistGreenPoints = histG;
                    HistBluePoints = histB;
                    RenderTimingText = $"{ActiveFilmName} • retouch source {source.ElapsedMs} ms";
                    _bitmapRetiree.RetireIfUnreferenced(replaced);
                });
            }
            catch (OperationCanceledException) { }
            finally
            {
                bool current;
                lock (_ctsLock)
                {
                    current = ReferenceEquals(_retouchPreviewCts, cts);
                    if (current) _retouchPreviewCts = null;
                }
                cts.Dispose();
                if (current)
                {
                    UiDispatch.Post(() => IsRendering = false);
                    UiDispatch.Post(() => IsRetouchRefining = false);
                }
            }
            return true;
        }

        private async Task<bool> TryRenderRetouchRegionPreviewAsync(
            long gen, int roiX, int roiY, int roiW, int roiH, bool forceRetouchFull = false)
        {
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null)
            {
                return false;
            }
            if (!CanUseSingleSourceRetouch(photo))
            {
                if (photo.EditParameters.Spots.Count == 0)
                {
                    ReleaseRetouchSource();
                }
                else if (IsComparingOriginal)
                {
                    RetouchSourceFrame? oldSource = _retouchSource;
                    _retouchSource = null;
                    _bitmapRetiree.RetireIfUnreferenced(oldSource?.Bitmap);
                }
                return false;
            }

            RawEditParameters snapshot = photo.EditParameters.Clone();
            float baseLift = photo.BaseLiftEv;
            float asShotK = photo.AsShotKelvin;
            float asShotTint = photo.AsShotTint;
            var cts = new CancellationTokenSource();
            CancellationTokenSource? prev;
            lock (_ctsLock)
            {
                if (Interlocked.Read(ref _renderGeneration) != gen)
                {
                    cts.Dispose();
                    return true;
                }
                prev = _retouchPreviewCts;
                _retouchPreviewCts = cts;
            }
            try { prev?.Cancel(); } catch { }

            CancellationToken ct = cts.Token;
            UiDispatch.Post(() => IsRetouchRefining = true);
            try
            {
                var (source, replaced) = await EnsureRetouchSourceAsync(
                    photo, snapshot, baseLift, asShotK, asShotTint, forceRetouchFull, ct)
                    .ConfigureAwait(false);
                if (source == null || ct.IsCancellationRequested)
                {
                    _bitmapRetiree.RetireIfUnreferenced(replaced);
                    return true;
                }

                int vpW, vpH;
                lock (_ctsLock)
                {
                    vpW = _viewportPhysW > 100 ? _viewportPhysW : 1600;
                    vpH = _viewportPhysH > 100 ? _viewportPhysH : 1000;
                }

                int x0 = Math.Clamp(roiX, 0, Math.Max(0, source.Width - 1));
                int y0 = Math.Clamp(roiY, 0, Math.Max(0, source.Height - 1));
                int w = Math.Clamp(roiW, 1, source.Width - x0);
                int h = Math.Clamp(roiH, 1, source.Height - y0);

                // A zoom at or below 100 % is the whole source scaled by the
                // view; a crop would only make the picture coarser.
                if (roiW >= vpW || roiH >= vpH)
                {
                    var histL = BuildHistogramPolygon(source.Histogram.Luma);
                    var histR = BuildHistogramPolygon(source.Histogram.R);
                    var histG = BuildHistogramPolygon(source.Histogram.G);
                    var histB = BuildHistogramPolygon(source.Histogram.B);
                    UiDispatch.Post(() =>
                    {
                        if (!IsFullResolutionPreview || ct.IsCancellationRequested ||
                            Interlocked.Read(ref _renderGeneration) != gen)
                        {
                            _bitmapRetiree.RetireIfUnreferenced(replaced);
                            return;
                        }
                        if (ReferenceEquals(PreviewBitmap, source.Bitmap))
                        {
                            OnPropertyChanged(nameof(PreviewBitmap));
                        }
                        else
                        {
                            PreviewBitmap = source.Bitmap;
                        }
                        RoiPreviewBitmap = null;
                        if (ReferencePixelWidth != source.Width) ReferencePixelWidth = source.Width;
                        if (ReferencePixelHeight != source.Height) ReferencePixelHeight = source.Height;
                        HistLumaPoints = histL;
                        HistRedPoints = histR;
                        HistGreenPoints = histG;
                        HistBluePoints = histB;
                        _bitmapRetiree.RetireIfUnreferenced(replaced);
                    });
                    return true;
                }

                RenderedPhotoResult crop = CropRetouchSource(source, x0, y0, w, h);
                if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen)
                {
                    _bitmapRetiree.RetireIfUnreferenced(replaced);
                    return true;
                }
                var hL = BuildHistogramPolygon(crop.HistLuma);
                var hR = BuildHistogramPolygon(crop.HistR);
                var hG = BuildHistogramPolygon(crop.HistG);
                var hB = BuildHistogramPolygon(crop.HistB);
                UiDispatch.Post(() =>
                {
                    if (!IsFullResolutionPreview || ct.IsCancellationRequested ||
                        Interlocked.Read(ref _renderGeneration) != gen)
                    {
                        _bitmapRetiree.RetireIfUnreferenced(replaced);
                        return;
                    }
                    RoiLeft = x0;
                    RoiTop = y0;
                    RoiWidth = w;
                    RoiHeight = h;
                    RoiPreviewBitmap = CreateWriteableBitmap(crop);
                    HistLumaPoints = hL;
                    HistRedPoints = hR;
                    HistGreenPoints = hG;
                    HistBluePoints = hB;
                    RenderTimingText = $"{ActiveFilmName} • retouch view";
                    _bitmapRetiree.RetireIfUnreferenced(replaced);
                });
            }
            catch (OperationCanceledException) { }
            finally
            {
                bool current;
                lock (_ctsLock)
                {
                    current = ReferenceEquals(_retouchPreviewCts, cts);
                    if (current) _retouchPreviewCts = null;
                }
                cts.Dispose();
                if (current)
                {
                    UiDispatch.Post(() => IsRetouchRefining = false);
                }
            }
            return true;
        }

    }
}
