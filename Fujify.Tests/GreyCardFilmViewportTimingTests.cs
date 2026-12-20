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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 5 study: a simulated film drag on the GPU viewport at a
    /// 1600x1000 target, on the 61 MP Sony sample at full-resolution decode.
    /// Each case drives twelve successive edit changes (one film field a
    /// frame, like a slider drag) through the warm host and times the request
    /// to the returned frame; the contrast drag is the non-film baseline.
    /// The display edge is 3200 so the 100 % view is a genuine ROI of the
    /// source, and the pan/zoom cases move the view instead of the edit. No
    /// timing assertion: the printed table is the report.
    /// </summary>
    [Trait("Category", "Study")]
    public class GreyCardFilmViewportTimingTests : IClassFixture<GcAfterClassFixture>
    {
        private const int TargetWidth = 1600;
        private const int TargetHeight = 1000;
        private const int DisplayEdge = 3200;
        private const int Frames = 12;

        private readonly ITestOutputHelper _output;

        public GreyCardFilmViewportTimingTests(ITestOutputHelper output) => _output = output;

        /// <summary>One drag: the edit after <c>step</c> steps, and for a
        /// gesture case the view the step asks for.</summary>
        private sealed record TimingCase(
            string Name,
            Func<int, RawEditParameters> EditAt,
            Func<int, (float CenterX, float CenterY, float Zoom)>? ViewAt = null);

        private static RawEditParameters BaseEdit() => new()
        {
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot
        };

        private static RawEditParameters Film(Action<FilmEffectsSettings> configure)
        {
            RawEditParameters edit = BaseEdit();
            configure(edit.Film);
            return edit;
        }

        private static double Median(double[] values)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        private static double Percentile(double[] values, double fraction)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            int rank = (int)Math.Ceiling(fraction * sorted.Length);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
        }

        private static string F(double value) =>
            value.ToString("F1", CultureInfo.InvariantCulture);

        private static double Mib(long bytes) => bytes / (1024.0 * 1024.0);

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
        public async Task TheFilmDragOnTheGpuViewportAt1600x1000()
        {
            if (!TestRequirements.Native(
                    _output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError))
            {
                return;
            }
            GreyCardNative.GreyCardViewportAdapter? queried =
                GreyCardNative.QueryViewportAdapter();
            if (queried == null ||
                !TestRequirements.Gpu(
                    _output, "usable viewport adapter",
                    queried.Present && queried.ShaderCompiled &&
                    queried.Float16Renderable && queried.Float16Filterable))
            {
                return;
            }
            GreyCardNative.GreyCardViewportAdapter adapter = queried;

            string? root = Environment.GetEnvironmentVariable("FUJIFY_TEST_RAW_ROOT")
                ?? FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root!, "DSC00381.ARW");
            if (!TestRequirements.Fixture(_output, raw, "DSC00381.ARW")) return;

            string? previousPath =
                Environment.GetEnvironmentVariable(ViewportFilmPath.EnvironmentVariable);
            Environment.SetEnvironmentVariable(
                ViewportFilmPath.EnvironmentVariable, "gpu");
            try
            {
                await MeasureAsync(raw, adapter);
            }
            finally
            {
                Environment.SetEnvironmentVariable(
                    ViewportFilmPath.EnvironmentVariable, previousPath);
            }
        }

        private async Task MeasureAsync(
            string raw, GreyCardNative.GreyCardViewportAdapter adapter)
        {
            await using var engine = new GreyCardRenderEngine();
            using var image = (GreyCardOpenImage)await engine.OpenAsync(
                raw, new RenderOpenOptions(DecodeFullResolution: true, DisplayEdge: DisplayEdge));
            int sourceWidth = image.Metadata.DisplayWidth;
            int sourceHeight = image.Metadata.DisplayHeight;
            _output.WriteLine(
                "adapter '{0}' ({1}/{2}); source {3}x{4}; target {5}x{6} at 100 %; " +
                "display edge {7}; film path {8}",
                adapter.Name, adapter.Backend, adapter.Type,
                sourceWidth, sourceHeight, TargetWidth, TargetHeight,
                DisplayEdge, ViewportFilmPath.Current);

            var sourceCache = new ViewportSourceCache();
            using var host = new GreyCardViewportHost(
                new GreyCardViewportApi(), new GreyCardViewportEngine(engine),
                preferTwoPass: false, ViewportRenderingPreference.Gpu,
                sourceCache: sourceCache);

            string identity = raw + "|" + image.Handle.ToInt64();
            ulong generation = 1;
            ViewportHostRequest Request(
                RawEditParameters edit, float centerX, float centerY, float zoom) =>
                new(image.Handle, identity, sourceWidth, sourceHeight, edit, 0f,
                    TargetWidth, TargetHeight, zoom, centerX, centerY, generation++,
                    ViewportHostRole.Roi, raw, Interactive: true);

            float centerX = sourceWidth / 2f;
            float centerY = sourceHeight / 2f;
            ViewportHostRequest warmRequest = Request(BaseEdit(), centerX, centerY, 1f);
            ViewportHostResult warm = await host.RenderAsync(warmRequest, CancellationToken.None);
            for (int round = 0; warm.Warming && round < 4; round++)
            {
                host.WarmInBackground(warmRequest);
                await host.WaitForWarmAsync();
                warm = await host.RenderAsync(
                    Request(BaseEdit(), centerX, centerY, 1f), CancellationToken.None);
            }
            if (warm.Frame is not { } warmFrame)
            {
                TestRequirements.Gpu(
                    _output, "warm film viewport frame", false, warm.FallbackReason);
                return;
            }
            host.ReleaseFrame(warmFrame, interactive: true, ViewportHostRole.Roi);

            var cases = new TimingCase[]
            {
                new("neutral", step =>
                {
                    RawEditParameters edit = BaseEdit();
                    edit.Film.HalationThreshold = 45f + step;
                    return edit;
                }),
                new("halation 50", step =>
                {
                    RawEditParameters edit = Film(f => f.HalationAmount = 50f);
                    edit.Film.HalationRadius = 40f + step;
                    return edit;
                }),
                new("diffusion 50", step =>
                {
                    RawEditParameters edit = Film(f => f.DiffusionAmount = 50f);
                    edit.Film.DiffusionRadius = 40f + step;
                    return edit;
                }),
                new("both 50", step =>
                {
                    RawEditParameters edit = Film(f =>
                    {
                        f.HalationAmount = 50f;
                        f.DiffusionAmount = 50f;
                    });
                    edit.Film.HalationRadius = 40f + step;
                    return edit;
                }),
                new("both 100", step =>
                {
                    RawEditParameters edit = Film(f =>
                    {
                        f.HalationAmount = 100f;
                        f.DiffusionAmount = 100f;
                    });
                    edit.Film.DiffusionRadius = 40f + step;
                    return edit;
                }),
                new("WB crossover", step =>
                {
                    RawEditParameters edit = Film(f =>
                    {
                        f.WbAmount = 50f;
                        f.WbShadow = 60f;
                        f.WbHighlight = 60f;
                    });
                    edit.Film.WbShadow = 50f + step;
                    return edit;
                }),
                new("contrast drag", step =>
                {
                    RawEditParameters edit = BaseEdit();
                    edit.Contrast = 10f + step;
                    return edit;
                }),
                new("pan, film 50/50", _ => Film(f =>
                {
                    f.HalationAmount = 50f;
                    f.DiffusionAmount = 50f;
                }), step => (
                    centerX + step * 24f, centerY + step * 12f, 1f)),
                new("zoom-out, film 50/50", _ => Film(f =>
                {
                    f.HalationAmount = 50f;
                    f.DiffusionAmount = 50f;
                }), step => (centerX, centerY, 1f - step * 0.04f))
            };

            _output.WriteLine(
                "{0,-22} {1,10} {2,8} {3,10} {4,8} {5,12} {6,12}",
                "case", "median ms", "fps", "p95 age ms", "p95 fps",
                "readback B", "slot GPU MiB");

            foreach (TimingCase c in cases)
            {
                (float CenterX, float CenterY, float Zoom) view =
                    c.ViewAt?.Invoke(0) ?? (centerX, centerY, 1f);
                ViewportHostResult warmCase = await host.RenderAsync(
                    Request(c.EditAt(0), view.CenterX, view.CenterY, view.Zoom),
                    CancellationToken.None);
                if (warmCase.Frame is not { } caseFrame)
                {
                    _output.WriteLine(
                        "{0,-22} no frame: {1}", c.Name,
                        warmCase.FallbackReason ?? "skipped");
                    continue;
                }
                host.ReleaseFrame(caseFrame, interactive: true, ViewportHostRole.Roi);

                var times = new double[Frames];
                int drawn = 0;
                long readback = 0;
                for (int step = 1; step <= Frames; step++)
                {
                    (float CenterX, float CenterY, float Zoom) stepView =
                        c.ViewAt?.Invoke(step) ?? (centerX, centerY, 1f);
                    ViewportHostRequest request = Request(
                        c.EditAt(step), stepView.CenterX, stepView.CenterY, stepView.Zoom);
                    var stopwatch = Stopwatch.StartNew();
                    ViewportHostResult result =
                        await host.RenderAsync(request, CancellationToken.None);
                    stopwatch.Stop();
                    if (result.Frame is not { } frame)
                    {
                        _output.WriteLine(
                            "{0}: frame {1} skipped ({2})", c.Name, step,
                            result.FallbackReason ?? "no frame");
                        break;
                    }
                    times[drawn++] = stopwatch.Elapsed.TotalMilliseconds;
                    readback = result.ReadbackBytes;
                    host.ReleaseFrame(frame, interactive: true, ViewportHostRole.Roi);
                }
                if (drawn == 0)
                {
                    continue;
                }

                double[] measured = times.Take(drawn).ToArray();
                double median = Median(measured);
                double p95 = Percentile(measured, 0.95);
                double slotGpu = 0;
                foreach (ViewportSlotMemory slot in host.SlotMemoryForTests())
                {
                    if (slot.Role == ViewportHostRole.Roi)
                    {
                        slotGpu = Mib(slot.GpuBytes);
                    }
                }
                _output.WriteLine(
                    "{0,-22} {1,10} {2,8} {3,10} {4,8} {5,12} {6,12}",
                    c.Name, F(median), F(1000.0 / median), F(p95), F(1000.0 / p95),
                    readback, F(slotGpu));
            }

            _output.WriteLine(
                "viewport memory: resident {0} MiB, budget {1} MiB from '{2}', " +
                "source cache {3} MiB",
                F(Mib(host.ResidentBytes)), F(Mib(host.MemoryBudgetBytes)),
                host.MemoryBudgetSource, F(Mib(sourceCache.Bytes)));
            foreach (ViewportSlotMemory slot in host.SlotMemoryForTests())
            {
                _output.WriteLine(
                    "slot {0}: {1} {2}x{3} | source {4} MiB + GPU {5} MiB = {6} MiB",
                    slot.Role, slot.Mode, slot.DevelopedWidth, slot.DevelopedHeight,
                    F(Mib(slot.SourceBytes)), F(Mib(slot.GpuBytes)),
                    F(Mib(slot.ResidentBytes)));
            }
            _output.WriteLine("adapter memory: {0}", host.MemorySnapshot.Describe());
        }
    }
}
