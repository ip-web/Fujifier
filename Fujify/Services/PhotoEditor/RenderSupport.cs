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
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Render-math helpers shared by the GreyCard mapping, curve controls
    /// and tests: decoded-linear geometry, optical correction, base lift and
    /// the small signal helpers the editor keeps in C#.
    /// </summary>
    internal static class RenderSupport
    {
        internal const float MiddleGray = 0.18f;
        internal const int ToneLutSize = 4097;
        internal const float ToneLutMaxEv = 32f;
        internal const int DisplayToneLutSize = 1025;
        internal const int ToneCurveLutSteps = 1024;

        public static DecodedLinearRaw DownsampleLinearRaw(DecodedLinearRaw src, int maxEdge = 120)
        {
            int maxDim = Math.Max(src.Width, src.Height);
            if (maxDim <= maxEdge || maxEdge < 8)
            {
                return src;
            }

            double scale = (double)maxEdge / maxDim;
            int dstW = Math.Max(8, (int)Math.Round(src.Width * scale));
            int dstH = Math.Max(8, (int)Math.Round(src.Height * scale));
            float[] dst = new float[dstW * dstH * 3];
            float[] sPx = src.Pixels;
            int sW = src.Width;
            int sH = src.Height;

            Parallel.For(0, dstH, y =>
            {
                int sy0 = Math.Clamp((int)Math.Floor(y * (double)sH / dstH), 0, sH - 1);
                int sy1 = Math.Clamp((int)Math.Ceiling((y + 1) * (double)sH / dstH), sy0 + 1, sH);
                for (int x = 0; x < dstW; x++)
                {
                    int sx0 = Math.Clamp((int)Math.Floor(x * (double)sW / dstW), 0, sW - 1);
                    int sx1 = Math.Clamp((int)Math.Ceiling((x + 1) * (double)sW / dstW), sx0 + 1, sW);

                    float sumR = 0f, sumG = 0f, sumB = 0f;
                    int count = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                    {
                        int row = sy * sW;
                        for (int sx = sx0; sx < sx1; sx++)
                        {
                            int sIdx = (row + sx) * 3;
                            sumR += sPx[sIdx];
                            sumG += sPx[sIdx + 1];
                            sumB += sPx[sIdx + 2];
                            count++;
                        }
                    }

                    float inv = count > 0 ? 1f / count : 1f;
                    int dIdx = (y * dstW + x) * 3;
                    dst[dIdx] = sumR * inv;
                    dst[dIdx + 1] = sumG * inv;
                    dst[dIdx + 2] = sumB * inv;
                }
            });

            return new DecodedLinearRaw(
                dst, dstW, dstH,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static DecodedLinearRaw ResampleRegionLinearRaw(
            DecodedLinearRaw src,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            int dstW,
            int dstH,
            CancellationToken ct = default)
        {
            int x0 = Math.Clamp(roiX, 0, Math.Max(0, src.Width - 1));
            int y0 = Math.Clamp(roiY, 0, Math.Max(0, src.Height - 1));
            int sW = Math.Clamp(roiW, 1, src.Width - x0);
            int sH = Math.Clamp(roiH, 1, src.Height - y0);
            dstW = Math.Clamp(dstW, 8, sW);
            dstH = Math.Clamp(dstH, 8, sH);

            float[] dst = new float[dstW * dstH * 3];
            float[] sPx = src.Pixels;
            int srcFullW = src.Width;

            Parallel.For(0, dstH, y =>
            {
                if (ct.IsCancellationRequested) return;
                int sy0 = y0 + Math.Clamp((int)Math.Floor(y * (double)sH / dstH), 0, sH - 1);
                int sy1 = y0 + Math.Clamp((int)Math.Ceiling((y + 1) * (double)sH / dstH), sy0 - y0 + 1, sH);
                for (int x = 0; x < dstW; x++)
                {
                    int sx0 = x0 + Math.Clamp((int)Math.Floor(x * (double)sW / dstW), 0, sW - 1);
                    int sx1 = x0 + Math.Clamp((int)Math.Ceiling((x + 1) * (double)sW / dstW), sx0 - x0 + 1, sW);

                    float sumR = 0f, sumG = 0f, sumB = 0f;
                    int count = 0;
                    for (int sy = sy0; sy < sy1; sy++)
                    {
                        int row = sy * srcFullW;
                        for (int sx = sx0; sx < sx1; sx++)
                        {
                            int sIdx = (row + sx) * 3;
                            sumR += sPx[sIdx];
                            sumG += sPx[sIdx + 1];
                            sumB += sPx[sIdx + 2];
                            count++;
                        }
                    }

                    float inv = count > 0 ? 1f / count : 1f;
                    int dIdx = (y * dstW + x) * 3;
                    dst[dIdx] = sumR * inv;
                    dst[dIdx + 1] = sumG * inv;
                    dst[dIdx + 2] = sumB * inv;
                }
            });

            return new DecodedLinearRaw(
                dst, dstW, dstH,
                src.WbCoeffs, src.CamToSrgb,
                src.BaselineExposureEv, src.Orientation, src.IsMonochrome);
        }

        public static float ComputeBaseLiftEv(DecodedLinearRaw raw, int fujiDevelopmentDr)
        {
            float lift = raw.BaselineExposureEv;
            if (fujiDevelopmentDr is 200 or 400)
            {
                lift += MathF.Log2(fujiDevelopmentDr / 100f);
            }
            return float.IsFinite(lift) ? Math.Clamp(lift, -6f, 6f) : 0f;
        }

        public static float EstimateAutoExposureEv(DecodedLinearRaw raw, float baseLiftEv)
        {
            float[] px = raw.Pixels;
            int totalPixels = raw.Width * raw.Height;
            if (totalPixels == 0) return 0f;

            float baseGain = MathF.Pow(2f, baseLiftEv);
            int stride = Math.Max(1, totalPixels / 16384);

            double logSum = 0.0;
            int count = 0;
            float maxLum = 0f;

            for (int i = 0; i < totalPixels; i += stride)
            {
                int idx = i * 3;
                float y = (0.2126f * px[idx] + 0.7152f * px[idx + 1] + 0.0722f * px[idx + 2]) * baseGain;
                if (y > 0.0005f && y < 4.0f && float.IsFinite(y))
                {
                    logSum += Math.Log(y);
                    count++;
                }
                if (y > maxLum && float.IsFinite(y)) maxLum = y;
            }

            if (count < 16) return 0f;

            double geoMean = Math.Exp(logSum / count);
            if (geoMean <= 1e-6) return 0f;

            double targetEv = Math.Log2(MiddleGray / geoMean);
            // Soft-limit highlight protection: avoid blowing out bright scenes when lifting shadows
            if (maxLum > 0.01f && targetEv > 0)
            {
                double headroomEv = Math.Log2(1.6 / maxLum);
                if (headroomEv > -0.5)
                {
                    targetEv = Math.Min(targetEv, Math.Max(0.0, headroomEv + 0.5));
                }
            }

            return Math.Clamp((float)Math.Round(targetEv * 20.0) / 20f, -2.5f, 2.5f);
        }

        public static DecodedLinearRaw ApplyOpticalLensCorrectionIfEnabled(DecodedLinearRaw raw, RawEditParameters p)
        {
            if (p.LensCorrectionMode == LensCorrectionMode.Off)
            {
                return raw;
            }

            bool hasProfile = !string.IsNullOrWhiteSpace(p.LensProfileMaker) &&
                              !string.IsNullOrWhiteSpace(p.LensProfileModel);
            bool profileFixes = hasProfile &&
                                (p.LensFixDistortion || p.LensFixChromaticAberration || p.LensFixVignetting);
            bool hasManualSliders = p.LensCorrectionMode == LensCorrectionMode.Manual &&
                                    (MathF.Abs(p.LensManualDistortion) > 1e-4f ||
                                     MathF.Abs(p.LensManualCaRed) > 1e-4f ||
                                     MathF.Abs(p.LensManualCaBlue) > 1e-4f ||
                                     MathF.Abs(p.LensManualVignette) > 1e-4f);

            if (!profileFixes && !hasManualSliders)
            {
                return raw;
            }

            return DngLabNative.ApplyLensCorrection(
                raw,
                p.LensCropFactor,
                p.LensFocalLengthMm,
                p.LensAperture,
                hasProfile ? p.LensProfileMaker : null,
                hasProfile ? p.LensProfileModel : null,
                enableDistortion: hasProfile && p.LensFixDistortion,
                distortionAmount: p.LensDistortionAmount,
                enableTca: hasProfile && p.LensFixChromaticAberration,
                enableVignetting: hasProfile && p.LensFixVignetting,
                vignetteAmount: p.LensVignetteAmount,
                manualDistortion: p.LensCorrectionMode == LensCorrectionMode.Manual ? p.LensManualDistortion : 0f,
                manualCaRed: p.LensCorrectionMode == LensCorrectionMode.Manual ? p.LensManualCaRed : 0f,
                manualCaBlue: p.LensCorrectionMode == LensCorrectionMode.Manual ? p.LensManualCaBlue : 0f,
                manualVignette: p.LensCorrectionMode == LensCorrectionMode.Manual ? p.LensManualVignette : 0f,
                constrainCrop: p.LensConstrainCrop);
        }

        internal static float ComputeHighlightLastSlope(float highlights, float whites)
        {
            static float Amount(float val)
            {
                float t = MathF.Abs(val) / 100f;
                return 0.4f * t + 0.6f * t * t;
            }
            float hPos = highlights > 0f ? Amount(highlights) : 0f;
            float wPos = whites > 0f ? Amount(whites) : 0f;
            return MathF.Pow(2f, 0.9f * hPos + 1.2f * wPos);
        }

        internal static float[] BuildHighlightCurveLut(float highlights, float whites, out float lastSlope)
        {
            float[] mapped = new float[ToneLutSize];
            float step = ToneLutMaxEv / (ToneLutSize - 1);

            static float Amount(float val)
            {
                float t = MathF.Abs(val) / 100f;
                return 0.4f * t + 0.6f * t * t;
            }

            float hNeg = highlights < 0f ? Amount(highlights) : 0f;
            float hPos = highlights > 0f ? Amount(highlights) : 0f;
            float wNeg = whites < 0f ? Amount(whites) : 0f;
            float wPos = whites > 0f ? Amount(whites) : 0f;

            float prevSlope = 1f;
            mapped[0] = 0f;
            for (int i = 0; i < ToneLutSize; i++)
            {
                float axis = i * step;
                float highZone = Smoothstep(axis / 2f);
                float whiteZone = Smoothstep((axis - 1.75f) / 1.0f);
                float highWindow = highZone * (1f - Smoothstep((axis - 2f) / 3f));
                float whiteWindow = whiteZone * (1f - Smoothstep((axis - 3f) / 2.5f));
                float reduction = 0.75f * hNeg * highWindow + wNeg * whiteWindow;
                float slope = (0.18f + 0.82f * MathF.Pow(2f, -4f * reduction)) *
                              MathF.Pow(2f, 0.9f * hPos * highZone + 1.2f * wPos * whiteZone);

                if (i > 0)
                {
                    mapped[i] = mapped[i - 1] + 0.5f * (prevSlope + slope) * step;
                }
                prevSlope = slope;
            }

            lastSlope = prevSlope;
            return mapped;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Smoothstep(float v)
        {
            float t = Math.Clamp(v, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        internal static float[] BuildDisplayToneLut(float contrast, float whites, float blacks)
        {
            float c = Math.Clamp(contrast / 100f, -1f, 1f) * 0.78f;
            float wAmt = Math.Clamp(whites / 100f, -1f, 1f);
            float bAmt = Math.Clamp(blacks / 100f, -1f, 1f);

            float[] perChannelLut = new float[DisplayToneLutSize];
            const float middleGreySrgb = 0.46f;

            for (int i = 0; i < DisplayToneLutSize; i++)
            {
                float v = i / (float)(DisplayToneLutSize - 1);

                // 1. Perceptual Contrast S-curve anchored at 0, middle grey, and 1
                if (MathF.Abs(c) > 0.001f)
                {
                    float sEnv = 1f - MathF.Pow(2f * v - 1f, 2f);
                    v = Math.Clamp(v + c * 0.32f * (v - middleGreySrgb) * sEnv, 0f, 1f);
                }

                // 2. Whites: moves the display white point & upper highlights cleanly without dragging shadows
                if (MathF.Abs(wAmt) > 0.001f)
                {
                    float up = Smoothstep((v - 0.36f) / 0.64f);
                    if (wAmt > 0f)
                    {
                        v = Math.Clamp(v + (wAmt * 0.16f * up) * (1f - 0.35f * v), 0f, 1f);
                        v = Math.Clamp(v * (1f + 0.12f * wAmt * up * (1f - v)), 0f, 1f);
                    }
                    else
                    {
                        v = Math.Clamp(v + wAmt * 0.18f * up * (0.45f + 0.55f * v), 0f, 1f);
                    }
                }

                // 3. Blacks: linear-light soft-knee toe + low-tone perceptual curve (crucial for F-Log2 LUTs!)
                if (MathF.Abs(bAmt) > 0.001f)
                {
                    float lin = FLog2ColorPipeline.SrgbToLinearChannel(v);
                    if (bAmt < 0f)
                    {
                        float k = -bAmt * 0.052f;
                        const float e = 0.004f;
                        static float Soft(float x, float kk, float ee) =>
                            0.5f * ((x - kk) + MathF.Sqrt((x - kk) * (x - kk) + ee * ee));

                        float s0 = Soft(0f, k, e);
                        float s1 = Soft(1f, k, e);
                        float denom = MathF.Max(1e-5f, s1 - s0);
                        lin = Math.Clamp((Soft(lin, k, e) - s0) / denom, 0f, 1f);
                        v = FLog2ColorPipeline.LinearToSrgbChannel(lin);
                        float lo = 1f - Smoothstep(v / 0.44f);
                        v = Math.Clamp(v - (-bAmt) * 0.075f * lo * MathF.Min(1f, v * 2.2f), 0f, 1f);
                    }
                    else
                    {
                        float k = bAmt * 0.042f;
                        lin = Math.Clamp(k + (1f - k) * lin, 0f, 1f);
                        v = FLog2ColorPipeline.LinearToSrgbChannel(lin);
                        float lo = 1f - Smoothstep(v / 0.42f);
                        v = Math.Clamp(v + bAmt * 0.065f * lo * (1f - v), 0f, 1f);
                    }
                }

                perChannelLut[i] = Math.Clamp(v, 0f, 1f);
            }

            return perChannelLut;
        }

        internal static void ResolveGrainParams(RawEditParameters p, out float amount, out float size, out float roughness)
        {
            if (p.GrainAmount > 0.5f)
            {
                amount = Math.Clamp(p.GrainAmount, 0f, 100f);
                size = Math.Clamp(p.GrainSizeNumeric, 0f, 100f);
                roughness = Math.Clamp(p.GrainRoughness, 0f, 100f);
                return;
            }
            if (p.Grain != EffectStrength.Off)
            {
                amount = p.Grain == EffectStrength.Weak ? 32f : 65f;
                size = p.GrainSize == GrainSizeOption.Small ? 20f : 65f;
                roughness = 50f;
                return;
            }
            amount = 0f;
            size = 25f;
            roughness = 50f;
        }

        public static float[] BuildToneCurveLut1D(IReadOnlyList<ToneCurvePoint>? points)
        {
            var lut = new float[ToneCurveLutSteps + 1];
            if (points == null || points.Count < 2 || RawEditParameters.IsIdentityCurve(points))
            {
                for (int i = 0; i <= ToneCurveLutSteps; i++)
                {
                    lut[i] = i / (float)ToneCurveLutSteps;
                }
                return lut;
            }

            var cleaned = new List<ToneCurvePoint>(points.Count);
            foreach (var pt in points)
            {
                cleaned.Add(new ToneCurvePoint(Math.Clamp(pt.X, 0f, 1f), Math.Clamp(pt.Y, 0f, 1f)));
            }
            cleaned.Sort((a, b) => a.X.CompareTo(b.X));

            var sorted = new List<ToneCurvePoint>(cleaned.Count) { cleaned[0] };
            for (int i = 1; i < cleaned.Count; i++)
            {
                if (cleaned[i].X - sorted[^1].X > 1e-4f)
                {
                    sorted.Add(cleaned[i]);
                }
                else
                {
                    sorted[^1] = cleaned[i];
                }
            }

            if (sorted.Count < 2)
            {
                float constantY = sorted.Count == 1 ? sorted[0].Y : 0f;
                Array.Fill(lut, constantY);
                return lut;
            }

            int n = sorted.Count;
            float[] xs = new float[n];
            float[] ys = new float[n];
            for (int i = 0; i < n; i++)
            {
                xs[i] = sorted[i].X;
                ys[i] = sorted[i].Y;
            }

            float[] delta = new float[n - 1];
            for (int k = 0; k < n - 1; k++)
            {
                delta[k] = (ys[k + 1] - ys[k]) / MathF.Max(1e-5f, xs[k + 1] - xs[k]);
            }

            float[] m = new float[n];
            m[0] = delta[0];
            m[n - 1] = delta[n - 2];
            for (int k = 1; k < n - 1; k++)
            {
                m[k] = delta[k - 1] * delta[k] <= 0f ? 0f : 0.5f * (delta[k - 1] + delta[k]);
            }

            // Fritsch-Carlson overshoot guard
            for (int k = 0; k < n - 1; k++)
            {
                if (MathF.Abs(delta[k]) < 1e-6f)
                {
                    m[k] = 0f;
                    m[k + 1] = 0f;
                }
                else
                {
                    float alpha = m[k] / delta[k];
                    float beta = m[k + 1] / delta[k];
                    float r2 = alpha * alpha + beta * beta;
                    if (r2 > 9f)
                    {
                        float tau = 3f / MathF.Sqrt(r2);
                        m[k] = tau * alpha * delta[k];
                        m[k + 1] = tau * beta * delta[k];
                    }
                }
            }

            int seg = 0;
            for (int i = 0; i <= ToneCurveLutSteps; i++)
            {
                float t = i / (float)ToneCurveLutSteps;
                if (t <= xs[0])
                {
                    lut[i] = ys[0];
                    continue;
                }
                if (t >= xs[n - 1])
                {
                    lut[i] = ys[n - 1];
                    continue;
                }

                while (seg < n - 2 && t > xs[seg + 1])
                {
                    seg++;
                }

                float hSeg = xs[seg + 1] - xs[seg];
                float u = hSeg > 1e-6f ? (t - xs[seg]) / hSeg : 0f;
                float u2 = u * u;
                float u3 = u2 * u;
                float h00 = 2f * u3 - 3f * u2 + 1f;
                float h10 = u3 - 2f * u2 + u;
                float h01 = -2f * u3 + 3f * u2;
                float h11 = u3 - u2;
                lut[i] = Math.Clamp(h00 * ys[seg] + h10 * hSeg * m[seg] + h01 * ys[seg + 1] + h11 * hSeg * m[seg + 1], 0f, 1f);
            }

            return lut;
        }

        public static float ComputeNormalizedBaseLiftEv(
            string? rawPath, DecodedLinearRaw raw, int fujiDevelopmentDr,
            OfficialLutService? lutService = null)
        {
            lutService ??= new OfficialLutService();
            float metaLift = ComputeBaseLiftEv(raw, fujiDevelopmentDr);
            if (string.IsNullOrEmpty(rawPath) || raw.Width * raw.Height == 0)
            {
                return metaLift;
            }

            float refOffset = EstimateReferenceExposureOffsetEv(rawPath, raw, metaLift, lutService);
            return Math.Clamp(metaLift + refOffset, -14f, 5f);
        }

        private static float EstimateLinearMedianLuminance(DecodedLinearRaw raw, float metaLiftEv)
        {
            int totalPixels = raw.Width * raw.Height;
            if (totalPixels <= 0) return 0f;
            int stride = Math.Max(1, totalPixels / 512);
            float baseGain = MathF.Pow(2f, metaLiftEv);
            var lums = new List<float>(512);
            float[] src = raw.Pixels;
            for (int i = 0; i < totalPixels; i += stride)
            {
                int idx = i * 3;
                float r = src[idx] * baseGain;
                float g = src[idx + 1] * baseGain;
                float b = src[idx + 2] * baseGain;
                float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                if (float.IsFinite(lum))
                {
                    lums.Add(MathF.Max(0f, lum));
                }
            }
            if (lums.Count == 0) return 0f;
            lums.Sort();
            return lums[lums.Count / 2];
        }

        private static float EstimateReferenceExposureOffsetEv(
            string rawPath, DecodedLinearRaw raw, float metaLiftEv,
            OfficialLutService lutService)
        {
            try
            {
                float fallbackOffset = 0.85f;
                float rawMedianLum = EstimateLinearMedianLuminance(raw, metaLiftEv);
                if (rawMedianLum > 0.45f)
                {
                    // Guard against DNGs whose WhiteLevel/scaling leaves linear pixels > 1.0 (e.g. 16x-64x too bright).
                    fallbackOffset = (float)Math.Clamp(Math.Log2(0.18 / rawMedianLum), -12.0, 0.85);
                }

                byte[]? jpegBytes = ThumbnailService.TryExtractEmbeddedJpeg(rawPath);
                if (jpegBytes == null || jpegBytes.Length == 0)
                {
                    // Fallback photographic headroom offset when no embedded preview is present
                    return fallbackOffset;
                }

                float[]? previewLuma = ExtractPreviewLumaSamples(jpegBytes, maxDim: 160);
                if (previewLuma == null || previewLuma.Length < 64)
                {
                    return fallbackOffset;
                }

                const int quantileCount = 33;
                float[] targetQuantiles = ComputeQuantiles(previewLuma, quantileCount);
                bool[] valid = new bool[quantileCount];
                int validCount = 0;
                for (int i = 0; i < quantileCount; i++)
                {
                    if (targetQuantiles[i] > 0.05f && targetQuantiles[i] < 0.92f)
                    {
                        valid[i] = true;
                        validCount++;
                    }
                }
                if (validCount < 5)
                {
                    return fallbackOffset;
                }

                // Sample ~1024 RGB pixels evenly from the RAW linear buffer in camera As-Shot WB
                int totalPixels = raw.Width * raw.Height;
                int stride = Math.Max(1, totalPixels / 1024);
                int sampleCount = (totalPixels + stride - 1) / stride;
                float[] srcRgb = raw.Pixels;
                float[] sampleR = new float[sampleCount];
                float[] sampleG = new float[sampleCount];
                float[] sampleB = new float[sampleCount];
                float baseGain = MathF.Pow(2f, metaLiftEv);

                int n = 0;
                for (int i = 0; i < totalPixels && n < sampleCount; i += stride)
                {
                    int idx = i * 3;
                    sampleR[n] = srcRgb[idx] * baseGain;
                    sampleG[n] = srcRgb[idx + 1] * baseGain;
                    sampleB[n] = srcRgb[idx + 2] * baseGain;
                    n++;
                }

                LutCube3D? proviaLut = null;
                try
                {
                    if (lutService.ResolveLutFilePath(FilmProfileId.Provia) != null)
                    {
                        proviaLut = lutService.LoadLut(FilmProfileId.Provia);
                    }
                }
                catch { }

                float[] candidateLuma = new float[n];
                double EvalLoss(double ev)
                {
                    float gain = MathF.Pow(2f, (float)ev);
                    for (int i = 0; i < n; i++)
                    {
                        float r = sampleR[i] * gain;
                        float g = sampleG[i] * gain;
                        float b = sampleB[i] * gain;
                        float oR, oG, oB;
                        if (proviaLut != null)
                        {
                            FLog2ColorPipeline.ApplyOfficialLutPixel(proviaLut, r, g, b, out oR, out oG, out oB);
                        }
                        else
                        {
                            oR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                            oG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                            oB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                        }
                        candidateLuma[i] = 0.2126f * oR + 0.7152f * oG + 0.0722f * oB;
                    }

                    float[] q = ComputeQuantiles(candidateLuma, quantileCount);
                    double mse = 0.0;
                    for (int j = 0; j < quantileCount; j++)
                    {
                        if (!valid[j]) continue;
                        double d = q[j] - targetQuantiles[j];
                        mse += d * d;
                    }
                    return mse / validCount;
                }

                // Coarse scan covering [-1.25 .. +2.50], widened downward if the decoded linear buffer is over-scaled
                double minScanEv = rawMedianLum > 0.45f
                    ? Math.Clamp(Math.Log2(0.18 / rawMedianLum) - 2.5, -12.0, -1.25)
                    : -1.25;
                double bestEv = minScanEv < -1.25 ? Math.Clamp(Math.Log2(0.18 / rawMedianLum), minScanEv, 2.5) : 0.0;
                double bestLoss = EvalLoss(bestEv);
                for (double ev = minScanEv; ev <= 2.5001; ev += 0.25)
                {
                    double loss = EvalLoss(ev);
                    if (loss < bestLoss)
                    {
                        bestLoss = loss;
                        bestEv = ev;
                    }
                }

                // Golden-section refinement around bestEv +/- 0.30 EV
                double lo = Math.Max(minScanEv - 0.25, bestEv - 0.30);
                double hi = Math.Min(2.75, bestEv + 0.30);
                const double invPhi = 0.6180339887498949;
                double x1 = hi - invPhi * (hi - lo);
                double x2 = lo + invPhi * (hi - lo);
                double f1 = EvalLoss(x1);
                double f2 = EvalLoss(x2);

                for (int iter = 0; iter < 10; iter++)
                {
                    if (f1 < f2)
                    {
                        hi = x2;
                        x2 = x1;
                        f2 = f1;
                        x1 = hi - invPhi * (hi - lo);
                        f1 = EvalLoss(x1);
                    }
                    else
                    {
                        lo = x1;
                        x1 = x2;
                        f1 = f2;
                        x2 = lo + invPhi * (hi - lo);
                        f2 = EvalLoss(x2);
                    }
                }

                double finalEv = f1 < f2 ? x1 : x2;
                double finalLoss = Math.Min(f1, f2);
                double zeroLoss = EvalLoss(0.0);
                if (finalLoss >= zeroLoss)
                {
                    return 0f;
                }

                return (float)(Math.Round(finalEv * 20.0) / 20.0);
            }
            catch
            {
                return 0.85f;
            }
        }

        private static float[]? ExtractPreviewLumaSamples(byte[] jpegBytes, int maxDim)
        {
            using var ms = new MemoryStream(jpegBytes);
            using var codec = SKCodec.Create(ms);
            if (codec == null) return null;

            int origMax = Math.Max(codec.Info.Width, codec.Info.Height);
            if (origMax <= 0) return null;

            SKBitmap? bmp = null;
            try
            {
                if (origMax > maxDim)
                {
                    var scaled = codec.GetScaledDimensions((float)maxDim / origMax);
                    var info = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
                    bmp = SKBitmap.Decode(codec, info);
                }
                bmp ??= SKBitmap.Decode(codec);
                if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return null;

                int w = bmp.Width;
                int h = bmp.Height;
                int step = Math.Max(1, (w * h) / 2048);
                int count = (w * h + step - 1) / step;
                float[] luma = new float[count];
                int n = 0;
                for (int p = 0; p < w * h && n < count; p += step)
                {
                    var c = bmp.GetPixel(p % w, p / w);
                    luma[n++] = (0.2126f * c.Red + 0.7152f * c.Green + 0.0722f * c.Blue) / 255f;
                }
                return n == count ? luma : luma[..n];
            }
            finally
            {
                bmp?.Dispose();
            }
        }

        private static float[] ComputeQuantiles(float[] values, int count)
        {
            float[] sorted = (float[])values.Clone();
            Array.Sort(sorted);
            float[] quantiles = new float[count];
            int last = sorted.Length - 1;
            for (int i = 0; i < count; i++)
            {
                float rank = 0.04f + (0.92f * i) / (count - 1);
                float pos = rank * last;
                int i0 = (int)pos;
                int i1 = Math.Min(last, i0 + 1);
                float frac = pos - i0;
                quantiles[i] = sorted[i0] + frac * (sorted[i1] - sorted[i0]);
            }
            return quantiles;
        }

        /// <summary>
    }
}
