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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit;
using Xunit.Abstractions;

namespace Fujify.Tests
{
    /// <summary>
    /// S28: GreyCard's file and pixel exports carry the source's EXIF,
    /// the ICC profile and the author, with orientation 1 because the
    /// pixels are already oriented. The old rail is compared on the
    /// fields it can carry without ExifTool.
    /// </summary>
    [Trait("Category", "Slow")]
    public class GreyCardExportMetadataTests : IClassFixture<GcAfterClassFixture>
    {
        private const string Author = "S28 Test Author";
        private readonly ITestOutputHelper _output;

        public GreyCardExportMetadataTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Theory]
        [InlineData("Canon-EOS-D60.CRW")]
        [InlineData("Fujifilm-X-T4.RAF")]
        [InlineData("Nikon-Z6.NEF")]
        public async Task FileFormats_CarrySourceMetadataAndIcc(string fileName)
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", fileName);
            if (!File.Exists(raw)) return;

            string dir = Path.Combine(Path.GetTempPath(), $"gc_s28_meta_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            using var engine = new GreyCardRenderEngine();
            try
            {
                using var image = await engine.OpenAsync(
                    raw, new RenderOpenOptions(MaxEdge: 0, DecodeFullResolution: true));
                var source = new MetadataService().GetExifData(raw);
                string expectedCamera = fileName.Contains("D60", StringComparison.OrdinalIgnoreCase) ? "D60"
                    : fileName.Contains("X-T4", StringComparison.OrdinalIgnoreCase) ? "XT4"
                    : "Z6";

                var formats = new (string Name, uint Format, string Ext, string Kind)[]
                {
                    ("JPEG", GreyCardNative.ExportJpeg, ".jpg", "jpeg"),
                    ("PNG", GreyCardNative.ExportPng, ".png", "png"),
                    ("TIFF16", GreyCardNative.ExportTiff16, ".tif", "tiff"),
                    ("TIFF8", GreyCardNative.ExportTiff8, ".tif", "tiff")
                };

                foreach (var (name, format, ext, kind) in formats)
                {
                    string path = Path.Combine(dir, $"{name}{ext}");
                    ExportToPath(engine, image, format, path, longEdge: 512);
                    byte[] bytes = File.ReadAllBytes(path);
                    var tags = kind switch
                    {
                        "jpeg" => ReadJpegExif(bytes),
                        "png" => ReadPngExif(bytes),
                        _ => ReadTiffExif(bytes)
                    };
                    Assert.NotNull(tags);
                    Assert.Equal("1", tags!.Get("Orientation"));
                    Assert.Equal(Author, tags.Get("Artist"));
                    Assert.False(string.IsNullOrWhiteSpace(tags.Get("Make")));
                    Assert.False(string.IsNullOrWhiteSpace(tags.Get("Model")));
                    string camera = Normalize(tags.Get("Make") + tags.Get("Model"));
                    Assert.Contains(expectedCamera, camera, StringComparison.Ordinal);

                    byte[]? icc = kind switch
                    {
                        "jpeg" => IccFromJpeg(bytes),
                        "png" => IccFromPng(bytes),
                        _ => IccFromTiff(bytes)
                    };
                    Assert.NotNull(icc);
                    Assert.Contains("sRGB", IccDescription(icc!), StringComparison.OrdinalIgnoreCase);

                    var missing = AssertSourceFields(tags, source, name, fileName);
                    // The CRW's capture date is read by Fujify's CIFF path but not
            // by rawler's metadata: the one field these frames cannot carry.
            var allowed = fileName.Contains("D60", StringComparison.OrdinalIgnoreCase)
                ? new[] { "capture date" }
                : Array.Empty<string>();
            var unexpected = missing.Where(m => !allowed.Contains(m, StringComparer.Ordinal)).ToArray();
            Assert.True(unexpected.Length == 0,
                $"{fileName} {name}: not preserved: {string.Join(", ", unexpected)}");
            if (missing.Count > 0)
            {
                _output.WriteLine("{0} {1}: not preserved: {2}", fileName, name,
                    string.Join(", ", missing));
            }
                    int pixels = ReadInt(tags.Get("PixelXDimension"));
                    int rows = ReadInt(tags.Get("PixelYDimension"));
                    Assert.True(pixels > 0 && rows > 0);
                    Assert.True(Math.Max(pixels, rows) <= 512);
                    _output.WriteLine(
                        "{0} {1}: {2} {3}; last {4}; shutter {5}; f/{6}; ISO {7}; {8}x{9}; GPS {10}",
                        fileName, name, tags.Get("Make"), tags.Get("Model"),
                        tags.Get("DateTimeOriginal"), tags.Get("ExposureTime"),
                        tags.Get("FNumber"), tags.Get("ISOSpeedRatings"), pixels, rows,
                        tags.Get("GPSLatitude") == null ? "none" : "present");
                }

                string oldJpeg = Path.Combine(dir, "old.jpg");
                await using var oldEngine = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
                await oldEngine.ExportAsync(
                    raw, oldJpeg,
                    new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.Neutral,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        ExposureEv = 0f
                    },
                    new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Jpeg,
                        Quality = 90,
                        LongEdge = 512,
                        OutputSharpening = OutputSharpeningLevel.Off,
                        Author = Author
                    },
                    100);
                byte[] oldBytes = File.ReadAllBytes(oldJpeg);
                var oldTags = ReadJpegExif(oldBytes);
                Assert.NotNull(oldTags);
                _output.WriteLine(
                    "{0} old JPEG: make '{1}', model '{2}', orientation '{3}', author '{4}', date '{5}'",
                    fileName, oldTags!.Get("Make") ?? "missing", oldTags.Get("Model") ?? "missing",
                    oldTags.Get("Orientation") ?? "missing", oldTags.Get("Artist") ?? "missing",
                    oldTags.Get("DateTimeOriginal") ?? "missing");
                if (oldTags.Get("Make") != null)
                {
                    // With ExifTool the old rail copies the camera's
                    // fields too; without it, only the author and ICC.
                    Assert.Equal("1", oldTags.Get("Orientation"));
                    Assert.Contains(
                        expectedCamera,
                        Normalize(oldTags.Get("Make") + oldTags.Get("Model")),
                        StringComparison.Ordinal);
                }
                else
                {
                    _output.WriteLine(
                        "{0}: old JPEG has no ExifTool camera metadata; source fields are GreyCard-only.",
                        fileName);
                }
                Assert.Equal(Author, oldTags.Get("Artist"));
                Assert.NotNull(IccFromJpeg(oldBytes));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public async Task UltraHdrAndHeic_CarrySourceMetadata()
        {
            if (!GreyCardNative.IsAvailable) return;
            string? root = FindRepoRoot();
            if (root == null) return;
            string raw = Path.Combine(root, "test_files", "Canon-EOS-D60.CRW");
            if (!File.Exists(raw)) return;

            string dir = Path.Combine(Path.GetTempPath(), $"gc_s28_pixels_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            using var engine = new GreyCardRenderEngine();
            try
            {
                string ultra = Path.Combine(dir, "ultra.jpg");
                await engine.ExportAsync(
                    raw, ultra,
                    new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.Neutral,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        ExposureEv = 0f
                    },
                    new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Jpeg,
                        Quality = 90,
                        LongEdge = 0,
                        ColorSpace = ExportColorSpace.Srgb,
                        OutputSharpening = OutputSharpeningLevel.Off,
                        UltraHdr = true,
                        Author = Author
                    },
                    100);
                var ultraTags = ReadJpegExif(File.ReadAllBytes(ultra));
                Assert.NotNull(ultraTags);
                Assert.Equal("1", ultraTags!.Get("Orientation"));
                Assert.Equal(Author, ultraTags.Get("Artist"));
                Assert.False(string.IsNullOrWhiteSpace(ultraTags.Get("Make")));
                Assert.Contains("D60", Normalize(ultraTags.Get("Model")), StringComparison.Ordinal);
                Assert.True(HasXmp(File.ReadAllBytes(ultra), "hdrgm"));

                if (!OperatingSystem.IsWindows())
                {
                    return;
                }

                string heic = Path.Combine(dir, "out.heic");
                await engine.ExportAsync(
                    raw, heic,
                    new RawEditParameters
                    {
                        FilmProfile = FilmProfileId.Neutral,
                        WhiteBalance = WhiteBalancePreset.AsShot,
                        ExposureEv = 0f
                    },
                    new PhotoExportSettings
                    {
                        Format = PhotoExportFormat.Heic,
                        Quality = 90,
                        LongEdge = 512,
                        ColorSpace = ExportColorSpace.Srgb,
                        OutputSharpening = OutputSharpeningLevel.Off,
                        Author = Author
                    },
                    100);
                var heicTags = ReadHeifExif(File.ReadAllBytes(heic));
                Assert.NotNull(heicTags);
                Assert.Equal("1", heicTags!.Get("Orientation"));
                Assert.Equal(Author, heicTags.Get("Artist"));
                Assert.False(string.IsNullOrWhiteSpace(heicTags.Get("Make")));
                Assert.Contains("D60", Normalize(heicTags.Get("Model")), StringComparison.Ordinal);
                _output.WriteLine(
                    "UltraHDR and HEIC: {0} {1}, author '{2}', orientation 1",
                    heicTags.Get("Make"), heicTags.Get("Model"), heicTags.Get("Artist"));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void ExportToPath(
            GreyCardRenderEngine engine, IOpenImage image, uint format, string path, int longEdge)
        {
            var desc = new GreyCardNative.GcExportDesc
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportDesc>(),
                AbiVersion = GreyCardNative.AbiVersion,
                OutputPath = path,
                Format = format,
                Quality = 90,
                LongEdge = (uint)longEdge,
                Space = GreyCardNative.SpaceSrgb,
                Sharpen = GreyCardNative.SharpenOff,
                Flags = GreyCardNative.ExportEmbedProfile | GreyCardNative.ExportDither,
                Author = Author
            };
            var info = new GreyCardNative.GcExportInfo
            {
                StructSize = (uint)Marshal.SizeOf<GreyCardNative.GcExportInfo>(),
                AbiVersion = GreyCardNative.AbiVersion
            };
            byte[] error = new byte[4096];
            var grey = Assert.IsType<GreyCardOpenImage>(image);
            int code = GreyCardNative.gc_export(
                engine.HandleForTests, grey.Handle, ref desc, ref info, error, (UIntPtr)error.Length);
            Assert.True(code == GreyCardNative.Ok, GreyCardNative.ErrorText(error));
            Assert.True(File.Exists(path));
        }

