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
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;

namespace Fujify.Views
{
    public partial class PhotoEditorView
    {
        private enum MaskDragMode
        {
            None,
            BrushStroke,
            LinearNew,
            LinearStart,
            LinearEnd,
            LinearMove,
            RadialNew,
            RadialCenter,
            RadialAxisX,
            RadialAxisY,
            RadialRotate,
            SpotStroke,
            RedEyeDrag,
            LensBlurStroke
        }

        private Canvas? _maskOverlayCanvas;
        private Polyline? _maskLiveStrokePreview;
        private Line? _maskLinearStemLine, _maskLinearStartLine, _maskLinearEndLine;
        private Border? _maskLinearPinCenter, _maskLinearPinStart, _maskLinearPinEnd;
        private Ellipse? _maskRadialOuterEllipse, _maskRadialInnerEllipse;
        private Border? _maskRadialPinCenter, _maskRadialHandleX, _maskRadialHandleY, _maskRadialHandleRotate;
        private Ellipse? _maskBrushCursorOuter, _maskBrushCursorInner;
        private Line? _maskBrushCursorHoriz, _maskBrushCursorVert;

        private MaskDragMode _activeMaskDrag = MaskDragMode.None;
        private MaskComponent? _draggingMaskComp;
        private MaskBrushStroke? _activeBrushStroke;
        private Point _maskDragStartDispPt;
        private float _maskOrigX1, _maskOrigY1, _maskOrigX2, _maskOrigY2;
        private float _maskOrigAngleDeg;
        private Point _lastHoverImgPt = new(-1, -1);
        private bool _isPointerInsideViewport;
        private bool _isAltEraseHeld;
        private SpotAdjustment? _activeSpot;
        private MaskStrokePoint? _pendingSpotSourcePt;
        private float _redEyeStartUx, _redEyeStartUy, _redEyeCurUx, _redEyeCurUy;
        private MaskBrushStroke? _activeLensBlurStroke;
        private MaskStrokePoint? _lastBrushUncroppedPt;

        private void InitializeMaskOverlayControls()
        {
            _maskOverlayCanvas = this.FindControl<Canvas>("MaskOverlayCanvas");
            _maskLiveStrokePreview = this.FindControl<Polyline>("MaskLiveStrokePreview");
            _maskLinearStemLine = this.FindControl<Line>("MaskLinearStemLine");
            _maskLinearStartLine = this.FindControl<Line>("MaskLinearStartLine");
            _maskLinearEndLine = this.FindControl<Line>("MaskLinearEndLine");
            _maskLinearPinCenter = this.FindControl<Border>("MaskLinearPinCenter");
            _maskLinearPinStart = this.FindControl<Border>("MaskLinearPinStart");
            _maskLinearPinEnd = this.FindControl<Border>("MaskLinearPinEnd");
            _maskRadialOuterEllipse = this.FindControl<Ellipse>("MaskRadialOuterEllipse");
            _maskRadialInnerEllipse = this.FindControl<Ellipse>("MaskRadialInnerEllipse");
            _maskRadialPinCenter = this.FindControl<Border>("MaskRadialPinCenter");
            _maskRadialHandleX = this.FindControl<Border>("MaskRadialHandleX");
            _maskRadialHandleY = this.FindControl<Border>("MaskRadialHandleY");
            _maskRadialHandleRotate = this.FindControl<Border>("MaskRadialHandleRotate");
            _maskBrushCursorOuter = this.FindControl<Ellipse>("MaskBrushCursorOuter");
            _maskBrushCursorInner = this.FindControl<Ellipse>("MaskBrushCursorInner");
            _maskBrushCursorHoriz = this.FindControl<Line>("MaskBrushCursorHoriz");
            _maskBrushCursorVert = this.FindControl<Line>("MaskBrushCursorVert");

            if (_viewportHost != null)
            {
                _viewportHost.PointerExited += (_, _) =>
                {
                    _isPointerInsideViewport = false;
                    UpdateBrushCursorVisual();
                };
            }
        }

