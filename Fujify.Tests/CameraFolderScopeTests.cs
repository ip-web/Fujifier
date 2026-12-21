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
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.Input;
using Fujify.Common;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests;

/// <summary>
/// Independent Stage 2 coverage of the camera-gallery redirect. The camera button opens the
/// Library scoped to the capture folder (never the catalog), Back unwinds confirmation, info
/// sheet, viewer and finally the scope, and the scoped view handles empty and unreadable
/// folders, camera media types, refresh after a capture and the selection actions.
/// </summary>
[Trait("Category", "Fast")]
public sealed class CameraFolderScopeTests : IClassFixture<GcAfterClassFixture>
{
    private readonly ITestOutputHelper _output;

    public CameraFolderScopeTests(ITestOutputHelper output) => _output = output;

    // ---- doubles and scopes --------------------------------------------------------------

    private sealed class NullThumbnailService : IThumbnailService
    {
        public Avalonia.Media.Imaging.Bitmap? GenerateThumbnail(string filePath, int? orientation = null) => null;

        public Avalonia.Media.Imaging.Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

        public Avalonia.Media.Imaging.Bitmap? GetPlaceholderImage() => null;
    }

    /// <summary>Per-test temp folder; never the real AppData or capture directory.</summary>
    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            FolderPath = Path.Combine(Path.GetTempPath(), "fujify_camera_scope_" + Guid.NewGuid().ToString("N"));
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

    /// <summary>Dialog surface that accepts every confirmation and records what was asked.</summary>
    private sealed class ConfirmingDialogService : IDialogService
    {
        private readonly NoopDialogService _inner = new();

        public int ConfirmationCount { get; private set; }
        public string? LastConfirmationTitle { get; private set; }
        public string? LastConfirmationMessage { get; private set; }

        public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true)
            => _inner.ShowMessageAsync(owner, title, message, isSuccess);

