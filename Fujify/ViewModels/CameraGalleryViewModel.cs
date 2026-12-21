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
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;

namespace Fujify.ViewModels
{
    /// <summary>One camera output shown as a square thumbnail in the in-app gallery.</summary>
    public sealed class CameraGalleryItemViewModel : ViewModelBase, IDisposable, IPhotoViewerItem
    {
        private Bitmap? _thumbnail;
        private bool _isSelected;

        public CameraGalleryItemViewModel(CameraCaptureEntry entry)
        {
            FilePath = entry.FilePath;
            Kind = entry.Kind;
            TimestampUtc = entry.TimestampUtc;
            FileSizeBytes = entry.FileSizeBytes;
            PixelWidth = entry.PixelWidth;
            PixelHeight = entry.PixelHeight;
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
        public int? PixelWidth { get; }
        public int? PixelHeight { get; }
        public string FullPath => FilePath;

        public bool IsDng => Kind == CameraCaptureKind.Dng;
        public bool IsVideo => Kind == CameraCaptureKind.Video;
        public bool IsJpeg => Kind == CameraCaptureKind.Jpeg;
        public bool IsPhoto => !IsVideo;

        public string KindLabel => Kind switch
        {
            CameraCaptureKind.Dng => LocalizationManager.Tr("CameraGalleryKindDng"),
            CameraCaptureKind.Video => LocalizationManager.Tr("CameraGalleryKindVideo"),
            _ => LocalizationManager.Tr("CameraGalleryKindJpeg")
        };

        public string SizeLabel => FileSizeBytes >= 1024 * 1024
            ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB"
            : $"{Math.Max(1, FileSizeBytes / 1024)} KB";

        public string TimestampLabel => TimestampUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

        public bool HasPixelDimensions => PixelWidth.GetValueOrDefault() > 0 && PixelHeight.GetValueOrDefault() > 0;

        public string PixelDimensionsLabel => HasPixelDimensions
            ? $"{PixelWidth!.Value} × {PixelHeight!.Value}"
            : string.Empty;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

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
            ThumbnailService.DisposeThumbnailIfOwned(bitmap);
        }
    }

    /// <summary>
    /// Browsable grid of the files written by the in-app camera. The full-screen viewer is the
    /// shared <see cref="PhotoViewerViewModel"/> (also hosted by the Library); this view model
    /// owns the grid, the long-press multi-selection and the capture-specific host policy.
    /// Refreshes from the staging directory, loads thumbnails off the UI thread, and exposes
    /// open-in-editor / share / close actions.
    /// </summary>
    public sealed class CameraGalleryViewModel : ViewModelBase, IPhotoViewerHost
    {
        private readonly CameraCaptureGalleryService _service;
        private readonly IThumbnailService _thumbnailService;
        private readonly Action<string>? _openInEditor;
        private readonly Action? _closeRequested;
        private readonly Func<string, string, Task<bool>>? _confirmDeleteAsync;
        private readonly Func<string, string, Task>? _showMessageAsync;
        private readonly Func<string, bool>? _deleteFile;

        private CancellationTokenSource? _refreshCts;
        private bool _isBusy;
        private bool _isEmpty = true;
        private bool _isSelectionMode;
        private IDialogService? _dialogService;

        public CameraGalleryViewModel(
            CameraCaptureGalleryService? service = null,
            IThumbnailService? thumbnailService = null,
            Action<string>? openInEditor = null,
            Action? closeRequested = null,
            Func<string, string, Task<bool>>? confirmDeleteAsync = null,
            Func<string, string, Task>? showMessageAsync = null,
            Func<string, bool>? deleteFile = null,
            IDialogService? dialogService = null)
        {
            _service = service ?? new CameraCaptureGalleryService();
            _thumbnailService = thumbnailService ?? new ThumbnailService();
            _openInEditor = openInEditor;
            _closeRequested = closeRequested;
            _confirmDeleteAsync = confirmDeleteAsync;
            _showMessageAsync = showMessageAsync;
            _deleteFile = deleteFile;
            _dialogService = dialogService;

            Viewer = new PhotoViewerViewModel(this, _thumbnailService);

            RefreshCommand = new AsyncRelayCommand(RefreshAsync);
            CloseCommand = new RelayCommand(Close);
            SelectCommand = new RelayCommand<CameraGalleryItemViewModel>(Select);
            EnterSelectionModeCommand = new RelayCommand<CameraGalleryItemViewModel>(EnterSelectionMode);
            ToggleSelectionCommand = new RelayCommand<CameraGalleryItemViewModel>(ToggleSelection);
            SelectAllCommand = new RelayCommand(SelectAll, () => CanSelectAll);
            ClearSelectionCommand = new RelayCommand(ExitSelectionMode);
            ExitSelectionModeCommand = new RelayCommand(ExitSelectionMode);
            SelectionShareCommand = new RelayCommand(ShareSelection, () => CanShareSelection);
            SelectionDeleteCommand = new AsyncRelayCommand(DeleteSelectionAsync, () => IsSelectionMode && SelectedItems.Count > 0);

            SelectedItems.CollectionChanged += OnSelectedItemsChanged;
        }

