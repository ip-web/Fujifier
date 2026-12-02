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
using System.Runtime.CompilerServices;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Color-science transforms for matching any linear RAW to Fujifilm F-Log2 / F-Gamut
    /// and evaluating 3D .cube LUTs with tetrahedral interpolation.
    ///
    /// References:
    /// - Fujifilm F-Log2 Data Sheet Ver. 1.1 (OETF constants and F-Gamut / BT.2020 primaries)
    /// - Fujifilm GFX ETERNA 55 White Paper Ver. 1.01 p.13 (Rec.709 / D65 / Gamma 2.2 LUT output)
    /// </summary>
    public static class FLog2ColorPipeline
    {
        // F-Log2 Data Sheet v1.1 constants
        private const float FLog2Cut = 0.000889f;
        private const float FLog2Slope = 8.799461f;
        private const float FLog2OffsetLow = 0.092864f;
        private const float FLog2A = 5.555556f;
        private const float FLog2B = 0.064829f;
        private const float FLog2C = 0.245281f;
        private const float FLog2D = 0.384316f;
        private const float LutDisplayGamma = 2.2f;
        private const int GammaLutMaxIdx = 4096;
        private static readonly float[] LinearToSrgbTable = BuildLinearToSrgbTable();
        private static readonly float[] SrgbToLinearTable = BuildSrgbToLinearTable();
        private static readonly float[] Gamma22ToSrgbTable = BuildGamma22ToSrgbTable();
        private static readonly float[] Log2MantTable = BuildLog2MantTable();
        private static readonly float[] Exp2FracTable = BuildExp2FracTable();
        private const float FLog2C_Log10_Of_2 = FLog2C * 0.3010299956639812f;

        private static float[] BuildLog2MantTable()
        {
            float[] table = new float[257];
            for (int i = 0; i <= 256; i++)
            {
                table[i] = MathF.Log2(1f + i / 256f);
            }
            return table;
        }

        private static float[] BuildExp2FracTable()
        {
            float[] table = new float[257];
            for (int i = 0; i <= 256; i++)
            {
                table[i] = MathF.Pow(2f, i / 256f);
            }
            return table;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FastLog2(float x)
        {
            if (!(x > 1e-30f)) return -100f;
            int bits = BitConverter.SingleToInt32Bits(x);
            int exp = (bits >> 23) - 127;
            float pos = (bits & 0x7FFFFF) * (256f / 8388608f);
            int i0 = Math.Clamp((int)pos, 0, 255);
            float frac = pos - i0;
            return exp + Log2MantTable[i0] + frac * (Log2MantTable[i0 + 1] - Log2MantTable[i0]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FastExp2(float x)
        {
            if (float.IsNaN(x)) return 1f;
            float xc = Math.Clamp(x, -24f, 24f);
            int fl = (int)MathF.Floor(xc);
            float frac = xc - fl;
            float pos = frac * 256f;
            int i0 = (int)pos;
            float f;
            if (i0 >= 256)
            {
                i0 = 255;
                f = 1f;
            }
            else if (i0 < 0)
            {
                i0 = 0;
                f = 0f;
            }
            else
            {
                f = pos - i0;
            }
            float mant = Exp2FracTable[i0] + f * (Exp2FracTable[i0 + 1] - Exp2FracTable[i0]);
            int scaleBits = (fl + 127) << 23;
            return mant * BitConverter.Int32BitsToSingle(scaleBits);
        }

        private static float[] BuildLinearToSrgbTable()
        {
            float[] table = new float[GammaLutMaxIdx + 1];
            for (int i = 0; i <= GammaLutMaxIdx; i++)
            {
                float c = i / (float)GammaLutMaxIdx;
                table[i] = c <= 0.0031308f
                    ? c * 12.92f
                    : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
            }
            return table;
        }

        private static float[] BuildSrgbToLinearTable()
        {
            float[] table = new float[GammaLutMaxIdx + 1];
            for (int i = 0; i <= GammaLutMaxIdx; i++)
            {
                float c = i / (float)GammaLutMaxIdx;
                table[i] = c <= 0.04045f
                    ? c / 12.92f
                    : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            }
            return table;
        }

        private static float[] BuildGamma22ToSrgbTable()
        {
            float[] table = new float[GammaLutMaxIdx + 1];
            for (int i = 0; i <= GammaLutMaxIdx; i++)
            {
                float v = i / (float)GammaLutMaxIdx;
                float lin = v > 0f ? MathF.Pow(v, LutDisplayGamma) : 0f;
                table[i] = LinearToSrgbChannel(lin);
            }
            return table;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LutOutputGamma22ToSrgb(float v)
        {
            if (!(v > 0f)) return 0f;
            if (v >= 1f) return 1f;
            float fIdx = v * GammaLutMaxIdx;
            int i0 = (int)fIdx;
            if (i0 >= GammaLutMaxIdx) return Gamma22ToSrgbTable[GammaLutMaxIdx];
            float frac = fIdx - i0;
            return Gamma22ToSrgbTable[i0] + frac * (Gamma22ToSrgbTable[i0 + 1] - Gamma22ToSrgbTable[i0]);
        }

        // Exact Linear sRGB (BT.709 D65) -> F-Gamut (BT.2020 D65) matrix (row-vector convention: [r g b] * M)
        // Equivalently column-wise:
        // R_fgamut = 0.627403896 * R + 0.329283038 * G + 0.043313066 * B
        // G_fgamut = 0.069097289 * R + 0.919540395 * G + 0.011362316 * B
        // B_fgamut = 0.016391439 * R + 0.088013308 * G + 0.895595253 * B
        public const float M00 = 0.627403896f, M01 = 0.329283038f, M02 = 0.043313066f;
        public const float M10 = 0.069097289f, M11 = 0.919540395f, M12 = 0.011362316f;
        public const float M20 = 0.016391439f, M21 = 0.088013308f, M22 = 0.895595253f;

        // Standard Cineon / Photographic Log constants (Linear BT.709 -> Log [0..1])
        private const float StdLogCut = 0.002f;
        private const float StdLogSlope = 6.2f;
        private const float StdLogOffsetLow = 0.095f;
        private const float StdLogA = 5.555556f;
        private const float StdLogB = 0.0472f;
        private const float StdLogC = 0.255f;
        private const float StdLogD = 0.422f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EncodeFLog2(float reflection)
        {
            float x = reflection > 0f ? reflection : 0f;
            if (x < FLog2Cut)
            {
                return FLog2Slope * x + FLog2OffsetLow;
            }
            return FLog2C * MathF.Log10(FLog2A * x + FLog2B) + FLog2D;
        }

        /// <summary>
        /// Standard Log gamma OETF for third-party / non-Fujifilm cinema LUTs.
        /// Maps 18% middle gray near ~0.43, diffuse white (1.0) near ~0.63, and highlights (10.0) near ~0.87.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EncodeStandardLog(float linearValue)
        {
            float x = linearValue > 0f ? linearValue : 0f;
            if (x < StdLogCut)
            {
                return StdLogSlope * x + StdLogOffsetLow;
            }
            return Math.Clamp(StdLogC * MathF.Log10(StdLogA * x + StdLogB) + StdLogD, 0f, 1f);
        }

        /// <summary>
        /// Softens the camera ISP's S-curve contrast around 18% middle gray while smoothly expanding
        /// display-referred linear RGB [0..1] into scene-referred linear headroom [0..8.5] so F-Log2
        /// and Standard Log LUTs do not stack double contrast on ISP preview/JPEG streams.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ExpandDisplayLinearToSceneLinear(float displayLinear)
        {
            float x = MathF.Max(0f, displayLinear);
            if (x <= 0f) return 0f;
            float d = 0.18f * MathF.Pow(x * (1f / 0.18f), 0.82f);
            if (x <= 0.18f) return d;
            if (x >= 1f) return 8.5f * x;
            const float a = 1.270870f; // f(0.18)=0.18 exact; f(1.0)=8.50
            return d * (1f - a * 0.18f) / MathF.Max(0.0666f, 1f - a * d);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float FastEncodeFLog2(float reflection)
        {
            float x = reflection > 0f ? reflection : 0f;
            if (x < FLog2Cut)
            {
                return FLog2Slope * x + FLog2OffsetLow;
            }
            return FLog2C_Log10_Of_2 * FastLog2(FLog2A * x + FLog2B) + FLog2D;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float LinearToSrgbChannel(float c)
        {
            if (!(c > 0f)) return 0f;
            if (c >= 1f) return 1f;
            float fIdx = c * GammaLutMaxIdx;
            int i0 = (int)fIdx;
            if (i0 >= GammaLutMaxIdx) return LinearToSrgbTable[GammaLutMaxIdx];
            float frac = fIdx - i0;
            return LinearToSrgbTable[i0] + frac * (LinearToSrgbTable[i0 + 1] - LinearToSrgbTable[i0]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float SrgbToLinearChannel(float c)
        {
            if (!(c > 0f)) return 0f;
            if (c < 1f)
            {
                float fIdx = c * GammaLutMaxIdx;
                int i0 = (int)fIdx;
                if (i0 >= GammaLutMaxIdx) return SrgbToLinearTable[GammaLutMaxIdx];
                float frac = fIdx - i0;
                return SrgbToLinearTable[i0] + frac * (SrgbToLinearTable[i0 + 1] - SrgbToLinearTable[i0]);
            }
            if (c == 1f) return 1f;
            return MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void LinearSrgbToFGamut(float r, float g, float b, out float fr, out float fg, out float fb)
        {
            fr = M00 * r + M01 * g + M02 * b;
            fg = M10 * r + M11 * g + M12 * b;
            fb = M20 * r + M21 * g + M22 * b;
        }

        /// <summary>
        /// Evaluates a 3D .cube LUT using tetrahedral interpolation.
        /// Tetrahedral interpolation has lower chromaticity error along neutrals and diagonals
        /// than trilinear interpolation and matches cinema grading tools (DaVinci Resolve / OCIO).
        /// Input coordinates r, g, b are normalized [0..1].
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SampleTetrahedral(LutCube3D lut, float r, float g, float b, out float outR, out float outG, out float outB)
        {
            int n = lut.Size;
            int maxIdx = n - 1;
            float[] data = lut.Data;

            float rx = Math.Clamp(r, 0f, 1f) * maxIdx;
            float gx = Math.Clamp(g, 0f, 1f) * maxIdx;
            float bx = Math.Clamp(b, 0f, 1f) * maxIdx;

            int r0 = (int)rx;
            int g0 = (int)gx;
            int b0 = (int)bx;
            if (r0 >= maxIdx) r0 = maxIdx - 1;
            if (g0 >= maxIdx) g0 = maxIdx - 1;
            if (b0 >= maxIdx) b0 = maxIdx - 1;

            int r1 = r0 + 1;
            int g1 = g0 + 1;
            int b1 = b0 + 1;

            float dr = rx - r0;
            float dg = gx - g0;
            float db = bx - b0;

            int strideG = n;
            int strideB = n * n;

            int idx000 = (b0 * strideB + g0 * strideG + r0) * 3;
            int idx111 = (b1 * strideB + g1 * strideG + r1) * 3;

            int idxA, idxB;
            float c1, c2, c3;

            if (dr >= dg)
            {
                if (dg >= db)
                {
                    // dr >= dg >= db -> (1,0,0), (1,1,0)
                    idxA = (b0 * strideB + g0 * strideG + r1) * 3;
                    idxB = (b0 * strideB + g1 * strideG + r1) * 3;
                    c1 = dr - dg;
                    c2 = dg - db;
                    c3 = db;
                }
                else if (dr >= db)
                {
                    // dr >= db > dg -> (1,0,0), (1,0,1)
                    idxA = (b0 * strideB + g0 * strideG + r1) * 3;
                    idxB = (b1 * strideB + g0 * strideG + r1) * 3;
                    c1 = dr - db;
                    c2 = db - dg;
                    c3 = dg;
                }
                else
                {
                    // db > dr >= dg -> (0,0,1), (1,0,1)
                    idxA = (b1 * strideB + g0 * strideG + r0) * 3;
                    idxB = (b1 * strideB + g0 * strideG + r1) * 3;
                    c1 = db - dr;
                    c2 = dr - dg;
                    c3 = dg;
                }
            }
            else
            {
                if (db >= dg)
                {
                    // db >= dg > dr -> (0,0,1), (0,1,1)
                    idxA = (b1 * strideB + g0 * strideG + r0) * 3;
                    idxB = (b1 * strideB + g1 * strideG + r0) * 3;
                    c1 = db - dg;
                    c2 = dg - dr;
                    c3 = dr;
                }
                else if (db >= dr)
                {
                    // dg > db >= dr -> (0,1,0), (0,1,1)
                    idxA = (b0 * strideB + g1 * strideG + r0) * 3;
                    idxB = (b1 * strideB + g1 * strideG + r0) * 3;
                    c1 = dg - db;
                    c2 = db - dr;
                    c3 = dr;
                }
                else
                {
                    // dg > dr > db -> (0,1,0), (1,1,0)
                    idxA = (b0 * strideB + g1 * strideG + r0) * 3;
                    idxB = (b0 * strideB + g1 * strideG + r1) * 3;
                    c1 = dg - dr;
                    c2 = dr - db;
                    c3 = db;
                }
            }

            float c0 = 1f - (c1 + c2 + c3);
            outR = c0 * data[idx000] + c1 * data[idxA] + c2 * data[idxB] + c3 * data[idx111];
            outG = c0 * data[idx000 + 1] + c1 * data[idxA + 1] + c2 * data[idxB + 1] + c3 * data[idx111 + 1];
            outB = c0 * data[idx000 + 2] + c1 * data[idxA + 2] + c2 * data[idxB + 2] + c3 * data[idx111 + 2];
        }

        /// <summary>
        /// Converts a single Linear sRGB (D65, unclipped float) pixel through F-Gamut -> F-Log2 -> Official 3D LUT -> Gamma 2.2 -> sRGB.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ApplyOfficialLutPixel(LutCube3D lut, float linR, float linG, float linB, out float srgbR, out float srgbG, out float srgbB)
        {
            LinearSrgbToFGamut(linR, linG, linB, out float fgR, out float fgG, out float fgB);
            float logR = EncodeFLog2(fgR);
            float logG = EncodeFLog2(fgG);
            float logB = EncodeFLog2(fgB);

            ApplyOfficialLutFromFLog2(lut, logR, logG, logB, out srgbR, out srgbG, out srgbB);
        }

        /// <summary>
        /// Evaluates pre-encoded F-Log2 / F-Gamut coordinates directly through Official 3D LUT -> Gamma 2.2 -> sRGB
        /// using the precomputed 4096-entry transfer LUT (zero MathF.Pow calls).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ApplyOfficialLutFromFLog2(LutCube3D lut, float logR, float logG, float logB, out float srgbR, out float srgbG, out float srgbB)
        {
            SampleTetrahedral(lut, logR, logG, logB, out float vR, out float vG, out float vB);
            srgbR = LutOutputGamma22ToSrgb(vR);
            srgbG = LutOutputGamma22ToSrgb(vG);
            srgbB = LutOutputGamma22ToSrgb(vB);
        }
    }
}
