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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 3: a live film drag on the GPU viewport. A halation, diffusion,
    /// tint or radius edit is finish-only, so while the host is up every
    /// interactive frame is drawn by it from the warm source: no re-develop,
    /// no re-upload and no CPU interactive draft. Rapid film edits keep one
    /// request in flight and draw the latest edit, the CPU draft (used only
    /// when the host cannot draw) carries the whole film, and the settle that
    /// follows the drag paints the final film. The host runs on the fake
    /// ABI/engine, so this is headless and deterministic.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportFilmDragTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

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

            private int _inFlight;
            private int _maxInFlight;

            public int MaxInFlight => Volatile.Read(ref _maxInFlight);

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

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width,
                out int height, long readbackBytes, out string error)
            {
                RenderCalls++;
                int inFlight = Interlocked.Increment(ref _inFlight);
                int seen = Volatile.Read(ref _maxInFlight);
                while (inFlight > seen &&
                    Interlocked.CompareExchange(ref _maxInFlight, inFlight, seen) != seen)
                {
                    seen = Volatile.Read(ref _maxInFlight);
                }
                try
                {
                    RenderEntered?.Set();
                    RenderGate?.Wait(Timeout);
                    width = LastTargetWidth;
                    height = LastTargetHeight;
                    error = string.Empty;
                    return GreyCardNative.Ok;
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            private readonly object _gate = new();
            private readonly List<RawEditParameters> _prepared = new();

            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;
            public int ReadCalls;

            /// <summary>Every edit the host asked the engine to draw, in
            /// render order (the warm's develop is cleared by the fixture).</summary>
            public RawEditParameters[] PreparedEdits
            {
                get { lock (_gate) return _prepared.ToArray(); }
            }

            public RawEditParameters LastPreparedEdit
            {
                get { lock (_gate) return _prepared[^1]; }
            }

            public void ClearPrepared()
            {
                lock (_gate) _prepared.Clear();
            }

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                lock (_gate) _prepared.Add(edit.Clone());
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
            public required GreyCardViewportHost? Host;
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
                Host?.Dispose();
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

        /// <summary>An editor with one selected photo and, unless
        /// <paramref name="withHost"/> is false, a warm fake viewport host. A
        /// call without the host leaves the host unresolved, so the view model
        /// cannot create one from the fake render seam: the CPU path.</summary>
        private static DragVm CreateDragVm(bool withHost = true)
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_film_drag_{Guid.NewGuid():N}");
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
            GreyCardViewportHost? host = null;
            if (withHost)
            {
                host = new GreyCardViewportHost(
                    api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu);
                SetField(vm, "_viewportHost", host);
                SetField(vm, "_viewportHostResolved", true);

                // Warm the fit viewport for the default edit, exactly as the
                // editor's first settle does, so a drag frame is a pure render.
                var warm = new ViewportHostRequest(
                    IntPtr.Zero, $"{path}|0", 100, 80, item.EditParameters, 0f,
                    100, 80, 1f, 50f, 40f, 0, ViewportHostRole.Fit, path);
                host.WarmInBackground(warm);
                host.WaitForWarmAsync().GetAwaiter().GetResult();
                engine.ClearPrepared();
            }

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
                await task.WaitAsync(Timeout);
            }
        }

        /// <summary>The presented bitmap is one the settle pool made, so the
        /// settle (not a drag frame) painted the visible frame.</summary>
        private static bool PresentedBySettle(PhotoEditorViewModel vm)
        {
            var pool = (WriteableBitmap?[])GetField(vm, "_settleWbPool")!;
            WriteableBitmap? preview = vm.PreviewBitmap;
            return preview != null && pool.Any(bitmap => ReferenceEquals(bitmap, preview));
        }

        /// <summary>One film control, the values a drag steps it through, how
        /// to read it back from the edit a render saw, and how to set it.</summary>
        private static (float[] Values, Func<RawEditParameters, float> Read,
            Action<PhotoEditorViewModel, float> Apply) FilmControl(string control) =>
            control switch
            {
                "halation-amount" => (
                    new[] { 20f, 40f, 60f },
                    edit => edit.Film.HalationAmount,
                    (vm, value) => vm.FilmHalationAmount = value),
                "diffusion-amount" => (
                    new[] { 15f, 30f, 45f },
                    edit => edit.Film.DiffusionAmount,
                    (vm, value) => vm.FilmDiffusionAmount = value),
                "halation-tint" => (
                    new[] { 120f, 240f, 300f },
                    edit => edit.Film.HalationTint,
                    (vm, value) => vm.FilmHalationTint = value),
                "diffusion-radius" => (
                    new[] { 70f, 80f, 90f },
                    edit => edit.Film.DiffusionRadius,
                    (vm, value) => vm.FilmDiffusionRadius = value),
                _ => throw new ArgumentOutOfRangeException(nameof(control), control, null)
            };

        [Theory]
        [InlineData("halation-amount")]
        [InlineData("diffusion-amount")]
        [InlineData("halation-tint")]
        [InlineData("diffusion-radius")]
        public async Task EveryFilmDragFrame_ShouldDrawOnTheWarmHostWithoutReDevelopOrUpload(
            string control)
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            var (values, read, apply) = FilmControl(control);

            drag.Vm.BeginInteractiveEdit();
            foreach (float value in values)
            {
                apply(drag.Vm, value);
                await AwaitDragAsync(drag.Vm);
            }

            // One host render per tick, all from the warm source: the single
            // develop and upload are the warm's, nothing was redone.
            Assert.Equal(values.Length, drag.Api.RenderCalls);
            Assert.Equal(1, drag.Engine.ReadCalls);
            Assert.Equal(1, drag.Api.SetSourceCalls);
            float[] drawn = drag.Engine.PreparedEdits.Select(read).ToArray();
            Assert.Equal(values.Length, drawn.Length);
            for (int i = 0; i < values.Length; i++)
            {
                Assert.Equal(values[i], drawn[i], 3);
            }

            Assert.True(drag.Vm.HostDragUsedForTests);
            Assert.Null(drag.Vm.InteractiveCpuReasonForTests);
            Assert.NotNull(drag.Vm.PreviewBitmap);
            Assert.StartsWith("GPU:", drag.Vm.ViewportHostStatus);
            // The CPU draft never ran: the host drew every frame.
            Assert.False(await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft, TimeSpan.Zero));
        }

        [Fact]
        public async Task RapidFilmEdits_ShouldKeepOneRequestInFlightAndDrawTheLatest()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            drag.Api.RenderEntered = new ManualResetEventSlim(false);
            drag.Api.RenderGate = new ManualResetEventSlim(false);

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.FilmHalationAmount = 10f;
            Assert.True(drag.Api.RenderEntered.Wait(Timeout),
                "the first film drag frame did not start");

            // Three newer edits while that frame is in flight: each only marks
            // the loop dirty, so no second request is submitted.
            drag.Vm.FilmHalationAmount = 20f;
            drag.Vm.FilmHalationAmount = 30f;
            drag.Vm.FilmHalationAmount = 40f;
            Assert.Equal(1, drag.Api.RenderCalls);
            Assert.Equal(1, drag.Api.MaxInFlight);

            drag.Api.RenderGate.Set();
            await AwaitDragAsync(drag.Vm);

            // The in-flight frame plus one for the newest edit: the
            // intermediate edits were replaced, not queued.
            Assert.Equal(2, drag.Api.RenderCalls);
            Assert.Equal(1, drag.Api.MaxInFlight);
            float[] drawn = drag.Engine.PreparedEdits
                .Select(edit => edit.Film.HalationAmount).ToArray();
            Assert.Equal(2, drawn.Length);
            Assert.Equal(10f, drawn[0], 3);
            Assert.Equal(40f, drawn[1], 3);
            Assert.True(drag.Vm.HostDragUsedForTests);
            Assert.False(await drag.Seam.WaitForAsync(
                record => record.Request.IsInteractiveDraft, TimeSpan.Zero));
        }

        [Theory]
        [InlineData("host-unavailable")]
        [InlineData("film-path-cpu")]
        public async Task AFilmDragWithoutTheGpuStage_ShouldDraftTheFullFilm(string variant)
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            string? before = Environment.GetEnvironmentVariable(
                ViewportFilmPath.EnvironmentVariable);
            try
            {
                if (variant == "film-path-cpu")
                {
                    Environment.SetEnvironmentVariable(
                        ViewportFilmPath.EnvironmentVariable, "cpu");
                }
                using var drag = CreateDragVm(withHost: variant != "host-unavailable");
                drag.Vm.SelectedPhoto!.EditParameters.Film = new FilmEffectsSettings
                {
                    HalationAmount = 40f,
                    HalationRadius = 60f,
                    DiffusionAmount = 20f,
                    DiffusionRadius = 45f,
                    WbAmount = 15f
                };

                drag.Vm.BeginInteractiveEdit();
                drag.Vm.FilmHalationAmount = 55f;
                drag.Vm.FilmDiffusionAmount = 35f;
                bool drafted = await drag.Seam.WaitForAsync(
                    record => record.Request.IsInteractiveDraft &&
                        Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f &&
                        Math.Abs(record.Edit.Film.DiffusionAmount - 35f) < 0.01f,
                    Timeout);
                Assert.True(drafted,
                    "the film drag never reached the CPU draft with the full film");

                PreviewRecord draft = drag.Seam.Last(record =>
                    record.Request.IsInteractiveDraft &&
                    Math.Abs(record.Edit.Film.HalationAmount - 55f) < 0.01f &&
                    Math.Abs(record.Edit.Film.DiffusionAmount - 35f) < 0.01f);
                Assert.False(drag.Vm.HostDragUsedForTests);
                // Both glows and every shaping field are the drag's edit: the
                // draft renders the whole film, it drops nothing.
                Assert.Equal(55f, draft.Edit.Film.HalationAmount, 3);
                Assert.Equal(35f, draft.Edit.Film.DiffusionAmount, 3);
                Assert.Equal(60f, draft.Edit.Film.HalationRadius, 3);
                Assert.Equal(45f, draft.Edit.Film.DiffusionRadius, 3);
                Assert.Equal(15f, draft.Edit.Film.WbAmount, 3);
                // The draft renders a copy: the photo keeps the same values.
                Assert.Equal(55f, drag.Vm.SelectedPhoto.EditParameters.Film.HalationAmount, 3);
                Assert.Equal(35f, drag.Vm.SelectedPhoto.EditParameters.Film.DiffusionAmount, 3);
                if (variant == "film-path-cpu")
                {
                    Assert.Contains("film effects", drag.Vm.InteractiveCpuReasonForTests);
                    Assert.Equal(0, drag.Api.RenderCalls);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportFilmPath.EnvironmentVariable, before);
            }
        }

        [Fact]
        public async Task DragEndSettle_ShouldPaintTheFinalFilm()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();
            drag.Api.RenderEntered = new ManualResetEventSlim(false);
            drag.Api.RenderGate = new ManualResetEventSlim(false);

            var settleApplied = new ManualResetEventSlim(false);
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    PresentedBySettle(drag.Vm))
                {
                    settleApplied.Set();
                }
            }

            drag.Vm.PropertyChanged += OnChanged;
            try
            {
                drag.Vm.BeginInteractiveEdit();
                drag.Vm.FilmHalationAmount = 25f;
                Assert.True(drag.Api.RenderEntered.Wait(Timeout),
                    "the first film drag frame did not start");
                // The frame in flight carries 25; the newest edit is 80 and is
                // not drawn by the drag (its loop is busy).
                drag.Vm.FilmHalationAmount = 80f;

                drag.Vm.EndInteractiveEdit();
                Assert.False(drag.Vm.HostDragActiveForTests);
                drag.Api.RenderGate.Set();
                await AwaitDragAsync(drag.Vm);

                Assert.True(settleApplied.Wait(Timeout),
                    "the settle after the drag never painted a frame");
            }
            finally
            {
                drag.Vm.PropertyChanged -= OnChanged;
            }

            // The settle drew the final film, not the frame the drag left in
            // flight, and its frame is the one presented.
            Assert.Equal(80f, drag.Engine.LastPreparedEdit.Film.HalationAmount, 3);
            Assert.Contains(drag.Engine.PreparedEdits,
                edit => Math.Abs(edit.Film.HalationAmount - 25f) < 0.01f);
            Assert.True(PresentedBySettle(drag.Vm));
        }

        [Fact]
        public async Task NeutralFilm_ShouldNeedNoFilmStageAndKeepTheWarmHostRoute()
        {
            // A neutral film is compatible on every path because there is
            // nothing for the stage to draw: the mapper writes no film section
            // for it (GreyCardEditMapperTests.NeutralFilmWritesNoFilmSection)
            // and the native neutral plan allocates nothing
            // (GreyCardViewportFilmParityTests). The preview bytes are pinned
            // by GreyCardByteIdentityTests, which validation runs beside this
            // class.
            var neutral = new FilmEffectsSettings();
            Assert.True(neutral.IsNeutral);
            Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(neutral));
            Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(new RawEditParameters()));

            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var drag = CreateDragVm();

            drag.Vm.BeginInteractiveEdit();
            drag.Vm.Contrast = 20f;
            await AwaitDragAsync(drag.Vm);

            Assert.True(drag.Vm.HostDragUsedForTests);
            Assert.Equal(1, drag.Api.RenderCalls);
            Assert.Equal(1, drag.Engine.ReadCalls);
            Assert.Equal(1, drag.Api.SetSourceCalls);
            // The edit the host drew still has the neutral film: no film stage.
            Assert.True(drag.Engine.LastPreparedEdit.Film.IsNeutral);
        }
    }
}
