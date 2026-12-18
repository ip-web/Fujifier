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
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// IR-005 / H2B-002 / A1-014: one owner for everything the editor view
    /// model starts. Teardown is idempotent, cancels the work it owns, drains
    /// the tasks it tracks, releases the images and bitmaps those tasks were
    /// reading, and disposes the render engine last.
    /// </summary>
    public sealed partial class PhotoEditorViewModel : IAsyncDisposable
    {
        private readonly object _disposeLock = new();
        private Task? _disposeTask;
        private int _disposed;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        /// <summary>
        /// Runs the teardown once. Every caller awaits the same task; the
        /// caller that starts it runs the synchronous cancellation on its
        /// own thread (the UI thread when the editor window closes).
        /// </summary>
        public ValueTask DisposeAsync()
        {
            lock (_disposeLock)
            {
                _disposeTask ??= DisposeCoreAsync();
                return new ValueTask(_disposeTask);
            }
        }

        private async Task DisposeCoreAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            _suppressRender = true;
            // Invalidate every posted result before its token is observed.
            Interlocked.Increment(ref _renderGeneration);
            Interlocked.Increment(ref _thumbGeneration);
            Interlocked.Increment(ref _scopeGeneration);
            Interlocked.Increment(ref _beforeRenderGeneration);
            Interlocked.Increment(ref _secondaryRenderGeneration);
            Interlocked.Increment(ref _compareGeneration);

            // 1. Cancel what this view model owns, outside every lock (a
            // cancellation callback may take the render or CTS lock).
            CancellationTokenSource? decode, render, thumb, retouchPreview, draft;
            lock (_ctsLock)
            {
                decode = _decodeCts; _decodeCts = null;
                render = _renderCts; _renderCts = null;
                thumb = _thumbCts; _thumbCts = null;
                retouchPreview = _retouchPreviewCts; _retouchPreviewCts = null;
                draft = _interactiveDraftCts; _interactiveDraftCts = null;
            }
            CancelQuietly(decode);
            CancelQuietly(render);
            CancelQuietly(thumb);
            CancelQuietly(retouchPreview);
            CancelQuietly(draft);
            CancelQuietly(Interlocked.Exchange(ref _settleRefineCts, null));
            CancelZoomedRegionRefresh();
            CancelQuietly(Interlocked.Exchange(ref _maskRefineCts, null));
            CancelQuietly(Interlocked.Exchange(ref _fitViewportCts, null));
            CancellationTokenSource? retouchSettle = Interlocked.Exchange(ref _retouchSettleCts, null);
            CancelQuietly(retouchSettle);
            CancellationTokenSource? lutPrewarm = Interlocked.Exchange(ref _lutPrewarmCts, null);
            CancelQuietly(lutPrewarm);
            // The prewarm task only reads the token, and a cancelled source
            // keeps reporting cancellation after dispose.
            lutPrewarm?.Dispose();
            CancelIdleWarm(abortHostWarm: true);
            // The host drag loop owns a claim and may be awaiting the host:
            // stop it so its finally releases the claim before teardown.
            EndHostDragTracking();

            // 2. The viewport device reads the engine and the open image:
            // tear it down and chain its teardown task instead of blocking.
            Task viewportTeardown = DisposeViewportHost();

            // 3. Drain the tasks whose work touches the images below.
            Task? decodeTask = _decodeTask; _decodeTask = null;
            Task? draftTask = _interactiveDraftTask; _interactiveDraftTask = null;
            Task? retouchTask = _retouchSettleTask; _retouchSettleTask = null;
            Task? hostDragTask = _hostDragTask; _hostDragTask = null;
            await AwaitQuietlyAsync(decodeTask);
            await AwaitQuietlyAsync(draftTask);
            await AwaitQuietlyAsync(retouchTask);
            await AwaitQuietlyAsync(hostDragTask);
            await AwaitQuietlyAsync(viewportTeardown);
            // The developed-source cache outlives the hosts, not the editor.
            _viewportSourceCache.Clear();
            retouchSettle?.Dispose();

            // 4. Release the retouch source and every open image. The
            // selection setter retires the preview/full/seam images through
            // the same paths the editor uses while running.
            ReleaseRetouchSource();
            SelectedPhoto = null;
            ReleaseOpenImages();

            // 5. Clear every bitmap owner, then drain the retire queue.
            ReleaseOwnedBitmaps();
            _bitmapRetiree.DisposeAll();

            // 6. The filmstrip items own thumbnails and a load token.
            var items = new List<EditorPhotoItem>(Photos);
            Photos.Clear();
            foreach (EditorPhotoItem item in items)
            {
                item.Dispose();
            }
            FilmOptions.Clear();

            // 7. Persist whatever the catalog still holds, then dispose the
            // engine last: it waits for its native leases.
            try
            {
                _catalogService.FlushSave();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PhotoEditor] catalogue flush during dispose failed: {ex}");
            }
            await _renderEngineSeam.DisposeAsync().ConfigureAwait(false);
        }

        private static void CancelQuietly(CancellationTokenSource? cts)
        {
            if (cts == null)
            {
                return;
            }
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException ex)
            {
                Debug.WriteLine($"[PhotoEditor] cancellation callback failed: {ex}");
            }
        }

        private static async Task AwaitQuietlyAsync(Task? task)
        {
            if (task == null)
            {
                return;
            }
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PhotoEditor] owned task ended with an error during dispose: {ex}");
            }
        }

        /// <summary>Disposes the seam and open-image fields exactly once
        /// each; the same image can sit in several slots.</summary>
        private void ReleaseOpenImages()
        {
            var seen = new HashSet<IOpenImage>();
            void Release(ref IOpenImage? slot)
            {
                IOpenImage? image = slot;
                slot = null;
                if (image != null && seen.Add(image))
                {
                    try
                    {
                        image.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[PhotoEditor] open image release failed: {ex}");
                    }
                }
            }

            Release(ref _activeSeamFullImage);
            Release(ref _activeSeamDisplayImage);
            Release(ref _activePreviewOpenImage);
            Release(ref _activeFullOpenImage);
        }

        /// <summary>Drops the view model's bitmap references and queues each
        /// one for release; call before <see cref="BitmapRetiree.DisposeAll"/>.</summary>
        private void ReleaseOwnedBitmaps()
        {
            void Retire(ref WriteableBitmap? slot)
            {
                WriteableBitmap? bitmap = slot;
                slot = null;
                _bitmapRetiree.Retire(bitmap);
            }

            Retire(ref _previewBitmap);
            Retire(ref _roiPreviewBitmap);
            Retire(ref _fitFrameBitmap);
            _fitFrameKey = null;
            Retire(ref _scopeBitmap);
            Retire(ref _beforePreviewBitmap);
            Retire(ref _compareCandidateBitmap);
            Retire(ref _referenceBitmap);
            Retire(ref _cachedCompareBitmap);
            Retire(ref _cachedGradedBitmap);
            for (int i = 0; i < _scopeSlots.Length; i++)
            {
                WriteableBitmap? bitmap = _scopeSlots[i];
                _scopeSlots[i] = null;
                _bitmapRetiree.Retire(bitmap);
            }
            for (int i = 0; i < _dragWbPool.Length; i++)
            {
                WriteableBitmap? bitmap = _dragWbPool[i];
                _dragWbPool[i] = null;
                _bitmapRetiree.Retire(bitmap);
            }
            foreach (EditorFilmOption option in FilmOptions)
            {
                WriteableBitmap? bitmap = option.ThumbnailPreview;
                option.ThumbnailPreview = null;
                _bitmapRetiree.Retire(bitmap);
            }

            // Pixel caches: large arrays that only the view model holds.
            ClearLensRawCaches();
            _cachedHistRaw = null;
            _cachedHistSourceRef = null;
            _lastScopeBgra = null;
        }
    }
}