        public ObservableCollection<CameraGalleryItemViewModel> Items { get; } = new();
        public ObservableCollection<CameraGalleryItemViewModel> SelectedItems { get; } = new();

        /// <summary>The shared full-screen viewer, reusable by any screen that implements <see cref="IPhotoViewerHost"/>.</summary>
        public PhotoViewerViewModel Viewer { get; }

        public ICommand RefreshCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand SelectCommand { get; }
        public ICommand EnterSelectionModeCommand { get; }
        public ICommand ToggleSelectionCommand { get; }
        public ICommand SelectAllCommand { get; }
        public ICommand ClearSelectionCommand { get; }
        public ICommand ExitSelectionModeCommand { get; }
        public ICommand SelectionShareCommand { get; }
        public ICommand SelectionDeleteCommand { get; }

        // Compatibility surface: the grid and the back handler kept addressing the viewer
        // through the gallery. These forward to the shared viewer instance above.
        public ICommand CloseDetailCommand => Viewer.CloseCommand;
        public ICommand NextCommand => Viewer.NextCommand;
        public ICommand PreviousCommand => Viewer.PreviousCommand;
        public ICommand OpenInEditorCommand => Viewer.OpenInEditorCommand;
        public ICommand ShareCommand => Viewer.ShareCommand;
        public ICommand DeleteSelectedCommand => Viewer.DeleteCommand;
        public ICommand OpenInfoCommand => Viewer.OpenInfoCommand;
        public ICommand CloseInfoCommand => Viewer.CloseInfoCommand;
        public bool IsDetailOpen => Viewer.IsOpen;
        public IPhotoViewerItem? SelectedItem => Viewer.CurrentItem;
        public int SelectedIndex => Viewer.Index;
        public string PositionLabel => Viewer.PositionLabel;
        public bool CanGoPrevious => Viewer.CanGoPrevious;
        public bool CanGoNext => Viewer.CanGoNext;
        public PhotoViewerTransitionDirection ViewerTransitionDirection => Viewer.TransitionDirection;
        public int ViewerTransitionVersion => Viewer.TransitionVersion;
        public bool IsInfoOpen => Viewer.IsInfoOpen;
        public PhotoViewerZoomState ViewerZoom => Viewer.Zoom;
        public bool CanOpenSelectedInEditor => Viewer.CanOpenInEditor;
        public bool HasViewerActions => Viewer.HasViewerActions;
        public bool HasPreview => Viewer.HasPreview;
        public bool HasNoPreview => Viewer.HasNoPreview;
        public bool IsPreviewLoading => Viewer.IsPreviewLoading;
        public Avalonia.Media.Imaging.Bitmap? PreviewBitmap => Viewer.PreviewBitmap;
        public bool CanShareSelected => Viewer.CanShareSelected;
        public bool HasSelection => Viewer.HasSelection;
        public bool HandleViewerKey(Key key) => Viewer.HandleViewerKey(key);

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

        /// <summary>True while the gallery grid is in multi-select mode (long-press started it).</summary>
        public bool IsSelectionMode
        {
            get => _isSelectionMode;
            private set
            {
                if (SetProperty(ref _isSelectionMode, value))
                {
                    OnPropertyChanged(nameof(CanSelectAll));
                    OnPropertyChanged(nameof(CanShareSelection));
                    OnPropertyChanged(nameof(CanDeleteSelection));
                    NotifyCommandStates();
                }
            }
        }

        public int SelectionCount => SelectedItems.Count;

        public string SelectionCountLabel => SelectedItems.Count == 0
            ? string.Empty
            : LocalizationManager.TrFormat("CameraGallerySelectionCount", SelectedItems.Count);

        public bool CanSelectAll => IsSelectionMode && Items.Count > 0 && SelectedItems.Count < Items.Count;

        public bool CanDeleteSelection => IsSelectionMode && SelectedItems.Count > 0;

        /// <summary>Multi-select share needs the platform's multi-file share hook.</summary>
        public bool CanShareSelection => IsSelectionMode && SelectedItems.Count > 0
            && MobileCameraServiceRegistry.PlatformShareFilesCallback != null;

