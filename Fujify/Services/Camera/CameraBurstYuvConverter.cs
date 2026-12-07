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
using System.Threading.Tasks;

namespace Fujify.Services.Camera
{
    public enum CameraBurstColorMatrix
    {
        Bt601,
        Bt709,
        Bt2020
    }

    public enum CameraBurstColorRange
    {
        Full,
        Limited
    }

    /// <summary>
    /// YCbCr matrix and range used to interpret a burst frame. C6.1's
    /// <see cref="CameraBurstFrame"/> does not carry a colour-space signal, so each
    /// source format has a documented default below; callers that learn the real
    /// space later can pass an explicit value.
    /// </summary>
    public readonly record struct CameraBurstColorSpace(
        CameraBurstColorMatrix Matrix,
        CameraBurstColorRange Range)
    {
        /// <summary>Android Camera2 YUV_420_888 legacy default.</summary>
        public static readonly CameraBurstColorSpace DefaultYuv420888 =
            new(CameraBurstColorMatrix.Bt601, CameraBurstColorRange.Full);

        /// <summary>
        /// Android Camera2 P010 default: BT.2020 non-constant-luminance, limited
        /// range. No HLG flag exists in the C6.1 frame contract; a signalled HLG
        /// transfer step would have to be added here before treating it as HDR.
        /// </summary>
        public static readonly CameraBurstColorSpace DefaultP010 =
            new(CameraBurstColorMatrix.Bt2020, CameraBurstColorRange.Limited);

        public static CameraBurstColorSpace DefaultFor(CameraBurstSourceFormat format) =>
            format == CameraBurstSourceFormat.P010 ? DefaultP010 : DefaultYuv420888;
    }

    /// <summary>
    /// Converts one burst frame's managed planes to opaque BGRA bytes for the
    /// still-capture grading path.
    ///
    /// - <see cref="CameraBurstSourceFormat.Bgra8888"/> frames are already
    ///   display-referred BGRA: the single packed plane (delivered in
    ///   <see cref="CameraBurstFrame.Y"/>) is copied as-is, alpha is forced to
    ///   255, and <c>colorSpace</c> is ignored. No YUV math runs.
    ///
    /// Matrices (documented, not guessed):
    /// - YUV_420_888 defaults to BT.601 full range (Kr=0.299, Kb=0.114).
    /// - P010 defaults to BT.2020 NCL limited range (Kr=0.2627, Kb=0.0593).
    /// - YUV_420_888 samples use Y=0..255, C=16..240 for limited or 0..255 for
    ///   full. P010 stores 10-bit samples left-aligned in little-endian 16-bit
    ///   words (bits 15..6); the reduction shifts by 6, expands the 10-bit
    ///   limited ranges Y=64..940 and C=512+-448 to 0..1, applies the matrix in
    ///   float and rounds once to 8-bit BGRA. A plain >>2 was rejected because
    ///   it would leave limited-range levels washed out.
    ///
    /// Chroma is sampled nearest at each 2x2 block using each plane's own row
    /// and pixel stride; this supports both planar and semi-planar buffers.
    /// Expected accuracy on the synthetic black/white/primary vectors is
    /// +-2 LSB (rounding plus 4:2:0 chroma siting), +-1 LSB for neutral ramps.
    /// </summary>
    public static class CameraBurstYuvConverter
    {
        public static byte[] ConvertToBgra(CameraBurstFrame frame, CameraBurstColorSpace? colorSpace = null)
        {
            var destination = new byte[frame.Width * frame.Height * 4];
            ConvertToBgra(frame, destination, colorSpace);
            return destination;
        }

        public static void ConvertToBgra(
            CameraBurstFrame frame,
            byte[] destination,
            CameraBurstColorSpace? colorSpace = null)
        {
            ArgumentNullException.ThrowIfNull(frame);
            ArgumentNullException.ThrowIfNull(destination);
            if (frame.Width <= 0 || frame.Height <= 0)
            {
                throw new ArgumentException("Burst frame dimensions must be positive.", nameof(frame));
            }
            if (destination.Length < frame.Width * frame.Height * 4)
            {
                throw new ArgumentException("Destination is smaller than width * height * 4.", nameof(destination));
            }

            if (frame.SourceFormat == CameraBurstSourceFormat.Bgra8888)
            {
                CopyBgraPassthrough(frame, destination);
                return;
            }

            ValidatePlanes(frame);

            var space = colorSpace ?? CameraBurstColorSpace.DefaultFor(frame.SourceFormat);
            bool isP010 = frame.SourceFormat == CameraBurstSourceFormat.P010;
            GetMatrix(space.Matrix, out float kr, out float kb);
            float kg = 1f - kr - kb;
            float rCr = 2f * (1f - kr);
            float bCb = 2f * (1f - kb);
            float gCb = 2f * kb * (1f - kb) / kg;
            float gCr = 2f * kr * (1f - kr) / kg;

            int width = frame.Width;
            int height = frame.Height;

            // Full-range 8-bit YCbCr normalizes Y and C by 255. Limited-range
            // 8-bit uses Y=16..235 / C=16..240; 10-bit P010 uses Y=64..940 /
            // C=64..960. Chroma is centred at 128 (8-bit) or 512 (10-bit).
            float yOffset = isP010
                ? (space.Range == CameraBurstColorRange.Full ? 0f : 64f)
                : (space.Range == CameraBurstColorRange.Full ? 0f : 16f);
            float yScaleInv = isP010
                ? 1f / (space.Range == CameraBurstColorRange.Full ? 1023f : 876f)
                : 1f / (space.Range == CameraBurstColorRange.Full ? 255f : 219f);
            float chromaMid = isP010 ? 512f : 128f;
            float chromaScaleInv = isP010
                ? 1f / (space.Range == CameraBurstColorRange.Full ? 1023f : 448f)
                : 1f / (space.Range == CameraBurstColorRange.Full ? 255f : 224f);

            Parallel.For(0, height, y =>
            {
                int yRow = y * frame.Y.RowStride;
                int uRow = (y >> 1) * frame.U.RowStride;
                int vRow = (y >> 1) * frame.V.RowStride;
                int dstRow = y * width * 4;

                for (int x = 0; x < width; x++)
                {
                    int ySample = ReadSample(frame.Y.Data, yRow + x * frame.Y.PixelStride, isP010);
                    int uSample = ReadSample(frame.U.Data, uRow + (x >> 1) * frame.U.PixelStride, isP010);
                    int vSample = ReadSample(frame.V.Data, vRow + (x >> 1) * frame.V.PixelStride, isP010);
                    if (isP010)
                    {
                        ySample >>= 6;
                        uSample >>= 6;
                        vSample >>= 6;
                    }

                    float luma = (ySample - yOffset) * yScaleInv;
                    float cb = (uSample - chromaMid) * chromaScaleInv;
                    float cr = (vSample - chromaMid) * chromaScaleInv;

                    float r = luma + rCr * cr;
                    float g = luma - gCb * cb - gCr * cr;
                    float b = luma + bCb * cb;

                    int o = dstRow + x * 4;
                    destination[o] = ToByte(b);
                    destination[o + 1] = ToByte(g);
                    destination[o + 2] = ToByte(r);
                    destination[o + 3] = 255;
                }
            });
        }

