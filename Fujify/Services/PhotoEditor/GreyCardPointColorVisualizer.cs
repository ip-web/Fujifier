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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// S46: the Point Color range preview on the GreyCard preview, as
    /// Fujify's old engine draws it: the selected target's weight
    /// multiplies each pixel's Oklab chroma, so the colors in range keep
    /// theirs and the rest go grey at their own lightness. Display only:
    /// the export never visualizes, and the mask overlay composites after
    /// this. The native stage carries no preview-only field.
    /// </summary>
    public static class GreyCardPointColorVisualizer
    {
        public static void Apply(
            byte[] bgra, int width, int height, PointColorTarget target)
        {
            ArgumentNullException.ThrowIfNull(bgra);
            ArgumentNullException.ThrowIfNull(target);
            if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            {
                return;
            }
            var compiled = new OkLabColorMath.CompiledPointTarget(target);
            Parallel.For(0, height, y =>
            {
                int row = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int o = row + x * 4;
                    float b = bgra[o] / 255f;
                    float g = bgra[o + 1] / 255f;
                    float r = bgra[o + 2] / 255f;
                    OkLabColorMath.LinearSrgbToOklab(
                        FLog2ColorPipeline.SrgbToLinearChannel(r),
                        FLog2ColorPipeline.SrgbToLinearChannel(g),
                        FLog2ColorPipeline.SrgbToLinearChannel(b),
                        out float l, out float a, out float bb);
                    float chroma = MathF.Sqrt(a * a + bb * bb);
                    float hue = chroma > 1e-6f ? MathF.Atan2(bb, a) : 0f;
                    float weight = compiled.ComputeWeight(l, chroma, hue);
                    if (weight >= 1f)
                    {
                        continue;
                    }
                    chroma *= weight;
                    OkLabColorMath.OklabToLinearSrgb(
                        l, chroma * MathF.Cos(hue), chroma * MathF.Sin(hue),
                        out float lr, out float lg, out float lb);
                    bgra[o] = ChannelByte(lb);
                    bgra[o + 1] = ChannelByte(lg);
                    bgra[o + 2] = ChannelByte(lr);
                }
            });
        }

        private static byte ChannelByte(float linear)
        {
            float srgb = FLog2ColorPipeline.LinearToSrgbChannel(
                Math.Clamp(linear, 0f, 1f));
            return (byte)Math.Clamp((int)MathF.Round(srgb * 255f), 0, 255);
        }
    }
}