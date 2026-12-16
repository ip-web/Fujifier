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
using System.Runtime.CompilerServices;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Perceptual OkLab / OkLCh color math powering Fujify's 8-band HSL Mixer,
    /// Point Color targeted refinements, and 3-way + Global Color Grading wheels.
    /// </summary>
    public static class OkLabColorMath
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WrapAngle(float a)
        {
            float r = (a + MathF.PI) % (2f * MathF.PI);
            if (r < 0f) r += 2f * MathF.PI;
            return r - MathF.PI;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Smoothstep(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / MathF.Max(1e-6f, e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void LinearSrgbToOklab(float r, float g, float b, out float L, out float a, out float bLab)
        {
            float l = 0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b;
            float m = 0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b;
            float s = 0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b;

            float l_ = MathF.Cbrt(MathF.Max(0f, l));
            float m_ = MathF.Cbrt(MathF.Max(0f, m));
            float s_ = MathF.Cbrt(MathF.Max(0f, s));

            L = 0.2104542553f * l_ + 0.7936177850f * m_ - 0.0040720468f * s_;
            a = 1.9779984951f * l_ - 2.4285922050f * m_ + 0.4505937099f * s_;
            bLab = 0.0259040371f * l_ + 0.7827717662f * m_ - 0.8086757660f * s_;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void OklabToLinearSrgb(float L, float a, float bLab, out float r, out float g, out float b)
        {
            float l_ = L + 0.3963377774f * a + 0.2158037573f * bLab;
            float m_ = L - 0.1055613458f * a - 0.0638541728f * bLab;
            float s_ = L - 0.0894841775f * a - 1.2914855480f * bLab;

            float l = l_ * l_ * l_;
            float m = m_ * m_ * m_;
            float s = s_ * s_ * s_;

            r = MathF.Max(0f, +4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s);
            g = MathF.Max(0f, -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s);
            b = MathF.Max(0f, -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
        }

        public static void HsvToSrgb(float hueDeg, float sat, float val, out float r, out float g, out float b)
        {
            float h = ((hueDeg % 360f) + 360f) % 360f;
            float c = val * sat;
            float x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
            float m = val - c;
            float rp, gp, bp;
            if (h < 60f) (rp, gp, bp) = (c, x, 0f);
            else if (h < 120f) (rp, gp, bp) = (x, c, 0f);
            else if (h < 180f) (rp, gp, bp) = (0f, c, x);
            else if (h < 240f) (rp, gp, bp) = (0f, x, c);
            else if (h < 300f) (rp, gp, bp) = (x, 0f, c);
            else (rp, gp, bp) = (c, 0f, x);
            r = rp + m;
            g = gp + m;
            b = bp + m;
        }

        public static float SrgbHueDegToOklchHueRad(float deg)
        {
            HsvToSrgb(deg, 1f, 1f, out float sr, out float sg, out float sb);
            float lr = FLog2ColorPipeline.SrgbToLinearChannel(sr);
            float lg = FLog2ColorPipeline.SrgbToLinearChannel(sg);
            float lb = FLog2ColorPipeline.SrgbToLinearChannel(sb);
            LinearSrgbToOklab(lr, lg, lb, out _, out float a, out float bLab);
            return MathF.Atan2(bLab, a);
        }

        public static PointColorTarget SampleSrgbToPointColorTarget(float sr, float sg, float sb)
        {
            float lr = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sr, 0f, 1f));
            float lg = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sg, 0f, 1f));
            float lb = FLog2ColorPipeline.SrgbToLinearChannel(Math.Clamp(sb, 0f, 1f));
            LinearSrgbToOklab(lr, lg, lb, out float L, out float a, out float bLab);
            float C = MathF.Sqrt(a * a + bLab * bLab);
            float hueDeg = MathF.Atan2(bLab, a) * (180f / MathF.PI);

            byte rb = (byte)Math.Clamp((int)MathF.Round(sr * 255f), 0, 255);
            byte gb = (byte)Math.Clamp((int)MathF.Round(sg * 255f), 0, 255);
            byte bb = (byte)Math.Clamp((int)MathF.Round(sb * 255f), 0, 255);

            return new PointColorTarget
            {
                Lum = L,
                Chroma = C,
                HueDeg = hueDeg,
                SwatchHex = $"#{rb:X2}{gb:X2}{bb:X2}"
            };
        }

        public readonly struct CompiledPointTarget
        {
            public readonly float L, C, HRad;
            public readonly float Dh, Sat, Dl, Var;
            public readonly float Wh, Wc, Wl;

            public CompiledPointTarget(PointColorTarget t)
            {
                float k = MathF.Max(0.05f, Math.Clamp(t.Range, 0f, 100f) / 50f);
                L = t.Lum;
                C = MathF.Max(0f, t.Chroma);
                HRad = t.HueDeg * (MathF.PI / 180f);
                Dh = Math.Clamp(t.HueShift, -100f, 100f) / 100f * 0.50f;
                Sat = Math.Clamp(t.SatShift, -100f, 100f) / 100f;
                Dl = Math.Clamp(t.LumShift, -100f, 100f) / 100f * 0.20f;
                Var = Math.Clamp(t.Variance, -100f, 100f) / 100f * 0.80f;
                Wh = (0.10f + 0.60f * (Math.Clamp(t.HueRange, 0f, 100f) / 100f)) * k;
                Wc = (0.02f + 0.12f * (Math.Clamp(t.SatRange, 0f, 100f) / 100f)) * k;
                Wl = (0.05f + 0.40f * (Math.Clamp(t.LumRange, 0f, 100f) / 100f)) * k;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public float ComputeWeight(float l, float c, float h)
            {
                float wh = C < 0.02f
                    ? 1f
                    : (1f - Smoothstep(0.5f * Wh, Wh, MathF.Abs(WrapAngle(h - HRad)))) * Smoothstep(0.005f, 0.025f, c);
                if (wh <= 0f) return 0f;
                float wc = 1f - Smoothstep(0.5f * Wc, Wc, MathF.Abs(c - C));
                float wl = 1f - Smoothstep(0.5f * Wl, Wl, MathF.Abs(l - L));
                return wh * wc * wl;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Apply(ref float l, ref float c, ref float h)
            {
                float w = ComputeWeight(l, c, h);
                if (w <= 0f) return;
                h += w * (Var * WrapAngle(h - HRad) + Dh);
                c += w * Var * (c - C);
                c = MathF.Max(0f, c * (1f + w * Sat));
                l += w * (Var * (l - L) + Dl);
            }
        }

    }
}
