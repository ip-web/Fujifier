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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S6 study: the film stage's cost against the CPU finish baseline at a
    /// 1600x1000 viewport target, on the 61 MP Sony sample (Nikon-Z6.NEF
    /// when it is absent), at the full preview edge and at the interactive
    /// draft's 0.6 scale. One warmup plus three timed renders per case; the
    /// median is printed. No timing assertion: this is a measurement, not a
    /// gate.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardFilmTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardFilmTimingTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public async Task FilmStageCostAtA1600x1000Target()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "DSC00381.ARW");
            if (!File.Exists(raw))
            {
                raw = Path.Combine(root, "test_files", "Nikon-Z6.NEF");
            }
            if (!TestRequirements.Fixture(_output, raw, Path.GetFileName(raw))) return;

            await MeasureScaleAsync(raw, "full preview edge", maxEdge: 1600);
            await MeasureScaleAsync(raw, "interactive draft scale 0.6", maxEdge: 960);
        }

        private async Task MeasureScaleAsync(string raw, string scaleLabel, int maxEdge)
        {
            await using var engine = new GreyCardRenderEngine();
            using IOpenImage image = await engine.OpenAsync(
                raw, new RenderOpenOptions(MaxEdge: maxEdge));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);

            _output.WriteLine(
                "== {0}: MaxEdge {1}; source {2} {3}x{4}; target 1600x1000; CPU finish only " +
                "(no viewport adapter is queried); {5} logical processor(s), {6}, {7}",
                scaleLabel, maxEdge, Path.GetFileName(raw), image.Width, image.Height,
                Environment.ProcessorCount, RuntimeInformation.ProcessArchitecture,
                RuntimeInformation.FrameworkDescription);

            var request = new RenderPreviewRequest(
                TargetWidth: 1600,
                TargetHeight: 1000,
                RoiW: image.Width,
                RoiH: image.Height);
            var cases = new (string Label, RawEditParameters Edit)[]
            {
                ("neutral", BaseEdit()),
                ("halation 50", Film(f => f.HalationAmount = 50f)),
                ("diffusion 50", Film(f => f.DiffusionAmount = 50f)),
                ("halation+diffusion 50", Film(f =>
                {
                    f.HalationAmount = 50f;
                    f.DiffusionAmount = 50f;
                })),
                ("halation+diffusion 100", Film(f =>
                {
                    f.HalationAmount = 100f;
                    f.DiffusionAmount = 100f;
                })),
                ("wb crossover 50", Film(f =>
                {
                    f.WbAmount = 50f;
                    f.WbShadow = 60f;
                    f.WbHighlight = 60f;
                }))
            };

            double neutralMs = 0;
            foreach (var (label, edit) in cases)
            {
                // Warm up the case's allocations and any prepared cache.
                await RenderAsync(engine, image, edit, lift, request with { Generation = 0 });

                var times = new double[3];
                for (int i = 0; i < times.Length; i++)
                {
                    var stopwatch = Stopwatch.StartNew();
                    await RenderAsync(engine, image, edit, lift, request with { Generation = (ulong)(i + 1) });
                    stopwatch.Stop();
                    times[i] = stopwatch.Elapsed.TotalMilliseconds;
                }

                double median = Median(times);
                if (label == "neutral")
                {
                    neutralMs = median;
                }
                _output.WriteLine(
                    "{0}: median {1:F1} ms (runs {2})",
                    label, median,
                    string.Join(", ", times.Select(t => t.ToString("F1"))));
            }

            _output.WriteLine(
                "CPU finish baseline (neutral) at {0}: {1:F1} ms; " +
                "the film cases above are the same finish with the linear-light stage acting",
                scaleLabel, neutralMs);
        }

        private static RawEditParameters BaseEdit() => new()
        {
            FilmProfile = FilmProfileId.Provia,
            WhiteBalance = WhiteBalancePreset.AsShot
        };

        private static RawEditParameters Film(Action<FilmEffectsSettings> configure)
        {
            var edit = BaseEdit();
            configure(edit.Film);
            return edit;
        }

        private static async Task RenderAsync(
            GreyCardRenderEngine engine,
            IOpenImage image,
            RawEditParameters edit,
            float lift,
            RenderPreviewRequest request)
        {
            await engine.RenderPreviewAsync(
                image, edit, lift, 5500f, 0f, request);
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
    }
}
