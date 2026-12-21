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
using Fujify.Services.PhotoEditor;

namespace Fujify.Services
{
    /// <summary>
    /// Neutral 256-bin histogram math over packed BGRA pixels: the single binning
    /// implementation shared by the editor (<see cref="GreyCardRenderEngine"/>) and
    /// the camera preview renderers. Pure and allocation-free - callers own the bins
    /// and may sample every Nth row/column so the cost stays flat as frames grow.
    /// </summary>
    public static class HistogramMath
    {
        /// <summary>Bins per channel (8-bit channels).</summary>
        public const int BinCount = 256;

        /// <summary>
        /// Long edge the camera samples to before binning. The preview is already
        /// small, so this only trims the per-frame binning cost on high-quality
        /// preview streams. With <c>ceil(longest / 384)</c> steps the sampled long
        /// edge stays in (192, 384] px.
        /// </summary>
        public const int DefaultSampledLongEdge = 384;

        /// <summary>
        /// Rec.709 luma with +0.5 rounding, clamped - the exact formula the editor
        /// histogram has always used, now the one implementation for both.
        /// </summary>
        public static int Luma(byte b, byte g, byte r) =>
            Math.Clamp((int)(0.2126 * r + 0.7152 * g + 0.0722 * b + 0.5), 0, BinCount - 1);

        /// <summary>Zeroes the four channel bins.</summary>
        public static void Clear(Span<int> luma, Span<int> r, Span<int> g, Span<int> b)
        {
            luma.Clear();
            r.Clear();
            g.Clear();
            b.Clear();
        }

        /// <summary>
        /// Bins every pixel of a tightly packed BGRA buffer (alpha ignored).
        /// </summary>
        public static void Fill(
            ReadOnlySpan<byte> bgra, Span<int> luma, Span<int> r, Span<int> g, Span<int> b)
        {
            int pixels = bgra.Length / 4;
            Fill(bgra, pixels, 1, pixels * 4, 1, 1, luma, r, g, b);
        }

        /// <summary>
        /// Clears the bins, then samples the BGRA image every
        /// <paramref name="rowStep"/> rows and <paramref name="colStep"/> columns.
        /// <paramref name="stride"/> is the distance between row starts in bytes.
        /// Invalid geometry, a short source or bins shorter than
        /// <see cref="BinCount"/> leave the bins cleared and untouched.
        /// </summary>
        public static void Fill(
            ReadOnlySpan<byte> bgra, int width, int height, int stride,
            int rowStep, int colStep,
            Span<int> luma, Span<int> r, Span<int> g, Span<int> b)
        {
            Clear(luma, r, g, b);
            if (width <= 0 || height <= 0 || stride < width * 4 ||
                luma.Length < BinCount || r.Length < BinCount ||
                g.Length < BinCount || b.Length < BinCount)
            {
                return;
            }

            long lastByte = (long)(height - 1) * stride + width * 4;
            if (bgra.Length < lastByte) return;

            rowStep = Math.Max(1, rowStep);
            colStep = Math.Max(1, colStep);

            for (int y = 0; y < height; y += rowStep)
            {
                int row = y * stride;
                for (int x = 0; x < width; x += colStep)
                {
                    int i = row + x * 4;
                    byte bb = bgra[i];
                    byte gg = bgra[i + 1];
                    byte rr = bgra[i + 2];
                    b[bb]++;
                    g[gg]++;
                    r[rr]++;
                    luma[Luma(bb, gg, rr)]++;
                }
            }
        }

        /// <summary>
        /// Builds the editor histogram record for a tightly packed BGRA buffer.
        /// </summary>
        public static HistogramData Build(ReadOnlySpan<byte> bgra)
        {
            var luma = new int[BinCount];
            var r = new int[BinCount];
            var g = new int[BinCount];
            var b = new int[BinCount];
            Fill(bgra, luma, r, g, b);
            return new HistogramData(luma, r, g, b);
        }

        /// <summary>
        /// Equal row/column strides that bring the sampled long edge near
        /// <paramref name="targetLongEdge"/>: one sample per step keeps the
        /// binning cost independent of the source resolution.
        /// </summary>
        public static (int RowStep, int ColStep) SamplingSteps(
            int width, int height, int targetLongEdge = DefaultSampledLongEdge)
        {
            int longest = Math.Max(width, height);
            if (longest <= 0 || targetLongEdge <= 0) return (1, 1);
            int step = Math.Max(1, (int)Math.Ceiling(longest / (double)targetLongEdge));
            return (step, step);
        }
    }
}
