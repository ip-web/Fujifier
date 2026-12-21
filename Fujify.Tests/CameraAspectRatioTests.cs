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
using Fujify.Services;
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless coverage for the camera aspect-ratio setting: pure centre-crop geometry, the
    /// shared grading seam (still + burst), orientation order, and settings persistence.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraAspectRatioTests
    {
        [Fact]
        public void Default43_IsFullFrame_ForNativeLandscapeAndPortraitFrames()
        {
            Assert.Equal((0, 0, 4032, 3024), CameraAspectRatio.ComputeCropRect(4032, 3024, "4:3"));
            Assert.Equal((0, 0, 3024, 4032), CameraAspectRatio.ComputeCropRect(3024, 4032, "4:3"));

            // Unknown/blank values normalize to the default; null means "no crop" in the seams.
            Assert.Equal((0, 0, 4032, 3024), CameraAspectRatio.ComputeCropRect(4032, 3024, "bogus"));
            Assert.Equal((4032, 3024), CameraAspectRatio.ComputeCropSize(4032, 3024, null));
        }

        [Fact]
        public void Widescreen169_CentresAndKeepsLongOverShortRatio()
        {
            var landscape = CameraAspectRatio.ComputeCropRect(64, 48, "16:9");
            Assert.Equal((0, 6, 64, 36), landscape);
            Assert.Equal(64d / 36d, landscape.Width / (double)landscape.Height, 3);

            var portrait = CameraAspectRatio.ComputeCropRect(48, 64, "16:9");
            Assert.Equal((6, 0, 36, 64), portrait);
            Assert.Equal(64d / 36d, portrait.Height / (double)portrait.Width, 3);
        }

        [Fact]
        public void Square11_CentresOnTheShortEdge()
        {
            Assert.Equal((8, 0, 48, 48), CameraAspectRatio.ComputeCropRect(64, 48, "1:1"));
            Assert.Equal((0, 8, 48, 48), CameraAspectRatio.ComputeCropRect(48, 64, "1:1"));
        }

        [Fact]
        public void CropBgra_CopiesOnlyTheCentreRegion()
        {
            const int width = 8;
            const int height = 6;
            byte[] src = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int o = (y * width + x) * 4;
                    src[o] = (byte)(x * 10 + y);
                    src[o + 1] = (byte)y;
                    src[o + 2] = (byte)x;
                    src[o + 3] = 255;
                }
            }

            // 1:1 on 8x6 -> 6x6 centred at x = 1.
            var (bytes, cropW, cropH) = CameraAspectRatio.CropBgra(src, width, height, "1:1");
            Assert.Equal(6, cropW);
            Assert.Equal(6, cropH);
            Assert.Equal(6 * 6 * 4, bytes.Length);

            int first = src[(0 * width + 1) * 4];
            int lastX = 6;
            int lastY = 5;
            int last = src[(lastY * width + lastX) * 4];
            Assert.Equal((byte)first, bytes[0]);
            Assert.Equal((byte)last, bytes[(cropH * cropW - 1) * 4]);
        }

        [Fact]
        public void CropBgra_DefaultReturnsTheSameBuffer_NoAllocation()
        {
            byte[] src = new byte[16 * 12 * 4];
            var (bytes, w, h) = CameraAspectRatio.CropBgra(src, 16, 12, "4:3");
            Assert.Same(src, bytes);
            Assert.Equal(16, w);
            Assert.Equal(12, h);

            var (nullBytes, nullW, nullH) = CameraAspectRatio.CropBgra(src, 16, 12, null);
            Assert.Same(src, nullBytes);
            Assert.Equal((16, 12), (nullW, nullH));
        }

        [Fact]
        public void PreviewAndCaptureAgreeOnTheSameCentreCrop()
        {
            // Same frame aspect at capture and preview-resolution sizes must produce the same
            // relative crop rectangle (within integer rounding), which is what keeps the GL
            // viewfinder and CPU preview framing aligned with the saved JPEG.
            var capture = CameraAspectRatio.ComputeCropRect(4032, 3024, "16:9");
            var preview = CameraAspectRatio.ComputeCropRect(1080, 810, "16:9");

            Assert.Equal(capture.X / 4032d, preview.X / 1080d, 2);
            Assert.Equal(capture.Y / 3024d, preview.Y / 810d, 2);
            Assert.Equal(capture.Width / 4032d, preview.Width / 1080d, 2);
            Assert.Equal(capture.Height / 3024d, preview.Height / 810d, 2);

            Assert.Equal((capture.Width, capture.Height), CameraAspectRatio.ComputeCropSize(4032, 3024, "16:9"));
        }

        [Fact]
        public async Task StillCapture_CropsAfterExifOrientation()
        {
            string tempDir = NewTempDirectory();
            try
            {
                string inJpg = Path.Combine(tempDir, "in_rot90.jpg");
                string squareJpg = Path.Combine(tempDir, "out_square.jpg");
                string defaultJpg = Path.Combine(tempDir, "out_default.jpg");

                // Landscape buffer encoded with EXIF Orientation 6 rotates upright to 80x120.
                using (var bmp = new SKBitmap(120, 80, SKColorType.Bgra8888, SKAlphaType.Opaque))
                {
                    bmp.Erase(SKColors.SteelBlue);
                    using var img = SKImage.FromBitmap(bmp);
                    using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
                    File.WriteAllBytes(inJpg, InjectExifOrientation6(data.ToArray()));
                }

                var recipe = new RawEditParameters { FilmProfile = FilmProfileId.Neutral };
                var renderer = new RealTimeFilmPreviewRenderer(new OfficialLutService(tempDir));

                await renderer.ApplyRecipeToJpegFileAsync(inJpg, squareJpg, recipe, aspectRatio: "1:1");
                await renderer.ApplyRecipeToJpegFileAsync(inJpg, defaultJpg, recipe, aspectRatio: null);

                var expected = CameraAspectRatio.ComputeCropSize(80, 120, "1:1");
                var (sw, sh) = DecodeSize(squareJpg);
                Assert.Equal(expected, (sw, sh));
                Assert.Equal((80, 80), (sw, sh));

                var (dw, dh) = DecodeSize(defaultJpg);
                Assert.Equal((80, 120), (dw, dh));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task Burst_UsesTheSameCentreCropAsStillCapture()
        {
            string dir = NewTempDirectory();
            try
            {
                var frame = MakeBgraFrame(64, 48);
                var processor = new CameraBurstProcessor();

                var result = await processor.ProcessAsync(
                    Neutral(), new[] { frame }, "aspect-burst", dir,
                    jpegQuality: 90, aspectRatio: "16:9");

                Assert.True(result.Success, result.ErrorMessage);
                var graded = Assert.Single(result.Frames);
                var expected = CameraAspectRatio.ComputeCropSize(64, 48, "16:9");
                Assert.Equal(expected, (graded.Width, graded.Height));
                Assert.Equal((64, 36), (graded.Width, graded.Height));

                var (w, h) = DecodeSize(graded.Path);
                Assert.Equal((64, 36), (w, h));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void CameraSettings_AspectRatioDefaultsTo43_AndNormalizes()
        {
            var camera = new AppSettings().Camera;
            Assert.Equal("4:3", camera.AspectRatio);

            camera.AspectRatio = " 16:9 ";
            camera.Normalize();
            Assert.Equal("16:9", camera.AspectRatio);

            camera.AspectRatio = "bogus";
            camera.Normalize();
            Assert.Equal("4:3", camera.AspectRatio);
        }

        [Fact]
        public void CameraSettings_AspectRatioRoundTripsThroughSettingsService()
        {
            string dir = NewTempDirectory();
            try
            {
                string path = Path.Combine(dir, "settings.json");
                var service = new SettingsService(path);
                service.Settings.Camera.AspectRatio = "1:1";
                service.Save();

                var reloaded = new SettingsService(path).Settings.Camera;
                Assert.Equal("1:1", reloaded.AspectRatio);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        private static (int Width, int Height) DecodeSize(string path)
        {
            using var codec = SKCodec.Create(path);
            return (codec.Info.Width, codec.Info.Height);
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

        private static CameraBurstFrame MakeBgraFrame(int width, int height)
        {
            int rowStride = width * 4;
            var data = new byte[rowStride * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int o = y * rowStride + x * 4;
                    data[o] = 40;
                    data[o + 1] = 120;
                    data[o + 2] = 200;
                    data[o + 3] = 0x7F;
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

        private static byte[] InjectExifOrientation6(byte[] jpegBytes)
        {
            // Minimal TIFF APP1 block with Orientation = 6 (RightTop), enough for SKCodec.
            byte[] app1 =
            {
                0xFF, 0xE1, 0x00, 0x22,
                (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
                (byte)'M', (byte)'M', 0x00, 0x2A,
                0x00, 0x00, 0x00, 0x08,
                0x00, 0x01,
                0x01, 0x12,
                0x00, 0x03,
                0x00, 0x00, 0x00, 0x01,
                0x00, 0x06, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00
            };
            byte[] result = new byte[jpegBytes.Length + app1.Length];
            result[0] = jpegBytes[0];
            result[1] = jpegBytes[1];
            Buffer.BlockCopy(app1, 0, result, 2, app1.Length);
            Buffer.BlockCopy(jpegBytes, 2, result, 2 + app1.Length, jpegBytes.Length - 2);
            return result;
        }

        private static string NewTempDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "FujifyAspectTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
