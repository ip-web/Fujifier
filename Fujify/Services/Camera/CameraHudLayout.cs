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

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Pure geometry for the camera HUD's rotate-layout landscape mode. The landscape HUD is the
    /// portrait arrangement laid out at swapped (portrait) bounds and rotated 90 degrees
    /// counter-clockwise as a whole; the live viewfinder is never rotated and instead gets an
    /// aspect-fitted preview box. Only sizes and coordinates are computed here so the contract
    /// stays headless-testable.
    /// </summary>
    public static class CameraHudLayout
    {
        /// <summary>Width/height ratio above which the HUD switches to its landscape arrangement.
        /// The margin keeps a nearly square viewport from flip-flopping between arrangements.</summary>
        public const double LandscapeAspectThreshold = 1.15;

        /// <summary>Fixed width of a film-simulation chip while it is counter-rotated in the
        /// landscape rail. Titles wrap inside this limit so nothing overflows the rail.</summary>
        public const double LandscapeLutItemWidth = 88.0;

        /// <summary>Rotation applied to the HUD overlay on screen, in degrees. Negative angles are
        /// counter-clockwise in Avalonia, so the portrait top bar lands on the left screen edge and
        /// the portrait shutter deck on the right.</summary>
        public const double LandscapeHudRotationAngle = -90.0;

        /// <summary>Counter-rotation applied to label-bearing HUD elements so they read upright
        /// inside the rotated overlay.</summary>
        public const double UprightCounterRotationAngle = 90.0;

        public static bool IsLandscape(double width, double height) =>
            width > 0 && height > 0 && width > height * LandscapeAspectThreshold;

        /// <summary>Width applied to a film-simulation chip: the fixed landscape limit, or NaN
        /// (natural width) in portrait. A finite width makes long titles wrap.</summary>
        public static double ComputeLutItemWidth(bool isLandscape) =>
            isLandscape ? LandscapeLutItemWidth : double.NaN;

        /// <summary>
        /// Size of the live viewfinder box inside the window: the full frame, or its capture crop
        /// when the aspect setting is not the default, aspect-fitted (letterbox/pillarbox) and never
        /// stretched or centre-cropped. Landscape uses it as the visible preview rectangle; portrait
        /// keeps the full-bleed host and applies the same math to its framing overlay.
        /// </summary>
        public static (double Width, double Height) ComputeViewfinderFitSize(
            double windowWidth,
            double windowHeight,
            int frameWidth,
            int frameHeight,
            string? aspect)
        {
            if (windowWidth <= 0 || windowHeight <= 0)
            {
                return (Math.Max(0, windowWidth), Math.Max(0, windowHeight));
            }

            if (frameWidth <= 0 || frameHeight <= 0)
            {
                return (windowWidth, windowHeight);
            }

            int fitWidth = frameWidth;
            int fitHeight = frameHeight;
            if (!CameraAspectRatio.IsDefault(aspect))
            {
                (fitWidth, fitHeight) = CameraAspectRatio.ComputeCropSize(frameWidth, frameHeight, aspect);
            }

            // The camera reports its frame in the sensor (native) orientation, so a landscape window
            // must swap a portrait-reported frame (and vice versa) before fitting; otherwise the
            // landscape preview box comes out portrait. The crop math is long/short already.
            if ((windowWidth >= windowHeight) != (fitWidth >= fitHeight))
            {
                (fitWidth, fitHeight) = (fitHeight, fitWidth);
            }

            return CameraZoomHelper.ComputeAspectFitSize(windowWidth, windowHeight, fitWidth, fitHeight);
        }

        /// <summary>
        /// Size the HUD overlay is laid out at inside the rotated host, in its own (portrait) frame.
        /// The host rotates it counter-clockwise, so the overlay's width is the window height minus
        /// the top/bottom screen insets and its height is the window width minus the side insets.
        /// </summary>
        public static (double Width, double Height) ComputeRotatedChildSize(
            double hostWidth,
            double hostHeight,
            double insetLeft,
            double insetTop,
            double insetRight,
            double insetBottom)
        {
            if (hostWidth <= 0 || hostHeight <= 0)
            {
                return (0, 0);
            }

            return (Math.Max(0, hostHeight - insetTop - insetBottom),
                    Math.Max(0, hostWidth - insetLeft - insetRight));
        }

        /// <summary>
        /// Affine matrix (row-vector convention) that maps overlay-local coordinates to host
        /// coordinates: a 90-degree counter-clockwise rotation followed by the inset translation.
        /// Applied to the overlay's full rect it reproduces exactly the window rect minus insets,
        /// so a correctly-measured overlay can never be clipped by the rotation.
        /// </summary>
        public static (double M11, double M12, double M21, double M22, double M31, double M32) ComputeRotatedMatrix(
            double hostHeight,
            double insetLeft,
            double insetBottom)
        {
            return (0, -1, 1, 0, insetLeft, hostHeight - insetBottom);
        }

        /// <summary>Maps a point from overlay-local coordinates to host (window) coordinates with
        /// the same transform the host applies; used by layout tests to verify containment.</summary>
        public static (double X, double Y) TransformHudPoint(
            double x,
            double y,
            double hostHeight,
            double insetLeft,
            double insetBottom)
        {
            var (m11, m12, m21, m22, m31, m32) = ComputeRotatedMatrix(hostHeight, insetLeft, insetBottom);
            return (x * m11 + y * m21 + m31, x * m12 + y * m22 + m32);
        }
    }
}