        /// <summary>
        /// Copies a <see cref="CameraBurstSourceFormat.Bgra8888"/> frame's packed,
        /// already display-referred plane into opaque BGRA. The source lives in
        /// <see cref="CameraBurstFrame.Y"/> with pixel stride 4; the row stride may
        /// be wider than <c>Width * 4</c>. Source alpha is dropped (destination
        /// alpha is always 255).
        /// </summary>
        public static void CopyBgraPassthrough(CameraBurstFrame frame, byte[] destination)
        {
            ArgumentNullException.ThrowIfNull(frame);
            ArgumentNullException.ThrowIfNull(destination);
            if (frame.Width <= 0 || frame.Height <= 0)
            {
                throw new ArgumentException("Burst frame dimensions must be positive.", nameof(frame));
            }
            if (destination.Length < frame.Width * frame.Height * 4)
            {
                throw new ArgumentException("Destination is smaller than width * height * 4.", nameof(destination));
            }

            var plane = frame.Y;
            if (plane.Data.Length == 0 || plane.RowStride <= 0 || plane.PixelStride != 4)
            {
                throw new ArgumentException("Burst BGRA plane requires packed data (pixel stride 4) in the Y plane.");
            }

            long required = (long)(frame.Height - 1) * plane.RowStride + (long)frame.Width * 4;
            if (plane.Data.LongLength < required)
            {
                throw new ArgumentException(
                    $"Burst BGRA plane is {plane.Data.LongLength} bytes but its strides require {required}.");
            }

            int width = frame.Width;
            Parallel.For(0, frame.Height, y =>
            {
                int srcRow = y * plane.RowStride;
                int dstRow = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int src = srcRow + x * 4;
                    int dst = dstRow + x * 4;
                    destination[dst] = plane.Data[src];
                    destination[dst + 1] = plane.Data[src + 1];
                    destination[dst + 2] = plane.Data[src + 2];
                    destination[dst + 3] = 255;
                }
            });
        }

        private static int ReadSample(byte[] data, int index, bool wide)
        {
            // P010 words are 16-bit; YUV_420_888 pixel stride 1 or 2 reads the
            // byte at the plane-relative sample position.
            return wide ? data[index] | (data[index + 1] << 8) : data[index];
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f), 0, 255);

        private static void GetMatrix(CameraBurstColorMatrix matrix, out float kr, out float kb)
        {
            switch (matrix)
            {
                case CameraBurstColorMatrix.Bt709:
                    kr = 0.2126f;
                    kb = 0.0722f;
                    break;
                case CameraBurstColorMatrix.Bt2020:
                    kr = 0.2627f;
                    kb = 0.0593f;
                    break;
                default:
                    kr = 0.299f;
                    kb = 0.114f;
                    break;
            }
        }

        private static void ValidatePlanes(CameraBurstFrame frame)
        {
            bool wide = frame.SourceFormat == CameraBurstSourceFormat.P010;
            int sampleBytes = wide ? 2 : 1;
            int chromaWidth = (frame.Width + 1) / 2;
            int chromaHeight = (frame.Height + 1) / 2;
            EnsurePlane(frame.Y, frame.Width, frame.Height, sampleBytes, "Y");
            EnsurePlane(frame.U, chromaWidth, chromaHeight, sampleBytes, "U");
            EnsurePlane(frame.V, chromaWidth, chromaHeight, sampleBytes, "V");
        }

        private static void EnsurePlane(CameraBurstPlane plane, int width, int height, int sampleBytes, string name)
        {
            if (plane.Data.Length == 0 || plane.RowStride <= 0 || plane.PixelStride <= 0)
            {
                throw new ArgumentException($"Burst {name} plane is empty or has invalid strides.");
            }

            long required = (long)(height - 1) * plane.RowStride
                + (long)(width - 1) * plane.PixelStride
                + sampleBytes;
            if (plane.Data.LongLength < required)
            {
                throw new ArgumentException(
                    $"Burst {name} plane is {plane.Data.LongLength} bytes but its strides require {required}.");
            }
        }
    }
}