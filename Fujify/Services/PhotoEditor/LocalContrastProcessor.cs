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
    /// Texture, Clarity and Structure as bands of log luminance, each put back
    /// as one gain on all three channels. Ported from GreyCard's
    /// develop/local_contrast.rs: the fine band is a guided filter's residual,
    /// Clarity is the band between the fine radius and a fortieth of the long
    /// edge, and Structure is the band above Clarity's at a twelfth.
    /// </summary>
    public static class LocalContrastProcessor
    {
        private const float MidGrey = 0.18f;
        private const float LumaFloor = 1e-6f;
        private const float TextureEpsilon = 0.05f;
        private const float ClarityEpsilon = 0.25f;
        private const float StructureEpsilon = 0.05f;
        private const float TextureGain = 1.0f;
        private const float ClarityGain = 1.5f;
        private const float StructureGain = 1.5f;
        private const float StructureKnee = 0.3f;
        private const float ClarityShadowLow = -8.0f;
        private const float ClarityShadowHigh = -5.5f;
        private const float ClarityHighlightLow = 1.5f;
        private const float ClarityHighlightHigh = 2.5f;
        private const float ClipFade = 0.75f;

        // Fujify's working space is linear sRGB (D65), so Rec.709 weights replace GreyCard's Rec.2020 ones.
        private static readonly float[] Luma = { 0.2126f, 0.7152f, 0.0722f };

        private enum Band
        {
            Texture,
            Clarity,
            Structure
        }

        public static void Apply(
            float[] rgb, int width, int height,
            float texture, float clarity, float structure,
            float clipLevel, CancellationToken ct = default)
        {
            texture = Math.Clamp(texture, -1f, 1f);
            clarity = Math.Clamp(clarity, -1f, 1f);
            structure = Math.Clamp(structure, -1f, 1f);
            if ((texture == 0f && clarity == 0f && structure == 0f) || width < 4 || height < 4)
            {
                return;
            }

            int n = width * height;
            float[] log = ArrayPool<float>.Shared.Rent(n);
            float[] slope = ArrayPool<float>.Shared.Rent(n);
            float[] scratch = ArrayPool<float>.Shared.Rent(n);
            float[] tmp = ArrayPool<float>.Shared.Rent(n);

            try
            {
                BuildLog(rgb, log, width, height, ct);

                long longEdge = Math.Max(width, height);
                int textureRadius = Math.Max(2, (int)MathF.Round(longEdge / 2000f));
                int clarityRadius = Math.Max(8, (int)MathF.Round(longEdge / 40f));
                int structureRadius = Math.Max(24, (int)MathF.Round(longEdge / 12f));

                if (texture != 0f)
                {
                    GuidedFilter(log, slope, scratch, tmp, width, height, textureRadius, TextureEpsilon, ct);
                    ApplyShift(rgb, log, slope, width, height, clipLevel, texture * TextureGain, Band.Texture, ct);
                }

                bool clarityRuns = clarity != 0f || structure != 0f;
                if (clarityRuns)
                {
                    BoxMean(log, tmp, width, height, textureRadius, ct);
                    BoxMean(log, tmp, width, height, textureRadius, ct);
                    GuidedFilter(log, slope, scratch, tmp, width, height, clarityRadius, ClarityEpsilon, ct);
                    if (clarity != 0f)
                    {
                        ApplyShift(rgb, log, slope, width, height, clipLevel, clarity * ClarityGain, Band.Clarity, ct);
                    }
                }

                if (structure != 0f)
                {
                    Array.Copy(slope, log, n);
                    GuidedFilter(log, slope, scratch, tmp, width, height, structureRadius, StructureEpsilon, ct);
                    ApplyShift(rgb, log, slope, width, height, clipLevel, structure * StructureGain, Band.Structure, ct);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(log);
                ArrayPool<float>.Shared.Return(slope);
                ArrayPool<float>.Shared.Return(scratch);
                ArrayPool<float>.Shared.Return(tmp);
            }
        }

        private static void BuildLog(float[] rgb, float[] log, int width, int height, CancellationToken ct)
        {
            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    int p = i * 3;
                    float luma = Luma[0] * rgb[p] + Luma[1] * rgb[p + 1] + Luma[2] * rgb[p + 2];
                    log[i] = MathF.Log2(MathF.Max(luma, LumaFloor) / MidGrey);
                }
            });
        }

        /// <summary>
        /// Self-guided filter (He, Sun and Tang 2010): the answer is left in
        /// <paramref name="output"/>, the local linear base of the input.
        /// </summary>
        private static void GuidedFilter(
            float[] input, float[] output, float[] slope, float[] tmp,
            int width, int height, int radius, float epsilon, CancellationToken ct)
        {
            int n = width * height;
            Array.Copy(input, output, n);
            BoxMean(output, tmp, width, height, radius, ct);

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    slope[i] = input[i] * input[i];
                }
            });
            BoxMean(slope, tmp, width, height, radius, ct);

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    float mean = output[i];
                    float sq = slope[i];
                    float variance = MathF.Max(sq - mean * mean, 0f);
                    float a = variance / (variance + epsilon);
                    slope[i] = a;
                    output[i] = mean - a * mean;
                }
            });

            BoxMean(slope, tmp, width, height, radius, ct);
            BoxMean(output, tmp, width, height, radius, ct);

            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    output[i] += slope[i] * input[i];
                }
            });
        }

        /// <summary>
        /// Mean over a (2r+1) window, clamped at the edges and divided by the
        /// count inside, as two running-sum passes.
        /// </summary>
        private static void BoxMean(float[] data, float[] tmp, int width, int height, int radius, CancellationToken ct)
        {
            int rx = Math.Min(radius, width - 1);
            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                float sum = 0f;
                for (int x = 0; x <= rx; x++)
                {
                    sum += data[row + x];
                }
                int count = rx + 1;
                for (int x = 0; x < width; x++)
                {
                    tmp[row + x] = sum / count;
                    if (x + rx + 1 < width)
                    {
                        sum += data[row + x + rx + 1];
                        count++;
                    }
                    if (x >= rx)
                    {
                        sum -= data[row + x - rx];
                        count--;
                    }
                }
            });

            int ry = Math.Min(radius, height - 1);
            int band = Math.Max(2 * ry + 1, 64);
            if (band > height)
            {
                band = height;
            }
            int bands = (height + band - 1) / band;

            Parallel.For(0, bands, new ParallelOptions { CancellationToken = ct }, bi =>
            {
                int y0 = bi * band;
                int rows = Math.Min(band, height - y0);
                var sum = new float[width];
                int top = Math.Max(0, y0 - ry);
                int bottom = Math.Min(height - 1, y0 + ry);
                for (int y = top; y <= bottom; y++)
                {
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        sum[x] += tmp[row + x];
                    }
                }

                int count = bottom - top + 1;
                for (int j = 0; j < rows; j++)
                {
                    int y = y0 + j;
                    int row = y * width;
                    float scale = 1f / count;
                    for (int x = 0; x < width; x++)
                    {
                        data[row + x] = sum[x] * scale;
                    }
                    if (j + 1 == rows)
                    {
                        break;
                    }
                    if (y + ry + 1 < height)
                    {
                        int add = (y + ry + 1) * width;
                        for (int x = 0; x < width; x++)
                        {
                            sum[x] += tmp[add + x];
                        }
                        count++;
                    }
                    if (y >= ry)
                    {
                        int sub = (y - ry) * width;
                        for (int x = 0; x < width; x++)
                        {
                            sum[x] -= tmp[sub + x];
                        }
                        count--;
                    }
                }
            });
        }

        private static void ApplyShift(
            float[] rgb, float[] upper, float[] baseArr, int width, int height,
            float clipLevel, float amount, Band band, CancellationToken ct)
        {
            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int i = row + x;
                    float u = upper[i];
                    float b = baseArr[i];
                    float shift;
                    switch (band)
                    {
                        case Band.Texture:
                            shift = (u - b);
                            break;
                        case Band.Clarity:
                            shift = MidtoneWeight(b) * (u - b);
                            break;
                        default:
                            shift = StructureBand(u, b);
                            break;
                    }

                    int p = i * 3;
                    float brightest = MathF.Max(rgb[p], MathF.Max(rgb[p + 1], rgb[p + 2]));
                    float fade = ClipFadeAt(brightest, clipLevel);
                    float gain = MathF.Pow(2f, fade * amount * shift);
                    if (!float.IsFinite(gain))
                    {
                        continue;
                    }
                    rgb[p] *= gain;
                    rgb[p + 1] *= gain;
                    rgb[p + 2] *= gain;
                }
            });
        }

        private static float MidtoneWeight(float stops) =>
            Smoothstep(ClarityShadowLow, ClarityShadowHigh, stops) *
            (1f - Smoothstep(ClarityHighlightLow, ClarityHighlightHigh, stops));

        private static float StructureBand(float top, float baseStops)
        {
            float x = MidtoneWeight(baseStops) * (top - baseStops);
            float t = Math.Clamp(x / StructureKnee, -9f, 9f);
            return StructureKnee * MathF.Tanh(t);
        }

        private static float ClipFadeAt(float brightest, float clipLevel)
        {
            if (!float.IsFinite(clipLevel))
            {
                return 1f;
            }
            return 1f - Smoothstep(clipLevel * ClipFade, clipLevel, brightest);
        }

        private static float Smoothstep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}