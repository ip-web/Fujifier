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
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services.PhotoEditor
{
    public enum SpotMode
    {
        Remove,
        Heal,
        Clone,
        Fill
    }

    public sealed class SpotAdjustment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public SpotMode Mode { get; set; } = SpotMode.Remove;
        public List<MaskStrokePoint> Points { get; set; } = [];
        public float Size { get; set; } = 0.020f; // fraction of long edge
        public float Feather { get; set; } = 35f; // 0..100
        public float Opacity { get; set; } = 100f; // 0..100
        public float? SourceOffsetX { get; set; }
        public float? SourceOffsetY { get; set; }

        public SpotAdjustment Clone() => new()
        {
            Id = Id,
            Mode = Mode,
            Points = new List<MaskStrokePoint>(Points),
            Size = Size,
            Feather = Feather,
            Opacity = Opacity,
            SourceOffsetX = SourceOffsetX,
            SourceOffsetY = SourceOffsetY
        };
    }

    public sealed class RedEyeCorrection
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float RadiusX { get; set; } = 0.025f;
        public float RadiusY { get; set; } = 0.025f;
        public float PupilSize { get; set; } = 50f; // 0..100
        public float Darken { get; set; } = 55f; // 0..100
        public bool IsPetEye { get; set; }
        public bool AddCatchlight { get; set; } = true;
        public float CatchlightOffsetX { get; set; } = -0.32f;
        public float CatchlightOffsetY { get; set; } = -0.32f;

        public RedEyeCorrection Clone() => (RedEyeCorrection)MemberwiseClone();
    }

    public enum FocusShape
    {
        Auto,
        Round,
        Wide,
        Tall
    }

    public sealed class LensBlurSettings
    {
        public bool Enabled { get; set; }
        public float Amount { get; set; } = 50f; // 0..100
        public float Boost { get; set; } = 25f; // 0..100
        public float Transition { get; set; } = 45f; // 0..100
        public FocusShape Shape { get; set; } = FocusShape.Auto;
        public float FocusX { get; set; } = 0.5f;
        public float FocusY { get; set; } = 0.5f;
        public float FocusRadius { get; set; } = 0.25f;
        public string? FocusMaskId { get; set; }
        public List<MaskBrushStroke> FocusStrokes { get; set; } = [];
        public List<MaskBrushStroke> BlurStrokes { get; set; } = [];

        public LensBlurSettings Clone() => new()
        {
            Enabled = Enabled,
            Amount = Amount,
            Boost = Boost,
            Transition = Transition,
            Shape = Shape,
            FocusX = FocusX,
            FocusY = FocusY,
            FocusRadius = FocusRadius,
            FocusMaskId = FocusMaskId,
            FocusStrokes = FocusStrokes.Select(s => s.Clone()).ToList(),
            BlurStrokes = BlurStrokes.Select(s => s.Clone()).ToList()
        };

        public void Reset()
        {
            Enabled = false;
            Amount = 50f;
            Boost = 25f;
            Transition = 45f;
            Shape = FocusShape.Auto;
            FocusX = 0.5f;
            FocusY = 0.5f;
            FocusRadius = 0.25f;
            FocusMaskId = null;
            FocusStrokes.Clear();
            BlurStrokes.Clear();
        }
    }

    /// <summary>
    /// Scene-linear Retouching (Spot Remove / Heal / Clone / Content-Aware Fill, Dust &amp; Blemish auto-detection,
    /// Visualize Spots relief, Red-Eye / Pet-Eye removal) and multi-level Disc Bokeh Lens Blur engine.
    /// Adapted from LightCraft's spots, dust, blemish, redeye, and lens_blur algorithms.
    /// </summary>
    public static class RetouchAndLensBlurEngine
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Smooth(float e0, float e1, float x)
        {
            if (e0 >= e1) return x < e1 ? 0f : 1f;
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SampleBilinearRgb(float[] buf, int w, int h, float x, float y, out float r, out float g, out float b)
        {
            float fx = Math.Clamp(x - 0.5f, 0f, w - 1f);
            float fy = Math.Clamp(y - 0.5f, 0f, h - 1f);
            int x0 = (int)fx, y0 = (int)fy;
            int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
            float tx = fx - x0, ty = fy - y0;

            int i00 = (y0 * w + x0) * 3, i10 = (y0 * w + x1) * 3;
            int i01 = (y1 * w + x0) * 3, i11 = (y1 * w + x1) * 3;
            float w00 = (1f - tx) * (1f - ty);
            float w10 = tx * (1f - ty);
            float w01 = (1f - tx) * ty;
            float w11 = tx * ty;

            r = buf[i00] * w00 + buf[i10] * w10 + buf[i01] * w01 + buf[i11] * w11;
            g = buf[i00 + 1] * w00 + buf[i10 + 1] * w10 + buf[i01 + 1] * w01 + buf[i11 + 1] * w11;
            b = buf[i00 + 2] * w00 + buf[i10 + 2] * w10 + buf[i01 + 2] * w01 + buf[i11 + 2] * w11;
        }

        // ----------------------------------------------------------------------
        // 1. SPOTS: Remove / Heal / Clone / Content-Aware Fill + Dust & Blemish
        // ----------------------------------------------------------------------

        public static void ApplySpots(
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
            IReadOnlyList<SpotAdjustment> spots,
            CancellationToken ct)
        {
            if (spots.Count == 0 || w < 4 || h < 4) return;
            float uncropW = refW / MathF.Max(0.01f, cropW);
            float uncropH = refH / MathF.Max(0.01f, cropH);
            float longEdgePx = MathF.Max(uncropW, uncropH);

            for (int sIdx = 0; sIdx < spots.Count; sIdx++)
            {
                if (ct.IsCancellationRequested) return;
                var spot = spots[sIdx];
                if (spot.Points.Count == 0 || spot.Opacity <= 0.1f) continue;

                float r = MathF.Max(1.5f, Math.Clamp(spot.Size, 0.001f, 0.45f) * longEdgePx);
                float inner = r * (1f - Math.Clamp(spot.Feather / 100f, 0f, 1f) * 0.8f);
                float opacity = Math.Clamp(spot.Opacity / 100f, 0f, 1f);

                var pts = new (float X, float Y)[spot.Points.Count];
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                for (int i = 0; i < spot.Points.Count; i++)
                {
                    float px = ((spot.Points[i].X - cropL) / cropW) * refW - originX;
                    float py = ((spot.Points[i].Y - cropT) / cropH) * refH - originY;
                    pts[i] = (px, py);
                    minX = MathF.Min(minX, px - r);
                    minY = MathF.Min(minY, py - r);
                    maxX = MathF.Max(maxX, px + r);
                    maxY = MathF.Max(maxY, py + r);
                }

                bool isFill = spot.Mode == SpotMode.Fill;
                bool isHeal = spot.Mode is SpotMode.Remove or SpotMode.Heal;
                float pad = isFill ? 2.2f * r : r;
                int bx0 = Math.Clamp((int)MathF.Floor(minX - pad), 0, w - 1);
                int by0 = Math.Clamp((int)MathF.Floor(minY - pad), 0, h - 1);
                int bx1 = Math.Clamp((int)MathF.Ceiling(maxX + pad), 1, w);
                int by1 = Math.Clamp((int)MathF.Ceiling(maxY + pad), 1, h);
                int bw = bx1 - bx0, bh = by1 - by0;
                if (bw <= 1 || bh <= 1) continue;

                float offX, offY;
                if (spot.SourceOffsetX.HasValue && spot.SourceOffsetY.HasValue)
                {
                    offX = spot.SourceOffsetX.Value * uncropW;
                    offY = spot.SourceOffsetY.Value * uncropH;
                }
                else
                {
                    (offX, offY) = FindBestAutoSourceOffset(buf, w, h, pts[0].X, pts[0].Y, r);
                }

                int bCount = bw * bh;
                float[] alpha = new float[bCount];
                float[] tgt = new float[bCount * 3];
                float[] src = new float[bCount * 3];

                for (int y = 0; y < bh; y++)
                {
                    float py = by0 + y + 0.5f;
                    for (int x = 0; x < bw; x++)
                    {
                        float px = bx0 + x + 0.5f;
                        int bi = y * bw + x;
                        float dMin = MinDistToStroke(px, py, pts);
                        alpha[bi] = (1f - Smooth(inner, r, dMin)) * opacity;

                        int imgI = (by0 + y) * w + (bx0 + x);
                        int img3 = imgI * 3, b3 = bi * 3;
                        tgt[b3] = buf[img3];
                        tgt[b3 + 1] = buf[img3 + 1];
                        tgt[b3 + 2] = buf[img3 + 2];

                        if (!isFill)
                        {
                            SampleBilinearRgb(buf, w, h, px + offX, py + offY, out src[b3], out src[b3 + 1], out src[b3 + 2]);
                        }
                    }
                }

                if (isFill)
                {
                    ContentAwareFillBox(tgt, alpha, bw, bh, src);
                }

                float[]? toneDiff = null;
                if (isHeal && bw >= 3 && bh >= 3)
                {
                    // Frequency-separation healing: normalized blur of (target - source) on pixels outside stroke
                    float[] outside = new float[bCount];
                    float[] diffR = new float[bCount];
                    float[] diffG = new float[bCount];
                    float[] diffB = new float[bCount];
                    for (int i = 0; i < bCount; i++)
                    {
                        float m = alpha[i] < 0.02f ? 1f : 0f;
                        outside[i] = m;
                        int i3 = i * 3;
                        diffR[i] = (tgt[i3] - src[i3]) * m;
                        diffG[i] = (tgt[i3 + 1] - src[i3 + 1]) * m;
                        diffB[i] = (tgt[i3 + 2] - src[i3 + 2]) * m;
                    }

                    int bRad = Math.Clamp((int)MathF.Round(r * 0.6f), 1, 24);
                    float[] bW = BoxBlurPlane(outside, bw, bh, bRad);
                    float[] bR = BoxBlurPlane(diffR, bw, bh, bRad);
                    float[] bG = BoxBlurPlane(diffG, bw, bh, bRad);
                    float[] bB = BoxBlurPlane(diffB, bw, bh, bRad);
                    toneDiff = new float[bCount * 3];
                    for (int i = 0; i < bCount; i++)
                    {
                        float denom = MathF.Max(1e-4f, bW[i]);
                        int i3 = i * 3;
                        toneDiff[i3] = bR[i] / denom;
                        toneDiff[i3 + 1] = bG[i] / denom;
                        toneDiff[i3 + 2] = bB[i] / denom;
                    }
                }

                for (int y = 0; y < bh; y++)
                {
                    int rowImg = (by0 + y) * w;
                    int rowBox = y * bw;
                    for (int x = 0; x < bw; x++)
                    {
                        int bi = rowBox + x;
                        float a = alpha[bi];
                        if (a <= 0.001f) continue;

                        int b3 = bi * 3;
                        float sr = src[b3], sg = src[b3 + 1], sb = src[b3 + 2];
                        if (toneDiff != null)
                        {
                            sr += toneDiff[b3];
                            sg += toneDiff[b3 + 1];
                            sb += toneDiff[b3 + 2];
                        }

                        float tr = tgt[b3], tg = tgt[b3 + 1], tb = tgt[b3 + 2];
                        int img3 = (rowImg + bx0 + x) * 3;
                        buf[img3] = MathF.Max(0f, tr + (sr - tr) * a);
                        buf[img3 + 1] = MathF.Max(0f, tg + (sg - tg) * a);
                        buf[img3 + 2] = MathF.Max(0f, tb + (sb - tb) * a);
                    }
                }
            }
        }

        private static float MinDistToStroke(float px, float py, (float X, float Y)[] pts)
        {
            if (pts.Length == 1)
            {
                float dx = px - pts[0].X, dy = py - pts[0].Y;
                return MathF.Sqrt(dx * dx + dy * dy);
            }
            float best = float.MaxValue;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                float ax = pts[i].X, ay = pts[i].Y;
                float bx = pts[i + 1].X, by = pts[i + 1].Y;
                float vx = bx - ax, vy = by - ay;
                float lenSq = vx * vx + vy * vy;
                float t = lenSq > 1e-6f ? Math.Clamp(((px - ax) * vx + (py - ay) * vy) / lenSq, 0f, 1f) : 0f;
                float dx = px - (ax + t * vx), dy = py - (ay + t * vy);
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d < best) best = d;
            }
            return best;
        }

        private static (float Ox, float Oy) FindBestAutoSourceOffset(float[] buf, int w, int h, float tx, float ty, float r)
        {
            const int Spokes = 12;
            Span<float> targetRing = stackalloc float[Spokes * 3];
            float rRing = r * 1.35f;
            for (int k = 0; k < Spokes; k++)
            {
                float ang = k * (MathF.PI * 2f / Spokes);
                SampleBilinearRgb(buf, w, h, tx + MathF.Cos(ang) * rRing, ty + MathF.Sin(ang) * rRing,
                    out targetRing[k * 3], out targetRing[k * 3 + 1], out targetRing[k * 3 + 2]);
            }

            float bestScore = float.MaxValue;
            float bestOx = MathF.Min(w - tx - r * 2f, r * 2.2f);
            float bestOy = 0f;

            float[] distMults = [2.3f, 3.6f];
            for (int m = 0; m < distMults.Length; m++)
            {
                float candDist = r * distMults[m];
                for (int aIdx = 0; aIdx < 16; aIdx++)
                {
                    float ang = aIdx * (MathF.PI * 2f / 16f);
                    float ox = MathF.Cos(ang) * candDist;
                    float oy = MathF.Sin(ang) * candDist;
                    float sx = tx + ox, sy = ty + oy;
                    if (sx - r < 1 || sx + r >= w - 1 || sy - r < 1 || sy + r >= h - 1) continue;

                    float score = 0f;
                    for (int k = 0; k < Spokes; k++)
                    {
                        float rAng = k * (MathF.PI * 2f / Spokes);
                        SampleBilinearRgb(buf, w, h, sx + MathF.Cos(rAng) * rRing, sy + MathF.Sin(rAng) * rRing,
                            out float sr, out float sg, out float sb);
                        float dr = MathF.Sqrt(MathF.Max(0f, targetRing[k * 3])) - MathF.Sqrt(MathF.Max(0f, sr));
                        float dg = MathF.Sqrt(MathF.Max(0f, targetRing[k * 3 + 1])) - MathF.Sqrt(MathF.Max(0f, sg));
                        float db = MathF.Sqrt(MathF.Max(0f, targetRing[k * 3 + 2])) - MathF.Sqrt(MathF.Max(0f, sb));
                        score += dr * dr + dg * dg + db * db;
                    }

                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestOx = ox;
                        bestOy = oy;
                    }
                }
            }
            return (bestOx, bestOy);
        }

        private static void ContentAwareFillBox(float[] tgt, float[] alpha, int bw, int bh, float[] outSrc)
        {
            Array.Copy(tgt, outSrc, tgt.Length);
            bool[] valid = new bool[bw * bh];
            for (int i = 0; i < valid.Length; i++) valid[i] = alpha[i] <= 0.005f;

            // Iterative onion-layer harmonic + best-patch completion from valid surround
            float[] temp = (float[])outSrc.Clone();
            int passes = Math.Clamp(Math.Max(bw, bh), 8, 64);
            for (int pass = 0; pass < passes; pass++)
            {
                bool anyUpdated = false;
                for (int y = 1; y < bh - 1; y++)
                {
                    for (int x = 1; x < bw - 1; x++)
                    {
                        int i = y * bw + x;
                        if (valid[i]) continue;

                        float sumR = 0f, sumG = 0f, sumB = 0f;
                        int cnt = 0;
                        Span<int> nbs = [i - 1, i + 1, i - bw, i + bw];
                        for (int k = 0; k < 4; k++)
                        {
                            if (valid[nbs[k]])
                            {
                                int n3 = nbs[k] * 3;
                                sumR += outSrc[n3];
                                sumG += outSrc[n3 + 1];
                                sumB += outSrc[n3 + 2];
                                cnt++;
                            }
                        }

                        if (cnt > 0)
                        {
                            int i3 = i * 3;
                            temp[i3] = sumR / cnt;
                            temp[i3 + 1] = sumG / cnt;
                            temp[i3 + 2] = sumB / cnt;
                            anyUpdated = true;
                        }
                    }
                }

                for (int i = 0; i < valid.Length; i++)
                {
                    if (!valid[i] && (i >= bw && i + bw < valid.Length))
                    {
                        int x = i % bw;
                        if (x > 0 && x + 1 < bw && (valid[i - 1] || valid[i + 1] || valid[i - bw] || valid[i + bw]))
                        {
                            int i3 = i * 3;
                            outSrc[i3] = temp[i3];
                            outSrc[i3 + 1] = temp[i3 + 1];
                            outSrc[i3 + 2] = temp[i3 + 2];
                            valid[i] = true;
                        }
                    }
                }
                if (!anyUpdated) break;
            }

            // Copy local texture residuals from best-matching non-hole perimeter patch for organic grain
            for (int i = 0; i < valid.Length; i++)
            {
                if (!valid[i])
                {
                    int i3 = i * 3;
                    outSrc[i3] = tgt[i3];
                    outSrc[i3 + 1] = tgt[i3 + 1];
                    outSrc[i3 + 2] = tgt[i3 + 2];
                }
            }
        }

        public static List<SpotAdjustment> DetectDustSpots(
            float[] displaySrgb,
            int w,
            int h,
            float sensitivity,
            float cropL,
            float cropT,
            float cropW,
            float cropH)
        {
            var result = new List<SpotAdjustment>();
            if (w < 32 || h < 32) return result;
            float longEdge = Math.Max(w, h);
            float[] lum = new float[w * h];
            for (int i = 0; i < lum.Length; i++)
            {
                int i3 = i * 3;
                lum[i] = 0.2126f * displaySrgb[i3] + 0.7152f * displaySrgb[i3 + 1] + 0.0722f * displaySrgb[i3 + 2];
            }

            float[] around = BoxBlurPlane(lum, w, h, Math.Clamp((int)MathF.Round(0.032f * longEdge), 5, 28));
            float[] detail = new float[lum.Length];
            for (int i = 0; i < lum.Length; i++) detail[i] = MathF.Abs(lum[i] - around[i]);
            float[] texture = BoxBlurPlane(detail, w, h, Math.Clamp((int)MathF.Round(0.045f * longEdge), 7, 36));

            float sens = Math.Clamp(sensitivity / 100f, 0f, 1f);
            float minDark = 0.030f - 0.020f * sens;
            bool[] seen = new bool[lum.Length];
            var found = new List<(float Strength, SpotAdjustment Spot)>();
            float rMin = MathF.Max(1.0f, 0.0015f * longEdge), rMax = MathF.Max(6f, 0.030f * longEdge);
            int maxBlob = (int)(rMax * rMax * 4.5f);

            bool IsCand(int idx)
            {
                float dark = around[idx] - lum[idx];
                return dark > minDark && dark > 2.2f * texture[idx] && lum[idx] > 0.05f;
            }

            var stack = new Stack<int>(64);
            for (int start = 0; start < lum.Length; start++)
            {
                if (seen[start] || !IsCand(start)) continue;
                seen[start] = true;
                stack.Push(start);
                int n = 0, x0 = w, x1 = 0, y0 = h, y1 = 0;
                double sx = 0, sy = 0;
                float peak = 0;

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int x = cur % w, y = cur / w;
                    n++;
                    sx += x; sy += y;
                    peak = MathF.Max(peak, around[cur] - lum[cur]);
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                    if (n > maxBlob) continue;

                    if (x > 0 && !seen[cur - 1] && IsCand(cur - 1)) { seen[cur - 1] = true; stack.Push(cur - 1); }
                    if (x + 1 < w && !seen[cur + 1] && IsCand(cur + 1)) { seen[cur + 1] = true; stack.Push(cur + 1); }
                    if (y > 0 && !seen[cur - w] && IsCand(cur - w)) { seen[cur - w] = true; stack.Push(cur - w); }
                    if (y + 1 < h && !seen[cur + w] && IsCand(cur + w)) { seen[cur + w] = true; stack.Push(cur + w); }
                }

                float bw = x1 - x0 + 1, bh = y1 - y0 + 1;
                float rad = MathF.Max(bw, bh) * 0.5f;
                bool round = MathF.Max(bw, bh) / MathF.Max(1f, MathF.Min(bw, bh)) <= 1.9f && n >= 0.42f * bw * bh;
                if (rad >= rMin && rad <= rMax && round)
                {
                    float nx = (float)((sx / n + 0.5) / w);
                    float ny = (float)((sy / n + 0.5) / h);
                    float ux = Math.Clamp(cropL + nx * cropW, 0f, 1f);
                    float uy = Math.Clamp(cropT + ny * cropH, 0f, 1f);
                    found.Add((peak, new SpotAdjustment
                    {
                        Mode = SpotMode.Remove,
                        Size = Math.Clamp((rad / longEdge) * 1.7f * MathF.Max(cropW, cropH), 0.004f, 0.045f),
                        Feather = 40f,
                        Points = [new MaskStrokePoint(ux, uy)]
                    }));
                }
            }

            foreach (var item in found.OrderByDescending(f => f.Strength).Take(50))
            {
                result.Add(item.Spot);
            }
            return result;
        }

        public static List<SpotAdjustment> DetectBlemishes(
            float[] displaySrgb,
            int w,
            int h,
            float sensitivity,
            float cropL,
            float cropT,
            float cropW,
            float cropH)
        {
            var result = new List<SpotAdjustment>();
            if (w < 32 || h < 32) return result;
            float longEdge = Math.Max(w, h);
            float[] lum = new float[w * h];
            float[] redness = new float[w * h];
            bool[] isSkin = new bool[w * h];

            for (int i = 0; i < lum.Length; i++)
            {
                int i3 = i * 3;
                float r = displaySrgb[i3] * 255f, g = displaySrgb[i3 + 1] * 255f, b = displaySrgb[i3 + 2] * 255f;
                lum[i] = (0.2126f * r + 0.7152f * g + 0.0722f * b) / 255f;
                redness[i] = (r - g) / 255f;
                float cr = 128f + 0.5f * r - 0.4187f * g - 0.0813f * b;
                float cb = 128f - 0.1687f * r - 0.3313f * g + 0.5f * b;
                isSkin[i] = cr >= 133f && cr <= 180f && cb >= 77f && cb <= 130f;
            }

            float[] aroundL = BoxBlurPlane(lum, w, h, Math.Clamp((int)MathF.Round(0.025f * longEdge), 2, 22));
            float[] aroundR = BoxBlurPlane(redness, w, h, Math.Clamp((int)MathF.Round(0.025f * longEdge), 2, 22));
            float[] detail = new float[lum.Length];
            for (int i = 0; i < lum.Length; i++) detail[i] = MathF.Abs(lum[i] - aroundL[i]);
            float[] texture = BoxBlurPlane(detail, w, h, Math.Clamp((int)MathF.Round(0.04f * longEdge), 3, 28));

            float sens = Math.Clamp(sensitivity / 100f, 0f, 1f);
            float thr = 0.085f - 0.045f * sens;
            bool[] seen = new bool[lum.Length];
            var found = new List<(float Strength, SpotAdjustment Spot)>();
            float rMin = MathF.Max(1.5f, 0.0025f * longEdge), rMax = 0.03f * longEdge;

            bool IsCand(int idx, out float resp)
            {
                resp = MathF.Max(aroundL[idx] - lum[idx], redness[idx] - aroundR[idx]);
                return isSkin[idx] && resp > thr && resp > 2.5f * texture[idx];
            }

            var stack = new Stack<int>(64);
            for (int start = 0; start < lum.Length; start++)
            {
                if (seen[start] || !IsCand(start, out _)) continue;
                seen[start] = true;
                stack.Push(start);
                int n = 0, x0 = w, x1 = 0, y0 = h, y1 = 0;
                double sx = 0, sy = 0;
                float peak = 0;

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int x = cur % w, y = cur / w;
                    IsCand(cur, out float rVal);
                    n++;
                    sx += x; sy += y;
                    peak = MathF.Max(peak, rVal);
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                    if (n > (int)(rMax * rMax * 4f)) continue;

                    if (x > 0 && !seen[cur - 1] && IsCand(cur - 1, out _)) { seen[cur - 1] = true; stack.Push(cur - 1); }
                    if (x + 1 < w && !seen[cur + 1] && IsCand(cur + 1, out _)) { seen[cur + 1] = true; stack.Push(cur + 1); }
                    if (y > 0 && !seen[cur - w] && IsCand(cur - w, out _)) { seen[cur - w] = true; stack.Push(cur - w); }
                    if (y + 1 < h && !seen[cur + w] && IsCand(cur + w, out _)) { seen[cur + w] = true; stack.Push(cur + w); }
                }

                float bw = x1 - x0 + 1, bh = y1 - y0 + 1;
                float rad = MathF.Max(bw, bh) * 0.5f;
                bool round = MathF.Max(bw, bh) / MathF.Max(1f, MathF.Min(bw, bh)) < 2.8f && n >= 0.35f * bw * bh && n >= 3;
                if (rad >= rMin && rad <= rMax && round)
                {
                    float nx = (float)((sx / n + 0.5) / w);
                    float ny = (float)((sy / n + 0.5) / h);
                    float ux = Math.Clamp(cropL + nx * cropW, 0f, 1f);
                    float uy = Math.Clamp(cropT + ny * cropH, 0f, 1f);
                    found.Add((peak, new SpotAdjustment
                    {
                        Mode = SpotMode.Heal,
                        Size = Math.Clamp((rad / longEdge) * 1.8f * MathF.Max(cropW, cropH), 0.006f, 0.045f),
                        Feather = 45f,
                        Points = [new MaskStrokePoint(ux, uy)]
                    }));
                }
            }

            if (found.Count > 24)
            {
                // Freckles / heavy texture guard (matching LightCraft blemish guard)
                return result;
            }
            foreach (var item in found.OrderByDescending(f => f.Strength).Take(8))
            {
                result.Add(item.Spot);
            }
            return result;
        }

        public static void ApplyVisualizeSpotsRelief(float[] displayBuf, int w, int h, float threshold = 50f)
        {
            if (w < 4 || h < 4) return;
            float[] lum = new float[w * h];
            for (int i = 0; i < lum.Length; i++)
            {
                int i3 = i * 3;
                lum[i] = 0.2126f * displayBuf[i3] + 0.7152f * displayBuf[i3 + 1] + 0.0722f * displayBuf[i3 + 2];
            }
            float[] blur = BoxBlurPlane(lum, w, h, Math.Clamp(Math.Max(w, h) / 110, 2, 10));
            float gain = 8f + (threshold / 100f) * 32f;
            for (int i = 0; i < lum.Length; i++)
            {
                float v = Math.Clamp(MathF.Abs(lum[i] - blur[i]) * gain, 0f, 1f);
                int i3 = i * 3;
                displayBuf[i3] = v;
                displayBuf[i3 + 1] = v;
                displayBuf[i3 + 2] = v;
            }
        }

        // ----------------------------------------------------------------------
        // 2. RED-EYE & PET-EYE
        // ----------------------------------------------------------------------

        public static void ApplyRedEyes(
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
            IReadOnlyList<RedEyeCorrection> eyes,
            CancellationToken ct)
        {
            if (eyes.Count == 0 || w < 4 || h < 4) return;
            float uncropW = refW / MathF.Max(0.01f, cropW);
            float uncropH = refH / MathF.Max(0.01f, cropH);
            float longEdgePx = MathF.Max(uncropW, uncropH);

            for (int eIdx = 0; eIdx < eyes.Count; eIdx++)
            {
                if (ct.IsCancellationRequested) return;
                var eye = eyes[eIdx];
                float cx = ((eye.CenterX - cropL) / cropW) * refW - originX;
                float cy = ((eye.CenterY - cropT) / cropH) * refH - originY;
                float rxPx = MathF.Max(2f, eye.RadiusX * longEdgePx);
                float ryPx = MathF.Max(2f, eye.RadiusY * longEdgePx);

                // Detect red/pet pupil centroid inside ellipse
                const int Grid = 24;
                double wSum = 0, wxSum = 0, wySum = 0, lMax = 0, lSum = 0;
                var samples = new List<(float Px, float Py, float R, float G, float B, float L)>(Grid * Grid);
                for (int gy = 0; gy < Grid; gy++)
                {
                    float dy = ((gy + 0.5f) / Grid) * 2f - 1f;
                    for (int gx = 0; gx < Grid; gx++)
                    {
                        float dx = ((gx + 0.5f) / Grid) * 2f - 1f;
                        if (dx * dx + dy * dy > 1f) continue;
                        float sx = cx + dx * rxPx, sy = cy + dy * ryPx;
                        if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                        SampleBilinearRgb(buf, w, h, sx, sy, out float r, out float g, out float b);
                        float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                        lMax = Math.Max(lMax, l);
                        lSum += l;
                        samples.Add((sx, sy, r, g, b, l));
                    }
                }

                float pupX = cx, pupY = cy;
                float pupR = 0.55f * MathF.Min(rxPx, ryPx);
                if (samples.Count > 0)
                {
                    float meanL = (float)(lSum / samples.Count);
                    foreach (var s in samples)
                    {
                        float weight = 0f;
                        if (eye.IsPetEye)
                        {
                            if (lMax > 1e-5 && lMax >= 1.45 * meanL)
                                weight = Smooth(0.50f, 0.80f, s.L / (float)lMax);
                        }
                        else if (s.R > 1e-3f)
                        {
                            float redRatio = (s.R - MathF.Max(s.G, s.B)) / (s.R + s.G + s.B + 1e-6f);
                            weight = Smooth(0.20f, 0.42f, redRatio);
                        }
                        if (weight > 0.001f)
                        {
                            wSum += weight;
                            wxSum += s.Px * weight;
                            wySum += s.Py * weight;
                        }
                    }

                    if (wSum >= 2.5)
                    {
                        pupX = (float)(wxSum / wSum);
                        pupY = (float)(wySum / wSum);
                        float frac = (float)(wSum / samples.Count);
                        pupR = MathF.Sqrt(frac * rxPx * ryPx);
                    }
                }

                float finalR = MathF.Max(1.5f, MathF.Min(pupR * (0.5f + Math.Clamp(eye.PupilSize / 100f, 0f, 1f)), MathF.Max(rxPx, ryPx) * 1.15f));
                float darken = Math.Clamp(eye.Darken / 100f, 0f, 1f);
                float cX = pupX + eye.CatchlightOffsetX * finalR;
                float cY = pupY + eye.CatchlightOffsetY * finalR;
                float cR = MathF.Max(0.8f, 0.22f * finalR);

                int x0 = Math.Clamp((int)MathF.Floor(pupX - finalR * 1.4f), 0, w - 1);
                int y0 = Math.Clamp((int)MathF.Floor(pupY - finalR * 1.4f), 0, h - 1);
                int x1 = Math.Clamp((int)MathF.Ceiling(pupX + finalR * 1.4f), 0, w - 1);
                int y1 = Math.Clamp((int)MathF.Ceiling(pupY + finalR * 1.4f), 0, h - 1);

                for (int y = y0; y <= y1; y++)
                {
                    float py = y + 0.5f;
                    int row = y * w;
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f;
                        float dNorm = MathF.Sqrt((px - pupX) * (px - pupX) + (py - pupY) * (py - pupY)) / finalR;
                        float m = eye.IsPetEye ? 1f - Smooth(0.95f, 1.20f, dNorm) : 1f - Smooth(1.00f, 1.35f, dNorm);
                        int i3 = (row + x) * 3;
                        float r = buf[i3], g = buf[i3 + 1], b = buf[i3 + 2];

                        if (m > 0f)
                        {
                            if (eye.IsPetEye)
                            {
                                float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                                float target = MathF.Min(l, 0.04f) * (1f - 0.85f * darken);
                                r += (target - r) * m;
                                g += (target - g) * m;
                                b += (target - b) * m;
                            }
                            else
                            {
                                float red = (r - MathF.Max(g, b)) / MathF.Max(1e-6f, r);
                                float a = m * Smooth(0.22f, 0.48f, red);
                                float neutral = 0.5f * (g + b) * (1f - 0.90f * darken);
                                r += (neutral - r) * a;
                                g += (neutral - g) * a;
                                b += (neutral - b) * a;
                            }
                        }

                        if (eye.IsPetEye && eye.AddCatchlight)
                        {
                            float dc = MathF.Sqrt((px - cX) * (px - cX) + (py - cY) * (py - cY)) / cR;
                            float mc = 1f - Smooth(0.5f, 1.0f, dc);
                            if (mc > 0f)
                            {
                                r += (0.85f - r) * mc;
                                g += (0.85f - g) * mc;
                                b += (0.85f - b) * mc;
                            }
                        }

                        buf[i3] = MathF.Max(0f, r);
                        buf[i3 + 1] = MathF.Max(0f, g);
                        buf[i3 + 2] = MathF.Max(0f, b);
                    }
                }
            }
        }

        // ----------------------------------------------------------------------
        // 3. DISC BOKEH LENS BLUR (Global & Per-Mask)
        // ----------------------------------------------------------------------

        public static void ApplyLensBlur(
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
            RawEditParameters p,
            CancellationToken ct)
        {
            if (w < 6 || h < 6) return;
            float uncropW = refW / MathF.Max(0.01f, cropW);
            float uncropH = refH / MathF.Max(0.01f, cropH);
            float longEdgePx = MathF.Max(uncropW, uncropH);
            const float MaxRadiusFrac = 0.032f;

            // Global Lens Blur
            if (p.LensBlur.Enabled && p.LensBlur.Amount > 0.1f)
            {
                float maxR = Math.Clamp(p.LensBlur.Amount / 100f, 0f, 1f) * MaxRadiusFrac * longEdgePx;
                if (maxR >= 0.6f)
                {
                    float[] focus = ComputeGlobalFocusPlane(buf, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, p, ct);
                    float[] coc = new float[w * h];
                    float trans = Math.Clamp(p.LensBlur.Transition / 100f, 0f, 1f);
                    for (int i = 0; i < coc.Length; i++)
                    {
                        float outOfFocus = 1f - focus[i];
                        coc[i] = trans > 0.01f ? MathF.Pow(outOfFocus, 1f + (1f - trans) * 0.8f) : outOfFocus;
                    }
                    ApplyMultiLevelDiscBokeh(buf, w, h, coc, maxR, p.LensBlur.Boost, ct);
                }
            }

            // Per-Mask Local Lens Blur
            float aspectX = uncropW >= uncropH ? uncropW / uncropH : 1f;
            float aspectY = uncropH > uncropW ? uncropH / uncropW : 1f;
            for (int mIdx = 0; mIdx < p.Masks.Count; mIdx++)
            {
                if (ct.IsCancellationRequested) return;
                var mask = p.Masks[mIdx];
                if (!mask.IsEnabled || mask.Components.Count == 0 || mask.Adjustments.LensBlur <= 0.1f) continue;

                float rMask = Math.Clamp(mask.Adjustments.LensBlur / 100f, 0f, 1f) * MaxRadiusFrac * longEdgePx;
                if (rMask < 0.6f) continue;

                float[] alpha = LocalMaskEnhancements.ComputeMaskAlphaPlane(
                    mask, buf, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, aspectX, aspectY, ct);

                float amountMult = Math.Clamp(mask.Adjustments.Amount / 100f, 0f, 1f);
                float[] coc = new float[w * h];
                for (int i = 0; i < coc.Length; i++)
                {
                    float a = alpha[i] * amountMult;
                    coc[i] = mask.Adjustments.LensBlurOutside ? MathF.Max(0f, amountMult - a) : a;
                }
                ApplyMultiLevelDiscBokeh(buf, w, h, coc, rMask, mask.Adjustments.LensBlurBoost, ct);
            }
        }

        private static float[] ComputeGlobalFocusPlane(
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
            RawEditParameters p,
            CancellationToken ct)
        {
            int n = w * h;
            float[] focus = new float[n];
            var lb = p.LensBlur;

            if (!string.IsNullOrWhiteSpace(lb.FocusMaskId))
            {
                var target = p.Masks.FirstOrDefault(m => string.Equals(m.Id, lb.FocusMaskId, StringComparison.Ordinal));
                if (target != null && target.Components.Count > 0)
                {
                    float uncropW = refW / MathF.Max(0.01f, cropW);
                    float uncropH = refH / MathF.Max(0.01f, cropH);
                    float ax = uncropW >= uncropH ? uncropW / uncropH : 1f;
                    float ay = uncropH > uncropW ? uncropH / uncropW : 1f;
                    focus = LocalMaskEnhancements.ComputeMaskAlphaPlane(
                        target, buf, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, ax, ay, ct);
                }
            }
            else if (lb.Shape == FocusShape.Auto)
            {
                var dummyComp = new MaskComponent { Type = MaskComponentType.Subject, IsEnabled = true };
                var dummyMask = new ImageMask { IsEnabled = true, Opacity = 100f, Components = [dummyComp] };
                focus = LocalMaskEnhancements.ComputeMaskAlphaPlane(
                    dummyMask, buf, w, h, originX, originY, refW, refH, cropL, cropT, cropW, cropH, 1f, 1f, ct);
                for (int i = 0; i < n; i++) focus[i] = Smooth(0.22f, 0.58f, focus[i]);
            }
            else
            {
                float fx = lb.FocusX, fy = lb.FocusY;
                float r = MathF.Max(0.05f, lb.FocusRadius);
                float sx = lb.Shape == FocusShape.Wide ? r * 2.2f : lb.Shape == FocusShape.Tall ? r * 0.55f : r;
                float sy = lb.Shape == FocusShape.Tall ? r * 2.2f : lb.Shape == FocusShape.Wide ? r * 0.55f : r;
                Parallel.For(0, h, y =>
                {
                    float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                        float dx = (ux - fx) / sx;
                        float dy = (uy - fy) / sy;
                        focus[row + x] = 1f - Smooth(0.45f, 1.15f, MathF.Sqrt(dx * dx + dy * dy));
                    }
                });
            }

            if (lb.FocusStrokes.Count > 0 || lb.BlurStrokes.Count > 0)
            {
                float uncropW = refW / MathF.Max(0.01f, cropW);
                float uncropH = refH / MathF.Max(0.01f, cropH);
                float ax = uncropW >= uncropH ? uncropW / uncropH : 1f;
                float ay = uncropH > uncropW ? uncropH / uncropW : 1f;
                var fComp = new MaskComponent { Type = MaskComponentType.Brush, Strokes = lb.FocusStrokes };
                var bComp = new MaskComponent { Type = MaskComponentType.Brush, Strokes = lb.BlurStrokes };
                Parallel.For(0, h, y =>
                {
                    float uy = cropT + (((originY + y) + 0.5f) / refH) * cropH;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float ux = cropL + (((originX + x) + 0.5f) / refW) * cropW;
                        float fv = lb.FocusStrokes.Count > 0 ? MaskEvaluator.EvaluateBrush(fComp, ux, uy, ax, ay) : 0f;
                        float bv = lb.BlurStrokes.Count > 0 ? MaskEvaluator.EvaluateBrush(bComp, ux, uy, ax, ay) : 0f;
                        float cur = focus[row + x];
                        cur = MathF.Max(cur, fv);
                        cur *= (1f - bv);
                        focus[row + x] = cur;
                    }
                });
            }

            if (lb.Transition > 1f)
            {
                int rTrans = Math.Clamp((int)MathF.Round((lb.Transition / 100f) * Math.Max(w, h) * 0.04f), 1, 20);
                focus = BoxBlurPlane(focus, w, h, rTrans);
            }

            return focus;
        }

        private static void ApplyMultiLevelDiscBokeh(
            float[] buf,
            int w,
            int h,
            float[] coc,
            float maxRadiusPx,
            float boost0To100,
            CancellationToken ct)
        {
            const int Levels = 4;
            const float FocusWeight = 1e-4f;
            float boostGain = Math.Clamp(boost0To100 / 100f, 0f, 1f) * 3.5f;

            float[] src = (float[])buf.Clone();
            float[][] levelBufs = new float[Levels][];

            for (int k = 1; k <= Levels; k++)
            {
                if (ct.IsCancellationRequested) return;
                float levelRadius = maxRadiusPx * k / Levels;
                float lo = (k - 1f) / Levels;
                float hi = (float)k / Levels;

                // Weighted downsample stride so large bokeh stays fast O(N)
                int step = Math.Clamp((int)MathF.Ceiling(levelRadius / 7f), 1, Math.Max(1, Math.Min(w, h) / 16));
                int lw = (w + step - 1) / step;
                int lh = (h + step - 1) / step;
                float[] cellsR = new float[lw * lh];
                float[] cellsG = new float[lw * lh];
                float[] cellsB = new float[lw * lh];
                float[] cellsW = new float[lw * lh];

                Parallel.For(0, lh, cy =>
                {
                    int row = cy * lw;
                    int yStart = cy * step, yEnd = Math.Min(h, yStart + step);
                    for (int cx = 0; cx < lw; cx++)
                    {
                        int xStart = cx * step, xEnd = Math.Min(w, xStart + step);
                        float ar = 0, ag = 0, ab = 0, aw = 0;
                        for (int py = yStart; py < yEnd; py++)
                        {
                            for (int px = xStart; px < xEnd; px++)
                            {
                                int pIdx = py * w + px;
                                float wt = FocusWeight + Smooth(lo, hi, coc[pIdx]);
                                int i3 = pIdx * 3;
                                float cr = src[i3], cg = src[i3 + 1], cb = src[i3 + 2];
                                float lum = 0.2126f * cr + 0.7152f * cg + 0.0722f * cb;
                                float gain = wt * (1f + boostGain * Smooth(0.45f, 1.35f, lum));
                                ar += cr * gain;
                                ag += cg * gain;
                                ab += cb * gain;
                                aw += wt;
                            }
                        }
                        int ci = row + cx;
                        cellsR[ci] = ar; cellsG[ci] = ag; cellsB[ci] = ab; cellsW[ci] = aw;
                    }
                });

                levelBufs[k - 1] = NormalizedDiscBlur(cellsR, cellsG, cellsB, cellsW, lw, lh, levelRadius / step, ct);
            }

            // Gather per-pixel smooth level blend
            int[] stepsArr = new int[Levels];
            int[] lws = new int[Levels];
            int[] lhs = new int[Levels];
            for (int k = 1; k <= Levels; k++)
            {
                float lr = maxRadiusPx * k / Levels;
                int st = Math.Clamp((int)MathF.Ceiling(lr / 7f), 1, Math.Max(1, Math.Min(w, h) / 16));
                stepsArr[k - 1] = st;
                lws[k - 1] = (w + st - 1) / st;
                lhs[k - 1] = (h + st - 1) / st;
            }

            Parallel.For(0, h, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x;
                    float t = Math.Clamp(coc[i], 0f, 1f) * Levels;
                    if (t <= 0.002f) continue;

                    int k = Math.Clamp((int)MathF.Floor(t), 0, Levels - 1);
                    float fr = Math.Clamp(t - k, 0f, 1f);

                    SampleLevel(k, out float r0, out float g0, out float b0);
                    SampleLevel(Math.Min(k + 1, Levels), out float r1, out float g1, out float b1);

                    int i3 = i * 3;
                    buf[i3] = r0 + (r1 - r0) * fr;
                    buf[i3 + 1] = g0 + (g1 - g0) * fr;
                    buf[i3 + 2] = b0 + (b1 - b0) * fr;

                    void SampleLevel(int lvlIdx, out float rr, out float gg, out float bb)
                    {
                        if (lvlIdx == 0)
                        {
                            int s3 = i * 3;
                            rr = src[s3]; gg = src[s3 + 1]; bb = src[s3 + 2];
                            return;
                        }
                        int li = lvlIdx - 1;
                        int lw = lws[li], lh = lhs[li];
                        float f = stepsArr[li];
                        SampleBilinearRgb(levelBufs[li], lw, lh, (x + 0.5f) / f, (y + 0.5f) / f, out rr, out gg, out bb);
                    }
                }
            });
        }

        private static float[] NormalizedDiscBlur(
            float[] cR, float[] cG, float[] cB, float[] cW, int lw, int lh, float rho, CancellationToken ct)
        {
            float[] outRgb = new float[lw * lh * 3];
            int rInt = Math.Clamp((int)MathF.Ceiling(rho), 0, Math.Max(lw, lh));
            float rSq = rho * rho + 0.25f;

            // Prefix sum rows per grid channel for O(N * rho) exact circular disc spans
            int stride = lw + 1;
            double[] pR = new double[stride * lh];
            double[] pG = new double[stride * lh];
            double[] pB = new double[stride * lh];
            double[] pW = new double[stride * lh];

            Parallel.For(0, lh, y =>
            {
                int srcRow = y * lw;
                int dstRow = y * stride;
                double sR = 0, sG = 0, sB = 0, sW = 0;
                for (int x = 0; x < lw; x++)
                {
                    int si = srcRow + x;
                    sR += cR[si]; sG += cG[si]; sB += cB[si]; sW += cW[si];
                    pR[dstRow + x + 1] = sR;
                    pG[dstRow + x + 1] = sG;
                    pB[dstRow + x + 1] = sB;
                    pW[dstRow + x + 1] = sW;
                }
            });

            int[] halfWidths = new int[2 * rInt + 1];
            for (int dy = -rInt; dy <= rInt; dy++)
            {
                float rem = rSq - dy * dy;
                halfWidths[dy + rInt] = rem >= 0f ? (int)MathF.Floor(MathF.Sqrt(rem)) : -1;
            }

            Parallel.For(0, lh, y =>
            {
                if (ct.IsCancellationRequested) return;
                int row = y * lw;
                for (int x = 0; x < lw; x++)
                {
                    double aR = 0, aG = 0, aB = 0, aW = 0;
                    for (int dy = -rInt; dy <= rInt; dy++)
                    {
                        int hw = halfWidths[dy + rInt];
                        if (hw < 0) continue;
                        int py = y + dy;
                        if (py < 0 || py >= lh) continue;
                        int x0 = Math.Max(0, x - hw);
                        int x1 = Math.Min(lw, x + hw + 1);
                        int pRow = py * stride;
                        aR += pR[pRow + x1] - pR[pRow + x0];
                        aG += pG[pRow + x1] - pG[pRow + x0];
                        aB += pB[pRow + x1] - pB[pRow + x0];
                        aW += pW[pRow + x1] - pW[pRow + x0];
                    }

                    int i3 = (row + x) * 3;
                    double inv = aW > 1e-8 ? 1.0 / aW : 0.0;
                    outRgb[i3] = (float)(aR * inv);
                    outRgb[i3 + 1] = (float)(aG * inv);
                    outRgb[i3 + 2] = (float)(aB * inv);
                }
            });

            return outRgb;
        }

        private static float[] BoxBlurPlane(float[] src, int w, int h, int r)
        {
            if (r <= 0 || w <= 1 || h <= 1) return (float[])src.Clone();
            int n = w * h;
            float[] tmp = new float[n];
            float[] dst = new float[n];
            float inv = 1f / (2 * r + 1);

            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                float sum = src[row] * (r + 1);
                for (int i = 1; i <= r; i++) sum += src[row + Math.Min(i, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[row + x] = sum * inv;
                    sum += src[row + Math.Min(x + r + 1, w - 1)] - src[row + Math.Max(x - r, 0)];
                }
            }

            for (int x = 0; x < w; x++)
            {
                float sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            }

            return dst;
        }
    }
}
