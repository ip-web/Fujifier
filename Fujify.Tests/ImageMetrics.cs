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

namespace Fujify.Tests
{
    /// <summary>
    /// Test-only parity metrics over two BGRA8 sRGB images of one size:
    /// CIEDE2000 per pixel, SSIM on 8x8 luma windows, channel histogram
    /// shifts, and the share of crushed blacks or clipped highlights.
    /// </summary>
    internal static class ImageMetrics
    {
        public static (double Mean, double P95, double P99) DeltaE2000(
            byte[] a, byte[] b, int width, int height)
        {
            var values = new double[width * height];
            int n = 0;
            for (int p = 0; p < width * height; p++)
            {
                int i = p * 4;
                Lab labA = ToLab(a[i + 2], a[i + 1], a[i]);
                Lab labB = ToLab(b[i + 2], b[i + 1], b[i]);
                values[n++] = DeltaE(labA, labB);
            }
            Array.Sort(values);
            double mean = 0;
            foreach (double v in values) mean += v;
            mean /= values.Length;
            return (mean, Quantile(values, 0.95), Quantile(values, 0.99));
        }

        /// <summary>The same measure with the worst pixel instead of the
        /// 99th percentile, for the S33 filter tables.</summary>
        public static (double Mean, double P95, double Max) DeltaE2000WithMax(
            byte[] a, byte[] b, int width, int height)
        {
            var values = new double[width * height];
            int n = 0;
            for (int p = 0; p < width * height; p++)
            {
                int i = p * 4;
                Lab labA = ToLab(a[i + 2], a[i + 1], a[i]);
                Lab labB = ToLab(b[i + 2], b[i + 1], b[i]);
                values[n++] = DeltaE(labA, labB);
            }
            Array.Sort(values);
            double mean = 0;
            foreach (double v in values) mean += v;
            mean /= values.Length;
            return (mean, Quantile(values, 0.95), values[^1]);
        }

        public static double Ssim(byte[] a, byte[] b, int width, int height)
        {
            const int window = 8;
            const double c1 = 0.01 * 0.01 * 255 * 255;
            const double c2 = 0.03 * 0.03 * 255 * 255;
            double total = 0;
            int count = 0;
            for (int y = 0; y + window <= height; y += window)
            for (int x = 0; x + window <= width; x += window)
            {
                double ma = 0, mb = 0;
                for (int yy = 0; yy < window; yy++)
                for (int xx = 0; xx < window; xx++)
                {
                    int i = ((y + yy) * width + (x + xx)) * 4;
                    ma += Luma(a, i);
                    mb += Luma(b, i);
                }
                ma /= window * window;
                mb /= window * window;
                double va = 0, vb = 0, cov = 0;
                for (int yy = 0; yy < window; yy++)
                for (int xx = 0; xx < window; xx++)
                {
                    int i = ((y + yy) * width + (x + xx)) * 4;
                    double la = Luma(a, i) - ma;
                    double lb = Luma(b, i) - mb;
                    va += la * la;
                    vb += lb * lb;
                    cov += la * lb;
                }
                int cells = window * window - 1;
                va /= cells;
                vb /= cells;
                cov /= cells;
                total += ((2 * ma * mb + c1) * (2 * cov + c2)) / ((ma * ma + mb * mb + c1) * (va + vb + c2));
                count++;
            }
            return count == 0 ? double.NaN : total / count;
        }

        /// <summary>The mean absolute difference of the three 256-bin histograms.</summary>
        public static (double R, double G, double B) HistogramShift(
            byte[] a, byte[] b, int width, int height)
        {
            var ha = new int[256];
            var hb = new int[256];
            var hra = new int[256];
            var hrb = new int[256];
            var hba = new int[256];
            var hbb = new int[256];
            for (int i = 0; i < width * height * 4; i += 4)
            {
                ha[a[i + 2]]++;
                hb[b[i + 2]]++;
                hra[a[i + 1]]++;
                hrb[b[i + 1]]++;
                hba[a[i]]++;
                hbb[b[i]]++;
            }
            double dr = 0, dg = 0, db = 0;
            for (int i = 0; i < 256; i++)
            {
                dr += Math.Abs(ha[i] - hb[i]);
                dg += Math.Abs(hra[i] - hrb[i]);
                db += Math.Abs(hba[i] - hbb[i]);
            }
            double n = Math.Max(1, width * height);
            return (dr / (2 * n), dg / (2 * n), db / (2 * n));
        }

