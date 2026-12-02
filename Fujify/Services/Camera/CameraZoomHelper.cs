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
using System.Globalization;
using System.Linq;

namespace Fujify.Services.Camera
{
    public static class CameraZoomHelper
    {
        /// <summary>
        /// Formats optical/digital zoom multipliers into user-friendly labels such as
        /// "0.6x", "1x", "2x", "3x", "5x", "10x" instead of raw millimeter focal lengths.
        /// </summary>
        public static string FormatLensMultiplierLabel(float zoomRatio)
        {
            float safe = MathF.Max(0.1f, zoomRatio);
            if (safe < 0.95f)
            {
                float rounded = MathF.Round(safe, 1);
                return $"{rounded.ToString("0.#", CultureInfo.InvariantCulture)}x";
            }

            float nearestInt = MathF.Round(safe);
            if (MathF.Abs(safe - nearestInt) <= 0.12f)
            {
                return $"{((int)nearestInt).ToString(CultureInfo.InvariantCulture)}x";
            }

            float roundedDec = MathF.Round(safe, 1);
            return $"{roundedDec.ToString("0.#", CultureInfo.InvariantCulture)}x";
        }

        public static string FormatLiveZoomBadge(float zoomRatio)
        {
            float safe = MathF.Max(0.1f, zoomRatio);
            float nearestInt = MathF.Round(safe);
            if (safe >= 10f && MathF.Abs(safe - nearestInt) <= 0.06f)
            {
                return $"{((int)nearestInt).ToString(CultureInfo.InvariantCulture)}x";
            }

            float rounded = MathF.Round(safe, 1);
            return $"{rounded.ToString("0.0", CultureInfo.InvariantCulture)}x";
        }

        /// <summary>
        /// Chooses which physical rear camera lens owns <paramref name="targetTotalZoom"/>, automatically
        /// upgrading to a larger physical telephoto lens when digital zoom reaches or exceeds its optical
        /// magnification, and stepping back down with small hysteresis to avoid boundary flicker.
        /// </summary>
        public static CameraLensOption? ResolvePhysicalLensForZoom(
            IReadOnlyList<CameraLensOption> lenses,
            float targetTotalZoom,
            string? currentLensId,
            float downwardHysteresis = 0.93f)
        {
            if (lenses == null || lenses.Count == 0) return null;

            var current = !string.IsNullOrEmpty(currentLensId)
                ? lenses.FirstOrDefault(l => string.Equals(l.Id, currentLensId, StringComparison.Ordinal))
                : null;
            if (current is { IsFront: true })
            {
                return current;
            }

            var physicalRear = lenses
                .Where(l => !l.IsFront && !l.IsVirtualIsz && l.ZoomRatio > 0.05f)
                .OrderBy(l => l.ZoomRatio)
                .ToList();

            if (physicalRear.Count == 0)
            {
                physicalRear = lenses
                    .Where(l => !l.IsFront && l.ZoomRatio > 0.05f)
                    .OrderBy(l => l.ZoomRatio)
                    .ToList();
            }
            if (physicalRear.Count == 0) return current;

            CameraLensOption chosen = physicalRear[0];
            foreach (var lens in physicalRear)
            {
                if (targetTotalZoom + 0.005f >= lens.ZoomRatio)
                {
                    chosen = lens;
                }
                else
                {
                    break;
                }
            }

            // If we are currently on a higher-magnification physical lens and hovering just slightly below
            // its optical crossover point, keep the active lens until zoom clearly crosses hysteresis.
            if (current != null && !current.IsFront && !current.IsVirtualIsz &&
                current.ZoomRatio > chosen.ZoomRatio + 0.01f &&
                targetTotalZoom >= current.ZoomRatio * downwardHysteresis)
            {
                return current;
            }

            return chosen;
        }

        /// <summary>
        /// Translates total displayed zoom (relative to 1x main wide) into the per-sensor Camera2 hardware zoom.
        /// Logical multi-camera routes use global 1x-referenced ControlZoomRatio; dedicated standalone physical
        /// sensors treat 1.0x as their own native focal length so zoom must be divided by the lens base factor.
        /// </summary>
        public static float ComputeHardwareZoomRatioForLens(
            float targetTotalZoom,
            CameraLensOption targetLens,
            bool usesLogicalMultiCamZoom,
            float minSensorZoom,
            float maxSensorZoom)
        {
            float lo = MathF.Max(0.1f, minSensorZoom);
            float hi = MathF.Max(lo, maxSensorZoom);
            if (usesLogicalMultiCamZoom)
            {
                return Math.Clamp(targetTotalZoom, lo, hi);
            }

            float nativeBase = MathF.Max(0.1f, targetLens.ZoomRatio);
            float relative = targetTotalZoom / nativeBase;
            return Math.Clamp(relative, lo, hi);
        }

        /// <summary>
        /// Computes the exact aspect-fit dimensions inside a container matching GPU viewfinder rendering.
        /// </summary>
        public static (double Width, double Height) ComputeAspectFitSize(
            double containerWidth,
            double containerHeight,
            int frameWidth,
            int frameHeight)
        {
            if (containerWidth <= 0 || containerHeight <= 0 || frameWidth <= 0 || frameHeight <= 0)
            {
                return (Math.Max(0, containerWidth), Math.Max(0, containerHeight));
            }

            double srcAspect = (double)frameWidth / frameHeight;
            double dstAspect = containerWidth / containerHeight;
            if (dstAspect > srcAspect)
            {
                double h = containerHeight;
                double w = h * srcAspect;
                return (w, h);
            }
            else
            {
                double w = containerWidth;
                double h = w / srcAspect;
                return (w, h);
            }
        }
    }
}
