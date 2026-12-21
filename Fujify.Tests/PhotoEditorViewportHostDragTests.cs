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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 3: the interactive drag routing on the editor view model. A
    /// finish-only control drag is drawn by the warm viewport host (no
    /// re-develop, no re-upload), a develop-affecting or gated change keeps
    /// the CPU draft and says why in the status, rapid changes keep one host
    /// request in flight with the latest edit, and the drag end forces one
    /// settle. The host runs on the fake ABI/engine, so this is headless and
    /// deterministic.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportHostDragTests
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

            public ManualResetEventSlim? RenderEntered;
            public ManualResetEventSlim? RenderGate;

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
                RenderEntered?.Set();
                RenderGate?.Wait(5000);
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
            public int PrepareCalls;
            public int ReadCalls;
            public float LastPreparedContrast;
            public float LastPreparedHalation;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                PrepareCalls++;
                LastPreparedContrast = edit.Contrast;
                LastPreparedHalation = edit.Film.HalationAmount;
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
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

        private sealed class DragVm : IDisposable
        {
            public required PhotoEditorViewModel Vm;
            public required GreyCardViewportHost Host;
            public required FakeApi Api;
            public required FakeEngine Engine;
            public required RecordingFakeSeam Seam;
            public required string Directory;

            public void Dispose()
            {
                try
                {
                    Vm.BeginInteractiveEdit();
                }
                catch { }
                Host.Dispose();
                try
                {
                    if (System.IO.Directory.Exists(Directory))
                    {
                        System.IO.Directory.Delete(Directory, recursive: true);
                    }
                }
                catch { }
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

        private static DragVm CreateDragVm()
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_host_drag_{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "a.NEF");
            File.WriteAllBytes(path, Array.Empty<byte>());

            var seam = new RecordingFakeSeam();
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                seam,
                catalogService: new PhotoCatalogService(
                    Path.Combine(directory, "editor-catalog.json"), persistToDisk: false));
            var item = new EditorPhotoItem(path);
            vm.Photos.Add(item);
            SetField(vm, "_selectedPhoto", item);

            var grey = new GreyCardOpenImage(
                IntPtr.Zero,
                new ImageMetadata(100, 80, 100, 80, false, 1, 0f, 5500f, 0f, false));
            SetField(vm, "_activeSeamDisplayImage", grey);
            SetField(vm, "_activeSeamFullImage", grey);
            SetField(vm, "_activePreviewOpenImage", grey);
            SetField(vm, "_activeFullOpenImage", grey);
            var display = TinyRaw(100, 80);
            var full = TinyRaw(160, 120);
            SetField(vm, "_activePreviewRaw", display);
            SetField(vm, "_activeDisplayRaw", display);
            SetField(vm, "_activeDecodedRaw", display);
            SetField(vm, "_activeFullRaw", full);
            SetField(vm, "_activeDecodedPath", path);
            SetField(vm, "_isFullResolutionPreview", false);

            var api = new FakeApi();
            var engine = new FakeEngine();
            var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu);
            SetField(vm, "_viewportHost", host);
            SetField(vm, "_viewportHostResolved", true);

            // Warm the fit viewport for the default edit, exactly as the
            // editor's first settle does, so the drag frame is a pure render.
            var warm = new ViewportHostRequest(
                IntPtr.Zero, $"{path}|0", 100, 80, item.EditParameters, 0f,
                100, 80, 1f, 50f, 40f, 0, ViewportHostRole.Fit, path);
            host.WarmInBackground(warm);
            host.WaitForWarmAsync().GetAwaiter().GetResult();

            return new DragVm
            {
                Vm = vm,
                Host = host,
                Api = api,
                Engine = engine,
                Seam = seam,
                Directory = directory
            };
        }

        private static async Task AwaitDragAsync(PhotoEditorViewModel vm)
        {
            Task? task = vm.HostDragTaskForTests;
            if (task != null)
            {
                await task.WaitAsync(TimeSpan.FromSeconds(10));
            }
        }

        [Fact]
        public async Task AFinishOnlyDragIsDrawnByTheWarmHostWithoutReDevelop()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            Assert.True(drag.Vm.HostDragActiveForTests);
            drag.Vm.Contrast = 20f;
            await AwaitDragAsync(drag.Vm);

            Assert.True(drag.Vm.HostDragUsedForTests);
            Assert.Null(drag.Vm.InteractiveCpuReasonForTests);
            Assert.Equal(1, drag.Engine.ReadCalls);
            Assert.Equal(1, drag.Api.SetSourceCalls);
            Assert.Equal(1, drag.Api.RenderCalls);
            Assert.Equal(20f, drag.Engine.LastPreparedContrast);
            Assert.NotNull(drag.Vm.PreviewBitmap);
            Assert.StartsWith("GPU:", drag.Vm.ViewportHostStatus);
            // The CPU draft did not run for this frame.
            Assert.False(await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft, TimeSpan.Zero));
        }

        [Fact]
        public async Task ADevelopAffectingDragStaysOnTheCpuDraftAndSaysWhy()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.Clarity = 20f;
            bool drafted = await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft &&
                    Math.Abs(record.Edit.Clarity - 20f) < 0.01f,
                TimeSpan.FromSeconds(10));

            Assert.True(drafted, "the develop-affecting drag never reached the CPU draft");
            Assert.False(drag.Vm.HostDragUsedForTests);
            Assert.Equal("develop-affecting control", drag.Vm.InteractiveCpuReasonForTests);
            Assert.Equal(0, drag.Api.RenderCalls);
            // The status names the CPU path; the previous GPU label is gone.
            Assert.StartsWith("CPU:", drag.Vm.ViewportHostStatus);
            Assert.DoesNotContain("GPU:", drag.Vm.ViewportHostStatus);
        }

        [Fact]
        public async Task AFilmDragIsDrawnByTheWarmHostWithoutReDevelop()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.FilmHalationAmount = 55f;
            await AwaitDragAsync(drag.Vm);

            Assert.True(drag.Vm.HostDragUsedForTests);
            Assert.Null(drag.Vm.InteractiveCpuReasonForTests);
            Assert.Equal(1, drag.Engine.ReadCalls);
            Assert.Equal(1, drag.Api.SetSourceCalls);
            Assert.Equal(1, drag.Api.RenderCalls);
            Assert.Equal(55f, drag.Engine.LastPreparedHalation);
            Assert.StartsWith("GPU:", drag.Vm.ViewportHostStatus);
            // The film is finish-only: the host drew it, the CPU draft did not.
            Assert.False(await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft, TimeSpan.Zero));
        }

        [Fact]
        public async Task AFilmDragStaysOnTheFullFilmCpuDraftWhenTheFilmPathIsCpu()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            string? before = Environment.GetEnvironmentVariable(
                ViewportFilmPath.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportFilmPath.EnvironmentVariable, "cpu");
                drag.Vm.BeginInteractiveEdit();
                drag.Vm.FilmHalationAmount = 55f;
                bool drafted = await drag.Seam.WaitForAsync(
                    record => record.Request.IsInteractiveDraft &&
                        Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f,
                    TimeSpan.FromSeconds(10));

                Assert.True(drafted, "the film drag never reached the CPU draft");
                Assert.False(drag.Vm.HostDragUsedForTests);
                Assert.Contains("film effects", drag.Vm.InteractiveCpuReasonForTests);
                Assert.Equal(0, drag.Api.RenderCalls);
                PreviewRecord draft = drag.Seam.Last(record =>
                    record.Request.IsInteractiveDraft &&
                    Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f);
                // The CPU draft carries the whole film, not a glow-less copy.
                Assert.Equal(55f, draft.Edit.Film.HalationAmount, 3);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportFilmPath.EnvironmentVariable, before);
            }
        }

        [Fact]
        public async Task AGatedFinishDragStaysOnTheCpuDraftAndSaysWhy()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.DynamicRange = DynamicRangeChoice.Dr400;
            bool drafted = await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft, TimeSpan.FromSeconds(10));

            Assert.True(drafted, "the gated finish drag never reached the CPU draft");
            Assert.False(drag.Vm.HostDragUsedForTests);
            Assert.Contains("dynamic-range shoulder", drag.Vm.InteractiveCpuReasonForTests);
            Assert.Equal(0, drag.Api.RenderCalls);
            Assert.StartsWith("CPU:", drag.Vm.ViewportHostStatus);
        }

        [Fact]
        public async Task RapidEditsKeepOneHostRequestInFlightWithTheLatestEdit()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            drag.Api.RenderEntered = new ManualResetEventSlim(false);
            drag.Api.RenderGate = new ManualResetEventSlim(false);

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.Contrast = 10f;
            Assert.True(drag.Api.RenderEntered.Wait(TimeSpan.FromSeconds(10)),
                "the first host drag frame did not start");
            drag.Vm.Contrast = 20f;
            drag.Vm.Contrast = 30f;
            Assert.Equal(1, drag.Api.RenderCalls);

            drag.Api.RenderGate.Set();
            await AwaitDragAsync(drag.Vm);

            // The in-flight frame plus one frame for the newest edit; the
            // intermediate edit was replaced, not queued.
            Assert.Equal(2, drag.Api.RenderCalls);
            Assert.Equal(1, drag.Engine.ReadCalls);
            Assert.Equal(1, drag.Api.SetSourceCalls);
            Assert.Equal(30f, drag.Engine.LastPreparedContrast);
        }

        [Fact]
        public async Task AZoomedHostDragFrameSetsTheClampedRoiRectBeforeItsBitmap()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            // The full-resolution display image is the 160x120 source the ROI
            // coordinates are clamped to.
            SetField(drag.Vm, "_activeSeamFullImage", new GreyCardOpenImage(
                IntPtr.Zero,
                new ImageMetadata(160, 120, 160, 120, false, 1, 0f, 5500f, 0f, false)));
            drag.Vm.IsFitZoom = false;
            SetField(drag.Vm, "_isFullResolutionPreview", true);
            // Deliberately past the source edges: the frame must carry the
            // clamped rect, not the raw one.
            SetField(drag.Vm, "_roiPxX", -20);
            SetField(drag.Vm, "_roiPxY", 100);
            SetField(drag.Vm, "_roiPxW", 80);
            SetField(drag.Vm, "_roiPxH", 80);

            // Warm the ROI viewport for the full-resolution display source.
            string path = drag.Vm.SelectedPhoto!.FilePath;
            var warm = new ViewportHostRequest(
                IntPtr.Zero, $"{path}|0", 160, 120, drag.Vm.SelectedPhoto.EditParameters,
                0f, 160, 120, 1f, 80f, 60f, 0, ViewportHostRole.Roi, path);
            drag.Host.WarmInBackground(warm);
            await drag.Host.WaitForWarmAsync();

            (double X, double Y, double Width, double Height)? rectWhenBitmapPosted = null;
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.RoiPreviewBitmap) &&
                    drag.Vm.RoiPreviewBitmap != null)
                {
                    rectWhenBitmapPosted = (
                        drag.Vm.RoiLeft, drag.Vm.RoiTop,
                        drag.Vm.RoiWidth, drag.Vm.RoiHeight);
                }
            }

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.PropertyChanged += OnChanged;
            try
            {
                drag.Vm.Contrast = 20f;
                await AwaitDragAsync(drag.Vm);
            }
            finally
            {
                drag.Vm.PropertyChanged -= OnChanged;
            }

            // x0 = clamp(-20, 0, 159) = 0, y0 = clamp(100, 0, 119) = 100,
            // w = clamp(80, 1, 160) = 80, h = clamp(80, 1, 120 - 100) = 20.
            Assert.Equal((0, 100, 80, 20), drag.Vm.LastHostDragRoiForTests!.Value);
            Assert.Equal(0d, drag.Vm.RoiLeft);
            Assert.Equal(100d, drag.Vm.RoiTop);
            Assert.Equal(80d, drag.Vm.RoiWidth);
            Assert.Equal(20d, drag.Vm.RoiHeight);
            // The rect was already set when the bitmap notification fired.
            Assert.Equal((0d, 100d, 80d, 20d), rectWhenBitmapPosted!.Value);
            Assert.NotNull(drag.Vm.RoiPreviewBitmap);
            Assert.Equal(1, drag.Api.RenderCalls);
        }

        [Fact]
        public async Task TheDragKeepsOneSettleAndTheDragEndForcesTheFinalOne()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.Contrast = 10f;
            var firstSettle = (CancellationTokenSource?)GetField(drag.Vm, "_settleRefineCts");
            Assert.NotNull(firstSettle);
            drag.Vm.Contrast = 20f;
            var secondSettle = (CancellationTokenSource?)GetField(drag.Vm, "_settleRefineCts");
            Assert.NotNull(secondSettle);
            Assert.NotSame(firstSettle, secondSettle);
            Assert.True(firstSettle!.IsCancellationRequested);

            await AwaitDragAsync(drag.Vm);
            Assert.False((bool)GetField(drag.Vm, "_interactiveNeedsFullSettle")!);

            drag.Vm.EndInteractiveEdit();
            var endSettle = (CancellationTokenSource?)GetField(drag.Vm, "_settleRefineCts");
            Assert.NotNull(endSettle);
            Assert.False(endSettle!.IsCancellationRequested);
            Assert.NotSame(secondSettle, endSettle);
        }

        [Theory]
        [InlineData("crop", "crop active")]
        [InlineData("geometry", "geometry active")]
        [InlineData("suspended", "host suspended for the test")]
        [InlineData("no-image", "no open image")]
        [InlineData("full-resolution-fit", "full-resolution fit uses CPU")]
        public async Task DragGatesKeepTheCpuDraft(string gate, string expectedReason)
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            switch (gate)
            {
                case "geometry":
                    drag.Vm.SelectedPhoto!.EditParameters.StraightenAngleDeg = 2f;
                    break;
                case "full-resolution-fit":
                    SetField(drag.Vm, "_activePreviewRaw", GetField(drag.Vm, "_activeFullRaw"));
                    break;
            }
            drag.Vm.BeginInteractiveEdit();
            switch (gate)
            {
                case "crop":
                    SetField(drag.Vm, "_isCropMode", true);
                    break;
                case "suspended":
                    drag.Vm.SuspendViewportHost("host suspended for the test");
                    break;
                case "no-image":
                    SetField(drag.Vm, "_activeSeamDisplayImage", null);
                    break;
            }

            var tryRoute = typeof(PhotoEditorViewModel).GetMethod(
                "TryScheduleHostDragFrame", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(
                    nameof(PhotoEditorViewModel), "TryScheduleHostDragFrame");
            bool routed = (bool)tryRoute.Invoke(drag.Vm, null)!;

            Assert.False(routed);
            Assert.False(drag.Vm.HostDragUsedForTests);
            Assert.Contains(expectedReason, drag.Vm.InteractiveCpuReasonForTests);
            Assert.Equal(0, drag.Api.RenderCalls);
            await AwaitDragAsync(drag.Vm);
        }

        [Fact]
        public void TheScopeUpdateIsCappedDuringTheDragAndExactAtSettle()
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_scope_{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            try
            {
                var vm = new PhotoEditorViewModel(
                    new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                    catalogService: new PhotoCatalogService(
                        Path.Combine(directory, "editor-catalog.json"), persistToDisk: false));
                var first = new RenderedPhotoResult(
                    4, 4, new byte[64], new int[256], new int[256], new int[256], new int[256]);
                var second = new RenderedPhotoResult(
                    4, 4, new byte[64], new int[256], new int[256], new int[256], new int[256]);

                // The histogram scope reads the bins, so the view model keeps
                // no pixels for it; a picture scope keeps its own copy of the
                // frame (the host reuses the frame buffer).
                vm.ScopeMode = ScopeKind.Waveform;
                SetField(vm, "_lastInteractiveScopeTicks", Environment.TickCount64);
                vm.UpdateScopeSourceThrottled(first, interactive: true);
                Assert.Null(GetField(vm, "_lastScopeBgra"));

                SetField(vm, "_lastInteractiveScopeTicks", Environment.TickCount64 - 1000);
                vm.UpdateScopeSourceThrottled(first, interactive: true);
                Assert.Equal(first.BgraBytes, (byte[])GetField(vm, "_lastScopeBgra")!);

                SetField(vm, "_lastInteractiveScopeTicks", Environment.TickCount64);
                vm.UpdateScopeSourceThrottled(second, interactive: false);
                Assert.Equal(second.BgraBytes, (byte[])GetField(vm, "_lastScopeBgra")!);

                Assert.InRange(PhotoEditorViewModel.InteractiveScopeIntervalMs, 50, 200);
            }
            finally
            {
                try
                {
                    System.IO.Directory.Delete(directory, recursive: true);
                }
                catch { }
            }
        }
    }
}
