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

        [Fact]
        public void ImageExportEncoders_JpegIccApp2Segments_DeclareTheirLengthAndReassembleByteForByte()
        {
            using var bitmap = new SKBitmap(8, 8);
            bitmap.Erase(new SKColor(120, 180, 90));
            using var image = SKImage.FromBitmap(bitmap);
            byte[] jpeg;
            using (var data = image.Encode(SKEncodedImageFormat.Jpeg, 92))
            {
                jpeg = data.ToArray();
            }

            byte[] generatedIcc = ExportColorProfiles.GetIcc(ExportColorSpace.AdobeRgb);
            byte[] largeProfile = new byte[70000]; // two APP2 chunks
            for (int i = 0; i < largeProfile.Length; i++)
            {
                largeProfile[i] = (byte)(i * 37 + 11);
            }

            foreach (byte[] profile in new[] { generatedIcc, largeProfile })
            {
                byte[] tagged = ImageExportEncoders.InjectJpegIccProfile(jpeg, profile);
                Assert.Equal(profile, ReadIccChunks(tagged, profile.Length));
            }
        }

        private static byte[] ReadIccChunks(byte[] jpeg, int expectedSize)
        {
            var chunks = new SortedDictionary<int, byte[]>();
            int total = 0;
            int pos = 2;
            while (pos + 4 <= jpeg.Length)
            {
                if (jpeg[pos] != 0xFF)
                {
                    pos++;
                    continue;
                }
                byte marker = jpeg[pos + 1];
                if (marker == 0xD9 || marker == 0xDA)
                {
                    break;
                }
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                {
                    pos += 2;
                    continue;
                }
                int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                Assert.True(length >= 2, "a JPEG segment length includes its own two bytes");
                Assert.True(pos + 2 + length <= jpeg.Length, "a JPEG segment must stay inside the file");
                if (marker == 0xE2 && length >= 16 &&
                    Encoding.ASCII.GetString(jpeg, pos + 4, 12) == "ICC_PROFILE\0")
                {
                    int sequence = jpeg[pos + 16];
                    int count = jpeg[pos + 17];
                    Assert.InRange(sequence, 1, count);
                    chunks[sequence] = jpeg.AsSpan(pos + 18, length - 16).ToArray();
                    total += length - 16;
                }
                pos += 2 + length;
            }

            Assert.NotEmpty(chunks);
            Assert.Equal(expectedSize, total);
            Assert.Equal(chunks.Count, chunks.Keys.Max());
            return chunks.Values.SelectMany(chunk => chunk).ToArray();
        }
    }
}