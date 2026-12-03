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
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using SkiaSharp;

namespace Fujify.Tests
{
    /// <summary>
    /// S17-only diagnostics: embedded-preview decode, Fujifilm FilmMode
    /// reading, fixed central masks, and the four images one comparison
    /// needs. No rendering path is touched.
    /// </summary>
    internal static class GreyCardGroundTruthSupport
    {
        /// <summary>Embedded JPEG centre of each ColorChecker Classic patch.
        /// The X-T4 frame is 4416x2944; the card is upright, four columns by
        /// six rows, and the right column is the neutral ramp.</summary>
        internal static readonly int[] PatchX = { 2250, 2443, 2636, 2829 };
        internal static readonly int[] PatchY = { 990, 1203, 1416, 1629, 1842, 2055 };

        internal sealed record Rendered(PreviewFrame Frame, float BaseLift, double Milliseconds);

        internal sealed record MaskedMetrics(
            double DeltaEMean, double DeltaEP95, double DeltaEP99,
            double Ssim, double HueMean, double HueOver15,
            double CrushedA, double ClippedA, double CrushedB, double ClippedB);

        internal sealed record PatchSample(
            double R, double G, double B, double L, double A, double BStar)
        {
            public double Chroma => Math.Sqrt(A * A + BStar * BStar);
        }

        internal static async Task<Rendered> RenderFujifyAsync(
            string rawPath, RawEditParameters edit, int targetWidth, int targetHeight)
        {
            await using var engine = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var image = await engine.OpenAsync(
                rawPath, new RenderOpenOptions(DecodeFullResolution: true));
            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            var watch = Stopwatch.StartNew();
            float lift = await engine.ComputeBaseLiftAsync(rawPath, image, dr);
            var request = new RenderPreviewRequest(
                RoiX: 0, RoiY: 0,
                RoiW: image.Metadata.Width, RoiH: image.Metadata.Height,
                TargetWidth: targetWidth, TargetHeight: targetHeight,
                ApplyLensCorrection: false, ApplyStraighten: false);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            watch.Stop();
            return new Rendered(frame, lift, watch.Elapsed.TotalMilliseconds);
        }

        internal static async Task<Rendered> RenderFujifyReducedAsync(
            string rawPath, RawEditParameters edit, int maxEdge, int targetWidth, int targetHeight)
        {
            await using var engine = new FujifyRenderEngineAdapter(new RawPhotoRenderEngine());
            using var image = await engine.OpenAsync(rawPath, new RenderOpenOptions(MaxEdge: maxEdge));
            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            var watch = Stopwatch.StartNew();
            float lift = await engine.ComputeBaseLiftAsync(rawPath, image, dr);
            var request = new RenderPreviewRequest(
                RoiX: 0, RoiY: 0,
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: targetWidth, TargetHeight: targetHeight,
                ApplyLensCorrection: false, ApplyStraighten: false);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            watch.Stop();
            return new Rendered(frame, lift, watch.Elapsed.TotalMilliseconds);
        }

        internal static async Task<Rendered> RenderGreyCardAsync(
            string rawPath, RawEditParameters edit, int targetWidth, int targetHeight,
            bool fullResolution)
        {
            await using var engine = new GreyCardRenderEngine();
            if (!engine.Capabilities.IsAvailable)
            {
                throw new RenderEngineUnavailableException("GreyCard native library is not available.");
            }
            using var image = await engine.OpenAsync(
                rawPath, new RenderOpenOptions(DecodeFullResolution: fullResolution));
            int dr = RawMetadataReader.TryGetFujiDevelopmentDynamicRange(rawPath);
            var watch = Stopwatch.StartNew();
            float lift = await engine.ComputeBaseLiftAsync(rawPath, image, dr);
            var request = new RenderPreviewRequest(
                RoiX: 0, RoiY: 0,
                RoiW: image.Width, RoiH: image.Height,
                TargetWidth: targetWidth, TargetHeight: targetHeight,
                ApplyLensCorrection: false, ApplyStraighten: false);
            var frame = await engine.RenderPreviewAsync(
                image, edit, lift, image.Metadata.AsShotKelvin, image.Metadata.AsShotTint, request);
            watch.Stop();
            return new Rendered(frame, lift, watch.Elapsed.TotalMilliseconds);
        }

