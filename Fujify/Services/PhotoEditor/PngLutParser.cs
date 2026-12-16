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
using System.Globalization;
using System.IO;
using System.Text;
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Reads PNG-encoded 3D LUTs into <see cref="LutCube3D"/> and serializes
    /// them in the .cube text form the existing custom-LUT flow stores.
    /// Supports the HALD CLUT layout (level^3 square image) and the unwrapped
    /// cube layout (width = size^2, height = size) at 8-bit precision. The
    /// lattice math is an independent C# implementation of Photon Camera's
    /// Apache-2.0 LutConverter.kt (convertPngToplut / isHald /
    /// determineHaldLevel / determineUnwrappedCubeRoot), pinned at
    /// v1.29.2.3 / 666fb29 per docs/camera-photon/PORT_PLAN.md; no upstream
    /// source is copied.
    /// </summary>
    internal static class PngLutParser
    {
        internal const int MaxSupportedGridSize = 100;

        private static readonly byte[] PngSignature =
            { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        internal static bool LooksLikePng(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= PngSignature.Length &&
            bytes.Slice(0, PngSignature.Length).SequenceEqual(PngSignature);

        internal static LutCube3D ParsePngLut(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0)
            {
                throw new InvalidDataException("PNG LUT data is empty.");
            }
            if (!LooksLikePng(pngBytes))
            {
                throw new InvalidDataException("PNG LUT file is not a valid PNG image.");
            }

            using var stream = new MemoryStream(pngBytes, writable: false);
            using var codec = SKCodec.Create(stream)
                ?? throw new InvalidDataException("PNG LUT image could not be decoded.");
            int width = codec.Info.Width;
            int height = codec.Info.Height;

            bool isHald = TryGetHaldLevel(width, height, out int haldLevel);
            int root = 0;
            bool isUnwrapped = !isHald && TryGetUnwrappedCubeRoot(width, height, out root);
            if (!isHald && !isUnwrapped)
            {
                throw new InvalidDataException(
                    $"PNG LUT image size {width}x{height} does not match a HALD CLUT or an unwrapped cube layout.");
            }

            int gridSize = isHald ? haldLevel * haldLevel : root;
            if (gridSize < 2 || gridSize > MaxSupportedGridSize)
            {
                throw new InvalidDataException(
                    $"PNG LUT maps to a {gridSize}^3 grid, which is unsupported " +
                    $"(supported grids: 2..{MaxSupportedGridSize}).");
            }

            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var bitmap = SKBitmap.Decode(codec, info)
                ?? throw new InvalidDataException("PNG LUT image could not be decoded.");
            SKColor[] pixels = bitmap.Pixels;
            if (pixels.Length < width * height)
            {
                throw new InvalidDataException("PNG LUT image pixels could not be read.");
            }

            var values = new float[gridSize * gridSize * gridSize * 3];
            int index = 0;
            for (int b = 0; b < gridSize; b++)
            {
                for (int g = 0; g < gridSize; g++)
                {
                    for (int r = 0; r < gridSize; r++)
                    {
                        int x;
                        int y;
                        if (isHald)
                        {
                            int squareX = b % haldLevel;
                            int squareY = b / haldLevel;
                            x = squareX * gridSize + r;
                            y = squareY * gridSize + g;
                        }
                        else
                        {
                            x = b * gridSize + r;
                            y = g;
                        }

                        SKColor pixel = pixels[y * width + x];
                        values[index++] = pixel.Red / 255f;
                        values[index++] = pixel.Green / 255f;
                        values[index++] = pixel.Blue / 255f;
                    }
                }
            }

            return new LutCube3D(gridSize, values);
        }

        internal const int MaxSerializedCubeBytes = 64 * 1024 * 1024;

        internal static byte[] SerializeCube(LutCube3D cube)
        {
            int n = cube.Size;
            if (n < 2 || n > 512)
            {
                throw new InvalidDataException($"Cannot serialize a {n}^3 LUT: grid size is out of range.");
            }

            long sampleCount = (long)n * n * n;
            // Format() emits at most "0.######" (8 chars) per channel plus two spaces and a
            // newline. Reject the output on this upper bound before allocating a huge builder.
            long worstCaseCharacters = sampleCount * 10 * 3 + 32;
            if (worstCaseCharacters > MaxSerializedCubeBytes)
            {
                throw new InvalidDataException(
                    $"Cannot serialize a {n}^3 LUT: its .cube output would exceed the " +
                    $"{MaxSerializedCubeBytes / (1024 * 1024)} MB safety limit.");
            }

            var sb = new StringBuilder((int)Math.Max(64, worstCaseCharacters));
            sb.Append("LUT_3D_SIZE ").Append(n).Append('\n');
            for (int b = 0; b < n; b++)
            {
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int i = ((b * n + g) * n + r) * 3;
                        sb.Append(Format(cube.Data[i])).Append(' ')
                            .Append(Format(cube.Data[i + 1])).Append(' ')
                            .Append(Format(cube.Data[i + 2])).Append('\n');
                    }
                }
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static string Format(float value) =>
            value.ToString("0.######", CultureInfo.InvariantCulture);

        private static bool TryGetHaldLevel(int width, int height, out int level)
        {
            level = 0;
            if (width != height || width < 1) return false;
            int rounded = (int)Math.Round(Math.Cbrt(width));
            while (rounded > 1 && (long)rounded * rounded * rounded > width) rounded--;
            while ((long)(rounded + 1) * (rounded + 1) * (rounded + 1) <= width) rounded++;
            if (rounded < 1 || (long)rounded * rounded * rounded != width) return false;
            level = rounded;
            return true;
        }

        private static bool TryGetUnwrappedCubeRoot(int width, int height, out int root)
        {
            root = 0;
            if (height < 1 || width <= height) return false;
            if ((long)height * height != width) return false;
            root = height;
            return true;
        }
    }
}
