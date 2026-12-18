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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Fujify.Common;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the viewport presentation gate and the immediate latest-wins
    /// host drag as the view model actually uses them, on the fake ABI/engine with an
    /// inline UI dispatch and a deterministic fake frame pattern. Covers the
    /// newest completed drag frame being presented although its content
    /// generation is already behind the target, an older queued frame being
    /// rejected after a newer presentation, the fit-cache mark rejecting an
    /// older pan frame, an outdated presentation epoch, pan chrome rate
    /// capping and the drag bitmap pool reuse. There are no sleeps and no
    /// timing assertions: every wait is on an explicit barrier with a timeout.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PhotoEditorViewportFrameTests
    {
        private static GreyCardNative.GreyCardViewportPlan Plan() =>
            new(GreyCardNative.GreyCardViewportMode.SinglePass, 100, 80, 1600, 1280,
                GreyCardNative.GreyCardViewportIntermediate.None, 0UL, "test reason");

        /// <summary>The first byte written by render call <paramref name="call"/>.
        /// Distinct per call so a presented bitmap names the frame it came from.</summary>
        private sealed class FrameApi : IGreyCardViewportApi
        {
            public static byte PixelFor(int call) => (byte)(40 + call * 30);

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
            private readonly object _gateLock = new();
            private readonly Dictionary<int, ManualResetEventSlim> _gates = new();
            private readonly Dictionary<int, ManualResetEventSlim> _entered = new();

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

            public ManualResetEventSlim Entered(int call)
            {
                lock (_gateLock)
                {
                    if (!_entered.TryGetValue(call, out ManualResetEventSlim? entered))
                    {
                        entered = new ManualResetEventSlim(false);
                        _entered[call] = entered;
                    }
                    return entered;
                }
            }

            public void Block(int call)
            {
                lock (_gateLock)
                {
                    if (!_gates.TryGetValue(call, out ManualResetEventSlim? gate))
                    {
                        gate = new ManualResetEventSlim(false);
                        _gates[call] = gate;
                    }
                    gate.Reset();
                }
            }

            public void Release(int call)
            {
                lock (_gateLock)
                {
                    if (!_gates.TryGetValue(call, out ManualResetEventSlim? gate))
                    {
                        gate = new ManualResetEventSlim(true);
                        _gates[call] = gate;
                    }
                    gate.Set();
                }
            }

            public void ReleaseAll()
            {
                lock (_gateLock)
                {
                    foreach (ManualResetEventSlim gate in _gates.Values)
                    {
                        gate.Set();
                    }
                }
            }

            private ManualResetEventSlim GateFor(int call)
            {
                lock (_gateLock)
                {
                    if (!_gates.TryGetValue(call, out ManualResetEventSlim? gate))
                    {
                        gate = new ManualResetEventSlim(true);
                        _gates[call] = gate;
                    }
                    return gate;
                }
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                int call = Interlocked.Increment(ref RenderCalls) - 1;
                Entered(call).Set();
                GateFor(call).Wait(TimeSpan.FromSeconds(20));
                byte value = PixelFor(call);
                for (int i = 0; i + 3 < rgba.Length; i += 4)
                {
                    rgba[i] = value;
                    rgba[i + 1] = value;
                    rgba[i + 2] = value;
                    rgba[i + 3] = 255;
                }
                width = LastTargetWidth;
                height = LastTargetHeight;
                error = string.Empty;
                return GreyCardNative.Ok;
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class FrameEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;
            public int PrepareCalls;
            public int ReadCalls;
            public float LastPreparedContrast;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                PrepareCalls++;
                LastPreparedContrast = edit.Contrast;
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

        /// <summary>UI dispatcher that queues every post so a test can apply the
        /// frame callbacks in the order it chooses. Used only for ordering a
        /// late older completion after a newer presentation.</summary>
        private sealed class DeferredUiDispatch : IDisposable
        {
            private readonly Action<Action>? _previousPost = UiDispatch.PostOverrideForTests;
            private readonly Func<Action, Task>? _previousInvoke = UiDispatch.InvokeAsyncOverrideForTests;
            private readonly object _lock = new();
            private readonly List<Action> _queue = new();

            public DeferredUiDispatch()
            {
                UiDispatch.PostOverrideForTests = Enqueue;
                UiDispatch.InvokeAsyncOverrideForTests = action =>
                {
                    action();
                    return Task.CompletedTask;
                };
            }

            public int Count
            {
                get
                {
                    lock (_lock) return _queue.Count;
                }
            }

            private void Enqueue(Action action)
            {
                lock (_lock) _queue.Add(action);
            }

            private Action? Take(bool newest)
            {
                lock (_lock)
                {
                    if (_queue.Count == 0) return null;
                    int index = newest ? _queue.Count - 1 : 0;
                    Action next = _queue[index];
                    _queue.RemoveAt(index);
                    return next;
                }
            }

            public void RunAll()
            {
                Action? next;
                while ((next = Take(newest: false)) != null) next();
            }

            public void RunAllReverse()
            {
                Action? next;
                while ((next = Take(newest: true)) != null) next();
            }

            public void Dispose()
            {
                UiDispatch.PostOverrideForTests = _previousPost;
                UiDispatch.InvokeAsyncOverrideForTests = _previousInvoke;
            }
        }

        /// <summary>UI dispatcher for one test whose first post from the host
        /// drag loop throws, so the loop unwinds through its exception path.
        /// Other posts run inline. The throw is limited to the drag loop's own
        /// stack so a histogram-worker post cannot consume it first.</summary>
        private sealed class ThrowingDragPost : IDisposable
        {
            private readonly Action<Action>? _previousPost = UiDispatch.PostOverrideForTests;
            private readonly Func<Action, Task>? _previousInvoke = UiDispatch.InvokeAsyncOverrideForTests;
            private int _thrown;

            public ThrowingDragPost()
            {
                UiDispatch.PostOverrideForTests = action =>
                {
                    if (Volatile.Read(ref _thrown) == 0 && IsOnDragLoop())
                    {
                        Interlocked.Exchange(ref _thrown, 1);
                        throw new InvalidOperationException(
                            "test: the drag loop's frame post failed");
                    }
                    action();
                };
                UiDispatch.InvokeAsyncOverrideForTests = action =>
                {
                    action();
                    return Task.CompletedTask;
                };
            }

            public bool Thrown => Volatile.Read(ref _thrown) != 0;

            private static bool IsOnDragLoop() =>
                new System.Diagnostics.StackTrace().ToString()
                    .Contains("RunHostDragLoopAsync", StringComparison.Ordinal);

            public void Dispose()
            {
                UiDispatch.PostOverrideForTests = _previousPost;
                UiDispatch.InvokeAsyncOverrideForTests = _previousInvoke;
            }
        }

        private sealed class FrameVm : IDisposable
        {
            public required PhotoEditorViewModel Vm;
            public required GreyCardViewportHost Host;
            public required FrameApi Api;
            public required FrameEngine Engine;
            public required RecordingFakeSeam Seam;
            public required EditorPhotoItem Item;
            public required string Directory;

            public void Dispose()
            {
                Api.ReleaseAll();
                try { Vm.EndInteractiveEdit(); } catch { }
                try { Vm.BeginInteractiveEdit(); } catch { }
                try { Host.Dispose(); } catch { }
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

        private static ViewportPresentationGate Gate(PhotoEditorViewModel vm) =>
            (ViewportPresentationGate)GetField(vm, "_viewportPresentationGate")!;

        private static ViewportInFlightClaim HostDragClaim(PhotoEditorViewModel vm) =>
            (ViewportInFlightClaim)GetField(vm, "_hostDragClaim")!;

        private static ViewportInFlightClaim RoiRefreshClaim(PhotoEditorViewModel vm) =>
            (ViewportInFlightClaim)GetField(vm, "_roiRefreshClaim")!;

        private static long Generation(PhotoEditorViewModel vm) =>
            Convert.ToInt64(GetField(vm, "_renderGeneration"));

        private static byte FirstByte(WriteableBitmap bitmap)
        {
            using var fb = bitmap.Lock();
            return Marshal.ReadByte(fb.Address, 0);
        }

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

        /// <summary>Holds a fake-seam open pending until the view model cancels
        /// its decode, so switching photos cannot replace the active fixture.</summary>
        private static async Task<IOpenImage> WaitForCancellationAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return null!;
        }

        private static EditorPhotoItem AddSecondPhoto(FrameVm frame)
        {
            string path = Path.Combine(frame.Directory, "b.NEF");
            System.IO.File.WriteAllBytes(path, Array.Empty<byte>());
            var second = new EditorPhotoItem(path);
            frame.Vm.Photos.Add(second);
            return second;
        }

        private static FrameVm CreateVm(bool zoomed)
        {
            string directory = Path.Combine(
                Path.GetTempPath(), $"fujify_viewport_frame_{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "a.NEF");
            System.IO.File.WriteAllBytes(path, Array.Empty<byte>());

            var seam = new RecordingFakeSeam();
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
            SetField(vm, "_activePreviewOpenImage", display);
            SetField(vm, "_activeFullOpenImage", full);

            if (zoomed)
            {
                SetField(vm, "_activeSeamDisplayImage", display);
                SetField(vm, "_activeSeamFullImage", full);
                SetField(vm, "_activeFullRaw", TinyRaw(160, 120));
                SetField(vm, "_activeDisplayRaw", TinyRaw(100, 80));
                SetField(vm, "_activePreviewRaw", TinyRaw(100, 80));
                SetField(vm, "_activeDecodedRaw", TinyRaw(100, 80));
                SetField(vm, "_isFullResolutionPreview", true);
                SetField(vm, "_isFitZoom", false);
                SetField(vm, "_roiPxX", 30);
                SetField(vm, "_roiPxY", 20);
                SetField(vm, "_roiPxW", 100);
                SetField(vm, "_roiPxH", 80);
            }
            else
            {
                // The fit drag fixture: both open slots are the 100x80 GreyCard
                // display image, while the full-resolution raw is a separate
                // 160x120 instance (as in PhotoEditorViewportHostDragTests).
                SetField(vm, "_activeSeamDisplayImage", display);
                SetField(vm, "_activeSeamFullImage", display);
                SetField(vm, "_activeFullOpenImage", display);
                SetField(vm, "_activePreviewRaw", TinyRaw(100, 80));
                SetField(vm, "_activeDisplayRaw", TinyRaw(100, 80));
                SetField(vm, "_activeDecodedRaw", TinyRaw(100, 80));
                SetField(vm, "_activeFullRaw", TinyRaw(160, 120));
                SetField(vm, "_isFullResolutionPreview", false);
                SetField(vm, "_isFitZoom", true);
            }

            var api = new FrameApi();
            var engine = new FrameEngine();
            var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                sourceCache: zoomed ? vm.ViewportSourceCacheForTests : null);
            SetField(vm, "_viewportHost", host);
            SetField(vm, "_viewportHostResolved", true);

            var result = new FrameVm
            {
                Vm = vm,
                Host = host,
                Api = api,
                Engine = engine,
                Seam = seam,
                Item = item,
                Directory = directory
            };

            if (zoomed)
            {
                // Warm both host slots and cache the fit frame exactly as the
                // idle warm does; the fit cache render is API call 0.
                vm.WarmViewportSlotsAtIdleForTestsAsync().GetAwaiter().GetResult();
            }
            else
            {
                var warm = new ViewportHostRequest(
                    IntPtr.Zero, $"{path}|0", 100, 80, item.EditParameters, 0f,
                    100, 80, 1f, 50f, 40f, 0, ViewportHostRole.Fit, path);
                host.WarmInBackground(warm);
                host.WaitForWarmAsync().GetAwaiter().GetResult();
            }
            return result;
        }

        // ---- newest completed drag frame survives a newer target generation ----

        [Fact]
        public async Task HostDragFrame_WithGenerationBehindTheCurrentTarget_IsPresented()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            frame.Api.Block(0);
            frame.Api.Block(1);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the first drag frame did not start");
                Assert.Equal(1L, Generation(frame.Vm));

                // The next slider tick advances the content generation while
                // the first frame is still drawing.
                frame.Vm.Contrast = 20f;
                Assert.Equal(2L, Generation(frame.Vm));
                frame.Api.Release(0);

                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the second drag frame did not start");

                // The first frame completed at generation 1 while the target
                // is already at generation 2. It must be presented anyway:
                // the gate accepts the newest completed frame, and no newer
                // frame has been presented yet.
                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(0), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(2L, Generation(frame.Vm));
                Assert.Equal(1L, Gate(frame.Vm).LastPresentedSeq);

                frame.Api.Release(1);
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
                Assert.Equal(20f, frame.Engine.LastPreparedContrast);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- older queued completion is rejected after a newer presentation ----

        [Fact]
        public async Task QueuedOlderHostDragFrame_IsRejectedOnceTheNewerFrameWasPresented()
        {
            EnsureAvalonia();
            using var deferred = new DeferredUiDispatch();
            using var frame = CreateVm(zoomed: false);
            frame.Api.Block(0);
            frame.Api.Block(1);
            var seen = new List<byte>();
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    frame.Vm.PreviewBitmap != null)
                {
                    byte pixel = FirstByte(frame.Vm.PreviewBitmap);
                    lock (seen) seen.Add(pixel);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the first drag frame did not start");
                frame.Vm.Contrast = 20f;
                frame.Api.Release(0);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the second drag frame did not start");
                frame.Api.Release(1);
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));

                // Both applies were posted while the dispatch was held. Run
                // the newest (generation 2) first so it claims the presentation
                // slot; the queued older frame (generation 1) runs afterwards
                // and must be dropped instead of overwriting the newer bitmap.
                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.True(deferred.Count >= 2, "the frame applies were not deferred");
                deferred.RunAllReverse();

                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
                lock (seen)
                {
                    Assert.Equal(new[] { FrameApi.PixelFor(1) }, seen.ToArray());
                }
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Api.ReleaseAll();
            }
        }

        // ---- fit-cache mark rejects an older in-flight pan frame ----

        [Fact]
        public async Task CachedFitFrame_MarksItsSequence_SoAnOlderPanFrameIsRejected()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            Assert.True(frame.Vm.IsFitFrameCacheValidForTests);
            WriteableBitmap? cachedFit = frame.Vm.FitFrameBitmapForTests;
            Assert.NotNull(cachedFit);
            frame.Api.Block(1);
            int roiChanges = 0;
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.RoiPreviewBitmap))
                {
                    Interlocked.Increment(ref roiChanges);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pan frame did not start");
                Assert.Equal(1L, Generation(frame.Vm));
                Assert.Null(frame.Vm.RoiPreviewBitmap);

                // Zoom-out to the cached fit frame advances the view mode
                // epoch and marks the current content generation as presented
                // in that new epoch.
                frame.Vm.ZoomFitCommand.Execute(null);
                Assert.True(frame.Vm.IsFitZoom);
                Assert.Same(cachedFit, frame.Vm.PreviewBitmap);
                Assert.Null(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(1L, Gate(frame.Vm).Epoch);
                Assert.Equal(1L, Gate(frame.Vm).LastPresentedSeq);
                int roiChangesAfterFit = Volatile.Read(ref roiChanges);

                // The older pan frame completes after the fit frame. It was
                // requested in epoch 0 and its sequence (1) is not newer than
                // the mark (1) in the current epoch, so the gate rejects it and
                // the cached fit frame stays on screen.
                frame.Api.Release(1);
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "the pan frame did not finish");

                Assert.Same(cachedFit, frame.Vm.PreviewBitmap);
                Assert.Null(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(roiChangesAfterFit, Volatile.Read(ref roiChanges));
                Assert.Equal(1L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Api.ReleaseAll();
            }
        }

        // ---- an outdated presentation epoch rejects an old pan frame ----

        [Fact]
        public async Task PanFrame_FromAnOldEpoch_IsRejected_AndANewEpochFrameIsAccepted()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            frame.Api.Block(1);
            try
            {
                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pan frame did not start");
                Assert.Null(frame.Vm.RoiPreviewBitmap);

                frame.Vm.ResetViewportPresentationEpoch();
                Assert.Equal(1L, Gate(frame.Vm).Epoch);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);

                frame.Api.Release(1);
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "the old-epoch pan frame did not finish");

                // The frame was requested and captured in epoch 0; its
                // completion in epoch 1 must be rejected.
                Assert.Null(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);

                // A frame requested in the new epoch is presented normally.
                frame.Vm.SetViewportRoi(36, 24, 100, 80);
                Assert.True(SpinWait.SpinUntil(
                    () => frame.Vm.RoiPreviewBitmap != null &&
                          frame.Vm.RoiLeft == 36 &&
                          FirstByte(frame.Vm.RoiPreviewBitmap) == FrameApi.PixelFor(2),
                    TimeSpan.FromSeconds(10)), "the new-epoch pan frame was not presented");

                Assert.Equal(24d, frame.Vm.RoiTop);
                Assert.Equal(100d, frame.Vm.RoiWidth);
                Assert.Equal(80d, frame.Vm.RoiHeight);
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- pan chrome is rate capped until the exact final view ----

        [Fact]
        public async Task PanChrome_IsRateCapped_UntilTheExactFrameForTheFinalView()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            frame.Api.Block(1);
            frame.Api.Block(2);
            try
            {
                // Pin the 100 ms chrome window closed without relying on the
                // test finishing inside a wall-clock interval.
                SetField(frame.Vm, "_lastPanChromeTicks", Environment.TickCount64 + 1_000_000L);
                var beforeHist = frame.Vm.HistLumaPoints;

                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the first pan frame did not start");

                // The target moves on while the first frame is still drawing.
                frame.Vm.SetViewportRoi(36, 24, 100, 80);
                frame.Api.Release(1);
                Assert.True(frame.Api.Entered(2).Wait(TimeSpan.FromSeconds(10)),
                    "the pending pan frame did not start");

                // The first frame is presented at the ROI it was rendered for,
                // but it is not exact for the current target and the chrome
                // window is pinned shut: histogram polygons stay untouched.
                Assert.Equal(34d, frame.Vm.RoiLeft);
                Assert.Equal(22d, frame.Vm.RoiTop);
                Assert.Same(beforeHist, frame.Vm.HistLumaPoints);
                Assert.NotNull(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.RoiPreviewBitmap!));
                Assert.Null(frame.Vm.LastRoiFrameRectForTests);

                frame.Api.Release(2);
                Assert.True(SpinWait.SpinUntil(
                    () => frame.Vm.RoiLeft == 36 &&
                          frame.Vm.RoiPreviewBitmap != null &&
                          FirstByte(frame.Vm.RoiPreviewBitmap) == FrameApi.PixelFor(2) &&
                          !ReferenceEquals(beforeHist, frame.Vm.HistLumaPoints),
                    TimeSpan.FromSeconds(10)), "the exact final pan frame was not presented");

                // The final frame matches the target ROI, so it is exact and
                // refreshes the capped chrome even inside the 100 ms window.
                Assert.Equal(24d, frame.Vm.RoiTop);
                Assert.NotSame(beforeHist, frame.Vm.HistLumaPoints);
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
                // Presenting the returned bitmap did not schedule another ROI
                // request or reload the host source: the warm fit-cache render
                // plus the two pan frames are all the host draws that ran.
                Assert.Equal(3, frame.Api.RenderCalls);
                Assert.Equal(2, frame.Api.SetSourceCalls);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- drag chrome capping and the settle ----

        [Fact]
        public async Task DragChrome_IsRateCappedInsideTheGesture_AndTheNextDragRefreshesIt()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                // Pin the 100 ms chrome window closed for the first gesture.
                SetField(frame.Vm, "_lastHostDragChromeTicks", Environment.TickCount64 + 1_000_000L);
                var beforeHist = frame.Vm.HistLumaPoints;
                string beforeTiming = frame.Vm.RenderTimingText;

                frame.Vm.Contrast = 10f;
                Task? firstDrag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(firstDrag);
                await firstDrag!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(1, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(0), FirstByte(frame.Vm.PreviewBitmap!));
                // The bitmap was presented, but the heavy histogram polygons
                // and the timing strip were skipped inside the cap.
                Assert.Same(beforeHist, frame.Vm.HistLumaPoints);
                Assert.Equal(beforeTiming, frame.Vm.RenderTimingText);

                // A new gesture starts with a fresh chrome window: its first
                // frame rebuilds the histogram polygons and the timing strip.
                frame.Vm.EndInteractiveEdit();
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 11f;
                Task? secondDrag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(secondDrag);
                await secondDrag!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.NotSame(beforeHist, frame.Vm.HistLumaPoints);
                Assert.Contains("GPU viewport", frame.Vm.RenderTimingText);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        [Fact]
        public async Task HostDragFrames_ReuseTheBitmapPoolWithoutAllocatingPerFrame()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            var previews = new List<WriteableBitmap>();
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    frame.Vm.PreviewBitmap != null)
                {
                    WriteableBitmap bitmap = frame.Vm.PreviewBitmap;
                    lock (previews) previews.Add(bitmap);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.BeginInteractiveEdit();
                for (int i = 0; i < 4; i++)
                {
                    int before = frame.Api.RenderCalls;
                    frame.Vm.Contrast = 10f + i;
                    Task? drag = frame.Vm.HostDragTaskForTests;
                    Assert.NotNull(drag);
                    await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.Equal(before + 1, frame.Api.RenderCalls);
                    lock (previews) Assert.Equal(i + 1, previews.Count);
                }

                WriteableBitmap[] captured;
                lock (previews) captured = previews.ToArray();

                Assert.Equal(4, frame.Api.RenderCalls);
                Assert.Equal(4, captured.Length);
                // Two bitmap slots alternate and are reused; frames 3 and 4
                // overwrite the very same objects frames 1 and 2 used.
                Assert.NotSame(captured[0], captured[1]);
                Assert.Same(captured[0], captured[2]);
                Assert.Same(captured[1], captured[3]);
                Assert.Equal(2, new HashSet<WriteableBitmap>(captured).Count);
                Assert.Equal(FrameApi.PixelFor(2), FirstByte(captured[2]));
                Assert.Equal(FrameApi.PixelFor(3), FirstByte(captured[3]));
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Api.ReleaseAll();
            }
        }

        [Fact]
        public async Task EndInteractiveEdit_SettlesAnExactFrame_AfterTheLastDragFrame()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            frame.Api.Block(0);
            var seen = new List<byte>();
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    frame.Vm.PreviewBitmap != null)
                {
                    byte pixel = FirstByte(frame.Vm.PreviewBitmap);
                    lock (seen) seen.Add(pixel);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the drag frame did not start");
                frame.Api.Release(0);
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(FrameApi.PixelFor(0), FirstByte(frame.Vm.PreviewBitmap!));

                frame.Vm.EndInteractiveEdit();
                Assert.False(frame.Vm.HostDragActiveForTests);

                // The settle is debounced (45 ms) and then renders the current
                // edit once through the host: wait for its render and inline
                // apply, not for a duration.
                Assert.True(SpinWait.SpinUntil(
                    () => frame.Api.RenderCalls == 2 &&
                          !frame.Vm.IsRendering &&
                          frame.Vm.PreviewBitmap != null &&
                          FirstByte(frame.Vm.PreviewBitmap) == FrameApi.PixelFor(1),
                    TimeSpan.FromSeconds(10)), "the settle frame was not presented");

                Assert.Equal(2, frame.Api.RenderCalls);
                lock (seen)
                {
                    Assert.Equal(
                        new[] { FrameApi.PixelFor(0), FrameApi.PixelFor(1) },
                        seen.ToArray());
                }
                Assert.Contains("GPU viewport", frame.Vm.RenderTimingText);
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Api.ReleaseAll();
            }
        }

        // ---- host drag is its own immediate latest-wins loop ----

        [Fact]
        public async Task HostDrag_StartsAndContinuesImmediately_OnTheLatestPendingEdit()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            // The host-drag loop is not gated on a display-refresh pump: GPU
            // host draws wait for no compositor tick, so the first frame starts
            // at once and a completion starts the pending latest target at once.
            frame.Api.Block(0);
            frame.Api.Block(1);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;

                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the drag frame did not start");
                Assert.Equal(1, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.HostDragTaskForTests);
                Assert.True(frame.Vm.IsInteractiveViewportActive);
                Assert.True(frame.Vm.HasPendingViewportRefreshWork);

                frame.Vm.Contrast = 20f;
                // No second concurrent request may start while the first one
                // is still drawing.
                Assert.Equal(1, frame.Api.RenderCalls);
                frame.Api.Release(0);

                // Completion starts the pending latest target immediately:
                // there is no tick wait between the two host frames.
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pending drag frame did not start on completion");
                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.Equal(20f, frame.Engine.LastPreparedContrast);

                frame.Api.Release(1);
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(20f, frame.Engine.LastPreparedContrast);
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);

                frame.Vm.EndInteractiveEdit();
                Assert.False(frame.Vm.HasPendingViewportRefreshWork);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        [Fact]
        public async Task HostDrag_MultiplePendingEditsCollapseToTheLatest_AndNoExtraFramesStart()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: false);
            frame.Api.Block(0);
            frame.Api.Block(1);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the first drag frame did not start");

                // Three more slider ticks while the first frame is drawing:
                // only the newest edit becomes the pending target and the
                // intermediate edits are replaced, never queued.
                frame.Vm.Contrast = 20f;
                frame.Vm.Contrast = 30f;
                frame.Vm.Contrast = 40f;
                Assert.Equal(1, frame.Api.RenderCalls);

                frame.Api.Release(0);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pending latest edit was not started on completion");
                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.Equal(40f, frame.Engine.LastPreparedContrast);

                frame.Api.Release(1);
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.Equal(40f, frame.Engine.LastPreparedContrast);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(4L, Generation(frame.Vm));
                Assert.Equal(4L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- the in-flight claim is released when the drag loop unwinds ----

        [Fact]
        public async Task HostDrag_WhenAFrameApplyThrows_ReleasesTheClaimAndTheNextDragStarts()
        {
            EnsureAvalonia();
            using var dragPost = new ThrowingDragPost();
            using var frame = CreateVm(zoomed: false);
            frame.Api.Block(0);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Assert.True(frame.Api.Entered(0).Wait(TimeSpan.FromSeconds(10)),
                    "the drag frame did not start");
                frame.Api.Release(0);
                Task? failed = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(failed);
                await failed!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.True(dragPost.Thrown,
                    "the drag loop did not hit the throwing frame post");
                Assert.False(HostDragClaim(frame.Vm).IsHeld);
                Assert.Null(frame.Vm.PreviewBitmap);

                // The lane is reusable: the exception path released the claim,
                // so a fresh edit starts another loop and its frame is shown.
                frame.Vm.Contrast = 20f;
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the drag loop did not restart after the exception");
                Task? next = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(next);
                Assert.NotSame(failed, next);
                await next!.WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(2, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- an A -> B -> A photo switch rejects the queued frame from A ----

        [Fact]
        public async Task HostDragFrame_QueuedBeforeSwitchingAwayAndBackToTheSamePhoto_IsRejected_AndANewEpochFrameIsAccepted()
        {
            EnsureAvalonia();
            using var deferred = new DeferredUiDispatch();
            using var frame = CreateVm(zoomed: false);
            EditorPhotoItem second = AddSecondPhoto(frame);
            frame.Seam.OpenOverride = WaitForCancellationAsync;
            var seen = new List<byte>();
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    frame.Vm.PreviewBitmap != null)
                {
                    byte pixel = FirstByte(frame.Vm.PreviewBitmap);
                    lock (seen) seen.Add(pixel);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, frame.Api.RenderCalls);
                Assert.Equal(0L, Gate(frame.Vm).Epoch);
                byte stalePixel = FrameApi.PixelFor(0);
                Assert.True(deferred.Count >= 1, "the frame apply was not deferred");

                // Leave photo A for B and return to the same A item while the
                // apply sits queued on the UI dispatcher. SelectedPhoto is the
                // same reference again, so only the epoch can reject the frame.
                frame.Vm.SelectedPhoto = second;
                frame.Vm.SelectedPhoto = frame.Item;
                Assert.Same(frame.Item, frame.Vm.SelectedPhoto);
                Assert.Equal(2L, Gate(frame.Vm).Epoch);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);

                deferred.RunAll();

                Assert.Null(frame.Vm.PreviewBitmap);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);
                lock (seen) Assert.Empty(seen);

                // A frame requested after returning to A carries the new epoch
                // and is accepted and presented normally.
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 20f;
                Task? nextDrag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(nextDrag);
                await nextDrag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(2, frame.Api.RenderCalls);
                deferred.RunAll();

                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(2L, Gate(frame.Vm).Epoch);
                Assert.Equal(Generation(frame.Vm), Gate(frame.Vm).LastPresentedSeq);
                lock (seen) Assert.Equal(new[] { FrameApi.PixelFor(1) }, seen.ToArray());
                Assert.NotEqual(stalePixel, FirstByte(frame.Vm.PreviewBitmap!));
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Seam.OpenOverride = null;
                // Cancels the blocked decode for A started when A was reselected.
                frame.Vm.SelectedPhoto = null;
                frame.Api.ReleaseAll();
            }
        }

        // ---- the photo reference check remains a second guard ----

        [Fact]
        public async Task QueuedHostDragFrame_ForThePreviousPhoto_IsRejectedByThePhotoIdentityGuard()
        {
            EnsureAvalonia();
            using var deferred = new DeferredUiDispatch();
            using var frame = CreateVm(zoomed: false);
            EditorPhotoItem second = AddSecondPhoto(frame);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, frame.Api.RenderCalls);
                Assert.True(deferred.Count >= 1, "the frame apply was not deferred");

                // Bypass the SelectedPhoto setter/epoch bump so only the photo
                // object identity can reject the queued frame from photo A.
                SetField(frame.Vm, "_selectedPhoto", second);
                Assert.Same(second, frame.Vm.SelectedPhoto);

                deferred.RunAll();

                Assert.Null(frame.Vm.PreviewBitmap);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                SetField(frame.Vm, "_selectedPhoto", frame.Item);
                frame.Api.ReleaseAll();
            }
        }

        // ---- a mode change rejects a queued frame from the previous mode ----

        [Theory]
        [InlineData("fit")]
        [InlineData("crop")]
        [InlineData("compare")]
        public async Task ModeChange_RejectsAQueuedHostDragFrameFromBeforeIt_AndAFrameRequestedAfterItIsAccepted(string mode)
        {
            EnsureAvalonia();
            using var deferred = new DeferredUiDispatch();
            using var frame = CreateVm(zoomed: false);
            var seen = new List<byte>();
            void OnChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(PhotoEditorViewModel.PreviewBitmap) &&
                    frame.Vm.PreviewBitmap != null)
                {
                    byte pixel = FirstByte(frame.Vm.PreviewBitmap);
                    lock (seen) seen.Add(pixel);
                }
            }

            try
            {
                frame.Vm.PropertyChanged += OnChanged;
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, frame.Api.RenderCalls);
                long epochBefore = Gate(frame.Vm).Epoch;
                byte stalePixel = FrameApi.PixelFor(0);
                Assert.True(deferred.Count >= 1, "the frame apply was not deferred");

                // The mode setters schedule a CPU settle; suppress it so the
                // only queued frame is the pre-change host-drag frame whose
                // rejection is under test.
                SetField(frame.Vm, "_suppressRender", true);
                try
                {
                    switch (mode)
                    {
                        case "fit":
                            frame.Vm.SetCustomZoom(2.0);
                            break;
                        case "crop":
                            frame.Vm.IsCropMode = true;
                            break;
                        case "compare":
                            frame.Vm.IsComparingOriginal = true;
                            break;
                    }
                }
                finally
                {
                    SetField(frame.Vm, "_suppressRender", false);
                }

                deferred.RunAll();

                // The queued frame was requested before the mode change: it
                // must not be presented even though it was the newest completed
                // drag frame for the previous mode.
                Assert.Null(frame.Vm.PreviewBitmap);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);
                lock (seen) Assert.DoesNotContain(stalePixel, seen);
                Assert.True(Gate(frame.Vm).Epoch > epochBefore,
                    $"the {mode} mode transition did not advance the presentation epoch");

                // Return to a host-eligible loupe/fit view and request a frame
                // in the new epoch: it is accepted and presented.
                SetField(frame.Vm, "_suppressRender", true);
                try
                {
                    if (mode == "crop") frame.Vm.IsCropMode = false;
                    if (mode == "compare") frame.Vm.IsComparingOriginal = false;
                }
                finally
                {
                    SetField(frame.Vm, "_suppressRender", false);
                }

                frame.Vm.Contrast = 20f;
                Task? nextDrag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(nextDrag);
                await nextDrag!.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(2, frame.Api.RenderCalls);
                deferred.RunAll();

                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(1), FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal(Generation(frame.Vm), Gate(frame.Vm).LastPresentedSeq);
                lock (seen) Assert.Equal(new[] { FrameApi.PixelFor(1) }, seen.ToArray());
            }
            finally
            {
                frame.Vm.PropertyChanged -= OnChanged;
                frame.Api.ReleaseAll();
            }
        }

        // ---- an interactive CPU draft from the old epoch cannot overwrite compare ----

        [Fact]
        public async Task InteractiveCpuDraft_RequestedBeforeTogglingCompareOriginal_IsRejectedInsteadOfOverwritingTheCachedCompareBitmap()
        {
            EnsureAvalonia();
            using var deferred = new DeferredUiDispatch();
            using var frame = CreateVm(zoomed: false);
            // Let the compare-original toggle use the render + JPEG cache path
            // instead of the GreyCard scheduled-render path, so the second
            // toggle hits the cached compare bitmap without advancing the
            // content generation.
            frame.Seam.KindOverride = RenderEngineKind.Fujify;
            var entered = new ManualResetEventSlim(false);
            var gate = new ManualResetEventSlim(false);
            try
            {
                frame.Vm.BeginInteractiveEdit();
                frame.Vm.Contrast = 10f;
                Task? drag = frame.Vm.HostDragTaskForTests;
                Assert.NotNull(drag);
                await drag!.WaitAsync(TimeSpan.FromSeconds(10));
                deferred.RunAll();
                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(0), FirstByte(frame.Vm.PreviewBitmap!));

                // First compare-original toggle: snapshots the graded bitmap and
                // fills the compare cache.
                frame.Vm.IsComparingOriginal = true;
                Assert.True(SpinWait.SpinUntil(
                    () => GetField(frame.Vm, "_cachedCompareBitmap") != null &&
                          frame.Vm.PreviewBitmap != null &&
                          FirstByte(frame.Vm.PreviewBitmap) == RecordingFakeSeam.NeutralPixel,
                    TimeSpan.FromSeconds(10)), "the compare-original cache was not filled");
                WriteableBitmap cachedCompare = frame.Vm.PreviewBitmap!;
                Assert.Equal(RecordingFakeSeam.NeutralPixel, FirstByte(cachedCompare));

                // Leaving compare restores the graded cache without rendering.
                frame.Vm.IsComparingOriginal = false;
                Assert.NotNull(frame.Vm.PreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(0), FirstByte(frame.Vm.PreviewBitmap!));

                // A develop-affecting drag is drawn by the interactive CPU draft.
                frame.Seam.InteractiveRenderEntered = entered;
                frame.Seam.InteractiveRenderGate = gate;
                frame.Vm.Clarity = 20f;
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)),
                    "the interactive CPU draft did not start");
                long epochBefore = Gate(frame.Vm).Epoch;

                // Toggle compare-original while the draft is blocked. Its cache
                // key ignores Clarity, so this is an instant cached-compare
                // presentation with the same content generation as the draft.
                frame.Vm.IsComparingOriginal = true;
                Assert.True(Gate(frame.Vm).Epoch > epochBefore,
                    "toggling compare-original did not advance the presentation epoch");
                Assert.Same(cachedCompare, frame.Vm.PreviewBitmap);
                Assert.Equal(RecordingFakeSeam.NeutralPixel, FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal((long)Generation(frame.Vm), Gate(frame.Vm).LastPresentedSeq);

                // Let the draft finish: its apply must be rejected because it
                // was requested in the epoch before the compare change.
                gate.Set();
                Assert.True(SpinWait.SpinUntil(
                    () => !(bool)GetField(frame.Vm, "_interactiveDraftRunning")!,
                    TimeSpan.FromSeconds(10)), "the interactive CPU draft did not finish");
                deferred.RunAll();

                Assert.Same(cachedCompare, frame.Vm.PreviewBitmap);
                Assert.Equal(RecordingFakeSeam.NeutralPixel, FirstByte(frame.Vm.PreviewBitmap!));
                Assert.Equal((long)Generation(frame.Vm), Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                gate.Set();
                frame.Seam.InteractiveRenderEntered = null;
                frame.Seam.InteractiveRenderGate = null;
                frame.Api.ReleaseAll();
            }
        }

        // ---- the pan ROI claim hands one pending target to one next render ----

        [Fact]
        public async Task PendingPanRefresh_AfterTheBlockedFrame_StartsExactlyOneMoreHostRenderAndReleasesTheClaim()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            frame.Api.Block(1);
            frame.Api.Block(2);
            try
            {
                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the first pan frame did not start");
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);

                // A second target arrives while the host request is blocked:
                // it only marks the lane pending, never starts a second render.
                frame.Vm.SetViewportRoi(36, 24, 100, 80);
                Assert.Equal(2, frame.Api.RenderCalls);

                frame.Api.Release(1);
                Assert.True(frame.Api.Entered(2).Wait(TimeSpan.FromSeconds(10)),
                    "the pending pan target did not start after the blocked frame completed");
                Assert.Equal(3, frame.Api.RenderCalls);
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);
                Assert.Equal(1L, Gate(frame.Vm).LastPresentedSeq);

                frame.Api.Release(2);
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "the pending pan refresh did not release the claim");
                Assert.Equal(3, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(2), FirstByte(frame.Vm.RoiPreviewBitmap!));
                Assert.Equal(36d, frame.Vm.RoiLeft);
                Assert.Equal(24d, frame.Vm.RoiTop);
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
            }
            finally
            {
                frame.Api.ReleaseAll();
            }
        }

        // ---- a photo switch cancels the pan ROI claim and closes its epoch ----

        [Fact]
        public async Task PhotoSwitch_CancelsAnInFlightPan_ReleasesTheRoiClaim_AndAPanAfterReturningIsAccepted()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            EditorPhotoItem second = AddSecondPhoto(frame);
            frame.Seam.OpenOverride = WaitForCancellationAsync;
            frame.Api.Block(1);
            try
            {
                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pan frame did not start");
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);
                Assert.Equal(0L, Gate(frame.Vm).Epoch);

                // A second pan target is pending when the photo switch
                // arrives: it belongs to the old photo and must be dropped.
                frame.Vm.SetViewportRoi(36, 24, 100, 80);
                Assert.Equal(2, frame.Api.RenderCalls);

                frame.Vm.SelectedPhoto = second;
                Assert.Equal(1L, Gate(frame.Vm).Epoch);
                // The host request is blocked in the fake API, so its task is
                // still in flight; the cancel it saw drops the pending target.
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);

                frame.Api.Release(1);
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "the photo switch did not release the ROI claim");
                Assert.Null(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(0L, Gate(frame.Vm).LastPresentedSeq);
                Assert.Equal(2, frame.Api.RenderCalls);

                frame.Vm.SelectedPhoto = frame.Item;
                Assert.Equal(2L, Gate(frame.Vm).Epoch);

                frame.Vm.SetViewportRoi(38, 26, 100, 80);
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);
                Assert.True(frame.Api.Entered(2).Wait(TimeSpan.FromSeconds(10)),
                    "the post-switch pan frame did not start");
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "the post-switch pan did not release the claim");
                Assert.Equal(3, frame.Api.RenderCalls);
                Assert.NotNull(frame.Vm.RoiPreviewBitmap);
                Assert.Equal(FrameApi.PixelFor(2), FirstByte(frame.Vm.RoiPreviewBitmap!));
                Assert.Equal(38d, frame.Vm.RoiLeft);
                Assert.Equal(26d, frame.Vm.RoiTop);
                Assert.Equal(2L, Gate(frame.Vm).LastPresentedSeq);
                Assert.Equal(2L, Gate(frame.Vm).Epoch);
            }
            finally
            {
                frame.Seam.OpenOverride = null;
                frame.Vm.SelectedPhoto = null;
                frame.Api.ReleaseAll();
                SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld, TimeSpan.FromSeconds(5));
            }
        }

        // ---- disposing the editor cancels the pan ROI claim ----

        [Fact]
        public async Task DisposingTheViewModel_CancelsAnInFlightPan_AndReleasesTheRoiClaim()
        {
            EnsureAvalonia();
            using var inline = new InlineUiDispatch();
            using var frame = CreateVm(zoomed: true);
            frame.Api.Block(1);
            Task? disposing = null;
            try
            {
                frame.Vm.SetViewportRoi(34, 22, 100, 80);
                Assert.True(frame.Api.Entered(1).Wait(TimeSpan.FromSeconds(10)),
                    "the pan frame did not start");
                Assert.True(RoiRefreshClaim(frame.Vm).IsHeld);

                disposing = frame.Vm.DisposeAsync().AsTask();
                Assert.True(SpinWait.SpinUntil(
                    () => !RoiRefreshClaim(frame.Vm).IsHeld,
                    TimeSpan.FromSeconds(10)), "dispose did not release the ROI claim");

                // The host worker is still blocked in the fake API; dispose's
                // teardown waits for it, so let it finish and then await dispose.
                frame.Api.ReleaseAll();
                await disposing.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(RoiRefreshClaim(frame.Vm).IsHeld);
            }
            finally
            {
                frame.Api.ReleaseAll();
                if (disposing != null)
                {
                    try { await disposing.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
                }
            }
        }
    }
}
