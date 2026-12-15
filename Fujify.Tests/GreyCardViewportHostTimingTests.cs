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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// V3 study: the host's single pass against the CPU preview at 26 MP
    /// (X-T4's 6240x4160), measured from a request to the frame the
    /// caller would show. Reports the first frame (develop + upload) and
    /// the steady-state frame at a 1600-wide view and at the full frame,
    /// with the readback size each costs. The official LUT and the RAW
    /// corpus are local-only; without them the run skips with a message.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardViewportHostTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardViewportHostTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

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

        [Fact]
        public async Task TheHostSinglePassAndTheCpuPathAt26Megapixels()
        {
            if (!GreyCardNative.IsAvailable) return;
            var adapter = GreyCardNative.QueryViewportAdapter();
            if (adapter == null || !adapter.Present || !adapter.ShaderCompiled)
            {
                _output.WriteLine("SKIPPED: no usable viewport adapter");
                return;
            }

            string? root = Environment.GetEnvironmentVariable("FUJIFY_ASSET_ROOT");
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(Path.Combine(root, "test_files")))
            {
                root = FindRepoRoot();
            }
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Fujifilm-X-T4.RAF");
            if (!File.Exists(raw)) return;

            string? lutPath = Environment.GetEnvironmentVariable("FUJIFY_LUT_PATH");
            if (string.IsNullOrWhiteSpace(lutPath) || !File.Exists(lutPath))
            {
                lutPath = new OfficialLutService().ResolveLutFilePath(FilmProfileId.Provia);
            }
            if (lutPath == null || !File.Exists(lutPath))
            {
                _output.WriteLine("SKIPPED: the official LUT is local-only and absent");
                return;
            }

            await using var engine = new GreyCardRenderEngine();
            using var opened = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true));
            var image = Assert.IsType<GreyCardOpenImage>(opened);
            int width = image.Width;
            int height = image.Height;
            Assert.True(width >= 6000 && height >= 4000, $"expected 26 MP, got {width}x{height}");

            byte[] error = new byte[2048];
            byte[] lutBytes = File.ReadAllBytes(lutPath);
            Assert.Equal(
                GreyCardNative.Ok,
                GreyCardNative.gc_lut_set(
                    engine.NativeHandle, (uint)FilmProfileId.Provia, lutBytes,
                    (UIntPtr)lutBytes.Length, error, (UIntPtr)error.Length));

            var edit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Provia,
                LutStrength = 100f,
                ColorChrome = EffectStrength.Strong
            };

            _output.WriteLine(
                "adapter: {0} ({1}/{2}), 2D {3}; source {4}x{5} ({6:F1} MiB f32); LUT {7}",
                adapter.Name, adapter.Backend, adapter.Type, adapter.MaxTexture2d,
                width, height, width * (double)height * 3 * 4 / (1 << 20),
                Path.GetFileName(lutPath));

            var hostEngine = new GreyCardViewportEngine(engine);
            using var host = new GreyCardViewportHost(
                new GreyCardViewportApi(), hostEngine, preferTwoPass: false);
            var request = new ViewportHostRequest(
                image.Handle, "study", width, height, edit, 0f,
                1600, 1067, 1600f / width, width / 2f, height / 2f, 1);

            var first = Stopwatch.StartNew();
            ViewportHostResult firstFrame = await host.RenderAsync(request, CancellationToken.None);
            if (firstFrame.Warming)
            {
                host.WarmInBackground(request);
                await host.WaitForWarmAsync();
                firstFrame = await host.RenderAsync(
                    request with { Generation = 2 }, CancellationToken.None);
            }
            first.Stop();
            if (firstFrame.Frame == null)
            {
                _output.WriteLine("SKIPPED: the host refused the 26 MP source: " + firstFrame.FallbackReason);
                return;
            }
            _output.WriteLine(
                "host single-pass: first frame {0:F1} ms (develop + upload + draw + read back, {1} B)",
                first.Elapsed.TotalMilliseconds, firstFrame.ReadbackBytes);

            const int frames = 7;
            var viewTimes = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                var view = request with { CenterX = width / 2f + i + 1, Generation = (ulong)(i + 2) };
                var t = Stopwatch.StartNew();
                ViewportHostResult result = await host.RenderAsync(view, CancellationToken.None);
                t.Stop();
                Assert.NotNull(result.Frame);
                viewTimes[i] = t.Elapsed.TotalMilliseconds;
            }
            _output.WriteLine(
                "host single-pass, 1600-wide view: median {0:F1} ms, readback {1:F1} MiB",
                Median(viewTimes), width == 0 ? 0 : 1600 * 1067 * 4 / (double)(1 << 20));

            var fullView = request with
            {
                TargetWidth = width,
                TargetHeight = height,
                Zoom = 1f,
                CenterX = width / 2f,
                CenterY = height / 2f,
                Generation = 100
            };
            var fullFirst = await host.RenderAsync(fullView, CancellationToken.None);
            Assert.NotNull(fullFirst.Frame);
            var fullTimes = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                var view = fullView with { Generation = (ulong)(101 + i) };
                var t = Stopwatch.StartNew();
                ViewportHostResult result = await host.RenderAsync(view, CancellationToken.None);
                t.Stop();
                Assert.NotNull(result.Frame);
                fullTimes[i] = t.Elapsed.TotalMilliseconds;
            }
            _output.WriteLine(
                "host single-pass, full frame: median {0:F1} ms, readback {1:F1} MiB",
                Median(fullTimes), width * (double)height * 4 / (1 << 20));

            var cpuView = new RenderPreviewRequest(
                ViewportWidth: 1600, ViewportHeight: 1000, Generation: 1);
            var cpuFirst = Stopwatch.StartNew();
            var firstCpuFrame = await engine.RenderPreviewAsync(
                image, edit, 0f, 5500f, 0f, cpuView);
            cpuFirst.Stop();
            _output.WriteLine(
                "CPU preview, 1600-wide view: first {0:F1} ms ({1}x{2})",
                cpuFirst.Elapsed.TotalMilliseconds, firstCpuFrame.Width, firstCpuFrame.Height);

            var cpuTimes = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                var t = Stopwatch.StartNew();
                var frame = await engine.RenderPreviewAsync(
                    image, edit, 0f, 5500f, 0f,
                    cpuView with { Generation = (ulong)(i + 2) });
                t.Stop();
                Assert.NotNull(frame);
                cpuTimes[i] = t.Elapsed.TotalMilliseconds;
            }
            _output.WriteLine(
                "CPU preview, 1600-wide view: median {0:F1} ms",
                Median(cpuTimes));

            var cpuFull = new RenderPreviewRequest(
                TargetWidth: width, TargetHeight: height, Generation: 50);
            var cpuFullFirst = Stopwatch.StartNew();
            var firstFullFrame = await engine.RenderPreviewAsync(
                image, edit, 0f, 5500f, 0f, cpuFull);
            cpuFullFirst.Stop();
            _output.WriteLine(
                "CPU preview, full frame: first {0:F1} ms ({1}x{2}, {3:F1} MiB)",
                cpuFullFirst.Elapsed.TotalMilliseconds,
                firstFullFrame.Width, firstFullFrame.Height,
                firstFullFrame.BgraBytes.Length / (double)(1 << 20));

            var cpuFullTimes = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                var t = Stopwatch.StartNew();
                var frame = await engine.RenderPreviewAsync(
                    image, edit, 0f, 5500f, 0f,
                    cpuFull with { Generation = (ulong)(51 + i) });
                t.Stop();
                Assert.NotNull(frame);
                cpuFullTimes[i] = t.Elapsed.TotalMilliseconds;
            }
            _output.WriteLine(
                "CPU preview, full frame: median {0:F1} ms",
                Median(cpuFullTimes));

            GreyCardNative.GreyCardViewportPlan? planned =
                GreyCardNative.PlanViewport((uint)width, (uint)height, 1600);
            Assert.NotNull(planned);
            Assert.Equal(planned!.Mode, firstFrame.Mode);
            Assert.Equal((long)1600 * 1067 * 4, firstFrame.ReadbackBytes);
            Assert.Equal((long)width * height * 4, fullFirst.ReadbackBytes);
        }
    }
}
