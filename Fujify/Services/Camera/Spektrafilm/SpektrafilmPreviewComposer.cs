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

namespace Fujify.Services.Camera.Spektrafilm
{
    /// <summary>
    /// Bakes the pointwise Spektrafilm response into one 65^3 display-sRGB preview LUT.
    ///
    /// This is an independent C# reimplementation of Photon Camera's realtime spectral tone
    /// path (raw/SpektrafilmToneAlgorithm.kt: applySpectralFilm, Apache-2.0 tree) over the
    /// tables the vendored GPL-3.0 Spektrafilm engine generates. Stage by stage:
    ///
    ///   display sRGB -&gt; sRGB EOTF -&gt; linear sRGB D65 -&gt; linear ProPhoto D50
    ///   -&gt; / inputScale (2.88) -&gt; ProPhoto encode -&gt; film cube (tetrahedral)
    ///   -&gt; [/ printInputScale (1.5) -&gt; print cube (tetrahedral), when printing]
    ///   -&gt; ProPhoto decode -&gt; linear ProPhoto D50 -&gt; linear sRGB D65
    ///   -&gt; clamp [0,1] -&gt; sRGB OETF.
    ///
    /// The pointwise scan/dye/development transform and the output-gamut mapping are baked
    /// into the generated cubes by the engine (Scanner::scan applies the spectral scan and
    /// OutputGamut, then proPhotoEncode; spectral_generator.cpp). A direct-scan film table
    /// (positive stock) therefore already ends in encoded ProPhoto; a negative film table
    /// carries normalized dye density that the print table maps to encoded ProPhoto, exactly
    /// as the realtime shader treats it. Re-applying a scan transform here would double-apply
    /// it. The default scan options select the Cam16 output gamut with knee {0, 1, 6}; the
    /// other engine gamut algorithms (Off/Oklch/AcesRgc/Oklrab/Jzazbz) are not reimplemented
    /// or verified by this composer and remain engine-side only.
    ///
    /// Spatial stages are excluded, like the Fotufilm preview bake: camera/enlarger diffusion,
    /// halation, veiling glare, scanner lens blur/unsharp, DIR inhibition and grain are all
    /// neighbourhood- or texture-driven stages of the spatial graph (SpektrafilmGraphGl.kt
    /// tables 2..8) and are not part of a pointwise 3D-LUT response.
    ///
    /// Lattice points are display-sRGB coordinates; values are stored as display sRGB.
    /// RGB is interleaved `((blue * 65 + green) * 65 + red) * 3`, matching
    /// <see cref="Fujify.Services.PhotoEditor.LutCube3D"/> and the Fotufilm preview LUT.
    /// </summary>
    internal static class SpektrafilmPreviewComposer
    {
        public const int LutDimension = 65;

        /// <summary>Engine film input domain (spectral_generator.cpp: 2.88 * proPhotoDecode(code)).</summary>
        public const float FilmInputScale = 2.88f;

        /// <summary>Engine print input domain (spectral_generator.cpp: 1.5 * code).</summary>
        public const float PrintInputScale = 1.5f;

        /// <summary>
        /// Composes the LUT from one generated table pair; returns RGB float data or null
        /// with a reason (inconsistent table sizes).
        /// </summary>
        public static float[]? Compose(SpektrafilmGenerated generated, out string? error)
        {
            if (generated.FilmTable.Length != SpektrafilmNative.CubeFloats)
            {
                error = $"The film table has {generated.FilmTable.Length} floats, expected " +
                        $"{SpektrafilmNative.CubeFloats}.";
                return null;
            }
            if (generated.PrintTable != null &&
                generated.PrintTable.Length != SpektrafilmNative.CubeFloats)
            {
                error = $"The print table has {generated.PrintTable.Length} floats, expected " +
                        $"{SpektrafilmNative.CubeFloats}.";
                return null;
            }

            var evaluator = new Evaluator(generated.FilmTable, generated.PrintTable);
            int side = LutDimension;
            int last = side - 1;
            var rgb = new float[side * side * side * 3];
            Parallel.For(0, side, blue =>
            {
                float b = blue / (float)last;
                int slab = blue * side * side * 3;
                for (int green = 0; green < side; green++)
                {
                    float g = green / (float)last;
                    int row = slab + green * side * 3;
                    for (int red = 0; red < side; red++)
                    {
                        evaluator.EvaluateDisplaySrgb(red / (float)last, g, b,
                            out float outR, out float outG, out float outB);
                        int at = row + red * 3;
                        rgb[at] = outR;
                        rgb[at + 1] = outG;
                        rgb[at + 2] = outB;
                    }
                }
            });
            error = null;
            return rgb;
        }

        /// <summary>Pointwise evaluation of one display-sRGB coordinate through the stage pair.</summary>
        private sealed class Evaluator
        {
            private readonly float[] _film;
            private readonly float[]? _print;

            public Evaluator(float[] film, float[]? print)
            {
                _film = film;
                _print = print;
            }

