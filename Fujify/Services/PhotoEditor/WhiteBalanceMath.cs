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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Physically grounded White Balance (CCT / Duv) estimation and Bradford chromatic adaptation
    /// in Linear sRGB (D65) space.
    /// </summary>
    public static class WhiteBalanceMath
    {
        // Bradford cone response matrix and inverse
        private static readonly float[,] Bradford =
        {
            {  0.8951000f,  0.2664000f, -0.1614000f },
            { -0.7502000f,  1.7135000f,  0.0367000f },
            {  0.0389000f, -0.0685000f,  1.0296000f }
        };

        private static readonly float[,] BradfordInv =
        {
            {  0.9869929f, -0.1470543f,  0.1599627f },
            {  0.4323053f,  0.5183603f,  0.0492912f },
            { -0.0085287f,  0.0400428f,  0.9684867f }
        };

        // sRGB (D65) -> CIE XYZ
        private static readonly float[,] SrgbToXyz =
        {
            { 0.4124564f, 0.3575761f, 0.1804375f },
            { 0.2126729f, 0.7151522f, 0.0721750f },
            { 0.0193339f, 0.1191920f, 0.9503041f }
        };

        // CIE XYZ -> sRGB (D65)
        private static readonly float[,] XyzToSrgb =
        {
            {  3.2404542f, -1.5371385f, -0.4985314f },
            { -0.9692660f,  1.8760108f,  0.0415560f },
            {  0.0556434f, -0.2040259f,  1.0572252f }
        };

        /// <summary>
        /// Estimates the As-Shot correlated color temperature (Kelvin) and green-magenta Tint (-100..100)
        /// from the camera's white balance multipliers and camera-to-sRGB matrix.
        /// </summary>
        public static (float Kelvin, float Tint) EstimateAsShotTemperatureAndTint(float[] wbCoeffs, float[] camToSrgb)
        {
            try
            {
                if (wbCoeffs.Length < 3 || camToSrgb.Length < 9)
                {
                    return (5500f, 0f);
                }

                // Sensor response to neutral gray under the shot illuminant is proportional to 1 / wbCoeffs
                float r = wbCoeffs[0] > 1e-4f ? 1f / wbCoeffs[0] : 1f;
                float g = wbCoeffs[1] > 1e-4f ? 1f / wbCoeffs[1] : 1f;
                float b = wbCoeffs[2] > 1e-4f ? 1f / wbCoeffs[2] : 1f;

                // camToSrgb maps WB-neutralized camera RGB to D65 sRGB.
                // Notice: if we pass un-WB'd [r, g, b] through camToSrgb * diag(wb)? No, camToSrgb * [1,1,1] = D65.
                // Actually, neutral sensor [1/wbR, 1/wbG, 1/wbB] transformed by camToSrgb gives the illuminant tint relative to D65!
                float sr = camToSrgb[0] * r + camToSrgb[1] * g + camToSrgb[2] * b;
                float sg = camToSrgb[3] * r + camToSrgb[4] * g + camToSrgb[5] * b;
                float sb = camToSrgb[6] * r + camToSrgb[7] * g + camToSrgb[8] * b;

                // Map to XYZ (scaled by D65 white)
                float x = SrgbToXyz[0, 0] * sr + SrgbToXyz[0, 1] * sg + SrgbToXyz[0, 2] * sb;
                float y = SrgbToXyz[1, 0] * sr + SrgbToXyz[1, 1] * sg + SrgbToXyz[1, 2] * sb;
                float z = SrgbToXyz[2, 0] * sr + SrgbToXyz[2, 1] * sg + SrgbToXyz[2, 2] * sb;

                float sum = x + y + z;
                if (sum <= 1e-6f || !float.IsFinite(sum)) return (5500f, 0f);

                float cx = x / sum;
                float cy = y / sum;

                // McCamy's CCT approximation
                float n = (cx - 0.3320f) / (0.1858f - cy);
                float cct = 449f * n * n * n + 3525f * n * n + 6823.3f * n + 5520.33f;
                if (!float.IsFinite(cct)) cct = 5500f;
                cct = Math.Clamp(cct, 2200f, 10000f);

                // Estimate Duv relative to daylight locus at CCT
                var (refX, refY) = CctToXy(cct);
                float duv = (cy - refY) * 1000f;
                float tint = Math.Clamp(-duv * 2.0f, -60f, 60f);

                return (MathF.Round(cct / 10f) * 10f, MathF.Round(tint));
            }
            catch
            {
                return (5500f, 0f);
            }
        }

        public static (float Kelvin, float Tint) PresetToTemperatureAndTint(
            WhiteBalancePreset preset,
            float asShotKelvin,
            float asShotTint,
            float customKelvin,
            float customTint)
        {
            return preset switch
            {
                WhiteBalancePreset.AsShot => (asShotKelvin, asShotTint),
                WhiteBalancePreset.Daylight => (5500f, 0f),
                WhiteBalancePreset.Cloudy => (6500f, 0f),
                WhiteBalancePreset.Shade => (7500f, 0f),
                WhiteBalancePreset.Tungsten => (3200f, 0f),
                WhiteBalancePreset.Fluorescent => (4200f, 15f),
                _ => (customKelvin, customTint)
            };
        }

        /// <summary>
        /// Computes a 3x3 linear sRGB chromatic adaptation matrix using Bradford CAT
        /// from the As-Shot white point to the target (Kelvin, Tint) white point.
        /// Note: increasing Temperature warms the image (adapting from warmer illuminant to D65,
        /// or shifting scene white cooler so D65 renders warmer — matching Lightroom/Capture One!).
        /// </summary>
        private static readonly float[] IdentityMatrix3x3 = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];

        public static float[] BuildAdaptationMatrix(float asShotKelvin, float asShotTint, float targetKelvin, float targetTint)
        {
            if (MathF.Abs(targetKelvin - asShotKelvin) < 1f && MathF.Abs(targetTint - asShotTint) < 0.1f)
            {
                return IdentityMatrix3x3;
            }

            // In photo editors: raising Kelvin slider makes the image WARMER (compensating for a warmer light source,
            // i.e., treating the target white as cooler than shot OR adapting from target illuminant to D65 relative to shot).
            // Specifically, a pixel neutral under `asShot` becomes `M(target -> D65) * M(D65 -> asShot)`.
            var srcXyz = KelvinTintToXyz(asShotKelvin, asShotTint);
            var dstXyz = KelvinTintToXyz(targetKelvin, targetTint);

            // LMS of source and target illuminants
            float[] srcLms = Mul3(Bradford, srcXyz);
            float[] dstLms = Mul3(Bradford, dstXyz);

            // To warm the image when targetKelvin > asShotKelvin:
            // scale = srcLms / dstLms (so higher target Kelvin gives more red/less blue!)
            float s0 = dstLms[0] > 1e-6f ? srcLms[0] / dstLms[0] : 1f;
            float s1 = dstLms[1] > 1e-6f ? srcLms[1] / dstLms[1] : 1f;
            float s2 = dstLms[2] > 1e-6f ? srcLms[2] / dstLms[2] : 1f;

            // M_xyz = BradfordInv * diag(s0, s1, s2) * Bradford
            float[,] diagBrad = new float[3, 3];
            for (int j = 0; j < 3; j++)
            {
                diagBrad[0, j] = s0 * Bradford[0, j];
                diagBrad[1, j] = s1 * Bradford[1, j];
                diagBrad[2, j] = s2 * Bradford[2, j];
            }

            float[,] catXyz = Mul3x3(BradfordInv, diagBrad);
            float[,] catSrgb = Mul3x3(XyzToSrgb, Mul3x3(catXyz, SrgbToXyz));

            return
            [
                catSrgb[0, 0], catSrgb[0, 1], catSrgb[0, 2],
                catSrgb[1, 0], catSrgb[1, 1], catSrgb[1, 2],
                catSrgb[2, 0], catSrgb[2, 1], catSrgb[2, 2]
            ];
        }

        private static (float x, float y) CctToXy(float kelvin)
        {
            float t = Math.Clamp(kelvin, 1667f, 25000f);
            float x;
            if (t <= 4000f)
            {
                float invT = 1000f / t;
                x = -0.2661239f * invT * invT * invT - 0.2343589f * invT * invT + 0.8776956f * invT + 0.179910f;
            }
            else
            {
                float invT = 1000f / t;
                x = -3.0258469f * invT * invT * invT + 2.1070379f * invT * invT + 0.2226347f * invT + 0.240390f;
            }

            float y;
            if (t <= 2222f)
            {
                y = -1.1063814f * x * x * x - 1.34811020f * x * x + 2.18555832f * x - 0.20219683f;
            }
            else if (t <= 4000f)
            {
                y = -0.9549476f * x * x * x - 1.37418593f * x * x + 2.09137015f * x - 0.16748867f;
            }
            else
            {
                y = 3.0817580f * x * x * x - 5.87338670f * x * x + 3.75112997f * x - 0.37001483f;
            }

            return (x, y);
        }

        private static float[] KelvinTintToXyz(float kelvin, float tint)
        {
            var (x, y) = CctToXy(kelvin);
            // Tint shifts perpendicular to Planckian locus (negative tint = greener/higher y, positive = magenta/lower y)
            float dy = -tint * 0.00045f;
            y = Math.Clamp(y + dy, 0.05f, 0.85f);
            float xyzX = x / y;
            float xyzY = 1.0f;
            float xyzZ = (1.0f - x - y) / y;
            return [xyzX, xyzY, xyzZ];
        }

        private static float[] Mul3(float[,] m, float[] v) =>
        [
            m[0, 0] * v[0] + m[0, 1] * v[1] + m[0, 2] * v[2],
            m[1, 0] * v[0] + m[1, 1] * v[1] + m[1, 2] * v[2],
            m[2, 0] * v[0] + m[2, 1] * v[1] + m[2, 2] * v[2]
        ];

        private static float[,] Mul3x3(float[,] a, float[,] b)
        {
            float[,] r = new float[3, 3];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    r[i, j] = a[i, 0] * b[0, j] + a[i, 1] * b[1, j] + a[i, 2] * b[2, j];
                }
            }
            return r;
        }
    }
}
