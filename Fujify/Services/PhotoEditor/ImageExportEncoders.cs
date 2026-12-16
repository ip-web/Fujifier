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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Handles 16-bit RGB TIFF writing, JPEG EXIF Author injection, and cross-platform HEIC encoding
    /// without adding external heavy dependencies.
    /// </summary>
    internal static class ImageExportEncoders
    {
        /// <summary>S28: inserts a complete TIFF EXIF packet as the JPEG's
        /// APP1 segment, replacing any existing EXIF APP1.</summary>
        public static byte[] InjectJpegExifPacket(byte[] jpeg, byte[] tiffExif)
        {
            if (tiffExif == null || tiffExif.Length < 8 || jpeg == null ||
                jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            {
                return jpeg ?? Array.Empty<byte>();
            }

            const int maxPayload = 65533;
            if (tiffExif.Length + 6 > maxPayload)
            {
                return jpeg;
            }

            var output = new MemoryStream(jpeg.Length + tiffExif.Length + 12);
            output.WriteByte(0xFF);
            output.WriteByte(0xD8);

            int pos = 2;
            while (pos + 4 <= jpeg.Length && jpeg[pos] == 0xFF)
            {
                byte marker = jpeg[pos + 1];
                if (marker == 0xDA || marker == 0xD9)
                {
                    break;
                }
                int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                if (length < 2 || pos + 2 + length > jpeg.Length)
                {
                    break;
                }
                bool isExif = marker == 0xE1 && length >= 8 &&
                    jpeg[pos + 4] == (byte)'E' && jpeg[pos + 5] == (byte)'x' &&
                    jpeg[pos + 6] == (byte)'i' && jpeg[pos + 7] == (byte)'f' &&
                    jpeg[pos + 8] == 0 && jpeg[pos + 9] == 0;
                if (!isExif)
                {
                    output.Write(jpeg, pos, 2 + length);
                }
                pos += 2 + length;
            }

            int payloadLength = 2 + 6 + tiffExif.Length;
            output.WriteByte(0xFF);
            output.WriteByte(0xE1);
            output.WriteByte((byte)(payloadLength >> 8));
            output.WriteByte((byte)payloadLength);
            output.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
            output.Write(tiffExif, 0, tiffExif.Length);
            if (pos < jpeg.Length)
            {
                output.Write(jpeg, pos, jpeg.Length - pos);
            }
            return output.ToArray();
        }

        /// <summary>S28: inserts the source EXIF into a HEIC as an
        /// `Exif` metadata item. Implemented below the box helpers.</summary>
        public static void InjectHeifExif(string path, byte[] tiffExif)
        {
            if (tiffExif == null || tiffExif.Length < 8 || !File.Exists(path))
            {
                return;
            }
            File.WriteAllBytes(path, HeifExifInjector.Inject(File.ReadAllBytes(path), tiffExif));
        }

        public static byte[] InjectJpegExifAuthor(byte[] jpegBytes, string? author)
        {
            if (string.IsNullOrWhiteSpace(author) ||
                jpegBytes.Length < 4 ||
                jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8)
            {
                return jpegBytes;
            }

            // Build minimal TIFF little-endian IFD0 for APP1 ("Exif\0\0")
            byte[] tiffExif = BuildMinimalExifTiffHeader(author.Trim());
            int app1PayloadLen = 2 + 6 + tiffExif.Length; // length field + "Exif\0\0" + TIFF
            if (app1PayloadLen > 65535)
            {
                return jpegBytes;
            }

            using var ms = new MemoryStream(jpegBytes.Length + app1PayloadLen + 2);
            ms.WriteByte(0xFF);
            ms.WriteByte(0xD8);

            // APP1 marker
            ms.WriteByte(0xFF);
            ms.WriteByte(0xE1);
            ms.WriteByte((byte)((app1PayloadLen >> 8) & 0xFF));
            ms.WriteByte((byte)(app1PayloadLen & 0xFF));
            ms.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
            ms.Write(tiffExif);

            // Remainder of JPEG after SOI (0xFF 0xD8)
            ms.Write(jpegBytes, 2, jpegBytes.Length - 2);
            return ms.ToArray();
        }

        private static byte[] BuildMinimalExifTiffHeader(string author)
        {
            byte[] softwareBytes = Encoding.UTF8.GetBytes("Fujifier\0");
            byte[] artistBytes = Encoding.UTF8.GetBytes(author + "\0");

            // 8-byte TIFF header + 2-byte count + 2*12 IFD entries + 4-byte next IFD (0)
            const uint ifdOffset = 8;
            const ushort entryCount = 2;
            uint dataOffset = ifdOffset + 2 + entryCount * 12 + 4;
            uint softwareOffset = dataOffset;
            uint artistOffset = softwareOffset + (uint)softwareBytes.Length;

            using var ms = new MemoryStream((int)(artistOffset + artistBytes.Length));
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

            // Little-endian TIFF header
            bw.Write((byte)'I');
            bw.Write((byte)'I');
            bw.Write((ushort)42);
            bw.Write(ifdOffset);

            bw.Write(entryCount);

            // Tag 0x0131: Software (ASCII=2)
            bw.Write((ushort)0x0131);
            bw.Write((ushort)2);
            bw.Write((uint)softwareBytes.Length);
            if (softwareBytes.Length <= 4)
            {
                bw.Write(softwareBytes);
                for (int i = softwareBytes.Length; i < 4; i++) bw.Write((byte)0);
            }
            else
            {
                bw.Write(softwareOffset);
            }

            // Tag 0x013B: Artist / Author (ASCII=2)
            bw.Write((ushort)0x013B);
            bw.Write((ushort)2);
            bw.Write((uint)artistBytes.Length);
            if (artistBytes.Length <= 4)
            {
                bw.Write(artistBytes);
                for (int i = artistBytes.Length; i < 4; i++) bw.Write((byte)0);
            }
            else
            {
                bw.Write(artistOffset);
            }

            bw.Write((uint)0); // Next IFD = 0

            if (softwareBytes.Length > 4) bw.Write(softwareBytes);
            if (artistBytes.Length > 4) bw.Write(artistBytes);

            bw.Flush();
            return ms.ToArray();
        }

        public static void WriteRgb16Tiff(float[] displayRgb, int width, int height, string outputPath, string? author, byte[]? iccProfile = null)
        {
            var entries = new List<(ushort tag, ushort type, uint count, uint inlineOrVal, byte[]? extra)>();

            byte[] bitsPerSample = new byte[6];
            BitConverter.GetBytes((ushort)16).CopyTo(bitsPerSample, 0);
            BitConverter.GetBytes((ushort)16).CopyTo(bitsPerSample, 2);
            BitConverter.GetBytes((ushort)16).CopyTo(bitsPerSample, 4);

            long pixelByteCountLong = (long)width * height * 3 * 2;
            if (pixelByteCountLong > uint.MaxValue - 4096)
            {
                throw new InvalidOperationException("Image exceeds standard 4 GB TIFF limit.");
            }
            uint pixelByteCount = (uint)pixelByteCountLong;

            byte[] softwareBytes = Encoding.UTF8.GetBytes("Fujifier\0");
            string? trimmedAuthor = string.IsNullOrWhiteSpace(author) ? null : author.Trim();
            byte[]? artistBytes = trimmedAuthor != null ? Encoding.UTF8.GetBytes(trimmedAuthor + "\0") : null;

            entries.Add((0x0100, 4, 1, (uint)width, null));                          // ImageWidth
            entries.Add((0x0101, 4, 1, (uint)height, null));                         // ImageLength
            entries.Add((0x0102, 3, 3, 0, bitsPerSample));                           // BitsPerSample [16,16,16]
            entries.Add((0x0103, 3, 1, 1, null));                                    // Compression = None
            entries.Add((0x0106, 3, 1, 2, null));                                    // PhotometricInterpretation = RGB
            entries.Add((0x0111, 4, 1, 0, null));                                    // StripOffsets (patched below)
            entries.Add((0x0115, 3, 1, 3, null));                                    // SamplesPerPixel = 3
            entries.Add((0x0116, 4, 1, (uint)height, null));                         // RowsPerStrip
            entries.Add((0x0117, 4, 1, pixelByteCount, null));                       // StripByteCounts
            entries.Add((0x011C, 3, 1, 1, null));                                    // PlanarConfiguration = Chunky
            entries.Add((0x0131, 2, (uint)softwareBytes.Length, 0, softwareBytes));  // Software
            if (artistBytes != null)
            {
                entries.Add((0x013B, 2, (uint)artistBytes.Length, 0, artistBytes));  // Artist
            }
            if (iccProfile != null && iccProfile.Length > 0)
            {
                entries.Add((0x8773, 7, (uint)iccProfile.Length, 0, iccProfile));    // ICC Profile
            }

            entries.Sort((a, b) => a.tag.CompareTo(b.tag));

            const uint ifdOffset = 8;
            uint ifdSize = 2 + (uint)entries.Count * 12 + 4;
            uint extraOffset = ifdOffset + ifdSize;

            var extraChunks = new List<(int index, uint offset, byte[] data)>();
            uint cursor = extraOffset;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e.extra != null && e.extra.Length > 4)
                {
                    cursor = (cursor + 3u) & ~3u;
                    extraChunks.Add((i, cursor, e.extra));
                    entries[i] = (e.tag, e.type, e.count, cursor, e.extra);
                    cursor += (uint)e.extra.Length;
                }
                else if (e.extra != null)
                {
                    uint packed = 0;
                    for (int b = 0; b < e.extra.Length; b++)
                    {
                        packed |= ((uint)e.extra[b]) << (8 * b);
                    }
                    entries[i] = (e.tag, e.type, e.count, packed, null);
                }
            }

            // Align pixel strip on 4-byte boundary
            uint pad = (4 - (cursor % 4)) % 4;
            uint pixelDataOffset = cursor + pad;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].tag == 0x0111)
                {
                    var e = entries[i];
                    entries[i] = (e.tag, e.type, e.count, pixelDataOffset, null);
                    break;
                }
            }

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
            using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: false);

            // Header
            bw.Write((byte)'I');
            bw.Write((byte)'I');
            bw.Write((ushort)42);
            bw.Write(ifdOffset);

            // IFD0
            bw.Write((ushort)entries.Count);
            foreach (var e in entries)
            {
                bw.Write(e.tag);
                bw.Write(e.type);
                bw.Write(e.count);
                bw.Write(e.inlineOrVal);
            }
            bw.Write((uint)0);

            uint written = extraOffset;
            foreach (var chunk in extraChunks)
            {
                while (written < chunk.offset)
                {
                    bw.Write((byte)0);
                    written++;
                }
                bw.Write(chunk.data);
                written += (uint)chunk.data.Length;
            }
            for (uint p = 0; p < pad; p++)
            {
                bw.Write((byte)0);
            }

            // Write 16-bit/channel RGB pixels row by row
            byte[] rowBuf = new byte[width * 6];
            for (int y = 0; y < height; y++)
            {
                int rowSrc = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    int s = rowSrc + x * 3;
                    int d = x * 6;
                    ushort r16 = (ushort)Math.Clamp((int)MathF.Round(Math.Clamp(displayRgb[s], 0f, 1f) * 65535f), 0, 65535);
                    ushort g16 = (ushort)Math.Clamp((int)MathF.Round(Math.Clamp(displayRgb[s + 1], 0f, 1f) * 65535f), 0, 65535);
                    ushort b16 = (ushort)Math.Clamp((int)MathF.Round(Math.Clamp(displayRgb[s + 2], 0f, 1f) * 65535f), 0, 65535);

                    rowBuf[d] = (byte)(r16 & 0xFF);
                    rowBuf[d + 1] = (byte)(r16 >> 8);
                    rowBuf[d + 2] = (byte)(g16 & 0xFF);
                    rowBuf[d + 3] = (byte)(g16 >> 8);
                    rowBuf[d + 4] = (byte)(b16 & 0xFF);
                    rowBuf[d + 5] = (byte)(b16 >> 8);
                }
                bw.Write(rowBuf);
            }
            bw.Flush();
        }

        /// <summary>
        /// Quantizes encoded RGB floats to 8-bit RGBA, optionally with triangular
        /// (TPDF) dither at one 8-bit step. The hash is deterministic per pixel
        /// and channel, so the same image always dithers the same way.
        /// </summary>
        public static byte[] ToRgba8(float[] encodedRgb, int width, int height, bool dither)
        {
            var rgba = new byte[width * height * 4];
            Parallel.For(0, height, y =>
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    int s = (row + x) * 3;
                    int d = (row + x) * 4;
                    rgba[d] = Quantize8(encodedRgb[s], x, y, 0, dither);
                    rgba[d + 1] = Quantize8(encodedRgb[s + 1], x, y, 1, dither);
                    rgba[d + 2] = Quantize8(encodedRgb[s + 2], x, y, 2, dither);
                    rgba[d + 3] = 255;
                }
            });
            return rgba;
        }

        private static byte Quantize8(float value, int x, int y, int channel, bool dither)
        {
            float scaled = Math.Clamp(value, 0f, 1f) * 255f;
            if (dither)
            {
                float first = Hash01(x, y, channel, 0x9E3779B1u);
                float second = Hash01(x, y, channel, 0x85EBCA77u);
                scaled += (first - second) * 0.5f;
            }
            int q = (int)MathF.Round(scaled);
            return (byte)Math.Clamp(q, 0, 255);
        }

        private static float Hash01(int x, int y, int channel, uint salt)
        {
            uint h = (uint)x * 0x8DA6B343u ^ (uint)y * 0xD8163841u ^ (uint)channel * 0xCB1AB31Fu ^ salt;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            h *= 0x846CA68Bu;
            h ^= h >> 16;
            return (h & 0xFFFFFFu) / 16777216f;
        }

        /// <summary>Embeds an ICC profile into a JPEG as APP2 ICC_PROFILE segments.</summary>
        public static byte[] InjectJpegIccProfile(byte[] jpeg, byte[]? iccProfile)
        {
            if (iccProfile == null || iccProfile.Length == 0 || jpeg == null || jpeg.Length < 4 ||
                jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            {
                return jpeg ?? Array.Empty<byte>();
            }

            const int maxPayload = 65519;
            int count = (iccProfile.Length + maxPayload - 1) / maxPayload;
            if (count > 255)
            {
                throw new InvalidOperationException("ICC profile is too large for JPEG APP2 segments.");
            }

            using var ms = new MemoryStream(jpeg.Length + iccProfile.Length + count * 20 + 2);
            ms.WriteByte(0xFF);
            ms.WriteByte(0xD8);

            for (int i = 0; i < count; i++)
            {
                int offset = i * maxPayload;
                int length = Math.Min(maxPayload, iccProfile.Length - offset);
                ms.WriteByte(0xFF);
                ms.WriteByte(0xE2);
                int segmentLength = 2 + 12 + 2 + length;
                ms.WriteByte((byte)(segmentLength >> 8));
                ms.WriteByte((byte)segmentLength);
                ms.Write(Encoding.ASCII.GetBytes("ICC_PROFILE\0"));
                ms.WriteByte((byte)(i + 1));
                ms.WriteByte((byte)count);
                ms.Write(iccProfile, offset, length);
            }

            ms.Write(jpeg, 2, jpeg.Length - 2);
            return ms.ToArray();
        }

        /// <summary>
        /// Embeds an ICC profile into a PNG as an iCCP chunk, removing any sRGB or
        /// pre-existing iCCP chunk so only one colour description remains.
        /// </summary>
        public static byte[] InjectPngIccProfile(byte[] png, byte[]? iccProfile)
        {
            if (iccProfile == null || iccProfile.Length == 0 || png == null || png.Length < 8)
            {
                return png ?? Array.Empty<byte>();
            }

            byte[] compressed;
            using (var raw = new MemoryStream())
            {
                using (var zlib = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                {
                    zlib.Write(iccProfile, 0, iccProfile.Length);
                }
                compressed = raw.ToArray();
            }

            byte[] name = Encoding.ASCII.GetBytes("ICC Profile");
            var data = new byte[name.Length + 1 + 1 + compressed.Length];
            name.CopyTo(data, 0);
            data[name.Length] = 0;
            data[name.Length + 1] = 0;
            compressed.CopyTo(data, name.Length + 2);

            using var output = new MemoryStream(png.Length + data.Length + 16);
            output.Write(png, 0, 8);

            int pos = 8;
            bool inserted = false;
            while (pos + 12 <= png.Length)
            {
                int length = ReadBigEndian32(png, pos);
                if (length < 0 || pos + 12 + length > png.Length)
                {
                    break;
                }

                string type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "iCCP" || type == "sRGB")
                {
                    pos += 12 + length;
                    continue;
                }

                if ((type == "IDAT" || type == "IEND") && !inserted)
                {
                    WritePngChunk(output, "iCCP", data);
                    inserted = true;
                }

                output.Write(png, pos, 12 + length);
                pos += 12 + length;
            }

            if (pos < png.Length)
            {
                output.Write(png, pos, png.Length - pos);
            }

            return output.ToArray();
        }

        private static int ReadBigEndian32(byte[] buffer, int offset)
        {
            return (buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3];
        }

        private static void WritePngChunk(Stream output, string type, byte[] data)
        {
            WriteBigEndian32(output, (uint)data.Length);
            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes, 0, 4);
            output.Write(data, 0, data.Length);
            uint crc = Crc32(typeBytes, data);
            WriteBigEndian32(output, crc);
        }

        private static void WriteBigEndian32(Stream output, uint value)
        {
            output.WriteByte((byte)(value >> 24));
            output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 8));
            output.WriteByte((byte)value);
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }

        private static uint Crc32(byte[] first, byte[] second)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < first.Length; i++)
            {
                crc = CrcTable[(crc ^ first[i]) & 0xFF] ^ (crc >> 8);
            }
            for (int i = 0; i < second.Length; i++)
            {
                crc = CrcTable[(crc ^ second[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }

        public static void EncodeHeic(byte[] rgba, int width, int height, int quality, string outputPath, string? author)
        {
            int clampedQ = Math.Clamp(quality, 50, 100);

            // 1. Try SkiaSharp native HEIF codec (supported on iOS / Android / some macOS builds)
            try
            {
                var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
                using var skData = SKData.CreateCopy(rgba);
                using var image = SKImage.FromPixels(info, skData, width * 4);
                using var encoded = image.Encode(SKEncodedImageFormat.Heif, clampedQ);
                if (encoded != null && encoded.Size > 0)
                {
                    using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    encoded.SaveTo(fs);
                    return;
                }
            }
            catch { }

            // 2. Windows native WIC HEIF encoder (Windows 10/11 HEIF Image Extension)
            if (OperatingSystem.IsWindows())
            {
                WicHeifHelper.EncodeRgbaToHeic(rgba, width, height, clampedQ, outputPath);
                return;
            }

            // 3. macOS built-in sips encoder
            if (OperatingSystem.IsMacOS())
            {
                EncodeViaTempPngAndTool(rgba, width, height, outputPath, "/usr/bin/sips",
                    (tmpPng, outHeic) => $"-s format heic -s formatOptions {clampedQ} \"{tmpPng}\" --out \"{outHeic}\"");
                return;
            }

            // 4. Linux CLI tools (heif-enc / magick)
            if (TryEncodeViaTool(rgba, width, height, outputPath, "heif-enc",
                (tmpPng, outHeic) => $"-q {clampedQ} -o \"{outHeic}\" \"{tmpPng}\""))
            {
                return;
            }
            if (TryEncodeViaTool(rgba, width, height, outputPath, "magick",
                (tmpPng, outHeic) => $"\"{tmpPng}\" -quality {clampedQ} \"{outHeic}\""))
            {
                return;
            }

            throw new NotSupportedException("HEIC export requires libheif ('heif-enc') or ImageMagick ('magick') on this system.");
        }

        private static bool TryEncodeViaTool(byte[] rgba, int width, int height, string outputPath, string tool, Func<string, string, string> argsFactory)
        {
            try
            {
                EncodeViaTempPngAndTool(rgba, width, height, outputPath, tool, argsFactory);
                return File.Exists(outputPath) && new FileInfo(outputPath).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        internal static void EncodeViaTempPngAndTool(
            byte[] rgba, int width, int height, string outputPath, string tool,
            Func<string, string, string> argsFactory, ProcessRunner? runner = null)
        {
            string tmpPng = outputPath + $".heic_src_{Guid.NewGuid():N}.png";
            try
            {
                var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
                using var skData = SKData.CreateCopy(rgba);
                using var image = SKImage.FromPixels(info, skData, width * 4);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                using (var fs = new FileStream(tmpPng, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    png.SaveTo(fs);
                }

                // ProcessRunner drains stdout and stderr asynchronously and kills the tree
                // after its timeout; a tool that logs more than the pipe buffer cannot wedge us.
                var result = (runner ?? new ProcessRunner())
                    .Run(tool, argsFactory(tmpPng, outputPath));
                if (result.ExitCode != 0 || !File.Exists(outputPath))
                {
                    throw new InvalidOperationException($"HEIC encoding via {tool} failed: {result.Error}");
                }
            }
            finally
            {
                if (File.Exists(tmpPng))
                {
                    try { File.Delete(tmpPng); } catch { }
                }
            }
        }

        internal static class WicHeifHelper
        {
            private static readonly Guid CLSID_WICImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
            private static readonly Guid IID_IWICImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
            private static readonly Guid GUID_ContainerFormatHeif = new("e1e62521-6787-405b-a339-500715b5763f");
            private static readonly Guid GUID_WICPixelFormat24bppBGR = new("6fddc324-4e03-4bfe-b185-3d77768dc90c");
            private static readonly Guid GUID_WICPixelFormat32bppBGRA = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");

            private const uint CLSCTX_INPROC_SERVER = 1;
            private const uint GENERIC_WRITE = 0x40000000;
            private const uint WICBitmapEncoderNoCache = 2;

            [DllImport("ole32.dll")]
            private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

            [DllImport("ole32.dll")]
            private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate uint ReleaseDelegate(IntPtr self);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateEncoderDelegate(IntPtr self, ref Guid containerFormat, IntPtr vendor, out IntPtr encoder);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateStreamDelegate(IntPtr self, out IntPtr stream);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int StreamInitFromFilenameDelegate(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string fileName, uint desiredAccess);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int EncoderInitDelegate(IntPtr self, IntPtr stream, uint cacheOption);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int EncoderCreateFrameDelegate(IntPtr self, out IntPtr frame, out IntPtr propBag);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CommitDelegate(IntPtr self);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int FrameInitDelegate(IntPtr self, IntPtr propBag);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int FrameSetSizeDelegate(IntPtr self, uint w, uint h);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int FrameSetPixelFormatDelegate(IntPtr self, ref Guid pixelFormat);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateBitmapFromMemoryDelegate(IntPtr self, uint w, uint h, ref Guid pixelFormat, uint cbStride, uint cbBufferSize, [In] byte[] buffer, out IntPtr bitmap);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int FrameWritePixelsDelegate(IntPtr self, uint lineCount, uint cbStride, uint cbBufferSize, [In] byte[] pixels);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int FrameWriteSourceDelegate(IntPtr self, IntPtr bitmapSource, IntPtr rect);

            // IPropertyBag2::Write is slot 4 (after QueryInterface, AddRef, Release, Read).
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int PropertyBagWriteDelegate(
                IntPtr self, uint cProperties, IntPtr pPropBag, IntPtr pVarValue);

            [StructLayout(LayoutKind.Sequential)]
            private struct PropBag2
            {
                public uint dwType;      // PROPBAG2_TYPE_DATA
                public ushort vt;        // VT_R4
                public ushort cfType;
                public uint dwHint;
                public IntPtr pstrName;
                public Guid clsid;
            }

            [StructLayout(LayoutKind.Explicit, Size = 24)]
            private struct VariantFloat
            {
                [FieldOffset(0)] public ushort vt;      // VT_R4
                [FieldOffset(8)] public float fltVal;   // union starts at offset 8
            }

            private const ushort VT_R4 = 4;
            private const uint PROPBAG2_TYPE_DATA = 1;

            private static void WriteImageQuality(IntPtr propBag, int quality)
            {
                IntPtr name = Marshal.StringToCoTaskMemUni("ImageQuality");
                IntPtr propPtr = Marshal.AllocHGlobal(Marshal.SizeOf<PropBag2>());
                IntPtr valuePtr = Marshal.AllocHGlobal(Marshal.SizeOf<VariantFloat>());
                try
                {
                    var prop = new PropBag2
                    {
                        dwType = PROPBAG2_TYPE_DATA,
                        vt = VT_R4,
                        pstrName = name
                    };
                    Marshal.StructureToPtr(prop, propPtr, false);
                    var value = new VariantFloat
                    {
                        vt = VT_R4,
                        fltVal = Math.Clamp(quality, 0, 100) / 100f
                    };
                    Marshal.StructureToPtr(value, valuePtr, false);
                    CheckHr(
                        GetVtbl<PropertyBagWriteDelegate>(propBag, 4)(propBag, 1, propPtr, valuePtr),
                        "PropertyBag.Write(ImageQuality)");
                }
                finally
                {
                    Marshal.FreeHGlobal(valuePtr);
                    Marshal.FreeHGlobal(propPtr);
                    Marshal.FreeCoTaskMem(name);
                }
            }

            private static T GetVtbl<T>(IntPtr comPtr, int slot) where T : Delegate
            {
                IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
                IntPtr fn = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
                return Marshal.GetDelegateForFunctionPointer<T>(fn);
            }

            private static void SafeRelease(IntPtr comPtr)
            {
                if (comPtr != IntPtr.Zero)
                {
                    GetVtbl<ReleaseDelegate>(comPtr, 2)(comPtr);
                }
            }

            private static void CheckHr(int hr, string step)
            {
                if (hr < 0)
                {
                    if ((uint)hr == 0x88982F50)
                    {
                        throw new NotSupportedException("Windows HEIF Image Extension is not installed on this PC.");
                    }
                    Marshal.ThrowExceptionForHR(hr);
                    throw new InvalidOperationException($"WIC {step} failed (0x{(uint)hr:X8}).");
                }
            }

            public static void EncodeRgbaToHeic(byte[] rgba, int width, int height, int quality, string outputPath)
            {
                CoInitializeEx(IntPtr.Zero, 0);

                Guid factoryClsid = CLSID_WICImagingFactory;
                Guid factoryIid = IID_IWICImagingFactory;
                CheckHr(CoCreateInstance(ref factoryClsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref factoryIid, out IntPtr factory), "CoCreateInstance");

                IntPtr stream = IntPtr.Zero;
                IntPtr encoder = IntPtr.Zero;
                IntPtr frame = IntPtr.Zero;
                IntPtr propBag = IntPtr.Zero;
                IntPtr bitmap = IntPtr.Zero;

                try
                {
                    CheckHr(GetVtbl<CreateStreamDelegate>(factory, 14)(factory, out stream), "CreateStream");
                    CheckHr(GetVtbl<StreamInitFromFilenameDelegate>(stream, 15)(stream, outputPath, GENERIC_WRITE), "InitializeFromFilename");

                    Guid container = GUID_ContainerFormatHeif;
                    CheckHr(GetVtbl<CreateEncoderDelegate>(factory, 8)(factory, ref container, IntPtr.Zero, out encoder), "CreateEncoder(HEIF)");
                    CheckHr(GetVtbl<EncoderInitDelegate>(encoder, 3)(encoder, stream, WICBitmapEncoderNoCache), "Encoder.Initialize");
                    CheckHr(GetVtbl<EncoderCreateFrameDelegate>(encoder, 10)(encoder, out frame, out propBag), "Encoder.CreateNewFrame");
                    WriteImageQuality(propBag, quality);

                    // Frame initialization & size
                    CheckHr(GetVtbl<FrameInitDelegate>(frame, 3)(frame, propBag), "Frame.Initialize");
                    CheckHr(GetVtbl<FrameSetSizeDelegate>(frame, 4)(frame, (uint)width, (uint)height), "Frame.SetSize");

                    Guid targetFmt = GUID_WICPixelFormat32bppBGRA;
                    CheckHr(GetVtbl<FrameSetPixelFormatDelegate>(frame, 6)(frame, ref targetFmt), "Frame.SetPixelFormat");

                    // Convert Rgba8888 -> 32bpp BGRA and let WIC WriteSource handle encoder-preferred format conversion
                    int stride = width * 4;
                    byte[] bgra = new byte[stride * height];
                    int pixelCount = width * height;
                    for (int i = 0; i < pixelCount; i++)
                    {
                        int idx = i * 4;
                        bgra[idx] = rgba[idx + 2];
                        bgra[idx + 1] = rgba[idx + 1];
                        bgra[idx + 2] = rgba[idx];
                        bgra[idx + 3] = rgba[idx + 3];
                    }

                    Guid srcFmt = GUID_WICPixelFormat32bppBGRA;
                    CheckHr(GetVtbl<CreateBitmapFromMemoryDelegate>(factory, 20)(
                        factory, (uint)width, (uint)height, ref srcFmt, (uint)stride, (uint)bgra.Length, bgra, out bitmap),
                        "CreateBitmapFromMemory");

                    CheckHr(GetVtbl<FrameWriteSourceDelegate>(frame, 11)(frame, bitmap, IntPtr.Zero), "Frame.WriteSource");
                    CheckHr(GetVtbl<CommitDelegate>(frame, 12)(frame), "Frame.Commit");
                    CheckHr(GetVtbl<CommitDelegate>(encoder, 11)(encoder), "Encoder.Commit");
                }
                finally
                {
                    SafeRelease(bitmap);
                    SafeRelease(propBag);
                    SafeRelease(frame);
                    SafeRelease(encoder);
                    SafeRelease(stream);
                    SafeRelease(factory);
                }
            }
        }
    }
}
