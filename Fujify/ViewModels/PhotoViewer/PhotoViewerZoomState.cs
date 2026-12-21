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
using Fujify.Services.PhotoEditor;
using Fujify.Views;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Pinch / pan / double-tap state of the shared full-screen photo viewer. The focal math,
    /// the zoom clamp and the pan clamp come from <see cref="ViewportPinchSession"/> and
    /// <see cref="ViewportFrameMath"/> (the editor viewport's implementation); this type only
    /// maps them onto the viewer's "fit is 1x, 100% is one image pixel per DIP" convention and
    /// exposes the result as a centred scale + translate the view applies as a render transform.
    /// Pure enough to test headlessly.
    /// </summary>
    public sealed class PhotoViewerZoomState
    {
        private const double Epsilon = 0.0001;

        private ViewportPinchSession? _pinch;
        private double _pinchStartZoom = 1.0;
        private double _viewportWidth;
        private double _viewportHeight;
        private int _imageWidth;
        private int _imageHeight;
        private double _fitZoom = 1.0;
        private double _zoom = 1.0;
        private double _panX;
        private double _panY;

        /// <summary>Image-to-DIP scale, 100% = one image pixel per DIP.</summary>
        public double Zoom => _zoom;

        /// <summary>Scale at which the whole image fits the viewport; the zoom floor.</summary>
        public double FitZoom => _fitZoom;

        /// <summary>Horizontal offset of the image centre from the viewport centre, in DIPs.</summary>
        public double PanX => _panX;

        /// <summary>Vertical offset of the image centre from the viewport centre, in DIPs.</summary>
        public double PanY => _panY;

        public bool IsZoomed => _zoom > _fitZoom + Epsilon;

        public bool HasMetrics => _viewportWidth > 0 && _viewportHeight > 0 && _imageWidth > 0 && _imageHeight > 0;

        /// <summary>
        /// Latches the viewport and the decoded image size. Called on open, on resize and when
        /// the preview decode replaces the thumbnail; it never keeps a zoom below the new fit.
        /// </summary>
        public void SetMetrics(double viewportWidth, double viewportHeight, int imageWidth, int imageHeight)
        {
            double previousFit = _fitZoom;
            bool wasAtFit = Math.Abs(_zoom - previousFit) <= Epsilon || _zoom < previousFit;

            _viewportWidth = Math.Max(0, viewportWidth);
            _viewportHeight = Math.Max(0, viewportHeight);
            _imageWidth = Math.Max(0, imageWidth);
            _imageHeight = Math.Max(0, imageHeight);

            if (!HasMetrics)
            {
                _fitZoom = 1.0;
                Reset();
                return;
            }

            _fitZoom = Math.Min(_viewportWidth / _imageWidth, _viewportHeight / _imageHeight);
            if (wasAtFit)
            {
                // A viewer that was showing the whole image keeps showing the whole image
                // when the viewport or the decoded bitmap changes size.
                _zoom = _fitZoom;
            }
            else if (_zoom < _fitZoom)
            {
                _zoom = _fitZoom;
            }

            ClampPan();
        }

        /// <summary>Returns to fit and re-centres the image.</summary>
        public void Reset()
        {
            _zoom = _fitZoom;
            _panX = 0;
            _panY = 0;
        }

        /// <summary>Starts one pinch from the currently applied zoom and pan.</summary>
        public bool BeginPinch(double viewportWidth, double viewportHeight, int imageWidth, int imageHeight)
        {
            SetMetrics(viewportWidth, viewportHeight, imageWidth, imageHeight);
            if (!HasMetrics)
            {
                return false;
            }

            var session = new ViewportPinchSession();
            if (!session.TryBegin(
                    _zoom, StagePanX, StagePanY, 1.0,
                    _viewportWidth, _viewportHeight, _imageWidth, _imageHeight))
            {
                return false;
            }

            _pinch = session;
            _pinchStartZoom = _zoom;
            return true;
        }

        /// <summary>
        /// Feeds the cumulative pinch scale. The lower bound is the fit scale (the viewer never
        /// zooms out past fit); the upper bound is the shared math's user-zoom cap.
        /// </summary>
        public bool ApplyPinch(double cumulativeScale, double originX, double originY)
        {
            if (_pinch == null || !double.IsFinite(cumulativeScale) || cumulativeScale <= 0)
            {
                return false;
            }

            double requested = _pinchStartZoom * cumulativeScale;
            double clamped = Math.Max(requested, _fitZoom);
            double sessionScale = _pinchStartZoom > 0 ? clamped / _pinchStartZoom : 1.0;

            if (!_pinch.TryApply(sessionScale, originX, originY, out ViewportPinchTarget target))
            {
                return false;
            }

            ApplyTarget(target.Zoom, target.PanX, target.PanY);
            return true;
        }

        /// <summary>Ends the pinch. Idempotent, like the underlying session.</summary>
        public bool EndPinch()
        {
            var session = _pinch;
            _pinch = null;
            return session != null && session.TryEnd(out _);
        }

        /// <summary>Applies an absolute zoom around a focus point through the same focal math.</summary>
        public bool ApplyZoom(double requestedZoom, double focusX, double focusY)
        {
            if (!HasMetrics)
            {
                return false;
            }

            if (!double.IsFinite(requestedZoom))
            {
                return false;
            }

            // The fit floor wins over the shared user-zoom cap: a small image in a large
            // viewport can fit above 100%, and an inverted clamp range would throw.
            double maxZoom = Math.Max(_fitZoom, ViewportFrameMath.MaxUserZoom);
            double target = Math.Clamp(requestedZoom, _fitZoom, maxZoom);
            if (Math.Abs(target - _zoom) <= Epsilon)
            {
                return false;
            }

            if (!BeginPinch(_viewportWidth, _viewportHeight, _imageWidth, _imageHeight))
            {
                return false;
            }

            bool applied = ApplyPinch(target / _zoom, focusX, focusY);
            EndPinch();
            return applied;
        }

        /// <summary>
        /// Double-tap: fit to 100% and back. 100% is one image pixel per DIP; an image whose fit
        /// is already at or above 100% stays at fit because the viewer never zooms out past it.
        /// </summary>
        public bool ToggleDoubleTap(double focusX, double focusY)
        {
            if (!HasMetrics)
            {
                return false;
            }

            if (IsZoomed)
            {
                Reset();
                return true;
            }

            return ApplyZoom(1.0, focusX, focusY);
        }

        /// <summary>Pans by a DIP delta, clamped to the zoomed image bounds.</summary>
        public void PanBy(double deltaX, double deltaY)
        {
            if (!IsZoomed || !HasMetrics)
            {
                _panX = 0;
                _panY = 0;
                return;
            }

            double stageX = StagePanX + deltaX;
            double stageY = StagePanY + deltaY;
            ViewportFrameMath.ClampPanOffset(
                _viewportWidth, _viewportHeight, _imageWidth, _imageHeight, _zoom,
                ref stageX, ref stageY);
            _panX = stageX - CenteringOffsetX;
            _panY = stageY - CenteringOffsetY;
        }

        /// <summary>The fitted on-screen content size at 1x, in DIPs (used by the slide/metrics).</summary>
        public (double Width, double Height) FittedContentSize =>
            HasMetrics ? (_imageWidth * _fitZoom, _imageHeight * _fitZoom) : (0, 0);

        private void ApplyTarget(double zoom, double stagePanX, double stagePanY)
        {
            _zoom = zoom;
            _panX = stagePanX - CenteringOffsetX;
            _panY = stagePanY - CenteringOffsetY;
        }

        private void ClampPan()
        {
            if (!IsZoomed || !HasMetrics)
            {
                _panX = 0;
                _panY = 0;
                return;
            }

            double stageX = StagePanX;
            double stageY = StagePanY;
            ViewportFrameMath.ClampPanOffset(
                _viewportWidth, _viewportHeight, _imageWidth, _imageHeight, _zoom,
                ref stageX, ref stageY);
            _panX = stageX - CenteringOffsetX;
            _panY = stageY - CenteringOffsetY;
        }

        private double CenteringOffsetX => (_viewportWidth - _imageWidth * _zoom) / 2.0;

        private double CenteringOffsetY => (_viewportHeight - _imageHeight * _zoom) / 2.0;

        private double StagePanX => _panX + CenteringOffsetX;

        private double StagePanY => _panY + CenteringOffsetY;
    }
}
