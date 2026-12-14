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

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// The Spektrafilm preview color contract: display-sRGB coordinates in, display-sRGB
    /// values out, with linear ProPhoto RGB (D50) as the working space.
    ///
    /// Input: a display-sRGB lattice coordinate decodes through the IEC 61966-2-1 EOTF to
    /// linear sRGB D65 and rotates into linear ProPhoto D50 — the engine's input space.
    /// Output: the engine's encoded ProPhoto result decodes to linear ProPhoto D50, rotates
    /// back to linear sRGB D65, clamps to [0,1] and applies the sRGB OETF.
    ///
    /// The sRGB &lt;-&gt; ProPhoto matrix is the exact product of three documented matrices
    /// (row-major, column-vector convention like the vendored engine):
    ///   linear sRGB D65 -&gt; XYZ D65   (IEC 61966-2-1 sRGB primaries)
    ///   XYZ D65 -&gt; XYZ D50           (Bradford chromatic adaptation, CAT_D65_to_D50)
    ///   XYZ D50 -&gt; linear ProPhoto   (ROMM RGB / ProPhoto primaries, D50 white)
    /// The ProPhoto transfer pair matches the engine (SpectralFilmGraphShaders.kt
    /// linearToProPhoto/proPhotoToLinear): a 16x linear toe below 0.001953125 / 0.03125
    /// and an exponent of 1/1.8 / 1.8 above it.
    /// </summary>
    public static class SpektrafilmColorContract
    {
        // Linear sRGB (D65) -> linear ProPhoto (D50); product above, rounded to float.
        public const float SrgbToProPhoto00 = 0.529345825f, SrgbToProPhoto01 = 0.330072790f, SrgbToProPhoto02 = 0.140581254f;
        public const float SrgbToProPhoto10 = 0.098374362f, SrgbToProPhoto11 = 0.873461045f, SrgbToProPhoto12 = 0.028164687f;
        public const float SrgbToProPhoto20 = 0.016883187f, SrgbToProPhoto21 = 0.117672472f, SrgbToProPhoto22 = 0.865444304f;

        // Linear ProPhoto (D50) -> linear sRGB (D65); exact inverse of the matrix above.
        public const float ProPhotoToSrgb00 = 2.034076361f, ProPhotoToSrgb01 = -0.727334332f, ProPhotoToSrgb02 = -0.306741705f;
        public const float ProPhotoToSrgb10 = -0.228813410f, ProPhotoToSrgb11 = 1.231730168f, ProPhotoToSrgb12 = -0.002916904f;
        public const float ProPhotoToSrgb20 = -0.008569763f, ProPhotoToSrgb21 = -0.153286597f, ProPhotoToSrgb22 = 1.161856416f;

        /// <summary>IEC 61966-2-1 sRGB EOTF (coded -&gt; linear), extended below zero.</summary>
        public static float SrgbToLinear(float coded)
        {
            if (coded <= 0.04045f) return coded / 12.92f;
            return MathF.Pow((coded + 0.055f) / 1.055f, 2.4f);
        }

        /// <summary>IEC 61966-2-1 sRGB OETF (linear -&gt; coded) with a [0,1] clamp.</summary>
        public static float LinearToSrgb(float linear)
        {
            if (!(linear > 0f)) return 0f;
            if (linear >= 1f) return 1f;
            return linear <= 0.0031308f
                ? linear * 12.92f
                : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        }

        /// <summary>Engine ProPhoto OETF: clamp [0,1], 16x toe below 0.001953125, else v^(1/1.8).</summary>
        public static float ProPhotoEncode(float linear)
        {
            float value = Math.Clamp(linear, 0f, 1f);
            return value < 0.001953125f ? value * 16f : MathF.Pow(value, 1f / 1.8f);
        }

        /// <summary>Engine ProPhoto EOTF: 16x toe below 0.03125, else v^1.8, clamped [0,1].</summary>
        public static float ProPhotoDecode(float encoded)
        {
            float value = Math.Clamp(encoded, 0f, 1f);
            return value < 0.03125f ? value / 16f : MathF.Pow(value, 1.8f);
        }

        /// <summary>Display-sRGB code to linear ProPhoto (D50) through sRGB EOTF and the D65-to-D50 matrix.</summary>
        public static void DisplaySrgbToLinearProPhoto(
            float red, float green, float blue,
            out float proPhotoRed, out float proPhotoGreen, out float proPhotoBlue)
        {
            float r = SrgbToLinear(red);
            float g = SrgbToLinear(green);
            float b = SrgbToLinear(blue);
            proPhotoRed = SrgbToProPhoto00 * r + SrgbToProPhoto01 * g + SrgbToProPhoto02 * b;
            proPhotoGreen = SrgbToProPhoto10 * r + SrgbToProPhoto11 * g + SrgbToProPhoto12 * b;
            proPhotoBlue = SrgbToProPhoto20 * r + SrgbToProPhoto21 * g + SrgbToProPhoto22 * b;
        }

        /// <summary>Linear ProPhoto (D50) to stored display sRGB: matrix, [0,1] clamp, then OETF.</summary>
        public static void LinearProPhotoToDisplaySrgb(
            float proPhotoRed, float proPhotoGreen, float proPhotoBlue,
            out float red, out float green, out float blue)
        {
            float r = ProPhotoToSrgb00 * proPhotoRed + ProPhotoToSrgb01 * proPhotoGreen + ProPhotoToSrgb02 * proPhotoBlue;
            float g = ProPhotoToSrgb10 * proPhotoRed + ProPhotoToSrgb11 * proPhotoGreen + ProPhotoToSrgb12 * proPhotoBlue;
            float b = ProPhotoToSrgb20 * proPhotoRed + ProPhotoToSrgb21 * proPhotoGreen + ProPhotoToSrgb22 * proPhotoBlue;
            red = LinearToSrgb(r);
            green = LinearToSrgb(g);
            blue = LinearToSrgb(b);
        }
    }
}
