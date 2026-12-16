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

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraModeFixTests
{
    [Theory]
    [InlineData(0.5f, "0.5x")]
    [InlineData(0.6f, "0.6x")]
    [InlineData(1.0f, "1x")]
    [InlineData(1.98f, "2x")]
    [InlineData(2.96f, "3x")]
    [InlineData(5.04f, "5x")]
    [InlineData(9.95f, "10x")]
    public void FormatLensMultiplierLabel_UsesFriendlyMultipliersWithoutMm(float zoom, string expected)
    {
        string label = CameraZoomHelper.FormatLensMultiplierLabel(zoom);
        Assert.Equal(expected, label);
        Assert.DoesNotContain("mm", label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolvePhysicalLensForZoom_SwitchesToLargerPhysicalLensAutomatically()
    {
        var lenses = new List<CameraLensOption>
        {
            new("0@z0.6", "0.6x", IsFront: false, FocalLengthMm: 2.2f, ApertureFStop: 2.2f, IsVirtualIsz: false, ZoomRatio: 0.6f),
            new("0", "1x", IsFront: false, FocalLengthMm: 6.3f, ApertureFStop: 1.7f, IsVirtualIsz: false, ZoomRatio: 1.0f),
            new("0@isz2", "2x", IsFront: false, FocalLengthMm: 12.6f, ApertureFStop: 1.7f, IsVirtualIsz: true, ZoomRatio: 2.0f),
            new("0@z3", "3x", IsFront: false, FocalLengthMm: 7.9f, ApertureFStop: 2.4f, IsVirtualIsz: false, ZoomRatio: 3.0f),
            new("0@z5", "5x", IsFront: false, FocalLengthMm: 18.6f, ApertureFStop: 3.4f, IsVirtualIsz: false, ZoomRatio: 5.0f),
            new("0@z10", "10x", IsFront: false, FocalLengthMm: 27.2f, ApertureFStop: 4.9f, IsVirtualIsz: false, ZoomRatio: 10.0f)
        };

        // 2.8x stays on 1x physical wide (skips virtual 2x ISZ)
        var at28 = CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 2.8f, "0");
        Assert.Equal("0", at28?.Id);

        // Crossing 3.0x upgrades automatically to 3x physical lens
        var at30 = CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 3.0f, "0");
        Assert.Equal("0@z3", at30?.Id);

        // Slight dip below 3.0x keeps 3x via hysteresis (3.0 * 0.93 = 2.79)
        var dip = CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 2.88f, "0@z3");
        Assert.Equal("0@z3", dip?.Id);

        // Crossing down below hysteresis switches back to 1x
        var drop = CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 2.7f, "0@z3");
        Assert.Equal("0", drop?.Id);

        // Zooming into 5x and 10x physical lenses
        Assert.Equal("0@z5", CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 5.2f, "0@z3")?.Id);
        Assert.Equal("0@z10", CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 10.5f, "0@z5")?.Id);

        // Pinching out below 1x selects ultrawide 0.6x
        Assert.Equal("0@z0.6", CameraZoomHelper.ResolvePhysicalLensForZoom(lenses, 0.75f, "0")?.Id);
    }

    [Fact]
    public void ComputeHardwareZoomRatioForLens_HandlesLogicalAndStandaloneSensorsCorrectly()
    {
        var tele3x = new CameraLensOption("54", "3x", false, 7.9f, 2.4f, false, 3.0f);

        float logicalZoom = CameraZoomHelper.ComputeHardwareZoomRatioForLens(4.2f, tele3x, usesLogicalMultiCamZoom: true, 0.6f, 30f);
        Assert.Equal(4.2f, logicalZoom, 3);

        float standaloneZoom = CameraZoomHelper.ComputeHardwareZoomRatioForLens(4.2f, tele3x, usesLogicalMultiCamZoom: false, 1.0f, 10f);
        Assert.Equal(1.4f, standaloneZoom, 3);
    }

    [Fact]
    public void ComputeAspectFitSize_ConstrainsPortraitPreviewInsideTallScreen()
    {
        var (w, h) = CameraZoomHelper.ComputeAspectFitSize(1080, 2400, 1080, 1440);
        Assert.Equal(1080, w, 1);
        Assert.Equal(1440, h, 1);
    }

    [Fact]
    public void RealTimeFilmPreviewRenderer_EncodesCustomLutsViaStandardLogOrFLog2()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_lut_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cubePath = Path.Combine(tempDir, "CinemaLogFilm.cube");
            using (var sw = new StreamWriter(cubePath))
            {
                sw.WriteLine("TITLE \"Cinema Log Look\"");
                sw.WriteLine("LUT_3D_SIZE 2");
                for (int b = 0; b < 2; b++)
                    for (int g = 0; g < 2; g++)
                        for (int r = 0; r < 2; r++)
                            sw.WriteLine($"{r:0.0} {g:0.0} {b:0.0}");
            }

            var lutSvc = new OfficialLutService(tempDir);
            var spec = lutSvc.ImportCustomLutFile(cubePath);
            Assert.Equal(CustomLutInputSpace.StandardLog, spec.InputSpace);

            var renderer = new RealTimeFilmPreviewRenderer(lutSvc);
            renderer.RebuildCompositeLut(new RawEditParameters
            {
                FilmProfile = FilmProfileId.CustomLut,
                CustomLutId = spec.Id
            });

            // Sample middle gray (128,128,128) -> Standard Log ~0.43, NOT identity sRGB 0.502
            byte[] src = [128, 128, 128, 255];
            byte[] dst = new byte[4];
            renderer.ApplyToPreviewBgra(src, 1, 1, dst);
            float outNorm = dst[2] / 255f;
            float expanded = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(FLog2ColorPipeline.SrgbToLinearChannel(128f / 255f));
            float expectedLog = FLog2ColorPipeline.EncodeStandardLog(expanded);
            Assert.InRange(outNorm, expectedLog - 0.05f, expectedLog + 0.05f);

            // Highlights reach full F-Log2 headroom (~0.81 vs crushed 0.568)
            float hiScene = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(1.0f);
            float hiFLog2 = FLog2ColorPipeline.EncodeFLog2(hiScene);
            Assert.True(hiFLog2 > 0.78f, $"Expected expanded F-Log2 highlight >= 0.78, got {hiFLog2}");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ApplyRecipeToJpegFileAsync_OrientsPortraitExifUpright()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_orient_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string inJpg = Path.Combine(tempDir, "in_rot90.jpg");
            string outJpg = Path.Combine(tempDir, "out_upright.jpg");

            // Create a landscape raw JPEG buffer (120x80) and inject EXIF Orientation = 6 (RightTop / 90° CW portrait)
            using (var bmp = new SKBitmap(120, 80, SKColorType.Bgra8888, SKAlphaType.Opaque))
            {
                bmp.Erase(SKColors.SteelBlue);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
                byte[] jpegWithOrient6 = InjectExifOrientation6(data.ToArray());
                File.WriteAllBytes(inJpg, jpegWithOrient6);
            }

            var renderer = new RealTimeFilmPreviewRenderer(new OfficialLutService(tempDir));
            await renderer.ApplyRecipeToJpegFileAsync(inJpg, outJpg, new RawEditParameters { FilmProfile = FilmProfileId.Neutral });

            using var fs = File.OpenRead(outJpg);
            using var outCodec = SKCodec.Create(fs);
            Assert.NotNull(outCodec);
            Assert.Equal(80, outCodec!.Info.Width);
            Assert.Equal(120, outCodec.Info.Height);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RealTimeFilmPreviewRenderer_BuildsLogAndNativeLutGpuPayloads()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_gpulut_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cubePath = Path.Combine(tempDir, "TestCineLog.cube");
            using (var sw = new StreamWriter(cubePath))
            {
                sw.WriteLine("TITLE \"CineLog\"");
                sw.WriteLine("LUT_3D_SIZE 4");
                for (int b = 0; b < 4; b++)
                    for (int g = 0; g < 4; g++)
                        for (int r = 0; r < 4; r++)
                            sw.WriteLine($"{r / 3f:0.000} {g / 3f:0.000} {b / 3f:0.000}");
            }

            var lutSvc = new OfficialLutService(tempDir);
            var spec = lutSvc.ImportCustomLutFile(cubePath);
            var renderer = new RealTimeFilmPreviewRenderer(lutSvc);

            renderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.Neutral });
            Assert.Equal(CameraGpuLutMode.Neutral, renderer.GetGpuPipelinePayload().Mode);

            renderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.FLog2Flat });
            Assert.Equal(CameraGpuLutMode.FLog2Flat, renderer.GetGpuPipelinePayload().Mode);

            renderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.CustomLut, CustomLutId = spec.Id });
            var logPayload = renderer.GetGpuPipelinePayload();
            Assert.Equal(CameraGpuLutMode.StandardLogLut, logPayload.Mode);
            Assert.False(logPayload.UseDirectLinearInput);
            Assert.Equal(4, logPayload.LutSize);
            Assert.NotNull(logPayload.LutDataRgb);
            Assert.Equal(4 * 4 * 4 * 3, logPayload.LutDataRgb!.Length);

            renderer.UseDirectLinearSensorInput = true;
            renderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.CustomLut, CustomLutId = spec.Id });
            var directLogPayload = renderer.GetGpuPipelinePayload();
            Assert.True(directLogPayload.UseDirectLinearInput);
            byte[] directSrc = [128, 128, 128, 255];
            byte[] directDst = new byte[4];
            renderer.ApplyToPreviewBgra(directSrc, 1, 1, directDst);
            float expectedDirectStdLog = FLog2ColorPipeline.EncodeStandardLog(FLog2ColorPipeline.SrgbToLinearChannel(128f / 255f));
            Assert.InRange(directDst[2] / 255f, expectedDirectStdLog - 0.05f, expectedDirectStdLog + 0.05f);

            var realLutSvc = new OfficialLutService();
            if (realLutSvc.ResolveLutFilePath(FilmProfileId.Astia) != null)
            {
                var officialRenderer = new RealTimeFilmPreviewRenderer(realLutSvc);
                officialRenderer.RebuildCompositeLut(new RawEditParameters { FilmProfile = FilmProfileId.Astia });
                var astiaPayload = officialRenderer.GetGpuPipelinePayload();
                Assert.Equal(CameraGpuLutMode.FLog2Lut, astiaPayload.Mode);
                Assert.Equal(65, astiaPayload.LutSize);
                Assert.Equal(65 * 65 * 65 * 3, astiaPayload.LutDataRgb!.Length);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExpandDisplayLinearToSceneLinear_SoftensIspShadowsAndPreservesMidGray()
    {
        Assert.Equal(0f, FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(0f), 5);
        Assert.Equal(0.18f, FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(0.18f), 4);

        // Shadows (< 0.18) should be gently lifted to counter the ISP's S-curve toe prior to film LUTs
        float shadow = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(0.045f);
        Assert.InRange(shadow, 0.052f, 0.068f);

        // Highlights (1.0) should smoothly expand to >= 8.0x scene headroom (F-Log2 >= 0.78)
        float highlight = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(1.0f);
        Assert.InRange(highlight, 8.0f, 9.0f);
        Assert.True(FLog2ColorPipeline.EncodeFLog2(highlight) > 0.78f);
    }

    private static byte[] InjectExifOrientation6(byte[] jpegBytes)
    {
        // Insert a minimal TIFF APP1 Exif block right after SOI (0xFFD8) with Tag 0x0112 = 6 (RightTop)
        byte[] app1 =
        {
            0xFF, 0xE1, 0x00, 0x22, // APP1 marker + length 34
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            (byte)'M', (byte)'M', 0x00, 0x2A, // Big-endian TIFF header
            0x00, 0x00, 0x00, 0x08, // IFD0 offset = 8
            0x00, 0x01,             // 1 IFD entry
            0x01, 0x12,             // Tag: Orientation
            0x00, 0x03,             // Type: SHORT
            0x00, 0x00, 0x00, 0x01, // Count: 1
            0x00, 0x06, 0x00, 0x00, // Value: 6 (RightTop)
            0x00, 0x00, 0x00, 0x00  // Next IFD = 0
        };
        byte[] result = new byte[jpegBytes.Length + app1.Length];
        result[0] = jpegBytes[0];
        result[1] = jpegBytes[1];
        Buffer.BlockCopy(app1, 0, result, 2, app1.Length);
        Buffer.BlockCopy(jpegBytes, 2, result, 2 + app1.Length, jpegBytes.Length - 2);
        return result;
    }
}
