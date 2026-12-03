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
    /// Separable Lanczos-3 resampling for linear-light RGB export.
    /// Downscale widens the filter support so the kernel stays band-limited.
    /// </summary>
    public static class ExportResampler
    {
        private const int Lobe = 3;

        public static (int Width, int Height) TargetSize(int width, int height, int longEdge)
        {
            if (longEdge <= 0 || Math.Max(width, height) <= longEdge)
            {
                return (width, height);
            }

            if (width >= height)
            {
                return (longEdge, Math.Max(1, (int)Math.Round(height * (double)longEdge / width)));
            }

            return (Math.Max(1, (int)Math.Round(width * (double)longEdge / height)), longEdge);
        }

        public static float[] ResizeLanczos(
            float[] source, int sourceWidth, int sourceHeight,
            int targetWidth, int targetHeight, CancellationToken ct = default)
        {
            if (sourceWidth == targetWidth && sourceHeight == targetHeight)
            {
                return (float[])source.Clone();
            }

            BuildWeights(sourceWidth, targetWidth, out int[][] xIndices, out float[][] xWeights);
            BuildWeights(sourceHeight, targetHeight, out int[][] yIndices, out float[][] yWeights);

            var horizontal = new float[targetWidth * sourceHeight * 3];
            Parallel.For(0, sourceHeight, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int srcRow = y * sourceWidth * 3;
                int dstRow = y * targetWidth * 3;
                for (int x = 0; x < targetWidth; x++)
                {
                    int[] taps = xIndices[x];
                    float[] weights = xWeights[x];
                    float r = 0f, g = 0f, b = 0f;
                    for (int k = 0; k < taps.Length; k++)
                    {
                        int s = srcRow + taps[k] * 3;
                        float wgt = weights[k];
                        r += source[s] * wgt;
                        g += source[s + 1] * wgt;
                        b += source[s + 2] * wgt;
                    }
                    int d = dstRow + x * 3;
                    horizontal[d] = r;
                    horizontal[d + 1] = g;
                    horizontal[d + 2] = b;
                }
            });

            var output = new float[targetWidth * targetHeight * 3];
            Parallel.For(0, targetHeight, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int[] taps = yIndices[y];
                float[] weights = yWeights[y];
                int dstRow = y * targetWidth * 3;
                for (int x = 0; x < targetWidth; x++)
                {
                    float r = 0f, g = 0f, b = 0f;
                    for (int k = 0; k < taps.Length; k++)
                    {
                        int s = taps[k] * targetWidth * 3 + x * 3;
                        float wgt = weights[k];
                        r += horizontal[s] * wgt;
                        g += horizontal[s + 1] * wgt;
                        b += horizontal[s + 2] * wgt;
                    }
                    int d = dstRow + x * 3;
                    output[d] = r;
                    output[d + 1] = g;
                    output[d + 2] = b;
                }
            });

            return output;
        }

        private static void BuildWeights(int sourceSize, int targetSize, out int[][] indices, out float[][] weights)
        {
            indices = new int[targetSize][];
            weights = new float[targetSize][];
            double scale = targetSize / (double)sourceSize;
            double filterScale = scale < 1.0 ? 1.0 / scale : 1.0;
            double support = Lobe * filterScale;

            for (int i = 0; i < targetSize; i++)
            {
                double center = (i + 0.5) / scale - 0.5;
                int left = (int)Math.Ceiling(center - support);
                int right = (int)Math.Floor(center + support);

                int count = 0;
                for (int j = left; j <= right; j++)
                {
                    if (j >= 0 && j < sourceSize)
                    {
                        count++;
                    }
                }

                if (count == 0)
                {
                    indices[i] = new[] { Math.Clamp((int)Math.Round(center), 0, sourceSize - 1) };
                    weights[i] = new[] { 1f };
                    continue;
                }

                var tapIndices = new int[count];
                var tapWeights = new float[count];
                double sum = 0.0;
                int at = 0;
                for (int j = left; j <= right; j++)
                {
                    if (j < 0 || j >= sourceSize)
                    {
                        continue;
                    }
                    double weight = Lanczos((j - center) / filterScale);
                    tapIndices[at] = j;
                    tapWeights[at] = (float)weight;
                    sum += weight;
                    at++;
                }

                if (Math.Abs(sum) < 1e-9)
                {
                    for (int k = 0; k < tapWeights.Length; k++)
                    {
                        tapWeights[k] = 1f / tapWeights.Length;
                    }
                }
                else
                {
                    for (int k = 0; k < tapWeights.Length; k++)
                    {
                        tapWeights[k] = (float)(tapWeights[k] / sum);
                    }
                }

                indices[i] = tapIndices;
                weights[i] = tapWeights;
            }
        }

        private static double Lanczos(double x)
        {
            if (x > -1e-9 && x < 1e-9)
            {
                return 1.0;
            }
            if (x <= -Lobe || x >= Lobe)
            {
                return 0.0;
            }
            double px = Math.PI * x;
            return Lobe * Math.Sin(px) * Math.Sin(px / Lobe) / (px * px);
        }
    }
}