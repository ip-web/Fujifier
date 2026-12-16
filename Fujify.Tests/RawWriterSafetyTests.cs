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
using System.Security.Cryptography;
using System.Text;
using Fujify.Services;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Synthetic crafted-input tests for the RAW/DNG readers and writers (Batch 14
    /// N5-raw-writers). Every input is built in memory so no real RAW fixture is needed.
    /// </summary>
    [Collection("AppLog")]
    [Trait("Category", "Fast")]
    public class RawWriterSafetyTests : IDisposable
    {
        private const int RafHeaderSize = 148;
        private const uint JpegOff = 0x100;
        private const long TiffBase = JpegOff + 12; // SOI + APP1 marker/len + "Exif\0\0"
        private const int App1DataLen = 128;

        private readonly string _directory;

        public RawWriterSafetyTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "FujifyRawWriterSafety_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try { Directory.Delete(_directory, true); } catch { }
        }

        #region IS-003 / E1-032 - RAF CFA meta directory length

        [Fact]
        public void RafConverter_InspectContainer_CraftedMetaLength_IsRejectedWithoutHugeAllocation()
        {
            string path = Path.Combine(_directory, "crafted.RAF");
            byte[] raf = new byte[RafHeaderSize];
            Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ").CopyTo(raf, 0);
            WriteBe32(raf, 0x5C, 0x100);       // metaOff inside the file
            WriteBe32(raf, 0x60, 0xFFFFFF00);  // metaLen: 0x100 + 0xFFFFFF00 wraps to 0 in uint
            File.WriteAllBytes(path, raf);

            long allocated = AllocatedBytes(() => RafConverterService.InspectContainerStatic(path));
            var inspection = RafConverterService.InspectContainerStatic(path);

            Assert.False(inspection.IsValid);
            // The overflow must be rejected by the ulong bounds check, not caught after an
            // OutOfMemoryException from new byte[metaLen].
            Assert.Equal("Invalid CFA Meta Directory offset or length.", inspection.ErrorMessage);
            Assert.True(allocated < 1024 * 1024, $"Crafted RAF header allocated {allocated} bytes.");
        }

        [Fact]
        public void RafConverter_InspectContainer_ValidCfaDirectory_StillParses()
        {
            string path = Path.Combine(_directory, "valid.RAF");
            byte[] raf = new byte[RafHeaderSize + 12];
            Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ").CopyTo(raf, 0);
            WriteBe32(raf, 0x5C, RafHeaderSize);
            WriteBe32(raf, 0x60, 12);
            WriteBe32(raf, RafHeaderSize, 1);          // one entry
            WriteBe16(raf, RafHeaderSize + 4, 0x0100); // full sensor dimensions
            WriteBe16(raf, RafHeaderSize + 6, 4);      // length
            WriteBe16(raf, RafHeaderSize + 8, 100);    // height
            WriteBe16(raf, RafHeaderSize + 10, 200);   // width
            File.WriteAllBytes(path, raf);

            var inspection = RafConverterService.InspectContainerStatic(path);

            Assert.True(inspection.IsValid, inspection.ErrorMessage);
            Assert.Equal(RafSensorType.Bayer, inspection.SensorType);
            Assert.Equal(200, inspection.Width);
            Assert.Equal(100, inspection.Height);
        }

        #endregion

        #region IS-006 - Canon CIFF record length

        [Fact]
        public void DngMetadataEditor_ReadCanonCiff_WrappingRecordLength_DoesNotAllocate()
        {
            // offset 0xFFFF0000 + length 0x10000 wraps to 0 and passes the old uint check;
            // it then allocated a 64 KiB buffer for a directory that has none.
            byte[] crw = BuildCiff(0x080A, offset: 0xFFFF0000, length: 0x10000);

            long allocated = AllocatedBytes(() => DngMetadataEditor.ReadCanonCiffCameraInfo(new MemoryStream(crw)));
            string? result = DngMetadataEditor.ReadCanonCiffCameraInfo(new MemoryStream(crw));

            Assert.Null(result);
            Assert.True(allocated < 16 * 1024, $"Crafted CIFF record allocated {allocated} bytes.");
        }

        [Fact]
        public void DngMetadataEditor_ReadCanonCiff_ValidMakeModelRecord_ReturnsCamera()
        {
            byte[] crw = BuildCiff(0x080A, offset: 12, length: 20, data: Encoding.ASCII.GetBytes("Canon\0EOS D60\0AAAAAAAAAA"));

            string? result = DngMetadataEditor.ReadCanonCiffCameraInfo(new MemoryStream(crw));

            Assert.Equal("Canon EOS D60", result);
        }

        #endregion

        #region E1-007 - JPEG EXIF TIFF header

        [Fact]
        public void DngMetadataEditor_ReadCameraMakeAndModel_JpegExif_ReturnsCamera()
        {
            byte[] tiff = BuildLittleEndianTiff(
                new (ushort, ushort, uint, uint)[]
                {
                    (DngMetadataEditor.TagMake, DngMetadataEditor.TypeAscii, 9, 64),
                    (DngMetadataEditor.TagModel, DngMetadataEditor.TypeAscii, 5, 80)
                },
                totalLength: 128);
            Encoding.ASCII.GetBytes("FUJIFILM\0").CopyTo(tiff, 64);
            Encoding.ASCII.GetBytes("X-T5\0").CopyTo(tiff, 80);

            string path = Path.Combine(_directory, "exif.jpg");
            File.WriteAllBytes(path, BuildExifJpeg(tiff));

            string? camera = DngMetadataEditor.ReadCameraMakeAndModel(path);

            Assert.Equal("FUJIFILM X-T5", camera);
        }

        #endregion

        #region E1-008 / E1-009 - DNG IFD0 validation and atomic replace

        [Fact]
        public void DngMetadataEditor_InjectFujifilmMetadata_TruncatedDng_FailsWithoutChangingBytes()
        {
            string path = Path.Combine(_directory, "truncated.dng");
            byte[] bytes = new byte[12];
            bytes[0] = (byte)'I';
            bytes[1] = (byte)'I';
            bytes[2] = 42;
            WriteLe32(bytes, 4, 8);
            WriteLe16(bytes, 8, 3); // claims 3 entries but the file ends here
            File.WriteAllBytes(path, bytes);
            string before = Sha256(path);

            var result = DngMetadataEditor.InjectFujifilmMetadata(path);

            Assert.False(result.Success);
            Assert.Equal(before, Sha256(path));
            Assert.Empty(Directory.GetFiles(_directory, "*fujify-tmp*"));
        }

        [Fact]
        public void DngMetadataEditor_InjectFujifilmMetadata_ValidDng_SucceedsAndParses()
        {
            string path = Path.Combine(_directory, "valid.dng");
            File.WriteAllBytes(path, BuildMinimalDng());

            var result = DngMetadataEditor.InjectFujifilmMetadata(path);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal("Fujifilm X-T5", DngMetadataEditor.ReadUniqueCameraModel(path));
            string? xmp = DngMetadataEditor.ReadXmpPacket(path);
            Assert.NotNull(xmp);
            Assert.Contains("photoshop:CameraProfiles", xmp);
            Assert.Empty(Directory.GetFiles(_directory, "*fujify-tmp*"));
        }

        [Fact]
        public void DngMetadataEditor_InjectFujifilmMetadata_KeepsOrigBackupBehaviour()
        {
            string path = Path.Combine(_directory, "backup.dng");
            byte[] original = BuildMinimalDng();
            File.WriteAllBytes(path, original);
            string originalHash = Sha256(path);
            string backup = Path.Combine(_directory, "backupORIG.DNG");

            var result = DngMetadataEditor.InjectFujifilmMetadata(
                path,
                outputFolder: null,
                createBackup: true,
                isOriginallyDng: true);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.True(File.Exists(backup));
            Assert.Equal(originalHash, Sha256(backup));
            Assert.NotEqual(originalHash, Sha256(path));
        }

        #endregion

        #region E1-015 / IS-008 - RAF metadata writer

        [Fact]
        public void RafMetadataModifier_PatchModelOnly_OversizedModelCount_DoesNotWriteOutsideApp1()
        {
            string path = Path.Combine(_directory, "oversized-count.RAF");
            WriteRafWithApp1(path, modelCount: 4096, modelVal: 64);

            Assert.True(RafMetadataModifier.PatchModelOnly(path, "X-T5"));

            long app1End = TiffBase + App1DataLen;
            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal(0xAA, bytes[app1End + 1]);
            Assert.Equal(0xAA, bytes[app1End + 32]);
            Assert.Empty(Directory.GetFiles(_directory, "*fujify-tmp*"));
        }

        [Fact]
        public void RafMetadataModifier_PatchModelOnly_WrappingJpegLength_DoesNotPatchApp1()
        {
            string path = Path.Combine(_directory, "jpeg-overflow.RAF");
            // jpegOff + jpegLen wraps to 0 in uint, so the old guard passed and the APP1
            // Model entry was rewritten; the corrected ulong guard rejects the header.
            WriteRafWithApp1(path, modelCount: 16, modelVal: 64, jpegLenOverride: 0xFFFFFF00);

            Assert.True(RafMetadataModifier.PatchModelOnly(path, "X-T5"));

            byte[] bytes = File.ReadAllBytes(path);
            for (int i = 0; i < 16; i++)
            {
                Assert.Equal(0xAA, bytes[TiffBase + 64 + i]);
            }
        }

        [Fact]
        public void RafMetadataModifier_PatchModelOnly_InvalidTiffHeader_LeavesFileUnchanged()
        {
            string path = Path.Combine(_directory, "invalid-tiff.RAF");
            WriteRafWithApp1(path, modelCount: 16, modelVal: 64, invalidTiffHeader: true);
            string before = Sha256(path);

            Assert.False(RafMetadataModifier.PatchModelOnly(path, "X-T5"));

            Assert.Equal(before, Sha256(path));
            Assert.Empty(Directory.GetFiles(_directory, "*fujify-tmp*"));
        }

        [Fact]
        public void RafMetadataModifier_PatchModelOnly_ValidRaf_PatchesHeaderAndApp1()
        {
            string path = Path.Combine(_directory, "valid.RAF");
            WriteRafWithApp1(path, modelCount: 16, modelVal: 64);

            Assert.True(RafMetadataModifier.PatchModelOnly(path, "X-T5"));

            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal("X-T5", Encoding.ASCII.GetString(bytes, 0x1C, 4));
            Assert.Equal("X-T5", Encoding.ASCII.GetString(bytes, (int)TiffBase + 64, 4));
            Assert.Empty(Directory.GetFiles(_directory, "*fujify-tmp*"));
        }

        #endregion

        #region E1-029 - metadata migration failure is surfaced

        [Fact]
        public void RafConverter_FinalizeConvertedRaf_MetadataMigrationFailure_IsSurfacedAsWarning()
        {
            string output = Path.Combine(_directory, "converted.RAF");
            File.WriteAllBytes(output, new byte[RafHeaderSize]);
            string missingSource = Path.Combine(_directory, "missing.CR2");

            string? previousOverride = AppLog.LogDirectoryOverride;
            AppLog.LogDirectoryOverride = Path.Combine(_directory, "logs");
            try
            {
                var result = RafConverterService.FinalizeConvertedRaf(output, missingSource);

                Assert.True(result.Success);
                Assert.Equal(output, result.OutputRafPath);
                Assert.NotNull(result.Warning);
                Assert.Contains("Metadata migration", result.Warning);
            }
            finally
            {
                AppLog.LogDirectoryOverride = previousOverride;
            }
        }

        #endregion

        #region Builders

        private static byte[] BuildMinimalDng()
        {
            byte[] dng = BuildLittleEndianTiff(
                new (ushort, ushort, uint, uint)[]
                {
                    (DngMetadataEditor.TagMake, DngMetadataEditor.TypeAscii, 9, 64),
                    (0x0100, DngMetadataEditor.TypeLong, 1, 100) // ImageWidth, inline
                },
                totalLength: 128);
            Encoding.ASCII.GetBytes("FUJIFILM\0").CopyTo(dng, 64);
            return dng;
        }

        private static byte[] BuildLittleEndianTiff(
            IReadOnlyList<(ushort Tag, ushort Type, uint Count, uint Value)> entries,
            int totalLength)
        {
            byte[] tiff = new byte[totalLength];
            tiff[0] = (byte)'I';
            tiff[1] = (byte)'I';
            WriteLe16(tiff, 2, 42);
            WriteLe32(tiff, 4, 8);
            WriteLe16(tiff, 8, (ushort)entries.Count);
            int pos = 10;
            foreach (var entry in entries)
            {
                WriteLe16(tiff, pos, entry.Tag);
                WriteLe16(tiff, pos + 2, entry.Type);
                WriteLe32(tiff, pos + 4, entry.Count);
                WriteLe32(tiff, pos + 8, entry.Value);
                pos += 12;
            }
            WriteLe32(tiff, pos, 0); // no next IFD
            return tiff;
        }

        private static byte[] BuildCiff(ushort tag, uint offset, uint length, byte[]? data = null)
        {
            // 26-byte CIFF header + 2-byte entry count + one 10-byte entry + payload
            // + the trailing 4-byte directory offset (0).
            int payloadLen = data?.Length ?? 0;
            byte[] crw = new byte[26 + 2 + 10 + payloadLen + 4];
            crw[0] = (byte)'I';
            crw[1] = (byte)'I';
            Encoding.ASCII.GetBytes("HEAPCCDR").CopyTo(crw, 6);
            WriteLe16(crw, 26, 1);
            WriteLe16(crw, 28, tag);
            WriteLe32(crw, 30, length);
            WriteLe32(crw, 34, offset);
            data?.CopyTo(crw, 38);
            WriteLe32(crw, crw.Length - 4, 0); // directory at block start
            return crw;
        }

        /// <summary>
        /// Builds a 148-byte RAF header whose JPEG at <see cref="JpegOff"/> contains one
        /// APP1 Exif segment with a single IFD0 Model entry, plus 0xAA filler after it.
        /// </summary>
        private static void WriteRafWithApp1(
            string path,
            uint modelCount,
            uint modelVal,
            uint jpegLenOverride = 0,
            bool invalidTiffHeader = false)
        {
            byte[] tiff = new byte[App1DataLen];
            Array.Fill(tiff, (byte)0xAA);
            if (invalidTiffHeader)
            {
                tiff[0] = (byte)'X';
                tiff[1] = (byte)'X';
            }
            else
            {
                tiff[0] = (byte)'I';
                tiff[1] = (byte)'I';
                WriteLe16(tiff, 2, 42);
                WriteLe32(tiff, 4, 8);
                WriteLe16(tiff, 8, 1);
                WriteLe16(tiff, 10, 0x0110); // Model
                WriteLe16(tiff, 12, 2);      // ASCII
                WriteLe32(tiff, 14, modelCount);
                WriteLe32(tiff, 18, modelVal);
                WriteLe32(tiff, 22, 0);      // no next IFD
            }

            int mLen = 8 + App1DataLen;
            using var jpeg = new MemoryStream();
            jpeg.WriteByte(0xFF);
            jpeg.WriteByte(0xD8);
            jpeg.WriteByte(0xFF);
            jpeg.WriteByte(0xE1);
            jpeg.WriteByte((byte)(mLen >> 8));
            jpeg.WriteByte((byte)mLen);
            jpeg.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
            jpeg.Write(tiff);

            byte[] jpegBytes = jpeg.ToArray();
            int filler = 2048;
            byte[] raf = new byte[JpegOff + jpegBytes.Length + filler];
            Array.Fill(raf, (byte)0xAA, (int)(JpegOff + jpegBytes.Length), filler);
            Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ").CopyTo(raf, 0);
            WriteBe32(raf, 0x54, JpegOff);
            WriteBe32(raf, 0x58, jpegLenOverride != 0 ? jpegLenOverride : (uint)jpegBytes.Length);
            jpegBytes.CopyTo(raf, JpegOff);
            File.WriteAllBytes(path, raf);
        }

        private static byte[] BuildExifJpeg(byte[] tiff)
        {
            int mLen = 8 + tiff.Length;
            using var ms = new MemoryStream();
            ms.WriteByte(0xFF);
            ms.WriteByte(0xD8);
            ms.WriteByte(0xFF);
            ms.WriteByte(0xE1);
            ms.WriteByte((byte)(mLen >> 8));
            ms.WriteByte((byte)mLen);
            ms.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
            ms.Write(tiff);
            ms.WriteByte(0xFF);
            ms.WriteByte(0xD9);
            return ms.ToArray();
        }

        private static void WriteBe32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static void WriteBe16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)(value >> 8);
            buffer[offset + 1] = (byte)value;
        }

        private static void WriteLe16(byte[] buffer, int offset, ushort value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
        }

        private static void WriteLe32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static string Sha256(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }

        private static long AllocatedBytes(Action action)
        {
            action(); // warm up JIT/code paths before measuring
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        #endregion
    }
}
