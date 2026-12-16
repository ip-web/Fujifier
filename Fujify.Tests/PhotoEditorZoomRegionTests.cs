/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless regression for the zoom-regenerate latch: the view model must
    /// request a fresh region render whenever the visible region at the
    /// current zoom was last rendered for an older develop state or a
    /// different rectangle. Uses the existing fake-engine seam to count
    /// RenderPreviewRequest calls without a real render pipeline.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorZoomRegionTests
    {
        [Fact]
        public async Task ZoomIn_ZoomOut_ZoomIn_RequestsFreshRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.ZoomInCommand.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "first zoom-in should request a region render");
            int afterFirst = seam.RegionRenderCount;
            Assert.True(afterFirst >= 1);
            Assert.True(seam.LastRegionRequest.UseFullResolution);
            Assert.Equal(16, seam.LastRegionRequest.RoiW);

            vm.ZoomOutCommand.Execute(null);
            vm.ZoomInCommand.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "second zoom-in should request a region render");
            Assert.True(seam.RegionRenderCount > afterFirst, "zoom-out then zoom-in must not reuse a stale region");
        }

        [Fact]
        public async Task ZoomIn_ZoomOut_Edit_ZoomIn_RequestsFreshRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.ZoomInCommand.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "first zoom-in should request a region render");

            vm.ZoomOutCommand.Execute(null);
            vm.ExposureEv = 0.5f;
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "edit while zoomed out should request a region render");
            int afterEdit = seam.RegionRenderCount;

            vm.ZoomInCommand.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom-in after edit should request a fresh region render");
            Assert.True(seam.RegionRenderCount > afterEdit, "zoom-in after an edit must not reuse the pre-edit region");
        }

        [Fact]
        public async Task ThreeZoomCycles_EachRequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            for (int cycle = 0; cycle < 3; cycle++)
            {
                vm.ZoomInCommand.Execute(null);
                Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), $"zoom cycle {cycle} should request a region render");
                vm.ZoomOutCommand.Execute(null);
            }
        }

        [Fact]
        public async Task Zoom100_FromFit_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% from fit should request a region render");
            Assert.True(seam.RegionRenderCount >= 1);
        }

        [Fact]
        public async Task SetCustomZoom_SameScale_DoesNotRequestRedundantRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)),
                "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;
            object? refreshBefore = GetField(vm, "_zoomRoiRefreshCts");
            Assert.NotNull(refreshBefore);

            vm.SetCustomZoom(1.0);

            // A same-scale zoom must not schedule another debounced region refresh.
            Assert.Same(refreshBefore, GetField(vm, "_zoomRoiRefreshCts"));
            Assert.Equal(afterZoom, seam.RegionRenderCount);
        }

        [Fact]
        public async Task ScaleZoomWithoutJump_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;

            vm.ScaleZoomWithoutJump(0.8);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "resize/gesture zoom should request a region render");
            Assert.True(seam.RegionRenderCount > afterZoom, "a change of zoom scale must not reuse the previous region");
        }

        [Fact]
        public async Task EditWhileZoomedIn_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;

            vm.ExposureEv = 0.5f;
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "edit while zoomed in should request a region render");
            Assert.True(seam.RegionRenderCount > afterZoom, "an edit must not reuse the pre-edit region");
        }

        [Fact]
        public async Task PanWhileZoomedIn_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;

            vm.SetViewportRoi(2, 2, 16, 16);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "a pan while zoomed in should request a region render");
            Assert.True(seam.RegionRenderCount > afterZoom, "a pan must not reuse the previous region");
        }

        [Fact]
        public async Task ThreeZoomCycles_EachWithEdit_RequestRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            for (int cycle = 0; cycle < 3; cycle++)
            {
                int beforeZoom = seam.RegionRenderCount;
                vm.Zoom100Command.Execute(null);
                Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), $"zoom cycle {cycle} should request a region render");
                Assert.True(seam.RegionRenderCount > beforeZoom);

                int beforeEdit = seam.RegionRenderCount;
                vm.ExposureEv = 0.5f * (cycle + 1);
                Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), $"edit cycle {cycle} should request a region render");
                Assert.True(seam.RegionRenderCount > beforeEdit);

                vm.ZoomOutCommand.Execute(null);
            }
        }

        [Fact]
        public async Task CropApplyCancel_ThenZoomIn_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;

            vm.IsCropMode = true;
            vm.IsCropMode = false;

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom-in after crop apply and cancel should request a region render");
            Assert.True(seam.RegionRenderCount > afterZoom, "a crop apply and cancel must not reuse the previous region");
        }

        [Fact]
        public async Task StraightenWhileZoomedIn_RequestsRegion()
        {
            var vm = CreateVm(out var seam, PathWithExtension(), out _);
            vm.SetViewportRoi(0, 0, 16, 16);

            vm.Zoom100Command.Execute(null);
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "zoom to 100% should request a region render");
            int afterZoom = seam.RegionRenderCount;

            vm.StraightenAngleDeg = 5f;
            Assert.True(await seam.WaitForRegionAsync(TimeSpan.FromSeconds(5)), "straighten while zoomed in should request a region render");
            Assert.True(seam.RegionRenderCount > afterZoom, "a straighten edit must not reuse the previous region");
        }

        private static string PathWithExtension() =>
            Path.Combine(Path.GetTempPath(), $"fujify_zoom_region_{Guid.NewGuid():N}.RAF");

        private static PhotoEditorViewModel CreateVm(out CountingFakeSeam seam, string path, out EditorPhotoItem item)
        {
            seam = new CountingFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(),
                new ThumbnailService(),
                new MetadataService(),
seam);

            item = new EditorPhotoItem(path);
            SetField(vm, "_selectedPhoto", item);

            var raw = TinyRaw();
            SetField(vm, "_activeFullRaw", raw);
            SetField(vm, "_activeDisplayRaw", raw);
            SetField(vm, "_activePreviewRaw", raw);
            SetField(vm, "_activeDecodedRaw", raw);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_activeSeamFullImage", new FakeOpenImage());
            SetField(vm, "_activeSeamDisplayImage", new FakeOpenImage());
            return vm;
        }

        private static void SetField(PhotoEditorViewModel vm, string name, object? value)
        {
            var field = typeof(PhotoEditorViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            field.SetValue(vm, value);
        }

        private static object? GetField(PhotoEditorViewModel vm, string name)
        {
            var field = typeof(PhotoEditorViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new MissingFieldException(name);
            return field.GetValue(vm);
        }

        private static DecodedLinearRaw TinyRaw() =>
            new(
                new float[64 * 64 * 3],
                64,
                64,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f,
                1,
                false);

        /// <summary>Preview-only seam that counts region render requests.</summary>
        private sealed class CountingFakeSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();
            private readonly object _regionSync = new();
            private TaskCompletionSource _regionChanged =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _consumedRegionRenderCount;
            private int _regionRenderCount;
            private RenderPreviewRequest _lastRegionRequest = new();

            public RenderPreviewRequest LastRegionRequest
            {
                get { lock (_regionSync) { return _lastRegionRequest; } }
            }
            public int TotalRenderCount => Volatile.Read(ref _totalRenderCount);
            public int RegionRenderCount => Volatile.Read(ref _regionRenderCount);
            private int _totalRenderCount;

            public RenderEngineKind Kind { get; } = RenderEngineKind.Fujify;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.Fujify,
                IsAvailable: true,
                SupportsRoi: true,
                SupportsDraft: false,
                SupportsCompare: false,
                SupportsMaskOverlay: false,
                SupportsScopes: false,
                SupportsExport: false,
                FallbackReason: null,
                SupportsPreview: true);

            public async Task<bool> WaitForRegionAsync(TimeSpan timeout)
            {
                using var cts = new CancellationTokenSource(timeout);
                try
                {
                    while (true)
                    {
                        Task changed;
                        lock (_regionSync)
                        {
                            if (_regionRenderCount > _consumedRegionRenderCount)
                            {
                                _consumedRegionRenderCount = _regionRenderCount;
                                return true;
                            }
                            changed = _regionChanged.Task;
                        }

                        await changed.WaitAsync(cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }

            public Task<IOpenImage> OpenAsync(string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new FakeOpenImage());

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(string rawPath, IOpenImage image, int fujiDevelopmentDr, CancellationToken ct = default) =>
                Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image,
                RawEditParameters edit,
                float baseLiftEv,
                float asShotKelvin,
                float asShotTint,
                RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                int w = Math.Max(1, request.RoiW);
                int h = Math.Max(1, request.RoiH);
                Interlocked.Increment(ref _totalRenderCount);
                if (request.HasRoi)
                {
                    lock (_regionSync)
                    {
                        _regionRenderCount++;
                        _lastRegionRequest = request;
                        var changed = _regionChanged;
                        _regionChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        changed.TrySetResult();
                    }
                }
                var hist = new HistogramData(new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(new PreviewFrame(new byte[w * h * 4], w, h, 32, 0, 0, w, h, 1.0, hist));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image,
                RawEditParameters edit,
                bool useFullResolution,
                bool applyCrop,
                bool applyStraighten,
                CancellationToken ct = default) =>
                Task.FromResult((8, 8));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image,
                RawEditParameters edit,
                float baseLiftEv,
                float asShotKelvin,
                float asShotTint,
                RenderPreviewRequest request,
                CancellationToken ct = default) =>
                Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath,
                string outputPath,
                RawEditParameters edit,
                PhotoExportSettings settings,
                int fujiDevelopmentDr = 100,
                float? overrideBaseLiftEv = null,
                IProgress<RenderProgress>? progress = null,
                CancellationToken ct = default) =>
                Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra,
                int width,
                int height,
                ScopeKind kind,
                int outWidth,
                int outHeight,
                CancellationToken ct = default) =>
                Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeOpenImage : IOpenImage
        {
            public int Width => 64;
            public int Height => 64;
            public ImageMetadata Metadata => new(64, 64, 64, 64, false, 0, 0f, 5500f, 0f, false);
            public void Dispose() { }
        }

        private sealed class NoopDialogService : IDialogService
        {
            public Task ShowMessageAsync(Window? owner, string title, string message, bool isSuccess = true) => Task.CompletedTask;
            public Task<bool> ShowConfirmationAsync(Window? owner, string title, string message, string? confirmText = null, string? cancelText = null) => Task.FromResult(false);
            public Task<FileConflictResolution> PromptFileConflictAsync(Window? owner, string destinationFilePath) => Task.FromResult(new FileConflictResolution(ConflictChoice.Skip));
            public Task<IReadOnlyList<string>> ShowOpenFileDialogAsync(Window? owner, string title, bool allowMultiple = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<IReadOnlyList<string>> ShowOpenFolderFilesDialogAsync(Window? owner, string title, IReadOnlyCollection<string>? supportedExtensions) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            public Task<string?> ShowFolderBrowserDialogAsync(Window? owner, string title) => Task.FromResult<string?>(null);
            public Task ShowPreferencesDialogAsync(Window? owner) => Task.CompletedTask;
            public Task ShowAboutDialogAsync(Window? owner) => Task.CompletedTask;
        }
    }
}