        private void UpdateMaskOverlay()
        {
            UpdateSpotOverlay();
            if (_maskOverlayCanvas == null) return;
            if (_boundVm == null || !_boundVm.IsMaskMode || _boundVm.ReferencePixelWidth <= 0 || _boundVm.ReferencePixelHeight <= 0)
            {
                _maskOverlayCanvas.IsVisible = false;
                return;
            }

            _maskOverlayCanvas.IsVisible = true;
            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            _maskOverlayCanvas.Width = refW;
            _maskOverlayCanvas.Height = refH;

            HideGradientOverlays();
            UpdateBrushCursorVisual();

            var activeComp = _boundVm.SelectedMaskComponent?.Model;
            if (activeComp == null || !activeComp.IsEnabled) return;

            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            double pinSz = Math.Clamp(12.0 * scaleInv, 5.0, 28.0);
            double strokeW = Math.Max(1.0, 1.5 * scaleInv);

            if (activeComp.Type == MaskComponentType.LinearGradient)
            {
                var (sdx, sdy) = _boundVm.UncroppedToDisplayedNormalized(activeComp.StartX, activeComp.StartY);
                var (edx, edy) = _boundVm.UncroppedToDisplayedNormalized(activeComp.EndX, activeComp.EndY);
                double sx = sdx * refW, sy = sdy * refH;
                double ex = edx * refW, ey = edy * refH;
                double mx = (sx + ex) * 0.5, my = (sy + ey) * 0.5;

                double vx = ex - sx, vy = ey - sy;
                double len = Math.Sqrt(vx * vx + vy * vy);
                double px = len > 1e-3 ? -vy / len : 1.0;
                double py = len > 1e-3 ? vx / len : 0.0;
                double guideHalf = Math.Max(refW, refH) * 0.65;

                SetOverlayLine(_maskLinearStemLine, sx, sy, ex, ey, strokeW);
                SetOverlayLine(_maskLinearStartLine, sx - px * guideHalf, sy - py * guideHalf, sx + px * guideHalf, sy + py * guideHalf, strokeW);
                SetOverlayLine(_maskLinearEndLine, ex - px * guideHalf, ey - py * guideHalf, ex + px * guideHalf, ey + py * guideHalf, strokeW);

                PlaceRoundPin(_maskLinearPinStart, sx, sy, pinSz * 0.85, strokeW);
                PlaceRoundPin(_maskLinearPinCenter, mx, my, pinSz * 1.1, strokeW);
                PlaceRoundPin(_maskLinearPinEnd, ex, ey, pinSz * 0.85, strokeW);
            }
            else if (activeComp.Type == MaskComponentType.RadialGradient)
            {
                var (cdx, cdy) = _boundVm.UncroppedToDisplayedNormalized(activeComp.CenterX, activeComp.CenterY);
                var (uncropScaleX, uncropScaleY) = _boundVm.GetMaskUncropDisplayScale();

                double cx = cdx * refW;
                double cy = cdy * refH;
                double rx = activeComp.RadiusX * uncropScaleX * refW;
                double ry = activeComp.RadiusY * uncropScaleY * refH;

                double rad = activeComp.AngleDeg * Math.PI / 180.0;
                double cos = Math.Cos(rad), sin = Math.Sin(rad);

                if (_maskRadialOuterEllipse != null)
                {
                    _maskRadialOuterEllipse.IsVisible = true;
                    _maskRadialOuterEllipse.Width = Math.Max(2, rx * 2.0);
                    _maskRadialOuterEllipse.Height = Math.Max(2, ry * 2.0);
                    _maskRadialOuterEllipse.StrokeThickness = strokeW;
                    _maskRadialOuterEllipse.RenderTransformOrigin = RelativePoint.Center;
                    _maskRadialOuterEllipse.RenderTransform = new RotateTransform(activeComp.AngleDeg);
                    Canvas.SetLeft(_maskRadialOuterEllipse, cx - rx);
                    Canvas.SetTop(_maskRadialOuterEllipse, cy - ry);
                }

                double featherFrac = Math.Clamp(activeComp.Feather / 100.0, 0.01, 1.0);
                double innerFrac = Math.Max(0.02, 1.0 - featherFrac);
                if (_maskRadialInnerEllipse != null)
                {
                    double irx = rx * innerFrac;
                    double iry = ry * innerFrac;
                    _maskRadialInnerEllipse.IsVisible = featherFrac < 0.98;
                    _maskRadialInnerEllipse.Width = Math.Max(2, irx * 2.0);
                    _maskRadialInnerEllipse.Height = Math.Max(2, iry * 2.0);
                    _maskRadialInnerEllipse.StrokeThickness = strokeW * 0.85;
                    _maskRadialInnerEllipse.RenderTransformOrigin = RelativePoint.Center;
                    _maskRadialInnerEllipse.RenderTransform = new RotateTransform(activeComp.AngleDeg);
                    Canvas.SetLeft(_maskRadialInnerEllipse, cx - irx);
                    Canvas.SetTop(_maskRadialInnerEllipse, cy - iry);
                }

                double hx = cx + cos * rx;
                double hy = cy + sin * rx;
                double vxPos = cx - sin * ry;
                double vyPos = cy + cos * ry;
                double rotOffset = 22.0 * scaleInv;
                double rxh = cx + cos * (rx + rotOffset);
                double ryh = cy + sin * (rx + rotOffset);

                PlaceRoundPin(_maskRadialPinCenter, cx, cy, pinSz * 1.1, strokeW);
                PlaceRoundPin(_maskRadialHandleX, hx, hy, pinSz * 0.85, strokeW);
                PlaceRoundPin(_maskRadialHandleY, vxPos, vyPos, pinSz * 0.85, strokeW);
                PlaceRoundPin(_maskRadialHandleRotate, rxh, ryh, pinSz * 0.85, strokeW);
            }
        }

