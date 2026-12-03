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
            if (!GreyCardNative.IsAvailable) return;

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
            if (!GreyCardNative.IsAvailable) return;

            var service = new OfficialLutService();
            string? path = service.ResolveLutFilePath(FilmProfileId.Provia);
            if (path == null || !File.Exists(path)) return; // local-only: official LUTs are never committed

            var lut = service.LoadLut(FilmProfileId.Provia);
            byte[] bytes = File.ReadAllBytes(path);

            await using var engine = new GreyCardRenderEngine();
            if (engine.HandleForTests == IntPtr.Zero) return;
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
            if (!GreyCardNative.IsAvailable) return;

            float[] input = { 0.18f, 0.18f * MathF.Pow(2f, 0.8f) };
            float[] rust = (float[])input.Clone();
            Assert.True(GreyCardFujifilmStage.EncodeFLog2(rust, out string? error), error);

            _output.WriteLine(
                "middle grey 0.18: F-Log2 {0:F6} (anchor, baseline off); with GreyCard's +0.8 EV default: {1:F6}",
                rust[0], rust[1]);
            Assert.True(MathF.Abs(FLog2ColorPipeline.EncodeFLog2(0.18f) - rust[0]) < 1e-5f);
            Assert.True(rust[1] > rust[0]);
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