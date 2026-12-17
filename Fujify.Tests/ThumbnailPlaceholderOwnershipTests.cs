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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class ThumbnailPlaceholderOwnershipTests
{
    private static Bitmap GetSharedPlaceholder()
    {
        AvaloniaTestHost.EnsureInitialized();
        Bitmap? placeholder = ThumbnailService.CachedPlaceholder ?? new ThumbnailService().GetPlaceholderImage();
        Assert.NotNull(placeholder);
        Assert.Same(placeholder, ThumbnailService.CachedPlaceholder);
        return placeholder!;
    }

    private static WriteableBitmap CreateOwnedBitmap()
    {
        AvaloniaTestHost.EnsureInitialized();
        return new WriteableBitmap(
            new PixelSize(2, 2),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
    }

    private static void AssertUsable(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        Assert.True(stream.Length > 0);
    }

    private static CameraGalleryItemViewModel CreateItem(string fileName)
    {
        string path = Path.Combine(Path.GetTempPath(), fileName);
        return new CameraGalleryItemViewModel(new CameraCaptureEntry(
            path,
            CameraCaptureKind.Dng,
            new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            4096,
            Path.GetFileNameWithoutExtension(fileName)));
    }

    [Fact]
    public void DisposeThumbnailIfOwned_LeavesTheSharedPlaceholderAlive()
    {
        Bitmap placeholder = GetSharedPlaceholder();

        Assert.False(ThumbnailService.DisposeThumbnailIfOwned(placeholder));
        Assert.Same(placeholder, ThumbnailService.CachedPlaceholder);
        AssertUsable(placeholder);
    }

    [Fact]
    public void DisposeThumbnailIfOwned_DisposesOwnedBitmaps_AndIgnoresNull()
    {
        WriteableBitmap owned = CreateOwnedBitmap();

        Assert.False(ThumbnailService.DisposeThumbnailIfOwned(null));
        Assert.True(ThumbnailService.DisposeThumbnailIfOwned(owned));
        Assert.Throws<ObjectDisposedException>(() => AssertUsable(owned));
    }

    [Fact]
    public void GalleryItemDispose_UsesTheOwnershipRule()
    {
        Bitmap placeholder = GetSharedPlaceholder();
        CameraGalleryItemViewModel item = CreateItem("FUJI_20240101_120000_000_placeholder.dng");
        item.Thumbnail = placeholder;

        item.Dispose();

        Assert.False(item.HasThumbnail);
        Assert.Same(placeholder, ThumbnailService.CachedPlaceholder);
        AssertUsable(placeholder);
    }

    [Fact]
    public async Task CancelledThumbnailLoad_DoesNotDisposeTheSharedPlaceholder()
    {
        Bitmap placeholder = GetSharedPlaceholder();
        using var cts = new CancellationTokenSource();
        var thumbnailService = new CancellingThumbnailService(placeholder, cts);
        var gallery = new CameraGalleryViewModel(thumbnailService: thumbnailService);
        var items = new List<CameraGalleryItemViewModel>
        {
            CreateItem("FUJI_20240101_120001_000_cancelled.dng")
        };

        MethodInfo? load = typeof(CameraGalleryViewModel).GetMethod(
            "LoadThumbnailsAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(load);
        await Assert.IsAssignableFrom<Task>(load!.Invoke(gallery, new object[] { items, cts.Token }));

        Assert.True(thumbnailService.GenerateCalls > 0);
        Assert.True(cts.IsCancellationRequested);
        Assert.Same(placeholder, ThumbnailService.CachedPlaceholder);
        AssertUsable(placeholder);
    }

    private sealed class CancellingThumbnailService : IThumbnailService
    {
        private readonly Bitmap _placeholder;
        private readonly CancellationTokenSource _cts;

        public CancellingThumbnailService(Bitmap placeholder, CancellationTokenSource cts)
        {
            _placeholder = placeholder;
            _cts = cts;
        }

        public int GenerateCalls { get; private set; }

        public Bitmap? GenerateThumbnail(string filePath, int? orientation = null)
        {
            GenerateCalls++;
            _cts.Cancel();
            return _placeholder;
        }

        public Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;

        public Bitmap? GetPlaceholderImage() => _placeholder;
    }
}
