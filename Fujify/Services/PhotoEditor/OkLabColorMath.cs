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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Perceptual OkLab / OkLCh color math powering Fujify's 8-band HSL Mixer,
    /// Point Color targeted refinements, and 3-way + Global Color Grading wheels.
    /// </summary>
    public static class OkLabColorMath
    {
        private static readonly float[] MixerHueDegs = [0f, 30f, 60f, 120f, 180f, 225f, 270f, 315f];
        public static readonly float[] MixerOklchHues = BuildMixerOklchHues();
        private const int TrigLutSize = 1024;
        private static readonly float[] SinTable = BuildSinTable();

        private static float[] BuildSinTable()
        {
            var tbl = new float[TrigLutSize + 1];
            for (int i = 0; i <= TrigLutSize; i++)
            {
                tbl[i] = MathF.Sin(i * (2f * MathF.PI / TrigLutSize));
            }
            return tbl;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float FastCbrt(float x)
        {
            if (!(x > 1e-30f)) return 0f;
            int bits = BitConverter.SingleToInt32Bits(x);
            bits = bits / 3 + 0x2A517D47;
            float y = BitConverter.Int32BitsToSingle(bits);
            y = y * (2f / 3f) + x / (3f * y * y);
            y = y * (2f / 3f) + x / (3f * y * y);
            return y;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void FastSinCos(float rad, out float sin, out float cos)
        {
            const float invTwoPi = 1f / (2f * MathF.PI);
            float t = rad * invTwoPi;
            t -= MathF.Floor(t);
            float posS = t * TrigLutSize;
            int is0 = (int)posS;
            float fs = posS - is0;
            sin = SinTable[is0] + fs * (SinTable[is0 + 1] - SinTable[is0]);

            int ic0 = (is0 + (TrigLutSize >> 2)) & (TrigLutSize - 1);
            cos = SinTable[ic0] + fs * (SinTable[ic0 + 1] - SinTable[ic0]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float FastAtan2(float y, float x)
        {
            float ax = MathF.Abs(x);
            float ay = MathF.Abs(y);
            float mx = MathF.Max(ax, ay);
            if (mx <= 1e-12f) return 0f;
            float a = MathF.Min(ax, ay) / mx;
            float s = a * a;
            float r = ((-0.0464964749f * s + 0.15931422f) * s - 0.327622764f) * s * a + a;
            if (ay > ax) r = 1.57079637f - r;
            if (x < 0f) r = 3.14159274f - r;
            return y < 0f ? -r : r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void FastLinearSrgbToOklab(float r, float g, float b, out float L, out float a, out float bLab)
        {
            float l = 0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b;
            float m = 0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b;
            float s = 0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b;

            float l_ = FastCbrt(l);
            float m_ = FastCbrt(m);
            float s_ = FastCbrt(s);

            L = 0.2104542553f * l_ + 0.7936177850f * m_ - 0.0040720468f * s_;
            a = 1.9779984951f * l_ - 2.4285922050f * m_ + 0.4505937099f * s_;
            bLab = 0.0259040371f * l_ + 0.7827717662f * m_ - 0.8086757660f * s_;
        }

        private static float[] BuildMixerOklchHues()
        {
            var hues = new float[8];
            for (int i = 0; i < 8; i++)
            {
                hues[i] = SrgbHueDegToOklchHueRad(MixerHueDegs[i]);
            }
            return hues;
        }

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

        public readonly struct CompiledGradingWheel
        {
            public readonly float A, B, Lum;

            public CompiledGradingWheel(GradingWheel w)
            {
                float h = SrgbHueDegToOklchHueRad(w.Hue);
                float s = Math.Clamp(w.Saturation, 0f, 100f) / 100f * 0.095f;
                A = s * MathF.Cos(h);
                B = s * MathF.Sin(h);
                Lum = Math.Clamp(w.Luminance, -100f, 100f) / 100f * 0.12f;
            }
        }

        public sealed class CompiledColorStage
        {
            internal const int MixerLutSize = 2048;
            public readonly bool HasMixer;
            public readonly float[] MixerHue = new float[8];
            public readonly float[] MixerSat = new float[8];
            public readonly float[] MixerLum = new float[8];
            private readonly float[]? _mixerDhLut;
            private readonly float[]? _mixerDsLut;
            private readonly float[]? _mixerDlLut;

            public readonly CompiledPointTarget[] Points;
            public readonly CompiledPointTarget? VisualizeTarget;

            public readonly bool HasGrading;
            public readonly bool ConvertToGrayscale;
            private readonly float[]? _bwLumLut;
            public readonly CompiledGradingWheel GradeShadows;
            public readonly CompiledGradingWheel GradeMidtones;
            public readonly CompiledGradingWheel GradeHighlights;
            public readonly CompiledGradingWheel GradeGlobal;
            public readonly float GradeBlending;
            public readonly float GradeBalance;

            public bool IsActive => HasMixer || Points.Length > 0 || HasGrading || ConvertToGrayscale || VisualizeTarget.HasValue;

            internal void SampleMixerLut(int idx, out float dh, out float ds, out float dl)
            {
                if (_mixerDhLut == null || _mixerDsLut == null || _mixerDlLut == null)
                {
                    dh = ds = dl = 0f;
                    return;
                }
                int c = Math.Clamp(idx, 0, MixerLutSize);
                dh = _mixerDhLut[c];
                ds = _mixerDsLut[c];
                dl = _mixerDlLut[c];
            }

            public CompiledColorStage(RawEditParameters p, PointColorTarget? visualizeTarget = null, bool buildMixerLut = true)
            {
                HasMixer = !p.ColorMixer.IsNeutral;
                if (HasMixer && buildMixerLut)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        var band = p.ColorMixer.GetBand(i);
                        MixerHue[i] = Math.Clamp(band.Hue, -100f, 100f) / 100f * 0.50f;
                        MixerSat[i] = Math.Clamp(band.Saturation, -100f, 100f) / 100f;
                        MixerLum[i] = Math.Clamp(band.Luminance, -100f, 100f) / 100f * 0.18f;
                    }
                    _mixerDhLut = new float[MixerLutSize + 1];
                    _mixerDsLut = new float[MixerLutSize + 1];
                    _mixerDlLut = new float[MixerLutSize + 1];
                    for (int k = 0; k <= MixerLutSize; k++)
                    {
                        float h = -MathF.PI + (k / (float)MixerLutSize) * (2f * MathF.PI);
                        ComputeMixerWeightsExact(h, out _mixerDhLut[k], out _mixerDsLut[k], out _mixerDlLut[k]);
                    }
                }

                var pts = new List<CompiledPointTarget>(Math.Min(8, p.PointColors.Count));
                for (int i = 0; i < p.PointColors.Count && pts.Count < 8; i++)
                {
                    if (!p.PointColors[i].IsNeutral)
                    {
                        pts.Add(new CompiledPointTarget(p.PointColors[i]));
                    }
                }
                Points = pts.ToArray();
                VisualizeTarget = visualizeTarget != null ? new CompiledPointTarget(visualizeTarget) : null;

                HasGrading = !p.ColorGrading.IsNeutral;
                if (HasGrading)
                {
                    GradeShadows = new CompiledGradingWheel(p.ColorGrading.Shadows);
                    GradeMidtones = new CompiledGradingWheel(p.ColorGrading.Midtones);
                    GradeHighlights = new CompiledGradingWheel(p.ColorGrading.Highlights);
                    GradeGlobal = new CompiledGradingWheel(p.ColorGrading.Global);
                    GradeBlending = Math.Clamp(p.ColorGrading.Blending, 0f, 100f) / 100f;
                    GradeBalance = Math.Clamp(p.ColorGrading.Balance, -100f, 100f) / 100f;
                }

                ConvertToGrayscale = p.ConvertToGrayscale;
                if (ConvertToGrayscale && buildMixerLut && !p.GrayscaleMix.IsNeutral)
                {
                    float[] bwBands =
                    [
                        Math.Clamp(p.GrayscaleMix.Red, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Orange, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Yellow, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Green, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Aqua, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Blue, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Purple, -100f, 100f) / 100f * 0.28f,
                        Math.Clamp(p.GrayscaleMix.Magenta, -100f, 100f) / 100f * 0.28f
                    ];
                    _bwLumLut = new float[MixerLutSize + 1];
                    const float twoPi = 2f * MathF.PI;
                    for (int k = 0; k <= MixerLutSize; k++)
                    {
                        float h = -MathF.PI + (k / (float)MixerLutSize) * twoPi;
                        for (int i = 0; i < 8; i++)
                        {
                            float a = MixerOklchHues[i];
                            float b = MixerOklchHues[(i + 1) & 7];
                            float span = WrapAngle(b - a);
                            if (span < 0f) span += twoPi;
                            float d = WrapAngle(h - a);
                            if (d < 0f) d += twoPi;
                            if (d <= span)
                            {
                                float t = span > 1e-5f ? d / span : 0f;
                                float s = 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
                                int next = (i + 1) & 7;
                                _bwLumLut[k] = (1f - s) * bwBands[i] + s * bwBands[next];
                                break;
                            }
                        }
                    }
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ApplyDisplaySrgbPixel(ref float r, ref float g, ref float b)
            {
                float lr = FLog2ColorPipeline.SrgbToLinearChannel(r);
                float lg = FLog2ColorPipeline.SrgbToLinearChannel(g);
                float lb = FLog2ColorPipeline.SrgbToLinearChannel(b);
                FastLinearSrgbToOklab(lr, lg, lb, out float L, out float a, out float bLab);

                if (HasMixer || Points.Length > 0 || ConvertToGrayscale || VisualizeTarget.HasValue)
                {
                    float C = MathF.Sqrt(a * a + bLab * bLab);
                    float h = C > 1e-6f ? FastAtan2(bLab, a) : 0f;

                    if (HasMixer && C > 1e-5f && _mixerDhLut != null && _mixerDsLut != null && _mixerDlLut != null)
                    {
                        float pos = Math.Clamp((h + MathF.PI) * (MixerLutSize / (2f * MathF.PI)), 0f, MixerLutSize);
                        int hi = (int)pos;
                        if (hi >= MixerLutSize) hi = MixerLutSize - 1;
                        float hf = pos - hi;
                        float dh = _mixerDhLut[hi] + hf * (_mixerDhLut[hi + 1] - _mixerDhLut[hi]);
                        float ds = _mixerDsLut[hi] + hf * (_mixerDsLut[hi + 1] - _mixerDsLut[hi]);
                        float dl = _mixerDlLut[hi] + hf * (_mixerDlLut[hi + 1] - _mixerDlLut[hi]);
                        float chromaW = MathF.Min(1f, C / 0.12f);
                        h += dh * chromaW;
                        C = MathF.Max(0f, C * (1f + ds));
                        L = Math.Clamp(L + dl * chromaW * MathF.Sqrt(MathF.Max(0.05f, L)), 0f, 1.2f);
                    }

                    for (int i = 0; i < Points.Length; i++)
                    {
                        Points[i].Apply(ref L, ref C, ref h);
                    }

                    if (ConvertToGrayscale)
                    {
                        if (_bwLumLut != null && C > 1e-5f)
                        {
                            float pos = Math.Clamp((h + MathF.PI) * (MixerLutSize / (2f * MathF.PI)), 0f, MixerLutSize);
                            int hi = (int)pos;
                            if (hi >= MixerLutSize) hi = MixerLutSize - 1;
                            float hf = pos - hi;
                            float dlBw = _bwLumLut[hi] + hf * (_bwLumLut[hi + 1] - _bwLumLut[hi]);
                            float chromaW = MathF.Min(1f, C / 0.12f);
                            L = Math.Clamp(L + dlBw * chromaW * MathF.Sqrt(MathF.Max(0.05f, L)), 0f, 1.2f);
                        }
                        a = 0f;
                        bLab = 0f;
                    }
                    else
                    {
                        if (VisualizeTarget.HasValue)
                        {
                            float visW = VisualizeTarget.Value.ComputeWeight(L, C, h);
                            C *= visW;
                        }

                        FastSinCos(h, out float sinH, out float cosH);
                        a = C * cosH;
                        bLab = C * sinH;
                    }
                }

                if (HasGrading)
                {
                    float m = 0.5f - GradeBalance * 0.25f;
                    float width = 0.15f + GradeBlending * 0.50f;
                    float ws = 1f - Smoothstep(m - width, m + width * 0.25f, L);
                    float wh = Smoothstep(m - width * 0.25f, m + width, L);
                    float wm = MathF.Max(0f, 1f - ws - wh);

                    L += GradeShadows.Lum * ws + GradeMidtones.Lum * wm + GradeHighlights.Lum * wh + GradeGlobal.Lum;
                    a += GradeShadows.A * ws + GradeMidtones.A * wm + GradeHighlights.A * wh + GradeGlobal.A;
                    bLab += GradeShadows.B * ws + GradeMidtones.B * wm + GradeHighlights.B * wh + GradeGlobal.B;
                }

                OklabToLinearSrgb(L, a, bLab, out lr, out lg, out lb);
                r = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lr, 0f, 1f));
                g = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lg, 0f, 1f));
                b = FLog2ColorPipeline.LinearToSrgbChannel(Math.Clamp(lb, 0f, 1f));
            }

            private void ComputeMixerWeightsExact(float h, out float dh, out float ds, out float dl)
            {
                const float twoPi = 2f * MathF.PI;
                for (int i = 0; i < 8; i++)
                {
                    float a = MixerOklchHues[i];
                    float b = MixerOklchHues[(i + 1) & 7];
                    float span = WrapAngle(b - a);
                    if (span < 0f) span += twoPi;
                    float d = WrapAngle(h - a);
                    if (d < 0f) d += twoPi;
                    if (d <= span)
                    {
                        float t = span > 1e-5f ? d / span : 0f;
                        float s = 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
                        float w0 = 1f - s;
                        float w1 = s;
                        int next = (i + 1) & 7;
                        dh = w0 * MixerHue[i] + w1 * MixerHue[next];
                        ds = w0 * MixerSat[i] + w1 * MixerSat[next];
                        dl = w0 * MixerLum[i] + w1 * MixerLum[next];
                        return;
                    }
                }
                dh = ds = dl = 0f;
            }
        }
    }
}
