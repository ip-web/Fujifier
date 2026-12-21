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
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;
using Fujify.Services.Camera;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Optional browsing scope for the Library. The camera opens the Library on its app-private
    /// capture folder without registering that folder in the catalog; the scope decides which
    /// extensions are listed, how they are ordered and what the header says.
    /// </summary>
    public sealed class LibraryScope
    {
        /// <summary>Camera capture folder: every camera media type, newest capture first.</summary>
        public static LibraryScope CameraFolder { get; } = new()
        {
            IsCameraFolder = true,
            IncludeCameraMedia = true,
            NewestFirst = true,
            TitleKey = "CameraGalleryTitle",
            SubtitleKey = "CameraGallerySubtitle"
        };

        /// <summary>The scope is the in-app camera's capture folder (its files are app-created).</summary>
        public bool IsCameraFolder { get; init; }

        /// <summary>Also list JPEG and video captures, not only the catalog's RAW/DNG formats.</summary>
        public bool IncludeCameraMedia { get; init; }

        /// <summary>Order by capture time descending instead of the catalog's path order.</summary>
        public bool NewestFirst { get; init; }

        /// <summary>Localization key for the scope title, or null for the catalog's own title.</summary>
        public string? TitleKey { get; init; }

        /// <summary>Localization key for the scope subtitle, or null.</summary>
        public string? SubtitleKey { get; init; }
    }

    /// <summary>
    /// Scoped browsing half of the Library: opens one folder in place (no catalog persistence),
    /// lists the camera media types when the scope asks for them, and distinguishes an empty
    /// folder from an unreadable one.
    /// </summary>
    public sealed partial class LibraryViewModel
    {
        private readonly Action? _exitScope;
        private LibraryScope? _activeScope;
        private string? _scopedFolderPath;
        private CancellationTokenSource? _scopeLoadCts;
        private bool _isScopeAccessDenied;

        /// <summary>The scope currently shown, or null while browsing the catalog.</summary>
        public LibraryScope? ActiveScope => _activeScope;

        /// <summary>True while the Library shows a scoped folder instead of the catalog tree.</summary>
        public bool IsScopedView => _activeScope != null;

        /// <summary>True when the scope is the in-app camera capture folder.</summary>
        public bool IsCameraFolderScope => _activeScope?.IsCameraFolder == true;

        /// <summary>Folder the current scope reads; null when it could not be resolved.</summary>
        public string? ScopedFolderPath => _scopedFolderPath;

        /// <summary>True when the scoped folder cannot be read (permission denied).</summary>
        public bool IsScopeAccessDenied
        {
            get => _isScopeAccessDenied;
            private set => SetProperty(ref _isScopeAccessDenied, value);
        }

        public string ScopeTitle => _activeScope?.TitleKey is { } titleKey
            ? LocalizationManager.Tr(titleKey)
            : "Library Catalog";

        public string ScopeSubtitle => _activeScope?.SubtitleKey is { } subtitleKey
            ? LocalizationManager.Tr(subtitleKey)
            : PhotoCountLabel;

        /// <summary>Refresh tooltip: the scoped camera folder has its own wording.</summary>
        public string RefreshToolTip => IsScopedView
            ? LocalizationManager.Tr("CameraGalleryRefresh")
            : "Refresh catalog folders";

        /// <summary>Adding/removing catalog folders is only offered outside a scope.</summary>
        public bool CanManageCatalogFolders => !IsScopedView;

        /// <summary>
        /// Opens the Library on one folder without registering it in the catalog or persisting it
        /// into settings. Every call rescans, so reopening after a capture refreshes the list.
        /// </summary>
        public void OpenScoped(string? folderPath, LibraryScope scope)
        {
            if (scope == null)
            {
                throw new ArgumentNullException(nameof(scope));
            }

            _isLoaded = true;
            _activeScope = scope;
            _scopedFolderPath = folderPath;

            // A search carried over from the catalog would hide the new captures.
            _searchText = string.Empty;
            Interlocked.Increment(ref _searchDebounceVersion);
            OnPropertyChanged(nameof(SearchText));

            SelectedFolder = null;
            FolderRoots.Clear();
            RaiseScopePropertiesChanged();
            ReloadScopedFolder();
        }

        /// <summary>Leaves the scope; the next Library open rebuilds the normal catalog.</summary>
        public void CloseScope()
        {
            if (_activeScope == null)
            {
                return;
            }

            _scopeLoadCts?.Cancel();
            _scopeLoadCts = null;
            _activeScope = null;
            _scopedFolderPath = null;
            _isLoaded = false;
            ClearPhotoList();
            IsScopeAccessDenied = false;
            StatusText = "Add a folder to browse RAW photos in your catalog.";
            FolderRoots.Clear();
            RaiseScopePropertiesChanged();
        }

        /// <summary>Rescans the scoped folder: the refresh action and every scope reopen.</summary>
        public void ReloadScopedFolder()
        {
            var scope = _activeScope;
            if (scope == null)
            {
                return;
            }

            _scopeLoadCts?.Cancel();
            var cts = new CancellationTokenSource();
            _scopeLoadCts = cts;
            var ct = cts.Token;

            ClearPhotoList();
            IsScopeAccessDenied = false;

            string? folderPath = _scopedFolderPath;
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                IsScanning = false;
                IsScopeAccessDenied = true;
                StatusText = LocalizationManager.Tr("CameraGalleryAccessDenied");
                return;
            }

            IsScanning = true;
            StatusText = $"Scanning {Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar))}...";

            _ = Task.Run(() =>
            {
                var (items, accessDenied) = ScanScopedFolder(folderPath, scope, ct);
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(_scopeLoadCts, cts))
                    {
                        return;
                    }

                    IsScopeAccessDenied = accessDenied;
                    _allFolderPhotos.AddRange(items);
                    foreach (var item in items)
                    {
                        RegisterPhotoItem(item);
                    }

                    ApplyFilter();
                    IsScanning = false;
                    StatusText = accessDenied
                        ? LocalizationManager.Tr("CameraGalleryAccessDenied")
                        : items.Count == 0
                            ? LocalizationManager.Tr("CameraGalleryEmpty")
                            : $"{items.Count} photo(s)";
                    OnPropertyChanged(nameof(ScopeSubtitle));
                });
            }, ct);
        }

        /// <summary>Refresh button: rescans the scope, or the catalog tree when not scoped.</summary>
        private void RefreshCurrentView()
        {
            if (IsScopedView)
            {
                ReloadScopedFolder();
                return;
            }

            RefreshCatalogFolders();
        }

        /// <summary>
        /// Enumerates the scoped folder on a worker thread. Returns the items and whether the
        /// folder was unreadable, so an empty folder is not reported as a permission problem.
        /// </summary>
        private (List<LibraryPhotoItem> Items, bool AccessDenied) ScanScopedFolder(
            string folderPath, LibraryScope scope, CancellationToken ct)
        {
            var items = new List<LibraryPhotoItem>();
            try
            {
                var directory = new DirectoryInfo(folderPath);
                foreach (var file in directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly))
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        CameraCaptureKind? cameraKind = CameraCaptureGalleryService.ClassifyKind(file.Name);
                        bool supported = _supportedExtensions.Contains(file.Extension)
                            || (scope.IncludeCameraMedia && cameraKind != null);
                        if (!supported)
                        {
                            continue;
                        }

                        file.Refresh();
                        if (!file.Exists)
                        {
                            continue;
                        }

                        int? width = null;
                        int? height = null;
                        if (cameraKind is CameraCaptureKind.Jpeg or CameraCaptureKind.Dng
                            && CameraCaptureGalleryService.TryReadPixelDimensions(
                                file.FullName, cameraKind.Value, out int pixelWidth, out int pixelHeight))
                        {
                            width = pixelWidth;
                            height = pixelHeight;
                        }

                        items.Add(new LibraryPhotoItem(
                            file.FullName,
                            file.Length,
                            hasCatalogEdits: false,
                            file.LastWriteTimeUtc,
                            width,
                            height,
                            cameraKind));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Library] Skipping unreadable scoped file '{file.FullName}': {ex.Message}");
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                return (items, true);
            }
            catch (System.Security.SecurityException)
            {
                return (items, true);
            }
            catch (DirectoryNotFoundException)
            {
                // The capture folder is created on the first capture: an absent folder is empty.
                return (items, false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Library] Scoped folder scan failed: {ex.Message}");
                return (items, false);
            }

            SortScopedItems(items, scope);
            return (items, false);
        }

        private static void SortScopedItems(List<LibraryPhotoItem> items, LibraryScope scope)
        {
            if (scope.NewestFirst)
            {
                items.Sort((a, b) =>
                {
                    int byTime = (b.TimestampUtc ?? DateTime.MinValue)
                        .CompareTo(a.TimestampUtc ?? DateTime.MinValue);
                    return byTime != 0
                        ? byTime
                        : string.Compare(b.FilePath, a.FilePath, StringComparison.OrdinalIgnoreCase);
                });
                return;
            }

            items.Sort((a, b) => string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase));
        }

        private void RaiseScopePropertiesChanged()
        {
            OnPropertyChanged(nameof(ActiveScope));
            OnPropertyChanged(nameof(IsScopedView));
            OnPropertyChanged(nameof(IsCameraFolderScope));
            OnPropertyChanged(nameof(ScopedFolderPath));
            OnPropertyChanged(nameof(ScopeTitle));
            OnPropertyChanged(nameof(ScopeSubtitle));
            OnPropertyChanged(nameof(RefreshToolTip));
            OnPropertyChanged(nameof(CanManageCatalogFolders));
            OnPropertyChanged(nameof(CanShareSelection));
            OnPropertyChanged(nameof(ShowCameraSelectionActions));
            (ExitScopeCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
