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
using System.Text;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// S28: adds a source-EXIF `Exif` item to a HEIC/HEIF file. The
    /// encoder writes no metadata item, so this appends one, adds it to
    /// `iinf` and `iloc`, references it from the primary item with
    /// `cdsc`, and shifts every absolute location by the `meta` grow.
    /// </summary>
    internal static class HeifExifInjector
    {
        public static byte[] Inject(byte[] heic, byte[] tiffExif)
        {
            try
            {
                if (heic == null || heic.Length < 16 ||
                    !Encoding.ASCII.GetString(heic, 4, 4).Equals("ftyp", StringComparison.Ordinal) ||
                    tiffExif == null || tiffExif.Length < 8)
                {
                    UserAlerts.WarnOnce("AlertExportMetadataFailed");
                    return heic ?? Array.Empty<byte>();
                }

                var top = ReadBoxes(heic, 0, heic.Length);
                var meta = top.Find(b => b.Type == "meta");
                if (meta == null || meta.Size < 12)
                {
                    UserAlerts.WarnOnce("AlertExportMetadataFailed");
                    return heic;
                }

                int metaBody = meta.Offset + 12; // size/type + full-box version
                int metaEnd = meta.Offset + meta.Size;
                var children = ReadBoxes(heic, metaBody, metaEnd);
                var pitm = children.Find(b => b.Type == "pitm");
                var iinf = children.Find(b => b.Type == "iinf");
                var iloc = children.Find(b => b.Type == "iloc");
                var iref = children.Find(b => b.Type == "iref");
                if (pitm == null || iinf == null || iloc == null)
                {
                    UserAlerts.WarnOnce("AlertExportMetadataFailed");
                    return heic;
                }

                ushort primary = ReadUInt16(heic, pitm.Offset + 12);
                var locations = ParseIloc(heic, iloc).Entries;
                ushort exifId = NextItemId(locations);
                byte[] exifData = new byte[tiffExif.Length + 10];
                WriteU32(exifData, 0, 6);
                Encoding.ASCII.GetBytes("Exif\0\0").CopyTo(exifData, 4);
                Array.Copy(tiffExif, 0, exifData, 10, tiffExif.Length);

                byte[] infe = BuildInfe(exifId);
                byte[] newIinf = AppendIinf(heic, iinf, infe);
                byte[] newIref = AppendIref(heic, iref, exifId, primary);
                byte[] ilocPlaceholder = BuildIloc(heic, iloc, locations, exifId, 0, exifData.Length, 0, metaEnd);
                int oldIrefSize = iref?.Size ?? 0;
                int metaDelta = newIinf.Length - iinf.Size + ilocPlaceholder.Length - iloc.Size
                    + newIref.Length - oldIrefSize;
                int exifOffset = heic.Length + metaDelta + 8;
                byte[] newIloc = BuildIloc(
                    heic, iloc, locations, exifId, exifOffset, exifData.Length, metaDelta, metaEnd);

                var metaStream = new MemoryStream(meta.Size + metaDelta);
                WriteU32(metaStream, (uint)(meta.Size + metaDelta));
                metaStream.Write(heic, meta.Offset + 4, 8);
                foreach (string type in new[] { "hdlr", "iloc", "iinf", "pitm", "iprp", "idat" })
                {
                    var child = children.Find(b => b.Type == type);
                    if (child == null)
                    {
                        continue;
                    }
                    if (type == "iinf")
                    {
                        metaStream.Write(newIinf);
                    }
                    else if (type == "iloc")
                    {
                        metaStream.Write(newIloc);
                    }
                    else
                    {
                        metaStream.Write(heic, child.Offset, child.Size);
                    }
                }
                foreach (var child in children)
                {
                    if (child.Type is "hdlr" or "iloc" or "iinf" or "pitm" or "iprp" or "idat" or "iref")
                    {
                        continue;
                    }
                    metaStream.Write(heic, child.Offset, child.Size);
                }
                metaStream.Write(newIref);

                var output = new MemoryStream(heic.Length + metaDelta + 8 + exifData.Length);
                output.Write(heic, 0, meta.Offset);
                metaStream.Position = 0;
                metaStream.CopyTo(output);
                output.Write(heic, metaEnd, heic.Length - metaEnd);
                byte[] shifted = output.ToArray();
                ShiftTopLevelStco(shifted, meta.Offset + meta.Size + metaDelta, metaDelta);
                output = new MemoryStream(shifted.Length + 8 + exifData.Length);
                output.Write(shifted, 0, shifted.Length);
                WriteU32(output, (uint)(8 + exifData.Length));
                output.Write(Encoding.ASCII.GetBytes("mdat"));
                output.Write(exifData, 0, exifData.Length);
                return output.ToArray();
            }
            catch (Exception ex)
            {
                AppLog.Warn("HeifExif", "Could not embed EXIF into the HEIC output", ex);
                UserAlerts.WarnOnce("AlertExportMetadataFailed");
                return heic;
            }
        }

        private sealed record Box(int Offset, int Size, string Type);

        private static List<Box> ReadBoxes(byte[] data, int start, int end)
        {
            var boxes = new List<Box>();
            int pos = start;
            while (pos + 8 <= end)
            {
                long size = ReadUInt32(data, pos);
                string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                int header = 8;
                if (size == 1)
                {
                    if (pos + 16 > end) break;
                    size = (long)ReadUInt64(data, pos + 8);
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

        private sealed class IlocEntry
        {
            public uint Id;
            public ushort Method;
            public ushort DataRef;
            public ulong BaseOffset;
            public List<(ulong Offset, ulong Length, ulong Index)> Extents = new();
        }

        private static (int Version, int OffsetSize, int LengthSize, int BaseSize, int IndexSize,
            int IdSize, List<IlocEntry> Entries) ParseIloc(byte[] data, Box box)
        {
            int pos = box.Offset + 8;
            int version = data[pos];
            int offsetSize = data[pos + 4] >> 4;
            int lengthSize = data[pos + 4] & 0x0F;
            int baseSize = data[pos + 5] >> 4;
            int indexSize = version == 1 || version == 2 ? data[pos + 5] & 0x0F : 0;
            pos += 6;
            int idSize = version < 2 ? 2 : 4;
            uint count = version < 2 ? ReadUInt16(data, pos) : ReadUInt32(data, pos);
            pos += version < 2 ? 2 : 4;
            var entries = new List<IlocEntry>((int)count);
            for (uint i = 0; i < count; i++)
            {
                var entry = new IlocEntry
                {
                    Id = version < 2 ? ReadUInt16(data, pos) : ReadUInt32(data, pos)
                };
                pos += idSize;
                if (version == 1 || version == 2)
                {
                    entry.Method = (ushort)(ReadUInt16(data, pos) & 0x0F);
                    pos += 2;
                }
                entry.DataRef = ReadUInt16(data, pos);
                pos += 2;
                entry.BaseOffset = ReadUInt(data, pos, baseSize);
                pos += baseSize;
                int extents = ReadUInt16(data, pos);
                pos += 2;
                for (int e = 0; e < extents; e++)
                {
                    ulong index = 0;
                    if ((version == 1 || version == 2) && indexSize > 0)
                    {
                        index = ReadUInt(data, pos, indexSize);
                        pos += indexSize;
                    }
                    ulong offset = ReadUInt(data, pos, offsetSize);
                    pos += offsetSize;
                    ulong length = ReadUInt(data, pos, lengthSize);
                    pos += lengthSize;
                    entry.Extents.Add((offset, length, index));
                }
                entries.Add(entry);
            }
            return (version, offsetSize, lengthSize, baseSize, indexSize, idSize, entries);
        }

        private static byte[] BuildIloc(
            byte[] source, Box oldBox, List<IlocEntry> entries, ushort exifId,
            long exifOffset, int exifLength, int metaDelta, int shiftFrom)
        {
            var data = new MemoryStream(oldBox.Size + 32);
            WriteU32(data, 0);
            data.WriteByte((byte)'i');
            data.WriteByte((byte)'l');
            data.WriteByte((byte)'o');
            data.WriteByte((byte)'c');
            int version = source[oldBox.Offset + 8];
            int offsetSize = source[oldBox.Offset + 12] >> 4;
            int lengthSize = source[oldBox.Offset + 12] & 0x0F;
            // S28: the decoders accept an Exif item most readily when its
            // absolute location is a base offset, as HEIF's own writer
            // makes it. Rebuild every entry that way.
            int baseSize = 4;
            int indexSize = version == 1 || version == 2 ? source[oldBox.Offset + 13] & 0x0F : 0;
            WriteU32(data, (uint)(version << 24));
            data.WriteByte((byte)((offsetSize << 4) | lengthSize));
            data.WriteByte((byte)((baseSize << 4) | indexSize));
            int countSize = version < 2 ? 2 : 4;
            WriteUInt(data, (ulong)(entries.Count + 1), countSize);
            bool patch = exifOffset != 0;
            foreach (var entry in entries)
            {
                WriteUInt(data, entry.Id, version < 2 ? 2 : 4);
                if (version == 1 || version == 2)
                {
                    WriteUInt(data, entry.Method, 2);
                }
                WriteUInt(data, entry.DataRef, 2);
                ulong baseOffset = entry.BaseOffset;
                bool offsetInBase = baseOffset != 0;
                if (!offsetInBase && entry.Extents.Count == 1)
                {
                    baseOffset = entry.Extents[0].Offset;
                    offsetInBase = true;
                }
                // Only absolute item locations (construction method 0) that point after
                // the old meta box move when meta grows. Method 1 addresses the meta
                // box's own idat payload and method 2 another file, so both stay put;
                // absolute offsets to data before meta do not move either.
                bool absolute = entry.Method == 0;
                if (patch && absolute && offsetInBase && baseOffset >= (ulong)shiftFrom)
                {
                    baseOffset = checked((ulong)((long)baseOffset + metaDelta));
                }
                WriteUInt(data, baseOffset, baseSize);
                WriteUInt(data, (ulong)entry.Extents.Count, 2);
                foreach (var extent in entry.Extents)
                {
                    if ((version == 1 || version == 2) && indexSize > 0)
                    {
                        WriteUInt(data, extent.Index, indexSize);
                    }
                    ulong offset = offsetInBase ? 0 : extent.Offset;
                    if (patch && absolute && !offsetInBase && offset >= (ulong)shiftFrom)
                    {
                        offset = checked((ulong)((long)offset + metaDelta));
                    }
                    WriteUInt(data, offset, offsetSize);
                    WriteUInt(data, extent.Length, lengthSize);
                }
            }
            WriteUInt(data, exifId, version < 2 ? 2 : 4);
            if (version == 1 || version == 2)
            {
                WriteUInt(data, 0, 2);
            }
            WriteUInt(data, 0, 2);
            ulong exifBase = baseSize > 0 ? (ulong)exifOffset : 0;
            WriteUInt(data, exifBase, baseSize);
            WriteUInt(data, 1, 2);
            if ((version == 1 || version == 2) && indexSize > 0)
            {
                WriteUInt(data, 0, indexSize);
            }
            WriteUInt(data, baseSize > 0 ? 0 : (ulong)exifOffset, offsetSize);
            WriteUInt(data, (ulong)exifLength, lengthSize);
            byte[] bytes = data.ToArray();
            WriteU32(bytes, 0, (uint)bytes.Length);
            return bytes;
        }

        private static byte[] AppendIinf(byte[] data, Box iinf, byte[] infe)
        {
            int pos = iinf.Offset + 8;
            int version = data[pos];
            int countSize = version == 0 ? 2 : 4;
            int count = version == 0 ? ReadUInt16(data, pos + 4) : (int)ReadUInt32(data, pos + 4);
            int entriesStart = pos + 4 + countSize;
            var output = new MemoryStream(iinf.Size + infe.Length);
            WriteU32(output, 0);
            output.Write(Encoding.ASCII.GetBytes("iinf"));
            output.Write(data, pos, 4);
            WriteUInt(output, (ulong)(count + 1), countSize);
            output.Write(data, entriesStart, iinf.Offset + iinf.Size - entriesStart);
            output.Write(infe);
            byte[] bytes = output.ToArray();
            WriteU32(bytes, 0, (uint)bytes.Length);
            return bytes;
        }

        private static byte[] BuildInfe(ushort id)
        {
            var data = new MemoryStream(21);
            WriteU32(data, 21);
            data.Write(Encoding.ASCII.GetBytes("infe"));
            WriteU32(data, (2u << 24) | 1u);
            WriteUInt(data, id, 2);
            WriteUInt(data, 0, 2);
            data.Write(Encoding.ASCII.GetBytes("Exif"));
            data.WriteByte(0);
            return data.ToArray();
        }

        private static byte[] AppendIref(byte[] data, Box? iref, ushort exifId, ushort primary)
        {
            int version = 0;
            byte[] existing = Array.Empty<byte>();
            if (iref != null)
            {
                int pos = iref.Offset + 8;
                version = data[pos];
                // HEIF's ItemReferenceBox has no entry count: the child
                // reference boxes follow the full-box header directly.
                int start = pos + 4;
                existing = new byte[iref.Offset + iref.Size - start];
                Array.Copy(data, start, existing, 0, existing.Length);
            }

            var reference = new MemoryStream(14);
            WriteU32(reference, 14);
            reference.Write(Encoding.ASCII.GetBytes("cdsc"));
            WriteUInt(reference, exifId, 2);
            WriteUInt(reference, 1, 2);
            WriteUInt(reference, primary, 2);

            var output = new MemoryStream(12 + existing.Length + 14);
            WriteU32(output, 0);
            output.Write(Encoding.ASCII.GetBytes("iref"));
            WriteU32(output, (uint)(version << 24));
            output.Write(existing);
            reference.Position = 0;
            reference.CopyTo(output);
            byte[] bytes = output.ToArray();
            WriteU32(bytes, 0, (uint)bytes.Length);
            return bytes;
        }

        private static ushort NextItemId(List<IlocEntry> entries)
        {
            uint max = 0;
            foreach (var entry in entries)
            {
                if (entry.Id > max) max = entry.Id;
            }
            return (ushort)(max + 1);
        }

        private static void ShiftTopLevelStco(byte[] data, int start, int delta)
        {
            if (delta == 0) return;
            var boxes = ReadBoxes(data, start, data.Length);
            foreach (var box in boxes)
            {
                if (box.Type == "stco")
                {
                    int pos = box.Offset + 8;
                    if (data[pos] != 0 || data[pos + 1] != 0 || data[pos + 2] != 0 || data[pos + 3] != 0)
                    {
                        continue;
                    }
                    uint count = ReadUInt32(data, pos + 4);
                    int at = pos + 8;
                    for (uint i = 0; i < count && at + 4 <= box.Offset + box.Size; i++, at += 4)
                    {
                        WriteU32(data, at, (uint)(ReadUInt32(data, at) + delta));
                    }
                }
                else if (box.Type == "co64")
                {
                    int pos = box.Offset + 8;
                    uint count = ReadUInt32(data, pos + 4);
                    int at = pos + 8;
                    for (uint i = 0; i < count && at + 8 <= box.Offset + box.Size; i++, at += 8)
                    {
                        WriteU64(data, at, (ulong)((long)ReadUInt64(data, at) + delta));
                    }
                }
                else if (box.Type is "moov" or "trak" or "mdia" or "minf" or "stbl")
                {
                    ShiftTopLevelStco(data, box.Offset + 8, delta);
                }
                else if (box.Type == "meta")
                {
                    ShiftTopLevelStco(data, box.Offset + 12, delta);
                }
            }
        }

        private static ushort ReadUInt16(byte[] data, int pos) =>
            (ushort)((data[pos] << 8) | data[pos + 1]);

        private static uint ReadUInt32(byte[] data, int pos) =>
            ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) |
            ((uint)data[pos + 2] << 8) | data[pos + 3];

        private static ulong ReadUInt64(byte[] data, int pos) =>
            ((ulong)ReadUInt32(data, pos) << 32) | ReadUInt32(data, pos + 4);

        private static ulong ReadUInt(byte[] data, int pos, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++)
            {
                value = (value << 8) | data[pos + i];
            }
            return value;
        }

        private static void WriteU32(Stream stream, uint value)
        {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        private static void WriteU32(byte[] data, int pos, uint value)
        {
            data[pos] = (byte)(value >> 24);
            data[pos + 1] = (byte)(value >> 16);
            data[pos + 2] = (byte)(value >> 8);
            data[pos + 3] = (byte)value;
        }

        private static void WriteU64(byte[] data, int pos, ulong value)
        {
            WriteU32(data, pos, (uint)(value >> 32));
            WriteU32(data, pos + 4, (uint)value);
        }

        private static void WriteUInt(Stream stream, ulong value, int size)
        {
            for (int i = size - 1; i >= 0; i--)
            {
                stream.WriteByte((byte)(value >> (8 * i)));
            }
        }
    }
}
