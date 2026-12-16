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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Study only: the fit <-> full-ROI viewport transition timing on
    /// non-Fujifilm RAWs in Release, broken into develop, create/compile,
    /// upload, render/read back and bitmap creation, against the CPU
    /// preview baseline. Also records the first-zoom stale-while-revalidate
    /// switch and the two-viewport create count over five cycles. Not
    /// part of the default suite.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardViewportTransitionStudyTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardViewportTransitionStudyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class TimingApi : IGreyCardViewportApi
        {
            private readonly IGreyCardViewportApi _inner;
            public long PlanTicks;
            public long CreateTicks;
            public long DestroyTicks;
            public long SetSourceTicks;
            public long SetViewTicks;
            public long RenderTicks;
            public int CreateCalls;
            public int DestroyCalls;
            public int SetSourceCalls;
            public int RenderCalls;

            public TimingApi(IGreyCardViewportApi inner) => _inner = inner;

            public void Reset()
            {
                PlanTicks = CreateTicks = DestroyTicks = SetSourceTicks = SetViewTicks = RenderTicks = 0;
                CreateCalls = DestroyCalls = SetSourceCalls = RenderCalls = 0;
            }

            public GreyCardNative.GreyCardViewportAdapter? QueryViewportAdapter() =>
                _inner.QueryViewportAdapter();

            public GreyCardNative.GreyCardViewportPlan? PlanViewport(
                uint sourceWidth, uint sourceHeight, uint maxEdge, uint flags)
            {
                long t = Stopwatch.GetTimestamp();
                GreyCardNative.GreyCardViewportPlan? plan =
                    _inner.PlanViewport(sourceWidth, sourceHeight, maxEdge, flags);
                PlanTicks += Stopwatch.GetTimestamp() - t;
                return plan;
            }

            public int Create(IntPtr engine, uint mode, out IntPtr viewport, out string error)
            {
                CreateCalls++;
                long t = Stopwatch.GetTimestamp();
                int code = _inner.Create(engine, mode, out viewport, out error);
                CreateTicks += Stopwatch.GetTimestamp() - t;
                return code;
            }

            public void Destroy(IntPtr viewport)
            {
                DestroyCalls++;
                long t = Stopwatch.GetTimestamp();
                _inner.Destroy(viewport);
                DestroyTicks += Stopwatch.GetTimestamp() - t;
            }

            public bool SetSource(IntPtr viewport, float[] rgb, int width, int height, out string error)
            {
                SetSourceCalls++;
                long t = Stopwatch.GetTimestamp();
                bool ok = _inner.SetSource(viewport, rgb, width, height, out error);
                SetSourceTicks += Stopwatch.GetTimestamp() - t;
                return ok;
            }

            public bool SetView(IntPtr viewport, int targetWidth, int targetHeight, float zoom,
                float centerX, float centerY, out string error)
            {
                long t = Stopwatch.GetTimestamp();
                bool ok = _inner.SetView(viewport, targetWidth, targetHeight, zoom, centerX, centerY, out error);
                SetViewTicks += Stopwatch.GetTimestamp() - t;
                return ok;
            }

            public int Render(IntPtr viewport, IntPtr engine, byte[] rgba, out int width, out int height,
                long readbackBytes, out string error)
            {
                RenderCalls++;
                long t = Stopwatch.GetTimestamp();
                int code = _inner.Render(viewport, engine, rgba, out width, out height, readbackBytes, out error);
                RenderTicks += Stopwatch.GetTimestamp() - t;
                return code;
            }

            public long QueryMemory(IntPtr viewport) => _inner.QueryMemory(viewport);
        }

        private sealed class TimingEngine : IViewportHostEngine
        {
            private readonly IViewportHostEngine _inner;
            public long PrepareTicks;
            public long ReadTicks;
            public int ReadCalls;

            public TimingEngine(IViewportHostEngine inner) => _inner = inner;

            public void Reset()
            {
                PrepareTicks = ReadTicks = 0;
                ReadCalls = 0;
            }

            public IntPtr Handle => _inner.Handle;
            public bool HasMasks => _inner.HasMasks;

            public void PrepareEdit(RawEditParameters edit, float baseLiftEv, float frameAspect)
            {
                long t = Stopwatch.GetTimestamp();
                _inner.PrepareEdit(edit, baseLiftEv, frameAspect);
                PrepareTicks += Stopwatch.GetTimestamp() - t;
            }

            public float[]? ReadDevelopedWorkingPicture(
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                long t = Stopwatch.GetTimestamp();
                float[]? rgb = _inner.ReadDevelopedWorkingPicture(
                    imageHandle, displayWidth, displayHeight, out width, out height, out error);
                ReadTicks += Stopwatch.GetTimestamp() - t;
                return rgb;
            }

            public float[]? DevelopWorkingPicture(
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                IntPtr imageHandle, int displayWidth, int displayHeight,
                out int width, out int height, out string? error)
            {
                ReadCalls++;
                long t = Stopwatch.GetTimestamp();
                float[]? rgb = _inner.DevelopWorkingPicture(
                    edit, baseLiftEv, frameAspect, imageHandle, displayWidth, displayHeight,
                    out width, out height, out error);
                ReadTicks += Stopwatch.GetTimestamp() - t;
                return rgb;
            }

            public ViewportFrameOutcome RenderViewportFrame(
                IGreyCardViewportApi api, IntPtr viewport,
                RawEditParameters edit, float baseLiftEv, float frameAspect,
                int targetWidth, int targetHeight, float zoom, float centerX, float centerY,
                byte[] rgba, long readbackBytes)
            {
                long t = Stopwatch.GetTimestamp();
                ViewportFrameOutcome outcome = _inner.RenderViewportFrame(
                    api, viewport, edit, baseLiftEv, frameAspect,
                    targetWidth, targetHeight, zoom, centerX, centerY, rgba, readbackBytes);
                PrepareTicks += Stopwatch.GetTimestamp() - t;
                return outcome;
            }
        }

        private readonly record struct HostTransition(
            double TotalMs, double PrepareMs, double DevelopMs, double CreateMs, double DestroyMs,
            double UploadMs, double SetViewMs, double RenderMs, double HostCopyMs, double BitmapMs,
            int CreateCalls, int DestroyCalls, int SetSourceCalls, int ReadCalls,
            bool Frame, bool Warming, string Status);

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static double Median(double[] values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        private static double CreateBitmap(PreviewFrame frame)
        {
            long t = Stopwatch.GetTimestamp();
            var wb = new WriteableBitmap(
                new PixelSize(frame.Width, frame.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            using (var fb = wb.Lock())
            {
                int stride = fb.RowBytes;
                int rowBytes = frame.Width * 4;
                if (stride == rowBytes)
                {
                    Marshal.Copy(frame.BgraBytes, 0, fb.Address, frame.BgraBytes.Length);
                }
                else
                {
                    for (int y = 0; y < frame.Height; y++)
                    {
                        Marshal.Copy(frame.BgraBytes, y * rowBytes, fb.Address + y * stride, rowBytes);
                    }
                }
            }
            return Ms(Stopwatch.GetTimestamp() - t);
        }

        private async Task<HostTransition> MeasureHostAsync(
            GreyCardViewportHost host, ViewportHostRequest request,
            TimingApi api, TimingEngine engine)
        {
            api.Reset();
            engine.Reset();
            long start = Stopwatch.GetTimestamp();
            ViewportHostResult result = await host.RenderAsync(request, CancellationToken.None);
            long stop = Stopwatch.GetTimestamp();
            double total = Ms(stop - start);
            double bitmap = 0;
            if (result.Frame != null)
            {
                _ = result.Frame.ToRenderedPhotoResult();
                bitmap = CreateBitmap(result.Frame);
            }
            double known = Ms(engine.PrepareTicks + engine.ReadTicks + api.CreateTicks +
                api.DestroyTicks + api.SetSourceTicks + api.SetViewTicks + api.RenderTicks);
            return new HostTransition(
                total, Ms(engine.PrepareTicks), Ms(engine.ReadTicks), Ms(api.CreateTicks),
                Ms(api.DestroyTicks), Ms(api.SetSourceTicks), Ms(api.SetViewTicks), Ms(api.RenderTicks),
                Math.Max(0, total - known), bitmap,
                api.CreateCalls, api.DestroyCalls, api.SetSourceCalls, engine.ReadCalls,
                result.Frame != null, result.Warming, result.Status);
        }

        private static async Task<double> MeasureCpuAsync(
            GreyCardRenderEngine engine, GreyCardOpenImage image, RawEditParameters edit,
            RenderPreviewRequest request, bool createBitmap)
        {
            long t = Stopwatch.GetTimestamp();
            PreviewFrame frame = await engine.RenderPreviewAsync(
                image, edit, 0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint,
                request, CancellationToken.None);
            double total = Ms(Stopwatch.GetTimestamp() - t);
            if (createBitmap) _ = CreateBitmap(frame);
            return total;
        }

        private void PrintHost(string raw, string label, HostTransition t)
        {
            _output.WriteLine(
                "{0} {1}: total {2:F1} ms | prepare {3:F1} | develop {4:F1} | create {5:F1} (x{6}) | " +
                "destroy {7:F1} (x{8}) | upload {9:F1} (x{10}) | setview {11:F1} | render+readback {12:F1} | " +
                "host copy+hist {13:F1} | bitmap {14:F1} | read calls {15} | frame={16} warming={17} | {18}",
                raw, label, t.TotalMs, t.PrepareMs, t.DevelopMs, t.CreateMs, t.CreateCalls,
                t.DestroyMs, t.DestroyCalls, t.UploadMs, t.SetSourceCalls, t.SetViewMs, t.RenderMs,
                t.HostCopyMs, t.BitmapMs, t.ReadCalls, t.Frame, t.Warming, t.Status);
        }

        [Fact]
        public async Task MeasureReleaseTransitionsAndAssertAcceptanceOnNikonAndCanon()
        {
            if (!GreyCardNative.IsAvailable)
            {
                _output.WriteLine("SKIPPED: greycard_ffi is not available");
                return;
            }
            GreyCardNative.GreyCardViewportAdapter? adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !adapter.Present || !adapter.ShaderCompiled)
            {
                _output.WriteLine("SKIPPED: no usable viewport adapter");
                return;
            }
            string? root = FindRepoRoot();
            if (root == null)
            {
                _output.WriteLine("SKIPPED: no test_files root");
                return;
            }
            if (new OfficialLutService().ResolveLutFilePath(FilmProfileId.Provia) == null)
            {
                _output.WriteLine("SKIPPED: no PROVIA LUT (set FUJIFIER_LUT_DIR)");
                return;
            }
            try { Fujify.Program.BuildAvaloniaApp().SetupWithoutStarting(); } catch { }
            SynchronizationContext.SetSynchronizationContext(null);

            _output.WriteLine(
                "adapter {0} type={1} backend={2}; release={3}; process={4}",
                adapter.Name, adapter.Type, adapter.Backend,
                Environment.Version, Process.GetCurrentProcess().ProcessName);

            foreach (string rawName in new[] { "Nikon-Z6.NEF", "Canon-EOS-D60.CRW" })
            {
                string raw = Path.Combine(root, "test_files", rawName);
                if (!File.Exists(raw))
                {
                    _output.WriteLine("{0}: missing", rawName);
                    continue;
                }

                await using var engine = new GreyCardRenderEngine();
                using var preview = (GreyCardOpenImage)await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 1600));
                using var full = (GreyCardOpenImage)await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: 1600));
                _output.WriteLine(
                    "{0}: preview {1}x{2}, full {3}x{4}",
                    rawName, preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight,
                    full.Metadata.DisplayWidth, full.Metadata.DisplayHeight);

                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Provia,
                    LutStrength = 100f,
                    ColorChrome = EffectStrength.Strong
                };

                const int vpW = 1600;
                const int vpH = 1000;
                PhotoEditorViewModel.WholeHostView(
                    preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight, vpW, vpH,
                    out int fitW, out int fitH, out float fitZoom);
                int roiW = Math.Min(full.Metadata.DisplayWidth, vpW);
                int roiH = Math.Max(1, (int)Math.Round(
                    roiW * (double)full.Metadata.DisplayHeight / Math.Max(1, full.Metadata.DisplayWidth)));
                int roiX = Math.Max(0, (full.Metadata.DisplayWidth - roiW) / 2);
                int roiY = Math.Max(0, (full.Metadata.DisplayHeight - roiH) / 2);

                var fitCpu = new RenderPreviewRequest(
                    ViewportWidth: vpW, ViewportHeight: vpH, Generation: 1);
                var zoomCpu = new RenderPreviewRequest(
                    RoiX: roiX, RoiY: roiY, RoiW: roiW, RoiH: roiH,
                    ViewportWidth: vpW, ViewportHeight: vpH, UseFullResolution: true, Generation: 1);

                // CPU baseline, warmed then measured alternating like the editor.
                await MeasureCpuAsync(engine, preview, edit, fitCpu with { Generation = 2 }, true);
                await MeasureCpuAsync(engine, full, edit, zoomCpu with { Generation = 3 }, true);
                var cpuZoom = new double[3];
                var cpuFit = new double[3];
                for (int i = 0; i < 3; i++)
                {
                    cpuZoom[i] = await MeasureCpuAsync(
                        engine, full, edit, zoomCpu with { Generation = (ulong)(10 + i) }, true);
                    cpuFit[i] = await MeasureCpuAsync(
                        engine, preview, edit, fitCpu with { Generation = (ulong)(20 + i) }, true);
                }
                double cpuZoomMedian = Median(cpuZoom);
                double cpuFitMedian = Median(cpuFit);
                _output.WriteLine(
                    "{0} CPU baseline (render, bitmap outside): fit->zoom {1:F1} ms median [{2}] | zoom->fit {3:F1} ms median [{4}]",
                    rawName, cpuZoomMedian, string.Join(", ", cpuZoom.Select(v => v.ToString("F1"))),
                    cpuFitMedian, string.Join(", ", cpuFit.Select(v => v.ToString("F1"))));

                string identity = raw + "|";
                var fitRequest = new ViewportHostRequest(
                    preview.Handle, identity + preview.Handle.ToInt64(),
                    preview.Metadata.DisplayWidth, preview.Metadata.DisplayHeight,
                    edit, 0f, fitW, fitH, fitZoom,
                    preview.Metadata.DisplayWidth / 2f, preview.Metadata.DisplayHeight / 2f,
                    1, ViewportHostRole.Fit, raw);
                var zoomRequest = new ViewportHostRequest(
                    full.Handle, identity + full.Handle.ToInt64(),
                    full.Metadata.DisplayWidth, full.Metadata.DisplayHeight,
                    edit, 0f, roiW, roiH, 1f,
                    full.Metadata.DisplayWidth / 2f, full.Metadata.DisplayHeight / 2f,
                    2, ViewportHostRole.Roi, raw);

                var timingApi = new TimingApi(new GreyCardViewportApi());
                var timingEngine = new TimingEngine(new GreyCardViewportEngine(engine));
                using (var host = new GreyCardViewportHost(
                    timingApi, timingEngine, preferTwoPass: false,
                    ViewportRenderingPreference.Gpu))
                {
                    // First fit: one CPU frame, warm in the background, then GPU.
                    ViewportHostResult firstFit = await host.RenderAsync(
                        fitRequest with { Generation = 3 }, CancellationToken.None);
                    Assert.True(firstFit.Warming);
                    Assert.Null(firstFit.Frame);
                    Assert.Equal("CPU: warming GPU viewport", firstFit.Status);
                    host.WarmInBackground(fitRequest with { Generation = 3 });
                    await host.WaitForWarmAsync();
                    HostTransition fitSettle = await MeasureHostAsync(
                        host, fitRequest with { Generation = 4 }, timingApi, timingEngine);
                    Assert.True(fitSettle.Frame);

                    // First zoom on a new image: the CPU frame must not wait
                    // for the ROI viewport's develop/create.
                    long firstZoomStart = Stopwatch.GetTimestamp();
                    ViewportHostResult firstZoom = await host.RenderAsync(
                        zoomRequest with { Generation = 5 }, CancellationToken.None);
                    Assert.True(firstZoom.Warming);
                    Assert.Null(firstZoom.Frame);
                    double firstZoomCpu = await MeasureCpuAsync(
                        engine, full, edit, zoomCpu with { Generation = 5 }, true);
                    double firstZoomTotalMs = Ms(Stopwatch.GetTimestamp() - firstZoomStart);
                    long warmStart = Stopwatch.GetTimestamp();
                    host.WarmInBackground(zoomRequest with { Generation = 5 });
                    await host.WaitForWarmAsync();
                    double firstZoomWarmMs = Ms(Stopwatch.GetTimestamp() - warmStart);
                    HostTransition zoomSettle = await MeasureHostAsync(
                        host, zoomRequest with { Generation = 6 }, timingApi, timingEngine);
                    Assert.True(zoomSettle.Frame);
                    _output.WriteLine(
                        "{0} first zoom: CPU fallback {1:F1} ms (CPU baseline median {2:F1}), " +
                        "request-to-CPU-frame {3:F1} ms, background warm {4:F1} ms, next settle GPU {5:F1} ms",
                        rawName, firstZoomCpu, cpuZoomMedian, firstZoomTotalMs,
                        firstZoomWarmMs, zoomSettle.TotalMs);
                    Assert.True(
                        firstZoomTotalMs <= cpuZoomMedian * 1.10 + 15,
                        $"first zoom {firstZoomTotalMs:F1} ms is past the CPU baseline {cpuZoomMedian:F1} ms");

                    // Both viewports are now warm. Five repeated fit <-> zoom
                    // cycles must not re-develop, re-upload or recreate.
                    const int cycles = 5;
                    var steadyZoom = new double[cycles];
                    var steadyFit = new double[cycles];
                    HostTransition firstSteadyZoom = default;
                    HostTransition firstSteadyFit = default;
                    for (int i = 0; i < cycles; i++)
                    {
                        HostTransition z = await MeasureHostAsync(
                            host, zoomRequest with { Generation = (ulong)(20 + i * 2) },
                            timingApi, timingEngine);
                        Assert.True(z.Frame);
                        Assert.False(z.Warming);
                        Assert.Equal(0, z.CreateCalls);
                        Assert.Equal(0, z.DestroyCalls);
                        Assert.Equal(0, z.SetSourceCalls);
                        Assert.Equal(0, z.ReadCalls);
                        steadyZoom[i] = z.TotalMs;
                        if (i == 0) firstSteadyZoom = z;

                        HostTransition f = await MeasureHostAsync(
                            host, fitRequest with { Generation = (ulong)(21 + i * 2) },
                            timingApi, timingEngine);
                        Assert.True(f.Frame);
                        Assert.False(f.Warming);
                        Assert.Equal(0, f.CreateCalls);
                        Assert.Equal(0, f.DestroyCalls);
                        Assert.Equal(0, f.SetSourceCalls);
                        Assert.Equal(0, f.ReadCalls);
                        steadyFit[i] = f.TotalMs;
                        if (i == 0) firstSteadyFit = f;
                    }

                    double zoomMedian = Median(steadyZoom);
                    double fitMedian = Median(steadyFit);
                    _output.WriteLine(
                        "{0} steady warm: fit->zoom median {1:F1} ms [{2}] | zoom->fit median {3:F1} ms [{4}]",
                        rawName, zoomMedian,
                        string.Join(", ", steadyZoom.Select(v => v.ToString("F1"))),
                        fitMedian,
                        string.Join(", ", steadyFit.Select(v => v.ToString("F1"))));
                    PrintHost(rawName, "warm fit->zoom", firstSteadyZoom);
                    PrintHost(rawName, "warm zoom->fit", firstSteadyFit);
                    _output.WriteLine(
                        "{0} creates/destroys: {1}/{2} after warm-up plus {3} cycles (per-image create count {1})",
                        rawName, host.CreatedViewports, host.DestroyedViewports, cycles);
                    _output.WriteLine(
                        "{0} resident budget: {1:F0} MiB budget, {2:F0} MiB resident at end, {3} eviction(s)",
                        rawName, host.MemoryBudgetBytes / (1024.0 * 1024.0),
                        host.ResidentBytes / (1024.0 * 1024.0), host.Evictions);

                    Assert.True(zoomMedian < 500.0, $"steady fit->zoom {zoomMedian:F1} ms is not under 500 ms");
                    Assert.True(fitMedian < 500.0, $"steady zoom->fit {fitMedian:F1} ms is not under 500 ms");
                    Assert.True(zoomMedian <= cpuZoomMedian,
                        $"steady fit->zoom {zoomMedian:F1} ms is slower than CPU {cpuZoomMedian:F1} ms");
                    Assert.True(fitMedian <= cpuFitMedian,
                        $"steady zoom->fit {fitMedian:F1} ms is slower than CPU {cpuFitMedian:F1} ms");
                    Assert.True(host.CreatedViewports <= 2,
                        $"expected at most 2 viewport creates per image, got {host.CreatedViewports}");
                    Assert.Equal(0, host.DestroyedViewports);
                    host.Dispose();
                    Assert.Equal(2, host.DestroyedViewports);
                }
            }
        }
    }
}