        private List<string> AssertSourceFields(
            ExifTags tags, ExifData? source, string format, string fileName)
        {
            var missing = new List<string>();
            if (source == null) return missing;
            Assert.Equal("1", tags.Get("Orientation"));
            if (!string.IsNullOrWhiteSpace(source.Lens) &&
                string.IsNullOrWhiteSpace(tags.Get("LensModel") ?? tags.Get("LensMake")))
            {
                missing.Add("lens");
            }
            if (!string.IsNullOrWhiteSpace(source.ShutterSpeed) &&
                string.IsNullOrWhiteSpace(tags.Get("ExposureTime")))
            {
                missing.Add("shutter");
            }
            if (!string.IsNullOrWhiteSpace(source.Aperture) &&
                string.IsNullOrWhiteSpace(tags.Get("FNumber")))
            {
                missing.Add("aperture");
            }
            if (!string.IsNullOrWhiteSpace(source.Iso) &&
                string.IsNullOrWhiteSpace(tags.Get("ISOSpeedRatings")))
            {
                missing.Add("ISO");
            }
            if (!string.IsNullOrWhiteSpace(source.FocalLength) &&
                string.IsNullOrWhiteSpace(tags.Get("FocalLength")))
            {
                missing.Add("focal length");
            }
            if (!string.IsNullOrWhiteSpace(source.DateTimeOriginal) &&
                string.IsNullOrWhiteSpace(tags.Get("DateTimeOriginal")))
            {
                missing.Add("capture date");
            }
            return missing;
        }

