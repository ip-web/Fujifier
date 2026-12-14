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
using Fujify.ViewModels;

namespace Fujify.Views
{
    /// <summary>
    /// S40 follow-up: the spot overlay. One healing stroke is shown as one
    /// merged capsule contour (outer stroke + translucent fill, with a
    /// dashed feather edge), the clone/heal source sits at the stored
    /// offset, and the hover cursor is a crosshair inside the brush-size
    /// circle. Everything uses <see cref="SpotCoordinateMapper"/>, the same
    /// conversion the mapper hands the native patch, so the drawing and the
    /// healed pixels are the same place at every zoom and pan.
    /// </summary>
    public partial class PhotoEditorView
    {
        private Canvas? _spotOverlayCanvas;

        private Canvas? _healOverlayCanvas;
        private Path? _healLiveStrokePath;
        private Line? _healSourceConnector;
        private Ellipse? _healBrushCursorOuter;
        private Ellipse? _healBrushCursorInner;
        private Line? _healBrushCursorHoriz;
        private Line? _healBrushCursorVert;

        private static readonly SolidColorBrush HealRegionFill =
            new(Color.Parse("#18FFFFFF"));
        private static readonly SolidColorBrush HealRegionStroke =
            new(Color.Parse("#EEFFFFFF"));
        private static readonly SolidColorBrush HealFeatherStroke =
            new(Color.Parse("#77FFFFFF"));
        private static readonly SolidColorBrush HealSourceBrush =
            new(Color.Parse("#FFFFC458"));

        private void InitializeHealOverlayControls()
        {
            _healOverlayCanvas = this.FindControl<Canvas>("HealOverlayCanvas");
            _healLiveStrokePath = this.FindControl<Path>("HealLiveStrokePath");
            _healSourceConnector = this.FindControl<Line>("HealSourceConnector");
            _healBrushCursorOuter = this.FindControl<Ellipse>("HealBrushCursorOuter");
            _healBrushCursorInner = this.FindControl<Ellipse>("HealBrushCursorInner");
            _healBrushCursorHoriz = this.FindControl<Line>("HealBrushCursorHoriz");
            _healBrushCursorVert = this.FindControl<Line>("HealBrushCursorVert");
        }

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
            double strokeFeather = Math.Max(0.8, 1.0 * scaleInv);
            float aspect = srcW / (float)Math.Max(1, srcH);

