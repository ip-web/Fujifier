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

using System.Threading;
using Fujify.Diagnostics;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Read-only accessors for Stage 1 viewport diagnostics. These only read
    /// state the view model already owns; nothing here changes rendering.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        internal (int X, int Y, int Width, int Height) ViewportRoiForDiag
        {
            get
            {
                lock (_ctsLock)
                {
                    return (_roiPxX, _roiPxY, _roiPxW, _roiPxH);
                }
            }
        }

        internal (int Width, int Height) ViewportPhysicalSizeForDiag
        {
            get
            {
                lock (_ctsLock)
                {
                    return (_viewportPhysW, _viewportPhysH);
                }
            }
        }

        internal long RenderGenerationForDiag => Interlocked.Read(ref _renderGeneration);

        internal bool IsInteractiveDragForDiag => _isExplicitSliderDrag;

        internal string? ActiveDecodedPathForDiag => _activeDecodedPath;

        internal bool HostAvailableForDiag => _viewportHost != null;

        internal double CurrentZoomLevelForDiag => _zoomLevel;

        /// <summary>Snapshot used by a frame-apply callback to record the
        /// geometry it put on screen and the target view held at that moment.</summary>
        internal ApplyDisplayInfo CreateApplyDisplayInfo(
            string kind, int roiX, int roiY, int roiW, int roiH, int bitmapW, int bitmapH)
        {
            (int x, int y, int w, int h) target = ViewportRoiForDiag;
            return new ApplyDisplayInfo
            {
                Kind = kind,
                RoiX = roiX,
                RoiY = roiY,
                RoiW = roiW,
                RoiH = roiH,
                BitmapW = bitmapW,
                BitmapH = bitmapH,
                CurrentGen = Interlocked.Read(ref _renderGeneration),
                CurrentIsFit = _isFitZoom,
                CurrentZoom = _zoomLevel,
                CurrentRoiX = target.x,
                CurrentRoiY = target.y,
                CurrentRoiW = target.w,
                CurrentRoiH = target.h
            };
        }
    }
}
