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

namespace Fujify.Services.Camera
{
    // Local Laplacian Highlights/Shadows, reimplemented in C# from the public
    // math of Paris/Hasinoff/Kautz 2011 (MIT) and Aubry et al. 2014 (fast local
    // Laplacian). The display-domain operator mirrors the algorithm shape of
    // Photon Camera's GREEN ShadowsHighlightsShader.kt / ToneBaseGl.kt
    // (Apache-2.0, pin v1.29.2.3): log2 luminance, three box base levels,
    // 1x1 image statistics, joint-bilateral base upsample, knee remap and band
    // fill, then a ratio gain on RGB. It is an independent translation; no
    // upstream Kotlin/GLSL text is copied. The Android GLSL viewfinder injects
    // these same constants so the CPU capture pass and the live preview cannot
    // drift.
    public static class CameraLocalTone
    {
        public const float Flare = 1f / 4096f;
        public const int LevelCount = 3;

        // ES2 stores the pyramid levels as two RGBA8 channels holding a 16-bit
        // fixed-point value over this level range (16 stops). The CPU capture
        // path keeps floats; the GL parity mirror quantizes the same way.
        public const float LevelMin = -16f;
        public const float LevelRange = 16f;
        public const int StatsGrid = 32;
        public const float ActiveThreshold = 0.05f;

        // Highlight knee reaches up from the bright end; shadows reach down.
        // Tuned for display-domain sRGB luminance (black ~ log2 0, mid ~ -1,
        // white ~ 0), not for scene-linear values.
        public const float ShadowKnee = -2.2f;
        public const float ShadowWidth = 1.8f;
        public const float HighlightKnee = -1.1f;
        public const float HighlightWidth = 1.2f;
        public const float ShadowScale = 0.9f;
        public const float HighlightScale = 0.6f;

        // Band fill is the local (neighbourhood) part: deviations darker than
        // the coarser base are lifted, gated to pixels that are themselves dark.
        public const float BandSigma1 = 0.4f;
        public const float BandSigma2 = 0.7f;
        public const float BandAmountScale = 0.35f;
        public const float FillGateLow = -6f;
        public const float FillGateHigh = -3.5f;
        public const float BlackLevel = -8f;
        public const float BlackFade = 2f;

        // Joint-bilateral upsample range (log2 stops) and the weight floor that
        // keeps the filter defined on perfectly flat patches.
        public const float UpsampleRange = 0.5f;
        public const float UpsampleFloor = 0.001f;

        public const float ReferenceHigh = -0.1f;
        public const float BlackFloor = -4f;
        public const float MinGain = 0.0625f;
        public const float MaxGain = 16f;

        public static bool IsActive(float highlights, float shadows) =>
            MathF.Abs(highlights) >= ActiveThreshold || MathF.Abs(shadows) >= ActiveThreshold;

        public static (int Width, int Height) LevelSize(int width, int height, int index)
        {
            int divisor = 1 << (index + 1);
            return (Math.Max(1, width / divisor), Math.Max(1, height / divisor));
        }

        // rgb is interleaved display RGB in [0..1]; adjusted in place. The same
        // routine runs at preview working resolution and at full capture res.
        public static void ApplyToRgb(float[] rgb, int width, int height, float highlights, float shadows)
        {
            if (rgb == null || width <= 0 || height <= 0 || rgb.Length < width * height * 3)
            {
                return;
            }
            float h = Math.Clamp(highlights / 100f, -1f, 1f);
            float s = Math.Clamp(shadows / 100f, -1f, 1f);
            if (!IsActive(highlights, shadows))
            {
                return;
            }

            int pixels = width * height;
            var (b1W, b1H) = LevelSize(width, height, 0);
            var (b2W, b2H) = LevelSize(width, height, 1);
            var (b3W, b3H) = LevelSize(width, height, 2);
            float[] luma = ArrayPool<float>.Shared.Rent(pixels);
            float[] b1 = ArrayPool<float>.Shared.Rent(b1W * b1H);
            float[] b2 = ArrayPool<float>.Shared.Rent(b2W * b2H);
            float[] b3 = ArrayPool<float>.Shared.Rent(b3W * b3H);
            try
            {
            Parallel.For(0, height, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int o = (row + x) * 3;
                    luma[row + x] = MathF.Log2(Flare +
                        0.2126f * rgb[o] + 0.7152f * rgb[o + 1] + 0.0722f * rgb[o + 2]);
                }
            });

