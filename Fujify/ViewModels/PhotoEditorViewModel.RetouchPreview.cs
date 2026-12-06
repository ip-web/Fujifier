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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// S40 follow-up: while a retouch is active the editor renders the
    /// full-resolution develop once and keeps it as the single source.
    /// The fit view, every lower zoom and every higher zoom are that one
    /// picture, scaled or cropped, so the visible picture cannot change
    /// character when the view does. The entry is keyed by the edit (and
    /// the engine inputs), never by the view, so zooming and panning do
    /// not render; only an edit or a new picture does.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        private sealed class RetouchSourceFrame
        {
            public required WriteableBitmap Bitmap { get; init; }
            public required int Width { get; init; }
            public required int Height { get; init; }
            public required string Key { get; init; }
            public required HistogramData Histogram { get; init; }
            public required long ElapsedMs { get; init; }
        }

        private RetouchSourceFrame? _retouchSource;
        private CancellationTokenSource? _retouchPreviewCts;
        // The native preview has no cancellation checks once it starts;
        // one full develop runs at a time and the waiters carry only the
        // latest edit state (a superseded waiter is cancelled by its
        // token instead of queueing another full render).
        private readonly SemaphoreSlim _retouchSourceGate = new(1, 1);
        private bool _isRetouchRefining;

        /// <summary>A retouch develop is in flight; the previous preview
        /// stays visible and the editor shows a refining indicator.</summary>
        public bool IsRetouchRefining
        {
            get => _isRetouchRefining;
            private set => SetProperty(ref _isRetouchRefining, value);
        }

        /// <summary>The source's width over height: the frame the native
        /// retouch and the geometry are expressed in.</summary>
        private float SpotSourceAspect =>
            _activeFullRaw is { Height: > 0 } raw
                ? raw.Width / (float)raw.Height
                : ReferencePixelHeight > 0
                    ? ReferencePixelWidth / (float)ReferencePixelHeight
                    : GreyCardEditMapper.DefaultFrameAspect;

        /// <summary>The source frame's pixel size, for the overlay's radius
        /// and point conversion. Falls back to the reference canvas.</summary>
        public int SpotSourcePixelWidth => _activeFullRaw?.Width ?? ReferencePixelWidth;

        public int SpotSourcePixelHeight => _activeFullRaw?.Height ?? ReferencePixelHeight;

        /// <summary>The full canvas the single-source preview renders at:
        /// the source's display shape less the edit's crop, in pixels.</summary>
        public (int Width, int Height) RetouchCanvasSize(int sourceWidth, int sourceHeight) =>
            SpotCoordinateMapper.CanvasSize(CurrentEdit, sourceWidth, sourceHeight);

        private bool CanUseSingleSourceRetouch(EditorPhotoItem photo)
        {
            if (!IsGreyCardPreviewActive || _activeFullRaw == null || _activeSeamFullImage == null)
            {
                return false;
            }
            if (IsCropMode || IsComparingOriginal)
            {
                return false;
            }
            return photo.EditParameters.Spots.Count > 0;
        }

        private string BuildRetouchSourceKey(
            EditorPhotoItem photo, RawEditParameters snapshot, float baseLift,
            float asShotKelvin, float asShotTint)
        {
            DecodedLinearRaw raw = _activeFullRaw!;
            float aspect = raw.Width / (float)Math.Max(1, raw.Height);
            string edit = GreyCardEditMapper.ToJson(
                snapshot, baseLift, aspect, asShotKelvin: asShotKelvin, asShotTint: asShotTint);
            return string.Join(
                '|',
                photo.FilePath,
                raw.Width.ToString(),
                raw.Height.ToString(),
                GetActiveMaskOverlayId() ?? "-",
                GetVisualizePointColorTarget()?.ToString() ?? "-",
                MaskOverlayStyleMode.ToString(),
                VisualizeSpots ? "spots" : "-",
                edit);
        }

        private async Task<RetouchSourceFrame?> EnsureRetouchSourceAsync(
            EditorPhotoItem photo, RawEditParameters snapshot, float baseLift,
            float asShotKelvin, float asShotTint, CancellationToken ct)
        {
            DecodedLinearRaw raw = _activeFullRaw!;
            string key = BuildRetouchSourceKey(photo, snapshot, baseLift, asShotKelvin, asShotTint);
            if (_retouchSource != null && string.Equals(_retouchSource.Key, key, StringComparison.Ordinal))
            {
                return _retouchSource;
            }

            await _retouchSourceGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
            // A render that was already running may have filled the entry
            // while this call waited for the gate.
            if (_retouchSource != null && string.Equals(_retouchSource.Key, key, StringComparison.Ordinal))
            {
                return _retouchSource;
            }

            (int canvasW, int canvasH) = SpotCoordinateMapper.CanvasSize(
                snapshot, raw.Width, raw.Height);
            var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                ForceNeutralCompare: false,
                IsCroppedCanvas: true,
                OverlayMaskId: GetActiveMaskOverlayId(),
                VisualizePointColor: GetVisualizePointColorTarget(),
                OverlayStyle: MaskOverlayStyleMode,
                VisualizeSpots: VisualizeSpots,
                IsInteractiveDraft: false,
                ApplyStraighten: true,
                UseFullResolution: true,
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
            var source = new RetouchSourceFrame
            {
                Bitmap = bitmap,
                Width = frame.Width,
                Height = frame.Height,
                Key = key,
                Histogram = frame.Histogram,
                ElapsedMs = sw.ElapsedMilliseconds
            };
            _retouchSource = source;
            return source;
            }
            finally
            {
                _retouchSourceGate.Release();
            }
        }

        private async Task<bool> TryRenderRetouchFitPreviewAsync(long gen)
        {
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null)
            {
                return false;
            }
            if (!CanUseSingleSourceRetouch(photo))
            {
                if (photo.EditParameters.Spots.Count == 0 || IsComparingOriginal)
                {
                    _retouchSource = null;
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
            Dispatcher.UIThread.Post(() => IsRendering = true);
            Dispatcher.UIThread.Post(() => IsRetouchRefining = true);
            try
            {
                RetouchSourceFrame? source = await EnsureRetouchSourceAsync(
                    photo, snapshot, baseLift, asShotK, asShotTint, ct).ConfigureAwait(false);
                if (source == null || ct.IsCancellationRequested ||
                    Interlocked.Read(ref _renderGeneration) != gen)
                {
                    return true;
                }

                var histL = BuildHistogramPolygon(source.Histogram.Luma);
                var histR = BuildHistogramPolygon(source.Histogram.R);
                var histG = BuildHistogramPolygon(source.Histogram.G);
                var histB = BuildHistogramPolygon(source.Histogram.B);
                Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen)
                    {
                        return;
                    }
                    PreviewBitmap = source.Bitmap;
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
                    Dispatcher.UIThread.Post(() => IsRendering = false);
                    Dispatcher.UIThread.Post(() => IsRetouchRefining = false);
                }
            }
            return true;
        }

        private async Task<bool> TryRenderRetouchRegionPreviewAsync(
            long gen, int roiX, int roiY, int roiW, int roiH)
        {
            EditorPhotoItem? photo = SelectedPhoto;
            if (photo == null)
            {
                return false;
            }
            if (!CanUseSingleSourceRetouch(photo))
            {
                if (photo.EditParameters.Spots.Count == 0 || IsComparingOriginal)
                {
                    _retouchSource = null;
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
            Dispatcher.UIThread.Post(() => IsRetouchRefining = true);
            try
            {
                RetouchSourceFrame? source = await EnsureRetouchSourceAsync(
                    photo, snapshot, baseLift, asShotK, asShotTint, ct).ConfigureAwait(false);
                if (source == null || ct.IsCancellationRequested)
                {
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
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen)
                        {
                            return;
                        }
                        PreviewBitmap = source.Bitmap;
                        RoiPreviewBitmap = null;
                        if (ReferencePixelWidth != source.Width) ReferencePixelWidth = source.Width;
                        if (ReferencePixelHeight != source.Height) ReferencePixelHeight = source.Height;
                        HistLumaPoints = histL;
                        HistRedPoints = histR;
                        HistGreenPoints = histG;
                        HistBluePoints = histB;
                    });
                    return true;
                }

                RenderedPhotoResult crop = CropRetouchSource(source, x0, y0, w, h);
                if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen)
                {
                    return true;
                }
                var hL = BuildHistogramPolygon(crop.HistLuma);
                var hR = BuildHistogramPolygon(crop.HistR);
                var hG = BuildHistogramPolygon(crop.HistG);
                var hB = BuildHistogramPolygon(crop.HistB);
                Dispatcher.UIThread.Post(() =>
                {
                    if (ct.IsCancellationRequested || Interlocked.Read(ref _renderGeneration) != gen)
                    {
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
                    Dispatcher.UIThread.Post(() => IsRetouchRefining = false);
                }
            }
            return true;
        }

        private static RenderedPhotoResult CropRetouchSource(
            RetouchSourceFrame source, int x0, int y0, int w, int h)
        {
            var bgra = new byte[w * h * 4];
            using (var fb = source.Bitmap.Lock())
            {
                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    IntPtr src = fb.Address + (y0 + y) * fb.RowBytes + x0 * 4;
                    Marshal.Copy(src, bgra, y * rowBytes, rowBytes);
                }
            }
            HistogramData histogram = GreyCardRenderEngine.BuildHistogram(bgra);
            return new RenderedPhotoResult(
                w, h, bgra,
                histogram.R, histogram.G, histogram.B, histogram.Luma);
        }
    }
}