        public static (double CrushedBlacks, double ClippedHighlights) Tails(
            byte[] bgra, int width, int height)
        {
            int crushed = 0, clipped = 0;
            for (int i = 0; i < width * height * 4; i += 4)
            {
                int max = Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2]));
                int min = Math.Min(bgra[i], Math.Min(bgra[i + 1], bgra[i + 2]));
                if (max <= 2) crushed++;
                if (min >= 253) clipped++;
            }
            double n = width * height;
            return (crushed / n, clipped / n);
        }

        public static (double MeanDegrees, double ShareOver15) HueRotation(
            byte[] a, byte[] b, int width, int height)
        {
            double sum = 0;
            int chromatic = 0;
            int over = 0;
            for (int p = 0; p < width * height; p++)
            {
                int i = p * 4;
                Lab la = ToLab(a[i + 2], a[i + 1], a[i]);
                Lab lb = ToLab(b[i + 2], b[i + 1], b[i]);
                double ca = Math.Sqrt(la.A * la.A + la.B * la.B);
                double cb = Math.Sqrt(lb.A * lb.A + lb.B * lb.B);
                if (ca < 5 || cb < 5) continue;
                double ha = Math.Atan2(la.B, la.A) * 180.0 / Math.PI;
                double hb = Math.Atan2(lb.B, lb.A) * 180.0 / Math.PI;
                double d = Math.Abs(hb - ha);
                if (d > 180) d = 360 - d;
                sum += d;
                chromatic++;
                if (d > 15) over++;
            }
            return chromatic == 0 ? (0, 0) : (sum / chromatic, over / (double)chromatic);
        }

        private static double Luma(byte[] bgra, int i) =>
            0.2126 * bgra[i + 2] + 0.7152 * bgra[i + 1] + 0.0722 * bgra[i];

        private static double Quantile(double[] sorted, double q)
        {
            if (sorted.Length == 0) return 0;
            int index = (int)Math.Round(q * (sorted.Length - 1));
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }

        internal readonly record struct Lab(double L, double A, double B);

        internal static Lab ToLab(int r8, int g8, int b8)
        {
            double r = SrgbToLinear(r8 / 255.0);
            double g = SrgbToLinear(g8 / 255.0);
            double b = SrgbToLinear(b8 / 255.0);
            double x = (0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / 0.95047;
            double y = 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
            double z = (0.0193339 * r + 0.1191920 * g + 0.9503041 * b) / 1.08883;
            double fx = F(x), fy = F(y), fz = F(z);
            return new Lab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
        }

        private static double F(double t)
        {
            const double delta = 6.0 / 29.0;
            return t > delta * delta * delta ? Math.Cbrt(t) : t / (3 * delta * delta) + 4.0 / 29.0;
        }

        private static double SrgbToLinear(double c) =>
            c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

        internal static double DeltaE(Lab a, Lab b)
        {
            const double rad = Math.PI / 180.0;
            double c1 = Math.Sqrt(a.A * a.A + a.B * a.B);
            double c2 = Math.Sqrt(b.A * b.A + b.B * b.B);
            double cBar = (c1 + c2) / 2;
            double g = 0.5 * (1 - Math.Sqrt(Math.Pow(cBar, 7) / (Math.Pow(cBar, 7) + Math.Pow(25, 7))));
            double ap = (1 + g) * a.A;
            double bp = (1 + g) * b.A;
            double cp1 = Math.Sqrt(ap * ap + a.B * a.B);
            double cp2 = Math.Sqrt(bp * bp + b.B * b.B);
            double hp1 = cp1 == 0 ? 0 : Math.Atan2(a.B, ap) / rad;
            double hp2 = cp2 == 0 ? 0 : Math.Atan2(b.B, bp) / rad;
            if (hp1 < 0) hp1 += 360;
            if (hp2 < 0) hp2 += 360;

            double dL = b.L - a.L;
            double dC = cp2 - cp1;
            double dhp;
            if (cp1 * cp2 == 0) dhp = 0;
            else if (Math.Abs(hp2 - hp1) <= 180) dhp = hp2 - hp1;
            else if (hp2 - hp1 > 180) dhp = hp2 - hp1 - 360;
            else dhp = hp2 - hp1 + 360;
            double dH = 2 * Math.Sqrt(cp1 * cp2) * Math.Sin(dhp * rad / 2);

            double lBar = (a.L + b.L) / 2;
            double cpBar = (cp1 + cp2) / 2;
            double hpBar;
            if (cp1 * cp2 == 0) hpBar = hp1 + hp2;
            else if (Math.Abs(hp1 - hp2) <= 180) hpBar = (hp1 + hp2) / 2;
            else if (hp1 + hp2 < 360) hpBar = (hp1 + hp2 + 360) / 2;
            else hpBar = (hp1 + hp2 - 360) / 2;

            double t = 1 - 0.17 * Math.Cos((hpBar - 30) * rad)
                       + 0.24 * Math.Cos(2 * hpBar * rad)
                       + 0.32 * Math.Cos((3 * hpBar + 6) * rad)
                       - 0.20 * Math.Cos((4 * hpBar - 63) * rad);
            double dTheta = 30 * Math.Exp(-Math.Pow((hpBar - 275) / 25, 2));
            double rc = 2 * Math.Sqrt(Math.Pow(cpBar, 7) / (Math.Pow(cpBar, 7) + Math.Pow(25, 7)));
            double sl = 1 + 0.015 * Math.Pow(lBar - 50, 2) / Math.Sqrt(20 + Math.Pow(lBar - 50, 2));
            double sc = 1 + 0.045 * cpBar;
            double sh = 1 + 0.015 * cpBar * t;
            double rt = -Math.Sin(2 * dTheta * rad) * rc;
            return Math.Sqrt(
                Math.Pow(dL / sl, 2) + Math.Pow(dC / sc, 2) + Math.Pow(dH / sh, 2)
                + rt * (dC / sc) * (dH / sh));
        }
    }
}