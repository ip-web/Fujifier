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
            int displayW,
            int displayH,
            bool hasCrop,
            float cropL,
            float cropT,
            float cropW,
            float cropH)
        {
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

            MaskEvaluator.PrepareForRender(active, displayW, displayH);
            float aspectScaleX = displayW >= displayH ? (float)displayW / Math.Max(1, displayH) : 1f;
            float aspectScaleY = displayH > displayW ? (float)displayH / Math.Max(1, displayW) : 1f;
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
                    roiX, roiY, rw, rh, displayW, displayH,
                    hasCrop, cropL, cropT, cropW, cropH,
                    aspectScaleX, aspectScaleY);
            }

            for (int y = 0; y < height; y++)
            {
                float ny = (roiY + (y + 0.5f) * rh / height) / displayH;
                float uy = hasCrop ? cropT + ny * cropH : ny;
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float nx = (roiX + (x + 0.5f) * rw / width) / displayW;
                    float ux = hasCrop ? cropL + nx * cropW : nx;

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
            int roiX,
            int roiY,
            int rw,
            int rh,
            int displayW,
            int displayH,
            bool hasCrop,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            float aspectScaleX,
            float aspectScaleY)
        {
            var plane = new float[width * height];
            for (int y = 0; y < height; y++)
            {
                float ny = (roiY + (y + 0.5f) * rh / height) / displayH;
                float uy = hasCrop ? cropT + ny * cropH : ny;
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float nx = (roiX + (x + 0.5f) * rw / width) / displayW;
                    float ux = hasCrop ? cropL + nx * cropW : nx;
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

        private static byte ToByte(float value) =>
            (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
    }
}