        private void HideGradientOverlays()
        {
            if (_maskLinearStemLine != null) _maskLinearStemLine.IsVisible = false;
            if (_maskLinearStartLine != null) _maskLinearStartLine.IsVisible = false;
            if (_maskLinearEndLine != null) _maskLinearEndLine.IsVisible = false;
            if (_maskLinearPinCenter != null) _maskLinearPinCenter.IsVisible = false;
            if (_maskLinearPinStart != null) _maskLinearPinStart.IsVisible = false;
            if (_maskLinearPinEnd != null) _maskLinearPinEnd.IsVisible = false;
            if (_maskRadialOuterEllipse != null) _maskRadialOuterEllipse.IsVisible = false;
            if (_maskRadialInnerEllipse != null) _maskRadialInnerEllipse.IsVisible = false;
            if (_maskRadialPinCenter != null) _maskRadialPinCenter.IsVisible = false;
            if (_maskRadialHandleX != null) _maskRadialHandleX.IsVisible = false;
            if (_maskRadialHandleY != null) _maskRadialHandleY.IsVisible = false;
            if (_maskRadialHandleRotate != null) _maskRadialHandleRotate.IsVisible = false;
        }

        private void UpdateBrushCursorVisual()
        {
            if (_maskBrushCursorOuter == null || _maskBrushCursorInner == null) return;
            if (_boundVm == null || !_boundVm.IsMaskMode || _boundVm.ActiveMaskTool != MaskComponentType.Brush ||
                !_isPointerInsideViewport || _boundVm.ReferencePixelWidth <= 0 || _boundVm.ReferencePixelHeight <= 0)
            {
                _maskBrushCursorOuter.IsVisible = false;
                _maskBrushCursorInner.IsVisible = false;
                if (_maskBrushCursorHoriz != null) _maskBrushCursorHoriz.IsVisible = false;
                if (_maskBrushCursorVert != null) _maskBrushCursorVert.IsVisible = false;
                return;
            }

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            var (sx, sy) = _boundVm.GetMaskUncropDisplayScale();
            double uncropMin = Math.Min(refW * sx, refH * sy);

            double rPx = _boundVm.BrushRadiusNorm * uncropMin;
            double scaleInv = 1.0 / Math.Max(0.05, _appliedScale);
            double strokeW = Math.Max(0.8, 1.3 * scaleInv);

            _maskBrushCursorOuter.IsVisible = true;
            _maskBrushCursorOuter.Width = Math.Max(4, rPx * 2.0);
            _maskBrushCursorOuter.Height = Math.Max(4, rPx * 2.0);
            _maskBrushCursorOuter.StrokeThickness = strokeW;
            Canvas.SetLeft(_maskBrushCursorOuter, _lastHoverImgPt.X - rPx);
            Canvas.SetTop(_maskBrushCursorOuter, _lastHoverImgPt.Y - rPx);

            double feather = Math.Clamp(_boundVm.BrushFeather / 100.0, 0.02, 1.0);
            double innerR = rPx * Math.Max(0.05, 1.0 - feather);
            _maskBrushCursorInner.IsVisible = feather < 0.98;
            _maskBrushCursorInner.Width = Math.Max(2, innerR * 2.0);
            _maskBrushCursorInner.Height = Math.Max(2, innerR * 2.0);
            _maskBrushCursorInner.StrokeThickness = strokeW * 0.85;
            Canvas.SetLeft(_maskBrushCursorInner, _lastHoverImgPt.X - innerR);
            Canvas.SetTop(_maskBrushCursorInner, _lastHoverImgPt.Y - innerR);

            double crossHalf = Math.Clamp(5.0 * scaleInv, 2.0, Math.Max(2.0, rPx * 0.55));
            double crossStroke = Math.Max(1.0, 1.6 * scaleInv);
            if (_maskBrushCursorHoriz != null)
            {
                _maskBrushCursorHoriz.IsVisible = true;
                _maskBrushCursorHoriz.StartPoint = new Point(_lastHoverImgPt.X - crossHalf, _lastHoverImgPt.Y);
                _maskBrushCursorHoriz.EndPoint = new Point(_lastHoverImgPt.X + crossHalf, _lastHoverImgPt.Y);
                _maskBrushCursorHoriz.StrokeThickness = crossStroke;
            }
            if (_maskBrushCursorVert != null)
            {
                _maskBrushCursorVert.IsVisible = !_isAltEraseHeld;
                _maskBrushCursorVert.StartPoint = new Point(_lastHoverImgPt.X, _lastHoverImgPt.Y - crossHalf);
                _maskBrushCursorVert.EndPoint = new Point(_lastHoverImgPt.X, _lastHoverImgPt.Y + crossHalf);
                _maskBrushCursorVert.StrokeThickness = crossStroke;
            }
        }

