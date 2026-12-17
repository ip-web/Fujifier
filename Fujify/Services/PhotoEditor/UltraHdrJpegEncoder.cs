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
using System.Globalization;
using System.IO;
using System.Text;
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Pure C# UltraHDR / ISO 21496-1 Gainmap JPEG encoder (compatible with Android 14+ UltraHDR, Chrome, and Apple/Adobe readers).
    /// Packages a standard SDR JPEG primary image with GContainer + hdrgm XMP metadata, an MPF APP2 directory,
    /// and a log2 luminance gainmap secondary JPEG.
    /// </summary>
    public static class UltraHdrJpegEncoder
    {
        public static byte[] EncodeFromSdrAndSceneLinear(
            byte[] primarySdrJpegBytes,
            float[] sdrDisplayRgb,
            float[] linearSceneRgb,
            int width,
            int height,
            float hdrExposureGain = 1.0f,
            int gainmapQuality = 88)
        {
            if (primarySdrJpegBytes == null || primarySdrJpegBytes.Length < 4 ||
                primarySdrJpegBytes[0] != 0xFF || primarySdrJpegBytes[1] != 0xD8)
            {
                throw new ArgumentException("Primary SDR bytes must be a valid JPEG.", nameof(primarySdrJpegBytes));
            }
            if (width <= 0 || height <= 0 || sdrDisplayRgb.Length < width * height * 3 || linearSceneRgb.Length < width * height * 3)
            {
                throw new ArgumentException("RGB buffer dimensions do not match.");
            }

            // Downsample gainmap to <= 1/2 linear dimension for compact file size (standard Android UltraHDR uses 1/2 or 1/4)
            int gmScale = (width >= 600 && height >= 600) ? 2 : 1;
            int gmW = Math.Max(1, (width + gmScale - 1) / gmScale);
            int gmH = Math.Max(1, (height + gmScale - 1) / gmScale);

            const float offset = 0.015625f; // 1/64 standard hdrgm offset
            float[] logRatios = new float[gmW * gmH];
            float maxLog2 = 0.25f;

            for (int gy = 0; gy < gmH; gy++)
            {
                int sy = Math.Min(height - 1, gy * gmScale);
                for (int gx = 0; gx < gmW; gx++)
                {
                    int sx = Math.Min(width - 1, gx * gmScale);
                    int idx = (sy * width + sx) * 3;

                    float sr = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sdrDisplayRgb[idx], 0f, 1f));
                    float sg = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sdrDisplayRgb[idx + 1], 0f, 1f));
                    float sb = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sdrDisplayRgb[idx + 2], 0f, 1f));
                    float sdrLum = 0.2126f * sr + 0.7152f * sg + 0.0722f * sb;

                    float hr = MathF.Max(0f, linearSceneRgb[idx] * hdrExposureGain);
                    float hg = MathF.Max(0f, linearSceneRgb[idx + 1] * hdrExposureGain);
                    float hb = MathF.Max(0f, linearSceneRgb[idx + 2] * hdrExposureGain);
                    float hdrLum = MathF.Max(0.2126f * hr + 0.7152f * hg + 0.0722f * hb, MathF.Max(hr, MathF.Max(hg, hb)) * 0.85f);

                    float log2Gain = MathF.Log2((hdrLum + offset) / (sdrLum + offset));
                    log2Gain = Math.Clamp(log2Gain, 0f, 4.0f);
                    logRatios[gy * gmW + gx] = log2Gain;
                    if (log2Gain > maxLog2) maxLog2 = log2Gain;
                }
            }

            return EncodeGainMapAndAssemble(primarySdrJpegBytes, logRatios, maxLog2, gmW, gmH, gainmapQuality);
        }

        private static byte[] EncodeGainMapAndAssemble(
            byte[] primarySdrJpegBytes,
            float[] logRatios,
            float maxLog2,
            int gmW,
            int gmH,
            int gainmapQuality)
        {
            float minLog2 = 0.0f;
            float range = MathF.Max(0.25f, maxLog2 - minLog2);

            byte[] gmRgba = new byte[gmW * gmH * 4];
            for (int i = 0; i < logRatios.Length; i++)
            {
                byte v = (byte)Math.Clamp((int)MathF.Round(((logRatios[i] - minLog2) / range) * 255f), 0, 255);
                int d = i * 4;
                gmRgba[d] = v;
                gmRgba[d + 1] = v;
                gmRgba[d + 2] = v;
                gmRgba[d + 3] = 255;
            }

            byte[] gainmapJpeg;
            var gmInfo = new SKImageInfo(gmW, gmH, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
            using (var skData = SKData.CreateCopy(gmRgba))
            using (var skImg = SKImage.FromPixels(gmInfo, skData, gmW * 4))
            using (var encoded = skImg.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(gainmapQuality, 70, 98)))
            {
                gainmapJpeg = encoded.ToArray();
            }

            return AssembleUltraHdrJpeg(primarySdrJpegBytes, gainmapJpeg, minLog2, maxLog2);
        }

        /// <summary>
        /// Builds the SDR-driven gain map straight from the packed 8-bit buffer. It computes
        /// the same per-pixel values the old full-resolution float planes held, but only at the
        /// gain map's (half) resolution: no 2 x 12 B/px planes, which at 26 MP was 624 MB.
        /// </summary>
        private static byte[] EncodeSdrGainMap(
            byte[] primarySdrJpegBytes,
            byte[] sdrBytes,
            int width,
            int height,
            bool sdrIsBgra,
            float highlightBoostEv,
            int gainmapQuality)
        {
            const float offset = 0.015625f;
            int gmScale = (width >= 600 && height >= 600) ? 2 : 1;
            int gmW = Math.Max(1, (width + gmScale - 1) / gmScale);
            int gmH = Math.Max(1, (height + gmScale - 1) / gmScale);
            float[] logRatios = new float[gmW * gmH];
            float maxLog2 = 0.25f;
            float boostScale = MathF.Pow(2f, Math.Clamp(highlightBoostEv, 0.5f, 4.0f));

            for (int gy = 0; gy < gmH; gy++)
            {
                int sy = Math.Min(height - 1, gy * gmScale);
                for (int gx = 0; gx < gmW; gx++)
                {
                    int sx = Math.Min(width - 1, gx * gmScale);
                    int bIdx = (sy * width + sx) * 4;

                    float r = sdrBytes[sdrIsBgra ? bIdx + 2 : bIdx] / 255f;
                    float g = sdrBytes[bIdx + 1] / 255f;
                    float b = sdrBytes[sdrIsBgra ? bIdx : bIdx + 2] / 255f;

                    float sr = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(r, 0f, 1f));
                    float sg = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(g, 0f, 1f));
                    float sb = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(b, 0f, 1f));
                    float sdrLum = 0.2126f * sr + 0.7152f * sg + 0.0722f * sb;

                    float lr = FLog2ColorPipeline.SrgbToLinearChannel(r);
                    float lg = FLog2ColorPipeline.SrgbToLinearChannel(g);
                    float lb = FLog2ColorPipeline.SrgbToLinearChannel(b);
                    float luma = 0.2126f * lr + 0.7152f * lg + 0.0722f * lb;
                    float hlMask = MathF.Pow(Math.Clamp((luma - 0.18f) / 0.82f, 0f, 1f), 1.6f);
                    float gain = 1f + (boostScale - 1f) * hlMask;

                    float hr = MathF.Max(0f, lr * gain * 1.0f);
                    float hg = MathF.Max(0f, lg * gain * 1.0f);
                    float hb = MathF.Max(0f, lb * gain * 1.0f);
                    float hdrLum = MathF.Max(0.2126f * hr + 0.7152f * hg + 0.0722f * hb,
                        MathF.Max(hr, MathF.Max(hg, hb)) * 0.85f);

                    float log2Gain = MathF.Log2((hdrLum + offset) / (sdrLum + offset));
                    log2Gain = Math.Clamp(log2Gain, 0f, 4.0f);
                    logRatios[gy * gmW + gx] = log2Gain;
                    if (log2Gain > maxLog2) maxLog2 = log2Gain;
                }
            }

            return EncodeGainMapAndAssemble(primarySdrJpegBytes, logRatios, maxLog2, gmW, gmH, gainmapQuality);
        }

        /// <summary>
        /// Builds an Ultra HDR JPEG from a packed 8-bit SDR buffer. The channel order is
        /// stated explicitly: <paramref name="sdrIsBgra"/> is true for the camera capture
        /// buffer (BGRA8888) and false for the editor export buffer (RGBA8888).
        /// </summary>
        public static byte[] EncodeFromSdrBytes(
            byte[] primarySdrJpegBytes,
            byte[] sdrBytes,
            int width,
            int height,
            bool sdrIsBgra,
            float highlightBoostEv = 2.2f,
            int gainmapQuality = 88)
        {
            if (primarySdrJpegBytes == null || primarySdrJpegBytes.Length < 4 ||
                primarySdrJpegBytes[0] != 0xFF || primarySdrJpegBytes[1] != 0xD8)
            {
                throw new ArgumentException("Primary SDR bytes must be a valid JPEG.", nameof(primarySdrJpegBytes));
            }
            if (sdrBytes == null || width <= 0 || height <= 0 ||
                sdrBytes.Length < (long)width * height * 4)
            {
                throw new ArgumentException("SDR buffer dimensions do not match.", nameof(sdrBytes));
            }

            return EncodeSdrGainMap(
                primarySdrJpegBytes, sdrBytes, width, height, sdrIsBgra, highlightBoostEv, gainmapQuality);
        }

        private static byte[] AssembleUltraHdrJpeg(byte[] primaryJpeg, byte[] gainmapJpeg, float minLog2, float maxLog2)
        {
            string xmpXml = BuildUltraHdrXmp(gainmapJpeg.Length, minLog2, maxLog2);
            byte[] xmpHeader = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
            byte[] xmpBody = Encoding.UTF8.GetBytes(xmpXml);
            byte[] xmpApp1 = BuildJpegSegment(0xE1, Combine(xmpHeader, xmpBody));

            // Strip any previous GContainer/hdrgm XMP APP1 or MPF APP2 before inserting ours after SOI / existing EXIF
            int insertPos = FindAppInsertOffset(primaryJpeg);

            // Compute MPF segment with placeholder offsets first to get exact primary length
            byte[] mpfPlaceholder = BuildMpfApp2Segment(0, 0, 0);
            int mpfOffsetInPrimary = insertPos + xmpApp1.Length;
            int totalPrimaryLength = primaryJpeg.Length + xmpApp1.Length + mpfPlaceholder.Length;

            // MPF offsets are relative to the TIFF header ('M','M' = +4 bytes marker/length + 4 bytes 'MPF\0' = +8 from segment start)
            int mpfTiffHeaderAbsoluteOffset = mpfOffsetInPrimary + 8;
            int gainmapOffsetRelativeToMpf = totalPrimaryLength - mpfTiffHeaderAbsoluteOffset;

            byte[] mpfSegment = BuildMpfApp2Segment(totalPrimaryLength, gainmapOffsetRelativeToMpf, gainmapJpeg.Length);

            using var ms = new MemoryStream(totalPrimaryLength + gainmapJpeg.Length);
            ms.Write(primaryJpeg, 0, insertPos);
            ms.Write(xmpApp1, 0, xmpApp1.Length);
            ms.Write(mpfSegment, 0, mpfSegment.Length);
            ms.Write(primaryJpeg, insertPos, primaryJpeg.Length - insertPos);
            ms.Write(gainmapJpeg, 0, gainmapJpeg.Length);
            return ms.ToArray();
        }

        private static string BuildUltraHdrXmp(int gainmapLength, float minLog2, float maxLog2)
        {
            string minS = minLog2.ToString("0.######", CultureInfo.InvariantCulture);
            string maxS = maxLog2.ToString("0.######", CultureInfo.InvariantCulture);
            return
                "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>" +
                "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"Fujifier UltraHDR\">" +
                "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                "<rdf:Description rdf:about=\"\" " +
                "xmlns:hdrgm=\"http://ns.adobe.com/hdr-gain-map/1.0/\" " +
                "xmlns:Container=\"http://ns.google.com/photos/1.0/container/\" " +
                "xmlns:Item=\"http://ns.google.com/photos/1.0/container/item/\" " +
                "hdrgm:Version=\"1.0\" " +
                $"hdrgm:GainMapMin=\"{minS}\" " +
                $"hdrgm:GainMapMax=\"{maxS}\" " +
                "hdrgm:Gamma=\"1.0\" " +
                "hdrgm:OffsetSDR=\"0.015625\" " +
                "hdrgm:OffsetHDR=\"0.015625\" " +
                "hdrgm:HDRCapacityMin=\"0.0\" " +
                $"hdrgm:HDRCapacityMax=\"{maxS}\" " +
                "hdrgm:BaseRenditionIsHDR=\"False\">" +
                "<Container:Directory><rdf:Seq>" +
                "<rdf:li rdf:parseType=\"Resource\"><Container:Item Item:Mime=\"image/jpeg\" Item:Semantic=\"Primary\" Item:Length=\"0\" Item:Padding=\"0\"/></rdf:li>" +
                $"<rdf:li rdf:parseType=\"Resource\"><Container:Item Item:Mime=\"image/jpeg\" Item:Semantic=\"GainMap\" Item:Length=\"{gainmapLength}\"/></rdf:li>" +
                "</rdf:Seq></Container:Directory>" +
                "</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>";
        }

        private static int FindAppInsertOffset(byte[] jpeg)
        {
            int pos = 2;
            while (pos + 4 < jpeg.Length && jpeg[pos] == 0xFF)
            {
                byte marker = jpeg[pos + 1];
                if (marker == 0xE0 || marker == 0xE1)
                {
                    int segLen = (jpeg[pos + 2] << 8) | jpeg[pos + 3];
                    if (segLen < 2 || pos + 2 + segLen > jpeg.Length) break;
                    pos += 2 + segLen;
                    if (marker == 0xE1) break; // Insert right after EXIF APP1
                }
                else
                {
                    break;
                }
            }
            return pos;
        }

        private static byte[] BuildMpfApp2Segment(int primarySize, int gainmapOffsetRel, int gainmapSize)
        {
            // Big-endian TIFF inside MPF\0:
            // Offset 0..3: "MPF\0"
            // Offset 4..11 (TIFF 0..7): "MM", 0x002A, IFD offset = 8
            // TIFF 8..9: tag count = 3
            // TIFF 10..45: 3 * 12-byte IFD entries (MPFVersion, NumberOfImages, MPEntry)
            // TIFF 46..49: next IFD offset = 0
            // TIFF 50..81: 2 * 16-byte MPEntry structs
            var payload = new List<byte>(90);
            payload.AddRange(Encoding.ASCII.GetBytes("MPF\0"));
            // TIFF header
            payload.Add((byte)'M'); payload.Add((byte)'M');
            WriteU16BE(payload, 0x002A);
            WriteU32BE(payload, 8);
            // IFD entry count = 3
            WriteU16BE(payload, 3);
            // Tag 0xB000 MPFVersion ("0100", UNDEFINED=7, count=4, inline)
            WriteU16BE(payload, 0xB000); WriteU16BE(payload, 7); WriteU32BE(payload, 4);
            payload.Add((byte)'0'); payload.Add((byte)'1'); payload.Add((byte)'0'); payload.Add((byte)'0');
            // Tag 0xB001 NumberOfImages (LONG=4, count=1, value=2)
            WriteU16BE(payload, 0xB001); WriteU16BE(payload, 4); WriteU32BE(payload, 1); WriteU32BE(payload, 2);
            // Tag 0xB002 MPEntry (UNDEFINED=7, count=32, offset=50)
            WriteU16BE(payload, 0xB002); WriteU16BE(payload, 7); WriteU32BE(payload, 32); WriteU32BE(payload, 50);
            // Next IFD = 0
            WriteU32BE(payload, 0);
            // MP Entry 0 (Primary): flags = 0x030000 (Baseline MP Primary Image), size, offset = 0, dep1/2 = 0
            WriteU32BE(payload, 0x030000);
            WriteU32BE(payload, (uint)primarySize);
            WriteU32BE(payload, 0);
            WriteU16BE(payload, 0); WriteU16BE(payload, 0);
            // MP Entry 1 (GainMap): flags = 0x000000 (Undefined/Secondary), size, offset relative to TIFF header, dep1/2 = 0
            WriteU32BE(payload, 0x000000);
            WriteU32BE(payload, (uint)gainmapSize);
            WriteU32BE(payload, (uint)gainmapOffsetRel);
            WriteU16BE(payload, 0); WriteU16BE(payload, 0);

            return BuildJpegSegment(0xE2, payload.ToArray());
        }

        private static byte[] BuildJpegSegment(byte markerCode, byte[] payload)
        {
            int len = payload.Length + 2;
            byte[] seg = new byte[2 + len];
            seg[0] = 0xFF;
            seg[1] = markerCode;
            seg[2] = (byte)((len >> 8) & 0xFF);
            seg[3] = (byte)(len & 0xFF);
            Buffer.BlockCopy(payload, 0, seg, 4, payload.Length);
            return seg;
        }

        private static byte[] Combine(byte[] a, byte[] b)
        {
            byte[] res = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, res, 0, a.Length);
            Buffer.BlockCopy(b, 0, res, a.Length, b.Length);
            return res;
        }

        private static void WriteU16BE(List<byte> buf, ushort v)
        {
            buf.Add((byte)((v >> 8) & 0xFF));
            buf.Add((byte)(v & 0xFF));
        }

        private static void WriteU32BE(List<byte> buf, uint v)
        {
            buf.Add((byte)((v >> 24) & 0xFF));
            buf.Add((byte)((v >> 16) & 0xFF));
            buf.Add((byte)((v >> 8) & 0xFF));
            buf.Add((byte)(v & 0xFF));
        }
    }
}
