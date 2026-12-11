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
using Fujify.Services.Camera.Fotufilm;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Capture and burst routing through the composed Fotufilm cube. The colour
    /// step is the preview renderer's tetrahedral sampler (no fork), the Fujifier
    /// path keeps its own renderer, and a group composes its cube once. Synthetic
    /// cubes only; no native library.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class FotufilmCaptureGradingTests
    {
        private const int N = 65;

        [Fact]
        public void FujifierEngineNeverRoutesToTheFotufilmCube()
        {
            bool composed = false;
            bool used = FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fujifier, "swap", "{}", false, ChannelSwapLut(),
                (_, _, _) =>
                {
                    composed = true;
                    return ChannelSwapLut();
                },
                out FotufilmPreviewLut? lut);

            Assert.False(used);
            Assert.Null(lut);
            Assert.False(composed);
        }

        [Fact]
        public void FotufilmEngineWithoutAStockKeepsTheFujifierPath()
        {
            Assert.False(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, null, "{}", false, ChannelSwapLut(),
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                out FotufilmPreviewLut? lut));
            Assert.Null(lut);

            Assert.False(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "   ", "{}", false, null,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                out _));
        }

        [Fact]
        public void MatchingTrackerCubeIsReusedWithoutRecompose()
        {
            var cached = ChannelSwapLut();
            bool used = FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", null, false, cached,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                out FotufilmPreviewLut? lut);

            Assert.True(used);
            Assert.Same(cached, lut);
        }

        [Fact]
        public void MismatchedKeyComposesOnceWithTheNormalizedDocument()
        {
            var other = new FotufilmPreviewLut("other", "{}", false, ChannelSwapLut().Rgb);
            var composed = ChannelSwapLut();
            string? seenStock = null, seenDocument = null;
            bool? seenExpand = null;

            bool used = FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "   ", false, other,
                (stock, document, expand) =>
                {
                    seenStock = stock;
                    seenDocument = document;
                    seenExpand = expand;
                    return composed;
                },
                out FotufilmPreviewLut? lut);

            Assert.True(used);
            Assert.Same(composed, lut);
            Assert.Equal("swap", seenStock);
            Assert.Equal("{}", seenDocument);
            Assert.False(seenExpand);

            // The composed cube is now a cache hit; no second compose.
            Assert.True(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "{}", false, lut,
                (_, _, _) => throw new InvalidOperationException("compose must not run"),
                out FotufilmPreviewLut? again));
            Assert.Same(composed, again);
        }

        [Fact]
        public void ComposeFailureAndMalformedCubesFallBackToFujifier()
        {
            Assert.False(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "{}", false, null,
                (_, _, _) => null, out FotufilmPreviewLut? lut));
            Assert.Null(lut);

            var malformed = new FotufilmPreviewLut("swap", "{}", false, new float[7]);
            Assert.False(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "{}", false, malformed,
                (_, _, _) => null, out _));

            // A malformed cache entry never short-circuits a valid compose.
            Assert.True(FotufilmCaptureRenderer.TryResolveLut(
                RenderingEngine.Fotufilm, "swap", "{}", false, malformed,
                (_, _, _) => ChannelSwapLut(), out FotufilmPreviewLut? composed));
            Assert.NotNull(composed);
        }

        [Fact]
        public void GradeCroppedIsThePreviewTetrahedralStepAndIsDeterministic()
        {
            var renderer = new FotufilmCaptureRenderer();
            var lut = ChannelSwapLut();
            byte[] src = Pattern(6, 4);

            byte[] first = renderer.GradeCropped(src, 6, 4, lut);
            byte[] second = renderer.GradeCropped(src, 6, 4, lut);
            Assert.Equal(first, second);

            // Channel-swap cube: the rendered red comes from the source blue and
            // vice versa, within the byte-rounding of the lattice fetch.
            for (int pixel = 0; pixel < 6 * 4; pixel++)
            {
                int at = pixel * 4;
                Assert.InRange(first[at + 2], src[at] - 1, src[at] + 1);
                Assert.InRange(first[at], src[at + 2] - 1, src[at + 2] + 1);
                Assert.Equal(255, first[at + 3]);
            }
        }

        [Fact]
        public async Task StillCapturePreservesMirrorCropAndQuality()
        {
            string dir = NewTempDirectory();
            try
            {
                string input = Path.Combine(dir, "capture.jpg");
                // Left half red, right half blue, at adequate size for JPEG chroma.
                WriteTwoToneJpeg(input, 16, 12, redLeft: true);

                var renderer = new FotufilmCaptureRenderer();
                string mirrored = Path.Combine(dir, "mirrored.jpg");
                await renderer.ApplyRecipeToJpegFileAsync(
                    input, mirrored, IdentityLut(), jpegQuality: 100, mirrorHorizontal: true);

                var (mirrorWidth, mirrorHeight, mirrorBgra) = DecodeBgra(mirrored);
                Assert.Equal(16, mirrorWidth);
                Assert.Equal(12, mirrorHeight);
                ReadPixel(mirrorBgra, mirrorWidth, x: 2, y: 6, out byte lb, out byte lg, out byte lr);
                ReadPixel(mirrorBgra, mirrorWidth, x: 13, y: 6, out byte rb, out byte rg, out byte rr);
                Assert.True(lb > 200 && lr < 40, $"mirrored left is not blue ({lb},{lg},{lr})");
                Assert.True(rb < 40 && rr > 200, $"mirrored right is not red ({rb},{rg},{rr})");

                string square = Path.Combine(dir, "square.jpg");
                await renderer.ApplyRecipeToJpegFileAsync(
                    input, square, IdentityLut(), jpegQuality: 95, aspectRatio: "1:1");
                var (squareWidth, squareHeight, _) = DecodeBgra(square);
                Assert.Equal(12, squareWidth);
                Assert.Equal(12, squareHeight);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstSamplesEveryFrameFromTheProvidedCubeAndIsDeterministic()
        {
            string dir = NewTempDirectory();
            try
            {
                var recipe = FotufilmRecipe("swap");
                var lut = ChannelSwapLut();
                var frames = new List<CameraBurstFrame>
                {
                    MakeBgraFrame(8, 8, 40, 128, 220),
                    MakeBgraFrame(8, 8, 220, 60, 40),
                    MakeBgraFrame(8, 8, 30, 200, 90)
                };

                var result = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "fotufilm", dir, jpegQuality: 100,
                    aspectRatio: "1:1", cachedPreviewLut: lut);

                Assert.True(result.Success, result.ErrorMessage);
                Assert.Equal(3, result.Frames.Count);

                var renderer = new FotufilmCaptureRenderer();
                for (int i = 0; i < frames.Count; i++)
                {
                    var frame = frames[i];
                    byte[] source = CameraBurstYuvConverter.ConvertToBgra(frame);
                    byte[] expected = renderer.GradeCropped(source, frame.Width, frame.Height, lut);

                    var (width, height, graded) = DecodeBgra(result.Frames[i].Path);
                    Assert.Equal(8, width);
                    Assert.Equal(8, height);
                    AssertWithin(DecodeUniform(graded, width, height), DecodeUniform(expected, frame.Width, frame.Height), 6);
                }

                // Second run with the same recipe and cube is byte-identical.
                string again = Path.Combine(dir, "again");
                var second = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "fotufilm", again, jpegQuality: 100,
                    aspectRatio: "1:1", cachedPreviewLut: lut);
                Assert.True(second.Success, second.ErrorMessage);
                for (int i = 0; i < second.Frames.Count; i++)
                {
                    Assert.Equal(File.ReadAllBytes(result.Frames[i].Path),
                        File.ReadAllBytes(second.Frames[i].Path));
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstCubeIsFrozenAtGroupStart()
        {
            string dir = NewTempDirectory();
            try
            {
                var recipe = FotufilmRecipe("swap");
                var frames = new List<CameraBurstFrame>
                {
                    MakeBgraFrame(8, 8, 64, 64, 64),
                    MakeBgraFrame(8, 8, 200, 200, 200)
                };

                var frozen = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "frozen", dir, jpegQuality: 100,
                    cachedPreviewLut: ChannelSwapLut());
                var mutated = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "mutated", dir, jpegQuality: 100,
                    cachedPreviewLut: ChannelSwapLut(),
                    frameGraded: _ =>
                    {
                        recipe.RenderingEngine = RenderingEngine.Fujifier;
                        recipe.FotufilmStock = "other";
                    });

                Assert.True(frozen.Success, frozen.ErrorMessage);
                Assert.True(mutated.Success, mutated.ErrorMessage);
                for (int i = 0; i < frames.Count; i++)
                {
                    Assert.Equal(File.ReadAllBytes(frozen.Frames[i].Path),
                        File.ReadAllBytes(mutated.Frames[i].Path));
                }
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstWithoutAUsableCubeFallsBackToFujifier()
        {
            string dir = NewTempDirectory();
            try
            {
                // No stock: capture routing keeps the Fujifier renderer.
                var recipe = new RawEditParameters
                {
                    RenderingEngine = RenderingEngine.Fotufilm,
                    FotufilmStock = null,
                    FilmProfile = FilmProfileId.Neutral,
                    WhiteBalance = WhiteBalancePreset.AsShot,
                    TemperatureKelvin = 5500f,
                    DynamicRange = 100,
                    LutStrength = 100f
                };
                var frames = new List<CameraBurstFrame> { MakeBgraFrame(8, 8, 100, 120, 140) };

                var result = await new CameraBurstProcessor().ProcessAsync(
                    recipe, frames, "fallback", dir, jpegQuality: 95);

                Assert.True(result.Success, result.ErrorMessage);
                Assert.Single(result.Frames);
                Assert.True(File.Exists(result.Frames[0].Path));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public async Task BurstKeepsThePlatformMirrorOfBgraFrames()
        {
            string dir = NewTempDirectory();
            try
            {
                var frame = MakeBgraFrame(8, 8, 0, 0, 0, leftRed: true);
                var result = await new CameraBurstProcessor().ProcessAsync(
                    FotufilmRecipe("identity"), new[] { frame }, "mirror", dir,
                    jpegQuality: 100, cachedPreviewLut: IdentityLut());

                Assert.True(result.Success, result.ErrorMessage);
                var (width, height, graded) = DecodeBgra(result.Frames[0].Path);
                ReadPixel(graded, width, x: 1, y: 4, out byte lb, out _, out byte lr);
                ReadPixel(graded, width, x: 6, y: 4, out byte rb, out _, out byte rr);
                // The platform already mirrored the frame; capture must not undo it.
                Assert.True(lb < 50 && lr > 200, $"left pixel is not red ({lb},{lr})");
                Assert.True(rb > 200 && rr < 50, $"right pixel is not blue ({rb},{rr})");
                Assert.Equal(8, height);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        private static RawEditParameters FotufilmRecipe(string stock) => new()
        {
            RenderingEngine = RenderingEngine.Fotufilm,
            FotufilmStock = stock,
            FilmProfile = FilmProfileId.Neutral,
            WhiteBalance = WhiteBalancePreset.AsShot,
            TemperatureKelvin = 5500f,
            DynamicRange = 100,
            LutStrength = 100f
        };

        private static FotufilmPreviewLut ChannelSwapLut()
        {
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = b / (float)(N - 1);
                rgb[at + 1] = g / (float)(N - 1);
                rgb[at + 2] = r / (float)(N - 1);
            }
            return new FotufilmPreviewLut("swap", "{}", false, rgb);
        }

        private static FotufilmPreviewLut IdentityLut()
        {
            var rgb = new float[N * N * N * 3];
            for (int b = 0; b < N; b++)
            for (int g = 0; g < N; g++)
            for (int r = 0; r < N; r++)
            {
                int at = ((b * N + g) * N + r) * 3;
                rgb[at] = r / (float)(N - 1);
                rgb[at + 1] = g / (float)(N - 1);
                rgb[at + 2] = b / (float)(N - 1);
            }
            return new FotufilmPreviewLut("identity", "{}", false, rgb);
        }

        private static byte[] Pattern(int width, int height)
        {
            byte[] bgra = new byte[width * height * 4];
            for (int pixel = 0; pixel < width * height; pixel++)
            {
                int at = pixel * 4;
                bgra[at] = (byte)(pixel * 7 % 256);
                bgra[at + 1] = (byte)(pixel * 13 % 256);
                bgra[at + 2] = (byte)(pixel * 29 % 256);
                bgra[at + 3] = 255;
            }
            return bgra;
        }

        private static void WriteTwoToneJpeg(string path, int width, int height, bool redLeft)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool red = (x < width / 2) == redLeft;
                    byte b = red ? (byte)0 : (byte)255;
                    byte r = red ? (byte)255 : (byte)0;
                    bitmap.SetPixel(x, y, new SKColor(r, 0, b, 255));
                }
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);
            File.WriteAllBytes(path, data.ToArray());
        }

        private static CameraBurstFrame MakeBgraFrame(
            int width, int height, byte red, byte green, byte blue, bool leftRed = false)
        {
            var data = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool redSide = leftRed && x < width / 2;
                    bool blueSide = leftRed && x >= width / 2;
                    int at = (y * width + x) * 4;
                    data[at] = blueSide ? (byte)255 : leftRed ? (byte)0 : blue;
                    data[at + 1] = leftRed ? (byte)0 : green;
                    data[at + 2] = redSide ? (byte)255 : leftRed ? (byte)0 : red;
                    data[at + 3] = 255;
                }
            }
            return new CameraBurstFrame
            {
                SourceFormat = CameraBurstSourceFormat.Bgra8888,
                Width = width,
                Height = height,
                Y = new CameraBurstPlane(data, width * 4, 4)
            };
        }

        private static (int Width, int Height, byte[] Bgra) DecodeBgra(string path)
        {
            using var codec = SKCodec.Create(path);
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, bitmap.GetPixels()));
            return (codec.Info.Width, codec.Info.Height, bitmap.Bytes);
        }

        private static void ReadPixel(byte[] bgra, int width, int x, int y, out byte b, out byte g, out byte r)
        {
            int at = (y * width + x) * 4;
            b = bgra[at];
            g = bgra[at + 1];
            r = bgra[at + 2];
        }

        private static (int R, int G, int B) DecodeUniform(byte[] bgra, int width, int height)
        {
            Assert.True(bgra.Length >= width * height * 4);
            int at = (height / 2 * width + width / 2) * 4;
            return (bgra[at + 2], bgra[at + 1], bgra[at]);
        }

        private static void AssertWithin((int R, int G, int B) actual, (int R, int G, int B) expected, int tolerance)
        {
            Assert.InRange(actual.R, expected.R - tolerance, expected.R + tolerance);
            Assert.InRange(actual.G, expected.G - tolerance, expected.G + tolerance);
            Assert.InRange(actual.B, expected.B - tolerance, expected.B + tolerance);
        }

        private static string NewTempDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "FujifyFotufilmCaptureTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}