        private static void SetOverlayLine(Line? line, double x1, double y1, double x2, double y2, double thickness)
        {
            if (line == null) return;
            line.IsVisible = true;
            line.StartPoint = new Point(x1, y1);
            line.EndPoint = new Point(x2, y2);
            line.StrokeThickness = thickness;
        }

        private static void PlaceRoundPin(Border? border, double cx, double cy, double size, double borderThickness)
        {
            if (border == null) return;
            border.IsVisible = true;
            border.Width = size;
            border.Height = size;
            border.CornerRadius = new CornerRadius(size * 0.5);
            border.BorderThickness = new Thickness(borderThickness);
            Canvas.SetLeft(border, cx - size * 0.5);
            Canvas.SetTop(border, cy - size * 0.5);
        }

        private MaskDragMode HitTestMaskHandle(Point imgPt, int refW, int refH, out MaskComponent? targetComp)
        {
            targetComp = null;
            if (_boundVm == null || refW <= 0 || refH <= 0) return MaskDragMode.None;

            var comp = _boundVm.SelectedMaskComponent?.Model;
            if (comp == null || !comp.IsEnabled || _boundVm.IsAppendingToSelectedMask) return MaskDragMode.None;

            double tol = 14.0 / Math.Max(0.05, _appliedScale);
            if (comp.Type == MaskComponentType.LinearGradient)
            {
                var (sdx, sdy) = _boundVm.UncroppedToDisplayedNormalized(comp.StartX, comp.StartY);
                var (edx, edy) = _boundVm.UncroppedToDisplayedNormalized(comp.EndX, comp.EndY);
                double sx = sdx * refW, sy = sdy * refH;
                double ex = edx * refW, ey = edy * refH;
                double mx = (sx + ex) * 0.5, my = (sy + ey) * 0.5;

                if (Hypot(imgPt.X - sx, imgPt.Y - sy) <= tol) { targetComp = comp; return MaskDragMode.LinearStart; }
                if (Hypot(imgPt.X - ex, imgPt.Y - ey) <= tol) { targetComp = comp; return MaskDragMode.LinearEnd; }
                if (Hypot(imgPt.X - mx, imgPt.Y - my) <= tol * 1.2) { targetComp = comp; return MaskDragMode.LinearMove; }
            }
            else if (comp.Type == MaskComponentType.RadialGradient)
            {
                var (cdx, cdy) = _boundVm.UncroppedToDisplayedNormalized(comp.CenterX, comp.CenterY);
                var (uncropScaleX, uncropScaleY) = _boundVm.GetMaskUncropDisplayScale();
                double cx = cdx * refW, cy = cdy * refH;
                double rx = comp.RadiusX * uncropScaleX * refW;
                double ry = comp.RadiusY * uncropScaleY * refH;
                double rad = comp.AngleDeg * Math.PI / 180.0;
                double cos = Math.Cos(rad), sin = Math.Sin(rad);
                double rotOffset = 22.0 / Math.Max(0.05, _appliedScale);

                if (Hypot(imgPt.X - cx, imgPt.Y - cy) <= tol * 1.2) { targetComp = comp; return MaskDragMode.RadialCenter; }
                if (Hypot(imgPt.X - (cx + cos * rx), imgPt.Y - (cy + sin * rx)) <= tol) { targetComp = comp; return MaskDragMode.RadialAxisX; }
                if (Hypot(imgPt.X - (cx - sin * ry), imgPt.Y - (cy + cos * ry)) <= tol) { targetComp = comp; return MaskDragMode.RadialAxisY; }
                if (Hypot(imgPt.X - (cx + cos * (rx + rotOffset)), imgPt.Y - (cy + sin * (rx + rotOffset))) <= tol) { targetComp = comp; return MaskDragMode.RadialRotate; }
            }

            return MaskDragMode.None;
        }

