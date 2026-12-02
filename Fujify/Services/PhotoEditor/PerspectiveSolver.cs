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
    /// Perspective homography &amp; LightCraft-inspired Automatic / Guided Upright solver.
    /// Operates in centered image coordinates: (p - center) / (longEdge / 2).
    /// </summary>
    public static class PerspectiveSolver
    {
        public const double DefaultFocal = 1.5;
        private const double KeystoneMaxRad = 0.50;

        public readonly record struct Segment(double X1, double Y1, double X2, double Y2)
        {
            public double Length => Math.Sqrt((X2 - X1) * (X2 - X1) + (Y2 - Y1) * (Y2 - Y1));
            public double MidX => (X1 + X2) * 0.5;
            public double MidY => (Y1 + Y2) * 0.5;
            public double TiltFromVerticalDeg =>
                Math.Atan2(Math.Abs(X2 - X1), Math.Abs(Y2 - Y1)) * (180.0 / Math.PI);

            public (double a, double b, double c) Line()
            {
                double a = Y1 - Y2;
                double b = X2 - X1;
                double c = X1 * Y2 - X2 * Y1;
                double n = Math.Max(1e-12, Math.Sqrt(a * a + b * b));
                return (a / n, b / n, c / n);
            }
        }

        public static readonly double[] IdentityH = [1, 0, 0, 0, 1, 0, 0, 0, 1];

        public static double[] MulH(double[] a, double[] b)
        {
            var r = new double[9];
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    r[row * 3 + col] =
                        a[row * 3] * b[col] +
                        a[row * 3 + 1] * b[3 + col] +
                        a[row * 3 + 2] * b[6 + col];
                }
            }
            return r;
        }

        public static (double x, double y) ApplyH(double[] h, double x, double y)
        {
            double w = h[6] * x + h[7] * y + h[8];
            if (Math.Abs(w) < 1e-12) w = w >= 0 ? 1e-12 : -1e-12;
            return ((h[0] * x + h[1] * y + h[2]) / w, (h[3] * x + h[4] * y + h[5]) / w);
        }

        public static double[]? InvertH(double[] m)
        {
            double c00 = m[4] * m[8] - m[5] * m[7];
            double c01 = m[5] * m[6] - m[3] * m[8];
            double c02 = m[3] * m[7] - m[4] * m[6];
            double det = m[0] * c00 + m[1] * c01 + m[2] * c02;
            if (Math.Abs(det) < 1e-14) return null;
            double invDet = 1.0 / det;
            return
            [
                c00 * invDet,
                (m[2] * m[7] - m[1] * m[8]) * invDet,
                (m[1] * m[5] - m[2] * m[4]) * invDet,
                c01 * invDet,
                (m[0] * m[8] - m[2] * m[6]) * invDet,
                (m[2] * m[3] - m[0] * m[5]) * invDet,
                c02 * invDet,
                (m[1] * m[6] - m[0] * m[7]) * invDet,
                (m[0] * m[4] - m[1] * m[3]) * invDet
            ];
        }

        private static double[] RotationHomography(double[,] r, double focal)
        {
            double invF = 1.0 / focal;
            return
            [
                r[0, 0], r[0, 1], r[0, 2] * focal,
                r[1, 0], r[1, 1], r[1, 2] * focal,
                r[2, 0] * invF, r[2, 1] * invF, r[2, 2]
            ];
        }

        private static double[] Recentre(double[] h)
        {
            var o = ApplyH(h, 0.0, 0.0);
            var t = MulH([1, 0, -o.x, 0, 1, -o.y, 0, 0, 1], h);
            const double eps = 1e-4;
            var px = ApplyH(t, eps, 0.0);
            var py = ApplyH(t, 0.0, eps);
            double det = Math.Abs((px.x * py.y - px.y * py.x) / (eps * eps));
            double s = det > 1e-12 ? 1.0 / Math.Sqrt(det) : 1.0;
            return MulH([s, 0, 0, 0, s, 0, 0, 0, 1], t);
        }

        public static double[] BuildManualHomography(RawEditParameters p)
        {
            double[] h = (double[])IdentityH.Clone();
            if (Math.Abs(p.PerspectiveVertical) > 1e-3 || Math.Abs(p.PerspectiveHorizontal) > 1e-3)
            {
                double ax = -p.PerspectiveVertical / 100.0 * KeystoneMaxRad;
                double ay = p.PerspectiveHorizontal / 100.0 * KeystoneMaxRad;
                double cx = Math.Cos(ax), sx = Math.Sin(ax);
                double cy = Math.Cos(ay), sy = Math.Sin(ay);
                double[,] r =
                {
                    { cy,  sy * sx,  sy * cx },
                    { 0.0, cx,      -sx      },
                    { -sy, cy * sx,  cy * cx }
                };
                h = Recentre(RotationHomography(r, DefaultFocal));
            }
            if (Math.Abs(p.PerspectiveRotate) > 1e-3)
            {
                double rad = p.PerspectiveRotate * Math.PI / 180.0;
                double c = Math.Cos(rad), s = Math.Sin(rad);
                h = MulH([c, -s, 0, s, c, 0, 0, 0, 1], h);
            }
            if (Math.Abs(p.PerspectiveAspect) > 1e-3)
            {
                double k = Math.Pow(2.0, p.PerspectiveAspect / 200.0);
                h = MulH([1.0 / k, 0, 0, 0, k, 0, 0, 0, 1], h);
            }
            double sc = Math.Clamp(p.PerspectiveScale / 100.0, 0.25, 4.0);
            if (Math.Abs(sc - 1.0) > 1e-4)
            {
                h = MulH([sc, 0, 0, 0, sc, 0, 0, 0, 1], h);
            }
            if (Math.Abs(p.PerspectiveOffsetX) > 1e-3 || Math.Abs(p.PerspectiveOffsetY) > 1e-3)
            {
                double tx = p.PerspectiveOffsetX / 100.0 * 0.5;
                double ty = -p.PerspectiveOffsetY / 100.0 * 0.5;
                h = MulH([1, 0, tx, 0, 1, ty, 0, 0, 1], h);
            }
            return h;
        }

        public static double[] ComposeEffectiveHomography(RawEditParameters p)
        {
            double[] h = (p.UprightHomography != null && p.UprightHomography.Length == 9 && p.UprightMode != UprightMode.Off)
                ? [
                    p.UprightHomography[0], p.UprightHomography[1], p.UprightHomography[2],
                    p.UprightHomography[3], p.UprightHomography[4], p.UprightHomography[5],
                    p.UprightHomography[6], p.UprightHomography[7], p.UprightHomography[8]
                  ]
                : (double[])IdentityH.Clone();
            double[] manual = BuildManualHomography(p);
            return MulH(manual, h);
        }

        public static bool IsIdentity(double[] h)
        {
            for (int i = 0; i < 9; i++)
            {
                double target = (i % 4 == 0) ? 1.0 : 0.0;
                if (Math.Abs(h[i] - target) > 1e-5) return false;
            }
            return true;
        }

        public static List<Segment> DetectSegments(DecodedLinearRaw raw, int maxAnalysisEdge = 512)
        {
            int srcW = raw.Width, srcH = raw.Height;
            int maxDim = Math.Max(srcW, srcH);
            double scale = maxDim > maxAnalysisEdge ? (double)maxAnalysisEdge / maxDim : 1.0;
            int w = Math.Max(16, (int)Math.Round(srcW * scale));
            int h = Math.Max(16, (int)Math.Round(srcH * scale));
            if (srcW < 16 || srcH < 16) return [];

            float[] lum = new float[w * h];
            float[] src = raw.Pixels;
            for (int y = 0; y < h; y++)
            {
                int sy = Math.Clamp((int)((y + 0.5) / h * srcH), 0, srcH - 1);
                for (int x = 0; x < w; x++)
                {
                    int sx = Math.Clamp((int)((x + 0.5) / w * srcW), 0, srcW - 1);
                    int idx = (sy * srcW + sx) * 3;
                    float yLin = Math.Max(0f, 0.2126f * src[idx] + 0.7152f * src[idx + 1] + 0.0722f * src[idx + 2]);
                    lum[y * w + x] = MathF.Sqrt(yLin / (0.18f + yLin)); // perceptual normalization
                }
            }

            float[] mag = new float[w * h];
            float[] ang = new float[w * h];
            var nz = new List<float>(w * h / 4);
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    float gx = (lum[(y - 1) * w + x + 1] + 2f * lum[y * w + x + 1] + lum[(y + 1) * w + x + 1]) -
                               (lum[(y - 1) * w + x - 1] + 2f * lum[y * w + x - 1] + lum[(y + 1) * w + x - 1]);
                    float gy = (lum[(y + 1) * w + x - 1] + 2f * lum[(y + 1) * w + x] + lum[(y + 1) * w + x + 1]) -
                               (lum[(y - 1) * w + x - 1] + 2f * lum[(y - 1) * w + x] + lum[(y - 1) * w + x + 1]);
                    float m = MathF.Sqrt(gx * gx + gy * gy) * 0.125f;
                    mag[y * w + x] = m;
                    float a = (MathF.Atan2(gy, gx) + MathF.PI * 0.5f) % MathF.PI;
                    if (a < 0f) a += MathF.PI;
                    ang[y * w + x] = a;
                    if (m > 1e-4f) nz.Add(m);
                }
            }

            if (nz.Count < 32) return [];
            nz.Sort();
            float p90 = nz[(int)(nz.Count * 0.90)];
            float thr = MathF.Max(p90 * 0.35f, 0.008f);

            var seeds = new List<int>(nz.Count / 2);
            for (int i = 0; i < mag.Length; i++)
            {
                if (mag[i] > thr) seeds.Add(i);
            }
            seeds.Sort((a, b) => mag[b].CompareTo(mag[a]));

            bool[] used = new bool[w * h];
            float tol = 22.5f * MathF.PI / 180f;
            double minLen = 0.04 * Math.Max(w, h);
            double halfLong = Math.Max(w, h) * 0.5;
            double cx = w * 0.5, cy = h * 0.5;

            var segments = new List<Segment>();
            var stack = new Stack<int>(128);
            var region = new List<int>(256);

            foreach (int seed in seeds)
            {
                if (used[seed]) continue;
                used[seed] = true;
                region.Clear();
                region.Add(seed);
                stack.Clear();
                stack.Push(seed);

                double sc = Math.Cos(2.0 * ang[seed]);
                double ss = Math.Sin(2.0 * ang[seed]);

                while (stack.Count > 0)
                {
                    int cur = stack.Pop();
                    int px = cur % w, py = cur / w;
                    double ra = Math.Atan2(ss, sc) * 0.5;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = px + dx, ny = py + dy;
                            if (nx < 1 || ny < 1 || nx >= w - 1 || ny >= h - 1) continue;
                            int j = ny * w + nx;
                            if (used[j] || mag[j] <= thr) continue;
                            double d = Math.Abs(ang[j] - ra) % Math.PI;
                            if (d > Math.PI * 0.5) d = Math.PI - d;
                            if (d > tol) continue;

                            used[j] = true;
                            region.Add(j);
                            stack.Push(j);
                            sc += Math.Cos(2.0 * ang[j]);
                            ss += Math.Sin(2.0 * ang[j]);
                        }
                    }
                }

                if (region.Count < 12) continue;

                double sw = 0, mx = 0, my = 0;
                foreach (int idx in region)
                {
                    double wt = mag[idx];
                    sw += wt;
                    mx += wt * (idx % w);
                    my += wt * (idx / w);
                }
                mx /= sw;
                my /= sw;

                double sxx = 0, syy = 0, sxy = 0;
                foreach (int idx in region)
                {
                    double wt = mag[idx];
                    double ddx = (idx % w) - mx;
                    double ddy = (idx / w) - my;
                    sxx += wt * ddx * ddx;
                    syy += wt * ddy * ddy;
                    sxy += wt * ddx * ddy;
                }

                double theta = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
                double ux = Math.Cos(theta), uy = Math.Sin(theta);
                double lo = double.MaxValue, hi = double.MinValue, wlo = double.MaxValue, whi = double.MinValue;
                foreach (int idx in region)
                {
                    double ddx = (idx % w) - mx;
                    double ddy = (idx / w) - my;
                    double t = ddx * ux + ddy * uy;
                    double s = -ddx * uy + ddy * ux;
                    if (t < lo) lo = t;
                    if (t > hi) hi = t;
                    if (s < wlo) wlo = s;
                    if (s > whi) whi = s;
                }
                double len = hi - lo;
                double width = Math.Max(1.0, whi - wlo);
                if (len < minLen || len / width < 5.0) continue;

                segments.Add(new Segment(
                    (mx + 0.5 + ux * lo - cx) / halfLong,
                    (my + 0.5 + uy * lo - cy) / halfLong,
                    (mx + 0.5 + ux * hi - cx) / halfLong,
                    (my + 0.5 + uy * hi - cy) / halfLong));
            }

            return segments;
        }

        private static double[] Cross(double[] a, double[] b) =>
        [
            a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0]
        ];

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        private static double[] Norm3(double[] a)
        {
            double n = Math.Max(1e-18, Math.Sqrt(Dot(a, a)));
            return [a[0] / n, a[1] / n, a[2] / n];
        }

        private static double VpErrorRad(Segment s, double[] v)
        {
            double dx = v[0] - s.MidX * v[2];
            double dy = v[1] - s.MidY * v[2];
            double sx = s.X2 - s.X1, sy = s.Y2 - s.Y1;
            double d = Math.Sqrt(dx * dx + dy * dy);
            double sl = Math.Max(1e-12, Math.Sqrt(sx * sx + sy * sy));
            if (d < 1e-12) return 0.0;
            double c = Math.Min(1.0, Math.Abs(dx * sx + dy * sy) / (d * sl));
            return Math.Acos(c);
        }

        private static double[] SmallestEigvec3x3(double[,] a)
        {
            double[,] m = (double[,])a.Clone();
            double[,] v = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int iter = 0; iter < 50; iter++)
            {
                int p = 0, q = 1;
                double big = 0;
                for (int i = 0; i < 3; i++)
                {
                    for (int j = i + 1; j < 3; j++)
                    {
                        if (Math.Abs(m[i, j]) > big)
                        {
                            big = Math.Abs(m[i, j]);
                            p = i;
                            q = j;
                        }
                    }
                }
                if (big < 1e-15) break;
                double theta = (m[q, q] - m[p, p]) / (2.0 * m[p, q]);
                double t = theta == 0.0 ? 1.0 : Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                double c = 1.0 / Math.Sqrt(t * t + 1.0);
                double s = t * c;
                for (int k = 0; k < 3; k++)
                {
                    double mkp = m[k, p], mkq = m[k, q];
                    m[k, p] = c * mkp - s * mkq;
                    m[k, q] = s * mkp + c * mkq;
                }
                for (int k = 0; k < 3; k++)
                {
                    double mpk = m[p, k], mqk = m[q, k];
                    m[p, k] = c * mpk - s * mqk;
                    m[q, k] = s * mpk + c * mqk;
                }
                for (int r = 0; r < 3; r++)
                {
                    double vp = v[r, p], vq = v[r, q];
                    v[r, p] = c * vp - s * vq;
                    v[r, q] = s * vp + c * vq;
                }
            }
            int minIdx = 0;
            if (m[1, 1] < m[minIdx, minIdx]) minIdx = 1;
            if (m[2, 2] < m[minIdx, minIdx]) minIdx = 2;
            return Norm3([v[0, minIdx], v[1, minIdx], v[2, minIdx]]);
        }

        private static double[] RefineVanishingPoint(IReadOnlyList<Segment> segs)
        {
            double[,] m = new double[3, 3];
            foreach (var seg in segs)
            {
                var (la, lb, lc) = seg.Line();
                double[] l = [la, lb, lc];
                double w = seg.Length;
                for (int i = 0; i < 3; i++)
                {
                    for (int j = 0; j < 3; j++)
                    {
                        m[i, j] += w * l[i] * l[j];
                    }
                }
            }
            return SmallestEigvec3x3(m);
        }

        private static double[]? FindVanishingPoint(IReadOnlyList<Segment> segs)
        {
            if (segs.Count < 2) return null;
            double thr = 1.5 * Math.PI / 180.0;
            var sorted = new List<Segment>(segs);
            sorted.Sort((a, b) => b.Length.CompareTo(a.Length));
            if (sorted.Count > 60) sorted.RemoveRange(60, sorted.Count - 60);

            double[]? bestV = null;
            double bestScore = -1.0;
            for (int i = 0; i < sorted.Count; i++)
            {
                var (a1, b1, c1) = sorted[i].Line();
                for (int j = i + 1; j < sorted.Count; j++)
                {
                    var (a2, b2, c2) = sorted[j].Line();
                    var v = Cross([a1, b1, c1], [a2, b2, c2]);
                    if (Dot(v, v) < 1e-24) continue;
                    v = Norm3(v);
                    double sc = 0.0;
                    foreach (var s in segs)
                    {
                        if (VpErrorRad(s, v) < thr) sc += s.Length;
                    }
                    if (sc > bestScore)
                    {
                        bestScore = sc;
                        bestV = v;
                    }
                }
            }
            if (bestV == null) return null;
            var inliers = new List<Segment>();
            foreach (var s in segs)
            {
                if (VpErrorRad(s, bestV) < thr * 2.0) inliers.Add(s);
            }
            if (inliers.Count < 2) return null;
            return RefineVanishingPoint(inliers);
        }

        private static double[,] RotationBetween(double[] a, double[] b)
        {
            var axis = Cross(a, b);
            double s = Math.Sqrt(Dot(axis, axis));
            double c = Dot(a, b);
            if (s < 1e-12) return new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            double kx = axis[0] / s, ky = axis[1] / s, kz = axis[2] / s;
            double[,] k = { { 0, -kz, ky }, { kz, 0, -kx }, { -ky, kx, 0 } };
            double[,] r = new double[3, 3];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    double kk = 0;
                    for (int m = 0; m < 3; m++) kk += k[i, m] * k[m, j];
                    r[i, j] = (i == j ? 1.0 : 0.0) + s * k[i, j] + (1.0 - c) * kk;
                }
            }
            return r;
        }

        private static double[,] SolveVerticalR(double[] v, double focal)
        {
            var d = Norm3([v[0] / focal, v[1] / focal, v[2]]);
            if (d[1] < 0) d = [-d[0], -d[1], -d[2]];
            return RotationBetween(d, [0, 1, 0]);
        }

        private static double[,] SolveFullR(double[] v, double[] hz, double focal)
        {
            var dv = Norm3([v[0] / focal, v[1] / focal, v[2]]);
            if (dv[1] < 0) dv = [-dv[0], -dv[1], -dv[2]];
            var dh = Norm3([hz[0] / focal, hz[1] / focal, hz[2]]);
            if (dh[0] < 0) dh = [-dh[0], -dh[1], -dh[2]];
            double p = Dot(dh, dv);
            var r1 = Norm3([dh[0] - p * dv[0], dh[1] - p * dv[1], dh[2] - p * dv[2]]);
            var r3 = Cross(r1, dv);
            return new double[,]
            {
                { r1[0], r1[1], r1[2] },
                { dv[0], dv[1], dv[2] },
                { r3[0], r3[1], r3[2] }
            };
        }

        private static double? FocalFromVps(double[] v, double[] h)
        {
            if (Math.Abs(v[2]) < 1e-9 || Math.Abs(h[2]) < 1e-9) return null;
            double f2 = -((v[0] / v[2]) * (h[0] / h[2]) + (v[1] / v[2]) * (h[1] / h[2]));
            if (f2 <= 0) return null;
            double f = Math.Sqrt(f2);
            return (f >= 0.5 && f <= 6.0) ? f : null;
        }

        private static double? LevelAngleDeg(IReadOnlyList<Segment> vert, IReadOnlyList<Segment> horiz, double maxDeg, int minLines)
        {
            static double Dev(Segment s, bool isVert)
            {
                double dx = s.X2 - s.X1, dy = s.Y2 - s.Y1;
                double a = (isVert ? Math.Atan2(dx, dy) : Math.Atan2(dy, dx)) * (180.0 / Math.PI);
                if (a > 90) a -= 180;
                else if (a < -90) a += 180;
                return isVert ? -a : a;
            }
            double lh = 0, lv = 0;
            foreach (var s in horiz) lh += s.Length;
            foreach (var s in vert) lv += s.Length;
            bool useVert = !(lh >= lv * 0.5 && lh > 0);
            var set = useVert ? vert : horiz;
            if (set.Count == 0) return null;

            var list = new List<(double deg, double len)>(set.Count);
            double total = 0;
            foreach (var s in set)
            {
                double l = s.Length;
                list.Add((Dev(s, useVert), l));
                total += l;
            }
            list.Sort((a, b) => a.deg.CompareTo(b.deg));
            double acc = 0, median = 0;
            foreach (var item in list)
            {
                acc += item.len;
                if (acc >= total * 0.5) { median = item.deg; break; }
            }
            int agreeCount = 0;
            double agreeLen = 0;
            foreach (var item in list)
            {
                if (Math.Abs(item.deg - median) <= 2.0) { agreeCount++; agreeLen += item.len; }
            }
            return (agreeLen >= 0.5 * total && agreeCount >= minLines && Math.Abs(median) <= maxDeg) ? -median : null;
        }

        public static float EstimateAutoStraightenDeg(DecodedLinearRaw raw)
        {
            var segs = DetectSegments(raw);
            var vert = new List<Segment>();
            var horiz = new List<Segment>();
            foreach (var s in segs)
            {
                double tilt = s.TiltFromVerticalDeg;
                if (tilt < 30.0) vert.Add(s);
                else if (tilt > 60.0) horiz.Add(s);
            }
            double? deg = LevelAngleDeg(vert, horiz, 10.0, 2);
            if (!deg.HasValue) return 0f;
            return Math.Abs(deg.Value) <= 6.5 ? (float)Math.Round(deg.Value, 2) : 0f;
        }

        public static float[] SolveUprightHomography(
            DecodedLinearRaw raw,
            UprightMode mode,
            IReadOnlyList<PerspectiveGuide>? normalizedGuides = null)
        {
            if (mode == UprightMode.Off) return Array.ConvertAll(IdentityH, x => (float)x);

            if (mode == UprightMode.Guided)
            {
                if (normalizedGuides == null || normalizedGuides.Count == 0)
                    return Array.ConvertAll(IdentityH, x => (float)x);

                int w = raw.Width, h = raw.Height;
                double halfLong = Math.Max(w, h) * 0.5;
                var guidedVert = new List<Segment>();
                var guidedHoriz = new List<Segment>();
                foreach (var g in normalizedGuides)
                {
                    var seg = new Segment(
                        (g.X1 - 0.5) * w / halfLong, (g.Y1 - 0.5) * h / halfLong,
                        (g.X2 - 0.5) * w / halfLong, (g.Y2 - 0.5) * h / halfLong);
                    if (seg.Length < 1e-5) continue;
                    if (seg.TiltFromVerticalDeg <= 45.0) guidedVert.Add(seg);
                    else guidedHoriz.Add(seg);
                }
                double[]? vVp = guidedVert.Count >= 2 ? RefineVanishingPoint(guidedVert) : null;
                double[]? hVp = guidedHoriz.Count >= 2 ? RefineVanishingPoint(guidedHoriz) : null;

                double[] resH;
                if (vVp != null && hVp != null)
                {
                    double f = FocalFromVps(vVp, hVp) ?? DefaultFocal;
                    resH = Recentre(RotationHomography(SolveFullR(vVp, hVp, f), f));
                }
                else if (vVp != null)
                {
                    resH = Recentre(RotationHomography(SolveVerticalR(vVp, DefaultFocal), DefaultFocal));
                }
                else if (hVp != null)
                {
                    var swapped = new List<Segment>(guidedHoriz.Count);
                    foreach (var s in guidedHoriz) swapped.Add(new Segment(s.Y1, -s.X1, s.Y2, -s.X2));
                    var r = SolveVerticalR(RefineVanishingPoint(swapped), DefaultFocal);
                    var inner = RotationHomography(r, DefaultFocal);
                    double[] to = [0, 1, 0, -1, 0, 0, 0, 0, 1];
                    double[] back = InvertH(to) ?? IdentityH;
                    resH = Recentre(MulH(back, MulH(inner, to)));
                }
                else
                {
                    double? ang = LevelAngleDeg(guidedVert, guidedHoriz, 45.0, 1);
                    if (ang.HasValue)
                    {
                        double rad = ang.Value * Math.PI / 180.0;
                        double c = Math.Cos(rad), s = Math.Sin(rad);
                        resH = [c, -s, 0, s, c, 0, 0, 0, 1];
                    }
                    else
                    {
                        resH = IdentityH;
                    }
                }
                return Array.ConvertAll(resH, x => (float)x);
            }

            var detected = DetectSegments(raw);
            var vertSegs = new List<Segment>();
            var horizSegs = new List<Segment>();
            foreach (var s in detected)
            {
                double tilt = s.TiltFromVerticalDeg;
                if (tilt < 30.0) vertSegs.Add(s);
                else if (tilt > 60.0) horizSegs.Add(s);
            }
            var vpV = FindVanishingPoint(vertSegs);
            var vpH = FindVanishingPoint(horizSegs);

            static double RotAngle(double[,] r) =>
                Math.Acos(Math.Clamp((r[0, 0] + r[1, 1] + r[2, 2] - 1.0) * 0.5, -1.0, 1.0));

            double[] solved;
            if (mode == UprightMode.Level)
            {
                double? ang = LevelAngleDeg(vertSegs, horizSegs, 15.0, 2);
                if (ang.HasValue)
                {
                    double rad = ang.Value * Math.PI / 180.0;
                    double c = Math.Cos(rad), s = Math.Sin(rad);
                    solved = [c, -s, 0, s, c, 0, 0, 0, 1];
                }
                else solved = IdentityH;
            }
            else if (mode == UprightMode.Vertical)
            {
                if (vpV != null) solved = Recentre(RotationHomography(SolveVerticalR(vpV, DefaultFocal), DefaultFocal));
                else
                {
                    double? ang = LevelAngleDeg(vertSegs, horizSegs, 15.0, 2);
                    if (ang.HasValue)
                    {
                        double rad = ang.Value * Math.PI / 180.0;
                        double c = Math.Cos(rad), s = Math.Sin(rad);
                        solved = [c, -s, 0, s, c, 0, 0, 0, 1];
                    }
                    else solved = IdentityH;
                }
            }
            else if (mode == UprightMode.Full && vpV != null && vpH != null)
            {
                double f = FocalFromVps(vpV, vpH) ?? DefaultFocal;
                solved = Recentre(RotationHomography(SolveFullR(vpV, vpH, f), f));
            }
            else // Auto (conservative Full -> Vertical -> Level)
            {
                if (vpV != null && vpH != null)
                {
                    double f = FocalFromVps(vpV, vpH) ?? DefaultFocal;
                    var r = SolveFullR(vpV, vpH, f);
                    if (RotAngle(r) < 20.0 * Math.PI / 180.0)
                        return Array.ConvertAll(Recentre(RotationHomography(r, f)), x => (float)x);
                }
                if (vpV != null)
                {
                    var r = SolveVerticalR(vpV, DefaultFocal);
                    if (RotAngle(r) < 25.0 * Math.PI / 180.0)
                        return Array.ConvertAll(Recentre(RotationHomography(r, DefaultFocal)), x => (float)x);
                }
                double? ang = LevelAngleDeg(vertSegs, horizSegs, 5.0, 2);
                if (ang.HasValue)
                {
                    double rad = ang.Value * Math.PI / 180.0;
                    double c = Math.Cos(rad), s = Math.Sin(rad);
                    solved = [c, -s, 0, s, c, 0, 0, 0, 1];
                }
                else solved = IdentityH;
            }

            return Array.ConvertAll(solved, x => (float)x);
        }

        /// <summary>
        /// Computes normalized constrained crop bounds that fit inside the transformed source rectangle when perspective warps pull edges inward.
        /// </summary>
        public static (float l, float t, float w, float h) ConstrainCropToValidArea(
            double[] forwardH,
            int w,
            int h,
            float curL,
            float curT,
            float curW,
            float curH)
        {
            double[]? invH = InvertH(forwardH);
            if (invH == null) return (curL, curT, curW, curH);

            double halfLong = Math.Max(w, h) * 0.5;
            double ax = (w * 0.5) / halfLong;
            double ay = (h * 0.5) / halfLong;

            bool InsideSource(double txNorm, double tyNorm)
            {
                double cx = (txNorm - 0.5) * w / halfLong;
                double cy = (tyNorm - 0.5) * h / halfLong;
                var (sx, sy) = ApplyH(invH, cx, cy);
                return sx >= -ax && sx <= ax && sy >= -ay && sy <= ay;
            }

            bool BoxFits(double scale)
            {
                double midX = curL + curW * 0.5;
                double midY = curT + curH * 0.5;
                double hw = curW * 0.5 * scale;
                double hh = curH * 0.5 * scale;
                for (int i = 0; i <= 4; i++)
                {
                    double u = i / 4.0;
                    if (!InsideSource(midX - hw + u * 2 * hw, midY - hh)) return false;
                    if (!InsideSource(midX - hw + u * 2 * hw, midY + hh)) return false;
                    if (!InsideSource(midX - hw, midY - hh + u * 2 * hh)) return false;
                    if (!InsideSource(midX + hw, midY - hh + u * 2 * hh)) return false;
                }
                return true;
            }

            if (BoxFits(1.0)) return (curL, curT, curW, curH);

            double lo = 0.05, hi = 1.0;
            for (int i = 0; i < 18; i++)
            {
                double mid = (lo + hi) * 0.5;
                if (BoxFits(mid)) lo = mid;
                else hi = mid;
            }

            double finalW = Math.Clamp(curW * lo, 0.05, 1.0);
            double finalH = Math.Clamp(curH * lo, 0.05, 1.0);
            double midX0 = Math.Clamp(curL + curW * 0.5, finalW * 0.5, 1.0 - finalW * 0.5);
            double midY0 = Math.Clamp(curT + curH * 0.5, finalH * 0.5, 1.0 - finalH * 0.5);
            return (
                (float)(midX0 - finalW * 0.5),
                (float)(midY0 - finalH * 0.5),
                (float)finalW,
                (float)finalH);
        }
    }
}