        /// <summary>Share is only offered when the platform head registered a share-sheet hook.</summary>
        public bool CanShare => MobileCameraServiceRegistry.PlatformShareFileCallback != null
            || MobileCameraServiceRegistry.PlatformShareFilesCallback != null;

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
            ExitSelectionMode();
            Viewer.Close();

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
            OnPropertyChanged(nameof(CanShareSelected));
            OnPropertyChanged(nameof(CanShareSelection));
            OnPropertyChanged(nameof(HasViewerActions));
            OnPropertyChanged(nameof(CanSelectAll));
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

                    // Grid tiles never pay a full-resolution decode: embedded preview or placeholder.
                    Bitmap? thumbnail = await Task.Run(() => _thumbnailService.GenerateThumbnailEmbeddedOnly(item.FilePath), ct).ConfigureAwait(false);
                    if (thumbnail == null)
                    {
                        return;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        ThumbnailService.DisposeThumbnailIfOwned(thumbnail);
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
                                ThumbnailService.DisposeThumbnailIfOwned(thumbnail);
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
                Viewer.Close();
                return;
            }

            if (IsSelectionMode)
            {
                ToggleSelection(item);
                return;
            }

            Viewer.Open(item);
        }

        private void EnterSelectionMode(CameraGalleryItemViewModel? item)
        {
            if (item == null || !Items.Contains(item))
            {
                return;
            }

            if (IsDetailOpen)
            {
                Viewer.Close();
            }

            if (!IsSelectionMode)
            {
                ClearSelectionItems();
                IsSelectionMode = true;
            }

            if (SelectedItems.Contains(item))
            {
                return;
            }

            item.IsSelected = true;
            SelectedItems.Add(item);
        }

        private void ToggleSelection(CameraGalleryItemViewModel? item)
        {
            if (item == null || !IsSelectionMode || !Items.Contains(item))
            {
                return;
            }

            if (SelectedItems.Contains(item))
            {
                SelectedItems.Remove(item);
                item.IsSelected = false;
                if (SelectedItems.Count == 0)
                {
                    ExitSelectionMode();
                }
            }
            else
            {
                item.IsSelected = true;
                SelectedItems.Add(item);
            }

            OnPropertyChanged(nameof(CanSelectAll));
            NotifyCommandStates();
        }

        private void SelectAll()
        {
            if (!IsSelectionMode)
            {
                return;
            }

            foreach (var item in Items)
            {
                if (SelectedItems.Contains(item))
                {
                    continue;
                }

                item.IsSelected = true;
                SelectedItems.Add(item);
            }
        }

        private void ClearSelectionItems()
        {
            foreach (var item in SelectedItems)
            {
                item.IsSelected = false;
            }

            SelectedItems.Clear();
        }

        private void ExitSelectionMode()
        {
            ClearSelectionItems();
            IsSelectionMode = false;
        }

