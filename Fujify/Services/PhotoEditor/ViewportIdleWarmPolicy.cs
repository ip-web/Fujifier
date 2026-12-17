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
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Part 4: the pure rules behind the idle viewport warm. Nothing here
    /// touches the GPU, Avalonia or the view model, so the scheduling,
    /// cache-key and overscan decisions are testable deterministically.
    /// </summary>
    internal static class ViewportWarmPolicy
    {
        /// <summary>How long the editor stays quiet (no edit, no view change)
        /// before speculative warm work starts. Long enough that a slider
        /// still in motion never starts it, short enough that it has run by
        /// the time the user zooms or pans.</summary>
        internal const int IdleDelayMs = 200;

        private static readonly JsonSerializerOptions CompactEditJson = new()
        {
            WriteIndented = false
        };

        /// <summary>
        /// Whether the idle warm may start. Everything that competes with it
        /// (a decode, a drag, a modal view, a suspended or disposed host) is
        /// an explicit refusal rather than a condition buried in the caller.
        /// </summary>
        internal static bool ShouldStartIdleWarm(
            bool hostAvailable,
            bool suspended,
            bool hasPhoto,
            bool decoding,
            bool suppressed,
            bool dragging,
            bool cropMode,
            bool comparing,
            bool beforeAfter,
            bool disposed) =>
            hostAvailable && !suspended && hasPhoto && !decoding && !suppressed &&
            !dragging && !cropMode && !comparing && !beforeAfter && !disposed;

        /// <summary>
        /// The whole edit as one stable key: every persisted field, so a
        /// finish-only change (contrast, curves, grading) invalidates a cached
        /// frame exactly like a develop-affecting one. The viewport source
        /// only needs <see cref="ViewportEditKeys.DevelopKey"/>; a cached
        /// frame needs the complete edit.
        /// </summary>
        internal static string FullEditKey(RawEditParameters edit)
        {
            ArgumentNullException.ThrowIfNull(edit);
            return JsonSerializer.Serialize(edit, CompactEditJson);
        }

        /// <summary>
        /// The identity of one fit-view frame: the image, the whole edit, the
        /// base exposure the render applies, the viewport it was drawn at and
        /// the display state (mask overlay, point colour, compare,
        /// before/after) that changes the drawn bitmap for the same edit.
        /// Two frames with the same key are interchangeable on screen.
        /// </summary>
        internal static string FitFrameKey(
            string imageKey,
            RawEditParameters edit,
            float baseLiftEv,
            int viewportWidth,
            int viewportHeight,
            string displayState = "") =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{imageKey}|{baseLiftEv:F3}|{Math.Max(1, viewportWidth)}x{Math.Max(1, viewportHeight)}|{displayState}|{FullEditKey(edit)}");

        /// <summary>
        /// The display state a fit frame is drawn for on top of the edit: the
        /// mask overlay, the point-colour preview, compare, before/after, crop
        /// and the overlay style all change the bitmap
        /// <c>RenderActivePreviewAsync</c> produces without changing the edit
        /// or the viewport size. A cached frame is only reused when this
        /// matches too.
        /// </summary>
        internal static string DisplayStateKey(
            bool compare,
            string? overlayMaskId,
            PointColorTarget? pointColor,
            MaskOverlayStyle overlayStyle,
            bool beforeAfter,
            bool cropMode)
        {
            var builder = new StringBuilder(80);
            builder.Append(compare ? 'C' : '-');
            builder.Append(beforeAfter ? 'B' : '-');
            builder.Append(cropMode ? 'R' : '-');
            builder.Append('|').Append((int)overlayStyle);
            builder.Append('|').Append(overlayMaskId ?? "-");
            builder.Append('|');
            if (pointColor == null)
            {
                builder.Append('-');
            }
            else
            {
                builder.Append(pointColor.Id)
                    .Append(':').Append(Number(pointColor.Lum))
                    .Append(':').Append(Number(pointColor.Chroma))
                    .Append(':').Append(Number(pointColor.HueDeg))
                    .Append(':').Append(pointColor.SwatchHex)
                    .Append(':').Append(Number(pointColor.HueShift))
                    .Append(':').Append(Number(pointColor.SatShift))
                    .Append(':').Append(Number(pointColor.LumShift))
                    .Append(':').Append(Number(pointColor.Variance))
                    .Append(':').Append(Number(pointColor.Range))
                    .Append(':').Append(Number(pointColor.HueRange))
                    .Append(':').Append(Number(pointColor.SatRange))
                    .Append(':').Append(Number(pointColor.LumRange));
            }
            return builder.ToString();
        }

        private static string Number(float value) =>
            value.ToString("F4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Part 4: ROI overscan for the CPU-rendered zoomed view. Panning
    /// translates the already rendered bitmap with the view matrix, so a
    /// frame drawn for a slightly larger region keeps covering the viewport
    /// until the pan leaves it; only then is another render worth its cost.
    /// </summary>
    internal static class ViewportOverscan
    {
        /// <summary>Each side of the rendered region is 1.5x the visible ROI,
        /// i.e. about 1.5x the viewport at 100 %.</summary>
        internal const double Factor = 1.5;

        /// <summary>
        /// Overscan only pays when the visible ROI is comparable to the
        /// viewport. A much smaller ROI (a deep zoom) already renders a small
        /// target, so asking for a larger region would cost more than the
        /// re-renders it saves.
        /// </summary>
        internal const double MinViewportAreaFraction = 1.0 / 8.0;

        internal static bool ShouldExpand(
            int roiWidth, int roiHeight, int viewportWidth, int viewportHeight)
        {
            if (roiWidth <= 0 || roiHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
            {
                return false;
            }
            return (long)roiWidth * roiHeight * 8 >= (long)viewportWidth * viewportHeight;
        }

        /// <summary>The visible ROI grown around its centre by
        /// <see cref="Factor"/> and clamped to the image.</summary>
        internal static (int X, int Y, int Width, int Height) Expand(
            int x, int y, int width, int height, int imageWidth, int imageHeight)
        {
            if (width <= 0 || height <= 0 || imageWidth <= 0 || imageHeight <= 0)
            {
                return (0, 0, 0, 0);
            }
            int centerX = x + width / 2;
            int centerY = y + height / 2;
            int expandedWidth = Math.Max(width, (int)Math.Ceiling(width * Factor));
            int expandedHeight = Math.Max(height, (int)Math.Ceiling(height * Factor));
            int left = Math.Clamp(centerX - expandedWidth / 2, 0, Math.Max(0, imageWidth - 1));
            int top = Math.Clamp(centerY - expandedHeight / 2, 0, Math.Max(0, imageHeight - 1));
            expandedWidth = Math.Clamp(expandedWidth, 1, imageWidth - left);
            expandedHeight = Math.Clamp(expandedHeight, 1, imageHeight - top);
            return (left, top, expandedWidth, expandedHeight);
        }

        /// <summary>True when <paramref name="inner"/> lies completely inside
        /// <paramref name="outer"/>.</summary>
        internal static bool Contains(
            int outerX, int outerY, int outerWidth, int outerHeight,
            int x, int y, int width, int height)
        {
            if (outerWidth <= 0 || outerHeight <= 0 || width <= 0 || height <= 0)
            {
                return false;
            }
            return x >= outerX && y >= outerY &&
                (long)x + width <= (long)outerX + outerWidth &&
                (long)y + height <= (long)outerY + outerHeight;
        }
    }
}
