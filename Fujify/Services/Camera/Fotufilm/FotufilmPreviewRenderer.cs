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
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;

namespace Fujify.Services.Camera.Fotufilm
{
    /// <summary>
    /// Applies a composed 65^3 display-sRGB preview LUT to a BGRA camera frame,
    /// pointwise (tetrahedral, clamped) — the composers already exclude the
    /// spatial grain/halation stages, so this matches the upstream flat-field
    /// bake. Shared by the Fotufilm and Spektrafilm previews, which both hand it
    /// a blue-major display-sRGB cube. It is additive to
    /// <see cref="RealTimeFilmPreviewRenderer"/>: the Fujifier composite path is
    /// untouched and the engine router picks one or the other.
    /// </summary>
    public sealed class FotufilmPreviewRenderer
    {
        public void ApplyToPreviewBgra(
            byte[] srcBgra, int width, int height, byte[] dstBgra,
            FotufilmPreviewLut lut, int[]? lumaHistogram256 = null, bool dither = false)
        {
            ApplyToPreviewBgra(
                srcBgra, width, height, dstBgra, lut?.Rgb, lut?.Dimension ?? 0, lumaHistogram256, dither);
        }

        /// <summary>
        /// Applies a blue-major display-sRGB cube directly. <paramref name="dimension"/>
        /// must match the cube's side; a null or short cube leaves the frame untouched.
        /// </summary>
        public void ApplyToPreviewBgra(
            byte[] srcBgra, int width, int height, byte[] dstBgra,
            float[]? rgb, int dimension, int[]? lumaHistogram256 = null, bool dither = false)
        {
            if (rgb == null || width <= 0 || height <= 0 ||
                srcBgra == null || dstBgra == null ||
                srcBgra.Length < width * height * 4 || dstBgra.Length < width * height * 4)
            {
                return;
            }
            int n = dimension;
            if (n < 2 || rgb.Length != n * n * n * 3) return;

            var cube = new LutCube3D(n, rgb);
            if (lumaHistogram256 != null)
            {
                Array.Clear(lumaHistogram256, 0, Math.Min(256, lumaHistogram256.Length));
            }

            bool subsampleHist = width * height >= 4096;
            object histLock = new();
            int processorCount = Math.Max(1, Environment.ProcessorCount);
            int chunkRows = Math.Max(16, height / processorCount);
            int numChunks = (height + chunkRows - 1) / chunkRows;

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
                        int p = row + x * 4;
                        FLog2ColorPipeline.SampleTetrahedral(
                            cube,
                            srcBgra[p + 2] * (1f / 255f),
                            srcBgra[p + 1] * (1f / 255f),
                            srcBgra[p] * (1f / 255f),
                            out float oR, out float oG, out float oB);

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
                            bR = ToByte(oR);
                            bG = ToByte(oG);
                            bB = ToByte(oB);
                        }
                        dstBgra[p] = bB;
                        dstBgra[p + 1] = bG;
                        dstBgra[p + 2] = bR;
                        dstBgra[p + 3] = 255;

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
                        for (int i = 0; i < 256; i++) lumaHistogram256[i] += localHist[i];
                    }
                }
            });
        }

        internal static void Sample(
            FotufilmPreviewLut lut, float r, float g, float b,
            out float outR, out float outG, out float outB)
        {
            FLog2ColorPipeline.SampleTetrahedral(
                new LutCube3D(lut.Dimension, lut.Rgb), r, g, b, out outR, out outG, out outB);
        }

        internal static void Sample(
            float[] rgb, int dimension, float r, float g, float b,
            out float outR, out float outG, out float outB)
        {
            FLog2ColorPipeline.SampleTetrahedral(
                new LutCube3D(dimension, rgb), r, g, b, out outR, out outG, out outB);
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);
    }

    /// <summary>
    /// Picks the CPU preview look for the active rendering engine. Fotufilm and
    /// Spektrafilm use their composed display-sRGB LUT through the same 65^3
    /// tetrahedral sampler when one is available; anything else — including a
    /// missing LUT or a failed compose — keeps today's Fujifier composite path.
    /// </summary>
    public static class CameraPreviewEngineRouter
    {
        public static bool TryApplyFotufilm(
            RenderingEngine engine, FotufilmPreviewLut? lut, FotufilmPreviewRenderer renderer,
            byte[] srcBgra, int width, int height, byte[] dstBgra,
            int[]? lumaHistogram256 = null, bool dither = false)
        {
            if (engine != RenderingEngine.Fotufilm || lut == null || renderer == null) return false;
            int n = lut.Dimension;
            if (n < 2 || lut.Rgb == null || lut.Rgb.Length != n * n * n * 3) return false;
            renderer.ApplyToPreviewBgra(srcBgra, width, height, dstBgra, lut, lumaHistogram256, dither);
            return true;
        }

        public static bool TryApplySpektrafilm(
            RenderingEngine engine, SpektrafilmPreviewLut? lut, FotufilmPreviewRenderer renderer,
            byte[] srcBgra, int width, int height, byte[] dstBgra,
            int[]? lumaHistogram256 = null, bool dither = false)
        {
            if (engine != RenderingEngine.Spektrafilm || lut == null || renderer == null) return false;
            int n = lut.Dimension;
            if (n < 2 || lut.Rgb == null || lut.Rgb.Length != n * n * n * 3) return false;
            renderer.ApplyToPreviewBgra(
                srcBgra, width, height, dstBgra, lut.Rgb, n, lumaHistogram256, dither);
            return true;
        }

        /// <summary>
        /// Applies the look for the active engine. Returns false when the engine
        /// keeps the Fujifier composite: Fujifier itself, or an engine whose LUT is
        /// still composing / unavailable / malformed.
        /// </summary>
        public static bool TryApply(
            RenderingEngine engine, FotufilmPreviewLut? fotufilm, SpektrafilmPreviewLut? spektrafilm,
            FotufilmPreviewRenderer renderer,
            byte[] srcBgra, int width, int height, byte[] dstBgra,
            int[]? lumaHistogram256 = null, bool dither = false)
        {
            return engine switch
            {
                RenderingEngine.Fotufilm => TryApplyFotufilm(
                    engine, fotufilm, renderer, srcBgra, width, height, dstBgra, lumaHistogram256, dither),
                RenderingEngine.Spektrafilm => TryApplySpektrafilm(
                    engine, spektrafilm, renderer, srcBgra, width, height, dstBgra, lumaHistogram256, dither),
                _ => false
            };
        }
    }
}