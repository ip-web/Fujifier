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

namespace Fujify.Services.Camera
{
    /// <summary>Kind of capture request a flash decision is being made for.</summary>
    public enum CameraFlashRequestKind
    {
        Preview,
        StillCapture,
        RawBurst,
        JpegBurst
    }

    /// <summary>
    /// Pure flash-request policy shared by the camera heads. A flash setting is only meaningful
    /// while AE controls exposure: bursts always resolve Off (they cannot fire per frame), and
    /// manual exposure never gets a flash key. The preview keeps the Auto/On AE flash decision
    /// active so Camera2's precapture sequence has the right mode when triggered, but a
    /// FLASH_MODE_SINGLE is never put on the repeating preview request (it fires once and then
    /// never again).
    /// </summary>
    public static class CameraFlashPolicy
    {
        /// <summary>
        /// Resolves the flash decision a particular request may use. RAW burst and JPEG burst
        /// requests always resolve to <see cref="CameraFlashMode.Off"/>; still and preview requests
        /// keep the requested mode only while AE is driving exposure and the device has a flash.
        /// The returned mode is an AE-driven decision, not a request to put FLASH_MODE_SINGLE on a
        /// repeating preview request.
        /// </summary>
        public static CameraFlashMode ResolveRequestMode(
            CameraFlashRequestKind kind,
            CameraFlashMode requestedMode,
            bool autoExposureActive,
            bool supportsFlash)
        {
            if (!supportsFlash || !autoExposureActive)
            {
                return CameraFlashMode.Off;
            }

            return kind is CameraFlashRequestKind.RawBurst or CameraFlashRequestKind.JpegBurst
                ? CameraFlashMode.Off
                : requestedMode;
        }

        /// <summary>
        /// True when the resolved still request must run the AE precapture sequence before the
        /// final still request (Auto can fire only when AE reports the flash is required; On must
        /// fire on every still). Preview and burst requests never need it.
        /// </summary>
        public static bool RequiresPrecapture(CameraFlashRequestKind kind, CameraFlashMode resolvedMode) =>
            kind == CameraFlashRequestKind.StillCapture &&
            resolvedMode is CameraFlashMode.Auto or CameraFlashMode.On;
    }
}
