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
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services;
using Fujify.ViewModels;
using Fujify.Views;
using Xunit;

namespace Fujify.Tests;

/// <summary>
/// Headless coverage of the viewer shared by the camera gallery and the Library: pure
/// navigation bounds, host-delegated actions, and the LRU thumbnail cache budget.
/// </summary>
[Trait("Category", "Fast")]
public sealed class PhotoViewerTests
{
    private sealed class FakeViewerItem : IPhotoViewerItem
    {
        public FakeViewerItem(string path)
        {
            FilePath = path;
        }

        public string FilePath { get; }
        public string FileName => System.IO.Path.GetFileName(FilePath);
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

    private sealed class FakeThumbnailService : IThumbnailService
    {
        public Bitmap? GenerateThumbnail(string filePath, int? orientation = null) => null;
        public Bitmap? GeneratePreview(string filePath, int maxDimension = 2048) => null;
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
        public List<string> Deleted { get; } = new();
        public List<string> Shared { get; } = new();
        public List<string> Edited { get; } = new();
        public List<string> FailedDeletes { get; } = new();

        public bool CanOpenInEditor(IPhotoViewerItem item) => EditorAllowed;

        public void OpenInEditor(IPhotoViewerItem item) => Edited.Add(item.FilePath);

        public void Share(IReadOnlyList<IPhotoViewerItem> items) => Shared.AddRange(items.Select(i => i.FilePath));

        public Task<bool> ConfirmDeleteAsync(int count)
        {
            ConfirmCalls++;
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

        public void RemoveViewerItem(IPhotoViewerItem item) => Items.Remove(item);
    }

    private static (PhotoViewerViewModel Viewer, FakeViewerHost Host) CreateViewer(int itemCount)
    {
        var host = new FakeViewerHost();
        for (int i = 0; i < itemCount; i++)
        {
            host.Items.Add(new FakeViewerItem($@"C:\photos\IMG_{i:D4}.RAF"));
        }

        return (new PhotoViewerViewModel(host, new FakeThumbnailService()), host);
    }

    private static async Task ExecuteAsync(System.Windows.Input.ICommand command, object? parameter = null)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(parameter);
            return;
        }

        command.Execute(parameter);
    }

    [Fact]
    public void Navigation_BoundsArePureAndDoNotWrap()
    {
        Assert.False(PhotoViewerNavigation.CanGoPrevious(0, 3));
        Assert.True(PhotoViewerNavigation.CanGoNext(0, 3));
        Assert.True(PhotoViewerNavigation.CanGoPrevious(1, 3));
        Assert.True(PhotoViewerNavigation.CanGoNext(1, 3));
        Assert.True(PhotoViewerNavigation.CanGoPrevious(2, 3));
        Assert.False(PhotoViewerNavigation.CanGoNext(2, 3));

        Assert.Equal(-1, PhotoViewerNavigation.Clamp(0, 0));
        Assert.Equal(0, PhotoViewerNavigation.Clamp(-5, 4));
        Assert.Equal(3, PhotoViewerNavigation.Clamp(99, 4));
        Assert.Equal(2, PhotoViewerNavigation.Clamp(2, 4));

        Assert.Equal(-1, PhotoViewerNavigation.IndexAfterRemoval(0, 0));
        Assert.Equal(0, PhotoViewerNavigation.IndexAfterRemoval(0, 2));
        Assert.Equal(1, PhotoViewerNavigation.IndexAfterRemoval(1, 2));
        // Removing the old tail falls back to the previous item.
        Assert.Equal(1, PhotoViewerNavigation.IndexAfterRemoval(2, 2));
    }

