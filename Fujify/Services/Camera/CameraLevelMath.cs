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
    /// Pure conversions between a raw gravity sample and the horizon angle drawn by the
    /// digital level in the camera HUD.
    /// </summary>
    public static class CameraLevelMath
    {
        /// <summary>
        /// Computes the horizon tilt, in screen coordinates, from a gravity sample.
        /// </summary>
        /// <param name="gx">
        /// Gravity component along the sensor x axis (points to the right edge of the display).
        /// </param>
        /// <param name="gy">
        /// Gravity component along the sensor y axis (points to the top edge of the display).
        /// </param>
        /// <param name="displayRotationDeg">
        /// Current display rotation in degrees, counter-clockwise relative to the natural
        /// orientation (Android <c>Surface.Rotation_0/90/180/270</c> mapped to 0/90/180/270).
        /// </param>
        /// <returns>
        /// The horizon angle in screen coordinates, normalized to [-180, 180]. A positive
        /// value rotates clockwise on screen (Avalonia's <c>RotateTransform.Angle</c> sign).
        /// </returns>
        /// <remarks>
        /// <para>
        /// Gravity convention: at rest, Android's <c>TYPE_GRAVITY</c> sensor reports the
        /// gravity reading (positive y is up), so an upright portrait device reads
        /// <c>gx = 0, gy = +9.81</c>. iOS' <c>CMDeviceMotion.Gravity</c> is the negative of
        /// that reading and is expressed in g units, so pass <c>-g.X, -g.Y</c>.
        /// </para>
        /// <para>
        /// The result describes the horizon, not the phone: a device rolled clockwise by
        /// theta keeps the HUD line parallel to the real horizon instead of following the
        /// device. With theta in degrees, <c>gx = -g sin(theta)</c> and <c>gy = g cos(theta)</c>,
        /// so <c>atan2(gx, gy) = -theta</c>.
        /// </para>
        /// <para>
        /// Sign derivatives:
        /// <list type="bullet">
        /// <item>upright portrait (<c>gx = 0, gy = +9.81</c>, rotation 0) =&gt; 0 degrees.</item>
        /// <item>rolled clockwise by theta, right side down (<c>gx &lt; 0</c>) =&gt; -theta
        /// (the right end of the horizon line rises, counter-clockwise on screen).</item>
        /// <item>rolled counter-clockwise by theta, left side down (<c>gx &gt; 0</c>) =&gt; +theta.</item>
        /// <item>landscape with the top of the phone to the left
        /// (<c>gx = +9.81, gy = 0</c>, display rotation 90) =&gt; 0 degrees.</item>
        /// </list>
        /// </para>
        /// </remarks>
        public static double ComputeHorizonAngleDeg(double gx, double gy, double displayRotationDeg)
        {
            double angle = Math.Atan2(gx, gy) * (180.0 / Math.PI) - displayRotationDeg;
            return NormalizeDeg(angle);
        }

        /// <summary>
        /// Normalizes an angle in degrees into the [-180, 180] interval.
        /// </summary>
        public static double NormalizeDeg(double angleDeg)
        {
            if (double.IsNaN(angleDeg) || double.IsInfinity(angleDeg))
            {
                return 0.0;
            }

            double normalized = angleDeg % 360.0;
            if (normalized > 180.0) normalized -= 360.0;
            else if (normalized < -180.0) normalized += 360.0;
            return normalized;
        }

        /// <summary>
        /// Shortest signed angular distance from <paramref name="fromDeg"/> to
        /// <paramref name="toDeg"/>, normalized to [-180, 180]. Used to smooth a horizon
        /// angle across the +/-180 wrap point.
        /// </summary>
        public static double ShortestDeltaDeg(double fromDeg, double toDeg)
        {
            return NormalizeDeg(toDeg - fromDeg);
        }
    }
}