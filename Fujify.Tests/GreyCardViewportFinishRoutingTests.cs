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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 3: the host-level contract the interactive routing depends on.
    /// A finish-only control change must keep the uploaded source (a warm
    /// viewport re-renders without a develop or an upload), a develop-affecting
    /// change must invalidate it, the finish stages the WGSL view does not
    /// cover stay on the CPU finish, the status never keeps a stale GPU label
    /// while the CPU path draws, and rapid requests coalesce instead of
    /// growing a queue. The fake ABI and engine make every assertion
    /// deterministic and headless.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportFinishRoutingTests
    {
        private static GreyCardNative.GreyCardViewportPlan Plan(
            GreyCardNative.GreyCardViewportMode mode = GreyCardNative.GreyCardViewportMode.SinglePass) =>
            new(mode, 100, 80, 1600, 1280,
                GreyCardNative.GreyCardViewportIntermediate.None, 0UL, "test reason");

        private sealed class FakeApi : IGreyCardViewportApi
        {
            public Func<uint, uint, uint, GreyCardNative.GreyCardViewportPlan?> Plan =
                (_, _, _) => GreyCardViewportFinishRoutingTests.Plan();

            public GreyCardNative.GreyCardViewportAdapter? Adapter =
                new(true, "Fake GPU", GreyCardNative.GreyCardViewportBackend.Vulkan,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    16384, 2048, 1UL << 30, 8, 8, 65536,
                    true, true, true, true, true, true);

            public int CreateCalls;
            public int DestroyCalls;
            public int PlanCalls;
            public int SetSourceCalls;
            public int SetViewCalls;
            public int RenderCalls;
            public int LastTargetWidth;
            public int LastTargetHeight;
            public readonly List<byte[]> RgbaBuffers = new();

            public ManualResetEventSlim? RenderEntered;
            public ManualResetEventSlim? RenderGate;
            public ManualResetEventSlim? SourceEntered;
            public ManualResetEventSlim? SourceGate;

            private int _nextHandle = 100;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() => Adapter;

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags)
            {
                PlanCalls++;
                return Plan(sourceWidth, sourceHeight, maxEdge);
            }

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
                SourceEntered?.Set();
                SourceGate?.Wait(5000);
                error = string.Empty;
                return true;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                SetViewCalls++;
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
            public bool HasMasks { get; set; }
            public int PrepareCalls;
            public int ReadCalls;
            public int FrameCalls;
            public float LastPreparedContrast;
            public float LastPreparedClarity;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                PrepareCalls++;
                LastPreparedContrast = edit.Contrast;
                LastPreparedClarity = edit.Clarity;
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                width = Math.Max(1, displayWidth);
                height = Math.Max(1, displayHeight);
                error = null;
                var rgb = new float[width * height * 3];
                for (int i = 0; i < rgb.Length; i++) rgb[i] = 0.25f;
                return rgb;
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes)
            {
                FrameCalls++;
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

        private static (GreyCardViewportHost Host, FakeApi Api, FakeEngine Engine) Create()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            return (new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu), api, engine);
        }

        private static ViewportHostRequest Request(
            RawEditParameters? edit = null, ulong generation = 1,
            ViewportHostRole role = ViewportHostRole.Fit,
            int targetWidth = 50, int targetHeight = 40,
            int sourceWidth = 100, int sourceHeight = 80,
            string identity = "image-a")
        {
            return new ViewportHostRequest(
                (IntPtr)1, identity, sourceWidth, sourceHeight,
                edit ?? new RawEditParameters(), 0f, targetWidth, targetHeight,
                0.5f, sourceWidth / 2f, sourceHeight / 2f, generation, role, identity);
        }

        /// <summary>Warms the requested viewport through the background warm
        /// and returns the steady GPU frame, as the editor's settle render
        /// does. No sleeps: the warm task is awaited.</summary>
        private static async Task<ViewportHostResult> WarmAsync(
            GreyCardViewportHost host, ViewportHostRequest request)
        {
            for (int i = 0; i < 4; i++)
            {
                ViewportHostResult result = await host.RenderAsync(request, CancellationToken.None);
                if (!result.Warming) return result;
                host.WarmInBackground(request);
                await host.WaitForWarmAsync();
            }
            return await host.RenderAsync(request, CancellationToken.None);
        }

        private static void MutateFinish(RawEditParameters edit, string kind)
        {
            switch (kind)
            {
                case "exposure":
                    edit.ExposureEv = 0.8f;
                    break;
                case "contrast":
                    edit.Contrast = 25f;
                    break;
                case "highlights":
                    edit.Highlights = 30f;
                    break;
                case "shadows":
                    edit.Shadows = -20f;
                    break;
                case "whites":
                    edit.Whites = 15f;
                    break;
                case "blacks":
                    edit.Blacks = -15f;
                    break;
                case "saturation":
                    edit.Saturation = 20f;
                    break;
                case "vibrance":
                    edit.Vibrance = 20f;
                    break;
                case "vignette":
                    edit.Vignette = -30f;
                    break;
                case "parametric-curve":
                    edit.ParametricCurve.Highlights = 20f;
                    break;
                case "tone-curve":
                    edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.6f), new(1f, 1f)];
                    break;
                case "color-grading":
                    edit.ColorGrading.Shadows = new GradingWheel(210f, 20f, 0f);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static void MutateDevelop(RawEditParameters edit, string kind)
        {
            switch (kind)
            {
                case "white-balance":
                    edit.TemperatureKelvin = 4800f;
                    break;
                case "tint":
                    edit.Tint = 12f;
                    break;
                case "clarity":
                    edit.Clarity = 25f;
                    break;
                case "texture":
                    edit.Texture = 20f;
                    break;
                case "structure":
                    edit.Structure = 20f;
                    break;
                case "dehaze":
                    edit.Dehaze = 15f;
                    break;
                case "noise-reduction":
                    edit.NoiseReduction = 30f;
                    break;
                case "color-noise-reduction":
                    edit.ColorNoiseReduction = 40f;
                    break;
                case "sharpness":
                    edit.Sharpness = 25f;
                    break;
                case "defringe":
                    edit.Defringe = 20f;
                    break;
                case "mono":
                    edit.MonoFilter = MonoColorFilter.Red;
                    break;
                case "hot-pixels":
                    edit.RemoveHotPixels = false;
                    break;
                case "capture-sharpen":
                    edit.GreyCardCaptureSharpenAutoRadius = false;
                    edit.GreyCardCaptureSharpenRadius = 1.1f;
                    break;
                case "lens":
                    edit.LensManualDistortion = 20f;
                    break;
                case "crop":
                    edit.CropWidth = 0.8f;
                    edit.CropHeight = 0.8f;
                    break;
                case "spots":
                    edit.Spots.Add(new SpotAdjustment
                    {
                        Mode = SpotMode.Heal,
                        Size = 0.02f,
                        Feather = 35f,
                        Opacity = 100f,
                        Points = [new MaskStrokePoint(0.2f, 0.3f)]
                    });
                    break;
                case "lens-blur":
                    edit.LensBlur.Enabled = true;
                    edit.LensBlur.Amount = 60f;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static void MutateGatedFinish(RawEditParameters edit, string kind)
        {
            switch (kind)
            {
                case "dynamic-range":
                    edit.DynamicRange = DynamicRangeChoice.Dr200;
                    break;
                case "greycard-dynamic-range":
                    // Legacy continuous shoulder, folded into DR200 by the
                    // EffectiveDynamicRange migration until it is cleared.
                    edit.GreyCardDynamicRange = 250f;
                    break;
                case "calibration":
                    edit.Calibration.RedHue = 30f;
                    break;
                case "point-color":
                    edit.PointColors.Add(new PointColorTarget { SatShift = 40f });
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        [Theory]
        [InlineData("exposure")]
        [InlineData("contrast")]
        [InlineData("highlights")]
        [InlineData("shadows")]
        [InlineData("whites")]
        [InlineData("blacks")]
        [InlineData("saturation")]
        [InlineData("vibrance")]
        [InlineData("vignette")]
        [InlineData("parametric-curve")]
        [InlineData("tone-curve")]
        [InlineData("color-grading")]
        public async Task FinishOnlyControlsKeepTheWarmSource(string kind)
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters();
            try
            {
                Assert.NotNull((await WarmAsync(host, Request(edit, generation: 1))).Frame);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);

                MutateFinish(edit, kind);
                ViewportHostResult result = await WarmAsync(host, Request(edit, generation: 2));

                Assert.NotNull(result.Frame);
                Assert.False(result.Warming);
                Assert.StartsWith("GPU:", result.Status);
                // No re-develop and no re-upload: the warm viewport only
                // changes its view and re-renders.
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(2, api.RenderCalls);
                // The plan and the viewport are the warm ones: a finish-only
                // change never re-plans or recreates.
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFinishOnlyEditKeepsBothRoleViewportsWarm()
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters();
            var fit = Request(edit, role: ViewportHostRole.Fit, sourceWidth: 100, sourceHeight: 80);
            var roi = Request(edit, role: ViewportHostRole.Roi, sourceWidth: 200, sourceHeight: 160);
            try
            {
                Assert.NotNull((await WarmAsync(host, fit)).Frame);
                Assert.NotNull((await WarmAsync(host, roi)).Frame);
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);

                edit.Contrast = 18f;
                ViewportHostResult result = await WarmAsync(
                    host, fit with { Generation = 3 });

                Assert.NotNull(result.Frame);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
                // The new edit was actually applied to the engine before the
                // render; the warm viewport is not showing a stale edit.
                Assert.Equal(18f, engine.LastPreparedContrast);
            }
            finally { host.Dispose(); }
        }

        [Theory]
        [InlineData("white-balance")]
        [InlineData("tint")]
        [InlineData("clarity")]
        [InlineData("texture")]
        [InlineData("structure")]
        [InlineData("dehaze")]
        [InlineData("noise-reduction")]
        [InlineData("color-noise-reduction")]
        [InlineData("sharpness")]
        [InlineData("defringe")]
        [InlineData("mono")]
        [InlineData("hot-pixels")]
        [InlineData("capture-sharpen")]
        [InlineData("lens")]
        [InlineData("crop")]
        [InlineData("spots")]
        [InlineData("lens-blur")]
        public async Task DevelopAffectingControlsInvalidateTheSource(string kind)
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters();
            try
            {
                Assert.NotNull((await WarmAsync(host, Request(edit, generation: 1))).Frame);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);

                MutateDevelop(edit, kind);
                ViewportHostResult warming = await host.RenderAsync(
                    Request(edit, generation: 2), CancellationToken.None);
                Assert.True(warming.Warming);
                Assert.Null(warming.Frame);
                Assert.StartsWith("CPU:", warming.Status);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));

                host.WarmInBackground(Request(edit, generation: 2));
                await host.WaitForWarmAsync();
                ViewportHostResult frame = await host.RenderAsync(
                    Request(edit, generation: 3), CancellationToken.None);
                Assert.NotNull(frame.Frame);
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
                Assert.Equal(2, api.RenderCalls);
            }
            finally { host.Dispose(); }
        }

        [Theory]
        [InlineData("dynamic-range")]
        [InlineData("greycard-dynamic-range")]
        [InlineData("calibration")]
        [InlineData("point-color")]
        public async Task GatedFinishStagesStayOnTheCpuFinish(string kind)
        {
            var (host, api, engine) = Create();
            try
            {
                var edit = new RawEditParameters();
                MutateGatedFinish(edit, kind);
                Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));

                ViewportHostResult result = await host.RenderAsync(
                    Request(edit, generation: 1), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.False(result.Superseded);
                Assert.StartsWith("CPU:", result.Status);
                Assert.Contains("CPU finish renders it", result.FallbackReason);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, api.RenderCalls);
                Assert.Equal(0, engine.ReadCalls);

                // The background warm refuses the same edit before any develop.
                host.WarmInBackground(Request(edit, generation: 1));
                await host.WaitForWarmAsync();
                Assert.Equal(0, engine.ReadCalls);

                // Clearing the stage returns the same host to the GPU path.
                // The host's warm-failure latch is keyed by the develop key,
                // which does not include these finish-only fields, so a
                // render right after clearing still answers the latched CPU
                // fallback (pre-existing behaviour, not a Part 3 regression).
                // The explicit warm clears the latch and proves the gate is
                // gone once the source is actually developed.
                var neutral = new RawEditParameters();
                Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(neutral));
                host.WarmInBackground(Request(neutral, generation: 2));
                await host.WaitForWarmAsync();
                ViewportHostResult cleared = await host.RenderAsync(
                    Request(neutral, generation: 3), CancellationToken.None);
                Assert.NotNull(cleared.Frame);
                Assert.StartsWith("GPU:", cleared.Status);
                Assert.Null(host.FailedReason);
            }
            finally { host.Dispose(); }
        }

        /// <summary>
        /// S48 Stage 1: the film's path is selectable. Auto (the default)
        /// takes the GPU stage pass A now has, FUJIFY_VIEWPORT_FILM=cpu keeps
        /// every film edit on the CPU finish (the reference implementation),
        /// gpu forces it, and an unknown value is ignored rather than
        /// forcing a path.
        /// </summary>
        [Fact]
        public void TheFilmPath_ShouldBeSelectableAndGateTheFinish()
        {
            const string variable = ViewportFilmPath.EnvironmentVariable;
            string? before = Environment.GetEnvironmentVariable(variable);
            try
            {
                Assert.Equal(ViewportFilmPreference.Auto, ViewportFilmPath.Resolve(null));
                Assert.Equal(ViewportFilmPreference.Auto, ViewportFilmPath.Resolve("auto"));
                Assert.Equal(ViewportFilmPreference.Gpu, ViewportFilmPath.Resolve("gpu"));
                Assert.Equal(ViewportFilmPreference.Cpu, ViewportFilmPath.Resolve("cpu"));
                Assert.Equal(ViewportFilmPreference.Auto, ViewportFilmPath.Resolve("nonsense"));

                var edit = new RawEditParameters();
                edit.Film.HalationAmount = 50f;
                Assert.False(edit.Film.IsNeutral);

                Environment.SetEnvironmentVariable(variable, "cpu");
                Assert.False(GreyCardViewportHost.FilmIsGpuCompatible(edit.Film));
                Assert.False(GreyCardViewportHost.FinishIsGpuCompatible(edit));

                Environment.SetEnvironmentVariable(variable, "gpu");
                Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(edit.Film));
                Assert.True(GreyCardViewportHost.FinishIsGpuCompatible(edit));

                Environment.SetEnvironmentVariable(variable, "auto");
                Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(edit.Film));

                // A neutral film is compatible on every path, the CPU one
                // included: no stage is needed for it anywhere.
                Environment.SetEnvironmentVariable(variable, "cpu");
                Assert.True(GreyCardViewportHost.FilmIsGpuCompatible(new FilmEffectsSettings()));
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, before);
            }
        }

        [Fact]
        public async Task TheStatusFollowsThePathAndNeverKeepsAStaleGpuLabel()
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters();
            try
            {
                ViewportHostResult gpu = await WarmAsync(host, Request(edit, generation: 1));
                Assert.NotNull(gpu.Frame);
                Assert.StartsWith("GPU:", gpu.Status);
                string gpuStatus = gpu.Status;

                // A finish-only change still draws on the GPU.
                edit.Contrast = 15f;
                ViewportHostResult finish = await WarmAsync(host, Request(edit, generation: 2));
                Assert.NotNull(finish.Frame);
                Assert.StartsWith("GPU:", finish.Status);

                // A develop-affecting change answers with the CPU frame while
                // the source warms: the status must switch to CPU, not keep
                // the previous GPU label.
                edit.Clarity = 30f;
                ViewportHostResult warming = await host.RenderAsync(
                    Request(edit, generation: 3), CancellationToken.None);
                Assert.True(warming.Warming);
                Assert.Null(warming.Frame);
                Assert.StartsWith("CPU:", warming.Status);
                Assert.DoesNotContain("GPU:", warming.Status);
                Assert.NotEqual(gpuStatus, warming.Status);

                host.WarmInBackground(Request(edit, generation: 3));
                await host.WaitForWarmAsync();
                Assert.StartsWith("GPU:", (await host.RenderAsync(
                    Request(edit, generation: 4), CancellationToken.None)).Status);

                // A superseded request has no status at all, so it cannot
                // repaint the strip with an older frame's label.
                Assert.Equal(string.Empty, ViewportHostResult.SupersededResult.Status);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task RapidEditsCoalesceToTheNewestRequestWithoutQueueGrowth()
        {
            var (host, api, _) = Create();
            try
            {
                Assert.NotNull((await WarmAsync(host, Request(generation: 0))).Frame);

                api.RenderEntered = new ManualResetEventSlim(false);
                api.RenderGate = new ManualResetEventSlim(false);
                var requests = new List<Task<ViewportHostResult>>
                {
                    host.RenderAsync(Request(generation: 1), CancellationToken.None)
                };
                Assert.True(api.RenderEntered.Wait(5000), "the first render did not start");
                for (int i = 2; i <= 20; i++)
                {
                    requests.Add(host.RenderAsync(
                        Request(generation: (ulong)i), CancellationToken.None));
                }
                api.RenderGate.Set();

                ViewportHostResult[] results = await Task.WhenAll(requests);

                Assert.NotNull(results[0].Frame);
                for (int i = 1; i < results.Length - 1; i++)
                {
                    Assert.True(results[i].Superseded);
                    Assert.Null(results[i].Frame);
                }
                Assert.NotNull(results[^1].Frame);
                // Only the in-flight and the newest request produced a frame;
                // a stale frame can never arrive after a newer one.
                var frameGenerations = new List<ulong>();
                foreach (ViewportHostResult result in results)
                {
                    if (result.Frame != null) frameGenerations.Add(result.Frame.Generation);
                }
                Assert.Equal(new ulong[] { 1, 20 }, frameGenerations);
                // The warm frame, the in-flight frame and the newest frame.
                Assert.Equal(3, api.RenderCalls);
                Assert.Equal(18, host.Coalesced);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheWarmQueueKeepsOnlyTheNewestRequestPerRole()
        {
            var (host, api, engine) = Create();
            api.SourceEntered = new ManualResetEventSlim(false);
            api.SourceGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request(
                    new RawEditParameters { Clarity = 1f }, generation: 1));
                Assert.True(api.SourceEntered.Wait(5000), "the warm did not reach the upload");

                for (int i = 2; i <= 20; i++)
                {
                    // A real develop field, so each queued request invalidates
                    // the warm source and the coalescing path is exercised.
                    // Finish-only changes would be satisfied by the slot that
                    // is already warm and would never re-develop.
                    host.WarmInBackground(Request(
                        new RawEditParameters { Clarity = i }, generation: (ulong)i));
                }
                api.SourceGate.Set();
                await host.WaitForWarmAsync();

                // The in-flight warm plus the newest queued one: the 18
                // intermediate requests were replaced, not queued.
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
                Assert.Equal(20f, engine.LastPreparedClarity);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));

                // The slot serves the newest edit without another develop.
                ViewportHostResult result = await host.RenderAsync(
                    Request(new RawEditParameters { Clarity = 20f }, generation: 21),
                    CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
            }
            finally
            {
                api.SourceGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task TheReadBackScratchIsReusedAsFitAndRoiAlternate()
        {
            var (host, api, _) = Create();
            var fit = Request(role: ViewportHostRole.Fit, sourceWidth: 100, sourceHeight: 80);
            var roi = Request(role: ViewportHostRole.Roi, sourceWidth: 200, sourceHeight: 160);
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    ViewportHostResult fitFrame = await WarmAsync(
                        host, fit with { Generation = (ulong)(10 + i * 2) });
                    Assert.NotNull(fitFrame.Frame);
                    host.ReleaseFrame(fitFrame.Frame!, interactive: false, ViewportHostRole.Fit);
                    ViewportHostResult roiFrame = await WarmAsync(
                        host, roi with { Generation = (ulong)(11 + i * 2) });
                    Assert.NotNull(roiFrame.Frame);
                    host.ReleaseFrame(roiFrame.Frame!, interactive: false, ViewportHostRole.Roi);
                }

                Assert.Equal(6, api.RgbaBuffers.Count);
                foreach (byte[] buffer in api.RgbaBuffers)
                {
                    Assert.Same(api.RgbaBuffers[0], buffer);
                }
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheReadBackScratchPoolIsBounded()
        {
            var (host, api, _) = Create();
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    ViewportHostResult result = await WarmAsync(host, Request(
                        targetWidth: 40 + i * 10, targetHeight: 30));
                    Assert.NotNull(result.Frame);
                    host.ReleaseFrame(result.Frame!, interactive: false, ViewportHostRole.Fit);
                }
                Assert.Equal(5, api.RgbaBuffers.Count);
                // The fifth size cleared the four-entry pool.
                Assert.NotSame(api.RgbaBuffers[0], api.RgbaBuffers[4]);

                ViewportHostResult again = await WarmAsync(host, Request(
                    targetWidth: 40, targetHeight: 30, generation: 9));
                Assert.NotNull(again.Frame);
                Assert.NotSame(api.RgbaBuffers[0], api.RgbaBuffers[5]);
            }
            finally { host.Dispose(); }
        }
    }
}
