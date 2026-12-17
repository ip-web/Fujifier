/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace Fujify.Controls
{
    /// <summary>
    /// Tactile mirrorless-style scrolling parameter ruler wheel (ISO, Shutter, EV, Focus).
    /// Supports touch/mouse horizontal drag, scroll wheel, and double-tap reset.
    /// </summary>
    public sealed class CameraParameterRuler : Control
    {
        public static readonly StyledProperty<double> MinimumProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(nameof(Minimum), 0.0);

        public static readonly StyledProperty<double> MaximumProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(nameof(Maximum), 100.0);

        public static readonly StyledProperty<double> ValueProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(
                nameof(Value),
                0.0,
                defaultBindingMode: BindingMode.TwoWay);

        public static readonly StyledProperty<double> DefaultValueProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(nameof(DefaultValue), 0.0);

        public static readonly StyledProperty<double> StepProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(nameof(Step), 1.0);

        public static readonly StyledProperty<int> MajorTickIntervalProperty =
            AvaloniaProperty.Register<CameraParameterRuler, int>(nameof(MajorTickInterval), 5);

        public static readonly StyledProperty<double> TickSpacingProperty =
            AvaloniaProperty.Register<CameraParameterRuler, double>(nameof(TickSpacing), 10.0);

        public static readonly StyledProperty<string> LabelProperty =
            AvaloniaProperty.Register<CameraParameterRuler, string>(nameof(Label), string.Empty);

        public static readonly StyledProperty<string> ValueTextProperty =
            AvaloniaProperty.Register<CameraParameterRuler, string>(nameof(ValueText), string.Empty);

        public static readonly StyledProperty<IBrush?> AccentBrushProperty =
            AvaloniaProperty.Register<CameraParameterRuler, IBrush?>(nameof(AccentBrush));

        private bool _isDragging;
        private double _dragStartX;
        private double _dragStartValue;

        static CameraParameterRuler()
        {
            AffectsRender<CameraParameterRuler>(
                MinimumProperty, MaximumProperty, ValueProperty, StepProperty,
                MajorTickIntervalProperty, TickSpacingProperty, LabelProperty, ValueTextProperty, AccentBrushProperty);
            AffectsMeasure<CameraParameterRuler>(MinimumProperty, MaximumProperty);
        }

        public double Minimum
        {
            get => GetValue(MinimumProperty);
            set => SetValue(MinimumProperty, value);
        }

        public double Maximum
        {
            get => GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public double Value
        {
            get => GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double DefaultValue
        {
            get => GetValue(DefaultValueProperty);
            set => SetValue(DefaultValueProperty, value);
        }

        public double Step
        {
            get => GetValue(StepProperty);
            set => SetValue(StepProperty, value);
        }

        public int MajorTickInterval
        {
            get => GetValue(MajorTickIntervalProperty);
            set => SetValue(MajorTickIntervalProperty, value);
        }

        public double TickSpacing
        {
            get => GetValue(TickSpacingProperty);
            set => SetValue(TickSpacingProperty, value);
        }

        public string Label
        {
            get => GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public string ValueText
        {
            get => GetValue(ValueTextProperty);
            set => SetValue(ValueTextProperty, value);
        }

        public IBrush? AccentBrush
        {
            get => GetValue(AccentBrushProperty);
            set => SetValue(AccentBrushProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = double.IsInfinity(availableSize.Width) ? 260 : availableSize.Width;
            return new Size(Math.Max(80, w), 38);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!IsEnabled) return;
            if (e.ClickCount == 2)
            {
                SetClampedSnappedValue(DefaultValue);
                e.Handled = true;
                return;
            }
            _isDragging = true;
            _dragStartX = e.GetPosition(this).X;
            _dragStartValue = Value;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_isDragging) return;
            double dx = e.GetPosition(this).X - _dragStartX;
            double step = Math.Max(1e-6, Step);
            double spacing = Math.Max(4.0, TickSpacing);
            // Dragging ruler left increases value (like rotating a physical camera dial clockwise)
            double deltaSteps = -dx / spacing;
            SetClampedSnappedValue(_dragStartValue + deltaSteps * step);
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_isDragging)
            {
                _isDragging = false;
                if (ReferenceEquals(e.Pointer.Captured, this))
                {
                    e.Pointer.Capture(null);
                }
                e.Handled = true;
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _isDragging = false;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (!IsEnabled) return;
            double step = Math.Max(1e-6, Step);
            double dir = e.Delta.Y != 0 ? Math.Sign(e.Delta.Y) : Math.Sign(e.Delta.X);
            if (dir != 0)
            {
                SetClampedSnappedValue(Value + dir * step);
                e.Handled = true;
            }
        }

        private void SetClampedSnappedValue(double raw)
        {
            double min = Minimum;
            double max = Math.Max(min, Maximum);
            double step = Math.Max(1e-6, Step);
            double snapped = min + Math.Round((raw - min) / step) * step;
            double clamped = Math.Clamp(snapped, min, max);
            if (Math.Abs(clamped - Value) > 1e-7)
            {
                SetCurrentValue(ValueProperty, clamped);
            }
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (bounds.Width < 12 || bounds.Height < 12) return;

            context.FillRectangle(new SolidColorBrush(Color.FromArgb(140, 14, 16, 24)), bounds, 8f);
            using var clip = context.PushClip(bounds);

            double min = Minimum;
            double max = Math.Max(min, Maximum);
            double step = Math.Max(1e-6, Step);
            double spacing = Math.Max(4.0, TickSpacing);
            double centerX = bounds.Width * 0.5;
            int totalSteps = (int)Math.Round((max - min) / step);
            double currentStepPos = (Math.Clamp(Value, min, max) - min) / step;

            int majorEvery = Math.Max(1, MajorTickInterval);
            var minorPen = new Pen(new SolidColorBrush(Color.FromArgb(110, 220, 225, 240)), 1.0);
            var majorPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 245, 246, 255)), 1.5);
            IBrush accent = AccentBrush ?? new SolidColorBrush(Color.FromRgb(124, 92, 252));
            var needlePen = new Pen(accent, 2.0);

            int firstTick = Math.Max(0, (int)Math.Floor(currentStepPos - centerX / spacing) - 1);
            int lastTick = Math.Min(totalSteps, (int)Math.Ceiling(currentStepPos + centerX / spacing) + 1);
            double bottomY = bounds.Height - 4.0;

            for (int t = firstTick; t <= lastTick; t++)
            {
                double x = centerX + (t - currentStepPos) * spacing;
                bool isMajor = (t % majorEvery) == 0;
                double tickH = isMajor ? 12.0 : 6.5;
                context.DrawLine(isMajor ? majorPen : minorPen, new Point(x, bottomY - tickH), new Point(x, bottomY));
            }

            // Center needle
            context.DrawLine(needlePen, new Point(centerX, bottomY - 17.0), new Point(centerX, bottomY + 1.0));

            var typeface = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
            if (!string.IsNullOrEmpty(Label))
            {
                var ftLabel = new FormattedText(
                    Label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    9.5,
                    new SolidColorBrush(Color.FromArgb(200, 210, 214, 230)));
                context.DrawText(ftLabel, new Point(8, 3));
            }

            string displayVal = !string.IsNullOrEmpty(ValueText)
                ? ValueText
                : Value.ToString("0.##", CultureInfo.InvariantCulture);
            var ftVal = new FormattedText(
                displayVal,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                10.0,
                accent);
            context.DrawText(ftVal, new Point(Math.Max(8, bounds.Width - ftVal.Width - 8), 3));
        }
    }
}
