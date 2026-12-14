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
    /// Packs a 3D LUT cube into the tiled atlas the camera viewfinder samples:
    /// one n x n tile per blue slice, laid out in a ceil(sqrt(n))-column grid.
    /// <see cref="Pack"/> takes the native .cube order ((b*n+g)*n+r)*3 used by
    /// the official LUT files and the Fotufilm/Spektrafilm composers;
    /// <see cref="PackCompositeRedMajor"/> takes the Fujifier composite bake's
    /// legacy red-major order ((r*n+g)*n+b)*3. Both write the atlas the same way
    /// because the GL sampler reads tile slice = blue, tile x = red, tile y =
    /// green. Half-float and 8-bit copies are produced together; the view uploads
    /// whichever the device supports.
    /// </summary>
    public static class PreviewLutAtlasPacker
    {
        public readonly record struct Atlas(
            int Dimension,
            int Columns,
            int Rows,
            int Width,
            int Height,
            ushort[] HalfRgba,
            byte[] ByteRgba);

        /// <summary>
        /// Packs the first <paramref name="dimension"/>^3 * 3 floats of a
        /// blue-major cube. Values are clamped to [0,1]; the 8-bit copy rounds
        /// half up like the shader bake.
        /// </summary>
        public static Atlas Pack(float[] rgbCube, int dimension) =>
            PackCore(rgbCube, dimension, redMajor: false);

        /// <summary>
        /// Packs the Fujifier composite cube, whose bake writes red-major
        /// ((r*n+g)*n+b)*3. The atlas content is identical to
        /// <see cref="Pack"/> on the blue-major reorder of the same cube.
        /// </summary>
        public static Atlas PackCompositeRedMajor(float[] rgbCube, int dimension) =>
            PackCore(rgbCube, dimension, redMajor: true);

        private static Atlas PackCore(float[] rgbCube, int dimension, bool redMajor)
        {
            if (dimension < 2) throw new ArgumentOutOfRangeException(nameof(dimension));
            int needed = dimension * dimension * dimension * 3;
            if (rgbCube == null || rgbCube.Length < needed)
            {
                throw new ArgumentException(
                    $"A {dimension}^3 cube needs {needed} floats.", nameof(rgbCube));
            }

            var (columns, rows, width, height) = Layout(dimension);
            ushort[] halfRgba = new ushort[width * height * 4];
            byte[] byteRgba = new byte[width * height * 4];
            ushort oneHalf = BitConverter.HalfToUInt16Bits((Half)1f);

            for (int b = 0; b < dimension; b++)
            {
                int row = b / columns;
                int col = b - row * columns;
                for (int g = 0; g < dimension; g++)
                {
                    for (int r = 0; r < dimension; r++)
                    {
                        // The atlas tile (slice=b, x=r, y=g) is what the uLutDim
                        // shader reads, so fetch the entry for input (r,g,b) from
                        // whichever layout the producer uses. A blue-major source
                        // fetched red-major (or vice versa) transposes red and blue.
                        int srcIdx = redMajor
                            ? ((r * dimension + g) * dimension + b) * 3
                            : ((b * dimension + g) * dimension + r) * 3;
                        int dstX = col * dimension + r;
                        int dstY = row * dimension + g;
                        int dstIdx = (dstY * width + dstX) * 4;

                        float cr = Math.Clamp(rgbCube[srcIdx], 0f, 1f);
                        float cg = Math.Clamp(rgbCube[srcIdx + 1], 0f, 1f);
                        float cb = Math.Clamp(rgbCube[srcIdx + 2], 0f, 1f);

                        halfRgba[dstIdx] = BitConverter.HalfToUInt16Bits((Half)cr);
                        halfRgba[dstIdx + 1] = BitConverter.HalfToUInt16Bits((Half)cg);
                        halfRgba[dstIdx + 2] = BitConverter.HalfToUInt16Bits((Half)cb);
                        halfRgba[dstIdx + 3] = oneHalf;

                        byteRgba[dstIdx] = ToByte(cr);
                        byteRgba[dstIdx + 1] = ToByte(cg);
                        byteRgba[dstIdx + 2] = ToByte(cb);
                        byteRgba[dstIdx + 3] = 255;
                    }
                }
            }

            return new Atlas(dimension, columns, rows, width, height, halfRgba, byteRgba);
        }

        /// <summary>The identity ramp; the viewfinder's atlas before the first push.</summary>
        public static Atlas Identity(int dimension)
        {
            if (dimension < 2) throw new ArgumentOutOfRangeException(nameof(dimension));
            var (columns, rows, width, height) = Layout(dimension);
            ushort[] halfRgba = new ushort[width * height * 4];
            byte[] byteRgba = new byte[width * height * 4];
            ushort oneHalf = BitConverter.HalfToUInt16Bits((Half)1f);
            float scale = 1f / (dimension - 1);

            for (int b = 0; b < dimension; b++)
            {
                int row = b / columns;
                int col = b - row * columns;
                float bf = b * scale;
                ushort bh = BitConverter.HalfToUInt16Bits((Half)bf);
                byte bb = (byte)Math.Round(bf * 255f);
                for (int g = 0; g < dimension; g++)
                {
                    float gf = g * scale;
                    ushort gh = BitConverter.HalfToUInt16Bits((Half)gf);
                    byte gb = (byte)Math.Round(gf * 255f);
                    for (int r = 0; r < dimension; r++)
                    {
                        float rf = r * scale;
                        int dstX = col * dimension + r;
                        int dstY = row * dimension + g;
                        int dstIdx = (dstY * width + dstX) * 4;

                        halfRgba[dstIdx] = BitConverter.HalfToUInt16Bits((Half)rf);
                        halfRgba[dstIdx + 1] = gh;
                        halfRgba[dstIdx + 2] = bh;
                        halfRgba[dstIdx + 3] = oneHalf;

                        byteRgba[dstIdx] = (byte)Math.Round(rf * 255f);
                        byteRgba[dstIdx + 1] = gb;
                        byteRgba[dstIdx + 2] = bb;
                        byteRgba[dstIdx + 3] = 255;
                    }
                }
            }

            return new Atlas(dimension, columns, rows, width, height, halfRgba, byteRgba);
        }

        public static (int Columns, int Rows, int Width, int Height) Layout(int dimension)
        {
            int columns = (int)Math.Ceiling(Math.Sqrt(dimension));
            int rows = (dimension + columns - 1) / columns;
            return (columns, rows, columns * dimension, rows * dimension);
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);
    }
}