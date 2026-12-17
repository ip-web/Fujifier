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
    /// S21: curves, vignette and grain run after the LUT and move the
    /// picture in the intended direction on D60, X-T4 and Z6. The
    /// numbers are diagnostics, not pixel parity with Fujify.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardPostLutSampleTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardPostLutSampleTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task PostLutControlsMoveInTheIntendedDirection(string name)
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

            var baseline = Render(baselineEdit);
            var baseStats = Measure(baseline);
            _output.WriteLine(
                "S21 sample {0} baseline {1}x{2}: mean {3:F4}, corner/centre {4:F4}, hf {5:F4}",
                name, baseline.Width, baseline.Height,
                baseStats.MeanLuma, baseStats.CornerRatio, baseStats.HighFrequency);

            Stats RenderStats(string label, RawEditParameters edit)
            {
                var frame = Render(edit);
                var s = Measure(frame);
                _output.WriteLine(
                    "S21 sample {0} {1}: mean {2:F4}, corner/centre {3:F4}, hf {4:F4}",
                    name, label, s.MeanLuma, s.CornerRatio, s.HighFrequency);
                return s;
            }

            var curveUp = baselineEdit.Clone();
            curveUp.CurveRgb = [new(0f, 0f), new(0.5f, 0.62f), new(1f, 1f)];
            var cUp = RenderStats("curve +", curveUp);

            var curveDown = baselineEdit.Clone();
            curveDown.CurveRgb = [new(0f, 0f), new(0.5f, 0.38f), new(1f, 1f)];
            var cDown = RenderStats("curve -", curveDown);

            var parametric = baselineEdit.Clone();
            parametric.ParametricCurve.Highlights = 60f;
            var para = RenderStats("parametric highlights +60", parametric);

            var vignette = baselineEdit.Clone();
            vignette.Vignette = -70f;
            var vig = RenderStats("vignette -70", vignette);

            var grain = baselineEdit.Clone();
            grain.GreyCardGrainAmount = 1.5f;
            grain.GreyCardGrainSize = 1.0f;
            grain.GreyCardGrainRoughness = 0.5f;
            var gr = RenderStats("GreyCard grain 1.5/size 1.0/rough 0.5", grain);

            // The S21 case predates the GreyCard mapper: the Fujify grain
            // fields are kept in the edit but are not sent (WriteGrain), so
            // on their own they must not add grain energy.
            var legacyGrain = baselineEdit.Clone();
            legacyGrain.GrainAmount = 80f;
            legacyGrain.GrainSizeNumeric = 50f;
            legacyGrain.GrainRoughness = 50f;
            var legacyGr = RenderStats("legacy grain 80 (not mapped)", legacyGrain);

            Assert.True(cUp.MeanLuma > baseStats.MeanLuma * 1.02,
                $"{name}: an upward master curve should brighten ({baseStats.MeanLuma:F4} -> {cUp.MeanLuma:F4})");
            Assert.True(cDown.MeanLuma < baseStats.MeanLuma * 0.98,
                $"{name}: a downward master curve should darken ({baseStats.MeanLuma:F4} -> {cDown.MeanLuma:F4})");
            Assert.True(para.MeanLuma > baseStats.MeanLuma + 0.0005,
                $"{name}: a highlights lift should brighten ({baseStats.MeanLuma:F4} -> {para.MeanLuma:F4})");
            Assert.True(vig.CornerRatio < baseStats.CornerRatio * 0.85,
                $"{name}: a negative vignette should darken the corners ({baseStats.CornerRatio:F4} -> {vig.CornerRatio:F4})");
            Assert.True(gr.HighFrequency > baseStats.HighFrequency * 1.03,
                $"{name}: grain should add fine energy ({baseStats.HighFrequency:F4} -> {gr.HighFrequency:F4})");
            Assert.True(Math.Abs(legacyGr.HighFrequency - baseStats.HighFrequency) <= baseStats.HighFrequency * 0.01,
                $"{name}: the unmapped Fujify grain must not change fine energy ({baseStats.HighFrequency:F4} -> {legacyGr.HighFrequency:F4})");
        }

        private sealed record Stats(double MeanLuma, double CornerRatio, double HighFrequency);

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
            var fine = BoxMean(luma, w, h, 1);
            double centre = 0, corner = 0, hf = 0;
            int nc = 0, nb = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    bool inside = x >= x0 && x < x1 && y >= y0 && y < y1;
                    if (inside)
                    {
                        centre += luma[p];
                        double d = luma[p] - fine[p];
                        hf += d * d;
                        nc++;
                    }
                    else
                    {
                        corner += luma[p];
                        nb++;
                    }
                }
            }
            centre /= Math.Max(1, nc);
            corner /= Math.Max(1, nb);
            return new Stats(centre, corner / Math.Max(1e-6, centre), Math.Sqrt(hf / Math.Max(1, nc)));
        }

        private static double[] BoxMean(float[] source, int width, int height, int radius)
        {
            var integral = new double[(width + 1) * (height + 1)];
            for (int y = 0; y < height; y++)
            {
                double row = 0;
                for (int x = 0; x < width; x++)
                {
                    row += source[y * width + x];
                    integral[(y + 1) * (width + 1) + x + 1] =
                        integral[y * (width + 1) + x + 1] + row;
                }
            }
            var mean = new double[width * height];
            for (int y = 0; y < height; y++)
            {
                int ya = Math.Max(0, y - radius), yb = Math.Min(height - 1, y + radius);
                for (int x = 0; x < width; x++)
                {
                    int xa = Math.Max(0, x - radius), xb = Math.Min(width - 1, x + radius);
                    double sum = integral[(yb + 1) * (width + 1) + xb + 1]
                               - integral[ya * (width + 1) + xb + 1]
                               - integral[(yb + 1) * (width + 1) + xa]
                               + integral[ya * (width + 1) + xa];
                    mean[y * width + x] = sum / ((xb - xa + 1) * (yb - ya + 1));
                }
            }
            return mean;
        }
    }
}
