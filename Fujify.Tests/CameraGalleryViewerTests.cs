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
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Stage 2 of the Library redirect: the camera gallery button opens the Library scoped to the
/// camera capture folder (no catalog persistence), Back returns to the camera, and the scoped
/// view covers camera media types, empty folders, permission denial and refresh after a capture.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraGalleryViewerTests : IClassFixture<GcAfterClassFixture>
{
    private sealed class NullThumbnailService : IThumbnailService
    {
        public Bitmap? GenerateThumbnail(string filePath, int? orientation = null) => null;

        public Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

        public Bitmap? GetPlaceholderImage() => null;
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            FolderPath = Path.Combine(Path.GetTempPath(), "fujify_camera_redirect_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(FolderPath);
        }

        public string FolderPath { get; }

        public string Write(string name, DateTime? timestampUtc = null, string content = "capture")
        {
            string filePath = Path.Combine(FolderPath, name);
            File.WriteAllText(filePath, content);
            if (timestampUtc != null)
            {
                File.SetLastWriteTimeUtc(filePath, timestampUtc.Value);
            }

            return filePath;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(FolderPath, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup: a locked file must not fail the test run.
            }
        }
    }

    private sealed class StagingResolverScope : IDisposable
    {
        private readonly Func<string>? _previous;

        public StagingResolverScope(Func<string>? resolver)
        {
            _previous = DialogService.PlatformStagingDirectoryResolver;
            DialogService.PlatformStagingDirectoryResolver = resolver;
        }

        public void Dispose() => DialogService.PlatformStagingDirectoryResolver = _previous;
    }

    private static MainViewModel CreateMainViewModel()
    {
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        vm.UpdateLayoutMode(390, 844);
        vm.Library.UiDispatch = action => action();
        return vm;
    }

    private static LibraryViewModel CreateLibrary(
        IThumbnailService? thumbnailService = null,
        IDialogService? dialogService = null,
        Action<IReadOnlyList<string>>? openInEditor = null)
    {
        var library = new LibraryViewModel(
            dialogService ?? new NoopDialogService(),
            thumbnailService ?? new NullThumbnailService(),
            new InMemorySettingsService(),
            new PhotoCatalogService(customCatalogPath: null, persistToDisk: false),
            new[] { ".raf", ".dng" },
            ownerResolver: () => null,
            openInConvert: _ => { },
            openInEditor: openInEditor ?? (_ => { }))
        {
            UiDispatch = action => action()
        };
        return library;
    }

    private sealed class ShareHookScope : IDisposable
    {
        private readonly Action<CameraShareFile>? _previousSingle;
        private readonly Action<IReadOnlyList<CameraShareFile>>? _previousMultiple;

        public ShareHookScope(
            Action<CameraShareFile>? single,
            Action<IReadOnlyList<CameraShareFile>>? multiple)
        {
            _previousSingle = MobileCameraServiceRegistry.PlatformShareFileCallback;
            _previousMultiple = MobileCameraServiceRegistry.PlatformShareFilesCallback;
            MobileCameraServiceRegistry.PlatformShareFileCallback = single;
            MobileCameraServiceRegistry.PlatformShareFilesCallback = multiple;
        }

        public void Dispose()
        {
            MobileCameraServiceRegistry.PlatformShareFileCallback = _previousSingle;
            MobileCameraServiceRegistry.PlatformShareFilesCallback = _previousMultiple;
        }
    }

    private sealed class TrashOverrideScope : IDisposable
    {
        private readonly Func<string, bool>? _previous;

        public TrashOverrideScope(Func<string, bool> operation)
        {
            _previous = FileTrashHelper.TrashOperationOverride;
            FileTrashHelper.TrashOperationOverride = operation;
        }

        public void Dispose() => FileTrashHelper.TrashOperationOverride = _previous;
    }

    /// <summary>Dialog surface that accepts every confirmation and records the last question.</summary>
    private sealed class ConfirmingDialogService : IDialogService
    {
        private readonly NoopDialogService _inner = new();

        public int ConfirmationCount { get; private set; }
        public string? LastTitle { get; private set; }

        public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true)
            => _inner.ShowMessageAsync(owner, title, message, isSuccess);

        public Task<bool> ShowConfirmationAsync(
            Window? owner, string title, string message, string? confirmText = null, string? cancelText = null)
        {
            ConfirmationCount++;
            LastTitle = title;
            return Task.FromResult(true);
        }

        public Task<Models.FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath)
            => _inner.PromptFileConflictAsync(owner, destinationFilePath);

        public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true)
            => _inner.ShowOpenFileDialogAsync(owner, title, allowMultiple);

        public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(
            Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions)
            => _inner.ShowOpenFolderFilesDialogAsync(owner, title, supportedExtensions);

        public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title)
            => _inner.ShowFolderBrowserDialogAsync(owner, title);

        public Task ShowPreferencesDialogAsync(Window? owner) => _inner.ShowPreferencesDialogAsync(owner);

        public Task ShowAboutDialogAsync(Window? owner) => _inner.ShowAboutDialogAsync(owner);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        for (int i = 0; i < 400; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(condition(), because);
    }

    private static async Task AddFolderAndWaitAsync(
        LibraryViewModel library, string folder, int expectedCount)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LibraryViewModel.IsScanning)
                && !library.IsScanning
                && library.FilteredPhotos.Count >= expectedCount)
            {
                completed.TrySetResult();
            }
        }

        library.PropertyChanged += OnPropertyChanged;
        try
        {
            Assert.True(library.AddFolderPath(folder));
            if (!library.IsScanning && library.FilteredPhotos.Count >= expectedCount)
            {
                completed.TrySetResult();
            }

            await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            library.PropertyChanged -= OnPropertyChanged;
        }
    }

    private static async Task OpenScopedAndWaitAsync(
        LibraryViewModel library, string folder, int expectedCount)
    {
        library.OpenScoped(folder, LibraryScope.CameraFolder);
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == expectedCount,
            $"the scoped scan of '{folder}' should settle at {expectedCount} item(s)");
    }

    private static async Task OpenCameraLibraryAsync(MainViewModel vm, int expectedCount)
    {
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(
            () => !vm.Library.IsScanning && vm.Library.FilteredPhotos.Count == expectedCount,
            $"the camera capture folder should settle at {expectedCount} item(s)");
    }

    private static async Task ExecuteAsync(ICommand command)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(null);
            return;
        }

        command.Execute(null);
    }

    [Fact]
    public async Task CameraGalleryButton_OpensTheLibraryScopedToTheCaptureFolder()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_old.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_20240102_100000_000_new.dng", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_VID_20240103_100000_new.mp4", new DateTime(2024, 1, 3, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("notes.txt");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.SelectCameraModeCommand.Execute(null);
        Assert.True(vm.IsCameraActive);

        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.False(vm.IsCameraActive);
        Assert.True(vm.IsLibraryOpen);
        Assert.True(vm.Library.IsScopedView);
        Assert.True(vm.Library.IsCameraFolderScope);
        Assert.Equal(folder.FolderPath, vm.Library.ScopedFolderPath);
        Assert.True(vm.IsCameraLibraryOpen);

        await WaitUntilAsync(
            () => !vm.Library.IsScanning && vm.Library.FilteredPhotos.Count == 3,
            "the camera folder should list its JPEG, DNG and video captures");

        Assert.Equal(
            new[]
            {
                "FUJI_VID_20240103_100000_new.mp4",
                "FUJI_20240102_100000_000_new.dng",
                "FUJI_20240101_100000_000_old.jpg"
            },
            vm.Library.FilteredPhotos.Select(p => p.FileName).ToArray());
        Assert.DoesNotContain(vm.Library.FilteredPhotos, p => p.FileName == "notes.txt");
    }

    [Fact]
    public async Task CameraGalleryButton_DoesNotPersistTheCaptureFolderInTheCatalog()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the scoped scan should finish");

        Assert.DoesNotContain(vm.Library.FolderRoots, node => node.FolderPath == folder.FolderPath);
        var settings = Assert.IsAssignableFrom<InMemorySettingsService>(vm.SettingsService);
        Assert.DoesNotContain(folder.FolderPath, settings.Settings.LibraryFolders ?? new List<string>());
    }

    [Fact]
    public async Task Back_ClosesTheScopedViewerThenReturnsToTheCamera()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.SelectCameraModeCommand.Execute(null);
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 1,
            "the scoped folder should list the capture");

        vm.Library.OpenViewerCommand.Execute(vm.Library.FilteredPhotos[0]);
        Assert.True(vm.Library.Viewer.IsOpen);

        // First Back closes the viewer; the scoped Library stays.
        Assert.True(vm.HandleBackAction());
        Assert.False(vm.Library.Viewer.IsOpen);
        Assert.True(vm.IsLibraryOpen);
        Assert.True(vm.Library.IsScopedView);
        Assert.False(vm.IsCameraActive);

        // Second Back returns to the camera, not to the Library root.
        Assert.True(vm.HandleBackAction());
        Assert.False(vm.IsLibraryOpen);
        Assert.False(vm.Library.IsScopedView);
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsCameraLibraryOpen);
    }

    [Fact]
    public async Task ScopedLibrary_EmptyFolder_ShowsTheNoPhotosState()
    {
        using var folder = new TempFolder();
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the empty scoped scan should finish");

        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.False(vm.Library.IsScopeAccessDenied);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryEmpty"), vm.Library.StatusText);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryTitle"), vm.Library.ScopeTitle);
    }

    [Fact]
    public void ScopedLibrary_UnresolvableFolder_ShowsThePermissionDeniedState()
    {
        using var resolver = new StagingResolverScope(() => null!);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.Library.IsScopeAccessDenied);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryAccessDenied"), vm.Library.StatusText);
        Assert.Empty(vm.Library.FilteredPhotos);
    }

    [Fact]
    public void ScopedLibrary_ThrowingResolver_ShowsThePermissionDeniedState()
    {
        using var resolver = new StagingResolverScope(() => throw new UnauthorizedAccessException("denied"));

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.Library.IsScopeAccessDenied);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryAccessDenied"), vm.Library.StatusText);
    }

    [Fact]
    public async Task RefreshAfterCapture_KeepsTheNewestShotPresentAndFirst()
    {
        using var folder = new TempFolder();
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the initial scoped scan should finish");
        Assert.Empty(vm.Library.FilteredPhotos);

        folder.Write("FUJI_20240101_100000_000_first.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        vm.Library.RefreshLibraryCommand.Execute(null);
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 1,
            "the refresh should pick up the first capture");
        Assert.Equal("FUJI_20240101_100000_000_first.jpg", vm.Library.FilteredPhotos[0].FileName);

        folder.Write("FUJI_20240102_100000_000_second.jpg", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        vm.Library.RefreshLibraryCommand.Execute(null);
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 2,
            "the second refresh should pick up the newest capture");
        Assert.Equal("FUJI_20240102_100000_000_second.jpg", vm.Library.FilteredPhotos[0].FileName);

        // Reopening from the camera is a refresh too: the newest shot is there and first.
        folder.Write("FUJI_20240103_100000_000_third.jpg", new DateTime(2024, 1, 3, 10, 0, 0, DateTimeKind.Utc));
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 3,
            "reopening from the camera should rescan the capture folder");
        Assert.Equal("FUJI_20240103_100000_000_third.jpg", vm.Library.FilteredPhotos[0].FileName);
    }

    [Fact]
    public async Task ScopedCameraView_ListsCameraMediaWithoutChangingTheCatalogFilter()
    {
        using var folder = new TempFolder();
        folder.Write("IMG_0001.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("IMG_0002.dng", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("clip.mp4", new DateTime(2024, 1, 3, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("notes.txt");

        var library = CreateLibrary();
        await AddFolderAndWaitAsync(library, folder.FolderPath, expectedCount: 1);

        // Normal catalog browsing keeps the RAW/DNG-only filter.
        Assert.Equal(new[] { "IMG_0002.dng" }, library.FilteredPhotos.Select(p => p.FileName).ToArray());

        library.OpenScoped(folder.FolderPath, LibraryScope.CameraFolder);
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == 3,
            "the camera scope should list JPEG, DNG and video captures");
        Assert.Equal(
            new[] { "clip.mp4", "IMG_0002.dng", "IMG_0001.jpg" },
            library.FilteredPhotos.Select(p => p.FileName).ToArray());
    }

    [Fact]
    public void CameraMediaItems_ExposeKindDimensionsAndMimeType()
    {
        var jpeg = new LibraryPhotoItem(
            @"C:\captures\FUJI_0001.jpg", 2048, hasCatalogEdits: false,
            DateTime.UtcNow, pixelWidth: 4000, pixelHeight: 3000, cameraKind: CameraCaptureKind.Jpeg);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryKindJpeg"), jpeg.KindLabel);
        Assert.Equal("JPEG", jpeg.BadgeLabel);
        Assert.True(jpeg.HasPixelDimensions);
        Assert.Equal("4000 × 3000", jpeg.PixelDimensionsLabel);
        Assert.Equal("image/jpeg", jpeg.MimeType);
        Assert.False(jpeg.IsVideo);
        Assert.True(jpeg.IsPhoto);

        var video = new LibraryPhotoItem(
            @"C:\captures\FUJI_0001.mp4", 2048, hasCatalogEdits: false,
            cameraKind: CameraCaptureKind.Video);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryKindVideo"), video.KindLabel);
        Assert.Equal("VIDEO", video.BadgeLabel);
        Assert.Equal("video/mp4", video.MimeType);
        Assert.True(video.IsVideo);
        Assert.False(video.IsPhoto);
        Assert.False(video.HasPixelDimensions);
        Assert.Equal(string.Empty, video.PixelDimensionsLabel);

        var catalogRaw = new LibraryPhotoItem(@"C:\catalog\IMG_0001.RAF", 1024, hasCatalogEdits: false);
        Assert.Equal(catalogRaw.ExtensionBadge, catalogRaw.BadgeLabel);
        Assert.Equal("image/x-fuji-raf", catalogRaw.MimeType);
    }

    [Fact]
    public async Task CameraScope_EditorActionsStayDngOnly()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_20240102_100000_000.dng", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        var opened = new List<string>();
        var library = CreateLibrary(openInEditor: paths => opened.AddRange(paths));
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        var jpeg = library.FilteredPhotos.Single(p => p.FileName.EndsWith(".jpg", StringComparison.Ordinal));
        var dng = library.FilteredPhotos.Single(p => p.FileName.EndsWith(".dng", StringComparison.Ordinal));

        library.SelectPhoto(jpeg, ctrlPressed: false, shiftPressed: false);
        Assert.False(library.OpenSelectedInEditorCommand.CanExecute(null));
        Assert.False(library.OpenItemInEditorCommand.CanExecute(jpeg));
        library.OpenTargetsInEditor(jpeg);
        Assert.Empty(opened);

        library.SelectPhoto(dng, ctrlPressed: false, shiftPressed: false);
        Assert.True(library.OpenSelectedInEditorCommand.CanExecute(null));
        Assert.True(library.OpenItemInEditorCommand.CanExecute(dng));
        library.OpenTargetsInEditor(dng);
        Assert.Equal(new[] { dng.FilePath }, opened);
    }

    [Fact]
    public async Task CameraScope_MultiShareNeedsTheMultiFileHook()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_20240102_100000_000.jpg", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        var library = CreateLibrary();
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        using var hooks = new ShareHookScope(single: _ => { }, multiple: null);
        library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: true, shiftPressed: false);
        Assert.True(library.CanShareSelection, "One item can use the single-file hook.");

        library.SelectPhoto(library.FilteredPhotos[1], ctrlPressed: true, shiftPressed: false);
        Assert.False(library.CanShareSelection, "A batch needs the multi-file hook.");
        Assert.False(library.ShareSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task CameraScope_DeleteSelectionSkipsFilesNotCreatedByTheCamera()
    {
        using var folder = new TempFolder();
        string capture = folder.Write("FUJI_20240101_100000_000.jpg");
        string stray = folder.Write("IMG_9999.jpg");
        var dialogs = new ConfirmingDialogService();
        var library = CreateLibrary(dialogService: dialogs);
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        library.SelectPhoto(
            library.FilteredPhotos.Single(p => p.FileName.StartsWith("FUJI_", StringComparison.Ordinal)),
            ctrlPressed: true, shiftPressed: false);
        library.SelectPhoto(
            library.FilteredPhotos.Single(p => p.FileName == "IMG_9999.jpg"),
            ctrlPressed: true, shiftPressed: false);
        Assert.True(library.DeleteSelectedCommand.CanExecute(null));

        using (new TrashOverrideScope(_ => false))
        {
            await ExecuteAsync(library.DeleteSelectedCommand);
        }

        Assert.Equal(1, dialogs.ConfirmationCount);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryDeleteConfirmTitle"), dialogs.LastTitle);
        Assert.False(File.Exists(capture));
        Assert.True(File.Exists(stray), "A file the camera did not create must survive the scoped delete.");
        Assert.Single(library.FilteredPhotos);
        Assert.Equal("IMG_9999.jpg", library.FilteredPhotos[0].FileName);
    }

    [Fact]
    public async Task CameraScope_StatusTextTracksTheFilteredList()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_a.jpg");
        folder.Write("FUJI_20240102_100000_000_b.jpg");
        var library = CreateLibrary();
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        library.SearchText = "does-not-match";
        await WaitUntilAsync(
            () => library.FilteredPhotos.Count == 0 && library.StatusText == LocalizationManager.Tr("CameraGalleryEmpty"),
            "an emptied scoped list should show the empty state, not a stale count");

        library.SearchText = string.Empty;
        await WaitUntilAsync(
            () => library.FilteredPhotos.Count == 2
                && library.StatusText == LocalizationManager.TrFormat("PhotosCountPlural", 2),
            "the status should show the localized count again");
    }

    [Fact]
    public async Task CameraScope_ReloadBumpsTheScrollResetVersion()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_a.jpg");
        var library = CreateLibrary();
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 1);
        int before = library.ScopeReloadVersion;

        library.ReloadScopedFolder();

        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == 1 && library.ScopeReloadVersion > before,
            "a scope reload should bump the scroll-reset version");
    }

    [Fact]
    public async Task Scope_LeavingViaConvertOrLibraryTabClearsTheReturnFlag()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.dng");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.UpdateLayoutMode(1024, 768); // tablet: the Library is a sidebar, not a phone screen
        Assert.False(vm.IsPhoneLayout);
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        Assert.True(vm.IsCameraLibraryOpen);

        vm.Library.OpenSelectedInConvertCommand.Execute(null);
        Assert.False(vm.IsCameraLibraryOpen);
        Assert.False(vm.Library.IsScopedView);

        // Reopen, then the Library tab: it goes back to the catalog root and stays open.
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        vm.SelectLibraryModeCommand.Execute(null);
        Assert.True(vm.IsLibraryOpen);
        Assert.False(vm.Library.IsScopedView);
        Assert.False(vm.IsCameraLibraryOpen);
    }

    [Fact]
    public void CameraSelectionActions_AreHostedByBothPhoneAndTabletLayouts()
    {
        XDocument doc = XDocument.Load(
            Path.Combine(AppContext.BaseDirectory, "TestContent", "LibrarySidebarControl.axaml"));
        XNamespace ns = "https://github.com/avaloniaui";

        int rows = doc.Descendants(ns + "Grid")
            .Count(grid => (string?)grid.Attribute("IsVisible") == "{Binding ShowCameraSelectionActions}");
        Assert.Equal(2, rows);
    }

    [Theory]
    [InlineData("MainView.axaml")]
    [InlineData("PhotoEditorView.axaml")]
    [InlineData("PhotoEditorInspectorPanel.axaml")]
    [InlineData("PreferencesWindow.axaml")]
    [InlineData("QuickProcessWindow.axaml")]
    [InlineData("PhotoCameraView.axaml")]
    public void IconOnlyButtons_HaveAccessibleName(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);
        Assert.True(File.Exists(path), $"TestContent/{fileName} is missing from the test output.");

        XDocument doc = XDocument.Load(path);
        XNamespace ns = "https://github.com/avaloniaui";
        var unnamed = new List<string>();
        int index = 0;
        foreach (XElement button in doc.Descendants(ns + "Button"))
        {
            index++;
            if (!IsIconOnlyButton(button, ns))
            {
                continue;
            }

            string? name = (string?)button.Attribute("AutomationProperties.Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                var lineInfo = (IXmlLineInfo)button;
                unnamed.Add($"button #{index} (line {lineInfo.LineNumber})");
            }
        }

        Assert.True(unnamed.Count == 0,
            $"{fileName}: icon-only buttons need AutomationProperties.Name: {string.Join(", ", unnamed)}");
    }

    /// <summary>
    /// A button is icon-only when it renders something (icon path or glyph) but exposes no
    /// letter/digit text. Glyph-only content such as "✕" still counts as an icon.
    /// </summary>
    private static bool IsIconOnlyButton(XElement button, XNamespace ns)
    {
        static bool IsMeaningfulText(string text) =>
            text.Any(char.IsLetterOrDigit)
            || text.Contains("{loc:", StringComparison.Ordinal)
            || text.Contains("{Binding", StringComparison.Ordinal);

        string content = (string?)button.Attribute("Content") ?? string.Empty;
        var texts = button.Descendants(ns + "TextBlock")
            .Select(t => (string?)t.Attribute("Text") ?? string.Empty)
            .ToList();

        if (IsMeaningfulText(content) || texts.Any(IsMeaningfulText))
        {
            return false;
        }

        bool hasVisual = button.Descendants(ns + "PathIcon").Any()
            || content.Length > 0
            || texts.Count > 0;
        return hasVisual;
    }
}
