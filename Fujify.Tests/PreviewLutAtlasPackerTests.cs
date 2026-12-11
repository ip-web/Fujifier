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
    /// The viewfinder atlas packer: a native-order n^3 cube becomes an
    /// n-tile-per-blue-slice atlas the uLutDim shader samples. Pins the 65^3
    /// layout used by the Fotufilm preview and the 33^3 layout the Fujifier
    /// composite already used, plus clamping and round-trip.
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
                        int srcIdx = ((r * n + g) * n + b) * 3;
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
    }
}