        internal static MaskedMetrics Compare(PreviewFrame a, PreviewFrame b, int marginPercent = 10)
        {
            if (a.Width != b.Width || a.Height != b.Height)
            {
                throw new ArgumentException(
                    $"Frames differ in size: {a.Width}x{a.Height} vs {b.Width}x{b.Height}.");
            }
            var (ca, width, height) = Crop(a, marginPercent);
            var (cb, _, _) = Crop(b, marginPercent);
            return Metrics(ca, cb, width, height);
        }

        internal static (byte[] Bgra, int Width, int Height) Crop(
            PreviewFrame frame, int marginPercent)
        {
            int x0 = frame.Width * marginPercent / 100;
            int y0 = frame.Height * marginPercent / 100;
            int w = Math.Max(1, frame.Width - 2 * x0);
            int h = Math.Max(1, frame.Height - 2 * y0);
            return CropRegion(frame, x0, y0, w, h);
        }

        internal static MaskedMetrics CompareRegion(
            PreviewFrame a, PreviewFrame b,
            double left, double top, double right, double bottom)
        {
            if (a.Width != b.Width || a.Height != b.Height)
            {
                throw new ArgumentException(
                    $"Frames differ in size: {a.Width}x{a.Height} vs {b.Width}x{b.Height}.");
            }
            int x0 = (int)Math.Round(a.Width * left);
            int y0 = (int)Math.Round(a.Height * top);
            int w = Math.Max(1, (int)Math.Round(a.Width * (right - left)));
            int h = Math.Max(1, (int)Math.Round(a.Height * (bottom - top)));
            var (ca, width, height) = CropRegion(a, x0, y0, w, h);
            var (cb, _, _) = CropRegion(b, x0, y0, w, h);
            return Metrics(ca, cb, width, height);
        }

        private static MaskedMetrics Metrics(byte[] a, byte[] b, int width, int height)
        {
            var de = ImageMetrics.DeltaE2000(a, b, width, height);
            double ssim = ImageMetrics.Ssim(a, b, width, height);
            var hue = ImageMetrics.HueRotation(a, b, width, height);
            var ta = ImageMetrics.Tails(a, width, height);
            var tb = ImageMetrics.Tails(b, width, height);
            return new MaskedMetrics(
                de.Mean, de.P95, de.P99, ssim, hue.MeanDegrees, hue.ShareOver15,
                ta.CrushedBlacks, ta.ClippedHighlights, tb.CrushedBlacks, tb.ClippedHighlights);
        }

        private static (byte[] Bgra, int Width, int Height) CropRegion(
            PreviewFrame frame, int x0, int y0, int w, int h)
        {
            var dst = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                int src = ((y + y0) * frame.Width + x0) * 4;
                Buffer.BlockCopy(frame.BgraBytes, src, dst, y * w * 4, w * 4);
            }
            return (dst, w, h);
        }

        internal static PatchSample SamplePatch(
            byte[] bgra, int width, int height, int cx, int cy, int half = 22)
        {
            double sr = 0, sg = 0, sb = 0;
            int n = 0;
            for (int y = Math.Max(0, cy - half); y <= Math.Min(height - 1, cy + half); y++)
            {
                for (int x = Math.Max(0, cx - half); x <= Math.Min(width - 1, cx + half); x++)
                {
                    int i = (y * width + x) * 4;
                    sb += bgra[i];
                    sg += bgra[i + 1];
                    sr += bgra[i + 2];
                    n++;
                }
            }
            sr /= n;
            sg /= n;
            sb /= n;
            var lab = ImageMetrics.ToLab(
                (int)Math.Round(sr), (int)Math.Round(sg), (int)Math.Round(sb));
            return new PatchSample(sr, sg, sb, lab.L, lab.A, lab.B);
        }

        internal static double PatchDeltaE(PatchSample a, PatchSample b) =>
            ImageMetrics.DeltaE(
                new ImageMetrics.Lab(a.L, a.A, a.BStar),
                new ImageMetrics.Lab(b.L, b.A, b.BStar));