        public Task<bool> ShowConfirmationAsync(
            Window? owner, string title, string message, string? confirmText = null, string? cancelText = null)
        {
            ConfirmationCount++;
            LastConfirmationTitle = title;
            LastConfirmationMessage = message;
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

    /// <summary>
    /// Makes a directory unreadable for this process so the scan's UnauthorizedAccessException
    /// path is exercised for real. Returns null (and restores everything) when the platform or
    /// the current identity cannot be denied; the caller then records a TestRequirements skip.
    /// </summary>
    private sealed class DeniedReadScope : IDisposable
    {
        private readonly Action _restore;

        private DeniedReadScope(Action restore) => _restore = restore;

        public void Dispose() => _restore();

        public static DeniedReadScope? TryApply(string path)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    return TryApplyWindows(path);
                }

                return TryApplyUnix(path);
            }
            catch (Exception)
            {
                // Best effort: an environment that cannot deny read access skips the test.
                return null;
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static DeniedReadScope? TryApplyWindows(string path)
        {
            var info = new DirectoryInfo(path);
            DirectorySecurity acl = info.GetAccessControl();
            SecurityIdentifier? user = WindowsIdentity.GetCurrent().User;
            if (user == null)
            {
                return null;
            }

            var rule = new FileSystemAccessRule(
                user, FileSystemRights.ListDirectory, AccessControlType.Deny);
            acl.AddAccessRule(rule);
            info.SetAccessControl(acl);
            if (EnumerationIsDenied(path))
            {
                return new DeniedReadScope(() =>
                {
                    DirectorySecurity restore = info.GetAccessControl();
                    restore.RemoveAccessRule(rule);
                    info.SetAccessControl(restore);
                });
            }

            acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
            return null;
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        private static DeniedReadScope? TryApplyUnix(string path)
        {
            UnixFileMode previous = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.None);
            if (EnumerationIsDenied(path))
            {
                return new DeniedReadScope(() => File.SetUnixFileMode(path, previous));
            }

            File.SetUnixFileMode(path, previous);
            return null;
        }

        private static bool EnumerationIsDenied(string path)
        {
            try
            {
                _ = Directory.EnumerateFileSystemEntries(path).Any();
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    // ---- helpers ------------------------------------------------------------------------

    private static MainViewModel CreateMainViewModel(ISettingsService? settingsService = null)
    {
        var vm = new MainViewModel(settingsService: settingsService ?? new InMemorySettingsService());
        vm.UpdateLayoutMode(390, 844);
        vm.Library.UiDispatch = static action => action();
        return vm;
    }

    private static LibraryViewModel CreateLibrary(
        IDialogService? dialogService = null,
        IThumbnailService? thumbnailService = null,
        ISettingsService? settingsService = null)
    {
        var library = new LibraryViewModel(
            dialogService ?? new NoopDialogService(),
            thumbnailService ?? new NullThumbnailService(),
            settingsService ?? new InMemorySettingsService(),
            new PhotoCatalogService(customCatalogPath: null, persistToDisk: false),
            new[] { ".raf", ".dng" },
            ownerResolver: () => null,
            openInConvert: _ => { },
            openInEditor: _ => { })
        {
            UiDispatch = static action => action()
        };
        return library;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        for (int i = 0; i < 600; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(condition(), because);
    }

    private static async Task OpenCameraLibraryAsync(MainViewModel vm, int expectedCount)
    {
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(
            () => !vm.Library.IsScanning && vm.Library.FilteredPhotos.Count == expectedCount,
            $"the scoped capture folder should settle at {expectedCount} item(s)");
    }

    private static async Task OpenScopedAndWaitAsync(
        LibraryViewModel library, string folder, int expectedCount)
    {
        library.OpenScoped(folder, LibraryScope.CameraFolder);
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == expectedCount,
            $"the scoped scan of '{folder}' should settle at {expectedCount} item(s)");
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

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static bool IsBuildOutput(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(part => part is "bin" or "obj" or "TestResults");

    private static List<string> EnumerateSources(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path))
            .ToList();

    // ---- 1. routing ---------------------------------------------------------------------

    [Fact]
    public async Task CameraGalleryButton_OpensTheLibraryScopedToTheCaptureFolderWithoutCatalogPersistence()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_old.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_20240102_100000_000_new.dng", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var settings = new InMemorySettingsService();
        var vm = CreateMainViewModel(settings);
        int savesBefore = settings.SaveCount;

        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.False(vm.IsCameraActive);
        Assert.True(vm.IsLibraryOpen);
        Assert.True(vm.IsCameraLibraryOpen);
        Assert.True(vm.Library.IsScopedView);
        Assert.True(vm.Library.IsCameraFolderScope);
        Assert.False(vm.Library.IsScopeAccessDenied);
        Assert.Equal(folder.FolderPath, vm.Library.ScopedFolderPath);
        Assert.Same(LibraryScope.CameraFolder, vm.Library.ActiveScope);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryTitle"), vm.Library.ScopeTitle);
        Assert.Equal(LocalizationManager.Tr("CameraGallerySubtitle"), vm.Library.ScopeSubtitle);
        Assert.False(vm.Library.CanManageCatalogFolders);
        Assert.Empty(vm.Library.FolderRoots);
        Assert.Null(vm.Library.SelectedFolder);

        // The capture folder is not a catalog folder: nothing persisted, no tree entry.
        Assert.DoesNotContain(folder.FolderPath, settings.Settings.LibraryFolders ?? new List<string>());
        Assert.Empty(settings.Settings.LibraryFolders ?? new List<string>());
        Assert.Equal(savesBefore, settings.SaveCount);
        Assert.Empty(vm.Library.FolderRoots);

        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 2,
            "the capture folder should list both captures");
        Assert.Equal(
            new[] { "FUJI_20240102_100000_000_new.dng", "FUJI_20240101_100000_000_old.jpg" },
            vm.Library.FilteredPhotos.Select(p => p.FileName).ToArray());
    }

    // ---- 2. back stack ------------------------------------------------------------------

    [Fact]
    public async Task ScopedCameraLibrary_BackReturnsToTheCamera()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.SelectCameraModeCommand.Execute(null);
        Assert.True(vm.IsCameraActive);
        await OpenCameraLibraryAsync(vm, expectedCount: 1);

        // Opening the gallery stops the viewfinder, keeps the Library scoped.
        Assert.False(vm.IsCameraActive);
        Assert.True(vm.Library.IsScopedView);

        Assert.True(vm.HandleBackAction());

        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsLibraryOpen);
        Assert.False(vm.Library.IsScopedView);
        Assert.False(vm.IsCameraLibraryOpen);

        // The return flag is gone: the next Back closes the camera itself.
        Assert.True(vm.HandleBackAction());
        Assert.False(vm.IsCameraActive);
    }

