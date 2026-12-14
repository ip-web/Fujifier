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
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The viewfinder atlas packer: an n^3 cube becomes an n-tile-per-blue-slice
    /// atlas the uLutDim shader samples. Pins the 65^3 blue-major layout used by
    /// the Fotufilm/Spektrafilm previews, the red-major Fujifier composite layout,
    /// and that the shared CPU sampler agrees with the atlas at lattice points.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class PreviewLutAtlasPackerTests
    {
        [Theory]
        [InlineData(33, 6, 6, 198, 198)]
        [InlineData(65, 9, 8, 585, 520)]
        public void LayoutTilesEachBlueSliceInASquareGrid(
            int dimension, int columns, int rows, int width, int height)
        {
            var layout = PreviewLutAtlasPacker.Layout(dimension);
            Assert.Equal((columns, rows, width, height), layout);
        }

        [Fact]
        public void PacksSixtyFiveCubesAtTheExpectedAtlasOffsets()
        {
            const int n = 65;
            var rgb = new float[n * n * n * 3];
            // Deliberately out-of-range on both ends to pin the clamp.
            for (int i = 0; i < rgb.Length; i++)
            {
                rgb[i] = ((i * 37) % 101) / 100f * 1.4f - 0.2f;
            }

            var atlas = PreviewLutAtlasPacker.Pack(rgb, n);
            Assert.Equal(n, atlas.Dimension);
            Assert.Equal(9, atlas.Columns);
            Assert.Equal(8, atlas.Rows);
            Assert.Equal(585, atlas.Width);
            Assert.Equal(520, atlas.Height);
            Assert.Equal(atlas.Width * atlas.Height * 4, atlas.ByteRgba.Length);
            Assert.Equal(atlas.Width * atlas.Height * 4, atlas.HalfRgba.Length);

            for (int b = 0; b < n; b++)
            {
                int row = b / atlas.Columns;
                int col = b - row * atlas.Columns;
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int srcIdx = ((b * n + g) * n + r) * 3;
                        int dstX = col * n + r;
                        int dstY = row * n + g;
                        int dstIdx = (dstY * atlas.Width + dstX) * 4;

                        for (int channel = 0; channel < 3; channel++)
                        {
                            float clamped = Math.Clamp(rgb[srcIdx + channel], 0f, 1f);
                            Assert.Equal(
                                (byte)Math.Clamp((int)(clamped * 255f + 0.5f), 0, 255),
                                atlas.ByteRgba[dstIdx + channel]);
                            Assert.Equal(
                                BitConverter.HalfToUInt16Bits((Half)clamped),
                                atlas.HalfRgba[dstIdx + channel]);
                        }
                        Assert.Equal(255, atlas.ByteRgba[dstIdx + 3]);
                        Assert.Equal(BitConverter.HalfToUInt16Bits((Half)1f), atlas.HalfRgba[dstIdx + 3]);
                    }
                }
            }
        }

        /// <summary>
        /// The Fujifier composite bake writes red-major; packing it through
        /// <see cref="PreviewLutAtlasPacker.PackCompositeRedMajor"/> must produce
        /// exactly the atlas <see cref="PreviewLutAtlasPacker.Pack"/> produces for
        /// the blue-major reorder of the same values, so the GPU sees one mapping.
        /// </summary>
        [Fact]
        public void RedMajorCompositePacksIdenticallyToTheBlueMajorReorder()
        {
            const int n = 33;
            var blueMajor = new float[n * n * n * 3];
            var redMajor = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                float fr = r / (float)(n - 1);
                float fg = g / (float)(n - 1);
                float fb = b / (float)(n - 1);
                int blueIdx = ((b * n + g) * n + r) * 3;
                int redIdx = ((r * n + g) * n + b) * 3;
                blueMajor[blueIdx] = fr * fr;
                blueMajor[blueIdx + 1] = fg * MathF.Sqrt(fg);
                blueMajor[blueIdx + 2] = 1f - fb;
                redMajor[redIdx] = blueMajor[blueIdx];
                redMajor[redIdx + 1] = blueMajor[blueIdx + 1];
                redMajor[redIdx + 2] = blueMajor[blueIdx + 2];
            }

            var fromBlue = PreviewLutAtlasPacker.Pack(blueMajor, n);
            var fromRed = PreviewLutAtlasPacker.PackCompositeRedMajor(redMajor, n);
            Assert.Equal(fromBlue.ByteRgba, fromRed.ByteRgba);
            Assert.Equal(fromBlue.HalfRgba, fromRed.HalfRgba);

            // Tile (slice=b, x=r, y=g) holds the entry for input (r, g, b).
            foreach ((int r, int g, int b) in new[] { (0, 0, 0), (32, 32, 32), (30, 1, 2), (2, 1, 30) })
            {
                int row = b / fromRed.Columns;
                int col = b - row * fromRed.Columns;
                int at = (row * n + g) * fromRed.Width + (col * n + r);
                int expected = ((b * n + g) * n + r) * 3;
                Assert.Equal(ToByte(blueMajor[expected]), fromRed.ByteRgba[at * 4]);
                Assert.Equal(ToByte(blueMajor[expected + 1]), fromRed.ByteRgba[at * 4 + 1]);
                Assert.Equal(ToByte(blueMajor[expected + 2]), fromRed.ByteRgba[at * 4 + 2]);
            }
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);

        [Fact]
        public void IdentityRampReachesBlackAndWhite()
        {
            var atlas = PreviewLutAtlasPacker.Identity(33);
            Assert.Equal(198, atlas.Width);
            Assert.Equal(198, atlas.Height);

            int black = 0; // b=0, g=0, r=0 tile origin
            // b=32 lands in row 5, column 2 (6 columns per row).
            int white = ((5 * 33 + 32) * atlas.Width + (2 * 33 + 32)) * 4;
            Assert.Equal(0, atlas.ByteRgba[black]);
            Assert.Equal(0, atlas.ByteRgba[black + 1]);
            Assert.Equal(0, atlas.ByteRgba[black + 2]);
            Assert.Equal(255, atlas.ByteRgba[white]);
            Assert.Equal(255, atlas.ByteRgba[white + 1]);
            Assert.Equal(255, atlas.ByteRgba[white + 2]);
        }

        /// <summary>
        /// Round trip through the exact atlas lookup the uLutDim shader performs
        /// (tile slice = blue, tile x = red, tile y = green) and the shared CPU
        /// 65^3 tetrahedral sampler: at a lattice point both must return the same
        /// value. An asymmetric cube makes a red/blue transposition or a swapped
        /// tile axis fail loudly.
        /// </summary>
        [Fact]
        public void AtlasTexelsRoundTripThroughTheShaderMappingAndCpuSampler()
        {
            const int n = 65;
            var rgb = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
            for (int r = 0; r < n; r++)
            {
                float fr = r / (float)(n - 1);
                float fg = g / (float)(n - 1);
                float fb = b / (float)(n - 1);
                int at = ((b * n + g) * n + r) * 3;
                rgb[at] = fr * fr;
                rgb[at + 1] = fg * MathF.Sqrt(fg);
                rgb[at + 2] = 1f - fb;
            }

            var atlas = PreviewLutAtlasPacker.Pack(rgb, n);
            var probes = new (int R, int G, int B)[]
            {
                (0, 0, 0), (64, 64, 64), (60, 2, 3), (3, 2, 60),
                (17, 41, 63), (63, 41, 17), (5, 30, 8)
            };

            foreach ((int r, int g, int b) in probes)
            {
                int row = b / atlas.Columns;
                int col = b - row * atlas.Columns;
                int dstIdx = ((row * n + g) * atlas.Width + (col * n + r)) * 4;

                Fujify.Services.Camera.Fotufilm.FotufilmPreviewRenderer.Sample(
                    rgb, n, r / (float)(n - 1), g / (float)(n - 1), b / (float)(n - 1),
                    out float oR, out float oG, out float oB);

                Assert.Equal(ToByte(oR), atlas.ByteRgba[dstIdx]);
                Assert.Equal(ToByte(oG), atlas.ByteRgba[dstIdx + 1]);
                Assert.Equal(ToByte(oB), atlas.ByteRgba[dstIdx + 2]);
            }

            // Guard the transposition explicitly: the tile for blue=3,red=60 must
            // hold the blue-major entry (b=3,g=2,r=60), not its (r,g,b) transpose.
            int blueMajor = ((3 * n + 2) * n + 60) * 3;
            int transposed = ((60 * n + 2) * n + 3) * 3;
            int tileRow = 3 / atlas.Columns;
            int tileCol = 3 - tileRow * atlas.Columns;
            int texel = ((tileRow * n + 2) * atlas.Width + (tileCol * n + 60)) * 4;
            Assert.Equal(ToByte(Math.Clamp(rgb[blueMajor], 0f, 1f)), atlas.ByteRgba[texel]);
            Assert.NotEqual(ToByte(Math.Clamp(rgb[transposed], 0f, 1f)), atlas.ByteRgba[texel]);
        }
    }
}