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

        /// <summary>Gap between the safe-area top and the top-aligned portrait preview box.</summary>
        public const double PortraitPreviewTopGap = 8.0;

        /// <summary>Gap between the bottom of the portrait preview box and the measured camera
        /// chrome band (film strip, shutter deck and the Photo/Video switch).</summary>
        public const double PortraitPreviewBottomGap = 8.0;

        /// <summary>Visible preview image rectangle in window coordinates (Avalonia DIPs, origin
        /// at the viewfinder root's top-left).</summary>
        public readonly record struct CameraPreviewRect(double X, double Y, double Width, double Height)
        {
            public double Right => X + Width;
            public double Bottom => Y + Height;
        }

        public static bool IsLandscape(double width, double height) =>
            width > 0 && height > 0 && width > height * LandscapeAspectThreshold;

        /// <summary>Width applied to a film-simulation chip: the fixed landscape limit, or NaN
        /// (natural width) in portrait. A finite width makes long titles wrap.</summary>
        public static double ComputeLutItemWidth(bool isLandscape) =>
            isLandscape ? LandscapeLutItemWidth : double.NaN;

        /// <summary>
        /// Crops the sensor frame to the capture aspect and orientates it to the window (the camera
        /// reports its frame in sensor orientation, so a landscape window must swap a portrait-reported
        /// frame and vice versa). Geometry only: no colour math.
        /// </summary>
        private static (int Width, int Height) CropAndOrientFrame(
            int frameWidth, int frameHeight, string? aspect, bool windowIsLandscape)
        {
            int fitWidth = frameWidth;
            int fitHeight = frameHeight;
            if (!CameraAspectRatio.IsDefault(aspect))
            {
                (fitWidth, fitHeight) = CameraAspectRatio.ComputeCropSize(frameWidth, frameHeight, aspect);
            }

            if (windowIsLandscape != (fitWidth >= fitHeight))
            {
                (fitWidth, fitHeight) = (fitHeight, fitWidth);
            }

            return (fitWidth, fitHeight);
        }

        /// <summary>
        /// Size of the live viewfinder box inside the window: the full frame, or its capture crop
        /// when the aspect setting is not the default, aspect-fitted (letterbox/pillarbox) and never
        /// stretched or centre-cropped. This is the size-only form of <see cref="ComputePreviewRect"/>
        /// for callers that only need the fit dimensions.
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

            var (fitWidth, fitHeight) = CropAndOrientFrame(
                frameWidth, frameHeight, aspect, windowWidth >= windowHeight);
            return CameraZoomHelper.ComputeAspectFitSize(windowWidth, windowHeight, fitWidth, fitHeight);
        }

        /// <summary>
        /// The visible preview image rectangle for the current window, frame and capture aspect.
        /// Landscape keeps the centred aspect-fit rectangle the viewfinder has always used. Portrait
        /// anchors the same aspect-fit rectangle below both the safe-area top and the measured top
        /// bar (<see cref="PortraitPreviewTopGap"/> below the lower of the two) and caps its height so
        /// it ends above the measured camera chrome band (<see cref="PortraitPreviewBottomGap"/> above
        /// it); its width stays aspect-fitted and horizontally centred. <paramref name="topBandBottom"/>
        /// is the rendered bottom of the portrait HUD top bar in window coordinates; 0 (the default)
        /// keeps the safe-area-only top used before the bar was measured. One rectangle feeds the frame
        /// slot, the GPU surface, the framing overlay box and the grid container, so all of them share
        /// exactly the same geometry.
        /// </summary>
        public static CameraPreviewRect ComputePreviewRect(
            double windowWidth,
            double windowHeight,
            int frameWidth,
            int frameHeight,
            string? aspect,
            double safeAreaTop = 0,
            double chromeBandHeight = 0,
            double topBandBottom = 0)
        {
            if (windowWidth <= 0 || windowHeight <= 0)
            {
                return new CameraPreviewRect(0, 0, Math.Max(0, windowWidth), Math.Max(0, windowHeight));
            }

            if (frameWidth <= 0 || frameHeight <= 0)
            {
                return new CameraPreviewRect(0, 0, windowWidth, windowHeight);
            }

            bool isLandscape = IsLandscape(windowWidth, windowHeight);
            var (fitWidth, fitHeight) = CropAndOrientFrame(
                frameWidth, frameHeight, aspect, windowWidth >= windowHeight);

            if (isLandscape)
            {
                var (w, h) = CameraZoomHelper.ComputeAspectFitSize(windowWidth, windowHeight, fitWidth, fitHeight);
                return new CameraPreviewRect((windowWidth - w) / 2.0, (windowHeight - h) / 2.0, w, h);
            }

            // The top bar is an overlay, so the preview must start below its rendered bottom, not
            // merely below the safe-area inset. Before the bar has been measured (0) the safe-area
            // top is the fallback, which keeps the previous geometry and existing callers intact.
            double topAnchor = double.IsFinite(topBandBottom) ? Math.Max(safeAreaTop, topBandBottom) : safeAreaTop;
            double top = Math.Clamp(topAnchor, 0, windowHeight) + PortraitPreviewTopGap;
            if (top > windowHeight) top = windowHeight;
            double chrome = Math.Max(0, chromeBandHeight) + PortraitPreviewBottomGap;
            double availableHeight = windowHeight - top - chrome;
            if (availableHeight <= 0)
            {
                return new CameraPreviewRect(0, top, 0, 0);
            }

            var (portraitW, portraitH) = CameraZoomHelper.ComputeAspectFitSize(
                windowWidth, availableHeight, fitWidth, fitHeight);
            return new CameraPreviewRect((windowWidth - portraitW) / 2.0, top, portraitW, portraitH);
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
