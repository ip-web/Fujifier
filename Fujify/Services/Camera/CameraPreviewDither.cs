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
using System.Runtime.CompilerServices;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Deterministic 8x8 ordered dither for the camera viewfinder's 8-bit output.
    /// The threshold is a fixed function of the pixel position (no per-frame seed),
    /// so repeated frames are byte-identical. It is only applied at a preview
    /// quantisation boundary; capture, the composite cube and the editor are not
    /// touched. The same Bayer threshold is emitted as GLSL (<see cref="GlslHelpers"/>)
    /// and used by the Android viewfinder's passes, with gl_FragCoord.y counted
    /// from the bottom so callers pairing it with a top-down byte buffer should
    /// pass <c>height - 1 - y</c>.
    /// </summary>
    public static class CameraPreviewDither
    {
        public const int TileSize = 8;
        private const int TileArea = TileSize * TileSize;

        /// <summary>
        /// GLSL ES 1.00 helpers implementing the same 8x8 Bayer index as
        /// <see cref="BayerIndex"/>. Append to a fragment shader and call
        /// <c>previewDither(gl_FragCoord.xy)</c>: the result is in (0,1) and is
        /// converted to the same final-byte rounding with
        /// <c>(threshold - 0.5) / 255.0</c> added before the 8-bit write.
        /// </summary>
        public const string GlslHelpers =
            "float previewDitherB2(float x, float y) {\n" +
            "    return mod(2.0 * mod(x, 2.0) + 3.0 * mod(y, 2.0), 4.0);\n" +
            "}\n" +
            "float previewDitherB4(float x, float y) {\n" +
            "    float x4 = mod(x, 4.0);\n" +
            "    float y4 = mod(y, 4.0);\n" +
            "    return 4.0 * previewDitherB2(x4, y4) + previewDitherB2(floor(x4 * 0.5), floor(y4 * 0.5));\n" +
            "}\n" +
            "float previewDitherB8(float x, float y) {\n" +
            "    float x8 = mod(x, 8.0);\n" +
            "    float y8 = mod(y, 8.0);\n" +
            "    return 4.0 * previewDitherB4(x8, y8) + previewDitherB2(floor(x8 * 0.25), floor(y8 * 0.25));\n" +
            "}\n" +
            "float previewDither(vec2 p) {\n" +
            "    vec2 q = floor(p);\n" +
            "    return (previewDitherB8(q.x, q.y) + 0.5) / 64.0;\n" +
            "}\n";

        /// <summary>The 0..63 Bayer index for a pixel position (negative-safe).</summary>
        public static int BayerIndex(int x, int y)
        {
            int bx = ((x % TileSize) + TileSize) % TileSize;
            int by = ((y % TileSize) + TileSize) % TileSize;
            static int B2(int xx, int yy) => (2 * (xx & 1) + 3 * (yy & 1)) % 4;
            int low = 4 * B2(bx, by) + B2(bx / 2, by / 2);
            return 4 * low + B2(bx / 4, by / 4);
        }

        /// <summary>Threshold in (0,1) for this pixel; mean 0.5 over the 8x8 tile.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Threshold(int x, int y) =>
            (BayerIndex(x, y) + 0.5f) / TileArea;

        /// <summary>
        /// Ordered-dither rounding: floor(v*255 + threshold), clamped to a byte.
        /// It differs from round(v*255) by at most one level, is exact when
        /// v*255 is an integer, and has an unbiased mean over the tile.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte Quantize(float value, float threshold)
        {
            float scaled = Math.Clamp(value, 0f, 1f) * 255f;
            return (byte)Math.Clamp((int)MathF.Floor(scaled + threshold), 0, 255);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte Quantize(float value, int x, int y) => Quantize(value, Threshold(x, y));
    }
}
