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
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Output sharpening after a downsize: Richardson-Lucy deconvolution of
    /// luminance under a Gaussian PSF, blended by local contrast so flat areas
    /// keep their grain, with the gain applied to all three channels so hue and
    /// channel ratios hold. Adapted from GreyCard's output sharpen (§43).
    /// </summary>
    public static class OutputSharpener
    {
        private const int Iterations = 20;
        private const float Epsilon = 1e-3f;

        public static void Apply(
            float[] rgb, int width, int height, double sigma, CancellationToken ct = default)
        {
            if (sigma <= 0.0 || width < 4 || height < 4)
            {
                return;
            }

            int n = width * height;
            float[] lum = ArrayPool<float>.Shared.Rent(n);
            float[] guide = ArrayPool<float>.Shared.Rent(n);
            float[] estimate = ArrayPool<float>.Shared.Rent(n);
            float[] blurred = ArrayPool<float>.Shared.Rent(n);
            float[] scratch = ArrayPool<float>.Shared.Rent(n);

            try
            {
                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        int p = i * 3;
                        float luma = 0.2126f * rgb[p] + 0.7152f * rgb[p + 1] + 0.0722f * rgb[p + 2];
                        lum[i] = luma > 0f ? luma : 0f;
                    }
                });

                GaussianBlur(lum, guide, scratch, width, height, Math.Max(1.0, sigma * 4.0), ct);
                float threshold = ContrastThreshold(lum, guide, width, height);

                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        estimate[i] = lum[i] + Epsilon;
                    }
                });

                for (int iteration = 0; iteration < Iterations; iteration++)
                {
                    ct.ThrowIfCancellationRequested();
                    GaussianBlur(estimate, blurred, scratch, width, height, sigma, ct);
                    Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                    {
                        int row = y * width;
                        for (int x = 0; x < width; x++)
                        {
                            int i = row + x;
                            float obs = lum[i] + Epsilon;
                            float ratio = obs / (blurred[i] + Epsilon);
                            if (!float.IsFinite(ratio))
                            {
                                ratio = 1f;
                            }
                            float next = estimate[i] * Math.Clamp(ratio, 0.25f, 4f);
                            float ceiling = 4f * obs;
                            estimate[i] = Math.Clamp(next, 0f, ceiling);
                        }
                    });
                }

                float upper = threshold * 2.5f;
                Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int i = row + x;
                        float contrast = MathF.Abs(lum[i] - guide[i]);
                        float weight =
                            Smoothstep(threshold, upper, contrast) *
                            (1f - Smoothstep(0.85f, 1.0f, lum[i])) *
                            Smoothstep(0.0005f, 0.006f, lum[i]);
                        if (weight <= 0f)
                        {
                            continue;
                        }

                        float target = lum[i] + weight * (estimate[i] - lum[i]);
                        float lo = lum[i] * 0.25f;
                        float hi = lum[i] * 4f;
                        target = Math.Clamp(target, lo, hi);
                        float gain = target / MathF.Max(lum[i], 1e-5f);
                        gain = Math.Clamp(gain, 0.5f, 2f);

                        int p = i * 3;
                        rgb[p] = Math.Clamp(rgb[p] * gain, 0f, 1f);
                        rgb[p + 1] = Math.Clamp(rgb[p + 1] * gain, 0f, 1f);
                        rgb[p + 2] = Math.Clamp(rgb[p + 2] * gain, 0f, 1f);
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(lum);
                ArrayPool<float>.Shared.Return(guide);
                ArrayPool<float>.Shared.Return(estimate);
                ArrayPool<float>.Shared.Return(blurred);
                ArrayPool<float>.Shared.Return(scratch);
            }
        }

        private static float ContrastThreshold(float[] lum, float[] blurred, int width, int height)
        {
            int stride = Math.Max(1, (int)Math.Sqrt(width * (double)height / 20000.0));
            var samples = new List<float>(Math.Min(25000, (width / stride + 1) * (height / stride + 1)));
            for (int y = 0; y < height; y += stride)
            {
                int row = y * width;
                for (int x = 0; x < width; x += stride)
                {
                    int i = row + x;
                    samples.Add(MathF.Abs(lum[i] - blurred[i]));
                }
            }

            if (samples.Count == 0)
            {
                return 0.01f;
            }

            samples.Sort();
            float median = samples[samples.Count / 2];
            return MathF.Max(0.002f, median * 1.5f);
        }

        private static void GaussianBlur(
            float[] source, float[] destination, float[] scratch,
            int width, int height, double sigma, CancellationToken ct)
        {
            float[] kernel = BuildKernel(sigma);
            int radius = kernel.Length / 2;

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Math.Clamp(x + k, 0, width - 1);
                        sum += source[row + sx] * kernel[k + radius];
                    }
                    scratch[row + x] = sum;
                }
            });

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Math.Clamp(y + k, 0, height - 1);
                        sum += scratch[sy * width + x] * kernel[k + radius];
                    }
                    destination[row + x] = sum;
                }
            });
        }

        private static float[] BuildKernel(double sigma)
        {
            int radius = Math.Max(1, (int)Math.Ceiling(3.0 * sigma));
            var kernel = new float[radius * 2 + 1];
            double sum = 0.0;
            for (int i = -radius; i <= radius; i++)
            {
                double value = Math.Exp(-0.5 * (i * i) / (sigma * sigma));
                kernel[i + radius] = (float)value;
                sum += value;
            }
            for (int i = 0; i < kernel.Length; i++)
            {
                kernel[i] = (float)(kernel[i] / sum);
            }
            return kernel;
        }

        private static float Smoothstep(float edge0, float edge1, float x)
        {
            if (edge1 <= edge0)
            {
                return x >= edge1 ? 1f : 0f;
            }
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}