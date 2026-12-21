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
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class LibraryFolderNode : ViewModelBase
    {
        public string FolderPath { get; }
        public string DisplayName { get; }
        public bool IsRoot { get; }
        public bool IsAllCatalog { get; }
        public bool IsMissing { get; }
        public ObservableCollection<LibraryFolderNode> Children { get; } = new();

        private int _photoCount;
        public int PhotoCount
        {
            get => _photoCount;
            set
            {
                if (SetProperty(ref _photoCount, value))
                {
                    OnPropertyChanged(nameof(CountLabel));
                }
            }
        }

        public string CountLabel => PhotoCount.ToString();

        private bool _isExpanded = true;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetProperty(ref _isExpanded, value);
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public LibraryFolderNode(string folderPath, string displayName, bool isRoot, bool isAllCatalog = false, bool isMissing = false)
        {
            FolderPath = folderPath;
            DisplayName = displayName;
            IsRoot = isRoot;
            IsAllCatalog = isAllCatalog;
            IsMissing = isMissing;
        }
    }

    public sealed class LibraryPhotoItem : ViewModelBase, IDisposable, IPhotoViewerItem
    {
        private readonly CameraCaptureKind? _cameraKind;
        private readonly int _pixelWidth;
        private readonly int _pixelHeight;

        public string FilePath { get; }
        public string FileName { get; }
        public string ExtensionBadge { get; }
        public string FolderName { get; }
        public long FileSizeBytes { get; }
        public string SizeLabel { get; }
        public bool HasCatalogEdits { get; set; }
        public DateTime? TimestampUtc { get; }

        // ---- IPhotoViewerItem ----
        public string DisplayName => FileName;
        public CameraCaptureKind? CameraKind => _cameraKind;
        public string KindLabel => _cameraKind switch
        {
            CameraCaptureKind.Dng => LocalizationManager.Tr("CameraGalleryKindDng"),
            CameraCaptureKind.Video => LocalizationManager.Tr("CameraGalleryKindVideo"),
            CameraCaptureKind.Jpeg => LocalizationManager.Tr("CameraGalleryKindJpeg"),
            _ => ExtensionBadge
        };
        /// <summary>Grid badge: camera captures keep their JPEG/DNG/VIDEO label, catalog files their extension.</summary>
        public string BadgeLabel => _cameraKind != null ? KindLabel : ExtensionBadge;
        public string MimeType => GetMimeType(FilePath);
        public string TimestampLabel => TimestampUtc?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;
        public string FullPath => FilePath;
        public bool HasPixelDimensions => _pixelWidth > 0 && _pixelHeight > 0;
        public string PixelDimensionsLabel => HasPixelDimensions ? $"{_pixelWidth} × {_pixelHeight}" : string.Empty;
        public bool IsVideo => _cameraKind == CameraCaptureKind.Video
            || string.Equals(Path.GetExtension(FilePath), ".mp4", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetExtension(FilePath), ".mov", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetExtension(FilePath), ".m4v", StringComparison.OrdinalIgnoreCase);
        public bool IsDng => string.Equals(Path.GetExtension(FilePath), ".dng", StringComparison.OrdinalIgnoreCase);
        public bool IsPhoto => !IsVideo;

        /// <summary>
        /// True for a file written by the in-app camera (<c>FUJI_</c> prefix). The camera scope
        /// lists every camera media type in its folder, but only these files may be deleted:
        /// anything else there was not created by the camera.
        /// </summary>
        public bool IsCameraCapture =>
            Path.GetFileName(FilePath).StartsWith(
                CameraCaptureGalleryService.FileNamePrefix, StringComparison.OrdinalIgnoreCase);

        private static string GetMimeType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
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

        private Bitmap? _thumbnail;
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

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public LibraryPhotoItem(
            string filePath,
            long fileSizeBytes,
            bool hasCatalogEdits,
            DateTime? timestampUtc = null,
            int? pixelWidth = null,
            int? pixelHeight = null,
            CameraCaptureKind? cameraKind = null)
        {
            FilePath = filePath;
            FileName = Path.GetFileName(filePath);
            string ext = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant();
            ExtensionBadge = string.IsNullOrEmpty(ext) ? "RAW" : ext;
            FolderName = Path.GetFileName(Path.GetDirectoryName(filePath) ?? string.Empty);
            FileSizeBytes = fileSizeBytes;
            SizeLabel = fileSizeBytes >= 1024 * 1024
                ? $"{fileSizeBytes / (1024.0 * 1024.0):F1} MB"
                : $"{Math.Max(1, fileSizeBytes / 1024)} KB";
            HasCatalogEdits = hasCatalogEdits;
            TimestampUtc = timestampUtc;
            _cameraKind = cameraKind;
            _pixelWidth = pixelWidth.GetValueOrDefault();
            _pixelHeight = pixelHeight.GetValueOrDefault();
        }

        public void Dispose()
        {
            // Thumbnails are owned by the Library's ThumbnailCache (which disposes evictions and
            // clears); the item only drops its reference.
            _thumbnail = null;
        }

        /// <summary>Re-reads the localized labels after a runtime language change.</summary>
        public void NotifyLanguageChanged()
        {
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(BadgeLabel));
        }
    }

    /// <summary>
    /// Lightroom-style persistent folder catalog allowing users to register photo folders,
    /// browse contained RAWs, and send selections or folders to Convert or Photo Editor.
    /// </summary>
    public sealed partial class LibraryViewModel : ViewModelBase, IPhotoViewerHost
    {
        private readonly IDialogService _dialogService;
        private readonly IThumbnailService _thumbnailService;
        private readonly ISettingsService _settingsService;
        private readonly PhotoCatalogService _catalogService;
        private readonly Func<Window?> _ownerResolver;
        private readonly HashSet<string> _supportedExtensions;
        private readonly Action<IReadOnlyList<string>> _openInConvert;
        private readonly Action<IReadOnlyList<string>> _openInEditor;
        private readonly Action? _closeLibrary;

        private readonly List<LibraryPhotoItem> _allFolderPhotos = new();
        private readonly RangeObservableCollection<LibraryPhotoItem> _filteredPhotos = new();
        private LibraryPhotoItem? _selectionAnchor;
        private int _selectedCount;
        private bool _isLoaded;
        private CancellationTokenSource? _loadPhotosCts;
        private CancellationTokenSource? _scanTreeCts;
        private CancellationTokenSource? _folderOpenCts;
        private int _searchDebounceVersion;

        private const int SearchDebounceMilliseconds = 200;

        public ObservableCollection<LibraryFolderNode> FolderRoots { get; } = new();
        public ObservableCollection<LibraryPhotoItem> FilteredPhotos => _filteredPhotos;

        public LibraryViewModel(
            IDialogService dialogService,
            IThumbnailService thumbnailService,
            ISettingsService settingsService,
            PhotoCatalogService catalogService,
            IReadOnlyCollection<string> supportedExtensions,
            Func<Window?> ownerResolver,
            Action<IReadOnlyList<string>> openInConvert,
            Action<IReadOnlyList<string>> openInEditor,
            Action? closeLibrary = null,
            ThumbnailCache? thumbnailCache = null,
            Action? exitScope = null)
        {
            _dialogService = dialogService;
            _thumbnailService = thumbnailService;
            _settingsService = settingsService;
            _catalogService = catalogService;
            _supportedExtensions = new HashSet<string>(supportedExtensions, StringComparer.OrdinalIgnoreCase);
            _ownerResolver = ownerResolver;
            _openInConvert = openInConvert;
            _openInEditor = openInEditor;
            _closeLibrary = closeLibrary;
            _exitScope = exitScope;
            InitializeViewerPipeline(thumbnailCache);

            _includeSubfolders = _settingsService.Settings.LibraryIncludeSubfolders;

            AddFolderCommand = new AsyncRelayCommand(ExecuteAddFolderAsync);
            RemoveFolderCommand = new RelayCommand<LibraryFolderNode>(RemoveFolder, n => n != null && n.IsRoot && !n.IsAllCatalog);
            RefreshLibraryCommand = new RelayCommand(RefreshCurrentView);
            CloseLibraryCommand = new RelayCommand(() => _closeLibrary?.Invoke());
            ExitScopeCommand = new RelayCommand(() => _exitScope?.Invoke(), () => IsScopedView && _exitScope != null);
            OpenViewerCommand = new RelayCommand<LibraryPhotoItem>(OpenViewer, item => item != null && FilteredPhotos.Contains(item));
            OpenSelectedViewerCommand = new RelayCommand(OpenSelectedViewer, () => SelectedPhoto != null);
            SelectAllPhotosCommand = new RelayCommand(SelectAllPhotos, () => FilteredPhotos.Count > 0);
            ClearSelectionCommand = new RelayCommand(ClearPhotoSelection, () => SelectedPhotosCount > 0);
            ShareSelectedCommand = new RelayCommand(ShareSelected, () => HasSelection && CanShareSelection);
            DeleteSelectedCommand = new AsyncRelayCommand(DeleteSelectedAsync, () => CanDeleteSelection);
            OpenSelectedInConvertCommand = new RelayCommand(() => OpenTargetsInConvert(null), () => FilteredPhotos.Count > 0);
            OpenSelectedInEditorCommand = new RelayCommand(() => OpenTargetsInEditor(null), () => CanOpenTargetsInEditor(null));
            OpenItemInConvertCommand = new RelayCommand<LibraryPhotoItem>(item => OpenTargetsInConvert(item), item => (item ?? SelectedPhoto) != null || FilteredPhotos.Count > 0);
            OpenItemInEditorCommand = new RelayCommand<LibraryPhotoItem>(item => OpenTargetsInEditor(item), CanOpenItemInEditor);
            OpenFolderInConvertCommand = new AsyncRelayCommand<LibraryFolderNode>(
                n => ExecuteOpenFolderAsync(n, _openInConvert), n => n != null);
            OpenFolderInEditorCommand = new AsyncRelayCommand<LibraryFolderNode>(
                n => ExecuteOpenFolderAsync(n, _openInEditor), n => n != null);
            RevealItemInExplorerCommand = new RelayCommand<LibraryPhotoItem>(
                item => { if (item != null) CrossPlatformLauncher.RevealFileInFolder(item.FilePath); },
                item => item != null);
            RevealFolderInExplorerCommand = new RelayCommand<LibraryFolderNode>(
                node =>
                {
                    if (node != null && !node.IsAllCatalog && Directory.Exists(node.FolderPath))
                    {
                        CrossPlatformLauncher.OpenFolder(node.FolderPath);
                    }
                },
                node => node != null && !node.IsAllCatalog);
            ToggleIncludeSubfoldersCommand = new RelayCommand(() => IncludeSubfolders = !IncludeSubfolders);
            ToggleMobileFoldersCommand = new RelayCommand(() => IsMobileFoldersOpen = !IsMobileFoldersOpen);
        }

        /// <summary>
        /// Builds the folder tree and loads the selected folder's photos on first use.
        /// The app constructs the library at startup whether or not it is ever opened, so the
        /// catalog walk, the per-file catalog lookups and the thumbnail decodes are deferred
        /// until the library view is actually shown.
        /// </summary>
        public void EnsureLoaded()
        {
            if (_isLoaded || IsScopedView) return;
            RebuildFolderTree(selectPath: null);
        }

        public ICommand AddFolderCommand { get; }
        public ICommand RemoveFolderCommand { get; }
        public ICommand RefreshLibraryCommand { get; }
        public ICommand CloseLibraryCommand { get; }
        public ICommand ExitScopeCommand { get; }
        public ICommand OpenViewerCommand { get; }
        public ICommand OpenSelectedViewerCommand { get; }
        public ICommand SelectAllPhotosCommand { get; }
        public ICommand ClearSelectionCommand { get; }
        public ICommand ShareSelectedCommand { get; }
        public ICommand DeleteSelectedCommand { get; }
        public ICommand OpenSelectedInConvertCommand { get; }
        public ICommand OpenSelectedInEditorCommand { get; }
        public ICommand OpenItemInConvertCommand { get; }
        public ICommand OpenItemInEditorCommand { get; }
        public ICommand OpenFolderInConvertCommand { get; }
        public ICommand OpenFolderInEditorCommand { get; }
        public ICommand RevealItemInExplorerCommand { get; }
        public ICommand RevealFolderInExplorerCommand { get; }
        public ICommand ToggleIncludeSubfoldersCommand { get; }
        public ICommand ToggleMobileFoldersCommand { get; }

        private bool _isPhoneMode;
        public bool IsPhoneMode
        {
            get => _isPhoneMode;
            set
            {
                if (SetProperty(ref _isPhoneMode, value))
                {
                    OnPropertyChanged(nameof(IsDesktopSidebarMode));
                }
            }
        }
        public bool IsDesktopSidebarMode => !_isPhoneMode;

        private bool _isMobileFoldersOpen;
        public bool IsMobileFoldersOpen
        {
            get => _isMobileFoldersOpen;
            set => SetProperty(ref _isMobileFoldersOpen, value);
        }

        public string SelectedFolderLabel => SelectedFolder?.DisplayName ?? "All Photos";

        public bool HasCatalogFolders => (_settingsService.Settings.LibraryFolders?.Count ?? 0) > 0;
        public bool HasPhotos => FilteredPhotos.Count > 0;
        // Kept incrementally: the getters below are raised by NotifyPhotoListChanged, and a
        // LINQ scan here used to run once per raised property on every keystroke/selection.
        public int SelectedPhotosCount => _selectedCount;
        public bool HasSelection => SelectedPhotosCount > 0;
        public int ActionTargetCount => HasSelection ? SelectedPhotosCount : FilteredPhotos.Count;
        public string PhotoCountLabel => FilteredPhotos.Count == 1 ? "1 photo" : $"{FilteredPhotos.Count} photos";
        public string SelectionBadgeLabel => HasSelection
            ? LocalizationManager.TrFormat("CameraGallerySelectionCount", SelectedPhotosCount)
            : string.Empty;
        public string OpenInConvertLabel => ActionTargetCount > 0 ? $"Convert ({ActionTargetCount})" : "Convert";
        public string OpenInEditorLabel => ActionTargetCount > 0 ? $"Editor ({ActionTargetCount})" : "Editor";

        private LibraryPhotoItem? SelectedPhoto => FilteredPhotos.FirstOrDefault(p => p.IsSelected);

        private LibraryFolderNode? _selectedFolder;
        public LibraryFolderNode? SelectedFolder
        {
            get => _selectedFolder;
            set
            {
                var prev = _selectedFolder;
                if (SetProperty(ref _selectedFolder, value))
                {
                    if (prev != null) prev.IsSelected = false;
                    if (value != null) value.IsSelected = true;
                    OnPropertyChanged(nameof(SelectedFolderLabel));
                    LoadPhotosForSelectedFolder();
                }
            }
        }

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value ?? string.Empty))
                {
                    ScheduleFilterRefresh();
                }
            }
        }

        /// <summary>
        /// Typing in the search box must not rebuild the whole filtered list on every keystroke:
        /// coalesce bursts and apply only the latest query.
        /// </summary>
        private void ScheduleFilterRefresh()
        {
            int version = Interlocked.Increment(ref _searchDebounceVersion);
            _ = Task.Delay(SearchDebounceMilliseconds).ContinueWith(_ =>
            {
                if (version != Volatile.Read(ref _searchDebounceVersion)) return;
                RunOnUi(ApplyFilter);
            }, TaskScheduler.Default);
        }

        private bool _includeSubfolders = true;
        public bool IncludeSubfolders
        {
            get => _includeSubfolders;
            set
            {
                if (SetProperty(ref _includeSubfolders, value))
                {
                    _settingsService.Settings.LibraryIncludeSubfolders = value;
                    _settingsService.Save();
                    LoadPhotosForSelectedFolder();
                }
            }
        }

        private bool _isScanning;
        public bool IsScanning
        {
            get => _isScanning;
            private set => SetProperty(ref _isScanning, value);
        }

        private string _statusText = "Add a folder to browse RAW photos in your catalog.";
        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        private async Task ExecuteAddFolderAsync()
        {
            string? folder = await _dialogService.ShowFolderBrowserDialogAsync(
                _ownerResolver(),
                "Add Folder to Library Catalog");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                AddFolderPath(folder);
            }
        }

        private static bool CheckDirectoryExists(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                if (Directory.Exists(path)) return true;
            }
            catch { }
            return DialogService.PlatformDirectoryExistsResolver?.Invoke(path) == true;
        }

        public bool AddFolderPath(string folderPath)
        {
            if (IsScopedView)
            {
                CloseScope();
            }

            if (!CheckDirectoryExists(folderPath)) return false;

            bool isPosixReal = false;
            try { isPosixReal = Directory.Exists(folderPath); } catch { }
            string fullPath = (isPosixReal ? Path.GetFullPath(folderPath) : folderPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var list = _settingsService.Settings.LibraryFolders ??= new List<string>();
            if (!list.Any(existing => string.Equals(
                    existing.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    fullPath,
                    StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(fullPath);
                _settingsService.Save();
            }

            RebuildFolderTree(selectPath: fullPath);
            OnPropertyChanged(nameof(HasCatalogFolders));
            return true;
        }

        public void RemoveFolder(LibraryFolderNode? node)
        {
            if (node == null || !node.IsRoot || node.IsAllCatalog) return;

            var list = _settingsService.Settings.LibraryFolders;
            if (list == null) return;

            string target = node.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int removed = list.RemoveAll(f => string.Equals(
                f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                target,
                StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                _settingsService.Save();
                RebuildFolderTree(selectPath: null);
                OnPropertyChanged(nameof(HasCatalogFolders));
            }
        }

        public void RefreshCatalogFolders()
        {
            string? keepPath = SelectedFolder?.FolderPath;
            bool wasAll = SelectedFolder?.IsAllCatalog == true;
            RebuildFolderTree(selectPath: wasAll ? "__ALL__" : keepPath);
        }

        private void RebuildFolderTree(string? selectPath)
        {
            _isLoaded = true;
            _scanTreeCts?.Cancel();
            var cts = new CancellationTokenSource();
            _scanTreeCts = cts;

            FolderRoots.Clear();
            var configured = (_settingsService.Settings.LibraryFolders ?? new List<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (configured.Count == 0)
            {
                SelectedFolder = null;
                ClearPhotoList();
                StatusText = "Add a folder to browse RAW photos in your catalog.";
                OnPropertyChanged(nameof(HasCatalogFolders));
                return;
            }

            var allNode = new LibraryFolderNode("__ALL__", "All Catalog Photos", isRoot: false, isAllCatalog: true);
            FolderRoots.Add(allNode);

            var rootNodes = new List<LibraryFolderNode>();
            foreach (string path in configured)
            {
                bool exists = CheckDirectoryExists(path);
                string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(name)) name = path;
                var node = new LibraryFolderNode(path, name, isRoot: true, isAllCatalog: false, isMissing: !exists);
                FolderRoots.Add(node);
                rootNodes.Add(node);
            }

            LibraryFolderNode? toSelect = allNode;
            if (!string.IsNullOrWhiteSpace(selectPath) && selectPath != "__ALL__")
            {
                toSelect = rootNodes.FirstOrDefault(r => string.Equals(r.FolderPath, selectPath, StringComparison.OrdinalIgnoreCase)) ?? allNode;
            }
            SelectedFolder = toSelect;

            // Populate subfolder tree & folder counts asynchronously so UI stays snappy on large drives
            var ct = cts.Token;
            _ = Task.Run(() =>
            {
                int grandTotal = 0;
                var perRootResults = new List<(LibraryFolderNode Root, int Total, List<LibraryFolderNode> Children)>();

                foreach (var root in rootNodes)
                {
                    if (ct.IsCancellationRequested) return;
                    if (root.IsMissing || !CheckDirectoryExists(root.FolderPath))
                    {
                        perRootResults.Add((root, 0, new List<LibraryFolderNode>()));
                        continue;
                    }

                    int total = 0;
                    var children = BuildSubfolderNodes(root.FolderPath, depth: 0, maxDepth: 4, ref total, ct);
                    grandTotal += total;
                    perRootResults.Add((root, total, children));
                }

                if (ct.IsCancellationRequested) return;
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    allNode.PhotoCount = grandTotal;
                    foreach (var (root, total, children) in perRootResults)
                    {
                        root.PhotoCount = total;
                        root.Children.Clear();
                        foreach (var child in children)
                        {
                            root.Children.Add(child);
                        }
                    }
                });
            }, ct);
        }

        private List<LibraryFolderNode> BuildSubfolderNodes(string dirPath, int depth, int maxDepth, ref int totalRawCount, CancellationToken ct)
        {
            int directCount = 0;
            var children = new List<LibraryFolderNode>();

            var safEntries = DialogService.PlatformDirectoryEnumerator?.Invoke(dirPath);
            if (safEntries != null)
            {
                var subDirs = new List<PlatformDirectoryEntry>();
                foreach (var entry in safEntries)
                {
                    if (ct.IsCancellationRequested) break;
                    if (entry.IsDirectory)
                    {
                        subDirs.Add(entry);
                    }
                    else if (_supportedExtensions.Contains(Path.GetExtension(entry.Name)))
                    {
                        directCount++;
                    }
                }

                totalRawCount += directCount;
                if (depth >= maxDepth) return children;

                foreach (var sub in subDirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (ct.IsCancellationRequested) break;
                    int subTotal = 0;
                    var subChildren = BuildSubfolderNodes(sub.FullPath, depth + 1, maxDepth, ref subTotal, ct);
                    if (subTotal > 0 || subChildren.Count > 0)
                    {
                        totalRawCount += subTotal;
                        var childNode = new LibraryFolderNode(sub.FullPath, sub.Name, isRoot: false)
                        {
                            PhotoCount = subTotal,
                            IsExpanded = false
                        };
                        foreach (var c in subChildren)
                        {
                            childNode.Children.Add(c);
                        }
                        children.Add(childNode);
                    }
                }
                return children;
            }

            try
            {
                foreach (var file in Directory.EnumerateFiles(dirPath))
                {
                    if (ct.IsCancellationRequested) break;
                    if (_supportedExtensions.Contains(Path.GetExtension(file)))
                    {
                        directCount++;
                    }
                }
            }
            catch { }

            totalRawCount += directCount;
            if (depth >= maxDepth) return children;

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(dirPath).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        var attrs = File.GetAttributes(subDir);
                        if ((attrs & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                            continue;
                    }
                    catch
                    {
                        continue;
                    }

                    int subTotal = 0;
                    var subChildren = BuildSubfolderNodes(subDir, depth + 1, maxDepth, ref subTotal, ct);
                    if (subTotal > 0 || subChildren.Count > 0)
                    {
                        totalRawCount += subTotal;
                        var childNode = new LibraryFolderNode(subDir, Path.GetFileName(subDir), isRoot: false)
                        {
                            PhotoCount = subTotal,
                            IsExpanded = false
                        };
                        foreach (var c in subChildren)
                        {
                            childNode.Children.Add(c);
                        }
                        children.Add(childNode);
                    }
                }
            }
            catch { }

            return children;
        }

        private void ClearPhotoList()
        {
            _loadPhotosCts?.Cancel();
            _loadPhotosCts = null;
            Viewer.Close();
            ResetThumbnailPipeline();
            foreach (var item in _allFolderPhotos)
            {
                item.Dispose();
            }
            _allFolderPhotos.Clear();
            FilteredPhotos.Clear();
            _selectionAnchor = null;
            _selectedCount = 0;
            IsScanning = false;
            NotifyPhotoListChanged();
        }

        private void LoadPhotosForSelectedFolder()
        {
            if (IsScopedView)
            {
                return;
            }

            var folder = SelectedFolder;
            if (folder == null)
            {
                ClearPhotoList();
                return;
            }

            ClearPhotoList();
            var cts = new CancellationTokenSource();
            _loadPhotosCts = cts;
            var ct = cts.Token;
            ResetThumbnailPipeline();

            IsScanning = true;
            StatusText = $"Scanning {folder.DisplayName}...";

            var rootsToScan = folder.IsAllCatalog
                ? (_settingsService.Settings.LibraryFolders ?? new List<string>()).Where(CheckDirectoryExists).ToList()
                : (CheckDirectoryExists(folder.FolderPath) ? new List<string> { folder.FolderPath } : new List<string>());
            bool recursive = folder.IsAllCatalog || IncludeSubfolders;

            _ = Task.Run(async () =>
            {
                try
                {
                    var found = EnumerateRawFilesWithSizes(rootsToScan, recursive, ct);
                    if (ct.IsCancellationRequested) return;

                    var items = new List<LibraryPhotoItem>(found.Count);
                    foreach (var (path, safSize, timestampUtc) in found)
                    {
                        if (ct.IsCancellationRequested) return;
                        long size = safSize;
                        if (size <= 0)
                        {
                            try { size = new FileInfo(path).Length; } catch { }
                        }
                        // The enumeration already knows the size; don't stat the file again per catalog lookup.
                        bool edited = _catalogService.TryGetParameters(path, out _, size > 0 ? size : null);
                        items.Add(new LibraryPhotoItem(path, size, edited, timestampUtc));
                    }

                    if (ct.IsCancellationRequested) return;
                    RunOnUi(() =>
                    {
                        if (ct.IsCancellationRequested || !ReferenceEquals(_loadPhotosCts, cts)) return;
                        _allFolderPhotos.AddRange(items);
                        foreach (var item in items)
                        {
                            RegisterPhotoItem(item);
                        }
                        ApplyFilter();
                        IsScanning = false;
                        StatusText = items.Count == 0
                            ? $"No supported RAW files in {folder.DisplayName}."
                            : $"{items.Count} RAW file(s) in {folder.DisplayName}";
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Library] Photo scan failed: {ex}");
                }
                finally
                {
                    RunOnUi(() =>
                    {
                        if (ReferenceEquals(_loadPhotosCts, cts))
                        {
                            _loadPhotosCts = null;
                            IsScanning = false;
                        }
                    });
                    cts.Dispose();
                }
            });
        }

        private List<(string Path, long SizeBytes, DateTime? TimestampUtc)> EnumerateRawFilesWithSizes(IEnumerable<string> directories, bool recursive, CancellationToken ct)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var results = new List<(string Path, long SizeBytes, DateTime? TimestampUtc)>();
            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            foreach (string dir in directories)
            {
                if (ct.IsCancellationRequested) break;
                if (!CheckDirectoryExists(dir)) continue;

                if (DialogService.PlatformDirectoryEnumerator != null)
                {
                    var stack = new Stack<string>();
                    stack.Push(dir);
                    bool usedSaf = false;
                    while (stack.Count > 0 && !ct.IsCancellationRequested)
                    {
                        string cur = stack.Pop();
                        var safEntries = DialogService.PlatformDirectoryEnumerator(cur);
                        if (safEntries == null) continue;
                        usedSaf = true;
                        foreach (var entry in safEntries)
                        {
                            if (ct.IsCancellationRequested) break;
                            if (entry.IsDirectory)
                            {
                                if (recursive) stack.Push(entry.FullPath);
                            }
                            else if (_supportedExtensions.Contains(Path.GetExtension(entry.Name)) && seen.Add(entry.FullPath))
                            {
                                results.Add((entry.FullPath, entry.SizeBytes, null));
                            }
                        }
                    }
                    if (usedSaf) continue;
                }

                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir, "*.*", option))
                    {
                        if (ct.IsCancellationRequested) break;
                        if (_supportedExtensions.Contains(Path.GetExtension(file)) && seen.Add(file))
                        {
                            long size = 0;
                            DateTime? timestamp = null;
                            try
                            {
                                var info = new FileInfo(file);
                                size = info.Length;
                                timestamp = info.LastWriteTimeUtc;
                            }
                            catch { }
                            results.Add((file, size, timestamp));
                        }
                    }
                }
                catch { }
            }

            results.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
            return results;
        }

        private List<string> EnumerateRawFiles(IEnumerable<string> directories, bool recursive, CancellationToken ct)
        {
            return EnumerateRawFilesWithSizes(directories, recursive, ct).Select(x => x.Path).ToList();
        }

        private void ApplyFilter()
        {
            // The viewer pages through this exact list: a filter change invalidates its index.
            Viewer.Close();
            string query = _searchText.Trim();
            var filtered = new List<LibraryPhotoItem>(_allFolderPhotos.Count);
            foreach (var item in _allFolderPhotos)
            {
                if (string.IsNullOrEmpty(query) ||
                    item.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    item.FolderName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(item);
                }
            }
            _filteredPhotos.ReplaceAll(filtered);
            RecomputeSelectedCount();
            NotifyPhotoListChanged();
        }

        private void RecomputeSelectedCount()
        {
            int count = 0;
            foreach (var item in _filteredPhotos)
            {
                if (item.IsSelected) count++;
            }
            _selectedCount = count;
        }

        public void SelectPhoto(LibraryPhotoItem? item, bool ctrlPressed, bool shiftPressed)
        {
            if (item == null || !FilteredPhotos.Contains(item)) return;

            if (!ctrlPressed && !shiftPressed)
            {
                foreach (var p in FilteredPhotos)
                {
                    p.IsSelected = ReferenceEquals(p, item);
                }
                _selectionAnchor = item;
                RecomputeSelectedCount();
                NotifyPhotoListChanged();
                return;
            }

            if (shiftPressed)
            {
                var anchor = (_selectionAnchor != null && FilteredPhotos.Contains(_selectionAnchor))
                    ? _selectionAnchor
                    : (SelectedPhoto ?? item);
                _selectionAnchor ??= anchor;
                int a = FilteredPhotos.IndexOf(anchor);
                int b = FilteredPhotos.IndexOf(item);
                if (a >= 0 && b >= 0)
                {
                    int lo = Math.Min(a, b);
                    int hi = Math.Max(a, b);
                    for (int i = 0; i < FilteredPhotos.Count; i++)
                    {
                        if (!ctrlPressed)
                        {
                            FilteredPhotos[i].IsSelected = i >= lo && i <= hi;
                        }
                        else if (i >= lo && i <= hi)
                        {
                            FilteredPhotos[i].IsSelected = true;
                        }
                    }
                }
                RecomputeSelectedCount();
                NotifyPhotoListChanged();
                return;
            }

            item.IsSelected = !item.IsSelected;
            if (item.IsSelected)
            {
                _selectionAnchor = item;
            }
            RecomputeSelectedCount();
            NotifyPhotoListChanged();
        }

        public void SelectAllPhotos()
        {
            foreach (var p in FilteredPhotos)
            {
                p.IsSelected = true;
            }
            _selectionAnchor ??= FilteredPhotos.FirstOrDefault();
            RecomputeSelectedCount();
            NotifyPhotoListChanged();
        }

        public void ClearPhotoSelection()
        {
            foreach (var p in FilteredPhotos)
            {
                p.IsSelected = false;
            }
            _selectionAnchor = null;
            _selectedCount = 0;
            NotifyPhotoListChanged();
        }

        private List<string> ResolveTargetPaths(LibraryPhotoItem? explicitItem)
        {
            if (explicitItem != null && !explicitItem.IsSelected)
            {
                return new List<string> { explicitItem.FilePath };
            }
            var selected = FilteredPhotos.Where(p => p.IsSelected).Select(p => p.FilePath).ToList();
            if (selected.Count > 0)
            {
                return selected;
            }
            return FilteredPhotos.Select(p => p.FilePath).ToList();
        }

        private void MaterializeAndDispatch(List<string> paths, Action<IReadOnlyList<string>> targetAction)
        {
            if (paths.Count == 0) return;
            var materializer = DialogService.PlatformFileMaterializer;
            if (materializer == null)
            {
                targetAction(paths);
                return;
            }

            _ = Task.Run(() =>
            {
                var resolved = new List<string>(paths.Count);
                foreach (var p in paths)
                {
                    try
                    {
                        string local = materializer(p) ?? p;
                        if (!string.IsNullOrWhiteSpace(local)) resolved.Add(local);
                    }
                    catch { }
                }
                if (resolved.Count > 0)
                {
                    RunOnUi(() => targetAction(resolved));
                }
            });
        }

        public void OpenTargetsInConvert(LibraryPhotoItem? explicitItem = null)
        {
            var paths = ResolveTargetPaths(explicitItem);
            MaterializeAndDispatch(paths, _openInConvert);
        }

        public void OpenTargetsInEditor(LibraryPhotoItem? explicitItem = null)
        {
            var paths = ResolveTargetPaths(explicitItem);
            if (IsCameraFolderScope)
            {
                // The editor only handles RAW/DNG: the camera scope must not send it JPEGs or videos.
                paths = paths.Where(IsEditorSupportedPath).ToList();
            }

            if (paths.Count == 0)
            {
                return;
            }

            MaterializeAndDispatch(paths, _openInEditor);
        }

        private static bool IsEditorSupportedPath(string path) =>
            string.Equals(Path.GetExtension(path), ".dng", StringComparison.OrdinalIgnoreCase);

        private bool CanOpenTargetsInEditor(LibraryPhotoItem? explicitItem)
        {
            if (!IsCameraFolderScope)
            {
                return FilteredPhotos.Count > 0 || explicitItem != null;
            }

            if (explicitItem != null)
            {
                return explicitItem.IsDng;
            }

            var targets = FilteredPhotos.Where(p => p.IsSelected).ToList();
            if (targets.Count == 0)
            {
                targets = FilteredPhotos.ToList();
            }

            return targets.Any(p => p.IsDng);
        }

        private bool CanOpenItemInEditor(LibraryPhotoItem? item) =>
            item != null
                ? !IsCameraFolderScope || item.IsDng
                : CanOpenTargetsInEditor(null);

        private async Task ExecuteOpenFolderAsync(LibraryFolderNode? node, Action<IReadOnlyList<string>> targetAction)
        {
            if (node == null) return;

            // Snapshot what the walk needs on the UI thread; the recursive walk itself can take
            // seconds on a large catalog or a network share and must not block the UI.
            var roots = node.IsAllCatalog
                ? (_settingsService.Settings.LibraryFolders ?? new List<string>()).ToList()
                : new List<string> { node.FolderPath };
            bool recursive = node.IsAllCatalog || IncludeSubfolders;

            _folderOpenCts?.Cancel();
            var cts = new CancellationTokenSource();
            _folderOpenCts = cts;
            var ct = cts.Token;

            List<string> paths;
            try
            {
                paths = await Task.Run(() => EnumerateRawFiles(roots, recursive, ct), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Folder enumeration failed: {ex}");
                return;
            }

            if (ct.IsCancellationRequested) return;
            RunOnUi(() => MaterializeAndDispatch(paths, targetAction));
        }

        private void NotifyPhotoListChanged()
        {
            OnPropertyChanged(nameof(HasPhotos));
            OnPropertyChanged(nameof(SelectedPhotosCount));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(ActionTargetCount));
            OnPropertyChanged(nameof(PhotoCountLabel));
            OnPropertyChanged(nameof(SelectionBadgeLabel));
            OnPropertyChanged(nameof(OpenInConvertLabel));
            OnPropertyChanged(nameof(OpenInEditorLabel));
            OnPropertyChanged(nameof(CanShareSelection));
            OnPropertyChanged(nameof(ShowCameraSelectionActions));
            OnPropertyChanged(nameof(CanDeleteSelection));
            UpdateScopedStatusText();
            (SelectAllPhotosCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearSelectionCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ShareSelectedCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (DeleteSelectedCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (OpenSelectedInEditorCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenItemInEditorCommand as RelayCommand<LibraryPhotoItem>)?.NotifyCanExecuteChanged();
            (OpenViewerCommand as RelayCommand<LibraryPhotoItem>)?.NotifyCanExecuteChanged();
            (OpenSelectedViewerCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenSelectedInConvertCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenSelectedInEditorCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenItemInConvertCommand as RelayCommand<LibraryPhotoItem>)?.NotifyCanExecuteChanged();
            (OpenItemInEditorCommand as RelayCommand<LibraryPhotoItem>)?.NotifyCanExecuteChanged();
        }

        /// <summary>Headless tests have no running dispatcher loop and
        /// cannot post to it; they supply an inline dispatcher here.</summary>
        internal Action<Action> UiDispatch { get; set; } = PostToDispatcher;

        private static void PostToDispatcher(Action action)
        {
            if (Application.Current != null && !Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(action);
            }
            else
            {
                action();
            }
        }

        private void RunOnUi(Action action) => UiDispatch(action);

        /// <summary>
        /// ObservableCollection whose contents can be swapped with a single Reset notification
        /// instead of one CollectionChanged per item.
        /// </summary>
        private sealed class RangeObservableCollection<T> : ObservableCollection<T>
        {
            public void ReplaceAll(IEnumerable<T> items)
            {
                CheckReentrancy();
                var snapshot = new List<T>(items);
                Items.Clear();
                foreach (var item in snapshot)
                {
                    Items.Add(item);
                }
                OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
    }
}
