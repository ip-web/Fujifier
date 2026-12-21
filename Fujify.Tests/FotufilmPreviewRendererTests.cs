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
using Fujify.Services.Camera;
using Fujify.Services.Camera.Fotufilm;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The Fotufilm CPU preview renderer: tetrahedral sampling of the composed
    /// 65^3 display-sRGB LUT, clamped, pointwise and deterministic. Synthetic
    /// cubes only; no native library.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class FotufilmPreviewRendererTests
    {
        private const int N = 65;

        [Fact]
        public void GridPointsMapExactlyThroughTetrahedralInterpolation()
        {
            // A non-linear curve makes a trilinear or axis-order mistake visible:
            // only a zero-fraction tetrahedral fetch returns the stored lattice value.
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                float fr = r / (float)(N - 1);
                float fg = g / (float)(N - 1);
                float fb = b / (float)(N - 1);
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = fr * fr;
                rgb[at + 1] = fg * MathF.Sqrt(fg);
                rgb[at + 2] = 1f - fb;
            }
            var lut = new FotufilmPreviewLut("grid", "{}", false, rgb);

            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                FotufilmPreviewRenderer.Sample(
                    lut, r / (float)(N - 1), g / (float)(N - 1), b / (float)(N - 1),
                    out float oR, out float oG, out float oB);
                int at = ((b * N + g) * N + r) * 3;
                AssertNear(rgb[at], oR);
                AssertNear(rgb[at + 1], oG);
                AssertNear(rgb[at + 2], oB);
            }
        }

        [Fact]
        public void AffineCubeMatchesTheAnalyticFieldAtArbitraryProbes()
        {
            // Tetrahedral interpolation is exact for affine lattices, so this pins
            // the axis order and the ((b * n + g) * n + r) * 3 layout.
            var lut = new FotufilmPreviewLut("affine", "{}", false, BuildAffineCube(N));
            var probes = new List<(float R, float G, float B)>
            {
                (0f, 0f, 0f), (1f, 1f, 1f), (0.5f, 0.5f, 0.5f),
                (0.25f, 0.75f, 0.1f), (0.9f, 0.1f, 0.4f), (0.1f, 0.4f, 0.9f)
            };
            var random = new Random(2026);
            for (int i = 0; i < 32; i++)
            {
                probes.Add(((float)random.NextDouble(), (float)random.NextDouble(),
                    (float)random.NextDouble()));
            }

            foreach ((float r, float g, float b) in probes)
            {
                FotufilmPreviewRenderer.Sample(lut, r, g, b,
                    out float oR, out float oG, out float oB);
                AssertNear(0.05f + 0.80f * r + 0.10f * g + 0.05f * b, oR);
                AssertNear(0.10f + 0.05f * r + 0.75f * g + 0.10f * b, oG);
                AssertNear(0.90f - 0.20f * r - 0.30f * g - 0.35f * b, oB);
            }
        }

        [Fact]
        public void SamplingClampsOutOfRangeInputs()
        {
            var lut = new FotufilmPreviewLut("affine", "{}", false, BuildAffineCube(N));
            FotufilmPreviewRenderer.Sample(lut, -0.4f, 1.7f, 0.25f,
                out float cR, out float cG, out float cB);
            FotufilmPreviewRenderer.Sample(lut, 0f, 1f, 0.25f,
                out float eR, out float eG, out float eB);
            Assert.Equal(eR, cR);
            Assert.Equal(eG, cG);
            Assert.Equal(eB, cB);
        }

        [Fact]
        public void BgraApplySwapsChannelOrderCorrectlyAndSetsAlpha()
        {
            // Identity cube: the preview must return the input channel values in
            // BGRA order with an opaque alpha.
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                float fr = r / (float)(N - 1);
                float fg = g / (float)(N - 1);
                float fb = b / (float)(N - 1);
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = fr;
                rgb[at + 1] = fg;
                rgb[at + 2] = fb;
            }
            var lut = new FotufilmPreviewLut("identity", "{}", false, rgb);
            byte[] src = { 200, 100, 50, 0 };
            byte[] dst = new byte[4];
            new FotufilmPreviewRenderer().ApplyToPreviewBgra(src, 1, 1, dst, lut);
            Assert.InRange(dst[0], 199, 201);
            Assert.InRange(dst[1], 99, 101);
            Assert.InRange(dst[2], 49, 51);
            Assert.Equal(255, dst[3]);
        }

        [Fact]
        public void ApplyIsPointwiseAndDeterministic()
        {
            var lut = new FotufilmPreviewLut("affine", "{}", false, BuildAffineCube(N));
            var renderer = new FotufilmPreviewRenderer();
            const int width = 8;
            const int height = 8;
            byte[] a = Pattern(width, height, invertPixel: -1);
            byte[] b = Pattern(width, height, invertPixel: 63);
            byte[] outA = new byte[a.Length];
            byte[] outB = new byte[b.Length];
            byte[] outA2 = new byte[a.Length];

            renderer.ApplyToPreviewBgra(a, width, height, outA, lut);
            renderer.ApplyToPreviewBgra(b, width, height, outB, lut);
            renderer.ApplyToPreviewBgra(a, width, height, outA2, lut);

            Assert.Equal(outA, outA2); // deterministic
            for (int pixel = 0; pixel < width * height; pixel++)
            {
                int at = pixel * 4;
                if (pixel == 63)
                {
                    Assert.NotEqual(
                        (outA[at], outA[at + 1], outA[at + 2]),
                        (outB[at], outB[at + 1], outB[at + 2]));
                    continue;
                }
                // A neighbour change cannot alter another pixel's mapping.
                Assert.Equal(outA[at], outB[at]);
                Assert.Equal(outA[at + 1], outB[at + 1]);
                Assert.Equal(outA[at + 2], outB[at + 2]);
            }
        }

        [Fact]
        public void HistogramCoversEveryPixel()
        {
            var lut = new FotufilmPreviewLut("affine", "{}", false, BuildAffineCube(N));
            byte[] src = Pattern(4, 4, invertPixel: -1);
            byte[] dst = new byte[src.Length];
            var histogram = new PreviewHistogram();
            new FotufilmPreviewRenderer().ApplyToPreviewBgra(src, 4, 4, dst, lut, histogram);

            int sum = 0;
            foreach (int count in histogram.Luma) sum += count;
            Assert.Equal(16, sum);
        }

        [Fact]
        public void HistogramMatchesTheGradedOutput_ForEveryChannel()
        {
            var lut = new FotufilmPreviewLut("affine", "{}", false, BuildAffineCube(N));
            const int width = 5;
            const int height = 3;
            byte[] src = Pattern(width, height, invertPixel: -1);
            byte[] dst = new byte[src.Length];
            var histogram = new PreviewHistogram();
            new FotufilmPreviewRenderer().ApplyToPreviewBgra(src, width, height, dst, lut, histogram);

            // The look really changed the pixels, so pre-grade bins would differ.
            Assert.NotEqual(src, dst);

            // Reference bins from the GRADED bytes; a 5x3 frame samples every pixel.
            var luma = new int[256];
            var r = new int[256];
            var g = new int[256];
            var b = new int[256];
            for (int i = 0; i < dst.Length; i += 4)
            {
                byte bb = dst[i];
                byte gg = dst[i + 1];
                byte rr = dst[i + 2];
                b[bb]++;
                g[gg]++;
                r[rr]++;
                luma[(int)(0.2126 * rr + 0.7152 * gg + 0.0722 * bb + 0.5)]++;
            }

            Assert.Equal(luma, histogram.Luma);
            Assert.Equal(r, histogram.R);
            Assert.Equal(g, histogram.G);
            Assert.Equal(b, histogram.B);
        }

        private static float[] BuildAffineCube(int n)
        {
            var rgb = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                float fr = r / (float)(n - 1);
                float fg = g / (float)(n - 1);
                float fb = b / (float)(n - 1);
                int at = ((b * n + g) * n + r) * 3;
                rgb[at] = 0.05f + 0.80f * fr + 0.10f * fg + 0.05f * fb;
                rgb[at + 1] = 0.10f + 0.05f * fr + 0.75f * fg + 0.10f * fb;
                rgb[at + 2] = 0.90f - 0.20f * fr - 0.30f * fg - 0.35f * fb;
            }
            return rgb;
        }

        private static byte[] Pattern(int width, int height, int invertPixel)
        {
            byte[] bgra = new byte[width * height * 4];
            for (int pixel = 0; pixel < width * height; pixel++)
            {
                int at = pixel * 4;
                bgra[at] = (byte)(pixel * 7 % 256);
                bgra[at + 1] = (byte)(pixel * 13 % 256);
                bgra[at + 2] = (byte)(pixel * 29 % 256);
                bgra[at + 3] = 255;
                if (pixel == invertPixel)
                {
                    bgra[at] = (byte)(255 - bgra[at]);
                    bgra[at + 1] = (byte)(255 - bgra[at + 1]);
                    bgra[at + 2] = (byte)(255 - bgra[at + 2]);
                }
            }
            return bgra;
        }

        private static void AssertNear(float expected, float actual) =>
            Assert.True(MathF.Abs(expected - actual) <= 1e-5f,
                $"expected {expected:R}, got {actual:R}");
    }
}
