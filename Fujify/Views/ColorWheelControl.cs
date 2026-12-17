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
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Fujify.Services.PhotoEditor;

namespace Fujify.Views
{
    /// <summary>
    /// Interactive Lightroom/LightCraft-style Color Grading Wheel.
    /// Shift-drag locks hue, Ctrl-drag locks saturation, Alt-drag gives 0.1x precision, Double-click resets.
    /// </summary>
    public sealed class ColorWheelControl : Control
    {
        public static readonly StyledProperty<float> HueProperty =
            AvaloniaProperty.Register<ColorWheelControl, float>(nameof(Hue), 0f, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

        public static readonly StyledProperty<float> SaturationProperty =
            AvaloniaProperty.Register<ColorWheelControl, float>(nameof(Saturation), 0f, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

        public static readonly StyledProperty<string> LabelProperty =
            AvaloniaProperty.Register<ColorWheelControl, string>(nameof(Label), string.Empty);

        public float Hue
        {
            get => GetValue(HueProperty);
            set => SetValue(HueProperty, value);
        }

        public float Saturation
        {
            get => GetValue(SaturationProperty);
            set => SetValue(SaturationProperty, value);
        }

        public string Label
        {
            get => GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public event Action<float, float>? WheelChanged;

        private WriteableBitmap? _wheelBitmap;
        private int _wheelPixelSide;
        private bool _dragging;
        private float _dragStartHue;
        private float _dragStartSat;
        private Point _lastPos;

        static ColorWheelControl()
        {
            AffectsRender<ColorWheelControl>(HueProperty, SaturationProperty, LabelProperty);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double side = double.IsFinite(availableSize.Width) && availableSize.Width > 32.0
                ? Math.Min(availableSize.Width, 170.0)
                : 96.0;
            if (double.IsFinite(availableSize.Height) && availableSize.Height > 32.0 && availableSize.Height < side)
            {
                side = availableSize.Height;
            }
            return new Size(side, side);
        }

        private void EnsureWheelBitmap(int sidePx)
        {
            int side = Math.Max(32, sidePx);
            if (_wheelBitmap != null && _wheelPixelSide == side) return;
            _wheelBitmap?.Dispose();
            _wheelBitmap = null;
            _wheelPixelSide = 0;

            var bitmap = new WriteableBitmap(
                new PixelSize(side, side),
                new Vector(96, 96),
                Avalonia.Platform.PixelFormat.Bgra8888,
                Avalonia.Platform.AlphaFormat.Premul);

            using var fb = bitmap.Lock();
            int stride = fb.RowBytes;
            byte[] buf = new byte[stride * side];
            float half = (side - 1) * 0.5f;
            float rad = MathF.Max(1f, half - 1.5f);

            for (int y = 0; y < side; y++)
            {
                float dy = -(y - half) / rad;
                int rowOff = y * stride;
                for (int x = 0; x < side; x++)
                {
                    float dx = (x - half) / rad;
                    float dist = MathF.Sqrt(dx * dx + dy * dy);
                    int p = rowOff + x * 4;
                    if (dist > 1.02f)
                    {
                        continue;
                    }

                    float aa = dist > 0.98f ? Math.Clamp((1.02f - dist) / 0.04f, 0f, 1f) : 1f;
                    float angle = MathF.Atan2(dy, dx) * (180f / MathF.PI);
                    if (angle < 0f) angle += 360f;
                    float s = Math.Clamp(dist, 0f, 1f);

                    OkLabColorMath.HsvToSrgb(angle, s * 0.78f, 0.24f + s * 0.56f, out float rf, out float gf, out float bf);
                    byte aByte = (byte)(aa * 245f);
                    buf[p] = (byte)(bf * aByte);
                    buf[p + 1] = (byte)(gf * aByte);
                    buf[p + 2] = (byte)(rf * aByte);
                    buf[p + 3] = aByte;
                }
            }
            Marshal.Copy(buf, 0, fb.Address, buf.Length);
            _wheelBitmap = bitmap;
            _wheelPixelSide = side;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            double size = Math.Min(Bounds.Width, Bounds.Height);
            if (size < 24) return;

            double pad = 4.0;
            double diam = size - pad * 2;
            double radius = diam * 0.5;
            double cx = Bounds.Width * 0.5;
            double cy = Bounds.Height * 0.5;

            int bmpSide = Math.Clamp((int)Math.Ceiling(diam * 1.5), 64, 240);
            EnsureWheelBitmap(bmpSide);
            if (_wheelBitmap != null)
            {
                context.DrawImage(_wheelBitmap, new Rect(cx - radius, cy - radius, diam, diam));
            }

            // Concentric guide rings & border
            var ringPen = new Pen(new SolidColorBrush(Color.Parse("#24FFFFFF")), 0.8);
            var outerPen = new Pen(new SolidColorBrush(Color.Parse("#45FFFFFF")), 1.1);
            context.DrawEllipse(null, outerPen, new Point(cx, cy), radius, radius);
            if (radius >= 45)
            {
                context.DrawEllipse(null, ringPen, new Point(cx, cy), radius * 0.5, radius * 0.5);
                context.DrawEllipse(null, ringPen, new Point(cx, cy), radius * 0.75, radius * 0.75);
            }
            context.DrawEllipse(new SolidColorBrush(Color.Parse("#66FFFFFF")), null, new Point(cx, cy), 2.0, 2.0);

            // Puck position
            float hRad = Hue * (MathF.PI / 180f);
            float sNorm = Math.Clamp(Saturation / 100f, 0f, 1f);
            double px = cx + Math.Cos(hRad) * sNorm * (radius - 3.0);
            double py = cy - Math.Sin(hRad) * sNorm * (radius - 3.0);

            if (sNorm > 0.01f)
            {
                context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#66FFFFFF")), 1.0), new Point(cx, cy), new Point(px, py));
            }

            OkLabColorMath.HsvToSrgb(Hue, sNorm, 1f, out float pr, out float pg, out float pb);
            var puckFill = new SolidColorBrush(Color.FromRgb((byte)(pr * 255), (byte)(pg * 255), (byte)(pb * 255)));
            context.DrawEllipse(puckFill, new Pen(Brushes.White, 1.8), new Point(px, py), 4.5, 4.5);

            if (!string.IsNullOrEmpty(Label))
            {
                var ft = new FormattedText(
                    Label,
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    9.5,
                    new SolidColorBrush(Color.Parse("#A8B3C5")));
                context.DrawText(ft, new Point(cx - ft.Width * 0.5, cy + radius - ft.Height - 2));
            }
        }

        private (float hue, float sat) PosToPolar(Point p)
        {
            double diam = Math.Min(Bounds.Width, Bounds.Height) - 8.0;
            double radius = Math.Max(8.0, diam * 0.5 - 3.0);
            double dx = (p.X - Bounds.Width * 0.5) / radius;
            double dy = -(p.Y - Bounds.Height * 0.5) / radius;
            float angle = (float)(Math.Atan2(dy, dx) * (180.0 / Math.PI));
            if (angle < 0f) angle += 360f;
            float sat = Math.Clamp((float)Math.Sqrt(dx * dx + dy * dy) * 100f, 0f, 100f);
            return (angle, sat);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var pt = e.GetCurrentPoint(this);
            if (!pt.Properties.IsLeftButtonPressed) return;

            if (e.ClickCount >= 2)
            {
                SetCurrentValue(HueProperty, 0f);
                SetCurrentValue(SaturationProperty, 0f);
                WheelChanged?.Invoke(0f, 0f);
                e.Handled = true;
                return;
            }

            _dragging = true;
            _dragStartHue = Hue;
            _dragStartSat = Saturation;
            _lastPos = pt.Position;
            e.Pointer.Capture(this);
            ApplyPointerDrag(pt.Position, e.KeyModifiers, initialClick: true);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_dragging) return;
            var pos = e.GetPosition(this);
            ApplyPointerDrag(pos, e.KeyModifiers, initialClick: false);
            _lastPos = pos;
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_dragging) return;
            _dragging = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _dragging = false;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            _dragging = false;
            _wheelBitmap?.Dispose();
            _wheelBitmap = null;
            _wheelPixelSide = 0;
        }

        private void ApplyPointerDrag(Point pos, KeyModifiers mods, bool initialClick)
        {
            bool lockHue = mods.HasFlag(KeyModifiers.Shift);
            bool lockSat = mods.HasFlag(KeyModifiers.Control);
            bool fine = mods.HasFlag(KeyModifiers.Alt);

            float newHue = Hue;
            float newSat = Saturation;

            if (fine && !initialClick)
            {
                double diam = Math.Min(Bounds.Width, Bounds.Height) - 8.0;
                double radius = Math.Max(8.0, diam * 0.5 - 3.0);
                float hRad = newHue * (MathF.PI / 180f);
                float curX = MathF.Cos(hRad) * (newSat / 100f);
                float curY = MathF.Sin(hRad) * (newSat / 100f);
                curX += (float)((pos.X - _lastPos.X) / radius) * 0.1f;
                curY -= (float)((pos.Y - _lastPos.Y) / radius) * 0.1f;
                float d = MathF.Sqrt(curX * curX + curY * curY);
                if (!lockSat) newSat = Math.Clamp(d * 100f, 0f, 100f);
                if (!lockHue && d > 1e-4f)
                {
                    newHue = MathF.Atan2(curY, curX) * (180f / MathF.PI);
                    if (newHue < 0f) newHue += 360f;
                }
            }
            else
            {
                var (pHue, pSat) = PosToPolar(pos);
                if (!lockHue)
                {
                    newHue = pHue;
                }
                else
                {
                    newHue = _dragStartHue;
                }

                if (!lockSat)
                {
                    if (lockHue && _dragStartSat > 1f)
                    {
                        double diam = Math.Min(Bounds.Width, Bounds.Height) - 8.0;
                        double radius = Math.Max(8.0, diam * 0.5 - 3.0);
                        double dx = (pos.X - Bounds.Width * 0.5) / radius;
                        double dy = -(pos.Y - Bounds.Height * 0.5) / radius;
                        float hRad = _dragStartHue * (MathF.PI / 180f);
                        float proj = (float)(dx * Math.Cos(hRad) + dy * Math.Sin(hRad)) * 100f;
                        newSat = Math.Clamp(proj, 0f, 100f);
                    }
                    else
                    {
                        newSat = pSat;
                    }
                }
                else
                {
                    newSat = _dragStartSat;
                }
            }

            SetCurrentValue(HueProperty, newHue);
            SetCurrentValue(SaturationProperty, newSat);
            WheelChanged?.Invoke(newHue, newSat);
        }
    }
}
