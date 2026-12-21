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
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraBurstBgraTests
{
    [Fact]
    public void Bgra8888_EnumValues_AppendWithoutRenumbering()
    {
        Assert.Equal(0, (int)CameraBurstSourceFormat.Yuv420888);
        Assert.Equal(1, (int)CameraBurstSourceFormat.P010);
        Assert.Equal(2, (int)CameraBurstSourceFormat.Bgra8888);
    }

    [Fact]
    public void Bgra8888_Passthrough_IsIdentityWithPaddedRowStride_AndDropsAlpha()
    {
        var frame = MakeBgraFrame(5, 3, rowPad: 8);
        byte[] viaConvert = CameraBurstYuvConverter.ConvertToBgra(frame);
        var destination = new byte[frame.Width * frame.Height * 4];
        CameraBurstYuvConverter.CopyBgraPassthrough(frame, destination);

        Assert.Equal(destination, viaConvert);
        for (int y = 0; y < frame.Height; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                int src = y * frame.Y.RowStride + x * 4;
                int dst = (y * frame.Width + x) * 4;
                Assert.Equal(frame.Y.Data[src], destination[dst]);
                Assert.Equal(frame.Y.Data[src + 1], destination[dst + 1]);
                Assert.Equal(frame.Y.Data[src + 2], destination[dst + 2]);
                Assert.Equal(255, destination[dst + 3]);
            }
        }
    }

    [Fact]
    public void Bgra8888_WrongPixelStride_IsRejected()
    {
        var valid = MakeBgraFrame(4, 2, rowPad: 0);
        var frame = new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Bgra8888,
            Width = valid.Width,
            Height = valid.Height,
            Y = new CameraBurstPlane(valid.Y.Data, valid.Y.RowStride, 1)
        };

        Assert.Throws<ArgumentException>(() => CameraBurstYuvConverter.ConvertToBgra(frame));
    }

    [Fact]
    public void Bgra8888_ShortPlane_IsRejected()
    {
        var valid = MakeBgraFrame(4, 2, rowPad: 0);
        var frame = new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Bgra8888,
            Width = valid.Width,
            Height = valid.Height,
            Y = new CameraBurstPlane(new byte[15], valid.Y.RowStride, 4)
        };

        Assert.Throws<ArgumentException>(() => CameraBurstYuvConverter.ConvertToBgra(frame));
    }

    [Fact]
    public async Task ProcessAsync_BgraFrame_GradesThroughSharedPath()
    {
        string dir = NewTempDirectory();
        try
        {
            var frame = MakeBgraFrame(64, 48, b: 100, g: 100, r: 100);
            var processor = new CameraBurstProcessor();

            var result = await processor.ProcessAsync(
                Neutral(), new[] { frame }, "bgra-neutral", dir, jpegQuality: 95);

            Assert.True(result.Success, result.ErrorMessage);
            var graded = Assert.Single(result.Frames);
            Assert.True(File.Exists(graded.Path), graded.Path);
            Assert.Equal(result.MainPath, graded.Path);
            Assert.Equal(64, graded.Width);
            Assert.Equal(48, graded.Height);

            byte[] source = CameraBurstYuvConverter.ConvertToBgra(frame);
            byte[] jpegBgra = DecodeBgra(graded.Path);
            double sum = 0;
            int max = 0;
            for (int i = 0; i < jpegBgra.Length; i++)
            {
                int delta = Math.Abs(jpegBgra[i] - source[i]);
                sum += delta;
                if (delta > max) max = delta;
            }
            Assert.InRange(sum / jpegBgra.Length, 0, 2.0);
            Assert.InRange(max, 0, 6);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_BgraFrame_ExposureLift_Brightens()
    {
        string dir = NewTempDirectory();
        try
        {
            var frame = MakeBgraFrame(64, 48, b: 100, g: 100, r: 100);
            var processor = new CameraBurstProcessor();

            var neutral = await processor.ProcessAsync(
                Neutral(), new[] { frame }, "bgra-dark", dir, jpegQuality: 95);
            var lifted = Neutral();
            lifted.ExposureEv = 1f;
            var bright = await processor.ProcessAsync(
                lifted, new[] { frame }, "bgra-bright", dir, jpegQuality: 95);

            Assert.True(neutral.Success, neutral.ErrorMessage);
            Assert.True(bright.Success, bright.ErrorMessage);
            double neutralMean = MeanLuma(DecodeBgra(neutral.Frames[0].Path));
            double brightMean = MeanLuma(DecodeBgra(bright.Frames[0].Path));
            Assert.True(brightMean > neutralMean + 25,
                $"expected exposure lift, neutral={neutralMean:0.0}, bright={brightMean:0.0}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static RawEditParameters Neutral() => new()
    {
        FilmProfile = FilmProfileId.Neutral,
        WhiteBalance = WhiteBalancePreset.AsShot,
        TemperatureKelvin = 5500f,
        Tint = 0f,
        ExposureEv = 0f,
        DynamicRange = DynamicRangeChoice.Dr100,
        Contrast = 0f,
        LutStrength = 100f
    };

    private static CameraBurstFrame MakeBgraFrame(int width, int height, byte b = 40, byte g = 120, byte r = 200, int rowPad = 8)
    {
        int rowStride = width * 4 + rowPad;
        var data = new byte[rowStride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int o = y * rowStride + x * 4;
                data[o] = b;
                data[o + 1] = g;
                data[o + 2] = r;
                data[o + 3] = 0x7F; // proves source alpha is dropped
            }
        }

        return new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Bgra8888,
            Width = width,
            Height = height,
            Y = new CameraBurstPlane(data, rowStride, 4)
        };
    }

    private static string NewTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FujifyBurstBgraTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static byte[] DecodeBgra(string path)
    {
        using var codec = SKCodec.Create(path);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
        return bitmap.Bytes;
    }

    private static double MeanLuma(byte[] bgra)
    {
        double sum = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            sum += 0.0722 * bgra[i] + 0.7152 * bgra[i + 1] + 0.2126 * bgra[i + 2];
        }
        return sum / (bgra.Length / 4);
    }
}
