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
using SkiaSharp;

namespace Fujify.Tests
{
    internal static class ColorMetrics
    {
        public static double DeltaE00(int r1, int g1, int b1, int r2, int g2, int b2) =>
            DeltaE00Unit(r1 / 255.0, g1 / 255.0, b1 / 255.0, r2 / 255.0, g2 / 255.0, b2 / 255.0);

        /// <summary>CIEDE2000 between two sRGB-encoded triples in 0..1.</summary>
        public static double DeltaE00Unit(
            double r1, double g1, double b1, double r2, double g2, double b2)
        {
            var (l1, a1, bb1) = LabUnit(r1, g1, b1);
            var (l2, a2, bb2) = LabUnit(r2, g2, b2);
            double c1 = Math.Sqrt(a1 * a1 + bb1 * bb1);
            double c2 = Math.Sqrt(a2 * a2 + bb2 * bb2);
            double cbar = (c1 + c2) / 2;
            double c7 = Math.Pow(cbar, 7);
            double g = 0.5 * (1 - Math.Sqrt(c7 / (c7 + Math.Pow(25, 7))));
            double ap1 = (1 + g) * a1;
            double ap2 = (1 + g) * a2;
            double cp1 = Math.Sqrt(ap1 * ap1 + bb1 * bb1);
            double cp2 = Math.Sqrt(ap2 * ap2 + bb2 * bb2);
            double hp1 = Hue(bb1, ap1);
            double hp2 = Hue(bb2, ap2);
            double dl = l2 - l1;
            double dc = cp2 - cp1;
            double dh;
            if (cp1 * cp2 == 0)
            {
                dh = 0;
            }
            else
            {
                dh = hp2 - hp1;
                if (dh > 180) dh -= 360;
                else if (dh < -180) dh += 360;
            }
            double dH = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(Rad(dh / 2));
            double lbar = (l1 + l2) / 2;
            double cbarp = (cp1 + cp2) / 2;
            double hbar;
            if (cp1 * cp2 == 0)
            {
                hbar = hp1 + hp2;
            }
            else if (Math.Abs(hp1 - hp2) <= 180)
            {
                hbar = (hp1 + hp2) / 2;
            }
            else if (hp1 + hp2 < 360)
            {
                hbar = (hp1 + hp2 + 360) / 2;
            }
            else
            {
                hbar = (hp1 + hp2 - 360) / 2;
            }
            double t = 1 - 0.17 * Math.Cos(Rad(hbar - 30)) +
                0.24 * Math.Cos(Rad(2 * hbar)) +
                0.32 * Math.Cos(Rad(3 * hbar + 6)) -
                0.20 * Math.Cos(Rad(4 * hbar - 63));
            double dTheta = 30 * Math.Exp(-Math.Pow((hbar - 275) / 25, 2));
            double rc = 2 * Math.Sqrt(Math.Pow(cbarp, 7) / (Math.Pow(cbarp, 7) + Math.Pow(25, 7)));
            double sl = 1 + 0.015 * Math.Pow(lbar - 50, 2) /
                Math.Sqrt(20 + Math.Pow(lbar - 50, 2));
            double sc = 1 + 0.045 * cbarp;
            double sh = 1 + 0.015 * cbarp * t;
            double rt = -Math.Sin(Rad(2 * dTheta)) * rc;
            double l = dl / sl, c = dc / sc, h = dH / sh;
            return Math.Sqrt(l * l + c * c + h * h + rt * c * h);
        }

        private static double Hue(double b, double a)
        {
            double h = Math.Atan2(b, a) * 180 / Math.PI;
            return h < 0 ? h + 360 : h;
        }

        private static double Rad(double d) => d * Math.PI / 180;

        private static (double L, double A, double B) LabUnit(double r8, double g8, double b8)
        {
            double r = SrgbToLinear(Math.Clamp(r8, 0.0, 1.0));
            double g = SrgbToLinear(Math.Clamp(g8, 0.0, 1.0));
            double b = SrgbToLinear(Math.Clamp(b8, 0.0, 1.0));
            double x = 0.4124564 * r + 0.3575761 * g + 0.1804375 * b;
            double y = 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
            double z = 0.0193339 * r + 0.1191920 * g + 0.9503041 * b;
            double fx = F(x / 0.95047);
            double fy = F(y / 1.0);
            double fz = F(z / 1.08883);
            return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
        }

        private static double SrgbToLinear(double v) =>
            v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

        private static double F(double t) =>
            t > Math.Pow(6.0 / 29, 3) ? Math.Cbrt(t) : t / (3 * Math.Pow(6.0 / 29, 2)) + 4.0 / 29;

        public static double SsimLuma(SKBitmap a, SKBitmap b)
        {
            int w = a.Width, h = b.Height;
            const int radius = 3;
            var weights = new double[(radius * 2 + 1) * (radius * 2 + 1)];
            double wsum = 0;
            int t = 0;
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    double v = Math.Exp(-(dx * dx + dy * dy) / 8.0);
                    weights[t++] = v;
                    wsum += v;
                }
            }
            for (int i = 0; i < weights.Length; i++) weights[i] /= wsum;

            var la = new double[w * h];
            var lb = new double[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var ca = a.GetPixel(x, y);
                    var cb = b.GetPixel(x, y);
                    la[y * w + x] = 0.2126 * ca.Red + 0.7152 * ca.Green + 0.0722 * ca.Blue;
                    lb[y * w + x] = 0.2126 * cb.Red + 0.7152 * cb.Green + 0.0722 * cb.Blue;
                }
            }

            double ssim = 0;
            int count = 0;
            for (int y = radius; y < h - radius; y++)
            {
                for (int x = radius; x < w - radius; x++)
                {
                    double ma = 0, mb = 0;
                    t = 0;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int p = (y + dy) * w + (x + dx);
                            ma += weights[t] * la[p];
                            mb += weights[t] * lb[p];
                            t++;
                        }
                    }
                    double va = 0, vb = 0, cov = 0;
                    t = 0;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int p = (y + dy) * w + (x + dx);
                            double da = la[p] - ma;
                            double db = lb[p] - mb;
                            va += weights[t] * da * da;
                            vb += weights[t] * db * db;
                            cov += weights[t] * da * db;
                            t++;
                        }
                    }
                    const double c1 = 6.5025, c2 = 58.5225;
                    ssim += ((2 * ma * mb + c1) * (2 * cov + c2)) /
                        ((ma * ma + mb * mb + c1) * (va + vb + c2));
                    count++;
                }
            }
            return count > 0 ? ssim / count : 1.0;
        }
    }
}
