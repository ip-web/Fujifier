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
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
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
        private const long Gib = 1024L * 1024 * 1024;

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
            public int FailCreateOnce;
            public int FailSourceOnce;

            public int AdapterCalls;
            public int PlanCalls;
            public uint LastPlanSourceWidth;
            public uint LastPlanSourceHeight;
            public uint LastPlanMaxEdge;
            public int CreateCalls;
            public int DestroyCalls;
            public int SetSourceCalls;
            public int SetViewCalls;
            public int RenderCalls;
            public long MemoryPerViewport;
            public object? DestroyLockProbe;
            public bool DestroyedUnderRenderLock;
            public object? EngineGateProbe;
            public bool RenderUnderEngineGate;
            public readonly List<byte[]> RgbaBuffers = new();
            public uint LastCreateMode;
            public uint LastSourceWidth;
            public uint LastSourceHeight;
            // Weak on purpose: a fake that held the uploaded array would keep
            // it alive and break AnUploadedSourceIsNotRetainedByTheSlot.
            public WeakReference? LastSourceRgb;
            public int LastTargetWidth;
            public int LastTargetHeight;
            public float LastZoom;
            public float LastCenterX;
            public float LastCenterY;

            public readonly HashSet<IntPtr> Live = new();
            public ManualResetEventSlim? RenderEntered;
            public ManualResetEventSlim? RenderGate;
            public ManualResetEventSlim? SourceEntered;
            public ManualResetEventSlim? SourceGate;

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
                LastPlanSourceWidth = sourceWidth;
                LastPlanSourceHeight = sourceHeight;
                LastPlanMaxEdge = maxEdge;
                return Plan(sourceWidth, sourceHeight, maxEdge);
            }

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                LastCreateMode = mode;
                if (FailCreateOnce > 0)
                {
                    FailCreateOnce--;
                    viewport = IntPtr.Zero;
                    error = "out of device memory";
                    return GreyCardNative.ErrNotImplemented;
                }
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
                if (DestroyLockProbe != null)
                {
                    // Record whether the destroy ran while holding the host's
                    // render lock, then wake the test waiting on that lock.
                    if (Monitor.IsEntered(DestroyLockProbe)) DestroyedUnderRenderLock = true;
                    lock (DestroyLockProbe)
                    {
                        Monitor.PulseAll(DestroyLockProbe);
                    }
                }
                Live.Remove(viewport);
            }

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                LastSourceWidth = (uint)width;
                LastSourceHeight = (uint)height;
                LastSourceRgb = new WeakReference(rgb);
                SourceEntered?.Set();
                SourceGate?.Wait(5000);
                if (FailSourceOnce > 0)
                {
                    FailSourceOnce--;
                    error = "out of device memory";
                    return false;
                }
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
                RgbaBuffers.Add(rgba);
                if (EngineGateProbe != null) RenderUnderEngineGate = Monitor.IsEntered(EngineGateProbe);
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

            public long QueryMemory(IntPtr viewport) => MemoryPerViewport;
        }

        private sealed class FakeEngine : IViewportHostEngine
        {
            public IntPtr HandleValue = (IntPtr)7;
            public IntPtr Handle => HandleValue;
            public bool HasMasks { get; set; }
            public int PrepareCalls;
            public int ReadCalls;
            public int FrameCalls;
            /// <summary>Keeps the fake's float source small for the large-source
            /// routing tests: the developed picture is scaled down to at most
            /// this many pixels, as the real preview develop reduces. 0 keeps
            /// the requested display size.</summary>
            public long MaxDevelopPixels;
            public readonly object FrameGate = new();
            public Action<float[]>? OnDeveloped;
            public Exception? PrepareException;
            public ManualResetEventSlim? ReadEntered;
            public ManualResetEventSlim? ReadGate;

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
                ReadEntered?.Set();
                ReadGate?.Wait(5000);
                int w = Math.Max(1, displayWidth);
                int h = Math.Max(1, displayHeight);
                if (MaxDevelopPixels > 0 && (long)w * h > MaxDevelopPixels)
                {
                    double scale = Math.Sqrt(MaxDevelopPixels / ((double)w * h));
                    w = Math.Max(1, (int)Math.Round(w * scale));
                    h = Math.Max(1, (int)Math.Round(h * scale));
                }
                width = w;
                height = h;
                error = null;
                var rgb = new float[w * h * 3];
                for (int i = 0; i < rgb.Length; i++) rgb[i] = 0.25f;
                OnDeveloped?.Invoke(rgb);
                return rgb;
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes)
            {
                FrameCalls++;
                lock (FrameGate)
                {
                    PrepareEdit(edit, baseLiftEv, frameAspect);
                    if (!api.SetView(viewport, targetWidth, targetHeight, zoom, centerX, centerY,
                            out string viewError))
                    {
                        return new ViewportFrameOutcome(
                            GreyCardNative.Ok, 0, 0, viewError, true);
                    }
                    int code = api.Render(viewport, Handle, rgba, out int width, out int height,
                        readbackBytes, out string renderError);
                    return new ViewportFrameOutcome(code, width, height, renderError, false);
                }
            }
        }

        private sealed class TrackingOpenImage : IOpenImage
        {
            private readonly TaskCompletionSource _disposed =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public int Width => 64;
            public int Height => 64;
            public ImageMetadata Metadata =>
                new(64, 64, 64, 64, false, 0, 0f, 5500f, 0f, false);
            public bool Disposed => _disposed.Task.IsCompleted;
            public Task DisposedTask => _disposed.Task;
            public void Dispose() => _disposed.TrySetResult();
        }

        /// <summary>Stage 4a: fixed memory numbers and how often the host
        /// asked for them.</summary>
        private sealed class FakeMemoryProbe : IViewportMemoryProbe
        {
            public ViewportMemorySnapshot Snapshot = new(0, 0, 0, "fake");
            public int Calls;
            public string? LastAdapterName;
            public GreyCardNative.GreyCardViewportAdapterType LastAdapterType;

            public ViewportMemorySnapshot Query(
                string? adapterName,
                GreyCardNative.GreyCardViewportBackend backend,
                GreyCardNative.GreyCardViewportAdapterType adapterType)
            {
                Calls++;
                LastAdapterName = adapterName;
                LastAdapterType = adapterType;
                return Snapshot;
            }
        }

        private static void SetField(object target, string name, object? value) =>
            target.GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(target, value);

        private static string DescribeCache(ViewportSourceCache cache)
        {
            var parts = new List<string>();
            foreach (var entry in cache.SnapshotForTests())
            {
                parts.Add($"{entry.Key}={entry.Bytes}B@{entry.LastUsed}");
            }
            return string.Join(" | ", parts);
        }

        private static void ReplaceActiveImages(
            PhotoEditorViewModel vm, IOpenImage preview, IOpenImage full) =>
            typeof(PhotoEditorViewModel)
                .GetMethod("ReplaceActiveImages", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, new object?[] { preview, full });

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

        /// <summary>The preference a never-chosen iOS install resolves:
        /// Auto for the arm64 device and the arm64/x64 simulator.</summary>
        private static ViewportRenderingPreference IosDefaultPreference(
            Architecture architecture = Architecture.Arm64) =>
            ViewportPlatformDefaults.Resolve(
                null, ViewportPlatformOs.IOS, architecture);

        /// <summary>
        /// V4: the first use of a viewport answers "warming" so the editor
        /// can show the CPU frame; this helper warms it and renders again
        /// for the tests that assert the steady GPU path.
        /// </summary>
        private static async Task<ViewportHostResult> WarmRenderAsync(
            GreyCardViewportHost host, ViewportHostRequest request,
            CancellationToken _ = default)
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

        [Fact]
        public async Task ThePlanRecommendedModeIsUsedAndTwoPassForceIsStrict()
        {
            var (recommended, api, _) = Create(twoPass: false);
            api.Plan = (_, _, _) => Plan(GreyCardNative.GreyCardViewportMode.TwoPass);
            try
            {
                ViewportHostResult result = await WarmRenderAsync(recommended, Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal((uint)2, api.LastCreateMode);
                Assert.Equal(GreyCardNative.GreyCardViewportMode.TwoPass, recommended.LastMode);
            }
            finally { recommended.Dispose(); }

            var (forced, api2, _) = Create(twoPass: true);
            try
            {
                ViewportHostResult result = await WarmRenderAsync(forced, Request(), CancellationToken.None);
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
                ViewportHostResult gpu = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.NotNull(gpu.Frame);
                Assert.Equal("GPU: Fake GPU · Vulkan · two-pass", gpu.Status);
            }
            finally { host.Dispose(); }

            var (cpuHost, cpuApi, _) = Create();
            cpuApi.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu, "masks");
            try
            {
                ViewportHostResult cpu = await WarmRenderAsync(cpuHost, Request(), CancellationToken.None);
                Assert.Null(cpu.Frame);
                Assert.Equal("CPU: masks", cpu.Status);
            }
            finally { cpuHost.Dispose(); }
        }

        /// <summary>
        /// macOS resolves a never-chosen preference to Auto. The Auto adapter
        /// guards still apply there (a software adapter is a CPU fallback
        /// with its reason), and a Metal-backed adapter renders with the
        /// Metal backend in the status.
        /// </summary>
        [Fact]
        public async Task TheMacOsAutoDefaultStillGuardsTheAdapterTypeAndNamesMetal()
        {
            ViewportRenderingPreference macDefault = ViewportPlatformDefaults.DefaultPreference(
                ViewportPlatformOs.MacOS, Architecture.Arm64);
            Assert.Equal(ViewportRenderingPreference.Auto, macDefault);

            var (softwareHost, softwareApi, _) = Create(preference: macDefault);
            softwareApi.Adapter = softwareApi.Adapter! with
            {
                Type = GreyCardNative.GreyCardViewportAdapterType.Cpu
            };
            try
            {
                ViewportHostResult software = await WarmRenderAsync(
                    softwareHost, Request(), CancellationToken.None);
                Assert.Null(software.Frame);
                Assert.Contains("software adapter", software.FallbackReason);
                Assert.Equal("CPU: software adapter", software.Status);
                Assert.Equal(0, softwareApi.CreateCalls);
            }
            finally { softwareHost.Dispose(); }

            var (metalHost, metalApi, _) = Create(preference: macDefault);
            metalApi.Adapter = metalApi.Adapter! with
            {
                Backend = GreyCardNative.GreyCardViewportBackend.Metal
            };
            try
            {
                ViewportHostResult metal = await WarmRenderAsync(
                    metalHost, Request(), CancellationToken.None);
                Assert.NotNull(metal.Frame);
                Assert.Null(metal.FallbackReason);
                Assert.Equal("GPU: Fake GPU · Metal · single-pass", metal.Status);
            }
            finally { metalHost.Dispose(); }
        }

        [Fact]
        public async Task ACpuPlanFallsBackAndNeverCreatesAViewport()
        {
            var (host, api, engine) = Create();
            api.Plan = (_, _, _) => Plan(
                GreyCardNative.GreyCardViewportMode.Cpu, "shader did not compile");
            try
            {
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.False(result.Superseded);
                Assert.Contains("shader did not compile", result.FallbackReason);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);

                ViewportHostResult again = await WarmRenderAsync(host, Request(), CancellationToken.None);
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

            ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        /// <summary>
        /// Part 2: a 9504-wide source (the 61 MP Sony ILCE-7RM4) reaches the
        /// GPU on a healthy desktop adapter whatever its 2D texture side
        /// reports. The old source guard refused the whole source when its
        /// long edge was past the adapter's texture side, though the viewport
        /// already reduces an over-side upload by the least whole factor that
        /// fits. The plan is asked about that reduced size (what the upload
        /// will hold, so the native integrated-mobile cap sees the reduced
        /// pixels), and the source still stays on the GPU.
        /// </summary>
        [Theory]
        [InlineData(2, 8192, 4752, 3168)]   // discrete, the wgpu default device limit
        [InlineData(2, 16384, 9504, 6336)]  // discrete, a D3D12-class adapter
        [InlineData(1, 8192, 4752, 3168)]   // integrated, the wgpu default device limit
        [InlineData(1, 16384, 9504, 6336)]  // integrated, an Apple/Vulkan-class adapter
        public async Task A9504WideSourceStaysOnTheGpu(
            int typeCode, int maxTexture, int plannedWidth, int plannedHeight)
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with
            {
                Type = (GreyCardNative.GreyCardViewportAdapterType)typeCode,
                MaxTexture2d = (uint)maxTexture
            };
            engine.MaxDevelopPixels = 64 * 1024;
            try
            {
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 9504, sourceHeight: 6336), CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Null(host.FailedReason);
                // The plan is asked about the reduced size the upload holds,
                // never the pre-reduction source.
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal((uint)plannedWidth, api.LastPlanSourceWidth);
                Assert.Equal((uint)plannedHeight, api.LastPlanSourceHeight);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.RenderCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AnIntegratedAdapterIsNotCappedAt26Megapixels()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with
            {
                Type = GreyCardNative.GreyCardViewportAdapterType.Integrated
            };
            engine.MaxDevelopPixels = 64 * 1024;
            try
            {
                // 30 MP is past the old 26 MP integrated cap.
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 6000, sourceHeight: 5000), CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Null(host.FailedReason);
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ADesktopAdapterIsNotCappedAt80Megapixels()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            engine.MaxDevelopPixels = 64 * 1024;
            try
            {
                // 81 MP is past the old 80 MP general cap.
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 9000, sourceHeight: 9000), CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Null(host.FailedReason);
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ASourceLongerThanTheAdapterTextureSideStaysOnGpu()
        {
            // The device is below the source: the viewport reduces the upload
            // instead of the host answering CPU.
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { MaxTexture2d = 4096 };
            engine.MaxDevelopPixels = 64 * 1024;
            try
            {
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 9504, sourceHeight: 6336), CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Null(host.FailedReason);
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(1, api.RenderCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ThePlanIsAskedAboutTheReducedSourceNotTheOriginal()
        {
            // The fake plan mimics the native integrated-mobile 26 MP cap: it
            // answers CPU for a source past it. 9504x6336 (60 MP) reduces to
            // 3168x2112 (6.7 MP) on a 4096-side adapter, so the host must ask
            // the plan about the reduced size; a pre-reduction query would
            // answer CPU and lose the GPU path.
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with
            {
                Type = GreyCardNative.GreyCardViewportAdapterType.Integrated,
                MaxTexture2d = 4096
            };
            api.Plan = (sourceWidth, sourceHeight, _) =>
                (ulong)sourceWidth * sourceHeight >
                    GreyCardViewportHost.IntegratedSourceCapPixels
                    ? Plan(GreyCardNative.GreyCardViewportMode.Cpu,
                        "source past the integrated mobile cap")
                    : Plan(GreyCardNative.GreyCardViewportMode.SinglePass);
            engine.MaxDevelopPixels = 64 * 1024;
            try
            {
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 9504, sourceHeight: 6336), CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Null(host.FailedReason);
                Assert.Equal(1, api.PlanCalls);
                Assert.Equal(3168u, api.LastPlanSourceWidth);
                Assert.Equal(2112u, api.LastPlanSourceHeight);
                Assert.NotEqual(9504u, api.LastPlanSourceWidth);
                Assert.NotEqual(6336u, api.LastPlanSourceHeight);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, api.RenderCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ANonMultipleReductionRemapsTheViewByTheExactFactor()
        {
            // 5001 wide on a 4096 adapter: factor 2, but the reduced width is
            // 2501 (rounded up), so the width ratio is not exactly 1/2. The
            // native reduce maps picture pixel p to p / 2, so the view must be
            // remapped by 0.5, not by 2501/5001.
            var (host, api, _) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { MaxTexture2d = 4096 };
            try
            {
                ViewportHostResult result = await WarmRenderAsync(host,
                    Request(sourceWidth: 5001, sourceHeight: 101, zoom: 0.5f,
                        centerX: 1000f, centerY: 50f),
                    CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(2501u, api.LastSourceWidth);
                Assert.Equal(51u, api.LastSourceHeight);
                // The exact factor: zoom / 0.5, centre * 0.5.
                Assert.Equal(1f, api.LastZoom);
                Assert.Equal(500f, api.LastCenterX);
                Assert.Equal(25f, api.LastCenterY);
                // The rounded width ratio would answer a different zoom.
                float widthRatio = 2501f / 5001f;
                Assert.NotEqual(0.5f, widthRatio);
                Assert.NotEqual(0.5f / widthRatio, api.LastZoom);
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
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
                ViewportHostResult failed = await WarmRenderAsync(first,
                    Request(identity: "first"), CancellationToken.None);
                Assert.Null(failed.Frame);
                Assert.NotNull(first.FailedReason);
            }
            finally { first.Dispose(); }

            api.Plan = (_, _, _) => Plan(GreyCardNative.GreyCardViewportMode.SinglePass);
            using var second = new GreyCardViewportHost(
                api, new FakeEngine(), preferTwoPass: false,
                ViewportRenderingPreference.Gpu);
            ViewportHostResult retried = await WarmRenderAsync(second,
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("not implemented", result.FallbackReason);
                Assert.StartsWith("CPU: ", result.Status);
                Assert.Contains("not implemented", result.Status);
                Assert.Equal(1, api.CreateCalls);
                Assert.Empty(api.Live);

                ViewportHostResult again = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(again.Frame);
                Assert.Equal(result.FallbackReason, again.FallbackReason);
                Assert.Equal(result.Status, again.Status);
                Assert.StartsWith("CPU: ", again.Status);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AMissingOrAbsentAdapterLatchesTheCpuStatus(bool absent)
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Auto);
            api.Adapter = absent ? api.Adapter! with { Present = false } : null;
            try
            {
                ViewportHostResult first = await host.RenderAsync(
                    Request(), CancellationToken.None);
                Assert.Null(first.Frame);
                Assert.False(string.IsNullOrWhiteSpace(first.FallbackReason));
                Assert.Contains("no GPU adapter", first.FallbackReason);
                Assert.StartsWith("CPU: ", first.Status);

                // The failure latches: the second call neither queries the
                // adapter again nor plans or creates anything.
                ViewportHostResult second = await host.RenderAsync(
                    Request(generation: 2), CancellationToken.None);
                Assert.Null(second.Frame);
                Assert.Equal(first.FallbackReason, second.FallbackReason);
                Assert.Equal(first.Status, second.Status);
                Assert.Equal(1, api.AdapterCalls);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task TheIosAutoDefaultStaysCpuWithoutAnAdapter(bool absent)
        {
            // iOS now resolves to Auto, but a simulator with no Metal device
            // must land on the CPU preview: the adapter gate answers the
            // reason before any plan, create or read.
            ViewportRenderingPreference iosDefault =
                IosDefaultPreference(Architecture.Arm64);
            Assert.Equal(ViewportRenderingPreference.Auto, iosDefault);
            var (host, api, engine) = Create(preference: iosDefault);
            api.Adapter = absent ? api.Adapter! with { Present = false } : null;
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Equal("CPU: no GPU adapter", result.Status);
                Assert.Contains("no GPU adapter", result.FallbackReason);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheIosAutoDefaultRejectsASoftwareAdapter()
        {
            ViewportRenderingPreference iosDefault =
                IosDefaultPreference(Architecture.X64);
            var (host, api, engine) = Create(preference: iosDefault);
            api.Adapter = api.Adapter! with
            {
                Type = GreyCardNative.GreyCardViewportAdapterType.Cpu
            };
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Equal("CPU: software adapter", result.Status);
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheIosAutoDefaultRunsOnAMetalAdapter()
        {
            ViewportRenderingPreference iosDefault =
                IosDefaultPreference(Architecture.Arm64);
            var (host, api, _) = Create(preference: iosDefault);
            api.Adapter = api.Adapter! with
            {
                Backend = GreyCardNative.GreyCardViewportBackend.Metal
            };
            try
            {
                ViewportHostResult result = await WarmRenderAsync(
                    host, Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Equal("GPU: Fake GPU · Metal · single-pass", result.Status);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AnAdapterBelowTheMinimumTextureSideFallsBackWithTheTextureReason()
        {
            var (host, api, engine) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { MaxTexture2d = 1024 };
            try
            {
                ViewportHostResult result = await host.RenderAsync(
                    Request(sourceWidth: 9504, sourceHeight: 6336),
                    CancellationToken.None);

                Assert.Null(result.Frame);
                Assert.False(string.IsNullOrWhiteSpace(result.FallbackReason));
                Assert.Contains("1024", result.FallbackReason);
                Assert.Contains("2048", result.FallbackReason);
                Assert.StartsWith("CPU: ", result.Status);
                // Refused before any plan or device work.
                Assert.Equal(0, api.PlanCalls);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ASourcePastTheTextureSideIsReducedBeforeUpload()
        {
            // 5000 wide on a 4096 adapter: whole factor 2, so the upload is
            // 2500 wide and the view's zoom/centre scale onto it.
            var (host, api, _) = Create(preference: ViewportRenderingPreference.Gpu);
            api.Adapter = api.Adapter! with { MaxTexture2d = 4096 };
            try
            {
                ViewportHostResult result = await WarmRenderAsync(
                    host,
                    Request(sourceWidth: 5000, sourceHeight: 100, zoom: 0.5f,
                        centerX: 50f, centerY: 40f),
                    CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(2500u, api.LastSourceWidth);
                Assert.Equal(50u, api.LastSourceHeight);
                // 2500 / 5000 = 0.5: the zoom doubles, the centre halves.
                Assert.Equal(1f, api.LastZoom, 4);
                Assert.Equal(25f, api.LastCenterX, 4);
                Assert.Equal(20f, api.LastCenterY, 4);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheIosAutoDefaultReducesTheSourceAndRemapsTheView()
        {
            // The same remap as the generic case above, reached through the
            // iOS Auto default instead of an explicit GPU preference: the
            // upload is reduced by the whole factor and the view is mapped
            // onto it (zoom * factor, centre / factor), so iOS gets the
            // reduced-source path without a user choice.
            ViewportRenderingPreference iosDefault =
                IosDefaultPreference(Architecture.Arm64);
            var (host, api, _) = Create(preference: iosDefault);
            api.Adapter = api.Adapter! with { MaxTexture2d = 4096 };
            try
            {
                ViewportHostResult result = await WarmRenderAsync(
                    host,
                    Request(sourceWidth: 5000, sourceHeight: 100, zoom: 0.5f,
                        centerX: 50f, centerY: 40f),
                    CancellationToken.None);

                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Equal(1, api.SetSourceCalls);
                Assert.Equal(2500u, api.LastSourceWidth);
                Assert.Equal(50u, api.LastSourceHeight);
                Assert.Equal(1f, api.LastZoom, 4);
                Assert.Equal(25f, api.LastCenterX, 4);
                Assert.Equal(20f, api.LastCenterY, 4);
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.Contains("render failed", result.FallbackReason);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, api.DestroyCalls);
                Assert.Empty(api.Live);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFailFromTheWorkerTakesTheRenderLockBeforeDroppingTheSlots()
        {
            var (host, api, engine) = Create();
            object renderLock = typeof(GreyCardViewportHost)
                .GetField("_renderLock", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!
                .GetValue(host)!;
            try
            {
                ViewportHostResult warm = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.NotNull(warm.Frame);
                Assert.Equal(1, api.CreateCalls);

                api.DestroyLockProbe = renderLock;
                engine.HandleValue = IntPtr.Zero;
                Task<ViewportHostResult> failed;
                lock (renderLock)
                {
                    failed = host.RenderAsync(Request(generation: 9), CancellationToken.None);
                    // Release the lock while waiting: with Fail taking it, the
                    // worker acquires it, destroys the slot under it and wakes
                    // us; without it the destroy happens while we hold it.
                    Monitor.Wait(renderLock, TimeSpan.FromSeconds(5));
                }
                ViewportHostResult result = await failed;
                Assert.Null(result.Frame);
                Assert.Contains("not initialized", result.FallbackReason);
                Assert.Equal(1, api.DestroyCalls);
                Assert.True(api.DestroyedUnderRenderLock,
                    "Fail dropped the slot table without the render lock");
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
                ViewportHostResult failed = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(failed.Frame);
                Assert.Contains("LUT not installed", failed.FallbackReason);
                Assert.Equal(0, api.CreateCalls);
                Assert.Null(host.FailedReason);

                engine.PrepareException = null;
                ViewportHostResult recovered = await WarmRenderAsync(host, Request(), CancellationToken.None);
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
                ViewportHostResult first = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.NotNull(first.Frame);
                api.EngineGateProbe = engine.FrameGate;
                ViewportHostResult second = await WarmRenderAsync(host,
                    Request(zoom: 1.25f, centerX: 20f, centerY: 30f, generation: 2),
                    CancellationToken.None);
                Assert.NotNull(second.Frame);
                Assert.True(api.RenderUnderEngineGate,
                    "the viewport frame must run inside the engine transaction");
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
                await WarmRenderAsync(host, Request(edit: edit), CancellationToken.None);
                edit.ExposureEv = 0.75f;
                edit.Contrast = 12f;
                await WarmRenderAsync(host, Request(edit: edit, generation: 2), CancellationToken.None);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);
            }
            finally { host.Dispose(); }

            var (host2, _, engine2) = Create();
            var detailEdit = new RawEditParameters { Clarity = 0f };
            try
            {
                await WarmRenderAsync(host2, Request(edit: detailEdit), CancellationToken.None);
                detailEdit.Clarity = 30f;
                await WarmRenderAsync(host2, Request(edit: detailEdit, generation: 2), CancellationToken.None);
                Assert.Equal(2, engine2.ReadCalls);
            }
            finally { host2.Dispose(); }
        }

        [Fact]
        public async Task OnlyTheNewestRequestRenders()
        {
            var (host, api, _) = Create();
            try
            {
                ViewportHostResult warm = await WarmRenderAsync(
                    host, Request(generation: 0));
                Assert.NotNull(warm.Frame);
                api.RenderEntered = new ManualResetEventSlim(false);
                api.RenderGate = new ManualResetEventSlim(false);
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
                Assert.Equal(3, api.RenderCalls);
                Assert.True(host.Rendered >= 3);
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
                ViewportHostResult result = await WarmRenderAsync(host,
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
            ViewportHostResult warm = await WarmRenderAsync(host, Request());
            Assert.NotNull(warm.Frame);
            api.RenderEntered = new ManualResetEventSlim(false);
            api.RenderGate = new ManualResetEventSlim(false);
            Task<ViewportHostResult> running = host.RenderAsync(Request(), CancellationToken.None);
            Assert.True(api.RenderEntered.Wait(5000));
            Task<ViewportHostResult> pending = host.RenderAsync(
                Request(generation: 2), CancellationToken.None);

            host.Dispose();
            // Dispose completes the pending task under the queue lock only
            // after setting _disposed; await that before releasing the gate
            // so the worker cannot dequeue and render the pending request.
            ViewportHostResult pendingResult = await pending;
            Assert.True(pendingResult.Superseded);
            // The in-flight frame still owns the render lock and the slots;
            // the caller does not wait for it, TeardownTask does.
            Assert.False(host.TeardownTask.IsCompleted);
            api.RenderGate.Set();
            await running;
            await host.TeardownTask;

            Assert.Empty(api.Live);
        }

        [Fact]
        public async Task DisposeWhileAWarmHoldsTheRenderLockReturnsImmediately()
        {
            var (host, api, _) = Create();
            api.SourceEntered = new ManualResetEventSlim(false);
            api.SourceGate = new ManualResetEventSlim(false);
            try
            {
                host.WarmInBackground(Request());
                Assert.True(api.SourceEntered.Wait(5000), "the warm did not reach the upload");

                // The warm holds _renderLock inside SetSource. Dispose must
                // return without waiting for it.
                host.Dispose();
                Assert.False(host.TeardownTask.IsCompleted);
                Assert.NotEmpty(api.Live);

                api.SourceGate.Set();
                await host.WaitForWarmAsync();
                await host.TeardownTask;
                Assert.Empty(api.Live);
            }
            finally
            {
                api.SourceGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task ReplaceActiveImages_ReleasesTheImageOnlyAfterTeardown()
        {
            AvaloniaTestHost.EnsureInitialized();
            // The headless test has no dispatcher loop: keep awaits off the
            // Avalonia synchronization context SetupWithoutStarting installs.
            SynchronizationContext.SetSynchronizationContext(null);
            string catalogPath = Path.Combine(
                Path.GetTempPath(), $"fujify-viewport-{Guid.NewGuid():N}.json");
            var vm = new PhotoEditorViewModel(
                new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                catalogService: new PhotoCatalogService(catalogPath, persistToDisk: false));
            var (host, api, _) = Create();
            var oldPreview = new TrackingOpenImage();
            var oldFull = new TrackingOpenImage();
            SetField(vm, "_activePreviewOpenImage", oldPreview);
            SetField(vm, "_activeFullOpenImage", oldFull);
            SetField(vm, "_viewportHost", host);
            api.SourceEntered = new ManualResetEventSlim(false);
            api.SourceGate = new ManualResetEventSlim(false);
            try
            {
                // A warm holds the render lock across the upload, so the
                // host's teardown cannot complete inside ReplaceActiveImages.
                host.WarmInBackground(Request());
                Assert.True(api.SourceEntered.Wait(5000), "the warm did not reach the upload");

                ReplaceActiveImages(vm, new TrackingOpenImage(), new TrackingOpenImage());
                Assert.False(oldPreview.Disposed);
                Assert.False(oldFull.Disposed);
                Assert.False(host.TeardownTask.IsCompleted);

                api.SourceGate.Set();
                await host.TeardownTask.WaitAsync(TimeSpan.FromSeconds(10));
                await oldPreview.DisposedTask.WaitAsync(TimeSpan.FromSeconds(10));
                await oldFull.DisposedTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                api.SourceGate.Set();
                host.Dispose();
            }
        }

        [Fact]
        public async Task SuspendDropsWorkButKeepsTheDeviceForResume()
        {
            var (host, api, _) = Create();
            try
            {
                ViewportHostResult warm = await WarmRenderAsync(host, Request(), CancellationToken.None);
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

                ViewportHostResult skipped = await WarmRenderAsync(host,
                    Request(generation: 4), CancellationToken.None);
                Assert.True(skipped.Superseded);
                host.Resume();
                ViewportHostResult resumed = await WarmRenderAsync(host,
                    Request(generation: 5), CancellationToken.None);
                Assert.NotNull(resumed.Frame);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public void TheViewportPreferenceResolvesThePlatformDefaultAndReadsTheLegacyFlags()
        {
            Assert.Null(new AppSettings().ViewportRendering);
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Windows, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Windows, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Windows, Architecture.X86));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.MacOS, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.MacOS, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Linux, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Android, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Android, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Android, Architecture.X86));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.IOS, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.IOS, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.DefaultPreference(
                    ViewportPlatformOs.Other, Architecture.X64));

            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.Resolve(
                    ViewportRenderingPreference.Cpu,
                    ViewportPlatformOs.Windows, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.Resolve(
                    ViewportRenderingPreference.Auto,
                    ViewportPlatformOs.Linux, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Gpu,
                ViewportPlatformDefaults.Resolve(
                    ViewportRenderingPreference.Gpu,
                    ViewportPlatformOs.Windows, Architecture.Arm64));
            // A never-chosen iOS install follows the Auto default on the
            // device and the simulator; an explicit saved CPU still wins.
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.Resolve(
                    null, ViewportPlatformOs.IOS, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Auto,
                ViewportPlatformDefaults.Resolve(
                    null, ViewportPlatformOs.IOS, Architecture.X64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.Resolve(
                    ViewportRenderingPreference.Cpu,
                    ViewportPlatformOs.MacOS, Architecture.Arm64));
            Assert.Equal(
                ViewportRenderingPreference.Cpu,
                ViewportPlatformDefaults.Resolve(
                    ViewportRenderingPreference.Cpu,
                    ViewportPlatformOs.IOS, Architecture.Arm64));

            string? saved = Environment.GetEnvironmentVariable(
                ViewportHostOptions.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, null);
                ViewportHostOptions windowsDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.Windows, Architecture.X64);
                Assert.True(windowsDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, windowsDefault.Preference);
                Assert.False(windowsDefault.FromEnvironment);

                ViewportHostOptions otherDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.Linux, Architecture.X64);
                Assert.False(otherDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, otherDefault.Preference);

                ViewportHostOptions androidDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.Android, Architecture.Arm64);
                Assert.True(androidDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, androidDefault.Preference);

                ViewportHostOptions iosDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.IOS, Architecture.Arm64);
                Assert.True(iosDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, iosDefault.Preference);
                Assert.False(iosDefault.FromEnvironment);

                ViewportHostOptions iosSimulatorDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.IOS, Architecture.X64);
                Assert.True(iosSimulatorDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, iosSimulatorDefault.Preference);

                ViewportHostOptions iosExplicitCpu = ViewportHostOptions.Resolve(
                    new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu },
                    ViewportPlatformOs.IOS, Architecture.Arm64);
                Assert.False(iosExplicitCpu.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, iosExplicitCpu.Preference);

                ViewportHostOptions explicitCpu = ViewportHostOptions.Resolve(
                    new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu },
                    ViewportPlatformOs.Windows, Architecture.X64);
                Assert.False(explicitCpu.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, explicitCpu.Preference);

                ViewportHostOptions explicitAuto = ViewportHostOptions.Resolve(
                    new AppSettings { ViewportRendering = ViewportRenderingPreference.Auto },
                    ViewportPlatformOs.Linux, Architecture.X64);
                Assert.True(explicitAuto.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, explicitAuto.Preference);

                var legacy = new AppSettings
                {
                    ViewportRendering = ViewportRenderingPreference.Auto,
                    LegacyViewportTwoPass = true
                };
                ViewportHostOptions legacyOptions = ViewportHostOptions.Resolve(
                    legacy, ViewportPlatformOs.Linux, Architecture.X64);
                Assert.True(legacyOptions.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, legacyOptions.Preference);
                Assert.True(legacyOptions.ForceTwoPass);

                // The environment override still wins over iOS's Auto
                // default, and an unknown value is ignored (Auto stays).
                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, "cpu");
                ViewportHostOptions iosEnvironmentCpu = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.IOS, Architecture.Arm64);
                Assert.False(iosEnvironmentCpu.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, iosEnvironmentCpu.Preference);
                Assert.True(iosEnvironmentCpu.FromEnvironment);

                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, "not-a-mode");
                ViewportHostOptions iosInvalidEnvironment = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.IOS, Architecture.X64);
                Assert.True(iosInvalidEnvironment.Enabled);
                Assert.Equal(
                    ViewportRenderingPreference.Auto, iosInvalidEnvironment.Preference);
                Assert.False(iosInvalidEnvironment.FromEnvironment);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, saved);
            }
        }

        /// <summary>
        /// macOS now resolves a never-chosen preference to Auto, so pin that
        /// an explicit CPU setting and the environment variable still turn
        /// the host off there, and an unknown environment value is ignored
        /// instead of enabling it.
        /// </summary>
        [Fact]
        public void TheMacOsAutoDefaultYieldsToAnExplicitCpuSettingAndTheEnvironmentVariable()
        {
            string? saved = Environment.GetEnvironmentVariable(
                ViewportHostOptions.EnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, null);
                ViewportHostOptions macDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.MacOS, Architecture.Arm64);
                Assert.True(macDefault.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, macDefault.Preference);

                ViewportHostOptions explicitCpu = ViewportHostOptions.Resolve(
                    new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu },
                    ViewportPlatformOs.MacOS, Architecture.Arm64);
                Assert.False(explicitCpu.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, explicitCpu.Preference);
                Assert.False(explicitCpu.FromEnvironment);

                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, "cpu");
                ViewportHostOptions fromEnvironment = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.MacOS, Architecture.X64);
                Assert.False(fromEnvironment.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, fromEnvironment.Preference);
                Assert.True(fromEnvironment.FromEnvironment);

                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, "not-a-value");
                ViewportHostOptions invalid = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.MacOS, Architecture.X64);
                Assert.True(invalid.Enabled);
                Assert.Equal(ViewportRenderingPreference.Auto, invalid.Preference);
                Assert.False(invalid.FromEnvironment);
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
                ViewportHostOptions off = ViewportHostOptions.Resolve(
                    new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu },
                    ViewportPlatformOs.Windows, Architecture.X64);
                Assert.False(off.Enabled);
                Assert.Equal(ViewportRenderingPreference.Cpu, off.Preference);
                Assert.False(off.ForceTwoPass);

                var settings = new AppSettings();
                var cases = new (string Env, AppSettings Setting, ViewportRenderingPreference Preference, bool ForceTwoPass)[]
                {
                    ("auto", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Auto, false),
                    ("gpu", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Gpu, false),
                    ("cpu", new AppSettings { ViewportRendering = ViewportRenderingPreference.Auto }, ViewportRenderingPreference.Cpu, false),
                    ("cpu", new AppSettings(), ViewportRenderingPreference.Cpu, false),
                    ("cpu", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Cpu, false),
                    ("two-pass", new AppSettings { ViewportRendering = ViewportRenderingPreference.Cpu }, ViewportRenderingPreference.Gpu, true),
                    ("off", new AppSettings { ViewportRendering = ViewportRenderingPreference.Gpu }, ViewportRenderingPreference.Cpu, false),
                    ("0", new AppSettings { ViewportRendering = ViewportRenderingPreference.Auto }, ViewportRenderingPreference.Cpu, false),
                    ("false", new AppSettings { ViewportRendering = ViewportRenderingPreference.Gpu }, ViewportRenderingPreference.Cpu, false)
                };
                foreach (var c in cases)
                {
                    Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, c.Env);
                    ViewportHostOptions resolved = ViewportHostOptions.Resolve(
                        c.Setting, ViewportPlatformOs.Windows, Architecture.X64);
                    Assert.Equal(c.Preference, resolved.Preference);
                    Assert.Equal(c.ForceTwoPass, resolved.ForceTwoPass);
                    Assert.True(resolved.FromEnvironment);
                }

                foreach (string invalid in new[] { "two", "true", "1", "something-else" })
                {
                    Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, invalid);
                    settings.ViewportRendering = ViewportRenderingPreference.Gpu;
                    ViewportHostOptions resolved = ViewportHostOptions.Resolve(
                        settings, ViewportPlatformOs.Windows, Architecture.X64);
                    Assert.Equal(ViewportRenderingPreference.Gpu, resolved.Preference);
                    Assert.False(resolved.FromEnvironment);
                }

                Environment.SetEnvironmentVariable(ViewportHostOptions.EnvironmentVariable, "true");
                ViewportHostOptions invalidUsesPlatformDefault = ViewportHostOptions.Resolve(
                    new AppSettings(), ViewportPlatformOs.Windows, Architecture.X64);
                Assert.Equal(ViewportRenderingPreference.Auto, invalidUsesPlatformDefault.Preference);
                Assert.False(invalidUsesPlatformDefault.FromEnvironment);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportHostOptions.EnvironmentVariable, saved);
            }
        }

        [Fact]
        public async Task ThreeDifferentFailedImagesTripTheSessionSafetyNetToCpu()
        {
            var session = new ViewportSessionSafety();

            async Task FailImageAsync(string identity, Action<FakeApi> configure)
            {
                var api = new FakeApi();
                configure(api);
                using var host = new GreyCardViewportHost(
                    api, new FakeEngine(), preferTwoPass: false,
                    ViewportRenderingPreference.Gpu, session: session);
                ViewportHostResult result = await WarmRenderAsync(
                    host, Request(identity: identity), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.False(string.IsNullOrWhiteSpace(result.FallbackReason));
            }

            // The same image failing twice counts once: the threshold is
            // three different images in the session.
            await FailImageAsync("image-a", api => api.RenderCode = GreyCardNative.ErrViewportDeviceLost);
            await FailImageAsync("image-a", api => api.RenderCode = GreyCardNative.ErrViewportTimeout);
            await FailImageAsync("image-b", api => api.CreateCode = GreyCardNative.ErrNotImplemented);
            Assert.False(session.IsTripped);

            await FailImageAsync("image-c", api => api.RenderCode = GreyCardNative.ErrViewportDeviceLost);
            Assert.True(session.IsTripped);

            var nextApi = new FakeApi();
            using var nextHost = new GreyCardViewportHost(
                nextApi, new FakeEngine(), preferTwoPass: false,
                ViewportRenderingPreference.Gpu, session: session);
            ViewportHostResult blocked = await WarmRenderAsync(
                nextHost, Request(identity: "image-d"), CancellationToken.None);
            Assert.Null(blocked.Frame);
            Assert.Equal(ViewportSessionSafety.CpuReason, blocked.FallbackReason);
            Assert.Equal(GreyCardViewportHost.CpuStatus(ViewportSessionSafety.CpuReason), blocked.Status);
            Assert.Contains("CPU:", blocked.Status);
            Assert.Equal(0, nextApi.PlanCalls);
            Assert.Equal(0, nextApi.CreateCalls);
            Assert.Equal(0, nextApi.RenderCalls);
        }

        [Fact]
        public async Task NonQualifyingRenderFailuresDoNotTripTheSessionSafetyNet()
        {
            var session = new ViewportSessionSafety();
            for (int i = 0; i < 4; i++)
            {
                var api = new FakeApi { RenderCode = GreyCardNative.ErrPanic };
                using var host = new GreyCardViewportHost(
                    api, new FakeEngine(), preferTwoPass: false,
                    ViewportRenderingPreference.Gpu, session: session);
                ViewportHostResult result = await WarmRenderAsync(
                    host, Request(identity: $"panic-{i}"), CancellationToken.None);
                Assert.Null(result.Frame);
                Assert.False(session.IsTripped);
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
                ViewportHostResult whole = await WarmRenderAsync(host,
                    Request(targetWidth: 100, targetHeight: 80, zoom: 1f),
                    CancellationToken.None);
                ViewportHostResult region = await WarmRenderAsync(host,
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
                ViewportHostResult masked = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(masked.Frame);
                Assert.Contains("masks", masked.FallbackReason ?? string.Empty);
                Assert.Equal(0, api.RenderCalls);

                engine.HasMasks = false;
                ViewportHostResult cleared = await WarmRenderAsync(host, Request(), CancellationToken.None);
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
                ViewportHostResult result = await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.NotNull(result.Frame);
                Assert.Null(result.FallbackReason);
                Assert.Equal(1, api.RenderCalls);
                Assert.Equal(1, api.CreateCalls);
            }
            finally { host.Dispose(); }
        }

        private static ViewportHostRequest RoleRequest(
            ViewportHostRole role, string identity, int sourceWidth, int sourceHeight,
            RawEditParameters? edit = null, ulong generation = 1, string imageKey = "image-a")
        {
            return new ViewportHostRequest(
                (IntPtr)1, identity, sourceWidth, sourceHeight,
                edit ?? new RawEditParameters(), 0f, 50, 40, 0.5f,
                sourceWidth / 2f, sourceHeight / 2f, generation, role, imageKey);
        }

        [Fact]
        public async Task TwoRoleViewportsAreRetainedAndReusedAcrossFiveCycles()
        {
            var (host, api, engine) = Create();
            var fit = RoleRequest(ViewportHostRole.Fit, "fit", 100, 80);
            var roi = RoleRequest(ViewportHostRole.Roi, "roi", 200, 160);
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, fit)).Frame);
                Assert.NotNull((await WarmRenderAsync(host, roi)).Frame);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.Equal(2, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
                Assert.Equal(480_000, host.ResidentBytes);

                for (int i = 0; i < 5; i++)
                {
                    ViewportHostResult f = await host.RenderAsync(
                        fit with { Generation = (ulong)(10 + i * 2) }, CancellationToken.None);
                    Assert.NotNull(f.Frame);
                    Assert.False(f.Warming);
                    ViewportHostResult z = await host.RenderAsync(
                        roi with { Generation = (ulong)(11 + i * 2) }, CancellationToken.None);
                    Assert.NotNull(z.Frame);
                    Assert.False(z.Warming);
                }

                Assert.Equal(2, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
                Assert.Equal(2, engine.ReadCalls);
                Assert.Equal(2, api.SetSourceCalls);
                Assert.Equal(12, api.RenderCalls);
            }
            finally { host.Dispose(); }
            Assert.Equal(2, api.DestroyCalls);
            Assert.Empty(api.Live);
        }

        [Fact]
        public async Task TheReadBackScratchIsReusedPerTargetSize()
        {
            var (host, api, _) = Create();
            try
            {
                // The caller returns each frame buffer once it has copied it,
                // so the next render of the same size reuses it.
                ViewportHostResult first = await WarmRenderAsync(
                    host, Request(targetWidth: 50, targetHeight: 40));
                host.ReleaseFrame(first.Frame!, interactive: false, ViewportHostRole.Fit);
                ViewportHostResult second = await WarmRenderAsync(host, Request(
                    targetWidth: 60, targetHeight: 30, generation: 2));
                host.ReleaseFrame(second.Frame!, interactive: false, ViewportHostRole.Fit);
                ViewportHostResult third = await WarmRenderAsync(host, Request(
                    targetWidth: 50, targetHeight: 40, generation: 3));
                host.ReleaseFrame(third.Frame!, interactive: false, ViewportHostRole.Fit);

                Assert.Equal(3, api.RgbaBuffers.Count);
                Assert.Same(api.RgbaBuffers[0], api.RgbaBuffers[2]);
                Assert.NotSame(api.RgbaBuffers[0], api.RgbaBuffers[1]);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AnUploadedSourceIsNotRetainedByTheSlot()
        {
            var (host, _, engine) = Create();
            WeakReference? source = null;
            engine.OnDeveloped = rgb => source = new WeakReference(rgb);
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, Request())).Frame);
                Assert.NotNull(source);
                for (int i = 0; i < 5 && source.IsAlive; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                }
                Assert.False(source.IsAlive,
                    "the slot must not retain the uploaded float source");
                // The size stays in the budget arithmetic.
                Assert.Equal(100 * 80 * 3 * 4, host.ResidentBytes);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task FirstUseWarmsInTheBackgroundAndTheNextSettleUsesTheGpu()
        {
            var (host, api, engine) = Create();
            var fit = RoleRequest(ViewportHostRole.Fit, "fit", 100, 80);
            engine.ReadEntered = new ManualResetEventSlim(false);
            engine.ReadGate = new ManualResetEventSlim(false);
            try
            {
                ViewportHostResult first = await host.RenderAsync(fit, CancellationToken.None);
                Assert.True(first.Warming);
                Assert.Null(first.Frame);
                Assert.Equal("CPU: warming GPU viewport", first.Status);
                Assert.Equal(0, api.CreateCalls);
                Assert.Equal(0, engine.ReadCalls);

                host.WarmInBackground(fit);
                Assert.True(engine.ReadEntered.Wait(5000), "the warm develop did not start");
                ViewportHostResult during = await host.RenderAsync(
                    fit with { Generation = 2 }, CancellationToken.None);
                Assert.True(during.Warming);
                Assert.Null(during.Frame);
                Assert.Equal("CPU: warming GPU viewport", during.Status);

                engine.ReadGate.Set();
                await host.WaitForWarmAsync();
                ViewportHostResult after = await host.RenderAsync(
                    fit with { Generation = 3 }, CancellationToken.None);
                Assert.NotNull(after.Frame);
                Assert.False(after.Warming);
                Assert.StartsWith("GPU:", after.Status);
                Assert.Equal(1, api.CreateCalls);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, api.SetSourceCalls);
            }
            finally
            {
                engine.ReadGate.Set();
                host.Dispose();
            }
        }

        [Theory]
        [InlineData("white-balance")]
        [InlineData("tint")]
        [InlineData("clarity")]
        [InlineData("texture")]
        [InlineData("dehaze")]
        [InlineData("noise")]
        [InlineData("capture-sharpen")]
        [InlineData("lens")]
        [InlineData("lens-blur")]
        [InlineData("hot-pixels")]
        [InlineData("mono")]
        [InlineData("geometry")]
        [InlineData("spots")]
        public async Task ADevelopmentEditInvalidatesBothViewportsAndReusesTheDevice(string kind)
        {
            var (host, api, engine) = Create();
            var edit = new RawEditParameters();
            var fit = RoleRequest(ViewportHostRole.Fit, "fit", 100, 80, edit);
            var roi = RoleRequest(ViewportHostRole.Roi, "roi", 200, 160, edit);
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, fit)).Frame);
                Assert.NotNull((await WarmRenderAsync(host, roi)).Frame);
                Assert.Equal(2, api.CreateCalls);
                Assert.Equal(2, api.SetSourceCalls);
                Assert.Equal(2, engine.ReadCalls);

                MutateEdit(edit, kind);
                ViewportHostResult warming = await host.RenderAsync(
                    fit with { Generation = 10 }, CancellationToken.None);
                Assert.True(warming.Warming);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));

                host.WarmInBackground(fit with { Generation = 10 });
                await host.WaitForWarmAsync();
                ViewportHostResult gpu = await host.RenderAsync(
                    fit with { Generation = 11 }, CancellationToken.None);
                Assert.NotNull(gpu.Frame);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.Equal(2, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
                Assert.Equal(3, api.SetSourceCalls);
                Assert.Equal(3, engine.ReadCalls);

                ViewportHostResult roiWarming = await host.RenderAsync(
                    roi with { Generation = 12 }, CancellationToken.None);
                Assert.True(roiWarming.Warming);
                host.WarmInBackground(roi with { Generation = 12 });
                await host.WaitForWarmAsync();
                Assert.NotNull((await host.RenderAsync(
                    roi with { Generation = 13 }, CancellationToken.None)).Frame);
                Assert.Equal(4, engine.ReadCalls);
                Assert.Equal(4, api.SetSourceCalls);
                Assert.Equal(2, api.CreateCalls);
                Assert.Equal(0, api.DestroyCalls);
            }
            finally { host.Dispose(); }
        }

        private static void MutateEdit(RawEditParameters edit, string kind)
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
                case "dehaze":
                    edit.Dehaze = 15f;
                    break;
                case "noise":
                    edit.GreyCardNoiseEnabled = true;
                    edit.GreyCardNoiseStrength = 1.5f;
                    break;
                case "capture-sharpen":
                    edit.GreyCardCaptureSharpenAutoRadius = false;
                    edit.GreyCardCaptureSharpenRadius = 1.1f;
                    break;
                case "lens":
                    edit.LensManualDistortion = 20f;
                    break;
                case "lens-blur":
                    edit.LensBlur.Enabled = true;
                    edit.LensBlur.Amount = 60f;
                    break;
                case "hot-pixels":
                    edit.RemoveHotPixels = false;
                    break;
                case "mono":
                    edit.MonoFilter = MonoColorFilter.Red;
                    break;
                case "geometry":
                    edit.StraightenAngleDeg = 1.5f;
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
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        [Fact]
        public async Task AnImageSwitchDestroysBothRoleViewports()
        {
            var (host, api, engine) = Create();
            var fit = RoleRequest(ViewportHostRole.Fit, "a-fit", 100, 80);
            var roi = RoleRequest(ViewportHostRole.Roi, "a-roi", 200, 160);
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, fit)).Frame);
                Assert.NotNull((await WarmRenderAsync(host, roi)).Frame);
                Assert.Equal(2, api.CreateCalls);

                var next = fit with
                {
                    SourceIdentity = "b-fit", ImageKey = "image-b", Generation = 20
                };
                ViewportHostResult warming = await host.RenderAsync(next, CancellationToken.None);
                Assert.True(warming.Warming);
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.Equal(2, api.DestroyCalls);
                Assert.Empty(api.Live);

                Assert.NotNull((await WarmRenderAsync(host, next)).Frame);
                Assert.Equal(3, api.CreateCalls);
                Assert.Equal(3, engine.ReadCalls);
                host.Dispose();
                Assert.Equal(3, api.DestroyCalls);
                Assert.Empty(api.Live);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheMemoryBudgetEvictsTheLeastRecentlyUsedViewport()
        {
            var api = new FakeApi { MemoryPerViewport = 100L * 1024 };
            var engine = new FakeEngine();
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 500L * 1024);
            var fit = RoleRequest(ViewportHostRole.Fit, "fit", 100, 80);
            var roi = RoleRequest(ViewportHostRole.Roi, "roi", 200, 160);

            Assert.NotNull((await WarmRenderAsync(host, fit)).Frame);
            Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
            Assert.NotNull((await WarmRenderAsync(host, roi)).Frame);
            Assert.Equal(1, host.Evictions);
            Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
            Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
            Assert.Contains("LRU fit", host.LastEvictionNote);
            Assert.Contains("budget", host.LastEvictionNote);
            Assert.Null(host.FailedReason);
            Assert.True(host.ResidentBytes <= host.MemoryBudgetBytes);

            Assert.NotNull((await WarmRenderAsync(host, fit)).Frame);
            Assert.Equal(2, host.Evictions);
            Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
            Assert.False(host.IsViewportWarm(ViewportHostRole.Roi));
            Assert.Contains("LRU roi", host.LastEvictionNote);
            Assert.True(host.ResidentBytes <= host.MemoryBudgetBytes);
            Assert.Equal(3, api.CreateCalls);
            Assert.Equal(2, api.DestroyCalls);

            // A single slot larger than the whole budget stays resident:
            // evicting it would re-develop the source on every frame.
            var oversizedApi = new FakeApi { MemoryPerViewport = 600L * 1024 };
            var oversizedEngine = new FakeEngine();
            using var oversizedHost = new GreyCardViewportHost(
                oversizedApi, oversizedEngine, preferTwoPass: false,
                ViewportRenderingPreference.Gpu, memoryBudgetBytes: 500L * 1024);

            Assert.NotNull((await WarmRenderAsync(oversizedHost, fit)).Frame);
            Assert.True(oversizedHost.IsViewportWarm(ViewportHostRole.Fit));
            Assert.True(oversizedHost.ResidentBytes > oversizedHost.MemoryBudgetBytes);
            Assert.Equal(1, oversizedHost.OversizedKeepNotes);
            Assert.Contains("kept oversized fit", oversizedHost.LastOversizedKeepNote);
            Assert.Contains("only resident", oversizedHost.LastOversizedKeepNote);

            int creates = oversizedApi.CreateCalls;
            int reads = oversizedEngine.ReadCalls;
            Assert.NotNull((await WarmRenderAsync(oversizedHost, fit)).Frame);
            Assert.True(oversizedHost.IsViewportWarm(ViewportHostRole.Fit));
            Assert.Equal(creates, oversizedApi.CreateCalls);
            Assert.Equal(reads, oversizedEngine.ReadCalls);
            Assert.Equal(1, oversizedHost.OversizedKeepNotes);

            // A later other-role slot evicts it by the normal LRU rule.
            Assert.NotNull((await WarmRenderAsync(oversizedHost, roi)).Frame);
            Assert.False(oversizedHost.IsViewportWarm(ViewportHostRole.Fit));
            Assert.True(oversizedHost.IsViewportWarm(ViewportHostRole.Roi));
            Assert.Contains("LRU fit", oversizedHost.LastEvictionNote);
        }

        /// <summary>
        /// Stage 4a: the live budget covers a 60 MP source on a desktop GPU
        /// (well past the old 3 GiB discrete / 1.5 GiB integrated defaults)
        /// and comes from the injected memory snapshot, not a constant.
        /// </summary>
        [Theory]
        [InlineData(2, 10871635968L)] // discrete: 87.5% of 7 GiB free + 25% of 16 GiB
        [InlineData(1, 6576668672L)]  // integrated: 87.5% of min(7, 16) GiB
        public async Task TheLiveMemoryBudgetCoversTheLargeSource(
            int typeCode, long expectedBytes)
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            var probe = new FakeMemoryProbe
            {
                Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
            };
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: probe);
            api.Adapter = api.Adapter! with
            {
                Type = (GreyCardNative.GreyCardViewportAdapterType)typeCode
            };
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, Request())).Frame);
                Assert.Equal(expectedBytes, host.MemoryBudgetBytes);
                Assert.Equal("fake", host.MemoryBudgetSource);
                Assert.Equal(1, probe.Calls);
                Assert.Equal("Fake GPU", probe.LastAdapterName);
                Assert.Equal(
                    (GreyCardNative.GreyCardViewportAdapterType)typeCode,
                    probe.LastAdapterType);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheMemoryQueryRunsOncePerHostLifetime()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            var probe = new FakeMemoryProbe
            {
                Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
            };
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: probe);
            try
            {
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Fit, "fit", 100, 80))).Frame);
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Roi, "roi", 100, 80))).Frame);
                Assert.NotNull((await WarmRenderAsync(host, Request())).Frame);
                Assert.Equal(1, probe.Calls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheMemoryQueryIsRepeatedAfterEvictionPressure()
        {
            var api = new FakeApi { MemoryPerViewport = 100L * 1024 };
            var engine = new FakeEngine();
            var probe = new FakeMemoryProbe
            {
                // 300 KiB of slots plus the CPU share: two 100 KiB viewports
                // with their sources are already over it, so the second warm
                // evicts.
                Snapshot = new ViewportMemorySnapshot(200L * 1024, 0, 0, "fake")
            };
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: probe);
            try
            {
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Fit, "fit", 100, 80))).Frame);
                int callsAfterFirst = probe.Calls;
                Assert.Equal(1, callsAfterFirst);
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Roi, "roi", 200, 160))).Frame);
                Assert.True(host.Evictions >= 1);
                // The next enforce re-reads the live picture; the throttle
                // keeps it off every frame, so wait it out first.
                await Task.Delay(GreyCardViewportHost.BudgetRefreshMinIntervalMs + 100);
                Assert.NotNull((await WarmRenderAsync(host, Request())).Frame);
                Assert.True(probe.Calls > callsAfterFirst,
                    $"the budget was not re-queried after eviction pressure: calls={probe.Calls} " +
                    $"queries={host.BudgetQueries} pending={host.BudgetRefreshPendingForTests} " +
                    $"source={host.MemoryBudgetSource} evictions={host.Evictions}");
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheOldDefaultsRemainOnlyWhenNothingIsQueryable()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            var probe = new FakeMemoryProbe { Snapshot = ViewportMemorySnapshot.Unknown };
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: probe);
            try
            {
                Assert.NotNull((await WarmRenderAsync(host, Request())).Frame);
                Assert.Equal(
                    ViewportMemoryBudget.Fallback(
                        GreyCardNative.GreyCardViewportAdapterType.Discrete),
                    host.MemoryBudgetBytes);
                Assert.Equal("fallback", host.MemoryBudgetSource);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ACreateFailureEvictsTheOtherViewportAndRetriesOnce()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: new FakeMemoryProbe
                {
                    Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
                });
            try
            {
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Fit, "fit", 100, 80))).Frame);
                api.FailCreateOnce = 1;
                ViewportHostResult retried = await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Roi, "roi", 200, 160));
                Assert.True(retried.Frame != null,
                    $"frame null: fallback={retried.FallbackReason} warming={retried.Warming} " +
                    $"superseded={retried.Superseded} pressure={host.PressureEvictions} " +
                    $"retries={host.AllocationRetries} creates={api.CreateCalls} " +
                    $"destroys={api.DestroyCalls} source={api.SetSourceCalls} " +
                    $"failed={host.FailedReason}");
                Assert.Equal(1, host.PressureEvictions);
                Assert.Equal(1, host.AllocationRetries);
                Assert.Equal(1, host.AllocationRetrySuccesses);
                Assert.Contains("allocation failed", host.LastPressureEvictionNote);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.Null(host.FailedReason);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AnUploadFailureEvictsTheOtherViewportAndRetriesOnce()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: new FakeMemoryProbe
                {
                    Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
                });
            try
            {
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Fit, "fit", 100, 80))).Frame);
                api.FailSourceOnce = 1;
                ViewportHostResult retried = await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Roi, "roi", 200, 160));
                Assert.True(retried.Frame != null,
                    $"frame null: fallback={retried.FallbackReason} warming={retried.Warming} " +
                    $"superseded={retried.Superseded} pressure={host.PressureEvictions} " +
                    $"retries={host.AllocationRetries} creates={api.CreateCalls} " +
                    $"destroys={api.DestroyCalls} source={api.SetSourceCalls} " +
                    $"failed={host.FailedReason}");
                Assert.Equal(1, host.PressureEvictions);
                Assert.Equal(1, host.AllocationRetries);
                Assert.Equal(1, host.AllocationRetrySuccesses);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
                Assert.False(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.Null(host.FailedReason);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task AFailureWithNothingToEvictKeepsThePerImageLatch()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: new FakeMemoryProbe
                {
                    Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
                });
            try
            {
                // No other slot exists to free: no retry, the per-image latch
                // answers the next render without touching the engine.
                api.FailSourceOnce = 1;
                ViewportHostResult first =
                    await WarmRenderAsync(host, Request(), CancellationToken.None);
                Assert.Null(first.Frame);
                Assert.Contains("could not be uploaded", first.FallbackReason);
                Assert.Equal(0, host.PressureEvictions);
                Assert.Equal(0, host.AllocationRetries);
                int reads = engine.ReadCalls;
                // The latch was consumed by that answer: the next frame asks
                // for a warm instead of drawing, and does not develop.
                ViewportHostResult second =
                    await host.RenderAsync(Request(), CancellationToken.None);
                Assert.True(second.Warming);
                Assert.Equal(reads, engine.ReadCalls);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task TheDevelopedSourceCacheIsEvictedBeforeAViewport()
        {
            var api = new FakeApi { MemoryPerViewport = 100L * 1024 };
            var engine = new FakeEngine();
            var cache = new ViewportSourceCache(1024 * 1024);
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 256L * 1024, session: new ViewportSessionSafety(),
                sourceCache: cache);
            try
            {
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Fit, "fit", 100, 80))).Frame);
                Assert.NotNull((await WarmRenderAsync(
                    host, RoleRequest(ViewportHostRole.Roi, "roi", 100, 80))).Frame);
                // The two 100 KiB viewports fit the 256 KiB budget; the cached
                // source (charged once, at the cache) does not: the cache goes
                // first and the viewports stay.
                Assert.True(cache.Count == 0,
                    $"count={cache.Count} bytes={cache.Bytes} budget={cache.BudgetBytes} " +
                    $"resident={host.ResidentBytes} hostBudget={host.MemoryBudgetBytes} " +
                    $"entries={DescribeCache(cache)}");
                Assert.Equal(0, host.Evictions);
                Assert.True(host.IsViewportWarm(ViewportHostRole.Fit));
                Assert.True(host.IsViewportWarm(ViewportHostRole.Roi));
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ACacheHitReusesTheDevelopedSourceWithoutDevelopingAgain()
        {
            var api = new FakeApi();
            var engine = new FakeEngine();
            var cache = new ViewportSourceCache(1024 * 1024);
            using var host = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: new FakeMemoryProbe
                {
                    Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
                },
                sourceCache: cache);
            try
            {
                var first = RoleRequest(ViewportHostRole.Fit, "fit", 100, 80);
                Assert.NotNull((await WarmRenderAsync(host, first)).Frame);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(1, cache.Count);
                float[] developed = (float[])api.LastSourceRgb!.Target!;
                Assert.NotNull(developed);

                // The same file reopened: a new source identity, the same
                // image, size and development, so the cached source is the
                // one to upload.
                var reopened = first with { SourceIdentity = "fit-reopened" };
                Assert.NotNull((await WarmRenderAsync(host, reopened)).Frame);

                Assert.Equal(1, engine.ReadCalls); // no second develop
                Assert.Equal(1, cache.Hits);
                Assert.Same(developed, api.LastSourceRgb!.Target);
            }
            finally { host.Dispose(); }
        }

        [Fact]
        public async Task ACachedReducedSourceKeepsItsFactorForTheViewRemap()
        {
            // A source past the adapter's texture side is reduced before it is
            // stored; the entry carries the exact factor, so the next host that
            // hits it remaps the view by 2 even though the reduced array now
            // fits the adapter whole.
            var probe = new FakeMemoryProbe
            {
                Snapshot = new ViewportMemorySnapshot(8 * Gib, 1 * Gib, 16 * Gib, "fake")
            };
            var cache = new ViewportSourceCache(16 * 1024 * 1024);
            ViewportHostRequest request = Request(
                sourceWidth: 5000, sourceHeight: 100, zoom: 0.5f,
                centerX: 1000f, centerY: 50f);
            string key = ViewportSourceCache.KeyFor(
                "a", 5000, 100, 0f, GreyCardViewportHost.DevelopKey(request));

            var api = new FakeApi();
            api.Adapter = api.Adapter! with { MaxTexture2d = 4096 };
            var engine = new FakeEngine();
            using (var first = new GreyCardViewportHost(
                api, engine, preferTwoPass: false, ViewportRenderingPreference.Gpu,
                memoryBudgetBytes: 0, session: new ViewportSessionSafety(),
                memoryProbe: probe, sourceCache: cache))
            {
                ViewportHostResult warmed = await WarmRenderAsync(
                    first, request, CancellationToken.None);
                Assert.NotNull(warmed.Frame);
                Assert.Equal(1, engine.ReadCalls);
                Assert.Equal(2500u, api.LastSourceWidth);
                Assert.Equal(50u, api.LastSourceHeight);
                Assert.Equal(1, cache.Count);
                Assert.True(cache.TryGet(
                    key, out _, out int cachedWidth, out int cachedHeight,
                    out int cachedFactor));
                Assert.Equal(2500, cachedWidth);
                Assert.Equal(50, cachedHeight);
                Assert.Equal(2, cachedFactor);
            }

            var secondApi = new FakeApi();
            secondApi.Adapter = secondApi.Adapter! with { MaxTexture2d = 4096 };
            var secondEngine = new FakeEngine();
            using (var second = new GreyCardViewportHost(
                secondApi, secondEngine, preferTwoPass: false,
                ViewportRenderingPreference.Gpu, memoryBudgetBytes: 0,
                session: new ViewportSessionSafety(), memoryProbe: probe,
                sourceCache: cache))
            {
                ViewportHostResult hit = await WarmRenderAsync(
                    second, request, CancellationToken.None);

                Assert.NotNull(hit.Frame);
                // The cached reduced array is uploaded: no second develop.
                Assert.Equal(0, secondEngine.ReadCalls);
                Assert.Equal(2, cache.Hits);
                Assert.Equal(2500u, secondApi.LastSourceWidth);
                Assert.Equal(50u, secondApi.LastSourceHeight);
                // The stored exact factor 2: zoom doubles, centre halves.
                Assert.Equal(1f, secondApi.LastZoom);
                Assert.Equal(500f, secondApi.LastCenterX);
                Assert.Equal(25f, secondApi.LastCenterY);
            }

            // A smaller adapter cannot hold the cached array: the entry is not
            // reused with a composed factor, the source is developed afresh
            // and reduced by this adapter's own factor 3.
            var thirdApi = new FakeApi();
            thirdApi.Adapter = thirdApi.Adapter! with { MaxTexture2d = 2048 };
            var thirdEngine = new FakeEngine();
            using (var third = new GreyCardViewportHost(
                thirdApi, thirdEngine, preferTwoPass: false,
                ViewportRenderingPreference.Gpu, memoryBudgetBytes: 0,
                session: new ViewportSessionSafety(), memoryProbe: probe,
                sourceCache: cache))
            {
                ViewportHostResult fresh = await WarmRenderAsync(
                    third, request, CancellationToken.None);

                Assert.NotNull(fresh.Frame);
                Assert.Equal(1, thirdEngine.ReadCalls); // developed fresh
                Assert.Equal(1667u, thirdApi.LastSourceWidth);
                Assert.Equal(34u, thirdApi.LastSourceHeight);
                // Factor 3, not the cached 2 composed with 2.
                Assert.Equal(1.5f, thirdApi.LastZoom);
                Assert.Equal(1000f / 3f, thirdApi.LastCenterX, 4);
                Assert.Equal(50f / 3f, thirdApi.LastCenterY, 4);
                Assert.NotEqual(2f, thirdApi.LastZoom);
            }
        }
    }
}
