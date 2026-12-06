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
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Turns a user .cube LUT into the table GreyCard's finish expects.
    ///
    /// GreyCard samples its LUT with F-Log2-encoded F-Gamut (linear
    /// Rec.2020) values and reads the table as gamma-2.2 display
    /// values. Fujify's custom LUTs instead assume one of three input
    /// spaces on the linear-sRGB working picture and their output is
    /// display sRGB (Rec.709 / Standard Log) or gamma-2.2 (F-Log2).
    /// For everything but an F-Log2 cube within 65 nodes, this
    /// resamples the cube through that composition so the same .cube
    /// produces the same look on GreyCard: F-Log2 -> F-Gamut ->
    /// linear Rec.2020 -> linear sRGB -> the cube's input space -> the
    /// cube -> display sRGB -> the gamma-2.2 value GreyCard decodes.
    /// </summary>
    internal static class GreyCardCustomLutAdapter
    {
        /// <summary>The grid of the table handed to gc_lut_set. Native
        /// accepts 2..256; 97 resolves the gamma-2.2 resampling error
        /// below the 2-code LUT tolerance and keeps the upload near
        /// 20 MB.</summary>
        public const int NativeGridSize = 97;

        public const int MaxCubeBytes = 32 * 1024 * 1024;

        private const float FLog2Cut = 0.000889f;
        private const float FLog2Slope = 8.799461f;
        private const float FLog2OffsetLow = 0.092864f;
        private const float FLog2A = 5.555556f;
        private const float FLog2B = 0.064829f;
        private const float FLog2C = 0.245281f;
        private const float FLog2D = 0.384316f;
        private const float LutDisplayGamma = 2.2f;
        private const string CacheVersion = "gc-custom-lut-v1";

        private static readonly object CacheLock = new();
        private static readonly Dictionary<string, byte[]> Cache = new(StringComparer.Ordinal);

        // Inverse of FLog2ColorPipeline's exact linear sRGB -> F-Gamut
        // matrix: linear Rec.2020 (F-Gamut) back to linear sRGB.
        private static readonly double[] Rec2020ToSrgb = BuildInverseWorkingMatrix();

        /// <summary>
        /// Loads, validates and converts the custom LUT. <paramref name="error"/>
        /// is a user-facing, specific message; the caller falls back to no
        /// LUT rather than to an official one.
        /// </summary>
        public static bool TryBuildNativeCube(
            OfficialLutService lutService,
            string? customLutId,
            out byte[] cubeBytes,
            out CustomLutInputSpace inputSpace,
            out string? cacheKey,
            out string? error)
        {
            cubeBytes = Array.Empty<byte>();
            inputSpace = CustomLutInputSpace.Rec709Srgb;
            cacheKey = null;
            error = null;
            if (string.IsNullOrWhiteSpace(customLutId))
            {
                error = "No custom LUT is selected. Choose a .cube LUT or a film simulation.";
                return false;
            }

            CustomLutSpec? spec = lutService.TryGetCustomLutSpec(customLutId);
            if (spec == null)
            {
                error = $"Custom LUT '{customLutId}' was not found. It may have been deleted; choose another LUT or a film simulation.";
                return false;
            }
            inputSpace = spec.InputSpace;

            string path = Path.Combine(lutService.GetCustomLutDirectory(), spec.FileName);
            long length;
            long stamp;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    error = $"Custom LUT file '{spec.FileName}' was not found.";
                    return false;
                }
                length = info.Length;
                stamp = info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                error = $"Custom LUT file '{spec.FileName}' could not be read: {ex.Message}";
                return false;
            }

            if (length > MaxCubeBytes)
            {
                error = $"Custom LUT file '{spec.FileName}' exceeds the 32 MB limit.";
                return false;
            }

            string key = string.Join('|', CacheVersion, spec.Id, spec.FileName,
                (int)inputSpace, length, stamp);
            cacheKey = key;
            lock (CacheLock)
            {
                if (Cache.TryGetValue(key, out byte[]? cached))
                {
                    cubeBytes = cached;
                    return true;
                }
            }

            LutCube3D cube;
            try
            {
                byte[] raw = File.ReadAllBytes(path);
                cube = OfficialLutService.ParseAnyCube(raw, out _);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                error = $"Custom LUT '{spec.DisplayName}' is invalid: {ex.Message}";
                return false;
            }

            try
            {
                cubeBytes = inputSpace == CustomLutInputSpace.FLog2 && cube.Size <= NativeGridSize
                    ? SerializeCube(cube)
                    : SerializeSynthesized(cube, inputSpace);
            }
            catch (Exception ex)
            {
                error = $"Custom LUT '{spec.DisplayName}' could not be converted for GreyCard: {ex.Message}";
                return false;
            }

            lock (CacheLock)
            {
                if (Cache.Count >= 3 && !Cache.ContainsKey(key))
                {
                    Cache.Clear();
                }
                Cache[key] = cubeBytes;
            }
            return true;
        }

        /// <summary>Unit-cube serialization of an F-Log2 custom cube, values untouched.</summary>
        internal static byte[] SerializeCube(LutCube3D cube)
        {
            var sb = new StringBuilder(Math.Max(64, cube.Size * cube.Size * cube.Size * 12));
            sb.Append("LUT_3D_SIZE ").Append(cube.Size).Append('\n');
            AppendRows(sb, cube.Size, (r, g, b) =>
            {
                int i = ((b * cube.Size + g) * cube.Size + r) * 3;
                return (cube.Data[i], cube.Data[i + 1], cube.Data[i + 2]);
            });
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Resamples the cube through the native finish's F-Log2 input
        /// and gamma-2.2 output convention. Exposed for the parser and
        /// conversion tests.
        /// </summary>
        internal static LutCube3D BuildSynthesized(LutCube3D cube, CustomLutInputSpace inputSpace)
        {
            int n = NativeGridSize;
            var data = new float[n * n * n * 3];
            Parallel.For(0, n, b =>
            {
                float lb = b / (float)(n - 1);
                for (int g = 0; g < n; g++)
                {
                    float lg = g / (float)(n - 1);
                    for (int r = 0; r < n; r++)
                    {
                        float lr = r / (float)(n - 1);
                        int i = ((b * n + g) * n + r) * 3;
                        if (inputSpace == CustomLutInputSpace.FLog2)
                        {
                            // The native input is already F-Log2; the raw
                            // cube output is decoded like official LUTs.
                            FLog2ColorPipeline.SampleTetrahedral(cube, lr, lg, lb,
                                out data[i], out data[i + 1], out data[i + 2]);
                        }
                        else
                        {
                            VectorValue(cube, inputSpace, lr, lg, lb,
                                out data[i], out data[i + 1], out data[i + 2]);
                        }
                    }
                }
            });
            return new LutCube3D(n, data);
        }

        private static byte[] SerializeSynthesized(LutCube3D cube, CustomLutInputSpace inputSpace)
        {
            LutCube3D synthesized = BuildSynthesized(cube, inputSpace);
            var sb = new StringBuilder(synthesized.Size * synthesized.Size * synthesized.Size * 12);
            sb.Append("LUT_3D_SIZE ").Append(synthesized.Size).Append('\n');
            AppendRows(sb, synthesized.Size, (r, g, b) =>
            {
                int i = ((b * synthesized.Size + g) * synthesized.Size + r) * 3;
                return (synthesized.Data[i], synthesized.Data[i + 1], synthesized.Data[i + 2]);
            });
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private delegate (float R, float G, float B) CellValue(int r, int g, int b);

        private static void AppendRows(StringBuilder sb, int size, CellValue cell)
        {
            string[] slices = new string[size];
            Parallel.For(0, size, b =>
            {
                var slice = new StringBuilder(size * size * 24 + 16);
                for (int g = 0; g < size; g++)
                {
                    for (int r = 0; r < size; r++)
                    {
                        var (cr, cg, cb) = cell(r, g, b);
                        slice.Append(Format(cr)).Append(' ')
                            .Append(Format(cg)).Append(' ')
                            .Append(Format(cb)).Append('\n');
                    }
                }
                slices[b] = slice.ToString();
            });
            foreach (string slice in slices)
            {
                sb.Append(slice);
            }
        }

        private static string Format(float value) =>
            value.ToString("0.######", CultureInfo.InvariantCulture);

        /// <summary>One lattice point for a non-F-Log2 cube. The lattice
        /// coordinate is an F-Log2-encoded F-Gamut value; the result is
        /// the gamma-2.2 display value GreyCard's decoder expects.</summary>
        private static void VectorValue(
            LutCube3D cube,
            CustomLutInputSpace inputSpace,
            float lr,
            float lg,
            float lb,
            out float vr,
            out float vg,
            out float vb)
        {
            float fr = DecodeFLog2(lr);
            float fg = DecodeFLog2(lg);
            float fb = DecodeFLog2(lb);

            float sr = (float)(Rec2020ToSrgb[0] * fr + Rec2020ToSrgb[1] * fg + Rec2020ToSrgb[2] * fb);
            float sg = (float)(Rec2020ToSrgb[3] * fr + Rec2020ToSrgb[4] * fg + Rec2020ToSrgb[5] * fb);
            float sb = (float)(Rec2020ToSrgb[6] * fr + Rec2020ToSrgb[7] * fg + Rec2020ToSrgb[8] * fb);

            float inR = inputSpace == CustomLutInputSpace.StandardLog
                ? FLog2ColorPipeline.EncodeStandardLog(sr)
                : FLog2ColorPipeline.LinearToSrgbChannel(sr);
            float inG = inputSpace == CustomLutInputSpace.StandardLog
                ? FLog2ColorPipeline.EncodeStandardLog(sg)
                : FLog2ColorPipeline.LinearToSrgbChannel(sg);
            float inB = inputSpace == CustomLutInputSpace.StandardLog
                ? FLog2ColorPipeline.EncodeStandardLog(sb)
                : FLog2ColorPipeline.LinearToSrgbChannel(sb);

            FLog2ColorPipeline.SampleTetrahedral(cube, inR, inG, inB,
                out float outR, out float outG, out float outB);
            vr = Gamma22FromDisplaySrgb(outR);
            vg = Gamma22FromDisplaySrgb(outG);
            vb = Gamma22FromDisplaySrgb(outB);
        }

        /// <summary>
        /// A display sRGB value to the gamma-2.2 encoding whose native
        /// decode (gamma 2.2 -> linear -> sRGB) returns it unchanged.
        /// </summary>
        internal static float Gamma22FromDisplaySrgb(float srgb)
        {
            float y = float.IsFinite(srgb) ? Math.Clamp(srgb, 0f, 1f) : 0f;
            return MathF.Pow(FLog2ColorPipeline.SrgbToLinearChannel(y), 1f / LutDisplayGamma);
        }

        /// <summary>The exact F-Log2 OETF inverse used by the feed-forward
        /// synthesis; negatives clamp at the OETF's floor as on encode.</summary>
        internal static float DecodeFLog2(float encoded)
        {
            if (!(encoded > FLog2OffsetLow))
            {
                return 0f;
            }
            const float cutEncoded = FLog2Slope * FLog2Cut + FLog2OffsetLow;
            if (encoded < cutEncoded)
            {
                return (encoded - FLog2OffsetLow) / FLog2Slope;
            }
            double x = (Math.Pow(10.0, (encoded - FLog2D) / FLog2C) - FLog2B) / FLog2A;
            return x > 0.0 ? (float)x : 0f;
        }

        internal static void WorkingToLinearSrgb(
            float r, float g, float b, out float sr, out float sg, out float sb)
        {
            sr = (float)(Rec2020ToSrgb[0] * r + Rec2020ToSrgb[1] * g + Rec2020ToSrgb[2] * b);
            sg = (float)(Rec2020ToSrgb[3] * r + Rec2020ToSrgb[4] * g + Rec2020ToSrgb[5] * b);
            sb = (float)(Rec2020ToSrgb[6] * r + Rec2020ToSrgb[7] * g + Rec2020ToSrgb[8] * b);
        }

        private static double[] BuildInverseWorkingMatrix()
        {
            double a = FLog2ColorPipeline.M00, b = FLog2ColorPipeline.M01, c = FLog2ColorPipeline.M02;
            double d = FLog2ColorPipeline.M10, e = FLog2ColorPipeline.M11, f = FLog2ColorPipeline.M12;
            double g = FLog2ColorPipeline.M20, h = FLog2ColorPipeline.M21, i = FLog2ColorPipeline.M22;
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            return
            [
                (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det,
                (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det,
                (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det
            ];
        }
    }
}