        private bool TryHandleMaskPointerPressed(PointerPressedEventArgs e, Point vpPos)
        {
            if (_boundVm == null || _viewportHost == null || _appliedScale <= 0) return false;
            bool isRetouchTool = _boundVm.IsSpotMode || _boundVm.IsRedEyeMode || _boundVm.IsLensBlurBrushActive;
            if (!_boundVm.IsMaskMode && !isRetouchTool) return false;

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0) return false;

            Point imgPt = new((vpPos.X - _panX) / _appliedScale, (vpPos.Y - _panY) / _appliedScale);
            float dx = (float)Math.Clamp(imgPt.X / refW, 0.0, 1.0);
            float dy = (float)Math.Clamp(imgPt.Y / refH, 0.0, 1.0);
            var (ux, uy) = _boundVm.DisplayedNormalizedToUncropped(dx, dy);

            if (_boundVm.IsSpotMode)
            {
                if ((e.KeyModifiers & KeyModifiers.Alt) != 0)
                {
                    _pendingSpotSourcePt = new MaskStrokePoint(ux, uy);
                    _boundVm.NotifyRetouchSourcePicked();
                    e.Handled = true;
                    return true;
                }
                _activeSpot = _boundVm.StartSpotAtNormalized(ux, uy, _pendingSpotSourcePt?.X, _pendingSpotSourcePt?.Y);
                _pendingSpotSourcePt = null;
                _activeMaskDrag = MaskDragMode.SpotStroke;
                e.Pointer.Capture(_viewportHost);
                e.Handled = true;
                return true;
            }

            if (_boundVm.IsRedEyeMode)
            {
                _redEyeStartUx = _redEyeCurUx = ux;
                _redEyeStartUy = _redEyeCurUy = uy;
                _activeMaskDrag = MaskDragMode.RedEyeDrag;
                e.Pointer.Capture(_viewportHost);
                e.Handled = true;
                return true;
            }

            if (_boundVm.IsLensBlurBrushActive)
            {
                _activeLensBlurStroke = _boundVm.StartLensBlurStrokeNormalized(ux, uy);
                _activeMaskDrag = MaskDragMode.LensBlurStroke;
                e.Pointer.Capture(_viewportHost);
                e.Handled = true;
                return true;
            }

            // Check handles on active gradient first
            var handleHit = HitTestMaskHandle(imgPt, refW, refH, out var hitComp);
            if (handleHit != MaskDragMode.None && hitComp != null)
            {
                _activeMaskDrag = handleHit;
                _draggingMaskComp = hitComp;
                _maskDragStartDispPt = imgPt;
                if (handleHit is MaskDragMode.LinearStart or MaskDragMode.LinearEnd or MaskDragMode.LinearMove)
                {
                    _maskOrigX1 = hitComp.StartX;
                    _maskOrigY1 = hitComp.StartY;
                    _maskOrigX2 = hitComp.EndX;
                    _maskOrigY2 = hitComp.EndY;
                }
                else
                {
                    _maskOrigX1 = hitComp.CenterX;
                    _maskOrigY1 = hitComp.CenterY;
                    _maskOrigX2 = hitComp.RadiusX;
                    _maskOrigY2 = hitComp.RadiusY;
                    _maskOrigAngleDeg = hitComp.AngleDeg;
                }
                _boundVm.BeginMaskInteraction();
                e.Pointer.Capture(_viewportHost);
                e.Handled = true;
                return true;
            }

