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
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using SkiaSharp;

namespace Fujify.Services.Camera
{
    public enum CameraGpuLutMode
    {
        Neutral = 0,
        FLog2Flat = 1,
        FLog2Lut = 2,
        StandardLogLut = 3,
        Rec709SrgbLut = 4,
        PrebakedCompositeSrgb = 5
    }

    public sealed class CameraGpuPipelinePayload
    {
        public CameraGpuLutMode Mode { get; init; }
        public int LutSize { get; init; }
        // Native .cube layout ((b * N + g) * N + r) * 3 floats in [0..1]
        public float[]? LutDataRgb { get; init; }
        public string LutCacheKey { get; init; } = "";
        public float[] WbMatrix3x3 { get; init; } = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];
        public float ExposureGain { get; init; } = 1f;
        public float AcrosR { get; init; } = 1f;
        public float AcrosG { get; init; } = 1f;
        public float AcrosB { get; init; } = 1f;
        public float DrK { get; init; }
        public float LutBlend { get; init; } = 1f;
        public float ContrastSlope { get; init; } = 1f;
        public float Contrast { get; init; }
        public float Shadows { get; init; }
        public float Highlights { get; init; }
        public float Blacks { get; init; }
        public float Whites { get; init; }
        public float SatMult { get; init; } = 1f;
        public float VibAmt { get; init; }
        public float BleachBypass { get; init; }
        public float Fade { get; init; }
        public bool UseDirectLinearInput { get; init; }
        public OpticalShaderParams Optical { get; init; }
        // Optional 257*4 RGBA bytes: R=CurveRed, G=CurveGreen, B=CurveBlue, A=CurveRgb
        public byte[]? Curve1DRgba { get; init; }
        // Engine LUT live-preview look (Fotufilm and Spektrafilm): a display-sRGB
        // cube in native .cube order ((b * n + g) * n + r) * 3. When the engine is
        // one of those the viewfinder replaces the Fujifier 33^3 push with this
        // cube and skips the Fuji tone/display stages; the optical fields above
        // stay zero. A null size/cube keeps the Fujifier preview.
        public RenderingEngine RenderingEngine { get; init; }
        public int EngineLutSize { get; init; }
        public float[]? EngineLutDataRgb { get; init; }
    }

    /// <summary>
    /// High-speed 33x33x33 composite 3D LUT baker &amp; tetrahedral pixel processor for
    /// real-time mobile viewfinder preview (30 FPS) and full-resolution recipe JPEG development.
    /// Evaluates official GFX ETERNA 55 .cube LUTs when installed (with faithful stylized fallback profiles otherwise),
    /// plus WB/Tint, Fuji R/B Shift, Contrast, Highlights/Shadows, Saturation, Tone Curves, Clarity, and Grain.
    /// </summary>
    public sealed class RealTimeFilmPreviewRenderer
    {
        public const int CubeSize = 33;
        private readonly OfficialLutService _lutService;
        private readonly object _bakeLock = new();
        private readonly Dictionary<string, float[]> _convertedFLog2LutCache = new(StringComparer.Ordinal);
        private readonly object _softLightScratchLock = new();
        private float[]? _softLightBlurH;
        private float[]? _softLightBlurV;
        private float[] _compositeCube;
        private RawEditParameters _bakedParams = new();
        private CameraGpuPipelinePayload _gpuPayload = new();
        public bool UseDirectLinearSensorInput { get; set; }

        /// <summary>Test hook: runs after a bake publishes its cube (used to interleave a live
        /// preview bake between a capture's snapshot bake and its apply step).</summary>
        internal static Action<RealTimeFilmPreviewRenderer>? OnCompositeCubePublishedForTests { get; set; }

        public RealTimeFilmPreviewRenderer(OfficialLutService? lutService = null)
        {
            _lutService = lutService ?? new OfficialLutService();
            _compositeCube = new float[CubeSize * CubeSize * CubeSize * 3];
            RebuildCompositeLut(new RawEditParameters());
        }

        public void RebuildCompositeLut(RawEditParameters parameters)
        {
            var p = parameters.Clone();
            LutCube3D? officialLut = null;
            bool isCustomLut = p.FilmProfile == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(p.CustomLutId);
            CustomLutInputSpace customSpace = CustomLutInputSpace.StandardLog;
            if (isCustomLut)
            {
                var spec = _lutService.TryGetCustomLutSpec(p.CustomLutId);
                if (spec != null)
                {
                    try
                    {
                        officialLut = _lutService.LoadCustomLut(spec.Id);
                        customSpace = spec.InputSpace;
                    }
                    catch { officialLut = null; }
                }
            }
            else if (p.FilmProfile != FilmProfileId.Neutral && p.FilmProfile != FilmProfileId.FLog2Flat)
            {
                officialLut = _lutService.ResolveLutFilePath(p.FilmProfile) != null
                    ? _lutService.LoadLut(p.FilmProfile)
                    : null;
            }

            const int n = CubeSize;
            float[] cube = new float[n * n * n * 3];

            var (targetK, targetTint) = WhiteBalanceMath.PresetToTemperatureAndTint(
                p.WhiteBalance, 5500f, 0f, p.TemperatureKelvin, p.Tint);
            if (p.WbShiftRed != 0 || p.WbShiftBlue != 0)
            {
                targetK = Math.Clamp(targetK - p.WbShiftBlue * 150f + p.WbShiftRed * 75f, 2000f, 10000f);
                targetTint = Math.Clamp(targetTint + p.WbShiftRed * 3.5f - p.WbShiftBlue * 1.0f, -100f, 100f);
            }
            float[] wbMat = WhiteBalanceMath.BuildAdaptationMatrix(5500f, 0f, targetK, targetTint);

            float exposureGain = MathF.Pow(2f, p.ExposureEv);
            float contrastSlope = 1f + (p.Contrast / 100f) * 0.55f;
            float lutBlend = Math.Clamp(p.LutStrength / 100f, 0f, 1f);
            int dr = (int)p.EffectiveDynamicRange;
            float drK = dr is 200 or 400
                ? ((dr / 100f) - 1f) / (((dr / 100f) - 0.18f) * (1f - 0.18f))
                : 0f;
            float satMult = MathF.Max(0f, 1f + p.Saturation / 100f);
            float vibAmt = p.Vibrance / 100f;

            // Display-domain pointwise batch (contrast sigmoid, grading, LCH/skin).
            // Guards keep every neutral setting an exact no-op inside the 33^3 bake.
            bool hasContrast = MathF.Abs(p.Contrast) > 0.05f;
            float contrastSigmoidSlope = 1f + Math.Clamp(p.Contrast, -100f, 100f) / 200f;
            bool hasToneSliders = MathF.Abs(p.Whites) > 0.05f || MathF.Abs(p.Blacks) > 0.05f;
            var gradingParams = new CameraDisplayOperators.GradingParams(p.ColorGrading);
            var lchParams = new CameraDisplayOperators.LchParams(p.ColorMixer, p.SkinAdjustment);

            float afR = 1f, afG = 1f, afB = 1f;
            if (p.FilmProfile == FilmProfileId.Acros && p.MonoFilter != MonoColorFilter.None)
            {
                (afR, afG, afB) = p.MonoFilter switch
                {
                    MonoColorFilter.Red => (1.50f, 0.80f, 0.40f),
                    MonoColorFilter.Yellow => (1.20f, 1.10f, 0.50f),
                    MonoColorFilter.Green => (0.70f, 1.25f, 0.70f),
                    _ => (1f, 1f, 1f)
                };
            }

            float[]? curveRgb = p.HasAnyCurveModifications ? BuildCurve1D(p.CurveRgb) : null;
            float[]? curveR = p.HasAnyCurveModifications ? BuildCurve1D(p.CurveRed) : null;
            float[]? curveG = p.HasAnyCurveModifications ? BuildCurve1D(p.CurveGreen) : null;
            float[]? curveB = p.HasAnyCurveModifications ? BuildCurve1D(p.CurveBlue) : null;

            for (int rIdx = 0; rIdx < n; rIdx++)
            {
                float sR = rIdx / (float)(n - 1);
                float linR0 = FLog2ColorPipeline.SrgbToLinearChannel(sR);

                for (int gIdx = 0; gIdx < n; gIdx++)
                {
                    float sG = gIdx / (float)(n - 1);
                    float linG0 = FLog2ColorPipeline.SrgbToLinearChannel(sG);

                    for (int bIdx = 0; bIdx < n; bIdx++)
                    {
                        float sB = bIdx / (float)(n - 1);
                        float linB0 = FLog2ColorPipeline.SrgbToLinearChannel(sB);

                        // 1. WB + Exposure + ACROS filter in linear space
                        float r = (wbMat[0] * linR0 + wbMat[1] * linG0 + wbMat[2] * linB0) * exposureGain * afR;
                        float g = (wbMat[3] * linR0 + wbMat[4] * linG0 + wbMat[5] * linB0) * exposureGain * afG;
                        float b = (wbMat[6] * linR0 + wbMat[7] * linG0 + wbMat[8] * linB0) * exposureGain * afB;

                        // 2. Dynamic Range compression in linear highlight range
                        if (drK > 0f)
                        {
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            if (lum > 0.18f)
                            {
                                float ex = lum - 0.18f;
                                float targetLum = 0.18f + ex / (1f + drK * ex);
                                float s = targetLum / lum;
                                r *= s;
                                g *= s;
                                b *= s;
                            }
                        }

                        // 3. Film Simulation (Official 65-grid LUT if available, else crisp stylized fallback)
                        float outR, outG, outB;
                        if (p.FilmProfile == FilmProfileId.Neutral)
                        {
                            outR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                            outG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                            outB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                        }
                        else if (p.FilmProfile == FilmProfileId.FLog2Flat)
                        {
                            float sr = UseDirectLinearSensorInput ? r : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(r);
                            float sg = UseDirectLinearSensorInput ? g : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(g);
                            float sb = UseDirectLinearSensorInput ? b : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(b);
                            FLog2ColorPipeline.LinearSrgbToFGamut(sr, sg, sb, out float fgR, out float fgG, out float fgB);
                            outR = Math.Clamp(FLog2ColorPipeline.EncodeFLog2(fgR), 0f, 1f);
                            outG = Math.Clamp(FLog2ColorPipeline.EncodeFLog2(fgG), 0f, 1f);
                            outB = Math.Clamp(FLog2ColorPipeline.EncodeFLog2(fgB), 0f, 1f);
                        }
                        else if (officialLut != null)
                        {
                            if (isCustomLut && customSpace == CustomLutInputSpace.Rec709Srgb)
                            {
                                float sBaseR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                float sBaseG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                float sBaseB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                FLog2ColorPipeline.SampleTetrahedral(officialLut, sBaseR, sBaseG, sBaseB, out outR, out outG, out outB);
                                if (lutBlend < 0.999f)
                                {
                                    outR = sBaseR + lutBlend * (outR - sBaseR);
                                    outG = sBaseG + lutBlend * (outG - sBaseG);
                                    outB = sBaseB + lutBlend * (outB - sBaseB);
                                }
                            }
                            else if (isCustomLut && customSpace == CustomLutInputSpace.StandardLog)
                            {
                                // Other / third-party log LUTs: linear sensor -> Standard Log -> LUT
                                float sr = UseDirectLinearSensorInput ? r : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(r);
                                float sg = UseDirectLinearSensorInput ? g : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(g);
                                float sb = UseDirectLinearSensorInput ? b : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(b);
                                float logR = FLog2ColorPipeline.EncodeStandardLog(sr);
                                float logG = FLog2ColorPipeline.EncodeStandardLog(sg);
                                float logB = FLog2ColorPipeline.EncodeStandardLog(sb);
                                FLog2ColorPipeline.SampleTetrahedral(officialLut, logR, logG, logB, out outR, out outG, out outB);
                                if (lutBlend < 0.999f)
                                {
                                    float nR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                    float nG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                    float nB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                    outR = nR + lutBlend * (outR - nR);
                                    outG = nG + lutBlend * (outG - nG);
                                    outB = nB + lutBlend * (outB - nB);
                                }
                            }
                            else
                            {
                                // Fujifilm official LUTs & F-Log2 custom LUTs: linear sensor -> F-Gamut -> F-Log2 -> LUT -> Gamma 2.2 -> sRGB
                                float sr = UseDirectLinearSensorInput ? r : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(r);
                                float sg = UseDirectLinearSensorInput ? g : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(g);
                                float sb = UseDirectLinearSensorInput ? b : FLog2ColorPipeline.ExpandDisplayLinearToSceneLinear(b);
                                FLog2ColorPipeline.LinearSrgbToFGamut(sr, sg, sb, out float fgR, out float fgG, out float fgB);
                                float logR = FLog2ColorPipeline.EncodeFLog2(fgR);
                                float logG = FLog2ColorPipeline.EncodeFLog2(fgG);
                                float logB = FLog2ColorPipeline.EncodeFLog2(fgB);
                                FLog2ColorPipeline.ApplyOfficialLutFromFLog2(officialLut, logR, logG, logB, out outR, out outG, out outB);

                                if (lutBlend < 0.999f)
                                {
                                    float nR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                    float nG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                    float nB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                    outR = nR + lutBlend * (outR - nR);
                                    outG = nG + lutBlend * (outG - nG);
                                    outB = nB + lutBlend * (outB - nB);
                                }
                            }
                        }
                        else
                        {
                            float baseR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                            float baseG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                            float baseB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                            ApplyFallbackFilmStyle(p.FilmProfile, baseR, baseG, baseB, out float stR, out float stG, out float stB);
                            outR = baseR + lutBlend * (stR - baseR);
                            outG = baseG + lutBlend * (stG - baseG);
                            outB = baseB + lutBlend * (stB - baseB);
                        }

                        // 4. Display contrast sigmoid, then the pointwise White/Black trims.
                        // Highlights/Shadows are spatial and run after the cube.
                        if (hasContrast)
                        {
                            outR = CameraDisplayOperators.ApplyContrastSigmoid(outR, contrastSigmoidSlope);
                            outG = CameraDisplayOperators.ApplyContrastSigmoid(outG, contrastSigmoidSlope);
                            outB = CameraDisplayOperators.ApplyContrastSigmoid(outB, contrastSigmoidSlope);
                        }
                        if (hasToneSliders)
                        {
                            float dLum = 0.2126f * outR + 0.7152f * outG + 0.0722f * outB;
                            if (dLum > 1e-5f)
                            {
                                float tLum = dLum;
                                // Highlights/Shadows are the spatial local-Laplacian
                                // stage after the cube (they cannot be baked into a 3D
                                // LUT). Only Whites/Blacks stay pointwise here.
                                if (MathF.Abs(p.Blacks) > 0.05f)
                                {
                                    float wB = MathF.Pow(1f - tLum, 3f);
                                    tLum = Math.Clamp(tLum + (p.Blacks / 100f) * 0.20f * wB, 0f, 1f);
                                }
                                if (MathF.Abs(p.Whites) > 0.05f)
                                {
                                    float wW = MathF.Pow(tLum, 3f);
                                    tLum = Math.Clamp(tLum + (p.Whites / 100f) * 0.22f * wW, 0f, 1f);
                                }
                                float sc = tLum / dLum;
                                outR = Math.Clamp(outR * sc, 0f, 1f);
                                outG = Math.Clamp(outG * sc, 0f, 1f);
                                outB = Math.Clamp(outB * sc, 0f, 1f);
                            }
                        }

                        if (curveRgb != null)
                        {
                            outR = SampleCurve1D(curveRgb, SampleCurve1D(curveR!, outR));
                            outG = SampleCurve1D(curveRgb, SampleCurve1D(curveG!, outG));
                            outB = SampleCurve1D(curveRgb, SampleCurve1D(curveB!, outB));
                        }

                        // 5. Saturation & Vibrance
                        if (MathF.Abs(p.Saturation) > 0.05f || MathF.Abs(vibAmt) > 0.005f)
                        {
                            float lum = 0.2126f * outR + 0.7152f * outG + 0.0722f * outB;
                            float effSat = satMult;
                            if (MathF.Abs(vibAmt) > 0.005f)
                            {
                                float hi = MathF.Max(outR, MathF.Max(outG, outB));
                                float lo = MathF.Min(outR, MathF.Min(outG, outB));
                                float curSat = hi > 1e-5f ? (hi - lo) / hi : 0f;
                                effSat += vibAmt * (1f - curSat);
                            }
                            effSat = MathF.Max(0f, effSat);
                            outR = Math.Clamp(lum + (outR - lum) * effSat, 0f, 1f);
                            outG = Math.Clamp(lum + (outG - lum) * effSat, 0f, 1f);
                            outB = Math.Clamp(lum + (outB - lum) * effSat, 0f, 1f);
                        }

                        // 6. LCH color mixer + skin band, then three-way color grading (display sRGB)
                        if (lchParams.IsActive)
                        {
                            CameraDisplayOperators.ApplyLchColorMixer(ref outR, ref outG, ref outB, in lchParams);
                        }
                        if (gradingParams.IsActive)
                        {
                            CameraDisplayOperators.ApplyThreeWayColorGrading(ref outR, ref outG, ref outB, in gradingParams);
                        }

                        // 7. Optical Film Emulation: Bleach Bypass + Matte Fade
                        if (p.BleachBypass > 0.1f)
                        {
                            float bb = Math.Clamp(p.BleachBypass / 100f, 0f, 1f);
                            float bbLum = 0.2126f * outR + 0.7152f * outG + 0.0722f * outB;
                            float bbContrast = bbLum * bbLum * (3f - 2f * bbLum);
                            float monoR = Math.Clamp(bbLum + (bbContrast - bbLum) * 0.65f, 0f, 1f);
                            float desatR = outR + (monoR - outR) * 0.62f;
                            float desatG = outG + (monoR - outG) * 0.62f;
                            float desatB = outB + (monoR - outB) * 0.62f;
                            outR = outR + bb * (desatR - outR);
                            outG = outG + bb * (desatG - outG);
                            outB = outB + bb * (desatB - outB);
                        }
                        if (p.Fade > 0.1f)
                        {
                            float fadeAmt = Math.Clamp(p.Fade / 100f, 0f, 1f);
                            float blackLift = fadeAmt * 0.11f;
                            float whiteCompress = 1f - fadeAmt * 0.06f;
                            outR = Math.Clamp(blackLift + outR * (whiteCompress - blackLift), 0f, 1f);
                            outG = Math.Clamp(blackLift + outG * (whiteCompress - blackLift), 0f, 1f);
                            outB = Math.Clamp(blackLift + outB * (whiteCompress - blackLift), 0f, 1f);
                        }

                        int idx = ((rIdx * n + gIdx) * n + bIdx) * 3;
                        cube[idx] = Math.Clamp(outR, 0f, 1f);
                        cube[idx + 1] = Math.Clamp(outG, 0f, 1f);
                        cube[idx + 2] = Math.Clamp(outB, 0f, 1f);
                    }
                }
            }

            var payload = BuildGpuPipelinePayload(
                p, officialLut, isCustomLut, customSpace, wbMat, exposureGain,
                afR, afG, afB, drK, lutBlend, contrastSlope, satMult, vibAmt,
                curveRgb, curveR, curveG, curveB, cube);

            lock (_bakeLock)
            {
                _compositeCube = cube;
                _bakedParams = p;
                _gpuPayload = payload;
            }

            OnCompositeCubePublishedForTests?.Invoke(this);
        }

        public CameraGpuPipelinePayload GetGpuPipelinePayload()
        {
            lock (_bakeLock)
            {
                return _gpuPayload;
            }
        }

        private CameraGpuPipelinePayload BuildGpuPipelinePayload(
            RawEditParameters p,
            LutCube3D? officialLut,
            bool isCustomLut,
            CustomLutInputSpace customSpace,
            float[] wbMat,
            float exposureGain,
            float afR,
            float afG,
            float afB,
            float drK,
            float lutBlend,
            float contrastSlope,
            float satMult,
            float vibAmt,
            float[]? curveRgb,
            float[]? curveR,
            float[]? curveG,
            float[]? curveB,
            float[] compositeCube)
        {
            float grain = p.Grain switch
            {
                EffectStrength.Strong => 0.85f,
                EffectStrength.Weak => 0.45f,
                _ => Math.Clamp(p.GrainAmount / 100f, 0f, 1f)
            };
            var optical = new OpticalShaderParams(
                Math.Clamp(p.BleachBypass / 100f, 0f, 1f),
                Math.Clamp(p.HighlightDiffusion / 100f, 0f, 1f),
                Math.Clamp(p.Halation / 100f, 0f, 1f),
                Math.Clamp(p.Fade / 100f, 0f, 1f),
                grain,
                Math.Clamp(p.Flash / 100f, 0f, 1f),
                Math.Clamp(p.SrgbSharpness / 100f, -1f, 1f),
                Math.Clamp(p.SoftLight / 100f, 0f, 1f));

            byte[]? curveBytes = null;
            if (curveRgb != null && curveR != null && curveG != null && curveB != null)
            {
                curveBytes = new byte[257 * 4];
                for (int i = 0; i < 257; i++)
                {
                    int o = i * 4;
                    curveBytes[o] = (byte)Math.Clamp((int)(curveR[i] * 255f + 0.5f), 0, 255);
                    curveBytes[o + 1] = (byte)Math.Clamp((int)(curveG[i] * 255f + 0.5f), 0, 255);
                    curveBytes[o + 2] = (byte)Math.Clamp((int)(curveB[i] * 255f + 0.5f), 0, 255);
                    curveBytes[o + 3] = (byte)Math.Clamp((int)(curveRgb[i] * 255f + 0.5f), 0, 255);
                }
            }

            CameraGpuLutMode mode;
            int lutSize = 0;
            float[]? lutData = null;
            string cacheKey;

            if (p.FilmProfile == FilmProfileId.Neutral)
            {
                mode = CameraGpuLutMode.Neutral;
                cacheKey = "neutral";
            }
            else if (p.FilmProfile == FilmProfileId.FLog2Flat)
            {
                mode = CameraGpuLutMode.FLog2Flat;
                cacheKey = "flog2flat";
            }
            else if (officialLut != null)
            {
                lutSize = officialLut.Size;
                if (isCustomLut && customSpace == CustomLutInputSpace.Rec709Srgb)
                {
                    mode = CameraGpuLutMode.Rec709SrgbLut;
                    lutData = officialLut.Data;
                    cacheKey = $"custom_srgb:{p.CustomLutId}";
                }
                else if (isCustomLut && customSpace == CustomLutInputSpace.StandardLog)
                {
                    mode = CameraGpuLutMode.StandardLogLut;
                    lutData = officialLut.Data;
                    cacheKey = $"custom_stdlog:{p.CustomLutId}";
                }
                else
                {
                    mode = CameraGpuLutMode.FLog2Lut;
                    cacheKey = isCustomLut ? $"custom_flog2:{p.CustomLutId}" : $"official:{p.FilmProfile}";
                    lutData = GetOrConvertFLog2DisplayLut(cacheKey, officialLut);
                }
            }
            else
            {
                // Official .cube files not installed -> preserve stylized fallback via prebaked cube
                mode = CameraGpuLutMode.PrebakedCompositeSrgb;
                lutSize = CubeSize;
                lutData = ReorderRgbCubeToBgrFastest(compositeCube, CubeSize);
                cacheKey = $"fallback:{p.GetHashCode()}";
            }

            return new CameraGpuPipelinePayload
            {
                Mode = mode,
                LutSize = lutSize,
                LutDataRgb = lutData,
                LutCacheKey = cacheKey,
                WbMatrix3x3 = wbMat,
                ExposureGain = exposureGain,
                AcrosR = afR,
                AcrosG = afG,
                AcrosB = afB,
                DrK = drK,
                LutBlend = lutBlend,
                ContrastSlope = contrastSlope,
                Contrast = p.Contrast,
                Shadows = p.Shadows,
                Highlights = p.Highlights,
                Blacks = p.Blacks,
                Whites = p.Whites,
                SatMult = satMult,
                VibAmt = vibAmt,
                BleachBypass = Math.Clamp(p.BleachBypass / 100f, 0f, 1f),
                Fade = Math.Clamp(p.Fade / 100f, 0f, 1f),
                UseDirectLinearInput = UseDirectLinearSensorInput,
                Optical = optical,
                Curve1DRgba = curveBytes
            };
        }

        private float[] GetOrConvertFLog2DisplayLut(string key, LutCube3D lut)
        {
            lock (_convertedFLog2LutCache)
            {
                if (_convertedFLog2LutCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }
            }

            int len = lut.Data.Length;
            float[] converted = new float[len];
            for (int i = 0; i < len; i++)
            {
                converted[i] = FLog2ColorPipeline.LutOutputGamma22ToSrgb(lut.Data[i]);
            }

            lock (_convertedFLog2LutCache)
            {
                _convertedFLog2LutCache[key] = converted;
            }
            return converted;
        }

        private static float[] ReorderRgbCubeToBgrFastest(float[] srcRgbCube, int n)
        {
            float[] dst = new float[n * n * n * 3];
            for (int b = 0; b < n; b++)
            {
                for (int g = 0; g < n; g++)
                {
                    for (int r = 0; r < n; r++)
                    {
                        int srcIdx = ((r * n + g) * n + b) * 3;
                        int dstIdx = ((b * n + g) * n + r) * 3;
                        dst[dstIdx] = srcRgbCube[srcIdx];
                        dst[dstIdx + 1] = srcRgbCube[srcIdx + 1];
                        dst[dstIdx + 2] = srcRgbCube[srcIdx + 2];
                    }
                }
            }
            return dst;
        }

        public float[] GetCompositeCubeCopy()
        {
            lock (_bakeLock)
            {
                return (float[])_compositeCube.Clone();
            }
        }

        public OpticalShaderParams GetOpticalShaderParams()
        {
            lock (_bakeLock)
            {
                float grain = _bakedParams.Grain switch
                {
                    EffectStrength.Strong => 0.85f,
                    EffectStrength.Weak => 0.45f,
                    _ => Math.Clamp(_bakedParams.GrainAmount / 100f, 0f, 1f)
                };
                return new OpticalShaderParams(
                    Math.Clamp(_bakedParams.BleachBypass / 100f, 0f, 1f),
                    Math.Clamp(_bakedParams.HighlightDiffusion / 100f, 0f, 1f),
                    Math.Clamp(_bakedParams.Halation / 100f, 0f, 1f),
                    Math.Clamp(_bakedParams.Fade / 100f, 0f, 1f),
                    grain,
                    Math.Clamp(_bakedParams.Flash / 100f, 0f, 1f),
                    Math.Clamp(_bakedParams.SrgbSharpness / 100f, -1f, 1f),
                    Math.Clamp(_bakedParams.SoftLight / 100f, 0f, 1f));
            }
        }

        public void ApplyToPreviewBgra(byte[] srcBgra, int width, int height, byte[] dstBgra, int[]? lumaHistogram256 = null, bool dither = false)
        {
            if (width <= 0 || height <= 0 || srcBgra.Length < width * height * 4 || dstBgra.Length < width * height * 4)
            {
                return;
            }

            float[] cube;
            float flashAmount;
            float sharpAmount;
            float softLightAmount;
            float highlights;
            float shadows;
            lock (_bakeLock)
            {
                cube = _compositeCube;
                flashAmount = Math.Clamp(_bakedParams.Flash, 0f, 100f) / 100f;
                sharpAmount = Math.Clamp(_bakedParams.SrgbSharpness, -100f, 100f) / 100f;
                softLightAmount = Math.Clamp(_bakedParams.SoftLight, 0f, 100f) / 100f;
                highlights = _bakedParams.Highlights;
                shadows = _bakedParams.Shadows;
            }

            bool hasFlash = flashAmount > 0.0005f;
            bool hasSharpness = MathF.Abs(sharpAmount) > 0.0005f;
            bool hasTone = CameraLocalTone.IsActive(highlights, shadows);
            float frameAspect = width / (float)height;

            if (lumaHistogram256 != null)
            {
                Array.Clear(lumaHistogram256, 0, Math.Min(256, lumaHistogram256.Length));
            }

            bool subsampleHist = width * height >= 4096;
            object histLock = new();
            int processorCount = Math.Max(1, Environment.ProcessorCount);
            int chunkRows = Math.Max(16, height / processorCount);
            int numChunks = (height + chunkRows - 1) / chunkRows;

            // Display pipeline order (matches the Android GL viewfinder):
            // cube -> Local Laplacian Highlights/Shadows -> flash -> sharpness.
            float[] frame = ArrayPool<float>.Shared.Rent(width * height * 3);
            try
            {
            Parallel.For(0, height, y =>
            {
                int row = y * width * 4;
                int oRow = y * width * 3;
                for (int x = 0; x < width; x++)
                {
                    int pIdx = row + x * 4;
                    SampleCubeTrilinear(
                        cube,
                        srcBgra[pIdx + 2] * (1f / 255f),
                        srcBgra[pIdx + 1] * (1f / 255f),
                        srcBgra[pIdx] * (1f / 255f),
                        out float cR, out float cG, out float cB);
                    int o = oRow + x * 3;
                    frame[o] = cR;
                    frame[o + 1] = cG;
                    frame[o + 2] = cB;
                }
            });

            if (hasTone)
            {
                CameraLocalTone.ApplyToRgb(frame, width, height, highlights, shadows);
            }

            Parallel.For(0, numChunks, chunk =>
            {
                int yStart = chunk * chunkRows;
                int yEnd = Math.Min(height, yStart + chunkRows);
                int[]? localHist = lumaHistogram256 != null ? new int[256] : null;

                for (int y = yStart; y < yEnd; y++)
                {
                    int row = y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        int pIdx = row + x * 4;
                        int tIdx = (y * width + x) * 3;
                        float oR = frame[tIdx];
                        float oG = frame[tIdx + 1];
                        float oB = frame[tIdx + 2];

                        // Display-space flash then sharpness, after the tone stage.
                        if (hasFlash)
                        {
                            CameraDisplayOperators.ApplyDirectFlash(
                                ref oR, ref oG, ref oB,
                                (x + 0.5f) / width, (y + 0.5f) / height, frameAspect, flashAmount);
                        }
                        if (hasSharpness)
                        {
                            int xm = x > 0 ? x - 1 : 0;
                            int xp = x + 1 < width ? x + 1 : width - 1;
                            int ym = y > 0 ? y - 1 : 0;
                            int yp = y + 1 < height ? y + 1 : height - 1;

                            ReadToneFrameTap(frame, width, height, xp, y, hasFlash, frameAspect, flashAmount, out float eR, out float eG, out float eB);
                            ReadToneFrameTap(frame, width, height, xm, y, hasFlash, frameAspect, flashAmount, out float wR, out float wG, out float wB);
                            ReadToneFrameTap(frame, width, height, x, yp, hasFlash, frameAspect, flashAmount, out float sR, out float sG, out float sB);
                            ReadToneFrameTap(frame, width, height, x, ym, hasFlash, frameAspect, flashAmount, out float nR, out float nG, out float nB);
                            float blurR = (eR + wR + sR + nR) * 0.25f;
                            float blurG = (eG + wG + sG + nG) * 0.25f;
                            float blurB = (eB + wB + sB + nB) * 0.25f;
                            CameraDisplayOperators.ApplySrgbSharpness(
                                ref oR, ref oG, ref oB, blurR, blurG, blurB, sharpAmount);
                        }

                        byte bR, bG, bB;
                        if (dither)
                        {
                            float threshold = CameraPreviewDither.Threshold(x, height - 1 - y);
                            bR = CameraPreviewDither.Quantize(oR, threshold);
                            bG = CameraPreviewDither.Quantize(oG, threshold);
                            bB = CameraPreviewDither.Quantize(oB, threshold);
                        }
                        else
                        {
                            bR = (byte)Math.Clamp((int)(oR * 255f + 0.5f), 0, 255);
                            bG = (byte)Math.Clamp((int)(oG * 255f + 0.5f), 0, 255);
                            bB = (byte)Math.Clamp((int)(oB * 255f + 0.5f), 0, 255);
                        }

                        dstBgra[pIdx] = bB;
                        dstBgra[pIdx + 1] = bG;
                        dstBgra[pIdx + 2] = bR;
                        dstBgra[pIdx + 3] = 255;

                        if (localHist != null && (!subsampleHist || ((x & 3) == 0 && (y & 3) == 0)))
                        {
                            int lum = (int)(0.2126f * bR + 0.7152f * bG + 0.0722f * bB + 0.5f);
                            localHist[Math.Clamp(lum, 0, 255)]++;
                        }
                    }
                }

                if (localHist != null && lumaHistogram256 != null)
                {
                    lock (histLock)
                    {
                        for (int i = 0; i < 256; i++)
                        {
                            lumaHistogram256[i] += localHist[i];
                        }
                    }
                }
            });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(frame);
            }

            if (softLightAmount >= CameraDisplayOperators.SoftLightMinStrength)
            {
                ApplySoftLightDiffusionBgra(dstBgra, width, height, softLightAmount, dither);
            }
        }

        // Soft-light diffusion display stage: blur a reduced-resolution copy of the
        // finished frame (fixed working long edge) and screen-blend it back. It runs
        // after the cube bake, direct flash and sRGB sharpness; the HDF/halation and
        // grain stages of the capture export stay after it, matching the GL order.
        // amount is SoftLight/100 in [0..1]; below SoftLightMinStrength it is skipped.
        private void ApplySoftLightDiffusionBgra(byte[] bgra, int width, int height, float amount, bool dither)
        {
            var (workingW, workingH) = CameraDisplayOperators.SoftLightWorkingSize(width, height);
            int stride = workingW * 3;
            int planeLength = stride * workingH;

            lock (_softLightScratchLock)
            {
                if (_softLightBlurH == null || _softLightBlurH.Length < planeLength)
                {
                    _softLightBlurH = new float[planeLength];
                    _softLightBlurV = new float[planeLength];
                }
                float[] blurH = _softLightBlurH;
                float[] blurV = _softLightBlurV!;

                float[] offsets = CameraDisplayOperators.SoftLightBlurOffsets;
                float[] weights = CameraDisplayOperators.SoftLightBlurWeights;
                float centerWeight = CameraDisplayOperators.SoftLightBlurCenterWeight;

                // Horizontal pass: 9-tap Gaussian over the full-resolution frame at
                // the working grid (GL renders a working-sized target while sampling
                // the full frame with linear filtering).
                Parallel.For(0, workingH, dy =>
                {
                    float v = (dy + 0.5f) / workingH;
                    int row = dy * stride;
                    for (int dx = 0; dx < workingW; dx++)
                    {
                        float u = (dx + 0.5f) / workingW;
                        SampleBgraBilinear(bgra, width, height, u, v, out float r, out float g, out float b);
                        float sumR = r * centerWeight;
                        float sumG = g * centerWeight;
                        float sumB = b * centerWeight;
                        for (int tap = 0; tap < offsets.Length; tap++)
                        {
                            float offset = offsets[tap] * CameraDisplayOperators.SoftLightHorizontalSpread / workingW;
                            float weight = weights[tap];
                            SampleBgraBilinear(bgra, width, height, u + offset, v, out r, out g, out b);
                            sumR += r * weight; sumG += g * weight; sumB += b * weight;
                            SampleBgraBilinear(bgra, width, height, u - offset, v, out r, out g, out b);
                            sumR += r * weight; sumG += g * weight; sumB += b * weight;
                        }
                        int o = row + dx * 3;
                        blurH[o] = sumR;
                        blurH[o + 1] = sumG;
                        blurH[o + 2] = sumB;
                    }
                });

                // Vertical pass over the working grid.
                Parallel.For(0, workingH, dy =>
                {
                    float v = (dy + 0.5f) / workingH;
                    int row = dy * stride;
                    for (int dx = 0; dx < workingW; dx++)
                    {
                        float u = (dx + 0.5f) / workingW;
                        SamplePlaneBilinear(blurH, workingW, workingH, u, v, out float r, out float g, out float b);
                        float sumR = r * centerWeight;
                        float sumG = g * centerWeight;
                        float sumB = b * centerWeight;
                        for (int tap = 0; tap < offsets.Length; tap++)
                        {
                            float offset = offsets[tap] * CameraDisplayOperators.SoftLightVerticalSpread / workingH;
                            float weight = weights[tap];
                            SamplePlaneBilinear(blurH, workingW, workingH, u, v + offset, out r, out g, out b);
                            sumR += r * weight; sumG += g * weight; sumB += b * weight;
                            SamplePlaneBilinear(blurH, workingW, workingH, u, v - offset, out r, out g, out b);
                            sumR += r * weight; sumG += g * weight; sumB += b * weight;
                        }
                        int o = row + dx * 3;
                        blurV[o] = sumR;
                        blurV[o + 1] = sumG;
                        blurV[o + 2] = sumB;
                    }
                });

                // Screen-blend composite at full resolution.
                float screenMix = CameraDisplayOperators.SoftLightScreenMix;
                float strengthScale = amount * CameraDisplayOperators.SoftLightStrengthScale;
                float lumaLift = amount * CameraDisplayOperators.SoftLightLumaLift;
                float contrastSoften = 1f - amount * CameraDisplayOperators.SoftLightContrastSoften;
                Parallel.For(0, height, y =>
                {
                    float v = (y + 0.5f) / height;
                    int row = y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        float u = (x + 0.5f) / width;
                        SamplePlaneBilinear(blurV, workingW, workingH, u, v, out float sR, out float sG, out float sB);

                        int p = row + x * 4;
                        float cR = bgra[p + 2] * (1f / 255f);
                        float cG = bgra[p + 1] * (1f / 255f);
                        float cB = bgra[p] * (1f / 255f);

                        float oR = ScreenBlendChannel(cR, sR, screenMix, strengthScale);
                        float oG = ScreenBlendChannel(cG, sG, screenMix, strengthScale);
                        float oB = ScreenBlendChannel(cB, sB, screenMix, strengthScale);
                        float softLuma = 0.2126f * sR + 0.7152f * sG + 0.0722f * sB;
                        oR = (oR + softLuma * lumaLift - 0.5f) * contrastSoften + 0.5f;
                        oG = (oG + softLuma * lumaLift - 0.5f) * contrastSoften + 0.5f;
                        oB = (oB + softLuma * lumaLift - 0.5f) * contrastSoften + 0.5f;

                        if (dither)
                        {
                            float threshold = CameraPreviewDither.Threshold(x, height - 1 - y);
                            bgra[p + 2] = CameraPreviewDither.Quantize(oR, threshold);
                            bgra[p + 1] = CameraPreviewDither.Quantize(oG, threshold);
                            bgra[p] = CameraPreviewDither.Quantize(oB, threshold);
                        }
                        else
                        {
                            bgra[p + 2] = (byte)Math.Clamp((int)(Math.Clamp(oR, 0f, 1f) * 255f + 0.5f), 0, 255);
                            bgra[p + 1] = (byte)Math.Clamp((int)(Math.Clamp(oG, 0f, 1f) * 255f + 0.5f), 0, 255);
                            bgra[p] = (byte)Math.Clamp((int)(Math.Clamp(oB, 0f, 1f) * 255f + 0.5f), 0, 255);
                        }
                    }
                });
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ScreenBlendChannel(float channel, float blurred, float screenMix, float strengthScale)
        {
            float screen = 1f - (1f - channel) * (1f - blurred);
            float glow = channel + (screen - channel) * screenMix;
            return channel + (glow - channel) * strengthScale;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SampleBgraBilinear(
            byte[] bgra, int width, int height, float u, float v,
            out float r, out float g, out float b)
        {
            // The GL taps clamp the texture coordinate before sampling, which is
            // clamp-to-edge on the texel grid; mirror it so border taps agree.
            u = Math.Clamp(u, 0f, 1f);
            v = Math.Clamp(v, 0f, 1f);
            float x = u * width - 0.5f;
            float y = v * height - 0.5f;
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            if (x0 < 0) { x0 = 0; fx = 0f; }
            else if (x0 >= width - 1) { x0 = width - 1; fx = 0f; }
            if (y0 < 0) { y0 = 0; fy = 0f; }
            else if (y0 >= height - 1) { y0 = height - 1; fy = 0f; }
            int x1 = Math.Min(x0 + 1, width - 1);
            int y1 = Math.Min(y0 + 1, height - 1);
            int i00 = (y0 * width + x0) * 4;
            int i10 = (y0 * width + x1) * 4;
            int i01 = (y1 * width + x0) * 4;
            int i11 = (y1 * width + x1) * 4;
            float w00 = (1f - fx) * (1f - fy);
            float w10 = fx * (1f - fy);
            float w01 = (1f - fx) * fy;
            float w11 = fx * fy;
            b = (bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) * (1f / 255f);
            g = (bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) * (1f / 255f);
            r = (bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) * (1f / 255f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SamplePlaneBilinear(
            float[] plane, int width, int height, float u, float v,
            out float r, out float g, out float b)
        {
            u = Math.Clamp(u, 0f, 1f);
            v = Math.Clamp(v, 0f, 1f);
            float x = u * width - 0.5f;
            float y = v * height - 0.5f;
            int x0 = (int)MathF.Floor(x);
            int y0 = (int)MathF.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            if (x0 < 0) { x0 = 0; fx = 0f; }
            else if (x0 >= width - 1) { x0 = width - 1; fx = 0f; }
            if (y0 < 0) { y0 = 0; fy = 0f; }
            else if (y0 >= height - 1) { y0 = height - 1; fy = 0f; }
            int x1 = Math.Min(x0 + 1, width - 1);
            int y1 = Math.Min(y0 + 1, height - 1);
            int i00 = (y0 * width + x0) * 3;
            int i10 = (y0 * width + x1) * 3;
            int i01 = (y1 * width + x0) * 3;
            int i11 = (y1 * width + x1) * 3;
            float w00 = (1f - fx) * (1f - fy);
            float w10 = fx * (1f - fy);
            float w01 = (1f - fx) * fy;
            float w11 = fx * fy;
            r = plane[i00] * w00 + plane[i10] * w10 + plane[i01] * w01 + plane[i11] * w11;
            g = plane[i00 + 1] * w00 + plane[i10 + 1] * w10 + plane[i01 + 1] * w01 + plane[i11 + 1] * w11;
            b = plane[i00 + 2] * w00 + plane[i10 + 2] * w10 + plane[i01 + 2] * w01 + plane[i11 + 2] * w11;
        }

        public async Task<string> ApplyRecipeToJpegFileAsync(
            string inputJpegPath,
            string outputJpegPath,
            RawEditParameters recipe,
            int jpegQuality = 94,
            bool exportUltraHdr = false,
            bool mirrorHorizontal = false,
            string? aspectRatio = null,
            CancellationToken ct = default)
        {
            RebuildCompositeLut(recipe);

            await Task.Run(() =>
            {
                var (srcBytes, w, h) = DecodeJpegToBgra(inputJpegPath);
                if (mirrorHorizontal)
                {
                    byte[] flipped = new byte[srcBytes.Length];
                    CameraCaptureMirror.FlipBgraHorizontal(srcBytes, w, h, flipped);
                    srcBytes = flipped;
                }

                // Geometry only: centre-crop the oriented frame after the mirror so the graded
                // pixels and the encoded JPEG match the preview framing. A default (null/4:3 on a
                // 4:3 frame) crop returns the buffer unchanged, so today's output is preserved.
                var crop = CameraAspectRatio.CropBgra(srcBytes, w, h, aspectRatio);
                int cropW = crop.Width;
                int cropH = crop.Height;
                byte[] dstBytes = new byte[cropW * cropH * 4];
                ApplyToPreviewBgra(crop.Bytes, cropW, cropH, dstBytes);
                ct.ThrowIfCancellationRequested();
                ApplyCapturePostStagesAndEncode(dstBytes, cropW, cropH, outputJpegPath, recipe, jpegQuality, exportUltraHdr);
            }, ct).ConfigureAwait(false);

            return outputJpegPath;
        }

        /// <summary>
        /// Grades an already-decoded BGRA frame with the cube prepared by the last
        /// <see cref="RebuildCompositeLut"/> call, then applies the same optical/grain
        /// stages and JPEG encode as the still capture path. The caller prepares once
        /// with the burst recipe snapshot, so queued frames cannot observe a later
        /// recipe change.
        /// </summary>
        public async Task<string> ApplyPreparedRecipeToBgraJpegFileAsync(
            byte[] srcBgra,
            int width,
            int height,
            string outputJpegPath,
            RawEditParameters recipe,
            int jpegQuality = 95,
            bool exportUltraHdr = false,
            string? aspectRatio = null,
            CancellationToken ct = default)
        {
            await Task.Run(() =>
            {
                // Geometry only: the burst frames share the capture crop seam. The source buffer is
                // owned by the caller's pool and never mutated; a full-frame crop reuses it.
                var crop = CameraAspectRatio.CropBgra(srcBgra, width, height, aspectRatio);
                int cropW = crop.Width;
                int cropH = crop.Height;
                byte[] dstBytes = new byte[cropW * cropH * 4];
                ApplyToPreviewBgra(crop.Bytes, cropW, cropH, dstBytes);
                ct.ThrowIfCancellationRequested();
                ApplyCapturePostStagesAndEncode(dstBytes, cropW, cropH, outputJpegPath, recipe, jpegQuality, exportUltraHdr);
            }, ct).ConfigureAwait(false);

            return outputJpegPath;
        }

        private static void ApplyCapturePostStagesAndEncode(
            byte[] dstBytes, int w, int h, string outputJpegPath,
            RawEditParameters recipe, int jpegQuality, bool exportUltraHdr)
        {
            if (recipe.HighlightDiffusion > 0.5f || recipe.Halation > 0.5f)
            {
                ApplyOpticalBloomAndHalationBgra(dstBytes, w, h, recipe.HighlightDiffusion / 100f, recipe.Halation / 100f);
            }

            if (recipe.Grain != EffectStrength.Off)
            {
                ApplySubtleJpegGrain(dstBytes, w, h, recipe.Grain, recipe.GrainSize);
            }

            EncodeBgraJpegToFile(dstBytes, w, h, outputJpegPath, jpegQuality, exportUltraHdr);
        }

        /// <summary>Decodes a captured JPEG honouring its EXIF orientation, as packed BGRA.</summary>
        internal static (byte[] Bytes, int Width, int Height) DecodeJpegToBgra(string inputJpegPath)
        {
            using var inStream = File.OpenRead(inputJpegPath);
            using var codec = SKCodec.Create(inStream);
            if (codec == null)
            {
                throw new InvalidOperationException("Could not decode captured image.");
            }

            var decodeInfo = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var decoded = SKBitmap.Decode(codec, decodeInfo);
            if (decoded == null)
            {
                throw new InvalidOperationException("Could not decode captured image.");
            }

            using var oriented = ApplyEncodedOrigin(decoded, codec.EncodedOrigin);
            return (oriented.Bytes, oriented.Width, oriented.Height);
        }

        /// <summary>The capture JPEG tail: SKImage encode, optional UltraHDR, atomic write.</summary>
        internal static void EncodeBgraJpegToFile(
            byte[] bgra, int w, int h, string outputJpegPath, int jpegQuality, bool exportUltraHdr)
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var outBitmap = new SKBitmap(info);
            System.Runtime.InteropServices.Marshal.Copy(bgra, 0, outBitmap.GetPixels(), bgra.Length);
            using var image = SKImage.FromBitmap(outBitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(jpegQuality, 60, 100));
            byte[] jpegBytes = data.ToArray();
            if (exportUltraHdr)
            {
                jpegBytes = UltraHdrJpegEncoder.EncodeFromSdrBytes(jpegBytes, bgra, w, h, sdrIsBgra: true);
            }
            string? dir = Path.GetDirectoryName(outputJpegPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(outputJpegPath, jpegBytes);
        }

        private static SKBitmap ApplyEncodedOrigin(SKBitmap bitmap, SKEncodedOrigin origin)
        {
            if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            {
                return bitmap.Copy();
            }

            bool swapsDims = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
            int outW = swapsDims ? bitmap.Height : bitmap.Width;
            int outH = swapsDims ? bitmap.Width : bitmap.Height;

            var oriented = new SKBitmap(outW, outH, bitmap.ColorType, bitmap.AlphaType);
            using var canvas = new SKCanvas(oriented);
            switch (origin)
            {
                case SKEncodedOrigin.TopRight:
                    canvas.Scale(-1f, 1f);
                    canvas.Translate(-bitmap.Width, 0f);
                    break;
                case SKEncodedOrigin.BottomRight:
                    canvas.RotateDegrees(180f, outW * 0.5f, outH * 0.5f);
                    break;
                case SKEncodedOrigin.BottomLeft:
                    canvas.Scale(1f, -1f);
                    canvas.Translate(0f, -bitmap.Height);
                    break;
                case SKEncodedOrigin.LeftTop:
                    canvas.RotateDegrees(90f);
                    canvas.Scale(1f, -1f);
                    break;
                case SKEncodedOrigin.RightTop:
                    canvas.Translate(outW, 0f);
                    canvas.RotateDegrees(90f);
                    break;
                case SKEncodedOrigin.RightBottom:
                    canvas.Scale(1f, -1f);
                    canvas.Translate(0f, -outH);
                    canvas.Translate(outW, 0f);
                    canvas.RotateDegrees(90f);
                    break;
                case SKEncodedOrigin.LeftBottom:
                    canvas.Translate(0f, outH);
                    canvas.RotateDegrees(270f);
                    break;
            }
            canvas.DrawBitmap(bitmap, 0f, 0f);
            return oriented;
        }

        private static void ApplyOpticalBloomAndHalationBgra(byte[] bgra, int w, int h, float hdfStrength, float halationStrength)
        {
            if (w < 8 || h < 8) return;
            hdfStrength = Math.Clamp(hdfStrength, 0f, 1f);
            halationStrength = Math.Clamp(halationStrength, 0f, 1f);

            int dw = Math.Max(4, w / 4);
            int dh = Math.Max(4, h / 4);
            float[] glowR = new float[dw * dh];
            float[] glowG = new float[dw * dh];
            float[] glowB = new float[dw * dh];

            for (int dy = 0; dy < dh; dy++)
            {
                int sy = Math.Min(h - 1, dy * 4);
                for (int dx = 0; dx < dw; dx++)
                {
                    int sx = Math.Min(w - 1, dx * 4);
                    int idx = (sy * w + sx) * 4;
                    float r = bgra[idx + 2] / 255f;
                    float g = bgra[idx + 1] / 255f;
                    float b = bgra[idx] / 255f;
                    float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float mask = Math.Clamp((luma - 0.62f) / 0.38f, 0f, 1f);
                    mask *= mask;
                    int dIdx = dy * dw + dx;
                    glowR[dIdx] = r * mask;
                    glowG[dIdx] = g * mask;
                    glowB[dIdx] = b * mask;
                }
            }

            BoxBlurPlane(glowR, dw, dh, radius: Math.Clamp(Math.Max(dw, dh) / 48, 2, 12));
            BoxBlurPlane(glowG, dw, dh, radius: Math.Clamp(Math.Max(dw, dh) / 48, 2, 12));
            BoxBlurPlane(glowB, dw, dh, radius: Math.Clamp(Math.Max(dw, dh) / 48, 2, 12));

            Parallel.For(0, h, y =>
            {
                int gy = Math.Min(dh - 1, y / 4);
                int row = y * w * 4;
                int gRow = gy * dw;
                for (int x = 0; x < w; x++)
                {
                    int gx = Math.Min(dw - 1, x / 4);
                    int gIdx = gRow + gx;
                    float br = glowR[gIdx];
                    float bg = glowG[gIdx];
                    float bb = glowB[gIdx];

                    int pIdx = row + x * 4;
                    float r = bgra[pIdx + 2] / 255f;
                    float g = bgra[pIdx + 1] / 255f;
                    float b = bgra[pIdx] / 255f;

                    if (hdfStrength > 0.005f)
                    {
                        float s = hdfStrength * 0.55f;
                        r = 1f - (1f - r) * (1f - Math.Clamp(br * s, 0f, 0.9f));
                        g = 1f - (1f - g) * (1f - Math.Clamp(bg * s, 0f, 0.9f));
                        b = 1f - (1f - b) * (1f - Math.Clamp(bb * s, 0f, 0.9f));
                    }
                    if (halationStrength > 0.005f)
                    {
                        float hAmt = halationStrength * 0.65f;
                        r = Math.Clamp(r + br * hAmt, 0f, 1f);
                        g = Math.Clamp(g + br * hAmt * 0.16f, 0f, 1f);
                    }

                    bgra[pIdx + 2] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
                    bgra[pIdx + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
                    bgra[pIdx] = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
                }
            });
        }

        private static void BoxBlurPlane(float[] data, int w, int h, int radius)
        {
            if (radius <= 0) return;
            float[] temp = new float[w * h];
            float inv = 1f / (2 * radius + 1);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        sum += data[row + Math.Clamp(x + k, 0, w - 1)];
                    }
                    temp[row + x] = sum * inv;
                }
            }
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        sum += temp[Math.Clamp(y + k, 0, h - 1) * w + x];
                    }
                    data[y * w + x] = sum * inv;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ReadToneFrameTap(
            float[] frame, int width, int height, int x, int y,
            bool hasFlash, float aspect, float flashAmount, out float outR, out float outG, out float outB)
        {
            int o = (y * width + x) * 3;
            outR = frame[o];
            outG = frame[o + 1];
            outB = frame[o + 2];
            if (hasFlash)
            {
                CameraDisplayOperators.ApplyDirectFlash(
                    ref outR, ref outG, ref outB,
                    (x + 0.5f) / width, (y + 0.5f) / height, aspect, flashAmount);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SampleCubeTrilinear(float[] cube, float r, float g, float b, out float outR, out float outG, out float outB)
        {
            const int n = CubeSize;
            const int maxIdx = n - 1;
            const int strideR = n * n * 3;
            const int strideG = n * 3;

            float rx = Math.Clamp(r, 0f, 1f) * maxIdx;
            float gx = Math.Clamp(g, 0f, 1f) * maxIdx;
            float bx = Math.Clamp(b, 0f, 1f) * maxIdx;

            int r0 = (int)rx; if (r0 >= maxIdx) r0 = maxIdx - 1;
            int g0 = (int)gx; if (g0 >= maxIdx) g0 = maxIdx - 1;
            int b0 = (int)bx; if (b0 >= maxIdx) b0 = maxIdx - 1;

            float fr = rx - r0;
            float fg = gx - g0;
            float fb = bx - b0;

            int i000 = r0 * strideR + g0 * strideG + b0 * 3;
            int i001 = i000 + 3;
            int i010 = i000 + strideG;
            int i011 = i010 + 3;
            int i100 = i000 + strideR;
            int i101 = i100 + 3;
            int i110 = i100 + strideG;
            int i111 = i110 + 3;

            float omr = 1f - fr, omg = 1f - fg, omb = 1f - fb;
            float w000 = omr * omg * omb;
            float w001 = omr * omg * fb;
            float w010 = omr * fg * omb;
            float w011 = omr * fg * fb;
            float w100 = fr * omg * omb;
            float w101 = fr * omg * fb;
            float w110 = fr * fg * omb;
            float w111 = fr * fg * fb;

            outR = cube[i000] * w000 + cube[i001] * w001 + cube[i010] * w010 + cube[i011] * w011 +
                   cube[i100] * w100 + cube[i101] * w101 + cube[i110] * w110 + cube[i111] * w111;
            outG = cube[i000 + 1] * w000 + cube[i001 + 1] * w001 + cube[i010 + 1] * w010 + cube[i011 + 1] * w011 +
                   cube[i100 + 1] * w100 + cube[i101 + 1] * w101 + cube[i110 + 1] * w110 + cube[i111 + 1] * w111;
            outB = cube[i000 + 2] * w000 + cube[i001 + 2] * w001 + cube[i010 + 2] * w010 + cube[i011 + 2] * w011 +
                   cube[i100 + 2] * w100 + cube[i101 + 2] * w101 + cube[i110 + 2] * w110 + cube[i111 + 2] * w111;
        }

        internal static void ApplyFallbackFilmStyle(
            FilmProfileId id, float r, float g, float b, out float outR, out float outG, out float outB)
        {
            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            static float SCurve(float v, float s)
            {
                float t = Math.Clamp(v, 0f, 1f);
                float sig = t * t * (3f - 2f * t);
                return t + s * (sig - t);
            }

            switch (id)
            {
                case FilmProfileId.Velvia:
                    outR = SCurve(lum + (r - lum) * 1.32f, 0.28f);
                    outG = SCurve(lum + (g - lum) * 1.30f, 0.28f);
                    outB = SCurve(lum + (b - lum) * 1.28f, 0.28f);
                    break;
                case FilmProfileId.Astia:
                    outR = SCurve(lum + (r - lum) * 1.06f + 0.01f, 0.08f);
                    outG = SCurve(lum + (g - lum) * 1.04f, 0.08f);
                    outB = SCurve(lum + (b - lum) * 1.02f, 0.08f);
                    break;
                case FilmProfileId.ClassicChrome:
                    outR = SCurve(lum + (r - lum) * 0.78f + 0.015f, 0.26f);
                    outG = SCurve(lum + (g - lum) * 0.80f + 0.01f, 0.26f);
                    outB = SCurve(lum + (b - lum) * 0.72f + 0.025f * (1f - lum), 0.22f);
                    break;
                case FilmProfileId.ClassicNegative:
                    outR = SCurve(lum + (r - lum) * 0.90f + 0.02f * lum, 0.34f);
                    outG = SCurve(lum + (g - lum) * 0.88f + 0.02f * (1f - lum), 0.32f);
                    outB = SCurve(lum + (b - lum) * 0.84f + 0.03f * (1f - lum), 0.30f);
                    break;
                case FilmProfileId.RealaAce:
                    outR = SCurve(lum + (r - lum) * 1.04f, 0.16f);
                    outG = SCurve(lum + (g - lum) * 1.04f, 0.16f);
                    outB = SCurve(lum + (b - lum) * 1.05f, 0.16f);
                    break;
                case FilmProfileId.ProNegStd:
                    outR = SCurve(lum + (r - lum) * 0.95f + 0.02f, 0.10f);
                    outG = SCurve(lum + (g - lum) * 0.94f + 0.01f, 0.10f);
                    outB = SCurve(lum + (b - lum) * 0.92f, 0.08f);
                    break;
                case FilmProfileId.Eterna:
                    outR = SCurve(0.03f + (lum + (r - lum) * 0.76f) * 0.92f, -0.18f);
                    outG = SCurve(0.03f + (lum + (g - lum) * 0.76f) * 0.92f, -0.18f);
                    outB = SCurve(0.035f + (lum + (b - lum) * 0.76f) * 0.92f, -0.18f);
                    break;
                case FilmProfileId.EternaBleachBypass:
                    outR = SCurve(lum + (r - lum) * 0.45f, 0.46f);
                    outG = SCurve(lum + (g - lum) * 0.45f, 0.46f);
                    outB = SCurve(lum + (b - lum) * 0.45f, 0.46f);
                    break;
                case FilmProfileId.Acros:
                    float mono = SCurve(lum, 0.32f);
                    outR = outG = outB = mono;
                    break;
                default: // Provia
                    outR = SCurve(lum + (r - lum) * 1.10f, 0.18f);
                    outG = SCurve(lum + (g - lum) * 1.10f, 0.18f);
                    outB = SCurve(lum + (b - lum) * 1.10f, 0.18f);
                    break;
            }
        }

        private static float[] BuildCurve1D(IReadOnlyList<ToneCurvePoint> pts)
        {
            const int size = 257;
            float[] table = new float[size];
            if (pts == null || pts.Count < 2)
            {
                for (int i = 0; i < size; i++) table[i] = i / 256f;
                return table;
            }
            for (int i = 0; i < size; i++)
            {
                float x = i / 256f;
                int seg = 0;
                while (seg < pts.Count - 2 && x > pts[seg + 1].X) seg++;
                float x0 = pts[seg].X, x1 = pts[seg + 1].X;
                float y0 = pts[seg].Y, y1 = pts[seg + 1].Y;
                float t = MathF.Abs(x1 - x0) > 1e-5f ? Math.Clamp((x - x0) / (x1 - x0), 0f, 1f) : 0f;
                table[i] = Math.Clamp(y0 + t * (y1 - y0), 0f, 1f);
            }
            return table;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SampleCurve1D(float[] table, float v)
        {
            float fx = Math.Clamp(v, 0f, 1f) * 256f;
            int i0 = (int)fx;
            if (i0 >= 256) return table[256];
            return table[i0] + (fx - i0) * (table[i0 + 1] - table[i0]);
        }

        private static void ApplySubtleJpegGrain(byte[] bgra, int w, int h, EffectStrength grain, GrainSizeOption size)
        {
            float amp = grain == EffectStrength.Strong ? 14f : 7f;
            int cell = size == GrainSizeOption.Large ? 2 : 1;
            Parallel.For(0, h, y =>
            {
                int cy = y / cell;
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int cx = x / cell;
                    uint hash = (uint)(cx * 73856093 ^ cy * 19349663 ^ 0x517cc1b7);
                    hash ^= hash >> 16;
                    hash *= 0x85ebca6b;
                    hash ^= hash >> 13;
                    float n = ((hash & 0xFFFF) / 32767.5f - 1f) * amp;
                    int idx = row + x * 4;
                    bgra[idx] = (byte)Math.Clamp((int)(bgra[idx] + n), 0, 255);
                    bgra[idx + 1] = (byte)Math.Clamp((int)(bgra[idx + 1] + n), 0, 255);
                    bgra[idx + 2] = (byte)Math.Clamp((int)(bgra[idx + 2] + n), 0, 255);
                }
            });
        }
    }

    // Display-domain operators reimplemented in C# from Photon Camera's GREEN GLSL
    // modules (Apache-2.0, pin v1.29.2.3 / commit 666fb29): ContrastShader.kt
    // (normalized algebraic sigmoid), ThreeWayColorGradingShader.kt (balance/blending
    // tonal weights), PreviewColorShaderModules.kt LCH_MIXER with its LCH_CLASSIFIERS
    // helpers, DirectFlashShader.kt (radial axial-flash falloff),
    // SrgbSharpnessShader.kt (signed display sharpen/soften) and SoftLightGl.kt with
    // the soft-light blur/composite shaders in Shaders.kt (screen-blend diffusion of
    // a reduced-resolution blurred copy). Independently translated:
    // our -100..100 ranges are mapped to the upstream units. Pointwise operators are
    // evaluated while baking the camera's 33^3 composite cube. The display-domain
    // order is cube -> Local Laplacian Highlights/Shadows (CameraLocalTone, spatial,
    // cannot live in a 3D LUT) -> direct flash -> sRGB sharpness -> soft light; it
    // runs identically in the CPU capture pixel pass and in the Android GL
    // multi-pass. Non-pointwise upstream branches (sky/density/mask/LUT
    // localization, HDF bloom/halation mixing inside the soft-light composite) are
    // omitted because there is no background segmentation here. See
    // THIRD_PARTY_NOTICES.md (Photon Camera section).
    public static class CameraDisplayOperators
    {
        private const float DegToRad = MathF.PI / 180f;

        // Strength constants shared by the CPU capture pass and the Android GLSL
        // viewfinder. The GL shader source is built from these values, so CPU and
        // GL cannot drift apart.
        public const float FlashMaxBoost = 0.35f;
        public const float SrgbSharpnessGain = 1.25f;
        public const float SrgbSharpnessTapScale = 1.0f;

        // Soft-light diffusion (C4e): a screen blend of the display frame with a
        // blurred copy rendered at a fixed working long edge, so the diffusion
        // radius is a fraction of the frame independent of the frame resolution.
        // Both the CPU stage and the Android GL multi-pass inject these values.
        public const float SoftLightWorkingLongEdge = 480f;
        public const float SoftLightScreenMix = 0.42f;
        public const float SoftLightStrengthScale = 0.75f;
        public const float SoftLightLumaLift = 0.025f;
        public const float SoftLightContrastSoften = 0.05f;
        public const float SoftLightMinStrength = 0.001f;
        public const float SoftLightBlurCenterWeight = 0.204164f;
        public const float SoftLightHorizontalSpread = 2.8f;
        public const float SoftLightVerticalSpread = 2.0f;
        public static readonly float[] SoftLightBlurOffsets = [1.407333f, 3.294215f, 5.176470f, 7.058823f];
        public static readonly float[] SoftLightBlurWeights = [0.304005f, 0.093910f, 0.010416f, 0.000005f];

        // Working-edge contract: the blur copy is the source frame scaled so its
        // long edge is min(SoftLightWorkingLongEdge, source long edge), rounded
        // half away from zero as the upstream Kotlin roundToInt does. Shared by
        // the CPU stage and the GL target allocation so both sizes agree.
        public static (int Width, int Height) SoftLightWorkingSize(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            int longEdge = Math.Max(width, height);
            float scale = Math.Min(1f, SoftLightWorkingLongEdge / longEdge);
            int workingW = Math.Max(1, (int)MathF.Round(width * scale, MidpointRounding.AwayFromZero));
            int workingH = Math.Max(1, (int)MathF.Round(height * scale, MidpointRounding.AwayFromZero));
            return (workingW, workingH);
        }

        // Radial axial-flash brightening from the frame center (DirectFlash).
        // Position-dependent only: no neighbour taps. The falloff is aspect-aware
        // (normalized to the frame corner) and highlight-safe: the boost scales
        // with the remaining headroom, so it converges to white without clipping.
        // amount is Flash/100 in [0..1]; amount == 0 is an exact no-op.
        internal static void ApplyDirectFlash(
            ref float r, ref float g, ref float b, float u, float v, float aspect, float amount)
        {
            if (amount <= 0f)
            {
                return;
            }

            float ax = (u - 0.5f) * aspect;
            float ay = v - 0.5f;
            float cornerNorm = MathF.Sqrt(0.25f * aspect * aspect + 0.25f);
            float radiusSq = Math.Clamp((ax * ax + ay * ay) / (cornerNorm * cornerNorm), 0f, 1f);
            float edge = 1f - radiusSq;
            float falloff = edge * edge;
            float boost = amount * FlashMaxBoost * falloff;
            r += boost * Math.Clamp(1f - r, 0f, 1f);
            g += boost * Math.Clamp(1f - g, 0f, 1f);
            b += boost * Math.Clamp(1f - b, 0f, 1f);
        }

        // Signed display unsharp against a 4-neighbour cross average (SrgbSharpness).
        // Positive amount sharpens, negative softens toward the local average; the
        // result stays in [0..1]. amount is SrgbSharpness/100 in [-1..1]; 0 is an
        // exact no-op. The GL path mirrors this against tap-sampled cube colors.
        internal static void ApplySrgbSharpness(
            ref float r, ref float g, ref float b, float blurR, float blurG, float blurB, float amount)
        {
            if (amount == 0f)
            {
                return;
            }

            float gain = amount * SrgbSharpnessGain;
            r = Math.Clamp(r + gain * (r - blurR), 0f, 1f);
            g = Math.Clamp(g + gain * (g - blurG), 0f, 1f);
            b = Math.Clamp(b + gain * (b - blurB), 0f, 1f);
        }
        private static readonly float[] LchBandCenters =
        [
            29f * DegToRad, 52f * DegToRad, 86f * DegToRad, 144f * DegToRad,
            196f * DegToRad, 263f * DegToRad, 304f * DegToRad, 341f * DegToRad
        ];

        internal readonly struct GradingParams
        {
            public readonly bool IsActive;
            public readonly float Balance;
            public readonly float Blending;
            public readonly float ShadowHue, MidtoneHue, HighlightHue, GlobalHue;
            public readonly float ShadowAmount, MidtoneAmount, HighlightAmount, GlobalAmount;
            public readonly float ShadowLuminance, MidtoneLuminance, HighlightLuminance, GlobalLuminance;

            public GradingParams(ColorGradingSettings settings)
            {
                Balance = Math.Clamp(settings.Balance, -100f, 100f) / 100f;
                Blending = Math.Clamp(settings.Blending, 0f, 100f) / 100f;
                (ShadowHue, ShadowAmount, ShadowLuminance) = Compile(settings.Shadows);
                (MidtoneHue, MidtoneAmount, MidtoneLuminance) = Compile(settings.Midtones);
                (HighlightHue, HighlightAmount, HighlightLuminance) = Compile(settings.Highlights);
                (GlobalHue, GlobalAmount, GlobalLuminance) = Compile(settings.Global);
                IsActive = !settings.IsNeutral;
            }

            private static (float Hue, float Amount, float Luminance) Compile(GradingWheel wheel) => (
                Math.Clamp(wheel.Hue, 0f, 360f) / 360f,
                Math.Clamp(wheel.Saturation, 0f, 100f) / 100f,
                Math.Clamp(wheel.Luminance, -100f, 100f) / 100f);
        }

        internal readonly struct LchParams
        {
            public readonly bool IsActive;
            public readonly float[] Hue;
            public readonly float[] Chroma;
            public readonly float[] Lightness;
            public readonly float SkinHue, SkinChroma, SkinLightness;

            public LchParams(ColorMixerSettings mixer, HslBandAdjustment skin)
            {
                Hue = new float[8];
                Chroma = new float[8];
                Lightness = new float[8];
                for (int i = 0; i < 8; i++)
                {
                    var band = mixer.GetBand(i);
                    Hue[i] = Math.Clamp(band.Hue, -100f, 100f) / 100f;
                    Chroma[i] = Math.Clamp(band.Saturation, -100f, 100f) / 100f;
                    Lightness[i] = Math.Clamp(band.Luminance, -100f, 100f) / 100f;
                }
                SkinHue = Math.Clamp(skin.Hue, -100f, 100f) / 100f;
                SkinChroma = Math.Clamp(skin.Saturation, -100f, 100f) / 100f;
                SkinLightness = Math.Clamp(skin.Luminance, -100f, 100f) / 100f;
                IsActive = !mixer.IsNeutral || !skin.IsNeutral;
            }
        }

        internal static float ApplyContrastSigmoid(float value, float slope)
        {
            slope = Math.Clamp(slope, 0.5f, 1.5f);
            if (slope == 1f)
            {
                return value;
            }

            float bounded = Math.Clamp(value, 0f, 1f);
            float centered = bounded * 2f - 1f;
            float slopeSquared = slope * slope;
            float curved = 0.5f + 0.5f * slope * centered /
                MathF.Sqrt(1f + (slopeSquared - 1f) * centered * centered);
            // Continue along the endpoint tangents so exposure overflow stays continuous.
            return curved + (value - bounded) / slopeSquared;
        }

        internal static void ApplyThreeWayColorGrading(ref float r, ref float g, ref float b, in GradingParams p)
        {
            float maxAmount = MathF.Max(p.ShadowAmount,
                MathF.Max(p.MidtoneAmount, MathF.Max(p.HighlightAmount, p.GlobalAmount)));
            if (maxAmount <= 0.0001f)
            {
                return;
            }

            float luma = Math.Clamp(
                0.2126f * MathF.Max(r, 0f) + 0.7152f * MathF.Max(g, 0f) + 0.0722f * MathF.Max(b, 0f),
                0f, 1f);
            float tonalCenter = Math.Clamp(0.5f - p.Balance * 0.22f, 0.28f, 0.72f);
            float transition = 0.025f + (0.18f - 0.025f) * p.Blending;
            float shadowEdge = tonalCenter - 0.18f;
            float highlightEdge = tonalCenter + 0.18f;

            float shadowWeight = 1f - SmoothStep(shadowEdge - transition, shadowEdge + transition, luma);
            float highlightWeight = SmoothStep(highlightEdge - transition, highlightEdge + transition, luma);
            float midtoneWeight = MathF.Max(0f, 1f - shadowWeight - highlightWeight);
            float weightSum = MathF.Max(shadowWeight + midtoneWeight + highlightWeight, 0.0001f);
            shadowWeight /= weightSum;
            midtoneWeight /= weightSum;
            highlightWeight /= weightSum;

            float chromaR = 0f, chromaG = 0f, chromaB = 0f;
            AddChroma(p.ShadowHue, p.ShadowAmount * shadowWeight, ref chromaR, ref chromaG, ref chromaB);
            AddChroma(p.MidtoneHue, p.MidtoneAmount * midtoneWeight, ref chromaR, ref chromaG, ref chromaB);
            AddChroma(p.HighlightHue, p.HighlightAmount * highlightWeight, ref chromaR, ref chromaG, ref chromaB);
            AddChroma(p.GlobalHue, p.GlobalAmount, ref chromaR, ref chromaG, ref chromaB);

            float luminanceShift = (p.ShadowLuminance * p.ShadowAmount * shadowWeight
                + p.MidtoneLuminance * p.MidtoneAmount * midtoneWeight
                + p.HighlightLuminance * p.HighlightAmount * highlightWeight
                + p.GlobalLuminance * p.GlobalAmount) * 0.28f;
            float scale = luma * 0.62f;
            r += scale * (chromaR + luminanceShift);
            g += scale * (chromaG + luminanceShift);
            b += scale * (chromaB + luminanceShift);
        }

        internal static void ApplyLchColorMixer(ref float r, ref float g, ref float b, in LchParams p)
        {
            float lr = FLog2ColorPipeline.SrgbToLinearChannel(MathF.Max(r, 0f));
            float lg = FLog2ColorPipeline.SrgbToLinearChannel(MathF.Max(g, 0f));
            float lb = FLog2ColorPipeline.SrgbToLinearChannel(MathF.Max(b, 0f));
            OkLabColorMath.LinearSrgbToOklab(lr, lg, lb, out float lightness, out float labA, out float labB);

            float chroma = MathF.Sqrt(labA * labA + labB * labB);
            float hue = MathF.Atan2(labB, labA);
            if (hue < 0f) hue += 2f * MathF.PI;

            Span<float> bandWeights = stackalloc float[8];
            float totalBandWeight = 0f;
            for (int i = 0; i < 8; i++)
            {
                float weight = FullCoverageBandWeight(hue, LchBandCenters[i], chroma);
                bandWeights[i] = weight;
                totalBandWeight += weight;
            }

            float hueShift = 0f;
            float chromaScale = 1f;
            float lightnessShift = 0f;
            if (totalBandWeight > 0.0001f)
            {
                for (int i = 0; i < 8; i++)
                {
                    float weight = bandWeights[i] / totalBandWeight;
                    hueShift += p.Hue[i] * weight * 20f * DegToRad;
                    chromaScale += p.Chroma[i] * weight;
                    lightnessShift += p.Lightness[i] * weight * 0.15f;
                }

                float commonChromaWeight = SmoothStep(0.005f, 0.03f, chroma);
                hueShift *= commonChromaWeight;
                chromaScale = 1f + (chromaScale - 1f) * commonChromaWeight;
                lightnessShift *= commonChromaWeight;
            }

            float skinWeight = SkinBandWeight(lr, lg, lb);
            if (skinWeight > 0.0001f)
            {
                hueShift += p.SkinHue * skinWeight * 10f * DegToRad;
                chromaScale += p.SkinChroma * skinWeight;
                lightnessShift += p.SkinLightness * skinWeight * 0.08f;
            }

            if (MathF.Abs(hueShift) < 0.0001f && MathF.Abs(chromaScale - 1f) < 0.0001f &&
                MathF.Abs(lightnessShift) < 0.0001f)
            {
                return;
            }

            float newHue = hue + hueShift;
            float newChroma = MathF.Max(0f, chroma * MathF.Max(0f, chromaScale));
            float newLightness = Math.Clamp(lightness + lightnessShift, 0f, 1f);
            OkLabColorMath.OklabToLinearSrgb(
                newLightness, MathF.Cos(newHue) * newChroma, MathF.Sin(newHue) * newChroma,
                out lr, out lg, out lb);
            r = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lr, 0f, 1f));
            g = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lg, 0f, 1f));
            b = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lb, 0f, 1f));
        }

        private static void AddChroma(float hue, float amount, ref float chromaR, ref float chromaG, ref float chromaB)
        {
            if (amount == 0f)
            {
                return;
            }

            float hr = GradingHueChannel(hue);
            float hg = GradingHueChannel(hue + 2f / 3f);
            float hb = GradingHueChannel(hue + 1f / 3f);
            float neutral = 0.2126f * hr + 0.7152f * hg + 0.0722f * hb;
            chromaR += (hr - neutral) * amount;
            chromaG += (hg - neutral) * amount;
            chromaB += (hb - neutral) * amount;
        }

        private static float GradingHueChannel(float turn)
        {
            float phase = MathF.Abs((turn - MathF.Floor(turn)) * 6f - 3f);
            float pure = Math.Clamp(phase - 1f, 0f, 1f);
            return 1f + (pure - 1f) * 0.72f;
        }

        private static float FullCoverageBandWeight(float hue, float center, float chroma)
        {
            float distance = MathF.Abs(WrapAngle(hue - center));
            float hueWeight = 1f - SmoothStep(0f, 85f * DegToRad, distance);
            float chromaWeight = SmoothStep(0.005f, 0.03f, chroma);
            return hueWeight * chromaWeight;
        }

        private static float WrapAngle(float angle)
        {
            float wrapped = (angle + MathF.PI) % (2f * MathF.PI);
            if (wrapped < 0f) wrapped += 2f * MathF.PI;
            return wrapped - MathF.PI;
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // Skin classification in CIE Lab (D65), as in the upstream LCH_CLASSIFIERS.
        private static float SkinBandWeight(float lr, float lg, float lb)
        {
            float cr = Math.Clamp(lr, 0f, 1f);
            float cg = Math.Clamp(lg, 0f, 1f);
            float cb = Math.Clamp(lb, 0f, 1f);
            float x = (0.4124564f * cr + 0.3575761f * cg + 0.1804375f * cb) / 0.95047f;
            float y = 0.2126729f * cr + 0.7151522f * cg + 0.0721750f * cb;
            float z = (0.0193339f * cr + 0.1191920f * cg + 0.9503041f * cb) / 1.08883f;
            float fx = LabCompanding(x);
            float fy = LabCompanding(y);
            float fz = LabCompanding(z);
            float l = 116f * fy - 16f;
            float labA = 500f * (fx - fy);
            float labB = 200f * (fy - fz);
            float h = MathF.Atan2(labB, labA);
            float c = MathF.Sqrt(labA * labA + labB * labB);

            const float core = 1f;
            const float extended = 0.67f;
            const float transition = 0.33f;
            float w = 0f;
            w = MathF.Max(w, SkinCase(l, h, c, 85f, 100f, 0.73f, 1.23f, 8f, 22f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 92f, 100f, 0.80f, 1.65f, 7f, 15f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 92f, 100f, -0.10f, 1.65f, 7f, 18f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 85f, 92f, 0.70f, 1.40f, 7f, 34f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 85f, 92f, 0.00f, 1.65f, 7f, 43f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 70f, 85f, 0.40f, 1.29f, 8f, 50f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 70f, 85f, -0.18f, 1.50f, 7f, 56f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 70f, 85f, -0.18f, 1.65f, 7f, 63f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 52f, 70f, 0.30f, 1.37f, 11f, 47f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 52f, 70f, -0.18f, 1.50f, 7f, 56f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 52f, 70f, -0.18f, 1.65f, 7f, 63f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 35f, 52f, 0.30f, 1.27f, 13f, 44f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 35f, 52f, -0.18f, 1.50f, 7f, 56f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 35f, 52f, -0.18f, 1.65f, 7f, 63f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 20f, 35f, 0.30f, 1.22f, 7f, 40f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 20f, 35f, -0.18f, 1.50f, 7f, 56f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 20f, 35f, -0.18f, 1.65f, 7f, 63f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 10f, 20f, -0.20f, 1.05f, 8f, 28f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 10f, 20f, -0.18f, 1.00f, 7f, 40f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 10f, 20f, -0.18f, 1.60f, 7f, 50f, transition));
            w = MathF.Max(w, SkinCase(l, h, c, 0f, 10f, -0.18f, 1.00f, 8f, 28f, core));
            w = MathF.Max(w, SkinCase(l, h, c, 0f, 10f, -0.18f, 1.00f, 7f, 40f, extended));
            w = MathF.Max(w, SkinCase(l, h, c, 0f, 10f, -0.18f, 1.60f, 7f, 50f, transition));
            return w;
        }

        private static float SkinCase(
            float l, float h, float c,
            float lMin, float lMax, float hMin, float hMax, float cMin, float cMax, float weight)
        {
            bool inside = l >= lMin && l < lMax && h >= hMin && h < hMax && c >= cMin && c < cMax;
            return inside ? weight : 0f;
        }

        private static float LabCompanding(float t) =>
            t >= 0.008856f ? MathF.Cbrt(t) : 7.787037f * t + 16f / 116f;
    }
}
