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
using System.Text.Json.Serialization;

namespace Fujify.Services.PhotoEditor
{
    public enum MaskComponentType
    {
        Brush,
        LinearGradient,
        RadialGradient,
        LuminanceRange,
        ColorRange,
        Subject,
        Sky,
        Background,
        ObjectSelection
    }

    public enum MaskOverlayStyle
    {
        Tint,
        TintOnBw,
        MaskOnWhiteBlack
    }

    public enum MaskBooleanOp
    {
        Add,
        Subtract,
        Intersect
    }

    public record struct MaskStrokePoint(float X, float Y);

    public sealed class MaskBrushStroke
    {
        public float RadiusNorm { get; set; } = 0.045f; // fraction of min(width, height)
        public float Feather { get; set; } = 60f; // 0..100
        public float Flow { get; set; } = 100f; // 1..100
        public float Density { get; set; } = 100f; // 1..100
        public bool IsEraser { get; set; }
        public bool AutoMask { get; set; }
        public List<MaskStrokePoint> Points { get; set; } = new();
        public List<float> Pressures { get; set; } = new();

        [JsonIgnore]
        internal float BoundsMinX { get; private set; }
        [JsonIgnore]
        internal float BoundsMinY { get; private set; }
        [JsonIgnore]
        internal float BoundsMaxX { get; private set; }
        [JsonIgnore]
        internal float BoundsMaxY { get; private set; }
        [JsonIgnore]
        private int _boundsPointCount = -1;

        public MaskBrushStroke Clone() => new()
        {
            RadiusNorm = RadiusNorm,
            Feather = Feather,
            Flow = Flow,
            Density = Density,
            IsEraser = IsEraser,
            AutoMask = AutoMask,
            Points = new List<MaskStrokePoint>(Points),
            Pressures = new List<float>(Pressures)
        };

        internal void EnsureBounds(float invScaleX, float invScaleY)
        {
            if (_boundsPointCount == Points.Count || Points.Count == 0)
            {
                return;
            }

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < Points.Count; i++)
            {
                var pt = Points[i];
                if (pt.X < minX) minX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y > maxY) maxY = pt.Y;
            }