            // Otherwise use active mask tool
            switch (_boundVm.ActiveMaskTool)
            {
                case MaskComponentType.LuminanceRange:
                case MaskComponentType.ColorRange:
                    _boundVm.SampleAndApplyRangeAt(ux, uy);
                    UpdateMaskOverlay();
                    e.Handled = true;
                    return true;

                case MaskComponentType.ObjectSelection:
                    _boundVm.AddObjectHintAt(ux, uy);
                    UpdateMaskOverlay();
                    e.Handled = true;
                    return true;

                case MaskComponentType.Brush:
                {
                    bool altErase = (e.KeyModifiers & KeyModifiers.Alt) != 0 || _isAltEraseHeld;
                    bool shiftLine = (e.KeyModifiers & KeyModifiers.Shift) != 0 && _lastBrushUncroppedPt.HasValue;
                    _isAltEraseHeld = altErase;
                    float pressure = e.GetCurrentPoint(_viewportHost).Properties.Pressure;
                    if (pressure <= 0.001f || float.IsNaN(pressure)) pressure = 1f;
                    if (shiftLine && _lastBrushUncroppedPt.HasValue)
                    {
                        var prev = _lastBrushUncroppedPt.Value;
                        _activeBrushStroke = _boundVm.StartNewBrushStroke(prev.X, prev.Y, altErase, pressure);
                        _activeBrushStroke.Points.Add(new MaskStrokePoint(ux, uy));
                        _activeBrushStroke.Pressures.Add(pressure);
                    }
                    else
                    {
                        _activeBrushStroke = _boundVm.StartNewBrushStroke(ux, uy, altErase, pressure);
                    }
                    _lastBrushUncroppedPt = new MaskStrokePoint(ux, uy);
                    _activeMaskDrag = MaskDragMode.BrushStroke;
                    if (_maskLiveStrokePreview != null)
                    {
                        if (_activeBrushStroke.IsEraser || _boundVm.ShowMaskOverlay)
                        {
                            _maskLiveStrokePreview.IsVisible = false;
                        }
                        else
                        {
                            var (sx, sy) = _boundVm.GetMaskUncropDisplayScale();
                            double uncropMin = Math.Min(refW * sx, refH * sy);
                            _maskLiveStrokePreview.Stroke = new SolidColorBrush(Color.Parse("#B8FF3848"));
                            _maskLiveStrokePreview.StrokeThickness = Math.Max(2.0, _activeBrushStroke.RadiusNorm * uncropMin * 2.0);
                            _maskLiveStrokePreview.Points = new List<Point> { imgPt };
                            _maskLiveStrokePreview.IsVisible = true;
                        }
                    }
                    _boundVm.ScheduleMaskDragPreviewRender();
                    UpdateBrushCursorVisual();
                    e.Pointer.Capture(_viewportHost);
                    e.Handled = true;
                    return true;
                }

                case MaskComponentType.LinearGradient:
                {
                    var comp = _boundVm.CreateMaskWithComponent(MaskComponentType.LinearGradient, MaskBooleanOp.Add, initializeDefaults: false);
                    comp.StartX = ux;
                    comp.StartY = uy;
                    comp.EndX = ux;
                    comp.EndY = Math.Clamp(uy + 0.02f, 0f, 1f);
                    _draggingMaskComp = comp;
                    _activeMaskDrag = MaskDragMode.LinearNew;
                    UpdateMaskOverlay();
                    _boundVm.ScheduleMaskDragPreviewRender();
                    e.Pointer.Capture(_viewportHost);
                    e.Handled = true;
                    return true;
                }

                case MaskComponentType.RadialGradient:
                {
                    var comp = _boundVm.CreateMaskWithComponent(MaskComponentType.RadialGradient, MaskBooleanOp.Add, initializeDefaults: false);
                    comp.CenterX = ux;
                    comp.CenterY = uy;
                    comp.RadiusX = 0.02f;
                    comp.RadiusY = 0.02f;
                    comp.AngleDeg = 0f;
                    _draggingMaskComp = comp;
                    _activeMaskDrag = MaskDragMode.RadialNew;
                    UpdateMaskOverlay();
                    _boundVm.ScheduleMaskDragPreviewRender();
                    e.Pointer.Capture(_viewportHost);
                    e.Handled = true;
                    return true;
                }
            }

            return false;
        }

