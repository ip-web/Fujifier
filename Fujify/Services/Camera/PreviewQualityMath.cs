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

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Pure viewfinder sizing rules for the persisted <c>Camera.PreviewQuality</c> setting.
    /// The quality levels only ever shrink the preview stream or frame; they never touch the
    /// still/RAW capture path, so a level change cannot alter saved pixels.
    /// </summary>
    public static class PreviewQualityMath
    {
        /// <summary>Long-edge cap, in pixels, applied to CPU preview frames on "Balanced".</summary>
        public const int BalancedLongEdge = 384;

        /// <summary>Long-edge cap, in pixels, applied to CPU preview frames on "Performance".</summary>
        public const int PerformanceLongEdge = 256;

        /// <summary>
        /// Maps a quality level to the long-edge cap used for CPU (non-GPU) preview frames.
        /// "Auto" and "High" keep the platform stream as-is, so they report <c>false</c>.
        /// </summary>
        public static bool TryGetLongEdgeCap(string? quality, out int longEdgeCap)
        {
            switch (CameraSettings.NormalizePreviewQuality(quality))
            {
                case "Balanced":
                    longEdgeCap = BalancedLongEdge;
                    return true;
                case "Performance":
                    longEdgeCap = PerformanceLongEdge;
                    return true;
                default:
                    longEdgeCap = 0;
                    return false;
            }
        }

        /// <summary>
        /// Computes the frame size a CPU preview should grade for the requested quality.
        /// Returns the source size unchanged for "Auto"/"High", for invalid input and whenever
        /// the source already fits the cap (never upscales). The result preserves the source
        /// aspect ratio within one pixel and always has even width and height.
        /// </summary>
        public static (int Width, int Height) TargetSize(int width, int height, string? quality)
        {
            if (width <= 0 || height <= 0) return (Math.Max(1, width), Math.Max(1, height));

            if (!TryGetLongEdgeCap(quality, out int cap)) return (width, height);

            int longEdge = Math.Max(width, height);
            if (longEdge <= cap) return (width, height);

            double scale = (double)cap / longEdge;
            int dstW = EvenDim((int)Math.Round(width * scale, MidpointRounding.AwayFromZero));
            int dstH = EvenDim((int)Math.Round(height * scale, MidpointRounding.AwayFromZero));

            // Rounding must never grow the frame (guards the "no upscale" contract).
            if (dstW >= width && dstH >= height) return (width, height);
            return (Math.Min(dstW, width), Math.Min(dstH, height));
        }

        /// <summary>
        /// Nearest-neighbour BGRA decimation into <paramref name="dst"/>. Preview-only: the
        /// alpha channel is written opaque, matching the platform viewfinder upload contract.
        /// </summary>
        public static void DecimateBgra(
            byte[] src, int srcWidth, int srcHeight,
            byte[] dst, int dstWidth, int dstHeight)
        {
            if (src == null || dst == null) return;
            if (srcWidth <= 0 || srcHeight <= 0 || dstWidth <= 0 || dstHeight <= 0) return;
            if (dstWidth > srcWidth || dstHeight > srcHeight) return;
            if (src.Length < srcWidth * srcHeight * 4 || dst.Length < dstWidth * dstHeight * 4) return;

            for (int dy = 0; dy < dstHeight; dy++)
            {
                // Sample the centre of the destination texel so the result is not biased to the top-left.
                int sy = (int)(((long)dy * 2 + 1) * srcHeight / ((long)dstHeight * 2));
                if (sy >= srcHeight) sy = srcHeight - 1;

                int srcRow = sy * srcWidth * 4;
                int dstRow = dy * dstWidth * 4;
                for (int dx = 0; dx < dstWidth; dx++)
                {
                    int sx = (int)(((long)dx * 2 + 1) * srcWidth / ((long)dstWidth * 2));
                    if (sx >= srcWidth) sx = srcWidth - 1;

                    int sOff = srcRow + sx * 4;
                    int dOff = dstRow + dx * 4;
                    dst[dOff] = src[sOff];
                    dst[dOff + 1] = src[sOff + 1];
                    dst[dOff + 2] = src[sOff + 2];
                    dst[dOff + 3] = 255;
                }
            }
        }

        private static int EvenDim(int value)
        {
            int even = value - (value & 1);
            return Math.Max(2, even);
        }
    }
}