            public void EvaluateDisplaySrgb(
                float red, float green, float blue,
                out float outRed, out float outGreen, out float outBlue)
            {
                SpektrafilmColorContract.DisplaySrgbToLinearProPhoto(
                    red, green, blue, out float filmR, out float filmG, out float filmB);

                SampleTetrahedral(_film,
                    SpektrafilmColorContract.ProPhotoEncode(filmR / FilmInputScale),
                    SpektrafilmColorContract.ProPhotoEncode(filmG / FilmInputScale),
                    SpektrafilmColorContract.ProPhotoEncode(filmB / FilmInputScale),
                    out float printR, out float printG, out float printB);

                if (_print != null)
                {
                    // A negative film cube holds normalized dye density in [0,1]; the print
                    // cube's own 1.5x lattice domain absorbs exactly that range.
                    SampleTetrahedral(_print,
                        printR / PrintInputScale,
                        printG / PrintInputScale,
                        printB / PrintInputScale,
                        out float printedR, out float printedG, out float printedB);
                    printR = printedR;
                    printG = printedG;
                    printB = printedB;
                }

                SpektrafilmColorContract.LinearProPhotoToDisplaySrgb(
                    SpektrafilmColorContract.ProPhotoDecode(printR),
                    SpektrafilmColorContract.ProPhotoDecode(printG),
                    SpektrafilmColorContract.ProPhotoDecode(printB),
                    out outRed, out outGreen, out outBlue);
            }
        }

        /// <summary>
        /// Tetrahedral interpolation over an RGBA 65^3 cube laid out
        /// `((blue * 65 + green) * 65 + red) * 4` (the spektra_generate table layout).
        /// Same lattice walk as FLog2ColorPipeline.SampleTetrahedral.
        /// </summary>
        internal static void SampleTetrahedral(
            ReadOnlySpan<float> cube, float r, float g, float b,
            out float outR, out float outG, out float outB)
        {
            const int n = SpektrafilmNative.CubeDimension;
            const int maxIdx = n - 1;

            float rx = Math.Clamp(r, 0f, 1f) * maxIdx;
            float gx = Math.Clamp(g, 0f, 1f) * maxIdx;
            float bx = Math.Clamp(b, 0f, 1f) * maxIdx;

            int r0 = Math.Min((int)rx, maxIdx - 1);
            int g0 = Math.Min((int)gx, maxIdx - 1);
            int b0 = Math.Min((int)bx, maxIdx - 1);
            int r1 = r0 + 1;
            int g1 = g0 + 1;
            int b1 = b0 + 1;

            float dr = rx - r0;
            float dg = gx - g0;
            float db = bx - b0;

            const int strideG = n;
            const int strideB = n * n;
            const int strideC = 4;

            int idx000 = (b0 * strideB + g0 * strideG + r0) * strideC;
            int idx111 = (b1 * strideB + g1 * strideG + r1) * strideC;

            int idxA, idxB;
            float c1, c2, c3;
            if (dr >= dg)
            {
                if (dg >= db)
                {
                    idxA = (b0 * strideB + g0 * strideG + r1) * strideC;
                    idxB = (b0 * strideB + g1 * strideG + r1) * strideC;
                    c1 = dr - dg;
                    c2 = dg - db;
                    c3 = db;
                }
                else if (dr >= db)
                {
                    idxA = (b0 * strideB + g0 * strideG + r1) * strideC;
                    idxB = (b1 * strideB + g0 * strideG + r1) * strideC;
                    c1 = dr - db;
                    c2 = db - dg;
                    c3 = dg;
                }
                else
                {
                    idxA = (b1 * strideB + g0 * strideG + r0) * strideC;
                    idxB = (b1 * strideB + g0 * strideG + r1) * strideC;
                    c1 = db - dr;
                    c2 = dr - dg;
                    c3 = dg;
                }
            }
            else
            {
                if (db >= dg)
                {
                    idxA = (b1 * strideB + g0 * strideG + r0) * strideC;
                    idxB = (b1 * strideB + g1 * strideG + r0) * strideC;
                    c1 = db - dg;
                    c2 = dg - dr;
                    c3 = dr;
                }
                else if (db >= dr)
                {
                    idxA = (b0 * strideB + g1 * strideG + r0) * strideC;
                    idxB = (b1 * strideB + g1 * strideG + r0) * strideC;
                    c1 = dg - db;
                    c2 = db - dr;
                    c3 = dr;
                }
                else
                {
                    idxA = (b0 * strideB + g1 * strideG + r0) * strideC;
                    idxB = (b0 * strideB + g1 * strideG + r1) * strideC;
                    c1 = dg - dr;
                    c2 = dr - db;
                    c3 = db;
                }
            }

            float c0 = 1f - (c1 + c2 + c3);
            outR = c0 * cube[idx000] + c1 * cube[idxA] + c2 * cube[idxB] + c3 * cube[idx111];
            outG = c0 * cube[idx000 + 1] + c1 * cube[idxA + 1] + c2 * cube[idxB + 1] + c3 * cube[idx111 + 1];
            outB = c0 * cube[idx000 + 2] + c1 * cube[idxA + 2] + c2 * cube[idxB + 2] + c3 * cube[idx111 + 2];
        }
    }
}
