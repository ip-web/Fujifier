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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// M3: the GreyCard preview's mask overlay. The native preview applies the
    /// masks' local look but does not draw the overlay tint, so the tint is
    /// composited here over the returned BGRA, from the same mask geometry
    /// the old engine draws.
    /// </summary>
    public static class GreyCardMaskOverlay
    {
        public static void Composite(
            byte[] bgra,
            int width,
            int height,
            IReadOnlyList<ImageMask> masks,
            string? overlayMaskId,
            MaskOverlayStyle style,
            int roiX,
            int roiY,
            int roiW,
            int roiH,
            RawEditParameters edit,
            int sourceWidth,
            int sourceHeight)
        {
            ArgumentNullException.ThrowIfNull(edit);
            if (bgra.Length < width * height * 4 || width <= 0 || height <= 0)
            {
                return;
            }
            if (overlayMaskId == null || masks.Count == 0)
            {
                return;
            }

            bool showAll = string.Equals(
                overlayMaskId, LocalMaskEnhancements.AllMasksOverlayToken, StringComparison.Ordinal);
            var active = new List<ImageMask>();
            for (int i = 0; i < masks.Count; i++)
            {
                ImageMask m = masks[i];
                if (!m.IsEnabled || m.Components.Count == 0)
                {
                    continue;
                }
                if (showAll || string.Equals(m.Id, overlayMaskId, StringComparison.Ordinal))
                {
                    active.Add(m);
                }
            }
            if (active.Count == 0)
            {
                return;
            }

            // The masks live in the turned plane, and the preview is the
            // frame (crop plus the upright fit): the same map the pointer
            // uses turns one into the other.
            (int planeW, int planeH) = SpotCoordinateMapper.PlaneSize(edit, sourceWidth, sourceHeight);
            MaskEvaluator.PrepareForRender(active, planeW, planeH);
            float aspectScaleX = planeW >= planeH ? (float)planeW / Math.Max(1, planeH) : 1f;
            float aspectScaleY = planeH > planeW ? (float)planeH / Math.Max(1, planeW) : 1f;
            var mapping = new OverlayMapping(
                edit, sourceWidth, sourceHeight, roiX, roiY, roiW, roiH, width, height);
            int rw = Math.Max(1, roiW);
            int rh = Math.Max(1, roiH);

            // A Refine-edges mask's footprint is the native guided
            // result, not the raw shapes: build its alpha plane at the
            // overlay's own pixels so the tint follows the rendered
            // edge. The guide is the display picture here; the render
            // refines against the developed linear one.
            float[]? logLuma = null;
            float[]?[] refinePlanes = new float[active.Count][];
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i].RefineEdges <= 0.5f) continue;
                logLuma ??= BuildOverlayLogLuma(bgra, width, height);
                refinePlanes[i] = ComputeOverlayAlphaPlane(
                    active[i], bgra, logLuma, width, height,
                    mapping, aspectScaleX, aspectScaleY);
            }

            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    (float ux, float uy) = mapping.At(x, y);

                    int idx = (row + x) * 4;
                    float b = bgra[idx] / 255f;
                    float g = bgra[idx + 1] / 255f;
                    float r = bgra[idx + 2] / 255f;
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;

                    float alpha = 0f;
                    for (int i = 0; i < active.Count; i++)
                    {
                        float a = refinePlanes[i] is float[] plane
                            ? plane[row + x]
                            : MaskEvaluator.EvaluateMask(
                                active[i], ux, uy, r, g, b, lum, aspectScaleX, aspectScaleY);
                        if (a > alpha)
                        {
                            alpha = a;
                        }
                    }
                    if (alpha <= 0.001f)
                    {
                        continue;
                    }

                    if (style == MaskOverlayStyle.MaskOnWhiteBlack)
                    {
                        r = g = b = Math.Clamp(alpha, 0f, 1f);
                    }
                    else if (style == MaskOverlayStyle.TintOnBw)
                    {
                        float bw = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        float ov = Math.Clamp(alpha * 0.55f, 0f, 0.60f);
                        r = bw * (1f - ov) + 0.96f * ov;
                        g = bw * (1f - ov) + 0.14f * ov;
                        b = bw * (1f - ov) + 0.20f * ov;
                    }
                    else
                    {
                        float ov = Math.Clamp(alpha * 0.50f, 0f, 0.55f);
                        r = r * (1f - ov) + 0.96f * ov;
                        g = g * (1f - ov) + 0.14f * ov;
                        b = b * (1f - ov) + 0.20f * ov;
                    }

                    bgra[idx] = ToByte(b);
                    bgra[idx + 1] = ToByte(g);
                    bgra[idx + 2] = ToByte(r);
                }
            }
        }

        private static float[] BuildOverlayLogLuma(byte[] bgra, int width, int height)
        {
            var logLuma = new float[width * height];
            for (int i = 0; i < logLuma.Length; i++)
            {
                int idx = i * 4;
                float lum = 0.2126f * bgra[idx + 2] + 0.7152f * bgra[idx + 1] + 0.0722f * bgra[idx];
                logLuma[i] = MathF.Log2(MathF.Max(1e-5f, lum / 255f));
            }
            return logLuma;
        }

        private static float[] ComputeOverlayAlphaPlane(
            ImageMask mask,
            byte[] bgra,
            float[] logLuma,
            int width,
            int height,
            OverlayMapping mapping,
            float aspectScaleX,
            float aspectScaleY)
        {
            var plane = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    (float ux, float uy) = mapping.At(x, y);
                    int idx = (row + x) * 4;
                    float b = bgra[idx] / 255f;
                    float g = bgra[idx + 1] / 255f;
                    float r = bgra[idx + 2] / 255f;
                    float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    plane[row + x] = MaskEvaluator.EvaluateMask(
                        mask, ux, uy, r, g, b, lum, aspectScaleX, aspectScaleY);
                }
            }
            LocalMaskEnhancements.RefineMaskAlphaGuided(plane, logLuma, width, height, mask.RefineEdges);
            return plane;
        }

        /// <summary>
        /// The preview pixel to plane fraction map the pointer path uses
        /// (<see cref="SpotCoordinateMapper.DisplayedToPlane"/>), hoisted to
        /// one affine step: the preview is the frame, and the mask lives in
        /// the turned plane before the crop.
        /// </summary>
        private readonly struct OverlayMapping
        {
            private readonly float _u0;
            private readonly float _du;
            private readonly float _v0;
            private readonly float _dv;

            public OverlayMapping(
                RawEditParameters edit, int sourceWidth, int sourceHeight,
                int roiX, int roiY, int roiW, int roiH, int width, int height)
            {
                (int canvasW, int canvasH) = SpotCoordinateMapper.CanvasSize(
                    edit, sourceWidth, sourceHeight);
                (int planeW, int planeH) = SpotCoordinateMapper.PlaneSize(
                    edit, sourceWidth, sourceHeight);
                SpotCoordinateMapper.FrameRect frame = SpotCoordinateMapper.FramePixels(
                    edit, sourceWidth, sourceHeight);
                double cw = Math.Max(1, canvasW);
                double ch = Math.Max(1, canvasH);
                double pw = Math.Max(1, planeW);
                double ph = Math.Max(1, planeH);
                double stepU = Math.Max(1, roiW) / (double)Math.Max(1, width);
                double stepV = Math.Max(1, roiH) / (double)Math.Max(1, height);
                _u0 = (float)((frame.X + (roiX + 0.5 * stepU) / cw * frame.Width) / pw);
                _du = (float)(stepU / cw * frame.Width / pw);
                _v0 = (float)((frame.Y + (roiY + 0.5 * stepV) / ch * frame.Height) / ph);
                _dv = (float)(stepV / ch * frame.Height / ph);
            }

            public (float U, float V) At(int x, int y) =>
                (Math.Clamp(_u0 + x * _du, 0f, 1f),
                 Math.Clamp(_v0 + y * _dv, 0f, 1f));
        }

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
    }
}