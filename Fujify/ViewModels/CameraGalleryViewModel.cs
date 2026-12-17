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
    public sealed class CameraGalleryItemViewModel : ViewModelBase, IDisposable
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

    /// <summary>Direction of the viewer slide; <see cref="None"/> means no animation (first open / reload).</summary>
    public enum CameraGalleryTransitionDirection
    {
        None,
        Next,
        Previous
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
        private readonly Func<string, string, Task<bool>>? _confirmDeleteAsync;
        private readonly Func<string, string, Task>? _showMessageAsync;
        private readonly Func<string, bool>? _deleteFile;

        private CancellationTokenSource? _refreshCts;
        private CancellationTokenSource? _previewCts;
        private bool _isBusy;
        private bool _isEmpty = true;
        private CameraGalleryItemViewModel? _selectedItem;
        private bool _isDetailOpen;
        private int _selectedIndex = -1;
        private Bitmap? _preview;
        private bool _isPreviewLoading;
        private bool _isSelectionMode;
        private bool _isInfoOpen;
        private CameraGalleryTransitionDirection _viewerTransitionDirection = CameraGalleryTransitionDirection.None;
        private int _viewerTransitionVersion;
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

            RefreshCommand = new AsyncRelayCommand(RefreshAsync);
            CloseCommand = new RelayCommand(Close);
            SelectCommand = new RelayCommand<CameraGalleryItemViewModel>(Select);
            CloseDetailCommand = new RelayCommand(CloseDetail);
            NextCommand = new RelayCommand(Next, () => CanGoNext);
            PreviousCommand = new RelayCommand(Previous, () => CanGoPrevious);
            OpenInEditorCommand = new RelayCommand<CameraGalleryItemViewModel>(OpenInEditor, item => item != null && item.IsDng && _openInEditor != null);
            ShareCommand = new RelayCommand<CameraGalleryItemViewModel>(Share, item => item != null && CanShare);
            DeleteSelectedCommand = new AsyncRelayCommand(DeleteSelectedAsync, () => SelectedItem != null);
            OpenInfoCommand = new RelayCommand(OpenInfo, () => SelectedItem != null);
            CloseInfoCommand = new RelayCommand(CloseInfo);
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

        public ICommand RefreshCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand SelectCommand { get; }
        public ICommand CloseDetailCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand PreviousCommand { get; }
        public ICommand OpenInEditorCommand { get; }
        public ICommand ShareCommand { get; }
        public ICommand DeleteSelectedCommand { get; }
        public ICommand OpenInfoCommand { get; }
        public ICommand CloseInfoCommand { get; }
        public ICommand EnterSelectionModeCommand { get; }
        public ICommand ToggleSelectionCommand { get; }
        public ICommand SelectAllCommand { get; }
        public ICommand ClearSelectionCommand { get; }
        public ICommand ExitSelectionModeCommand { get; }
        public ICommand SelectionShareCommand { get; }
        public ICommand SelectionDeleteCommand { get; }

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
                    if (_isInfoOpen)
                    {
                        IsInfoOpen = false;
                    }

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

        /// <summary>Direction of the most recent viewer page change; consumed by the view's slide animation.</summary>
        public CameraGalleryTransitionDirection ViewerTransitionDirection
        {
            get => _viewerTransitionDirection;
            private set => SetProperty(ref _viewerTransitionDirection, value);
        }

        /// <summary>Incremented after each animated page change so the view can start one slide per navigation.</summary>
        public int ViewerTransitionVersion
        {
            get => _viewerTransitionVersion;
            private set => SetProperty(ref _viewerTransitionVersion, value);
        }

        public bool IsDetailOpen
        {
            get => _isDetailOpen;
            private set => SetProperty(ref _isDetailOpen, value);
        }

        /// <summary>Whether the dismissible info sheet for the selected capture is open.</summary>
        public bool IsInfoOpen
        {
            get => _isInfoOpen;
            private set => SetProperty(ref _isInfoOpen, value);
        }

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
        public bool CanShare => MobileCameraServiceRegistry.PlatformShareFileCallback != null
            || MobileCameraServiceRegistry.PlatformShareFilesCallback != null;

        public bool CanShareSelected => CanShare && _selectedItem != null;

        public bool CanOpenSelectedInEditor => _selectedItem?.IsDng == true && _openInEditor != null;

        /// <summary>The viewer's single bottom action panel is shown for every selected capture.</summary>
        public bool HasViewerActions => _selectedItem != null;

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

                    Bitmap? thumbnail = await Task.Run(() => _thumbnailService.GenerateThumbnail(item.FilePath), ct).ConfigureAwait(false);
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
                CloseDetail();
                return;
            }

            if (IsSelectionMode)
            {
                ToggleSelection(item);
                return;
            }

            int index = Items.IndexOf(item);
            if (index < 0)
            {
                return;
            }

            OpenViewer(index, CameraGalleryTransitionDirection.None);
        }

        private void Next()
        {
            if (CanGoNext)
            {
                OpenViewer(_selectedIndex + 1, CameraGalleryTransitionDirection.Next);
            }
        }

        private void Previous()
        {
            if (CanGoPrevious)
            {
                OpenViewer(_selectedIndex - 1, CameraGalleryTransitionDirection.Previous);
            }
        }

        /// <summary>
        /// Keyboard paging for the full-screen viewer. Returns true when the key was consumed so the
        /// view can mark the event handled.
        /// </summary>
        public bool HandleViewerKey(Key key)
        {
            if (!IsDetailOpen)
            {
                return false;
            }

            switch (key)
            {
                case Key.Left:
                case Key.PageUp:
                    Previous();
                    return true;
                case Key.Right:
                case Key.PageDown:
                    Next();
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Opens the viewer on <paramref name="index"/>. Paging clamps at both ends (standard
        /// gallery behaviour); an out-of-range index closes the viewer instead of throwing.
        /// </summary>
        private void OpenViewer(int index, CameraGalleryTransitionDirection direction = CameraGalleryTransitionDirection.None)
        {
            if (index < 0 || index >= Items.Count)
            {
                CloseDetail();
                return;
            }

            var item = Items[index];
            ViewerZoom.Reset();
            ViewerTransitionDirection = direction;
            SelectedIndex = index;
            SelectedItem = item;
            IsDetailOpen = true;
            if (direction != CameraGalleryTransitionDirection.None)
            {
                // Raised after the selection changed so the view slides the newly selected picture.
                ViewerTransitionVersion++;
            }

            StartPreviewLoad(item);
        }

        private void CloseDetail()
        {
            IsInfoOpen = false;
            ViewerTransitionDirection = CameraGalleryTransitionDirection.None;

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

        private void OpenInfo()
        {
            if (_selectedItem == null || !IsDetailOpen)
            {
                return;
            }

            IsInfoOpen = true;
        }

        private void CloseInfo()
        {
            IsInfoOpen = false;
        }

        private void EnterSelectionMode(CameraGalleryItemViewModel? item)
        {
            if (item == null || !Items.Contains(item))
            {
                return;
            }

            if (IsDetailOpen)
            {
                CloseDetail();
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

        private async Task DeleteSelectedAsync()
        {
            var item = _selectedItem;
            if (item == null)
            {
                return;
            }

            if (!await ConfirmDeleteAsync(new[] { item }))
            {
                return;
            }

            if (!TryDeleteFile(item))
            {
                await NotifyDeleteFailedAsync(new[] { item.FileName });
                return;
            }

            RemoveDeletedItem(item);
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

            if (!await ConfirmDeleteAsync(targets))
            {
                return;
            }

            var failedNames = new List<string>();
            foreach (var item in targets)
            {
                if (TryDeleteFile(item))
                {
                    RemoveDeletedItem(item);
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

        private void RemoveDeletedItem(CameraGalleryItemViewModel item)
        {
            int index = Items.IndexOf(item);
            if (index < 0)
            {
                if (SelectedItems.Contains(item))
                {
                    SelectedItems.Remove(item);
                }

                item.IsSelected = false;
                item.Dispose();
                return;
            }

            bool wasCurrent = ReferenceEquals(_selectedItem, item);
            bool viewerWasOpen = IsDetailOpen;
            if (SelectedItems.Contains(item))
            {
                SelectedItems.Remove(item);
            }

            item.IsSelected = false;
            Items.RemoveAt(index);

            if (wasCurrent)
            {
                if (viewerWasOpen && Items.Count > 0)
                {
                    // Index now addresses the following item; at the old tail it addresses the previous one.
                    int nextIndex = Math.Min(index, Items.Count - 1);
                    OpenViewer(nextIndex, CameraGalleryTransitionDirection.None);
                }
                else
                {
                    if (viewerWasOpen)
                    {
                        CloseDetail();
                    }

                    SelectedItem = null;
                    SelectedIndex = -1;
                }
            }

            // Dispose only after the viewer has moved to the next/previous item (or closed).
            item.Dispose();
            NotifyItemsChanged();
        }

        private bool TryDeleteFile(CameraGalleryItemViewModel item)
        {
            try
            {
                // A capture delete is an explicit user action on an app-created file, not the
                // trash-only rule that protects conversion originals.
                var delete = _deleteFile ?? FileTrashHelper.DeleteUserCreatedFile;
                bool deleted = delete(item.FilePath);
                if (!deleted)
                {
                    Debug.WriteLine($"[CameraGallery] Could not delete '{item.FilePath}'.");
                }

                return deleted;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Delete failed for '{item.FilePath}': {ex.Message}");
                return false;
            }
        }

        private async Task<bool> ConfirmDeleteAsync(IReadOnlyList<CameraGalleryItemViewModel> targets)
        {
            string title = targets.Count == 1
                ? LocalizationManager.Tr("CameraGalleryDeleteConfirmTitle")
                : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmTitleMultiple", targets.Count);
            string message = targets.Count == 1
                ? LocalizationManager.Tr("CameraGalleryDeleteConfirmMessage")
                : LocalizationManager.TrFormat("CameraGalleryDeleteConfirmMessageMultiple", targets.Count);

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

            try
            {
                var singleHook = MobileCameraServiceRegistry.PlatformShareFileCallback;
                if (singleHook != null)
                {
                    singleHook(ToShareFile(item));
                    return;
                }

                var filesHook = MobileCameraServiceRegistry.PlatformShareFilesCallback;
                filesHook?.Invoke(new[] { ToShareFile(item) });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[CameraGallery] Share failed for {item.FileName}: {ex.Message}");
            }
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

        private static CameraShareFile ToShareFile(CameraGalleryItemViewModel item) =>
            new(item.FilePath, item.MimeType, item.FileName);

        private void Close()
        {
            _refreshCts?.Cancel();
            ExitSelectionMode();
            CloseDetail();
            _closeRequested?.Invoke();
        }

        private void NotifyCommandStates()
        {
            (NextCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (PreviousCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenInEditorCommand as RelayCommand<CameraGalleryItemViewModel>)?.NotifyCanExecuteChanged();
            (ShareCommand as RelayCommand<CameraGalleryItemViewModel>)?.NotifyCanExecuteChanged();
            (DeleteSelectedCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (OpenInfoCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectAllCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectionShareCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectionDeleteCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
