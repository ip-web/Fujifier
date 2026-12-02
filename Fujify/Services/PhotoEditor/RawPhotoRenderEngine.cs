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
using SkiaSharp;

namespace Fujify.Services.PhotoEditor
{
    public enum PhotoExportFormat
    {
        Jpeg,
        Heic,
        Tiff,
        Dng,
        Png
    }

    public enum EditorPostExportAction
    {
        DoNothing,
        OpenFolder,
        OpenImage
    }

    public sealed class RenderedPhotoResult
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] BgraBytes { get; }
        public int[] HistR { get; }
        public int[] HistG { get; }
        public int[] HistB { get; }
        public int[] HistLuma { get; }

        public RenderedPhotoResult(
            int width,
            int height,
            byte[] bgraBytes,
            int[] histR,
            int[] histG,
            int[] histB,
            int[] histLuma)
        {
            Width = width;
            Height = height;
            BgraBytes = bgraBytes;
            HistR = histR;
            HistG = histG;
            HistB = histB;
            HistLuma = histLuma;
        }
    }

    /// <summary>
    /// High-performance parallel float32 RAW development &amp; F-Log2 LUT rendering engine.
    /// Operates directly on unclipped Linear sRGB (D65) sensor data decoded by dnglab_ffi.
    /// </summary>
    public sealed class RawPhotoRenderEngine
    {
        internal const float MiddleGray = 0.18f;
        internal const int ToneLutSize = 4097;
        internal const float ToneLutMaxEv = 32f;

        private readonly OfficialLutService _lutService;
        private readonly object _stageCacheLock = new();
        private readonly StageCacheBucket _draftCache = new();
        private readonly StageCacheBucket _displayCache = new();
        private readonly StageCacheBucket _fullCache = new();

        private sealed class StageCacheBucket
        {
            public LinBaseCacheKey? LinBaseKey;
            public float LinBaseExposureEv;
            public float[]? LinBaseBuf;
            public StageACacheKey? StageAKey;
            public float[]? FLog2Buf;
            public float[]? RefFLog2Buf;
            public int DehazePreKeyHash;
            public DecodedLinearRaw? DehazeRaw;
            public float[]? DehazeDarkBuf;
            public float DehazeAirlight;
            public PreMaskCacheKey? PreMaskKey;
            public float[]? PreMaskBuf;
            public PostMaskCacheKey? PostMaskKey;
            public float[]? PostMaskBuf;
            public int PostColorSig;
            public PostMaskCacheKey? PostColorKey;
            public float[]? PostColorBuf;

            public int TexSig;
            public int TexRadius;
            public float[]? TexLuma;
            public float[]? TexBlurred;

            public int ClarSig;
            public int ClarRadius;
            public float[]? ClarLuma;
            public float[]? ClarBlurred;

            public int ShpSig;
            public int ShpRadius;
            public float[]? ShpLuma;
            public float[]? ShpBlurred;

            public LinBaseCacheKey? LogLumaKey;
            public int LogLumaW;
            public int LogLumaH;
            public float[]? LogLumaBuf;
            public int LogTexRadius;
            public float[]? LogTexBlurred;
            public int LogClarRadius;
            public float[]? LogClarBlurred;
            public int LogShpRadius;
            public float[]? LogShpBlurred;
        }

        private sealed record LinBaseCacheKey(
            DecodedLinearRaw Raw,
            float BaseLiftEv,
            float AsShotKelvin,
            float AsShotTint,
            WhiteBalancePreset WhiteBalance,
            float TemperatureKelvin,
            float Tint,
            int WbShiftRed,
            int WbShiftBlue,
            int NrSignature,
            MonoColorFilter MonoFilter);

        private sealed record PostMaskCacheKey(
            PreMaskCacheKey PreMaskKey,
            bool IsCroppedCanvas,
            float CropLeft,
            float CropTop,
            float CropWidth,
            float CropHeight,
            int MasksSignature);

        private sealed record PreMaskCacheKey(
            DecodedLinearRaw Raw,
            float BaseLiftEv,
            float AsShotKelvin,
            float AsShotTint,
            WhiteBalancePreset WhiteBalance,
            float TemperatureKelvin,
            float Tint,
            int WbShiftRed,
            int WbShiftBlue,
            float ExposureEv,
            float Contrast,
            float Highlights,
            float Shadows,
            float Whites,
            float Blacks,
            int DynamicRange,
            int NrSignature,
            MonoColorFilter MonoFilter,
            FilmProfileId FilmProfile,
            string? CustomLutId,
            float LutStrength,
            float Dehaze,
            int CurveSignature,
            int CalibrationSignature);

        private sealed record StageACacheKey(
            DecodedLinearRaw Raw,
            float BaseLiftEv,
            float AsShotKelvin,
            float AsShotTint,
            WhiteBalancePreset WhiteBalance,
            float TemperatureKelvin,
            float Tint,
            int WbShiftRed,
            int WbShiftBlue,
            float ExposureEv,
            float Contrast,
            float Highlights,
            float Shadows,
            float Whites,
            float Blacks,
            int DynamicRange,
            int NrSignature,
            MonoColorFilter MonoFilter,
            bool NeedsHuePreservation,
            int CalibrationSignature);

        public RawPhotoRenderEngine(OfficialLutService? lutService = null)
        {
            _lutService = lutService ?? new OfficialLutService();
        }

        public OfficialLutService LutService => _lutService;

        /// <summary>
        /// Downsamples a linear scene-referred RAW buffer cleanly using area averaging for fast miniature previews.
        /// </summary>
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

        /// <summary>
        /// Resamples a region of a linear RAW buffer to a target pixel size (e.g. physical viewport size) using area averaging.
        /// </summary>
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

        /// <summary>
        /// Computes metadata-based exposure lift (EV) from DNG BaselineExposure and Fujifilm DR capture mode.
        /// </summary>
        public static float ComputeBaseLiftEv(DecodedLinearRaw raw, int fujiDevelopmentDr)
        {
            float lift = raw.BaselineExposureEv;
            if (fujiDevelopmentDr is 200 or 400)
            {
                lift += MathF.Log2(fujiDevelopmentDr / 100f);
            }
            return float.IsFinite(lift) ? Math.Clamp(lift, -6f, 6f) : 0f;
        }

        /// <summary>
        /// Computes normalized default base EV so any camera's RAW data lands in the intended
        /// F-Log2 working exposure range at 0.00 EV slider, matching the camera's metered brightness
        /// via its embedded JPEG preview (one global scalar EV only; no preview pixels enter output).
        /// </summary>
        public float ComputeNormalizedBaseLiftEv(string? rawPath, DecodedLinearRaw raw, int fujiDevelopmentDr)
        {
            float metaLift = ComputeBaseLiftEv(raw, fujiDevelopmentDr);
            if (string.IsNullOrEmpty(rawPath) || raw.Width * raw.Height == 0)
            {
                return metaLift;
            }

            float refOffset = EstimateReferenceExposureOffsetEv(rawPath, raw, metaLift);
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

        private float EstimateReferenceExposureOffsetEv(string rawPath, DecodedLinearRaw raw, float metaLiftEv)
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
                    if (_lutService.ResolveLutFilePath(FilmProfileId.Provia) != null)
                    {
                        proviaLut = _lutService.LoadLut(FilmProfileId.Provia);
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
        /// Estimates an automatic exposure compensation (EV) that places scene middle-gray near 18% reflectance
        /// (~0.391 in F-Log2) without copying embedded JPEG tone curves.
        /// </summary>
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

        /// <summary>
        /// Renders the decoded linear RAW buffer into display BGRA8888 + RGB/Luma histograms.
        /// </summary>
        public RenderedPhotoResult Render(
            DecodedLinearRaw raw,
            RawEditParameters editParams,
            float baseLiftEv = 0f,
            float asShotKelvin = 5500f,
            float asShotTint = 0f,
            bool forceNeutralCompare = false,
            CancellationToken ct = default,
            bool isCroppedCanvas = true,
            string? overlayMaskId = null,
            PointColorTarget? visualizePointColor = null,
            MaskOverlayStyle overlayStyle = MaskOverlayStyle.Tint,
            bool visualizeSpots = false,
            bool isInteractiveDraft = false)
        {
            int w = raw.Width;
            int h = raw.Height;
            int pixelCount = w * h;

            float[] work = RenderToDisplaySrgbFloatCore(
                raw, editParams, baseLiftEv, asShotKelvin, asShotTint, forceNeutralCompare,
                originX: 0, originY: 0, fullWidth: w, fullHeight: h,
                useStageCache: visualizePointColor == null && !visualizeSpots,
                isCroppedCanvas: isCroppedCanvas, overlayMaskId: overlayMaskId, visualizePointColor: visualizePointColor,
                overlayStyle: overlayStyle, visualizeSpots: visualizeSpots, isInteractiveDraft: isInteractiveDraft, rentBuffer: true, ct: ct);

            byte[] bgra = new byte[pixelCount * 4];
            int[] histR = new int[256];
            int[] histG = new int[256];
            int[] histB = new int[256];
            int[] histL = new int[256];

            int processorCount = Math.Max(1, Environment.ProcessorCount);
            int chunkRows = Math.Max(16, h / (processorCount * 2));
            int numChunks = (h + chunkRows - 1) / chunkRows;

            object histLock = new();

            try
            {
                Parallel.For(0, numChunks, chunkIdx =>
                {
                    if (ct.IsCancellationRequested) return;
                    int yStart = chunkIdx * chunkRows;
                    int yEnd = Math.Min(h, yStart + chunkRows);

                    int[] localR = new int[256];
                    int[] localG = new int[256];
                    int[] localB = new int[256];
                    int[] localL = new int[256];
                    int histStride = isInteractiveDraft ? 4 : 1;

                    for (int y = yStart; y < yEnd; y++)
                    {
                        int rowBase = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int pIdx = (rowBase + x) * 3;
                            int bIdx = (rowBase + x) * 4;

                            byte r = FloatToByte(work[pIdx]);
                            byte g = FloatToByte(work[pIdx + 1]);
                            byte b = FloatToByte(work[pIdx + 2]);

                            bgra[bIdx] = b;
                            bgra[bIdx + 1] = g;
                            bgra[bIdx + 2] = r;
                            bgra[bIdx + 3] = 255;

                            if (((x ^ y) & (histStride - 1)) == 0)
                            {
                                localR[r]++;
                                localG[g]++;
                                localB[b]++;
                                int lum = (int)(0.2126f * r + 0.7152f * g + 0.0722f * b + 0.5f);
                                localL[Math.Clamp(lum, 0, 255)]++;
                            }
                        }
                    }

                    lock (histLock)
                    {
                        for (int i = 0; i < 256; i++)
                        {
                            histR[i] += localR[i];
                            histG[i] += localG[i];
                            histB[i] += localB[i];
                            histL[i] += localL[i];
                        }
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(work);
            }

            return new RenderedPhotoResult(w, h, bgra, histR, histG, histB, histL);
        }

        /// <summary>
        /// Renders a cropped viewport region from a full-resolution linear RAW buffer with halo padding
        /// so local filters (Noise Reduction, Clarity, Sharpness), Vignette, and Film Grain seamlessly match
        /// the full-image render without boundary artifacts.
        /// </summary>
        public RenderedPhotoResult RenderRegion(
            DecodedLinearRaw raw,
            RawEditParameters editParams,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            float baseLiftEv = 0f,
            float asShotKelvin = 5500f,
            float asShotTint = 0f,
            bool forceNeutralCompare = false,
            CancellationToken ct = default,
            bool isCroppedCanvas = true,
            string? overlayMaskId = null,
            PointColorTarget? visualizePointColor = null,
            MaskOverlayStyle overlayStyle = MaskOverlayStyle.Tint,
            bool visualizeSpots = false,
            bool isInteractiveDraft = false)
        {
            int x0 = Math.Clamp(roiX, 0, Math.Max(0, raw.Width - 1));
            int y0 = Math.Clamp(roiY, 0, Math.Max(0, raw.Height - 1));
            int wOut = Math.Clamp(roiW, 1, raw.Width - x0);
            int hOut = Math.Clamp(roiH, 1, raw.Height - y0);

            const int pad = 32;
            int cropX = Math.Max(0, x0 - pad);
            int cropY = Math.Max(0, y0 - pad);
            int cropRight = Math.Min(raw.Width, x0 + wOut + pad);
            int cropBottom = Math.Min(raw.Height, y0 + hOut + pad);
            int cropW = cropRight - cropX;
            int cropH = cropBottom - cropY;

            float[] cropPixels = new float[cropW * cropH * 3];
            int srcStrideFloats = raw.Width * 3;
            int dstStrideFloats = cropW * 3;
            int srcColOffset = cropX * 3;
            int bytesPerRow = dstStrideFloats * sizeof(float);

            for (int row = 0; row < cropH; row++)
            {
                Buffer.BlockCopy(
                    raw.Pixels,
                    ((cropY + row) * srcStrideFloats + srcColOffset) * sizeof(float),
                    cropPixels,
                    row * dstStrideFloats * sizeof(float),
                    bytesPerRow);
            }

            var croppedRaw = new DecodedLinearRaw(
                cropPixels, cropW, cropH,
                raw.WbCoeffs, raw.CamToSrgb, raw.BaselineExposureEv, raw.Orientation, raw.IsMonochrome);

            float[] work = RenderToDisplaySrgbFloatCore(
                croppedRaw, editParams, baseLiftEv, asShotKelvin, asShotTint, forceNeutralCompare,
                originX: cropX, originY: cropY, fullWidth: raw.Width, fullHeight: raw.Height, useStageCache: false,
                isCroppedCanvas: isCroppedCanvas, overlayMaskId: overlayMaskId, visualizePointColor: visualizePointColor,
                overlayStyle: overlayStyle, visualizeSpots: visualizeSpots, isInteractiveDraft: isInteractiveDraft, rentBuffer: true, ct: ct);

            byte[] bgra = new byte[wOut * hOut * 4];
            int[] histR = new int[256];
            int[] histG = new int[256];
            int[] histB = new int[256];
            int[] histL = new int[256];

            try
            {
                if (ct.IsCancellationRequested)
                {
                    return new RenderedPhotoResult(wOut, hOut, bgra, histR, histG, histB, histL);
                }

                int innerOffsetX = x0 - cropX;
                int innerOffsetY = y0 - cropY;

                Parallel.For(0, hOut, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int srcRow = (innerOffsetY + y) * cropW;
                    int dstRow = y * wOut;
                    for (int x = 0; x < wOut; x++)
                    {
                        int pIdx = (srcRow + innerOffsetX + x) * 3;
                        int bIdx = (dstRow + x) * 4;
                        bgra[bIdx] = FloatToByte(work[pIdx + 2]);
                        bgra[bIdx + 1] = FloatToByte(work[pIdx + 1]);
                        bgra[bIdx + 2] = FloatToByte(work[pIdx]);
                        bgra[bIdx + 3] = 255;
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(work);
            }

            // Quick lightweight histogram of the cropped region
            int step = Math.Max(1, (wOut * hOut) / 8192);
            for (int i = 0; i < wOut * hOut; i += step)
            {
                int bIdx = i * 4;
                byte b = bgra[bIdx], g = bgra[bIdx + 1], r = bgra[bIdx + 2];
                histR[r]++;
                histG[g]++;
                histB[b]++;
                int lum = (int)(0.2126f * r + 0.7152f * g + 0.0722f * b + 0.5f);
                histL[Math.Clamp(lum, 0, 255)]++;
            }

            return new RenderedPhotoResult(wOut, hOut, bgra, histR, histG, histB, histL);
        }

        /// <summary>
        /// Runs the complete RAW -> Scene-referred edits -> Noise Reduction -> F-Gamut/F-Log2 -> Official 3D LUT -> Display polish pipeline
        /// returning interleaved float32 sRGB [0..1].
        /// </summary>
        public float[] RenderToDisplaySrgbFloat(
            DecodedLinearRaw raw,
            RawEditParameters p,
            float baseLiftEv = 0f,
            float asShotKelvin = 5500f,
            float asShotTint = 0f,
            bool forceNeutralCompare = false,
            CancellationToken ct = default,
            bool isCroppedCanvas = true,
            string? overlayMaskId = null,
            MaskOverlayStyle overlayStyle = MaskOverlayStyle.Tint)
        {
            return RenderToDisplaySrgbFloatCore(
                raw, p, baseLiftEv, asShotKelvin, asShotTint, forceNeutralCompare,
                originX: 0, originY: 0, fullWidth: raw.Width, fullHeight: raw.Height, useStageCache: false,
                isCroppedCanvas: isCroppedCanvas, overlayMaskId: overlayMaskId, visualizePointColor: null,
                overlayStyle: overlayStyle, visualizeSpots: false, isInteractiveDraft: false, rentBuffer: false, ct: ct);
        }

        private float[] RenderToDisplaySrgbFloatCore(
            DecodedLinearRaw raw,
            RawEditParameters p,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            bool forceNeutralCompare,
            int originX,
            int originY,
            int fullWidth,
            int fullHeight,
            bool useStageCache,
            bool isCroppedCanvas,
            string? overlayMaskId,
            PointColorTarget? visualizePointColor,
            MaskOverlayStyle overlayStyle,
            bool visualizeSpots,
            bool isInteractiveDraft,
            bool rentBuffer,
            CancellationToken ct)
        {
            int w = raw.Width;
            int h = raw.Height;
            int totalFloats = w * h * 3;
            float[] buf = rentBuffer ? ArrayPool<float>.Shared.Rent(totalFloats) : new float[totalFloats];
            try
            {
                return RenderToDisplaySrgbFloatBody(
                    raw, buf, totalFloats, p, baseLiftEv, asShotKelvin, asShotTint, forceNeutralCompare,
                    originX, originY, fullWidth, fullHeight, useStageCache,
                    isCroppedCanvas, overlayMaskId, visualizePointColor,
                    overlayStyle, visualizeSpots, isInteractiveDraft, ct);
            }
            catch
            {
                if (rentBuffer) ArrayPool<float>.Shared.Return(buf);
                throw;
            }
        }

        private float[] RenderToDisplaySrgbFloatBody(
            DecodedLinearRaw raw,
            float[] buf,
            int totalFloats,
            RawEditParameters p,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            bool forceNeutralCompare,
            int originX,
            int originY,
            int fullWidth,
            int fullHeight,
            bool useStageCache,
            bool isCroppedCanvas,
            string? overlayMaskId,
            PointColorTarget? visualizePointColor,
            MaskOverlayStyle overlayStyle,
            bool visualizeSpots,
            bool isInteractiveDraft,
            CancellationToken ct)
        {
            int w = raw.Width;
            int h = raw.Height;

            float[] src = raw.Pixels;

            int nrSig = ComputeNrSignature(p, isInteractiveDraft);
            var bucket = totalFloats >= 12_000_000
                ? _fullCache
                : (totalFloats >= 3_000_000 ? _displayCache : _draftCache);
            PreMaskCacheKey? preMaskKey = null;
            PostMaskCacheKey? postMaskKey = null;
            bool canUsePreMaskCache = useStageCache && !forceNeutralCompare && visualizePointColor == null && !visualizeSpots;
            bool canUsePostMaskCache = canUsePreMaskCache && overlayMaskId == null;
            bool preMaskCacheHit = false;
            bool postMaskCacheHit = false;
            bool postColorCacheHit = false;
            int colorSig = canUsePostMaskCache ? ComputePostColorSignature(p, visualizePointColor) : 0;
            LinBaseCacheKey? stageLinKey = canUsePreMaskCache
                ? new LinBaseCacheKey(
                    raw, baseLiftEv, asShotKelvin, asShotTint,
                    p.WhiteBalance, p.TemperatureKelvin, p.Tint, p.WbShiftRed, p.WbShiftBlue,
                    nrSig, !forceNeutralCompare && p.FilmProfile == FilmProfileId.Acros ? p.MonoFilter : MonoColorFilter.None)
                : null;

            if (canUsePreMaskCache)
            {
                preMaskKey = new PreMaskCacheKey(
                    raw, baseLiftEv, asShotKelvin, asShotTint,
                    p.WhiteBalance, p.TemperatureKelvin, p.Tint, p.WbShiftRed, p.WbShiftBlue, p.ExposureEv,
                    p.Contrast, p.Highlights, p.Shadows, p.Whites, p.Blacks,
                    forceNeutralCompare ? 100 : p.DynamicRange, nrSig,
                    p.FilmProfile == FilmProfileId.Acros ? p.MonoFilter : MonoColorFilter.None,
                    p.FilmProfile, p.CustomLutId, p.LutStrength, p.Dehaze, ComputeCurveSignature(p), ComputeCalibrationSignature(p));

                if (canUsePostMaskCache)
                {
                    postMaskKey = new PostMaskCacheKey(
                        preMaskKey, isCroppedCanvas,
                        MathF.Round(p.CropLeft, 4), MathF.Round(p.CropTop, 4),
                        MathF.Round(p.CropWidth, 4), MathF.Round(p.CropHeight, 4),
                        ComputeMasksSignature(p));
                }

                lock (_stageCacheLock)
                {
                    if (canUsePostMaskCache && postMaskKey != null &&
                        bucket.PostColorSig == colorSig && bucket.PostColorKey == postMaskKey &&
                        bucket.PostColorBuf != null && bucket.PostColorBuf.Length == totalFloats)
                    {
                        Buffer.BlockCopy(bucket.PostColorBuf, 0, buf, 0, totalFloats * sizeof(float));
                        postColorCacheHit = true;
                        postMaskCacheHit = true;
                        preMaskCacheHit = true;
                    }
                    else if (canUsePostMaskCache && postMaskKey != null && bucket.PostMaskKey == postMaskKey &&
                        bucket.PostMaskBuf != null && bucket.PostMaskBuf.Length == totalFloats)
                    {
                        Buffer.BlockCopy(bucket.PostMaskBuf, 0, buf, 0, totalFloats * sizeof(float));
                        postMaskCacheHit = true;
                        preMaskCacheHit = true;
                    }
                    else if (bucket.PreMaskKey == preMaskKey && bucket.PreMaskBuf != null && bucket.PreMaskBuf.Length == totalFloats)
                    {
                        Buffer.BlockCopy(bucket.PreMaskBuf, 0, buf, 0, totalFloats * sizeof(float));
                        preMaskCacheHit = true;
                    }
                }
            }

            if (!preMaskCacheHit)
            {
                // 1. White balance Bradford matrix & Exposure gain (including optional Fuji R/B shift)
                var (targetK, targetTint) = WhiteBalanceMath.PresetToTemperatureAndTint(
                    p.WhiteBalance, asShotKelvin, asShotTint, p.TemperatureKelvin, p.Tint);
                if (!forceNeutralCompare && (p.WbShiftRed != 0 || p.WbShiftBlue != 0))
                {
                    // +R shifts warm/magenta, -R cooler/cyan-green; +B shifts cool blue, -B shifts warm amber
                    targetK = Math.Clamp(targetK - p.WbShiftBlue * 150f + p.WbShiftRed * 75f, 2000f, 10000f);
                    targetTint = Math.Clamp(targetTint + p.WbShiftRed * 3.5f - p.WbShiftBlue * 1.0f, -100f, 100f);
                }
                float[] wbMat = WhiteBalanceMath.BuildAdaptationMatrix(asShotKelvin, asShotTint, targetK, targetTint);
                bool hasWbShift =
                    MathF.Abs(wbMat[0] - 1f) > 1e-5f || MathF.Abs(wbMat[1]) > 1e-5f || MathF.Abs(wbMat[2]) > 1e-5f ||
                    MathF.Abs(wbMat[3]) > 1e-5f || MathF.Abs(wbMat[4] - 1f) > 1e-5f || MathF.Abs(wbMat[5]) > 1e-5f ||
                    MathF.Abs(wbMat[6]) > 1e-5f || MathF.Abs(wbMat[7]) > 1e-5f || MathF.Abs(wbMat[8] - 1f) > 1e-5f;

                float exposureGain = MathF.Pow(2f, baseLiftEv + p.ExposureEv);

                // ACROS R/Ye/G pre-filter gains (applied in linear scene space before F-Gamut)
                bool useAcrosFilter = !forceNeutralCompare &&
                                      p.FilmProfile == FilmProfileId.Acros &&
                                      p.MonoFilter != MonoColorFilter.None;
                float afR = 1f, afG = 1f, afB = 1f;
                if (useAcrosFilter)
                {
                    (afR, afG, afB) = p.MonoFilter switch
                    {
                        MonoColorFilter.Red => (1.50f, 0.80f, 0.40f),
                        MonoColorFilter.Yellow => (1.20f, 1.10f, 0.50f),
                        MonoColorFilter.Green => (0.70f, 1.25f, 0.70f),
                        _ => (1f, 1f, 1f)
                    };
                }

                // Pre-LUT scene-linear highlight/headroom LUT (Highlights + negative Whites RAW headroom assist)
                bool hasHighlightsOrHeadroom = !forceNeutralCompare &&
                    (MathF.Abs(p.Highlights) > 0.01f || p.Whites < -0.01f);
                float highCurveLastSlope = 1f;
                float[]? highCurve = hasHighlightsOrHeadroom
                    ? BuildHighlightCurveLut(p.Highlights, p.Whites < 0f ? p.Whites * 0.35f : 0f, out highCurveLastSlope)
                    : null;

                bool hasShadows = !forceNeutralCompare && MathF.Abs(p.Shadows) > 0.01f;
                bool hasSceneContrast = !forceNeutralCompare && MathF.Abs(p.Contrast) > 0.01f;
                float sceneContrastSlope = 1f + (p.Contrast / 100f) * 0.20f;
                float shadowStrength = hasShadows ? MathF.Sign(p.Shadows) * (0.45f * (MathF.Abs(p.Shadows) / 100f) + 0.55f * MathF.Pow(MathF.Abs(p.Shadows) / 100f, 2f)) : 0f;
                int dr = forceNeutralCompare ? 100 : p.DynamicRange;
                float drK = dr is 200 or 400
                    ? ((dr / 100f) - 1f) / (((dr / 100f) - MiddleGray) * (1f - MiddleGray))
                    : 0f;

                bool isCustomLut = !forceNeutralCompare &&
                    p.FilmProfile == FilmProfileId.CustomLut &&
                    !string.IsNullOrWhiteSpace(p.CustomLutId);
                CustomLutInputSpace customSpace = CustomLutInputSpace.StandardLog;

                LutCube3D? lut = null;
                if (!forceNeutralCompare &&
                    p.FilmProfile != FilmProfileId.Neutral &&
                    p.FilmProfile != FilmProfileId.FLog2Flat)
                {
                    if (isCustomLut)
                    {
                        var spec = _lutService.TryGetCustomLutSpec(p.CustomLutId);
                        if (spec != null)
                        {
                            try
                            {
                                lut = _lutService.LoadCustomLut(spec.Id);
                                customSpace = spec.InputSpace;
                            }
                            catch { lut = null; }
                        }
                    }
                    else
                    {
                        lut = _lutService.LoadLut(p.FilmProfile);
                    }
                }

                bool needsHuePreservation = !forceNeutralCompare &&
                    lut != null &&
                    p.FilmProfile != FilmProfileId.Neutral &&
                    p.FilmProfile != FilmProfileId.FLog2Flat &&
                    (!isCustomLut || customSpace == CustomLutInputSpace.FLog2) &&
                    p.HasToneModifications;

                float lutBlend = Math.Clamp(p.LutStrength / 100f, 0f, 1f);

                // Fast Stage-A F-Log2 cache: switching Official Film Simulation (at 100% LUT strength) skips WB, Exposure, NR, Tone, F-Gamut & Log10
                bool canUseCache = useStageCache && !forceNeutralCompare && !isCustomLut && lut != null && lutBlend >= 0.999f;
                StageACacheKey? cacheKey = null;
                float[]? cachedLog = null;
                float[]? cachedRefLog = null;

                if (canUseCache)
                {
                    cacheKey = new StageACacheKey(
                        raw, baseLiftEv, asShotKelvin, asShotTint,
                        p.WhiteBalance, p.TemperatureKelvin, p.Tint, p.WbShiftRed, p.WbShiftBlue, p.ExposureEv,
                        p.Contrast, p.Highlights, p.Shadows, p.Whites, p.Blacks,
                        dr, nrSig,
                        useAcrosFilter ? p.MonoFilter : MonoColorFilter.None,
                        needsHuePreservation,
                        ComputeCalibrationSignature(p));

                    lock (_stageCacheLock)
                    {
                        if (bucket.StageAKey == cacheKey &&
                            bucket.FLog2Buf != null &&
                            bucket.FLog2Buf.Length == totalFloats &&
                            (!needsHuePreservation || (bucket.RefFLog2Buf != null && bucket.RefFLog2Buf.Length == totalFloats)))
                        {
                            cachedLog = bucket.FLog2Buf;
                            cachedRefLog = bucket.RefFLog2Buf;
                        }
                    }
                }

                if (cachedLog != null)
                {
                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int rowStart = y * w * 3;
                        for (int x = 0; x < w; x++)
                        {
                            int idx = rowStart + x * 3;
                            FLog2ColorPipeline.ApplyOfficialLutFromFLog2(
                                lut!, cachedLog[idx], cachedLog[idx + 1], cachedLog[idx + 2],
                                out float outR, out float outG, out float outB);

                            if (needsHuePreservation && cachedRefLog != null)
                            {
                                FLog2ColorPipeline.ApplyOfficialLutFromFLog2(
                                    lut!, cachedRefLog[idx], cachedRefLog[idx + 1], cachedRefLog[idx + 2],
                                    out float fRefR, out float fRefG, out float fRefB);
                                PreserveFilmHue(fRefR, fRefG, fRefB, outR, outG, outB, out outR, out outG, out outB);
                            }

                            buf[idx] = outR;
                            buf[idx + 1] = outG;
                            buf[idx + 2] = outB;
                        }
                    });
                }
                else
                {
                    bool linBaseHit = false;
                    float linBaseDeltaGain = 1f;
                    LinBaseCacheKey? linKey = useStageCache && !forceNeutralCompare
                        ? new LinBaseCacheKey(
                            raw, baseLiftEv, asShotKelvin, asShotTint,
                            p.WhiteBalance, p.TemperatureKelvin, p.Tint, p.WbShiftRed, p.WbShiftBlue,
                            nrSig, useAcrosFilter ? p.MonoFilter : MonoColorFilter.None)
                        : null;

                    if (linKey != null)
                    {
                        lock (_stageCacheLock)
                        {
                            if (bucket.LinBaseKey == linKey && bucket.LinBaseBuf != null && bucket.LinBaseBuf.Length == totalFloats)
                            {
                                float cachedExp = bucket.LinBaseExposureEv;
                                if (MathF.Abs(cachedExp - p.ExposureEv) <= 1e-5f)
                                {
                                    Buffer.BlockCopy(bucket.LinBaseBuf, 0, buf, 0, totalFloats * sizeof(float));
                                    linBaseHit = true;
                                }
                                else if (isInteractiveDraft)
                                {
                                    float deltaGain = MathF.Pow(2f, p.ExposureEv - cachedExp);
                                    float[] cachedLin = bucket.LinBaseBuf;
                                    Parallel.For(0, h, y =>
                                    {
                                        int start = y * w * 3;
                                        int end = start + w * 3;
                                        for (int i = start; i < end; i++)
                                        {
                                            buf[i] = cachedLin[i] * deltaGain;
                                        }
                                    });
                                    linBaseHit = true;
                                    linBaseDeltaGain = deltaGain;
                                }
                            }
                        }
                    }

                    if (!linBaseHit)
                    {
                        // Stage A.1: WB adaptation, Exposure gain, and ACROS pre-filter into linear scene buffer
                        Parallel.For(0, h, y =>
                        {
                            if (ct.IsCancellationRequested) return;
                            int rowStart = y * w * 3;
                            for (int x = 0; x < w; x++)
                            {
                                int idx = rowStart + x * 3;
                                float r = src[idx];
                                float g = src[idx + 1];
                                float b = src[idx + 2];

                                if (hasWbShift)
                                {
                                    float nr = wbMat[0] * r + wbMat[1] * g + wbMat[2] * b;
                                    float ng = wbMat[3] * r + wbMat[4] * g + wbMat[5] * b;
                                    float nb = wbMat[6] * r + wbMat[7] * g + wbMat[8] * b;
                                    r = nr;
                                    g = ng;
                                    b = nb;
                                }

                                r *= exposureGain;
                                g *= exposureGain;
                                b *= exposureGain;

                                if (useAcrosFilter)
                                {
                                    r *= afR;
                                    g *= afG;
                                    b *= afB;
                                }

                                buf[idx] = r;
                                buf[idx + 1] = g;
                                buf[idx + 2] = b;
                            }
                        });

                        if (ct.IsCancellationRequested) return buf;

                        // Stage A.1b: Hot-pixel single-photosite impulse outlier cleanup (preserves stars/highlights >= 2px)
                        if (!forceNeutralCompare && !isInteractiveDraft && p.RemoveHotPixels && w >= 4 && h >= 4)
                        {
                            ApplyHotPixelRemoval(buf, w, h, ct);
                        }

                        // Stage A.2: Granular two-stage Noise Reduction (Luminance + Color NR sliders)
                        if (!forceNeutralCompare && !raw.IsMonochrome && w >= 5 && h >= 5)
                        {
                            ApplyLightroomStyleNoiseReduction(
                                buf, w, h,
                                p.NoiseReduction, p.NoiseReductionDetail, p.NoiseReductionContrast,
                                p.ColorNoiseReduction, p.ColorNoiseReductionDetail, p.ColorNoiseReductionSmoothness,
                                ct, chromaEnabled: p.ColorNoiseReduction > 0.5f);
                        }
                        else if (!forceNeutralCompare && raw.IsMonochrome && p.NoiseReduction > 0.5f && w >= 5 && h >= 5)
                        {
                            ApplyLightroomStyleNoiseReduction(
                                buf, w, h,
                                p.NoiseReduction, p.NoiseReductionDetail, p.NoiseReductionContrast,
                                0f, 50f, 50f,
                                ct, chromaEnabled: false);
                        }

                        if (ct.IsCancellationRequested) return buf;

                        // Stage A.2b: Scene-linear Retouching (Spot Heal/Remove/Clone/Fill, Red-Eye/Pet-Eye) & Optical Disc Bokeh Lens Blur
                        if (!forceNeutralCompare && p.HasRetouchOrLensBlurModifications)
                        {
                            int rW = Math.Max(1, fullWidth > 0 ? fullWidth : w);
                            int rH = Math.Max(1, fullHeight > 0 ? fullHeight : h);
                            float cL = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropLeft, 0f, 0.99f) : 0f;
                            float cT = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropTop, 0f, 0.99f) : 0f;
                            float cW = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropWidth, 0.01f, 1f - cL) : 1f;
                            float cH = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropHeight, 0.01f, 1f - cT) : 1f;

                            if (p.Spots.Count > 0)
                            {
                                RetouchAndLensBlurEngine.ApplySpots(buf, w, h, originX, originY, rW, rH, cL, cT, cW, cH, p.Spots, ct);
                            }
                            if (p.RedEyes.Count > 0)
                            {
                                RetouchAndLensBlurEngine.ApplyRedEyes(buf, w, h, originX, originY, rW, rH, cL, cT, cW, cH, p.RedEyes, ct);
                            }
                            RetouchAndLensBlurEngine.ApplyLensBlur(buf, w, h, originX, originY, rW, rH, cL, cT, cW, cH, p, ct);
                            if (ct.IsCancellationRequested) return buf;
                        }

                        if (linKey != null && !ct.IsCancellationRequested)
                        {
                            lock (_stageCacheLock)
                            {
                                if (bucket.LinBaseBuf == null || bucket.LinBaseBuf.Length != totalFloats)
                                {
                                    bucket.LinBaseBuf = new float[totalFloats];
                                }
                                Buffer.BlockCopy(buf, 0, bucket.LinBaseBuf, 0, totalFloats * sizeof(float));
                                bucket.LinBaseKey = linKey;
                                bucket.LinBaseExposureEv = p.ExposureEv;
                            }
                        }
                    }
                    _ = linBaseDeltaGain;

                    float[]? newLogCache = canUseCache ? new float[totalFloats] : null;
                    float[]? newRefLogCache = canUseCache && needsHuePreservation ? new float[totalFloats] : null;

                    bool hasCalibration = !forceNeutralCompare && !p.Calibration.IsNeutral;
                    float[]? calMat = hasCalibration ? BuildCalibrationMatrix(p.Calibration) : null;
                    float calShadowTint = hasCalibration ? Math.Clamp(p.Calibration.ShadowTint, -100f, 100f) / 100f * 0.045f : 0f;

                    // Stage A.3 + Stage B: Camera Calibration + Scene tone shaping + F-Gamut / F-Log2 / Official 3D LUT / Neutral
                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int rowStart = y * w * 3;
                        for (int x = 0; x < w; x++)
                        {
                            int idx = rowStart + x * 3;
                            float r = buf[idx];
                            float g = buf[idx + 1];
                            float b = buf[idx + 2];

                            if (calMat != null)
                            {
                                ApplyCalibrationPixel(ref r, ref g, ref b, calMat, calShadowTint);
                            }

                            // Keep un-toned input if Hue Preservation is enabled
                            float refR = r, refG = g, refB = b;

                            if (!forceNeutralCompare && (hasSceneContrast || hasShadows || hasHighlightsOrHeadroom || drK > 0f))
                            {
                                float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                if (lum > 1e-7f)
                                {
                                    float ev = FLog2ColorPipeline.FastLog2(lum * (1f / MiddleGray));

                                    if (hasSceneContrast)
                                    {
                                        float scaled = ev * sceneContrastSlope;
                                        ev = scaled / (1f + 0.04f * MathF.Abs(scaled - ev));
                                    }

                                    if (hasShadows)
                                    {
                                        // Smooth LightCraft-inspired shadow band (-4.8..+0.3 EV around middle gray)
                                        float shadowW = 1f - Smoothstep((ev + 4.8f) / 5.1f);
                                        ev += shadowStrength * 1.65f * shadowW * MathF.Sqrt(shadowW);
                                    }

                                    if (highCurve != null && ev > 0f)
                                    {
                                        ev = SampleHighlightCurve(ev, highCurve, highCurveLastSlope);
                                    }

                                    float targetLum = MiddleGray * FLog2ColorPipeline.FastExp2(Math.Clamp(ev, -20f, 20f));
                                    float scale = targetLum / lum;
                                    r *= scale;
                                    g *= scale;
                                    b *= scale;
                                }

                                if (drK > 0f)
                                {
                                    float drLum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                    if (drLum > MiddleGray)
                                    {
                                        float excess = drLum - MiddleGray;
                                        float drTarget = MiddleGray + excess / (1f + drK * excess);
                                        float drScale = drTarget / drLum;
                                        r *= drScale;
                                        g *= drScale;
                                        b *= drScale;
                                    }
                                }
                            }

                            // Stage B: F-Log2 / LUT / Custom LUT / Neutral conversion
                            float outR, outG, outB;
                            if (forceNeutralCompare || p.FilmProfile == FilmProfileId.Neutral || (isCustomLut && lut == null))
                            {
                                outR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                outG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                outB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                            }
                            else if (p.FilmProfile == FilmProfileId.FLog2Flat)
                            {
                                FLog2ColorPipeline.LinearSrgbToFGamut(r, g, b, out float fgR, out float fgG, out float fgB);
                                outR = Math.Clamp(FLog2ColorPipeline.FastEncodeFLog2(fgR), 0f, 1f);
                                outG = Math.Clamp(FLog2ColorPipeline.FastEncodeFLog2(fgG), 0f, 1f);
                                outB = Math.Clamp(FLog2ColorPipeline.FastEncodeFLog2(fgB), 0f, 1f);
                            }
                            else if (isCustomLut && customSpace == CustomLutInputSpace.Rec709Srgb)
                            {
                                float sr = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                float sg = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                float sb = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                FLog2ColorPipeline.SampleTetrahedral(lut!, sr, sg, sb, out outR, out outG, out outB);
                                if (lutBlend < 0.999f)
                                {
                                    outR = sr + lutBlend * (outR - sr);
                                    outG = sg + lutBlend * (outG - sg);
                                    outB = sb + lutBlend * (outB - sb);
                                }
                            }
                            else if (isCustomLut && customSpace == CustomLutInputSpace.StandardLog)
                            {
                                float lr = FLog2ColorPipeline.EncodeStandardLog(r);
                                float lg = FLog2ColorPipeline.EncodeStandardLog(g);
                                float lb = FLog2ColorPipeline.EncodeStandardLog(b);
                                FLog2ColorPipeline.SampleTetrahedral(lut!, lr, lg, lb, out outR, out outG, out outB);
                                if (lutBlend < 0.999f)
                                {
                                    float nr = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                    float ng = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                    float nb = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                    outR = nr + lutBlend * (outR - nr);
                                    outG = ng + lutBlend * (outG - ng);
                                    outB = nb + lutBlend * (outB - nb);
                                }
                            }
                            else
                            {
                                FLog2ColorPipeline.LinearSrgbToFGamut(r, g, b, out float fgR, out float fgG, out float fgB);
                                float logR = FLog2ColorPipeline.FastEncodeFLog2(fgR);
                                float logG = FLog2ColorPipeline.FastEncodeFLog2(fgG);
                                float logB = FLog2ColorPipeline.FastEncodeFLog2(fgB);

                                if (newLogCache != null)
                                {
                                    newLogCache[idx] = logR;
                                    newLogCache[idx + 1] = logG;
                                    newLogCache[idx + 2] = logB;
                                }

                                FLog2ColorPipeline.ApplyOfficialLutFromFLog2(lut!, logR, logG, logB, out outR, out outG, out outB);

                                if (needsHuePreservation)
                                {
                                    FLog2ColorPipeline.LinearSrgbToFGamut(refR, refG, refB, out float rfgR, out float rfgG, out float rfgB);
                                    float rLogR = FLog2ColorPipeline.FastEncodeFLog2(rfgR);
                                    float rLogG = FLog2ColorPipeline.FastEncodeFLog2(rfgG);
                                    float rLogB = FLog2ColorPipeline.FastEncodeFLog2(rfgB);
                                    if (newRefLogCache != null)
                                    {
                                        newRefLogCache[idx] = rLogR;
                                        newRefLogCache[idx + 1] = rLogG;
                                        newRefLogCache[idx + 2] = rLogB;
                                    }
                                    FLog2ColorPipeline.ApplyOfficialLutFromFLog2(lut!, rLogR, rLogG, rLogB, out float fRefR, out float fRefG, out float fRefB);
                                    PreserveFilmHue(fRefR, fRefG, fRefB, outR, outG, outB, out outR, out outG, out outB);
                                }

                                if (lutBlend < 0.999f)
                                {
                                    float neutR = FLog2ColorPipeline.LinearToSrgbChannel(r);
                                    float neutG = FLog2ColorPipeline.LinearToSrgbChannel(g);
                                    float neutB = FLog2ColorPipeline.LinearToSrgbChannel(b);
                                    outR = neutR + lutBlend * (outR - neutR);
                                    outG = neutG + lutBlend * (outG - neutG);
                                    outB = neutB + lutBlend * (outB - neutB);
                                }
                            }

                            buf[idx] = outR;
                            buf[idx + 1] = outG;
                            buf[idx + 2] = outB;
                        }
                    });

                    if (newLogCache != null && cacheKey != null && !ct.IsCancellationRequested)
                    {
                        lock (_stageCacheLock)
                        {
                            bucket.StageAKey = cacheKey;
                            bucket.FLog2Buf = newLogCache;
                            bucket.RefFLog2Buf = newRefLogCache;
                        }
                    }
                }

                if (forceNeutralCompare || ct.IsCancellationRequested)
                {
                    return buf;
                }

                // Stage B.2: Display-referred Blacks, Whites & perceptual Contrast (after Film LUT toe/shoulder)
                if (MathF.Abs(p.Contrast) > 0.01f || MathF.Abs(p.Whites) > 0.01f || MathF.Abs(p.Blacks) > 0.01f)
                {
                    ApplyDisplayToneSliders(buf, w, h, p.Contrast, p.Whites, p.Blacks, ct);
                    if (ct.IsCancellationRequested) return buf;
                }

                // Stage C.0: Tone Curves (RGB Master + Red/Green/Blue channels)
                if (p.HasAnyCurveModifications)
                {
                    ApplyToneCurvesIfModified(buf, w, h, p, ct);
                    if (ct.IsCancellationRequested) return buf;
                }

                // Stage C.0a: Dark-Channel Prior Global Dehaze (cached dark plane & airlight while dragging Dehaze)
                if (MathF.Abs(p.Dehaze) > 0.1f)
                {
                    float[]? darkBlurred = null;
                    float airlight = 1f;
                    int preDehazeHash = useStageCache ? ComputePreDehazeHash(raw, baseLiftEv, asShotKelvin, asShotTint, p, nrSig) : 0;
                    if (useStageCache)
                    {
                        lock (_stageCacheLock)
                        {
                            if (ReferenceEquals(bucket.DehazeRaw, raw) && bucket.DehazePreKeyHash == preDehazeHash &&
                                bucket.DehazeDarkBuf != null && bucket.DehazeDarkBuf.Length == w * h)
                            {
                                darkBlurred = bucket.DehazeDarkBuf;
                                airlight = bucket.DehazeAirlight;
                            }
                        }
                    }
                    if (darkBlurred == null)
                    {
                        ComputeDehazeDarkChannelAndAirlight(buf, w, h, out darkBlurred, out airlight, ct);
                        if (useStageCache && !ct.IsCancellationRequested)
                        {
                            lock (_stageCacheLock)
                            {
                                bucket.DehazeRaw = raw;
                                bucket.DehazePreKeyHash = preDehazeHash;
                                bucket.DehazeDarkBuf = darkBlurred;
                                bucket.DehazeAirlight = airlight;
                            }
                        }
                    }
                    if (ct.IsCancellationRequested) return buf;
                    ApplyGlobalDehazeWithPlane(buf, w, h, p.Dehaze, darkBlurred, airlight, ct);
                    if (ct.IsCancellationRequested) return buf;
                }

                if (canUsePreMaskCache && preMaskKey != null && !ct.IsCancellationRequested)
                {
                    lock (_stageCacheLock)
                    {
                        if (bucket.PreMaskBuf == null || bucket.PreMaskBuf.Length != totalFloats)
                        {
                            bucket.PreMaskBuf = new float[totalFloats];
                        }
                        Buffer.BlockCopy(buf, 0, bucket.PreMaskBuf, 0, totalFloats * sizeof(float));
                        bucket.PreMaskKey = preMaskKey;
                    }
                }
            } // end !preMaskCacheHit

            // Stage C.0b: Non-destructive Lightroom-style Local Masks
            if (!postMaskCacheHit && p.Masks.Count > 0)
            {
                ApplyLocalMasks(buf, w, h, p, originX, originY, fullWidth, fullHeight, isCroppedCanvas, overlayMaskId, overlayStyle, ct);
                if (ct.IsCancellationRequested) return buf;
            }

            if (!postMaskCacheHit && canUsePostMaskCache && postMaskKey != null && !ct.IsCancellationRequested)
            {
                lock (_stageCacheLock)
                {
                    if (bucket.PostMaskBuf == null || bucket.PostMaskBuf.Length != totalFloats)
                    {
                        bucket.PostMaskBuf = new float[totalFloats];
                    }
                    Buffer.BlockCopy(buf, 0, bucket.PostMaskBuf, 0, totalFloats * sizeof(float));
                    bucket.PostMaskKey = postMaskKey;
                }
            }

            // Stage C: Display-referred Color Ops (Chrome, Vibrance, Saturation, 8-band HSL Mixer, Point Color, Grading), Vignette, Texture, Clarity, Sharpness, Grain
            var compiledColor = new OkLabColorMath.CompiledColorStage(p, visualizePointColor);
            bool hasColorOps = compiledColor.IsActive;
            bool hasSatOrVib = MathF.Abs(p.Saturation) > 0.01f || MathF.Abs(p.Vibrance) > 0.01f;
            bool hasChrome = p.ColorChrome != EffectStrength.Off || p.ColorChromeBlue != EffectStrength.Off;
            bool hasVignette = MathF.Abs(p.Vignette) > 0.01f;

            if (!postColorCacheHit && (hasSatOrVib || hasChrome || hasColorOps || hasVignette))
            {
                float satMult = 1f + (p.Saturation / 100f);
                float vibAmt = p.Vibrance / 100f;
                float chromeStrength = p.ColorChrome switch
                {
                    EffectStrength.Weak => 0.5f * 0.437f,
                    EffectStrength.Strong => 1.0f * 0.437f,
                    _ => 0f
                };
                float fxBlueStrength = p.ColorChromeBlue switch
                {
                    EffectStrength.Weak => 0.5f,
                    EffectStrength.Strong => 1.0f,
                    _ => 0f
                };

                float vigAmt = Math.Clamp(p.Vignette / 100f, -1f, 1f);
                float vigStart = 0.15f + (Math.Clamp(p.VignetteMidpoint, 0f, 100f) / 100f) * 0.95f;
                float vigWidth = 0.05f + (Math.Clamp(p.VignetteFeather, 0f, 100f) / 100f) * 1.10f;
                float vigRound = Math.Clamp(p.VignetteRoundness / 100f, -1f, 1f);
                float vigAspectMix = Math.Clamp((vigRound + 1f) * 0.5f, 0f, 1f);
                float vigPower = vigRound >= 0f ? 2f : 2f + (-vigRound) * 6f;
                float vigHl = Math.Clamp(p.VignetteHighlights / 100f, 0f, 1f);
                var vigStyle = p.VignetteStyle;

                int refW = fullWidth > 0 ? fullWidth : w;
                int refH = fullHeight > 0 ? fullHeight : h;
                float invHalfW = refW > 1 ? 2f / refW : 1f;
                float invHalfH = refH > 1 ? 2f / refH : 1f;
                float vigAspect = (float)refW / Math.Max(1, refH);
                float vigSx = 1f + (vigAspect - 1f) * vigAspectMix;
                float vigSy = 1f + (1f / vigAspect - 1f) * vigAspectMix;
                float vigMaxS = MathF.Max(vigSx, vigSy);
                float vigScaleX = MathF.Max(1f, vigSx) / vigMaxS;
                float vigScaleY = MathF.Max(1f, vigSy) / vigMaxS;

                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rowStart = y * w * 3;
                    float ny = ((originY + y) - refH * 0.5f) * invHalfH;
                    float ay = MathF.Abs(ny * vigScaleY);
                    float ayPow = vigPower == 2f ? ay * ay : MathF.Pow(ay, vigPower);

                    for (int x = 0; x < w; x++)
                    {
                        int idx = rowStart + x * 3;
                        float r = buf[idx];
                        float g = buf[idx + 1];
                        float b = buf[idx + 2];

                        if (hasChrome)
                        {
                            float hi = MathF.Max(r, MathF.Max(g, b));
                            float lo = MathF.Min(r, MathF.Min(g, b));
                            float chroma = hi - lo;
                            float sat = hi > 1e-6f ? Math.Clamp(chroma / hi, 0f, 1f) : 0f;
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;

                            if (chromeStrength > 0f && chroma > 1e-6f)
                            {
                                float hue = Math.Clamp((MathF.Max(r, g) - b) / chroma, 0f, 1f);
                                float mask = MathF.Pow(sat, 1.09437f) * hue;
                                float density = 0.153686f * mask;
                                float target = lum * (1f - density);
                                float gain = 1f - density + mask * (1f - sat);
                                if (lum - lo > 1e-6f) gain = MathF.Min(gain, target / (lum - lo));
                                if (hi - lum > 1e-6f) gain = MathF.Min(gain, (1f - target) / (hi - lum));
                                float sR = target + gain * (r - lum);
                                float sG = target + gain * (g - lum);
                                float sB = target + gain * (b - lum);
                                r = Math.Clamp(r + chromeStrength * (sR - r), 0f, 1f);
                                g = Math.Clamp(g + chromeStrength * (sG - g), 0f, 1f);
                                b = Math.Clamp(b + chromeStrength * (sB - b), 0f, 1f);
                            }

                            if (fxBlueStrength > 0f && chroma > 1e-6f)
                            {
                                float hi2 = MathF.Max(r, MathF.Max(g, b));
                                float lo2 = MathF.Min(r, MathF.Min(g, b));
                                float ch2 = hi2 - lo2;
                                if (ch2 > 1e-6f)
                                {
                                    float sat2 = hi2 > 1e-6f ? Math.Clamp(ch2 / hi2, 0f, 1f) : 0f;
                                    float hueB = Math.Clamp((b - MathF.Max(r, g)) / ch2, 0f, 1f);
                                    float maskB = MathF.Pow(sat2, 1.324f) * MathF.Pow(hueB, 0.370f);
                                    float lum2 = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                    float sub = fxBlueStrength * 0.691f * maskB * lum2;
                                    r = Math.Clamp(r - sub, 0f, 1f);
                                    g = Math.Clamp(g - sub, 0f, 1f);
                                    b = Math.Clamp(b - sub, 0f, 1f);
                                }
                            }
                        }

                        if (hasColorOps)
                        {
                            compiledColor.ApplyDisplaySrgbPixel(ref r, ref g, ref b);
                        }

                        if (hasSatOrVib)
                        {
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            float effectiveSat = satMult;
                            if (MathF.Abs(vibAmt) > 0.001f)
                            {
                                float mx = MathF.Max(r, MathF.Max(g, b));
                                float mn = MathF.Min(r, MathF.Min(g, b));
                                float chroma = mx - mn;
                                float curSat = mx > 1e-5f ? chroma / mx : 0f;
                                float low = 1f - curSat;
                                float weight = low * low * 1.35f;

                                // LightCraft-inspired skin-hue protection on positive Vibrance (~25 deg warm flesh tones)
                                if (vibAmt > 0f && chroma > 1e-4f)
                                {
                                    float hueUnit;
                                    if (r >= g && r >= b)
                                    {
                                        hueUnit = ((g - b) / chroma) % 6f;
                                    }
                                    else if (g >= r && g >= b)
                                    {
                                        hueUnit = 2f + (b - r) / chroma;
                                    }
                                    else
                                    {
                                        hueUnit = 4f + (r - g) / chroma;
                                    }
                                    if (hueUnit < 0f) hueUnit += 6f;
                                    float dHue = MathF.Abs(hueUnit - 0.417f);
                                    if (dHue > 3f) dHue = 6f - dHue;
                                    float skinProtect = 1f - 0.58f * MathF.Exp(-(dHue * dHue) / 0.20f);
                                    weight *= skinProtect;
                                }

                                effectiveSat += vibAmt * weight;
                            }
                            effectiveSat = MathF.Max(0f, effectiveSat);
                            r = Math.Clamp(lum + (r - lum) * effectiveSat, 0f, 1f);
                            g = Math.Clamp(lum + (g - lum) * effectiveSat, 0f, 1f);
                            b = Math.Clamp(lum + (b - lum) * effectiveSat, 0f, 1f);
                        }

                        if (hasVignette)
                        {
                            float nx = ((originX + x) - refW * 0.5f) * invHalfW;
                            float ax = MathF.Abs(nx * vigScaleX);
                            float axPow = vigPower == 2f ? ax * ax : MathF.Pow(ax, vigPower);
                            float dist = vigPower == 2f ? MathF.Sqrt(axPow + ayPow) : MathF.Pow(axPow + ayPow, 1f / vigPower);
                            float t = Smoothstep((dist - vigStart) / MathF.Max(1e-4f, vigWidth));
                            if (t > 1e-4f)
                            {
                                if (vigAmt < 0f)
                                {
                                    float f = 1f + vigAmt * t;
                                    if (vigStyle == VignetteStyle.HighlightPriority && vigHl > 0.001f)
                                    {
                                        float vLum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                        f += (1f - f) * vigHl * Smoothstep((vLum - 0.45f) / 0.55f);
                                    }
                                    if (vigStyle == VignetteStyle.PaintOverlay)
                                    {
                                        float keep = MathF.Max(0f, 1f - (-vigAmt) * t);
                                        r = Math.Clamp(r * keep, 0f, 1f);
                                        g = Math.Clamp(g * keep, 0f, 1f);
                                        b = Math.Clamp(b * keep, 0f, 1f);
                                    }
                                    else if (vigStyle == VignetteStyle.ColorPriority)
                                    {
                                        // Color Priority darkens linear-equivalent tone cleanly while preserving hue/chroma ratio better than pure display multiply
                                        float cScale = MathF.Max(0f, f);
                                        float vLum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                        float liftChroma = 1f + (1f - cScale) * 0.25f;
                                        float nl = vLum * cScale;
                                        r = Math.Clamp(nl + (r - vLum) * cScale * liftChroma, 0f, 1f);
                                        g = Math.Clamp(nl + (g - vLum) * cScale * liftChroma, 0f, 1f);
                                        b = Math.Clamp(nl + (b - vLum) * cScale * liftChroma, 0f, 1f);
                                    }
                                    else
                                    {
                                        r = Math.Clamp(r * f, 0f, 1f);
                                        g = Math.Clamp(g * f, 0f, 1f);
                                        b = Math.Clamp(b * f, 0f, 1f);
                                    }
                                }
                                else
                                {
                                    float lift = vigAmt * t * 0.85f;
                                    r = Math.Clamp(r + (1f - r) * lift, 0f, 1f);
                                    g = Math.Clamp(g + (1f - g) * lift, 0f, 1f);
                                    b = Math.Clamp(b + (1f - b) * lift, 0f, 1f);
                                }
                            }
                        }

                        buf[idx] = r;
                        buf[idx + 1] = g;
                        buf[idx + 2] = b;
                    }
                });
            }

            if (!postColorCacheHit && canUsePostMaskCache && postMaskKey != null && !ct.IsCancellationRequested)
            {
                lock (_stageCacheLock)
                {
                    if (bucket.PostColorBuf == null || bucket.PostColorBuf.Length != totalFloats)
                    {
                        bucket.PostColorBuf = new float[totalFloats];
                    }
                    Buffer.BlockCopy(buf, 0, bucket.PostColorBuf, 0, totalFloats * sizeof(float));
                    bucket.PostColorKey = postMaskKey;
                    bucket.PostColorSig = colorSig;
                }
            }

            int postColorPlanHash = canUsePostMaskCache ? HashCode.Combine(postMaskKey, colorSig) : 0;

            // LightCraft-inspired shift-equivariant spatial planes:
            // When pre-exposure LinBaseBuf is cached on stageLinKey, cache log2(luma) and its blurs ONLY on stageLinKey
            // so dragging Exposure, Tone, LUT, Color Mixer, Point Color, Grading, Curves, or Vignette NEVER invalidates blurs!
            bool hasLogPlanes = canUsePostMaskCache && stageLinKey != null;

            // Texture (fine-medium surface micro-contrast, tamed against high-contrast halo clipping)
            if (MathF.Abs(p.Texture) > 0.5f && w >= 6 && h >= 6)
            {
                int texRadius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 450f), 2, 10);
                if (hasLogPlanes && TryGetPreExposureLogLumaAndBlur(bucket, stageLinKey!, w, h, texRadius, slot: 0, ct, out float[]? logLuma, out float[]? logBlur))
                {
                    ApplyLogTextureWithPlanes(buf, w, h, logLuma!, logBlur!, p.Texture / 100f, ct);
                }
                else
                {
                    float[]? texLuma = null;
                    float[]? texBlurred = null;
                    if (canUsePostMaskCache)
                    {
                        lock (_stageCacheLock)
                        {
                            if (bucket.TexSig == postColorPlanHash && bucket.TexRadius == texRadius &&
                                bucket.TexLuma != null && bucket.TexLuma.Length == w * h &&
                                bucket.TexBlurred != null && bucket.TexBlurred.Length == w * h)
                            {
                                texLuma = bucket.TexLuma;
                                texBlurred = bucket.TexBlurred;
                            }
                        }
                    }
                    bool pooled = false;
                    if (texLuma == null || texBlurred == null)
                    {
                        if (canUsePostMaskCache)
                        {
                            ComputeLumaAndBlur(buf, w, h, texRadius, out texLuma, out texBlurred, ct);
                            if (!ct.IsCancellationRequested)
                            {
                                lock (_stageCacheLock)
                                {
                                    bucket.TexSig = postColorPlanHash;
                                    bucket.TexRadius = texRadius;
                                    bucket.TexLuma = texLuma;
                                    bucket.TexBlurred = texBlurred;
                                }
                            }
                        }
                        else
                        {
                            pooled = true;
                            ComputeLumaAndBlurPooled(buf, w, h, texRadius, out texLuma, out texBlurred, ct);
                        }
                    }
                    try
                    {
                        ApplyTextureLumaWithPlanes(buf, w, h, texLuma, texBlurred, p.Texture / 100f, ct);
                    }
                    finally
                    {
                        if (pooled)
                        {
                            ArrayPool<float>.Shared.Return(texLuma);
                            ArrayPool<float>.Shared.Return(texBlurred);
                        }
                    }
                }
            }

            // Clarity (midtone-weighted broad local contrast via fast separable blur)
            if (MathF.Abs(p.Clarity) > 0.5f && w >= 8 && h >= 8)
            {
                int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24);
                if (hasLogPlanes && TryGetPreExposureLogLumaAndBlur(bucket, stageLinKey!, w, h, radius, slot: 1, ct, out float[]? logLuma, out float[]? logBlur))
                {
                    ApplyLogUnsharpWithPlanes(buf, w, h, logLuma!, logBlur!, (p.Clarity / 100f) * 0.60f, ct, midtoneWeighted: true);
                }
                else
                {
                    bool canCacheClarity = canUsePostMaskCache && MathF.Abs(p.Texture) <= 0.5f;
                    float[]? clarLuma = null;
                    float[]? clarBlurred = null;
                    if (canCacheClarity)
                    {
                        lock (_stageCacheLock)
                        {
                            if (bucket.ClarSig == postColorPlanHash && bucket.ClarRadius == radius &&
                                bucket.ClarLuma != null && bucket.ClarLuma.Length == w * h &&
                                bucket.ClarBlurred != null && bucket.ClarBlurred.Length == w * h)
                            {
                                clarLuma = bucket.ClarLuma;
                                clarBlurred = bucket.ClarBlurred;
                            }
                        }
                    }
                    bool pooled = false;
                    if (clarLuma == null || clarBlurred == null)
                    {
                        if (canCacheClarity)
                        {
                            ComputeLumaAndBlur(buf, w, h, radius, out clarLuma, out clarBlurred, ct);
                            if (!ct.IsCancellationRequested)
                            {
                                lock (_stageCacheLock)
                                {
                                    bucket.ClarSig = postColorPlanHash;
                                    bucket.ClarRadius = radius;
                                    bucket.ClarLuma = clarLuma;
                                    bucket.ClarBlurred = clarBlurred;
                                }
                            }
                        }
                        else
                        {
                            pooled = true;
                            ComputeLumaAndBlurPooled(buf, w, h, radius, out clarLuma, out clarBlurred, ct);
                        }
                    }
                    try
                    {
                        ApplyUnsharpLumaWithPlanes(buf, w, h, clarLuma, clarBlurred, (p.Clarity / 100f) * 0.60f, ct, midtoneWeighted: true);
                    }
                    finally
                    {
                        if (pooled)
                        {
                            ArrayPool<float>.Shared.Return(clarLuma);
                            ArrayPool<float>.Shared.Return(clarBlurred);
                        }
                    }
                }
            }

            // Granular Sharpness (Amount + Radius + Detail + Masking)
            if (p.Sharpness > 0.5f && w >= 4 && h >= 4)
            {
                int pxRadius = Math.Clamp((int)MathF.Round(Math.Clamp(p.SharpenRadius, 0.5f, 3.0f) * MathF.Max(1f, Math.Max(w, h) / 1800f)), 1, 4);
                if (hasLogPlanes && TryGetPreExposureLogLumaAndBlur(bucket, stageLinKey!, w, h, pxRadius, slot: 2, ct, out float[]? logLuma, out float[]? logBlur))
                {
                    ApplyLogGranularSharpeningWithPlanes(buf, w, h, logLuma!, logBlur!, p.Sharpness, p.SharpenRadius, p.SharpenDetail, p.SharpenMasking, ct);
                }
                else
                {
                    bool canCacheShp = canUsePostMaskCache && MathF.Abs(p.Texture) <= 0.5f && MathF.Abs(p.Clarity) <= 0.5f;
                    float[]? shpLuma = null;
                    float[]? shpBlurred = null;
                    if (canCacheShp)
                    {
                        lock (_stageCacheLock)
                        {
                            if (bucket.ShpSig == postColorPlanHash && bucket.ShpRadius == pxRadius &&
                                bucket.ShpLuma != null && bucket.ShpLuma.Length == w * h &&
                                bucket.ShpBlurred != null && bucket.ShpBlurred.Length == w * h)
                            {
                                shpLuma = bucket.ShpLuma;
                                shpBlurred = bucket.ShpBlurred;
                            }
                        }
                    }
                    bool pooled = false;
                    if (shpLuma == null || shpBlurred == null)
                    {
                        if (canCacheShp)
                        {
                            ComputeLumaAndBlur(buf, w, h, pxRadius, out shpLuma, out shpBlurred, ct);
                            if (!ct.IsCancellationRequested)
                            {
                                lock (_stageCacheLock)
                                {
                                    bucket.ShpSig = postColorPlanHash;
                                    bucket.ShpRadius = pxRadius;
                                    bucket.ShpLuma = shpLuma;
                                    bucket.ShpBlurred = shpBlurred;
                                }
                            }
                        }
                        else
                        {
                            pooled = true;
                            ComputeLumaAndBlurPooled(buf, w, h, pxRadius, out shpLuma, out shpBlurred, ct);
                        }
                    }
                    try
                    {
                        ApplyGranularSharpeningWithPlanes(buf, w, h, shpLuma, shpBlurred, p.Sharpness, p.SharpenRadius, p.SharpenDetail, p.SharpenMasking, ct);
                    }
                    finally
                    {
                        if (pooled)
                        {
                            ArrayPool<float>.Shared.Return(shpLuma);
                            ArrayPool<float>.Shared.Return(shpBlurred);
                        }
                    }
                }
            }

            // Optical & Film Emulation Shaders (Bleach Bypass, Matte Fade, Highlight Diffusion Bloom, Red Halation)
            if (!forceNeutralCompare && (p.BleachBypass > 0.1f || p.Fade > 0.1f || p.HighlightDiffusion > 0.1f || p.Halation > 0.1f))
            {
                ApplyOpticalAndFilmEffects(buf, w, h, p.BleachBypass, p.HighlightDiffusion, p.Halation, p.Fade, ct);
                if (ct.IsCancellationRequested) return buf;
            }

            // Film Grain (Continuous crystal-inspired multi-octave grain or legacy discrete Fuji preset)
            ResolveGrainParams(p, out float resolvedGrainAmt, out float resolvedGrainSize, out float resolvedGrainRough);
            if (resolvedGrainAmt > 0.5f)
            {
                ApplyFilmGrain(buf, w, h, resolvedGrainAmt, resolvedGrainSize, resolvedGrainRough, originX, originY, ct);
            }

            if (visualizeSpots && !forceNeutralCompare)
            {
                RetouchAndLensBlurEngine.ApplyVisualizeSpotsRelief(buf, w, h, 50f);
            }

            return buf;
        }

        private static void ApplyOpticalAndFilmEffects(
            float[] buf,
            int w,
            int h,
            float bleachBypass,
            float highlightDiffusion,
            float halation,
            float fade,
            CancellationToken ct)
        {
            float bb = Math.Clamp(bleachBypass / 100f, 0f, 1f);
            float fadeAmt = Math.Clamp(fade / 100f, 0f, 1f);
            float hdfAmt = Math.Clamp(highlightDiffusion / 100f, 0f, 1f);
            float halAmt = Math.Clamp(halation / 100f, 0f, 1f);

            if (bb > 0.001f || fadeAmt > 0.001f)
            {
                float blackLift = fadeAmt * 0.11f;
                float whiteCompress = 1f - fadeAmt * 0.06f;
                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int row = y * w * 3;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = row + x * 3;
                        float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                        if (bb > 0.001f)
                        {
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            float cLum = lum * lum * (3f - 2f * lum);
                            float mono = Math.Clamp(lum + (cLum - lum) * 0.65f, 0f, 1f);
                            r += bb * (r + (mono - r) * 0.62f - r);
                            g += bb * (g + (mono - g) * 0.62f - g);
                            b += bb * (b + (mono - b) * 0.62f - b);
                        }
                        if (fadeAmt > 0.001f)
                        {
                            r = Math.Clamp(blackLift + r * (whiteCompress - blackLift), 0f, 1f);
                            g = Math.Clamp(blackLift + g * (whiteCompress - blackLift), 0f, 1f);
                            b = Math.Clamp(blackLift + b * (whiteCompress - blackLift), 0f, 1f);
                        }
                        buf[idx] = r; buf[idx + 1] = g; buf[idx + 2] = b;
                    }
                });
            }

            if ((hdfAmt > 0.005f || halAmt > 0.005f) && w >= 8 && h >= 8 && !ct.IsCancellationRequested)
            {
                int dw = Math.Max(4, w / 4);
                int dh = Math.Max(4, h / 4);
                float[] glowR = ArrayPool<float>.Shared.Rent(dw * dh);
                float[] glowG = ArrayPool<float>.Shared.Rent(dw * dh);
                float[] glowB = ArrayPool<float>.Shared.Rent(dw * dh);
                float[] blurTmp = ArrayPool<float>.Shared.Rent(dw * dh);
                try
                {
                    for (int dy = 0; dy < dh; dy++)
                    {
                        int sy = Math.Min(h - 1, dy * 4);
                        for (int dx = 0; dx < dw; dx++)
                        {
                            int sx = Math.Min(w - 1, dx * 4);
                            int sIdx = (sy * w + sx) * 3;
                            float r = buf[sIdx], g = buf[sIdx + 1], b = buf[sIdx + 2];
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            float mask = Math.Clamp((lum - 0.62f) / 0.38f, 0f, 1f);
                            mask *= mask;
                            int dIdx = dy * dw + dx;
                            glowR[dIdx] = r * mask;
                            glowG[dIdx] = g * mask;
                            glowB[dIdx] = b * mask;
                        }
                    }

                    int rad = Math.Clamp(Math.Max(dw, dh) / 48, 2, 12);
                    SeparableBlurPlane(glowR, blurTmp, dw, dh, rad);
                    SeparableBlurPlane(glowG, blurTmp, dw, dh, rad);
                    SeparableBlurPlane(glowB, blurTmp, dw, dh, rad);

                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int gy = Math.Min(dh - 1, y / 4);
                        int row = y * w * 3;
                        int gRow = gy * dw;
                        for (int x = 0; x < w; x++)
                        {
                            int gx = Math.Min(dw - 1, x / 4);
                            int gIdx = gRow + gx;
                            float br = glowR[gIdx], bg = glowG[gIdx], bbGlow = glowB[gIdx];
                            int idx = row + x * 3;
                            float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                            if (hdfAmt > 0.005f)
                            {
                                float s = hdfAmt * 0.55f;
                                r = 1f - (1f - r) * (1f - Math.Clamp(br * s, 0f, 0.9f));
                                g = 1f - (1f - g) * (1f - Math.Clamp(bg * s, 0f, 0.9f));
                                b = 1f - (1f - b) * (1f - Math.Clamp(bbGlow * s, 0f, 0.9f));
                            }
                            if (halAmt > 0.005f)
                            {
                                float hAmt = halAmt * 0.65f;
                                r = Math.Clamp(r + br * hAmt, 0f, 1f);
                                g = Math.Clamp(g + br * hAmt * 0.16f, 0f, 1f);
                            }
                            buf[idx] = r; buf[idx + 1] = g; buf[idx + 2] = b;
                        }
                    });
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(glowR);
                    ArrayPool<float>.Shared.Return(glowG);
                    ArrayPool<float>.Shared.Return(glowB);
                    ArrayPool<float>.Shared.Return(blurTmp);
                }
            }
        }

        private static void SeparableBlurPlane(float[] data, float[] tmp, int w, int h, int radius)
        {
            if (radius <= 0) return;
            float inv = 1f / (2 * radius + 1);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++) sum += data[row + Math.Clamp(x + k, 0, w - 1)];
                    tmp[row + x] = sum * inv;
                }
            }
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++) sum += tmp[Math.Clamp(y + k, 0, h - 1) * w + x];
                    data[y * w + x] = sum * inv;
                }
            }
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

        public async Task ExportImageAsync(
            string rawPath,
            string outputPath,
            RawEditParameters editParams,
            int jpegQuality = 95,
            PhotoExportFormat format = PhotoExportFormat.Jpeg,
            int fujiDevelopmentDr = 100,
            float? overrideBaseLiftEv = null,
            string? author = null,
            bool exportUltraHdr = false,
            CancellationToken ct = default)
        {
            string? dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (format == PhotoExportFormat.Dng)
            {
                string tempDng = outputPath + $".tmp_{Guid.NewGuid():N}.dng";
                try
                {
                    var (dngOk, dngErr) = await DngLabNative.ConvertFileAsync(
                        rawPath,
                        tempDng,
                        embedRaw: false,
                        losslessCompression: true,
                        cancellationToken: ct);
                    if (!dngOk || !File.Exists(tempDng))
                    {
                        throw new InvalidOperationException(dngErr ?? "Failed to convert RAW file to DNG.");
                    }

                    File.Move(tempDng, outputPath, overwrite: true);
                    TryApplyAuthorWithExifTool(outputPath, author);
                }
                finally
                {
                    if (File.Exists(tempDng))
                    {
                        try { File.Delete(tempDng); } catch { }
                    }
                }
                return;
            }

            var (success, fullRaw, error) = await DngLabNative.DecodeLinearRgbAsync(rawPath, maxEdge: 0, ct);
            if (!success || fullRaw == null)
            {
                throw new InvalidOperationException(error ?? "Failed to decode full-resolution RAW image.");
            }

            fullRaw = await Task.Run(() =>
            {
                var optical = ApplyOpticalLensCorrectionIfEnabled(fullRaw, editParams);
                return ImageGeometryTransform.ApplyTransform(optical, editParams, applyCrop: true, ct);
            }, ct);
            ct.ThrowIfCancellationRequested();

            float baseLift = overrideBaseLiftEv ?? ComputeNormalizedBaseLiftEv(rawPath, fullRaw, fujiDevelopmentDr);
            var (asShotK, asShotTint) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(fullRaw.WbCoeffs, fullRaw.CamToSrgb);

            float[] display = await Task.Run(() =>
                RenderToDisplaySrgbFloatCore(fullRaw, editParams, baseLift, asShotK, asShotTint, forceNeutralCompare: false,
                    originX: 0, originY: 0, fullWidth: fullRaw.Width, fullHeight: fullRaw.Height, useStageCache: false,
                    isCroppedCanvas: true, overlayMaskId: null, visualizePointColor: null,
                    overlayStyle: MaskOverlayStyle.Tint, visualizeSpots: false, isInteractiveDraft: false, rentBuffer: true, ct: ct), ct);

            int w = fullRaw.Width;
            int h = fullRaw.Height;
            int quality = Math.Clamp(jpegQuality, 50, 100);

            if (format == PhotoExportFormat.Tiff)
            {
                string tempTiff = outputPath + $".tmp_{Guid.NewGuid():N}.tif";
                try
                {
                    await Task.Run(() => ImageExportEncoders.WriteRgb16Tiff(display, w, h, tempTiff, author), ct);
                    File.Move(tempTiff, outputPath, overwrite: true);
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(display);
                    if (File.Exists(tempTiff))
                    {
                        try { File.Delete(tempTiff); } catch { }
                    }
                }
                return;
            }

            byte[] rgba = new byte[w * h * 4];
            bool keepDisplayForUltraHdr = exportUltraHdr && format == PhotoExportFormat.Jpeg;
            try
            {
                ct.ThrowIfCancellationRequested();
                await Task.Run(() =>
                {
                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int rowOffset = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int sIdx = (rowOffset + x) * 3;
                            int dIdx = (rowOffset + x) * 4;
                            // SkiaSharp SKColorType.Rgba8888
                            rgba[dIdx] = FloatToByte(display[sIdx]);
                            rgba[dIdx + 1] = FloatToByte(display[sIdx + 1]);
                            rgba[dIdx + 2] = FloatToByte(display[sIdx + 2]);
                            rgba[dIdx + 3] = 255;
                        }
                    });
                }, ct);
                ct.ThrowIfCancellationRequested();
            }
            finally
            {
                if (!keepDisplayForUltraHdr)
                {
                    ArrayPool<float>.Shared.Return(display);
                }
            }

            if (format == PhotoExportFormat.Heic)
            {
                if (keepDisplayForUltraHdr) ArrayPool<float>.Shared.Return(display);
                string tempHeic = outputPath + $".tmp_{Guid.NewGuid():N}.heic";
                try
                {
                    await Task.Run(() => ImageExportEncoders.EncodeHeic(rgba, w, h, quality, tempHeic, author), ct);
                    File.Move(tempHeic, outputPath, overwrite: true);
                }
                finally
                {
                    if (File.Exists(tempHeic))
                    {
                        try { File.Delete(tempHeic); } catch { }
                    }
                }
                return;
            }

            string tempOut = outputPath + $".tmp_{Guid.NewGuid():N}";
            try
            {
                var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb());
                using var skData = SKData.CreateCopy(rgba);
                using var image = SKImage.FromPixels(info, skData, w * 4);
                var skFormat = format == PhotoExportFormat.Png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg;
                using var encoded = image.Encode(skFormat, quality);
                byte[] encodedBytes = encoded.ToArray();
                if (format == PhotoExportFormat.Jpeg && !string.IsNullOrWhiteSpace(author))
                {
                    encodedBytes = ImageExportEncoders.InjectJpegExifAuthor(encodedBytes, author);
                }
                if (keepDisplayForUltraHdr)
                {
                    float hdrGain = MathF.Pow(2f, baseLift + editParams.ExposureEv + 0.5f);
                    encodedBytes = await Task.Run(() => UltraHdrJpegEncoder.EncodeFromSdrAndSceneLinear(
                        encodedBytes, display, fullRaw.Pixels, w, h, hdrGain, Math.Clamp(quality - 5, 78, 95)), ct);
                }

                await File.WriteAllBytesAsync(tempOut, encodedBytes, ct);
                File.Move(tempOut, outputPath, overwrite: true);
            }
            finally
            {
                if (keepDisplayForUltraHdr)
                {
                    ArrayPool<float>.Shared.Return(display);
                }
                if (File.Exists(tempOut))
                {
                    try { File.Delete(tempOut); } catch { }
                }
            }

            // Best-effort EXIF preservation (camera, lens, shutter, ISO, date) if ExifTool is available on the system
            if (format == PhotoExportFormat.Jpeg)
            {
                TryCopyExifMetadataWithExifTool(rawPath, outputPath, author);
            }
        }

        private static void TryCopyExifMetadataWithExifTool(string sourceRawPath, string jpegOutputPath, string? author = null)
        {
            try
            {
                var runner = MetadataService.FindExifToolRunner();
                if (runner == null) return;

                var procRunner = new ProcessRunner();
                string artistArg = !string.IsNullOrWhiteSpace(author)
                    ? $" -Artist=\"{author.Replace("\"", "\\\"")}\" -Creator=\"{author.Replace("\"", "\\\"")}\""
                    : string.Empty;
                string rawArgs = $"-TagsFromFile \"{sourceRawPath}\" -exif:all -iptc:all -xmp:all -Orientation=1 -n{artistArg} -overwrite_original \"{jpegOutputPath}\"";
                string args = !string.IsNullOrEmpty(runner.Value.PrefixArgs)
                    ? $"{runner.Value.PrefixArgs} {rawArgs}"
                    : rawArgs;
                procRunner.Run(runner.Value.Command, args);
            }
            catch
            {
                // Best-effort only; exported JPEG is already complete and valid
            }
        }

        private static void TryApplyAuthorWithExifTool(string targetPath, string? author)
        {
            if (string.IsNullOrWhiteSpace(author)) return;
            try
            {
                var runner = MetadataService.FindExifToolRunner();
                if (runner == null) return;

                var procRunner = new ProcessRunner();
                string esc = author.Replace("\"", "\\\"");
                string rawArgs = $"-Artist=\"{esc}\" -Creator=\"{esc}\" -overwrite_original \"{targetPath}\"";
                string args = !string.IsNullOrEmpty(runner.Value.PrefixArgs)
                    ? $"{runner.Value.PrefixArgs} {rawArgs}"
                    : rawArgs;
                procRunner.Run(runner.Value.Command, args);
            }
            catch
            {
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte FloatToByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 1f) return 255;
            return (byte)(v * 255f + 0.5f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Smoothstep(float v)
        {
            float t = Math.Clamp(v, 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float ToneTail(float ev, float pivot, float strength)
        {
            float dist = pivot - ev;
            if (dist <= 0f || MathF.Abs(strength) < 1e-5f) return ev;
            float mapped = dist * MathF.Pow(2f, strength * dist / (1f + dist));
            return pivot - mapped;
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
        private static float SampleHighlightCurve(float ev, float[] mapped, float lastSlope)
        {
            if (ev <= 0f) return ev;
            if (ev >= ToneLutMaxEv) return mapped[ToneLutSize - 1] + (ev - ToneLutMaxEv) * lastSlope;

            float fIdx = ev * ((ToneLutSize - 1) / ToneLutMaxEv);
            int i0 = (int)fIdx;
            if (i0 >= ToneLutSize - 1) return mapped[ToneLutSize - 1];
            float frac = fIdx - i0;
            return mapped[i0] + frac * (mapped[i0 + 1] - mapped[i0]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void PreserveFilmHue(
            float refR, float refG, float refB,
            float adjR, float adjG, float adjB,
            out float outR, out float outG, out float outB)
        {
            float y = 0.2126f * refR + 0.7152f * refG + 0.0722f * refB;
            float target = Math.Clamp(0.2126f * adjR + 0.7152f * adjG + 0.0722f * adjB, 0f, 1f);

            float cR = refR - y;
            float cG = refG - y;
            float cB = refB - y;

            float refMin = MathF.Min(refR, MathF.Min(refG, refB));
            float refMax = MathF.Max(refR, MathF.Max(refG, refB));

            float gain = target / MathF.Max(y, 1e-6f);
            gain = MathF.Min(gain, target / MathF.Max(y - refMin, 1e-6f));
            gain = MathF.Min(gain, (1f - target) / MathF.Max(refMax - y, 1e-6f));

            float stR = target + gain * cR;
            float stG = target + gain * cG;
            float stB = target + gain * cB;

            float recW = Smoothstep((refMax - 0.85f) / 0.15f);
            outR = Math.Clamp(stR * (1f - recW) + adjR * recW, 0f, 1f);
            outG = Math.Clamp(stG * (1f - recW) + adjG * recW, 0f, 1f);
            outB = Math.Clamp(stB * (1f - recW) + adjB * recW, 0f, 1f);
        }

        private static void ComputeLumaAndBlur(float[] buf, int w, int h, int radius, out float[] luma, out float[] blurred, CancellationToken ct)
        {
            int count = w * h;
            luma = new float[count];
            blurred = new float[count];
            ComputeLumaAndBlurInto(buf, w, h, radius, luma, blurred, ct);
        }

        private static void ComputeLumaAndBlurPooled(float[] buf, int w, int h, int radius, out float[] luma, out float[] blurred, CancellationToken ct)
        {
            int count = w * h;
            luma = ArrayPool<float>.Shared.Rent(count);
            blurred = ArrayPool<float>.Shared.Rent(count);
            ComputeLumaAndBlurInto(buf, w, h, radius, luma, blurred, ct);
        }

        private static void ComputeLumaAndBlurInto(float[] buf, int w, int h, int radius, float[] lumaArr, float[] blurred, CancellationToken ct)
        {
            int count = w * h;
            Parallel.For(0, h, y =>
            {
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int idx = (rBase + x) * 3;
                    lumaArr[rBase + x] = 0.2126f * buf[idx] + 0.7152f * buf[idx + 1] + 0.0722f * buf[idx + 2];
                }
            });

            float[] temp = ArrayPool<float>.Shared.Rent(count);
            try
            {
                // Separable 2-pass box blur (approximates Gaussian cleanly in O(W*H))
                BoxBlurHorizontal(lumaArr, temp, w, h, radius, ct);
                BoxBlurVertical(temp, blurred, w, h, radius, ct);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(temp);
            }
        }

        private bool TryGetPreExposureLogLumaAndBlur(
            StageCacheBucket bucket,
            LinBaseCacheKey linKey,
            int w,
            int h,
            int radius,
            int slot,
            CancellationToken ct,
            out float[]? logLuma,
            out float[]? logBlur)
        {
            int count = w * h;
            int totalFloats = count * 3;
            float[]? linBufSnapshot = null;
            float[]? existingLogLuma = null;
            float[]? existingBlur = null;

            lock (_stageCacheLock)
            {
                if (bucket.LogLumaKey == linKey &&
                    bucket.LogLumaW == w && bucket.LogLumaH == h &&
                    bucket.LogLumaBuf != null && bucket.LogLumaBuf.Length == count)
                {
                    existingLogLuma = bucket.LogLumaBuf;
                    existingBlur = slot switch
                    {
                        0 => bucket.LogTexRadius == radius && bucket.LogTexBlurred != null && bucket.LogTexBlurred.Length == count ? bucket.LogTexBlurred : null,
                        1 => bucket.LogClarRadius == radius && bucket.LogClarBlurred != null && bucket.LogClarBlurred.Length == count ? bucket.LogClarBlurred : null,
                        _ => bucket.LogShpRadius == radius && bucket.LogShpBlurred != null && bucket.LogShpBlurred.Length == count ? bucket.LogShpBlurred : null
                    };
                    if (existingBlur != null)
                    {
                        logLuma = existingLogLuma;
                        logBlur = existingBlur;
                        return true;
                    }
                }
                else if (bucket.LinBaseKey == linKey && bucket.LinBaseBuf != null && bucket.LinBaseBuf.Length == totalFloats)
                {
                    linBufSnapshot = bucket.LinBaseBuf;
                }
                else
                {
                    logLuma = null;
                    logBlur = null;
                    return false;
                }
            }

            if (existingLogLuma == null)
            {
                if (linBufSnapshot == null)
                {
                    logLuma = null;
                    logBlur = null;
                    return false;
                }
                existingLogLuma = new float[count];
                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rBase = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = (rBase + x) * 3;
                        float lum = 0.2126f * linBufSnapshot[idx] + 0.7152f * linBufSnapshot[idx + 1] + 0.0722f * linBufSnapshot[idx + 2];
                        existingLogLuma[rBase + x] = FLog2ColorPipeline.FastLog2(MathF.Max(1e-4f, lum));
                    }
                });
                if (ct.IsCancellationRequested)
                {
                    logLuma = null;
                    logBlur = null;
                    return false;
                }
            }

            float[] blurred = new float[count];
            float[] temp = ArrayPool<float>.Shared.Rent(count);
            try
            {
                BoxBlurHorizontal(existingLogLuma, temp, w, h, radius, ct);
                BoxBlurVertical(temp, blurred, w, h, radius, ct);
            }
            finally
            {
                ArrayPool<float>.Shared.Return(temp);
            }

            if (ct.IsCancellationRequested)
            {
                logLuma = null;
                logBlur = null;
                return false;
            }

            lock (_stageCacheLock)
            {
                if (bucket.LogLumaKey != linKey || bucket.LogLumaW != w || bucket.LogLumaH != h)
                {
                    bucket.LogLumaKey = linKey;
                    bucket.LogLumaW = w;
                    bucket.LogLumaH = h;
                    bucket.LogLumaBuf = existingLogLuma;
                    bucket.LogTexRadius = 0; bucket.LogTexBlurred = null;
                    bucket.LogClarRadius = 0; bucket.LogClarBlurred = null;
                    bucket.LogShpRadius = 0; bucket.LogShpBlurred = null;
                }
                else if (bucket.LogLumaBuf == null)
                {
                    bucket.LogLumaBuf = existingLogLuma;
                }

                if (slot == 0) { bucket.LogTexRadius = radius; bucket.LogTexBlurred = blurred; }
                else if (slot == 1) { bucket.LogClarRadius = radius; bucket.LogClarBlurred = blurred; }
                else { bucket.LogShpRadius = radius; bucket.LogShpBlurred = blurred; }
            }

            logLuma = existingLogLuma;
            logBlur = blurred;
            return true;
        }

        private static void ApplyLogTextureWithPlanes(
            float[] buf, int w, int h, float[] logLuma, float[] logBlur, float strength, CancellationToken ct)
        {
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    int idx = p * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float logDet = logLuma[p] - logBlur[p];
                    float det = logDet * (0.07f + 0.19f * lum) * MathF.Min(1f, lum * 8f);
                    float tame = 1f - 0.60f * OkLabColorMath.Smoothstep(0.06f, 0.28f, MathF.Abs(det));
                    float delta = Math.Clamp(det, -0.25f, 0.25f) * strength * 0.85f * tame;
                    buf[idx] = Math.Clamp(r + delta, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(g + delta, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(b + delta, 0f, 1f);
                }
            });
        }

        private static void ApplyLogUnsharpWithPlanes(
            float[] buf, int w, int h, float[] logLuma, float[] logBlur, float amount, CancellationToken ct, bool midtoneWeighted = false)
        {
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    int idx = p * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float det = (logLuma[p] - logBlur[p]) * (0.07f + 0.19f * lum) * MathF.Min(1f, lum * 8f);
                    float rawDet = Math.Clamp(det, -0.35f, 0.35f);
                    float env = midtoneWeighted ? (0.35f + 0.65f * Math.Clamp(4f * lum * (1f - lum), 0f, 1f)) : 1f;
                    float detail = rawDet * amount * env;
                    buf[idx] = Math.Clamp(r + detail, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(g + detail, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(b + detail, 0f, 1f);
                }
            });
        }

        private static void ApplyLogGranularSharpeningWithPlanes(
            float[] buf, int w, int h, float[] logLuma, float[] logBlur,
            float amount, float radiusParam, float detailParam, float maskingParam, CancellationToken ct)
        {
            float amtNorm = Math.Clamp(amount / 100f, 0f, 1f);
            float radNorm = Math.Clamp(radiusParam, 0.5f, 3.0f);
            float detNorm = Math.Clamp(detailParam / 100f, 0f, 1f);
            float maskNorm = Math.Clamp(maskingParam / 100f, 0f, 1f);

            float limit = 0.03f * MathF.Pow(18f, detNorm);
            float gain = (0.55f + 0.35f * (radNorm - 0.5f) / 2.5f) * amtNorm * 1.35f;

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    int idx = p * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float det = (logLuma[p] - logBlur[p]) * (0.07f + 0.19f * lum) * MathF.Min(1f, lum * 8f);
                    float absDet = MathF.Abs(det);
                    float maskW = maskNorm > 0.005f
                        ? OkLabColorMath.Smoothstep(maskNorm * 0.045f, maskNorm * 0.045f + 0.040f, absDet)
                        : 1f;
                    if (maskW <= 1e-4f) continue;

                    float clipped = det / (1f + absDet / limit);
                    float boost = clipped * gain * maskW;
                    buf[idx] = Math.Clamp(r + boost, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(g + boost, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(b + boost, 0f, 1f);
                }
            });
        }

        private static void ApplyUnsharpLuma(float[] buf, int w, int h, int radius, float amount, CancellationToken ct, bool midtoneWeighted = false)
        {
            ComputeLumaAndBlur(buf, w, h, radius, out float[] luma, out float[] blurred, ct);
            ApplyUnsharpLumaWithPlanes(buf, w, h, luma, blurred, amount, ct, midtoneWeighted);
        }

        private static void ApplyUnsharpLumaWithPlanes(
            float[] buf, int w, int h, float[] luma, float[] blurred, float amount, CancellationToken ct, bool midtoneWeighted = false)
        {
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    float lum = luma[p];
                    float rawDet = Math.Clamp(lum - blurred[p], -0.35f, 0.35f);
                    float env = midtoneWeighted ? (0.35f + 0.65f * Math.Clamp(4f * lum * (1f - lum), 0f, 1f)) : 1f;
                    float detail = rawDet * amount * env;
                    int idx = p * 3;
                    buf[idx] = Math.Clamp(buf[idx] + detail, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(buf[idx + 1] + detail, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(buf[idx + 2] + detail, 0f, 1f);
                }
            });
        }

        private static void ApplyTextureLumaWithPlanes(
            float[] buf, int w, int h, float[] luma, float[] blurred, float strength, CancellationToken ct)
        {
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    float det = luma[p] - blurred[p];
                    // LightCraft-inspired halo taming: strong edges dampen micro-contrast so flat textures pop without haloes
                    float tame = 1f - 0.60f * OkLabColorMath.Smoothstep(0.06f, 0.28f, MathF.Abs(det));
                    float delta = Math.Clamp(det, -0.25f, 0.25f) * strength * 0.85f * tame;
                    int idx = p * 3;
                    buf[idx] = Math.Clamp(buf[idx] + delta, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(buf[idx + 1] + delta, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(buf[idx + 2] + delta, 0f, 1f);
                }
            });
        }

        private static void ApplyGranularSharpeningWithPlanes(
            float[] buf,
            int w,
            int h,
            float[] luma,
            float[] blurred,
            float amount,
            float radiusParam,
            float detailParam,
            float maskingParam,
            CancellationToken ct)
        {
            float amtNorm = Math.Clamp(amount / 100f, 0f, 1f);
            float radNorm = Math.Clamp(radiusParam, 0.5f, 3.0f);
            float detNorm = Math.Clamp(detailParam / 100f, 0f, 1f);
            float maskNorm = Math.Clamp(maskingParam / 100f, 0f, 1f);

            // Soft-clip edge halo limit rises smoothly with SharpenDetail; Gain reflects Radius
            float limit = 0.03f * MathF.Pow(18f, detNorm);
            float gain = (0.55f + 0.35f * (radNorm - 0.5f) / 2.5f) * amtNorm * 1.35f;

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rBase + x;
                    float det = luma[p] - blurred[p];
                    float absDet = MathF.Abs(det);
                    float maskW = maskNorm > 0.005f
                        ? OkLabColorMath.Smoothstep(maskNorm * 0.045f, maskNorm * 0.045f + 0.040f, absDet)
                        : 1f;
                    if (maskW <= 1e-4f) continue;

                    float clipped = det / (1f + absDet / limit);
                    float boost = clipped * gain * maskW;
                    int idx = p * 3;
                    buf[idx] = Math.Clamp(buf[idx] + boost, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(buf[idx + 1] + boost, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(buf[idx + 2] + boost, 0f, 1f);
                }
            });
        }

        internal static int ComputeNrSignature(RawEditParameters p, bool isInteractiveDraft = false)
        {
            var hc = new HashCode();
            hc.Add(isInteractiveDraft);
            hc.Add(MathF.Round(p.NoiseReduction, 1));
            hc.Add(MathF.Round(p.NoiseReductionDetail, 1));
            hc.Add(MathF.Round(p.NoiseReductionContrast, 1));
            hc.Add(MathF.Round(p.ColorNoiseReduction, 1));
            hc.Add(MathF.Round(p.ColorNoiseReductionDetail, 1));
            hc.Add(MathF.Round(p.ColorNoiseReductionSmoothness, 1));
            hc.Add(p.RemoveHotPixels);
            hc.Add(p.Spots.Count);
            for (int i = 0; i < p.Spots.Count; i++)
            {
                var sp = p.Spots[i];
                hc.Add(sp.Mode);
                hc.Add(MathF.Round(sp.Size, 4));
                hc.Add(MathF.Round(sp.Feather, 1));
                hc.Add(MathF.Round(sp.Opacity, 1));
                hc.Add(sp.SourceOffsetX);
                hc.Add(sp.SourceOffsetY);
                hc.Add(sp.Points.Count);
                if (sp.Points.Count > 0) hc.Add(sp.Points[0]);
            }
            hc.Add(p.RedEyes.Count);
            for (int i = 0; i < p.RedEyes.Count; i++)
            {
                var re = p.RedEyes[i];
                hc.Add(re.CenterX); hc.Add(re.CenterY);
                hc.Add(re.PupilSize); hc.Add(re.Darken); hc.Add(re.IsPetEye); hc.Add(re.AddCatchlight);
            }
            hc.Add(p.LensBlur.Enabled);
            if (p.LensBlur.Enabled)
            {
                hc.Add(MathF.Round(p.LensBlur.Amount, 1));
                hc.Add(MathF.Round(p.LensBlur.Boost, 1));
                hc.Add(MathF.Round(p.LensBlur.Transition, 1));
                hc.Add(p.LensBlur.Shape);
                hc.Add(p.LensBlur.FocusX); hc.Add(p.LensBlur.FocusY); hc.Add(p.LensBlur.FocusRadius);
                hc.Add(p.LensBlur.FocusMaskId);
                hc.Add(p.LensBlur.FocusStrokes.Count);
                hc.Add(p.LensBlur.BlurStrokes.Count);
            }
            for (int i = 0; i < p.Masks.Count; i++)
            {
                var m = p.Masks[i];
                if (m.IsEnabled && m.Adjustments.LensBlur > 0.1f)
                {
                    hc.Add(m.Id);
                    hc.Add(MathF.Round(m.Adjustments.LensBlur, 1));
                    hc.Add(m.Adjustments.LensBlurOutside);
                    hc.Add(MathF.Round(m.Adjustments.LensBlurBoost, 1));
                    hc.Add(MathF.Round(m.Adjustments.Amount, 1));
                    hc.Add(m.RefineEdges);
                    hc.Add(m.Components.Count);
                }
            }
            return hc.ToHashCode();
        }

        private static int ComputeMasksSignature(RawEditParameters p)
        {
            var hc = new HashCode();
            hc.Add(p.Masks.Count);
            for (int i = 0; i < p.Masks.Count; i++)
            {
                var m = p.Masks[i];
                hc.Add(m.Id);
                hc.Add(m.IsEnabled);
                if (!m.IsEnabled) continue;
                hc.Add(m.IsInverted);
                hc.Add(MathF.Round(m.Opacity, 1));
                hc.Add(MathF.Round(m.RefineEdges, 1));
                var a = m.Adjustments;
                hc.Add(a.Amount); hc.Add(a.ExposureEv); hc.Add(a.Contrast);
                hc.Add(a.Highlights); hc.Add(a.Shadows); hc.Add(a.Whites); hc.Add(a.Blacks);
                hc.Add(a.TemperatureShift); hc.Add(a.TintShift); hc.Add(a.HueShiftDeg); hc.Add(a.Saturation);
                hc.Add(a.Clarity); hc.Add(a.Texture); hc.Add(a.Dehaze); hc.Add(a.Sharpness); hc.Add(a.NoiseReduction);
                hc.Add(a.Moire); hc.Add(a.Defringe); hc.Add(a.ColorHue); hc.Add(a.ColorSat);
                hc.Add(m.Components.Count);
                for (int j = 0; j < m.Components.Count; j++)
                {
                    var c = m.Components[j];
                    hc.Add(c.Type); hc.Add(c.Operation); hc.Add(c.IsEnabled); hc.Add(c.IsInverted);
                    hc.Add(c.StartX); hc.Add(c.StartY); hc.Add(c.EndX); hc.Add(c.EndY);
                    hc.Add(c.CenterX); hc.Add(c.CenterY); hc.Add(c.RadiusX); hc.Add(c.RadiusY); hc.Add(c.AngleDeg);
                    hc.Add(c.Feather); hc.Add(c.MinLuma); hc.Add(c.MaxLuma); hc.Add(c.LumaSmoothness);
                    hc.Add(c.TargetHue); hc.Add(c.HueRange); hc.Add(c.MinSaturation); hc.Add(c.ColorSmoothness);
                    hc.Add(c.ObjectEdge); hc.Add(c.ObjectHints.Count);
                    hc.Add(c.Strokes.Count);
                    for (int s = 0; s < c.Strokes.Count; s++)
                    {
                        var st = c.Strokes[s];
                        hc.Add(st.RadiusNorm); hc.Add(st.Feather); hc.Add(st.Flow); hc.Add(st.Density);
                        hc.Add(st.IsEraser); hc.Add(st.AutoMask); hc.Add(st.Points.Count);
                        if (st.Points.Count > 0) hc.Add(st.Points[^1]);
                    }
                }
            }
            return hc.ToHashCode();
        }

        private static int ComputePreDehazeHash(
            DecodedLinearRaw raw,
            float baseLiftEv,
            float asShotKelvin,
            float asShotTint,
            RawEditParameters p,
            int nrSig)
        {
            var hc = new HashCode();
            hc.Add(raw.Width);
            hc.Add(raw.Height);
            hc.Add(baseLiftEv);
            hc.Add(asShotKelvin);
            hc.Add(asShotTint);
            hc.Add(p.WhiteBalance);
            hc.Add(p.TemperatureKelvin);
            hc.Add(p.Tint);
            hc.Add(p.WbShiftRed);
            hc.Add(p.WbShiftBlue);
            hc.Add(p.ExposureEv);
            hc.Add(p.Contrast);
            hc.Add(p.Highlights);
            hc.Add(p.Shadows);
            hc.Add(p.Whites);
            hc.Add(p.Blacks);
            hc.Add(p.DynamicRange);
            hc.Add(nrSig);
            hc.Add(p.MonoFilter);
            hc.Add(p.FilmProfile);
            hc.Add(p.CustomLutId);
            hc.Add(p.LutStrength);
            hc.Add(ComputeCurveSignature(p));
            return hc.ToHashCode();
        }

        private static int ComputePostColorSignature(RawEditParameters p, PointColorTarget? visualizePointColor)
        {
            var hc = new HashCode();
            hc.Add(p.Saturation);
            hc.Add(p.Vibrance);
            hc.Add(p.ColorChrome);
            hc.Add(p.ColorChromeBlue);
            hc.Add(p.Vignette);
            if (MathF.Abs(p.Vignette) > 0.01f)
            {
                hc.Add(p.VignetteMidpoint);
                hc.Add(p.VignetteRoundness);
                hc.Add(p.VignetteFeather);
                hc.Add(p.VignetteHighlights);
                hc.Add(p.VignetteStyle);
            }
            if (!p.ColorMixer.IsNeutral)
            {
                for (int i = 0; i < 8; i++)
                {
                    var b = p.ColorMixer.GetBand(i);
                    hc.Add(b.Hue); hc.Add(b.Saturation); hc.Add(b.Luminance);
                }
            }
            hc.Add(p.PointColors.Count);
            for (int i = 0; i < p.PointColors.Count; i++)
            {
                var pt = p.PointColors[i];
                hc.Add(pt.Lum); hc.Add(pt.Chroma); hc.Add(pt.HueDeg);
                hc.Add(pt.HueShift); hc.Add(pt.SatShift); hc.Add(pt.LumShift);
                hc.Add(pt.Variance); hc.Add(pt.Range); hc.Add(pt.HueRange); hc.Add(pt.SatRange); hc.Add(pt.LumRange);
            }
            if (!p.ColorGrading.IsNeutral)
            {
                hc.Add(p.ColorGrading.Shadows);
                hc.Add(p.ColorGrading.Midtones);
                hc.Add(p.ColorGrading.Highlights);
                hc.Add(p.ColorGrading.Global);
                hc.Add(p.ColorGrading.Blending);
                hc.Add(p.ColorGrading.Balance);
            }
            hc.Add(p.ConvertToGrayscale);
            if (p.ConvertToGrayscale && !p.GrayscaleMix.IsNeutral)
            {
                hc.Add(p.GrayscaleMix.Red);
                hc.Add(p.GrayscaleMix.Orange);
                hc.Add(p.GrayscaleMix.Yellow);
                hc.Add(p.GrayscaleMix.Green);
                hc.Add(p.GrayscaleMix.Aqua);
                hc.Add(p.GrayscaleMix.Blue);
                hc.Add(p.GrayscaleMix.Purple);
                hc.Add(p.GrayscaleMix.Magenta);
            }
            if (visualizePointColor != null)
            {
                hc.Add(visualizePointColor.Lum);
                hc.Add(visualizePointColor.Chroma);
                hc.Add(visualizePointColor.HueDeg);
                hc.Add(visualizePointColor.Range);
            }
            return hc.ToHashCode();
        }

        private static void ApplyHotPixelRemoval(float[] buf, int w, int h, CancellationToken ct)
        {
            float[] orig = ArrayPool<float>.Shared.Rent(buf.Length);
            try
            {
                Buffer.BlockCopy(buf, 0, orig, 0, buf.Length * sizeof(float));

                Parallel.For(1, h - 1, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rowStride = w * 3;
                    for (int x = 1; x < w - 1; x++)
                    {
                        int idx = y * rowStride + x * 3;
                        for (int ch = 0; ch < 3; ch++)
                        {
                            float c = orig[idx + ch];
                            if (c <= 0.01f) continue;

                            float n0 = orig[(y - 1) * rowStride + x * 3 + ch];
                            float n1 = orig[(y + 1) * rowStride + x * 3 + ch];
                            float n2 = orig[y * rowStride + (x - 1) * 3 + ch];
                            float n3 = orig[y * rowStride + (x + 1) * 3 + ch];
                            float maxN = MathF.Max(MathF.Max(n0, n1), MathF.Max(n2, n3));
                            if (c > maxN * 3.2f + 0.025f)
                            {
                                // Single isolated outlier spike: replace with cardinal neighbor median/average
                                buf[idx + ch] = (n0 + n1 + n2 + n3) * 0.25f;
                            }
                        }
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(orig);
            }
        }

        internal const int DisplayToneLutSize = 1025;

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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float EvalDisplayToneLut(float[] tbl, float x)
        {
            if (!(x > 0f)) return tbl[0];
            if (x >= 1f) return tbl[DisplayToneLutSize - 1];
            float fi = x * (DisplayToneLutSize - 1);
            int idx = (int)fi;
            if (idx >= DisplayToneLutSize - 1) return tbl[DisplayToneLutSize - 1];
            float frac = fi - idx;
            return tbl[idx] + frac * (tbl[idx + 1] - tbl[idx]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyDisplayToneMix(float[] perChannelLut, ref float r, ref float g, ref float b)
        {
            // LightCraft Mix: ~55% per-channel + ~45% luminance scaling keeps blacks crisp without chalky desaturation
            const float mixPc = 0.55f;
            float pcR = EvalDisplayToneLut(perChannelLut, r);
            float pcG = EvalDisplayToneLut(perChannelLut, g);
            float pcB = EvalDisplayToneLut(perChannelLut, b);

            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            float lR, lG, lB;
            if (lum > 1e-5f)
            {
                float tLum = EvalDisplayToneLut(perChannelLut, lum);
                float s = tLum / lum;
                lR = Math.Clamp(r * s, 0f, 1f);
                lG = Math.Clamp(g * s, 0f, 1f);
                lB = Math.Clamp(b * s, 0f, 1f);
            }
            else
            {
                float liftAtZero = perChannelLut[0];
                lR = liftAtZero;
                lG = liftAtZero;
                lB = liftAtZero;
            }

            r = Math.Clamp(pcR * mixPc + lR * (1f - mixPc), 0f, 1f);
            g = Math.Clamp(pcG * mixPc + lG * (1f - mixPc), 0f, 1f);
            b = Math.Clamp(pcB * mixPc + lB * (1f - mixPc), 0f, 1f);
        }

        /// <summary>
        /// LightCraft-inspired perceptual display tone curve applied post-LUT:
        /// soft-knee linear Blacks toe (crushes to ink black without muting whites; lifts deep black cleanly),
        /// upper-tone Whites move with peak stretch, and middle-grey anchored perceptual S-curve Contrast.
        /// </summary>
        private static void ApplyDisplayToneSliders(
            float[] buf,
            int w,
            int h,
            float contrast,
            float whites,
            float blacks,
            CancellationToken ct)
        {
            float[] perChannelLut = BuildDisplayToneLut(contrast, whites, blacks);

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rowStart = y * w * 3;
                for (int x = 0; x < w; x++)
                {
                    int idx = rowStart + x * 3;
                    float r = buf[idx];
                    float g = buf[idx + 1];
                    float b = buf[idx + 2];
                    ApplyDisplayToneMix(perChannelLut, ref r, ref g, ref b);
                    buf[idx] = r;
                    buf[idx + 1] = g;
                    buf[idx + 2] = b;
                }
            });
        }

        private static void ComputeDehazeDarkChannelAndAirlight(
            float[] buf,
            int w,
            int h,
            out float[] darkBlurred,
            out float airlight,
            CancellationToken ct)
        {
            int count = w * h;
            float[] dark = ArrayPool<float>.Shared.Rent(count);
            float[] tmp = ArrayPool<float>.Shared.Rent(count);
            try
            {
                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = (row + x) * 3;
                        float lr = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx]);
                        float lg = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx + 1]);
                        float lb = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx + 2]);
                        dark[row + x] = MathF.Min(lr, MathF.Min(lg, lb));
                    }
                });

                int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 100f), 2, 24);
                darkBlurred = new float[count];
                if (w >= 4 && h >= 4)
                {
                    BoxBlurHorizontal(dark, tmp, w, h, radius, ct);
                    BoxBlurVertical(tmp, darkBlurred, w, h, radius, ct);
                }
                else
                {
                    Array.Copy(dark, darkBlurred, count);
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(dark);
                ArrayPool<float>.Shared.Return(tmp);
            }

            // 99.5th percentile airlight sampled at stride 7 (LightCraft local.rs::airlight)
            int sampleCap = (count + 6) / 7;
            var samples = new List<float>(Math.Max(1, sampleCap));
            for (int i = 0; i < count; i += 7)
            {
                samples.Add(darkBlurred[i]);
            }
            if (samples.Count == 0)
            {
                airlight = 1f;
                return;
            }
            samples.Sort();
            int kIdx = Math.Clamp((int)(samples.Count * 0.995f), 0, samples.Count - 1);
            airlight = MathF.Max(0.05f, samples[kIdx]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyDehazeLinearPixel(
            ref float lr,
            ref float lg,
            ref float lb,
            float darkBlur,
            float d,
            float airlight,
            float invAir)
        {
            float minCh = MathF.Min(lr, MathF.Min(lg, lb));
            float veil = Math.Clamp(MathF.Min(darkBlur, minCh) * invAir, 0f, 1f);
            if (d > 0f)
            {
                float dPos = MathF.Min(1f, d) * 0.92f;
                float t = MathF.Max(0.14f, 1f - dPos * veil);
                float invT = 1f / t;
                float airCut = airlight * (1f - t);
                lr = MathF.Max(0f, (lr - airCut) * invT);
                lg = MathF.Max(0f, (lg - airCut) * invT);
                lb = MathF.Max(0f, (lb - airCut) * invT);
            }
            else
            {
                float dNegBase = MathF.Min(1f, -d) * 0.65f;
                float negTarget = airlight * 0.90f;
                float amt = dNegBase * (0.35f + 0.65f * veil);
                lr += (negTarget - lr) * amt;
                lg += (negTarget - lg) * amt;
                lb += (negTarget - lb) * amt;
            }
        }

        private static void ApplyGlobalDehaze(float[] buf, int w, int h, float dehaze, CancellationToken ct)
        {
            float d = Math.Clamp(dehaze / 100f, -1f, 1f);
            if (MathF.Abs(d) <= 0.001f) return;

            ComputeDehazeDarkChannelAndAirlight(buf, w, h, out float[] darkBlurred, out float airlight, ct);
            if (ct.IsCancellationRequested) return;
            ApplyGlobalDehazeWithPlane(buf, w, h, dehaze, darkBlurred, airlight, ct);
        }

        private static void ApplyGlobalDehazeWithPlane(
            float[] buf, int w, int h, float dehaze, float[] darkBlurred, float airlight, CancellationToken ct)
        {
            float d = Math.Clamp(dehaze / 100f, -1f, 1f);
            if (MathF.Abs(d) <= 0.001f) return;

            float invAir = 1f / airlight;

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int px = row + x;
                    int idx = px * 3;
                    float lr = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx]);
                    float lg = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx + 1]);
                    float lb = FLog2ColorPipeline.SrgbToLinearChannel(buf[idx + 2]);

                    ApplyDehazeLinearPixel(ref lr, ref lg, ref lb, darkBlurred[px], d, airlight, invAir);

                    buf[idx] = FLog2ColorPipeline.LinearToSrgbChannel(lr);
                    buf[idx + 1] = FLog2ColorPipeline.LinearToSrgbChannel(lg);
                    buf[idx + 2] = FLog2ColorPipeline.LinearToSrgbChannel(lb);
                }
            });
        }

        private static int ComputeCalibrationSignature(RawEditParameters p)
        {
            if (p.Calibration.IsNeutral) return 0;
            var hc = new HashCode();
            var c = p.Calibration;
            hc.Add(c.ShadowTint);
            hc.Add(c.RedHue); hc.Add(c.RedSaturation);
            hc.Add(c.GreenHue); hc.Add(c.GreenSaturation);
            hc.Add(c.BlueHue); hc.Add(c.BlueSaturation);
            return hc.ToHashCode() | 1;
        }

        private static int ComputeCurveSignature(RawEditParameters p)
        {
            if (!p.HasAnyCurveModifications) return 0;
            var hc = new HashCode();
            static void AddCurve(ref HashCode h, List<ToneCurvePoint> pts)
            {
                h.Add(pts.Count);
                for (int i = 0; i < pts.Count; i++)
                {
                    h.Add(pts[i].X);
                    h.Add(pts[i].Y);
                }
            }
            AddCurve(ref hc, p.CurveRgb);
            AddCurve(ref hc, p.CurveRed);
            AddCurve(ref hc, p.CurveGreen);
            AddCurve(ref hc, p.CurveBlue);
            if (!p.ParametricCurve.IsNeutral)
            {
                var pm = p.ParametricCurve;
                hc.Add(pm.Highlights); hc.Add(pm.Lights);
                hc.Add(pm.Darks); hc.Add(pm.Shadows);
                hc.Add(pm.ShadowSplit); hc.Add(pm.MidtoneSplit); hc.Add(pm.HighlightSplit);
            }
            return hc.ToHashCode();
        }

        private readonly struct PreparedMaskParams
        {
            public readonly ImageMask Mask;
            public readonly MaskAdjustments Adj;
            public readonly bool HasMods;
            public readonly bool HasLinearWork;
            public readonly float RMult;
            public readonly float GMult;
            public readonly float BMult;
            public readonly bool HasDehaze;
            public readonly float DehazeNorm;
            public readonly bool HasHlSh;
            public readonly float[]? DisplayToneLut;
            public readonly float AmountMult;
            public readonly bool HasTexture;
            public readonly bool HasLocalArtifactOrColor;

            public PreparedMaskParams(ImageMask mask)
            {
                Mask = mask;
                Adj = mask.Adjustments;
                AmountMult = Math.Clamp(Adj.Amount / 100f, 0f, 2f);
                HasMods = Adj.HasModifications && AmountMult > 0.001f;

                bool hasTempTint = MathF.Abs(Adj.TemperatureShift) > 0.05f || MathF.Abs(Adj.TintShift) > 0.05f;
                bool hasExp = MathF.Abs(Adj.ExposureEv) > 0.005f;
                HasDehaze = MathF.Abs(Adj.Dehaze) > 0.1f;
                HasLinearWork = HasMods && (hasExp || hasTempTint || HasDehaze);

                float expGain = hasExp ? MathF.Pow(2f, Adj.ExposureEv) : 1f;
                if (hasTempTint)
                {
                    float ts = Adj.TemperatureShift / 100f;
                    float ti = Adj.TintShift / 100f;
                    RMult = expGain * MathF.Max(0.25f, 1f + ts * 0.26f + ti * 0.10f);
                    GMult = expGain * MathF.Max(0.25f, 1f - ti * 0.20f);
                    BMult = expGain * MathF.Max(0.25f, 1f - ts * 0.26f + ti * 0.10f);
                }
                else
                {
                    RMult = expGain;
                    GMult = expGain;
                    BMult = expGain;
                }

                DehazeNorm = HasDehaze ? Math.Clamp(Adj.Dehaze / 100f, -1f, 1f) : 0f;

                HasHlSh = HasMods && (MathF.Abs(Adj.Highlights) > 0.05f || MathF.Abs(Adj.Shadows) > 0.05f);
                bool hasDisplayLut = HasMods && (MathF.Abs(Adj.Contrast) > 0.05f ||
                                                 MathF.Abs(Adj.Whites) > 0.05f ||
                                                 MathF.Abs(Adj.Blacks) > 0.05f);
                DisplayToneLut = hasDisplayLut ? BuildDisplayToneLut(Adj.Contrast, Adj.Whites, Adj.Blacks) : null;
                HasTexture = HasMods && MathF.Abs(Adj.Texture) > 0.1f;
                HasLocalArtifactOrColor = HasMods && (Adj.Moire > 0.1f || Adj.Defringe > 0.1f || Adj.ColorSat > 0.1f);
            }
        }

        private static void ApplyLocalMasks(
            float[] buf,
            int w,
            int h,
            RawEditParameters p,
            int originX,
            int originY,
            int fullWidth,
            int fullHeight,
            bool isCroppedCanvas,
            string? overlayMaskId,
            MaskOverlayStyle overlayStyle,
            CancellationToken ct)
        {
            bool showAllOverlays = string.Equals(overlayMaskId, LocalMaskEnhancements.AllMasksOverlayToken, StringComparison.Ordinal);
            var activeMasks = new List<ImageMask>(p.Masks.Count);
            bool needsClarity = false;
            bool needsTexture = false;
            bool needsDetail = false;
            bool needsDehaze = false;
            for (int i = 0; i < p.Masks.Count; i++)
            {
                var m = p.Masks[i];
                if (!m.IsEnabled || m.Components.Count == 0) continue;
                bool isOverlayTarget = overlayMaskId != null &&
                    (showAllOverlays || string.Equals(m.Id, overlayMaskId, StringComparison.Ordinal));
                if (!m.Adjustments.HasModifications && !isOverlayTarget) continue;

                activeMasks.Add(m);
                if (MathF.Abs(m.Adjustments.Clarity) > 0.1f) needsClarity = true;
                if (MathF.Abs(m.Adjustments.Texture) > 0.1f) needsTexture = true;
                if (m.Adjustments.Sharpness > 0.1f || m.Adjustments.NoiseReduction > 0.1f) needsDetail = true;
                if (MathF.Abs(m.Adjustments.Dehaze) > 0.1f) needsDehaze = true;
            }

            if (activeMasks.Count == 0) return;

            var preparedMasks = new PreparedMaskParams[activeMasks.Count];
            for (int i = 0; i < activeMasks.Count; i++)
            {
                preparedMasks[i] = new PreparedMaskParams(activeMasks[i]);
            }

            int refW = Math.Max(1, fullWidth > 0 ? fullWidth : w);
            int refH = Math.Max(1, fullHeight > 0 ? fullHeight : h);
            float cropL = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropLeft, 0f, 0.99f) : 0f;
            float cropT = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropTop, 0f, 0.99f) : 0f;
            float cropW = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropWidth, 0.01f, 1f - cropL) : 1f;
            float cropH = isCroppedCanvas && p.HasCrop ? Math.Clamp(p.CropHeight, 0.01f, 1f - cropT) : 1f;

            int fullUncropW = Math.Max(1, (int)MathF.Round(refW / cropW));
            int fullUncropH = Math.Max(1, (int)MathF.Round(refH / cropH));
            MaskEvaluator.PrepareForRender(activeMasks, fullUncropW, fullUncropH);
            float aspectScaleX = fullUncropW >= fullUncropH ? (float)fullUncropW / fullUncropH : 1f;
            float aspectScaleY = fullUncropH > fullUncropW ? (float)fullUncropH / fullUncropW : 1f;

            float[]?[] maskPlanes = new float[activeMasks.Count][];
            for (int i = 0; i < activeMasks.Count; i++)
            {
                if (LocalMaskEnhancements.NeedsPlaneEvaluation(activeMasks[i]))
                {
                    maskPlanes[i] = LocalMaskEnhancements.ComputeMaskAlphaPlane(
                        activeMasks[i], buf, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, aspectScaleX, aspectScaleY, ct);
                }
            }

            float[]? dehazeDarkBlurred = null;
            float dehazeAirlight = 1f;
            float dehazeInvAir = 1f;
            if (needsDehaze)
            {
                ComputeDehazeDarkChannelAndAirlight(buf, w, h, out dehazeDarkBlurred, out dehazeAirlight, ct);
                dehazeInvAir = 1f / dehazeAirlight;
            }

            float[]? clarityLuma = null;
            float[]? clarityBlurred = null;
            if (needsClarity && w >= 8 && h >= 8)
            {
                int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24);
                ComputeLumaAndBlur(buf, w, h, radius, out clarityLuma, out clarityBlurred, ct);
            }

            float[]? textureLuma = null;
            float[]? textureBlurred = null;
            if (needsTexture && w >= 6 && h >= 6)
            {
                int texRadius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 300f), 2, 10);
                if (clarityLuma != null && texRadius == Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24))
                {
                    textureLuma = clarityLuma;
                    textureBlurred = clarityBlurred;
                }
                else
                {
                    ComputeLumaAndBlur(buf, w, h, texRadius, out textureLuma, out textureBlurred, ct);
                }
            }

            float[]? detailLuma = null;
            float[]? detailBlurred = null;
            if (needsDetail && w >= 4 && h >= 4)
            {
                int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) / 1400f), 1, 3);
                if (clarityLuma != null && radius == Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24))
                {
                    detailLuma = clarityLuma;
                    detailBlurred = clarityBlurred;
                }
                else
                {
                    ComputeLumaAndBlur(buf, w, h, radius, out detailLuma, out detailBlurred, ct);
                }
            }

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rowStart = y * w;
                float nyDisp = ((originY + y) + 0.5f) / refH;
                float uy = cropT + nyDisp * cropH;

                for (int x = 0; x < w; x++)
                {
                    int px = rowStart + x;
                    int idx = px * 3;
                    float origR = buf[idx];
                    float origG = buf[idx + 1];
                    float origB = buf[idx + 2];
                    float origLum = 0.2126f * origR + 0.7152f * origG + 0.0722f * origB;

                    float nxDisp = ((originX + x) + 0.5f) / refW;
                    float ux = cropL + nxDisp * cropW;

                    float curR = origR;
                    float curG = origG;
                    float curB = origB;
                    float overlayAlpha = 0f;

                    for (int mIdx = 0; mIdx < preparedMasks.Length; mIdx++)
                    {
                        ref readonly var pm = ref preparedMasks[mIdx];
                        var mask = pm.Mask;
                        float[]? prePlane = maskPlanes[mIdx];
                        float rawAlpha = prePlane != null
                            ? prePlane[px]
                            : MaskEvaluator.EvaluateMask(mask, ux, uy, origR, origG, origB, origLum, aspectScaleX, aspectScaleY);
                        if (rawAlpha <= 0.001f) continue;

                        if (overlayMaskId != null &&
                            (showAllOverlays || string.Equals(mask.Id, overlayMaskId, StringComparison.Ordinal)))
                        {
                            overlayAlpha = MathF.Max(overlayAlpha, rawAlpha);
                        }

                        if (!pm.HasMods) continue;
                        float alpha = Math.Clamp(rawAlpha * pm.AmountMult, 0f, 1f);
                        var adj = pm.Adj;

                        float ar = curR;
                        float ag = curG;
                        float ab = curB;

                        if (pm.HasLinearWork)
                        {
                            float lr = FLog2ColorPipeline.SrgbToLinearChannel(ar) * pm.RMult;
                            float lg = FLog2ColorPipeline.SrgbToLinearChannel(ag) * pm.GMult;
                            float lb = FLog2ColorPipeline.SrgbToLinearChannel(ab) * pm.BMult;

                            if (pm.HasDehaze && dehazeDarkBlurred != null)
                            {
                                ApplyDehazeLinearPixel(ref lr, ref lg, ref lb, dehazeDarkBlurred[px], pm.DehazeNorm, dehazeAirlight, dehazeInvAir);
                            }

                            ar = FLog2ColorPipeline.LinearToSrgbChannel(lr);
                            ag = FLog2ColorPipeline.LinearToSrgbChannel(lg);
                            ab = FLog2ColorPipeline.LinearToSrgbChannel(lb);
                        }

                        // Smoothstep Highlights / Shadows shaping
                        if (pm.HasHlSh)
                        {
                            float lum = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
                            if (lum > 1e-5f)
                            {
                                float tLum = lum;
                                if (MathF.Abs(adj.Shadows) > 0.05f)
                                {
                                    float wS = 1f - Smoothstep(tLum / 0.58f);
                                    tLum = Math.Clamp(tLum + (adj.Shadows / 100f) * 0.30f * wS * (0.25f + 0.75f * (1f - tLum)), 0f, 1f);
                                }
                                if (MathF.Abs(adj.Highlights) > 0.05f)
                                {
                                    float wH = Smoothstep((tLum - 0.35f) / 0.65f);
                                    tLum = Math.Clamp(tLum + (adj.Highlights / 100f) * 0.28f * wH, 0f, 1f);
                                }

                                float scale = tLum / lum;
                                ar = Math.Clamp(ar * scale, 0f, 1f);
                                ag = Math.Clamp(ag * scale, 0f, 1f);
                                ab = Math.Clamp(ab * scale, 0f, 1f);
                            }
                        }

                        // Perceptual Display Tone LUT (Contrast, Whites, Blacks with Mix blend & true-black lift)
                        if (pm.DisplayToneLut != null)
                        {
                            ApplyDisplayToneMix(pm.DisplayToneLut, ref ar, ref ag, ref ab);
                        }

                        // Color adjustments (Hue Shift & Saturation)
                        if (MathF.Abs(adj.HueShiftDeg) > 0.1f)
                        {
                            MaskEvaluator.RgbToHsl(ar, ag, ab, out float hh, out float ss, out float ll);
                            hh = (hh + adj.HueShiftDeg / 360f) % 1f;
                            if (hh < 0f) hh += 1f;
                            MaskEvaluator.HslToRgb(hh, ss, ll, out ar, out ag, out ab);
                        }
                        if (MathF.Abs(adj.Saturation) > 0.05f)
                        {
                            float sLum = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
                            float satMult = MathF.Max(0f, 1f + adj.Saturation / 100f);
                            ar = Math.Clamp(sLum + (ar - sLum) * satMult, 0f, 1f);
                            ag = Math.Clamp(sLum + (ag - sLum) * satMult, 0f, 1f);
                            ab = Math.Clamp(sLum + (ab - sLum) * satMult, 0f, 1f);
                        }

                        // Moire / Defringe / Colorize
                        if (pm.HasLocalArtifactOrColor)
                        {
                            LocalMaskEnhancements.ApplyLocalColorAndArtifactOps(ref ar, ref ag, ref ab, buf, x, y, w, h, adj);
                        }

                        // Texture (medium-fine surface micro-contrast)
                        if (pm.HasTexture && textureLuma != null && textureBlurred != null)
                        {
                            float tDet = Math.Clamp(textureLuma[px] - textureBlurred[px], -0.25f, 0.25f) * (adj.Texture / 100f) * 0.65f;
                            ar = Math.Clamp(ar + tDet, 0f, 1f);
                            ag = Math.Clamp(ag + tDet, 0f, 1f);
                            ab = Math.Clamp(ab + tDet, 0f, 1f);
                        }

                        // Clarity (midtone-weighted) / Sharpness / Noise Reduction
                        if (clarityLuma != null && clarityBlurred != null && MathF.Abs(adj.Clarity) > 0.1f)
                        {
                            float cLum = clarityLuma[px];
                            float rawDet = Math.Clamp(cLum - clarityBlurred[px], -0.35f, 0.35f);
                            float env = 0.35f + 0.65f * Math.Clamp(4f * cLum * (1f - cLum), 0f, 1f);
                            float cDet = rawDet * (adj.Clarity / 100f) * 0.45f * env;
                            ar = Math.Clamp(ar + cDet, 0f, 1f);
                            ag = Math.Clamp(ag + cDet, 0f, 1f);
                            ab = Math.Clamp(ab + cDet, 0f, 1f);
                        }
                        if (detailLuma != null && detailBlurred != null)
                        {
                            float diff = detailLuma[px] - detailBlurred[px];
                            if (adj.Sharpness > 0.1f)
                            {
                                float sDet = diff * (adj.Sharpness / 100f) * 0.75f;
                                ar = Math.Clamp(ar + sDet, 0f, 1f);
                                ag = Math.Clamp(ag + sDet, 0f, 1f);
                                ab = Math.Clamp(ab + sDet, 0f, 1f);
                            }
                            if (adj.NoiseReduction > 0.1f)
                            {
                                float nrSub = diff * (adj.NoiseReduction / 100f) * 0.72f;
                                ar = Math.Clamp(ar - nrSub, 0f, 1f);
                                ag = Math.Clamp(ag - nrSub, 0f, 1f);
                                ab = Math.Clamp(ab - nrSub, 0f, 1f);
                            }
                        }

                        curR += alpha * (ar - curR);
                        curG += alpha * (ag - curG);
                        curB += alpha * (ab - curB);
                    }

                    if (overlayMaskId != null)
                    {
                        if (overlayStyle == MaskOverlayStyle.MaskOnWhiteBlack)
                        {
                            curR = curG = curB = Math.Clamp(overlayAlpha, 0f, 1f);
                        }
                        else if (overlayStyle == MaskOverlayStyle.TintOnBw)
                        {
                            float bw = 0.2126f * curR + 0.7152f * curG + 0.0722f * curB;
                            float ov = overlayAlpha > 0.005f ? Math.Clamp(overlayAlpha * 0.55f, 0f, 0.60f) : 0f;
                            curR = bw * (1f - ov) + 0.96f * ov;
                            curG = bw * (1f - ov) + 0.14f * ov;
                            curB = bw * (1f - ov) + 0.20f * ov;
                        }
                        else if (overlayAlpha > 0.005f)
                        {
                            float ov = Math.Clamp(overlayAlpha * 0.50f, 0f, 0.55f);
                            curR = curR * (1f - ov) + 0.96f * ov;
                            curG = curG * (1f - ov) + 0.14f * ov;
                            curB = curB * (1f - ov) + 0.20f * ov;
                        }
                    }

                    buf[idx] = Math.Clamp(curR, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(curG, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(curB, 0f, 1f);
                }
            });
        }

        private static void BoxBlurHorizontal(float[] src, float[] dst, int w, int h, int r, CancellationToken ct)
        {
            float inv = 1f / (2 * r + 1);
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * w;
                float sum = src[row] * (r + 1);
                for (int i = 1; i <= r; i++) sum += src[row + Math.Min(i, w - 1)];

                for (int x = 0; x < w; x++)
                {
                    dst[row + x] = sum * inv;
                    int addIdx = Math.Min(x + r + 1, w - 1);
                    int subIdx = Math.Max(x - r, 0);
                    sum += src[row + addIdx] - src[row + subIdx];
                }
            });
        }

        private static void BoxBlurVertical(float[] src, float[] dst, int w, int h, int r, CancellationToken ct)
        {
            float inv = 1f / (2 * r + 1);
            Parallel.For(0, w, x =>
            {
                if (ct.IsCancellationRequested) return;
                float sum = src[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += src[Math.Min(i, h - 1) * w + x];

                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    int addRow = Math.Min(y + r + 1, h - 1);
                    int subRow = Math.Max(y - r, 0);
                    sum += src[addRow * w + x] - src[subRow * w + x];
                }
            });
        }

        private static void ApplyLightroomStyleNoiseReduction(
            float[] buf,
            int w,
            int h,
            float luminanceNrAmount,
            float luminanceNrDetail,
            float luminanceNrContrast,
            float colorNrAmount,
            float colorNrDetail,
            float colorNrSmoothness,
            CancellationToken ct,
            bool chromaEnabled = true)
        {
            float nrNorm = Math.Clamp(luminanceNrAmount / 100f, 0f, 1f);
            float lumaDetNorm = Math.Clamp(luminanceNrDetail / 100f, 0f, 1f);
            float lumaConNorm = Math.Clamp(luminanceNrContrast / 100f, 0f, 1f);
            float colorNorm = Math.Clamp(colorNrAmount / 100f, 0f, 1f);
            float colorDetNorm = Math.Clamp(colorNrDetail / 100f, 0f, 1f);
            float colorSmoothNorm = Math.Clamp(colorNrSmoothness / 100f, 0f, 1f);

            bool doLuminance = nrNorm > 0.005f;
            bool doChroma = chromaEnabled && colorNorm > 0.005f;
            if (!doChroma && !doLuminance) return;

            int total = w * h;
            float[] yArr = ArrayPool<float>.Shared.Rent(total);
            float[] cbArr = ArrayPool<float>.Shared.Rent(total);
            float[] crArr = ArrayPool<float>.Shared.Rent(total);
            float[] tmpA = ArrayPool<float>.Shared.Rent(total);
            float[] tmpB = ArrayPool<float>.Shared.Rent(total);

            try
            {
                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rBase = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int pIdx = rBase + x;
                        int idx = pIdx * 3;
                        float r = buf[idx];
                        float g = buf[idx + 1];
                        float b = buf[idx + 2];

                        float sR = r >= 0f ? MathF.Sqrt(r) : -MathF.Sqrt(-r);
                        float sG = g >= 0f ? MathF.Sqrt(g) : -MathF.Sqrt(-g);
                        float sB = b >= 0f ? MathF.Sqrt(b) : -MathF.Sqrt(-b);

                        float yv = 0.299f * sR + 0.587f * sG + 0.114f * sB;
                        yArr[pIdx] = yv;
                        cbArr[pIdx] = sB - yv;
                        crArr[pIdx] = sR - yv;
                    }
                });

                if (ct.IsCancellationRequested) return;

                // 1. Color Noise Reduction (Color Amount + Detail edge protection + Smoothness radius)
                if (doChroma)
                {
                    int cRadius = colorSmoothNorm > 0.65f ? 3 : 2;
                    float sigmaY = MathF.Max(0.03f, 0.06f + (1f - colorDetNorm) * 0.10f);
                    float invSigmaY2 = 1f / (sigmaY * sigmaY);
                    float sigmaC = 0.24f + colorNorm * 0.55f + colorSmoothNorm * 0.25f;
                    float invSigmaC2 = 1f / (sigmaC * sigmaC);
                    // Preserve default 0.88 blend at default Color=25, Detail=50, Smooth=50
                    float cBlend = Math.Clamp(0.68f + colorNorm * 0.50f + colorSmoothNorm * 0.15f, 0f, 0.98f);
                    const float wDist1 = 1.0f;
                    const float wDist2 = 0.5f;

                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int row = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int c = row + x;
                            float yc = yArr[c];
                            float cbc = cbArr[c];
                            float crc = crArr[c];

                            float wSum = 1f;
                            float cbSum = cbc;
                            float crSum = crc;

                            int x0 = Math.Max(0, x - cRadius);
                            int x1 = Math.Min(w - 1, x + cRadius);
                            for (int nx = x0; nx <= x1; nx++)
                            {
                                if (nx == x) continue;
                                int k = row + nx;
                                float dy = yArr[k] - yc;
                                float dcb = cbArr[k] - cbc;
                                float dcr = crArr[k] - crc;
                                float spatial = Math.Abs(nx - x) == 1 ? wDist1 : wDist2;
                                float weight = spatial / ((1f + dy * dy * invSigmaY2) * (1f + (dcb * dcb + dcr * dcr) * invSigmaC2));
                                wSum += weight;
                                cbSum += weight * cbArr[k];
                                crSum += weight * crArr[k];
                            }

                            tmpA[c] = cbSum / wSum;
                            tmpB[c] = crSum / wSum;
                        }
                    });

                    if (ct.IsCancellationRequested) return;

                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int row = y * w;
                        int y0 = Math.Max(0, y - cRadius);
                        int y1 = Math.Min(h - 1, y + cRadius);
                        for (int x = 0; x < w; x++)
                        {
                            int c = row + x;
                            float yc = yArr[c];
                            float cbc = tmpA[c];
                            float crc = tmpB[c];

                            float wSum = 1f;
                            float cbSum = cbc;
                            float crSum = crc;

                            for (int ny = y0; ny <= y1; ny++)
                            {
                                if (ny == y) continue;
                                int k = ny * w + x;
                                float dy = yArr[k] - yc;
                                float dcb = tmpA[k] - cbc;
                                float dcr = tmpB[k] - crc;
                                float spatial = Math.Abs(ny - y) == 1 ? wDist1 : wDist2;
                                float weight = spatial / ((1f + dy * dy * invSigmaY2) * (1f + (dcb * dcb + dcr * dcr) * invSigmaC2));
                                wSum += weight;
                                cbSum += weight * tmpA[k];
                                crSum += weight * tmpB[k];
                            }

                            cbArr[c] = cbArr[c] + cBlend * ((cbSum / wSum) - cbArr[c]);
                            crArr[c] = crArr[c] + cBlend * ((crSum / wSum) - crArr[c]);
                        }
                    });
                }

                if (ct.IsCancellationRequested) return;

                // 2. Luminance Noise Reduction (Amount + Detail edge recovery + Contrast retention)
                if (doLuminance)
                {
                    int lRadius = nrNorm > 0.55f ? 3 : 2;
                    float sigmaL = (0.012f + nrNorm * 0.085f) * (1.25f - 0.45f * lumaDetNorm);
                    float invSigmaL2 = 1f / (sigmaL * sigmaL);
                    float detailBlend = Math.Clamp((0.28f + nrNorm * 0.65f) * (1.10f - 0.30f * lumaDetNorm), 0f, 0.94f);

                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int row = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int c = row + x;
                            float yc = yArr[c];
                            float wSum = 1f;
                            float ySum = yc;

                            int x0 = Math.Max(0, x - lRadius);
                            int x1 = Math.Min(w - 1, x + lRadius);
                            for (int nx = x0; nx <= x1; nx++)
                            {
                                if (nx == x) continue;
                                float yn = yArr[row + nx];
                                float dy = yn - yc;
                                float spatial = 1f / (1f + 0.20f * MathF.Abs(nx - x));
                                float weight = spatial / (1f + dy * dy * invSigmaL2);
                                wSum += weight;
                                ySum += weight * yn;
                            }

                            tmpA[c] = ySum / wSum;
                        }
                    });

                    if (ct.IsCancellationRequested) return;

                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int row = y * w;
                        int y0 = Math.Max(0, y - lRadius);
                        int y1 = Math.Min(h - 1, y + lRadius);
                        for (int x = 0; x < w; x++)
                        {
                            int c = row + x;
                            float yc = tmpA[c];
                            float wSum = 1f;
                            float ySum = yc;

                            for (int ny = y0; ny <= y1; ny++)
                            {
                                if (ny == y) continue;
                                float yn = tmpA[ny * w + x];
                                float dy = yn - yc;
                                float spatial = 1f / (1f + 0.20f * MathF.Abs(ny - y));
                                float weight = spatial / (1f + dy * dy * invSigmaL2);
                                wSum += weight;
                                ySum += weight * yn;
                            }

                            float ySmooth = ySum / wSum;
                            float yDenoised = yArr[c] + detailBlend * (ySmooth - yArr[c]);
                            if (lumaConNorm > 0.01f)
                            {
                                // Contrast slider restores mid/coarse tonal undulation while keeping high-frequency grain flat
                                yDenoised += (ySmooth - yDenoised) * (-0.35f * lumaConNorm);
                            }
                            tmpB[c] = yDenoised;
                        }
                    });

                    Array.Copy(tmpB, yArr, total);
                }

                if (ct.IsCancellationRequested) return;

                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rBase = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int pIdx = rBase + x;
                        int idx = pIdx * 3;
                        float yv = yArr[pIdx];
                        float cb = cbArr[pIdx];
                        float cr = crArr[pIdx];

                        float sR = yv + cr;
                        float sB = yv + cb;
                        float sG = (yv - 0.299f * sR - 0.114f * sB) / 0.587f;

                        buf[idx] = sR >= 0f ? sR * sR : -(sR * sR);
                        buf[idx + 1] = sG >= 0f ? sG * sG : -(sG * sG);
                        buf[idx + 2] = sB >= 0f ? sB * sB : -(sB * sB);
                    }
                });
            }
            finally
            {
                ArrayPool<float>.Shared.Return(yArr);
                ArrayPool<float>.Shared.Return(cbArr);
                ArrayPool<float>.Shared.Return(crArr);
                ArrayPool<float>.Shared.Return(tmpA);
                ArrayPool<float>.Shared.Return(tmpB);
            }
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

        private static void ApplyFilmGrain(
            float[] buf,
            int w,
            int h,
            float amountParam,
            float sizeParam,
            float roughnessParam,
            int originX,
            int originY,
            CancellationToken ct)
        {
            float amtNorm = Math.Clamp(amountParam / 100f, 0f, 1f);
            float sizeNorm = Math.Clamp(sizeParam / 100f, 0f, 1f);
            float roughNorm = Math.Clamp(roughnessParam / 100f, 0f, 1f);

            float amplitude = amtNorm * (0.045f + 0.065f * sizeNorm);
            float freqBase = 1f / (0.85f + sizeNorm * 2.4f);
            float fineWeight = 0.25f + roughNorm * 0.65f;
            float coarseWeight = 1f - fineWeight * 0.45f;

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rBase = y * w;
                float fy = (originY + y) * freqBase;

                for (int x = 0; x < w; x++)
                {
                    int idx = (rBase + x) * 3;
                    float r = buf[idx];
                    float g = buf[idx + 1];
                    float b = buf[idx + 2];

                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    float shadow = Math.Clamp(lum / 0.08f, 0f, 1f);
                    float light = Math.Clamp((1f - lum) / 0.08f, 0f, 1f);
                    float vis = (shadow * shadow * (3f - 2f * shadow)) * (light * light * (3f - 2f * light));
                    if (vis <= 1e-4f) continue;

                    float fx = (originX + x) * freqBase;
                    float nCoarse = SampleValueNoiseBilinear(fx * 0.75f, fy * 0.75f, 11u);
                    float nFine = SampleValueNoiseBilinear(fx * 1.85f, fy * 1.85f, 37u);
                    float n = nCoarse * coarseWeight + nFine * fineWeight;
                    float delta = amplitude * vis * n;

                    buf[idx] = Math.Clamp(r + delta, 0f, 1f);
                    buf[idx + 1] = Math.Clamp(g + delta, 0f, 1f);
                    buf[idx + 2] = Math.Clamp(b + delta, 0f, 1f);
                }
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SampleValueNoiseBilinear(float x, float y, uint salt)
        {
            int ix = (int)MathF.Floor(x);
            int iy = (int)MathF.Floor(y);
            float fx = x - ix;
            float fy = y - iy;
            float ux = fx * fx * (3f - 2f * fx);
            float uy = fy * fy * (3f - 2f * fy);

            float v00 = HashNormalApprox((uint)ix + salt, (uint)iy);
            float v10 = HashNormalApprox((uint)(ix + 1) + salt, (uint)iy);
            float v01 = HashNormalApprox((uint)ix + salt, (uint)(iy + 1));
            float v11 = HashNormalApprox((uint)(ix + 1) + salt, (uint)(iy + 1));

            float a = v00 + (v10 - v00) * ux;
            float b = v01 + (v11 - v01) * ux;
            return a + (b - a) * uy;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float HashNormalApprox(uint x, uint y)
        {
            // Sum of 3 independent hashes approximates Gaussian [-1..1] cleanly without trig overhead
            static float Uniform(uint x0, uint y0, uint salt)
            {
                ulong v = x0 * 0x9E3779B185EBCA87UL ^ y0 * 0xC2B2AE3D27D4EB4FUL ^ salt;
                v ^= v >> 30; v *= 0xBF58476D1CE4E5B9UL;
                v ^= v >> 27; v *= 0x94D049BB133111EBUL;
                v ^= v >> 31;
                return ((v >> 40) / 16777216f) - 0.5f;
            }

            return (Uniform(x, y, 1013904223u) + Uniform(x, y, 2246822519u) + Uniform(x, y, 3266489917u)) * 1.15f;
        }

        private const int ToneCurveLutSteps = 1024;

        /// <summary>
        /// Builds a 1025-entry monotonic cubic Hermite spline (Fritsch-Carlson) 1D LUT in [0..1].
        /// </summary>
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

        private static float[] BuildCalibrationMatrix(CameraCalibrationSettings cal)
        {
            // Adjust R, G, B primary chromaticities around neutral luminance while keeping (1,1,1) anchored.
            static (float R, float G, float B) ShiftPrimary(int idx, float hueSlider, float satSlider)
            {
                float[] baseV = idx switch
                {
                    0 => [1f, 0f, 0f],
                    1 => [0f, 1f, 0f],
                    _ => [0f, 0f, 1f]
                };
                float lum = 0.2126f * baseV[0] + 0.7152f * baseV[1] + 0.0722f * baseV[2];
                float[] chroma = [baseV[0] - lum, baseV[1] - lum, baseV[2] - lum];

                // Cyclic opponent vector toward adjacent primary
                float[] ortho = idx switch
                {
                    0 => [0f, 0.75f, -0.75f],   // Red: +hue warm/yellow (+G-B), -hue magenta (-G+B)
                    1 => [-0.70f, 0f, 0.70f],   // Green: +hue cyan/aqua (-R+B), -hue warm yellow (+R-B)
                    _ => [0.75f, -0.75f, 0f]    // Blue: +hue violet/magenta (+R-G), -hue teal/cyan (-R+G)
                };

                float satScale = 1f + Math.Clamp(satSlider, -100f, 100f) / 100f * 0.45f;
                float hueMix = Math.Clamp(hueSlider, -100f, 100f) / 100f * 0.35f;

                float r = lum + satScale * (chroma[0] + hueMix * ortho[0]);
                float g = lum + satScale * (chroma[1] + hueMix * ortho[1]);
                float b = lum + satScale * (chroma[2] + hueMix * ortho[2]);
                return (r, g, b);
            }

            var cR = ShiftPrimary(0, cal.RedHue, cal.RedSaturation);
            var cG = ShiftPrimary(1, cal.GreenHue, cal.GreenSaturation);
            var cB = ShiftPrimary(2, cal.BlueHue, cal.BlueSaturation);

            // Row-wise normalize so D65 white (1,1,1) remains strictly neutral
            float[] m =
            [
                cR.R, cG.R, cB.R,
                cR.G, cG.G, cB.G,
                cR.B, cG.B, cB.B
            ];
            for (int row = 0; row < 3; row++)
            {
                int o = row * 3;
                float sum = m[o] + m[o + 1] + m[o + 2];
                if (MathF.Abs(sum) > 1e-5f)
                {
                    float inv = 1f / sum;
                    m[o] *= inv;
                    m[o + 1] *= inv;
                    m[o + 2] *= inv;
                }
            }
            return m;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyCalibrationPixel(ref float r, ref float g, ref float b, float[] calMat, float shadowTintNorm)
        {
            float nr = calMat[0] * r + calMat[1] * g + calMat[2] * b;
            float ng = calMat[3] * r + calMat[4] * g + calMat[5] * b;
            float nb = calMat[6] * r + calMat[7] * g + calMat[8] * b;

            if (MathF.Abs(shadowTintNorm) > 1e-5f)
            {
                float lum = MathF.Max(0f, 0.2126f * nr + 0.7152f * ng + 0.0722f * nb);
                float wShad = 1f / (1f + lum * 8f);
                float st = shadowTintNorm * wShad;
                nr *= (1f + 0.5f * st);
                ng *= (1f - st);
                nb *= (1f + 0.5f * st);
            }

            r = MathF.Max(0f, nr);
            g = MathF.Max(0f, ng);
            b = MathF.Max(0f, nb);
        }

        internal static float[] BuildMasterToneCurveLut1D(RawEditParameters p)
        {
            float[] lut = BuildToneCurveLut1D(p.CurveRgb);
            var pm = p.ParametricCurve;
            if (pm.IsNeutral) return lut;

            float sSplit = Math.Clamp(pm.ShadowSplit / 100f, 0.05f, 0.45f);
            float mSplit = Math.Clamp(pm.MidtoneSplit / 100f, sSplit + 0.08f, 0.90f);
            float hSplit = Math.Clamp(pm.HighlightSplit / 100f, mSplit + 0.08f, 0.96f);

            float sh = Math.Clamp(pm.Shadows, -100f, 100f) / 100f;
            float dk = Math.Clamp(pm.Darks, -100f, 100f) / 100f;
            float lt = Math.Clamp(pm.Lights, -100f, 100f) / 100f;
            float hi = Math.Clamp(pm.Highlights, -100f, 100f) / 100f;

            static float RaisedBell(float t, float a, float b)
            {
                if (t <= a || t >= b) return 0f;
                float u = (t - a) / MathF.Max(1e-5f, b - a);
                float s = MathF.Sin(MathF.PI * u);
                return s * s;
            }

            for (int i = 0; i <= ToneCurveLutSteps; i++)
            {
                float t = lut[i];
                float wSh = RaisedBell(t, 0f, mSplit);
                float wDk = RaisedBell(t, sSplit * 0.25f, hSplit);
                float wLt = RaisedBell(t, sSplit, 1f - (1f - hSplit) * 0.25f);
                float wHi = RaisedBell(t, mSplit, 1f);
                float delta = (sh * wSh + dk * wDk + lt * wLt + hi * wHi) * 0.20f;
                lut[i] = Math.Clamp(t + delta, 0f, 1f);
            }
            return lut;
        }

        private static void ApplyToneCurvesIfModified(float[] buf, int w, int h, RawEditParameters p, CancellationToken ct)
        {
            bool hasMasterCurve = !RawEditParameters.IsIdentityCurve(p.CurveRgb) || !p.ParametricCurve.IsNeutral;
            float[]? rgbLut = hasMasterCurve ? BuildMasterToneCurveLut1D(p) : null;
            float[]? rLut = !RawEditParameters.IsIdentityCurve(p.CurveRed) ? BuildToneCurveLut1D(p.CurveRed) : null;
            float[]? gLut = !RawEditParameters.IsIdentityCurve(p.CurveGreen) ? BuildToneCurveLut1D(p.CurveGreen) : null;
            float[]? bLut = !RawEditParameters.IsIdentityCurve(p.CurveBlue) ? BuildToneCurveLut1D(p.CurveBlue) : null;

            if (rgbLut == null && rLut == null && gLut == null && bLut == null) return;

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int rowStart = y * w * 3;
                for (int x = 0; x < w; x++)
                {
                    int idx = rowStart + x * 3;
                    float r = buf[idx];
                    float g = buf[idx + 1];
                    float b = buf[idx + 2];

                    if (rgbLut != null)
                    {
                        r = SampleCurveLut(rgbLut, r);
                        g = SampleCurveLut(rgbLut, g);
                        b = SampleCurveLut(rgbLut, b);
                    }
                    if (rLut != null) r = SampleCurveLut(rLut, r);
                    if (gLut != null) g = SampleCurveLut(gLut, g);
                    if (bLut != null) b = SampleCurveLut(bLut, b);

                    buf[idx] = r;
                    buf[idx + 1] = g;
                    buf[idx + 2] = b;
                }
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SampleCurveLut(float[] lut, float v)
        {
            float pos = Math.Clamp(v, 0f, 1f) * ToneCurveLutSteps;
            int idx0 = (int)pos;
            if (idx0 >= ToneCurveLutSteps) return lut[ToneCurveLutSteps];
            float frac = pos - idx0;
            return lut[idx0] + (lut[idx0 + 1] - lut[idx0]) * frac;
        }

        private GpuBaseCacheState? _gpuBaseState;
        private GpuBaseCacheState? _gpuRoiBaseState;
        private readonly object _gpuBaseLock = new();

        private sealed class GpuBaseCacheState
        {
            public DecodedLinearRaw? Raw;
            public int NrSig;
            public bool IsCroppedCanvas;
            public int CropSig;
            public long BaseVersion;
            public float[]? BaseRgb; // Post-NR/Retouch/LensBlur pre-WB/Exposure linear RGB
            public Half[]? BaseHalfRgba;
            public float[]? LogLuma; // log2(max(1e-4, lum)) computed lazily from BaseRgb
            public SKImage? BaseImage;

            public int TexRad;
            public float[]? TexBlur;
            public int ClarRad;
            public float[]? ClarBlur;
            public int ShpRad;
            public float[]? ShpBlur;
            public long DetailVersion;
            public int DetailPackKey;
            public SKImage? DetailImage;
        }

        internal sealed record GpuBaseSnapshot(
            int Width,
            int Height,
            long BaseVersion,
            SKImage? BaseImage,
            long DetailVersion,
            SKImage? DetailImage,
            int TexRadius,
            int ClarRadius,
            int ShpRadius,
            Half[]? BaseHalfRgba = null);

        internal bool TryResolveLut(RawEditParameters p, bool forceNeutralCompare, out LutCube3D? lut, out bool customLutIsFLog2) =>
            TryResolveLut(p, forceNeutralCompare, out lut, out customLutIsFLog2, out _);

        internal bool TryResolveLut(RawEditParameters p, bool forceNeutralCompare, out LutCube3D? lut, out bool customLutIsFLog2, out bool customLutIsStandardLog)
        {
            lut = null;
            customLutIsFLog2 = false;
            customLutIsStandardLog = false;
            if (forceNeutralCompare || p.FilmProfile == FilmProfileId.Neutral || p.FilmProfile == FilmProfileId.FLog2Flat)
            {
                return true;
            }
            if (p.FilmProfile == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(p.CustomLutId))
            {
                if (_lutService.TryGetCachedCustomLut(p.CustomLutId, out lut, out CustomLutInputSpace space))
                {
                    customLutIsFLog2 = space == CustomLutInputSpace.FLog2;
                    customLutIsStandardLog = space == CustomLutInputSpace.StandardLog;
                    return true;
                }
                var spec = _lutService.TryGetCustomLutSpec(p.CustomLutId);
                if (spec == null) return false;
                try
                {
                    lut = _lutService.LoadCustomLut(spec.Id);
                    customLutIsFLog2 = spec.InputSpace == CustomLutInputSpace.FLog2;
                    customLutIsStandardLog = spec.InputSpace == CustomLutInputSpace.StandardLog;
                    return true;
                }
                catch
                {
                    lut = null;
                    return false;
                }
            }
            if (_lutService.TryGetCachedLut(p.FilmProfile, out lut))
            {
                return true;
            }
            if (_lutService.ResolveLutFilePath(p.FilmProfile) == null) return false;
            try
            {
                lut = _lutService.LoadLut(p.FilmProfile);
                return true;
            }
            catch
            {
                lut = null;
                return false;
            }
        }

        internal GpuBaseSnapshot? TryGetCachedGpuBaseSnapshot(
            DecodedLinearRaw raw,
            RawEditParameters p,
            bool isCroppedCanvas,
            bool isInteractiveDraft,
            bool isRoiCache = false,
            bool requireSkiaResources = true)
        {
            int w = raw.Width;
            int h = raw.Height;
            int nrSig = ComputeNrSignature(p, isInteractiveDraft);
            bool hasSpatialEdits = p.Spots.Count > 0 || p.RedEyes.Count > 0 || p.LensBlur.Enabled;
            int cropSig = hasSpatialEdits
                ? HashCode.Combine(
                    isCroppedCanvas,
                    MathF.Round(p.CropLeft, 4),
                    MathF.Round(p.CropTop, 4),
                    MathF.Round(p.CropWidth, 4),
                    MathF.Round(p.CropHeight, 4))
                : 0;

            bool needTex = MathF.Abs(p.Texture) > 0.5f && w >= 6 && h >= 6;
            bool needClar = MathF.Abs(p.Clarity) > 0.5f && w >= 8 && h >= 8;
            bool needShp = p.Sharpness > 0.5f && w >= 4 && h >= 4;

            int texRadius = needTex ? Math.Clamp((int)MathF.Round(Math.Max(w, h) / 450f), 2, 10) : 0;
            int clarRadius = needClar ? Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24) : 0;
            int shpRadius = needShp ? Math.Clamp((int)MathF.Round(Math.Clamp(p.SharpenRadius, 0.5f, 3.0f) * MathF.Max(1f, Math.Max(w, h) / 1800f)), 1, 4) : 0;
            int detailPackKey = HashCode.Combine(texRadius, clarRadius, shpRadius);

            lock (_gpuBaseLock)
            {
                var state = isRoiCache ? _gpuRoiBaseState : _gpuBaseState;
                if (state != null &&
                    ReferenceEquals(state.Raw, raw) &&
                    state.NrSig == nrSig &&
                    state.CropSig == cropSig &&
                    state.BaseRgb != null &&
                    state.BaseHalfRgba != null &&
                    (!requireSkiaResources ||
                     (state.BaseImage != null && state.DetailImage != null && state.DetailPackKey == detailPackKey)))
                {
                    return new GpuBaseSnapshot(
                        w, h,
                        state.BaseVersion, state.BaseImage,
                        state.DetailVersion, state.DetailImage,
                        texRadius, clarRadius, shpRadius,
                        state.BaseHalfRgba);
                }
            }
            return null;
        }

        internal GpuBaseSnapshot PrepareGpuBaseSnapshot(
            DecodedLinearRaw raw,
            RawEditParameters p,
            bool isCroppedCanvas,
            bool isInteractiveDraft,
            CancellationToken ct = default,
            bool isRoiCache = false,
            bool includeSkiaResources = true)
        {
            int w = raw.Width;
            int h = raw.Height;
            int count = w * h;
            int nrSig = ComputeNrSignature(p, isInteractiveDraft);
            bool hasSpatialEdits = p.Spots.Count > 0 || p.RedEyes.Count > 0 || p.LensBlur.Enabled;
            int cropSig = hasSpatialEdits
                ? HashCode.Combine(
                    isCroppedCanvas,
                    MathF.Round(p.CropLeft, 4),
                    MathF.Round(p.CropTop, 4),
                    MathF.Round(p.CropWidth, 4),
                    MathF.Round(p.CropHeight, 4))
                : 0;

            bool needTex = MathF.Abs(p.Texture) > 0.5f && w >= 6 && h >= 6;
            bool needClar = MathF.Abs(p.Clarity) > 0.5f && w >= 8 && h >= 8;
            bool needShp = p.Sharpness > 0.5f && w >= 4 && h >= 4;

            int texRadius = needTex ? Math.Clamp((int)MathF.Round(Math.Max(w, h) / 450f), 2, 10) : 0;
            int clarRadius = needClar ? Math.Clamp((int)MathF.Round(Math.Max(w, h) / 140f), 3, 24) : 0;
            int shpRadius = needShp ? Math.Clamp((int)MathF.Round(Math.Clamp(p.SharpenRadius, 0.5f, 3.0f) * MathF.Max(1f, Math.Max(w, h) / 1800f)), 1, 4) : 0;
            int detailPackKey = HashCode.Combine(texRadius, clarRadius, shpRadius);

            GpuBaseCacheState state;
            bool baseHit;
            bool skiaBaseHit;
            bool detailHit;
            lock (_gpuBaseLock)
            {
                state = isRoiCache
                    ? (_gpuRoiBaseState ??= new GpuBaseCacheState())
                    : (_gpuBaseState ??= new GpuBaseCacheState());
                baseHit = ReferenceEquals(state.Raw, raw) &&
                          state.NrSig == nrSig &&
                          state.CropSig == cropSig &&
                          state.BaseRgb != null &&
                          state.BaseHalfRgba != null;
                skiaBaseHit = baseHit && state.BaseImage != null;
                detailHit = baseHit &&
                            state.DetailImage != null &&
                            state.DetailPackKey == detailPackKey;
            }

            if (baseHit && (!includeSkiaResources || (skiaBaseHit && detailHit)))
            {
                return new GpuBaseSnapshot(
                    w, h,
                    state.BaseVersion, state.BaseImage,
                    state.DetailVersion, state.DetailImage,
                    texRadius, clarRadius, shpRadius,
                    state.BaseHalfRgba);
            }

            float[]? baseRgb = baseHit ? state.BaseRgb : null;
            Half[]? baseHalf = baseHit ? state.BaseHalfRgba : null;
            SKImage? baseImage = skiaBaseHit ? state.BaseImage : null;
            long baseVersion = baseHit ? state.BaseVersion : 0;

            if (!baseHit)
            {
                bool hasPreOps =
                    (!isInteractiveDraft && p.RemoveHotPixels && w >= 4 && h >= 4) ||
                    (!raw.IsMonochrome && w >= 5 && h >= 5 && (p.ColorNoiseReduction > 0.5f || p.NoiseReduction > 0.5f)) ||
                    (raw.IsMonochrome && p.NoiseReduction > 0.5f && w >= 5 && h >= 5) ||
                    p.Spots.Count > 0 || p.RedEyes.Count > 0 || p.LensBlur.Enabled;

                if (!hasPreOps)
                {
                    baseRgb = raw.Pixels;
                }
                else
                {
                    baseRgb = new float[count * 3];
                    Array.Copy(raw.Pixels, baseRgb, baseRgb.Length);
                    if (!isInteractiveDraft && p.RemoveHotPixels && w >= 4 && h >= 4)
                    {
                        ApplyHotPixelRemoval(baseRgb, w, h, ct);
                    }
                    if (!raw.IsMonochrome && w >= 5 && h >= 5 && (p.ColorNoiseReduction > 0.5f || p.NoiseReduction > 0.5f))
                    {
                        ApplyLightroomStyleNoiseReduction(
                            baseRgb, w, h,
                            p.NoiseReduction, p.NoiseReductionDetail, p.NoiseReductionContrast,
                            p.ColorNoiseReduction, p.ColorNoiseReductionDetail, p.ColorNoiseReductionSmoothness,
                            ct, chromaEnabled: p.ColorNoiseReduction > 0.5f);
                    }
                    else if (raw.IsMonochrome && p.NoiseReduction > 0.5f && w >= 5 && h >= 5)
                    {
                        ApplyLightroomStyleNoiseReduction(
                            baseRgb, w, h,
                            p.NoiseReduction, p.NoiseReductionDetail, p.NoiseReductionContrast,
                            0f, 50f, 50f, ct, chromaEnabled: false);
                    }

                    if (p.Spots.Count > 0 || p.RedEyes.Count > 0 || p.LensBlur.Enabled)
                    {
                        int rW = isCroppedCanvas ? Math.Max(1, (int)MathF.Round(w / Math.Max(0.05f, p.CropWidth))) : w;
                        int rH = isCroppedCanvas ? Math.Max(1, (int)MathF.Round(h / Math.Max(0.05f, p.CropHeight))) : h;
                        float cL = isCroppedCanvas ? p.CropLeft : 0f;
                        float cT = isCroppedCanvas ? p.CropTop : 0f;
                        float cW = isCroppedCanvas ? p.CropWidth : 1f;
                        float cH = isCroppedCanvas ? p.CropHeight : 1f;

                        if (p.Spots.Count > 0)
                            RetouchAndLensBlurEngine.ApplySpots(baseRgb, w, h, 0, 0, rW, rH, cL, cT, cW, cH, p.Spots, ct);
                        if (p.RedEyes.Count > 0)
                            RetouchAndLensBlurEngine.ApplyRedEyes(baseRgb, w, h, 0, 0, rW, rH, cL, cT, cW, cH, p.RedEyes, ct);
                        if (p.LensBlur.Enabled)
                            RetouchAndLensBlurEngine.ApplyLensBlur(baseRgb, w, h, 0, 0, rW, rH, cL, cT, cW, cH, p, ct);
                    }
                }

                baseHalf = BuildRgbaF16HalfFromRgb(baseRgb, w, h);
                baseImage = includeSkiaResources ? BuildSkImageFromHalfRgba(baseHalf, w, h) : null;
                baseVersion = DateTime.UtcNow.Ticks ^ nrSig ^ count;
            }
            else if (includeSkiaResources && baseImage == null && baseHalf != null)
            {
                baseImage = BuildSkImageFromHalfRgba(baseHalf, w, h);
            }

            float[]? logLuma;
            float[]? texBlur = null;
            float[]? clarBlur = null;
            float[]? shpBlur = null;

            lock (_gpuBaseLock)
            {
                if (!baseHit)
                {
                    state.Raw = raw;
                    state.NrSig = nrSig;
                    state.IsCroppedCanvas = isCroppedCanvas;
                    state.CropSig = cropSig;
                    state.BaseRgb = baseRgb;
                    state.BaseHalfRgba = baseHalf;
                    state.BaseImage = baseImage;
                    state.BaseVersion = baseVersion;
                    state.LogLuma = null;
                    state.TexRad = 0; state.TexBlur = null;
                    state.ClarRad = 0; state.ClarBlur = null;
                    state.ShpRad = 0; state.ShpBlur = null;
                    state.DetailPackKey = -1;
                    state.DetailImage = null;
                }
                else if (baseImage != null && state.BaseImage == null)
                {
                    state.BaseImage = baseImage;
                }

                if (!includeSkiaResources)
                {
                    return new GpuBaseSnapshot(w, h, baseVersion, state.BaseImage, state.DetailVersion, state.DetailImage, texRadius, clarRadius, shpRadius, baseHalf);
                }

                logLuma = state.LogLuma;
                if (needTex && state.TexRad == texRadius) texBlur = state.TexBlur;
                if (needClar && state.ClarRad == clarRadius) clarBlur = state.ClarBlur;
                if (needShp && state.ShpRad == shpRadius) shpBlur = state.ShpBlur;
            }

            SKImage detailImage;
            long detailVersion;

            if (!needTex && !needClar && !needShp)
            {
                detailImage = CreateDummy1x1Image();
                detailVersion = 1;
                lock (_gpuBaseLock)
                {
                    state.DetailPackKey = detailPackKey;
                    state.DetailImage = detailImage;
                    state.DetailVersion = detailVersion;
                }
                return new GpuBaseSnapshot(w, h, baseVersion, baseImage!, detailVersion, detailImage, texRadius, clarRadius, shpRadius, baseHalf);
            }

            if (logLuma == null)
            {
                logLuma = new float[count];
                float[] rgbSrc = baseRgb!;
                Parallel.For(0, h, y =>
                {
                    if (ct.IsCancellationRequested) return;
                    int rBase = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int idx = (rBase + x) * 3;
                        float lum = 0.2126f * rgbSrc[idx] + 0.7152f * rgbSrc[idx + 1] + 0.0722f * rgbSrc[idx + 2];
                        logLuma[rBase + x] = FLog2ColorPipeline.FastLog2(MathF.Max(1e-4f, lum));
                    }
                });
            }

            float[] tmp = ArrayPool<float>.Shared.Rent(count);
            try
            {
                if (needTex && texBlur == null)
                {
                    texBlur = new float[count];
                    BoxBlurHorizontal(logLuma, tmp, w, h, texRadius, ct);
                    BoxBlurVertical(tmp, texBlur, w, h, texRadius, ct);
                }
                if (needClar && clarBlur == null)
                {
                    if (needTex && clarRadius == texRadius && texBlur != null)
                    {
                        clarBlur = texBlur;
                    }
                    else
                    {
                        clarBlur = new float[count];
                        BoxBlurHorizontal(logLuma, tmp, w, h, clarRadius, ct);
                        BoxBlurVertical(tmp, clarBlur, w, h, clarRadius, ct);
                    }
                }
                if (needShp && shpBlur == null)
                {
                    if (needTex && shpRadius == texRadius && texBlur != null) shpBlur = texBlur;
                    else if (needClar && shpRadius == clarRadius && clarBlur != null) shpBlur = clarBlur;
                    else
                    {
                        shpBlur = new float[count];
                        BoxBlurHorizontal(logLuma, tmp, w, h, shpRadius, ct);
                        BoxBlurVertical(tmp, shpBlur, w, h, shpRadius, ct);
                    }
                }
            }
            finally
            {
                ArrayPool<float>.Shared.Return(tmp);
            }

            detailImage = BuildDetailRgbaF16Image(logLuma, texBlur, clarBlur, shpBlur, w, h);
            detailVersion = baseVersion ^ ((long)detailPackKey << 16) ^ DateTime.UtcNow.Ticks;

            lock (_gpuBaseLock)
            {
                if (state.BaseVersion == baseVersion)
                {
                    state.LogLuma = logLuma;
                    if (needTex) { state.TexRad = texRadius; state.TexBlur = texBlur; }
                    if (needClar) { state.ClarRad = clarRadius; state.ClarBlur = clarBlur; }
                    if (needShp) { state.ShpRad = shpRadius; state.ShpBlur = shpBlur; }
                    state.DetailPackKey = detailPackKey;
                    state.DetailImage = detailImage;
                    state.DetailVersion = detailVersion;
                }
            }

            return new GpuBaseSnapshot(w, h, baseVersion, baseImage!, detailVersion, detailImage, texRadius, clarRadius, shpRadius, baseHalf);
        }

        private static Half[] BuildRgbaF16HalfFromRgb(float[] rgb, int w, int h)
        {
            int count = w * h;
            Half[] halfRgba = new Half[count * 4];
            Half one = (Half)1.0f;
            Parallel.For(0, h, y =>
            {
                int srcOff = y * w * 3;
                int dstOff = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int s = srcOff + x * 3;
                    int d = dstOff + x * 4;
                    halfRgba[d] = (Half)rgb[s];
                    halfRgba[d + 1] = (Half)rgb[s + 1];
                    halfRgba[d + 2] = (Half)rgb[s + 2];
                    halfRgba[d + 3] = one;
                }
            });
            return halfRgba;
        }

        private static SKImage BuildSkImageFromHalfRgba(Half[] halfRgba, int w, int h)
        {
            int count = w * h;
            var info = new SKImageInfo(w, h, SKColorType.RgbaF16, SKAlphaType.Opaque);
            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(halfRgba.AsSpan(0, count * 4));
            using var data = SKData.CreateCopy(bytes);
            return SKImage.FromPixels(info, data, w * 8);
        }

        private static SKImage BuildDetailRgbaF16Image(float[] logLuma, float[]? texBlur, float[]? clarBlur, float[]? shpBlur, int w, int h)
        {
            int count = w * h;
            Half[] halfRgba = ArrayPool<Half>.Shared.Rent(count * 4);
            try
            {
                Half zero = (Half)0f;
                Half one = (Half)1f;
                Parallel.For(0, h, y =>
                {
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int p = row + x;
                        int d = p * 4;
                        float l = logLuma[p];
                        halfRgba[d] = texBlur != null ? (Half)(l - texBlur[p]) : zero;
                        halfRgba[d + 1] = clarBlur != null ? (Half)(l - clarBlur[p]) : zero;
                        halfRgba[d + 2] = shpBlur != null ? (Half)(l - shpBlur[p]) : zero;
                        halfRgba[d + 3] = one;
                    }
                });

                var info = new SKImageInfo(w, h, SKColorType.RgbaF16, SKAlphaType.Opaque);
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(halfRgba.AsSpan(0, count * 4));
                using var data = SKData.CreateCopy(bytes);
                return SKImage.FromPixels(info, data, w * 8);
            }
            finally
            {
                ArrayPool<Half>.Shared.Return(halfRgba);
            }
        }

        private static SKImage CreateDummy1x1Image()
        {
            Span<Half> px = stackalloc Half[4];
            px[0] = (Half)0f; px[1] = (Half)0f; px[2] = (Half)0f; px[3] = (Half)1f;
            var info = new SKImageInfo(1, 1, SKColorType.RgbaF16, SKAlphaType.Opaque);
            using var data = SKData.CreateCopy(System.Runtime.InteropServices.MemoryMarshal.AsBytes(px));
            return SKImage.FromPixels(info, data, 8);
        }
    }
}
