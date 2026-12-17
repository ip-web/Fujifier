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
    /// S32: dehaze, the three grading wheels and black and white move the
    /// picture in the intended direction on D60, X-T4 and Z6. The numbers
    /// are diagnostics, not pixel parity with Fujify.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardSceneSampleTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardSceneSampleTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task SceneControlsMoveInTheIntendedDirection(string name)
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;
            string? root = GreyCardGroundTruthSupport.FindRepoRoot();
            if (!TestRequirements.RepoRoot(_output, root)) return;
            string raw = Path.Combine(root, "test_files", name);
            if (!TestRequirements.Fixture(_output, raw)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine", engine.Capabilities.IsAvailable)) return;
            using var image = await engine.OpenAsync(raw, new RenderOpenOptions(MaxEdge: 1600));
            float lift = await engine.ComputeBaseLiftAsync(raw, image, 100);
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(image.Width, image.Height, 1024);
            var request = new RenderPreviewRequest(
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: tw, TargetHeight: th);

            PreviewFrame Render(RawEditParameters edit) => engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request)
                .GetAwaiter().GetResult();

            var baselineEdit = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                WhiteBalance = WhiteBalancePreset.AsShot,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false
            };

            var baseline = Measure(Render(baselineEdit));
            _output.WriteLine(
                "S32 scene sample {0} baseline {1}x{2}: mean {3:F4}, chroma {4:F4}, shadow warmth {5:F4}, highlight warmth {6:F4}, luma std {7:F4}",
                name, tw, th, baseline.MeanLuma, baseline.MeanChroma,
                baseline.ShadowWarmth, baseline.HighlightWarmth, baseline.LumaStd);

            Stats RenderStats(string label, RawEditParameters edit)
            {
                var s = Measure(Render(edit));
                _output.WriteLine(
                    "S32 scene sample {0} {1}: mean {2:F4}, chroma {3:F4}, shadow warmth {4:F4}, highlight warmth {5:F4}, luma std {6:F4}, blue luma {7:F4}",
                    name, label, s.MeanLuma, s.MeanChroma, s.ShadowWarmth,
                    s.HighlightWarmth, s.LumaStd, s.BlueLuma);
                return s;
            }

            var dehaze = baselineEdit.Clone();
            dehaze.Dehaze = 80f;
            var dehazed = RenderStats("dehaze +80", dehaze);

            var shadowRed = baselineEdit.Clone();
            shadowRed.ColorGrading.Shadows = new GradingWheel(0f, 80f, 0f);
            var shadowGraded = RenderStats("grading shadows red 80", shadowRed);

            var highlightBlue = baselineEdit.Clone();
            highlightBlue.ColorGrading.Highlights = new GradingWheel(210f, 80f, 0f);
            var highlightGraded = RenderStats("grading highlights blue 80", highlightBlue);

            var mono = baselineEdit.Clone();
            mono.ConvertToGrayscale = true;
            var monoFrame = RenderStats("black and white", mono);

            var monoBlue = baselineEdit.Clone();
            monoBlue.ConvertToGrayscale = true;
            monoBlue.GrayscaleMix.Blue = 80f;
            var monoBlueFrame = RenderStats("black and white, blue +80", monoBlue);

            Assert.True(dehazed.MeanChroma > baseline.MeanChroma * 1.05,
                $"{name}: dehaze should raise saturation ({baseline.MeanChroma:F4} -> {dehazed.MeanChroma:F4})");
            Assert.True(shadowGraded.ShadowWarmth > baseline.ShadowWarmth + 0.002,
                $"{name}: a red shadows wheel should warm the shadows ({baseline.ShadowWarmth:F4} -> {shadowGraded.ShadowWarmth:F4})");
            Assert.True(highlightGraded.HighlightWarmth < baseline.HighlightWarmth - 0.002,
                $"{name}: a blue highlights wheel should cool the highlights ({baseline.HighlightWarmth:F4} -> {highlightGraded.HighlightWarmth:F4})");
            Assert.True(monoFrame.MeanChroma < 0.01,
                $"{name}: black and white should remove the chroma ({monoFrame.MeanChroma:F4})");
            Assert.True(monoFrame.MeanLuma > 0.01 && monoFrame.MeanLuma < 0.99,
                $"{name}: black and white should keep a picture ({monoFrame.MeanLuma:F4})");
            Assert.True(Math.Abs(monoBlueFrame.MeanLuma - monoFrame.MeanLuma) > 0.0005,
                $"{name}: a blue band weight should change the grey ({monoFrame.MeanLuma:F4} -> {monoBlueFrame.MeanLuma:F4})");
        }

        private sealed record Stats(
            double MeanLuma, double MeanChroma, double ShadowWarmth,
            double HighlightWarmth, double LumaStd, double BlueLuma);

        private static Stats Measure(PreviewFrame frame)
        {
            int w = frame.Width, h = frame.Height;
            var luma = new float[w * h];
            var warmth = new float[w * h];
            var chroma = new float[w * h];
            byte[] bgra = frame.BgraBytes;
            for (int p = 0; p < w * h; p++)
            {
                int i = p * 4;
                float b = bgra[i] / 255f, g = bgra[i + 1] / 255f, r = bgra[i + 2] / 255f;
                luma[p] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                warmth[p] = r - b;
                float hi = MathF.Max(r, MathF.Max(g, b));
                float lo = MathF.Min(r, MathF.Min(g, b));
                chroma[p] = hi - lo;
            }

            int x0 = w / 10, x1 = w - w / 10;
            int y0 = h / 10, y1 = h - h / 10;
            double mean = 0, chromaSum = 0, lumaSq = 0, blueSum = 0;
            int n = 0, blueN = 0;
            var insideLuma = new float[(x1 - x0) * (y1 - y0)];
            int k = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int p = y * w + x;
                    mean += luma[p];
                    chromaSum += chroma[p];
                    lumaSq += luma[p] * (double)luma[p];
                    insideLuma[k++] = luma[p];
                    int i = p * 4;
                    float r = bgra[i + 2], g = bgra[i + 1], b = bgra[i];
                    if (b > r + 5 && b > g + 5)
                    {
                        blueSum += luma[p];
                        blueN++;
                    }
                    n++;
                }
            }
            Array.Sort(insideLuma);
            double shadow = 0, highlight = 0;
            int q = Math.Max(1, insideLuma.Length / 4);
            int index = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int p = y * w + x;
                    float l = insideLuma[index++];
                    if (l <= insideLuma[q - 1]) shadow += warmth[p];
                    if (l >= insideLuma[insideLuma.Length - q]) highlight += warmth[p];
                }
            }
            double meanLuma = mean / n;
            double lumaStd = Math.Sqrt(Math.Max(0, lumaSq / n - meanLuma * meanLuma));
            return new Stats(
                meanLuma, chromaSum / n, shadow / q, highlight / q,
                lumaStd, blueN > 0 ? blueSum / blueN : 0);
        }
    }
}
