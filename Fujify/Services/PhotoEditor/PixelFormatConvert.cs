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
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>Pixel layout conversions on the frame path. The native
    /// viewport hands back RGBA8 and Avalonia's writeable bitmap wants
    /// BGRA8 with an opaque alpha; the swap is a pure byte permutation, so
    /// it runs vectorized where the CPU supports it.</summary>
    internal static class PixelFormatConvert
    {
        /// <summary>RGBA8 to BGRA8 with alpha set to 255. The spans must have
        /// the same length and hold whole pixels.</summary>
        internal static void RgbaToBgra(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            if (destination.Length < source.Length)
            {
                throw new ArgumentException(
                    "The destination is smaller than the source.", nameof(destination));
            }
            if (source.Length < 4)
            {
                return;
            }
            if (Avx2.IsSupported)
            {
                RgbaToBgraAvx2(source, destination);
                return;
            }
            RgbaToBgraScalar(source, destination);
        }

        private static void RgbaToBgraAvx2(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            // Per 128-bit lane: R G B A -> B G R A for four pixels. Shuffle
            // works inside each lane, so the same mask serves both halves.
            Vector256<byte> shuffle = Vector256.Create(
                (byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15,
                (byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            Vector256<byte> opaqueAlpha = Vector256.Create(0xFF000000u).AsByte();
            ref byte src = ref MemoryMarshal.GetReference(source);
            ref byte dst = ref MemoryMarshal.GetReference(destination);
            int i = 0;
            for (; i + 32 <= source.Length; i += 32)
            {
                Vector256<byte> pixels = Vector256.LoadUnsafe(ref src, (nuint)i);
                pixels = Avx2.Shuffle(pixels, shuffle);
                pixels = Avx2.Or(pixels, opaqueAlpha);
                pixels.StoreUnsafe(ref dst, (nuint)i);
            }
            RgbaToBgraTail(source, destination, i);
        }

        private static void RgbaToBgraScalar(ReadOnlySpan<byte> source, Span<byte> destination)
        {
            if (BitConverter.IsLittleEndian)
            {
                ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(source);
                Span<uint> target = MemoryMarshal.Cast<byte, uint>(destination);
                for (int i = 0; i < pixels.Length; i++)
                {
                    uint pixel = pixels[i];
                    target[i] = (pixel & 0xFF00FF00u)
                        | ((pixel & 0x000000FFu) << 16)
                        | ((pixel >> 16) & 0x000000FFu)
                        | 0xFF000000u;
                }
                return;
            }
            RgbaToBgraTail(source, destination, 0);
        }

        private static void RgbaToBgraTail(
            ReadOnlySpan<byte> source, Span<byte> destination, int start)
        {
            for (int i = start; i + 3 < source.Length; i += 4)
            {
                destination[i] = source[i + 2];
                destination[i + 1] = source[i + 1];
                destination[i + 2] = source[i];
                destination[i + 3] = 255;
            }
        }
    }
}