            float padX = RadiusNorm * invScaleX + 0.002f;
            float padY = RadiusNorm * invScaleY + 0.002f;
            BoundsMinX = minX - padX;
            BoundsMinY = minY - padY;
            BoundsMaxX = maxX + padX;
            BoundsMaxY = maxY + padY;
            _boundsPointCount = Points.Count;
        }
    }

    public sealed class MaskComponent
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public MaskComponentType Type { get; set; } = MaskComponentType.LinearGradient;
        public MaskBooleanOp Operation { get; set; } = MaskBooleanOp.Add;
        public bool IsInverted { get; set; }
        public bool IsEnabled { get; set; } = true;

        // Linear Gradient (normalized uncropped oriented coords 0..1: Start=100%, End=0%)
        public float StartX { get; set; } = 0.5f;
        public float StartY { get; set; } = 0.0f;
        public float EndX { get; set; } = 0.5f;
        public float EndY { get; set; } = 0.55f;

        // Radial Gradient (normalized 0..1 center & semi-axes)
        public float CenterX { get; set; } = 0.5f;
        public float CenterY { get; set; } = 0.5f;
        public float RadiusX { get; set; } = 0.28f;
        public float RadiusY { get; set; } = 0.24f;
        public float AngleDeg { get; set; } = 0f;
        public float Feather { get; set; } = 55f; // 0..100

        // Luminance Range (display luma 0..1)
        public float MinLuma { get; set; } = 0.45f;
        public float MaxLuma { get; set; } = 1.0f;
        public float LumaSmoothness { get; set; } = 0.18f;

        // Color Range (hue 0..1, circular distance tolerance)
        public float TargetHue { get; set; } = 0.58f;
        public float HueRange { get; set; } = 0.12f;
        public float MinSaturation { get; set; } = 0.12f;
        public float ColorSmoothness { get; set; } = 0.08f;

        // Brush strokes
        public List<MaskBrushStroke> Strokes { get; set; } = new();

        // AI / Object Selection hints & edge polish (-100..100)
        public List<MaskStrokePoint> ObjectHints { get; set; } = new();
        public float ObjectEdge { get; set; }

        public MaskComponent Clone()
        {
            var copy = (MaskComponent)MemberwiseClone();
            copy.Strokes = Strokes.Select(s => s.Clone()).ToList();
            copy.ObjectHints = new List<MaskStrokePoint>(ObjectHints);
            return copy;
        }
    }

    public sealed class MaskAdjustments
    {
        public float ExposureEv { get; set; } // -4..+4
        public float Contrast { get; set; } // -100..100
        public float Highlights { get; set; } // -100..100
        public float Shadows { get; set; } // -100..100
        public float Whites { get; set; } // -100..100
        public float Blacks { get; set; } // -100..100
        public float TemperatureShift { get; set; } // -100..100
        public float TintShift { get; set; } // -100..100
        public float Saturation { get; set; } // -100..100
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public float Vibrance { get; set; } // -100..100
        public float HueShiftDeg { get; set; } // -180..180
        public float Clarity { get; set; } // -100..100
        public float Dehaze { get; set; } // -100..100
        public float Sharpness { get; set; } // 0..100
        public float NoiseReduction { get; set; } // 0..100
        public float Texture { get; set; } // -100..100
        public float Moire { get; set; } // 0..100
        public float Defringe { get; set; } // 0..100
        public float ColorHue { get; set; } // 0..360
        public float ColorSat { get; set; } // 0..100
        public float Amount { get; set; } = 100f; // 0..200
        public float LensBlur { get; set; } // 0..100
        public bool LensBlurOutside { get; set; }
        public float LensBlurBoost { get; set; } // 0..100
        public float LensBlurTransition { get; set; } = 50f; // 0..100

        [JsonIgnore]
        public bool HasModifications =>
            MathF.Abs(ExposureEv) > 0.005f ||
            MathF.Abs(Contrast) > 0.05f ||
            MathF.Abs(Highlights) > 0.05f ||
            MathF.Abs(Shadows) > 0.05f ||
            MathF.Abs(Whites) > 0.05f ||
            MathF.Abs(Blacks) > 0.05f ||
            MathF.Abs(TemperatureShift) > 0.05f ||
            MathF.Abs(TintShift) > 0.05f ||
            MathF.Abs(Saturation) > 0.05f ||
            MathF.Abs(Vibrance) > 0.05f ||
            MathF.Abs(HueShiftDeg) > 0.1f ||
            MathF.Abs(Clarity) > 0.1f ||
            MathF.Abs(Texture) > 0.1f ||
            MathF.Abs(Dehaze) > 0.1f ||
            Sharpness > 0.1f ||
            NoiseReduction > 0.1f ||
            Moire > 0.1f ||
            Defringe > 0.1f ||
            ColorSat > 0.1f ||
            LensBlur > 0.1f;

        public MaskAdjustments Clone() => (MaskAdjustments)MemberwiseClone();

        public void Reset()
        {
            ExposureEv = 0f;
            Contrast = 0f;
            Highlights = 0f;
            Shadows = 0f;
            Whites = 0f;
            Blacks = 0f;
            TemperatureShift = 0f;
            TintShift = 0f;
            Saturation = 0f;
            Vibrance = 0f;
            HueShiftDeg = 0f;
            Clarity = 0f;
            Texture = 0f;
            Dehaze = 0f;
            Sharpness = 0f;
            NoiseReduction = 0f;
            Moire = 0f;
            Defringe = 0f;
            ColorHue = 0f;
            ColorSat = 0f;
            Amount = 100f;
            LensBlur = 0f;
            LensBlurOutside = false;
            LensBlurBoost = 0f;
            LensBlurTransition = 50f;
        }
    }

    public sealed class ImageMask
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "Mask 1";
        public bool IsEnabled { get; set; } = true;
        public bool IsInverted { get; set; }
        public float Opacity { get; set; } = 100f; // 0..100
        public float RefineEdges { get; set; } = 0f; // 0..100 guided-filter edge snapping
        public List<MaskComponent> Components { get; set; } = new();
        public MaskAdjustments Adjustments { get; set; } = new();

        public ImageMask Clone() => new()
        {
            Id = Id,
            Name = Name,
            IsEnabled = IsEnabled,
            IsInverted = IsInverted,
            Opacity = Opacity,
            RefineEdges = RefineEdges,
            Components = Components.Select(c => c.Clone()).ToList(),
            Adjustments = Adjustments.Clone()
        };
    }

    public sealed class MaskEffectPreset
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public MaskAdjustments Adjustments { get; set; } = new();

        public static IReadOnlyList<MaskEffectPreset> BuiltIns { get; } = new[]
        {
            new MaskEffectPreset
            {
                Id = "preset_skin_soften",
                Name = "Soft Portrait Skin",
                Adjustments = new MaskAdjustments { Texture = -40f, Clarity = -20f, Highlights = -12f, NoiseReduction = 25f, TemperatureShift = 6f }
            },
            new MaskEffectPreset
            {
                Id = "preset_sky_dramatic",
                Name = "Dramatic Sky",
                Adjustments = new MaskAdjustments { ExposureEv = -0.55f, Contrast = 18f, Highlights = -35f, Dehaze = 24f, Saturation = 15f }
            },
            new MaskEffectPreset
            {
                Id = "preset_subject_pop",
                Name = "Subject Crisp Pop",
                Adjustments = new MaskAdjustments { ExposureEv = 0.25f, Contrast = 14f, Texture = 22f, Clarity = 18f, Sharpness = 28f }
            },
            new MaskEffectPreset
            {
                Id = "preset_eyes_teeth",
                Name = "Iris & Teeth Brighten",
                Adjustments = new MaskAdjustments { ExposureEv = 0.35f, Whites = 15f, Clarity = 15f, Sharpness = 22f }
            },
            new MaskEffectPreset
            {
                Id = "preset_warm_sun",
                Name = "Golden Warmth",
                Adjustments = new MaskAdjustments { TemperatureShift = 28f, ExposureEv = 0.30f, Highlights = 12f, Dehaze = -12f, Saturation = 10f }
            }
        };
    }

    /// <summary>
    /// Fast, resolution-independent evaluator for Lightroom-style non-destructive masks.
    /// Operates in normalized oriented pre-crop coordinates [0..1] x [0..1].
    /// </summary>
    public static class MaskEvaluator
    {
        public static void PrepareForRender(IReadOnlyList<ImageMask> masks, int canvasW, int canvasH)
        {
            float scaleX = canvasW >= canvasH ? (float)canvasW / Math.Max(1, canvasH) : 1f;
            float scaleY = canvasH > canvasW ? (float)canvasH / Math.Max(1, canvasW) : 1f;
            float invScaleX = 1f / scaleX;
            float invScaleY = 1f / scaleY;

            for (int m = 0; m < masks.Count; m++)
            {
                var comps = masks[m].Components;
                for (int c = 0; c < comps.Count; c++)
                {
                    var comp = comps[c];
                    if (comp.Type != MaskComponentType.Brush) continue;
                    for (int s = 0; s < comp.Strokes.Count; s++)
                    {
                        comp.Strokes[s].EnsureBounds(invScaleX, invScaleY);
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateMask(
            ImageMask mask,
            float nx,
            float ny,
            float r,
            float g,
            float b,
            float lum,
            float aspectScaleX,
            float aspectScaleY)
        {
            if (!mask.IsEnabled || mask.Opacity <= 0.1f || mask.Components.Count == 0)
            {
                return 0f;
            }

            float acc = 0f;
            bool hasInitial = false;
            var comps = mask.Components;

            for (int i = 0; i < comps.Count; i++)
            {
                var comp = comps[i];
                if (!comp.IsEnabled) continue;

                float val = EvaluateComponent(comp, nx, ny, r, g, b, lum, aspectScaleX, aspectScaleY);
                if (comp.IsInverted)
                {
                    val = 1f - val;
                }

                if (!hasInitial)
                {
                    acc = comp.Operation == MaskBooleanOp.Add ? val : 0f;
                    hasInitial = true;
                    continue;
                }

                switch (comp.Operation)
                {
                    case MaskBooleanOp.Add:
                        acc = MathF.Max(acc, val);
                        break;
                    case MaskBooleanOp.Subtract:
                        acc *= (1f - val);
                        break;
                    case MaskBooleanOp.Intersect:
                        acc *= val;
                        break;
                }
            }

            if (!hasInitial) return 0f;
            if (mask.IsInverted)
            {
                acc = 1f - acc;
            }

            return Math.Clamp(acc * (mask.Opacity / 100f), 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateComponent(
            MaskComponent comp,
            float nx,
            float ny,
            float r,
            float g,
            float b,
            float lum,
            float aspectScaleX,
            float aspectScaleY)
        {
            return comp.Type switch
            {
                MaskComponentType.LinearGradient => EvaluateLinearGradient(comp, nx, ny),
                MaskComponentType.RadialGradient => EvaluateRadialGradient(comp, nx, ny),
                MaskComponentType.Brush => EvaluateBrush(comp, nx, ny, aspectScaleX, aspectScaleY),
                MaskComponentType.LuminanceRange => EvaluateLuminanceRange(comp, lum),
                MaskComponentType.ColorRange => EvaluateColorRange(comp, r, g, b),
                _ => 0f
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateLinearGradient(MaskComponent comp, float nx, float ny)
        {
            float vx = comp.EndX - comp.StartX;
            float vy = comp.EndY - comp.StartY;
            float lenSq = vx * vx + vy * vy;
            if (lenSq < 1e-8f)
            {
                return ny <= comp.StartY ? 1f : 0f;
            }

            float t = ((nx - comp.StartX) * vx + (ny - comp.StartY) * vy) / lenSq;
            if (t <= 0f) return 1f;
            if (t >= 1f) return 0f;
            // Trig-free cubic smooth ramp from 1 (Start) to 0 (End)
            float u = 1f - t;
            return u * u * (3f - 2f * u);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateRadialGradient(MaskComponent comp, float nx, float ny)
        {
            float rx = MathF.Max(0.01f, comp.RadiusX);
            float ry = MathF.Max(0.01f, comp.RadiusY);
            float dx = nx - comp.CenterX;
            float dy = ny - comp.CenterY;

            float rad = comp.AngleDeg * (MathF.PI / 180f);
            float cos = MathF.Cos(rad);
            float sin = MathF.Sin(rad);
            float lx = (dx * cos + dy * sin) / rx;
            float ly = (-dx * sin + dy * cos) / ry;

            float distSq = lx * lx + ly * ly;
            if (distSq >= 1f) return 0f;

            float feather = Math.Clamp(comp.Feather / 100f, 0.01f, 1f);
            float inner = 1f - feather;
            if (distSq <= inner * inner) return 1f;

            float dist = MathF.Sqrt(distSq);
            float u = 1f - (dist - inner) / feather;
            return u * u * (3f - 2f * u);
        }

        public static float EvaluateBrush(MaskComponent comp, float nx, float ny, float aspectScaleX, float aspectScaleY)
        {
            var strokes = comp.Strokes;
            if (strokes.Count == 0) return 0f;

            float cov = 0f;
            for (int s = 0; s < strokes.Count; s++)
            {
                var stroke = strokes[s];
                var pts = stroke.Points;
                if (pts.Count == 0) continue;

                if (nx < stroke.BoundsMinX || nx > stroke.BoundsMaxX ||
                    ny < stroke.BoundsMinY || ny > stroke.BoundsMaxY)
                {
                    continue;
                }

                float radius = MathF.Max(0.002f, stroke.RadiusNorm);
                float rSqLimit = radius * radius;
                float minDistSq = float.MaxValue;

                if (pts.Count == 1)
                {
                    float dx = (nx - pts[0].X) * aspectScaleX;
                    float dy = (ny - pts[0].Y) * aspectScaleY;
                    minDistSq = dx * dx + dy * dy;
                }
                else
                {
                    for (int i = 0; i < pts.Count - 1; i++)
                    {
                        float ax = pts[i].X;
                        float ay = pts[i].Y;
                        float bx = pts[i + 1].X;
                        float by = pts[i + 1].Y;

                        float abx = (bx - ax) * aspectScaleX;
                        float aby = (by - ay) * aspectScaleY;
                        float apx = (nx - ax) * aspectScaleX;
                        float apy = (ny - ay) * aspectScaleY;

                        float lenSq = abx * abx + aby * aby;
                        float t = lenSq > 1e-10f ? Math.Clamp((apx * abx + apy * aby) / lenSq, 0f, 1f) : 0f;
                        float cx = apx - abx * t;
                        float cy = apy - aby * t;
                        float dSq = cx * cx + cy * cy;
                        if (dSq < minDistSq) minDistSq = dSq;
                    }
                }

                if (minDistSq >= rSqLimit) continue;

                float feather = Math.Clamp(stroke.Feather / 100f, 0.02f, 1f);
                float inner = 1f - feather;
                float innerR = radius * inner;
                float w;
                if (minDistSq <= innerR * innerR)
                {
                    w = 1f;
                }
                else
                {
                    float distNorm = MathF.Sqrt(minDistSq) / radius;
                    float u = 1f - (distNorm - inner) / feather;
                    w = u * u * (3f - 2f * u);
                }

                w *= Math.Clamp(stroke.Flow / 100f, 0.01f, 1f);

                if (stroke.IsEraser)
                {
                    cov *= (1f - w);
                }
                else
                {
                    cov = MathF.Max(cov, w);
                }
            }

            return Math.Clamp(cov, 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateLuminanceRange(MaskComponent comp, float lum)
        {
            float lo = MathF.Min(comp.MinLuma, comp.MaxLuma);
            float hi = MathF.Max(comp.MinLuma, comp.MaxLuma);
            float sm = MathF.Max(0.01f, comp.LumaSmoothness);

            if (lum >= lo && lum <= hi) return 1f;
            if (lum < lo)
            {
                float edge = lo - sm;
                if (lum <= edge) return 0f;
                float t = (lum - edge) / sm;
                return t * t * (3f - 2f * t);
            }
            else
            {
                float edge = hi + sm;
                if (lum >= edge) return 0f;
                float t = (edge - lum) / sm;
                return t * t * (3f - 2f * t);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float EvaluateColorRange(MaskComponent comp, float r, float g, float b)
        {
            RgbToHsl(r, g, b, out float h, out float s, out _);
            if (s < comp.MinSaturation * 0.5f) return 0f;

            float hueDiff = MathF.Abs(h - comp.TargetHue);
            if (hueDiff > 0.5f) hueDiff = 1f - hueDiff;

            float tol = MathF.Max(0.01f, comp.HueRange);
            float sm = MathF.Max(0.01f, comp.ColorSmoothness);
            float hueW;
            if (hueDiff <= tol)
            {
                hueW = 1f;
            }
            else if (hueDiff < tol + sm)
            {
                float t = 1f - (hueDiff - tol) / sm;
                hueW = t * t * (3f - 2f * t);
            }
            else
            {
                return 0f;
            }

            if (s < comp.MinSaturation && comp.MinSaturation > 1e-4f)
            {
                float st = Math.Clamp((s - comp.MinSaturation * 0.5f) / (comp.MinSaturation * 0.5f), 0f, 1f);
                hueW *= st * st * (3f - 2f * st);
            }

            return hueW;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void RgbToHsl(float r, float g, float b, out float h, out float s, out float l)
        {
            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            l = 0.5f * (max + min);
            float d = max - min;
            if (d < 1e-6f)
            {
                h = 0f;
                s = 0f;
                return;
            }

            s = l > 0.5f ? d / MathF.Max(1e-6f, 2f - max - min) : d / MathF.Max(1e-6f, max + min);
            if (max == r)
            {
                h = ((g - b) / d + (g < b ? 6f : 0f)) / 6f;
            }
            else if (max == g)
            {
                h = ((b - r) / d + 2f) / 6f;
            }
            else
            {
                h = ((r - g) / d + 4f) / 6f;
            }
            h = Math.Clamp(h, 0f, 1f);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void HslToRgb(float h, float s, float l, out float r, out float g, out float b)
        {
            if (s <= 1e-5f)
            {
                r = g = b = l;
                return;
            }

            static float HueToRgb(float p, float q, float t)
            {
                if (t < 0f) t += 1f;
                if (t > 1f) t -= 1f;
                if (t < 1f / 6f) return p + (q - p) * 6f * t;
                if (t < 0.5f) return q;
                if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
                return p;
            }

            float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
            float p = 2f * l - q;
            r = HueToRgb(p, q, h + 1f / 3f);
            g = HueToRgb(p, q, h);
            b = HueToRgb(p, q, h - 1f / 3f);
        }

        public static void RotateMasks90(IList<ImageMask> masks, int normDelta)
        {
            int rot = ((normDelta % 4) + 4) % 4;
            if (rot == 0 || masks.Count == 0) return;

            static (float X, float Y) RotatePt(float x, float y, int steps) => steps switch
            {
                1 => (1f - y, x),
                2 => (1f - x, 1f - y),
                3 => (y, 1f - x),
                _ => (x, y)
            };

            foreach (var mask in masks)
            {
                foreach (var comp in mask.Components)
                {
                    (comp.StartX, comp.StartY) = RotatePt(comp.StartX, comp.StartY, rot);
                    (comp.EndX, comp.EndY) = RotatePt(comp.EndX, comp.EndY, rot);
                    (comp.CenterX, comp.CenterY) = RotatePt(comp.CenterX, comp.CenterY, rot);
                    if ((rot & 1) == 1)
                    {
                        (comp.RadiusX, comp.RadiusY) = (comp.RadiusY, comp.RadiusX);
                    }
                    comp.AngleDeg = ((comp.AngleDeg + rot * 90f + 180f) % 360f) - 180f;

                    foreach (var stroke in comp.Strokes)
                    {
                        for (int i = 0; i < stroke.Points.Count; i++)
                        {
                            var pt = stroke.Points[i];
                            var (rx, ry) = RotatePt(pt.X, pt.Y, rot);
                            stroke.Points[i] = new MaskStrokePoint(rx, ry);
                        }
                    }
                }
            }
        }
    }
}
