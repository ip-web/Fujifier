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
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Fujify.Services;

namespace Fujify.ViewModels
{
    /// <summary>Preview decode of the shared viewer: one cancellable 2048px decode per item.</summary>
    public sealed partial class PhotoViewerViewModel
    {
        // One 2048px decode at a time: a burst of swipes used to start several multi-MB
        // decodes that were all discarded except the last. Waiters observe cancellation and
        // exit without decoding, so the newest request wins the next slot.
        private readonly SemaphoreSlim _previewGate = new(1, 1);
        private CancellationTokenSource? _previewCts;
        private Bitmap? _preview;
        private bool _isPreviewLoading;

        /// <summary>Viewer-sized decode of the current item; <c>null</c> until it is ready.</summary>
        public Bitmap? PreviewBitmap
        {
            get => _preview;
            private set
            {
                if (SetProperty(ref _preview, value))
                {
                    OnPropertyChanged(nameof(HasPreview));
                    OnPropertyChanged(nameof(HasNoPreview));
                }
            }
        }

        public bool HasPreview => _preview != null;

        /// <summary>No preview-sized decode and no grid thumbnail: the viewer shows its empty state.</summary>
        public bool HasNoPreview => _preview == null && (_currentItem == null || !_currentItem.HasThumbnail);

        public bool IsPreviewLoading
        {
            get => _isPreviewLoading;
            private set => SetProperty(ref _isPreviewLoading, value);
        }

        private void StartPreviewLoad(IPhotoViewerItem item)
        {
            CancelPreviewLoad();

            if (!item.IsPhoto)
            {
                SetPreviewLoading(false);
                return;
            }

            SetPreviewLoading(true);
            var cts = new CancellationTokenSource();
            _previewCts = cts;
            _ = LoadPreviewAsync(item, cts);
        }

        private async Task LoadPreviewAsync(IPhotoViewerItem item, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            bool acquired = false;
            try
            {
                await _previewGate.WaitAsync(ct).ConfigureAwait(false);
                acquired = true;
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                // Library catalog entries can be SAF/content paths; the platform materializer is
                // the single seam that turns them into a readable local path.
                string readablePath = DialogService.PlatformFileMaterializer?.Invoke(item.FilePath) ?? item.FilePath;
                Bitmap? preview = await Task.Run(
                    () => _thumbnailService.GeneratePreview(readablePath, PreviewMaxDimension), ct).ConfigureAwait(false);
                if (preview == null)
                {
                    return;
                }

                if (ct.IsCancellationRequested)
                {
                    preview.Dispose();
                    return;
                }

                void Apply()
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(_previewCts, cts) || !IsOpen || !ReferenceEquals(CurrentItem, item))
                    {
                        preview.Dispose();
                        return;
                    }

                    DisposePreview();
                    PreviewBitmap = preview;
                    IsPreviewLoading = false;
                }

                if (Dispatcher.UIThread.CheckAccess())
                {
                    Apply();
                }
                else
                {
                    Dispatcher.UIThread.Post(Apply);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PhotoViewer] Preview failed for {item.FileName}: {ex.Message}");
            }
            finally
            {
                if (acquired)
                {
                    _previewGate.Release();
                }

                if (Dispatcher.UIThread.CheckAccess())
                {
                    if (ReferenceEquals(_previewCts, cts))
                    {
                        IsPreviewLoading = false;
                    }
                }
                else
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_previewCts, cts))
                        {
                            IsPreviewLoading = false;
                        }
                    });
                }
            }
        }

        private void CancelPreviewLoad()
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                IsPreviewLoading = false;
            }
            else
            {
                Dispatcher.UIThread.Post(() => IsPreviewLoading = false);
            }

            _previewCts?.Cancel();
            // Not disposed here: an in-flight decode still holds this token while it unwinds.
            // The source owns no unmanaged handle (WaitHandle is never touched), so the GC
            // reclaims it instead of risking an ObjectDisposedException in the decode.
            _previewCts = null;
            DisposePreview();
        }

        /// <summary>Stops the preview decode and drops its bitmap (used when the view detaches).</summary>
        internal void ReleasePreview() => CancelPreviewLoad();

        /// <summary>Restarts the preview decode for the current item after a reattach.</summary>
        internal void ReloadPreview()
        {
            if (IsOpen && _currentItem != null)
            {
                StartPreviewLoad(_currentItem);
            }
        }

        private void SetPreviewLoading(bool value)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                IsPreviewLoading = value;
            }
            else
            {
                Dispatcher.UIThread.Post(() => IsPreviewLoading = value);
            }
        }

        private void DisposePreview()
        {
            var previous = _preview;
            PreviewBitmap = null;
            previous?.Dispose();
        }
    }
}