        private bool TryHandleMaskPointerMoved(PointerEventArgs e, Point vpPos)
        {
            if (_boundVm == null || _viewportHost == null || _appliedScale <= 0) return false;
            bool isRetouchTool = _boundVm.IsSpotMode || _boundVm.IsRedEyeMode || _boundVm.IsLensBlurBrushActive;
            if (!_boundVm.IsMaskMode && !isRetouchTool && _activeMaskDrag == MaskDragMode.None) return false;

            int refW = _boundVm.ReferencePixelWidth;
            int refH = _boundVm.ReferencePixelHeight;
            if (refW <= 0 || refH <= 0) return false;

            Point imgPt = new((vpPos.X - _panX) / _appliedScale, (vpPos.Y - _panY) / _appliedScale);
            _isPointerInsideViewport = true;
            _lastHoverImgPt = imgPt;
            _isAltEraseHeld = (e.KeyModifiers & KeyModifiers.Alt) != 0;

            if (_activeMaskDrag != MaskDragMode.None)
            {
                float dx = (float)Math.Clamp(imgPt.X / refW, 0.0, 1.0);
                float dy = (float)Math.Clamp(imgPt.Y / refH, 0.0, 1.0);
                var (ux, uy) = _boundVm.DisplayedNormalizedToUncropped(dx, dy);

                if (_activeMaskDrag == MaskDragMode.SpotStroke && _activeSpot != null)
                {
                    var pts = _activeSpot.Points;
                    if (pts.Count == 0 || Hypot(ux - pts[^1].X, uy - pts[^1].Y) >= MathF.Max(0.002f, _activeSpot.Size * 0.25f))
                    {
                        pts.Add(new MaskStrokePoint(ux, uy));
                    }
                    e.Handled = true;
                    return true;
                }

                if (_activeMaskDrag == MaskDragMode.RedEyeDrag)
                {
                    _redEyeCurUx = ux;
                    _redEyeCurUy = uy;
                    e.Handled = true;
                    return true;
                }

                if (_activeMaskDrag == MaskDragMode.LensBlurStroke && _activeLensBlurStroke != null)
                {
                    var pts = _activeLensBlurStroke.Points;
                    if (pts.Count == 0 || Hypot(ux - pts[^1].X, uy - pts[^1].Y) >= MathF.Max(0.002f, _activeLensBlurStroke.RadiusNorm * 0.20f))
                    {
                        pts.Add(new MaskStrokePoint(ux, uy));
                    }
                    e.Handled = true;
                    return true;
                }

                if (_activeMaskDrag == MaskDragMode.BrushStroke && _activeBrushStroke != null)
                {
                    var pts = _activeBrushStroke.Points;
                    if (pts.Count == 0 || Hypot(ux - pts[^1].X, uy - pts[^1].Y) >= _activeBrushStroke.RadiusNorm * 0.14f)
                    {
                        float pressure = e.GetCurrentPoint(_viewportHost).Properties.Pressure;
                        if (pressure <= 0.001f || float.IsNaN(pressure)) pressure = 1f;
                        pts.Add(new MaskStrokePoint(ux, uy));
                        _activeBrushStroke.Pressures.Add(pressure);
                        _lastBrushUncroppedPt = new MaskStrokePoint(ux, uy);
                        if (_maskLiveStrokePreview != null && _maskLiveStrokePreview.IsVisible)
                        {
                            var poly = new List<Point>(_maskLiveStrokePreview.Points) { imgPt };
                            _maskLiveStrokePreview.Points = poly;
                        }
                        _boundVm.ScheduleMaskDragPreviewRender();
                    }
                    UpdateBrushCursorVisual();
                    e.Handled = true;
                    return true;
                }

                if (_draggingMaskComp != null)
                {
                    if (_activeMaskDrag == MaskDragMode.LinearNew || _activeMaskDrag == MaskDragMode.LinearEnd)
                    {
                        _draggingMaskComp.EndX = ux;
                        _draggingMaskComp.EndY = uy;
                    }
                    else if (_activeMaskDrag == MaskDragMode.LinearStart)
                    {
                        _draggingMaskComp.StartX = ux;
                        _draggingMaskComp.StartY = uy;
                    }
                    else if (_activeMaskDrag == MaskDragMode.LinearMove)
                    {
                        var (sux, suy) = _boundVm.DisplayedNormalizedToUncropped(
                            (float)Math.Clamp(_maskDragStartDispPt.X / refW, 0, 1),
                            (float)Math.Clamp(_maskDragStartDispPt.Y / refH, 0, 1));
                        float ddx = ux - sux;
                        float ddy = uy - suy;
                        _draggingMaskComp.StartX = _maskOrigX1 + ddx;
                        _draggingMaskComp.StartY = _maskOrigY1 + ddy;
                        _draggingMaskComp.EndX = _maskOrigX2 + ddx;
                        _draggingMaskComp.EndY = _maskOrigY2 + ddy;
                    }
                    else if (_activeMaskDrag == MaskDragMode.RadialNew)
                    {
                        _draggingMaskComp.RadiusX = MathF.Max(0.02f, MathF.Abs(ux - _draggingMaskComp.CenterX));
                        _draggingMaskComp.RadiusY = MathF.Max(0.02f, MathF.Abs(uy - _draggingMaskComp.CenterY));
                    }
                    else if (_activeMaskDrag == MaskDragMode.RadialCenter)
                    {
                        _draggingMaskComp.CenterX = ux;
                        _draggingMaskComp.CenterY = uy;
                    }
                    else if (_activeMaskDrag == MaskDragMode.RadialAxisX || _activeMaskDrag == MaskDragMode.RadialAxisY)
                    {
                        double rad = _draggingMaskComp.AngleDeg * Math.PI / 180.0;
                        double cos = Math.Cos(rad), sin = Math.Sin(rad);
                        double ox = ux - _draggingMaskComp.CenterX;
                        double oy = uy - _draggingMaskComp.CenterY;
                        double lx = Math.Abs(ox * cos + oy * sin);
                        double ly = Math.Abs(-ox * sin + oy * cos);
                        if (_activeMaskDrag == MaskDragMode.RadialAxisX)
                            _draggingMaskComp.RadiusX = (float)Math.Clamp(lx, 0.02, 1.5);
                        else
                            _draggingMaskComp.RadiusY = (float)Math.Clamp(ly, 0.02, 1.5);
                    }
                    else if (_activeMaskDrag == MaskDragMode.RadialRotate)
                    {
                        double ang = Math.Atan2(uy - _draggingMaskComp.CenterY, ux - _draggingMaskComp.CenterX) * 180.0 / Math.PI;
                        _draggingMaskComp.AngleDeg = (float)ang;
                    }

                    UpdateMaskOverlay();
                    _boundVm.ScheduleMaskDragPreviewRender();
                    e.Handled = true;
                    return true;
                }
            }

            if (!_isPointerDown)
            {
                UpdateBrushCursorVisual();
                var hoverHit = HitTestMaskHandle(imgPt, refW, refH, out _);
                if (hoverHit == MaskDragMode.RadialRotate)
                {
                    _viewportHost.Cursor = GetRotateCursor();
                }
                else if (hoverHit != MaskDragMode.None)
                {
                    _viewportHost.Cursor = new Cursor(StandardCursorType.SizeAll);
                }
                else if (_boundVm.ActiveMaskTool is MaskComponentType.LuminanceRange or MaskComponentType.ColorRange)
                {
                    _viewportHost.Cursor = new Cursor(StandardCursorType.Cross);
                }
                else if (_boundVm.ActiveMaskTool == MaskComponentType.Brush)
                {
                    _viewportHost.Cursor = new Cursor(StandardCursorType.Cross);
                }
                else
                {
                    _viewportHost.Cursor = new Cursor(StandardCursorType.Cross);
                }
            }

            return false;
        }

