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
using System.Linq;
using System.Text;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// C3-006: the Exif injector grows the meta box, so absolute item offsets that
    /// point after it move. idat-relative items and items stored before meta do not.
    /// </summary>
    [Trait("Category", "Fast")]
    public class HeifExifInjectorTests
    {
        private static readonly byte[] TiffExif =
        {
            (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0,
            0, 0, 0, 0, 0, 0
        };

        [Fact]
        public void Inject_ShiftsPostMetaItemsButLeavesIdatAndPreMetaItemsInPlace()
        {
            byte[] idatPayload = new byte[24];
            byte[] preMetaPayload = new byte[16];
            byte[] postMetaPayload = new byte[20];
            for (int i = 0; i < idatPayload.Length; i++) idatPayload[i] = (byte)(0xA0 + i);
            for (int i = 0; i < preMetaPayload.Length; i++) preMetaPayload[i] = (byte)(0x10 + i);
            for (int i = 0; i < postMetaPayload.Length; i++) postMetaPayload[i] = (byte)(0x40 + i);

            byte[] heic = BuildSyntheticHeic(idatPayload, preMetaPayload, postMetaPayload);
            TestBox oldMeta = ReadBoxes(heic, 0, heic.Length).Single(b => b.Type == "meta");
            TestBox oldTopMdat = ReadBoxes(heic, 0, oldMeta.Offset).Single(b => b.Type == "mdat");
            ulong preMetaDataOffset = (ulong)oldTopMdat.Offset + 8;
            int oldPostMetaMdatOffset = oldMeta.Offset + oldMeta.Size;
            ulong postMetaDataOffset = (ulong)oldPostMetaMdatOffset + 8;

            byte[] injected = HeifExifInjector.Inject(heic, TiffExif);
            Assert.True(injected.Length > heic.Length, "the injector should append the Exif mdat");

            TestBox meta = ReadBoxes(injected, 0, injected.Length).Single(b => b.Type == "meta");
            int metaDelta = meta.Size - oldMeta.Size;
            Assert.True(metaDelta > 0);
            var children = ReadBoxes(injected, meta.Offset + 12, meta.Offset + meta.Size);
            TestBox idat = children.Single(b => b.Type == "idat");
            var entries = ReadIloc(injected, children.Single(b => b.Type == "iloc"));

            // Construction method 1: offset is relative to the idat payload, which
            // moved with meta as a unit. Shifting it would point past the data.
            IlocEntry idatItem = entries.Single(e => e.Id == 1);
            Assert.Equal((ushort)1, idatItem.Method);
            Assert.Equal(0ul, idatItem.BaseOffset + idatItem.ExtentOffset);
            Assert.Equal(idatPayload, ReadAt(injected, (ulong)idat.Offset + 8 + idatItem.BaseOffset + idatItem.ExtentOffset, idatPayload.Length));

            // Construction method 0 pointing before meta: that data did not move.
            IlocEntry preItem = entries.Single(e => e.Id == 3);
            Assert.Equal((ushort)0, preItem.Method);
            Assert.Equal(preMetaDataOffset, preItem.BaseOffset + preItem.ExtentOffset);
            Assert.Equal(preMetaPayload, ReadAt(injected, preItem.BaseOffset + preItem.ExtentOffset, preMetaPayload.Length));

            // Construction method 0 pointing after meta: that data moved by metaDelta.
            IlocEntry postItem = entries.Single(e => e.Id == 2);
            Assert.Equal((ushort)0, postItem.Method);
            Assert.Equal(postMetaDataOffset + (ulong)metaDelta, postItem.BaseOffset + postItem.ExtentOffset);
            Assert.Equal(postMetaPayload, ReadAt(injected, postItem.BaseOffset + postItem.ExtentOffset, postMetaPayload.Length));

            // The new Exif item still points at the appended mdat payload.
            IlocEntry exifItem = entries.Single(e => e.Id == 4);
            ulong exifAt = exifItem.BaseOffset + exifItem.ExtentOffset;
            Assert.Equal((uint)6, ReadU32(injected, (int)exifAt));
            Assert.Equal("Exif\0\0", Encoding.ASCII.GetString(injected, (int)exifAt + 4, 6));
            Assert.Equal(TiffExif, ReadAt(injected, exifAt + 10, TiffExif.Length));
        }

        private static byte[] BuildSyntheticHeic(byte[] idatPayload, byte[] preMetaPayload, byte[] postMetaPayload)
        {
            byte[] ftyp = Box("ftyp", Encoding.ASCII.GetBytes("heic\0\0\0\0mif1heic"));
            byte[] preMdat = Box("mdat", preMetaPayload);
            int metaOffset = ftyp.Length + preMdat.Length;
            int preMetaDataOffset = ftyp.Length + 8;

            // The meta box's size does not depend on the offset values, so build once
            // with a placeholder to learn the post-meta mdat position, then rebuild.
            byte[] meta = BuildMeta(idatPayload, 0, postMetaPayload.Length, preMetaDataOffset, preMetaPayload.Length);
            int postMetaDataOffset = metaOffset + meta.Length + 8;
            meta = BuildMeta(idatPayload, postMetaDataOffset, postMetaPayload.Length, preMetaDataOffset, preMetaPayload.Length);

            byte[] postMdat = Box("mdat", postMetaPayload);
            var result = new byte[ftyp.Length + preMdat.Length + meta.Length + postMdat.Length];
            int at = 0;
            foreach (byte[] part in new[] { ftyp, preMdat, meta, postMdat })
            {
                Array.Copy(part, 0, result, at, part.Length);
                at += part.Length;
            }
            return result;
        }

        private static byte[] BuildMeta(
            byte[] idatPayload, int postMetaDataOffset, int postMetaLength,
            int preMetaDataOffset, int preMetaLength)
        {
            byte[] pitm = FullBox("pitm", 0, U16(1));
            byte[] iinf = FullBox("iinf", 0, Concat(U16(1), Infe(1, "hvc1")));
            byte[] iloc = BuildIlocBox(
                (1, 1, 0, 0, (ulong)idatPayload.Length),
                (2, 0, (ulong)postMetaDataOffset, 0, (ulong)postMetaLength),
                (3, 0, (ulong)preMetaDataOffset, 0, (ulong)preMetaLength));
            byte[] idat = Box("idat", idatPayload);
            return FullBox("meta", 0, Concat(pitm, iinf, iloc, idat));
        }

        private static byte[] BuildIlocBox(
            params (ushort Id, ushort Method, ulong BaseOffset, ulong ExtentOffset, ulong Length)[] entries)
        {
            var payload = new List<byte>
            {
                0x44, // offset_size = 4, length_size = 4
                0x40  // base_offset_size = 4, index_size = 0
            };
            AddU16(payload, (ushort)entries.Length);
            foreach (var entry in entries)
            {
                AddU16(payload, entry.Id);
                AddU16(payload, entry.Method);
                AddU16(payload, 0); // data_reference_index
                AddU32(payload, (uint)entry.BaseOffset);
                AddU16(payload, 1); // one extent
                AddU32(payload, (uint)entry.ExtentOffset);
                AddU32(payload, (uint)entry.Length);
            }
            return FullBox("iloc", 1, payload.ToArray());
        }

        private static byte[] Infe(ushort id, string itemType)
        {
            var payload = new List<byte>();
            AddU16(payload, id);
            AddU16(payload, 0); // item_protection_index
            payload.AddRange(Encoding.ASCII.GetBytes(itemType));
            payload.Add(0); // empty item_name
            return FullBox("infe", 2, payload.ToArray());
        }

        private static byte[] Box(string type, byte[] payload)
        {
            var bytes = new byte[payload.Length + 8];
            WriteU32(bytes, 0, (uint)bytes.Length);
            Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
            payload.CopyTo(bytes, 8);
            return bytes;
        }

        private static byte[] FullBox(string type, int version, byte[] payload)
        {
            var full = new byte[payload.Length + 4];
            full[0] = (byte)version;
            payload.CopyTo(full, 4);
            return Box(type, full);
        }

        private static byte[] Concat(params byte[][] parts)
        {
            var result = new byte[parts.Sum(p => p.Length)];
            int at = 0;
            foreach (byte[] part in parts)
            {
                Array.Copy(part, 0, result, at, part.Length);
                at += part.Length;
            }
            return result;
        }

        private static byte[] U16(ushort value) => new[] { (byte)(value >> 8), (byte)value };

        private static void AddU16(List<byte> buffer, ushort value)
        {
            buffer.Add((byte)(value >> 8));
            buffer.Add((byte)value);
        }

        private static void AddU32(List<byte> buffer, uint value)
        {
            buffer.Add((byte)(value >> 24));
            buffer.Add((byte)(value >> 16));
            buffer.Add((byte)(value >> 8));
            buffer.Add((byte)value);
        }

        private sealed record TestBox(int Offset, int Size, string Type);

        private static List<TestBox> ReadBoxes(byte[] data, int start, int end)
        {
            var boxes = new List<TestBox>();
            int pos = start;
            while (pos + 8 <= end)
            {
                long size = ReadU32(data, pos);
                string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                if (size < 8 || pos + size > end)
                {
                    break;
                }
                boxes.Add(new TestBox(pos, (int)size, type));
                pos += (int)size;
            }
            return boxes;
        }

        private sealed record IlocEntry(ushort Id, ushort Method, ulong BaseOffset, ulong ExtentOffset, ulong Length);

        private static List<IlocEntry> ReadIloc(byte[] data, TestBox box)
        {
            int pos = box.Offset + 8;
            int version = data[pos];
            int offsetSize = data[pos + 4] >> 4;
            int lengthSize = data[pos + 4] & 0x0F;
            int baseSize = data[pos + 5] >> 4;
            int indexSize = version == 1 || version == 2 ? data[pos + 5] & 0x0F : 0;
            pos += 6;
            int idSize = version < 2 ? 2 : 4;
            int count = version < 2 ? ReadU16(data, pos) : (int)ReadU32(data, pos);
            pos += version < 2 ? 2 : 4;
            var entries = new List<IlocEntry>();
            for (int i = 0; i < count; i++)
            {
                ushort id = (ushort)ReadUInt(data, pos, idSize);
                pos += idSize;
                ushort method = 0;
                if (version == 1 || version == 2)
                {
                    method = (ushort)(ReadU16(data, pos) & 0x0F);
                    pos += 2;
                }
                pos += 2; // data_reference_index
                ulong baseOffset = ReadUInt(data, pos, baseSize);
                pos += baseSize;
                int extentCount = ReadU16(data, pos);
                pos += 2;
                for (int e = 0; e < extentCount; e++)
                {
                    if ((version == 1 || version == 2) && indexSize > 0)
                    {
                        pos += indexSize;
                    }
                    ulong offset = ReadUInt(data, pos, offsetSize);
                    pos += offsetSize;
                    ulong length = ReadUInt(data, pos, lengthSize);
                    pos += lengthSize;
                    entries.Add(new IlocEntry(id, method, baseOffset, offset, length));
                }
            }
            return entries;
        }

        private static byte[] ReadAt(byte[] data, ulong offset, int length)
        {
            Assert.True(offset + (ulong)length <= (ulong)data.Length, "item data must lie inside the file");
            return data.AsSpan((int)offset, length).ToArray();
        }

        private static ushort ReadU16(byte[] data, int pos) =>
            (ushort)((data[pos] << 8) | data[pos + 1]);

        private static uint ReadU32(byte[] data, int pos) =>
            ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) |
            ((uint)data[pos + 2] << 8) | data[pos + 3];

        private static ulong ReadUInt(byte[] data, int pos, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++)
            {
                value = (value << 8) | data[pos + i];
            }
            return value;
        }

        private static void WriteU32(byte[] data, int pos, uint value)
        {
            data[pos] = (byte)(value >> 24);
            data[pos + 1] = (byte)(value >> 16);
            data[pos + 2] = (byte)(value >> 8);
            data[pos + 3] = (byte)value;
        }
    }
}
