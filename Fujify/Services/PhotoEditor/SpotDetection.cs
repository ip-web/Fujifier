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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Scene-linear dust-spot and blemish auto-detection shared by the
    /// retouch session and the editor callers.
    /// </summary>
    public static class SpotDetection
    {
        public static List<SpotAdjustment> DetectDustSpots(
            float[] displaySrgb,
            int w,
            int h,
            float sensitivity,
            RawEditParameters edit,
            int sourceWidth,
            int sourceHeight)
        {
            ArgumentNullException.ThrowIfNull(edit);
            var result = new List<SpotAdjustment>();
            if (w < 32 || h < 32) return result;
            float longEdge = Math.Max(w, h);
            var mapping = SpotMapping.Of(edit, sourceWidth, sourceHeight, w, h);
            float[] lum = new float[w * h];
            for (int i = 0; i < lum.Length; i++)
            {
                int i3 = i * 3;
                lum[i] = 0.2126f * displaySrgb[i3] + 0.7152f * displaySrgb[i3 + 1] + 0.0722f * displaySrgb[i3 + 2];
            }

            float[] around = BoxBlurPlane(
                lum, w, h, Math.Clamp((int)MathF.Round(0.032f * longEdge), 5, 28));
            float[] detail = new float[lum.Length];
            for (int i = 0; i < lum.Length; i++) detail[i] = MathF.Abs(lum[i] - around[i]);
            float[] texture = BoxBlurPlane(
                detail, w, h, Math.Clamp((int)MathF.Round(0.045f * longEdge), 7, 36));

            float sensitivityClamped = Math.Clamp(sensitivity / 100f, 0f, 1f);
            float minDark = 0.030f - 0.020f * sensitivityClamped;
            bool[] seen = new bool[lum.Length];
            var found = new List<(float Strength, SpotAdjustment Spot)>();
            float rMin = MathF.Max(1.0f, 0.0015f * longEdge), rMax = MathF.Max(6f, 0.030f * longEdge);
            int maxBlob = (int)(rMax * rMax * 4.5f);

            bool IsCandidate(int idx)
            {
                float dark = around[idx] - lum[idx];
                return dark > minDark && dark > 2.2f * texture[idx] && lum[idx] > 0.05f;
            }

            var stack = new Stack<int>(64);
            for (int start = 0; start < lum.Length; start++)
            {
                if (seen[start] || !IsCandidate(start)) continue;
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

                    if (x > 0 && !seen[cur - 1] && IsCandidate(cur - 1)) { seen[cur - 1] = true; stack.Push(cur - 1); }
                    if (x + 1 < w && !seen[cur + 1] && IsCandidate(cur + 1)) { seen[cur + 1] = true; stack.Push(cur + 1); }
                    if (y > 0 && !seen[cur - w] && IsCandidate(cur - w)) { seen[cur - w] = true; stack.Push(cur - w); }
                    if (y + 1 < h && !seen[cur + w] && IsCandidate(cur + w)) { seen[cur + w] = true; stack.Push(cur + w); }
                }

                float bw = x1 - x0 + 1, bh = y1 - y0 + 1;
                float rad = MathF.Max(bw, bh) * 0.5f;
                bool round = MathF.Max(bw, bh) / MathF.Max(1f, MathF.Min(bw, bh)) <= 1.9f && n >= 0.42f * bw * bh;
                if (rad >= rMin && rad <= rMax && round)
                {
                    (float ux, float uy) = mapping.Point(sx, sy, n, w, h);
                    found.Add((peak, new SpotAdjustment
                    {
                        Mode = SpotMode.Remove,
                        Size = mapping.Size(rad, 1.7f, 0.004f, 0.045f),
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
            RawEditParameters edit,
            int sourceWidth,
            int sourceHeight)
        {
            ArgumentNullException.ThrowIfNull(edit);
            var result = new List<SpotAdjustment>();
            if (w < 32 || h < 32) return result;
            float longEdge = Math.Max(w, h);
            var mapping = SpotMapping.Of(edit, sourceWidth, sourceHeight, w, h);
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

            float[] aroundL = BoxBlurPlane(
                lum, w, h, Math.Clamp((int)MathF.Round(0.025f * longEdge), 2, 22));
            float[] aroundR = BoxBlurPlane(
                redness, w, h, Math.Clamp((int)MathF.Round(0.025f * longEdge), 2, 22));
            float[] detail = new float[lum.Length];
            for (int i = 0; i < lum.Length; i++) detail[i] = MathF.Abs(lum[i] - aroundL[i]);
            float[] texture = BoxBlurPlane(
                detail, w, h, Math.Clamp((int)MathF.Round(0.04f * longEdge), 3, 28));

            float sensitivityClamped = Math.Clamp(sensitivity / 100f, 0f, 1f);
            float threshold = 0.085f - 0.045f * sensitivityClamped;
            bool[] seen = new bool[lum.Length];
            var found = new List<(float Strength, SpotAdjustment Spot)>();
            float rMin = MathF.Max(1.5f, 0.0025f * longEdge), rMax = 0.03f * longEdge;

            bool IsCandidate(int idx, out float resp)
            {
                resp = MathF.Max(aroundL[idx] - lum[idx], redness[idx] - aroundR[idx]);
                return isSkin[idx] && resp > threshold && resp > 2.5f * texture[idx];
            }

            var stack = new Stack<int>(64);
            for (int start = 0; start < lum.Length; start++)
            {
                if (seen[start] || !IsCandidate(start, out _)) continue;
                seen[start] = true;
                stack.Push(start);
                int n = 0, x0 = w, x1 = 0, y0 = h, y1 = 0;
                double sx = 0, sy = 0;
                float peak = 0;

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int x = cur % w, y = cur / w;
                    IsCandidate(cur, out float rVal);
                    n++;
                    sx += x; sy += y;
                    peak = MathF.Max(peak, rVal);
                    if (x < x0) x0 = x; if (x > x1) x1 = x;
                    if (y < y0) y0 = y; if (y > y1) y1 = y;
                    if (n > (int)(rMax * rMax * 4f)) continue;

                    if (x > 0 && !seen[cur - 1] && IsCandidate(cur - 1, out _)) { seen[cur - 1] = true; stack.Push(cur - 1); }
                    if (x + 1 < w && !seen[cur + 1] && IsCandidate(cur + 1, out _)) { seen[cur + 1] = true; stack.Push(cur + 1); }
                    if (y > 0 && !seen[cur - w] && IsCandidate(cur - w, out _)) { seen[cur - w] = true; stack.Push(cur - w); }
                    if (y + 1 < h && !seen[cur + w] && IsCandidate(cur + w, out _)) { seen[cur + w] = true; stack.Push(cur + w); }
                }

                float bw = x1 - x0 + 1, bh = y1 - y0 + 1;
                float rad = MathF.Max(bw, bh) * 0.5f;
                bool round = MathF.Max(bw, bh) / MathF.Max(1f, MathF.Min(bw, bh)) < 2.8f && n >= 0.35f * bw * bh && n >= 3;
                if (rad >= rMin && rad <= rMax && round)
                {
                    (float ux, float uy) = mapping.Point(sx, sy, n, w, h);
                    found.Add((peak, new SpotAdjustment
                    {
                        Mode = SpotMode.Heal,
                        Size = mapping.Size(rad, 1.8f, 0.006f, 0.045f),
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

        /// <summary>
        /// The preview pixel to plane map for a detected blob, and the size
        /// scale: the preview is the canvas (crop and the upright fit
        /// applied), a spot is stored in the plane, and its size is a
        /// fraction of the plane's long edge.
        /// </summary>
        private readonly struct SpotMapping
        {
            private readonly RawEditParameters _edit;
            private readonly float _sourceAspect;
            private readonly float _previewLongEdge;
            private readonly float _sizeScale;

            private SpotMapping(
                RawEditParameters edit, int sourceWidth, int sourceHeight, int w, int h)
            {
                _edit = edit;
                _sourceAspect = sourceWidth / (float)Math.Max(1, sourceHeight);
                _previewLongEdge = Math.Max(w, h);
                (int planeW, int planeH) = SpotCoordinateMapper.PlaneSize(
                    edit, sourceWidth, sourceHeight);
                SpotCoordinateMapper.FrameRect frame = SpotCoordinateMapper.FramePixels(
                    edit, sourceWidth, sourceHeight);
                _sizeScale = (float)(Math.Max(frame.Width, frame.Height)
                    / Math.Max(1.0, Math.Max(planeW, planeH)));
            }

            public static SpotMapping Of(
                RawEditParameters edit, int sourceWidth, int sourceHeight, int w, int h) =>
                new(edit, sourceWidth, sourceHeight, w, h);

            /// <summary>The blob centroid, a canvas fraction, as a plane
            /// fraction.</summary>
            public (float Ux, float Uy) Point(
                double sumX, double sumY, int count, int w, int h)
            {
                float nx = (float)((sumX / count + 0.5) / w);
                float ny = (float)((sumY / count + 0.5) / h);
                return SpotCoordinateMapper.DisplayedToPlane(_edit, nx, ny, _sourceAspect);
            }

            /// <summary>The blob radius as the stored spot size, a
            /// fraction of the plane's long edge.</summary>
            public float Size(float radius, float fudge, float min, float max) =>
                Math.Clamp(radius / _previewLongEdge * fudge * _sizeScale, min, max);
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