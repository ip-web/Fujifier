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
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using Fujify.Services.PhotoEditor;
using SkiaSharp;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// C3b: Adobe .xmp embedded-LUT import. The RGB-table fixtures are built
    /// in-test by reverse-encoding a known BTT_RGB_TABLE v1 payload (base85 +
    /// zlib) so no upstream asset is committed. Covers the base85 decoder,
    /// the inflate path, table layout, the no-table rejection for recipes,
    /// and the unchanged .cube/.png routes.
    /// </summary>
    [Trait("Category", "Fast")]
    public class LutImportXmpTests
    {
        private const string Base85EncodeTable =
            "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ.-:+=^!/*?`'|()[]{}@%$#";

        [Theory]
        [InlineData("", new byte[0])]
        [InlineData("0", new byte[0])]
        [InlineData("00", new byte[] { 0x00 })]
        [InlineData("10", new byte[] { 0x01 })]
        [InlineData("432", new byte[] { 0x75, 0x39 })]
        [InlineData("4321", new byte[] { 0x62, 0x98, 0x09 })]
        [InlineData("43210", new byte[] { 0x62, 0x98, 0x09, 0x00 })]
        [InlineData("4 3\n2 1 0", new byte[] { 0x62, 0x98, 0x09, 0x00 })]
        public void DecodeBase85_KnownVectors(string encoded, byte[] expected)
        {
            Assert.Equal(expected, XmpLutParser.DecodeBase85(encoded));
        }

        [Fact]
        public void DecodeBase85_RoundTripsArbitraryByteLengths()
        {
            byte[] data =
            {
                0x00, 0xFF, 0x01, 0x80, 0x5A, 0xA5, 0x10, 0x20,
                0x30, 0x40, 0x50, 0x60, 0x70, 0x81, 0x92, 0xA3, 0xB4
            };
            for (int length = 1; length <= data.Length; length++)
            {
                var slice = new byte[length];
                Array.Copy(data, slice, length);
                Assert.Equal(slice, XmpLutParser.DecodeBase85(EncodeBase85(slice)));
            }
        }

        [Fact]
        public void ParseXmp_IdentityTable_ReturnsLatticeAndTitle()
        {
            byte[] xmp = Encoding.UTF8.GetBytes(
                BuildXmp(divisions: 3, lookName: "Unit Look", rgbTableId: "abc"));

            LutCube3D cube = XmpLutParser.ParseXmpLut(xmp, out string? title);

            Assert.Equal("Unit Look", title);
            Assert.Equal(3, cube.Size);
            AssertLattice(cube, 0, 0, 0, 0f, 0f, 0f);
            AssertLattice(cube, 2, 2, 2, 1f, 1f, 1f);
            AssertLattice(cube, 1, 0, 2, 0.5f, 0f, 1f);
            AssertLattice(cube, 2, 1, 0, 1f, 0.5f, 0f);
        }

        [Fact]
        public void Import_XmpFile_StoresCubeThroughExistingFlow()
        {
            string dir = TempDir();
            try
            {
                string xmp = Path.Combine(dir, "NeutralLook.xmp");
                File.WriteAllText(
                    xmp, BuildXmp(divisions: 3, lookName: "Photon Look", rgbTableId: "xyz"), Encoding.UTF8);

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(xmp);

                Assert.Equal("NeutralLook", spec.Id);
                Assert.Equal("NeutralLook.cube", spec.FileName);
                Assert.Equal("Photon Look", spec.DisplayName);
                Assert.Equal(3, spec.GridSize);
                Assert.Equal(CustomLutInputSpace.Rec709Srgb, spec.InputSpace);

                string storedPath = Path.Combine(service.GetCustomLutDirectory(), spec.FileName);
                Assert.StartsWith("LUT_3D_SIZE 3\n", File.ReadAllText(storedPath, Encoding.UTF8),
                    StringComparison.Ordinal);

                // A fresh instance re-parses the stored .cube rather than the cache.
                LutCube3D cube = new OfficialLutService(dir).LoadCustomLut(spec.Id);
                Assert.Equal(3, cube.Size);
                AssertLattice(cube, 0, 0, 0, 0f, 0f, 0f);
                AssertLattice(cube, 1, 2, 0, 0.5f, 1f, 0f);
                AssertLattice(cube, 2, 2, 2, 1f, 1f, 1f);

                CustomLutSpec indexed = Assert.Single(service.GetCustomLuts());
                Assert.Equal(spec.Id, indexed.Id);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_XmpDetectedByContent_WhenExtensionIsNotXmp()
        {
            string dir = TempDir();
            try
            {
                string path = Path.Combine(dir, "EmbeddedLook.bin");
                File.WriteAllText(
                    path, BuildXmp(divisions: 2, lookName: null, rgbTableId: "id42"), Encoding.UTF8);

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(path);

                Assert.Equal("EmbeddedLook", spec.Id);
                Assert.Equal(2, spec.GridSize);
                LutCube3D cube = service.LoadCustomLut(spec.Id);
                AssertLattice(cube, 0, 0, 0, 0f, 0f, 0f);
                AssertLattice(cube, 1, 1, 1, 1f, 1f, 1f);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_XmpWithoutRgbTableReference_FindsFirstTableAttribute()
        {
            string dir = TempDir();
            try
            {
                string xmp = Path.Combine(dir, "FallbackTable.xmp");
                File.WriteAllText(
                    xmp, BuildXmp(divisions: 2, lookName: null, rgbTableId: null), Encoding.UTF8);

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(xmp);

                Assert.Equal(2, spec.GridSize);
                LutCube3D cube = service.LoadCustomLut(spec.Id);
                AssertLattice(cube, 1, 0, 0, 1f, 0f, 0f);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_XmpPresetWithoutTable_RejectedWithPresetHint()
        {
            string dir = TempDir();
            try
            {
                string xmp = Path.Combine(dir, "MyRecipe.xmp");
                File.WriteAllText(
                    xmp,
                    "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" +
                    "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n" +
                    " <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n" +
                    "  <rdf:Description rdf:about=\"\"\n" +
                    "      xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\"\n" +
                    "      crs:Name=\"My Recipe\"\n" +
                    "      crs:ProcessVersion=\"11.0\" />\n" +
                    " </rdf:RDF>\n" +
                    "</x:xmpmeta>\n" +
                    "<?xpacket end=\"w\"?>",
                    Encoding.UTF8);

                var ex = Assert.Throws<InvalidDataException>(
                    () => new OfficialLutService(dir).ImportCustomLutFile(xmp));
                Assert.Contains("no embedded LUT table", ex.Message);
                Assert.Contains("preset import", ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_InvalidXmlWithXmpExtension_ThrowsInvalidData()
        {
            string dir = TempDir();
            try
            {
                string xmp = Path.Combine(dir, "Broken.xmp");
                File.WriteAllText(xmp, "this is not xml", Encoding.UTF8);

                var ex = Assert.Throws<InvalidDataException>(
                    () => new OfficialLutService(dir).ImportCustomLutFile(xmp));
                Assert.Contains("not valid XML", ex.Message);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ParseXmp_NonRgbTableType_ThrowsInvalidData()
        {
            byte[] payload = BuildRgbTablePayload(2, (_, _, _) => (0, 0, 0));
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(), 2); // BTT != 1
            byte[] xmp = Encoding.UTF8.GetBytes(BuildXmpFromPayload(payload, lookName: null, rgbTableId: "t"));

            var ex = Assert.Throws<InvalidDataException>(
                () => XmpLutParser.ParseXmpLut(xmp, out _));
            Assert.Contains("not an RGB table", ex.Message);
        }

        [Fact]
        public void ParseXmp_256GridHeader_IsRejectedBeforeTheLutArrayIsAllocated()
        {
            byte[] payload = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0), 1);   // BTT_RGB_TABLE
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), 1);   // version
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), 3);   // dimensions
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(12), 256); // grid
            string xmp = BuildXmpFromPayload(payload, lookName: null, rgbTableId: "tooBig");

            var ex = Assert.Throws<InvalidDataException>(
                () => XmpLutParser.ParseXmpLut(Encoding.UTF8.GetBytes(xmp), out _));

            Assert.Contains("grid size", ex.Message);
            Assert.Contains("2..65", ex.Message);
        }

        [Fact]
        public void SerializeCube_OversizedGrid_FailsBeforeFormattingTheOutput()
        {
            var cube = new LutCube3D(256, Array.Empty<float>());

            var ex = Assert.Throws<InvalidDataException>(() => PngLutParser.SerializeCube(cube));

            Assert.Contains("safety limit", ex.Message);
            Assert.Contains("256", ex.Message);
        }

        [Fact]
        public void Import_CubeFile_StillStoredByteForByte()
        {
            string dir = TempDir();
            try
            {
                string cubePath = Path.Combine(dir, "WarmLook.cube");
                byte[] source = Encoding.UTF8.GetBytes(
                    "TITLE \"Warm Look\"\nLUT_3D_SIZE 2\n" +
                    "0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
                File.WriteAllBytes(cubePath, source);

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(cubePath);

                Assert.Equal("Warm Look", spec.DisplayName);
                Assert.Equal(2, spec.GridSize);
                Assert.Equal(source, File.ReadAllBytes(
                    Path.Combine(service.GetCustomLutDirectory(), spec.FileName)));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Import_UnwrappedPng_StillParses()
        {
            string dir = TempDir();
            try
            {
                string png = Path.Combine(dir, "StillPng.png");
                File.WriteAllBytes(png, BuildUnwrappedPng(2));

                var service = new OfficialLutService(dir);
                CustomLutSpec spec = service.ImportCustomLutFile(png);

                Assert.Equal(2, spec.GridSize);
                LutCube3D cube = service.LoadCustomLut(spec.Id);
                AssertLattice(cube, 0, 0, 0, 0f, 0f, 0f);
                AssertLattice(cube, 1, 1, 1, 1f, 1f, 1f);
                AssertLattice(cube, 1, 0, 1, 1f, 0f, 1f);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"fujify_xmp_lut_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string BuildXmp(int divisions, string? lookName, string? rgbTableId)
        {
            byte[] payload = BuildRgbTablePayload(divisions, null);
            return BuildXmpFromPayload(payload, lookName, rgbTableId);
        }

        private static string BuildXmpFromPayload(byte[] payload, string? lookName, string? rgbTableId)
        {
            string encoded = EncodeBase85(CompressZlib(payload));
            string tableAttribute = rgbTableId == null ? "Table_555" : "Table_" + rgbTableId;

            var sb = new StringBuilder();
            sb.Append("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
            sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n");
            sb.Append(" <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
            sb.Append("  <rdf:Description rdf:about=\"\"\n");
            sb.Append("      xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\"");
            if (lookName != null)
            {
                sb.Append("\n      crs:LookName=\"").Append(lookName).Append('"');
            }
            if (rgbTableId != null)
            {
                sb.Append("\n      crs:RGBTable=\"").Append(rgbTableId).Append('"');
            }
            sb.Append("\n      crs:").Append(tableAttribute).Append("=\"").Append(encoded).Append('"');
            sb.Append(" />\n");
            sb.Append(" </rdf:RDF>\n");
            sb.Append("</x:xmpmeta>\n");
            sb.Append("<?xpacket end=\"w\"?>");
            return sb.ToString();
        }

        /// <summary>
        /// Builds the BTT_RGB_TABLE v1 payload the parser expects, with the
        /// no-op ramp subtracted back out of the samples.
        /// </summary>
        private static byte[] BuildRgbTablePayload(
            int divisions, Func<int, int, int, (int R, int G, int B)>? cell)
        {
            var bytes = new byte[16 + divisions * divisions * divisions * 6];
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 3);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), divisions);

            int Nop(int i) => (i * 0x0FFFF + (divisions >> 1)) / (divisions - 1);

            int pos = 16;
            for (int rd = 0; rd < divisions; rd++)
            {
                for (int gd = 0; gd < divisions; gd++)
                {
                    for (int bd = 0; bd < divisions; bd++)
                    {
                        (int r, int g, int b) = cell != null
                            ? cell(rd, gd, bd)
                            : Identity(rd, gd, bd, divisions);
                        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pos), (ushort)((r - Nop(rd)) & 0xFFFF));
                        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pos + 2), (ushort)((g - Nop(gd)) & 0xFFFF));
                        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(pos + 4), (ushort)((b - Nop(bd)) & 0xFFFF));
                        pos += 6;
                    }
                }
            }
            return bytes;
        }

        private static (int R, int G, int B) Identity(int r, int g, int b, int divisions)
        {
            int Step(int i) => (int)Math.Round(i * 65535.0 / (divisions - 1), MidpointRounding.AwayFromZero);
            return (Step(r), Step(g), Step(b));
        }

        private static byte[] CompressZlib(byte[] payload)
        {
            using var output = new MemoryStream();
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
            output.Write(length);
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(payload);
            }
            return output.ToArray();
        }

        /// <summary>
        /// Inverse of the parser's decoder: little-endian 4-byte groups encoded
        /// as five base-85 digits, least significant digit first.
        /// </summary>
        private static string EncodeBase85(byte[] data)
        {
            var sb = new StringBuilder((data.Length + 3) / 4 * 5);
            int i = 0;
            for (; i + 4 <= data.Length; i += 4)
            {
                long value = data[i] | (long)data[i + 1] << 8 | (long)data[i + 2] << 16 | (long)data[i + 3] << 24;
                for (int k = 0; k < 5; k++)
                {
                    sb.Append(Base85EncodeTable[(int)(value % 85)]);
                    value /= 85;
                }
            }

            int remaining = data.Length - i;
            if (remaining > 0)
            {
                long value = 0;
                for (int k = 0; k < 4; k++)
                {
                    value |= (long)(k < remaining ? data[i + k] : (byte)0) << (8 * k);
                }
                for (int k = 0; k < remaining + 1; k++)
                {
                    sb.Append(Base85EncodeTable[(int)(value % 85)]);
                    value /= 85;
                }
            }
            return sb.ToString();
        }

        private static byte[] BuildUnwrappedPng(int size)
        {
            int width = size * size;
            using var bitmap = new SKBitmap(width, size, SKColorType.Rgba8888, SKAlphaType.Opaque);
            for (int b = 0; b < size; b++)
            {
                for (int g = 0; g < size; g++)
                {
                    for (int r = 0; r < size; r++)
                    {
                        int step = 255 / (size - 1);
                        bitmap.SetPixel(b * size + r, g, new SKColor(
                            (byte)(r * step), (byte)(g * step), (byte)(b * step)));
                    }
                }
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }

        private static void AssertLattice(
            LutCube3D cube, int r, int g, int b, float er, float eg, float eb)
        {
            int i = ((b * cube.Size + g) * cube.Size + r) * 3;
            const float tol = 1e-4f;
            Assert.InRange(cube.Data[i], er - tol, er + tol);
            Assert.InRange(cube.Data[i + 1], eg - tol, eg + tol);
            Assert.InRange(cube.Data[i + 2], eb - tol, eb + tol);
        }
    }
}
