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
    /// S32.2: what Dynamic Range does in Fujify, measured on the default
    /// engine. The code applies it twice — a base lift in stops and a
    /// rational highlight compression above middle grey before the
    /// Fujifilm stage — and GreyCard has only the first (its frame
    /// `lift`), with no edit control for either. These are diagnostics,
    /// not a parity test.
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
        public async Task GreyCardPreviewDoesNotReadDynamicRange(string name)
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

            PreviewFrame Render(int dr)
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    DynamicRange = dr
                };
                return engine.RenderPreviewAsync(
                    image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                    .GetAwaiter().GetResult();
            }

            byte[] dr100 = Render(100).BgraBytes;
            byte[] dr200 = Render(200).BgraBytes;
            byte[] dr400 = Render(400).BgraBytes;
            Assert.Equal(dr100, dr200);
            Assert.Equal(dr100, dr400);
            _output.WriteLine(
                "S32 DR sample {0}: the GreyCard preview is byte-identical at DR100, DR200 and DR400", name);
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