        internal static byte[] DecodeEmbeddedJpeg(
            byte[] jpeg, out int width, out int height, out string orientation)
        {
            using var stream = new MemoryStream(jpeg, writable: false);
            using var codec = SKCodec.Create(stream)
                ?? throw new InvalidDataException("The embedded preview is not a decodable image.");
            var info = new SKImageInfo(
                codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var decoded = SKBitmap.Decode(codec, info)
                ?? throw new InvalidDataException("The embedded preview could not be decoded.");
            using var oriented = ApplyEncodedOrigin(decoded, codec.EncodedOrigin);
            orientation = codec.EncodedOrigin.ToString();
            width = oriented.Width;
            height = oriented.Height;
            var bytes = oriented.Bytes;
            return bytes ?? throw new InvalidDataException("The embedded preview has no pixels.");
        }

        internal static (int Width, int Height) ScaleTo(int width, int height, int longEdge)
        {
            double scale = longEdge / (double)Math.Max(width, height);
            return (Math.Max(1, (int)Math.Round(width * scale)),
                    Math.Max(1, (int)Math.Round(height * scale)));
        }

        internal static byte[] BoxResizeTo(
            byte[] bgra, int width, int height, int targetWidth, int targetHeight)
        {
            if (width == targetWidth && height == targetHeight)
            {
                return (byte[])bgra.Clone();
            }
            var dst = new byte[targetWidth * targetHeight * 4];
            for (int y = 0; y < targetHeight; y++)
            {
                int y0 = y * height / targetHeight;
                int y1 = Math.Max(y0 + 1, (y + 1) * height / targetHeight);
                for (int x = 0; x < targetWidth; x++)
                {
                    int x0 = x * width / targetWidth;
                    int x1 = Math.Max(x0 + 1, (x + 1) * width / targetWidth);
                    int sr = 0, sg = 0, sb = 0, n = 0;
                    for (int yy = y0; yy < y1; yy++)
                    {
                        for (int xx = x0; xx < x1; xx++)
                        {
                            int i = (yy * width + xx) * 4;
                            sb += bgra[i];
                            sg += bgra[i + 1];
                            sr += bgra[i + 2];
                            n++;
                        }
                    }
                    int o = (y * targetWidth + x) * 4;
                    dst[o] = (byte)(sb / n);
                    dst[o + 1] = (byte)(sg / n);
                    dst[o + 2] = (byte)(sr / n);
                    dst[o + 3] = 255;
                }
            }
            return dst;
        }

        internal static PreviewFrame ToFrame(byte[] bgra, int width, int height) =>
            new(bgra, width, height, width * 4, 0, 0, width, height, 1.0,
                new HistogramData(new int[256], new int[256], new int[256], new int[256]));

        internal static ushort? TryReadFujiFilmMode(string rawPath)
        {
            byte[]? jpeg = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
            if (jpeg == null) return null;
            return TryReadMakerNoteTag(jpeg, 0x1401);
        }

        internal static ushort? TryReadMakerNoteTag(byte[] jpeg, ushort wanted)
        {
            int exif = IndexOf(jpeg, "Exif\0\0"u8.ToArray(), 0);
            int tiffBase = -1;
            if (exif >= 0)
            {
                int candidate = exif + 6;
                if (candidate + 8 <= jpeg.Length &&
                    ((jpeg[candidate] == (byte)'I' && jpeg[candidate + 1] == (byte)'I') ||
                     (jpeg[candidate] == (byte)'M' && jpeg[candidate + 1] == (byte)'M')))
                {
                    tiffBase = candidate;
                }
            }
            if (tiffBase < 0)
            {
                int ii = IndexOf(jpeg, "II*\0"u8.ToArray(), 0);
                int mm = IndexOf(jpeg, "MM\0*"u8.ToArray(), 0);
                tiffBase = ii >= 0 ? ii : mm;
            }
            if (tiffBase < 0) return null;

            bool little = jpeg[tiffBase] == (byte)'I';
            uint ifd0 = ReadU32(jpeg, tiffBase + 4, little);
            if (!TryFindIfdEntry(jpeg, tiffBase, ifd0, little, 0x8769, out _, out _, out uint exifIfd))
            {
                return null;
            }
            if (!TryFindIfdEntry(jpeg, tiffBase, exifIfd, little, 0x927C, out _, out _, out uint makerOffset))
            {
                return null;
            }
            int maker = checked(tiffBase + (int)makerOffset);
            if (maker + 12 > jpeg.Length ||
                jpeg[maker] != (byte)'F' || jpeg[maker + 1] != (byte)'U' ||
                jpeg[maker + 2] != (byte)'J' || jpeg[maker + 3] != (byte)'I')
            {
                return null;
            }
            uint makerIfd = BinaryPrimitives.ReadUInt32LittleEndian(
                jpeg.AsSpan(maker + 8, 4));
            if (!TryFindIfdEntry(
                    jpeg, maker, makerIfd, littleEndian: true, wanted,
                    out ushort type, out uint count, out uint value))
            {
                return null;
            }
            return (type, count) switch
            {
                (3, 1) => (ushort)(value & 0xFFFF),
                (4, 1) => (ushort)(value & 0xFFFF),
                _ => null
            };
        }

        private static bool TryFindIfdEntry(
            byte[] data, int baseOffset, uint ifdOffset, bool littleEndian, ushort wanted,
            out ushort type, out uint count, out uint value)
        {
            type = 0;
            count = 0;
            value = 0;
            long entry = baseOffset + (long)ifdOffset;
            if (entry < 0 || entry + 2 > data.Length) return false;
            ushort entries = ReadU16(data, (int)entry, littleEndian);
            if (entries == 0 || entries > 2000) return false;
            long first = entry + 2;
            if (first + entries * 12L > data.Length) return false;
            for (int i = 0; i < entries; i++)
            {
                int o = (int)first + i * 12;
                if (ReadU16(data, o, littleEndian) != wanted) continue;
                type = ReadU16(data, o + 2, littleEndian);
                count = ReadU32(data, o + 4, littleEndian);
                value = type == 3 && count == 1
                    ? ReadU16(data, o + 8, littleEndian)
                    : ReadU32(data, o + 8, littleEndian);
                return true;
            }
            return false;
        }

        private static ushort ReadU16(byte[] data, int offset, bool littleEndian) =>
            littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2))
                : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset, 2));

        private static uint ReadU32(byte[] data, int offset, bool littleEndian) =>
            littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4))
                : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));

        private static int IndexOf(byte[] haystack, byte[] needle, int start)
        {
            for (int i = Math.Max(0, start); i <= haystack.Length - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }

        private static SKBitmap ApplyEncodedOrigin(SKBitmap bitmap, SKEncodedOrigin origin)
        {
            if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            {
                return bitmap.Copy();
            }

            bool swaps = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int outW = swaps ? bitmap.Height : bitmap.Width;
            int outH = swaps ? bitmap.Width : bitmap.Height;
            var oriented = new SKBitmap(outW, outH, bitmap.ColorType, bitmap.AlphaType);
            using var canvas = new SKCanvas(oriented);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1f, 1f);
                    canvas.Translate(-bitmap.Width, 0f);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180f, outW * 0.5f, outH * 0.5f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1f, -1f);
                    canvas.Translate(0f, -bitmap.Height);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.RotateDegrees(90f);
                    canvas.Scale(1f, -1f);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(outW, 0f);
                    canvas.RotateDegrees(90f);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Scale(1f, -1f);
                    canvas.Translate(0f, -outH);
                    canvas.Translate(outW, 0f);
                    canvas.RotateDegrees(90f);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0f, outH);
                    canvas.RotateDegrees(270f);
                    break;
            }
            canvas.DrawBitmap(bitmap, 0f, 0f);
            return oriented;
        }

        internal static void SavePng(
            string path, byte[] bgra, int width, int height)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var bitmap = new SKBitmap(info);
            Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            data.SaveTo(stream);
        }

        internal static string? FindRepoRoot()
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