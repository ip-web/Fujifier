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
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Raster-aware mask enhancements adapted from LightCraft's local/masks pipeline:
    /// - Heuristic semantic shapes (Subject, Sky, Background, Object Selection)
    /// - Brush Auto Mask (log-luma + chromaticity gating) with pen-pressure &amp; Density support
    /// - O(N) Guided Cross-Filter for Refine Edges &amp; Auto Mask edge snapping
    /// - Local Moire reduction, Defringe, and OkLab Colorize helpers
    /// </summary>
    public static class LocalMaskEnhancements
    {
        public const string AllMasksOverlayToken = "__ALL_MASKS__";

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Smooth(float e0, float e1, float x)
        {
            if (e0 >= e1) return x < e1 ? 0f : 1f;
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        public static bool NeedsPlaneEvaluation(ImageMask mask)
        {
            if (mask.RefineEdges > 0.5f) return true;
            for (int i = 0; i < mask.Components.Count; i++)
            {
                var c = mask.Components[i];
                if (!c.IsEnabled) continue;
                if (c.Type is MaskComponentType.Subject
                    or MaskComponentType.Sky
                    or MaskComponentType.Background
                    or MaskComponentType.ObjectSelection)
                {
                    return true;
                }
                if (c.Type == MaskComponentType.Brush)
                {
                    for (int s = 0; s < c.Strokes.Count; s++)
                    {
                        var st = c.Strokes[s];
                        if (st.AutoMask || st.Density < 99.9f || st.Pressures.Count > 0)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// Evaluates a full float[w * h] alpha plane for an ImageMask using full pixel context
        /// (handles semantic heuristics, AutoMask, Density, Pressures, and RefineEdges).
        /// </summary>
        public static float[] ComputeMaskAlphaPlane(
            ImageMask mask,
            float[] buf,
            int w,
            int h,
            int originX,
            int originY,
            int refW,
            int refH,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            float aspectScaleX,
            float aspectScaleY,
            CancellationToken ct)
        {
            int n = w * h;
            float[] acc = new float[n];
            if (!mask.IsEnabled || mask.Opacity <= 0.1f || mask.Components.Count == 0)
            {
                return acc;
            }

            float[]? logLuma = null;
            float[]? subjCache = null;
            bool hasInitial = false;

            for (int i = 0; i < mask.Components.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                var comp = mask.Components[i];
                if (!comp.IsEnabled) continue;

                float[] compPlane;
                if (comp.Type is MaskComponentType.Subject or MaskComponentType.Sky or MaskComponentType.Background or MaskComponentType.ObjectSelection)
                {
                    logLuma ??= BuildLogLuma(buf, w, h);
                    if (comp.Type == MaskComponentType.Background)
                    {
                        subjCache ??= ComputeSubjectPlane(buf, logLuma, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, ct);
                        compPlane = new float[n];
                        for (int k = 0; k < n; k++) compPlane[k] = 1f - subjCache[k];
                    }
                    else if (comp.Type == MaskComponentType.Subject)
                    {
                        subjCache ??= ComputeSubjectPlane(buf, logLuma, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, ct);
                        compPlane = (float[])subjCache.Clone();
                    }
                    else if (comp.Type == MaskComponentType.Sky)
                    {
                        compPlane = ComputeSkyPlane(buf, logLuma, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, ct);
                    }
                    else
                    {
                        compPlane = ComputeObjectSelectionPlane(buf, logLuma, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, comp, ct);
                    }
                }
                else if (comp.Type == MaskComponentType.Brush && BrushNeedsPlane(comp))
                {
                    logLuma ??= BuildLogLuma(buf, w, h);
                    compPlane = EvaluateEnhancedBrushPlane(comp, buf, logLuma, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, aspectScaleX, aspectScaleY, ct);
                }
                else
                {
                    compPlane = new float[n];
                    Parallel.For(0, h, y =>
                    {
                        if (ct.IsCancellationRequested) return;
                        int rowStart = y * w;
                        float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                        for (int x = 0; x < w; x++)
                        {
                            int px = rowStart + x;
                            int idx = px * 3;
                            float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                            compPlane[px] = MaskEvaluator.EvaluateComponent(comp, ux, uy, r, g, b, lum, aspectScaleX, aspectScaleY);
                        }
                    });
                }

                if (comp.IsInverted)
                {
                    for (int k = 0; k < n; k++) compPlane[k] = 1f - compPlane[k];
                }

                if (!hasInitial)
                {
                    if (comp.Operation == MaskBooleanOp.Add)
                    {
                        Array.Copy(compPlane, acc, n);
                    }
                    hasInitial = true;
                    continue;
                }

                switch (comp.Operation)
                {
                    case MaskBooleanOp.Add:
                        for (int k = 0; k < n; k++) acc[k] = MathF.Max(acc[k], compPlane[k]);
                        break;
                    case MaskBooleanOp.Subtract:
                        for (int k = 0; k < n; k++) acc[k] *= (1f - compPlane[k]);
                        break;
                    case MaskBooleanOp.Intersect:
                        for (int k = 0; k < n; k++) acc[k] *= compPlane[k];
                        break;
                }
            }

            if (!hasInitial) return new float[n];

            if (mask.RefineEdges > 0.5f && w >= 6 && h >= 6)
            {
                logLuma ??= BuildLogLuma(buf, w, h);
                RefineMaskAlphaGuided(acc, logLuma, w, h, mask.RefineEdges);
            }

            if (mask.IsInverted)
            {
                for (int k = 0; k < n; k++) acc[k] = 1f - acc[k];
            }

            float opacityMult = Math.Clamp(mask.Opacity / 100f, 0f, 1f);
            for (int k = 0; k < n; k++)
            {
                acc[k] = Math.Clamp(acc[k] * opacityMult, 0f, 1f);
            }
            return acc;
        }

        private static bool BrushNeedsPlane(MaskComponent comp)
        {
            for (int i = 0; i < comp.Strokes.Count; i++)
            {
                var st = comp.Strokes[i];
                if (st.AutoMask || st.Density < 99.9f || st.Pressures.Count > 0) return true;
            }
            return false;
        }

        private static float[] BuildLogLuma(float[] buf, int w, int h)
        {
            int n = w * h;
            float[] outL = new float[n];
            Parallel.For(0, n, i =>
            {
                int idx = i * 3;
                float y = MathF.Max(1e-5f, 0.2126f * buf[idx] + 0.7152f * buf[idx + 1] + 0.0722f * buf[idx + 2]);
                outL[i] = MathF.Log2(y);
            });
            return outL;
        }

        private static float[] ComputeSkyPlane(
            float[] buf,
            float[] logL,
            int w,
            int h,
            int originX,
            int originY,
            int refW,
            int refH,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            CancellationToken ct)
        {
            float[] plane = new float[w * h];
            float[] blurredL = SeparableBoxBlur(logL, w, h, Math.Clamp(Math.Max(w, h) / 70, 2, 18), ct);
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                float topWeight = 1f - Smooth(0.28f, 0.74f, uy);
                if (topWeight <= 0.001f) return;

                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int px = row + x;
                    int idx = px * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float lum = MathF.Max(r, MathF.Max(g, b));
                    float blueRatio = MathF.Max(0f, b - r) / (b + 0.05f);
                    float cyanRatio = MathF.Max(0f, 0.5f * (b + g) - r) / (b + 0.08f);
                    float brightness = Smooth(0.18f, 0.45f, lum);
                    float flat = 1f - Smooth(0.15f, 0.8f, MathF.Abs(logL[px] - blurredL[px]));
                    float skyColor = MathF.Max(Smooth(0.02f, 0.25f, MathF.Max(blueRatio, cyanRatio)), Smooth(0.55f, 0.90f, lum));
                    plane[px] = topWeight * brightness * (0.35f + 0.65f * skyColor) * (0.4f + 0.6f * flat);
                }
            });
            RefineMaskAlphaGuided(plane, logL, w, h, 45f);
            return plane;
        }

        private static float[] ComputeSubjectPlane(
            float[] buf,
            float[] logL,
            int w,
            int h,
            int originX,
            int originY,
            int refW,
            int refH,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            CancellationToken ct)
        {
            float[] plane = new float[w * h];
            float[] blurredL = SeparableBoxBlur(logL, w, h, Math.Clamp(Math.Max(w, h) / 36, 3, 28), ct);
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                    int px = row + x;
                    int idx = px * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float dx = (ux - 0.5f) / 0.36f;
                    float dy = (uy - 0.52f) / 0.40f;
                    float centerScore = 1f - Smooth(0.55f, 1.05f, MathF.Sqrt(dx * dx + dy * dy));
                    float localContrast = Smooth(0.06f, 0.55f, MathF.Abs(logL[px] - blurredL[px]));
                    // Mild skin/warm saliency boost for foreground portraits
                    float warmth = r > g && g >= b * 0.85f ? Smooth(0.03f, 0.22f, r - b) * 0.28f : 0f;
                    plane[px] = Math.Clamp(centerScore * (0.50f + 0.50f * localContrast + warmth), 0f, 1f);
                }
            });
            RefineMaskAlphaGuided(plane, logL, w, h, 65f);
            return plane;
        }

        private static float[] ComputeObjectSelectionPlane(
            float[] buf,
            float[] logL,
            int w,
            int h,
            int originX,
            int originY,
            int refW,
            int refH,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            MaskComponent comp,
            CancellationToken ct)
        {
            if (comp.ObjectHints.Count == 0)
            {
                return ComputeSubjectPlane(buf, logL, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, ct);
            }

            float[] plane = new float[w * h];
            int hintCount = comp.ObjectHints.Count;
            var samples = new (float Ux, float Uy, float L, float Cr, float Cb, float LogL)[hintCount];

            for (int k = 0; k < hintCount; k++)
            {
                var pt = comp.ObjectHints[k];
                int sx = Math.Clamp((int)MathF.Round(((pt.X - cropL) / cropW) * refW - originX), 0, w - 1);
                int sy = Math.Clamp((int)MathF.Round(((pt.Y - cropT) / cropH) * refH - originY), 0, h - 1);
                float sumR = 0f, sumG = 0f, sumB = 0f, sumLL = 0f;
                int cnt = 0;
                for (int dy = -2; dy <= 2; dy++)
                {
                    int py = Math.Clamp(sy + dy, 0, h - 1);
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int px = Math.Clamp(sx + dx, 0, w - 1);
                        int i3 = (py * w + px) * 3;
                        sumR += buf[i3];
                        sumG += buf[i3 + 1];
                        sumB += buf[i3 + 2];
                        sumLL += logL[py * w + px];
                        cnt++;
                    }
                }
                float inv = 1f / Math.Max(1, cnt);
                float r = sumR * inv, g = sumG * inv, b = sumB * inv;
                float lum = MathF.Max(1e-4f, 0.2126f * r + 0.7152f * g + 0.0722f * b);
                samples[k] = (pt.X, pt.Y, lum, (r - g) / lum, (b - g) / lum, sumLL * inv);
            }

            float radius = 0.22f;
            float invRad = 1f / radius;
            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                    int px = row + x;
                    int idx = px * 3;
                    float r = buf[idx], g = buf[idx + 1], b = buf[idx + 2];
                    float lum = MathF.Max(1e-4f, 0.2126f * r + 0.7152f * g + 0.0722f * b);
                    float cr = (r - g) / lum;
                    float cb = (b - g) / lum;
                    float ll = logL[px];

                    float best = 0f;
                    for (int k = 0; k < samples.Length; k++)
                    {
                        ref readonly var sp = ref samples[k];
                        float dist = MathF.Sqrt((ux - sp.Ux) * (ux - sp.Ux) + (uy - sp.Uy) * (uy - sp.Uy)) * invRad;
                        if (dist > 1.8f) continue;
                        float spatial = 1f - Smooth(0.45f, 1.8f, dist);
                        float dLL = MathF.Abs(ll - sp.LogL) / 0.85f;
                        float dCh = MathF.Sqrt((cr - sp.Cr) * (cr - sp.Cr) + (cb - sp.Cb) * (cb - sp.Cb)) / 0.45f;
                        float colorW = 1f - Smooth(0.4f, 1.25f, MathF.Sqrt(dLL * dLL + dCh * dCh));
                        best = MathF.Max(best, spatial * colorW);
                    }
                    plane[px] = best;
                }
            });

            RefineMaskAlphaGuided(plane, logL, w, h, 55f);
            float e = Math.Clamp(comp.ObjectEdge / 100f, -1f, 1f);
            if (e < -0.05f)
            {
                float steep = 1f + (-e) * 4f;
                for (int i = 0; i < plane.Length; i++)
                {
                    plane[i] = Math.Clamp((plane[i] - 0.5f) * steep + 0.5f, 0f, 1f);
                }
            }
            return plane;
        }

        private static float[] EvaluateEnhancedBrushPlane(
            MaskComponent comp,
            float[] buf,
            float[] logL,
            int w,
            int h,
            int originX,
            int originY,
            int refW,
            int refH,
            float cropL,
            float cropT,
            float cropW,
            float cropH,
            float aspectScaleX,
            float aspectScaleY,
            CancellationToken ct)
        {
            float[] plane = new float[w * h];
            bool anyAuto = false;
            int minX = w, maxX = -1, minY = h, maxY = -1;

            for (int s = 0; s < comp.Strokes.Count; s++)
            {
                if (ct.IsCancellationRequested) break;
                var st = comp.Strokes[s];
                if (st.Points.Count == 0) continue;
                anyAuto |= st.AutoMask;

                float r = MathF.Max(0.002f, st.RadiusNorm);
                float hard = r * (1f - Math.Clamp(st.Feather / 100f, 0f, 1f));
                float flow = Math.Clamp(st.Flow / 100f, 0.01f, 1f);
                float density = Math.Clamp(st.Density / 100f, 0.01f, 1f);
                bool hasPressure = st.Pressures.Count == st.Points.Count;

                // Densify stroke segments with spacing ~r*0.25 and sample per-dab AutoMask reference if enabled
                var dabs = new List<(float Ux, float Uy, float DabR, float DabHard, float DabFlow, float RefLL, float RefR, float RefG, float RefB)>();
                float dabStep = MathF.Max(0.0015f, r * 0.25f);
                for (int p = 0; p < st.Points.Count; p++)
                {
                    var pt = st.Points[p];
                    float pr = hasPressure ? Math.Clamp(st.Pressures[p], 0.05f, 1f) : 1f;
                    if (p == 0)
                    {
                        AddDab(pt.X, pt.Y, pr);
                    }
                    else
                    {
                        var prev = st.Points[p - 1];
                        float prevPr = hasPressure ? Math.Clamp(st.Pressures[p - 1], 0.05f, 1f) : 1f;
                        float dx = (pt.X - prev.X) * aspectScaleX;
                        float dy = (pt.Y - prev.Y) * aspectScaleY;
                        float dist = MathF.Sqrt(dx * dx + dy * dy);
                        int steps = Math.Clamp((int)MathF.Ceiling(dist / dabStep), 1, 256);
                        for (int k = 1; k <= steps; k++)
                        {
                            float t = k / (float)steps;
                            AddDab(prev.X + (pt.X - prev.X) * t, prev.Y + (pt.Y - prev.Y) * t, prevPr + (pr - prevPr) * t);
                        }
                    }
                }

                void AddDab(float ux, float uy, float pressure)
                {
                    float dr = MathF.Max(0.0015f, r * (0.1f + 0.9f * pressure));
                    float dh = hard * (dr / r);
                    float df = flow * pressure;
                    float refLL = 0f, rr = 0f, rg = 0f, rb = 0f;
                    if (st.AutoMask)
                    {
                        int px = Math.Clamp((int)MathF.Round(((ux - cropL) / cropW) * refW - originX), 0, w - 1);
                        int py = Math.Clamp((int)MathF.Round(((uy - cropT) / cropH) * refH - originY), 0, h - 1);
                        int pidx = py * w + px;
                        refLL = logL[pidx];
                        int i3 = pidx * 3;
                        float ly = MathF.Max(1e-5f, 0.2126f * buf[i3] + 0.7152f * buf[i3 + 1] + 0.0722f * buf[i3 + 2]);
                        rr = buf[i3] / ly;
                        rg = buf[i3 + 1] / ly;
                        rb = buf[i3 + 2] / ly;
                    }
                    dabs.Add((ux, uy, dr, dh, df, refLL, rr, rg, rb));
                }

                float[] strokeCov = new float[w * h];
                for (int dIdx = 0; dIdx < dabs.Count; dIdx++)
                {
                    var d = dabs[dIdx];
                    int x0 = Math.Clamp((int)MathF.Floor(((d.Ux - d.DabR - cropL) / cropW) * refW - originX) - 1, 0, w - 1);
                    int x1 = Math.Clamp((int)MathF.Ceiling(((d.Ux + d.DabR - cropL) / cropW) * refW - originX) + 1, 0, w - 1);
                    int y0 = Math.Clamp((int)MathF.Floor(((d.Uy - d.DabR - cropT) / cropH) * refH - originY) - 1, 0, h - 1);
                    int y1 = Math.Clamp((int)MathF.Ceiling(((d.Uy + d.DabR - cropT) / cropH) * refH - originY) + 1, 0, h - 1);
                    minX = Math.Min(minX, x0); maxX = Math.Max(maxX, x1);
                    minY = Math.Min(minY, y0); maxY = Math.Max(maxY, y1);

                    for (int y = y0; y <= y1; y++)
                    {
                        float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                        float dyScaled = (uy - d.Uy) * aspectScaleY;
                        int row = y * w;
                        for (int x = x0; x <= x1; x++)
                        {
                            float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                            float dxScaled = (ux - d.Ux) * aspectScaleX;
                            float dist = MathF.Sqrt(dxScaled * dxScaled + dyScaled * dyScaled);
                            if (dist > d.DabR) continue;

                            float a = dist <= d.DabHard ? 1f : 1f - Smooth(d.DabHard, d.DabR, dist);
                            int px = row + x;
                            if (st.AutoMask)
                            {
                                int i3 = px * 3;
                                float ly = MathF.Max(1e-5f, 0.2126f * buf[i3] + 0.7152f * buf[i3 + 1] + 0.0722f * buf[i3 + 2]);
                                float dL = (logL[px] - d.RefLL) / 0.50f;
                                float dC = MathF.Sqrt(
                                    (buf[i3] / ly - d.RefR) * (buf[i3] / ly - d.RefR) +
                                    (buf[i3 + 1] / ly - d.RefG) * (buf[i3 + 1] / ly - d.RefG) +
                                    (buf[i3 + 2] / ly - d.RefB) * (buf[i3 + 2] / ly - d.RefB)) / 0.25f;
                                a *= 1f - Smooth(0.5f, 1.0f, MathF.Sqrt(dL * dL + dC * dC));
                            }

                            float prev = strokeCov[px];
                            float next = MathF.Min(density, prev + a * d.DabFlow * (1f - prev));
                            if (next > prev) strokeCov[px] = next;
                        }
                    }
                }

                for (int k = 0; k < plane.Length; k++)
                {
                    if (st.IsEraser) plane[k] *= (1f - strokeCov[k]);
                    else plane[k] = MathF.Max(plane[k], strokeCov[k]);
                }
            }

            if (anyAuto && maxX > minX && maxY > minY)
            {
                RefineMaskAlphaGuided(plane, logL, w, h, 50f);
            }
            return plane;
        }

        /// <summary>
        /// O(N) fast guided filter snapping mask alpha edges cleanly to log-luminance structure.
        /// Adapted from LightCraft's masks.rs guided_cross_fast.
        /// </summary>
        public static void RefineMaskAlphaGuided(float[] alpha, float[] logLuma, int w, int h, float amount0To100)
        {
            float strength = Math.Clamp(amount0To100 / 100f, 0f, 1f);
            if (strength <= 0.005f || w < 6 || h < 6) return;

            int radius = Math.Clamp((int)MathF.Round(Math.Max(w, h) * 0.008f), 2, 12);
            const float eps = 0.02f;
            int n = w * h;

            float[] ip = new float[n];
            float[] ii = new float[n];
            for (int i = 0; i < n; i++)
            {
                float g = logLuma[i];
                ip[i] = g * alpha[i];
                ii[i] = g * g;
            }

            float[] meanI = SeparableBoxBlur(logLuma, w, h, radius, CancellationToken.None);
            float[] meanP = SeparableBoxBlur(alpha, w, h, radius, CancellationToken.None);
            float[] meanIp = SeparableBoxBlur(ip, w, h, radius, CancellationToken.None);
            float[] meanIi = SeparableBoxBlur(ii, w, h, radius, CancellationToken.None);

            float[] aCoef = new float[n];
            float[] bCoef = new float[n];
            for (int i = 0; i < n; i++)
            {
                float varI = MathF.Max(0f, meanIi[i] - meanI[i] * meanI[i]);
                float covIp = meanIp[i] - meanI[i] * meanP[i];
                float a = covIp / (varI + eps);
                aCoef[i] = a;
                bCoef[i] = meanP[i] - a * meanI[i];
            }

            float[] meanA = SeparableBoxBlur(aCoef, w, h, radius, CancellationToken.None);
            float[] meanB = SeparableBoxBlur(bCoef, w, h, radius, CancellationToken.None);

            for (int i = 0; i < n; i++)
            {
                float q = Math.Clamp(meanA[i] * logLuma[i] + meanB[i], 0f, 1f);
                alpha[i] = Math.Clamp(alpha[i] + strength * (q - alpha[i]), 0f, 1f);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ApplyLocalColorAndArtifactOps(
            ref float ar,
            ref float ag,
            ref float ab,
            float[] buf,
            int x,
            int y,
            int w,
            int h,
            MaskAdjustments adj)
        {
            // Defringe (suppress high-edge purple/green chromatic aberration halos)
            if (adj.Defringe > 0.1f)
            {
                float def = Math.Clamp(adj.Defringe / 100f, 0f, 1f);
                float edgeGrad = 0f;
                if (x > 0 && x + 1 < w && y > 0 && y + 1 < h)
                {
                    int lIdx = (y * w + (x - 1)) * 3;
                    int rIdx = (y * w + (x + 1)) * 3;
                    int uIdx = ((y - 1) * w + x) * 3;
                    int dIdx = ((y + 1) * w + x) * 3;
                    edgeGrad = MathF.Max(
                        MathF.Abs((buf[rIdx] + buf[rIdx + 1] + buf[rIdx + 2]) - (buf[lIdx] + buf[lIdx + 1] + buf[lIdx + 2])),
                        MathF.Abs((buf[dIdx] + buf[dIdx + 1] + buf[dIdx + 2]) - (buf[uIdx] + buf[uIdx + 1] + buf[uIdx + 2]))) * 0.33f;
                }
                float purple = MathF.Max(0f, MathF.Min(ar - ag, ab - ag));
                float greenFringe = MathF.Max(0f, ag - MathF.Max(ar, ab));
                float fringeW = Smooth(0.03f, 0.25f, MathF.Max(purple, greenFringe)) * Smooth(0.04f, 0.30f, edgeGrad) * def;
                if (fringeW > 0.001f)
                {
                    float lum = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
                    ar += fringeW * (lum - ar);
                    ag += fringeW * (lum - ag);
                    ab += fringeW * (lum - ab);
                }
            }

            // Moire reduction (damps color aliasing ripples while keeping luma detail)
            if (adj.Moire > 0.1f && x > 1 && x + 2 < w && y > 1 && y + 2 < h)
            {
                float m = Math.Clamp(adj.Moire / 100f, 0f, 1f);
                float avgR = 0f, avgG = 0f, avgB = 0f;
                int c0 = ((y - 1) * w + x) * 3, c1 = ((y + 1) * w + x) * 3;
                int c2 = (y * w + (x - 1)) * 3, c3 = (y * w + (x + 1)) * 3;
                avgR = 0.25f * (buf[c0] + buf[c1] + buf[c2] + buf[c3]);
                avgG = 0.25f * (buf[c0 + 1] + buf[c1 + 1] + buf[c2 + 1] + buf[c3 + 1]);
                avgB = 0.25f * (buf[c0 + 2] + buf[c1 + 2] + buf[c2 + 2] + buf[c3 + 2]);
                float avgL = 0.2126f * avgR + 0.7152f * avgG + 0.0722f * avgB;
                float curL = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
                float targetR = Math.Clamp(curL + (avgR - avgL), 0f, 1f);
                float targetG = Math.Clamp(curL + (avgG - avgL), 0f, 1f);
                float targetB = Math.Clamp(curL + (avgB - avgL), 0f, 1f);
                ar += m * (targetR - ar);
                ag += m * (targetG - ag);
                ab += m * (targetB - ab);
            }

            // Colorize (blend target Hue/Sat onto region while preserving luminance)
            if (adj.ColorSat > 0.1f)
            {
                float lum = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
                MaskEvaluator.HslToRgb(Math.Clamp(adj.ColorHue / 360f, 0f, 1f), 1f, 0.5f, out float cr, out float cg, out float cb);
                float tintLum = MathF.Max(1e-4f, 0.2126f * cr + 0.7152f * cg + 0.0722f * cb);
                float scale = lum / tintLum;
                float nr = Math.Clamp(cr * scale, 0f, 1f);
                float ng = Math.Clamp(cg * scale, 0f, 1f);
                float nb = Math.Clamp(cb * scale, 0f, 1f);
                float cs = Math.Clamp(adj.ColorSat / 100f, 0f, 1f);
                ar += cs * (nr - ar);
                ag += cs * (ng - ag);
                ab += cs * (nb - ab);
            }
        }

        private static float[] SeparableBoxBlur(float[] src, int w, int h, int r, CancellationToken ct)
        {
            if (r <= 0 || w <= 1 || h <= 1) return (float[])src.Clone();
            int n = w * h;
            float[] tmp = new float[n];
            float[] dst = new float[n];
            float inv = 1f / (2 * r + 1);

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * w;
                float sum = src[row] * (r + 1);
                for (int i = 1; i <= r; i++) sum += src[row + Math.Min(i, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = sum * inv;
                    sum += src[row + Math.Min(x + r + 1, w - 1)] - src[row + Math.Max(x - r, 0)];
                }
            });

            Parallel.For(0, w, x =>
            {
                if (ct.IsCancellationRequested) return;
                float sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            });

            return dst;
        }
    }
}
