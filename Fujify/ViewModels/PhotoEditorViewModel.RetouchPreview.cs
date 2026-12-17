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
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Common;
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
            public required WriteableBitmap Bitmap { get; set; }
            public required int Width { get; init; }
            public required int Height { get; init; }
            public required string Key { get; set; }
            public required HistogramData Histogram { get; init; }
            public required long ElapsedMs { get; init; }
            /// <summary>S43: the edit the pixels show, for the next
            /// dirty-rectangle difference.</summary>
            public required RawEditParameters Edit { get; set; }
            /// <summary>S43: the edit without the spots, as the last
            /// whole-frame develop was made; the region rail serves
            /// only this same upstream.</summary>
            public required string UpstreamKey { get; set; }
            /// <summary>S43: an incremental update is shown; an idle
            /// full render replaces it when it differs.</summary>
            public bool NeedsFullSettle { get; set; }
        }

        private RetouchSourceFrame? _retouchSource;
        private CancellationTokenSource? _retouchPreviewCts;
        private CancellationTokenSource? _retouchSettleCts;
        private Task? _retouchSettleTask;

        /// <summary>S43: the rectangle the last incremental spot update
        /// recomposited, for the tests and diagnostics; null after a
        /// whole-frame develop.</summary>
        internal (int X, int Y, int W, int H)? LastRetouchDirtyRect { get; private set; }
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
            // A1-009: with the full-resolution preview off the display pipeline
            // renders the proxy, so the full-source retouch rail must stand down.
            if (!IsFullResolutionPreview)
            {
                return false;
            }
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
                "-",
                edit);
        }

        /// <summary>S43: everything about the entry but the spots. A
        /// spot edit leaves it the same and the engine's whole-frame
        /// base is still the one the picture was made from; any other
        /// change moves it and the editor renders the whole frame.</summary>
        private string BuildRetouchUpstreamKey(
            EditorPhotoItem photo, RawEditParameters snapshot, float baseLift,
            float asShotKelvin, float asShotTint)
        {
            DecodedLinearRaw raw = _activeFullRaw!;
            float aspect = raw.Width / (float)Math.Max(1, raw.Height);
            RawEditParameters upstream = snapshot.Clone();
            upstream.Spots.Clear();
            string edit = GreyCardEditMapper.ToJson(
                upstream, baseLift, aspect, asShotKelvin: asShotKelvin, asShotTint: asShotTint);
            return string.Join(
                '|',
                photo.FilePath,
                raw.Width.ToString(),
                raw.Height.ToString(),
                GetActiveMaskOverlayId() ?? "-",
                GetVisualizePointColorTarget()?.ToString() ?? "-",
                MaskOverlayStyleMode.ToString(),
                "-",
                edit);
        }

        /// <summary>S43: whether the shown bitmap may be updated in
        /// place: the region rail cannot reproduce a crop, a turn, a
        /// tilt, a glow, a mask, a dehaze or the overlay markers, and
        /// the whole-frame measurements must come from the same edit.</summary>
        private bool CanUpdateRetouchIncrementally(
            RawEditParameters snapshot, out string? reason)
        {
            reason = null;
            if (_retouchSource == null)
            {
                return false;
            }
            if (snapshot.Spots.Count == 0)
            {
                reason = "no spots";
                return false;
            }
            if (snapshot.HasGeometryTransform)
            {
                reason = "geometry";
                return false;
            }
            if (snapshot.Masks.Count > 0)
            {
                reason = "masks";
                return false;
            }
            if (snapshot.HighlightDiffusion > 0.005f || snapshot.Halation > 0.005f)
            {
                reason = "diffusion or halation";
                return false;
            }
            if (GetActiveMaskOverlayId() != null || GetVisualizePointColorTarget() != null)
            {
                reason = "an overlay";
                return false;
            }
            return true;
        }

        /// <summary>S43: the pixels the changed spots touch in the
        /// full canvas: the union of the old and new cover discs of
        /// every spot that was added, moved, resized, retuned or
        /// removed. A change the rail cannot bound answers false and
        /// the caller renders the whole frame.</summary>
        private bool TryComputeRetouchDirtyRect(
            RawEditParameters before, RawEditParameters after,
            int width, int height, out (int X, int Y, int W, int H) rect)
        {
            rect = default;
            if (before.HasGeometryTransform != after.HasGeometryTransform)
            {
                return false;
            }
            float aspect = SpotSourceAspect;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
            bool any = false;
            var oldById = before.Spots.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var newIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpotAdjustment spot in after.Spots)
            {
                newIds.Add(spot.Id);
                oldById.TryGetValue(spot.Id, out SpotAdjustment? old);
                if (old != null && SpotsEquivalent(old, spot))
                {
                    continue;
                }
                if (old != null && !AddSpotFootprint(before, old, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                if (!AddSpotFootprint(after, spot, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                any = true;
            }
            foreach (SpotAdjustment old in before.Spots)
            {
                if (newIds.Contains(old.Id))
                {
                    continue;
                }
                if (!AddSpotFootprint(before, old, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                any = true;
            }
            if (!any)
            {
                return false;
            }
            int x0 = Math.Clamp(minX, 0, width);
            int y0 = Math.Clamp(minY, 0, height);
            int x1 = Math.Clamp(maxX, 0, width);
            int y1 = Math.Clamp(maxY, 0, height);
            if (x1 <= x0 || y1 <= y0)
            {
                return false;
            }
            long area = (long)(x1 - x0) * (y1 - y0);
            if (area > (long)width * height / 5)
            {
                return false;
            }
            rect = (x0, y0, x1 - x0, y1 - y0);
            return true;
        }

        private static bool SpotsEquivalent(SpotAdjustment a, SpotAdjustment b)
        {
            if (a.Mode != b.Mode || a.Size != b.Size || a.Feather != b.Feather ||
                a.Opacity != b.Opacity ||
                a.SourceOffsetX != b.SourceOffsetX || a.SourceOffsetY != b.SourceOffsetY ||
                a.Points.Count != b.Points.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Points.Count; i++)
            {
                if (a.Points[i].X != b.Points[i].X || a.Points[i].Y != b.Points[i].Y)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool AddSpotFootprint(
            RawEditParameters edit, SpotAdjustment spot, float aspect,
            int width, int height, ref int minX, ref int minY, ref int maxX, ref int maxY)
        {
            if (spot.Points.Count == 0)
            {
                return true;
            }
            double radius = SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, width) + 2.0;
            foreach (MaskStrokePoint point in spot.Points)
            {
                (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(
                    edit, point.X, point.Y, aspect);
                double px = nx * width;
                double py = ny * width;
                minX = Math.Min(minX, (int)Math.Floor(px - radius));
                minY = Math.Min(minY, (int)Math.Floor(py - radius));
                maxX = Math.Max(maxX, (int)Math.Ceiling(px + radius));
                maxY = Math.Max(maxY, (int)Math.Ceiling(py + radius));
            }
            return true;
        }

        /// <summary>S43: the region's BGRA into the source bitmap, and
        /// nothing else in it.</summary>
        private static void CompositeRetouchRegion(
            WriteableBitmap bitmap, int x, int y, int w, int h, byte[] bgra)
        {
            using var fb = bitmap.Lock();
            int rowBytes = w * 4;
            for (int row = 0; row < h; row++)
            {
                Marshal.Copy(
                    bgra, row * rowBytes,
                    fb.Address + (y + row) * fb.RowBytes + x * 4,
                    rowBytes);
            }
        }

        /// <summary>A2-002: seeds a back buffer with the shown pixels so the
        /// worker can composite one region without writing the visible bitmap.</summary>
        private static void CopyBitmap(WriteableBitmap from, WriteableBitmap to)
        {
            using var src = from.Lock();
            using var dst = to.Lock();
            int rowBytes = Math.Min(src.RowBytes, dst.RowBytes);
            int rows = Math.Min(src.Size.Height, dst.Size.Height);
            byte[] row = ArrayPool<byte>.Shared.Rent(rowBytes);
            try
            {
                for (int y = 0; y < rows; y++)
                {
                    Marshal.Copy(src.Address + y * src.RowBytes, row, 0, rowBytes);
                    Marshal.Copy(row, 0, dst.Address + y * dst.RowBytes, rowBytes);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(row);
            }
        }

        /// <summary>
        /// A2-002: publishes a worker-composited back buffer on the UI thread and
        /// waits for that swap before the source is reused. The bitmap being shown
        /// is never written by the worker; it is retired after the rebind.
        /// </summary>
        private async Task PublishRetouchSourceBitmapAsync(
            RetouchSourceFrame source, WriteableBitmap back, long generation, CancellationToken ct)
        {
            var swapped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            UiDispatch.Post(() =>
            {
                if (ct.IsCancellationRequested || IsDisposed ||
                    Interlocked.Read(ref _renderGeneration) != generation ||
                    !ReferenceEquals(_retouchSource, source))
                {
                    // A stale swap must not rebind after a photo switch or
                    // teardown; the back buffer was never shown.
                    _bitmapRetiree.Retire(back);
                    swapped.TrySetCanceled(CancellationToken.None);
                    return;
                }
                WriteableBitmap old = source.Bitmap;
                source.Bitmap = back;
                if (ReferenceEquals(PreviewBitmap, old))
                {
                    PreviewBitmap = back;
                }
                else
                {
                    OnPropertyChanged(nameof(PreviewBitmap));
                }
                _bitmapRetiree.RetireIfUnreferenced(old);
                swapped.TrySetResult();
            });
            await swapped.Task.WaitAsync(ct).ConfigureAwait(false);
        }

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

        /// <summary>S43: drop the single source and the engine's
        /// whole-frame base with it: spots cleared, or the picture
        /// going away.</summary>
        private void ReleaseRetouchSource()
        {
            ReleaseRetouchSourceForImage(_activeSeamFullImage);
        }

        /// <summary>S43: the source and the engine's whole-frame base
        /// for one image, released when it is disposed.</summary>
        internal void ReleaseRetouchSourceForImage(IOpenImage? image)
        {
            CancellationTokenSource? settle = Interlocked.Exchange(ref _retouchSettleCts, null);
            try { settle?.Cancel(); } catch { }
            RetouchSourceFrame? oldSource = _retouchSource;
            _retouchSource = null;
            LastRetouchDirtyRect = null;
            _bitmapRetiree.RetireIfUnreferenced(oldSource?.Bitmap);
            if (image != null)
            {
                RenderEngineSeam.GreyCardEngine(_renderEngineSeam)?.ReleaseRetouchCache(image);
            }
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
                        CopyBitmap(retouch.Bitmap, back);
                        CompositeRetouchRegion(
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
            if (old != null && old.NeedsFullSettle && BitmapsEqual(old.Bitmap, bitmap))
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

        /// <summary>S43: whether two bitmaps hold the same bytes, for a
        /// settle that changed nothing.</summary>
        private static bool BitmapsEqual(WriteableBitmap a, WriteableBitmap b)
        {
            if (a.PixelSize != b.PixelSize)
            {
                return false;
            }
            using var fa = a.Lock();
            using var fb = b.Lock();
            if (fa.RowBytes != fb.RowBytes)
            {
                return false;
            }
            int bytes = fa.RowBytes * fa.Size.Height;
            const int chunk = 256 * 1024;
            byte[] bufA = ArrayPool<byte>.Shared.Rent(chunk);
            byte[] bufB = ArrayPool<byte>.Shared.Rent(chunk);
            try
            {
                for (int offset = 0; offset < bytes; offset += chunk)
                {
                    int n = Math.Min(chunk, bytes - offset);
                    Marshal.Copy(fa.Address + offset, bufA, 0, n);
                    Marshal.Copy(fb.Address + offset, bufB, 0, n);
                    if (!bufA.AsSpan(0, n).SequenceEqual(bufB.AsSpan(0, n)))
                    {
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bufA);
                ArrayPool<byte>.Shared.Return(bufB);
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
