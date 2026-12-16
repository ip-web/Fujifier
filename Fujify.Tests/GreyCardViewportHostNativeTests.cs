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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// V3: the host against ABI 7 on the real adapter. The software
    /// adapter's plan is the CPU fallback; the hardware path follows the
    /// plan's recommended mode, draws a synthetic source and releases
    /// the device on dispose.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardViewportHostNativeTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardViewportHostNativeTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class RealPlanApi : IGreyCardViewportApi
        {
            private readonly uint _flags;

            public RealPlanApi(uint flags) => _flags = flags;

            public int CreateCalls;
            public int DestroyCalls;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() =>
                GreyCardNative.QueryViewportAdapter(_flags);

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags) =>
                GreyCardNative.PlanViewport(sourceWidth, sourceHeight, maxEdge, _flags);

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                viewport = IntPtr.Zero;
                error = "this test does not create a viewport";
                return GreyCardNative.ErrNotImplemented;
            }

            public void Destroy(IntPtr viewport) => DestroyCalls++;

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                error = "not reached";
                return false;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                error = "not reached";
                return false;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                width = 0;
                height = 0;
                error = "not reached";
                return GreyCardNative.ErrNotImplemented;
            }

            public long QueryMemory(IntPtr viewport) => 0;
        }

        private sealed class SyntheticEngine : IViewportHostEngine
        {
            private readonly float[] _rgb;
            private readonly int _width;
            private readonly int _height;

            public SyntheticEngine(int width, int height)
            {
                _width = width;
                _height = height;
                _rgb = new float[width * height * 3];
                for (int i = 0; i < _rgb.Length; i++)
                {
                    _rgb[i] = 0.05f + (i % 97) * 0.002f;
                }
            }

            public IntPtr Handle { get; set; }

            public bool HasMasks { get; set; }
            public int ReadCalls;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                width = _width;
                height = _height;
                error = null;
                return _rgb;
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

        [Fact]
        public async Task TheSoftwareAdapterPlansCpuAndTheHostFallsBack()
        {
            if (!GreyCardNative.IsAvailable)
            {
                Skip("greycard_ffi native library is not available");
                return;
            }
            var software = GreyCardNative.QueryViewportAdapter(GreyCardNative.ViewportForceSoftware);
            Assert.NotNull(software);
            GreyCardNative.GreyCardViewportPlan? plan = GreyCardNative.PlanViewport(
                1029, 685, 1600, GreyCardNative.ViewportForceSoftware);
            Assert.NotNull(plan);
            _output.WriteLine(
                "software plan: mode {0}, reason '{1}', adapter shader {2}",
                plan!.Mode, plan.Reason, software!.ShaderCompiled);
            if (software.ShaderCompiled)
            {
                Assert.NotEqual(GreyCardNative.GreyCardViewportMode.Cpu, plan.Mode);
                return;
            }
            Assert.Equal(GreyCardNative.GreyCardViewportMode.Cpu, plan.Mode);
            Assert.False(string.IsNullOrWhiteSpace(plan.Reason));

            var api = new RealPlanApi(GreyCardNative.ViewportForceSoftware);
            var engine = new SyntheticEngine(1029, 685) { Handle = (IntPtr)1 };
            using var host = new GreyCardViewportHost(api, engine, preferTwoPass: false);
            var request = new ViewportHostRequest(
                (IntPtr)1, "software", 1029, 685, new RawEditParameters(), 0f,
                1029, 685, 1f, 514.5f, 342.5f, 1);
            ViewportHostResult result = await host.RenderAsync(request, CancellationToken.None);
            Assert.Null(result.Frame);
            Assert.False(result.Superseded);
            Assert.False(string.IsNullOrWhiteSpace(result.FallbackReason));
            Assert.Equal(0, api.CreateCalls);
        }

        [Fact]
        public async Task TheRealAdapterQueryRejectsAnOversizedSourceBeforeAnyDevelop()
        {
            if (!GreyCardNative.IsAvailable)
            {
                Skip("greycard_ffi native library is not available");
                return;
            }
            var adapter = GreyCardNative.QueryViewportAdapter();
            var engine = new SyntheticEngine(64, 48) { Handle = (IntPtr)1 };
            using var host = new GreyCardViewportHost(
                new GreyCardViewportApi(), engine, preferTwoPass: false,
                ViewportRenderingPreference.Gpu);
            var request = new ViewportHostRequest(
                (IntPtr)1, "oversized", 12000, 7500, new RawEditParameters(), 0f,
                1600, 1000, 1600f / 12000, 6000f, 3750f, 1);

            ViewportHostResult result = await host.RenderAsync(
                request, CancellationToken.None);

            Assert.Null(result.Frame);
            Assert.False(string.IsNullOrWhiteSpace(result.FallbackReason));
            Assert.Equal(0, engine.ReadCalls);
            if (adapter != null && adapter.Present)
            {
                Assert.Contains("MP", result.FallbackReason);
            }
            else
            {
                Assert.Contains("adapter", result.FallbackReason);
            }
        }

        [Fact]
        public async Task TheHardwareAdapterUsesThePlanRecommendedMode()
        {
            if (!GreyCardNative.IsAvailable)
            {
                Skip("greycard_ffi native library is not available");
                return;
            }
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !adapter.Present || !adapter.ShaderCompiled)
            {
                Skip("no usable viewport adapter");
                return;
            }
            GreyCardNative.GreyCardViewportPlan? plan = GreyCardNative.PlanViewport(256, 192, 256);
            Assert.NotNull(plan);
            if (plan!.Mode == GreyCardNative.GreyCardViewportMode.Cpu)
            {
                Skip("the plan chose the CPU finish: " + plan.Reason);
                return;
            }

            await using var grey = new GreyCardRenderEngine();
            var engine = new SyntheticEngine(256, 192) { Handle = grey.NativeHandle };
            using var host = new GreyCardViewportHost(
                new GreyCardViewportApi(), engine, preferTwoPass: false);
            var request = new ViewportHostRequest(
                (IntPtr)1, "synthetic", 256, 192, new RawEditParameters(), 0f,
                256, 192, 1f, 128f, 96f, 1);

            ViewportHostResult first = await host.RenderAsync(request, CancellationToken.None);
            Assert.True(first.Warming);
            host.WarmInBackground(request);
            await host.WaitForWarmAsync();
            ViewportHostResult result = await host.RenderAsync(request, CancellationToken.None);
            Assert.NotNull(result.Frame);
            _output.WriteLine(
                "viewport: {0}x{1}, mode {2}, readback {3} B, plan mode {4}",
                result.Frame.Width, result.Frame.Height, result.Mode,
                result.ReadbackBytes, plan.Mode);
            Assert.Equal(plan.Mode, result.Mode);
            Assert.Equal(1, host.CreatedViewports);
            Assert.Equal(GBytes(256, 192), result.ReadbackBytes);

            host.Dispose();
            Assert.Equal(1, host.DestroyedViewports);
        }

        private static long GBytes(int width, int height) => (long)width * height * 4;

        private void Skip(string reason) => _output.WriteLine("SKIPPED: " + reason);
    }
}
