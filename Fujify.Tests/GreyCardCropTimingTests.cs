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
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S27 measurements: the first-ROI latency and peak working-set
    /// delta with and without the mosaic-crop develop, on the held-out
    /// frames (10, 24 and 26 MP). Gated by FUJIFY_S27_TIMING=1.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardCropTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardCropTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Nikon-Z6.NEF")]
        [InlineData("Fujifilm-X-T4.RAF")]
        public async Task FirstRoiLatencyAndPeak(string name)
        {
            if (Environment.GetEnvironmentVariable("FUJIFY_S27_TIMING") != "1") return;
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            foreach (bool crop in new[] { true, false })
            {
                await using var engine = new GreyCardRenderEngine();
                using var opened = await engine.OpenAsync(
                    raw, new RenderOpenOptions(DecodeFullResolution: true));
                var image = opened as GreyCardOpenImage;
                Assert.NotNull(image);
                GreyCardNative.gc_set_crop_develop(engine.HandleForTests, crop ? 1u : 0u);
                engine.SetEdit(new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot
                });

                int w = image!.Metadata.DisplayWidth;
                int h = image.Metadata.DisplayHeight;
                int roiW = 512, roiH = 384;
                var request = new RenderPreviewRequest(
                    RoiX: (w - roiW) / 2, RoiY: (h - roiH) / 2,
                    RoiW: roiW, RoiH: roiH,
                    TargetWidth: roiW, TargetHeight: roiH);

                var (ms, peak, memory) = await Measure(engine, image, request);
                _output.WriteLine(
                    "{0} {1:F1} MP {2}: {3,8:F0} ms, peak WS delta {4,7:F0} MB, image holds {5:N0} MB",
                    name, w * h / 1_000_000.0, crop ? "crop" : "full",
                    ms, peak / (1024.0 * 1024.0), memory / (1024.0 * 1024.0));

                // The second ROI: the prepared mosaic (crop) or the
                // developed picture (full) is cached now.
                GreyCardNative.gc_set_crop_develop(engine.HandleForTests, crop ? 1u : 0u);
                var (ms2, peak2, _) = await Measure(engine, image, request);
                _output.WriteLine(
                    "{0} {1}: second ROI {2,6:F0} ms, peak WS delta {3,6:F0} MB",
                    name, crop ? "crop" : "full", ms2, peak2 / (1024.0 * 1024.0));
            }
        }

        private static async Task<(double Ms, long Peak, ulong Memory)> Measure(
            GreyCardRenderEngine engine, GreyCardOpenImage image, RenderPreviewRequest request)
        {
            long baseline = Process.GetCurrentProcess().WorkingSet64;
            long peak = baseline;
            using var stop = new ManualResetEventSlim();
            var sampler = new Thread(() =>
            {
                while (!stop.IsSet)
                {
                    long now = Process.GetCurrentProcess().WorkingSet64;
                    if (now > peak) peak = now;
                    Thread.Sleep(5);
                }
            })
            { IsBackground = true };
            sampler.Start();
            var watch = Stopwatch.StartNew();
            await engine.RenderPreviewAsync(
                image, new RawEditParameters { FilmProfile = FilmProfileId.Neutral },
                0f, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            watch.Stop();
            stop.Set();
            sampler.Join();
            return (watch.Elapsed.TotalMilliseconds, peak - baseline,
                GreyCardNative.gc_image_memory(image.Handle));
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
    }
}
