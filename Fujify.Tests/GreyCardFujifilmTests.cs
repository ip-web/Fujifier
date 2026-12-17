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
using System.Collections.Generic;
using System.IO;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    [Trait("Category", "Native")]
    public class GreyCardFujifilmTests : IClassFixture<GcAfterClassFixture>
    {
        private readonly ITestOutputHelper _output;

        public GreyCardFujifilmTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void Flog2GridMatchesCSharpOracle()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            var values = new List<float>
            {
                -5f, -1f, -0.0001f, 0f, 1e-6f, 0.0005f, 0.000889f, 0.001f,
                0.02f, 0.18f, 0.5f, 0.9f, 1f, 1.0001f, 2f, 10f, 100f
            };
            for (int i = 0; i < 64; i++)
            {
                values.Add(-1f + i * (12f / 63f));
            }

            float[] rust = values.ToArray();
            Assert.True(GreyCardFujifilmStage.EncodeFLog2(rust, out string? error), error);

            float max = 0f;
            for (int i = 0; i < values.Count; i++)
            {
                float expected = FLog2ColorPipeline.EncodeFLog2(values[i]);
                max = MathF.Max(max, MathF.Abs(expected - rust[i]));
            }
            _output.WriteLine("F-Log2 grid: {0} values, max |Rust - C#| = {1:E3}", values.Count, max);
            Assert.True(max < 3e-6f, $"max difference {max}");
        }

        [Fact]
        public async System.Threading.Tasks.Task OfficialLutAgreesWithCSharpOracle()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            var service = new OfficialLutService();
            string? path = service.ResolveLutFilePath(FilmProfileId.Provia);
            if (!TestRequirements.Fixture(_output, path, "official PROVIA LUT")) return; // local-only: official LUTs are never committed

            var lut = service.LoadLut(FilmProfileId.Provia);
            byte[] bytes = File.ReadAllBytes(path);

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine handle", engine.HandleForTests != IntPtr.Zero)) return;
            Assert.True(GreyCardFujifilmStage.SetLut(engine.HandleForTests, FilmProfileId.Provia, bytes, out string? setError), setError);

            float[] grid = { -0.5f, 0f, 0.02f, 0.18f, 0.5f, 0.9f, 1f, 2f, 10f };
            var colors = new List<(float R, float G, float B)>();
            foreach (float r in grid)
            foreach (float g in grid)
            foreach (float b in grid)
            {
                colors.Add((r, g, b));
            }

            var scene = new float[colors.Count * 3];
            for (int i = 0; i < colors.Count; i++)
            {
                FLog2ColorPipeline.LinearSrgbToFGamut(
                    colors[i].R, colors[i].G, colors[i].B,
                    out float fr, out float fg, out float fb);
                scene[i * 3] = fr;
                scene[i * 3 + 1] = fg;
                scene[i * 3 + 2] = fb;
            }

            Assert.True(GreyCardFujifilmStage.Apply(
                engine.HandleForTests, FilmProfileId.Provia, 1f, preserveHue: false, exposureEv: 0f,
                scene, out string? applyError), applyError);

            Invert(FLog2ColorPipeline.M00, FLog2ColorPipeline.M01, FLog2ColorPipeline.M02,
                FLog2ColorPipeline.M10, FLog2ColorPipeline.M11, FLog2ColorPipeline.M12,
                FLog2ColorPipeline.M20, FLog2ColorPipeline.M21, FLog2ColorPipeline.M22,
                out double i00, out double i01, out double i02,
                out double i10, out double i11, out double i12,
                out double i20, out double i21, out double i22);

            double max = 0, sum = 0;
            int count = 0;
            for (int i = 0; i < colors.Count; i++)
            {
                FLog2ColorPipeline.ApplyOfficialLutPixel(
                    lut, colors[i].R, colors[i].G, colors[i].B,
                    out float cr, out float cg, out float cb);

                double fr = scene[i * 3], fg = scene[i * 3 + 1], fb = scene[i * 3 + 2];
                double lr = i00 * fr + i01 * fg + i02 * fb;
                double lg = i10 * fr + i11 * fg + i12 * fb;
                double lb = i20 * fr + i21 * fg + i22 * fb;
                float rr = FLog2ColorPipeline.LinearToSrgbChannel((float)lr);
                float rg = FLog2ColorPipeline.LinearToSrgbChannel((float)lg);
                float rb = FLog2ColorPipeline.LinearToSrgbChannel((float)lb);

                foreach ((float a, float b) in new[] { (cr, rr), (cg, rg), (cb, rb) })
                {
                    double diff = Math.Abs(Math.Round(a * 255.0) - Math.Round(b * 255.0));
                    max = Math.Max(max, diff);
                    sum += diff;
                    count++;
                }
            }

            double mean = sum / count;
            _output.WriteLine(
                "Official PROVIA LUT: {0} colors, max |diff| = {1:F0} code, mean = {2:F4} code",
                colors.Count, max, mean);
            Assert.True(max <= 2.0, $"max 8-bit difference {max}");
        }

        [Fact]
        public void Flog2MiddleGreyAnchorNumbers()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            float[] input = { 0.18f, 0.18f * MathF.Pow(2f, 0.8f) };
            float[] rust = (float[])input.Clone();
            Assert.True(GreyCardFujifilmStage.EncodeFLog2(rust, out string? error), error);

            _output.WriteLine(
                "middle grey 0.18: F-Log2 {0:F6} (anchor, baseline off); with GreyCard's +0.8 EV default: {1:F6}",
                rust[0], rust[1]);
            Assert.True(MathF.Abs(FLog2ColorPipeline.EncodeFLog2(0.18f) - rust[0]) < 1e-5f);
            Assert.True(rust[1] > rust[0]);
        }

        [Fact]
        public void ColorChromeReferenceMatchesTheDocumentedVectors()
        {
            foreach (var (input, chrome, blue, expected) in ColorChromeVectors())
            {
                float[] outRgb = ColorChromeReference(input, chrome, blue);
                for (int k = 0; k < 3; k++)
                {
                    Assert.Equal(expected[k], outRgb[k], 5);
                }

                // The pinned vectors are a regression pin for the reference
                // implementation; these directional checks state what the
                // stage does: no strengths is an exact no-op, and an active
                // Color Chrome / FX Blue only removes light from the pixel.
                float[] unchanged = ColorChromeReference(input, 0f, 0f);
                for (int k = 0; k < 3; k++)
                {
                    Assert.Equal(input[k], unchanged[k], 6);
                }
                float before = Luma(input);
                float after = Luma(outRgb);
                Assert.True(after <= before + 1e-6f,
                    $"{input[0]:F2}/{input[1]:F2}/{input[2]:F2}: Color Chrome/FX Blue brightened {before:F5} -> {after:F5}");
                if (MathF.Abs(outRgb[0] - input[0]) + MathF.Abs(outRgb[1] - input[1]) +
                    MathF.Abs(outRgb[2] - input[2]) > 1e-6f)
                {
                    Assert.True(after < before - 1e-6f,
                        $"{input[0]:F2}/{input[1]:F2}/{input[2]:F2}: an active Color Chrome/FX Blue must darken ({before:F5} -> {after:F5})");
                }
            }
        }

        private static float Luma(float[] rgb) =>
            0.2126f * rgb[0] + 0.7152f * rgb[1] + 0.0722f * rgb[2];

        [Fact]
        public async System.Threading.Tasks.Task ColorChromeNativeMatchesTheReferenceOnAStage()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

            await using var engine = new GreyCardRenderEngine();
            if (!TestRequirements.Native(_output, "GreyCard engine handle", engine.HandleForTests != IntPtr.Zero)) return;

            // An identity 2-grid cube; strength 0 never samples it, so the
            // stage's neutral output is the input sRGB-encoded value.
            const string cube =
                "LUT_3D_SIZE 2\n" +
                "0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n";
            Assert.True(GreyCardFujifilmStage.SetLut(
                engine.HandleForTests, FilmProfileId.Provia,
                System.Text.Encoding.UTF8.GetBytes(cube), out string? setError), setError);

            foreach (var (input, chrome, blue, expected) in ColorChromeVectors())
            {
                var scene = new float[3];
                FLog2ColorPipeline.LinearSrgbToFGamut(
                    FLog2ColorPipeline.SrgbToLinearChannel(input[0]),
                    FLog2ColorPipeline.SrgbToLinearChannel(input[1]),
                    FLog2ColorPipeline.SrgbToLinearChannel(input[2]),
                    out scene[0], out scene[1], out scene[2]);

                Assert.True(GreyCardFujifilmStage.Apply(
                    engine.HandleForTests, FilmProfileId.Provia, 0f, preserveHue: false,
                    exposureEv: 0f, scene, out string? error,
                    colorChrome: chrome, fxBlue: blue), error);

                Invert(FLog2ColorPipeline.M00, FLog2ColorPipeline.M01, FLog2ColorPipeline.M02,
                    FLog2ColorPipeline.M10, FLog2ColorPipeline.M11, FLog2ColorPipeline.M12,
                    FLog2ColorPipeline.M20, FLog2ColorPipeline.M21, FLog2ColorPipeline.M22,
                    out double i00, out double i01, out double i02,
                    out double i10, out double i11, out double i12,
                    out double i20, out double i21, out double i22);
                float encR = FLog2ColorPipeline.LinearToSrgbChannel(
                    (float)(i00 * scene[0] + i01 * scene[1] + i02 * scene[2]));
                float encG = FLog2ColorPipeline.LinearToSrgbChannel(
                    (float)(i10 * scene[0] + i11 * scene[1] + i12 * scene[2]));
                float encB = FLog2ColorPipeline.LinearToSrgbChannel(
                    (float)(i20 * scene[0] + i21 * scene[1] + i22 * scene[2]));

                _output.WriteLine(
                    "S33 Color Chrome {0:F3}/{1:F3}/{2:F3} chrome {3} blue {4}: native {5:F4}/{6:F4}/{7:F4}",
                    input[0], input[1], input[2], chrome, blue, encR, encG, encB);
                Assert.Equal(expected[0], encR, 3);
                Assert.Equal(expected[1], encG, 3);
                Assert.Equal(expected[2], encB, 3);
            }
        }

        private static IEnumerable<(float[] Input, float Chrome, float Blue, float[] Expected)>
            ColorChromeVectors()
        {
            yield return ([0.8f, 0.2f, 0.1f], 0.437f, 0f, [0.776215f, 0.182714f, 0.083797f]);
            yield return ([0.2f, 0.4f, 0.8f], 0.437f, 0f, [0.2f, 0.4f, 0.8f]);
            yield return ([0.2f, 0.4f, 0.8f], 0f, 1f, [0.043001f, 0.243001f, 0.643001f]);
            yield return ([0.6f, 0.3f, 0.9f], 0.2185f, 0.5f, [0.536376f, 0.236376f, 0.836376f]);
            yield return ([0.5f, 0.5f, 0.5f], 1f, 1f, [0.5f, 0.5f, 0.5f]);
            yield return ([0.9f, 0.6f, 0.2f], 0.2185f, 0f, [0.886822f, 0.583409f, 0.178860f]);
        }

        /// <summary>Fujify's Color Chrome / FX Blue op, on one encoded
        /// sRGB pixel; the reference the GPU viewport must reproduce.</summary>
        private static float[] ColorChromeReference(float[] input, float chrome, float blue)
        {
            float r = input[0], g = input[1], b = input[2];
            float hi = MathF.Max(r, MathF.Max(g, b));
            float lo = MathF.Min(r, MathF.Min(g, b));
            float chroma = hi - lo;
            float sat = hi > 1e-6f ? Math.Clamp(chroma / hi, 0f, 1f) : 0f;
            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            if (chrome > 0f && chroma > 1e-6f)
            {
                float hue = Math.Clamp((MathF.Max(r, g) - b) / chroma, 0f, 1f);
                float mask = MathF.Pow(sat, 1.09437f) * hue;
                float density = 0.153686f * mask;
                float target = lum * (1f - density);
                float gain = 1f - density + mask * (1f - sat);
                if (lum - lo > 1e-6f) gain = MathF.Min(gain, target / (lum - lo));
                if (hi - lum > 1e-6f) gain = MathF.Min(gain, (1f - target) / (hi - lum));
                float sr = target + gain * (r - lum);
                float sg = target + gain * (g - lum);
                float sb = target + gain * (b - lum);
                r = Math.Clamp(r + chrome * (sr - r), 0f, 1f);
                g = Math.Clamp(g + chrome * (sg - g), 0f, 1f);
                b = Math.Clamp(b + chrome * (sb - b), 0f, 1f);
            }
            if (blue > 0f && chroma > 1e-6f)
            {
                float hi2 = MathF.Max(r, MathF.Max(g, b));
                float lo2 = MathF.Min(r, MathF.Min(g, b));
                float ch2 = hi2 - lo2;
                if (ch2 > 1e-6f)
                {
                    float sat2 = hi2 > 1e-6f ? Math.Clamp(ch2 / hi2, 0f, 1f) : 0f;
                    float hueB = Math.Clamp((b - MathF.Max(r, g)) / ch2, 0f, 1f);
                    float maskB = MathF.Pow(sat2, 1.324f) * MathF.Pow(hueB, 0.370f);
                    float lum2 = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float sub = blue * 0.691f * maskB * lum2;
                    r = Math.Clamp(r - sub, 0f, 1f);
                    g = Math.Clamp(g - sub, 0f, 1f);
                    b = Math.Clamp(b - sub, 0f, 1f);
                }
            }
            return [r, g, b];
        }

        private static void Invert(
            float m00, float m01, float m02,
            float m10, float m11, float m12,
            float m20, float m21, float m22,
            out double i00, out double i01, out double i02,
            out double i10, out double i11, out double i12,
            out double i20, out double i21, out double i22)
        {
            double a = m00, b = m01, c = m02;
            double d = m10, e = m11, f = m12;
            double g = m20, h = m21, i = m22;
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            double inv = 1.0 / det;
            i00 = (e * i - f * h) * inv;
            i01 = (c * h - b * i) * inv;
            i02 = (b * f - c * e) * inv;
            i10 = (f * g - d * i) * inv;
            i11 = (a * i - c * g) * inv;
            i12 = (c * d - a * f) * inv;
            i20 = (d * h - e * g) * inv;
            i21 = (b * g - a * h) * inv;
            i22 = (a * e - b * d) * inv;
        }
    }
}
