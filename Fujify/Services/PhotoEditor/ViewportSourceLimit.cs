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
using System.Threading.Tasks;
using static Fujify.Services.PhotoEditor.GreyCardNative;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Stage 5: the adapter is the source limit. The old mobile-only caps
    /// (26 MP integrated, 80 MP other) sent a large source to the CPU
    /// develop before the GPU ever saw it; instead a developed source past
    /// the adapter's 2D texture side is reduced proportionally, preserving
    /// aspect and never upscaling, and the GPU still draws it. The native
    /// renderer reduces a too-large upload itself with the same whole-factor
    /// rule, so doing it here produces the same texture earlier: the f32
    /// source, its upload copy and the source cache stay within the device.
    ///
    /// The only source refusal left is an adapter whose 2D texture side is
    /// below the viewport's own 2048 minimum (the native plan refuses that
    /// adapter too).
    /// </summary>
    internal static class ViewportSourceLimit
    {
        /// <summary>The smallest 2D texture side the native viewport can run
        /// on; the same floor `gc_viewport_plan` applies.</summary>
        internal const uint MinimumTextureSide = 2048;

        /// <summary>Why the adapter cannot hold the viewport's source
        /// textures, or null when it can. A source larger than the side is
        /// not a refusal: it is reduced (see
        /// <see cref="ReduceToTextureSide"/>).</summary>
        internal static string? Rejection(GreyCardViewportAdapter? adapter)
        {
            if (adapter == null || !adapter.Present)
            {
                return "no GPU adapter";
            }
            if (adapter.MaxTexture2d < MinimumTextureSide)
            {
                return string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"the adapter's 2D texture side ({adapter.MaxTexture2d}) is below the viewport's {MinimumTextureSide} minimum");
            }
            return null;
        }

        /// <summary>The smallest whole reduction factor that brings the
        /// source within <paramref name="maxTextureSide"/> a side: 1 when it
        /// already fits. The native renderer's own reduce uses this rule, so
        /// the reduced picture is the one it would upload anyway.</summary>
        internal static int ReductionFactor(int width, int height, uint maxTextureSide)
        {
            long longSide = Math.Max(Math.Max(0, width), Math.Max(0, height));
            long most = Math.Max(1, (long)maxTextureSide);
            if (longSide <= most)
            {
                return 1;
            }
            long factor = (longSide + most - 1) / most;
            while (factor > 1 && (longSide + factor - 1) / factor > most)
            {
                factor++;
            }
            return (int)factor;
        }

        /// <summary>The source's size reduced to the adapter's texture side,
        /// rounded up per side as the native reduce does (the last texel
        /// stands for the pixels left over). Never upscales.</summary>
        internal static (int Width, int Height) ReducedSize(
            int width, int height, uint maxTextureSide)
        {
            int factor = ReductionFactor(width, height, maxTextureSide);
            // Long arithmetic: width + factor - 1 overflows int for a huge
            // source and factor, while the quotient always fits int.
            long w = Math.Max(0, width);
            long h = Math.Max(0, height);
            return (
                (int)Math.Max(1, (w + factor - 1) / factor),
                (int)Math.Max(1, (h + factor - 1) / factor));
        }

        /// <summary>The source reduced to the adapter's texture side, or
        /// null when it already fits (the caller keeps its array). Each texel
        /// is the mean of the square of pixels it stands for, a box the picture
        /// edge cuts padded with the edge pixel, exactly as the native
        /// reduce samples it.</summary>
        internal static float[]? ReduceToTextureSide(
            float[] rgb, int width, int height, uint maxTextureSide,
            out int reducedWidth, out int reducedHeight)
        {
            reducedWidth = Math.Max(1, width);
            reducedHeight = Math.Max(1, height);
            if (rgb == null || width <= 0 || height <= 0)
            {
                return null;
            }
            // A managed array is at most int.MaxValue long, so a source whose
            // pixel count is past that cannot be one: the product is compared
            // in long to keep width * height * 3 from overflowing.
            long pixels = (long)width * height;
            if (pixels > int.MaxValue / 3 || rgb.Length < pixels * 3)
            {
                return null;
            }
            int factor = ReductionFactor(width, height, maxTextureSide);
            if (factor <= 1)
            {
                return null;
            }
            (int w, int h) = ReducedSize(width, height, maxTextureSide);
            long outputLength = (long)w * h * 3;
            if (outputLength > int.MaxValue)
            {
                // Cannot be represented by a managed array; the caller keeps
                // its source rather than failing.
                return null;
            }
            var output = new float[(int)outputLength];
            // The box's mean divisor in float: factor * factor overflows int
            // for a factor past 46340.
            float inverse = 1f / ((long)factor * factor);
            Parallel.For(0, h, row =>
            {
                int y0 = row * factor;
                for (int column = 0; column < w; column++)
                {
                    int x0 = column * factor;
                    float r = 0, g = 0, b = 0;
                    for (int dy = 0; dy < factor; dy++)
                    {
                        int y = Math.Min(y0 + dy, height - 1);
                        int line = y * width;
                        for (int dx = 0; dx < factor; dx++)
                        {
                            int x = Math.Min(x0 + dx, width - 1);
                            int index = (line + x) * 3;
                            r += rgb[index];
                            g += rgb[index + 1];
                            b += rgb[index + 2];
                        }
                    }
                    int target = (row * w + column) * 3;
                    output[target] = r * inverse;
                    output[target + 1] = g * inverse;
                    output[target + 2] = b * inverse;
                }
            });
            reducedWidth = w;
            reducedHeight = h;
            return output;
        }
    }
}
