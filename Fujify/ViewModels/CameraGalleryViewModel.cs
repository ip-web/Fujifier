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
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services;
using Fujify.Services.Camera;

namespace Fujify.ViewModels
{
    /// <summary>One camera output shown as a square thumbnail in the in-app gallery.</summary>
    public sealed class CameraGalleryItemViewModel : ViewModelBase, IDisposable
    {
        private Bitmap? _thumbnail;

        public CameraGalleryItemViewModel(CameraCaptureEntry entry)
        {
            FilePath = entry.FilePath;
            Kind = entry.Kind;
            TimestampUtc = entry.TimestampUtc;
            FileSizeBytes = entry.FileSizeBytes;
            DisplayName = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? Path.GetFileName(entry.FilePath)
                : entry.DisplayName;
            FileName = Path.GetFileName(entry.FilePath);
            MimeType = CameraCaptureGalleryService.GetMimeType(entry.Kind);
        }

        public string FilePath { get; }
        public string FileName { get; }
        public string DisplayName { get; }
        public CameraCaptureKind Kind { get; }
        public DateTime TimestampUtc { get; }
        public long FileSizeBytes { get; }
        public string MimeType { get; }

        public bool IsDng => Kind == CameraCaptureKind.Dng;
        public bool IsVideo => Kind == CameraCaptureKind.Video;
        public bool IsJpeg => Kind == CameraCaptureKind.Jpeg;
        public bool IsPhoto => !IsVideo;

        public string SizeLabel => FileSizeBytes >= 1024 * 1024
            ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB"
            : $"{Math.Max(1, FileSizeBytes / 1024)} KB";

        public string TimestampLabel => TimestampUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

        public Bitmap? Thumbnail
        {
            get => _thumbnail;
            set
            {
                if (SetProperty(ref _thumbnail, value))
                {
                    OnPropertyChanged(nameof(HasThumbnail));
                    OnPropertyChanged(nameof(HasNoThumbnail));
                }
            }
        }

        public bool HasThumbnail => _thumbnail != null;
        public bool HasNoThumbnail => _thumbnail == null;

        public void Dispose()
        {
            var bitmap = _thumbnail;
            _thumbnail = null;
            if (bitmap != null && !ReferenceEquals(bitmap, ThumbnailService.CachedPlaceholder))
            {
                bitmap.Dispose();
            }
        }
    }

    /// <summary>
    /// Browsable grid of the files written by the in-app camera, plus the full-screen viewer used
    /// to inspect one capture at a time (paging, pinch/pan/double-tap zoom, share and open-in-editor).
    /// Refreshes from the staging directory, loads thumbnails off the UI thread, and exposes
    /// open-in-editor / share / close actions.
    /// </summary>
    public sealed class CameraGalleryViewModel : ViewModelBase
    {
        /// <summary>Viewer decode bound: large enough for pinch detail, small enough for mobile memory.</summary>
        public const int PreviewMaxDimension = 2048;

        private readonly CameraCaptureGalleryService _service;
        private readonly IThumbnailService _thumbnailService;
        private readonly Action<string>? _openInEditor;
        private readonly Action? _closeRequested;

        private CancellationTokenSource? _refreshCts;
        private CancellationTokenSource? _previewCts;
        private bool _isBusy;
        private bool _isEmpty = true;
        private CameraGalleryItemViewModel? _selectedItem;
        private bool _isDetailOpen;
        private int _selectedIndex = -1;
        private Bitmap? _preview;
        private bool _isPreviewLoading;

        public CameraGalleryViewModel(
            CameraCaptureGalleryService? service = null,
            IThumbnailService? thumbnailService = null,
            Action<string>? openInEditor = null,
            Action? closeRequested = null)
        {
            _service = service ?? new CameraCaptureGalleryService();
            _thumbnailService = thumbnailService ?? new ThumbnailService();
            _openInEditor = openInEditor;
            _closeRequested = closeRequested;

            RefreshCommand = new AsyncRelayCommand(RefreshAsync);
            CloseCommand = new RelayCommand(Close);
            SelectCommand = new RelayCommand<CameraGalleryItemViewModel>(Select);
            CloseDetailCommand = new RelayCommand(CloseDetail);
            NextCommand = new RelayCommand(Next, () => CanGoNext);
            PreviousCommand = new RelayCommand(Previous, () => CanGoPrevious);
            OpenInEditorCommand = new RelayCommand<CameraGalleryItemViewModel>(OpenInEditor, item => item != null && item.IsDng && _openInEditor != null);
            ShareCommand = new RelayCommand<CameraGalleryItemViewModel>(Share, item => item != null && MobileCameraServiceRegistry.PlatformShareFileCallback != null);
        }

