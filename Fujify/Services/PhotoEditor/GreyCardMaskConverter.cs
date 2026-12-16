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
    /// <summary>M3: one adaptation the GreyCard mask set cannot carry exactly.</summary>
    public readonly record struct UnsupportedMask(
        string MaskId,
        string Field,
        string Reason);

    /// <summary>
    /// M3: the adapter's masks to GreyCard's mask set. Geometry is the
    /// native one: a point is <c>[u, v]</c> in units of the developed
    /// picture's width, so a vertical coordinate is scaled by the frame's
    /// height over width. Adjustments map to the local look with the same
    /// scales the global mapper writes; the fields GreyCard has no field
    /// for are named in the returned unsupported list.
    /// </summary>
    public static class GreyCardMaskConverter
    {
        private const float ContrastSlopeSpan = 0.20f;
        private const float HighlightsStops = 2f;
        private const float ShadowsStops = 2f;
        private const float WhitesStops = 2f;
        private const float BlacksFraction = 0.3f;
        private const float TintDuvScale = 0.05f;

        /// <summary>
        /// Convert every enabled mask. The masks are stored in the turned
        /// plane (<see cref="ImageMask"/> coordinates are x over plane width
        /// and y over plane height) while the native mask samples the
        /// developed source, so every shape's geometry is mapped once here
        /// through <see cref="SpotCoordinateMapper.PlaneToSource"/>; the
        /// native side adds the frame's own origin (crop and straighten).
        /// <paramref name="sourceWidth"/>/<paramref name="sourceHeight"/>
        /// are the opened picture's display size; the native mask's
        /// vertical unit is the source's width. A non-positive size falls
        /// back to the default frame aspect (the panel's unsupported list
        /// does not depend on geometry).
        /// </summary>
        public static (GreyCardMaskSet Set, List<UnsupportedMask> Unsupported) Convert(
            IReadOnlyList<ImageMask> masks, RawEditParameters edit,
            int sourceWidth = 0, int sourceHeight = 0)
        {
            ArgumentNullException.ThrowIfNull(masks);
            ArgumentNullException.ThrowIfNull(edit);
            float sourceAspect = sourceWidth > 0 && sourceHeight > 0
                ? Math.Clamp(sourceWidth / (float)sourceHeight, 0.01f, 100f)
                : GreyCardEditMapper.DefaultFrameAspect;
            // The native vertical unit is the source's width.
            double vScale = 1.0 / sourceAspect;

            var set = new GreyCardMaskSet();
            var unsupported = new List<UnsupportedMask>();

            for (int i = 0; i < masks.Count; i++)
            {
                ImageMask mask = masks[i];
                if (!mask.IsEnabled || mask.Components.Count == 0)
                {
                    continue;
                }

                double opacity = Math.Clamp(mask.Opacity / 100.0, 0.0, 1.0);
                // Fujify's Amount scales the mask weight after its
                // opacity; below 100% that is the opacity itself, since
                // both clamps sit at the same ends.
                double amount = Math.Clamp(mask.Adjustments.Amount / 100.0, 0.0, 2.0);
                double weight = Math.Clamp(opacity * Math.Min(amount, 1.0), 0.0, 1.0);
                var entry = new GreyCardMaskEntry
                {
                    Id = StableId(mask.Id),
                    Name = mask.Name,
                    Enabled = true,
                    Opacity = weight,
                    Mask = new GreyCardMask
                    {
                        Invert = mask.IsInverted,
                        Refine = Math.Clamp(mask.RefineEdges / 100.0, 0.0, 1.0)
                    }
                };
                if (amount > 1.001)
                {
                    unsupported.Add(new UnsupportedMask(
                        mask.Id, "adjustments.amount",
                        "GreyCard scales the mask only by its weight and opacity; amounts over 100% clamp to the mask's opacity."));
                }

                for (int c = 0; c < mask.Components.Count; c++)
                {
                    MaskComponent comp = mask.Components[c];
                    if (!comp.IsEnabled)
                    {
                        continue;
                    }

                    if (!TryShape(comp, edit, sourceAspect, vScale, unsupported, mask.Id, out GreyCardMaskShape? shape))
                    {
                        continue;
                    }

                    entry.Mask.Components.Add(new GreyCardMaskComponent
                    {
                        Shape = shape!,
                        Mode = comp.Operation switch
                        {
                            MaskBooleanOp.Subtract => GreyCardMaskMode.Subtract,
                            MaskBooleanOp.Intersect => GreyCardMaskMode.Intersect,
                            _ => GreyCardMaskMode.Add
                        },
                        Invert = comp.IsInverted,
                        Enabled = true
                    });
                }

                entry.Look = ToLook(mask.Adjustments, unsupported, mask.Id);
                // A mask at zero effective weight changes nothing in the
                // native finish (it filters strength() > 0), so it must
                // not count as a live mask either: HasMasks turns the GPU
                // viewport host and the retouch region rail off. The panel
                // still lists it, from RawEditParameters.Masks.
                if (entry.Mask.Components.Count > 0 && entry.Opacity > 0.0)
                {
                    set.Masks.Add(entry);
                }
            }

            return (set, unsupported);
        }

        private static bool TryShape(
            MaskComponent comp,
            RawEditParameters edit,
            float sourceAspect,
            double vScale,
            List<UnsupportedMask> unsupported,
            string maskId,
            out GreyCardMaskShape? shape)
        {
            shape = null;
            switch (comp.Type)
            {
                case MaskComponentType.LinearGradient:
                    shape = new GreyCardLinearMaskShape(
                        MapPoint(edit, comp.StartX, comp.StartY, sourceAspect),
                        MapPoint(edit, comp.EndX, comp.EndY, sourceAspect));
                    return true;

                case MaskComponentType.RadialGradient:
                    shape = ToRadial(comp, edit, sourceAspect, vScale);
                    return true;

                case MaskComponentType.Brush:
                    var brush = new GreyCardBrushMaskShape();
                    for (int s = 0; s < comp.Strokes.Count; s++)
                    {
                        MaskBrushStroke stroke = comp.Strokes[s];
                        var points = new List<GreyCardMaskPoint>(stroke.Points.Count);
                        for (int p = 0; p < stroke.Points.Count; p++)
                        {
                            MaskStrokePoint pt = stroke.Points[p];
                            points.Add(MapPoint(edit, pt.X, pt.Y, sourceAspect));
                        }

                        var mapped = new GreyCardMaskStroke(
                            stroke.IsEraser ? GreyCardMaskStrokeOp.Erase : GreyCardMaskStrokeOp.Add,
                            points,
                            // The plane radius is a fraction of the picture's
                            // shorter side, which a turn leaves the same, so
                            // this is the source width fraction either way.
                            Math.Max(1e-5, stroke.RadiusNorm * Math.Min(1.0, vScale)),
                            Math.Clamp(stroke.Feather / 100.0, 0.0, 1.0),
                            Math.Clamp(stroke.Flow / 100.0, 0.0, 1.0));
                        // S49: the pressure list travels only when it
                        // changes the stroke's footprint; an all-full
                        // list is the native default and stays out of
                        // the JSON.
                        if (stroke.Pressures.Count == stroke.Points.Count)
                        {
                            var pressures = new List<double>(stroke.Pressures.Count);
                            bool varies = false;
                            foreach (float p in stroke.Pressures)
                            {
                                double v = float.IsFinite(p)
                                    ? Math.Clamp(p, 0.05f, 1.0f)
                                    : 1.0;
                                varies |= v < 0.999;
                                pressures.Add(v);
                            }
                            if (varies)
                            {
                                mapped.Pressures = pressures;
                            }
                        }
                        double density = Math.Clamp(stroke.Density / 100.0, 0.01, 1.0);
                        if (density < 0.999)
                        {
                            mapped.Density = density;
                        }
                        brush.Strokes.Add(mapped);
                        if (stroke.AutoMask)
                        {
                            unsupported.Add(new UnsupportedMask(
                                maskId, "brush.stroke.automask",
                                "Auto mask is not available with the GreyCard engine; the stroke paints without it."));
                        }
                    }
                    shape = brush;
                    return true;

                case MaskComponentType.LuminanceRange:
                    shape = new GreyCardLuminanceMaskShape
                    {
                        Low = comp.MinLuma,
                        High = comp.MaxLuma,
                        LowFeather = comp.LumaSmoothness,
                        HighFeather = comp.LumaSmoothness
                    };
                    unsupported.Add(new UnsupportedMask(
                        maskId, "component.luminance",
                        "Luminance is read in Oklab L by GreyCard and in display luma by Fujify; the window is approximate."));
                    return true;

                case MaskComponentType.ColorRange:
                    shape = new GreyCardColorMaskShape
                    {
                        Hue = comp.TargetHue * 360.0,
                        Width = Math.Max(1.0, comp.HueRange * 360.0),
                        HueFeather = Math.Max(0.0, comp.ColorSmoothness * 360.0),
                        Chroma = comp.MinSaturation,
                        ChromaFeather = comp.ColorSmoothness
                    };
                    unsupported.Add(new UnsupportedMask(
                        maskId, "component.color",
                        "GreyCard reads Oklch hue and chroma; Fujify's HSL window is an approximation."));
                    return true;

                default:
                    unsupported.Add(new UnsupportedMask(
                        maskId, "component." + comp.Type,
                        "GreyCard has no shape for this component type; it is skipped."));
                    return false;
            }
        }

        /// <summary>A plane point as the native mask's: both coordinates in
        /// units of the source's width.</summary>
        private static GreyCardMaskPoint MapPoint(
            RawEditParameters edit, float x, float y, float sourceAspect)
        {
            (float sx, float sy) = SpotCoordinateMapper.PlaneToSource(edit, x, y, sourceAspect);
            return new GreyCardMaskPoint(sx, sy / sourceAspect);
        }

        private static GreyCardRadialMaskShape ToRadial(
            MaskComponent comp, RawEditParameters edit, float sourceAspect, double vScale)
        {
            double rx = Math.Max(1e-6, comp.RadiusX);
            double ry = Math.Max(1e-6, comp.RadiusY);
            double rad = comp.AngleDeg * (Math.PI / 180.0);
            double c = Math.Cos(rad);
            double s = Math.Sin(rad);

            // The ellipse in plane fractions, as MaskEvaluator reads it.
            double m11 = c * c / (rx * rx) + s * s / (ry * ry);
            double m12 = c * s * (1.0 / (rx * rx) - 1.0 / (ry * ry));
            double m22 = s * s / (rx * rx) + c * c / (ry * ry);

            // A native point is read at its plane point, so the ellipse is
            // pulled back by the inverse of plane -> native. That map is
            // the plane -> source Jacobian with the vertical unit scaled to
            // the source's width.
            (double jxx, double jxy, double jyx, double jyy) =
                SpotCoordinateMapper.PlaneToSourceJacobian(
                    edit, comp.CenterX, comp.CenterY, sourceAspect);
            double f00 = jxx;
            double f01 = jxy;
            double f10 = vScale * jyx;
            double f11 = vScale * jyy;
            double det = f00 * f11 - f01 * f10;
            if (Math.Abs(det) < 1e-12)
            {
                det = det < 0 ? -1e-12 : 1e-12;
            }
            double i00 = f11 / det;
            double i01 = -f01 / det;
            double i10 = -f10 / det;
            double i11 = f00 / det;

            double q11 = m11 * i00 * i00 + 2.0 * m12 * i00 * i10 + m22 * i10 * i10;
            double q12 = m11 * i00 * i01 + m12 * (i00 * i11 + i01 * i10) + m22 * i10 * i11;
            double q22 = m11 * i01 * i01 + 2.0 * m12 * i01 * i11 + m22 * i11 * i11;

            (double radiusX, double radiusY, double angle) = EigenRadial(q11, q12, q22);
            return new GreyCardRadialMaskShape(
                MapPoint(edit, comp.CenterX, comp.CenterY, sourceAspect),
                new GreyCardMaskPoint(radiusX, radiusY),
                angle,
                Math.Clamp(comp.Feather / 100.0, 0.0, 1.0));
        }

        /// <summary>The ellipse's semi-axes and turn from its quadratic
        /// form, in the native radial's own axes.</summary>
        private static (double RadiusX, double RadiusY, double Angle) EigenRadial(
            double m11, double m12, double m22)
        {
            double tr = m11 + m22;
            double det = m11 * m22 - m12 * m12;
            double disc = Math.Sqrt(Math.Max(0.0, tr * tr - 4.0 * det));
            double l1 = Math.Max(1e-12, (tr + disc) * 0.5);
            double l2 = Math.Max(1e-12, (tr - disc) * 0.5);

            double radiusX = 1.0 / Math.Sqrt(l1);
            double radiusY = 1.0 / Math.Sqrt(l2);
            double phi = 0.5 * Math.Atan2(2.0 * m12, m11 - m22);
            return (radiusX, radiusY, phi * (180.0 / Math.PI));
        }

        private static GreyCardMaskLook ToLook(
            MaskAdjustments adj, List<UnsupportedMask> unsupported, string maskId)
        {
            var look = new GreyCardMaskLook
            {
                Exposure = adj.ExposureEv,
                Contrast = 1.0 + adj.Contrast / 100.0 * ContrastSlopeSpan,
                Highlights = adj.Highlights / 100.0 * HighlightsStops,
                Shadows = adj.Shadows / 100.0 * ShadowsStops,
                Whites = adj.Whites / 100.0 * WhitesStops,
                Blacks = adj.Blacks / 100.0 * BlacksFraction,
                Saturation = adj.Saturation / 100.0,
                Vibrance = adj.Vibrance / 100.0,
                HueShift = Math.Clamp(adj.HueShiftDeg, -180f, 180f),
                ColorizeHue = adj.ColorSat > 0.1f
                    ? ((adj.ColorHue % 360f) + 360f) % 360f
                    : 0.0,
                ColorizeAmount = Math.Clamp(adj.ColorSat / 100.0, 0.0, 1.0),
                Texture = adj.Texture / 100.0,
                Clarity = adj.Clarity / 100.0,
                Dehaze = adj.Dehaze / 100.0,
                Defringe = adj.Defringe / 100.0,
                Noise = adj.NoiseReduction / 100.0,
                Sharpen = adj.Sharpness / 100.0 * 2.0
            };

            if (Math.Abs(adj.TemperatureShift) > 0.05f || Math.Abs(adj.TintShift) > 0.05f)
            {
                look.Temperature = Math.Clamp(5500.0 + adj.TemperatureShift * 10.0, 2000.0, 10000.0);
                // GreyCard's tint is Duv, positive toward green, and
                // Fujify's slider is positive toward magenta: the sign
                // flips exactly as the global mapper's does.
                look.Tint = -adj.TintShift / 100.0 * TintDuvScale;
                unsupported.Add(new UnsupportedMask(
                    maskId, "adjustments.temperature/tint",
                    "Fujify's shift is relative and GreyCard's temperature is absolute Kelvin; the offset is approximate."));
            }

            if (Math.Abs(adj.HueShiftDeg) > 0.1f)
            {
                unsupported.Add(new UnsupportedMask(
                    maskId, "adjustments.hue",
                    "GreyCard turns the hue in Oklab and Fujify in HSL; the angle is the same."));
            }
            if (adj.ColorSat > 0.1f)
            {
                unsupported.Add(new UnsupportedMask(
                    maskId, "adjustments.colorize",
                    "GreyCard pulls toward the hue in Oklab and Fujify blends toward HSL(1, 0.5); the strength is approximate."));
            }
            if (Math.Abs(adj.Moire) > 0.1f)
            {
                unsupported.Add(new UnsupportedMask(
                    maskId, "adjustments.moire",
                    "GreyCard's local look has no moire control; it is dropped."));
            }
            if (adj.LensBlur > 0.1f)
            {
                unsupported.Add(new UnsupportedMask(
                    maskId, "adjustments.lensblur",
                    "Lens blur is not available with the GreyCard engine; it is not sent."));
            }
            return look;
        }

        /// <summary>
        /// M3: a stable 64-bit panel id from the string id, FNV-1a, so a
        /// mask keeps its row across a reload without a lookup table.
        /// </summary>
        private static ulong StableId(string id)
        {
            const ulong offset = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offset;
            for (int i = 0; i < id.Length; i++)
            {
                hash ^= id[i];
                hash *= prime;
            }
            return hash;
        }
    }
}
