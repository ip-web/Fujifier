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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4b independent tests with the fake ABI and engine: one retry at
    /// most on create and on source upload, the counters, the per-image latch,
    /// the session safety net, the throttled budget refresh and the slot
    /// memory report. No GPU, no sleeps.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportPressureTests
    {
        private const long Gib = 1024L * 1024 * 1024;
        private const long Mib = 1024L * 1024;

        private sealed class FakeApi : IGreyCardViewportApi
        {
            public GreyCardNative.GreyCardViewportAdapter? Adapter =
                new(true, "Fake GPU", GreyCardNative.GreyCardViewportBackend.Vulkan,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    16384, 2048, 1UL << 30, 8, 8, 65536,
                    true, true, true, true, true, true);

            public int CreateFailuresRemaining;
            public int SourceFailuresRemaining;
            public int CreateCalls;
            public int DestroyCalls;
            public int SetSourceCalls;
            public int SetViewCalls;
            public int RenderCalls;
            public long MemoryPerViewport;
            public readonly HashSet<IntPtr> Live = new();

            private int _nextHandle = 100;
            private int _lastTargetWidth;
            private int _lastTargetHeight;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() => Adapter;

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) =>
                new(GreyCardNative.GreyCardViewportMode.SinglePass, sourceWidth, sourceHeight,
                    Math.Max(1, maxEdge), Math.Max(1, maxEdge / 2),
                    GreyCardNative.GreyCardViewportIntermediate.None, 0UL,
                    "pressure test plan");

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                if (CreateFailuresRemaining > 0)
                {
                    CreateFailuresRemaining--;
                    viewport = IntPtr.Zero;
                    error = "out of device memory";
                    return GreyCardNative.ErrNotImplemented;
                }
                error = string.Empty;
                viewport = (IntPtr)Interlocked.Increment(ref _nextHandle);
                Live.Add(viewport);
                return GreyCardNative.Ok;
            }

            public void Destroy(IntPtr viewport)
            {
                DestroyCalls++;
                Live.Remove(viewport);
            }

            public bool SetSource(
                IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                if (SourceFailuresRemaining > 0)
                {
                    SourceFailuresRemaining--;
                    error = "out of device memory";
                    return false;
                }
                error = string.Empty;
                return true;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                SetViewCalls++;
                _lastTargetWidth = targetWidth;
                _lastTargetHeight = targetHeight;
                error = string.Empty;
                return true;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width,
                out int height, long readbackBytes, out string error)
            {
                RenderCalls++;
                width = Math.Max(1, _lastTargetWidth);
                height = Math.Max(1, _lastTargetHeight);
                error = string.Empty;
                return GreyCardNative.Ok;
            }

            public long QueryMemory(IntPtr viewport) => MemoryPerViewport;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks => false;
            public int ReadCalls;
            public int PrepareCalls;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect) =>
                PrepareCalls++;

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

        private sealed class FakeProbe : IViewportMemoryProbe
        {
            public ViewportMemorySnapshot Snapshot = ViewportMemorySnapshot.Unknown;
            public int Calls;

            public ViewportMemorySnapshot Query(
                string? adapterName, GreyCardNative.GreyCardViewportBackend backend,
                GreyCardNative.GreyCardViewportAdapterType adapterType)
            {
                Calls++;
                return Snapshot;
            }
        }

        private static ViewportHostRequest Request(
            ViewportHostRole role, string identity,
            int sourceWidth = 100, int sourceHeight = 80, string imageKey = "image-a") =>
            new((IntPtr)1, identity, sourceWidth, sourceHeight, new RawEditParameters(),
                0f, 50, 40, 0.5f, sourceWidth / 2f, sourceHeight / 2f, 1, role, imageKey);

        private static async Task WarmAsync(
            GreyCardViewportHost host, ViewportHostRequest request)
        {
            host.WarmInBackground(request);
            await host.WaitForWarmAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }

        private static GreyCardViewportHost Create(
            FakeApi api, FakeEngine engine, ViewportSessionSafety? session = null,
            IViewportMemoryProbe? probe = null, ViewportSourceCache? cache = null) =>
            new(api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: session ?? new ViewportSessionSafety(),
                memoryProbe: probe, sourceCache: cache);

        [Fact]
        public async Task ACreateRetryThatFailsAgainStopsAfterOneRetry()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            using var host = Create(api, engine);
            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit"));

            Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
            int creates = api.CreateCalls;
            api.CreateFailuresRemaining = 2; // the first attempt and the retry fail

            await WarmAsync(host, Request(ViewportHostRole.Roi, "roi", 200, 160));

            Assert.Equal(creates + 2, api.CreateCalls); // exactly one retry, no loop
            Assert.Equal(1, host.AllocationRetries);
            Assert.Equal(0, host.AllocationRetrySuccesses);
            Assert.Equal(1, host.PressureEvictions);
            Assert.Contains("allocation failed", host.LastPressureEvictionNote);
            Assert.NotNull(host.FailedReason);
            Assert.Contains("out of device memory", host.FailedReason);
            Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
            Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
            Assert.Equal(1, api.DestroyCalls); // the evicted fit viewport
            Assert.Empty(api.Live);

            // The latch answers the next request without touching the ABI.
            int createsAfterFailure = api.CreateCalls;
            ViewportHostResult latched = await host.RenderAsync(
                Request(ViewportHostRole.Roi, "roi", 200, 160), CancellationToken.None);
            Assert.Null(latched.Frame);
            Assert.Contains("out of device memory", latched.FallbackReason);
            Assert.Equal(createsAfterFailure, api.CreateCalls);
        }

        [Fact]
        public async Task AnUploadRetryThatFailsAgainStopsAfterOneRetryAndLatchesTheImage()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            using var host = Create(api, engine);
            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit"));

            int uploads = api.SetSourceCalls;
            api.SourceFailuresRemaining = 2; // the upload and its retry fail
            ViewportHostRequest roi = Request(ViewportHostRole.Roi, "roi", 200, 160);

            await WarmAsync(host, roi);

            Assert.Equal(uploads + 2, api.SetSourceCalls);
            Assert.Equal(1, host.AllocationRetries);
            Assert.Equal(0, host.AllocationRetrySuccesses);
            // The second failure found nothing but the viewport being
            // allocated: it never evicts itself and never retries again.
            Assert.Equal(1, host.PressureEvictions);
            Assert.Null(host.FailedReason); // a warm failure, not a host failure
            Assert.Equal(2, api.DestroyCalls); // evicted fit + the failed roi
            Assert.Empty(api.Live);

            // The warm-failure latch answers exactly one render, with no
            // develop, and then the next render asks for a warm again.
            int reads = engine.ReadCalls;
            ViewportHostResult latched = await host.RenderAsync(roi, CancellationToken.None);
            Assert.Null(latched.Frame);
            Assert.Contains("could not be uploaded", latched.FallbackReason);
            Assert.Equal(reads, engine.ReadCalls);

            ViewportHostResult next = await host.RenderAsync(roi, CancellationToken.None);
            Assert.True(next.Warming);
            Assert.Equal(reads, engine.ReadCalls);
        }

        [Fact]
        public async Task TheBudgetRefreshIsPendingButThrottledAfterAnEviction()
        {
            var api = new FakeApi { MemoryPerViewport = 100 * 1024 };
            var probe = new FakeProbe
            {
                // 87.5% of 200 KiB, so two 100 KiB viewports do not fit.
                Snapshot = new ViewportMemorySnapshot(200 * 1024, 0, 0, "fake")
            };
            using var host = Create(api, new FakeEngine(), probe: probe);

            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit", 10, 8));
            Assert.Equal(1, host.BudgetQueries);
            Assert.False(host.BudgetRefreshPendingForTests);

            await WarmAsync(host, Request(ViewportHostRole.Roi, "roi", 10, 8));

            Assert.True(host.Evictions >= 1);
            // The stale picture is marked for a re-query, but the 1 s throttle
            // keeps it from running on the very next frame.
            Assert.True(host.BudgetRefreshPendingForTests);
            Assert.Equal(1, host.BudgetQueries);
            Assert.Equal(1, probe.Calls);
            Assert.Equal(probe.Snapshot, host.MemorySnapshot);
            Assert.Equal("fake", host.MemoryBudgetSource);
        }

        [Fact]
        public async Task TheDevelopedSourceCacheGetsTheCpuSideShare()
        {
            var cache = new ViewportSourceCache();
            var probe = new FakeProbe
            {
                Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
            };
            using var host = Create(new FakeApi(), new FakeEngine(), probe: probe, cache: cache);

            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit"));

            Assert.Equal((long)(16.0 * Gib * 0.25), cache.BudgetBytes);
            Assert.Equal(
                (long)(7.0 * Gib * 0.875 + 16.0 * Gib * 0.25),
                host.MemoryBudgetBytes);
        }

        [Fact]
        public async Task TheSlotMemoryReportMatchesTheWarmSlots()
        {
            var api = new FakeApi { MemoryPerViewport = 64 * 1024 };
            using var host = Create(api, new FakeEngine());
            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit", imageKey: "fit-image"));
            await WarmAsync(host, Request(ViewportHostRole.Roi, "roi", 200, 160, imageKey: "roi-image"));

            ViewportSlotMemory[] slots = host.SlotMemoryForTests();

            Assert.Equal(2, slots.Length);
            ViewportSlotMemory fit = slots.Single(slot => slot.Role == ViewportHostRole.Fit);
            Assert.Equal("fit-image", fit.ImageKey);
            Assert.Equal(100, fit.DevelopedWidth);
            Assert.Equal(80, fit.DevelopedHeight);
            Assert.Equal(100L * 80 * 3 * sizeof(float), fit.SourceBytes);
            Assert.Equal(64 * 1024, fit.GpuBytes);
            Assert.Equal(fit.SourceBytes + fit.GpuBytes, fit.ResidentBytes);
            ViewportSlotMemory roi = slots.Single(slot => slot.Role == ViewportHostRole.Roi);
            Assert.Equal("roi-image", roi.ImageKey);
            Assert.Equal(200, roi.DevelopedWidth);
            Assert.Equal(160, roi.DevelopedHeight);
            Assert.Equal(host.ResidentBytes, slots.Sum(slot => slot.ResidentBytes));
        }

        [Fact]
        public async Task ALargeAdapterBudgetDoesNotEvict()
        {
            // 7 GiB of adapter budget: two 2 GiB viewports fit, where the old
            // fixed 3 GiB discrete budget would have evicted one.
            var api = new FakeApi { MemoryPerViewport = 2 * Gib };
            var probe = new FakeProbe
            {
                Snapshot = new ViewportMemorySnapshot(8 * Gib, 0, 0, "fake")
            };
            using var host = Create(api, new FakeEngine(), probe: probe);

            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit", 10, 8));
            await WarmAsync(host, Request(ViewportHostRole.Roi, "roi", 10, 8));

            Assert.Equal(0, host.Evictions);
            Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
            Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
            Assert.True(host.MemoryBudgetBytes > 3 * Gib);
        }

        [Fact]
        public async Task TheAdapterDescriptionIsUsedBeforeTheOldDefaults()
        {
            var probe = new FakeProbe
            {
                Snapshot = new ViewportMemorySnapshot(0, 0, 0, "dxgi-desc", GpuTotalBytes: 12 * Gib)
            };
            using var host = Create(new FakeApi(), new FakeEngine(), probe: probe);

            await WarmAsync(host, Request(ViewportHostRole.Fit, "fit"));

            Assert.Equal((long)(12.0 * Gib * 0.5 * 0.875), host.MemoryBudgetBytes);
            Assert.Equal("dxgi-desc", host.MemoryBudgetSource);
        }

        [Fact]
        public async Task TheSessionSafetyNetStillTripsAfterRetries()
        {
            var session = new ViewportSessionSafety();
            for (int i = 0; i < 3; i++)
            {
                var api = new FakeApi();
                using var host = Create(api, new FakeEngine(), session);
                await WarmAsync(host, Request(
                    ViewportHostRole.Fit, $"fit-{i}", imageKey: $"image-{i}"));

                int creates = api.CreateCalls;
                api.CreateFailuresRemaining = 2;
                await WarmAsync(host, Request(
                    ViewportHostRole.Roi, $"roi-{i}", 200, 160, imageKey: $"image-{i}"));

                Assert.Equal(creates + 2, api.CreateCalls);
                Assert.Equal(1, host.AllocationRetries);
                Assert.NotNull(host.FailedReason);
                if (i < 2)
                {
                    Assert.False(session.IsTripped, $"tripped after {i + 1} failed images");
                }
                else
                {
                    Assert.True(session.IsTripped);
                    Assert.Equal(ViewportSessionSafety.CpuReason, host.FailedReason);
                }
            }
        }
    }
}
