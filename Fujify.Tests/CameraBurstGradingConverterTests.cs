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

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraBurstGradingConverterTests
{
    private const int Tolerance = 2;

    [Fact]
    public void Yuv420888_Bt601Full_KnownVectors_WithinTwoLsb()
    {
        AssertVector(CameraBurstSourceFormat.Yuv420888, 0, 128, 128, 0, 0, 0);
        AssertVector(CameraBurstSourceFormat.Yuv420888, 255, 128, 128, 255, 255, 255);
        AssertVector(CameraBurstSourceFormat.Yuv420888, 76, 85, 255, 254, 0, 0);
        AssertVector(CameraBurstSourceFormat.Yuv420888, 150, 44, 21, 0, 255, 1);
        AssertVector(CameraBurstSourceFormat.Yuv420888, 29, 255, 107, 0, 0, 254);
    }

    [Fact]
    public void Yuv420888_PaddedRowAndPixelStrides_AreRespected()
    {
        var packed = MakeYuv420(4, 2, 76, 85, 255, yPad: 2, uPad: 2, yPixStride: 1, cGapStride: 1, cPad: 2);
        var strided = MakeYuv420(4, 2, 76, 85, 255, yPad: 3, uPad: 2, yPixStride: 2, cGapStride: 2, cPad: 2);

        byte[] a = CameraBurstYuvConverter.ConvertToBgra(packed);
        byte[] b = CameraBurstYuvConverter.ConvertToBgra(strided);

        Assert.Equal(a.Length, b.Length);
        for (int i = 0; i < a.Length; i += 4)
        {
            Assert.InRange(Math.Abs(a[i] - b[i]), 0, Tolerance);
            Assert.InRange(Math.Abs(a[i + 1] - b[i + 1]), 0, Tolerance);
            Assert.InRange(Math.Abs(a[i + 2] - b[i + 2]), 0, Tolerance);
            Assert.Equal(255, b[i + 3]);
        }
    }

    [Fact]
    public void P010_Bt2020Limited_KnownVectors_WithinTwoLsb()
    {
        AssertP010Vector(64, 512, 512, 0, 0, 0);
        AssertP010Vector(940, 512, 512, 255, 255, 255);
        AssertP010Vector(294, 449, 736, 255, 0, 0);
        AssertP010Vector(658, 351, 306, 0, 255, 0);
        AssertP010Vector(116, 736, 494, 0, 0, 255);
    }

    [Fact]
    public void P010_InterleavedPixelStride_AndRowPadding_AreRespected()
    {
        var packed = MakeP010(4, 4, 294, 449, 736, yPad: 2, cPad: 2, cPixelStride: 2);
        var interleaved = MakeP010(4, 4, 294, 449, 736, yPad: 4, cPad: 4, cPixelStride: 4);

        byte[] a = CameraBurstYuvConverter.ConvertToBgra(packed);
        byte[] b = CameraBurstYuvConverter.ConvertToBgra(interleaved);

        for (int i = 0; i < a.Length; i += 4)
        {
            Assert.InRange(Math.Abs(a[i] - b[i]), 0, Tolerance);
            Assert.InRange(Math.Abs(a[i + 1] - b[i + 1]), 0, Tolerance);
            Assert.InRange(Math.Abs(a[i + 2] - b[i + 2]), 0, Tolerance);
            Assert.Equal(255, b[i + 3]);
        }
    }

    [Fact]
    public void ShortYPlane_IsRejected()
    {
        var valid = MakeYuv420(4, 2, 76, 85, 255, 0, 0, 1, 1, 0);
        var frame = new CameraBurstFrame
        {
            SourceFormat = valid.SourceFormat,
            Width = valid.Width,
            Height = valid.Height,
            Y = new CameraBurstPlane(new byte[3], valid.Y.RowStride, 1),
            U = valid.U,
            V = valid.V
        };

        Assert.Throws<ArgumentException>(() => CameraBurstYuvConverter.ConvertToBgra(frame));
    }

    private static void AssertVector(
        CameraBurstSourceFormat format, int y, int u, int v, int expectedR, int expectedG, int expectedB)
    {
        var frame = format == CameraBurstSourceFormat.P010
            ? MakeP010(4, 4, y, u, v, 2, 2, 2)
            : MakeYuv420(4, 4, (byte)y, (byte)u, (byte)v, 3, 2, 1, 1, 2);

        byte[] bgra = CameraBurstYuvConverter.ConvertToBgra(frame);

        for (int p = 0; p < 16; p++)
        {
            int o = p * 4;
            Assert.InRange(Math.Abs(bgra[o + 2] - expectedR), 0, Tolerance);
            Assert.InRange(Math.Abs(bgra[o + 1] - expectedG), 0, Tolerance);
            Assert.InRange(Math.Abs(bgra[o] - expectedB), 0, Tolerance);
            Assert.Equal(255, bgra[o + 3]);
        }
    }

    private static void AssertP010Vector(int y, int u, int v, int expectedR, int expectedG, int expectedB)
    {
        byte[] bgra = CameraBurstYuvConverter.ConvertToBgra(MakeP010(4, 4, y, u, v, 2, 2, 2));
        for (int p = 0; p < 16; p++)
        {
            int o = p * 4;
            Assert.InRange(Math.Abs(bgra[o + 2] - expectedR), 0, Tolerance);
            Assert.InRange(Math.Abs(bgra[o + 1] - expectedG), 0, Tolerance);
            Assert.InRange(Math.Abs(bgra[o] - expectedB), 0, Tolerance);
            Assert.Equal(255, bgra[o + 3]);
        }
    }

    private static CameraBurstFrame MakeYuv420(
        int width, int height, byte y, byte u, byte v,
        int yPad, int uPad, int yPixStride, int cGapStride, int cPad)
    {
        int cw = (width + 1) / 2;
        int ch = (height + 1) / 2;
        var yPlane = new CameraBurstPlane(
            FillBytePlane(width, height, width + yPad, yPixStride, y, 0xEE),
            width + yPad, yPixStride);
        var uPlane = new CameraBurstPlane(
            FillBytePlane(cw, ch, cw * cGapStride + cPad, cGapStride, u, 0xDD),
            cw * cGapStride + cPad, cGapStride);
        var vPlane = new CameraBurstPlane(
            FillBytePlane(cw, ch, cw * cGapStride + cPad, cGapStride, v, 0xCC),
            cw * cGapStride + cPad, cGapStride);

        return new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Yuv420888,
            Width = width,
            Height = height,
            Y = yPlane,
            U = uPlane,
            V = vPlane
        };
    }

    private static CameraBurstFrame MakeP010(
        int width, int height, int y, int u, int v,
        int yPad, int cPad, int cPixelStride)
    {
        int cw = (width + 1) / 2;
        int ch = (height + 1) / 2;
        int yRow = width * 2 + yPad;
        int cRow = cw * cPixelStride + cPad;

        var yPlane = new CameraBurstPlane(
            FillP010Plane(width, height, yRow, 2, y, 0x3FFF),
            yRow, 2);
        var uPlane = new CameraBurstPlane(
            FillP010Plane(cw, ch, cRow, cPixelStride, u, 0x3FFF),
            cRow, cPixelStride);
        var vPlane = new CameraBurstPlane(
            FillP010Plane(cw, ch, cRow, cPixelStride, v, 0x2AAA),
            cRow, cPixelStride);

        return new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.P010,
            Width = width,
            Height = height,
            Y = yPlane,
            U = uPlane,
            V = vPlane
        };
    }

    private static byte[] FillBytePlane(int width, int height, int rowStride, int pixelStride, byte value, byte padding)
    {
        var data = new byte[rowStride * height];
        Array.Fill(data, padding);
        for (int row = 0; row < height; row++)
        {
            for (int x = 0; x < width; x++)
            {
                data[row * rowStride + x * pixelStride] = value;
            }
        }
        return data;
    }

    private static byte[] FillP010Plane(int width, int height, int rowStride, int pixelStride, int sample, ushort padding)
    {
        var data = new byte[rowStride * height];
        for (int i = 0; i < data.Length; i += 2)
        {
            data[i] = (byte)padding;
            data[i + 1] = (byte)(padding >> 8);
        }

        ushort word = (ushort)(sample << 6);
        for (int row = 0; row < height; row++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = row * rowStride + x * pixelStride;
                data[at] = (byte)word;
                data[at + 1] = (byte)(word >> 8);
            }
        }
        return data;
    }
}