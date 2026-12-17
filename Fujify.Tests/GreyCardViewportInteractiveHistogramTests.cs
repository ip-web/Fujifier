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
    /// Part 3: the host's interactive frame contract. A slider frame may
    /// reuse the last histogram while it is younger than the cap (the cap is
    /// a ~10 Hz budget), but every settle frame recomputes it exactly. The
    /// read-back scratch is checked out for one frame and returned, and the
    /// pool evicts the least recently used size instead of clearing every
    /// buffer when a fifth size appears.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportInteractiveHistogramTests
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

            public int SetSourceCalls;
            public int RenderCalls;
            public int LastTargetWidth;
            public int LastTargetHeight;
            public byte[]? LastRgbaSnapshot;
            public readonly List<byte[]> RgbaBuffers = new();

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
                RgbaBuffers.Add(rgba);
                // A flat pattern that differs per render, so a reused
                // histogram is distinguishable from an exact one.
                for (int i = 0; i + 3 < rgba.Length; i += 4)
                {
                    rgba[i] = (byte)(RenderCalls * 53);
                    rgba[i + 1] = (byte)(RenderCalls * 97);
                    rgba[i + 2] = (byte)(RenderCalls * 131);
                    rgba[i + 3] = 255;
                }
                LastRgbaSnapshot = (byte[])rgba.Clone();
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
                byte[] rgba, long readbackBytes)
            {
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
            bool interactive,
            int targetWidth = 50,
            int targetHeight = 40,
            RawEditParameters? edit = null,
            ulong generation = 1)
        {
            return new ViewportHostRequest(
                (IntPtr)1, "image-a", 100, 80, edit ?? new RawEditParameters(), 0f,
                targetWidth, targetHeight, 0.5f, 50f, 40f, generation,
                ViewportHostRole.Fit, "image-a", interactive);
        }

        private static void SetField(object target, string name, object? value) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(target, value);

        private static void Warm(GreyCardViewportHost host, ViewportHostRequest request)
        {
            host.WarmInBackground(request);
            host.WaitForWarmAsync().GetAwaiter().GetResult();
        }

        private static byte[] BgraOf(byte[] rgba)
        {
            var bgra = new byte[rgba.Length];
            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                bgra[i] = rgba[i + 2];
                bgra[i + 1] = rgba[i + 1];
                bgra[i + 2] = rgba[i];
                bgra[i + 3] = 255;
            }
            return bgra;
        }

        [Fact]
        public void TheInteractiveHistogramCapIsAboutTenHertz()
        {
            Assert.InRange(GreyCardViewportHost.InteractiveHistogramIntervalMs, 50, 200);
        }

        [Fact]
        public async Task AnInteractiveFrameReusesTheHistogramWithinTheCap()
        {
            var api = new FakeApi();
            using var host = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false, ViewportRenderingPreference.Gpu);
            Warm(host, Request(interactive: false));

            ViewportHostResult first = await host.RenderAsync(
                Request(interactive: true, generation: 2), CancellationToken.None);
            Assert.NotNull(first.Frame);

            // A second interactive frame inside the cap reuses the first
            // histogram even though its pixels differ.
            SetField(host, "_lastInteractiveHistogramTicks", Environment.TickCount64);
            ViewportHostResult second = await host.RenderAsync(
                Request(interactive: true, generation: 3), CancellationToken.None);
            Assert.NotNull(second.Frame);
            Assert.Same(first.Frame!.Histogram, second.Frame!.Histogram);
            Assert.NotEqual(
                GreyCardRenderEngine.BuildHistogram(BgraOf(api.LastRgbaSnapshot!)).Luma,
                second.Frame.Histogram.Luma);

            // Past the cap the next interactive frame is exact again.
            SetField(host, "_lastInteractiveHistogramTicks",
                Environment.TickCount64 - GreyCardViewportHost.InteractiveHistogramIntervalMs - 1);
            ViewportHostResult third = await host.RenderAsync(
                Request(interactive: true, generation: 4), CancellationToken.None);
            Assert.NotNull(third.Frame);
            Assert.NotSame(first.Frame.Histogram, third.Frame!.Histogram);
            HistogramData exact = GreyCardRenderEngine.BuildHistogram(BgraOf(api.LastRgbaSnapshot!));
            Assert.Equal(exact.Luma, third.Frame.Histogram.Luma);
            Assert.Equal(exact.R, third.Frame.Histogram.R);
        }

        [Fact]
        public async Task ASettleFrameAlwaysComputesTheExactHistogram()
        {
            var api = new FakeApi();
            using var host = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false, ViewportRenderingPreference.Gpu);
            Warm(host, Request(interactive: false));

            ViewportHostResult interactive = await host.RenderAsync(
                Request(interactive: true, generation: 2), CancellationToken.None);
            Assert.NotNull(interactive.Frame);

            // The settle request right after the drag is not interactive: it
            // must not reuse the capped drag histogram.
            SetField(host, "_lastInteractiveHistogramTicks", Environment.TickCount64);
            ViewportHostResult settle = await host.RenderAsync(
                Request(interactive: false, generation: 3), CancellationToken.None);
            Assert.NotNull(settle.Frame);
            Assert.NotSame(interactive.Frame!.Histogram, settle.Frame!.Histogram);

            HistogramData exact = GreyCardRenderEngine.BuildHistogram(BgraOf(api.LastRgbaSnapshot!));
            Assert.Equal(exact.Luma, settle.Frame.Histogram.Luma);
            Assert.Equal(exact.R, settle.Frame.Histogram.R);
            Assert.Equal(exact.G, settle.Frame.Histogram.G);
            Assert.Equal(exact.B, settle.Frame.Histogram.B);
        }

        [Fact]
        public async Task TheScratchIsReturnedAfterEachFrame()
        {
            var api = new FakeApi();
            using var host = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false, ViewportRenderingPreference.Gpu);
            Warm(host, Request(interactive: false));

            await host.RenderAsync(Request(interactive: false, generation: 2), CancellationToken.None);
            await host.RenderAsync(Request(interactive: false, generation: 3), CancellationToken.None);

            Assert.Equal(2, api.RgbaBuffers.Count);
            Assert.Same(api.RgbaBuffers[0], api.RgbaBuffers[1]);
        }

        [Fact]
        public async Task ThePoolEvictsTheLeastRecentlyUsedSize()
        {
            var api = new FakeApi();
            using var host = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false, ViewportRenderingPreference.Gpu);
            Warm(host, Request(interactive: false));

            for (int i = 0; i < 5; i++)
            {
                await host.RenderAsync(
                    Request(interactive: false, targetWidth: 40 + i * 10, targetHeight: 30,
                        generation: (ulong)(2 + i)),
                    CancellationToken.None);
            }

            // The fifth size evicts only the oldest (the first) size; the
            // second size is still pooled and is reused.
            await host.RenderAsync(
                Request(interactive: false, targetWidth: 50, targetHeight: 30, generation: 10),
                CancellationToken.None);
            Assert.Equal(6, api.RgbaBuffers.Count);
            Assert.Same(api.RgbaBuffers[1], api.RgbaBuffers[5]);
            Assert.NotSame(api.RgbaBuffers[0], api.RgbaBuffers[5]);
        }
    }
}
