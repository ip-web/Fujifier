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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Part 3: the RGBA read-back to BGRA writeable-bitmap conversion. The
    /// vectorized paths must be byte-identical to the scalar reference for
    /// every length and tail, force an opaque alpha, and never write past
    /// the source length.
    /// </summary>
    [Trait("Category", "Fast")]
    public class PixelFormatConvertTests
    {
        private static byte[] Reference(byte[] rgba)
        {
            var expected = new byte[rgba.Length];
            for (int i = 0; i + 3 < rgba.Length; i += 4)
            {
                expected[i] = rgba[i + 2];
                expected[i + 1] = rgba[i + 1];
                expected[i + 2] = rgba[i];
                expected[i + 3] = 255;
            }
            return expected;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(7)]     // a partial AVX register plus a tail
        [InlineData(8)]     // exactly two AVX registers
        [InlineData(9)]     // AVX plus one tail pixel
        [InlineData(31)]
        [InlineData(32)]
        [InlineData(1023)]
        [InlineData(1024)]
        [InlineData(4097)]
        public void EveryLengthAndTailMatchesTheReference(int pixels)
        {
            var rgba = new byte[pixels * 4];
            for (int i = 0; i < rgba.Length; i++)
            {
                rgba[i] = (byte)(i * 37 + 11);
            }
            var destination = new byte[rgba.Length + 8];
            Array.Fill(destination, (byte)0xCD);

            PixelFormatConvert.RgbaToBgra(rgba, destination);

            byte[] expected = Reference(rgba);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i], destination[i]);
            }
            // Nothing past the source length is written.
            for (int i = expected.Length; i < destination.Length; i++)
            {
                Assert.Equal(0xCD, destination[i]);
            }
        }

        [Fact]
        public void TheAlphaIsForcedOpaque()
        {
            byte[] rgba = [10, 20, 30, 0, 40, 50, 60, 77];
            var destination = new byte[8];

            PixelFormatConvert.RgbaToBgra(rgba, destination);

            Assert.Equal(new byte[] { 30, 20, 10, 255, 60, 50, 40, 255 }, destination);
        }

        [Fact]
        public void ATooSmallDestinationIsRejected()
        {
            Assert.Throws<ArgumentException>(
                () => PixelFormatConvert.RgbaToBgra(new byte[8], new byte[4]));
        }

        [Fact]
        public void AFewerThanFourSourceBytesIsANoOp()
        {
            var destination = new byte[4];
            Array.Fill(destination, (byte)0xAA);

            PixelFormatConvert.RgbaToBgra(new byte[3], destination);

            Assert.All(destination, b => Assert.Equal(0xAA, b));
        }
    }
}
