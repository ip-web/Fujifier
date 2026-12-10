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

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// The Fotufilm preview color contract: display-sRGB coordinates in, display-sRGB values out.
    ///
    /// Input: the preview LUT lattice is addressed in display sRGB (the camera preview's
    /// coordinate space). A lattice point decodes through the sRGB EOTF to linear sRGB D65,
    /// optionally expands through <see cref="FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear"/>
    /// (look parity for ISP-tone previews), and rotates into linear Rec.2020 with the
    /// F-Gamut / BT.2020 matrix — the scene light Fotufilm's shaders consume.
    ///
    /// Output: the shader graph delivers display-linear Display P3 (the print). The preview
    /// finishes it with the Display P3 (D65) to sRGB (D65) matrix — no chromatic adaptation,
    /// both spaces share D65 — then clamps to [0,1] and applies the sRGB OETF.
    ///
    /// The matrix/transfer helpers delegate to <see cref="FLog2ColorPipeline"/> so the camera
    /// path shares one implementation with the editor. The Display P3 to sRGB coefficients are
    /// from the vendored Fotufilm core (ColorScience::linearDisplayP3ToSRGB,
    /// DhaliwalX/fotufilm-engine, Apache-2.0).
    /// </summary>
    public static class FotufilmColorContract
    {
        // Linear Display P3 (D65) -> linear sRGB (D65), row-vector convention. Same primaries
        // and white point on both sides, so this is a pure change of basis (no CAT).
        public const float P3ToSrgb00 = 1.22494018f, P3ToSrgb01 = -0.224940176f, P3ToSrgb02 = 0f;
        public const float P3ToSrgb10 = -0.042056955f, P3ToSrgb11 = 1.04205695f, P3ToSrgb12 = 0f;
        public const float P3ToSrgb20 = -0.019637555f, P3ToSrgb21 = -0.078636046f, P3ToSrgb22 = 1.09827360f;

        /// <summary>sRGB EOTF (IEC 61966-2-1), delegated to the editor pipeline.</summary>
        public static float SrgbToLinear(float coded) => FLog2ColorPipeline.SrgbToLinearChannel(coded);

        /// <summary>sRGB OETF with [0,1] clamping, delegated to the editor pipeline.</summary>
        public static float LinearToSrgb(float linear) => FLog2ColorPipeline.LinearToSrgbChannel(linear);

        /// <summary>
        /// Display-sRGB channel to scene light in linear Rec.2020 (BT.2020 primaries, D65).
        /// With <paramref name="expandDisplayLinear"/> the display-linear value first expands
        /// into scene-linear headroom (F-Log2 look parity for ISP-toned previews).
        /// </summary>
        public static float DisplaySrgbToSceneChannel(float coded, bool expandDisplayLinear)
        {
            float linear = FLog2ColorPipeline.SrgbToLinearChannel(coded);
            if (expandDisplayLinear) linear = FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(linear);
            return linear;
        }

        public static void DisplaySrgbToSceneLinearRec2020(
            float red, float green, float blue, bool expandDisplayLinear,
            out float sceneRed, out float sceneGreen, out float sceneBlue)
        {
            float r = DisplaySrgbToSceneChannel(red, expandDisplayLinear);
            float g = DisplaySrgbToSceneChannel(green, expandDisplayLinear);
            float b = DisplaySrgbToSceneChannel(blue, expandDisplayLinear);
            FLog2ColorPipeline.LinearSrgbToFGamut(r, g, b, out sceneRed, out sceneGreen, out sceneBlue);
        }

        /// <summary>Linear Display P3 to linear sRGB (D65, no chromatic adaptation).</summary>
        public static void DisplayP3ToSrgb(
            float red, float green, float blue,
            out float srgbRed, out float srgbGreen, out float srgbBlue)
        {
            srgbRed = P3ToSrgb00 * red + P3ToSrgb01 * green + P3ToSrgb02 * blue;
            srgbGreen = P3ToSrgb10 * red + P3ToSrgb11 * green + P3ToSrgb12 * blue;
            srgbBlue = P3ToSrgb20 * red + P3ToSrgb21 * green + P3ToSrgb22 * blue;
        }

        /// <summary>The display finish: linear Display P3 print to stored display sRGB.</summary>
        public static void FinishDisplaySrgb(
            float p3Red, float p3Green, float p3Blue,
            out float srgbRed, out float srgbGreen, out float srgbBlue)
        {
            // The print shader's float delivery clamps at zero before the finish transform.
            DisplayP3ToSrgb(
                MathF.Max(p3Red, 0f), MathF.Max(p3Green, 0f), MathF.Max(p3Blue, 0f),
                out float r, out float g, out float b);
            srgbRed = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(r, 0f, 1f));
            srgbGreen = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(g, 0f, 1f));
            srgbBlue = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(b, 0f, 1f));
        }
    }
}