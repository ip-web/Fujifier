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
using System.Linq;
using System.Text;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class ExportPipelineTests : IClassFixture<GcAfterClassFixture>
    {
        private static uint ReadBigEndian32(byte[] buffer, int offset) =>
            ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16) |
            ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];

        [Fact]
        public async System.Threading.Tasks.Task ExportImageAsync_ResizedP3WithSharpening_WritesTaggedJpeg()
        {
            string? root = FindRepoRoot();
            if (root == null)
            {
                return;
            }

            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw))
            {
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_export_p3_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string output = Path.Combine(tempDir, "xt4_p3_512.jpg");
                var engine = new RawPhotoRenderEngine();
                await engine.ExportImageAsync(
                    raw,
                    output,
                    new RawEditParameters(),
                    new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Jpeg,
                        Quality = 95,
                        LongEdge = 512,
                        ColorSpace = ExportColorSpace.DisplayP3,
                        OutputSharpening = OutputSharpeningLevel.Standard,
                        Author = "Fujify Test"
                    },
                    fujiDevelopmentDr: 100,
                    overrideBaseLiftEv: 0f);

                Assert.True(File.Exists(output));
                byte[] bytes = File.ReadAllBytes(output);
                Assert.Contains("ICC_PROFILE", Encoding.ASCII.GetString(bytes));

                using var decoded = SKBitmap.Decode(bytes);
                Assert.NotNull(decoded);
                Assert.Equal(512, Math.Max(decoded!.Width, decoded.Height));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static string? FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "test_files")) &&
                    File.Exists(Path.Combine(dir.FullName, "FujifyNET.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
            return null;
        }

        [Fact]
        public void ExportColorProfiles_BuildIcc_HasValidHeaderAndTags()
        {
            foreach (ExportColorSpace space in Enum.GetValues<ExportColorSpace>())
            {
                byte[] icc = ExportColorProfiles.GetIcc(space);

                Assert.True(icc.Length > 128 + 12);
                Assert.Equal((uint)icc.Length, ReadBigEndian32(icc, 0));
                Assert.Equal("acsp", Encoding.ASCII.GetString(icc, 36, 4));
                Assert.Equal("RGB ", Encoding.ASCII.GetString(icc, 16, 4));
                Assert.Equal("XYZ ", Encoding.ASCII.GetString(icc, 20, 4));

                uint tagCount = ReadBigEndian32(icc, 128);
                Assert.True(tagCount >= 8, $"{space}: expected at least 8 tags, got {tagCount}");

                using SKColorSpace? parsed = SKColorSpace.CreateIcc(icc);
                Assert.NotNull(parsed);
            }
        }

        [Fact]
        public void ExportColorProfiles_NeutralWhiteAndGreySurviveEverySpace()
        {
            foreach (ExportColorSpace space in Enum.GetValues<ExportColorSpace>())
            {
                float[] white = { 1f, 1f, 1f };
                ExportColorProfiles.LinearWorkingToOutput(white, 1, 1, space);
                Assert.InRange(white[0], 0.999f, 1.001f);
                Assert.InRange(white[1], 0.999f, 1.001f);
                Assert.InRange(white[2], 0.999f, 1.001f);

                float[] grey = { 0.18f, 0.18f, 0.18f };
                ExportColorProfiles.LinearWorkingToOutput(grey, 1, 1, space);
                Assert.InRange(grey[0], 0.35f, 0.5f);
                Assert.InRange(grey[1], grey[0] - 1e-4f, grey[0] + 1e-4f);
                Assert.InRange(grey[2], grey[0] - 1e-4f, grey[0] + 1e-4f);

                float[] colour = { 0.6f, 0.25f, 0.1f };
                ExportColorProfiles.LinearWorkingToOutput(colour, 1, 1, space);
                Assert.All(colour, value => Assert.True(float.IsFinite(value) && value >= 0f && value <= 1f));
            }
        }

        [Fact]
        public void ExportResampler_DownscalePreservesFlatFieldAndTargetSize()
        {
            var (tw, th) = ExportResampler.TargetSize(6000, 4000, 1024);
            Assert.Equal(1024, tw);
            Assert.Equal(683, th);

            const int sw = 64, sh = 48, dw = 32, dh = 24;
            var source = new float[sw * sh * 3];
            for (int i = 0; i < source.Length; i += 3)
            {
                source[i] = 0.12f;
                source[i + 1] = 0.2f;
                source[i + 2] = 0.31f;
            }

            float[] resized = ExportResampler.ResizeLanczos(source, sw, sh, dw, dh);
            Assert.Equal(dw * dh * 3, resized.Length);
            for (int i = 0; i < resized.Length; i += 3)
            {
                Assert.InRange(resized[i], 0.1199f, 0.1201f);
                Assert.InRange(resized[i + 1], 0.1999f, 0.2001f);
                Assert.InRange(resized[i + 2], 0.3099f, 0.3101f);
            }
        }

        [Fact]
        public void ImageExportEncoders_Dither_IsDeterministicAndMeanNeutral()
        {
            const int w = 64, h = 64;
            var encoded = new float[w * h * 3];
            Array.Fill(encoded, 0.5f);

            byte[] first = ImageExportEncoders.ToRgba8(encoded, w, h, dither: true);
            byte[] second = ImageExportEncoders.ToRgba8(encoded, w, h, dither: true);
            Assert.Equal(first, second);

            double sum = 0;
            int distinct = 0;
            for (int i = 0; i < first.Length; i += 4)
            {
                sum += first[i];
                if (first[i] != first[0])
                {
                    distinct++;
                }
            }
            double mean = sum / (w * h);
            Assert.InRange(mean, 126.5, 128.5);
            Assert.True(distinct > 0, "TPDF dither should vary quantized values");
        }

        [Fact]
        public void OutputSharpener_LeavesFlatFieldAloneAndSteepensAnEdge()
        {
            const int w = 64, h = 64;
            var flat = new float[w * h * 3];
            for (int i = 0; i < flat.Length; i += 3)
            {
                flat[i] = 0.2f;
                flat[i + 1] = 0.1f;
                flat[i + 2] = 0.05f;
            }

            OutputSharpener.Apply(flat, w, h, 0.55);
            for (int i = 0; i < flat.Length; i++)
            {
                Assert.InRange(flat[i], 0f, 1f);
            }
            Assert.Equal(0.2f, flat[0], 4);
            Assert.Equal(0.1f, flat[1], 4);
            Assert.Equal(0.05f, flat[2], 4);

            var edge = new float[w * h * 3];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 3;
                    bool right = x >= w / 2;
                    edge[i] = right ? 0.6f : 0.05f;
                    edge[i + 1] = right ? 0.6f : 0.05f;
                    edge[i + 2] = right ? 0.6f : 0.05f;
                }
            }

            int mid = h / 2;
            float before = edge[(mid * w + w / 2) * 3] - edge[(mid * w + w / 2 - 1) * 3];
            OutputSharpener.Apply(edge, w, h, 0.55);
            float after = edge[(mid * w + w / 2) * 3] - edge[(mid * w + w / 2 - 1) * 3];
            Assert.True(after > before, $"edge should steepen ({before} -> {after})");
        }

        [Fact]
        public void ImageExportEncoders_Tiff_EmbedsIccProfileTag()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"fujify_icc_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string path = Path.Combine(tempDir, "tagged.tif");
                float[] rgb = { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0.5f, 0.5f, 0.5f };
                byte[] icc = ExportColorProfiles.GetIcc(ExportColorSpace.DisplayP3);
                ImageExportEncoders.WriteRgb16Tiff(rgb, 2, 2, path, "Test Author", icc);

                byte[] bytes = File.ReadAllBytes(path);
                int ifd = BitConverter.ToInt32(bytes, 4);
                int count = BitConverter.ToUInt16(bytes, ifd);
                bool found = false;
                for (int i = 0; i < count; i++)
                {
                    int entry = ifd + 2 + i * 12;
                    ushort tag = BitConverter.ToUInt16(bytes, entry);
                    if (tag != 0x8773)
                    {
                        continue;
                    }

                    uint length = BitConverter.ToUInt32(bytes, entry + 4);
                    uint offset = BitConverter.ToUInt32(bytes, entry + 8);
                    Assert.Equal((uint)icc.Length, length);
                    Assert.Equal(icc, bytes.Skip((int)offset).Take((int)length).ToArray());
                    found = true;
                    break;
                }
                Assert.True(found, "TIFF should carry ICCProfile tag 34675");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void ImageExportEncoders_JpegAndPngIccInjection_AreReadable()
        {
            using var bitmap = new SKBitmap(8, 8);
            bitmap.Erase(new SKColor(120, 180, 90));
            using var image = SKImage.FromBitmap(bitmap);
            byte[] icc = ExportColorProfiles.GetIcc(ExportColorSpace.AdobeRgb);

            using (var jpegData = image.Encode(SKEncodedImageFormat.Jpeg, 92))
            {
                byte[] tagged = ImageExportEncoders.InjectJpegIccProfile(jpegData.ToArray(), icc);
                string ascii = Encoding.ASCII.GetString(tagged);
                Assert.Contains("ICC_PROFILE", ascii);
                using var decoded = SKBitmap.Decode(tagged);
                Assert.NotNull(decoded);
                Assert.Equal(8, decoded!.Width);
            }

            using (var pngData = image.Encode(SKEncodedImageFormat.Png, 100))
            {
                byte[] tagged = ImageExportEncoders.InjectPngIccProfile(pngData.ToArray(), icc);
                string ascii = Encoding.ASCII.GetString(tagged);
                Assert.Contains("iCCP", ascii);
                using var decoded = SKBitmap.Decode(tagged);
                Assert.NotNull(decoded);
                Assert.Equal(8, decoded!.Width);
            }
        }
    }
}