        private void OnSelectedItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(SelectionCount));
            OnPropertyChanged(nameof(SelectionCountLabel));
            OnPropertyChanged(nameof(CanSelectAll));
            OnPropertyChanged(nameof(CanDeleteSelection));
            OnPropertyChanged(nameof(CanShareSelection));
            NotifyCommandStates();
        }

        private async Task DeleteSelectionAsync()
        {
            if (!IsSelectionMode || SelectedItems.Count == 0)
            {
                return;
            }

            // Snapshot in gallery order before the collection starts changing.
            var targets = Items.Where(SelectedItems.Contains).ToList();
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
                if (TryDeleteFile(item.FilePath))
                {
                    RemoveGalleryItem(item);
                }
                else
                {
                    failedNames.Add(item.FileName);
                }
            }

            ExitSelectionMode();
            NotifyItemsChanged();

            if (failedNames.Count > 0)
            {
                await NotifyDeleteFailedAsync(failedNames);
            }
        }

        /// <summary>Removes a deleted item from the grid; the shared viewer owns its own index.</summary>
        private void RemoveGalleryItem(CameraGalleryItemViewModel item)
        {
            if (SelectedItems.Contains(item))
            {
                SelectedItems.Remove(item);
            }

            item.IsSelected = false;
            Items.Remove(item);
            item.Dispose();
            NotifyItemsChanged();
        }

        private bool TryDeleteFile(string filePath)
        {
            try
            {
                // A capture delete is an explicit user action on an app-created file, not the
                // trash-only rule that protects conversion originals.
                var delete = _deleteFile ?? FileTrashHelper.DeleteUserCreatedFile;
                bool deleted = delete(filePath);
                if (!deleted)
                {
                    Debug.WriteLine($"[CameraGallery] Could not delete '{filePath}'.");
                }

                return deleted;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Delete failed for '{filePath}': {ex.Message}");
                return false;
            }
        }

        private async Task<bool> ConfirmDeleteAsync(int count)
        {
            string title = count == 1
                ? LocalizationManager.Tr("CameraGalleryDeleteConfirmTitle")
                : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmTitleMultiple", count);
            string message = count == 1
                ? LocalizationManager.Tr("CameraGalleryDeleteConfirmMessage")
                : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmMessageMultiple", count);

            if (_confirmDeleteAsync != null)
            {
                return await _confirmDeleteAsync(title, message);
            }

            try
            {
                return await GetDialogService().ShowConfirmationAsync(
                    null,
                    title,
                    message,
                    LocalizationManager.Tr("Delete"),
                    LocalizationManager.Tr("Cancel"));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Delete confirmation failed: {ex.Message}");
                return false;
            }
        }

        private async Task NotifyDeleteFailedAsync(IReadOnlyList<string> fileNames)
        {
            string title = LocalizationManager.Tr("CameraGalleryDeleteFailedTitle");
            string message = LocalizationManager.TrFormat(
                "CameraGalleryDeleteFailedMessage",
                string.Join(", ", fileNames));

            try
            {
                if (_showMessageAsync != null)
                {
                    await _showMessageAsync(title, message);
                    return;
                }

                await GetDialogService().ShowMessageAsync(null, title, message, isSuccess: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Delete failure notification failed: {ex.Message}");
            }
        }

        private IDialogService GetDialogService() => _dialogService ??= new DialogService();

        private void NotifyItemsChanged()
        {
            IsEmpty = Items.Count == 0;
            OnPropertyChanged(nameof(PositionLabel));
            OnPropertyChanged(nameof(CanGoPrevious));
            OnPropertyChanged(nameof(CanGoNext));
            OnPropertyChanged(nameof(CanSelectAll));
            OnPropertyChanged(nameof(CanShareSelection));
            OnPropertyChanged(nameof(CanDeleteSelection));
            NotifyCommandStates();
        }

        private void ShareSelection()
        {
            var hook = MobileCameraServiceRegistry.PlatformShareFilesCallback;
            if (hook == null || SelectedItems.Count == 0)
            {
                return;
            }

            // Gallery order keeps the share sheet predictable regardless of selection click order.
            var files = Items.Where(SelectedItems.Contains).Select(ToShareFile).ToList();
            if (files.Count == 0)
            {
                return;
            }

            try
            {
                hook(files);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Multi-share failed: {ex.Message}");
            }
        }

        private static CameraShareFile ToShareFile(IPhotoViewerItem item) =>
            new(item.FilePath, item.MimeType, item.FileName);

        private void Close()
        {
            _refreshCts?.Cancel();
            ExitSelectionMode();
            Viewer.Close();
            _closeRequested?.Invoke();
        }

        // ---- IPhotoViewerHost: the shared viewer asks the gallery for list, policy and dialogs. ----

        IReadOnlyList<IPhotoViewerItem> IPhotoViewerHost.ViewerItems => Items;

        bool IPhotoViewerHost.CanShare => CanShare;

        bool IPhotoViewerHost.CanOpenInEditor(IPhotoViewerItem item) => item.IsDng && _openInEditor != null;

        void IPhotoViewerHost.OpenInEditor(IPhotoViewerItem item) => _openInEditor?.Invoke(item.FilePath);

        void IPhotoViewerHost.Share(IReadOnlyList<IPhotoViewerItem> items)
        {
            if (items.Count == 0)
            {
                return;
            }

            try
            {
                var files = items.Select(ToShareFile).ToList();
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
                Debug.WriteLine($"[CameraGallery] Share failed: {ex.Message}");
            }
        }

        Task<bool> IPhotoViewerHost.ConfirmDeleteAsync(int count) => ConfirmDeleteAsync(count);

        bool IPhotoViewerHost.DeleteFile(string filePath) => TryDeleteFile(filePath);

        Task IPhotoViewerHost.ShowDeleteFailedAsync(IReadOnlyList<string> fileNames) => NotifyDeleteFailedAsync(fileNames);

        void IPhotoViewerHost.RemoveViewerItem(IPhotoViewerItem item)
        {
            if (item is CameraGalleryItemViewModel cameraItem)
            {
                RemoveGalleryItem(cameraItem);
            }
        }

        private void NotifyCommandStates()
        {
            (SelectAllCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectionShareCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectionDeleteCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
