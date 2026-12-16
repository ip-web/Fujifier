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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    // The overlay's guided refine runs inside the native gate, so its
    // buffer set must come from the pool and its result must not move.
    [Trait("Category", "Fast")]
    public class LocalMaskEnhancementsTests
    {
        [Fact]
        public void GuidedRefineKeepsItsResultAndReusesItsPlanes()
        {
            const int w = 320;
            const int h = 240;
            var random = new Random(1234);
            float[] alpha = new float[w * h];
            float[] luma = new float[w * h];
            for (int i = 0; i < alpha.Length; i++)
            {
                alpha[i] = (float)random.NextDouble();
                luma[i] = (float)(random.NextDouble() * 4.0 - 3.0);
            }

            float[] expected = RefineReference(alpha, luma, w, h, 70f);

            // Warm the pool so the measured call only reuses it.
            LocalMaskEnhancements.RefineMaskAlphaGuided((float[])alpha.Clone(), luma, w, h, 70f);
            float[] actual = (float[])alpha.Clone();
            long before = GC.GetAllocatedBytesForCurrentThread();
            LocalMaskEnhancements.RefineMaskAlphaGuided(actual, luma, w, h, 70f);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(expected, actual);
            Assert.True(allocated < 64 * 1024,
                $"a refine must reuse its planes; it allocated {allocated} bytes for {w}x{h}");
        }

        /// <summary>The same filter with a fresh plane set per step, the
        /// shape the result is pinned against.</summary>
        private static float[] RefineReference(
            float[] alpha, float[] logLuma, int w, int h, float amount0To100)
        {
            float strength = Math.Clamp(amount0To100 / 100f, 0f, 1f);
            if (strength <= 0.005f || w < 6 || h < 6) return (float[])alpha.Clone();

            int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) * 0.008f), 2, 12);
            const float eps = 0.02f;
            int n = w * h;

            float[] ip = new float[n];
            float[] ii = new float[n];
            for (int i = 0; i < n; i++)
            {
                float g = logLuma[i];
                ip[i] = g * alpha[i];
                ii[i] = g * g;
            }

            float[] Blur(float[] src)
            {
                float[] tmp = new float[n];
                float[] dst = new float[n];
                float inv = 1f / (2 * radius + 1);
                for (int y = 0; y < h; y++)
                {
                    int row = y * w;
                    float sum = src[row] * (radius + 1);
                    for (int i = 1; i <= radius; i++) sum += src[row + Math.Min(i, w - 1)];
                    for (int x = 0; x < w; x++)
                    {
                        tmp[row + x] = sum * inv;
                        sum += src[row + Math.Min(x + radius + 1, w - 1)] - src[row + Math.Max(x - radius, 0)];
                    }
                }
                for (int x = 0; x < w; x++)
                {
                    float sum = tmp[x] * (radius + 1);
                    for (int i = 1; i <= radius; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                    for (int y = 0; y < h; y++)
                    {
                        dst[y * w + x] = sum * inv;
                        sum += tmp[Math.Min(y + radius + 1, h - 1) * w + x] - tmp[Math.Max(y - radius, 0) * w + x];
                    }
                }
                return dst;
            }

            float[] meanI = Blur(logLuma);
            float[] meanP = Blur(alpha);
            float[] meanIp = Blur(ip);
            float[] meanIi = Blur(ii);

            float[] aCoef = new float[n];
            float[] bCoef = new float[n];
            for (int i = 0; i < n; i++)
            {
                float varI = MathF.Max(0f, meanIi[i] - meanI[i] * meanI[i]);
                float covIp = meanIp[i] - meanI[i] * meanP[i];
                float a = covIp / (varI + eps);
                aCoef[i] = a;
                bCoef[i] = meanP[i] - a * meanI[i];
            }

            float[] meanA = Blur(aCoef);
            float[] meanB = Blur(bCoef);

            var result = (float[])alpha.Clone();
            for (int i = 0; i < n; i++)
            {
                float q = Math.Clamp(meanA[i] * logLuma[i] + meanB[i], 0f, 1f);
                result[i] = Math.Clamp(result[i] + strength * (q - result[i]), 0f, 1f);
            }
            return result;
        }
    }
}
