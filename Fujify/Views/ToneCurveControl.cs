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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Fujify.Services.PhotoEditor;

namespace Fujify.Views
{
    /// <summary>
    /// Interactive Lightroom-style Monotonic Cubic Spline Tone Curve Editor.
    /// Click to add/drag points; Right-click or double-click an interior point to delete it.
    /// </summary>
    public sealed class ToneCurveControl : Control
    {
        public static readonly StyledProperty<IReadOnlyList<ToneCurvePoint>?> CurvePointsProperty =
            AvaloniaProperty.Register<ToneCurveControl, IReadOnlyList<ToneCurvePoint>?>(nameof(CurvePoints));

        public static readonly StyledProperty<Color> CurveColorProperty =
            AvaloniaProperty.Register<ToneCurveControl, Color>(nameof(CurveColor), Color.Parse("#CCA8FF"));

        private readonly List<ToneCurvePoint> _points = [new(0f, 0f), new(1f, 1f)];
        private int _dragIndex = -1;
        private int _hoverIndex = -1;
        private const float MinPointSpacing = 0.015f;

        public IReadOnlyList<ToneCurvePoint>? CurvePoints
        {
            get => GetValue(CurvePointsProperty);
            set => SetValue(CurvePointsProperty, value);
        }

        public Color CurveColor
        {
            get => GetValue(CurveColorProperty);
            set => SetValue(CurveColorProperty, value);
        }

        public event Action<List<ToneCurvePoint>>? CurveChanged;

        static ToneCurveControl()
        {
            AffectsRender<ToneCurveControl>(CurvePointsProperty, CurveColorProperty);
            CurvePointsProperty.Changed.AddClassHandler<ToneCurveControl>((ctrl, _) => ctrl.SyncFromProperty());
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double side = double.IsFinite(availableSize.Width) && availableSize.Width > 24.0
                ? availableSize.Width
                : 240.0;
            if (double.IsFinite(availableSize.Height) && availableSize.Height > 24.0 && availableSize.Height < side)
            {
                side = availableSize.Height;
            }
            return new Size(side, side);
        }

        private void SyncFromProperty()
        {
            if (_dragIndex >= 0) return; // Don't fight active pointer drag
            _points.Clear();
            _points.AddRange(SanitizeCurvePoints(CurvePoints));
            InvalidateVisual();
        }

        /// <summary>
        /// Sorts externally supplied curve points, keeps only finite values in
        /// [0,1], drops duplicates and enforces the minimum X spacing the drag
        /// and insert logic rely on. A valid curve is returned unchanged.
        /// </summary>
        internal static List<ToneCurvePoint> SanitizeCurvePoints(IReadOnlyList<ToneCurvePoint>? src)
        {
            var fallback = new List<ToneCurvePoint> { new(0f, 0f), new(1f, 1f) };
            if (src == null || src.Count < 2) return fallback;

            var sorted = new List<ToneCurvePoint>(src.Count);
            foreach (var p in src)
            {
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) continue;
                sorted.Add(new ToneCurvePoint(Math.Clamp(p.X, 0f, 1f), Math.Clamp(p.Y, 0f, 1f)));
            }
            if (sorted.Count < 2) return fallback;

            sorted.Sort((a, b) => a.X.CompareTo(b.X));

            // The control's endpoints are fixed at X=0 and X=1.
            if (sorted[0].X > 1e-4f) sorted.Insert(0, new ToneCurvePoint(0f, sorted[0].Y));
            else sorted[0] = new ToneCurvePoint(0f, sorted[0].Y);
            if (sorted[^1].X < 1f - 1e-4f) sorted.Add(new ToneCurvePoint(1f, sorted[^1].Y));
            else sorted[^1] = new ToneCurvePoint(1f, sorted[^1].Y);

