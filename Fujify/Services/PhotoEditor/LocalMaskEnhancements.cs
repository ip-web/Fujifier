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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Mask helpers shared by the GreyCard overlay path: the all-masks
    /// overlay token and the O(N) guided cross-filter.
    /// </summary>
    public static class LocalMaskEnhancements
    {
        public const string AllMasksOverlayToken = "__ALL_MASKS__";

        /// <summary>
        /// O(N) fast guided filter snapping mask alpha edges cleanly to log-luminance structure.
        /// Adapted from LightCraft's masks.rs guided_cross_fast.
        /// </summary>
        public static void RefineMaskAlphaGuided(float[] alpha, float[] logLuma, int w, int h, float amount0To100)
        {
            float strength = Math.Clamp(amount0To100 / 100f, 0f, 1f);
            if (strength <= 0.005f || w < 6 || h < 6) return;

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

            float[] meanI = SeparableBoxBlur(logLuma, w, h, radius, CancellationToken.None);
            float[] meanP = SeparableBoxBlur(alpha, w, h, radius, CancellationToken.None);
            float[] meanIp = SeparableBoxBlur(ip, w, h, radius, CancellationToken.None);
            float[] meanIi = SeparableBoxBlur(ii, w, h, radius, CancellationToken.None);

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

            float[] meanA = SeparableBoxBlur(aCoef, w, h, radius, CancellationToken.None);
            float[] meanB = SeparableBoxBlur(bCoef, w, h, radius, CancellationToken.None);

            for (int i = 0; i < n; i++)
            {
                float q = Math.Clamp(meanA[i] * logLuma[i] + meanB[i], 0f, 1f);
                alpha[i] = Math.Clamp(alpha[i] + strength * (q - alpha[i]), 0f, 1f);
            }
        }

        private static float[] SeparableBoxBlur(float[] src, int w, int h, int r, CancellationToken ct)
        {
            if (r <= 0 || w <= 1 || h <= 1) return (float[])src.Clone();
            int n = w * h;
            float[] tmp = new float[n];
            float[] dst = new float[n];
            float inv = 1f / (2 * r + 1);

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * w;
                float sum = src[row] * (r + 1);
                for (int i = 1; i <= r; i++) sum += src[row + Math.Min(i, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = sum * inv;
                    sum += src[row + Math.Min(x + r + 1, w - 1)] - src[row + Math.Max(x - r, 0)];
                }
            });

            Parallel.For(0, w, x =>
            {
                if (ct.IsCancellationRequested) return;
                float sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            });

            return dst;
        }
    }
}