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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraGalleryViewerTests : IClassFixture<GcAfterClassFixture>
{
    private sealed class NullThumbnailService : IThumbnailService
    {
        public Bitmap? GenerateThumbnail(string filePath, int? orientation = null) => null;

        public Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

        public Bitmap? GetPlaceholderImage() => null;
    }

    private static CameraGalleryItemViewModel CreateItem(
        int index,
        CameraCaptureKind kind = CameraCaptureKind.Dng,
        int? pixelWidth = null,
        int? pixelHeight = null,
        long sizeBytes = 4096)
    {
        string extension = kind switch
        {
            CameraCaptureKind.Dng => "dng",
            CameraCaptureKind.Video => "mp4",
            _ => "jpg"
        };
        string path = Path.Combine(Path.GetTempPath(), $"FUJI_20240101_1200{index:00}_000_preview.{extension}");

        return new CameraGalleryItemViewModel(new CameraCaptureEntry(
            path,
            kind,
            new DateTime(2024, 1, 1, 12, index, 0, DateTimeKind.Utc),
            sizeBytes,
            $"FUJI_20240101_1200{index:00}_000_preview",
            pixelWidth,
            pixelHeight));
    }

    private static CameraGalleryViewModel CreateGallery(
        int itemCount,
        Action? closeRequested = null,
        Func<string, string, Task<bool>>? confirmDeleteAsync = null,
        Func<string, string, Task>? showMessageAsync = null,
        Func<string, bool>? deleteFile = null)
    {
        var gallery = new CameraGalleryViewModel(
            thumbnailService: new NullThumbnailService(),
            closeRequested: closeRequested,
            confirmDeleteAsync: confirmDeleteAsync,
            showMessageAsync: showMessageAsync,
            deleteFile: deleteFile);
        for (int i = 0; i < itemCount; i++)
        {
            gallery.Items.Add(CreateItem(i));
        }

        return gallery;
    }

    private static async Task ExecuteAsync(ICommand command, object? parameter = null)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(parameter);
            return;
        }

        command.Execute(parameter);
    }

    [Fact]
    public void ViewerPaging_ClampsAtBothEndsAndTracksPosition()
    {
        var gallery = CreateGallery(3);

        gallery.SelectCommand.Execute(gallery.Items[0]);
        Assert.True(gallery.IsDetailOpen);
        Assert.Equal(0, gallery.SelectedIndex);
        Assert.Equal("1 / 3", gallery.PositionLabel);
        Assert.False(gallery.CanGoPrevious);
        Assert.True(gallery.CanGoNext);

        // Clamp at the first item: previous does not wrap.
        gallery.PreviousCommand.Execute(null);
        Assert.Equal(0, gallery.SelectedIndex);

        gallery.NextCommand.Execute(null);
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.Equal("2 / 3", gallery.PositionLabel);
        Assert.True(gallery.CanGoPrevious);
        Assert.True(gallery.CanGoNext);

        gallery.NextCommand.Execute(null);
        Assert.Equal(2, gallery.SelectedIndex);
        Assert.Equal("3 / 3", gallery.PositionLabel);
        Assert.True(gallery.CanGoPrevious);
        Assert.False(gallery.CanGoNext);

        // Clamp at the last item: next does not wrap.
        gallery.NextCommand.Execute(null);
        Assert.Equal(2, gallery.SelectedIndex);
    }

    [Fact]
    public void ViewerPaging_ResetsZoomOnPageChange()
    {
        var gallery = CreateGallery(2);

        gallery.SelectCommand.Execute(gallery.Items[0]);
        gallery.ViewerZoom.SetMetrics(1000, 1000, 1000, 1000);
        gallery.ViewerZoom.ApplyZoom(2.5, 500, 500);
        Assert.Equal(2.5, gallery.ViewerZoom.Zoom, 3);

        gallery.NextCommand.Execute(null);
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.Equal(gallery.ViewerZoom.FitZoom, gallery.ViewerZoom.Zoom, 3);
        Assert.Equal(0, gallery.ViewerZoom.PanX, 3);
        Assert.Equal(0, gallery.ViewerZoom.PanY, 3);
    }

    [Fact]
    public void HandleViewerKey_PagesOnlyWhileViewerIsOpen()
    {
        var gallery = CreateGallery(3);

        Assert.False(gallery.HandleViewerKey(Key.Right), "The grid must not consume paging keys.");
        Assert.Equal(-1, gallery.SelectedIndex);

        gallery.SelectCommand.Execute(gallery.Items[0]);

        Assert.True(gallery.HandleViewerKey(Key.Right));
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.True(gallery.HandleViewerKey(Key.PageDown));
        Assert.Equal(2, gallery.SelectedIndex);
        Assert.True(gallery.HandleViewerKey(Key.Left));
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.True(gallery.HandleViewerKey(Key.PageUp));
        Assert.Equal(0, gallery.SelectedIndex);

        Assert.False(gallery.HandleViewerKey(Key.Escape));
    }

    [Theory]
    [InlineData("MainView.axaml")]
    [InlineData("PhotoEditorView.axaml")]
    [InlineData("CameraGalleryView.axaml")]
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

    [Fact]
    public void CloseDetail_ClosesViewerButKeepsGridSelectionCleared()
    {
        var gallery = CreateGallery(2);

        gallery.SelectCommand.Execute(gallery.Items[1]);
        Assert.True(gallery.IsDetailOpen);

        gallery.CloseDetailCommand.Execute(null);
        Assert.False(gallery.IsDetailOpen);
        Assert.Null(gallery.SelectedItem);
        Assert.Equal(-1, gallery.SelectedIndex);
        Assert.Equal(string.Empty, gallery.PositionLabel);
    }

    [Fact]
    public void CloseCommand_InvokesTheReturnToCameraCallback()
    {
        int closeCount = 0;
        var gallery = CreateGallery(1, () => closeCount++);

        gallery.SelectCommand.Execute(gallery.Items[0]);
        gallery.CloseCommand.Execute(null);

        Assert.Equal(1, closeCount);
        Assert.False(gallery.IsDetailOpen);
    }

    [Fact]
    public void Zoom_ClampsToFitAndTheSharedUserZoomCap_AndPansWithinTheZoomedImage()
    {
        var zoom = new PhotoViewerZoomState();
        zoom.SetMetrics(1000, 1000, 1000, 1000);
        Assert.Equal(1.0, zoom.FitZoom, 3);

        // Fit is the floor: zooming out below it is ignored.
        Assert.False(zoom.ApplyZoom(0.2, 500, 500));
        Assert.Equal(1.0, zoom.Zoom, 3);

        // The shared viewport math caps user zoom at 6x (100% = one image pixel per DIP).
        zoom.ApplyZoom(9.0, 500, 500);
        Assert.Equal(6.0, zoom.Zoom, 3);

        // Full-bleed square at 2.5x: max pan is (2500 - 1000) / 2 = 750 per axis.
        zoom.Reset();
        zoom.ApplyZoom(2.5, 500, 500);
        zoom.PanBy(10000, -10000);
        Assert.Equal(750, zoom.PanX, 3);
        Assert.Equal(-750, zoom.PanY, 3);

        // Letterboxed content (500x500 inside 1000x1000 fits at 2x): 4x zoom is 2x the fit,
        // 2000 px of content in a 1000 px viewport, so the pan clamps at 500.
        zoom.Reset();
        zoom.SetMetrics(1000, 1000, 500, 500);
        Assert.Equal(2.0, zoom.FitZoom, 3);
        zoom.ApplyZoom(4.0, 500, 500);
        zoom.PanBy(500, 500);
        Assert.Equal(500, zoom.PanX, 3);
        Assert.Equal(500, zoom.PanY, 3);
    }

    [Fact]
    public void DoubleTap_TogglesBetweenFitAndOneHundredPercent_AndCentresOnTapPoint()
    {
        var zoom = new PhotoViewerZoomState();
        // A 4000x1000 image in a 1000x1000 viewport fits at 0.25x (1000x250 DIPs).
        zoom.SetMetrics(1000, 1000, 4000, 1000);
        Assert.Equal(0.25, zoom.FitZoom, 3);

        Assert.True(zoom.ToggleDoubleTap(750, 500));
        Assert.Equal(1.0, zoom.Zoom, 3);
        // The focal math keeps the tap point stable; the centred-space pan is the stage pan
        // shifted back by half the overflow, clamped to the zoomed image.
        Assert.Equal(-750, zoom.PanX, 3);

        Assert.True(zoom.ToggleDoubleTap(750, 500));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);
        Assert.Equal(0, zoom.PanX, 3);
        Assert.Equal(0, zoom.PanY, 3);
    }

    [Fact]
    public void GalleryCloseAndBackReturnToTheCamera()
    {
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        vm.UpdateLayoutMode(390, 844);
        vm.SelectBatchModeCommand.Execute(null); // baseline: convert screen, no camera/editor

        // Closing the gallery returns to the live camera, never the editor.
        vm.OpenCameraGalleryCommand.Execute(null);
        Assert.True(vm.IsCameraGalleryOpen);
        Assert.False(vm.IsCameraActive);

        vm.CameraGallery.CloseCommand.Execute(null);
        Assert.False(vm.IsCameraGalleryOpen);
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsPhotoEditorActive);

        // Back from the viewer returns to the grid; a second back returns to the camera.
        vm.OpenCameraGalleryCommand.Execute(null);
        vm.CameraGallery.Items.Add(CreateItem(0));
        vm.CameraGallery.SelectCommand.Execute(vm.CameraGallery.Items[0]);
        Assert.True(vm.CameraGallery.IsDetailOpen);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.CameraGallery.IsDetailOpen);
        Assert.True(vm.IsCameraGalleryOpen);
        Assert.False(vm.IsCameraActive);

        Assert.True(vm.HandleBackAction());
        Assert.False(vm.IsCameraGalleryOpen);
        Assert.True(vm.IsCameraActive);
        Assert.False(vm.IsPhotoEditorActive);
    }

    [Fact]
    public void GalleryPresentation_IsVisibleOnTabletLayout()
    {
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        vm.UpdateLayoutMode(1024, 768);
        Assert.False(vm.IsPhoneLayout);

        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.IsCameraGalleryOpen);
        Assert.True(vm.ShowCameraGallery,
            "Tablets reuse the full-screen gallery presentation instead of hiding it behind a phone-only check.");
    }

    [Fact]
    public void GalleryPresentation_IsVisibleOnPhoneLayout()
    {
        var vm = new MainViewModel(settingsService: new InMemorySettingsService());
        vm.UpdateLayoutMode(390, 844);
        Assert.True(vm.IsPhoneLayout);

        vm.OpenCameraGalleryCommand.Execute(null);

        Assert.True(vm.ShowCameraGallery);
    }

    [Fact]
    public void ViewerPaging_EmitsSlideDirectionOnlyForPageChanges()
    {
        var gallery = CreateGallery(3);

        Assert.Equal(PhotoViewerTransitionDirection.None, gallery.ViewerTransitionDirection);
        Assert.Equal(0, gallery.ViewerTransitionVersion);

        // First open is not a page change: no slide signal.
        gallery.SelectCommand.Execute(gallery.Items[0]);
        Assert.True(gallery.IsDetailOpen);
        Assert.Equal(PhotoViewerTransitionDirection.None, gallery.ViewerTransitionDirection);
        Assert.Equal(0, gallery.ViewerTransitionVersion);

        gallery.NextCommand.Execute(null);
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.Equal(PhotoViewerTransitionDirection.Next, gallery.ViewerTransitionDirection);
        Assert.Equal(1, gallery.ViewerTransitionVersion);

        gallery.PreviousCommand.Execute(null);
        Assert.Equal(0, gallery.SelectedIndex);
        Assert.Equal(PhotoViewerTransitionDirection.Previous, gallery.ViewerTransitionDirection);
        Assert.Equal(2, gallery.ViewerTransitionVersion);

        // At the edges the command is gated, so neither selection nor the slide signal moves.
        gallery.PreviousCommand.Execute(null);
        Assert.Equal(PhotoViewerTransitionDirection.Previous, gallery.ViewerTransitionDirection);
        Assert.Equal(2, gallery.ViewerTransitionVersion);

        gallery.CloseDetailCommand.Execute(null);
        gallery.SelectCommand.Execute(gallery.Items[1]);
        Assert.True(gallery.IsDetailOpen);
        Assert.Equal(PhotoViewerTransitionDirection.None, gallery.ViewerTransitionDirection);
        Assert.Equal(2, gallery.ViewerTransitionVersion);
    }

    [Fact]
    public void SelectionMode_EnterToggleSelectAllClearAndExit()
    {
        var gallery = CreateGallery(3);
        var items = gallery.Items;

        gallery.EnterSelectionModeCommand.Execute(items[1]);
        Assert.True(gallery.IsSelectionMode);
        Assert.Equal(1, gallery.SelectionCount);
        var first = Assert.Single(gallery.SelectedItems);
        Assert.Same(items[1], first);
        Assert.True(items[1].IsSelected);
        Assert.Contains("1", gallery.SelectionCountLabel);
        Assert.False(gallery.IsDetailOpen);

        // In selection mode a tap toggles the tile instead of opening the viewer.
        gallery.SelectCommand.Execute(items[0]);
        Assert.False(gallery.IsDetailOpen);
        Assert.Null(gallery.SelectedItem);
        Assert.Equal(2, gallery.SelectionCount);
        Assert.True(items[0].IsSelected);

        gallery.SelectCommand.Execute(items[0]);
        Assert.Equal(1, gallery.SelectionCount);
        Assert.False(items[0].IsSelected);
        Assert.True(gallery.IsSelectionMode);

        gallery.SelectAllCommand.Execute(null);
        Assert.Equal(3, gallery.SelectionCount);
        Assert.All(gallery.Items, item => Assert.True(item.IsSelected));
        Assert.False(gallery.CanSelectAll);

        gallery.ExitSelectionModeCommand.Execute(null);
        Assert.False(gallery.IsSelectionMode);
        Assert.Empty(gallery.SelectedItems);
        Assert.All(gallery.Items, item => Assert.False(item.IsSelected));

        // Toggling the last selected tile off also leaves selection mode.
        gallery.EnterSelectionModeCommand.Execute(items[2]);
        Assert.Equal(1, gallery.SelectionCount);
        gallery.ToggleSelectionCommand.Execute(items[2]);
        Assert.False(gallery.IsSelectionMode);
        Assert.Empty(gallery.SelectedItems);
        Assert.False(items[2].IsSelected);

        // Clear and Exit both reset the selection state.
        gallery.EnterSelectionModeCommand.Execute(items[0]);
        gallery.SelectAllCommand.Execute(null);
        gallery.ClearSelectionCommand.Execute(null);
        Assert.False(gallery.IsSelectionMode);
        Assert.Empty(gallery.SelectedItems);
        Assert.All(gallery.Items, item => Assert.False(item.IsSelected));

        // A normal tap outside selection mode still opens the viewer.
        gallery.SelectCommand.Execute(items[1]);
        Assert.True(gallery.IsDetailOpen);
        Assert.Same(items[1], gallery.SelectedItem);
    }

    [Fact]
    public async Task DeleteSelected_RemovesCurrentItemAndMovesViewerToNeighbourOrClosesAtEmpty()
    {
        int confirmCount = 0;
        var deletedPaths = new List<string>();
        var gallery = CreateGallery(
            3,
            confirmDeleteAsync: (_, _) =>
            {
                confirmCount++;
                return Task.FromResult(true);
            },
            deleteFile: path =>
            {
                deletedPaths.Add(path);
                return true;
            });

        var firstDeleted = gallery.Items[1];
        gallery.SelectCommand.Execute(firstDeleted);
        var expectedNext = gallery.Items[2];

        await ExecuteAsync(gallery.DeleteSelectedCommand);

        Assert.Equal(1, confirmCount);
        Assert.Equal(new[] { firstDeleted.FilePath }, deletedPaths);
        Assert.Equal(2, gallery.Items.Count);
        Assert.DoesNotContain(firstDeleted, gallery.Items);
        Assert.True(gallery.IsDetailOpen);
        Assert.Same(expectedNext, gallery.SelectedItem);
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.Equal("2 / 2", gallery.PositionLabel);
        Assert.True(gallery.CanGoPrevious);
        Assert.False(gallery.CanGoNext);

        // Deleting the current tail item falls back to the previous item.
        await ExecuteAsync(gallery.DeleteSelectedCommand);

        Assert.Single(gallery.Items);
        Assert.True(gallery.IsDetailOpen);
        Assert.Same(gallery.Items[0], gallery.SelectedItem);
        Assert.Equal(0, gallery.SelectedIndex);
        Assert.Equal("1 / 1", gallery.PositionLabel);

        // Deleting the last capture closes the viewer and leaves an empty grid.
        await ExecuteAsync(gallery.DeleteSelectedCommand);

        Assert.Empty(gallery.Items);
        Assert.False(gallery.IsDetailOpen);
        Assert.Null(gallery.SelectedItem);
        Assert.Equal(-1, gallery.SelectedIndex);
        Assert.True(gallery.IsEmpty);
        Assert.False(gallery.HasItems);
        Assert.Equal(string.Empty, gallery.PositionLabel);
        Assert.Equal(3, confirmCount);
    }

    [Fact]
    public async Task DeleteSelected_CancelledOrFailed_KeepsItemAndReportsFailure()
    {
        bool confirmed = false;
        int deleteCalls = 0;
        var messages = new List<(string Title, string Message)>();
        var gallery = CreateGallery(
            1,
            confirmDeleteAsync: (_, _) => Task.FromResult(confirmed),
            showMessageAsync: (title, message) =>
            {
                messages.Add((title, message));
                return Task.CompletedTask;
            },
            deleteFile: _ =>
            {
                deleteCalls++;
                return false;
            });

        var item = gallery.Items[0];
        gallery.SelectCommand.Execute(item);

        await ExecuteAsync(gallery.DeleteSelectedCommand);
        Assert.Empty(messages);
        Assert.Equal(0, deleteCalls);
        Assert.Single(gallery.Items);
        Assert.True(gallery.IsDetailOpen);
        Assert.Same(item, gallery.SelectedItem);

        confirmed = true;
        await ExecuteAsync(gallery.DeleteSelectedCommand);

        Assert.Equal(1, deleteCalls);
        Assert.Single(gallery.Items);
        Assert.True(gallery.IsDetailOpen);
        Assert.Same(item, gallery.SelectedItem);
        var failure = Assert.Single(messages);
        Assert.False(string.IsNullOrWhiteSpace(failure.Title));
        Assert.Contains(item.FileName, failure.Message);
    }

    [Fact]
    public async Task SelectionDelete_ConfirmsOnceDeletesEachReportsFailuresAndClearsSelection()
    {
        int confirmCount = 0;
        int deleteCalls = 0;
        var messages = new List<string>();
        string failingPath = string.Empty;
        var gallery = CreateGallery(
            3,
            confirmDeleteAsync: (_, _) =>
            {
                confirmCount++;
                return Task.FromResult(true);
            },
            showMessageAsync: (_, message) =>
            {
                messages.Add(message);
                return Task.CompletedTask;
            },
            deleteFile: path =>
            {
                deleteCalls++;
                return path != failingPath;
            });

        failingPath = gallery.Items[1].FilePath;
        var remaining = gallery.Items[1];
        gallery.EnterSelectionModeCommand.Execute(gallery.Items[0]);
        gallery.SelectAllCommand.Execute(null);

        await ExecuteAsync(gallery.SelectionDeleteCommand);

        Assert.Equal(1, confirmCount);
        Assert.Equal(3, deleteCalls);
        Assert.Single(gallery.Items);
        Assert.Same(remaining, gallery.Items[0]);
        Assert.False(gallery.IsSelectionMode);
        Assert.Empty(gallery.SelectedItems);
        Assert.False(remaining.IsSelected);
        Assert.False(gallery.IsEmpty);
        var failure = Assert.Single(messages);
        Assert.Contains(remaining.FileName, failure);
    }

    [Fact]
    public void SelectionShare_BuildsGalleryOrderedFileListAndRequiresMultiFileHook()
    {
        var previousSingle = MobileCameraServiceRegistry.PlatformShareFileCallback;
        var previousFiles = MobileCameraServiceRegistry.PlatformShareFilesCallback;
        try
        {
            MobileCameraServiceRegistry.PlatformShareFileCallback = null;
            MobileCameraServiceRegistry.PlatformShareFilesCallback = null;

            var gallery = CreateGallery(3);
            gallery.EnterSelectionModeCommand.Execute(gallery.Items[2]);
            gallery.SelectCommand.Execute(gallery.Items[0]);
            Assert.Equal(2, gallery.SelectionCount);

            Assert.False(gallery.CanShare);
            Assert.False(gallery.CanShareSelection);
            Assert.False(gallery.SelectionShareCommand.CanExecute(null));
            gallery.SelectionShareCommand.Execute(null); // no hook: safely ignored

            IReadOnlyList<CameraShareFile>? shared = null;
            MobileCameraServiceRegistry.PlatformShareFilesCallback = files => shared = files;
            Assert.True(gallery.CanShare);
            Assert.True(gallery.CanShareSelection);
            Assert.True(gallery.SelectionShareCommand.CanExecute(null));

            gallery.SelectionShareCommand.Execute(null);

            Assert.NotNull(shared);
            // Selection order was 2 then 0, but the shared list follows gallery order.
            Assert.Equal(
                new[] { gallery.Items[0].FilePath, gallery.Items[2].FilePath },
                shared!.Select(file => file.FilePath).ToArray());
            Assert.Equal(
                new[] { gallery.Items[0].FileName, gallery.Items[2].FileName },
                shared.Select(file => file.DisplayName).ToArray());
            Assert.Equal(
                new[] { gallery.Items[0].MimeType, gallery.Items[2].MimeType },
                shared.Select(file => file.MimeType).ToArray());

            // The shared viewer shares its current item; it falls back to the multi-file hook
            // when no single-file hook is registered.
            gallery.ExitSelectionModeCommand.Execute(null);
            gallery.SelectCommand.Execute(gallery.Items[1]);
            shared = null;
            gallery.ShareCommand.Execute(null);
            Assert.NotNull(shared);
            var singleFallback = Assert.Single(shared!);
            Assert.Equal(gallery.Items[1].FilePath, singleFallback.FilePath);

            // With both hooks registered the single-file hook wins for the viewer action.
            CameraShareFile? single = null;
            MobileCameraServiceRegistry.PlatformShareFileCallback = file => single = file;
            shared = null;
            gallery.ShareCommand.Execute(null);
            Assert.NotNull(single);
            Assert.Equal(gallery.Items[1].FilePath, single!.FilePath);
            Assert.Null(shared);
        }
        finally
        {
            MobileCameraServiceRegistry.PlatformShareFileCallback = previousSingle;
            MobileCameraServiceRegistry.PlatformShareFilesCallback = previousFiles;
        }
    }

    [Fact]
    public void InfoSheet_TogglesForSelectedItemAndExposesCaptureFields()
    {
        var path = Path.Combine(Path.GetTempPath(), "FUJI_20240101_123456_000_info.dng");
        var entry = new CameraCaptureEntry(
            path,
            CameraCaptureKind.Dng,
            new DateTime(2024, 1, 1, 12, 34, 56, DateTimeKind.Utc),
            5 * 1024 * 1024,
            "FUJI_20240101_123456_000_info",
            6000,
            4000);
        var item = new CameraGalleryItemViewModel(entry);
        var other = CreateItem(3, CameraCaptureKind.Jpeg);
        var gallery = new CameraGalleryViewModel(thumbnailService: new NullThumbnailService());
        gallery.Items.Add(item);
        gallery.Items.Add(other);
        gallery.SelectCommand.Execute(item);

        Assert.False(gallery.IsInfoOpen);
        gallery.OpenInfoCommand.Execute(null);
        Assert.True(gallery.IsInfoOpen);
        Assert.Equal("FUJI_20240101_123456_000_info.dng", item.FileName);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryKindDng"), item.KindLabel);
        Assert.Equal("5.0 MB", item.SizeLabel);
        Assert.Equal(
            entry.TimestampUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            item.TimestampLabel);
        Assert.Equal("6000 × 4000", item.PixelDimensionsLabel);
        Assert.True(item.HasPixelDimensions);
        Assert.Equal(path, item.FullPath);

        gallery.CloseInfoCommand.Execute(null);
        Assert.False(gallery.IsInfoOpen);

        // Moving to another capture dismisses the sheet for the previous one.
        gallery.OpenInfoCommand.Execute(null);
        Assert.True(gallery.IsInfoOpen);
        gallery.NextCommand.Execute(null);
        Assert.Same(other, gallery.SelectedItem);
        Assert.False(gallery.IsInfoOpen);

        gallery.PreviousCommand.Execute(null);
        gallery.OpenInfoCommand.Execute(null);
        Assert.True(gallery.IsInfoOpen);
        gallery.CloseDetailCommand.Execute(null);
        Assert.False(gallery.IsInfoOpen);

        Assert.False(other.HasPixelDimensions);
        Assert.Equal(string.Empty, other.PixelDimensionsLabel);
        Assert.Equal(LocalizationManager.Tr("CameraGalleryKindJpeg"), other.KindLabel);
    }
}
