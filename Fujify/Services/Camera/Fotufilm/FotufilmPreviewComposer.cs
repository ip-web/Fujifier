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

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Bakes a Fotufilm stock+document into one 65^3 display-sRGB preview LUT.
    ///
    /// This is an independent C# reimplementation of Photon Camera's flat-field response,
    /// written from its Apache-2.0 GLSL port (raw/fotufilm/FotufilmShaders.kt) of the upstream
    /// Fotufilm engine (DhaliwalX/fotufilm-engine, Apache-2.0; film profiles CC BY-SA 4.0,
    /// notices in native/vendor/fotufilm). Stage by stage it follows the shader graph with the
    /// neighbourhood-reading stages disabled — the same graph Photon's viewfinder LUT bake
    /// renders (lut/FotufilmPreviewBake.kt):
    ///
    ///   scene_exposure (creative_exposure -> exposure domain -> exposure cube, tetrahedral)
    ///   -> film development (film curve density, coupler/donor self-inhibition, coupler warp,
    ///      develop complement) -> film activation -> filmOutput cube -> paper activation ->
    ///      paperOutput cube -> print_finish -> color_grade; the no-film feature mask takes
    ///      creative_exposure -> plain_print (kRec2020ToP3) -> color_grade instead.
    ///
    /// MTF, halation, veiling glare, lens diffusion, coupler diffusion, adjacency and grain are
    /// spatial (or texture) stages and are not part of the pointwise response; the surface frame
    /// gate and carrier are border effects, so the composition is evaluated at the frame centre
    /// where both are neutral. The upstream bake renders its LUT atlas in this same flat-field
    /// configuration.
    ///
    /// Lattice points are display-sRGB coordinates; values are stored as display sRGB
    /// (P3 -> sRGB without CAT, clamp, OETF), equivalent to upstream's linear-sRGB atlas modulo
    /// its half-float storage. RGB is interleaved `((blue * 65 + green) * 65 + red) * 3`.
    /// </summary>
    internal static class FotufilmPreviewComposer
    {
        public const int LutDimension = 65;

        private const int CubeDimension = FotufilmNative.CubeDimension;
        private const float Ln2 = 0.6931472f;
        private const float Ln10 = 2.30258512f;

        // CIE Y weights for linear Rec.2020 / linear Display P3 (ColorScience.h).
        private const float Rec2020LumaR = 0.2627002f, Rec2020LumaG = 0.6779981f, Rec2020LumaB = 0.0593017f;
        private const float P3LumaR = 0.2289746f, P3LumaG = 0.6917385f, P3LumaB = 0.0792869f;

        /// <summary>
        /// Composes the LUT; returns RGB float data or null with a reason (inconsistent frame).
        /// </summary>
        public static float[]? Compose(
            FotufilmBuiltFrame frame, bool expandDisplayLinearToSceneLinear, out string? error)
        {
            error = null;
            if (frame.Configuration.Length != FotufilmNative.ConfigurationCount)
            {
                error = $"The configuration holds {frame.Configuration.Length} floats, expected " +
                        $"{FotufilmNative.ConfigurationCount}.";
                return null;
            }
            if (frame.Exposure.Length != FotufilmNative.CubeFloats ||
                frame.FilmOutput.Length != FotufilmNative.CubeFloats ||
                (frame.PaperOutput != null && frame.PaperOutput.Length != FotufilmNative.CubeFloats))
            {
                error = "The frame's spectral cubes are not 33^3 RGBA.";
                return null;
            }
            bool reversal = (frame.FeatureMask & FotufilmConfigLayout.FrameReversal) != 0;
            bool noFilm = (frame.FeatureMask & FotufilmConfigLayout.FrameNoFilm) != 0;
            if (!noFilm && !reversal && frame.PaperOutput == null)
            {
                error = "The frame prints through a paper but carries no paper-output table.";
                return null;
            }

            var evaluator = new Evaluator(frame, expandDisplayLinearToSceneLinear);
            int side = LutDimension;
            var rgb = new float[side * side * side * 3];
            int last = side - 1;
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
                        float r = red / (float)last;
                        evaluator.EvaluateDisplaySrgb(r, g, b, out float or, out float og, out float ob);
                        int at = row + red * 3;
                        rgb[at] = or;
                        rgb[at + 1] = og;
                        rgb[at + 2] = ob;
                    }
                }
            });
            return rgb;
        }

        /// <summary>One frame's packed configuration and cubes, evaluated pointwise.</summary>
        private sealed class Evaluator
        {
            private readonly float[] _cfg;
            private readonly float[] _exposure;
            private readonly float[] _filmOutput;
            private readonly float[]? _paperOutput;
            private readonly bool _expand;
            private readonly bool _noFilm;
            private readonly bool _reversal;
            private readonly bool _monochrome;
            private readonly bool _couplers;
            private readonly bool _donor;
            private readonly bool _sampled0, _sampled1, _sampled2;
            private readonly int _frameX;
            private readonly int _frameY;

            private readonly float[] _paperCurveTableGreen;
            private readonly float[] _paperCurveTableRed;
            private readonly float[] _paperCurveTableBlue;

            public Evaluator(FotufilmBuiltFrame frame, bool expand)
            {
                _cfg = frame.Configuration;
                _exposure = frame.Exposure;
                _filmOutput = frame.FilmOutput;
                _paperOutput = frame.PaperOutput;
                _expand = expand;
                int mask = frame.FeatureMask;
                _noFilm = (mask & FotufilmConfigLayout.FrameNoFilm) != 0;
                _reversal = (mask & FotufilmConfigLayout.FrameReversal) != 0;
                _monochrome = (mask & FotufilmConfigLayout.FrameMonochrome) != 0;
                _couplers = (mask & FotufilmConfigLayout.FrameCouplers) != 0;
                _donor = (mask & FotufilmConfigLayout.FrameDonorLayer) != 0;
                _sampled0 = HasSampledFilmCurve(0);
                _sampled1 = HasSampledFilmCurve(1);
                _sampled2 = HasSampledFilmCurve(2);
                _frameX = frame.FrameWidth / 2;
                _frameY = frame.FrameHeight / 2;
                // Paper curve tables cost 2048 evaluations per layer; the pointwise bake would
                // otherwise rebuild them for each of the 65^3 lattice points.
                _paperCurveTableGreen = BuildPaperCurveTable(1);
                _paperCurveTableRed = BuildPaperCurveTable(0);
                _paperCurveTableBlue = BuildPaperCurveTable(2);
            }

            private float Cfg(int index) => _cfg[index];

            public void EvaluateDisplaySrgb(float r, float g, float b, out float outR, out float outG, out float outB)
            {
                FotufilmColorContract.DisplaySrgbToSceneLinearRec2020(r, g, b, _expand,
                    out float sceneR, out float sceneG, out float sceneB);
                float printedR, printedG, printedB;
                if (_noFilm)
                {
                    CreativeExposure(sceneR, sceneG, sceneB, _frameX, _frameY,
                        out float cr, out float cg, out float cb);
                    if (_monochrome)
                    {
                        float neutral = Rec2020LumaR * cr + Rec2020LumaG * cg + Rec2020LumaB * cb;
                        cr = neutral;
                        cg = neutral;
                        cb = neutral;
                    }
                    printedR = PlainPrint(cr, cg, cb, 0);
                    printedG = PlainPrint(cr, cg, cb, 1);
                    printedB = PlainPrint(cr, cg, cb, 2);
                }
                else
                {
                    SceneExposure(sceneR, sceneG, sceneB, out float lensR, out float lensG,
                        out float lensB, out float lensA);
                    DevelopToDensity(lensR, lensG, lensB, lensA,
                        out float density0, out float density1, out float density2);
                    PrintedDensityToDisplay(density0, density1, density2,
                        out float displayR, out float displayG, out float displayB);
                    if (_monochrome)
                    {
                        float neutral = (displayR + displayG + displayB) / 3f;
                        displayR = neutral;
                        displayG = neutral;
                        displayB = neutral;
                    }
                    printedR = ColorGrade(0, displayR);
                    printedG = ColorGrade(1, displayG);
                    printedB = ColorGrade(2, displayB);
                }
                FotufilmColorContract.FinishDisplaySrgb(printedR, printedG, printedB,
                    out outR, out outG, out outB);
            }

            // ---- SceneExposure: creative_exposure, exposure_domain, exposure cube ----------

            private void SceneExposure(
                float red, float green, float blue, out float lensR, out float lensG, out float lensB,
                out float lensA)
            {
                CreativeExposure(red, green, blue, _frameX, _frameY, out float r, out float g, out float b);

                float y = Rec2020LumaR * r + Rec2020LumaG * g + Rec2020LumaB * b;
                float dr = 0.670231843f * r + 0.152168745f * g + 0.177599412f * b;
                float dg = 0.044501114f * r + 0.854482372f * g + 0.101016514f * b;
                float db = 0.025777047f * g + 0.974222953f * b;
                float tr = dr < 0f ? y / (y - dr) : 1f;
                float tg = dg < 0f ? y / (y - dg) : 1f;
                float tb = db < 0f ? y / (y - db) : 1f;
                float s = MathF.Min(MathF.Min(tr, tg), tb);
                bool beyondLocus = dr < 0f || dg < 0f || db < 0f;
                float pr = y <= 0f ? 0f : (beyondLocus ? y + s * (dr - y) : dr);
                float pg = y <= 0f ? 0f : (beyondLocus ? y + s * (dg - y) : dg);
                float pb = y <= 0f ? 0f : (beyondLocus ? y + s * (db - y) : db);
                float wr = MathF.Max(pr, 0f);
                float wg = MathF.Max(pg, 0f);
                float wb = MathF.Max(pb, 0f);
                float radianceScale = MathF.Max(MathF.Max(wr, MathF.Max(wg, wb)), 1e-6f);
                float domainScale = radianceScale * Cfg(FotufilmConfigLayout.ExposureGain) / 0.18f;

                SampleCube(_exposure, wr / radianceScale, wg / radianceScale, wb / radianceScale,
                    out float er, out float eg, out float eb, out float ea);
                er = MathF.Max(er * domainScale, 0f);
                eg = MathF.Max(eg * domainScale, 0f);
                eb = MathF.Max(eb * domainScale, 0f);
                ea = MathF.Max(ea * domainScale, 0f);
                if (Cfg(FotufilmConfigLayout.RecordInput) != 0f)
                {
                    er = r;
                    eg = g;
                    eb = b;
                    ea = 1f;
                }
                float flash = Cfg(FotufilmConfigLayout.CameraPreflash);
                if (flash > 0f)
                {
                    er += flash;
                    eg += flash;
                    eb += flash;
                    ea += flash;
                }
                // The light pass multiplies by the gate transmission; at the frame centre of a
                // default document the gate and carrier are neutral (radius < 0).
                lensR = er;
                lensG = eg;
                lensB = eb;
                lensA = ea;
            }

            private void CreativeExposure(
                float red, float green, float blue, int frameX, int frameY,
                out float r, out float g, out float b)
            {
                float knee = Cfg(FotufilmConfigLayout.HdrRange);
                float curvature = Cfg(FotufilmConfigLayout.HdrRange + 1);
                float sourcePeak = MathF.Max(red, MathF.Max(green, blue));
                float over = MathF.Log(MathF.Max(sourcePeak / knee, 1f)) * (1f / Ln2);
                float rangeEv = over / (1f + curvature * over) - over;
                float rangeGain = curvature > 0f && sourcePeak > knee ? MathF.Pow(2f, rangeEv) : 1f;
                float r0 = red * rangeGain * Cfg(FotufilmConfigLayout.WhiteBalance);
                float g0 = green * rangeGain * Cfg(FotufilmConfigLayout.WhiteBalance + 1);
                float b0 = blue * rangeGain * Cfg(FotufilmConfigLayout.WhiteBalance + 2);

                float metered = (Rec2020LumaR * r0 + Rec2020LumaG * g0 + Rec2020LumaB * b0)
                    * Cfg(FotufilmConfigLayout.ExposureGain) * (1f / 0.18f);
                float stops = MathF.Log(MathF.Max(metered, 1e-6f)) * (1f / Ln2);
                float keyed = ToneBase(stops, frameX, frameY);
                float high = Math.Clamp(keyed * (1f / 6f), 0f, 1f);
                float low = Math.Clamp(-keyed * (1f / 6f), 0f, 1f);
                float highlightMask = high * high * (3f - 2f * high);
                float shadowMask = low * low * (3f - 2f * low);
                float toneEv = 3f * (Cfg(FotufilmConfigLayout.Highlights) * highlightMask
                    + Cfg(FotufilmConfigLayout.Shadows) * shadowMask);
                float toneGain = MathF.Pow(2f, toneEv);
                float r1 = r0 * toneGain;
                float g1 = g0 * toneGain;
                float b1 = b0 * toneGain;

                float luma1 = Rec2020LumaR * r1 + Rec2020LumaG * g1 + Rec2020LumaB * b1;
                float peak = MathF.Max(r1, MathF.Max(g1, b1));
                float colourfulness = (peak - MathF.Min(r1, MathF.Min(g1, b1))) / MathF.Max(peak, 1e-6f);
                float chroma = Cfg(FotufilmConfigLayout.Saturation)
                    * (1f + Cfg(FotufilmConfigLayout.Vibrance) * (1f - colourfulness));
                r = luma1 + chroma * (r1 - luma1);
                g = luma1 + chroma * (g1 - luma1);
                b = luma1 + chroma * (b1 - luma1);
            }

            private float ToneBase(float stops, int frameX, int frameY)
            {
                int gridW = (int)Cfg(FotufilmConfigLayout.ToneGridWidth);
                int gridH = (int)Cfg(FotufilmConfigLayout.ToneGridHeight);
                float frameW = MathF.Max(Cfg(FotufilmConfigLayout.FrameWidth), 1f);
                float frameH = MathF.Max(Cfg(FotufilmConfigLayout.FrameHeight), 1f);
                float gx = Math.Clamp((frameX + 0.5f) * gridW / frameW - 0.5f, 0f, gridW - 1);
                float gy = Math.Clamp((frameY + 0.5f) * gridH / frameH - 0.5f, 0f, gridH - 1);
                int x0 = Math.Clamp((int)gx, 0, Math.Max(gridW - 2, 0));
                int y0 = Math.Clamp((int)gy, 0, Math.Max(gridH - 2, 0));
                int x1 = Math.Min(x0 + 1, gridW - 1);
                int y1 = Math.Min(y0 + 1, gridH - 1);
                float fx = Math.Clamp(gx - x0, 0f, 1f);
                float fy = Math.Clamp(gy - y0, 0f, 1f);
                float a00 = Cfg(FotufilmConfigLayout.ToneGridA + y0 * gridW + x0);
                float a10 = Cfg(FotufilmConfigLayout.ToneGridA + y0 * gridW + x1);
                float a01 = Cfg(FotufilmConfigLayout.ToneGridA + y1 * gridW + x0);
                float a11 = Cfg(FotufilmConfigLayout.ToneGridA + y1 * gridW + x1);
                float b00 = Cfg(FotufilmConfigLayout.ToneGridB + y0 * gridW + x0);
                float b10 = Cfg(FotufilmConfigLayout.ToneGridB + y0 * gridW + x1);
                float b01 = Cfg(FotufilmConfigLayout.ToneGridB + y1 * gridW + x0);
                float b11 = Cfg(FotufilmConfigLayout.ToneGridB + y1 * gridW + x1);
                float a = (1f - fy) * ((1f - fx) * a00 + fx * a10) + fy * ((1f - fx) * a01 + fx * a11);
                float b = (1f - fy) * ((1f - fx) * b00 + fx * b10) + fy * ((1f - fx) * b01 + fx * b11);
                return a * stops + b;
            }

            // ---- Film development: curves, releases, coupler inhibition, density ----------

            private void DevelopToDensity(
                float lensR, float lensG, float lensB, float lensA,
                out float density0, out float density1, out float density2)
            {
                float log0 = Log10(MathF.Max(lensR, 1e-6f));
                float log1 = Log10(MathF.Max(lensG, 1e-6f));
                float log2 = Log10(MathF.Max(lensB, 1e-6f));

                // The activation pass releases each record from its own activation; with the
                // diffusion field off (pointwise) the couplers read that same release.
                float released0 = CouplerRelease(0, FilmActivation(0, FilmDensity(0, log0)));
                float released1 = CouplerRelease(1, FilmActivation(1, FilmDensity(1, log1)));
                float released2 = CouplerRelease(2, FilmActivation(2, FilmDensity(2, log2)));
                float donorReleased = 0f;
                if (_donor)
                {
                    float donorLog = Log10(MathF.Max(lensA, 1e-6f));
                    float donorActivation = (CurveDensity(FotufilmConfigLayout.DonorCurve, donorLog)
                        - Cfg(FotufilmConfigLayout.DonorCurve))
                        / MathF.Max(CurveRange(FotufilmConfigLayout.DonorCurve), 1e-6f);
                    donorReleased = InhibitorRelease(donorActivation,
                        Cfg(FotufilmConfigLayout.DonorReleaseGamma));
                }

                density0 = DevelopedDensity(0, log0, released0, released1, released2, donorReleased);
                density1 = DevelopedDensity(1, log1, released0, released1, released2, donorReleased);
                density2 = DevelopedDensity(2, log2, released0, released1, released2, donorReleased);
            }

            private float DevelopedDensity(
                int channel, float logExposure, float released0, float released1, float released2,
                float donorReleased)
            {
                float effective = logExposure;
                if (_couplers || _donor)
                {
                    float inhibition = 0f;
                    if (_couplers)
                    {
                        int baseIndex = FotufilmConfigLayout.Coupler + channel * 3;
                        inhibition = (Cfg(baseIndex) * released0 + Cfg(baseIndex + 1) * released1
                            + Cfg(baseIndex + 2) * released2) * Cfg(FotufilmConfigLayout.CouplerScale);
                    }
                    if (_donor)
                    {
                        float donor = Cfg(FotufilmConfigLayout.DonorRelease + channel) * donorReleased
                            * Cfg(FotufilmConfigLayout.CouplerScale);
                        inhibition += donor;
                    }
                    float u = logExposure - inhibition;
                    effective = u + CouplerWarp(channel, u);
                }
                float formed = FilmDensity(channel, effective);
                if (Cfg(FotufilmConfigLayout.DevelopComplement) > 0.5f)
                {
                    int baseIndex = FotufilmConfigLayout.Curves + channel * 6;
                    float dMin = Cfg(baseIndex);
                    return dMin + FilmCurveRange(channel) - (formed - dMin);
                }
                return formed;
            }

            private float CouplerRelease(int channel, float activation) =>
                InhibitorRelease(activation, Cfg(FotufilmConfigLayout.CouplerReleaseGamma + channel));

            private static float InhibitorRelease(float activation, float gamma)
            {
                float a = Math.Clamp(activation, 0f, 1f);
                if (gamma == 1f) return a;
                float released = MathF.Pow(a, gamma);
                float retained = MathF.Pow(1f - a, gamma);
                return released / MathF.Max(released + retained, 1e-8f);
            }

            private float CouplerWarp(int channel, float u)
            {
                float q = Math.Clamp((u + 4f) * (127f / 8f), 0f, 127f);
                int index = Math.Min((int)q, 126);
                float frac = q - index;
                int baseIndex = FotufilmConfigLayout.CouplerWarp + channel * 128;
                float lowSample = Cfg(baseIndex + index);
                float highSample = Cfg(baseIndex + index + 1);
                float linearValue = lowSample + frac * (highSample - lowSample);
                bool nonlinear = Cfg(FotufilmConfigLayout.CouplerReleaseGamma) != 1f
                    || Cfg(FotufilmConfigLayout.CouplerReleaseGamma + 1) != 1f
                    || Cfg(FotufilmConfigLayout.CouplerReleaseGamma + 2) != 1f
                    || Cfg(FotufilmConfigLayout.DonorReleaseGamma) != 1f;
                if (!nonlinear) return linearValue;
                float previous = Cfg(baseIndex + Math.Max(index - 1, 0));
                float following = Cfg(baseIndex + Math.Min(index + 2, 127));
                float delta = MathF.Max(highSample - lowSample, 0f);
                float lowSlope = Math.Clamp(0.5f * (highSample - previous), 0f, 3f * delta);
                float highSlope = Math.Clamp(0.5f * (following - lowSample), 0f, 3f * delta);
                float frac2 = frac * frac;
                float frac3 = frac2 * frac;
                return (2f * frac3 - 3f * frac2 + 1f) * lowSample
                    + (frac3 - 2f * frac2 + frac) * lowSlope
                    + (-2f * frac3 + 3f * frac2) * highSample
                    + (frac3 - frac2) * highSlope;
            }

            private float FilmDensity(int channel, float logExposure)
            {
                bool sampled = channel == 0 ? _sampled0 : (channel == 1 ? _sampled1 : _sampled2);
                if (sampled) return SampledFilmDensity(channel, logExposure);
                return CurveDensity(FotufilmConfigLayout.Curves + channel * 6, logExposure)
                    + CurveComponentDensity(FotufilmConfigLayout.CurveSecondary + channel * 5, logExposure);
            }

            private bool HasSampledFilmCurve(int channel) =>
                Cfg(SampledCurveBase(channel)) >= 2f;

            private static int SampledCurveBase(int channel) =>
                FotufilmConfigLayout.SampledCurves + channel * FotufilmConfigLayout.SampledCurveStride;

            private float SampledFilmDensity(int channel, float x)
            {
                int baseIndex = SampledCurveBase(channel);
                int count = Math.Clamp((int)Cfg(baseIndex), 2, FotufilmConfigLayout.SampledCurveMaxSamples);
                int low = 0;
                for (int stride = FotufilmConfigLayout.SampledCurveMaxSamples / 2; stride > 0; stride /= 2)
                {
                    int candidate = Math.Min(low + stride, count - 1);
                    low = Cfg(baseIndex + 1 + candidate * 3) <= x ? candidate : low;
                }
                int high = Math.Min(low + 1, count - 1);
                int i = baseIndex + 1 + low * 3;
                int j = baseIndex + 1 + high * 3;
                float h = MathF.Max(Cfg(j) - Cfg(i), 1e-12f);
                float t = Math.Clamp((x - Cfg(i)) / h, 0f, 1f);
                float y0 = Cfg(i + 1);
                float y1 = Cfg(j + 1);
                float a = h * Cfg(i + 2);
                float b = h * Cfg(j + 2);
                float delta = y1 - y0;
                float y = y0 + t * (a + t * (3f * delta - 2f * a - b + t * (-2f * delta + a + b)));
                if (x <= Cfg(baseIndex + 1)) return Cfg(baseIndex + 2);
                if (x >= Cfg(baseIndex + 1 + (count - 1) * 3)) return Cfg(baseIndex + 2 + (count - 1) * 3);
                return y;
            }

            private float CurveDensity(int baseIndex, float logExposure)
            {
                float dMin = Cfg(baseIndex);
                float gamma = Cfg(baseIndex + 1);
                float toe = Cfg(baseIndex + 2);
                float toeWidth = MathF.Max(Cfg(baseIndex + 3), 1e-6f);
                float shoulder = Cfg(baseIndex + 4);
                float shoulderWidth = MathF.Max(Cfg(baseIndex + 5), 1e-6f);
                float toeTerm = toeWidth * Softplus((logExposure - toe) / toeWidth);
                float shoulderTerm = shoulderWidth * Softplus((logExposure - shoulder) / shoulderWidth);
                return dMin + gamma * MathF.Min(MathF.Max(toeTerm - shoulderTerm, 0f), shoulder - toe);
            }

            private float CurveComponentDensity(int baseIndex, float logExposure)
            {
                float gamma = Cfg(baseIndex);
                float toe = Cfg(baseIndex + 1);
                float toeWidth = MathF.Max(Cfg(baseIndex + 2), 1e-6f);
                float shoulder = Cfg(baseIndex + 3);
                float shoulderWidth = MathF.Max(Cfg(baseIndex + 4), 1e-6f);
                float toeTerm = toeWidth * Softplus((logExposure - toe) / toeWidth);
                float shoulderTerm = shoulderWidth * Softplus((logExposure - shoulder) / shoulderWidth);
                return gamma * MathF.Min(MathF.Max(toeTerm - shoulderTerm, 0f), shoulder - toe);
            }

            private static float Softplus(float value)
            {
                if (value > 20f) return value;
                if (value < -20f) return MathF.Exp(value);
                return MathF.Log(1f + MathF.Exp(value));
            }

            private float CurveRange(int baseIndex) =>
                Cfg(baseIndex + 1) * (Cfg(baseIndex + 4) - Cfg(baseIndex + 2));

            private float FilmCurveRange(int channel)
            {
                int secondary = FotufilmConfigLayout.CurveSecondary + channel * 5;
                return CurveRange(FotufilmConfigLayout.Curves + channel * 6)
                    + Cfg(secondary) * (Cfg(secondary + 3) - Cfg(secondary + 1));
            }

            private float FilmActivation(int channel, float formed) =>
                (formed - Cfg(FotufilmConfigLayout.Curves + channel * 6)) / FilmCurveRange(channel);

            // ---- Print: film activation, filmOutput, paper activation, paperOutput ---------

            private void PrintedDensityToDisplay(
                float density0, float density1, float density2,
                out float displayR, out float displayG, out float displayB)
            {
                // in_carrier at the frame centre: the carrier radius is < 0 for an unframed
                // document, so the carried density is 0 there.
                float activation0 = FilmActivation(0, density0);
                float activation1 = FilmActivation(1, density1);
                float activation2 = FilmActivation(2, density2);
                SampleCube(_filmOutput, activation0, activation1, activation2,
                    out float relativeR, out float relativeG, out float relativeB, out _);
                if (_reversal)
                {
                    displayR = relativeR;
                    displayG = relativeG;
                    displayB = relativeB;
                }
                else
                {
                    float paper0 = PaperActivation(0, relativeR);
                    float paper1 = PaperActivation(1, relativeG);
                    float paper2 = PaperActivation(2, relativeB);
                    SampleCube(_paperOutput!, paper0, paper1, paper2,
                        out displayR, out displayG, out displayB, out _);
                }
                PrintFinish(ref displayR, ref displayG, ref displayB);
            }

            private int PaperCurveBase(int channel) => channel == 0
                ? FotufilmConfigLayout.PaperRed
                : (channel == 1 ? FotufilmConfigLayout.Paper : FotufilmConfigLayout.PaperBlue);

            private float PaperMidpoint(int channel) => channel == 0
                ? Cfg(FotufilmConfigLayout.PaperMidpointRed)
                : (channel == 1
                    ? Cfg(FotufilmConfigLayout.PaperMidpoint)
                    : Cfg(FotufilmConfigLayout.PaperMidpointBlue));

            private float PaperActivation(int channel, float relative)
            {
                float flash = Cfg(FotufilmConfigLayout.PrinterPreflash);
                float effective = relative;
                if (flash > 0f)
                {
                    effective = Log10(MathF.Max(MathF.Pow(10f, relative) + flash, 1e-12f));
                }
                float exposure = PaperMidpoint(channel) + Cfg(FotufilmConfigLayout.Masking + channel) * effective;
                float[] table = channel == 0 ? _paperCurveTableRed
                    : (channel == 1 ? _paperCurveTableGreen : _paperCurveTableBlue);
                float q = Math.Clamp((exposure - (-8f)) * (2047f / 16f), 0f, 2047f);
                int index = Math.Min((int)q, 2046);
                float frac = q - index;
                float low = table[index];
                float y = low + frac * (table[index + 1] - low);
                int baseIndex = PaperCurveBase(channel);
                return (y - Cfg(baseIndex)) / CurveRange(baseIndex);
            }

            private float[] BuildPaperCurveTable(int channel)
            {
                // paper_curve_table: kCurveSamples 2048 over -8 .. 8 log exposure.
                int baseIndex = PaperCurveBase(channel);
                var table = new float[2048];
                for (int i = 0; i < table.Length; i++)
                {
                    table[i] = CurveDensity(baseIndex, -8f + 16f * (i / 2047f));
                }
                return table;
            }

            private void PrintFinish(ref float r, ref float g, ref float b)
            {
                int baseIndex = FotufilmConfigLayout.PrintFinish;
                float s0 = Cfg(baseIndex);
                float s1 = Cfg(baseIndex + 1);
                float s2 = Cfg(baseIndex + 2);
                float s3 = Cfg(baseIndex + 3);
                float s4 = Cfg(baseIndex + 4);
                float s5 = Cfg(baseIndex + 5);
                float s6 = Cfg(baseIndex + 6);
                if (s0 == 0f && s1 == 0f && s2 == 0f && s3 == 0f && s4 == 0f && s5 == 0f && s6 == 0f)
                {
                    return;
                }
                float fr = r * (1f + s0);
                float fg = g * (1f + s1);
                float fb = b * (1f + s2);
                float luminance = P3LumaR * fr + P3LumaG * fg + P3LumaB * fb;
                float stops = MathF.Log(MathF.Max(luminance, 1e-6f) * (1f / 0.18f)) * (1f / Ln2);
                float moved = s3 * 0.75f * FinishEase(stops * (1f / 3f))
                    + s4 * 0.75f * FinishEase(-stops * (1f / 4f));
                float tone = luminance > 1e-6f ? MathF.Exp(moved * Ln2) : 1f;
                float r1 = fr * tone;
                float g1 = fg * tone;
                float b1 = fb * tone;
                float luma = P3LumaR * r1 + P3LumaG * g1 + P3LumaB * b1;
                float peak = MathF.Max(r1, MathF.Max(g1, b1));
                float colourfulness = (peak - MathF.Min(r1, MathF.Min(g1, b1))) / MathF.Max(peak, 1e-6f);
                float chroma = (1f + s5) * (1f + s6 * (1f - colourfulness));
                r = luma + chroma * (r1 - luma);
                g = luma + chroma * (g1 - luma);
                b = luma + chroma * (b1 - luma);
            }

            private static float FinishEase(float t)
            {
                float x = Math.Clamp(t, 0f, 1f);
                return x * x * (3f - 2f * x);
            }

            // ---- Color grade (and the no-film print) --------------------------------------

            private float ColorGrade(int channel, float value)
            {
                float lift = Cfg(FotufilmConfigLayout.GradeLift + channel);
                float gain = Cfg(FotufilmConfigLayout.GradeGain + channel);
                float inverseGamma = Cfg(FotufilmConfigLayout.GradeInvGamma + channel);
                bool encoded = Cfg(FotufilmConfigLayout.GradeSpace) != 0f;
                float working = encoded ? SrgbEncodeExtended(value) : value;
                float lifted = working * (gain - lift) + lift;
                float graded = inverseGamma == 1f ? lifted : MathF.Pow(MathF.Max(lifted, 0f), inverseGamma);
                return encoded ? SrgbDecodeExtended(graded) : graded;
            }

            private float PlainPrint(float sceneR, float sceneG, float sceneB, int channel)
            {
                float gain = Cfg(FotufilmConfigLayout.ExposureGain);
                float r = sceneR * gain;
                float g = sceneG * gain;
                float b = sceneB * gain;
                float row = channel == 0
                    ? 1.343578253f * r + -0.282179671f * g + -0.061398582f * b
                    : (channel == 1
                        ? -0.065297453f * r + 1.075787916f * g + -0.010490463f * b
                        : 0.002821787f * r + -0.019598495f * g + 1.016776707f * b);
                return ColorGrade(channel, row);
            }

            private static float SrgbEncodeExtended(float lin)
            {
                float curve = 1.055f * MathF.Pow(MathF.Max(lin, 0.0031308f), 1f / 2.4f) - 0.055f;
                if (lin <= 0.0031308f) return lin * 12.92f;
                if (lin >= 1f) return 1f + (lin - 1f) * (1.055f / 2.4f);
                return curve;
            }

            private static float SrgbDecodeExtended(float coded)
            {
                float curve = MathF.Pow(MathF.Max((coded + 0.055f) / 1.055f, 0f), 2.4f);
                if (coded <= 0.04045f) return coded / 12.92f;
                if (coded >= 1f) return 1f + (coded - 1f) / (1.055f / 2.4f);
                return curve;
            }
        }

        // ---- Cube sampling ---------------------------------------------------------------

        /// <summary>Tetrahedral `lut_sample`, value `((z * 33 + y) * 33 + x) * 4 + channel`.</summary>
        internal static void SampleCube(
            ReadOnlySpan<float> cube, float px, float py, float pz,
            out float r, out float g, out float b, out float a)
        {
            float qx = Math.Clamp(px, 0f, 1f) * 32f;
            float qy = Math.Clamp(py, 0f, 1f) * 32f;
            float qz = Math.Clamp(pz, 0f, 1f) * 32f;
            int x0 = Math.Min((int)qx, 31);
            int y0 = Math.Min((int)qy, 31);
            int z0 = Math.Min((int)qz, 31);
            float fx = qx - x0;
            float fy = qy - y0;
            float fz = qz - z0;
            float largest = MathF.Max(fx, MathF.Max(fy, fz));
            float smallest = MathF.Min(fx, MathF.Min(fy, fz));
            float middle = MathF.Max(MathF.Min(fx, fy), MathF.Min(MathF.Max(fx, fy), fz));
            bool xLargest = fx >= fy && fx >= fz;
            bool yLargest = !xLargest && fy >= fz;
            bool xSmallest = fx <= fy && fx <= fz;
            bool ySmallest = !xSmallest && fy <= fz;
            int ax = xLargest ? 1 : 0;
            int ay = yLargest ? 1 : 0;
            int az = !xLargest && !yLargest ? 1 : 0;
            int bx = xSmallest ? 0 : 1;
            int by = ySmallest ? 0 : 1;
            int bz = !xSmallest && !ySmallest ? 0 : 1;

            Texel(cube, x0, y0, z0, out float r0, out float g0, out float b0, out float a0);
            Texel(cube, x0 + ax, y0 + ay, z0 + az, out float r1, out float g1, out float b1, out float a1);
            Texel(cube, x0 + bx, y0 + by, z0 + bz, out float r2, out float g2, out float b2, out float a2);
            Texel(cube, x0 + 1, y0 + 1, z0 + 1, out float r3, out float g3, out float b3, out float a3);
            r = r0 + largest * (r1 - r0) + middle * (r2 - r1) + smallest * (r3 - r2);
            g = g0 + largest * (g1 - g0) + middle * (g2 - g1) + smallest * (g3 - g2);
            b = b0 + largest * (b1 - b0) + middle * (b2 - b1) + smallest * (b3 - b2);
            a = a0 + largest * (a1 - a0) + middle * (a2 - a1) + smallest * (a3 - a2);
        }

        private static void Texel(
            ReadOnlySpan<float> cube, int x, int y, int z,
            out float r, out float g, out float b, out float a)
        {
            int at = ((z * CubeDimension + y) * CubeDimension + x) * 4;
            r = cube[at];
            g = cube[at + 1];
            b = cube[at + 2];
            a = cube[at + 3];
        }

        private static float Log10(float value) => MathF.Log(value) / Ln10;
    }
}