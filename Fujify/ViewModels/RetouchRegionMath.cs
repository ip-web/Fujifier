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
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Pure geometry and pixel helpers behind the S43 retouch region rail: the
    /// dirty rectangle of a spot edit, the BGRA region composite and the
    /// double-buffer bitmap operations. They read no view-model state, so the
    /// editor can be tested and reasoned about one function at a time.
    /// </summary>
    internal static class RetouchRegionMath
    {
        /// <summary>S43: the pixels the changed spots touch in the full canvas:
        /// the union of the old and new cover discs of every spot that was
        /// added, moved, resized, retuned or removed. A change the rail cannot
        /// bound answers false and the caller renders the whole frame.</summary>
        public static bool TryComputeDirtyRect(
            RawEditParameters before, RawEditParameters after, float aspect,
            int width, int height, out (int X, int Y, int W, int H) rect)
        {
            rect = default;
            if (before.HasGeometryTransform != after.HasGeometryTransform)
            {
                return false;
            }
            int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
            bool any = false;
            var oldById = before.Spots.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var newIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpotAdjustment spot in after.Spots)
            {
                newIds.Add(spot.Id);
                oldById.TryGetValue(spot.Id, out SpotAdjustment? old);
                if (old != null && SpotsEquivalent(old, spot))
                {
                    continue;
                }
                if (old != null && !AddSpotFootprint(before, old, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                if (!AddSpotFootprint(after, spot, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                any = true;
            }
            foreach (SpotAdjustment old in before.Spots)
            {
                if (newIds.Contains(old.Id))
                {
                    continue;
                }
                if (!AddSpotFootprint(before, old, aspect, width, height,
                        ref minX, ref minY, ref maxX, ref maxY))
                {
                    return false;
                }
                any = true;
            }
            if (!any)
            {
                return false;
            }
            int x0 = Math.Clamp(minX, 0, width);
            int y0 = Math.Clamp(minY, 0, height);
            int x1 = Math.Clamp(maxX, 0, width);
            int y1 = Math.Clamp(maxY, 0, height);
            if (x1 <= x0 || y1 <= y0)
            {
                return false;
            }
            long area = (long)(x1 - x0) * (y1 - y0);
            if (area > (long)width * height / 5)
            {
                return false;
            }
            rect = (x0, y0, x1 - x0, y1 - y0);
            return true;
        }

        public static bool SpotsEquivalent(SpotAdjustment a, SpotAdjustment b)
        {
            if (a.Mode != b.Mode || a.Size != b.Size || a.Feather != b.Feather ||
                a.Opacity != b.Opacity ||
                a.SourceOffsetX != b.SourceOffsetX || a.SourceOffsetY != b.SourceOffsetY ||
                a.Points.Count != b.Points.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Points.Count; i++)
            {
                if (a.Points[i].X != b.Points[i].X || a.Points[i].Y != b.Points[i].Y)
                {
                    return false;
                }
            }
            return true;
        }

        public static bool AddSpotFootprint(
            RawEditParameters edit, SpotAdjustment spot, float aspect,
            int width, int height, ref int minX, ref int minY, ref int maxX, ref int maxY)
        {
            if (spot.Points.Count == 0)
            {
                return true;
            }
            double radius = SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, width) + 2.0;
            foreach (MaskStrokePoint point in spot.Points)
            {
                (float nx, float ny) = SpotCoordinateMapper.PlaneToNative(
                    edit, point.X, point.Y, aspect);
                double px = nx * width;
                double py = ny * width;
                minX = Math.Min(minX, (int)Math.Floor(px - radius));
                minY = Math.Min(minY, (int)Math.Floor(py - radius));
                maxX = Math.Max(maxX, (int)Math.Ceiling(px + radius));
                maxY = Math.Max(maxY, (int)Math.Ceiling(py + radius));
            }
            return true;
        }

        /// <summary>S43: the region's BGRA into the source bitmap, and
        /// nothing else in it.</summary>
        public static void CompositeRegion(
            WriteableBitmap bitmap, int x, int y, int w, int h, byte[] bgra)
        {
            using var fb = bitmap.Lock();
            int rowBytes = w * 4;
            for (int row = 0; row < h; row++)
            {
                Marshal.Copy(
                    bgra, row * rowBytes,
                    fb.Address + (y + row) * fb.RowBytes + x * 4,
                    rowBytes);
            }
        }

        /// <summary>A2-002: seeds a back buffer with the shown pixels so the
        /// worker can composite one region without writing the visible bitmap.</summary>
        public static void CopyBitmap(WriteableBitmap from, WriteableBitmap to)
        {
            using var src = from.Lock();
            using var dst = to.Lock();
            int rowBytes = Math.Min(src.RowBytes, dst.RowBytes);
            int rows = Math.Min(src.Size.Height, dst.Size.Height);
            byte[] row = ArrayPool<byte>.Shared.Rent(rowBytes);
            try
            {
                for (int y = 0; y < rows; y++)
                {
                    Marshal.Copy(src.Address + y * src.RowBytes, row, 0, rowBytes);
                    Marshal.Copy(row, 0, dst.Address + y * dst.RowBytes, rowBytes);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(row);
            }
        }

        /// <summary>S43: whether two bitmaps hold the same bytes, for a
        /// settle that changed nothing.</summary>
        public static bool BitmapsEqual(WriteableBitmap a, WriteableBitmap b)
        {
            if (a.PixelSize != b.PixelSize)
            {
                return false;
            }
            using var fa = a.Lock();
            using var fb = b.Lock();
            if (fa.RowBytes != fb.RowBytes)
            {
                return false;
            }
            int bytes = fa.RowBytes * fa.Size.Height;
            const int chunk = 256 * 1024;
            byte[] bufA = ArrayPool<byte>.Shared.Rent(chunk);
            byte[] bufB = ArrayPool<byte>.Shared.Rent(chunk);
            try
            {
                for (int offset = 0; offset < bytes; offset += chunk)
                {
                    int n = Math.Min(chunk, bytes - offset);
                    Marshal.Copy(fa.Address + offset, bufA, 0, n);
                    Marshal.Copy(fb.Address + offset, bufB, 0, n);
                    if (!bufA.AsSpan(0, n).SequenceEqual(bufB.AsSpan(0, n)))
                    {
                        return false;
                    }
                }
                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bufA);
                ArrayPool<byte>.Shared.Return(bufB);
            }
        }

        public static RenderedPhotoResult CropSource(
            WriteableBitmap source, int x0, int y0, int w, int h)
        {
            var bgra = new byte[w * h * 4];
            using (var fb = source.Lock())
            {
                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    IntPtr src = fb.Address + (y0 + y) * fb.RowBytes + x0 * 4;
                    Marshal.Copy(src, bgra, y * rowBytes, rowBytes);
                }
            }
            HistogramData histogram = GreyCardRenderEngine.BuildHistogram(bgra);
            return new RenderedPhotoResult(
                w, h, bgra,
                histogram.R, histogram.G, histogram.B, histogram.Luma);
        }
    }
}
