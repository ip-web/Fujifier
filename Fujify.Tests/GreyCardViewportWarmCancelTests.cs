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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 4: the warm epoch. A speculative (idle) warm must yield to the
    /// user: cancelling drops the queue, stops the in-flight warm before it
    /// uploads, and a newer warm for the same role supersedes the older
    /// develop. The fake ABI and engine gate the develop deterministically,
    /// so no sleep or timing assertion is involved.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportWarmCancelTests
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
            public float LastPreparedClarity;
            public ManualResetEventSlim? ReadEntered;
            public ManualResetEventSlim? ReadGate;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                LastPreparedClarity = edit.Clarity;
            }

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

        private static ViewportHostRequest Request(
            ViewportHostRole role,
            RawEditParameters edit,
            ulong generation = 1,
            string identity = "source-a")
        {
            return new ViewportHostRequest(
                (IntPtr)1, identity, 100, 80, edit, 0f, 50, 40, 0.5f,
                50f, 40f, generation, role, "image-a");
        }

        private static (GreyCardViewportHost Host, FakeApi Api, FakeEngine Engine) Create()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            return (new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu), api, engine);
        }

        [Fact]
        public async Task CancelWarmStopsTheInFlightWarmBeforeTheUpload()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(ViewportHostRole.Fit, new RawEditParameters()));
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                int before = host.WarmEpoch;
                host.CancelWarm();
                Assert.True(host.WarmEpoch > before, "CancelWarm must advance the warm epoch");

                engine.ReadGate.Set();
                await host.WaitForWarmAsync();

                // The develop finished but its result was not uploaded: the
                // cancelled warm left no source behind.
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(0, api.SetSourceCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsWarmActive);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task CancelWarmAlsoDropsTheQueuedOtherRole()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(ViewportHostRole.Fit, new RawEditParameters()));
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                host.WarmInBackground(Request(
                    ViewportHostRole.Roi, new RawEditParameters(), generation: 2, identity: "roi"));
                host.CancelWarm();

                engine.ReadGate.Set();
                await host.WaitForWarmAsync();

                // Neither the in-flight fit nor the queued ROI was uploaded.
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(0, api.SetSourceCalls);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.False(host.IsWarmActive);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task ANewerWarmForTheSameRoleSupersedesTheOlderDevelop()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(
                    ViewportHostRole.Fit, new RawEditParameters { Clarity = 10f }));
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                host.WarmInBackground(Request(
                    ViewportHostRole.Fit, new RawEditParameters { Clarity = 20f }, generation: 2));

                engine.ReadGate.Set();
                await host.WaitForWarmAsync();

                // The older develop ran, but only the newest edit was uploaded.
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.Equal(20f, engine.LastPreparedClarity);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task AFrameCancelsTheSpeculativeWarmItFindsHoldingTheLock()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(ViewportHostRole.Fit, new RawEditParameters()));
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                int before = host.WarmEpoch;

                // The frame needs a different developed source, so it outranks
                // the speculative warm: it cancels it and gives it a bounded
                // chance to leave the render lock, then answers "warming"
                // instead of waiting on the develop.
                ViewportHostResult result = await host.RenderAsync(
                    Request(ViewportHostRole.Fit, new RawEditParameters { Clarity = 25f }, generation: 9),
                    CancellationToken.None);
                Assert.True(result.Warming);
                Assert.Null(result.Frame);
                Assert.True(host.WarmEpoch > before, "the frame must cancel the warm");

                engine.ReadGate.Set();
                await host.WaitForWarmAsync();
                Assert.Equal(0, api.SetSourceCalls);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task AFrameKeepsAWarmThatDevelopsItsOwnSource()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                var request = Request(ViewportHostRole.Fit, new RawEditParameters());
                host.WarmInBackground(request);
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                int epoch = host.WarmEpoch;

                // The warm is this frame's own warm-up: cancelling it would
                // only repeat the develop, so the frame leaves it alone.
                Task<ViewportHostResult> frame = host.RenderAsync(request, CancellationToken.None);
                // The gate stays closed: the frame must decide about the warm
                // before the develop can finish, so the epoch is deterministic.
                await frame.WaitAsync(TimeSpan.FromSeconds(10));
                engine.ReadGate.Set();
                await host.WaitForWarmAsync().WaitAsync(TimeSpan.FromSeconds(10));

                Assert.Equal(epoch, host.WarmEpoch);
                Assert.Equal(1, api.SetSourceCalls);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task AFrameCancelsAWarmForADifferentEdit()
        {
            var (host, api, engine) = Create();
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(ViewportHostRole.Fit, new RawEditParameters()));
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                int epoch = host.WarmEpoch;

                // A different developed source: the warm result would be
                // useless to this frame, so the frame cancels it.
                Task<ViewportHostResult> frame = host.RenderAsync(
                    Request(ViewportHostRole.Fit, new RawEditParameters { Clarity = 25f }, generation: 9),
                    CancellationToken.None);
                // The gate stays closed: the frame decides about the warm
                // before the develop can finish, so the epoch is deterministic.
                await frame.WaitAsync(TimeSpan.FromSeconds(10));
                engine.ReadGate.Set();
                await host.WaitForWarmAsync().WaitAsync(TimeSpan.FromSeconds(10));

                Assert.NotEqual(epoch, host.WarmEpoch);
                Assert.Equal(0, api.SetSourceCalls);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task ACancelWithNothingRunningStillLeavesTheHostUsable()
        {
            var (host, api, engine) = Create();
            try
            {
                int before = host.WarmEpoch;
                host.CancelWarm();
                Assert.True(host.WarmEpoch > before);
                Assert.False(host.IsWarmActive);

                host.WarmInBackground(Request(ViewportHostRole.Fit, new RawEditParameters()));
                await host.WaitForWarmAsync();

                Assert.Equal(1, api.SetSourceCalls);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsWarmActive);
            }
            finally
            {
                host.Dispose();
            }
        }
    }
}
