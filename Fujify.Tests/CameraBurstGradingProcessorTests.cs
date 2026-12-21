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
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraBurstGradingProcessorTests
{
    [Fact]
    public async Task ProcessAsync_StagesOneJpegPerFrame_WithGroupIdAndFirstMain()
    {
        string dir = NewTempDirectory();
        try
        {
            var frames = new List<CameraBurstFrame>
            {
                MakeUniformFrame(32, 24, 64, 128, 128),
                MakeUniformFrame(32, 24, 128, 128, 128),
                MakeUniformFrame(32, 24, 200, 128, 128)
            };
            var processor = new CameraBurstProcessor();

            var result = await processor.ProcessAsync(
                Neutral(), frames, "group-42", dir, jpegQuality: 90);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal("group-42", result.GroupId);
            Assert.Equal(3, result.Frames.Count);
            Assert.Equal(result.Frames[0].Path, result.MainPath);

            for (int i = 0; i < result.Frames.Count; i++)
            {
                var frame = result.Frames[i];
                Assert.Equal(i, frame.Index);
                Assert.True(File.Exists(frame.Path), frame.Path);
                Assert.Contains("group-42", Path.GetFileName(frame.Path));
                Assert.EndsWith($"{i + 1:D3}.jpg", frame.Path);
                var (w, h) = DecodeSize(frame.Path);
                Assert.Equal(32, w);
                Assert.Equal(24, h);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_RecipeSnapshotFrozen_MidRunMutationHasNoEffect()
    {
        string dir = NewTempDirectory();
        try
        {
            var frames = new List<CameraBurstFrame>
            {
                MakeUniformFrame(128, 96, 128, 128, 128),
                MakeUniformFrame(128, 96, 128, 128, 128)
            };
            var recipe = Neutral();
            var processor = new CameraBurstProcessor();
            int graded = 0;

            var result = await processor.ProcessAsync(
                recipe, frames, "frozen", dir, jpegQuality: 95,
                frameGraded: _ =>
                {
                    if (++graded == 1)
                    {
                        recipe.ExposureEv = 3f;
                        recipe.FilmProfile = FilmProfileId.Acros;
                    }
                });

            Assert.True(result.Success, result.ErrorMessage);
            byte[] first = File.ReadAllBytes(result.Frames[0].Path);
            byte[] second = File.ReadAllBytes(result.Frames[1].Path);
            Assert.Equal(first, second);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_NeutralRecipe_IsNearUngraded()
    {
        string dir = NewTempDirectory();
        try
        {
            var frame = MakeUniformFrame(64, 48, 128, 128, 128);
            byte[] source = CameraBurstYuvConverter.ConvertToBgra(frame);
            var processor = new CameraBurstProcessor();

            var result = await processor.ProcessAsync(
                Neutral(), new[] { frame }, "neutral", dir, jpegQuality: 95);

            Assert.True(result.Success, result.ErrorMessage);
            byte[] graded = DecodeBgra(result.Frames[0].Path);

            double sum = 0;
            int max = 0;
            for (int i = 0; i < graded.Length; i++)
            {
                int delta = Math.Abs(graded[i] - source[i]);
                sum += delta;
                if (delta > max) max = delta;
            }
            double mean = sum / graded.Length;
            Assert.InRange(mean, 0, 2.0);
            Assert.InRange(max, 0, 6);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProcessAsync_ExposureLift_BrightensSequence()
    {
        string dir = NewTempDirectory();
        try
        {
            var frame = MakeUniformFrame(64, 48, 100, 128, 128);
            var processor = new CameraBurstProcessor();

            var neutral = await processor.ProcessAsync(
                Neutral(), new[] { frame }, "dark", dir, jpegQuality: 95);
            var lifted = Neutral();
            lifted.ExposureEv = 1f;
            var bright = await processor.ProcessAsync(
                lifted, new[] { frame }, "bright", dir, jpegQuality: 95);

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

    [Fact]
    public async Task ProcessAsync_SequentialOwnership_NeverExceedsOneFrame()
    {
        string dir = NewTempDirectory();
        try
        {
            var frames = new List<CameraBurstFrame>();
            for (int i = 0; i < 4; i++) frames.Add(MakeUniformFrame(48, 32, 100, 128, 128));
            var processor = new CameraBurstProcessor();

            var result = await processor.ProcessAsync(
                Neutral(), frames, "sequential", dir, jpegQuality: 90);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(4, result.Frames.Count);
            Assert.Equal(1, processor.PeakInFlightFrames);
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

    private static string NewTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "FujifyBurstGradingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static CameraBurstFrame MakeUniformFrame(int width, int height, byte y, byte u, byte v)
    {
        int cw = (width + 1) / 2;
        int ch = (height + 1) / 2;
        return new CameraBurstFrame
        {
            SourceFormat = CameraBurstSourceFormat.Yuv420888,
            Width = width,
            Height = height,
            Y = new CameraBurstPlane(Fill(width, height, width + 2, y), width + 2, 1),
            U = new CameraBurstPlane(Fill(cw, ch, cw + 2, u), cw + 2, 1),
            V = new CameraBurstPlane(Fill(cw, ch, cw + 2, v), cw + 2, 1)
        };
    }

    private static byte[] Fill(int width, int height, int rowStride, byte value)
    {
        var data = new byte[rowStride * height];
        for (int row = 0; row < height; row++)
        {
            for (int x = 0; x < width; x++) data[row * rowStride + x] = value;
        }
        return data;
    }

    private static (int Width, int Height) DecodeSize(string path)
    {
        using var codec = SKCodec.Create(path);
        return (codec.Info.Width, codec.Info.Height);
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
        int pixels = bgra.Length / 4;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            sum += 0.0722 * bgra[i] + 0.7152 * bgra[i + 1] + 0.2126 * bgra[i + 2];
        }
        return sum / pixels;
    }
}
