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
using System.Buffers;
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
        /// The eight planes and the blur's scratch come from the shared pool:
        /// this runs inside the native gate, per refine mask, so it must not
        /// churn a full-preview buffer set each time.
        /// </summary>
        public static void RefineMaskAlphaGuided(float[] alpha, float[] logLuma, int w, int h, float amount0To100)
        {
            float strength = Math.Clamp(amount0To100 / 100f, 0f, 1f);
            if (strength <= 0.005f || w < 6 || h < 6) return;

            int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) * 0.008f), 2, 12);
            const float eps = 0.02f;
            int n = w * h;

            float[] ip = ArrayPool<float>.Shared.Rent(n);
            float[] ii = ArrayPool<float>.Shared.Rent(n);
            float[] meanI = ArrayPool<float>.Shared.Rent(n);
            float[] meanP = ArrayPool<float>.Shared.Rent(n);
            float[] meanIp = ArrayPool<float>.Shared.Rent(n);
            float[] meanIi = ArrayPool<float>.Shared.Rent(n);
            float[] aCoef = ArrayPool<float>.Shared.Rent(n);
            float[] bCoef = ArrayPool<float>.Shared.Rent(n);
            float[] tmp = ArrayPool<float>.Shared.Rent(n);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    float g = logLuma[i];
                    ip[i] = g * alpha[i];
                    ii[i] = g * g;
                }

                SeparableBoxBlur(logLuma, meanI, tmp, w, h, radius);
                SeparableBoxBlur(alpha, meanP, tmp, w, h, radius);
                SeparableBoxBlur(ip, meanIp, tmp, w, h, radius);
                SeparableBoxBlur(ii, meanIi, tmp, w, h, radius);

                for (int i = 0; i < n; i++)
                {
                    float varI = MathF.Max(0f, meanIi[i] - meanI[i] * meanI[i]);
                    float covIp = meanIp[i] - meanI[i] * meanP[i];
                    float a = covIp / (varI + eps);
                    aCoef[i] = a;
                    bCoef[i] = meanP[i] - a * meanI[i];
                }

                // The mean planes are spent: their buffers hold the blurred
                // coefficients, so no extra planes are needed.
                SeparableBoxBlur(aCoef, meanIp, tmp, w, h, radius);
                SeparableBoxBlur(bCoef, meanIi, tmp, w, h, radius);

                for (int i = 0; i < n; i++)
                {
                    float q = Math.Clamp(meanIp[i] * logLuma[i] + meanIi[i], 0f, 1f);
                    alpha[i] = Math.Clamp(alpha[i] + strength * (q - alpha[i]), 0f, 1f);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(ip);
                ArrayPool<float>.Shared.Return(ii);
                ArrayPool<float>.Shared.Return(meanI);
                ArrayPool<float>.Shared.Return(meanP);
                ArrayPool<float>.Shared.Return(meanIp);
                ArrayPool<float>.Shared.Return(meanIi);
                ArrayPool<float>.Shared.Return(aCoef);
                ArrayPool<float>.Shared.Return(bCoef);
                ArrayPool<float>.Shared.Return(tmp);
            }
        }

        private static void SeparableBoxBlur(
            float[] src, float[] dst, float[] tmp, int w, int h, int r)
        {
            if (r <= 0 || w <= 1 || h <= 1)
            {
                Array.Copy(src, dst, w * h);
                return;
            }
            float inv = 1f / (2 * r + 1);

            Parallel.For(0, h, y =>
            {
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
                float sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            });
        }
    }
}