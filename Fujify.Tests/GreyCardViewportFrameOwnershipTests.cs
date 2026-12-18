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
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 3: the frame buffer's ownership and the histogram's place off
    /// the frame path, on the fake ABI/engine. A frame buffer is checked out
    /// for one frame, is never handed out again while the caller still shows
    /// it, and goes back to the size-keyed pool on ReleaseFrame (or when the
    /// host discards a frame it cannot deliver). The histogram worker runs
    /// after the frame is delivered: latest released frame wins, the ~10 Hz
    /// interactive cap holds, and a queued settle frame is never pushed out
    /// by a slider tick. The worker is drained synchronously through the
    /// private loop so none of this needs a sleep.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportFrameOwnershipTests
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

            public int RenderCalls;
            public int LastTargetWidth;
            public int LastTargetHeight;
            public int RenderCode = GreyCardNative.Ok;
            public byte[]? LastFrameSnapshot;
            public readonly List<byte[]> FrameBuffers = new();

            public ManualResetEventSlim? RenderEntered;
            public ManualResetEventSlim? RenderGate;

            private int _nextHandle = 100;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() => Adapter;

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) => Plan();

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                error = string.Empty;
                viewport = (IntPtr)Interlocked.Increment(ref _nextHandle);
                return GreyCardNative.Ok;
            }

            public void Destroy(IntPtr viewport) { }

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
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

            public int Render(IntPtr viewport, IntPtr engine, byte[] frame, out int width, out int height,
                long readbackBytes, out string error)
            {
                RenderCalls++;
                FrameBuffers.Add(frame);
                RenderEntered?.Set();
                RenderGate?.Wait(5000);
                if (RenderCode == GreyCardNative.Ok)
                {
                    // A flat pattern that differs per render, so a stale or
                    // aliased buffer is visible in the bytes.
                    for (int i = 0; i + 3 < frame.Length; i += 4)
                    {
                        frame[i] = (byte)(RenderCalls * 53);
                        frame[i + 1] = (byte)(RenderCalls * 97);
                        frame[i + 2] = (byte)(RenderCalls * 131);
                        frame[i + 3] = 255;
                    }
                }
                LastFrameSnapshot = (byte[])frame.Clone();
                width = LastTargetWidth;
                height = LastTargetHeight;
                error = string.Empty;
                return RenderCode;
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect) { }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                width = Math.Max(1, displayWidth);
                height = Math.Max(1, displayHeight);
                error = null;
                return new float[width * height * 3];
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] frame, long readbackBytes)
            {
                if (!api.SetView(viewport, targetWidth, targetHeight, zoom, centerX, centerY,
                        out string viewError))
                {
                    return new ViewportFrameOutcome(GreyCardNative.Ok, 0, 0, viewError, true);
                }
                int code = api.Render(viewport, Handle, frame, out int width, out int height,
                    readbackBytes, out string renderError);
                return new ViewportFrameOutcome(code, width, height, renderError, false);
            }
        }

        /// <summary>Records every HistogramReady the host raises.</summary>
        private sealed class HistogramLog
        {
            private readonly object _lock = new();
            private readonly List<(HistogramData Bins, ulong Generation, ViewportHostRole Role)> _events = new();
            private TaskCompletionSource<bool> _next =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public HistogramLog(GreyCardViewportHost host) => host.HistogramReady += OnReady;

            private void OnReady(HistogramData bins, ulong generation, ViewportHostRole role)
            {
                lock (_lock)
                {
                    _events.Add((bins, generation, role));
                    _next.TrySetResult(true);
                    _next = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            public int Count
            {
                get
                {
                    lock (_lock) return _events.Count;
                }
            }

            public (HistogramData Bins, ulong Generation, ViewportHostRole Role) At(int index)
            {
                lock (_lock) return _events[index];
            }

            public async Task<(HistogramData Bins, ulong Generation, ViewportHostRole Role)>
                NextAsync(TimeSpan timeout)
            {
                Task wait;
                lock (_lock)
                {
                    if (_events.Count > 0)
                    {
                        return _events[^1];
                    }
                    wait = _next.Task;
                }
                await wait.WaitAsync(timeout);
                lock (_lock) return _events[^1];
            }
        }

        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private static ViewportHostRequest Request(
            int targetWidth = 50, int targetHeight = 40,
            ulong generation = 1, bool interactive = false)
        {
            return new ViewportHostRequest(
                (IntPtr)1, "image-a", 100, 80, new RawEditParameters(), 0f,
                targetWidth, targetHeight, 0.5f, 50f, 40f, generation,
                ViewportHostRole.Fit, "image-a", interactive);
        }

        private static void SetField(object target, string name, object? value) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(target, value);

        private static object? GetField(object target, string name) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(target);

        private static void Warm(GreyCardViewportHost host, ViewportHostRequest request)
        {
            host.WarmInBackground(request);
            host.WaitForWarmAsync().GetAwaiter().GetResult();
        }

        /// <summary>Runs the private histogram loop on this thread: the test
        /// holds `_histogramWorkerRunning` so no real worker drains the
        /// queue, then this makes the pending work deterministic.</summary>
        private static void DrainHistogramWorker(GreyCardViewportHost host) =>
            typeof(GreyCardViewportHost)
                .GetMethod("HistogramLoop", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(host, null);

        private static GreyCardViewportHost Create(FakeApi api) =>
            new(api, new FakeEngine(), preferTwoPass: false, ViewportRenderingPreference.Gpu);

        [Fact]
        public async Task AHeldFrameBufferIsNeverHandedOutAgain()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());

            ViewportHostResult first = await host.RenderAsync(Request(generation: 2), CancellationToken.None);
            Assert.NotNull(first.Frame);
            byte[] firstBytes = first.Frame!.BgraBytes;
            byte[] snapshot = (byte[])firstBytes.Clone();

            // The caller still shows the first frame: the next frames must get
            // other buffers, and the shown one's bytes must not move.
            ViewportHostResult second = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            ViewportHostResult third = await host.RenderAsync(Request(generation: 4), CancellationToken.None);
            Assert.NotNull(second.Frame);
            Assert.NotNull(third.Frame);
            Assert.NotSame(firstBytes, second.Frame!.BgraBytes);
            Assert.NotSame(firstBytes, third.Frame!.BgraBytes);
            Assert.NotSame(second.Frame.BgraBytes, third.Frame.BgraBytes);
            Assert.Equal(snapshot, firstBytes);
            Assert.Equal(snapshot, first.Frame.BgraBytes);

            // Released frames go back to the pool; the first returned buffer
            // for a size is the one kept.
            host.ReleaseFrame(second.Frame, interactive: false, ViewportHostRole.Fit);
            host.ReleaseFrame(first.Frame, interactive: false, ViewportHostRole.Fit);
            host.ReleaseFrame(third.Frame, interactive: false, ViewportHostRole.Fit);
            ViewportHostResult fourth = await host.RenderAsync(Request(generation: 5), CancellationToken.None);
            Assert.NotNull(fourth.Frame);
            Assert.Same(second.Frame.BgraBytes, fourth.Frame!.BgraBytes);
            host.ReleaseFrame(fourth.Frame, interactive: false, ViewportHostRole.Fit);
        }

        [Fact]
        public async Task ACancelledRequestReturnsItsFrameBuffer()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            api.RenderEntered = new ManualResetEventSlim(false);
            api.RenderGate = new ManualResetEventSlim(false);

            using var cts = new CancellationTokenSource();
            Task<ViewportHostResult> first = host.RenderAsync(Request(generation: 2), cts.Token);
            Assert.True(api.RenderEntered.Wait(Wait), "the first frame did not start");
            cts.Cancel();
            ViewportHostResult cancelled = await first.WaitAsync(Wait);
            Assert.True(cancelled.Superseded);
            Assert.Null(cancelled.Frame);

            // Let the worker finish the abandoned draw: its buffer must come
            // back before the next same-size frame, which reuses it.
            api.RenderGate.Set();
            ViewportHostResult second = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            Assert.NotNull(second.Frame);
            Assert.Equal(2, api.FrameBuffers.Count);
            Assert.Same(api.FrameBuffers[0], api.FrameBuffers[1]);
            host.ReleaseFrame(second.Frame!, interactive: false, ViewportHostRole.Fit);
        }

        [Fact]
        public async Task ASuspendedInFlightFrameReturnsItsBuffer()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            api.RenderEntered = new ManualResetEventSlim(false);
            api.RenderGate = new ManualResetEventSlim(false);

            Task<ViewportHostResult> first = host.RenderAsync(Request(generation: 2), CancellationToken.None);
            Assert.True(api.RenderEntered.Wait(Wait), "the first frame did not start");
            host.Suspend();
            api.RenderGate.Set();
            ViewportHostResult discarded = await first.WaitAsync(Wait);
            Assert.True(discarded.Superseded);
            Assert.Null(discarded.Frame);

            host.Resume();
            ViewportHostResult second = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            Assert.NotNull(second.Frame);
            Assert.Equal(2, api.FrameBuffers.Count);
            Assert.Same(api.FrameBuffers[0], api.FrameBuffers[1]);
            host.ReleaseFrame(second.Frame!, interactive: false, ViewportHostRole.Fit);
        }

        [Fact]
        public async Task ReleaseFrameTwiceDoesNotPoolTheBufferTwice()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());

            ViewportHostResult first = await host.RenderAsync(Request(generation: 2), CancellationToken.None);
            Assert.NotNull(first.Frame);
            host.ReleaseFrame(first.Frame!, interactive: false, ViewportHostRole.Fit);
            host.ReleaseFrame(first.Frame!, interactive: false, ViewportHostRole.Fit);

            var pool = (Dictionary<int, byte[]>)GetField(host, "_frameScratch")!;
            var order = (List<int>)GetField(host, "_frameScratchOrder")!;
            Assert.Single(pool);
            Assert.Single(order);

            // One checkout removes the only entry: a second frame of the same
            // size while it is held gets a fresh buffer, not the held one.
            ViewportHostResult second = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            ViewportHostResult third = await host.RenderAsync(Request(generation: 4), CancellationToken.None);
            Assert.NotNull(second.Frame);
            Assert.NotNull(third.Frame);
            Assert.Same(first.Frame.BgraBytes, second.Frame!.BgraBytes);
            Assert.NotSame(second.Frame.BgraBytes, third.Frame!.BgraBytes);
            host.ReleaseFrame(second.Frame, interactive: false, ViewportHostRole.Fit);
            host.ReleaseFrame(third.Frame, interactive: false, ViewportHostRole.Fit);
        }

        [Fact]
        public async Task ADisposedHostReturnsAnInFlightFrameBuffer()
        {
            var api = new FakeApi();
            GreyCardViewportHost host = Create(api);
            try
            {
                Warm(host, Request());
                api.RenderEntered = new ManualResetEventSlim(false);
                api.RenderGate = new ManualResetEventSlim(false);

                Task<ViewportHostResult> frame = host.RenderAsync(
                    Request(generation: 2), CancellationToken.None);
                Assert.True(api.RenderEntered.Wait(Wait), "the frame did not start");
                host.Dispose();
                api.RenderGate.Set();
                ViewportHostResult discarded = await frame.WaitAsync(Wait);
                Assert.Null(discarded.Frame);

                // The draw finished after the dispose: its buffer is back in
                // the pool instead of leaking with the abandoned frame.
                var pool = (Dictionary<int, byte[]>)GetField(host, "_frameScratch")!;
                Assert.True(pool.TryGetValue(50 * 40 * 4, out byte[]? pooled));
                Assert.Same(api.FrameBuffers[0], pooled);
            }
            finally
            {
                host.Dispose();
            }
        }

        [Fact]
        public async Task AnAbiMismatchFrameFallsBackToTheCpuPreview()
        {
            // The host's bitmap is Bgra8888 and the only order it accepts from
            // the native viewport is BGRA8; RGBA8 is the one it refuses.
            Assert.Equal(1u, GreyCardNative.ViewportPixelFormatRgba8);
            Assert.Equal(2u, GreyCardNative.ViewportPixelFormatBgra8);
            Assert.Equal(6, GreyCardNative.ErrAbi);

            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            api.RenderCode = GreyCardNative.ErrAbi;

            ViewportHostResult refused = await host.RenderAsync(Request(generation: 2), CancellationToken.None);
            Assert.Null(refused.Frame);
            Assert.False(refused.Superseded);
            Assert.Contains("the viewport render failed", refused.FallbackReason);
            Assert.StartsWith("CPU:", refused.Status);
            Assert.NotNull(host.FailedReason);

            // The failed viewport is gone and the host stays on the CPU path.
            int renders = api.RenderCalls;
            ViewportHostResult again = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            Assert.Null(again.Frame);
            Assert.Equal(renders, api.RenderCalls);
        }

        [Fact]
        public async Task HistogramReadyComesAfterTheFrameAndNamesIt()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            var log = new HistogramLog(host);

            ViewportHostResult result = await host.RenderAsync(Request(generation: 7), CancellationToken.None);
            Assert.NotNull(result.Frame);
            // The frame is delivered while nothing has been queued for the
            // histogram: ReleaseFrame is what starts it.
            Assert.Equal(0, log.Count);

            host.ReleaseFrame(result.Frame!, interactive: false, ViewportHostRole.Fit);
            var made = await log.NextAsync(Wait);
            Assert.Equal(7UL, made.Generation);
            Assert.Equal(ViewportHostRole.Fit, made.Role);
            Assert.NotSame(result.Frame.Histogram, made.Bins);
            Assert.Equal(
                GreyCardRenderEngine.BuildHistogram(api.LastFrameSnapshot!).Luma, made.Bins.Luma);
        }

        [Fact]
        public async Task TheNewestReleasedFrameWinsTheQueuedHistogram()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            var log = new HistogramLog(host);
            // Hold the worker so the queue state is the test's to decide.
            SetField(host, "_histogramWorkerRunning", true);

            ViewportHostResult first = await host.RenderAsync(Request(generation: 2), CancellationToken.None);
            host.ReleaseFrame(first.Frame!, interactive: false, ViewportHostRole.Fit);
            ViewportHostResult second = await host.RenderAsync(Request(generation: 3), CancellationToken.None);
            host.ReleaseFrame(second.Frame!, interactive: false, ViewportHostRole.Fit);
            // The first frame's buffer is still held by the queued histogram
            // work, so it is not available to the next render yet.
            Assert.NotSame(first.Frame!.BgraBytes, second.Frame!.BgraBytes);

            DrainHistogramWorker(host);
            Assert.Equal(1, log.Count);
            var made = log.At(0);
            Assert.Equal(3UL, made.Generation);
            Assert.Equal(
                GreyCardRenderEngine.BuildHistogram(api.LastFrameSnapshot!).Luma, made.Bins.Luma);

            // The replaced frame's buffer went back to the pool at once.
            ViewportHostResult third = await host.RenderAsync(Request(generation: 4), CancellationToken.None);
            Assert.NotNull(third.Frame);
            Assert.Same(first.Frame!.BgraBytes, third.Frame!.BgraBytes);
            host.ReleaseFrame(third.Frame, interactive: false, ViewportHostRole.Fit);
        }

        [Fact]
        public async Task ASettleHistogramIsNotPushedOutByALaterInteractiveTick()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            var log = new HistogramLog(host);
            SetField(host, "_histogramWorkerRunning", true);

            ViewportHostResult settle = await host.RenderAsync(
                Request(generation: 2, interactive: false), CancellationToken.None);
            host.ReleaseFrame(settle.Frame!, interactive: false, ViewportHostRole.Fit);
            // A slider tick right behind the settle: capped and behind a
            // settle, so it is dropped and its buffer returns.
            SetField(host, "_lastHistogramTicks", Environment.TickCount64);
            ViewportHostResult tick = await host.RenderAsync(
                Request(generation: 3, interactive: true), CancellationToken.None);
            host.ReleaseFrame(tick.Frame!, interactive: true, ViewportHostRole.Fit);

            DrainHistogramWorker(host);
            Assert.Equal(1, log.Count);
            Assert.Equal(2UL, log.At(0).Generation);
            Assert.NotEqual(
                GreyCardRenderEngine.BuildHistogram(api.LastFrameSnapshot!).Luma,
                log.At(0).Bins.Luma);
        }

        [Fact]
        public async Task AnInteractiveFrameInsideTheCapSkipsTheHistogram()
        {
            var api = new FakeApi();
            using var host = Create(api);
            Warm(host, Request());
            var log = new HistogramLog(host);
            SetField(host, "_histogramWorkerRunning", true);
            SetField(host, "_lastHistogramTicks", Environment.TickCount64);

            ViewportHostResult capped = await host.RenderAsync(
                Request(generation: 2, interactive: true), CancellationToken.None);
            host.ReleaseFrame(capped.Frame!, interactive: true, ViewportHostRole.Fit);
            Assert.Null(GetField(host, "_histogramPending"));

            // Past the cap the same interactive frame is queued.
            SetField(host, "_lastHistogramTicks",
                Environment.TickCount64 - GreyCardViewportHost.InteractiveHistogramIntervalMs - 1);
            ViewportHostResult past = await host.RenderAsync(
                Request(generation: 3, interactive: true), CancellationToken.None);
            host.ReleaseFrame(past.Frame!, interactive: true, ViewportHostRole.Fit);
            Assert.NotNull(GetField(host, "_histogramPending"));

            DrainHistogramWorker(host);
            Assert.Equal(1, log.Count);
            Assert.Equal(3UL, log.At(0).Generation);
        }
    }
}