            for (int s = 0; s < edit.Spots.Count; s++)
            {
                SpotAdjustment spot = edit.Spots[s];
                if (spot.Points.Count == 0)
                {
                    continue;
                }
                // While dragging, the live contour draws this spot; the
                // committed pass would duplicate it at its old point count.
                if (_activeMaskDrag == MaskDragMode.SpotStroke && ReferenceEquals(spot, _activeSpot))
                {
                    continue;
                }
                double r = SpotCoordinateMapper.NativeRadiusPixels(spot.Size, aspect, srcW);
                double inner = r * Math.Max(0.02, 1.0 - Math.Clamp(spot.Feather / 100.0, 0.0, 1.0));
                var canvasPoints = new List<HealStrokeGeometry.Point>(spot.Points.Count);
                for (int p = 0; p < spot.Points.Count; p++)
                {
                    (double cx, double cy) = SpotCoordinateMapper.PlaneToCanvasPixels(
                        edit, spot.Points[p].X, spot.Points[p].Y, srcW, srcH);
                    canvasPoints.Add(new HealStrokeGeometry.Point(cx, cy));
                }

                IReadOnlyList<HealStrokeGeometry.Point> region =
                    HealStrokeGeometry.BuildContour(canvasPoints, r);
                _spotOverlayCanvas.Children.Add(new Path
                {
                    Data = BuildGeometry(region),
                    Fill = HealRegionFill,
                    Stroke = HealRegionStroke,
                    StrokeThickness = strokeOuter,
                    IsHitTestVisible = false
                });
                if (inner < r * 0.98)
                {
                    IReadOnlyList<HealStrokeGeometry.Point> feather =
                        HealStrokeGeometry.BuildContour(canvasPoints, inner);
                    _spotOverlayCanvas.Children.Add(new Path
                    {
                        Data = BuildGeometry(feather),
                        Fill = Brushes.Transparent,
                        Stroke = HealFeatherStroke,
                        StrokeThickness = strokeFeather,
                        StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 4, 4 },
                            IsHitTestVisible = false
                    });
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
                        Stroke = HealSourceBrush,
                        StrokeThickness = strokeFeather,
                        StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 3 }
                    });
                    var sourcePoints = new List<HealStrokeGeometry.Point>(canvasPoints.Count);
                    double shiftX = sx - dx;
                    double shiftY = sy - dy;
                    for (int i = 0; i < canvasPoints.Count; i++)
                    {
                        sourcePoints.Add(new HealStrokeGeometry.Point(
                            canvasPoints[i].X + shiftX, canvasPoints[i].Y + shiftY));
                    }
                    IReadOnlyList<HealStrokeGeometry.Point> sourceRegion =
                        HealStrokeGeometry.BuildContour(sourcePoints, r);
                    _spotOverlayCanvas.Children.Add(new Path
                    {
                        Data = BuildGeometry(sourceRegion),
                        Fill = Brushes.Transparent,
                        Stroke = HealSourceBrush,
                        StrokeThickness = strokeFeather,
                        StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 3 },
                            IsHitTestVisible = false
                    });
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

        /// <summary>The live unified contour while a healing stroke is being
        /// dragged; the committed spots redraw through
        /// <see cref="UpdateSpotOverlay"/> on release.</summary>
        private void UpdateHealLiveStroke()
        {
            if (_healLiveStrokePath == null || _boundVm == null)
            {
                return;
            }
            RawEditParameters? edit = _boundVm.SelectedPhoto?.EditParameters;
            if (edit == null || _activeSpot == null || _activeSpot.Points.Count == 0)
            {
                _healLiveStrokePath.IsVisible = false;
                return;
            }
            int srcW = _boundVm.SpotSourcePixelWidth;
            int srcH = _boundVm.SpotSourcePixelHeight;
            if (srcW <= 0 || srcH <= 0)
            {
                _healLiveStrokePath.IsVisible = false;
                return;
            }
            float aspect = srcW / (float)Math.Max(1, srcH);
            double r = SpotCoordinateMapper.NativeRadiusPixels(_activeSpot.Size, aspect, srcW);
            var canvasPoints = new List<HealStrokeGeometry.Point>(_activeSpot.Points.Count);
            for (int i = 0; i < _activeSpot.Points.Count; i++)
            {
                (double cx, double cy) = SpotCoordinateMapper.PlaneToCanvasPixels(
                    edit, _activeSpot.Points[i].X, _activeSpot.Points[i].Y, srcW, srcH);
                canvasPoints.Add(new HealStrokeGeometry.Point(cx, cy));
            }
            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            _healLiveStrokePath.Data = BuildGeometry(HealStrokeGeometry.BuildContour(canvasPoints, r));
            _healLiveStrokePath.StrokeThickness = Math.Max(1.0, 1.4 * scaleInv);
            _healLiveStrokePath.IsVisible = true;
        }

        private void HideHealLiveStroke()
        {
            if (_healLiveStrokePath != null)
            {
                _healLiveStrokePath.IsVisible = false;
                _healLiveStrokePath.Data = null;
            }
            if (_healSourceConnector != null)
            {
                _healSourceConnector.IsVisible = false;
            }
        }

        /// <summary>
        /// The heal brush cursor: a crosshair inside the outer brush-size
        /// circle and a dashed feather ring, sized in canvas pixels so the
        /// stage transform keeps it accurate at every zoom.
        /// </summary>
        private void UpdateHealCursorVisual()
        {
            if (_healBrushCursorOuter == null || _healBrushCursorInner == null)
            {
                return;
            }
            int srcW = _boundVm?.SpotSourcePixelWidth ?? 0;
            int srcH = _boundVm?.SpotSourcePixelHeight ?? 0;
            PhotoEditorViewModel? vm = _boundVm;
            bool show = vm != null && vm.IsSpotMode &&
                _isPointerInsideViewport && _appliedScale > 0 &&
                srcW > 0 && srcH > 0 &&
                vm.ReferencePixelWidth > 0 && vm.ReferencePixelHeight > 0;
            if (!show || vm == null)
            {
                _healBrushCursorOuter.IsVisible = false;
                _healBrushCursorInner.IsVisible = false;
                if (_healBrushCursorHoriz != null) _healBrushCursorHoriz.IsVisible = false;
                if (_healBrushCursorVert != null) _healBrushCursorVert.IsVisible = false;
                return;
            }

            float aspect = srcW / (float)Math.Max(1, srcH);
            double rPx = Math.Max(3.0, SpotCoordinateMapper.NativeRadiusPixels(
                vm.SpotSize * 0.001f, aspect, srcW));
            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            double strokeW = Math.Max(0.8, 1.3 * scaleInv);

            _healBrushCursorOuter.IsVisible = true;
            _healBrushCursorOuter.Width = Math.Max(6.0, rPx * 2.0);
            _healBrushCursorOuter.Height = Math.Max(6.0, rPx * 2.0);
            _healBrushCursorOuter.StrokeThickness = strokeW;
            Canvas.SetLeft(_healBrushCursorOuter, _lastHoverImgPt.X - rPx);
            Canvas.SetTop(_healBrushCursorOuter, _lastHoverImgPt.Y - rPx);

            double feather = Math.Clamp(vm.SpotFeather / 100.0, 0.02, 1.0);
            double innerR = rPx * Math.Max(0.05, 1.0 - feather);
            _healBrushCursorInner.IsVisible = feather < 0.98;
            _healBrushCursorInner.Width = Math.Max(4.0, innerR * 2.0);
            _healBrushCursorInner.Height = Math.Max(4.0, innerR * 2.0);
            _healBrushCursorInner.StrokeThickness = strokeW * 0.85;
            Canvas.SetLeft(_healBrushCursorInner, _lastHoverImgPt.X - innerR);
            Canvas.SetTop(_healBrushCursorInner, _lastHoverImgPt.Y - innerR);

            double crossHalf = Math.Clamp(6.0 * scaleInv, 2.5, Math.Max(2.5, rPx * 0.55));
            double crossStroke = Math.Max(1.0, 1.6 * scaleInv);
            if (_healBrushCursorHoriz != null)
            {
                _healBrushCursorHoriz.IsVisible = true;
                _healBrushCursorHoriz.StartPoint = new Point(_lastHoverImgPt.X - crossHalf, _lastHoverImgPt.Y);
                _healBrushCursorHoriz.EndPoint = new Point(_lastHoverImgPt.X + crossHalf, _lastHoverImgPt.Y);
                _healBrushCursorHoriz.StrokeThickness = crossStroke;
            }
            if (_healBrushCursorVert != null)
            {
                _healBrushCursorVert.IsVisible = true;
                _healBrushCursorVert.StartPoint = new Point(_lastHoverImgPt.X, _lastHoverImgPt.Y - crossHalf);
                _healBrushCursorVert.EndPoint = new Point(_lastHoverImgPt.X, _lastHoverImgPt.Y + crossHalf);
                _healBrushCursorVert.StrokeThickness = crossStroke;
            }
        }

        private static Geometry BuildGeometry(IReadOnlyList<HealStrokeGeometry.Point> contour)
        {
            var geometry = new StreamGeometry();
            if (contour.Count == 0)
            {
                return geometry;
            }
            using StreamGeometryContext ctx = geometry.Open();
            ctx.BeginFigure(new Point(contour[0].X, contour[0].Y), isFilled: true);
            for (int i = 1; i < contour.Count; i++)
            {
                ctx.LineTo(new Point(contour[i].X, contour[i].Y));
            }
            ctx.EndFigure(true);
            return geometry;
        }
    }
}