        private sealed class ExifTags
        {
            private static readonly Dictionary<string, ushort> Names = new(StringComparer.Ordinal)
            {
                ["Make"] = 0x010F,
                ["Model"] = 0x0110,
                ["Orientation"] = 0x0112,
                ["Software"] = 0x0131,
                ["Artist"] = 0x013B,
                ["Copyright"] = 0x8298,
                ["ExposureTime"] = 0x829A,
                ["FNumber"] = 0x829D,
                ["ISOSpeedRatings"] = 0x8827,
                ["DateTimeOriginal"] = 0x9003,
                ["CreateDate"] = 0x9004,
                ["FocalLength"] = 0x920A,
                ["PixelXDimension"] = 0xA002,
                ["PixelYDimension"] = 0xA003,
                ["LensMake"] = 0xA433,
                ["LensModel"] = 0xA434,
                ["GPSLatitudeRef"] = 0x0001,
                ["GPSLatitude"] = 0x0002,
                ["GPSLongitudeRef"] = 0x0003,
                ["GPSLongitude"] = 0x0004
            };

            public Dictionary<ushort, string> Values { get; } = new();

            public string? Get(string name) =>
                Names.TryGetValue(name, out ushort tag) && Values.TryGetValue(tag, out string? value)
                    ? value
                    : null;