        public ObservableCollection<CameraGalleryItemViewModel> Items { get; } = new();

        public ICommand RefreshCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand SelectCommand { get; }
        public ICommand CloseDetailCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand PreviousCommand { get; }
        public ICommand OpenInEditorCommand { get; }
        public ICommand ShareCommand { get; }

        /// <summary>Pinch / pan / double-tap state applied by the view's render transform.</summary>
        public CameraGalleryZoomState ViewerZoom { get; } = new();

        public bool IsBusy
        {
            get => _isBusy;
            private set => SetProperty(ref _isBusy, value);
        }

        public bool IsEmpty
        {
            get => _isEmpty;
            private set
            {
                if (SetProperty(ref _isEmpty, value))
                {
                    OnPropertyChanged(nameof(HasItems));
                }
            }
        }

        public bool HasItems => !_isEmpty;

        public CameraGalleryItemViewModel? SelectedItem
        {
            get => _selectedItem;
            private set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    OnPropertyChanged(nameof(HasSelection));
                    OnPropertyChanged(nameof(HasNoPreview));
                    OnPropertyChanged(nameof(CanOpenSelectedInEditor));
                    OnPropertyChanged(nameof(CanShareSelected));
                    OnPropertyChanged(nameof(HasViewerActions));
                    NotifyCommandStates();
                }
            }
        }

        public bool HasSelection => _selectedItem != null;

        public int SelectedIndex
        {
            get => _selectedIndex;
            private set
            {
                if (SetProperty(ref _selectedIndex, value))
                {
                    OnPropertyChanged(nameof(PositionLabel));
                    OnPropertyChanged(nameof(CanGoPrevious));
                    OnPropertyChanged(nameof(CanGoNext));
                    NotifyCommandStates();
                }
            }
        }

        /// <summary>One-based viewer position, e.g. "2 / 8". Empty while the grid is shown.</summary>
        public string PositionLabel => _selectedIndex >= 0 && Items.Count > 0
            ? $"{_selectedIndex + 1} / {Items.Count}"
            : string.Empty;

        public bool CanGoPrevious => _selectedIndex > 0 && _selectedIndex < Items.Count;

        public bool CanGoNext => _selectedIndex >= 0 && _selectedIndex < Items.Count - 1;

        public bool IsDetailOpen
        {
            get => _isDetailOpen;
            private set => SetProperty(ref _isDetailOpen, value);
        }

        /// <summary>Viewer-sized decode of the selected capture; <c>null</c> until it is ready.</summary>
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
        public bool HasNoPreview => _preview == null && (_selectedItem == null || !_selectedItem.HasThumbnail);

        public bool IsPreviewLoading
        {
            get => _isPreviewLoading;
            private set => SetProperty(ref _isPreviewLoading, value);
        }

        /// <summary>Share is only offered when the platform head registered a share-sheet hook.</summary>
        public bool CanShare => MobileCameraServiceRegistry.PlatformShareFileCallback != null;

        public bool CanShareSelected => CanShare && _selectedItem != null;

        public bool CanOpenSelectedInEditor => _selectedItem?.IsDng == true && _openInEditor != null;

        public bool HasViewerActions => CanShareSelected || CanOpenSelectedInEditor;

        public async Task RefreshAsync()
        {
            var previous = _refreshCts;
            var cts = new CancellationTokenSource();
            _refreshCts = cts;
            previous?.Cancel();
            previous?.Dispose();

            var ct = cts.Token;
            SetBusy(true);
            try
            {
                IReadOnlyList<CameraCaptureEntry> entries = await Task.Run(() => _service.GetCaptures(), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                var items = new List<CameraGalleryItemViewModel>(entries.Count);
                foreach (var entry in entries)
                {
                    items.Add(new CameraGalleryItemViewModel(entry));
                }

                if (Dispatcher.UIThread.CheckAccess())
                {
                    ReplaceItems(items);
                }
                else
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!ct.IsCancellationRequested)
                        {
                            ReplaceItems(items);
                        }
                    });
                }

                await LoadThumbnailsAsync(items, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Refresh failed: {ex.Message}");
            }
            finally
            {
                if (Dispatcher.UIThread.CheckAccess())
                {
                    if (ReferenceEquals(_refreshCts, cts))
                    {
                        IsBusy = false;
                    }
                }
                else
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (ReferenceEquals(_refreshCts, cts))
                        {
                            IsBusy = false;
                        }
                    });
                }
            }
        }

        private void SetBusy(bool value)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                IsBusy = value;
            }
            else
            {
                Dispatcher.UIThread.Post(() => IsBusy = value);
            }
        }

        private void ReplaceItems(IReadOnlyList<CameraGalleryItemViewModel> items)
        {
            CloseDetail();

            foreach (var existing in Items)
            {
                existing.Dispose();
            }

            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }

            IsEmpty = Items.Count == 0;
            OnPropertyChanged(nameof(CanShare));
            OnPropertyChanged(nameof(PositionLabel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            NotifyCommandStates();
        }

        private async Task LoadThumbnailsAsync(IReadOnlyList<CameraGalleryItemViewModel> items, CancellationToken ct)
        {
            using var gate = new SemaphoreSlim(3, 3);
            var tasks = items.Where(item => item.IsPhoto).Select(async item =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    Bitmap? thumbnail = await Task.Run(() => _thumbnailService.GenerateThumbnail(item.FilePath), ct).ConfigureAwait(false);
                    if (thumbnail == null)
                    {
                        return;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        thumbnail.Dispose();
                        return;
                    }

                    if (Dispatcher.UIThread.CheckAccess())
                    {
                        item.Thumbnail = thumbnail;
                    }
                    else
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (ct.IsCancellationRequested)
                            {
                                thumbnail.Dispose();
                            }
                            else
                            {
                                item.Thumbnail = thumbnail;
                            }
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[CameraGallery] Thumbnail failed for {item.FileName}: {ex.Message}");
                }
                finally
                {
                    gate.Release();
                }
            });

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void Select(CameraGalleryItemViewModel? item)
        {
            if (item == null)
            {
                CloseDetail();
                return;
            }

            int index = Items.IndexOf(item);
            if (index < 0)
            {
                index = 0;
            }

            OpenViewer(index);
        }

        private void Next()
        {
            if (CanGoNext)
            {
                OpenViewer(_selectedIndex + 1);
            }
        }

        private void Previous()
        {
            if (CanGoPrevious)
            {
                OpenViewer(_selectedIndex - 1);
            }
        }

        /// <summary>
        /// Opens the viewer on <paramref name="index"/>. Paging clamps at both ends (standard
        /// gallery behaviour); an out-of-range index closes the viewer instead of throwing.
        /// </summary>
        private void OpenViewer(int index)
        {
            if (index < 0 || index >= Items.Count)
            {
                CloseDetail();
                return;
            }

            var item = Items[index];
            ViewerZoom.Reset();
            SelectedIndex = index;
            SelectedItem = item;
            IsDetailOpen = true;
            StartPreviewLoad(item);
        }

        private void CloseDetail()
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
            _previewCts?.Dispose();
            _previewCts = null;

            DisposePreview();
            ViewerZoom.Reset();
            IsDetailOpen = false;
            SelectedItem = null;
            SelectedIndex = -1;
        }

        private void StartPreviewLoad(CameraGalleryItemViewModel item)
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _previewCts = null;
            DisposePreview();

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

        private async Task LoadPreviewAsync(CameraGalleryItemViewModel item, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                Bitmap? preview = await Task.Run(() => _thumbnailService.GeneratePreview(item.FilePath, PreviewMaxDimension), ct).ConfigureAwait(false);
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
                    if (ct.IsCancellationRequested || !ReferenceEquals(_previewCts, cts) || !IsDetailOpen || !ReferenceEquals(SelectedItem, item))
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
                Debug.WriteLine($"[CameraGallery] Preview failed for {item.FileName}: {ex.Message}");
            }
            finally
            {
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

        private void OpenInEditor(CameraGalleryItemViewModel? item)
        {
            if (item == null || !item.IsDng || _openInEditor == null)
            {
                return;
            }

            CloseDetail();
            _openInEditor(item.FilePath);
        }

        private void Share(CameraGalleryItemViewModel? item)
        {
            if (item == null)
            {
                return;
            }

            var hook = MobileCameraServiceRegistry.PlatformShareFileCallback;
            if (hook == null)
            {
                return;
            }

            try
            {
                hook(new CameraShareFile(item.FilePath, item.MimeType, item.FileName));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Share failed for {item.FileName}: {ex.Message}");
            }
        }

        private void Close()
        {
            _refreshCts?.Cancel();
            CloseDetail();
            _closeRequested?.Invoke();
        }

        private void NotifyCommandStates()
        {
            (NextCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (PreviousCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenInEditorCommand as RelayCommand<CameraGalleryItemViewModel>)?.NotifyCanExecuteChanged();
            (ShareCommand as RelayCommand<CameraGalleryItemViewModel>)?.NotifyCanExecuteChanged();
        }
    }
}