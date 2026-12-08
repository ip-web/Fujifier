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
    /// portrait HUD laid out at swapped (portrait) bounds and rotated 90 degrees as a whole; these
    /// helpers only compute sizes, so they stay headless-testable. No colour, capture or crop math.
    /// </summary>
    public static class CameraHudLayout
    {
        /// <summary>Width/height ratio above which the HUD switches to its landscape arrangement.</summary>
        public const double LandscapeAspectThreshold = 1.15;

        /// <summary>Fixed width of a film-simulation chip while it is counter-rotated in the
        /// landscape rail. Titles wrap inside this limit so nothing overflows the rail.</summary>
        public const double LandscapeLutItemWidth = 88.0;

        public static bool IsLandscape(double width, double height) =>
            width > 0 && height > 0 && width > height * LandscapeAspectThreshold;

        /// <summary>Width applied to a film-simulation chip: the fixed landscape limit, or NaN
        /// (natural width) in portrait. A finite width makes long titles wrap.</summary>
        public static double ComputeLutItemWidth(bool isLandscape) =>
            isLandscape ? LandscapeLutItemWidth : double.NaN;

        /// <summary>The portrait-shaped layout frame that, rotated 90 degrees, covers the window.</summary>
        public static (double Width, double Height) ComputeRotatedFrameSize(double hostWidth, double hostHeight)
        {
            if (hostWidth <= 0 || hostHeight <= 0)
            {
                return (0, 0);
            }

            return (hostHeight, hostWidth);
        }

        /// <summary>
        /// Size of the visible viewfinder rectangle inside the window: the full frame (or its
        /// capture crop, when one is set) aspect-fitted, never stretched. Portrait and landscape
        /// share the math; the HUD frame is already expressed in display space.
        /// </summary>
        public static (double Width, double Height) ComputeViewfinderFitSize(
            double containerWidth,
            double containerHeight,
            int frameWidth,
            int frameHeight,
            string? aspect)
        {
            if (containerWidth <= 0 || containerHeight <= 0)
            {
                return (Math.Max(0, containerWidth), Math.Max(0, containerHeight));
            }

            if (frameWidth <= 0 || frameHeight <= 0)
            {
                return (containerWidth, containerHeight);
            }

            int fitWidth = frameWidth;
            int fitHeight = frameHeight;
            if (!CameraAspectRatio.IsDefault(aspect))
            {
                (fitWidth, fitHeight) = CameraAspectRatio.ComputeCropSize(frameWidth, frameHeight, aspect);
            }

            return CameraZoomHelper.ComputeAspectFitSize(containerWidth, containerHeight, fitWidth, fitHeight);
        }
    }
}