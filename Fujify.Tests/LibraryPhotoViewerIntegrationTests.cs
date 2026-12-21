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
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests;

/// <summary>
/// Independent Stage 1 coverage of the shared photo viewer hosted by the Library: navigation
/// bounds, Library ordering, zoom through the shared viewport session, the LRU thumbnail
/// cache, lazy grid thumbnails, delete (confirmation only, no undo), multi-selection and the
/// documented absence of rating/flag/label metadata.
/// </summary>
[Trait("Category", "Fast")]
public sealed class LibraryPhotoViewerIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public LibraryPhotoViewerIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // ---- fakes ---------------------------------------------------------------------------

    private sealed class FakeViewerItem : IPhotoViewerItem
    {
        public FakeViewerItem(string path)
        {
            FilePath = path;
        }

        public string FilePath { get; }
        public string FileName => Path.GetFileName(FilePath);
        public string DisplayName => FileName;
        public string KindLabel => "RAW";
        public string SizeLabel => "1 KB";
        public string MimeType => "image/tiff";
        public string TimestampLabel => string.Empty;
        public string FullPath => FilePath;
        public bool HasPixelDimensions => false;
        public string PixelDimensionsLabel => string.Empty;
        public bool IsVideo => false;
        public bool IsDng => true;
        public bool IsPhoto => true;
        public bool IsSelected { get; set; }
        public Bitmap? Thumbnail => null;
        public bool HasThumbnail => false;
    }

    /// <summary>Records every thumbnail/preview request and never decodes a real file.</summary>
    private sealed class RecordingThumbnailService : IThumbnailService
    {
        private readonly object _gate = new();
        private readonly List<string> _embedded = new();
        private readonly List<string> _fullDecodes = new();
        private readonly List<string> _previews = new();
        private readonly Func<string, Bitmap?> _embeddedFactory;
        private int _maxPreviewDimension;

        public RecordingThumbnailService(Func<string, Bitmap?>? embeddedFactory = null)
        {
            _embeddedFactory = embeddedFactory ?? (_ => null);
        }

        public int EmbeddedCalls { get { lock (_gate) return _embedded.Count; } }
        public string[] EmbeddedPaths { get { lock (_gate) return _embedded.ToArray(); } }
        public int FullDecodeCalls { get { lock (_gate) return _fullDecodes.Count; } }
        public int PreviewCalls { get { lock (_gate) return _previews.Count; } }
        public string[] PreviewPaths { get { lock (_gate) return _previews.ToArray(); } }
        public int MaxPreviewDimension { get { lock (_gate) return _maxPreviewDimension; } }

        public Bitmap? GenerateThumbnail(string filePath, int? orientation = null)
        {
            lock (_gate) { _fullDecodes.Add(filePath); }
            return null;
        }

        public Bitmap? GenerateThumbnailEmbeddedOnly(string filePath, int? orientation = null)
        {
            lock (_gate) { _embedded.Add(filePath); }
            return _embeddedFactory(filePath);
        }

        public Bitmap? GeneratePreview(string filePath, int maxDimension = 2048)
        {
            lock (_gate)
            {
                _previews.Add(filePath);
                _maxPreviewDimension = maxDimension;
            }

            return null;
        }

        public Bitmap? GetPlaceholderImage() => null;
    }

    private sealed class FakeViewerHost : IPhotoViewerHost
    {
        public List<IPhotoViewerItem> Items { get; } = new();
        public IReadOnlyList<IPhotoViewerItem> ViewerItems => Items;
        public bool CanShare { get; set; }
        public bool EditorAllowed { get; set; }
        public bool ConfirmResult { get; set; } = true;
        public bool DeleteResult { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public List<int> ConfirmCounts { get; } = new();
        public List<string> Deleted { get; } = new();
        public List<string> Removed { get; } = new();
        public List<string> FailedDeletes { get; } = new();
        public List<string> Shared { get; } = new();
        public List<string> Edited { get; } = new();

        public bool CanOpenInEditor(IPhotoViewerItem item) => EditorAllowed;

        public void OpenInEditor(IPhotoViewerItem item) => Edited.Add(item.FilePath);

        public void Share(IReadOnlyList<IPhotoViewerItem> items) => Shared.AddRange(items.Select(i => i.FilePath));

        public Task<bool> ConfirmDeleteAsync(int count)
        {
            ConfirmCalls++;
            ConfirmCounts.Add(count);
            return Task.FromResult(ConfirmResult);
        }

        public bool DeleteFile(string filePath)
        {
            Deleted.Add(filePath);
            return DeleteResult;
        }

        public Task ShowDeleteFailedAsync(IReadOnlyList<string> fileNames)
        {
            FailedDeletes.AddRange(fileNames);
            return Task.CompletedTask;
        }

        public void RemoveViewerItem(IPhotoViewerItem item)
        {
            Removed.Add(item.FilePath);
            Items.Remove(item);
        }
    }

    // ---- helpers -------------------------------------------------------------------------

    private static LibraryViewModel CreateLibrary(
        IThumbnailService? thumbnailService = null,
        ThumbnailCache? thumbnailCache = null)
    {
        var library = new LibraryViewModel(
            new NoopDialogService(),
            thumbnailService ?? new RecordingThumbnailService(),
            new InMemorySettingsService(),
            new PhotoCatalogService(customCatalogPath: null, persistToDisk: false),
            new[] { ".raf", ".dng" },
            ownerResolver: () => null,
            openInConvert: _ => { },
            openInEditor: _ => { },
            thumbnailCache: thumbnailCache)
        {
            UiDispatch = static action => action()
        };
        return library;
    }

    private static LibraryPhotoItem NewItem(string path, long size = 1024)
        => new(path, size, hasCatalogEdits: false);

    private static (PhotoViewerViewModel Viewer, FakeViewerHost Host) CreateViewer(int itemCount)
    {
        var host = new FakeViewerHost();
        for (int i = 0; i < itemCount; i++)
        {
            host.Items.Add(new FakeViewerItem($@"C:\photos\IMG_{i:D4}.RAF"));
        }

        return (new PhotoViewerViewModel(host, new RecordingThumbnailService()), host);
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

    /// <summary>
    /// Subscribes before adding the folder so a fast scan cannot finish between AddFolderPath
    /// and the wait, then waits until the scan cleared with every expected photo visible.
    /// </summary>
    private static async Task<bool> AddFolderAndWaitForScanAsync(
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
            if (!library.AddFolderPath(folder))
            {
                return false;
            }

            if (!library.IsScanning && library.FilteredPhotos.Count >= expectedCount)
            {
                completed.TrySetResult();
            }

            await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return true;
        }
        finally
        {
            library.PropertyChanged -= OnPropertyChanged;
        }
    }

    private static WriteableBitmap CreateBitmap(int width, int height)
    {
        AvaloniaTestHost.EnsureInitialized();
        return new WriteableBitmap(
            new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
    }

    private static XDocument LoadTestContent(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);
        Assert.True(File.Exists(path), $"TestContent/{fileName} is missing from the test output.");
        return XDocument.Load(path);
    }

    private static bool IsBuildOutput(string path)
    {
        string[] parts = path.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains("bin", StringComparer.OrdinalIgnoreCase)
            || parts.Contains("obj", StringComparer.OrdinalIgnoreCase);
    }

    // ---- 1. navigation bounds ------------------------------------------------------------

    [Fact]
    public void Navigation_ShouldNotPageAtEitherEnd()
    {
        // Empty list: nothing to page.
        Assert.False(PhotoViewerNavigation.CanGoPrevious(0, 0));
        Assert.False(PhotoViewerNavigation.CanGoNext(0, 0));
        Assert.False(PhotoViewerNavigation.CanGoPrevious(-1, 0));
        Assert.False(PhotoViewerNavigation.CanGoNext(-1, 0));

        // Single item: it is both the first and the last.
        Assert.False(PhotoViewerNavigation.CanGoPrevious(0, 1));
        Assert.False(PhotoViewerNavigation.CanGoNext(0, 1));

        // First / middle / last of five: no wrap at either end.
        Assert.False(PhotoViewerNavigation.CanGoPrevious(0, 5));
        Assert.True(PhotoViewerNavigation.CanGoNext(0, 5));
        Assert.True(PhotoViewerNavigation.CanGoPrevious(2, 5));
        Assert.True(PhotoViewerNavigation.CanGoNext(2, 5));
        Assert.True(PhotoViewerNavigation.CanGoPrevious(4, 5));
        Assert.False(PhotoViewerNavigation.CanGoNext(4, 5));

        // Out-of-range indices are never navigable.
        Assert.False(PhotoViewerNavigation.CanGoPrevious(-1, 5));
        Assert.False(PhotoViewerNavigation.CanGoNext(-1, 5));
        Assert.False(PhotoViewerNavigation.CanGoPrevious(5, 5));
        Assert.False(PhotoViewerNavigation.CanGoNext(5, 5));
    }

    [Fact]
    public void Navigation_ShouldClampAndPickTheNeighbourAfterRemoval()
    {
        Assert.Equal(-1, PhotoViewerNavigation.Clamp(0, 0));
        Assert.Equal(-1, PhotoViewerNavigation.Clamp(3, -2));
        Assert.Equal(0, PhotoViewerNavigation.Clamp(-9, 4));
        Assert.Equal(3, PhotoViewerNavigation.Clamp(9, 4));
        Assert.Equal(2, PhotoViewerNavigation.Clamp(2, 4));

        // Removing the first item keeps index 0: the next item slid into place.
        Assert.Equal(0, PhotoViewerNavigation.IndexAfterRemoval(0, 3));
        // Removing a middle item keeps the index: the following item slid into place.
        Assert.Equal(1, PhotoViewerNavigation.IndexAfterRemoval(1, 3));
        // Removing the old tail falls back to the previous item.
        Assert.Equal(1, PhotoViewerNavigation.IndexAfterRemoval(2, 2));
        // Removing the only item closes the viewer.
        Assert.Equal(-1, PhotoViewerNavigation.IndexAfterRemoval(0, 0));
        // A stale index is clamped to the new tail instead of going out of range.
        Assert.Equal(2, PhotoViewerNavigation.IndexAfterRemoval(9, 3));
    }

    // ---- 2. Library ordering -------------------------------------------------------------

    [Fact]
    public void LibraryViewer_ShouldPageInFilteredPhotosOrderVerbatim()
    {
        var library = CreateLibrary();
        var items = new[]
        {
            NewItem(@"C:\catalog\zzz_last.RAF"),
            NewItem(@"C:\catalog\aaa_first.RAF"),
            NewItem(@"C:\catalog\mmm_middle.DNG")
        };
        foreach (var item in items)
        {
            library.FilteredPhotos.Add(item);
        }

        library.OpenViewerCommand.Execute(items[1]);

        Assert.True(library.Viewer.IsOpen);
        Assert.Same(items[1], library.Viewer.CurrentItem);
        Assert.Equal(1, library.Viewer.Index);
        Assert.Equal("2 / 3", library.Viewer.PositionLabel);
        Assert.True(library.Viewer.CanGoPrevious);
        Assert.True(library.Viewer.CanGoNext);

        // Next walks the Library list exactly as it is: mmm follows aaa even though it sorts
        // before it, so the viewer never re-sorts or reverses the grid order.
        library.Viewer.NextCommand.Execute(null);
        Assert.Same(items[2], library.Viewer.CurrentItem);
        Assert.Equal(2, library.Viewer.Index);
        Assert.Equal("3 / 3", library.Viewer.PositionLabel);
        Assert.False(library.Viewer.CanGoNext);

        // No wrap at the end.
        library.Viewer.NextCommand.Execute(null);
        Assert.Same(items[2], library.Viewer.CurrentItem);

        library.Viewer.PreviousCommand.Execute(null);
        Assert.Same(items[1], library.Viewer.CurrentItem);
        library.Viewer.PreviousCommand.Execute(null);
        Assert.Same(items[0], library.Viewer.CurrentItem);
        Assert.Equal(0, library.Viewer.Index);
        Assert.Equal("1 / 3", library.Viewer.PositionLabel);
        Assert.False(library.Viewer.CanGoPrevious);

        // No wrap at the start.
        library.Viewer.PreviousCommand.Execute(null);
        Assert.Same(items[0], library.Viewer.CurrentItem);
    }

    [Fact]
    public async Task LibraryViewer_ShouldOpenTheFirstSelectedItemAtItsLibraryIndex()
    {
        var thumbs = new RecordingThumbnailService();
        var library = CreateLibrary(thumbs);
        var items = Enumerable.Range(0, 4)
            .Select(i => NewItem($@"C:\catalog\IMG_{i}.RAF"))
            .ToArray();
        foreach (var item in items)
        {
            library.FilteredPhotos.Add(item);
        }

        library.SelectPhoto(items[2], ctrlPressed: false, shiftPressed: false);
        library.OpenSelectedViewerCommand.Execute(null);

        Assert.True(library.Viewer.IsOpen);
        Assert.Same(items[2], library.Viewer.CurrentItem);
        Assert.Equal(2, library.Viewer.Index);
        Assert.Equal("3 / 4", library.Viewer.PositionLabel);

        // The viewer decodes through the host's thumbnail service with the shared bound.
        await WaitUntilAsync(() => thumbs.PreviewCalls == 1, "the viewer should decode one preview");
        Assert.Equal(items[2].FilePath, thumbs.PreviewPaths[0]);
        Assert.Equal(PhotoViewerViewModel.PreviewMaxDimension, thumbs.MaxPreviewDimension);
    }

    // ---- 3. zoom through the shared viewport session --------------------------------------

    [Fact]
    public void Zoom_ShouldClampToFitFloorAndSharedMaximum()
    {
        var zoom = new PhotoViewerZoomState();
        zoom.SetMetrics(1000, 800, 4000, 2000);

        Assert.Equal(0.25, zoom.FitZoom, 9);
        Assert.Equal(0.25, zoom.Zoom, 9);
        Assert.False(zoom.IsZoomed);
        var fitted = zoom.FittedContentSize;
        Assert.Equal(1000, fitted.Width, 9);
        Assert.Equal(500, fitted.Height, 9);

        // No pinch in flight: nothing applies.
        Assert.False(zoom.ApplyPinch(2.0, 500, 400));

        Assert.True(zoom.BeginPinch(1000, 800, 4000, 2000));

        // Pinching out below fit clamps to fit instead of shrinking the image.
        Assert.True(zoom.ApplyPinch(0.02, 500, 400));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 9);
        Assert.False(zoom.IsZoomed);

        // Degenerate scales are rejected and keep the last applied zoom.
        Assert.False(zoom.ApplyPinch(double.NaN, 500, 400));
        Assert.False(zoom.ApplyPinch(0, 500, 400));
        Assert.False(zoom.ApplyPinch(-1, 500, 400));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 9);

        // Pinching in is capped by the shared viewport math, not a viewer-local constant.
        Assert.True(zoom.ApplyPinch(1000, 500, 400));
        Assert.Equal(ViewportFrameMath.MaxUserZoom, zoom.Zoom, 9);
        Assert.True(zoom.IsZoomed);

        Assert.True(zoom.EndPinch());
        Assert.False(zoom.EndPinch(), "Ending a pinch is idempotent.");
        Assert.False(zoom.ApplyPinch(2.0, 500, 400));
        Assert.Equal(ViewportFrameMath.MaxUserZoom, zoom.Zoom, 9);

        // A larger fit (a small image) lifts the floor above the previous zoom.
        zoom.SetMetrics(1000, 1000, 100, 100);
        Assert.Equal(10.0, zoom.FitZoom, 9);
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 9);
        Assert.False(zoom.IsZoomed);
    }

    [Fact]
    public void Zoom_ShouldClampPanToTheZoomedImageBounds()
    {
        var zoom = new PhotoViewerZoomState();
        zoom.SetMetrics(1000, 800, 4000, 2000);

        // At fit there is nothing to pan.
        zoom.PanBy(500, 500);
        Assert.Equal(0, zoom.PanX, 9);
        Assert.Equal(0, zoom.PanY, 9);

        Assert.True(zoom.ApplyZoom(2.0, 500, 400));
        Assert.Equal(2.0, zoom.Zoom, 9);

        // 4000x2000 at 2x is 8000x4000 in a 1000x800 viewport: half the overflow is the bound.
        zoom.PanBy(1_000_000, 1_000_000);
        Assert.Equal((4000 * 2.0 - 1000) / 2, zoom.PanX, 9);
        Assert.Equal((2000 * 2.0 - 800) / 2, zoom.PanY, 9);

        zoom.PanBy(-1_000_000, -1_000_000);
        Assert.Equal(-(4000 * 2.0 - 1000) / 2, zoom.PanX, 9);
        Assert.Equal(-(2000 * 2.0 - 800) / 2, zoom.PanY, 9);

        // A focal pinch clamps its pan to the image edges too, whatever the focal point.
        foreach ((double originX, double originY) in new[] { (0.0, 0.0), (1000.0, 800.0), (250.0, 600.0) })
        {
            zoom.Reset();
            Assert.True(zoom.BeginPinch(1000, 800, 4000, 2000));
            Assert.True(zoom.ApplyPinch(1000, originX, originY));
            double maxPanX = (4000 * zoom.Zoom - 1000) / 2;
            double maxPanY = (2000 * zoom.Zoom - 800) / 2;
            Assert.InRange(zoom.PanX, -maxPanX, maxPanX);
            Assert.InRange(zoom.PanY, -maxPanY, maxPanY);
            Assert.True(zoom.EndPinch());
        }
    }

    [Fact]
    public void Zoom_DoubleTapShouldToggleFitAndOneHundredPercent()
    {
        var zoom = new PhotoViewerZoomState();
        // 4000x1000 in 1000x1000 fits at 0.25; 100% is one image pixel per DIP (zoom 1.0).
        zoom.SetMetrics(1000, 1000, 4000, 1000);
        Assert.Equal(0.25, zoom.FitZoom, 9);

        Assert.True(zoom.ToggleDoubleTap(500, 500));
        Assert.Equal(1.0, zoom.Zoom, 9);
        Assert.True(zoom.IsZoomed);

        Assert.True(zoom.ToggleDoubleTap(500, 500));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 9);
        Assert.Equal(0, zoom.PanX, 9);
        Assert.Equal(0, zoom.PanY, 9);

        // When fit is already at or above 100% the viewer never zooms out: the toggle is a no-op.
        zoom.SetMetrics(1000, 1000, 500, 500);
        Assert.Equal(2.0, zoom.FitZoom, 9);
        Assert.False(zoom.ToggleDoubleTap(500, 500));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 9);
    }

    [Fact]
    public void Zoom_ShouldMatchViewportFrameMathForTheSameLatchedInputs()
    {
        var zoom = new PhotoViewerZoomState();
        const double viewportWidth = 1200;
        const double viewportHeight = 900;
        const int imageWidth = 3000;
        const int imageHeight = 2000;
        zoom.SetMetrics(viewportWidth, viewportHeight, imageWidth, imageHeight);

        double fit = zoom.FitZoom;
        Assert.Equal(0.4, fit, 9);

        // The viewer latches exactly what the shared session latches: the applied zoom and the
        // stage-space pan (centred pan plus the centring offset).
        double startPanX = zoom.PanX + (viewportWidth - imageWidth * fit) / 2;
        double startPanY = zoom.PanY + (viewportHeight - imageHeight * fit) / 2;

        Assert.True(zoom.BeginPinch(viewportWidth, viewportHeight, imageWidth, imageHeight));
        const double cumulativeScale = 2.5;
        const double originX = 300;
        const double originY = 200;
        Assert.True(zoom.ApplyPinch(cumulativeScale, originX, originY));

        Assert.True(ViewportFrameMath.TryComputeFocalPinch(
            new FocalPinchInput(
                fit, startPanX, startPanY, cumulativeScale, originX, originY,
                viewportWidth, viewportHeight, imageWidth, imageHeight, 1.0),
            out FocalPinchResult expected));

        Assert.Equal(expected.Zoom, zoom.Zoom, 6);
        Assert.Equal(expected.PanX - (viewportWidth - imageWidth * expected.Zoom) / 2, zoom.PanX, 6);
        Assert.Equal(expected.PanY - (viewportHeight - imageHeight * expected.Zoom) / 2, zoom.PanY, 6);

        // The same inputs through the shared session produce the same target: the viewer is a
        // thin mapping over ViewportPinchSession, not a second implementation.
        var session = new ViewportPinchSession();
        Assert.False(session.IsActive);
        Assert.True(session.TryBegin(
            fit, startPanX, startPanY, 1.0, viewportWidth, viewportHeight, imageWidth, imageHeight));
        Assert.True(session.IsActive);
        Assert.True(session.TryApply(cumulativeScale, originX, originY, out ViewportPinchTarget target));
        Assert.True(session.HasTarget);
        Assert.Equal(expected.Zoom, target.Zoom, 6);
        Assert.Equal(expected.PanX, target.PanX, 6);
        Assert.Equal(expected.PanY, target.PanY, 6);
        Assert.True(session.TryEnd(out bool needsFinalFlush));
        Assert.True(needsFinalFlush);
        Assert.False(session.IsActive);

        Assert.True(zoom.EndPinch());
    }

    [Fact]
    public void Zoom_ShouldBeTheOnlyImplementationReusingTheSharedSession()
    {
        string? root = TestPaths.FindRepoRoot();
        if (!TestRequirements.RepoRoot(_output, root))
        {
            return;
        }

        string viewModels = Path.Combine(root!, "Fujify", "ViewModels");
        Assert.False(
            File.Exists(Path.Combine(viewModels, "CameraGalleryZoom.cs")),
            "The camera gallery must forward to the shared viewer zoom instead of keeping its own copy.");

        string zoomSource = File.ReadAllText(Path.Combine(viewModels, "PhotoViewer", "PhotoViewerZoomState.cs"));
        Assert.Contains("ViewportPinchSession", zoomSource, StringComparison.Ordinal);
        Assert.Contains("ViewportFrameMath", zoomSource, StringComparison.Ordinal);

        // Stage 2 removed the camera's own gallery: the camera now opens the scoped Library.
        Assert.False(
            File.Exists(Path.Combine(viewModels, "CameraGalleryViewModel.cs")),
            "The camera gallery view model must stay deleted after the Library redirect.");
        Assert.False(
            File.Exists(Path.Combine(root!, "Fujify", "Views", "CameraGalleryView.axaml")),
            "The camera gallery view must stay deleted after the Library redirect.");

        // The shared 6x cap has exactly one consumer outside its own definition: the viewer.
        string[] capConsumers = Directory
            .EnumerateFiles(Path.Combine(root!, "Fujify"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Where(path => File.ReadAllText(path).Contains("ViewportFrameMath.MaxUserZoom", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path)!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "PhotoViewerZoomState.cs" }, capConsumers);
    }

    // ---- 4. thumbnail cache --------------------------------------------------------------

    [Fact]
    public void ThumbnailCache_ShouldEvictInLeastRecentlyUsedOrder()
    {
        // 10x10 RGBA = 400 estimated bytes; a 1200-byte budget holds exactly three.
        using var cache = new ThumbnailCache(budgetBytes: 1200);
        using var a = CreateBitmap(10, 10);
        using var b = CreateBitmap(10, 10);
        using var c = CreateBitmap(10, 10);
        using var d = CreateBitmap(10, 10);
        using var e = CreateBitmap(10, 10);

        Assert.Equal(1200, cache.BudgetBytes);
        Assert.Empty(cache.Add("a", a));
        Assert.Empty(cache.Add("b", b));
        Assert.Empty(cache.Add("c", c));
        Assert.Equal(3, cache.Count);
        Assert.Equal(1200, cache.CurrentBytes);

        // Touching "a" makes "b" the least recently used entry.
        Assert.Same(a, cache.TryGet("a"));
        var victim = Assert.Single(cache.Add("d", d));
        Assert.Equal("b", victim.Key);
        Assert.Same(b, victim.Bitmap);
        Assert.Null(cache.TryGet("b"));
        Assert.Equal(3, cache.Count);
        Assert.Equal(1200, cache.CurrentBytes);

        // The next victim is the next oldest ("c"), never the touched "a" or the new "d".
        victim = Assert.Single(cache.Add("e", e));
        Assert.Equal("c", victim.Key);
        Assert.Same(c, victim.Bitmap);
        Assert.Same(a, cache.TryGet("a"));
        Assert.Same(d, cache.TryGet("d"));
        Assert.Same(e, cache.TryGet("e"));
    }

    [Fact]
    public void ThumbnailCache_PinShouldProtectAndUnpinShouldRelease()
    {
        using var cache = new ThumbnailCache(budgetBytes: 800);
        using var a = CreateBitmap(10, 10);
        using var b = CreateBitmap(10, 10);
        using var c = CreateBitmap(10, 10);
        using var d = CreateBitmap(10, 10);

        cache.Add("a", a);
        cache.Add("b", b);

        cache.Pin("a");
        var victim = Assert.Single(cache.Add("c", c));
        Assert.Equal("b", victim.Key);
        Assert.Equal(2, cache.Count);

        // No lookup in between: TryGet would itself refresh a's recency and hide the pin.
        cache.Unpin("a");
        victim = Assert.Single(cache.Add("d", d));
        Assert.Equal("a", victim.Key);
        Assert.Same(c, cache.TryGet("c"));
        Assert.Same(d, cache.TryGet("d"));
    }

    [Fact]
    public void ThumbnailCache_AddShouldReturnAndReportEvictedBitmaps()
    {
        using var cache = new ThumbnailCache(budgetBytes: 400);
        using var a = CreateBitmap(10, 10);
        using var b = CreateBitmap(10, 10);
        using var b2 = CreateBitmap(10, 10);
        var reported = new List<(string Key, Bitmap Bitmap, bool StillCached)>();
        cache.EntryEvicted += (key, bitmap) =>
            reported.Add((key, bitmap, cache.TryGet(key) != null));

        Assert.Empty(cache.Add("a", a));
        Assert.Empty(reported);

        var victim = Assert.Single(cache.Add("b", b));
        Assert.Equal("a", victim.Key);
        Assert.Same(a, victim.Bitmap);
        var report = Assert.Single(reported);
        Assert.Equal("a", report.Key);
        Assert.Same(a, report.Bitmap);
        Assert.False(report.StillCached, "EntryEvicted must fire after the entry left the cache.");

        // Replacing a key evicts and reports the previous bitmap too.
        reported.Clear();
        victim = Assert.Single(cache.Add("b", b2));
        Assert.Equal("b", victim.Key);
        Assert.Same(b, victim.Bitmap);
        Assert.Equal("b", Assert.Single(reported).Key);

        // Re-adding the same bitmap only refreshes recency: no victim, no event.
        reported.Clear();
        Assert.Empty(cache.Add("b", b2));
        Assert.Empty(reported);
        Assert.Equal(400, cache.CurrentBytes);
    }

    [Fact]
    public void ThumbnailCache_RemoveAndClearShouldReturnOwnedBitmaps()
    {
        using var cache = new ThumbnailCache(budgetBytes: 800);
        using var a = CreateBitmap(10, 10);
        using var b = CreateBitmap(10, 10);

        cache.Add("a", a);
        cache.Add("b", b);

        Assert.Same(a, cache.Remove("a"));
        Assert.Null(cache.Remove("a"));
        Assert.Null(cache.Remove("missing"));
        Assert.Equal(1, cache.Count);
        Assert.Equal(400, cache.CurrentBytes);

        var cleared = cache.Clear();
        Assert.Same(b, Assert.Single(cleared));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
        Assert.Empty(cache.Clear());
    }

    // ---- 5. lazy grid thumbnails / virtualization ----------------------------------------

    [Fact]
    public async Task LibraryThumbnails_ShouldDecodeOnlyRealizedItemsThroughTheEmbeddedPath()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_viewer_lazy_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        File.WriteAllBytes(Path.Combine(tempDir, "A_001.RAF"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(tempDir, "B_002.RAF"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(tempDir, "C_003.DNG"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(tempDir, "notes.txt"), "ignored");

        var thumbs = new RecordingThumbnailService();
        var library = CreateLibrary(thumbs);
        try
        {
            Assert.True(await AddFolderAndWaitForScanAsync(library, tempDir, expectedCount: 3));

            // Browsing a folder builds the item list only: no tile is realized, so nothing
            // decodes and no full-resolution image is ever touched.
            Assert.Equal(new[] { "A_001.RAF", "B_002.RAF", "C_003.DNG" },
                library.FilteredPhotos.Select(p => p.FileName).ToArray());
            Assert.Equal(0, thumbs.EmbeddedCalls);
            Assert.Equal(0, thumbs.FullDecodeCalls);
            Assert.Equal(0, thumbs.PreviewCalls);
            Assert.Equal(0, library.ThumbnailCacheCount);
            Assert.Contains(library.FolderRoots, n => n.IsAllCatalog);
            Assert.Contains(library.FolderRoots, n => n.IsRoot && n.FolderPath == tempDir);

            // Realizing one tile decodes exactly that item, through the embedded-only path.
            var realized = library.FilteredPhotos[0];
            library.RequestThumbnail(realized);
            await WaitUntilAsync(() => thumbs.EmbeddedCalls == 1, "the realized tile should decode once");

            Assert.Equal(new[] { realized.FilePath }, thumbs.EmbeddedPaths);
            Assert.Equal(0, thumbs.FullDecodeCalls);

            // A null request (no container) decodes nothing.
            library.RequestThumbnail(null);
            Assert.Equal(1, thumbs.EmbeddedCalls);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task LibraryThumbnails_EvictionShouldClearTheItemBinding()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_viewer_lru_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        foreach (string name in new[] { "A_001.RAF", "B_002.RAF", "C_003.RAF" })
        {
            File.WriteAllBytes(Path.Combine(tempDir, name), new byte[] { 1, 2, 3 });
        }

        // Two 10x10 RGBA tiles fit the budget; the third must evict.
        using var cache = new ThumbnailCache(budgetBytes: 800);
        var thumbs = new RecordingThumbnailService(_ => CreateBitmap(10, 10));
        var library = CreateLibrary(thumbs, cache);
        try
        {
            Assert.True(await AddFolderAndWaitForScanAsync(library, tempDir, expectedCount: 3));
            var a = library.FilteredPhotos[0];
            var b = library.FilteredPhotos[1];
            var c = library.FilteredPhotos[2];

            library.RequestThumbnail(a);
            await WaitUntilAsync(() => a.Thumbnail != null, "the first realized tile should decode");
            library.RequestThumbnail(b);
            await WaitUntilAsync(() => b.Thumbnail != null, "the second realized tile should decode");
            Assert.Equal(2, library.ThumbnailCacheCount);
            Assert.Equal(800L, library.ThumbnailCacheBytes);

            // Recycling the first tile unpins it, so the next realized tile evicts it and the
            // cache owner drops the evicted item's binding.
            library.ReleaseThumbnail(a);
            library.RequestThumbnail(c);
            await WaitUntilAsync(() => c.Thumbnail != null, "the third realized tile should decode");

            Assert.Equal(2, library.ThumbnailCacheCount);
            Assert.Equal(800L, library.ThumbnailCacheBytes);
            Assert.Null(a.Thumbnail);
            Assert.NotNull(b.Thumbnail);
            Assert.NotNull(c.Thumbnail);
            Assert.Equal(0, thumbs.FullDecodeCalls);
        }
        finally
        {
            library.RemoveFolder(library.FolderRoots.FirstOrDefault(n => n.IsRoot));
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void LibraryGrid_ShouldStayVirtualizingAndHostTheViewerOnce()
    {
        XNamespace ns = "https://github.com/avaloniaui";
        XDocument library = LoadTestContent("LibrarySidebarControl.axaml");
        var repeaters = library.Descendants(ns + "ItemsRepeater").ToList();
        Assert.Equal(2, repeaters.Count);
        Assert.All(repeaters, repeater =>
            Assert.Equal("{Binding FilteredPhotos}", (string?)repeater.Attribute("ItemsSource")));
        Assert.Empty(library.Descendants(ns + "WrapPanel"));
        Assert.DoesNotContain(
            library.Descendants(ns + "ItemsControl"),
            control => (string?)control.Attribute("ItemsSource") == "{Binding FilteredPhotos}");

        // Both Library hosts (desktop sidebar and mobile screen) share one viewer control,
        // hosted at the root of MainView and bound to the Library's viewer instance.
        // MainView addresses these controls through a "views:" CLR namespace, so match the
        // element local names instead of the default Avalonia XML namespace.
        XDocument main = LoadTestContent("MainView.axaml");
        Assert.Equal(2, main.Descendants().Count(e => e.Name.LocalName == "LibrarySidebarControl"));
        XElement viewer = Assert.Single(main.Descendants(), e => e.Name.LocalName == "PhotoViewerView");
        Assert.Equal("{Binding Library.Viewer}", (string?)viewer.Attribute("DataContext"));
        Assert.Contains("Library.Viewer.IsOpen", (string?)viewer.Attribute("IsVisible"));
    }

    [Fact]
    public void LibraryGrid_ShouldRequestThumbnailsOnlyFromRealizedContainers()
    {
        string? root = TestPaths.FindRepoRoot();
        if (!TestRequirements.RepoRoot(_output, root))
        {
            return;
        }

        string source = File.ReadAllText(
            Path.Combine(root!, "Fujify", "Views", "LibrarySidebarControl.axaml.cs"));

        // The virtualizing repeaters are the only trigger: realized containers request a
        // thumbnail, recycled/detached ones release the pin, and nothing decodes eagerly.
        Assert.Contains("repeater.ElementPrepared += OnElementPrepared", source, StringComparison.Ordinal);
        Assert.Contains("repeater.ElementClearing += OnElementClearing", source, StringComparison.Ordinal);
        Assert.Contains("vm.RequestThumbnail(item)", source, StringComparison.Ordinal);
        Assert.Contains("vm.ReleaseThumbnail(item)", source, StringComparison.Ordinal);
        Assert.Contains("OnDetachedFromVisualTree", source, StringComparison.Ordinal);
    }

    // ---- 6. delete flow ------------------------------------------------------------------

    [Fact]
    public async Task ViewerDelete_ShouldMoveToNextThenPreviousThenClose()
    {
        var (viewer, host) = CreateViewer(3);
        viewer.OpenAt(1);

        string firstDeleted = host.Items[1].FilePath;
        await ExecuteAsync(viewer.DeleteCommand);

        Assert.Equal(new[] { 1 }, host.ConfirmCounts);
        Assert.Equal(new[] { firstDeleted }, host.Deleted);
        Assert.Equal(new[] { firstDeleted }, host.Removed);
        Assert.Equal(2, host.Items.Count);
        Assert.True(viewer.IsOpen);
        Assert.Same(host.Items[1], viewer.CurrentItem);
        Assert.Equal(1, viewer.Index);
        Assert.Equal("2 / 2", viewer.PositionLabel);

        // Deleting the tail falls back to the previous item.
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Single(host.Items);
        Assert.True(viewer.IsOpen);
        Assert.Same(host.Items[0], viewer.CurrentItem);
        Assert.Equal(0, viewer.Index);
        Assert.Equal("1 / 1", viewer.PositionLabel);

        // Deleting the last item closes the viewer.
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Empty(host.Items);
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.CurrentItem);
        Assert.Equal(-1, viewer.Index);
        Assert.Equal(string.Empty, viewer.PositionLabel);
        Assert.Equal(3, host.ConfirmCounts.Count);
    }

    [Fact]
    public async Task ViewerDelete_ShouldKeepTheItemWhenCancelledOrFailed()
    {
        var (viewer, host) = CreateViewer(2);
        viewer.OpenAt(0);

        host.ConfirmResult = false;
        await ExecuteAsync(viewer.DeleteCommand);

        Assert.Equal(1, host.ConfirmCalls);
        Assert.Empty(host.Deleted);
        Assert.Empty(host.Removed);
        Assert.Empty(host.FailedDeletes);
        Assert.Equal(2, host.Items.Count);
        Assert.True(viewer.IsOpen);
        Assert.Same(host.Items[0], viewer.CurrentItem);

        host.ConfirmResult = true;
        host.DeleteResult = false;
        await ExecuteAsync(viewer.DeleteCommand);

        Assert.Equal(2, host.ConfirmCalls);
        Assert.Single(host.Deleted);
        Assert.Empty(host.Removed);
        Assert.Equal(2, host.Items.Count);
        Assert.True(viewer.IsOpen);
        Assert.Same(host.Items[0], viewer.CurrentItem);
        Assert.Equal(new[] { host.Items[0].FileName }, host.FailedDeletes);
    }

    [Fact]
    public void ViewerDelete_ShouldHaveNoUndoSurface()
    {
        // Delete is confirmation-only in this product (the old camera gallery had no undo
        // either); this asserts the documented absence instead of inventing a restore path.
        string[] members = typeof(PhotoViewerViewModel).GetMembers()
            .Concat(typeof(IPhotoViewerHost).GetMembers())
            .Concat(typeof(IPhotoViewerItem).GetMembers())
            .Select(member => member.Name)
            .ToArray();

        Assert.DoesNotContain(members, name => name.Contains("Undo", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(members, name => name.Contains("Redo", StringComparison.OrdinalIgnoreCase));
        Assert.Null(typeof(PhotoViewerViewModel).GetProperty("CanUndo"));
        Assert.Null(typeof(PhotoViewerViewModel).GetProperty("UndoCommand"));

        // The one destructive command exists and is the confirmation-gated delete.
        Assert.NotNull(typeof(PhotoViewerViewModel).GetProperty(nameof(PhotoViewerViewModel.DeleteCommand)));
    }

    // ---- 7. rating / flag / label absence -------------------------------------------------

    [Fact]
    public void Viewer_ShouldHaveNoRatingFlagOrLabelSurface()
    {
        // Rating, flag and label were never in the camera gallery nor the Library (recon §3);
        // the product stores no such metadata, so nothing is invented here.
        foreach (Type type in new[]
                 {
                     typeof(IPhotoViewerItem),
                     typeof(IPhotoViewerHost),
                     typeof(PhotoViewerViewModel),
                     typeof(LibraryPhotoItem)
                 })
        {
            string[] members = type.GetMembers().Select(member => member.Name).ToArray();
            Assert.DoesNotContain(members, name => name.Contains("Rating", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(members, name => name.Contains("Flag", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(members, name => string.Equals(name, "Label", StringComparison.Ordinal));
            Assert.Null(type.GetProperty("Rating"));
            Assert.Null(type.GetProperty("Flag"));
            Assert.Null(type.GetProperty("Label"));
        }
    }

    // ---- 8. multi-selection --------------------------------------------------------------

    [Fact]
    public void LibrarySelection_ShouldKeepRangeToggleAllAndClearWorking()
    {
        var library = CreateLibrary();
        var items = Enumerable.Range(0, 5)
            .Select(i => NewItem($@"C:\catalog\IMG_{i}.RAF"))
            .ToArray();
        foreach (var item in items)
        {
            library.FilteredPhotos.Add(item);
        }

        Assert.Equal(0, library.SelectedPhotosCount);
        Assert.False(library.HasSelection);

        library.SelectPhoto(items[0], ctrlPressed: false, shiftPressed: false);
        Assert.Equal(1, library.SelectedPhotosCount);
        Assert.True(items[0].IsSelected);

        // Shift-click selects the inclusive range from the anchor.
        library.SelectPhoto(items[3], ctrlPressed: false, shiftPressed: true);
        Assert.Equal(4, library.SelectedPhotosCount);
        Assert.All(items.Take(4), item => Assert.True(item.IsSelected));
        Assert.False(items[4].IsSelected);

        // Ctrl-click toggles one item into and out of the selection.
        library.SelectPhoto(items[4], ctrlPressed: true, shiftPressed: false);
        Assert.Equal(5, library.SelectedPhotosCount);
        library.SelectPhoto(items[0], ctrlPressed: true, shiftPressed: false);
        Assert.Equal(4, library.SelectedPhotosCount);
        Assert.False(items[0].IsSelected);

        // Opening and paging the viewer leaves the grid selection alone.
        library.SelectPhoto(items[2], ctrlPressed: false, shiftPressed: false);
        library.OpenSelectedViewerCommand.Execute(null);
        Assert.True(library.Viewer.IsOpen);
        library.Viewer.NextCommand.Execute(null);
        library.Viewer.CloseCommand.Execute(null);
        Assert.False(library.Viewer.IsOpen);
        Assert.Equal(1, library.SelectedPhotosCount);
        Assert.True(items[2].IsSelected);

        library.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, library.SelectedPhotosCount);
        Assert.False(library.HasSelection);
        Assert.All(items, item => Assert.False(item.IsSelected));

        library.SelectAllPhotosCommand.Execute(null);
        Assert.Equal(5, library.SelectedPhotosCount);
        Assert.Equal(5, library.ActionTargetCount);
        Assert.Equal("5 selected", library.SelectionBadgeLabel);
        Assert.All(items, item => Assert.True(item.IsSelected));
    }
}
