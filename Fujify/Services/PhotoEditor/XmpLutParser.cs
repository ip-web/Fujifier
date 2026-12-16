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
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Reads the Adobe camera-raw-settings embedded RGB-table 3D LUT found in
    /// .xmp files into <see cref="LutCube3D"/>. The table is a BTT_RGB_TABLE
    /// version 1 payload: a little-endian header, per-channel uint16 samples
    /// with a division-dependent no-op ramp, base85 encoded and zlib
    /// compressed inside a crs:Table_* attribute of an rdf:Description.
    /// This is an independent C# implementation of Photon Camera's
    /// Apache-2.0 XmpLutParser.kt, pinned at v1.29.2.3 / 666fb29 per
    /// docs/camera-photon/PORT_PLAN.md; no upstream source is copied.
    /// </summary>
    internal static class XmpLutParser
    {
        private const int BttRgbTable = 1;
        private const int RgbTableVersion = 1;
        private const int MinGridSize = 2;
        private const int MaxGridSize = 65;

        // A grid at the maximum size occupies 16 + 65^3 * 6 bytes in the table payload.
        // Reject a larger declared decompressed size before allocating the inflated buffer.
        private const int MaxDecompressedBytes = 16 + MaxGridSize * MaxGridSize * MaxGridSize * 6;

        private static readonly XNamespace RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        private static readonly XNamespace CrsNs = "http://ns.adobe.com/camera-raw-settings/1.0/";

        // Adobe's custom base85 alphabet, in decode-value order.
        private const string EncodeTable =
            "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ.-:+=^!/*?`'|()[]{}@%$#";

        private static readonly sbyte[] DecodeTable = BuildDecodeTable();

        internal static bool LooksLikeXmp(ReadOnlySpan<byte> bytes)
        {
            ReadOnlySpan<byte> sample = bytes.Length > 4096 ? bytes.Slice(0, 4096) : bytes;
            return sample.IndexOf("x:xmpmeta"u8) >= 0 ||
                   sample.IndexOf("<?xpacket"u8) >= 0 ||
                   sample.IndexOf("camera-raw-settings"u8) >= 0;
        }

        internal static LutCube3D ParseXmpLut(byte[] xmpBytes, out string? title)
        {
            title = null;
            if (xmpBytes == null || xmpBytes.Length == 0)
            {
                throw new InvalidDataException("XMP LUT data is empty.");
            }

            XDocument doc;
            try
            {
                using var stream = new MemoryStream(xmpBytes, writable: false);
                doc = XDocument.Load(stream, LoadOptions.None);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException("XMP LUT file is not valid XML.", ex);
            }

            var descriptions = new List<XElement>(doc.Descendants(RdfNs + "Description"));
            if (descriptions.Count == 0)
            {
                throw NoTable();
            }

            title = FindTitle(descriptions, doc);
            string? rgbTableId = null;
            foreach (var desc in descriptions)
            {
                string? value = (string?)desc.Attribute(CrsNs + "RGBTable");
                if (!string.IsNullOrWhiteSpace(value))
                {
                    rgbTableId = value.Trim();
                    break;
                }
            }

            string? encoded = FindTableData(descriptions, rgbTableId);
            if (string.IsNullOrWhiteSpace(encoded))
            {
                throw NoTable();
            }

            byte[] decoded = DecodeBase85(encoded);
            byte[] inflated = Decompress(decoded);
            return ParseLutData(inflated);
        }

        /// <summary>
        /// Decodes Adobe base85 where the first character of each group is the
        /// least significant base-85 digit. Characters outside the alphabet
        /// (whitespace, quotes) are skipped, matching the upstream decoder.
        /// </summary>
        internal static byte[] DecodeBase85(ReadOnlySpan<char> input)
        {
            var output = new List<byte>(input.Length * 4 / 5 + 4);
            long value = 0;
            int phase = 0;

            foreach (char c in input)
            {
                if (c > 255) continue;
                int d = DecodeTable[c];
                if (d < 0) continue;

                phase++;
                switch (phase)
                {
                    case 1:
                        value = d;
                        break;
                    case 2:
                        value += (long)d * 85;
                        break;
                    case 3:
                        value += (long)d * 85 * 85;
                        break;
                    case 4:
                        value += (long)d * 85 * 85 * 85;
                        break;
                    case 5:
                        value += (long)d * 85 * 85 * 85 * 85;
                        output.Add((byte)(value & 0xFF));
                        output.Add((byte)((value >> 8) & 0xFF));
                        output.Add((byte)((value >> 16) & 0xFF));
                        output.Add((byte)((value >> 24) & 0xFF));
                        phase = 0;
                        value = 0;
                        break;
                }
            }

            if (phase > 1)
            {
                output.Add((byte)(value & 0xFF));
                if (phase > 2) output.Add((byte)((value >> 8) & 0xFF));
                if (phase > 3) output.Add((byte)((value >> 16) & 0xFF));
            }

            return output.ToArray();
        }

        private static byte[] Decompress(byte[] data)
        {
            if (data.Length < 8)
            {
                throw new InvalidDataException("XMP embedded LUT table is truncated.");
            }

            int expectedSize = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (expectedSize <= 0 || expectedSize > MaxDecompressedBytes)
            {
                throw new InvalidDataException(
                    $"XMP embedded LUT table declares an unsupported decompressed size: {expectedSize} bytes.");
            }

            using var compressed = new MemoryStream(data, 4, data.Length - 4, writable: false);
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            byte[] result = new byte[expectedSize];
            int total = 0;
            while (total < expectedSize)
            {
                int read = zlib.Read(result, total, expectedSize - total);
                if (read == 0) break;
                total += read;
            }

            if (total != expectedSize)
            {
                throw new InvalidDataException(
                    $"XMP embedded LUT table decompressed to {total} bytes, expected {expectedSize}.");
            }

            return result;
        }

        private static LutCube3D ParseLutData(byte[] data)
        {
            if (data.Length < 16)
            {
                throw new InvalidDataException("XMP embedded LUT table header is truncated.");
            }

            ReadOnlySpan<byte> span = data;
            int btt = BinaryPrimitives.ReadInt32LittleEndian(span);
            int version = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4));
            int dimensions = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8));
            int divisions = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(12));

            if (btt != BttRgbTable)
            {
                throw new InvalidDataException($"XMP LUT table is not an RGB table (type {btt}).");
            }
            if (version != RgbTableVersion)
            {
                throw new InvalidDataException($"Unsupported XMP RGB table version: {version}.");
            }
            if (dimensions != 3)
            {
                throw new InvalidDataException($"Only 3D XMP LUTs are supported, got {dimensions} dimensions.");
            }
            if (divisions < MinGridSize || divisions > MaxGridSize)
            {
                throw new InvalidDataException(
                    $"XMP LUT grid size {divisions} is unsupported (supported: {MinGridSize}..{MaxGridSize}).");
            }

            long sampleCount = (long)divisions * divisions * divisions;
            long requiredBytes = 16 + sampleCount * 6;
            if (data.Length < requiredBytes)
            {
                throw new InvalidDataException("XMP embedded LUT table is truncated.");
            }

            var nop = new int[divisions];
            for (int i = 0; i < divisions; i++)
            {
                nop[i] = (i * 0x0FFFF + (divisions >> 1)) / (divisions - 1);
            }

            var values = new float[sampleCount * 3];
            int pos = 16;
            for (int rd = 0; rd < divisions; rd++)
            {
                for (int gd = 0; gd < divisions; gd++)
                {
                    for (int bd = 0; bd < divisions; bd++)
                    {
                        int rf = (BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos)) + nop[rd]) & 0xFFFF;
                        int gf = (BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos + 2)) + nop[gd]) & 0xFFFF;
                        int bf = (BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(pos + 4)) + nop[bd]) & 0xFFFF;
                        pos += 6;

                        int index = ((bd * divisions + gd) * divisions + rd) * 3;
                        values[index] = rf / 65535f;
                        values[index + 1] = gf / 65535f;
                        values[index + 2] = bf / 65535f;
                    }
                }
            }

            return new LutCube3D(divisions, values);
        }

        private static string? FindTableData(List<XElement> descriptions, string? rgbTableId)
        {
            if (!string.IsNullOrEmpty(rgbTableId))
            {
                XName tableName = CrsNs + ("Table_" + rgbTableId);
                foreach (var desc in descriptions)
                {
                    string? value = (string?)desc.Attribute(tableName);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
                return null;
            }

            foreach (var desc in descriptions)
            {
                foreach (var attr in desc.Attributes())
                {
                    if (attr.Name.Namespace == CrsNs &&
                        attr.Name.LocalName.StartsWith("Table_", StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(attr.Value))
                    {
                        return attr.Value;
                    }
                }
            }
            return null;
        }

        private static string? FindTitle(List<XElement> descriptions, XDocument doc)
        {
            foreach (var desc in descriptions)
            {
                string? lookName = (string?)desc.Attribute(CrsNs + "LookName");
                if (!string.IsNullOrWhiteSpace(lookName)) return lookName.Trim();
            }
            foreach (var desc in descriptions)
            {
                string? name = (string?)desc.Attribute(CrsNs + "Name");
                if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
            }
            foreach (var element in doc.Descendants(CrsNs + "Name"))
            {
                string trimmed = element.Value.Trim();
                if (trimmed.Length > 0) return trimmed;
            }
            return null;
        }

        private static InvalidDataException NoTable() =>
            new("XMP file has no embedded LUT table — use preset import for recipes.");

        private static sbyte[] BuildDecodeTable()
        {
            var table = new sbyte[256];
            Array.Fill(table, (sbyte)-1);
            for (int i = 0; i < EncodeTable.Length; i++)
            {
                table[EncodeTable[i]] = (sbyte)i;
            }
            return table;
        }
    }
}
