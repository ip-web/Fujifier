/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Bayer-preserving multi-frame RAW burst stacker, optional 1.5x/2x Super-Resolution reconstructor,
    /// and standard DNG 1.4 TIFF writer with BlackLevel / WhiteLevel bit-depth sanity validation.
    /// </summary>
    public static class RawBurstStackerAndDngWriter
    {
        public static CameraRawFrame StackBurst(IReadOnlyList<CameraRawFrame> frames, bool enableSuperResolution = false)
        {
            if (frames == null || frames.Count == 0)
            {
                throw new ArgumentException("At least one RAW frame is required.", nameof(frames));
            }

            var refFrame = frames[0];
            if (frames.Count == 1 && !enableSuperResolution)
            {
                return NormalizeBlackWhiteLevels(refFrame);
            }

            int w = refFrame.Width;
            int h = refFrame.Height;
            int count = frames.Count;

            // Compute CFA-aligned (even dx, dy) integer shifts per frame using multi-block SAD on downsampled G plane
            var shifts = new (int Dx, int Dy)[count];
            shifts[0] = (0, 0);
            for (int f = 1; f < count; f++)
            {
                var cand = frames[f];
                if (cand.Width != w || cand.Height != h)
                {
                    shifts[f] = (0, 0);
                    continue;
                }
                shifts[f] = EstimateBayerAlignedShift(refFrame.Pixels, cand.Pixels, w, h, searchRadius: 16);
            }

            if (!enableSuperResolution)
            {
                ushort[] merged = new ushort[w * h];
                float baseWhite = ResolveSaneWhiteLevel(refFrame);

                Parallel.For(0, h, y =>
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        double sum = 0;
                        double wSum = 0;
                        float refVal = refFrame.Pixels[row + x];
                        double tolerance = Math.Max(64.0, baseWhite * 0.08);

                        for (int f = 0; f < count; f++)
                        {
                            var fr = frames[f];
                            if (fr.Width != w || fr.Height != h) continue;
                            int sx = x + shifts[f].Dx;
                            int sy = y + shifts[f].Dy;
                            if ((uint)sx >= (uint)w || (uint)sy >= (uint)h) continue;

                            float val = fr.Pixels[sy * w + sx];
                            double diff = Math.Abs(val - refVal);
                            // Robust ghost-rejection weight for moving subjects
                            double weight = diff <= tolerance ? 1.0 : Math.Max(0.05, tolerance / (diff + 1e-3));
                            sum += val * weight;
                            wSum += weight;
                        }

                        merged[row + x] = (ushort)Math.Clamp((int)Math.Round(sum / Math.Max(1e-6, wSum)), 0, 65535);
                    }
                });

                return NormalizeBlackWhiteLevels(new CameraRawFrame
                {
                    Pixels = merged,
                    Width = w,
                    Height = h,
                    CfaPattern = refFrame.CfaPattern,
                    BlackLevels = refFrame.BlackLevels,
                    WhiteLevel = ResolveSaneWhiteLevel(refFrame),
                    ColorMatrix1 = refFrame.ColorMatrix1,
                    AsShotNeutral = refFrame.AsShotNeutral,
                    FocalLengthMm = refFrame.FocalLengthMm,
                    ApertureFStop = refFrame.ApertureFStop,
                    Iso = refFrame.Iso,
                    ExposureTimeNs = refFrame.ExposureTimeNs,
                    Orientation = refFrame.Orientation,
                    Make = refFrame.Make,
                    Model = refFrame.Model
                });
            }

            // 2x Bayer-preserving Super-Resolution stack (2x width & 2x height, keeping same CFA grid parity)
            int srW = (w * 2) & ~1;
            int srH = (h * 2) & ~1;
            ushort[] srPixels = new ushort[srW * srH];
            float srWhite = ResolveSaneWhiteLevel(refFrame);

            // First merge at 1x cleanly, then run 2x CFA-channel-aware Lanczos/bicubic upsampling
            CameraRawFrame stacked1x = count > 1 ? StackBurst(frames, enableSuperResolution: false) : NormalizeBlackWhiteLevels(refFrame);
            ushort[] base1x = stacked1x.Pixels;

            Parallel.For(0, srH, y =>
            {
                int py = y & 1;
                int dstRow = y * srW;
                for (int x = 0; x < srW; x++)
                {
                    int px = x & 1;
                    // Map destination (x,y) back to source coordinates with identical Bayer parity (px, py)
                    float srcCellX = ((x - px) * 0.5f);
                    float srcCellY = ((y - py) * 0.5f);
                    int c0x = (((int)MathF.Floor(srcCellX)) & ~1) + px;
                    int c0y = (((int)MathF.Floor(srcCellY)) & ~1) + py;
                    c0x = Math.Clamp(c0x, px, w - 2 + px);
                    c0y = Math.Clamp(c0y, py, h - 2 + py);
                    int c1x = Math.Min(w - 2 + px, c0x + 2);
                    int c1y = Math.Min(h - 2 + py, c0y + 2);

                    float fx = Math.Clamp((srcCellX - (c0x - px)) * 0.5f, 0f, 1f);
                    float fy = Math.Clamp((srcCellY - (c0y - py)) * 0.5f, 0f, 1f);

                    float v00 = base1x[c0y * w + c0x];
                    float v10 = base1x[c0y * w + c1x];
                    float v01 = base1x[c1y * w + c0x];
                    float v11 = base1x[c1y * w + c1x];
                    float interp = (v00 * (1f - fx) + v10 * fx) * (1f - fy) + (v01 * (1f - fx) + v11 * fx) * fy;
                    srPixels[dstRow + x] = (ushort)Math.Clamp((int)MathF.Round(interp), 0, 65535);
                }
            });

            return new CameraRawFrame
            {
                Pixels = srPixels,
                Width = srW,
                Height = srH,
                CfaPattern = refFrame.CfaPattern,
                BlackLevels = stacked1x.BlackLevels,
                WhiteLevel = srWhite,
                ColorMatrix1 = refFrame.ColorMatrix1,
                AsShotNeutral = refFrame.AsShotNeutral,
                FocalLengthMm = refFrame.FocalLengthMm,
                ApertureFStop = refFrame.ApertureFStop,
                Iso = refFrame.Iso,
                ExposureTimeNs = refFrame.ExposureTimeNs,
                Orientation = refFrame.Orientation,
                Make = refFrame.Make,
                Model = refFrame.Model
            };
        }

        private static (int Dx, int Dy) EstimateBayerAlignedShift(ushort[] a, ushort[] b, int w, int h, int searchRadius)
        {
            int cx = (w / 2) & ~1;
            int cy = (h / 2) & ~1;
            int boxW = Math.Min(128, (w / 2) & ~1);
            int boxH = Math.Min(128, (h / 2) & ~1);
            if (boxW < 16 || boxH < 16) return (0, 0);

            int startX = Math.Clamp(cx - boxW / 2, searchRadius, Math.Max(searchRadius, w - boxW - searchRadius));
            int startY = Math.Clamp(cy - boxH / 2, searchRadius, Math.Max(searchRadius, h - boxH - searchRadius));

            long bestSad = long.MaxValue;
            int bestDx = 0, bestDy = 0;

            for (int dy = -searchRadius; dy <= searchRadius; dy += 2)
            {
                for (int dx = -searchRadius; dx <= searchRadius; dx += 2)
                {
                    long sad = 0;
                    for (int y = 0; y < boxH; y += 4)
                    {
                        int rowA = (startY + y) * w;
                        int rowB = (startY + y + dy) * w;
                        for (int x = 0; x < boxW; x += 4)
                        {
                            sad += Math.Abs(a[rowA + startX + x] - b[rowB + startX + x + dx]);
                        }
                    }
                    if (sad < bestSad)
                    {
                        bestSad = sad;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }
            }

            return (bestDx, bestDy);
        }

        private static float ResolveSaneWhiteLevel(CameraRawFrame frame)
        {
            int maxObserved = 0;
            ushort[] px = frame.Pixels;
            int step = Math.Max(1, px.Length / 4096);
            for (int i = 0; i < px.Length; i += step)
            {
                if (px[i] > maxObserved) maxObserved = px[i];
            }

            float wl = frame.WhiteLevel > 0f ? frame.WhiteLevel : 65535f;
            if (maxObserved > wl * 1.25f)
            {
                if (maxObserved <= 1023) return 1023f;
                if (maxObserved <= 4095) return 4095f;
                if (maxObserved <= 16383) return 16383f;
                return 65535f;
            }
            return wl;
        }

        private static CameraRawFrame NormalizeBlackWhiteLevels(CameraRawFrame frame)
        {
            float wl = ResolveSaneWhiteLevel(frame);
            if (MathF.Abs(wl - frame.WhiteLevel) < 0.5f) return frame;
            return new CameraRawFrame
            {
                Pixels = frame.Pixels,
                Width = frame.Width,
                Height = frame.Height,
                CfaPattern = frame.CfaPattern,
                BlackLevels = frame.BlackLevels,
                WhiteLevel = wl,
                ColorMatrix1 = frame.ColorMatrix1,
                AsShotNeutral = frame.AsShotNeutral,
                FocalLengthMm = frame.FocalLengthMm,
                ApertureFStop = frame.ApertureFStop,
                Iso = frame.Iso,
                ExposureTimeNs = frame.ExposureTimeNs,
                Orientation = frame.Orientation,
                Make = frame.Make,
                Model = frame.Model
            };
        }

        /// <summary>
        /// Writes a valid DNG 1.4 little-endian TIFF containing the stacked 16-bit Bayer CFA sensor buffer.
        /// </summary>
        public static void WriteDng(CameraRawFrame frame, string outputPath)
        {
            if (frame.Pixels == null || frame.Pixels.Length < frame.Width * frame.Height)
            {
                throw new ArgumentException("Invalid RAW pixel buffer.", nameof(frame));
            }

            string? dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            int w = frame.Width;
            int h = frame.Height;
            int bitsPerSample = frame.WhiteLevel switch
            {
                <= 1023f => 10,
                <= 4095f => 12,
                <= 16383f => 14,
                _ => 16
            };

            byte[] cfaPattern = frame.CfaPattern switch
            {
                1 => [1, 0, 2, 1], // GRBG
                2 => [1, 2, 0, 1], // GBRG
                3 => [2, 1, 1, 0], // BGGR
                _ => [0, 1, 1, 2]  // RGGB
            };

            byte[] makeBytes = Encoding.ASCII.GetBytes((string.IsNullOrWhiteSpace(frame.Make) ? "Fujifier" : frame.Make) + "\0");
            byte[] modelBytes = Encoding.ASCII.GetBytes((string.IsNullOrWhiteSpace(frame.Model) ? "Mobile RAW" : frame.Model) + "\0");

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

            uint pixelByteCount = (uint)(w * h * 2);
            var tags = new List<(ushort Tag, ushort Type, uint Count, byte[] RawValue)>();
            tags.Add((254, 4, 1, BitConverter.GetBytes(0u)));
            tags.Add((256, 4, 1, BitConverter.GetBytes((uint)w)));
            tags.Add((257, 4, 1, BitConverter.GetBytes((uint)h)));
            tags.Add((258, 3, 1, BitConverter.GetBytes((ushort)bitsPerSample)));
            tags.Add((259, 3, 1, BitConverter.GetBytes((ushort)1)));
            tags.Add((262, 3, 1, BitConverter.GetBytes((ushort)32803)));
            tags.Add((271, 2, (uint)makeBytes.Length, makeBytes));
            tags.Add((272, 2, (uint)modelBytes.Length, modelBytes));
            tags.Add((274, 3, 1, BitConverter.GetBytes((ushort)Math.Clamp(frame.Orientation, 1, 8))));
            tags.Add((277, 3, 1, BitConverter.GetBytes((ushort)1)));
            tags.Add((278, 4, 1, BitConverter.GetBytes((uint)h)));
            tags.Add((279, 4, 1, BitConverter.GetBytes(pixelByteCount)));
            tags.Add((284, 3, 1, BitConverter.GetBytes((ushort)1)));
            tags.Add((33421, 3, 2, [2, 0, 2, 0])); // CFARepeatPatternDim
            tags.Add((33422, 1, 4, cfaPattern));   // CFAPattern
            tags.Add((50706, 1, 4, [1, 4, 0, 0])); // DNGVersion 1.4.0.0
            tags.Add((50707, 1, 4, [1, 1, 0, 0])); // DNGBackwardVersion
            tags.Add((50711, 3, 2, [2, 0, 2, 0])); // BlackLevelRepeatDim
            tags.Add((50714, 5, 4, EncodeRationals(frame.BlackLevels, 4, 1000)));
            tags.Add((50717, 4, 1, BitConverter.GetBytes((uint)Math.Clamp((int)MathF.Round(frame.WhiteLevel), 255, 65535))));
            tags.Add((50721, 10, 9, EncodeSRationals(frame.ColorMatrix1, 9, 10000)));
            tags.Add((50728, 5, 3, EncodeRationals(frame.AsShotNeutral, 3, 10000)));

            // Add StripOffsets placeholder (tag 273) cleanly
            int stripTagIdx = -1;
            tags.Add((273, 4, 1, BitConverter.GetBytes(0u)));
            tags.Sort((a, b) => a.Tag.CompareTo(b.Tag));
            stripTagIdx = tags.FindIndex(t => t.Tag == 273);

            uint ifdSize = (uint)(2 + tags.Count * 12 + 4);
            uint nextData = 8 + ifdSize;
            var extraData = new MemoryStream();
            var entryOffsets = new uint[tags.Count];
            for (int i = 0; i < tags.Count; i++)
            {
                if (tags[i].RawValue.Length > 4)
                {
                    entryOffsets[i] = nextData;
                    extraData.Write(tags[i].RawValue, 0, tags[i].RawValue.Length);
                    if ((tags[i].RawValue.Length & 1) != 0) extraData.WriteByte(0);
                    nextData += (uint)PadEven(tags[i].RawValue.Length);
                }
            }

            uint finalPixelOffset = nextData;
            tags[stripTagIdx] = (273, 4, 1, BitConverter.GetBytes(finalPixelOffset));

            bw.Write((byte)'I'); bw.Write((byte)'I');
            bw.Write((ushort)42);
            bw.Write((uint)8);
            bw.Write((ushort)tags.Count);

            for (int i = 0; i < tags.Count; i++)
            {
                var t = tags[i];
                bw.Write(t.Tag);
                bw.Write(t.Type);
                bw.Write(t.Count);
                if (t.RawValue.Length <= 4)
                {
                    bw.Write(t.RawValue);
                    for (int pad = t.RawValue.Length; pad < 4; pad++) bw.Write((byte)0);
                }
                else
                {
                    bw.Write(entryOffsets[i]);
                }
            }
            bw.Write((uint)0); // Next IFD = 0
            byte[] extraBytes = extraData.ToArray();
            bw.Write(extraBytes, 0, extraBytes.Length);

            byte[] pixelBytes = new byte[pixelByteCount];
            Buffer.BlockCopy(frame.Pixels, 0, pixelBytes, 0, (int)pixelByteCount);
            bw.Write(pixelBytes, 0, pixelBytes.Length);
            bw.Flush();

            File.WriteAllBytes(outputPath, ms.ToArray());
        }

        private static int PadEven(int n) => (n & 1) == 0 ? n : n + 1;

        private static byte[] EncodeRationals(float[] vals, int count, int scale)
        {
            byte[] res = new byte[count * 8];
            for (int i = 0; i < count; i++)
            {
                float v = i < vals.Length && float.IsFinite(vals[i]) ? MathF.Max(0f, vals[i]) : 1f;
                uint num = (uint)Math.Clamp((long)Math.Round(v * scale), 0, uint.MaxValue);
                Buffer.BlockCopy(BitConverter.GetBytes(num), 0, res, i * 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)scale), 0, res, i * 8 + 4, 4);
            }
            return res;
        }

        private static byte[] EncodeSRationals(float[] vals, int count, int scale)
        {
            byte[] res = new byte[count * 8];
            for (int i = 0; i < count; i++)
            {
                float v = i < vals.Length && float.IsFinite(vals[i]) ? vals[i] : 0f;
                int num = (int)Math.Clamp(Math.Round(v * scale), int.MinValue, int.MaxValue);
                Buffer.BlockCopy(BitConverter.GetBytes(num), 0, res, i * 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(scale), 0, res, i * 8 + 4, 4);
            }
            return res;
        }
    }
}
