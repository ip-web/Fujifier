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
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S45: Dynamic Range on both rails. Fujify's discrete DR100/200/400
    /// keeps its base lift and a rational highlight shoulder above middle
    /// grey; GreyCard's continuous 100-400 shoulder is off at unset or
    /// explicit 100, compresses only above middle grey, holds the hue,
    /// and inherits Fujify's step while its own field is unset. These are
    /// diagnostics, not a parity test across engines.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardDynamicRangeStudyTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDynamicRangeStudyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task FujifyDynamicRangeCompressesHighlightsOnly(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            // Hold the base lift at the DR100 value so the measured change
            // is the render's highlight shoulder alone, not the coupled
            // metadata lift.
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(image.Width, image.Height, 1024);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);

            Stats Render(int dr)
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    DynamicRange = dr
                };
                var frame = engine.RenderPreviewAsync(
                    image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                    .GetAwaiter().GetResult();
                var stats = Measure(frame);
                _output.WriteLine(
                    "S32 DR sample {0} DR{1}: mean {2:F4}, shadow {3:F4}, midtone {4:F4}, highlight {5:F4}, top1% {6:F4}",
                    name, dr, stats.Mean, stats.Shadow, stats.Midtone, stats.Highlight, stats.Top);
                return stats;
            }

            var dr100 = Render(100);
            var dr200 = Render(200);
            var dr400 = Render(400);

            Assert.True(Math.Abs(dr200.Shadow - dr100.Shadow) < 0.002,
                $"{name}: DR200 should not move the shadows ({dr100.Shadow:F4} -> {dr200.Shadow:F4})");
            Assert.True(Math.Abs(dr400.Shadow - dr100.Shadow) < 0.002,
                $"{name}: DR400 should not move the shadows ({dr100.Shadow:F4} -> {dr400.Shadow:F4})");
            Assert.True(Math.Abs(dr400.Midtone - dr100.Midtone) < 0.01,
                $"{name}: DR400 should leave the mid-tones nearly still ({dr100.Midtone:F4} -> {dr400.Midtone:F4})");
            Assert.True(dr200.Highlight < dr100.Highlight - 0.001,
                $"{name}: DR200 should lower the highlights ({dr100.Highlight:F4} -> {dr200.Highlight:F4})");
            Assert.True(dr400.Highlight < dr200.Highlight - 0.001,
                $"{name}: DR400 should lower the highlights further ({dr200.Highlight:F4} -> {dr400.Highlight:F4})");
            Assert.True(dr400.Top < dr100.Top - 0.001,
                $"{name}: DR400 should pull the top 1% down ({dr100.Top:F4} -> {dr400.Top:F4})");
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task GreyCardPreviewHonorsTheContinuousDynamicRangeAndInheritsTheFujifyStep(string name)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!File.Exists(raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 800));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(image.Width, image.Height, 512);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);

            PreviewFrame Render(int fujifyDr, float? greyCardDr, string label)
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    DynamicRange = fujifyDr,
                    GreyCardDynamicRange = greyCardDr
                };
                var frame = engine.RenderPreviewAsync(
                    image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                    .GetAwaiter().GetResult();
                var stats = Measure(frame);
                _output.WriteLine(
                    "S45 DR sample {0} {1}: mean {2:F4}, shadow {3:F4}, midtone {4:F4}, highlight {5:F4}, top1% {6:F4}",
                    name, label, stats.Mean, stats.Shadow, stats.Midtone, stats.Highlight, stats.Top);
                return frame;
            }

            // Unset and an explicit 100 are off: both pictures are the
            // default one, and the explicit 100 overrides a DR400 Fujify
            // step (S45_TONE.md, "the editor shows").
            var off = Render(100, null, "unset (default DR100)");
            var explicit100 = Render(100, 100f, "explicit 100");
            var explicit100OverDr400 = Render(400, 100f, "explicit 100 over DR400");
            Assert.Equal(off.BgraBytes, explicit100.BgraBytes);
            Assert.Equal(off.BgraBytes, explicit100OverDr400.BgraBytes);

            // Null inherits the Fujify step while the GreyCard field stays
            // unset; the explicit slider value is the same picture.
            var dr200Inherited = Render(200, null, "DR200 inherited");
            var dr200 = Render(100, 200f, "DR200 explicit");
            var dr400Inherited = Render(400, null, "DR400 inherited");
            var dr400 = Render(100, 400f, "DR400 explicit");
            Assert.Equal(dr200Inherited.BgraBytes, dr200.BgraBytes);
            Assert.Equal(dr400Inherited.BgraBytes, dr400.BgraBytes);

            // The shoulder compresses the bright side only. The contract
            // is exact at or below middle grey (S45_TONE.md); the 8-bit
            // preview adds quantization, so the shadow quartile holds
            // within half a code.
            var offStats = Measure(off);
            var dr200Stats = Measure(dr200);
            var dr400Stats = Measure(dr400);
            Assert.False(off.BgraBytes.AsSpan().SequenceEqual(dr200.BgraBytes),
                $"{name}: DR200 should change the picture");
            Assert.False(dr200.BgraBytes.AsSpan().SequenceEqual(dr400.BgraBytes),
                $"{name}: DR400 should differ from DR200");
            Assert.True(Math.Abs(dr200Stats.Shadow - offStats.Shadow) < 0.002,
                $"{name}: DR200 should not move the shadows ({offStats.Shadow:F4} -> {dr200Stats.Shadow:F4})");
            Assert.True(Math.Abs(dr400Stats.Shadow - offStats.Shadow) < 0.002,
                $"{name}: DR400 should not move the shadows ({offStats.Shadow:F4} -> {dr400Stats.Shadow:F4})");
            Assert.True(Math.Abs(dr400Stats.Midtone - offStats.Midtone) < 0.01,
                $"{name}: DR400 should leave the mid-tones nearly still ({offStats.Midtone:F4} -> {dr400Stats.Midtone:F4})");
            Assert.True(dr200Stats.Highlight < offStats.Highlight - 0.001,
                $"{name}: DR200 should lower the highlights ({offStats.Highlight:F4} -> {dr200Stats.Highlight:F4})");
            Assert.True(dr400Stats.Highlight < dr200Stats.Highlight - 0.001,
                $"{name}: DR400 should lower the highlights further ({dr200Stats.Highlight:F4} -> {dr400Stats.Highlight:F4})");
            Assert.True(dr400Stats.Top < offStats.Top - 0.001,
                $"{name}: DR400 should pull the top 1% down ({offStats.Top:F4} -> {dr400Stats.Top:F4})");

            // C' = C * L'/L scales R, G and B alike; the doc's shoulder
            // holds the hue to 1e-6 in f32. The 8-bit preview adds
            // quantization (worst near white) and the later tone stages,
            // so hold the changed-pixel mean under two percent and the
            // not-clipped worst under five.
            var hue200 = ReportHueDrift(name, "DR200", off.BgraBytes, dr200.BgraBytes);
            var hue400 = ReportHueDrift(name, "DR400", off.BgraBytes, dr400.BgraBytes);
            Assert.True(hue200.Mean < 0.02,
                $"{name}: DR200 should hold the hue on average ({hue200.Mean:F4})");
            Assert.True(hue400.Mean < 0.02,
                $"{name}: DR400 should hold the hue on average ({hue400.Mean:F4})");
            Assert.True(hue200.InteriorWorst < 0.05,
                $"{name}: DR200 should hold the hue away from white ({hue200.InteriorWorst:F4})");
            Assert.True(hue400.InteriorWorst < 0.05,
                $"{name}: DR400 should hold the hue away from white ({hue400.InteriorWorst:F4})");
        }

        private (double Mean, double InteriorWorst) ReportHueDrift(string name, string label, byte[] before, byte[] after)
        {
            var drifts = new System.Collections.Generic.List<double>();
            double worst = 0;
            int worstAt = -1;
            double interiorWorst = 0;
            for (int i = 0; i < before.Length; i += 4)
            {
                int b0 = before[i], g0 = before[i + 1], r0 = before[i + 2];
                int b1 = after[i], g1 = after[i + 1], r1 = after[i + 2];
                if (b0 == b1 && g0 == g1 && r0 == r1) continue;
                double lb0 = Linear(b0), lg0 = Linear(g0), lr0 = Linear(r0);
                double lb1 = Linear(b1), lg1 = Linear(g1), lr1 = Linear(r1);
                double s0 = lr0 + lg0 + lb0;
                double s1 = lr1 + lg1 + lb1;
                if (s0 <= 0 || s1 <= 0) continue;
                double drift = Math.Max(
                    Math.Abs(lr0 / s0 - lr1 / s1),
                    Math.Max(Math.Abs(lg0 / s0 - lg1 / s1),
                             Math.Abs(lb0 / s0 - lb1 / s1)));
                drifts.Add(drift);
                if (drift > worst)
                {
                    worst = drift;
                    worstAt = i;
                }
                if (b0 < 250 && g0 < 250 && r0 < 250 &&
                    b1 < 250 && g1 < 250 && r1 < 250 && drift > interiorWorst)
                {
                    interiorWorst = drift;
                }
            }
            drifts.Sort();
            double mean = 0;
            foreach (double drift in drifts) mean += drift;
            mean /= Math.Max(1, drifts.Count);
            double Percentile(double q) => drifts.Count == 0
                ? 0
                : drifts[Math.Min(drifts.Count - 1, (int)(q * drifts.Count))];
            _output.WriteLine(
                "S45 DR sample {0} {1}: {2} changed pixels, hue drift mean {3:F4}, p95 {4:F4}, p99 {5:F4}, max {6:F4}, not-clipped max {7:F4}",
                name, label, drifts.Count, mean, Percentile(0.95), Percentile(0.99), worst, interiorWorst);
            if (worstAt >= 0)
            {
                _output.WriteLine(
                    "S45 DR sample {0} {1}: worst pixel off B{2} G{3} R{4} -> B{5} G{6} R{7}",
                    name, label,
                    before[worstAt], before[worstAt + 1], before[worstAt + 2],
                    after[worstAt], after[worstAt + 1], after[worstAt + 2]);
            }
            return (mean, interiorWorst);
        }

        private static double Linear(int code)
        {
            double c = code / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        private sealed record Stats(double Mean, double Shadow, double Midtone, double Highlight, double Top);

        private static Stats Measure(PreviewFrame frame)
        {
            int w = frame.Width, h = frame.Height;
            var luma = new float[w * h];
            byte[] bgra = frame.BgraBytes;
            for (int p = 0; p < w * h; p++)
            {
                int i = p * 4;
                luma[p] = (0.2126f * bgra[i + 2] + 0.7152f * bgra[i + 1] + 0.0722f * bgra[i]) / 255f;
            }
            int x0 = w / 10, x1 = w - w / 10;
            int y0 = h / 10, y1 = h - h / 10;
            var inside = new float[(x1 - x0) * (y1 - y0)];
            int k = 0;
            double sum = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    float v = luma[y * w + x];
                    inside[k++] = v;
                    sum += v;
                }
            }
            Array.Sort(inside);
            int n = inside.Length;
            double Quartile(int from, int to)
            {
                int a = Math.Clamp(from, 0, n - 1);
                int b = Math.Clamp(to, a + 1, n);
                double total = 0;
                for (int i = a; i < b; i++) total += inside[i];
                return total / (b - a);
            }
            return new Stats(
                sum / n,
                Quartile(0, n / 4),
                Quartile((int)(n * 0.45), (int)(n * 0.55)),
                Quartile(n * 3 / 4, n),
                Quartile((int)(n * 0.99), n));
        }
    }
}