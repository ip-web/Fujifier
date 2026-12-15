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
    /// V3: the viewport host's rules without a GPU. The fake ABI and
    /// engine stand in for ABI 7, so the path choice, coalescing,
    /// dispose/recreate and forced-failure cases run headless and
    /// deterministically.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportHostTests
    {
        private static GreyCardNative.GreyCardViewportPlan Plan(
            GreyCardNative.GreyCardViewportMode mode, string reason = "test reason",
            GreyCardNative.GreyCardViewportIntermediate? intermediate = null)
        {
            GreyCardNative.GreyCardViewportIntermediate format = intermediate ?? (
                mode == GreyCardNative.GreyCardViewportMode.TwoPass
                    ? GreyCardNative.GreyCardViewportIntermediate.Rgba16Float
                    : GreyCardNative.GreyCardViewportIntermediate.None);
            return new GreyCardNative.GreyCardViewportPlan(
                mode, 100, 80, 1600, 1280,
                format, format == GreyCardNative.GreyCardViewportIntermediate.None ? 0UL : 1_024_000UL,
                reason);
        }

        private sealed class FakeApi : IGreyCardViewportApi
        {
            public Func<uint, uint, uint, GreyCardNative.GreyCardViewportPlan?> Plan =
                (_, _, _) => GreyCardViewportHostTests.Plan(
                    GreyCardNative.GreyCardViewportMode.SinglePass);

            public GreyCardNative.GreyCardViewportAdapter? Adapter =
                new(true, "Fake GPU", GreyCardNative.GreyCardViewportBackend.Vulkan,
                    GreyCardNative.GreyCardViewportAdapterType.Discrete,
                    16384, 2048, 1UL << 30, 8, 8, 65536,
                    true, true, true, true, true, true);

            public int CreateCode = GreyCardNative.Ok;
            public string CreateErrorText = string.Empty;
            public int RenderCode = GreyCardNative.Ok;
            public bool SourceOk = true;
            public bool ViewOk = true;
            public int FailCreateSingleOnce;

            public int AdapterCalls;
            public int PlanCalls;
            public int CreateCalls;
            public int DestroyCalls;
            public int SetSourceCalls;
            public int SetViewCalls;
            public int RenderCalls;
            public uint LastCreateMode;
            public uint LastSourceWidth;
            public uint LastSourceHeight;
            public int LastTargetWidth;
            public int LastTargetHeight;
            public float LastZoom;
            public float LastCenterX;
            public float LastCenterY;

            public readonly HashSet<IntPtr> Live = new();
            public ManualResetEventSlim? RenderEntered;
            public ManualResetEventSlim? RenderGate;

            private int _nextHandle = 100;

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter()
            {
                AdapterCalls++;
                return Adapter;
            }

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags)
            {
                PlanCalls++;
                return Plan(sourceWidth, sourceHeight, maxEdge);
            }

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                LastCreateMode = mode;
                if (FailCreateSingleOnce > 0 && mode == (uint)GreyCardNative.GreyCardViewportMode.SinglePass)
                {
                    FailCreateSingleOnce--;
                    viewport = IntPtr.Zero;
                    error = "the single pass was refused";
                    return GreyCardNative.ErrNotImplemented;
                }
                error = CreateErrorText;
                if (CreateCode != GreyCardNative.Ok)
                {
                    viewport = IntPtr.Zero;
                    return CreateCode;
                }
                viewport = (IntPtr)Interlocked.Increment(ref _nextHandle);
                Live.Add(viewport);
                return GreyCardNative.Ok;
            }

            public void Destroy(IntPtr viewport)
            {
                DestroyCalls++;
                Live.Remove(viewport);
            }

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                LastSourceWidth = (uint)width;
                LastSourceHeight = (uint)height;
                error = string.Empty;
                return SourceOk;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                SetViewCalls++;
                LastTargetWidth = targetWidth;
                LastTargetHeight = targetHeight;
                LastZoom = zoom;
                LastCenterX = centerX;
                LastCenterY = centerY;
                error = string.Empty;
                return ViewOk;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                RenderCalls++;
                RenderEntered?.Set();
                RenderGate?.Wait(5000);
                width = LastTargetWidth;
                height = LastTargetHeight;
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    rgba[i] = (byte)(i & 0xFF);
                    rgba[i + 1] = 64;
                    rgba[i + 2] = 32;
                    rgba[i + 3] = 255;
                }
                error = string.Empty;
                return RenderCode;
            }
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr Handle => (IntPtr)7;
            public bool HasMasks { get; set; }
            public int PrepareCalls;
            public int ReadCalls;
            public Exception? PrepareException;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                PrepareCalls++;
                if (PrepareException != null) throw PrepareException;
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                width = displayWidth;
                height = displayHeight;
                error = null;
                var rgb = new float[displayWidth * displayHeight * 3];
                for (int i = 0; i < rgb.Length; i++) rgb[i] = 0.25f;
                return rgb;
            }
        }

        private static ViewportHostRequest Request(
            string identity = "a",
            RawEditParameters? edit = null,
            int targetWidth = 50,
            int targetHeight = 40,
            float zoom = 0.5f,
            float centerX = 50f,
            float centerY = 40f,
            ulong generation = 1,
            int sourceWidth = 100,
            int sourceHeight = 80)
        {
            return new ViewportHostRequest(
                (IntPtr)1, identity, sourceWidth, sourceHeight, edit ?? new RawEditParameters(),
                0f, targetWidth, targetHeight, zoom, centerX, centerY, generation);
        }

        private static (GreyCardViewportHost Host, FakeApi Api, FakeEngine Engine) Create(
            bool twoPass = false,
            ViewportRenderingPreference preference = ViewportRenderingPreference.Gpu)
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            return (new GreyCardViewportHost(api, engine, twoPass, preference), api, engine);
        }

        [Fact]
        public async Task ThePlanRecommendedModeIsUsedAndTwoPassForceIsStrict()
        {
            var (recommended, api, _) = Create(twoPass: false);
            api.Plan = (_, _, _) => Plan(GreyCardNative.GreyCardViewportMode.TwoPass);
            try
            {
                ViewportHostResult result = await recommended.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal((uint)2, api.LastCreateMode);
                Assert.Equal(GreyCardNative.GreyCardViewportMode.TwoPass, recommended.LastMode);
            }
            finally { recommended.Dispose(); }

            var (forced, api2, _) = Create(twoPass: true);
            try
            {
                ViewportHostResult result = await forced.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("two-pass was requested", result.FallbackReason);
                Assert.Equal(0, api2.CreateCalls);
            }
            finally { forced.Dispose(); }
        }

        [Fact]
        public async Task TheStatusNamesTheAdapterBackendModeAndCpuReason()
        {
            var (host, api, _) = Create();
            api.Plan = (_, _, _) => Plan(GreyCardNative.GreyCardViewportMode.TwoPass);
            try
            {
                ViewportHostResult gpu = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(gpu.Frame);
                Assert.Equal("GPU: Fake GPU · Vulkan · two-pass", gpu.Status);
            }
            finally { host.Dispose(); }

            var (cpuHost, cpuApi, _) = Create();
            cpuApi.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu, "masks");
            try
            {
                ViewportHostResult cpu = await cpuHost.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(cpu.Frame);
                Assert.Equal("CPU: masks", cpu.Status);
            }
            finally { cpuHost.Dispose(); }
        }

        [Fact]
        public async Task ACpuPlanFallsBackAndNeverCreatesAViewport()
        {
            var (host, api, engine) = Create();
            api.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu, "shader did not compile");
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.False(result.Superseded);
                Assert.Contains("shader did not compile", result.FallbackReason);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);

                ViewportHostResult again = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(again.Frame);
                Assert.Equal(0, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheSoftwareAdapterPlanIsTheCpuFallback()
        {
            var (host, api, _) = Create();
            api.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu,
                "software adapter: the shader did not compile");
            ViewportHostChoice choice = host.ChoosePath(api.PlanViewport(100, 80, 50, 0));
            Assert.False(choice.CanRun);
            Assert.Equal(GreyCardNative.GreyCardViewportMode.Cpu, choice.Mode);
            Assert.Contains("software adapter", choice.Reason);

            ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
            Assert.Null(result.Frame);
            Assert.Contains("software adapter", result.FallbackReason);
            host.Dispose();
        }

        [Theory]
        [InlineData(4, "software adapter")]
        [InlineData(3, "virtual adapter")]
        [InlineData(0, "unknown adapter")]
        public async Task AutoRejectsSoftwareVirtualAndUnknownAdapters(
            int typeCode, string reason)
        {
            var type = (GreyCardNative.GreyCardViewportAdapterType)typeCode;
            var (host, api, engine) = Create(
                preference: ViewportRenderingPreference.Auto);
            api.Adapter = api.Adapter! with { Type = type };
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains(reason, result.FallbackReason);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Theory]
        [InlineData(4)]
        [InlineData(3)]
        [InlineData(0)]
        public async Task GpuAcceptsThoseAdaptersWhenThePlanSaysYes(
            int typeCode)
        {
            var type = (GreyCardNative.GreyCardViewportAdapterType)typeCode;
            var (host, api, _) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { Type = type };
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AnIntegratedSourcePast26MegapixelsIsRejectedBeforeDevelop()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with
            {
                Type = GreyCardNative.GreyCardViewportAdapterType.Integrated
            };
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(sourceWidth: 6000, sourceHeight: 5000), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("26 MP", result.FallbackReason);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, engine.ReadCalls);
                Assert.Equal(0, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task EveryOtherAdapterIsCappedAt80MegapixelsBeforeDevelop()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(sourceWidth: 9000, sourceHeight: 9000), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("80 MP", result.FallbackReason);
                Assert.Equal(0, engine.ReadCalls);
                Assert.Equal(0, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFullSourceLongerThanTheAdapterTextureSideIsRejectedBeforeDevelop()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { MaxTexture2d = 8192 };
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(sourceWidth: 9000, sourceHeight: 1000), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("8192", result.FallbackReason);
                Assert.Equal(0, engine.ReadCalls);
                Assert.Equal(0, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ARefusedSinglePassIsRetriedOnceWithTwoPass()
        {
            var (host, api, _) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.SinglePass,
                intermediate: GreyCardNative.GreyCardViewportIntermediate.Rgba16Float);
            api.FailCreateSingleOnce = 1;
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal(2, api.CreateCalls);
                Assert.Equal((uint)GreyCardNative.GreyCardViewportMode.TwoPass, api.LastCreateMode);
                Assert.Equal(GreyCardNative.GreyCardViewportMode.TwoPass, host.LastMode);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFailedImageStaysCpuButANewHostForAnotherImageRetries()
        {
            var (first, api, _) = Create();
            api.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu, "the first image cannot use the GPU");
            try
            {
                ViewportHostResult failed = await first.RenderAsync(
                    Request(identity: "first"), CancellationToken.None);
                Assert.Null(failed.Frame);
                Assert.NotNull(first.FailedReason);
            }
            finally { first.Dispose(); }

            api.Plan = (_, _, _) => Plan(GreyCardNative.GreyCardViewportMode.SinglePass);
            using var second = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false,
                ViewportRenderingPreference.Gpu);
            ViewportHostResult retried = await second.RenderAsync(
                Request(identity: "second"), CancellationToken.None);
            Assert.NotNull(retried.Frame);
        }

        [Fact]
        public async Task AForcedCreationErrorFallsBackWithoutRetryingForever()
        {
            var (host, api, _) = Create();
            api.CreateCode = GreyCardNative.ErrNotImplemented;
            api.CreateErrorText = "the viewport is not implemented on this adapter";
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("not implemented", result.FallbackReason);
                Assert.Equal(1, api.CreateCalls);
                Assert.Empty(api.Live);

                ViewportHostResult again = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(again.Frame);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ARefusedRenderFallsBackAndReleasesTheDevice()
        {
            var (host, api, _) = Create();
            api.RenderCode = GreyCardNative.ErrPanic;
            try
            {
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("render failed", result.FallbackReason);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, api.DestroyCalls);
                Assert.Empty(api.Live);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AMissingLutKeepsTheHostEnabledForTheNextFrame()
        {
            var (host, api, engine) = Create();
            engine.PrepareException = new InvalidOperationException("LUT not installed");
            try
            {
                ViewportHostResult failed = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(failed.Frame);
                Assert.Contains("LUT not installed", failed.FallbackReason);
                Assert.Equal(0, api.CreateCalls);
                Assert.Null(host.FailedReason);

                engine.PrepareException = null;
                ViewportHostResult recovered = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(recovered.Frame);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AViewChangeRedrawsWithoutRecreatingOrReuploading()
        {
            var (host, api, engine) = Create();
            try
            {
                ViewportHostResult first = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(first.Frame);
                ViewportHostResult second = await host.RenderAsync(
                    Request(zoom: 1.25f, centerX: 20f, centerY: 30f, generation: 2),
                    CancellationToken.None);
                Assert.NotNull(second.Frame);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(2, api.RenderCalls);
                Assert.Equal(1.25f, api.LastZoom);
                Assert.Equal(20f, api.LastCenterX);
                Assert.Equal(30f, api.LastCenterY);
                Assert.Equal(1, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFinishOnlyEditKeepsTheUploadedSource()
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters { ExposureEv = 0f, Contrast = 0f };
            try
            {
                await host.RenderAsync(Request(edit: edit), CancellationToken.None);
                edit.ExposureEv = 0.75f;
                edit.Contrast = 12f;
                await host.RenderAsync(Request(edit: edit, generation: 2), CancellationToken.None);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);
            }
            finally { host.Dispose(); }

            var (host2, _, engine2) = Create();
            var detailEdit = new RawEditParameters { Clarity = 0f };
            try
            {
                await host2.RenderAsync(Request(edit: detailEdit), CancellationToken.None);
                detailEdit.Clarity = 30f;
                await host2.RenderAsync(Request(edit: detailEdit, generation: 2), CancellationToken.None);
                Assert.Equal(2, engine2.ReadCalls);
            }
            finally { host2.Dispose(); }
        }

        [Fact]
        public async Task OnlyTheNewestRequestRenders()
        {
            var (host, api, _) = Create();
            api.RenderEntered = new ManualResetEventSlim(false);
            api.RenderGate = new ManualResetEventSlim(false);
            try
            {
                Task<ViewportHostResult> first = host.RenderAsync(
                    Request(generation: 1), CancellationToken.None);
                Assert.True(api.RenderEntered.Wait(5000), "the first render did not start");

                Task<ViewportHostResult> second = host.RenderAsync(
                    Request(generation: 2), CancellationToken.None);
                Task<ViewportHostResult> third = host.RenderAsync(
                    Request(generation: 3), CancellationToken.None);
                api.RenderGate.Set();

                ViewportHostResult firstResult = await first;
                ViewportHostResult secondResult = await second;
                ViewportHostResult thirdResult = await third;

                Assert.NotNull(firstResult.Frame);
                Assert.True(secondResult.Superseded);
                Assert.NotNull(thirdResult.Frame);
                Assert.Equal(2, api.RenderCalls);
                Assert.Equal(2, host.Rendered);
                Assert.True(host.Coalesced >= 1);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task DisposeReleasesTheNativeHandleAndRecreateCyclesDoNotLeak()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            for (int i = 0; i < 20; i++)
            {
                var host = new GreyCardViewportHost(api, engine, preferTwoPass: false);
                ViewportHostResult result = await host.RenderAsync(
                    Request(identity: $"cycle-{i}"), CancellationToken.None);
                Assert.NotNull(result.Frame);
                host.Dispose();
                Assert.Empty(api.Live);
            }
            Assert.Equal(20, api.CreateCalls);
            Assert.Equal(20, api.DestroyCalls);
        }

        [Fact]
        public async Task ADisposedHostCompletesPendingRequestsWithoutAFrame()
        {
            var (host, api, _) = Create();
            api.RenderEntered = new ManualResetEventSlim(false);
            api.RenderGate = new ManualResetEventSlim(false);
            Task<ViewportHostResult> running = host.RenderAsync(Request(), CancellationToken.None);
            Assert.True(api.RenderEntered.Wait(5000));
            Task<ViewportHostResult> pending = host.RenderAsync(
                Request(generation: 2), CancellationToken.None);

            Task dispose = Task.Run(host.Dispose);
            // Dispose completes the pending task under the queue lock only
            // after setting _disposed; await that before releasing the gate
            // so the worker cannot dequeue and render the pending request.
            ViewportHostResult pendingResult = await pending;
            api.RenderGate.Set();
            await running;
            await dispose;

            Assert.True(pendingResult.Superseded);
            Assert.Empty(api.Live);
        }

        [Fact]
        public async Task SuspendDropsWorkButKeepsTheDeviceForResume()
        {
            var (host, api, _) = Create();
            try
            {
                ViewportHostResult warm = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(warm.Frame);
                Assert.Equal(1, api.CreateCalls);

                api.RenderEntered = new ManualResetEventSlim(false);
                api.RenderGate = new ManualResetEventSlim(false);
                Task<ViewportHostResult> running = host.RenderAsync(
                    Request(generation: 2), CancellationToken.None);
                Assert.True(api.RenderEntered.Wait(5000));
                Task<ViewportHostResult> pending = host.RenderAsync(
                    Request(generation: 3), CancellationToken.None);

                host.Suspend();
                ViewportHostResult queued = await pending;
                Assert.True(queued.Superseded);
                api.RenderGate.Set();
                ViewportHostResult inFlight = await running;
                Assert.True(inFlight.Superseded);
                Assert.Null(inFlight.Frame);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);

                ViewportHostResult skipped = await host.RenderAsync(
                    Request(generation: 4), CancellationToken.None);
                Assert.True(skipped.Superseded);
                host.Resume();
                ViewportHostResult resumed = await host.RenderAsync(
                    Request(generation: 5), CancellationToken.None);
                Assert.NotNull(resumed.Frame);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public void TheViewportPreferenceDefaultsToCpuAndReadsTheLegacyFlags()
        {
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                new AppSettings().ViewportRendering);
            string? saved = Environment.GetEnvironmentVariable(
                ViewportHostOptions.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, null);
                var legacy = new AppSettings
                {
                    ViewportRendering = ViewportRenderingPreference.Auto,
                    LegacyViewportTwoPass = true
                };
                ViewportHostOptions legacyOptions = ViewportHostOptions.Resolve(legacy);
                Assert.True(legacyOptions.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, legacyOptions.Preference);
                Assert.True(legacyOptions.ForceTwoPass);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, saved);
            }
        }

        [Fact]
        public void TheEnvironmentVariableStrictlyOverridesOrDefersToTheSetting()
        {
            string? saved = Environment.GetEnvironmentVariable(
                ViewportHostOptions.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, null);
                ViewportHostOptions off = ViewportHostOptions.Resolve(new AppSettings());
                Assert.False(off.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, off.Preference);
                Assert.False(off.ForceTwoPass);

                var settings = new AppSettings();
                var cases = new (string Env, AppSettings Setting, ViewportRenderingPreference Preference, bool ForceTwoPass)[]
                {
                    ("auto", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Auto, false),
                    ("gpu", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Gpu, false),
                    ("cpu", new AppSettings { ViewportRendering = ViewportRenderingPreference.Auto }, ViewportRenderingPreference.Cpu, false),
                    ("two-pass", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Gpu, true),
                    ("off", new AppSettings { ViewportRendering = ViewportRenderingPreference.Gpu }, ViewportRenderingPreference.Cpu, false),
                    ("0", new AppSettings { ViewportRendering = ViewportRenderingPreference.Auto }, ViewportRenderingPreference.Cpu, false),
                    ("false", new AppSettings { ViewportRendering = ViewportRenderingPreference.Gpu }, ViewportRenderingPreference.Cpu, false)
                };
                foreach (var c in cases)
                {
                    Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, c.Env);
                    ViewportHostOptions resolved = ViewportHostOptions.Resolve(c.Setting);
                    Assert.Equal(c.Preference, resolved.Preference);
                    Assert.Equal(c.ForceTwoPass, resolved.ForceTwoPass);
                    Assert.True(resolved.FromEnvironment);
                }

                foreach (string invalid in new[] { "two", "true", "1", "something-else" })
                {
                    Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, invalid);
                    settings.ViewportRendering = ViewportRenderingPreference.Gpu;
                    ViewportHostOptions resolved = ViewportHostOptions.Resolve(settings);
                    Assert.Equal(ViewportRenderingPreference.Gpu, resolved.Preference);
                    Assert.False(resolved.FromEnvironment);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, saved);
            }
        }

        [Fact]
        public void TheDevelopKeyFollowsDetailButNotFinishChanges()
        {
            var edit = new RawEditParameters();
            string baseline = GreyCardViewportHost.DevelopKey(Request(edit: edit));

            var finish = new RawEditParameters { ExposureEv = 0.9f, Contrast = 20f, Saturation = 10f };
            Assert.Equal(baseline, GreyCardViewportHost.DevelopKey(Request(edit: finish)));

            var detail = new RawEditParameters { Clarity = 25f };
            Assert.NotEqual(baseline, GreyCardViewportHost.DevelopKey(Request(edit: detail)));

            var whiteBalance = new RawEditParameters { TemperatureKelvin = 4800f };
            Assert.NotEqual(baseline, GreyCardViewportHost.DevelopKey(Request(edit: whiteBalance)));
        }

        [Fact]
        public void GeometryBearingEditsStayOnTheCpuPath()
        {
            Assert.True(GreyCardViewportHost.GeometryIsIdentity(new RawEditParameters()));

            Assert.False(GreyCardViewportHost.GeometryIsIdentity(
                new RawEditParameters { Rotation90Steps = 1 }));
            Assert.False(GreyCardViewportHost.GeometryIsIdentity(
                new RawEditParameters { StraightenAngleDeg = 2f }));
            Assert.False(GreyCardViewportHost.GeometryIsIdentity(
                new RawEditParameters { CropWidth = 0.8f, CropHeight = 0.8f }));
        }

        [Fact]
        public async Task MasksKeepTheWholeViewAndTheRegionOnTheCpuPreview()
        {
            var (host, api, engine) = Create();
            engine.HasMasks = true;
            try
            {
                // Whole view (1:1-ish target) and a zoomed region (2:1,
                // its own centre): both must refuse before any allocation.
                ViewportHostResult whole = await host.RenderAsync(
                    Request(targetWidth: 100, targetHeight: 80, zoom: 1f),
                    CancellationToken.None);
                ViewportHostResult region = await host.RenderAsync(
                    Request(targetWidth: 50, targetHeight: 40, zoom: 2f),
                    CancellationToken.None);

                foreach (ViewportHostResult result in new[] { whole, region })
                {
                    Assert.Null(result.Frame);
                    Assert.False(result.Superseded);
                    Assert.Equal(GreyCardNative.GreyCardViewportMode.Cpu, result.Mode);
                    Assert.Contains("masks", result.FallbackReason ?? string.Empty);
                    Assert.Contains("CPU", result.FallbackReason ?? string.Empty);
                }
                Assert.Equal(0, api.RenderCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, engine.PrepareCalls);
                Assert.Equal(0, engine.ReadCalls);
                Assert.Null(host.FailedReason);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ClearingMasksUsesTheHostAgain()
        {
            var (host, api, engine) = Create();
            try
            {
                engine.HasMasks = true;
                ViewportHostResult masked = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.Null(masked.Frame);
                Assert.Contains("masks", masked.FallbackReason ?? string.Empty);
                Assert.Equal(0, api.RenderCalls);

                engine.HasMasks = false;
                ViewportHostResult cleared = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(cleared.Frame);
                Assert.Null(cleared.FallbackReason);
                Assert.Equal(1, api.RenderCalls);
                Assert.Null(host.FailedReason);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task MasksNeverSetLeaveTheHostUnchanged()
        {
            var (host, api, engine) = Create();
            try
            {
                Assert.False(engine.HasMasks);
                ViewportHostResult result = await host.RenderAsync(Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Equal(1, api.RenderCalls);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }
    }
}
