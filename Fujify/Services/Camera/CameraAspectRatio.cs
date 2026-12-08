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

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Pure centre-crop geometry for the camera aspect-ratio setting. The ratio is expressed as
    /// long edge / short edge, so it applies identically to portrait and landscape frames: "16:9"
    /// crops a portrait sensor frame to 9:16 and a landscape frame to 16:9. "4:3" matches the
    /// native still frame, so a 4:3 source returns a full-frame rectangle (today's behaviour).
    /// Geometry only: callers crop pixels before grading; colour math is untouched.
    /// </summary>
    public static class CameraAspectRatio
    {
        public const string Standard43 = "4:3";
        public const string Widescreen169 = "16:9";
        public const string Square11 = "1:1";

        public static readonly IReadOnlyList<string> Choices = new[] { Standard43, Widescreen169, Square11 };

        public static string Normalize(string? value)
        {
            foreach (string choice in Choices)
            {
                if (string.Equals(choice, value?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return choice;
                }
            }
            return Standard43;
        }

        public static bool IsDefault(string? value) => Normalize(value) == Standard43;

        /// <summary>Long-edge / short-edge ratio for the setting; 4:3 when unknown.</summary>
        public static double LongOverShort(string? value) => Normalize(value) switch
        {
            Widescreen169 => 16d / 9d,
            Square11 => 1d,
            _ => 4d / 3d
        };

        /// <summary>Ratio for host preview cropping; 0 means the default full-frame framing.</summary>
        public static double LongOverShortOrZero(string? value) =>
            IsDefault(value) ? 0d : LongOverShort(value);

        /// <summary>Centre crop rectangle for an arbitrary long/short ratio. Never upscales.</summary>
        public static (int X, int Y, int Width, int Height) ComputeCropRect(int width, int height, double longOverShort)
        {
            if (width <= 0 || height <= 0)
            {
                return (0, 0, Math.Max(0, width), Math.Max(0, height));
            }

            if (longOverShort <= 0.0)
            {
                return (0, 0, width, height);
            }

            int cropWidth = width;
            int cropHeight = height;
            if (width >= height)
            {
                double sourceRatio = width / (double)height;
                if (longOverShort < sourceRatio)
                {
                    // The target is squarer than the frame (e.g. 1:1): trim width, keep height.
                    int targetWidth = (int)Math.Round(height * longOverShort);
                    if (targetWidth >= 1 && targetWidth < width)
                    {
                        cropWidth = targetWidth;
                    }
                }
                else
                {
                    // The target is wider than the frame: trim height, keep width.
                    int targetHeight = (int)Math.Round(width / longOverShort);
                    if (targetHeight >= 1 && targetHeight < height)
                    {
                        cropHeight = targetHeight;
                    }
                }
            }
            else
            {
                double sourceRatio = height / (double)width;
                if (longOverShort < sourceRatio)
                {
                    int targetHeight = (int)Math.Round(width * longOverShort);
                    if (targetHeight >= 1 && targetHeight < height)
                    {
                        cropHeight = targetHeight;
                    }
                }
                else
                {
                    int targetWidth = (int)Math.Round(height / longOverShort);
                    if (targetWidth >= 1 && targetWidth < width)
                    {
                        cropWidth = targetWidth;
                    }
                }
            }

            int x = (width - cropWidth) / 2;
            int y = (height - cropHeight) / 2;
            return (x, y, cropWidth, cropHeight);
        }

        public static (int X, int Y, int Width, int Height) ComputeCropRect(int width, int height, string? value) =>
            ComputeCropRect(width, height, LongOverShort(value));

        /// <summary>Output size after the centre crop; equals the source size for a matching ratio.
        /// A null/blank aspect means "no crop" (callers use it for the default 4:3 framing).</summary>
        public static (int Width, int Height) ComputeCropSize(int width, int height, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return (width, height);
            }
            var (_, _, w, h) = ComputeCropRect(width, height, value);
            return (w, h);
        }

        /// <summary>
        /// Copies the centre-cropped region of a packed BGRA buffer. Returns the source buffer
        /// unchanged when the crop is the full frame (null/blank aspect included), so the default
        /// 4:3 path allocates nothing.
        /// </summary>
        public static (byte[] Bytes, int Width, int Height) CropBgra(byte[] src, int width, int height, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || width <= 0 || height <= 0)
            {
                return (src, width, height);
            }

            var (x, y, cropWidth, cropHeight) = ComputeCropRect(width, height, value);
            if (cropWidth == width && cropHeight == height)
            {
                return (src, width, height);
            }

            int srcRowBytes = width * 4;
            if (src.Length < srcRowBytes * height)
            {
                return (src, width, height);
            }

            int dstRowBytes = cropWidth * 4;
            byte[] dst = new byte[dstRowBytes * cropHeight];
            for (int row = 0; row < cropHeight; row++)
            {
                Buffer.BlockCopy(src, (y + row) * srcRowBytes + x * 4, dst, row * dstRowBytes, dstRowBytes);
            }
            return (dst, cropWidth, cropHeight);
        }
    }
}