            public int GetInt(string name) => ReadInt(Get(name));
        }

        private static ExifTags? ReadJpegExif(byte[] jpeg)
        {
            if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return null;
            int pos = 2;
            while (pos + 4 <= jpeg.Length)
            {
                if (jpeg[pos] != 0xFF) { pos++; continue; }
                byte marker = jpeg[pos + 1];
                if (marker == 0xDA || marker == 0xD9) break;
                int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                if (length < 2 || pos + 2 + length > jpeg.Length) break;
                if (marker == 0xE1 && length >= 8 &&
                    Encoding.ASCII.GetString(jpeg, pos + 4, 6) == "Exif\0\0")
                {
                    return ReadTiffExif(jpeg, pos + 10, pos + 2 + length);
                }
                pos += 2 + length;
            }
            return null;
        }

        private static ExifTags? ReadPngExif(byte[] png)
        {
            if (png.Length < 8) return null;
            int pos = 8;
            while (pos + 12 <= png.Length)
            {
                int length = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                string type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "eXIf")
                {
                    return ReadTiffExif(png, pos + 8, pos + 8 + length);
                }
                if (type == "IEND") break;
                pos += 12 + length;
            }
            return null;
        }

        private static ExifTags? ReadTiffExif(byte[] tiff) => ReadTiffExif(tiff, 0, tiff.Length);

        private static ExifTags? ReadTiffExif(byte[] data, int start, int end)
        {
            if (start + 8 > end) return null;
            bool little = data[start] == (byte)'I';
            if (!little && data[start] != (byte)'M') return null;
            if (Read16(data, start + 2, little) != 42) return null;
            var tags = new ExifTags();
            var visited = new HashSet<uint>();
            uint ifd = Read32(data, start + 4, little);
            ReadIfd(data, start, end, ifd, little, tags, visited);
            if (tags.Values.TryGetValue(0x8769, out string? exifText) &&
                uint.TryParse(exifText, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint exif))
            {
                ReadIfd(data, start, end, exif, little, tags, visited);
            }
            if (tags.Values.TryGetValue(0x8825, out string? gpsText) &&
                uint.TryParse(gpsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint gps))
            {
                ReadIfd(data, start, end, gps, little, tags, visited);
            }
            return tags;
        }

        private static void ReadIfd(
            byte[] data, int start, int end, uint offset, bool little,
            ExifTags tags, HashSet<uint> visited)
        {
            if (offset == 0 || !visited.Add(offset)) return;
            long at = start + (long)offset;
            if (at + 2 > end) return;
            int count = Read16(data, (int)at, little);
            if (count <= 0 || count > 4096) return;
            for (int i = 0; i < count; i++)
            {
                long entry = at + 2 + i * 12L;
                if (entry + 12 > end) return;
                ushort tag = (ushort)Read16(data, (int)entry, little);
                ushort type = (ushort)Read16(data, (int)entry + 2, little);
                uint length = Read32(data, (int)entry + 4, little);
                int size = TypeSize(type);
                if (size == 0) continue;
                long bytes = (long)length * size;
                long valueAt = bytes <= 4
                    ? entry + 8
                    : start + Read32(data, (int)entry + 8, little);
                if (valueAt < start || valueAt + bytes > end) continue;
                tags.Values[tag] = FormatValue(data, (int)valueAt, type, length, little);
            }
        }

        private static int TypeSize(ushort type) => type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            5 or 10 or 12 => 8,
            _ => 0
        };

        private static string FormatValue(byte[] data, int at, ushort type, uint count, bool little)
        {
            if (type == 2)
            {
                return Encoding.UTF8.GetString(data, at, (int)count).TrimEnd('\0', ' ');
            }
            if (type == 7)
            {
                return Convert.ToHexString(data.AsSpan(at, (int)count));
            }
            var parts = new List<string>((int)Math.Min(count, 16));
            for (uint i = 0; i < Math.Min(count, 16); i++)
            {
                int pos = at + (int)i * TypeSize(type);
                parts.Add(type switch
                {
                    1 => data[pos].ToString(CultureInfo.InvariantCulture),
                    3 => Read16(data, pos, little).ToString(CultureInfo.InvariantCulture),
                    4 or 9 => Read32(data, pos, little).ToString(CultureInfo.InvariantCulture),
                    5 => $"{Read32(data, pos, little)}/{Read32(data, pos + 4, little)}",
                    10 => $"{(int)Read32(data, pos, little)}/{(int)Read32(data, pos + 4, little)}",
                    _ => string.Empty
                });
            }
            return string.Join(",", parts);
        }

        private static int Read16(byte[] data, int pos, bool little) => little
            ? data[pos] | (data[pos + 1] << 8)
            : (data[pos] << 8) | data[pos + 1];

        private static uint Read32(byte[] data, int pos, bool little) => little
            ? (uint)(data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24))
            : ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) |
              ((uint)data[pos + 2] << 8) | data[pos + 3];

        private static int ReadInt(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            string first = text.Split(',')[0];
            if (first.Contains('/'))
            {
                string[] parts = first.Split('/');
                if (parts.Length == 2 &&
                    int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) &&
                    int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) &&
                    d != 0)
                {
                    return n / d;
                }
            }
            return int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value
                : 0;
        }

        private static ExifTags? ReadHeifExif(byte[] heic)
        {
            var top = Boxes(heic, 0, heic.Length);
            var meta = top.Find(b => b.Type == "meta");
            if (meta == null) return null;
            var children = Boxes(heic, meta.Offset + 12, meta.Offset + meta.Size);
            var iinf = children.Find(b => b.Type == "iinf");
            var iloc = children.Find(b => b.Type == "iloc");
            if (iinf == null || iloc == null) return null;

            int iinfPos = iinf.Offset + 8;
            int iinfVersion = heic[iinfPos];
            int countSize = iinfVersion == 0 ? 2 : 4;
            int infes = iinfPos + 4 + countSize;
            int exifId = -1;
            int pos = infes;
            while (pos + 8 <= iinf.Offset + iinf.Size)
            {
                int size = (int)ReadU32(heic, pos);
                string type = Encoding.ASCII.GetString(heic, pos + 4, 4);
                if (size < 8 || pos + size > iinf.Offset + iinf.Size) break;
                if (type == "infe")
                {
                    int version = heic[pos + 8];
                    int idAt = pos + 12;
                    int itemTypeAt = version >= 2 ? idAt + 4 : idAt + 2;
                    if (itemTypeAt + 4 <= pos + size &&
                        Encoding.ASCII.GetString(heic, itemTypeAt, 4) == "Exif")
                    {
                        exifId = (int)ReadU16(heic, idAt);
                    }
                }
                pos += size;
            }
            if (exifId < 0) return null;

            int lp = iloc.Offset + 8;
            int versionIloc = heic[lp];
            int offsetSize = heic[lp + 4] >> 4;
            int lengthSize = heic[lp + 4] & 0x0F;
            int baseSize = heic[lp + 5] >> 4;
            int indexSize = versionIloc == 1 || versionIloc == 2 ? heic[lp + 5] & 0x0F : 0;
            lp += 6;
            int idSize = versionIloc < 2 ? 2 : 4;
            uint itemCount = versionIloc < 2 ? ReadU16(heic, lp) : ReadU32(heic, lp);
            lp += versionIloc < 2 ? 2 : 4;
            for (uint i = 0; i < itemCount; i++)
            {
                int id = versionIloc < 2 ? (int)ReadU16(heic, lp) : (int)ReadU32(heic, lp);
                lp += idSize;
                if (versionIloc == 1 || versionIloc == 2) lp += 2;
                lp += 2;
                ulong baseOffset = ReadUInt(heic, lp, baseSize);
                lp += baseSize;
                int extents = (int)ReadU16(heic, lp);
                lp += 2;
                ulong firstOffset = 0;
                ulong firstLength = 0;
                for (int e = 0; e < extents; e++)
                {
                    if ((versionIloc == 1 || versionIloc == 2) && indexSize > 0)
                    {
                        lp += indexSize;
                    }
                    ulong offset = ReadUInt(heic, lp, offsetSize);
                    lp += offsetSize;
                    ulong length = ReadUInt(heic, lp, lengthSize);
                    lp += lengthSize;
                    if (e == 0)
                    {
                        firstOffset = baseOffset + offset;
                        firstLength = length;
                    }
                }
                if (id != exifId) continue;
                int at = (int)firstOffset;
                if (at + 4 > heic.Length) return null;
                int start = at + 4;
                if (start + 6 <= heic.Length &&
                    Encoding.ASCII.GetString(heic, start, 6) == "Exif\0\0")
                {
                    start += 6;
                }
                int end = Math.Min(heic.Length, at + (int)firstLength);
                return ReadTiffExif(heic, start, end);
            }
            return null;
        }

        private sealed record Box(int Offset, int Size, string Type);

        private static List<Box> Boxes(byte[] data, int start, int end)
        {
            var boxes = new List<Box>();
            int pos = start;
            while (pos + 8 <= end)
            {
                long size = ReadU32(data, pos);
                string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                int header = 8;
                if (size == 1)
                {
                    if (pos + 16 > end) break;
                    size = (long)ReadU64(data, pos + 8);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = end - pos;
                }
                if (size < header || pos + size > end) break;
                boxes.Add(new Box(pos, (int)size, type));
                pos += (int)size;
            }
            return boxes;
        }

        private static uint ReadU16(byte[] data, int pos) =>
            (uint)((data[pos] << 8) | data[pos + 1]);

        private static uint ReadU32(byte[] data, int pos) =>
            ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) |
            ((uint)data[pos + 2] << 8) | data[pos + 3];

        private static ulong ReadU64(byte[] data, int pos) =>
            ((ulong)ReadU32(data, pos) << 32) | ReadU32(data, pos + 4);

        private static ulong ReadUInt(byte[] data, int pos, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++) value = (value << 8) | data[pos + i];
            return value;
        }

        private static bool HasXmp(byte[] bytes, string marker)
        {
            byte[] needle = Encoding.ASCII.GetBytes(marker);
            return bytes.AsSpan().IndexOf(needle) >= 0;
        }

        private static byte[]? IccFromJpeg(byte[] jpeg)
        {
            var chunks = new SortedDictionary<byte, byte[]>();
            int pos = 2;
            while (pos + 4 <= jpeg.Length)
            {
                if (jpeg[pos] != 0xFF) { pos++; continue; }
                byte marker = jpeg[pos + 1];
                if (marker == 0xD9 || marker == 0xDA) break;
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { pos += 2; continue; }
                int length = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                if (length < 2 || pos + 2 + length > jpeg.Length) break;
                if (marker == 0xE2 && length >= 16 &&
                    Encoding.ASCII.GetString(jpeg, pos + 4, 12) == "ICC_PROFILE\0")
                {
                    byte seq = jpeg[pos + 16];
                    var data = new byte[length - 16];
                    Array.Copy(jpeg, pos + 18, data, 0, data.Length);
                    chunks[seq] = data;
                }
                pos += 2 + length;
            }
            return chunks.Count == 0 ? null : chunks.Values.SelectMany(v => v).ToArray();
        }

        private static byte[]? IccFromPng(byte[] png)
        {
            int pos = 8;
            while (pos + 12 <= png.Length)
            {
                int length = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                string type = Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "iCCP")
                {
                    int nameEnd = pos + 8;
                    while (nameEnd < pos + 8 + length && png[nameEnd] != 0) nameEnd++;
                    int dataStart = nameEnd + 2;
                    using var input = new MemoryStream(png, dataStart, pos + 8 + length - dataStart);
                    using var zlib = new System.IO.Compression.ZLibStream(
                        input, System.IO.Compression.CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    zlib.CopyTo(output);
                    return output.ToArray();
                }
                if (type == "IEND") break;
                pos += 12 + length;
            }
            return null;
        }

        private static byte[]? IccFromTiff(byte[] tiff)
        {
            if (tiff.Length < 8) return null;
            bool little = tiff[0] == (byte)'I';
            int ifd = (int)Read32(tiff, 4, little);
            int count = Read16(tiff, ifd, little);
            for (int i = 0; i < count; i++)
            {
                int entry = ifd + 2 + i * 12;
                if (Read16(tiff, entry, little) != 0x8773) continue;
                int length = (int)Read32(tiff, entry + 4, little);
                int offset = (int)Read32(tiff, entry + 8, little);
                var data = new byte[length];
                Array.Copy(tiff, offset, data, 0, length);
                return data;
            }
            return null;
        }

        private static string IccDescription(byte[] icc)
        {
            uint tags = Read32(icc, 128, false);
            for (int i = 0; i < tags; i++)
            {
                int entry = 132 + i * 12;
                if (entry + 12 > icc.Length) break;
                if (Encoding.ASCII.GetString(icc, entry, 4) != "desc") continue;
                int offset = (int)Read32(icc, entry + 4, false);
                int length = (int)Read32(icc, entry + 8, false);
                string type = Encoding.ASCII.GetString(icc, offset, 4);
                if (type == "desc")
                {
                    int asciiLength = (int)Read32(icc, offset + 8, false);
                    int n = Math.Min(asciiLength, length - 12);
                    return Encoding.ASCII.GetString(icc, offset + 12, Math.Max(0, n)).TrimEnd('\0');
                }
                if (type == "mluc" && length >= 28)
                {
                    int stringLength = (int)Read32(icc, offset + 20, false);
                    int stringOffset = (int)Read32(icc, offset + 24, false);
                    return Encoding.BigEndianUnicode.GetString(
                        icc, offset + stringOffset, stringLength).TrimEnd('\0');
                }
            }
            return string.Empty;
        }

        private static string Normalize(string? value) =>
            new(value?.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray() ?? Array.Empty<char>());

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
    }
}