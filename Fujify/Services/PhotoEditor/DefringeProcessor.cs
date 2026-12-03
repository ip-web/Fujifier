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
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Global defringe: axial chromatic aberration and purple fringing. A port
    /// of GreyCard's develop/defringe.rs, itself RawTherapee's PF_correct_RT in
    /// Oklab rather than CIELAB: a pixel whose chroma deviates from its local
    /// mean by more than a threshold, in the purple or green window, takes the
    /// weighted mean of its neighbourhood's chroma. Lightness is untouched.
    /// </summary>
    public static class DefringeProcessor
    {
        private const float Radius = 2.0f;
        private const float Threshold = 13.0f;
        private const float ThresholdScale = 33.0f;
        private const float PurpleCenter = 310.0f;
        private const float GreenCenter = 130.0f;
        private const float WindowWidth = 120.0f;

        public static void Apply(float[] rgb, int width, int height, float amount, CancellationToken ct = default)
        {
            amount = Math.Clamp(amount, 0f, 1f);
            int half = (int)Math.Ceiling(2.0 * Radius) + 1;
            if (amount <= 0.001f || width < 2 * half + 1 || height < 2 * half + 1)
            {
                return;
            }

            int n = width * height;
            float[] aPlane = ArrayPool<float>.Shared.Rent(n);
            float[] bPlane = ArrayPool<float>.Shared.Rent(n);
            float[] daPlane = ArrayPool<float>.Shared.Rent(n);
            float[] dbPlane = ArrayPool<float>.Shared.Rent(n);
            float[] deviation = ArrayPool<float>.Shared.Rent(n);
            float[] tmp = ArrayPool<float>.Shared.Rent(n);

            try
            {
                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        int p = i * 3;
                        OkLabColorMath.LinearSrgbToOklab(rgb[p], rgb[p + 1], rgb[p + 2], out _, out float a, out float b);
                        aPlane[i] = a;
                        bPlane[i] = b;
                    }
                });

                GaussianBlur(aPlane, daPlane, tmp, width, height, Radius, ct);
                GaussianBlur(bPlane, dbPlane, tmp, width, height, Radius, ct);

                var rowSums = new double[height];
                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    double rowSum = 0.0;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        float da = aPlane[i] - daPlane[i];
                        float db = bPlane[i] - dbPlane[i];
                        daPlane[i] = da;
                        dbPlane[i] = db;
                        float dev = da * da + db * db;
                        deviation[i] = dev;
                        rowSum += dev;
                    }
                    rowSums[y] = rowSum;
                });

                double deviationSum = 0.0;
                for (int y = 0; y < height; y++)
                {
                    deviationSum += rowSums[y];
                }

                float meanDeviation = (float)(deviationSum / n);
                if (meanDeviation <= 0f || !float.IsFinite(meanDeviation))
                {
                    return;
                }

                float threshold = 5f * (Threshold / ThresholdScale) * (Threshold / ThresholdScale) * meanDeviation;

                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        float dev = deviation[i];
                        float gate = 0f;
                        if (dev > threshold)
                        {
                            float hue = HueOf(daPlane[i], dbPlane[i]);
                            gate = amount * MathF.Max(WindowWeight(hue, PurpleCenter), WindowWeight(hue, GreenCenter));
                        }
                        daPlane[i] = gate;
                        deviation[i] = 1f / (dev + meanDeviation);
                    }
                });

                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int top = Math.Max(0, y - (half - 1));
                    int bottom = Math.Min(height, y + half);
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        float gate = daPlane[i];
                        if (gate <= 0f)
                        {
                            continue;
                        }

                        int left = Math.Max(0, x - (half - 1));
                        int right = Math.Min(width, x + half);
                        float aTotal = 0f;
                        float bTotal = 0f;
                        float norm = 0f;
                        for (int y1 = top; y1 < bottom; y1++)
                        {
                            int baseRow = y1 * width;
                            for (int x1 = left; x1 < right; x1++)
                            {
                                int j = baseRow + x1;
                                float weight = deviation[j];
                                aTotal += weight * aPlane[j];
                                bTotal += weight * bPlane[j];
                                norm += weight;
                            }
                        }

                        if (norm <= 0f)
                        {
                            continue;
                        }

                        int p = i * 3;
                        OkLabColorMath.LinearSrgbToOklab(rgb[p], rgb[p + 1], rgb[p + 2], out float l, out float a0, out float b0);
                        float avgA = aTotal / norm;
                        float avgB = bTotal / norm;
                        float newA = gate >= 1f ? avgA : a0 + gate * (avgA - a0);
                        float newB = gate >= 1f ? avgB : b0 + gate * (avgB - b0);
                        OkLabColorMath.OklabToLinearSrgb(l, newA, newB, out float r, out float g, out float b);
                        rgb[p] = r;
                        rgb[p + 1] = g;
                        rgb[p + 2] = b;
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(aPlane);
                ArrayPool<float>.Shared.Return(bPlane);
                ArrayPool<float>.Shared.Return(daPlane);
                ArrayPool<float>.Shared.Return(dbPlane);
                ArrayPool<float>.Shared.Return(deviation);
                ArrayPool<float>.Shared.Return(tmp);
            }
        }

        private static float HueOf(float a, float b)
        {
            float hue = MathF.Atan2(b, a) * (180f / MathF.PI);
            hue %= 360f;
            if (hue < 0f)
            {
                hue += 360f;
            }
            return hue >= 360f ? 0f : hue;
        }

        private static float WindowWeight(float hue, float center)
        {
            float half = WindowWidth * 0.5f;
            float falloff = MathF.Min(WindowWidth * 0.25f, (360f - WindowWidth) * 0.5f);
            float distance = HueDistance(hue, center);
            if (distance <= half - falloff)
            {
                return 1f;
            }
            if (distance >= half)
            {
                return 0f;
            }
            return Smooth((half - distance) / falloff);
        }

        private static float HueDistance(float x, float y)
        {
            float d = (x - y) % 360f;
            if (d < 0f)
            {
                d += 360f;
            }
            return MathF.Min(d, 360f - d);
        }

        private static float Smooth(float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        private static void GaussianBlur(
            float[] source, float[] destination, float[] tmp,
            int width, int height, float sigma, CancellationToken ct)
        {
            int radius = Math.Max(1, (int)Math.Ceiling(3.0 * sigma));
            var kernel = new float[radius * 2 + 1];
            double sum = 0.0;
            for (int i = -radius; i <= radius; i++)
            {
                double value = Math.Exp(-0.5 * i * i / (sigma * sigma));
                kernel[i + radius] = (float)value;
                sum += value;
            }
            for (int i = 0; i < kernel.Length; i++)
            {
                kernel[i] = (float)(kernel[i] / sum);
            }

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float acc = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Math.Clamp(x + k, 0, width - 1);
                        acc += source[row + sx] * kernel[k + radius];
                    }
                    tmp[row + x] = acc;
                }
            });

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float acc = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Math.Clamp(y + k, 0, height - 1);
                        acc += tmp[sy * width + x] * kernel[k + radius];
                    }
                    destination[row + x] = acc;
                }
            });
        }
    }
}