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
using System.IO;
using Avalonia.Media.Imaging;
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

    private static CameraGalleryItemViewModel CreateItem(int index, CameraCaptureKind kind = CameraCaptureKind.Dng)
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
            4096,
            $"FUJI_20240101_1200{index:00}_000_preview"));
    }

    private static CameraGalleryViewModel CreateGallery(int itemCount, Action? closeRequested = null)
    {
        var gallery = new CameraGalleryViewModel(thumbnailService: new NullThumbnailService(), closeRequested: closeRequested);
        for (int i = 0; i < itemCount; i++)
        {
            gallery.Items.Add(CreateItem(i));
        }

        return gallery;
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
        gallery.ViewerZoom.ApplyZoom(2.5, 1000, 1000, 1000, 1000, 500, 500);
        Assert.Equal(2.5, gallery.ViewerZoom.Zoom, 3);

        gallery.NextCommand.Execute(null);
        Assert.Equal(1, gallery.SelectedIndex);
        Assert.Equal(CameraGalleryZoomState.MinZoom, gallery.ViewerZoom.Zoom, 3);
        Assert.Equal(0, gallery.ViewerZoom.PanX, 3);
        Assert.Equal(0, gallery.ViewerZoom.PanY, 3);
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
    public void Zoom_ClampsToSupportedRangeAndPanToZoomedImageBounds()
    {
        var zoom = new CameraGalleryZoomState();

        zoom.ApplyZoom(0.2, 1000, 1000, 1000, 1000, 500, 500);
        Assert.Equal(CameraGalleryZoomState.MinZoom, zoom.Zoom, 3);

        zoom.ApplyZoom(9.0, 1000, 1000, 1000, 1000, 500, 500);
        Assert.Equal(CameraGalleryZoomState.MaxZoom, zoom.Zoom, 3);

        // Full-bleed square at 2.5x: max pan is (2500 - 1000) / 2 = 750 per axis.
        zoom.Reset();
        zoom.ApplyZoom(2.5, 1000, 1000, 1000, 1000, 500, 500);
        zoom.PanBy(10000, -10000, 1000, 1000, 1000, 1000);
        Assert.Equal(750, zoom.PanX, 3);
        Assert.Equal(-750, zoom.PanY, 3);

        // Letterboxed content (500x500 inside 1000x1000) reaches exactly the viewport at 2x.
        zoom.Reset();
        zoom.ApplyZoom(2.0, 1000, 1000, 500, 500, 500, 500);
        zoom.PanBy(500, 500, 1000, 1000, 500, 500);
        Assert.Equal(0, zoom.PanX, 3);
        Assert.Equal(0, zoom.PanY, 3);
    }

    [Fact]
    public void DoubleTap_TogglesZoomAndCentresOnTapPoint()
    {
        var zoom = new CameraGalleryZoomState();

        zoom.ToggleDoubleTap(1000, 1000, 1000, 1000, 500, 500);
        Assert.Equal(CameraGalleryZoomState.DoubleTapZoom, zoom.Zoom, 3);
        Assert.Equal(0, zoom.PanX, 3);
        Assert.Equal(0, zoom.PanY, 3);

        zoom.Reset();
        zoom.ToggleDoubleTap(1000, 1000, 1000, 1000, 750, 500);
        Assert.Equal(CameraGalleryZoomState.DoubleTapZoom, zoom.Zoom, 3);
        // Focus offset 250 at 1x becomes 250 * 2.5 = 625 of pan toward the tap, clamped at 750.
        Assert.Equal(-375, zoom.PanX, 3);

        zoom.ToggleDoubleTap(1000, 1000, 1000, 1000, 750, 500);
        Assert.Equal(CameraGalleryZoomState.MinZoom, zoom.Zoom, 3);
        Assert.Equal(0, zoom.PanX, 3);
        Assert.Equal(0, zoom.PanY, 3);
    }

    [Fact]
    public void GalleryCloseAndBackReturnToTheCamera()
    {
        var vm = new MainViewModel();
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
}