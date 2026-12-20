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
    /// Stage 5: the adapter-driven source limit. The adapter's 2D texture side
    /// is the only source refusal (a device below the viewport's own
    /// minimum), and a source larger than it is reduced by the smallest whole
    /// factor with a box average. Pure maths only: no GPU, native call or
    /// device.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportSourceLimitTests
    {
        private static GreyCardNative.GreyCardViewportAdapter Adapter(
            uint maxTexture2d,
            bool present = true,
            GreyCardNative.GreyCardViewportAdapterType type =
                GreyCardNative.GreyCardViewportAdapterType.Discrete) =>
            new(present, "Test GPU", GreyCardNative.GreyCardViewportBackend.Vulkan, type,
                maxTexture2d, 2048, 1UL << 30, 8, 8, 65536,
                true, true, true, true, true, true);

        [Theory]
        [InlineData(100, 80, 8192, 1)]      // the long side fits
        [InlineData(8192, 100, 8192, 1)]    // exactly the texture side
        [InlineData(8193, 100, 8192, 2)]    // one pixel past
        [InlineData(16384, 100, 8192, 2)]   // an exact multiple
        [InlineData(9504, 6336, 8192, 2)]   // not a multiple: still the smallest
        [InlineData(9504, 6336, 4096, 3)]
        [InlineData(100, 9504, 4096, 3)]    // the height is the long side
        public void ReductionFactor_ShouldBeTheSmallestWholeFactorThatFits(
            int width, int height, int maxTextureSide, int expected)
        {
            Assert.Equal(
                expected,
                ViewportSourceLimit.ReductionFactor(
                    width, height, (uint)maxTextureSide));
        }

        [Fact]
        public void ReductionFactor_ShouldHandleHugeAndDegenerateInputs()
        {
            // int.MaxValue over 8192 is just under 262144.
            Assert.Equal(
                262144, ViewportSourceLimit.ReductionFactor(int.MaxValue, 1, 8192));
            // Nothing can exceed uint.MaxValue, and negative sizes are empty.
            Assert.Equal(
                1, ViewportSourceLimit.ReductionFactor(
                    int.MaxValue, int.MaxValue, uint.MaxValue));
            Assert.Equal(1, ViewportSourceLimit.ReductionFactor(0, 0, 8192));
            Assert.Equal(1, ViewportSourceLimit.ReductionFactor(-100, -200, 8192));
            // A zero texture side is the 1-pixel device, never a division by 0.
            Assert.Equal(10, ViewportSourceLimit.ReductionFactor(10, 4, 0));
        }

        [Theory]
        [InlineData(9504, 6336, 8192, 4752, 3168)]
        [InlineData(9504, 6336, 4096, 3168, 2112)]
        [InlineData(100, 80, 8192, 100, 80)]   // never upscales
        [InlineData(3, 1, 2, 2, 1)]            // ceil per side
        [InlineData(1, 1, 1, 1, 1)]            // the 1-pixel floor
        [InlineData(1, 1000, 4096, 1, 1000)]
        [InlineData(0, 0, 8192, 1, 1)]
        public void ReducedSize_ShouldRoundUpPerSideAndNeverUpscale(
            int width, int height, int maxTextureSide,
            int expectedWidth, int expectedHeight)
        {
            (int w, int h) = ViewportSourceLimit.ReducedSize(
                width, height, (uint)maxTextureSide);
            Assert.Equal(expectedWidth, w);
            Assert.Equal(expectedHeight, h);
            Assert.True(
                Math.Max(w, h) <= Math.Max(1, maxTextureSide),
                $"the reduced {w}x{h} still exceeds the {maxTextureSide} texture side");
        }

        [Fact]
        public void ReducedSize_ShouldNotOverflowForHugeDimensions()
        {
            // width + factor - 1 overflows int for these; the long arithmetic
            // answers ceil(long side / smallest factor) without wrapping.
            Assert.Equal(
                (4096, 1),
                ViewportSourceLimit.ReducedSize(int.MaxValue, 1, 4096));
            Assert.Equal(
                (8192, 8192),
                ViewportSourceLimit.ReducedSize(int.MaxValue, int.MaxValue, 8192));
            Assert.Equal(
                (1, 1),
                ViewportSourceLimit.ReducedSize(int.MaxValue, int.MaxValue, 1));
        }

        [Fact]
        public void ASixtyMegapixelSource_ShouldReduceByTwoOnAn8192Adapter()
        {
            // The 60 MP source (9504x6336, the Sony ILCE-7RM4 class) on the
            // wgpu-default 8192 texture side: the smallest whole factor is 2,
            // so the upload is exactly half and stays a box average.
            Assert.Equal(2, ViewportSourceLimit.ReductionFactor(9504, 6336, 8192));
            Assert.Equal(
                (4752, 3168), ViewportSourceLimit.ReducedSize(9504, 6336, 8192));
            // One pixel under the side needs no reduction (and no copy).
            Assert.Equal(1, ViewportSourceLimit.ReductionFactor(8191, 6336, 8192));
            Assert.Equal(
                (8191, 6336), ViewportSourceLimit.ReducedSize(8191, 6336, 8192));
        }

        [Fact]
        public void ReduceToTextureSide_ShouldReturnNullWhenTheSourceAlreadyFits()
        {
            // Null means "keep your array": the caller's source is not copied.
            var rgb = new float[100 * 80 * 3];
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                rgb, 100, 80, 8192, out int width, out int height));
            Assert.Equal(100, width);
            Assert.Equal(80, height);
        }

        [Fact]
        public void ReduceToTextureSide_ShouldReturnNullForInvalidInput()
        {
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                null!, 2, 2, 2, out _, out _));
            // One channel short of width * height * 3.
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[2 * 2 * 3 - 1], 2, 2, 2, out _, out _));
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[2 * 2 * 3], 0, 2, 2, out _, out _));
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[2 * 2 * 3], 2, -1, 2, out _, out _));
        }

        [Fact]
        public void ReduceToTextureSide_ShouldRefuseHugeDimensionsInsteadOfOverflowing()
        {
            // More pixels than a managed array can hold: refused before any
            // allocation, and the required length is compared in long.
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[3], int.MaxValue, 1, 4096, out _, out _));
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[3], 100_000, 100_000, 4096, out _, out _));
            Assert.Null(ViewportSourceLimit.ReduceToTextureSide(
                new float[3], int.MaxValue, int.MaxValue, 4096, out _, out _));
        }

        [Fact]
        public void ReduceToTextureSide_ShouldBoxAverageWithClampedEdges()
        {
            // A 3x3 source on a 2-pixel texture side: the whole factor is 2,
            // so the output is 2x2 and each texel is the mean of a 2x2 box;
            // the box hanging over the last row/column repeats that pixel.
            const int side = 3;
            var rgb = new float[side * side * 3];
            for (int y = 0; y < side; y++)
            {
                for (int x = 0; x < side; x++)
                {
                    int pixel = y * side + x;
                    rgb[pixel * 3] = pixel;
                    rgb[pixel * 3 + 1] = pixel * 10;
                    rgb[pixel * 3 + 2] = pixel * 100;
                }
            }

            float[]? reduced = ViewportSourceLimit.ReduceToTextureSide(
                rgb, side, side, 2, out int width, out int height);

            Assert.NotNull(reduced);
            Assert.Equal(2, width);
            Assert.Equal(2, height);
            Assert.Equal(2 * 2 * 3, reduced!.Length);
            Assert.NotSame(rgb, reduced);
            // (0,0): pixels 0,1,3,4.
            Assert.Equal(2f, reduced[0], 4);
            Assert.Equal(20f, reduced[1], 4);
            Assert.Equal(200f, reduced[2], 4);
            // (1,0): x=2 repeated, y=0,1 -> pixels 2,2,5,5.
            Assert.Equal(3.5f, reduced[3], 4);
            Assert.Equal(35f, reduced[4], 4);
            Assert.Equal(350f, reduced[5], 4);
            // (0,1): y=2 repeated, x=0,1 -> pixels 6,7,6,7.
            Assert.Equal(6.5f, reduced[6], 4);
            Assert.Equal(65f, reduced[7], 4);
            Assert.Equal(650f, reduced[8], 4);
            // (1,1): the corner pixel repeated.
            Assert.Equal(8f, reduced[9], 4);
            Assert.Equal(80f, reduced[10], 4);
            Assert.Equal(800f, reduced[11], 4);
            // The input is only read.
            Assert.Equal(0f, rgb[0]);
            Assert.Equal(800f, rgb[26]);
        }

        [Fact]
        public void ReduceToTextureSide_ShouldPadTheLastBoxWithTheEdgePixel()
        {
            // 5 pixels on a 2-pixel side: factor 3, so two texels; the second
            // box holds 2 pixels and repeats the last one.
            var values = new[] { 0f, 3f, 6f, 9f, 12f };
            var source = new float[values.Length * 3];
            for (int x = 0; x < values.Length; x++)
            {
                source[x * 3] = values[x];
                source[x * 3 + 1] = values[x];
                source[x * 3 + 2] = values[x];
            }

            float[]? reduced = ViewportSourceLimit.ReduceToTextureSide(
                source, values.Length, 1, 2, out int width, out int height);

            Assert.NotNull(reduced);
            Assert.Equal(2, width);
            Assert.Equal(1, height);
            Assert.Equal(3f, reduced![0], 4);   // (0 + 3 + 6) / 3
            Assert.Equal(11f, reduced[3], 4);   // (9 + 12 + 12) / 3
        }

        [Fact]
        public void Rejection_ShouldBeTheViewportMinimum()
        {
            Assert.Equal(2048u, ViewportSourceLimit.MinimumTextureSide);
            Assert.Null(ViewportSourceLimit.Rejection(Adapter(2048)));
            Assert.Null(ViewportSourceLimit.Rejection(Adapter(16384)));
        }

        [Fact]
        public void Rejection_ShouldRefuseAMissingOrAbsentAdapter()
        {
            string? missing = ViewportSourceLimit.Rejection(null);
            Assert.NotNull(missing);
            Assert.Contains("adapter", missing);
            string? absent = ViewportSourceLimit.Rejection(Adapter(16384, present: false));
            Assert.NotNull(absent);
            Assert.Contains("adapter", absent);
        }

        [Theory]
        [InlineData(1024)]
        [InlineData(2047)]
        public void Rejection_ShouldRefuseAnAdapterBelowTheMinimum(int maxTexture2d)
        {
            string? reason = ViewportSourceLimit.Rejection(Adapter((uint)maxTexture2d));
            Assert.NotNull(reason);
            Assert.Contains(maxTexture2d.ToString(), reason);
            Assert.Contains("2048", reason);
        }

        [Fact]
        public void Rejection_ShouldNotRefuseASixtyMegapixelSourceOnA4096Adapter()
        {
            // The old integrated cap was 26 MP; the source size is no longer a
            // refusal reason, only the adapter's texture side is.
            var adapter = Adapter(
                4096, type: GreyCardNative.GreyCardViewportAdapterType.Integrated);
            Assert.True(9504L * 6336 >
                (long)GreyCardViewportHost.IntegratedSourceCapPixels);
            Assert.Null(ViewportSourceLimit.Rejection(adapter));
            Assert.Null(GreyCardViewportHost.SourceLimitRejection(9504, 6336, adapter));
        }
    }
}
