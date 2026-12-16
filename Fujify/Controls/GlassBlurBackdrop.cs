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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Fujify.Controls
{
    /// <summary>
    /// Real intra-app Skia backdrop-filter blur + saturation layer for Obsidian Glass pills,
    /// floating action docks, popovers, bottom sheets, and camera HUD drawers.
    /// Captures and blurs live Avalonia content behind the control via SKCanvas.SaveLayer(Backdrop).
    /// </summary>
    public sealed class GlassBlurBackdrop : Control
    {
        public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
            AvaloniaProperty.Register<GlassBlurBackdrop, CornerRadius>(nameof(CornerRadius), new CornerRadius(22));

        public static readonly StyledProperty<double> BlurRadiusProperty =
            AvaloniaProperty.Register<GlassBlurBackdrop, double>(nameof(BlurRadius), 20.0);

        public static readonly StyledProperty<double> SaturationProperty =
            AvaloniaProperty.Register<GlassBlurBackdrop, double>(nameof(Saturation), 1.35);

        public static readonly StyledProperty<IBrush?> TintBrushProperty =
            AvaloniaProperty.Register<GlassBlurBackdrop, IBrush?>(nameof(TintBrush));

        public static readonly StyledProperty<IBrush?> TopRimBrushProperty =
            AvaloniaProperty.Register<GlassBlurBackdrop, IBrush?>(nameof(TopRimBrush));

        static GlassBlurBackdrop()
        {
            AffectsRender<GlassBlurBackdrop>(
                CornerRadiusProperty,
                BlurRadiusProperty,
                SaturationProperty,
                TintBrushProperty,
                TopRimBrushProperty);
        }

        public GlassBlurBackdrop()
        {
            IsHitTestVisible = false;
        }

        public CornerRadius CornerRadius
        {
            get => GetValue(CornerRadiusProperty);
            set => SetValue(CornerRadiusProperty, value);
        }

        public double BlurRadius
        {
            get => GetValue(BlurRadiusProperty);
            set => SetValue(BlurRadiusProperty, value);
        }

        public double Saturation
        {
            get => GetValue(SaturationProperty);
            set => SetValue(SaturationProperty, value);
        }

        public IBrush? TintBrush
        {
            get => GetValue(TintBrushProperty);
            set => SetValue(TintBrushProperty, value);
        }

        public IBrush? TopRimBrush
        {
            get => GetValue(TopRimBrushProperty);
            set => SetValue(TopRimBrushProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            var tintColor = ExtractColor(TintBrush, Color.FromArgb(0xC4, 0x14, 0x14, 0x1C));
            var rimColor = ExtractColor(TopRimBrush, Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

            context.Custom(new GlassBlurDrawOp(
                bounds,
                CornerRadius,
                (float)Math.Clamp(BlurRadius, 0.0, 60.0),
                (float)Math.Clamp(Saturation, 0.5, 2.5),
                tintColor,
                rimColor));
        }

        private static Color ExtractColor(IBrush? brush, Color fallback)
        {
            if (brush is ISolidColorBrush solid)
            {
                return Color.FromArgb(
                    (byte)Math.Clamp((int)Math.Round(solid.Color.A * solid.Opacity), 0, 255),
                    solid.Color.R,
                    solid.Color.G,
                    solid.Color.B);
            }
            return fallback;
        }

        internal sealed class GlassBlurDrawOp : ICustomDrawOperation
        {
            private readonly Rect _bounds;
            private readonly CornerRadius _cornerRadius;
            private readonly float _blurRadius;
            private readonly float _saturation;
            private readonly Color _tintColor;
            private readonly Color _rimColor;

            public GlassBlurDrawOp(
                Rect bounds,
                CornerRadius cornerRadius,
                float blurRadius,
                float saturation,
                Color tintColor,
                Color rimColor)
            {
                _bounds = bounds;
                _cornerRadius = cornerRadius;
                _blurRadius = blurRadius;
                _saturation = saturation;
                _tintColor = tintColor;
                _rimColor = rimColor;
            }

            public Rect Bounds => _bounds;
            public void Dispose() { }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other)
            {
                if (ReferenceEquals(this, other)) return true;
                return other is GlassBlurDrawOp op
                    && _bounds.Equals(op._bounds)
                    && _cornerRadius.Equals(op._cornerRadius)
                    && _blurRadius.Equals(op._blurRadius)
                    && _saturation.Equals(op._saturation)
                    && _tintColor.Equals(op._tintColor)
                    && _rimColor.Equals(op._rimColor);
            }

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
                if (leaseFeature == null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;
                if (canvas == null) return;

                float w = (float)_bounds.Width;
                float h = (float)_bounds.Height;
                var rect = SKRect.Create(0, 0, w, h);

                float maxR = Math.Min(w, h) * 0.5f;
                float tl = Math.Min((float)_cornerRadius.TopLeft, maxR);
                float tr = Math.Min((float)_cornerRadius.TopRight, maxR);
                float br = Math.Min((float)_cornerRadius.BottomRight, maxR);
                float bl = Math.Min((float)_cornerRadius.BottomLeft, maxR);

                using var rrect = new SKRoundRect();
                rrect.SetRectRadii(rect, new[]
                {
                    new SKPoint(tl, tl),
                    new SKPoint(tr, tr),
                    new SKPoint(br, br),
                    new SKPoint(bl, bl)
                });

                int clipSave = canvas.Save();
                canvas.ClipRoundRect(rrect, SKClipOperation.Intersect, antialias: true);

                float sigma = _blurRadius * 0.55f;
                if (sigma > 0.25f)
                {
                    using var blur = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
                    SKImageFilter? backdropFilter = blur;
                    SKColorFilter? satColorFilter = null;
                    SKImageFilter? composed = null;

                    if (Math.Abs(_saturation - 1f) > 0.02f)
                    {
                        float s = _saturation;
                        float invS = 1f - s;
                        float rLum = 0.2126f * invS;
                        float gLum = 0.7152f * invS;
                        float bLum = 0.0722f * invS;
                        satColorFilter = SKColorFilter.CreateColorMatrix(new[]
                        {
                            rLum + s, gLum,     bLum,     0f, 0f,
                            rLum,     gLum + s, bLum,     0f, 0f,
                            rLum,     gLum,     bLum + s, 0f, 0f,
                            0f,       0f,       0f,       1f, 0f
                        });
                        composed = SKImageFilter.CreateColorFilter(satColorFilter, blur);
                        backdropFilter = composed;
                    }

                    var layerRec = new SKCanvasSaveLayerRec
                    {
                        Bounds = rect,
                        Backdrop = backdropFilter
                    };
                    int layerSave = canvas.SaveLayer(layerRec);
                    canvas.RestoreToCount(layerSave);

                    composed?.Dispose();
                    satColorFilter?.Dispose();
                }

                // Translucent obsidian/alabaster tint overlay
                using var tintPaint = new SKPaint
                {
                    Color = new SKColor(_tintColor.R, _tintColor.G, _tintColor.B, _tintColor.A),
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true
                };
                canvas.DrawRoundRect(rrect, tintPaint);

                canvas.RestoreToCount(clipSave);
            }
        }
    }
}
