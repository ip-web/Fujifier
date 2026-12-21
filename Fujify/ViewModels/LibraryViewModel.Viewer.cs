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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Library half of the shared viewer: hosts <see cref="PhotoViewerViewModel"/> over the
    /// filtered Library ordering, and runs the lazy, LRU-bounded thumbnail pipeline that keeps a
    /// folder of thousands of RAWs responsive without decoding full-resolution images.
    /// </summary>
    public sealed partial class LibraryViewModel
    {
        private const int ThumbnailConcurrency = 3;

        private ThumbnailCache _thumbnailCache = null!;
        private CancellationTokenSource? _thumbnailCts;
        // Touched from the UI thread, the decode continuations and ResetThumbnailPipeline.
        private readonly ConcurrentDictionary<string, byte> _pendingThumbnails = new(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim _thumbnailGate = new(ThumbnailConcurrency, ThumbnailConcurrency);
        private readonly Dictionary<string, LibraryPhotoItem> _itemsByPath = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The shared full-screen viewer, also used by the camera gallery.</summary>
        public PhotoViewerViewModel Viewer { get; private set; } = null!;

        /// <summary>Bytes currently held by the decoded-thumbnail cache (for diagnostics and tests).</summary>
        public long ThumbnailCacheBytes => _thumbnailCache.CurrentBytes;

        /// <summary>Number of decoded thumbnails currently cached.</summary>
        public int ThumbnailCacheCount => _thumbnailCache.Count;

        private void InitializeViewerPipeline(ThumbnailCache? thumbnailCache)
        {
            _thumbnailCache = thumbnailCache ?? new ThumbnailCache();
            _thumbnailCache.EntryEvicted += OnThumbnailEvicted;
            Viewer = new PhotoViewerViewModel(this, _thumbnailService);
        }

        private void OpenViewer(LibraryPhotoItem? item)
        {
            if (item == null)
            {
                return;
            }

            int index = FilteredPhotos.IndexOf(item);
            if (index >= 0)
            {
                Viewer.OpenAt(index);
            }
        }

        private void OpenSelectedViewer()
        {
            OpenViewer(SelectedPhoto);
        }

        private void RegisterPhotoItem(LibraryPhotoItem item)
        {
            _itemsByPath[item.FilePath] = item;
        }

        /// <summary>
        /// Called by the grid when a container is realized: serves the LRU cache or starts one
        /// bounded embedded-thumbnail decode. Never decodes a full-resolution image.
        /// </summary>
        public void RequestThumbnail(LibraryPhotoItem? item)
        {
            if (item == null)
            {
                return;
            }

            // Videos have no still frame the embedded extractor understands; scanning a whole
            // clip for a JPEG marker would be pure waste, so the tile stays on its dark frame
            // and the viewer shows its no-preview state.
            if (item.IsVideo)
            {
                return;
            }

            var cached = _thumbnailCache.TryGet(item.FilePath);
            if (cached != null)
            {
                _thumbnailCache.Pin(item.FilePath);
                item.Thumbnail = cached;
                return;
            }

            if (item.Thumbnail != null)
            {
                _thumbnailCache.Pin(item.FilePath);
                return;
            }

            if (!_pendingThumbnails.TryAdd(item.FilePath, 0))
            {
                return;
            }

            var cts = _thumbnailCts ??= new CancellationTokenSource();
            _ = DecodeThumbnailAsync(item, cts);
        }

        /// <summary>Called when a grid container is recycled: the bitmap may now be evicted.</summary>
        public void ReleaseThumbnail(LibraryPhotoItem? item)
        {
            if (item == null)
            {
                return;
            }

            _thumbnailCache.Unpin(item.FilePath);
        }

        private async Task DecodeThumbnailAsync(LibraryPhotoItem item, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                await _thumbnailGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    string readablePath = DialogService.PlatformFileMaterializer?.Invoke(item.FilePath) ?? item.FilePath;
                    Bitmap? thumbnail = await Task.Run(
                        () => _thumbnailService.GenerateThumbnailEmbeddedOnly(readablePath), ct).ConfigureAwait(false);
                    if (thumbnail == null)
                    {
                        return;
                    }

                    RunOnUi(() =>
                    {
                        if (ct.IsCancellationRequested || !ReferenceEquals(_thumbnailCts, cts))
                        {
                            ThumbnailService.DisposeThumbnailIfOwned(thumbnail);
                            return;
                        }

                        if (!ReferenceEquals(thumbnail, ThumbnailService.CachedPlaceholder))
                        {
                            _thumbnailCache.Add(item.FilePath, thumbnail);
                            _thumbnailCache.Pin(item.FilePath);
                        }

                        item.Thumbnail = thumbnail;
                    });
                }
                finally
                {
                    _thumbnailGate.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Thumbnail failed for {item.FileName}: {ex.Message}");
            }
            finally
            {
                _pendingThumbnails.TryRemove(item.FilePath, out _);
            }
        }

        private void OnThumbnailEvicted(string key, Bitmap bitmap)
        {
            if (_itemsByPath.TryGetValue(key, out var item) && ReferenceEquals(item.Thumbnail, bitmap))
            {
                item.Thumbnail = null;
            }

            ThumbnailService.DisposeThumbnailIfOwned(bitmap);
        }

        /// <summary>Cancels in-flight decodes and drops the cache (folder change / close).</summary>
        private void ResetThumbnailPipeline()
        {
            // Cancel but do not dispose: in-flight decodes still hold this token while they
            // unwind. The source owns no unmanaged handle (WaitHandle is never touched), so it is
            // left to the GC instead of risking an ObjectDisposedException in a decode.
            _thumbnailCts?.Cancel();
            _thumbnailCts = null;
            _pendingThumbnails.Clear();
            _itemsByPath.Clear();

            foreach (var bitmap in _thumbnailCache.Clear())
            {
                ThumbnailService.DisposeThumbnailIfOwned(bitmap);
            }
        }

        private void RemovePhotoItem(LibraryPhotoItem? item)
        {
            if (item == null)
            {
                return;
            }

            _allFolderPhotos.Remove(item);
            FilteredPhotos.Remove(item);
            if (_itemsByPath.TryGetValue(item.FilePath, out var registered) && ReferenceEquals(registered, item))
            {
                _itemsByPath.Remove(item.FilePath);
            }

            item.IsSelected = false;
            var cached = _thumbnailCache.Remove(item.FilePath);
            if (cached != null)
            {
                ThumbnailService.DisposeThumbnailIfOwned(cached);
            }

            item.Dispose();
            RecomputeSelectedCount();
            NotifyPhotoListChanged();
        }

        private async Task<bool> ConfirmDeleteAsync(int count)
        {
            bool cameraFolder = IsCameraFolderScope;
            string title = cameraFolder
                ? (count == 1
                    ? LocalizationManager.Tr("CameraGalleryDeleteConfirmTitle")
                    : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmTitleMultiple", count))
                : (count == 1
                    ? LocalizationManager.Tr("PhotoViewerDeleteConfirmTitle")
                    : LocalizationManager.TrFormat("PhotoViewerDeleteConfirmTitleMultiple", count));
            string message = cameraFolder
                ? (count == 1
                    ? LocalizationManager.Tr("CameraGalleryDeleteConfirmMessage")
                    : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmMessageMultiple", count))
                : (count == 1
                    ? LocalizationManager.Tr("PhotoViewerDeleteConfirmMessage")
                    : LocalizationManager.TrFormat("PhotoViewerDeleteConfirmMessageMultiple", count));

            try
            {
                return await _dialogService.ShowConfirmationAsync(
                    _ownerResolver(),
                    title,
                    message,
                    LocalizationManager.Tr("Delete"),
                    LocalizationManager.Tr("Cancel"));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Delete confirmation failed: {ex.Message}");
                return false;
            }
        }

        private bool DeleteLibraryFile(string filePath)
        {
            try
            {
                // Camera captures are app-created files the user asked to delete; catalog
                // photos are the user's originals and are only ever moved to the trash.
                return IsCameraFolderScope
                    ? FileTrashHelper.DeleteUserCreatedFile(filePath)
                    : FileTrashHelper.SendToTrash(filePath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Delete failed for '{filePath}': {ex.Message}");
                return false;
            }
        }

        private async Task ShowDeleteFailedAsync(IReadOnlyList<string> fileNames)
        {
            string title = LocalizationManager.Tr(
                IsCameraFolderScope ? "CameraGalleryDeleteFailedTitle" : "PhotoViewerDeleteFailedTitle");
            string message = LocalizationManager.TrFormat(
                IsCameraFolderScope ? "CameraGalleryDeleteFailedMessage" : "PhotoViewerDeleteFailedMessage",
                string.Join(", ", fileNames));

            try
            {
                await _dialogService.ShowMessageAsync(_ownerResolver(), title, message, isSuccess: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Delete failure notification failed: {ex.Message}");
            }
        }

        // ---- IPhotoViewerHost: the shared viewer reads the Library ordering and policy. ----

        IReadOnlyList<IPhotoViewerItem> IPhotoViewerHost.ViewerItems => FilteredPhotos;

        /// <summary>Share needs a platform share-sheet hook registered by the head.</summary>
        public bool CanShare =>
            MobileCameraServiceRegistry.PlatformShareFileCallback != null
            || MobileCameraServiceRegistry.PlatformShareFilesCallback != null;

        /// <summary>
        /// Multi-item share for the scoped camera selection bar. A single item can use either
        /// hook; a batch can only be shared when the multi-file hook exists.
        /// </summary>
        public bool CanShareSelection => HasSelection
            && (SelectedPhotosCount == 1
                ? CanShare
                : MobileCameraServiceRegistry.PlatformShareFilesCallback != null);

        /// <summary>
        /// Delete for a selection: in the camera scope only files created by the camera
        /// (<c>FUJI_</c> prefix) qualify, so a stray file in the capture folder is never deleted.
        /// </summary>
        public bool CanDeleteSelection => HasSelection
            && (!IsCameraFolderScope
                || FilteredPhotos.Any(item => item.IsSelected && item.IsCameraCapture));

        /// <summary>True while the scoped camera selection actions are worth showing.</summary>
        public bool ShowCameraSelectionActions => IsCameraFolderScope && HasSelection;

        bool IPhotoViewerHost.CanShare => CanShare;

        bool IPhotoViewerHost.CanOpenInEditor(IPhotoViewerItem item) =>
            _openInEditor != null && (!IsCameraFolderScope || item.IsDng);

        void IPhotoViewerHost.OpenInEditor(IPhotoViewerItem item)
        {
            if (item is LibraryPhotoItem photo)
            {
                OpenTargetsInEditor(photo);
            }
        }

        void IPhotoViewerHost.Share(IReadOnlyList<IPhotoViewerItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            SharePaths(items.Select(item => item.FilePath).ToList());
        }

        private void ShareSelected()
        {
            if (!CanShareSelection)
            {
                return;
            }

            SharePaths(FilteredPhotos.Where(item => item.IsSelected).Select(item => item.FilePath).ToList());
        }

        private void SharePaths(List<string> paths)
        {
            if (paths.Count == 0)
            {
                return;
            }

            MaterializeAndDispatch(paths, resolved =>
            {
                try
                {
                    var files = resolved
                        .Select(path => new CameraShareFile(path, GetShareMimeType(path), System.IO.Path.GetFileName(path)))
                        .ToList();
                    var singleHook = MobileCameraServiceRegistry.PlatformShareFileCallback;
                    if (files.Count == 1 && singleHook != null)
                    {
                        singleHook(files[0]);
                        return;
                    }

                    MobileCameraServiceRegistry.PlatformShareFilesCallback?.Invoke(files);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Library] Share failed: {ex.Message}");
                }
            });
        }

        private async Task DeleteSelectedAsync()
        {
            var selected = FilteredPhotos.Where(item => item.IsSelected).ToList();
            var targets = IsCameraFolderScope
                ? selected.Where(item => item.IsCameraCapture).ToList()
                : selected;
            if (targets.Count == 0)
            {
                return;
            }

            if (!await ConfirmDeleteAsync(targets.Count))
            {
                return;
            }

            var failedNames = new List<string>();
            foreach (var item in targets)
            {
                if (DeleteLibraryFile(item.FilePath))
                {
                    RemovePhotoItem(item);
                }
                else
                {
                    failedNames.Add(item.FileName);
                }
            }

            if (failedNames.Count > 0)
            {
                await ShowDeleteFailedAsync(failedNames);
            }
        }

        Task<bool> IPhotoViewerHost.ConfirmDeleteAsync(int count) => ConfirmDeleteAsync(count);

        bool IPhotoViewerHost.DeleteFile(string filePath)
        {
            if (IsCameraFolderScope
                && !System.IO.Path.GetFileName(filePath).StartsWith(
                    CameraCaptureGalleryService.FileNamePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return DeleteLibraryFile(filePath);
        }

        Task IPhotoViewerHost.ShowDeleteFailedAsync(IReadOnlyList<string> fileNames) => ShowDeleteFailedAsync(fileNames);

        void IPhotoViewerHost.RemoveViewerItem(IPhotoViewerItem item)
        {
            if (item is LibraryPhotoItem photo)
            {
                RemovePhotoItem(photo);
            }
        }

        private static string GetShareMimeType(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".dng" => "image/x-adobe-dng",
            ".raf" => "image/x-fuji-raf",
            ".arw" => "image/x-sony-arw",
            ".nef" => "image/x-nikon-nef",
            ".cr2" => "image/x-canon-cr2",
            ".cr3" => "image/x-canon-cr3",
            ".orf" => "image/x-olympus-orf",
            ".rw2" => "image/x-panasonic-rw2",
            ".pef" => "image/x-pentax-pef",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            ".m4v" => "video/x-m4v",
            _ => "image/tiff"
        };
    }
}