    [Fact]
    public void OpenAt_PagesToTheEndsAndClosesOnAnOutOfRangeIndex()
    {
        var (viewer, _) = CreateViewer(3);

        Assert.True(viewer.OpenAt(0));
        Assert.True(viewer.IsOpen);
        Assert.Equal("1 / 3", viewer.PositionLabel);
        Assert.False(viewer.CanGoPrevious);
        Assert.True(viewer.CanGoNext);

        viewer.PreviousCommand.Execute(null);
        // Previous must not wrap at the first item.
        Assert.Equal(0, viewer.Index);

        viewer.NextCommand.Execute(null);
        viewer.NextCommand.Execute(null);
        Assert.Equal(2, viewer.Index);
        Assert.Equal("3 / 3", viewer.PositionLabel);
        Assert.False(viewer.CanGoNext);

        viewer.NextCommand.Execute(null);
        // Next must not wrap at the last item.
        Assert.Equal(2, viewer.Index);

        Assert.False(viewer.OpenAt(99));
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.CurrentItem);
        Assert.Equal(-1, viewer.Index);
    }

    [Fact]
    public void PageChanges_RaiseTheSlideDirectionOnlyWhenPaging()
    {
        var (viewer, _) = CreateViewer(3);

        viewer.OpenAt(0);
        Assert.Equal(PhotoViewerTransitionDirection.None, viewer.TransitionDirection);
        Assert.Equal(0, viewer.TransitionVersion);

        viewer.NextCommand.Execute(null);
        Assert.Equal(PhotoViewerTransitionDirection.Next, viewer.TransitionDirection);
        Assert.Equal(1, viewer.TransitionVersion);

        viewer.PreviousCommand.Execute(null);
        Assert.Equal(PhotoViewerTransitionDirection.Previous, viewer.TransitionDirection);
        Assert.Equal(2, viewer.TransitionVersion);
    }

    [Fact]
    public void HandleViewerKey_PagesOnlyWhileOpen()
    {
        var (viewer, _) = CreateViewer(3);
        Assert.False(viewer.HandleViewerKey(Key.Right));

        viewer.OpenAt(0);
        Assert.True(viewer.HandleViewerKey(Key.Right));
        Assert.Equal(1, viewer.Index);
        Assert.True(viewer.HandleViewerKey(Key.PageDown));
        Assert.Equal(2, viewer.Index);
        Assert.True(viewer.HandleViewerKey(Key.Left));
        Assert.Equal(1, viewer.Index);
        Assert.True(viewer.HandleViewerKey(Key.PageUp));
        Assert.Equal(0, viewer.Index);
        Assert.False(viewer.HandleViewerKey(Key.Escape));
    }

    [Fact]
    public async Task Delete_ConfirmsOnceRemovesTheItemAndKeepsTheViewerOnANeighbour()
    {
        var (viewer, host) = CreateViewer(3);
        viewer.OpenAt(1);
        string deletedPath = host.Items[1].FilePath;

        await ExecuteAsync(viewer.DeleteCommand);

        Assert.Equal(1, host.ConfirmCalls);
        Assert.Equal(new[] { deletedPath }, host.Deleted);
        Assert.Equal(2, host.Items.Count);
        Assert.True(viewer.IsOpen);
        Assert.Same(host.Items[1], viewer.CurrentItem);
        Assert.Equal(1, viewer.Index);
        Assert.Equal("2 / 2", viewer.PositionLabel);

        // Delete the tail: the viewer falls back to the previous item.
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Single(host.Items);
        Assert.Same(host.Items[0], viewer.CurrentItem);

        // Delete the last item: the viewer closes.
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Empty(host.Items);
        Assert.False(viewer.IsOpen);
        Assert.Null(viewer.CurrentItem);
    }

    [Fact]
    public async Task Delete_NonTailItem_RaisesPositionAndPagingNotifications()
    {
        var (viewer, host) = CreateViewer(4);
        viewer.OpenAt(1);
        int indexBefore = viewer.Index;

        var raised = new List<string?>();
        int nextCanExecuteChanged = 0;
        viewer.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        viewer.NextCommand.CanExecuteChanged += (_, _) => nextCanExecuteChanged++;

        await ExecuteAsync(viewer.DeleteCommand);

        // The index is unchanged by a middle delete, so only explicit re-raises can update
        // the chrome: the position label and both bounds must be among the notifications.
        Assert.Equal(indexBefore, viewer.Index);
        Assert.Equal("2 / 3", viewer.PositionLabel);
        Assert.Contains(nameof(PhotoViewerViewModel.PositionLabel), raised);
        Assert.Contains(nameof(PhotoViewerViewModel.CanGoPrevious), raised);
        Assert.Contains(nameof(PhotoViewerViewModel.CanGoNext), raised);
        Assert.True(nextCanExecuteChanged > 0, "The Next button must be asked to re-evaluate after a delete.");
        Assert.Equal(3, host.Items.Count);
    }

    [Fact]
    public async Task Delete_CancelledOrFailed_KeepsTheItemAndReportsTheFailure()
    {
        var (viewer, host) = CreateViewer(1);
        viewer.OpenAt(0);

        host.ConfirmResult = false;
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Empty(host.Deleted);
        Assert.True(viewer.IsOpen);
        Assert.Single(host.Items);

        host.ConfirmResult = true;
        host.DeleteResult = false;
        await ExecuteAsync(viewer.DeleteCommand);
        Assert.Single(host.Deleted);
        Assert.Single(host.Items);
        Assert.True(viewer.IsOpen);
        Assert.Equal(new[] { host.Items[0].FileName }, host.FailedDeletes);
    }

    [Fact]
    public void ShareAndOpenInEditor_DelegateToTheHostAndRespectItsPolicy()
    {
        var (viewer, host) = CreateViewer(2);
        viewer.OpenAt(0);

        // No share hook: safely ignored.
        viewer.ShareCommand.Execute(null);
        Assert.Empty(host.Shared);

        host.CanShare = true;
        viewer.ShareCommand.Execute(null);
        Assert.Equal(new[] { host.Items[0].FilePath }, host.Shared);

        // Editor is only offered when the host supports this item.
        viewer.OpenInEditorCommand.Execute(null);
        Assert.Empty(host.Edited);
        Assert.True(viewer.IsOpen);

        host.EditorAllowed = true;
        viewer.OpenInEditorCommand.Execute(null);
        Assert.Equal(new[] { host.Items[0].FilePath }, host.Edited);
        Assert.False(viewer.IsOpen, "Opening the editor leaves the viewer.");
    }

    [Fact]
    public void InfoSheet_TogglesAndClosesWhenPagingOrClosing()
    {
        var (viewer, _) = CreateViewer(2);
        viewer.OpenAt(0);

        Assert.False(viewer.IsInfoOpen);
        viewer.OpenInfoCommand.Execute(null);
        Assert.True(viewer.IsInfoOpen);

        viewer.NextCommand.Execute(null);
        Assert.False(viewer.IsInfoOpen);

        viewer.OpenInfoCommand.Execute(null);
        viewer.CloseCommand.Execute(null);
        Assert.False(viewer.IsInfoOpen);
        Assert.False(viewer.IsOpen);
    }

    [Fact]
    public void Zoom_WhenFitIsAboveTheUserZoomCap_ClampsWithoutThrowing()
    {
        var zoom = new PhotoViewerZoomState();
        // A 320px image in a 4000px viewport fits at 12.5x, above the shared 6x user-zoom cap.
        zoom.SetMetrics(4000, 4000, 320, 320);
        Assert.Equal(12.5, zoom.FitZoom, 3);
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);

        // The fit floor wins over the cap: these used to throw an inverted-range
        // ArgumentException from Math.Clamp.
        Assert.False(zoom.ApplyZoom(9.0, 2000, 2000));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);

        Assert.False(zoom.ToggleDoubleTap(2000, 2000));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);

        Assert.False(zoom.ApplyZoom(20.0, 2000, 2000));
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);

        // A pinch is clamped the same way and never throws either.
        Assert.True(zoom.BeginPinch(4000, 4000, 320, 320));
        Assert.True(zoom.ApplyPinch(2.0, 2000, 2000));
        zoom.EndPinch();
        Assert.Equal(zoom.FitZoom, zoom.Zoom, 3);
    }

    private static WriteableBitmap CreateBitmap(int width, int height)    {
        AvaloniaTestHost.EnsureInitialized();
        return new WriteableBitmap(
            new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
    }

    [Fact]
    public void ThumbnailCache_EvictsLeastRecentlyUsedEntriesOverTheBudget()
    {
        // 10x10 RGBA = 400 bytes per bitmap; a 800-byte budget holds two.
        using var cache = new ThumbnailCache(budgetBytes: 800);
        using var first = CreateBitmap(10, 10);
        using var second = CreateBitmap(10, 10);
        using var third = CreateBitmap(10, 10);

        cache.Add("a", first);
        cache.Add("b", second);
        Assert.Equal(2, cache.Count);
        Assert.Equal(800, cache.CurrentBytes);

        // Touch "a" so "b" becomes the least recently used entry.
        Assert.Same(first, cache.TryGet("a"));
        var evicted = cache.Add("c", third);

        var single = Assert.Single(evicted);
        Assert.Equal("b", single.Key);
        Assert.Same(second, single.Bitmap);
        Assert.Null(cache.TryGet("b"));
        Assert.Same(first, cache.TryGet("a"));
        Assert.Same(third, cache.TryGet("c"));
    }

    [Fact]
    public void ThumbnailCache_PinnedEntriesSurviveEvictionAndClearReturnsEverything()
    {
        using var cache = new ThumbnailCache(budgetBytes: 800);
        using var first = CreateBitmap(10, 10);
        using var second = CreateBitmap(10, 10);
        using var third = CreateBitmap(10, 10);

        cache.Add("a", first);
        cache.Add("b", second);
        cache.Pin("a");

        var evicted = cache.Add("c", third);
        var single = Assert.Single(evicted);
        Assert.Equal("b", single.Key);
        Assert.Same(first, cache.TryGet("a"));

        cache.Unpin("a");
        var cleared = cache.Clear();
        Assert.Equal(2, cleared.Count);
        Assert.Contains(first, cleared);
        Assert.Contains(third, cleared);
        Assert.Equal(0, cache.CurrentBytes);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void PhotoViewerView_ShouldBeFocusableAndRoutePagingKeys()
    {
        AvaloniaTestHost.EnsureInitialized();
        var (viewer, _) = CreateViewer(3);
        viewer.OpenAt(0);

        var view = new PhotoViewerView { DataContext = viewer };
        Assert.True(view.Focusable, "The viewer must be able to take keyboard focus when it opens.");

        var keyArgs = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right };
        view.RaiseEvent(keyArgs);

        Assert.True(keyArgs.Handled);
        Assert.Equal(1, viewer.Index);
    }
}