            var deduped = new List<ToneCurvePoint>(sorted.Count) { sorted[0] };
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i].X - deduped[^1].X > 1e-5f) deduped.Add(sorted[i]);
                else deduped[^1] = sorted[i];
            }

            var result = new List<ToneCurvePoint>(deduped.Count) { deduped[0] };
            for (int i = 1; i < deduped.Count - 1; i++)
            {
                var p = deduped[i];
                if (p.X - result[^1].X >= MinPointSpacing && 1f - p.X >= MinPointSpacing)
                {
                    result.Add(p);
                }
            }

            if (deduped[^1].X - result[^1].X >= MinPointSpacing) result.Add(deduped[^1]);
            else result[^1] = deduped[^1];
            return result;
        }

        /// <summary>
        /// Clamps a dragged interior point between its neighbours. Returns false
        /// (and parks at the midpoint) for a legacy curve that has no room, so
        /// Math.Clamp can never throw from the pointer handler.
        /// </summary>
        internal static bool TryClampToneCurveDragX(float nx, float prevX, float nextX, out float clampedX)
        {
            float minX = prevX + MinPointSpacing;
            float maxX = nextX - MinPointSpacing;
            if (minX > maxX)
            {
                clampedX = (prevX + nextX) * 0.5f;
                return false;
            }
            clampedX = Math.Clamp(nx, minX, maxX);
            return true;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var bounds = Bounds;
            if (bounds.Width < 16 || bounds.Height < 16) return;

            const double pad = 7.0;
            double plotW = bounds.Width - pad * 2;
            double plotH = bounds.Height - pad * 2;

            // Darkroom background box
            var bgRect = new Rect(0, 0, bounds.Width, bounds.Height);
            context.DrawRectangle(new SolidColorBrush(Color.Parse("#0A0B10")),
                new Pen(new SolidColorBrush(Color.Parse("#22FFFFFF")), 1.0), bgRect, 8, 8);

            // Quarter gridlines
            var gridPen = new Pen(new SolidColorBrush(Color.Parse("#14FFFFFF")), 1.0);
            for (int i = 1; i <= 3; i++)
            {
                double gx = pad + plotW * (i * 0.25);
                double gy = pad + plotH * (i * 0.25);
                context.DrawLine(gridPen, new Point(gx, pad), new Point(gx, pad + plotH));
                context.DrawLine(gridPen, new Point(pad, gy), new Point(pad + plotW, gy));
            }

            // Diagonal identity line
            var diagPen = new Pen(new SolidColorBrush(Color.Parse("#2AFFFFFF")), 1.0, new DashStyle([3, 3], 0));
            context.DrawLine(diagPen, new Point(pad, pad + plotH), new Point(pad + plotW, pad));

            // Spline LUT & curve polyline
            float[] lut = RenderSupport.BuildToneCurveLut1D(_points);
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                const int steps = 64;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    int lutIdx = Math.Clamp((int)MathF.Round(t * (lut.Length - 1)), 0, lut.Length - 1);
                    float yVal = Math.Clamp(lut[lutIdx], 0f, 1f);
                    double sx = pad + t * plotW;
                    double sy = pad + (1.0 - yVal) * plotH;
                    var pt = new Point(sx, sy);
                    if (i == 0) gc.BeginFigure(pt, false);
                    else gc.LineTo(pt);
                }
                gc.EndFigure(false);
            }

            var curveBrush = new SolidColorBrush(CurveColor);
            context.DrawGeometry(null, new Pen(curveBrush, 1.9, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);

            // Control point handles
            var fillActive = new SolidColorBrush(Colors.White);
            var fillNormal = new SolidColorBrush(Color.Parse("#14151E"));
            var strokeNormal = new Pen(curveBrush, 1.8);
            var strokeHover = new Pen(fillActive, 2.0);

            for (int i = 0; i < _points.Count; i++)
            {
                var pt = _points[i];
                double px = pad + pt.X * plotW;
                double py = pad + (1.0 - pt.Y) * plotH;
                bool active = i == _dragIndex || i == _hoverIndex;
                context.DrawEllipse(
                    active ? fillActive : fillNormal,
                    active ? strokeHover : strokeNormal,
                    new Point(px, py),
                    active ? 5.0 : 4.0,
                    active ? 5.0 : 4.0);
            }
        }

        private (float nx, float ny) ToNormalized(Point p)
        {
            const double pad = 7.0;
            double plotW = Math.Max(1.0, Bounds.Width - pad * 2);
            double plotH = Math.Max(1.0, Bounds.Height - pad * 2);
            float nx = (float)Math.Clamp((p.X - pad) / plotW, 0.0, 1.0);
            float ny = (float)Math.Clamp(1.0 - (p.Y - pad) / plotH, 0.0, 1.0);
            return (nx, ny);
        }

        private int FindNearestPoint(Point p, double maxDist = 11.0)
        {
            const double pad = 7.0;
            double plotW = Math.Max(1.0, Bounds.Width - pad * 2);
            double plotH = Math.Max(1.0, Bounds.Height - pad * 2);
            int bestIdx = -1;
            double bestD2 = maxDist * maxDist;

            for (int i = 0; i < _points.Count; i++)
            {
                double px = pad + _points[i].X * plotW;
                double py = pad + (1.0 - _points[i].Y) * plotH;
                double dx = p.X - px;
                double dy = p.Y - py;
                double d2 = dx * dx + dy * dy;
                if (d2 <= bestD2)
                {
                    bestD2 = d2;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var pos = e.GetPosition(this);
            var props = e.GetCurrentPoint(this).Properties;

            int hit = FindNearestPoint(pos);
            if (props.IsRightButtonPressed)
            {
                if (hit > 0 && hit < _points.Count - 1)
                {
                    _points.RemoveAt(hit);
                    _hoverIndex = -1;
                    InvalidateVisual();
                    CurveChanged?.Invoke(new List<ToneCurvePoint>(_points));
                    e.Handled = true;
                }
                return;
            }

            if (!props.IsLeftButtonPressed) return;

            if (e.ClickCount >= 2 && hit > 0 && hit < _points.Count - 1)
            {
                _points.RemoveAt(hit);
                _dragIndex = -1;
                _hoverIndex = -1;
                InvalidateVisual();
                CurveChanged?.Invoke(new List<ToneCurvePoint>(_points));
                e.Handled = true;
                return;
            }

            if (hit >= 0)
            {
                _dragIndex = hit;
            }
            else
            {
                var (nx, ny) = ToNormalized(pos);
                // Insert sorted while preserving monotonic gap
                int insertAt = 1;
                while (insertAt < _points.Count && _points[insertAt].X < nx) insertAt++;
                float minX = _points[insertAt - 1].X + MinPointSpacing;
                float maxX = insertAt < _points.Count ? _points[insertAt].X - MinPointSpacing : 1f - MinPointSpacing;
                if (minX <= maxX)
                {
                    nx = Math.Clamp(nx, minX, maxX);
                    _points.Insert(insertAt, new ToneCurvePoint(nx, ny));
                    _dragIndex = insertAt;
                    CurveChanged?.Invoke(new List<ToneCurvePoint>(_points));
                }
            }

            if (_dragIndex >= 0)
            {
                e.Pointer.Capture(this);
                Cursor = new Cursor(StandardCursorType.Cross);
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var pos = e.GetPosition(this);

            if (_dragIndex < 0)
            {
                int hover = FindNearestPoint(pos);
                if (hover != _hoverIndex)
                {
                    _hoverIndex = hover;
                    Cursor = hover >= 0 ? new Cursor(StandardCursorType.Hand) : new Cursor(StandardCursorType.Cross);
                    InvalidateVisual();
                }
                return;
            }

            var (nx, ny) = ToNormalized(pos);
            if (_dragIndex == 0)
            {
                _points[0] = new ToneCurvePoint(0f, ny);
            }
            else if (_dragIndex == _points.Count - 1)
            {
                _points[_dragIndex] = new ToneCurvePoint(1f, ny);
            }
            else
            {
                TryClampToneCurveDragX(nx, _points[_dragIndex - 1].X, _points[_dragIndex + 1].X, out float clampedX);
                _points[_dragIndex] = new ToneCurvePoint(clampedX, ny);
            }

            InvalidateVisual();
            CurveChanged?.Invoke(new List<ToneCurvePoint>(_points));
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_dragIndex >= 0)
            {
                _dragIndex = -1;
                e.Pointer.Capture(null);
                Cursor = new Cursor(StandardCursorType.Cross);
                InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (_dragIndex >= 0)
            {
                _dragIndex = -1;
                InvalidateVisual();
            }
        }
    }
}
