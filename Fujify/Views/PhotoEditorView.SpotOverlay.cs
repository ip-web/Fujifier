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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Fujify.Services.PhotoEditor;

namespace Fujify.Views
{
    /// <summary>
    /// S40 follow-up: the spot overlay. The outer circle is the native
    /// patch radius, the dashed inner circle the feather edge, and the
    /// clone/heal source marker sits at the stored offset. All three use
    /// <see cref="SpotCoordinateMapper"/>, the same conversion the mapper
    /// hands the native patch, so the drawing and the healed pixels are
    /// the same place at every zoom and pan.
    /// </summary>
    public partial class PhotoEditorView
    {
        private Canvas? _spotOverlayCanvas;

        private void UpdateSpotOverlay()
        {
            if (_imageStageCanvas == null || _boundVm == null)
            {
                return;
            }
            RawEditParameters? edit = _boundVm.SelectedPhoto?.EditParameters;
            int srcW = _boundVm.SpotSourcePixelWidth;
            int srcH = _boundVm.SpotSourcePixelHeight;
            bool show = _boundVm.IsSpotMode && edit != null && srcW > 0 && srcH > 0 &&
                edit.Spots.Count > 0;

            if (_spotOverlayCanvas == null)
            {
                _spotOverlayCanvas = new Canvas
                {
                    IsHitTestVisible = false,
                    Background = Brushes.Transparent
                };
                _imageStageCanvas.Children.Add(_spotOverlayCanvas);
            }
            Canvas.SetLeft(_spotOverlayCanvas, 0);
            Canvas.SetTop(_spotOverlayCanvas, 0);
            _spotOverlayCanvas.Width = _boundVm.ReferencePixelWidth;
            _spotOverlayCanvas.Height = _boundVm.ReferencePixelHeight;
            _spotOverlayCanvas.IsVisible = show;
            _spotOverlayCanvas.Children.Clear();
            if (!show || edit == null)
            {
                return;
            }

            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            double strokeOuter = Math.Max(1.0, 1.4 * scaleInv);
            double strokeInner = Math.Max(0.8, 1.1 * scaleInv);
            float aspect = srcW / (float)Math.Max(1, srcH);
            var outerBrush = new SolidColorBrush(Color.Parse("#EEFFFFFF"));
            var innerBrush = new SolidColorBrush(Color.Parse("#88FFFFFF"));
            var sourceBrush = new SolidColorBrush(Color.Parse("#FFFFC458"));

            for (int s = 0; s < edit.Spots.Count; s++)
            {
                SpotAdjustment spot = edit.Spots[s];
                if (spot.Points.Count == 0)
                {
                    continue;
                }
                double r = SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, srcW);
                double inner = r * Math.Max(0.02, 1.0 - Math.Clamp(spot.Feather / 100.0, 0.0, 1.0));

                for (int p = 0; p < spot.Points.Count; p++)
                {
                    (double cx, double cy) = SpotCoordinateMapper.PlaneToCanvasPixels(
                        edit, spot.Points[p].X, spot.Points[p].Y, srcW, srcH);
                    AddCircle(cx, cy, r, outerBrush, strokeOuter, dashed: false);
                    if (inner < r * 0.98)
                    {
                        AddCircle(cx, cy, inner, innerBrush, strokeInner, dashed: true);
                    }
                }

                if (spot.SourceOffsetX.HasValue && spot.SourceOffsetY.HasValue)
                {
                    MaskStrokePoint destination = spot.Points[0];
                    float srcU = Math.Clamp(destination.X + spot.SourceOffsetX.Value, 0f, 1f);
                    float srcV = Math.Clamp(destination.Y + spot.SourceOffsetY.Value, 0f, 1f);
                    (double dx, double dy) = SpotCoordinateMapper.PlaneToCanvasPixels(
                        edit, destination.X, destination.Y, srcW, srcH);
                    (double sx, double sy) = SpotCoordinateMapper.PlaneToCanvasPixels(
                        edit, srcU, srcV, srcW, srcH);
                    _spotOverlayCanvas.Children.Add(new Line
                    {
                        StartPoint = new Point(dx, dy),
                        EndPoint = new Point(sx, sy),
                        Stroke = sourceBrush,
                        StrokeThickness = strokeInner,
                        StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 3 }
                    });
                    AddCircle(sx, sy, Math.Max(3.0, r * 0.35), sourceBrush, strokeInner, dashed: false);
                }
            }

            if (_boundVm.IsRetouchRefining)
            {
                double inv = 1.0 / Math.Max(0.05, _appliedScale);
                var bar = new ProgressBar
                {
                    IsIndeterminate = true,
                    Width = 72.0 * inv,
                    Height = Math.Max(2.0, 4.0 * inv),
                    Margin = new Thickness(0)
                };
                var badge = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#CC1A1B24")),
                    BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")),
                    BorderThickness = new Thickness(Math.Max(1.0, inv)),
                    CornerRadius = new CornerRadius(6.0 * inv),
                    Padding = new Thickness(9.0 * inv, 6.0 * inv),
                    Child = bar
                };
                Canvas.SetLeft(badge, (12.0 - _panX) * inv);
                Canvas.SetTop(badge, (12.0 - _panY) * inv);
                _spotOverlayCanvas.Children.Add(badge);
            }
        }

        private void AddCircle(
            double cx, double cy, double radius, IBrush brush, double thickness, bool dashed)
        {
            if (_spotOverlayCanvas == null || radius <= 0)
            {
                return;
            }
            var ellipse = new Ellipse
            {
                Width = Math.Max(2.0, radius * 2.0),
                Height = Math.Max(2.0, radius * 2.0),
                Stroke = brush,
                StrokeThickness = thickness,
                Fill = Brushes.Transparent
            };
            if (dashed)
            {
                ellipse.StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 4, 4 };
            }
            Canvas.SetLeft(ellipse, cx - radius);
            Canvas.SetTop(ellipse, cy - radius);
            _spotOverlayCanvas.Children.Add(ellipse);
        }
    }
}