        private bool TryEndMaskDrag(IPointer? pointer)
        {
            if (_activeMaskDrag == MaskDragMode.None) return false;

            var finishedDrag = _activeMaskDrag;
            _activeMaskDrag = MaskDragMode.None;
            _draggingMaskComp = null;
            _activeBrushStroke = null;
            _activeSpot = null;
            _activeLensBlurStroke = null;
            if (pointer != null) pointer.Capture(null);
            if (_viewportHost != null) _viewportHost.Cursor = Cursor.Default;

            if (finishedDrag == MaskDragMode.RedEyeDrag && _boundVm != null)
            {
                float rx = MathF.Max(0.022f, MathF.Abs(_redEyeCurUx - _redEyeStartUx));
                float ry = MathF.Max(0.022f, MathF.Abs(_redEyeCurUy - _redEyeStartUy));
                _boundVm.AddRedEyeAtNormalized(_redEyeStartUx, _redEyeStartUy, rx, ry);
                return true;
            }

            if (finishedDrag is MaskDragMode.SpotStroke or MaskDragMode.LensBlurStroke && _boundVm != null)
            {
                _boundVm.CommitRetouchInteraction();
                return true;
            }

            _boundVm?.CommitMaskInteraction();
            UpdateMaskOverlay();
            return true;
        }
    }
}
