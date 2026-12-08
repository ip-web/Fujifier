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

namespace Fujify.ViewModels
{
    /// <summary>
    /// Pinch / pan / double-tap state of the full-screen camera gallery viewer. Pure math so the
    /// clamping rules can be tested headlessly; the view applies it as a render transform.
    /// </summary>
    public sealed class CameraGalleryZoomState
    {
        public const double MinZoom = 1.0;
        public const double MaxZoom = 5.0;
        public const double DoubleTapZoom = 2.5;

        private const double ZoomEpsilon = 0.0001;

        /// <summary>Current magnification, always in <see cref="MinZoom"/>..<see cref="MaxZoom"/>.</summary>
        public double Zoom { get; private set; } = MinZoom;

        /// <summary>Horizontal pan offset in viewport pixels (0 keeps the image centred).</summary>
        public double PanX { get; private set; }

        /// <summary>Vertical pan offset in viewport pixels (0 keeps the image centred).</summary>
        public double PanY { get; private set; }

        public bool IsZoomed => Zoom > MinZoom + ZoomEpsilon;

        /// <summary>Returns to 1x and re-centres the image.</summary>
        public void Reset()
        {
            Zoom = MinZoom;
            PanX = 0;
            PanY = 0;
        }

        /// <summary>
        /// Applies an absolute zoom level around a focus point expressed in viewport pixels.
        /// <paramref name="contentWidth"/> / <paramref name="contentHeight"/> describe the
        /// image fitted into the viewport at 1x, so pan bounds follow the real image edges
        /// (a letterboxed image cannot be panned past its own bounds).
        /// </summary>
        public void ApplyZoom(
            double requestedZoom,
            double viewportWidth,
            double viewportHeight,
            double contentWidth,
            double contentHeight,
            double focusX,
            double focusY)
        {
            double target = Math.Clamp(requestedZoom, MinZoom, MaxZoom);
            double oldZoom = Zoom;
            if (Math.Abs(target - oldZoom) <= ZoomEpsilon)
            {
                return;
            }

            // Focus relative to the viewport centre; the image is centred at 1x.
            double focusOffsetX = focusX - viewportWidth / 2.0;
            double focusOffsetY = focusY - viewportHeight / 2.0;
            double ratio = target / oldZoom;

            Zoom = target;
            PanX = (PanX - focusOffsetX) * ratio + focusOffsetX;
            PanY = (PanY - focusOffsetY) * ratio + focusOffsetY;

            ClampPan(viewportWidth, viewportHeight, contentWidth, contentHeight);
        }

        /// <summary>Pans by a viewport-pixel delta and clamps to the zoomed image bounds.</summary>
        public void PanBy(
            double deltaX,
            double deltaY,
            double viewportWidth,
            double viewportHeight,
            double contentWidth,
            double contentHeight)
        {
            if (!IsZoomed)
            {
                PanX = 0;
                PanY = 0;
                return;
            }

            PanX += deltaX;
            PanY += deltaY;
            ClampPan(viewportWidth, viewportHeight, contentWidth, contentHeight);
        }

        /// <summary>
        /// Double-tap behaviour: 1x to <see cref="DoubleTapZoom"/> centred on the tap, and any
        /// zoomed state back to 1x (matching the standard gallery viewer).
        /// </summary>
        public void ToggleDoubleTap(
            double viewportWidth,
            double viewportHeight,
            double contentWidth,
            double contentHeight,
            double tapX,
            double tapY)
        {
            if (IsZoomed)
            {
                Reset();
                return;
            }

            ApplyZoom(DoubleTapZoom, viewportWidth, viewportHeight, contentWidth, contentHeight, tapX, tapY);
        }

        private void ClampPan(double viewportWidth, double viewportHeight, double contentWidth, double contentHeight)
        {
            if (!IsZoomed)
            {
                PanX = 0;
                PanY = 0;
                return;
            }

            double maxX = Math.Max(0, (contentWidth * Zoom - viewportWidth) / 2.0);
            double maxY = Math.Max(0, (contentHeight * Zoom - viewportHeight) / 2.0);
            PanX = Math.Clamp(PanX, -maxX, maxX);
            PanY = Math.Clamp(PanY, -maxY, maxY);
        }
    }
}