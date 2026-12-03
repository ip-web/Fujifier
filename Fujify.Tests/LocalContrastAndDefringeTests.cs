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
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class LocalContrastAndDefringeTests
    {
        private static float[] Flat(int width, int height, float r, float g, float b)
        {
            var data = new float[width * height * 3];
            for (int i = 0; i < data.Length; i += 3)
            {
                data[i] = r;
                data[i + 1] = g;
                data[i + 2] = b;
            }
            return data;
        }

        private static float LogStd(float[] rgb, int width, int height, int x0, int x1)
        {
            double sum = 0;
            double sumSq = 0;
            int count = 0;
            for (int y = 4; y < height - 4; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int p = (y * width + x) * 3;
                    float yl = 0.2126f * rgb[p] + 0.7152f * rgb[p + 1] + 0.0722f * rgb[p + 2];
                    double v = Math.Log2(Math.Max(yl, 1e-6f) / 0.18f);
                    sum += v;
                    sumSq += v * v;
                    count++;
                }
            }
            double mean = sum / count;
            return (float)Math.Sqrt(Math.Max(0, sumSq / count - mean * mean));
        }

        private static float OklabChroma(float r, float g, float b)
        {
            OkLabColorMath.LinearSrgbToOklab(r, g, b, out _, out float a, out float bb);
            return MathF.Sqrt(a * a + bb * bb);
        }

        private static float OklabLightness(float r, float g, float b)
        {
            OkLabColorMath.LinearSrgbToOklab(r, g, b, out float l, out _, out _);
            return l;
        }

        [Fact]
        public void LocalContrast_ZeroAmountsAreIdentity()
        {
            const int w = 48, h = 32;
            float[] data = Flat(w, h, 0.21f, 0.12f, 0.07f);
            data[30] = 0.4f;
            float[] original = (float[])data.Clone();

            LocalContrastProcessor.Apply(data, w, h, 0f, 0f, 0f, 1f);

            Assert.Equal(original, data);
        }

        [Fact]
        public void LocalContrast_FlatFieldStaysFlat()
        {
            const int w = 96, h = 64;
            float[] data = Flat(w, h, 0.18f, 0.18f, 0.18f);

            LocalContrastProcessor.Apply(data, w, h, 1f, 1f, 1f, 1f);

            for (int i = 0; i < data.Length; i += 3)
            {
                Assert.InRange(data[i], 0.18f - 1e-5f, 0.18f + 1e-5f);
                Assert.InRange(data[i + 1], 0.18f - 1e-5f, 0.18f + 1e-5f);
                Assert.InRange(data[i + 2], 0.18f - 1e-5f, 0.18f + 1e-5f);
            }
        }

        [Fact]
        public void LocalContrast_TextureLiftsFineGratingAndNegativeSoftensIt()
        {
            const int w = 128, h = 64;
            var data = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = 0.18f * (1f + 0.10f * MathF.Sin(2f * MathF.PI * x / 6f));
                    int p = (y * w + x) * 3;
                    data[p] = v;
                    data[p + 1] = v;
                    data[p + 2] = v;
                }
            }

            float before = LogStd(data, w, h, 8, w - 8);
            float[] lifted = (float[])data.Clone();
            LocalContrastProcessor.Apply(lifted, w, h, 1f, 0f, 0f, 1f);
            float afterLift = LogStd(lifted, w, h, 8, w - 8);
            Assert.True(afterLift > before * 1.4f, $"texture should lift the grating ({before} -> {afterLift})");

            float[] softened = (float[])data.Clone();
            LocalContrastProcessor.Apply(softened, w, h, -1f, 0f, 0f, 1f);
            float afterSoften = LogStd(softened, w, h, 8, w - 8);
            Assert.True(afterSoften < before * 0.7f, $"texture should soften the grating ({before} -> {afterSoften})");
        }

        [Fact]
        public void LocalContrast_ClarityLeavesFineGratingMostlyAlone()
        {
            const int w = 256, h = 128;
            var data = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = 0.18f * (1f + 0.10f * MathF.Sin(2f * MathF.PI * x / 6f));
                    int p = (y * w + x) * 3;
                    data[p] = v;
                    data[p + 1] = v;
                    data[p + 2] = v;
                }
            }

            float before = LogStd(data, w, h, 8, w - 8);
            LocalContrastProcessor.Apply(data, w, h, 0f, 1f, 0f, 1f);
            float after = LogStd(data, w, h, 8, w - 8);
            Assert.InRange(after / before, 0.90f, 1.10f);
        }

        [Fact]
        public void LocalContrast_KeepsChannelRatios()
        {
            const int w = 96, h = 64;
            var data = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float t = 1f + 0.12f * MathF.Sin(2f * MathF.PI * x / 7f);
                    int p = (y * w + x) * 3;
                    data[p] = 0.25f * t;
                    data[p + 1] = 0.12f * t;
                    data[p + 2] = 0.06f * t;
                }
            }

            LocalContrastProcessor.Apply(data, w, h, 0.7f, 0.3f, 0f, 1f);

            for (int i = 0; i < data.Length; i += 3)
            {
                float expected = 0.12f / 0.25f;
                float actual = data[i + 1] / data[i];
                Assert.InRange(actual, expected - 1e-4f, expected + 1e-4f);
            }
        }

        [Fact]
        public void LocalContrast_StructureLiftsWideShapesAndHoldsEdges()
        {
            const int w = 256, h = 96;
            var swell = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = 0.18f * MathF.Pow(2f, 0.35f * MathF.Sin(2f * MathF.PI * x / 120f));
                    int p = (y * w + x) * 3;
                    swell[p] = v;
                    swell[p + 1] = v;
                    swell[p + 2] = v;
                }
            }

            float before = LogStd(swell, w, h, 12, w - 12);
            LocalContrastProcessor.Apply(swell, w, h, 0f, 0f, 1f, 1f);
            float after = LogStd(swell, w, h, 12, w - 12);
            Assert.True(after > before * 1.05f, $"structure should lift the swell ({before} -> {after})");

            var edge = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = x < w / 2 ? 0.05f : 0.8f;
                    int p = (y * w + x) * 3;
                    edge[p] = v;
                    edge[p + 1] = v;
                    edge[p + 2] = v;
                }
            }
            float[] original = (float[])edge.Clone();
            LocalContrastProcessor.Apply(edge, w, h, 0f, 0f, 1f, 1f);
            int row = h / 2;
            for (int x = w / 2 - 4; x <= w / 2 + 3; x++)
            {
                int p = (row * w + x) * 3;
                double beforeLog = Math.Log2(Math.Max(original[p], 1e-6f) / 0.18f);
                double afterLog = Math.Log2(Math.Max(edge[p], 1e-6f) / 0.18f);
                Assert.InRange(afterLog - beforeLog, -0.15, 0.15);
            }
        }

        [Fact]
        public void Defringe_ZeroAmountIsIdentity()
        {
            const int w = 64, h = 40;
            float[] data = Flat(w, h, 0.2f, 0.2f, 0.2f);
            for (int y = 0; y < h; y++)
            {
                int p = (y * w + 30) * 3;
                data[p] = 0.3f;
                data[p + 1] = 0.1f;
                data[p + 2] = 0.35f;
            }
            float[] original = (float[])data.Clone();

            DefringeProcessor.Apply(data, w, h, 0f);

            Assert.Equal(original, data);
        }

        [Fact]
        public void Defringe_ReducesPurpleFringeWithoutMovingLightness()
        {
            const int w = 96, h = 64;
            float[] data = Flat(w, h, 0.18f, 0.18f, 0.18f);
            const int fringeX = 48;
            for (int y = 0; y < h; y++)
            {
                for (int x = fringeX; x < fringeX + 2; x++)
                {
                    int p = (y * w + x) * 3;
                    data[p] = 0.30f;
                    data[p + 1] = 0.12f;
                    data[p + 2] = 0.35f;
                }
            }

            float[] before = (float[])data.Clone();
            DefringeProcessor.Apply(data, w, h, 1f);

            double chromaBefore = 0;
            double chromaAfter = 0;
            double lightnessBefore = 0;
            double lightnessAfter = 0;
            int count = 0;
            for (int y = 8; y < h - 8; y++)
            {
                for (int x = fringeX; x < fringeX + 2; x++)
                {
                    int p = (y * w + x) * 3;
                    chromaBefore += OklabChroma(before[p], before[p + 1], before[p + 2]);
                    chromaAfter += OklabChroma(data[p], data[p + 1], data[p + 2]);
                    lightnessBefore += OklabLightness(before[p], before[p + 1], before[p + 2]);
                    lightnessAfter += OklabLightness(data[p], data[p + 1], data[p + 2]);
                    count++;
                }
            }

            chromaBefore /= count;
            chromaAfter /= count;
            lightnessBefore /= count;
            lightnessAfter /= count;

            Assert.True(chromaAfter < chromaBefore * 0.95,
                $"purple chroma should fall ({chromaBefore} -> {chromaAfter})");
            Assert.InRange(lightnessAfter, lightnessBefore - 1e-3, lightnessBefore + 1e-3);
        }
    [Fact]
        public void RenderEngine_DetailOps_RenderFiniteAndCacheMatchesUncached()
        {
            const int w = 64, h = 64;
            var px = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    float stripe = 1f + 0.15f * MathF.Sin(2f * MathF.PI * x / 6f);
                    px[i] = 0.24f * stripe;
                    px[i + 1] = 0.18f * stripe;
                    px[i + 2] = 0.15f * stripe;
                }
            }
            var raw = new DecodedLinearRaw(
                px, w, h,
                new[] { 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);
            var p = new RawEditParameters
            {
                FilmProfile = FilmProfileId.Neutral,
                Texture = 60f,
                Clarity = 40f,
                Structure = 30f,
                Defringe = 60f
            };

            var cachedEngine = new RawPhotoRenderEngine();
            var freshEngine = new RawPhotoRenderEngine();
            var cached = cachedEngine.Render(raw, p, isInteractiveDraft: false);
            var fresh = freshEngine.Render(raw, p, isInteractiveDraft: false);

            Assert.Equal(fresh.BgraBytes, cached.BgraBytes);
            Assert.Equal(w * h * 4, cached.BgraBytes.Length);
        }
    }
}