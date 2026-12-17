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
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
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

        /// <summary>S43: the dirty rectangle of a spot edit, computed by the
        /// pure region math; the source aspect is this frame's.</summary>
        private bool TryComputeRetouchDirtyRect(
            RawEditParameters before, RawEditParameters after,
            int width, int height, out (int X, int Y, int W, int H) rect) =>
            RetouchRegionMath.TryComputeDirtyRect(
                before, after, SpotSourceAspect, width, height, out rect);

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

        /// <summary>S43: the source's pixels as a result, for the zoomed
        /// region rail.</summary>
        private static RenderedPhotoResult CropRetouchSource(
            RetouchSourceFrame source, int x0, int y0, int w, int h) =>
            RetouchRegionMath.CropSource(source.Bitmap, x0, y0, w, h);
    }
}