    [Fact]
    public async Task ScopedCameraLibrary_BackClosesTheViewerBeforeTheScope()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        vm.Library.OpenViewerCommand.Execute(vm.Library.FilteredPhotos[0]);
        Assert.True(vm.Library.Viewer.IsOpen);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.Library.Viewer.IsOpen);
        Assert.True(vm.IsLibraryOpen);
        Assert.True(vm.Library.IsScopedView);
        Assert.False(vm.IsCameraActive);

        Assert.True(vm.HandleBackAction());
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsLibraryOpen);
    }

    [Fact]
    public async Task ScopedCameraLibrary_BackClosesTheInfoSheetBeforeTheViewer()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        vm.Library.OpenViewerCommand.Execute(vm.Library.FilteredPhotos[0]);
        vm.Library.Viewer.OpenInfoCommand.Execute(null);
        Assert.True(vm.Library.Viewer.IsOpen);
        Assert.True(vm.Library.Viewer.IsInfoOpen);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.Library.Viewer.IsInfoOpen);
        Assert.True(vm.Library.Viewer.IsOpen);
        Assert.True(vm.Library.IsScopedView);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.Library.Viewer.IsOpen);
        Assert.True(vm.Library.IsScopedView);
    }

    [Fact]
    public async Task ScopedCameraLibrary_BackDismissesAConfirmationBeforeTheViewerAndScope()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        vm.Library.OpenViewerCommand.Execute(vm.Library.FilteredPhotos[0]);
        vm.Library.Viewer.OpenInfoCommand.Execute(null);

        Task<bool> confirmation = vm.ShowConfirmationModalAsync("Delete capture?", "This cannot be undone.");
        Assert.True(vm.IsConfirmationModal);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.IsConfirmationModal);
        Assert.True(confirmation.IsCompleted);
        Assert.False(await confirmation);
        Assert.True(vm.Library.Viewer.IsInfoOpen);
        Assert.True(vm.Library.Viewer.IsOpen);
        Assert.True(vm.Library.IsScopedView);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.Library.Viewer.IsInfoOpen);
        Assert.True(vm.Library.Viewer.IsOpen);
    }

    [Fact]
    public async Task OpeningTheCameraFromTheScope_ClearsTheScopeAndTheReturnFlag()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        Assert.True(vm.Library.IsScopedView);

        // The camera tab/button while the scope is open must not keep a stale return flag.
        vm.SelectCameraModeCommand.Execute(null);
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsLibraryOpen);
        Assert.False(vm.Library.IsScopedView);
        Assert.False(vm.IsCameraLibraryOpen);

        // A fresh open still returns to the camera exactly once.
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        Assert.True(vm.Library.ExitScopeCommand.CanExecute(null));
        vm.Library.ExitScopeCommand.Execute(null);
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsLibraryOpen);
        Assert.False(vm.IsCameraLibraryOpen);

        vm.IsCameraActive = false;
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        Assert.True(vm.HandleBackAction());
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsLibraryOpen);
    }

    // ---- 3. empty state -----------------------------------------------------------------

    [Fact]
    public async Task ScopedCameraLibrary_EmptyFolder_ShowsTheEmptyState()
    {
        using var folder = new TempFolder();
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the empty scoped scan should finish");

        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.False(vm.Library.HasPhotos);
        Assert.False(vm.Library.IsScopeAccessDenied);
        Assert.True(vm.Library.IsScopedView);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryEmpty"), vm.Library.StatusText);
    }

    [Fact]
    public async Task ScopedCameraLibrary_MissingFolder_ShowsTheEmptyState()
    {
        string missing = Path.Combine(Path.GetTempPath(), "fujify_missing_" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(missing));
        using var resolver = new StagingResolverScope(() => missing);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the missing folder scan should finish");

        // The capture folder is created on the first capture: absent is empty, not denied.
        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.False(vm.Library.IsScopeAccessDenied);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryEmpty"), vm.Library.StatusText);
    }

    // ---- 4. permission denied -----------------------------------------------------------

    [Fact]
    public void ScopedCameraLibrary_NullResolver_ShowsThePermissionDeniedState()
    {
        using var resolver = new StagingResolverScope(() => null!);

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.Library.IsScopeAccessDenied);
        Assert.True(vm.Library.IsScopedView);
        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryAccessDenied"), vm.Library.StatusText);
    }

    [Fact]
    public void ScopedCameraLibrary_ThrowingResolver_ShowsThePermissionDeniedState()
    {
        using var resolver = new StagingResolverScope(() => throw new UnauthorizedAccessException("denied"));

        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.Library.IsScopeAccessDenied);
        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryAccessDenied"), vm.Library.StatusText);
    }

    [Fact]
    public async Task ScopedCameraLibrary_UnreadableFolder_ShowsThePermissionDeniedState()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg");
        using var denied = DeniedReadScope.TryApply(folder.FolderPath);
        if (denied == null)
        {
            TestRequirements.Platform(_output, "deny directory read", false);
            return;
        }

        using var resolver = new StagingResolverScope(() => folder.FolderPath);
        var vm = CreateMainViewModel();
        vm.OpenCameraGalleryCommand.Execute(null);
        await WaitUntilAsync(() => !vm.Library.IsScanning, "the denied scoped scan should finish");

        Assert.True(vm.Library.IsScopeAccessDenied);
        Assert.Empty(vm.Library.FilteredPhotos);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryAccessDenied"), vm.Library.StatusText);
        Assert.NotEqual(LocalizationManager.Tr("CameraGalleryEmpty"), vm.Library.StatusText);
    }

    // ---- 5. refresh after capture -------------------------------------------------------

    [Fact]
    public async Task ScopedCameraLibrary_RefreshAfterCapture_ShowsTheNewestCaptureFirst()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_old.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        using var resolver = new StagingResolverScope(() => folder.FolderPath);

        var vm = CreateMainViewModel();
        await OpenCameraLibraryAsync(vm, expectedCount: 1);
        Assert.Equal("FUJI_20240101_100000_000_old.jpg", vm.Library.FilteredPhotos[0].FileName);

        folder.Write("FUJI_20240102_100000_000_new.jpg", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        vm.Library.RefreshLibraryCommand.Execute(null);
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 2,
            "the refresh should pick up the new capture");
        Assert.Equal(
            new[] { "FUJI_20240102_100000_000_new.jpg", "FUJI_20240101_100000_000_old.jpg" },
            vm.Library.FilteredPhotos.Select(p => p.FileName).ToArray());

        // The direct reload path (used when the scope is reopened) rescans too.
        folder.Write("FUJI_20240103_100000_000_newest.mp4", new DateTime(2024, 1, 3, 10, 0, 0, DateTimeKind.Utc));
        vm.Library.ReloadScopedFolder();
        await WaitUntilAsync(
            () => vm.Library.FilteredPhotos.Count == 3,
            "the direct scope reload should pick up the newest capture");
        Assert.Equal("FUJI_20240103_100000_000_newest.mp4", vm.Library.FilteredPhotos[0].FileName);
        Assert.False(vm.Library.IsScanning);
    }

    // ---- 6. media types -----------------------------------------------------------------

    [Fact]
    public async Task ScopedCameraView_ListsCameraMediaWhileTheCatalogStaysRawOnly()
    {
        using var folder = new TempFolder();
        folder.Write("IMG_0001.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("IMG_0002.dng", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("clip.mp4", new DateTime(2024, 1, 3, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("notes.txt", new DateTime(2024, 1, 4, 10, 0, 0, DateTimeKind.Utc));

        var library = CreateLibrary();
        Assert.True(library.AddFolderPath(folder.FolderPath));
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == 1,
            "the catalog should list the DNG only");
        Assert.Equal(new[] { "IMG_0002.dng" }, library.FilteredPhotos.Select(p => p.FileName).ToArray());

        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 3);
        Assert.Equal(
            new[] { "clip.mp4", "IMG_0002.dng", "IMG_0001.jpg" },
            library.FilteredPhotos.Select(p => p.FileName).ToArray());
        Assert.DoesNotContain(library.FilteredPhotos, p => p.FileName == "notes.txt");

        // Leaving the scope restores the catalog's RAW/DNG-only filter unchanged.
        library.CloseScope();
        Assert.True(library.AddFolderPath(folder.FolderPath));
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == 1,
            "the catalog filter should be unchanged after the scope");
        Assert.Equal(new[] { "IMG_0002.dng" }, library.FilteredPhotos.Select(p => p.FileName).ToArray());
    }

    // ---- 7. share / delete --------------------------------------------------------------

    [Fact]
    public async Task ShareSelection_FollowsThePlatformShareHook()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        folder.Write("FUJI_20240102_100000_000_clip.mp4", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        var library = CreateLibrary();
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        using (new ShareHookScope(single: null, multiple: null))
        {
            library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: true, shiftPressed: false);
            Assert.True(library.HasSelection);
            Assert.False(library.CanShare);
            Assert.False(library.CanShareSelection);
            Assert.False(library.ShareSelectedCommand.CanExecute(null));
            library.ClearPhotoSelection();
        }

        var singles = new List<CameraShareFile>();
        var multiples = new List<IReadOnlyList<CameraShareFile>>();
        using (new ShareHookScope(f => singles.Add(f), files => multiples.Add(files.ToList())))
        {
            Assert.False(library.CanShareSelection);

            library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: true, shiftPressed: false);
            Assert.True(library.CanShare);
            Assert.True(library.CanShareSelection);
            Assert.True(library.ShareSelectedCommand.CanExecute(null));

            library.ShareSelectedCommand.Execute(null);
            CameraShareFile single = Assert.Single(singles);
            Assert.Equal("FUJI_20240102_100000_000_clip.mp4", single.DisplayName);
            Assert.Equal("video/mp4", single.MimeType);
            Assert.Empty(multiples);

            library.SelectPhoto(library.FilteredPhotos[1], ctrlPressed: true, shiftPressed: false);
            Assert.Equal(2, library.SelectedPhotosCount);
            library.ShareSelectedCommand.Execute(null);

            IReadOnlyList<CameraShareFile> batch = Assert.Single(multiples);
            Assert.Equal(
                new[] { "FUJI_20240102_100000_000_clip.mp4", "FUJI_20240101_100000_000_shot.jpg" },
                batch.Select(f => f.DisplayName).ToArray());
            Assert.Equal(new[] { "video/mp4", "image/jpeg" }, batch.Select(f => f.MimeType).ToArray());
            Assert.Single(singles);
        }
    }

    [Fact]
    public async Task DeleteSelection_InTheCameraScope_ConfirmsThenRemovesTheCaptures()
    {
        using var folder = new TempFolder();
        string older = folder.Write("FUJI_20240101_100000_000_first.jpg", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));
        string newer = folder.Write("FUJI_20240102_100000_000_second.jpg", new DateTime(2024, 1, 2, 10, 0, 0, DateTimeKind.Utc));
        var dialogs = new ConfirmingDialogService();
        var library = CreateLibrary(dialogService: dialogs);
        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 2);

        Assert.False(library.DeleteSelectedCommand.CanExecute(null));
        library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: true, shiftPressed: false);
        library.SelectPhoto(library.FilteredPhotos[1], ctrlPressed: true, shiftPressed: false);
        Assert.True(library.DeleteSelectedCommand.CanExecute(null));

        var trashAttempts = new List<string>();
        using (new TrashOverrideScope(path =>
               {
                   trashAttempts.Add(path);
                   return false; // Force the explicit-delete fallback for app-created captures.
               }))
        {
            await ExecuteAsync(library.DeleteSelectedCommand);
        }

        Assert.Equal(1, dialogs.ConfirmationCount);
        Assert.Equal(
            LocalizationManager.TrFormat("CameraGalleryDeleteConfirmTitleMultiple", 2),
            dialogs.LastConfirmationTitle);
        Assert.Equal(
            LocalizationManager.TrFormat("CameraGalleryDeleteConfirmMessageMultiple", 2),
            dialogs.LastConfirmationMessage);
        Assert.Equal(2, trashAttempts.Count);
        Assert.False(File.Exists(older));
        Assert.False(File.Exists(newer));
        Assert.Empty(library.FilteredPhotos);
        Assert.False(library.HasSelection);
    }

    [Fact]
    public async Task CameraSelectionActions_AreOnlyOfferedInTheCameraScope()
    {
        using var folder = new TempFolder();
        folder.Write("FUJI_20240101_100000_000_shot.dng", new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc));

        var library = CreateLibrary();
        Assert.True(library.AddFolderPath(folder.FolderPath));
        await WaitUntilAsync(
            () => !library.IsScanning && library.FilteredPhotos.Count == 1,
            "the catalog should list the DNG");
        library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: false, shiftPressed: false);
        Assert.True(library.HasSelection);
        Assert.False(library.ShowCameraSelectionActions);
        Assert.True(library.DeleteSelectedCommand.CanExecute(null));

        await OpenScopedAndWaitAsync(library, folder.FolderPath, expectedCount: 1);
        library.SelectPhoto(library.FilteredPhotos[0], ctrlPressed: false, shiftPressed: false);
        Assert.True(library.ShowCameraSelectionActions);

        library.CloseScope();
        Assert.False(library.HasSelection);
        Assert.False(library.ShowCameraSelectionActions);
        Assert.False(library.DeleteSelectedCommand.CanExecute(null));
    }

    // ---- 8. deleted surface / localization accounting -----------------------------------

    [Fact]
    public void DeletedCameraGallerySurface_IsGoneFromTheSourceTree()
    {
        string? root = FindRepoRoot();
        if (!TestRequirements.RepoRoot(_output, root))
        {
            return;
        }

        List<string> sources = EnumerateSources(Path.Combine(root!, "Fujify"));
        Assert.NotEmpty(sources);
        Assert.DoesNotContain(
            sources,
            path => Path.GetFileName(path) is "CameraGalleryView.axaml"
                or "CameraGalleryView.axaml.cs"
                or "CameraGalleryViewModel.cs");

        // CameraGalleryViewerGestureState stays: the shared viewer still uses it.
        Assert.Contains(sources, path => Path.GetFileName(path) == "CameraGalleryViewerGestureState.cs");

        var leftoverPattern = new Regex(
            @"(?<!Open)CameraGalleryViewModel|IsCameraGalleryOpen|ShowCameraGallery|CloseCameraGalleryCommand|CameraGalleryView(?!er)",
            RegexOptions.CultureInvariant);
        var leftovers = new List<string>();
        foreach (string path in sources)
        {
            string[] lines = File.ReadAllLines(path);
            for (int i = 0; i < lines.Length; i++)
            {
                if (leftoverPattern.IsMatch(lines[i]))
                {
                    leftovers.Add($"{Path.GetRelativePath(root!, path)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(
            leftovers.Count == 0,
            "The deleted camera-gallery surface is still referenced:" + Environment.NewLine
                + string.Join(Environment.NewLine, leftovers));
    }

    [Fact]
    public void MainViewAndMainViewModel_HaveNoCameraGalleryLeftovers()
    {
        string? root = FindRepoRoot();
        if (!TestRequirements.RepoRoot(_output, root))
        {
            return;
        }

        string mainView = File.ReadAllText(Path.Combine(root!, "Fujify", "Views", "MainView.axaml"));
        Assert.False(mainView.Contains("CameraGallery", StringComparison.Ordinal));

        string mainViewModel = File.ReadAllText(Path.Combine(root!, "Fujify", "ViewModels", "MainViewModel.cs"));
        // The routing entry survives; everything else named CameraGallery* must be gone.
        Assert.Equal(2, Regex.Matches(mainViewModel, "OpenCameraGalleryCommand").Count);
        Assert.Empty(Regex.Matches(mainViewModel, "(?<!Open)CameraGallery").Cast<Match>());

        string cameraView = File.ReadAllText(Path.Combine(root!, "Fujify", "Views", "PhotoCameraView.axaml"));
        Assert.Contains("Command=\"{Binding OpenGalleryCommand}\"", cameraView, StringComparison.Ordinal);
        Assert.False(cameraView.Contains("OpenCameraGalleryCommand", StringComparison.Ordinal));

        string testProject = File.ReadAllText(Path.Combine(root!, "Fujify.Tests", "Fujify.Tests.csproj"));
        Assert.False(testProject.Contains("CameraGalleryView", StringComparison.Ordinal));
    }

    [Fact]
    public void CameraGalleryLocalizationKeys_AreStillConsumed()
    {
        string? root = FindRepoRoot();
        if (!TestRequirements.RepoRoot(_output, root))
        {
            return;
        }

        // The English dictionary holds 27 CameraGallery* keys (the Stage 2 brief said 26).
        var keyPattern = new Regex("\\[\"(CameraGallery[A-Za-z]+)\"\\]", RegexOptions.CultureInvariant);
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string file in Directory.GetFiles(
                     Path.Combine(root!, "Fujify", "Localization"), "LocalizationManager*.cs"))
        {
            foreach (Match match in keyPattern.Matches(File.ReadAllText(file)))
            {
                string key = match.Groups[1].Value;
                occurrences[key] = occurrences.GetValueOrDefault(key) + 1;
            }
        }

        List<string> keys = occurrences.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(27, keys.Count);
        foreach (KeyValuePair<string, int> pair in occurrences)
        {
            Assert.True(
                pair.Value == 12,
                $"{pair.Key} must be present once in each of the 12 language dictionaries, found {pair.Value}.");
        }

        string localizationSeparator = Path.DirectorySeparatorChar + "Localization" + Path.DirectorySeparatorChar;
        string productionText = string.Join(
            "\n",
            EnumerateSources(Path.Combine(root!, "Fujify"))
                .Where(path => !path.Contains(localizationSeparator, StringComparison.Ordinal))
                .Select(File.ReadAllText));
        List<string> unconsumed = keys
            .Where(key => !Regex.IsMatch(
                productionText, $"(?<![A-Za-z]){Regex.Escape(key)}(?![A-Za-z])"))
            .ToList();
        Assert.True(
            unconsumed.Count == 0,
            "CameraGallery* keys are no longer consumed; retire or reuse them explicitly: "
                + string.Join(", ", unconsumed));

        // The shared viewer reuses the viewer-chrome keys after the old gallery was deleted.
        string photoViewer = File.ReadAllText(Path.Combine(root!, "Fujify", "Views", "PhotoViewerView.axaml"));
        foreach (string key in new[]
                 {
                     "CameraGalleryBackToGrid", "CameraGalleryClose", "CameraGalleryInfo",
                     "CameraGalleryInfoDimensions", "CameraGalleryInfoKind", "CameraGalleryInfoPath",
                     "CameraGalleryInfoTitle", "CameraGalleryNext", "CameraGalleryNoPreview",
                     "CameraGalleryOpenInEditor", "CameraGalleryPrevious"
                 })
        {
            Assert.Contains(key, photoViewer, StringComparison.Ordinal);
        }

        // The scoped Library consumes the folder-state and scope-chrome keys.
        string scope = File.ReadAllText(
            Path.Combine(root!, "Fujify", "ViewModels", "LibraryViewModel.Scope.cs"));
        foreach (string key in new[]
                 {
                     "CameraGalleryAccessDenied", "CameraGalleryEmpty", "CameraGalleryRefresh",
                     "CameraGallerySubtitle", "CameraGalleryTitle"
                 })
        {
            Assert.Contains(key, scope, StringComparison.Ordinal);
        }
    }
}
