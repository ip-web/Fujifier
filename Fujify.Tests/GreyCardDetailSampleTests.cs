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
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S19: each mapped detail control moves the picture in the intended
    /// direction on D60, X-T4 and Z6. The numbers are diagnostics, not
    /// pixel parity with Fujify.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Study")]
    public class GreyCardDetailSampleTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDetailSampleTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task ControlsMoveInTheIntendedDirection(string name)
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
            var (tw, th) = GreyCardGroundTruthSupport.ScaleTo(
                image.Width, image.Height, 1024);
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
                ExposureEv = 0f,
                NoiseReduction = 0f,
                ColorNoiseReduction = 0f,
                RemoveHotPixels = false,
                GreyCardSharpenAmount = 0f
            };

            var baseline = Render(baselineEdit);
            var baseStats = Measure(baseline);
            _output.WriteLine(
                "S19 sample {0} baseline {1}x{2}: hf {3:F4}, mid {4:F4}, broad {5:F4}, fringe {6:F4}",
                name, baseline.Width, baseline.Height,
                baseStats.HighFrequency, baseStats.MidScale, baseStats.BroadScale,
                baseStats.Fringe);

            Stats RenderStats(string label, RawEditParameters edit)
            {
                var frame = Render(edit);
                var s = Measure(frame);
                _output.WriteLine(
                    "S19 sample {0} {1}: hf {2:F4}, mid {3:F4}, broad {4:F4}, fringe {5:F4}",
                    name, label, s.HighFrequency, s.MidScale, s.BroadScale, s.Fringe);
                return s;
            }

            var textureUp = baselineEdit.Clone();
            textureUp.Texture = 80f;
            var tUp = RenderStats("texture +80", textureUp);
            var textureDown = baselineEdit.Clone();
            textureDown.Texture = -80f;
            var tDown = RenderStats("texture -80", textureDown);

            var clarityUp = baselineEdit.Clone();
            clarityUp.Clarity = 80f;
            var cUp = RenderStats("clarity +80", clarityUp);
            var clarityDown = baselineEdit.Clone();
            clarityDown.Clarity = -80f;
            var cDown = RenderStats("clarity -80", clarityDown);

            var structureUp = baselineEdit.Clone();
            structureUp.Structure = 80f;
            var sUp = RenderStats("structure +80", structureUp);
            var structureDown = baselineEdit.Clone();
            structureDown.Structure = -80f;
            var sDown = RenderStats("structure -80", structureDown);

            var sharpUp = baselineEdit.Clone();
            sharpUp.GreyCardSharpenAmount = 80f;
            var shUp = RenderStats("GreyCard sharpen 80", sharpUp);

            // The S19 case predates the GreyCard mapper: the Fujify amount
            // is kept in the edit but is not sent (WriteSharpen), so on its
            // own it must leave the picture untouched.
            var legacySharp = baselineEdit.Clone();
            legacySharp.Sharpness = 80f;
            var legacySh = RenderStats("legacy sharpness 80 (not mapped)", legacySharp);

            var nrUp = baselineEdit.Clone();
            nrUp.NoiseReduction = 80f;
            var nr = RenderStats("luminance NR +80", nrUp);

            var defringeUp = baselineEdit.Clone();
            defringeUp.Defringe = 80f;
            var df = RenderStats("defringe +80", defringeUp);

            Assert.True(tUp.HighFrequency > baseStats.HighFrequency * 1.02,
                $"{name}: texture +80 should add fine detail ({baseStats.HighFrequency:F4} -> {tUp.HighFrequency:F4})");
            Assert.True(tDown.HighFrequency < baseStats.HighFrequency * 0.98,
                $"{name}: texture -80 should soften fine detail ({baseStats.HighFrequency:F4} -> {tDown.HighFrequency:F4})");
            Assert.True(cUp.MidScale > baseStats.MidScale * 1.02,
                $"{name}: clarity +80 should add mid-scale contrast ({baseStats.MidScale:F4} -> {cUp.MidScale:F4})");
            Assert.True(cDown.MidScale < baseStats.MidScale * 0.98,
                $"{name}: clarity -80 should soften mid-scale contrast ({baseStats.MidScale:F4} -> {cDown.MidScale:F4})");
            Assert.True(sUp.BroadScale > baseStats.BroadScale * 1.02,
                $"{name}: structure +80 should add broad contrast ({baseStats.BroadScale:F4} -> {sUp.BroadScale:F4})");
            Assert.True(sDown.BroadScale < baseStats.BroadScale * 0.98,
                $"{name}: structure -80 should soften broad contrast ({baseStats.BroadScale:F4} -> {sDown.BroadScale:F4})");
            Assert.True(shUp.HighFrequency > baseStats.HighFrequency * 1.02,
                $"{name}: GreyCard output sharpen +80 should add fine detail ({baseStats.HighFrequency:F4} -> {shUp.HighFrequency:F4})");
            Assert.True(Math.Abs(legacySh.HighFrequency - baseStats.HighFrequency) <= baseStats.HighFrequency * 0.01,
                $"{name}: the unmapped Fujify sharpness must not change fine detail ({baseStats.HighFrequency:F4} -> {legacySh.HighFrequency:F4})");
            // These corpus frames are low-ISO: the profiled denoiser estimates
            // no noise and correctly leaves them alone. The reduction direction
            // is asserted on a noisy synthetic buffer by GreyCardDenoiseStageTests.
            Assert.True(nr.HighFrequency <= baseStats.HighFrequency * 1.01,
                $"{name}: luminance NR +80 must not add fine detail ({baseStats.HighFrequency:F4} -> {nr.HighFrequency:F4})");
            Assert.True(df.Fringe <= baseStats.Fringe * 1.02 + 1e-4,
                $"{name}: defringe should not add fringing ({baseStats.Fringe:F4} -> {df.Fringe:F4})");
        }

        private sealed record Stats(
            double HighFrequency, double MidScale, double BroadScale, double Fringe);

        private static Stats Measure(PreviewFrame frame)
        {
            int w = frame.Width, h = frame.Height;
            var luma = new float[w * h];
            var red = new float[w * h];
            var green = new float[w * h];
            var blue = new float[w * h];
            byte[] bgra = frame.BgraBytes;
            for (int p = 0; p < w * h; p++)
            {
                int i = p * 4;
                float b = bgra[i] / 255f;
                float g = bgra[i + 1] / 255f;
                float r = bgra[i + 2] / 255f;
                red[p] = r;
                green[p] = g;
                blue[p] = b;
                luma[p] = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            }

            var fine = BoxMean(luma, w, h, 1);
            var midLow = BoxMean(luma, w, h, 15);
            var broadLow = BoxMean(luma, w, h, 50);
            var rLow = BoxMean(red, w, h, 8);
            var gLow = BoxMean(green, w, h, 8);
            var bLow = BoxMean(blue, w, h, 8);

            int x0 = w / 10, x1 = w - w / 10;
            int y0 = h / 10, y1 = h - h / 10;
            double hf = 0, mid = 0, broad = 0, fringe = 0;
            int n = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int p = y * w + x;
                    double fineDetail = luma[p] - fine[p];
                    double midDetail = luma[p] - midLow[p];
                    double broadDetail = fine[p] - broadLow[p];
                    hf += fineDetail * fineDetail;
                    mid += midDetail * midDetail;
                    broad += broadDetail * broadDetail;

                    double dr = red[p] - rLow[p];
                    double dg = green[p] - gLow[p];
                    double db = blue[p] - bLow[p];
                    double chroma = Math.Max(dr, Math.Max(dg, db)) - Math.Min(dr, Math.Min(dg, db));
                    if (chroma > 0.02 &&
                        ((dr > dg * 1.15 && db > dg * 1.15) ||
                         (dg > dr * 1.15 && dg > db * 1.15)))
                    {
                        fringe += chroma;
                    }
                    n++;
                }
            }
            return new Stats(
                Math.Sqrt(hf / n), Math.Sqrt(mid / n), Math.Sqrt(broad / n), fringe / n);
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
                int y0 = Math.Max(0, y - radius), y1 = Math.Min(height - 1, y + radius);
                for (int x = 0; x < width; x++)
                {
                    int x0 = Math.Max(0, x - radius), x1 = Math.Min(width - 1, x + radius);
                    double sum = integral[(y1 + 1) * (width + 1) + x1 + 1]
                               - integral[y0 * (width + 1) + x1 + 1]
                               - integral[(y1 + 1) * (width + 1) + x0]
                               + integral[y0 * (width + 1) + x0];
                    mean[y * width + x] = sum / ((x1 - x0 + 1) * (y1 - y0 + 1));
                }
            }
            return mean;
        }
    }

    /// <summary>
    /// S19: the profiled luminance denoiser's direction, on a noisy flat
    /// field. The corpus frames in GreyCardDetailSampleTests are too clean
    /// for the denoiser to act, so this supplies the noise itself.
    /// </summary>
    [Collection("RenderEngineContract")]
    [Trait("Category", "Slow")]
    public class GreyCardDenoiseStageTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardDenoiseStageTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void LuminanceNoiseReduction_ReducesFineNoiseOnAFlatField()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            const int width = 64, height = 64;
            var buffer = new float[width * height * 3];
            uint seed = 0x1234_5678;
            for (int i = 0; i < buffer.Length; i++)
            {
                seed = seed * 1_664_525 + 1_013_904_223;
                float noise = ((seed >> 8) / 16_777_215f - 0.5f) * 0.08f;
                buffer[i] = 0.18f + noise;
            }

            double before = HighFrequency(buffer, width, height);
            var desc = new GreyCardNative.GcDebugStageDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcDebugStageDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                Width = width,
                Height = height,
                Stage = GreyCardNative.DebugStageDenoise,
                Amount = 2.5f
            };
            byte[] error = new byte[1024];
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int code = GreyCardNative.gc_debug_stage(
                    ref desc, pin.AddrOfPinnedObject(), (UIntPtr)buffer.Length,
                    error, (UIntPtr)error.Length);
                Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            }
            finally
            {
                pin.Free();
            }

            double after = HighFrequency(buffer, width, height);
            Assert.True(after < before * 0.95,
                $"denoise stage must reduce fine noise: {before:F5} -> {after:F5}");
        }

        private static double HighFrequency(float[] buffer, int width, int height)
        {
            double sum = 0;
            int count = 0;
            for (int y = 1; y < height - 1; y++)
            {
                for (int x = 1; x < width - 1; x++)
                {
                    int i = (y * width + x) * 3;
                    float mean = 0;
                    for (int yy = y - 1; yy <= y + 1; yy++)
                    {
                        for (int xx = x - 1; xx <= x + 1; xx++)
                        {
                            mean += buffer[(yy * width + xx) * 3];
                        }
                    }
                    mean /= 9f;
                    double d = buffer[i] - mean;
                    sum += d * d;
                    count++;
                }
            }
            return Math.Sqrt(sum / count);
        }
    }
}