            Downsample(luma, width, height, b1, b1W, b1H);
            Downsample(b1, b1W, b1H, b2, b2W, b2H);
            Downsample(b2, b2W, b2H, b3, b3W, b3H);
            Stats stats = ComputeStats(b3, b3W, b3H);

            float shift = stats.Valid ? MathF.Min(stats.High - ReferenceHigh, 0f) : 0f;
            float highlightKnee = HighlightKnee + shift;
            float shadowKnee = ShadowKnee + shift;
            float blackLevel = stats.Valid ? Math.Clamp(stats.Low, BlackLevel, BlackFloor) : BlackLevel;
            float fillLow = FillGateLow + shift;
            float fillHigh = FillGateHigh + shift;

            Parallel.For(0, height, y =>
            {
                float v = (y + 0.5f) / height;
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int idx = row + x;
                    int o = idx * 3;
                    float lr = rgb[o], lg = rgb[o + 1], lb = rgb[o + 2];
                    float luminance = 0.2126f * lr + 0.7152f * lg + 0.0722f * lb;
                    if (luminance <= 0f)
                    {
                        continue;
                    }

                    float u = (x + 0.5f) / width;
                    float level = luma[idx];
                    float base1 = JointSample(b1, b1W, b1H, u, v, level);
                    float base2 = JointSample(b2, b2W, b2H, u, v, level);
                    float base3 = JointSample(b3, b3W, b3H, u, v, level);

                    float blackGate = SmoothStep(blackLevel, blackLevel + BlackFade, level);
                    float shadowGate = s > 0f ? blackGate : 1f;
                    float fillGate = SmoothStep(fillLow, fillHigh, level);

                    float local = Band(base1 - base2, s * fillGate * BandAmountScale, BandSigma1)
                        + Band(base2 - base3, s * fillGate * BandAmountScale, BandSigma2);
                    float tonal =
                        HighlightScale * h * Knee(level - highlightKnee, HighlightWidth)
                        + ShadowScale * s * shadowGate * Knee(shadowKnee - level, ShadowWidth);

                    float adjusted = MathF.Pow(2f, level + tonal + local) - Flare;
                    float gain = Math.Clamp(adjusted / luminance, MinGain, MaxGain);
                    rgb[o] = Math.Clamp(lr * gain, 0f, 1f);
                    rgb[o + 1] = Math.Clamp(lg * gain, 0f, 1f);
                    rgb[o + 2] = Math.Clamp(lb * gain, 0f, 1f);
                }
            });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(luma);
                ArrayPool<float>.Shared.Return(b1);
                ArrayPool<float>.Shared.Return(b2);
                ArrayPool<float>.Shared.Return(b3);
            }
        }

        internal readonly struct Stats
        {
            public readonly float Low, High, Mean;
            public readonly bool Valid;

            public Stats(float low, float high, float mean)
            {
                Low = low;
                High = high;
                Mean = mean;
                Valid = high > low && high > -11f;
            }
        }

        // 2x2 box reduction; the GL path performs the same four bilinear taps.
        private static void Downsample(float[] src, int sw, int sh, float[] dst, int dw, int dh)
        {
            Parallel.For(0, dh, y =>
            {
                float v = (y + 0.5f) / dh;
                for (int x = 0; x < dw; x++)
                {
                    float u = (x + 0.5f) / dw;
                    float hx = 0.5f / sw;
                    float hy = 0.5f / sh;
                    float sum =
                        SampleBilinear(src, sw, sh, u - hx, v - hy) +
                        SampleBilinear(src, sw, sh, u + hx, v - hy) +
                        SampleBilinear(src, sw, sh, u - hx, v + hy) +
                        SampleBilinear(src, sw, sh, u + hx, v + hy);
                    dst[y * dw + x] = sum * 0.25f;
                }
            });
        }

        private static Stats ComputeStats(float[] plane, int w, int h)
        {
            float low = 1e9f, high = -1e9f, sum = 0f;
            for (int y = 0; y < StatsGrid; y++)
            {
                for (int x = 0; x < StatsGrid; x++)
                {
                    float value = SampleBilinear(plane, w, h,
                        (x + 0.5f) / StatsGrid, (y + 0.5f) / StatsGrid);
                    low = MathF.Min(low, value);
                    high = MathF.Max(high, value);
                    sum += value;
                }
            }
            return new Stats(low, high, sum / (StatsGrid * StatsGrid));
        }

        private static float SampleBilinear(float[] plane, int w, int h, float u, float v)
        {
            u = Math.Clamp(u, 0f, 1f);
            v = Math.Clamp(v, 0f, 1f);
            float x = u * w - 0.5f;
            float y = v * h - 0.5f;
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            if (x0 < 0) { x0 = 0; fx = 0f; }
            else if (x0 >= w - 1) { x0 = w - 1; fx = 0f; }
            if (y0 < 0) { y0 = 0; fy = 0f; }
            else if (y0 >= h - 1) { y0 = h - 1; fy = 0f; }
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float top = plane[y0 * w + x0] * (1f - fx) + plane[y0 * w + x1] * fx;
            float bot = plane[y1 * w + x0] * (1f - fx) + plane[y1 * w + x1] * fx;
            return top * (1f - fy) + bot * fy;
        }

        // 4-tap range-weighted upsample: only coarse texels on the pixel's own
        // side of a strong edge keep weight, so bases (and bands derived from
        // them) do not mix across the silhouette.
        private static float JointSample(float[] plane, int w, int h, float u, float v, float level)
        {
            float px = Math.Clamp(u, 0f, 1f) * w - 0.5f;
            float py = Math.Clamp(v, 0f, 1f) * h - 0.5f;
            float cellX = MathF.Floor(px);
            float cellY = MathF.Floor(py);
            float fx = px - cellX;
            float fy = py - cellY;
            int x0 = Math.Clamp((int)cellX, 0, w - 1);
            int y0 = Math.Clamp((int)cellY, 0, h - 1);
            int x1 = Math.Min(x0 + 1, w - 1);
            int y1 = Math.Min(y0 + 1, h - 1);
            float b00 = plane[y0 * w + x0];
            float b10 = plane[y0 * w + x1];
            float b01 = plane[y1 * w + x0];
            float b11 = plane[y1 * w + x1];
            float w00 = (1f - fx) * (1f - fy) * RangeWeight(b00, level);
            float w10 = fx * (1f - fy) * RangeWeight(b10, level);
            float w01 = (1f - fx) * fy * RangeWeight(b01, level);
            float w11 = fx * fy * RangeWeight(b11, level);
            float sum = w00 + w10 + w01 + w11;
            if (sum <= 1e-8f)
            {
                return level;
            }
            return (b00 * w00 + b10 * w10 + b01 * w01 + b11 * w11) / sum;
        }

        private static float RangeWeight(float baseValue, float level)
        {
            float d = (baseValue - level) / UpsampleRange;
            return MathF.Exp(-0.5f * d * d) + UpsampleFloor;
        }

        private static float Knee(float distance, float width) =>
            width * (1f - MathF.Exp(-MathF.Max(distance, 0f) / width));

        private static float Band(float band, float amount, float sigma)
        {
            float magnitude = MathF.Max(-band, 0f);
            return amount * magnitude * magnitude / (magnitude + sigma);
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}