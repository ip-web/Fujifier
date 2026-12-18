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
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Models;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 4: the idle warm in the editor view model, driven through its
    /// deterministic entry (<see cref="PhotoEditorViewModel.WarmViewportSlotsAtIdleForTestsAsync"/>)
    /// instead of the quiet-period timer. The host runs on the fake ABI and
    /// engine, so warming, caching and the skip rules are asserted without a
    /// GPU, a clock or a sleep.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportIdleWarmTests
    {
        private static GreyCardNative.GreyCardViewportPlan Plan() =>
            new(GreyCardNative.GreyCardViewportMode.SinglePass, 100, 80, 1600, 1280,
                GreyCardNative.GreyCardViewportIntermediate.None, 0UL, "test reason");

        private sealed class FakeApi : IGreyCardViewportApi
        {
            public GreyCardNative.GreyCardViewportAdapter? Adapter =
                new(true, "Fake GPU", GreyCardNative.GreyCardViewportBackend.Vulkan,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    16384, 2048, 1UL << 30, 8, 8, 65536,
                    true, true, true, true, true, true);

            public int CreateCalls;
            public int DestroyCalls;
            public int SetSourceCalls;
            public int RenderCalls;
            public int LastTargetWidth;
            public int LastTargetHeight;

            private int _nextHandle = 100;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() => Adapter;

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) => Plan();

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                error = string.Empty;
                viewport = (IntPtr)Interlocked.Increment(ref _nextHandle);
                return GreyCardNative.Ok;
            }

            public void Destroy(IntPtr viewport) => DestroyCalls++;

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                error = string.Empty;
                return true;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                LastTargetWidth = targetWidth;
                LastTargetHeight = targetHeight;
                error = string.Empty;
                return true;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                RenderCalls++;
                width = LastTargetWidth;
                height = LastTargetHeight;
                error = string.Empty;
                return GreyCardNative.Ok;
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;
            public int ReadCalls;
            public int PrepareCalls;
            public ManualResetEventSlim? ReadEntered;
            public ManualResetEventSlim? ReadGate;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect) =>
                PrepareCalls++;

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                ReadEntered?.Set();
                ReadGate?.Wait(5000);
                width = Math.Max(1, displayWidth);
                height = Math.Max(1, displayHeight);
                error = null;
                return new float[width * height * 3];
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes)
            {
                PrepareEdit(edit, baseLiftEv, frameAspect);
                if (!api.SetView(viewport, targetWidth, targetHeight, zoom, centerX, centerY,
                        out string viewError))
                {
                    return new ViewportFrameOutcome(GreyCardNative.Ok, 0, 0, viewError, true);
                }
                int code = api.Render(viewport, Handle, rgba, out int width, out int height,
                    readbackBytes, out string renderError);
                return new ViewportFrameOutcome(code, width, height, renderError, false);
            }
        }

        /// <summary>Preview-only seam: the host is injected directly, the
        /// seam only answers renders that a scheduled settle may start.</summary>
        private sealed class FakeSeam : IRenderEngine
        {
            private RawEditParameters _edit = new();

            public RenderEngineKind Kind { get; } = RenderEngineKind.GreyCard;

            public RenderEngineCapabilities Capabilities { get; } = new(
                RenderEngineKind.GreyCard,
                IsAvailable: true,
                SupportsRoi: true,
                SupportsDraft: false,
                SupportsCompare: true,
                SupportsMaskOverlay: false,
                SupportsScopes: false,
                SupportsExport: false,
                FallbackReason: null,
                SupportsPreview: true);

            public Task<IOpenImage> OpenAsync(
                string path, RenderOpenOptions? options = null, CancellationToken ct = default) =>
                Task.FromResult<IOpenImage>(new GreyCardOpenImage(
                    IntPtr.Zero,
                    new ImageMetadata(100, 80, 100, 80, false, 1, 0f, 5500f, 0f, false)));

            public void SetEdit(RawEditParameters edit) => _edit = edit;
            public RawEditParameters GetEdit() => _edit;

            public Task<float> ComputeBaseLiftAsync(
                string rawPath, IOpenImage image, int fujiDevelopmentDr,
                CancellationToken ct = default) => Task.FromResult(0f);

            public Task<PreviewFrame> RenderPreviewAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default)
            {
                var histogram = new HistogramData(
                    new int[256], new int[256], new int[256], new int[256]);
                return Task.FromResult(
                    new PreviewFrame(new byte[64], 4, 4, 16, 0, 0, 4, 4, 1.0, histogram));
            }

            public Task<(int Width, int Height)> GetPreviewSizeAsync(
                IOpenImage image, RawEditParameters edit, bool useFullResolution,
                bool applyCrop, CancellationToken ct = default) => Task.FromResult((8, 8));

            public Task<LinearPreviewFrame?> RenderDisplayLinearAsync(
                IOpenImage image, RawEditParameters edit, float baseLiftEv,
                float asShotKelvin, float asShotTint, RenderPreviewRequest request,
                CancellationToken ct = default) => Task.FromResult<LinearPreviewFrame?>(null);

            public Task ExportAsync(
                string rawPath, string outputPath, RawEditParameters edit,
                PhotoExportSettings settings, int fujiDevelopmentDr = 100,
                float? overrideBaseLiftEv = null, IProgress<RenderProgress>? progress = null,
                CancellationToken ct = default) => Task.CompletedTask;

            public Task<ScopeData?> ComputeScopesAsync(
                byte[] bgra, int width, int height, ScopeKind kind,
                int outWidth, int outHeight, CancellationToken ct = default) =>
                Task.FromResult<ScopeData?>(null);

            public void Cancel() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class IdleVm : IDisposable
        {
            public required PhotoEditorViewModel Vm;
            public required GreyCardViewportHost Host;
            public required FakeApi Api;
            public required FakeEngine Engine;
            public required EditorPhotoItem Item;
            public required string Directory;

            public void Dispose()
            {
                try
                {
                    Vm.DisposeViewportHost();
                }
                catch
                {
                }
                try
                {
                    if (System.IO.Directory.Exists(Directory))
                    {
                        System.IO.Directory.Delete(Directory, recursive: true);
                    }
                }
                catch
                {
                }
            }
        }

        private static void EnsureAvalonia()
        {
            AvaloniaTestHost.EnsureInitialized();
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private static void SetField(object target, string name, object? value) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(target, value);

        private static object? GetField(object target, string name) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(target);

        private static DecodedLinearRaw TinyRaw(int width, int height) =>
            new(
                new float[width * height * 3],
                width,
                height,
                new[] { 1f, 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f,
                1,
                false);

        /// <summary>The editor with a real host over the fake ABI/engine. The
        /// zoomed state is written directly so no view-driven render starts.</summary>
        private static IdleVm CreateVm(bool zoomed = false)
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_idle_warm_{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "a.NEF");
            File.WriteAllBytes(path, Array.Empty<byte>());

            var seam = new FakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                seam,
                catalogService: new PhotoCatalogService(
                    Path.Combine(directory, "editor-catalog.json"), persistToDisk: false));
            var item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_viewportPhysW", 1600);
            SetField(vm, "_viewportPhysH", 1000);

            var display = new GreyCardOpenImage(
                IntPtr.Zero,
                new ImageMetadata(100, 80, 100, 80, false, 1, 0f, 5500f, 0f, false));
            var full = new GreyCardOpenImage(
                IntPtr.Zero,
                new ImageMetadata(160, 120, 160, 120, false, 1, 0f, 5500f, 0f, false));
            SetField(vm, "_activeSeamDisplayImage", display);
            SetField(vm, "_activeSeamFullImage", full);
            SetField(vm, "_activePreviewOpenImage", display);
            SetField(vm, "_activeFullOpenImage", full);
            SetField(vm, "_activeFullRaw", TinyRaw(160, 120));
            SetField(vm, "_activeDisplayRaw", TinyRaw(100, 80));
            SetField(vm, "_activePreviewRaw", TinyRaw(100, 80));
            SetField(vm, "_activeDecodedRaw", TinyRaw(100, 80));
            SetField(vm, "_isFullResolutionPreview", true);
            SetField(vm, "_isFitZoom", !zoomed);
            SetField(vm, "_roiPxX", 30);
            SetField(vm, "_roiPxY", 20);
            SetField(vm, "_roiPxW", 100);
            SetField(vm, "_roiPxH", 80);

            var api = new FakeApi();
            var engine = new FakeEngine();
            var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                sourceCache: vm.ViewportSourceCacheForTests);
            SetField(vm, "_viewportHost", host);
            SetField(vm, "_viewportHostResolved", true);

            return new IdleVm
            {
                Vm = vm,
                Host = host,
                Api = api,
                Engine = engine,
                Item = item,
                Directory = directory
            };
        }

        [Fact]
        public async Task TheIdleWarmWarmsBothSlotsAndCachesTheFitFrameWhileZoomed()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();

            Assert.Equal(1, idle.Vm.IdleWarmRunsForTests);
            Assert.Equal(0, idle.Vm.IdleWarmSkipsForTests);
            Assert.True(idle.Host.IsViewportWarm(ViewportHostRole.Fit), "the fit slot was not warmed");
            Assert.True(idle.Host.IsViewportWarm(ViewportHostRole.Roi), "the ROI slot was not warmed");
            Assert.True(idle.Vm.IsFitFrameCacheValidForTests, "the fit frame was not cached for the current edit");
            Assert.NotNull(idle.Vm.FitFrameBitmapForTests);
            Assert.Equal(2, idle.Api.CreateCalls);
            Assert.Equal(2, idle.Api.SetSourceCalls);
        }

        [Fact]
        public async Task TheIdleWarmIsSkippedWhileASliderDragIsActive()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();
            idle.Vm.BeginInteractiveEdit();

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();

            Assert.Equal(0, idle.Vm.IdleWarmRunsForTests);
            Assert.Equal(1, idle.Vm.IdleWarmSkipsForTests);
            Assert.Equal(0, idle.Api.SetSourceCalls);
            Assert.False(idle.Host.IsViewportWarm(ViewportHostRole.Fit));
        }

        [Fact]
        public async Task TheIdleWarmKeepsTheNeighbourSourcesResident()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);
            EditorPhotoItem previous = new(Path.Combine(idle.Directory, "prev.NEF"));
            EditorPhotoItem next = new(Path.Combine(idle.Directory, "next.NEF"));
            idle.Vm.Photos.Insert(0, previous);
            idle.Vm.Photos.Add(next);
            ViewportSourceCache cache = idle.Vm.ViewportSourceCacheForTests;
            cache.BudgetBytes = 1024 * 1024;
            foreach (EditorPhotoItem item in new[] { previous, next })
            {
                Assert.True(cache.Store(
                    ViewportSourceCache.KeyFor(item.FilePath, 10, 8, 0f, "develop"),
                    item.FilePath, new float[10 * 8 * 3], 10, 8));
            }

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();

            // The previous and the next image are the neighbours of the
            // selection: their sources are the ones kept.
            Assert.Equal(2, idle.Vm.NeighborPrefetchTouchesForTests);
        }

        [Fact]
        public async Task ACancelledWarmNeverTouchesTheNeighbourSources()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);
            EditorPhotoItem next = new(Path.Combine(idle.Directory, "next.NEF"));
            idle.Vm.Photos.Add(next);
            ViewportSourceCache cache = idle.Vm.ViewportSourceCacheForTests;
            cache.BudgetBytes = 1024 * 1024;
            Assert.True(cache.Store(
                ViewportSourceCache.KeyFor(next.FilePath, 10, 8, 0f, "develop"),
                next.FilePath, new float[10 * 8 * 3], 10, 8));

            idle.Engine.ReadEntered = new ManualResetEventSlim(false);
            idle.Engine.ReadGate = new ManualResetEventSlim(false);
            using var cts = new CancellationTokenSource();
            Task warm = idle.Vm.WarmViewportSlotsAtIdleForTestsAsync(cts.Token);
            Assert.True(idle.Engine.ReadEntered.Wait(5000), "the warm develop did not start");
            cts.Cancel();
            idle.Engine.ReadGate.Set();
            await warm.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(0, idle.Vm.NeighborPrefetchTouchesForTests);
        }

        [Fact]
        public async Task AnInteractionDuringTheWarmStopsTheNeighbourRetentionImmediately()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);
            EditorPhotoItem next = new(Path.Combine(idle.Directory, "next.NEF"));
            idle.Vm.Photos.Add(next);
            ViewportSourceCache cache = idle.Vm.ViewportSourceCacheForTests;
            cache.BudgetBytes = 1024 * 1024;
            string neighborKey = ViewportSourceCache.KeyFor(
                next.FilePath, 10, 8, 0f, "develop");
            Assert.True(cache.Store(
                neighborKey, next.FilePath, new float[10 * 8 * 3], 10, 8));
            long neighborStamp = cache.SnapshotForTests()
                .Single(entry => entry.Key == neighborKey).LastUsed;

            idle.Engine.ReadEntered = new ManualResetEventSlim(false);
            idle.Engine.ReadGate = new ManualResetEventSlim(false);
            int warmEpoch = idle.Host.WarmEpoch;
            Task warm = idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();
            Assert.True(idle.Engine.ReadEntered.Wait(5000), "the warm develop did not start");

            // A slider drag is an interaction: it cancels the warm token and
            // the host warm at once instead of waiting for the develop.
            idle.Vm.BeginInteractiveEdit();
            Assert.True(
                idle.Host.WarmEpoch > warmEpoch,
                "the interaction did not cancel the host warm");

            idle.Engine.ReadGate.Set();
            await warm.WaitAsync(TimeSpan.FromSeconds(10));

            // The drag state refuses the retention, and the neighbour source
            // was neither touched nor evicted.
            Assert.Equal(0, idle.Vm.NeighborPrefetchTouchesForTests);
            Assert.Contains(
                cache.SnapshotForTests(),
                entry => entry.Key == neighborKey && entry.LastUsed == neighborStamp);
        }

        [Fact]
        public async Task TheIdleWarmIsSkippedWhileTheHostIsSuspended()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();
            idle.Vm.SuspendViewportHost();

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();

            Assert.Equal(0, idle.Vm.IdleWarmRunsForTests);
            Assert.Equal(1, idle.Vm.IdleWarmSkipsForTests);
            Assert.Equal(0, idle.Api.SetSourceCalls);
        }

        [Fact]
        public async Task TheIdleWarmIsSkippedWithoutAPhoto()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();
            SetField(idle.Vm, "_selectedPhoto", null);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();

            Assert.Equal(0, idle.Vm.IdleWarmRunsForTests);
            Assert.Equal(1, idle.Vm.IdleWarmSkipsForTests);
            Assert.Equal(0, idle.Api.SetSourceCalls);
        }

        [Fact]
        public void RepeatedPansKeepOneQuietTimerInsteadOfOneTaskPerMove()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();

            idle.Vm.SetViewportRoi(10, 10, 60, 40);
            Assert.True(idle.Vm.IsIdleWarmPendingForTests);
            Task? first = idle.Vm.IdleWarmTaskForTests;
            Assert.NotNull(first);

            idle.Vm.SetViewportRoi(12, 12, 60, 40);
            Assert.True(idle.Vm.IsIdleWarmPendingForTests);
            Assert.Same(first, idle.Vm.IdleWarmTaskForTests);

            // A pan that does not change the ROI is not activity at all.
            idle.Vm.SetViewportRoi(12, 12, 60, 40);
            Assert.Same(first, idle.Vm.IdleWarmTaskForTests);
        }

        [Fact]
        public async Task AnEditCancelsTheQuietTimerAndStartsANewQuietPeriod()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();

            idle.Vm.SetViewportRoi(10, 10, 60, 40);
            Task? first = idle.Vm.IdleWarmTaskForTests;
            Assert.NotNull(first);

            idle.Vm.Contrast = 5f;
            Task? second = idle.Vm.IdleWarmTaskForTests;
            Assert.NotSame(first, second);
            Assert.True(idle.Vm.IsIdleWarmPendingForTests);

            // The superseded timer is cancelled, so it finishes at once
            // instead of warming the stale edit.
            await first!.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [Fact]
        public async Task AFinishOnlyEditInvalidatesTheCachedFitFrameAndTheNextWarmReplacesIt()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();
            Assert.True(idle.Vm.IsFitFrameCacheValidForTests);
            string? firstKey = idle.Vm.FitFrameKeyForTests;
            WriteableBitmap? firstBitmap = idle.Vm.FitFrameBitmapForTests;
            Assert.NotNull(firstBitmap);

            // A finish-only field is part of the fit frame identity even
            // though it does not invalidate the developed source.
            idle.Item.EditParameters.Contrast = 7f;
            Assert.False(idle.Vm.IsFitFrameCacheValidForTests);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();
            Assert.True(idle.Vm.IsFitFrameCacheValidForTests);
            Assert.NotEqual(firstKey, idle.Vm.FitFrameKeyForTests);
            Assert.NotSame(firstBitmap, idle.Vm.FitFrameBitmapForTests);
        }

        [Fact]
        public async Task AZoomOutShowsTheCachedFitFrameWithoutRenderingAgain()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();
            WriteableBitmap? cached = idle.Vm.FitFrameBitmapForTests;
            Assert.NotNull(cached);
            int renders = idle.Api.RenderCalls;

            // The real user path, not a direct property write.
            idle.Vm.ZoomFitCommand.Execute(null);

            Assert.Same(cached, idle.Vm.PreviewBitmap);
            Assert.Equal(renders, idle.Api.RenderCalls);
        }

        [Fact]
        public void BeginInteractiveEditCancelsThePendingIdleWarm()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();

            idle.Vm.Contrast = 5f;
            Assert.True(idle.Vm.IsIdleWarmPendingForTests);

            idle.Vm.BeginInteractiveEdit();

            Assert.False(idle.Vm.IsIdleWarmPendingForTests);
        }

        [Fact]
        public void SuspendingTheHostCancelsThePendingIdleWarm()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm();

            idle.Vm.SetViewportRoi(10, 10, 60, 40);
            Assert.True(idle.Vm.IsIdleWarmPendingForTests);

            idle.Vm.SuspendViewportHost();

            Assert.False(idle.Vm.IsIdleWarmPendingForTests);
        }

        [Fact]
        public async Task ADisplayStateChangeInvalidatesTheCachedFitFrameAndReturningRestoresIt()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var idle = CreateVm(zoomed: true);

            await idle.Vm.WarmViewportSlotsAtIdleForTestsAsync();
            Assert.True(idle.Vm.IsFitFrameCacheValidForTests);
            WriteableBitmap? cached = idle.Vm.FitFrameBitmapForTests;
            Assert.NotNull(cached);
            Assert.Equal(MaskOverlayStyle.Tint, idle.Vm.MaskOverlayStyleMode);

            // No render may replace the cache while this test asserts what the
            // zoom-out apply does with the cache that exists now.
            SetField(idle.Vm, "_suppressRender", true);

            // A different overlay style draws a different bitmap for the same
            // edit, so the cached frame must not be applied on zoom-out.
            idle.Vm.MaskOverlayStyleMode = MaskOverlayStyle.TintOnBw;
            Assert.False(idle.Vm.IsFitFrameCacheValidForTests);
            idle.Vm.ZoomFitCommand.Execute(null);
            Assert.True(idle.Vm.IsFitZoom);
            Assert.NotSame(cached, idle.Vm.PreviewBitmap);

            // Returning to the drawn state makes the very same frame valid
            // again: the key is a state identity, not a one-way invalidation.
            SetField(idle.Vm, "_isFitZoom", false);
            idle.Vm.MaskOverlayStyleMode = MaskOverlayStyle.Tint;
            Assert.True(idle.Vm.IsFitFrameCacheValidForTests);
            idle.Vm.ZoomFitCommand.Execute(null);
            Assert.True(idle.Vm.IsFitZoom);
            Assert.Same(cached, idle.Vm.PreviewBitmap);
        }
    }
}
