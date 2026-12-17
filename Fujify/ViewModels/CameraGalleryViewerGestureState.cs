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
using Avalonia;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Pure gesture bookkeeping for the full-screen camera gallery viewer. The view feeds pointer
    /// presses, moves and pinch transitions here so the rule that a pinch consumes the whole
    /// multi-finger gesture can be tested without a visual tree.
    /// </summary>
    public sealed class CameraGalleryViewerGestureState
    {
        /// <summary>Movement (in viewport pixels) still considered a tap rather than a drag.</summary>
        public const double TapMovementTolerance = 24.0;

        /// <summary>Whether two or more pointers are currently driving a pinch.</summary>
        public bool IsPinching { get; private set; }

        /// <summary>Distance between the two pinch pointers when the pinch began.</summary>
        public double PinchStartDistance { get; private set; }

        /// <summary>Viewer zoom when the pinch began.</summary>
        public double PinchStartZoom { get; private set; } = 1.0;

        /// <summary>Where the current single-pointer gesture started (or where a pinch ended).</summary>
        public Point PressStartPoint { get; private set; }

        /// <summary>Last known position of the moving pointer.</summary>
        public Point LastMovePoint { get; private set; }

        /// <summary>Accumulated single-pointer movement, used to distinguish taps from drags.</summary>
        public double PointerMovedDistance { get; private set; }

        /// <summary>Clears all per-gesture state (view detached, data context or photo changed).</summary>
        public void Reset()
        {
            IsPinching = false;
            PinchStartDistance = 0.0;
            PinchStartZoom = 1.0;
            PressStartPoint = default;
            LastMovePoint = default;
            PointerMovedDistance = 0.0;
        }

        /// <summary>Records a pointer press. A new single-pointer gesture starts a new press origin.</summary>
        public void OnPointerPressed(int activePointerCount, Point point)
        {
            if (activePointerCount != 1)
            {
                return;
            }

            PressStartPoint = point;
            LastMovePoint = point;
            PointerMovedDistance = 0.0;
            IsPinching = false;
            PinchStartDistance = 0.0;
        }

        /// <summary>Starts (or restarts) pinch tracking from the current two-pointer distance and zoom.</summary>
        public void OnPinchStarted(double pointerDistance, double currentZoom)
        {
            IsPinching = true;
            PinchStartDistance = pointerDistance;
            PinchStartZoom = currentZoom;
        }

        /// <summary>Consumes a move while two pointers are pinching.</summary>
        public void OnPinchMoved(Point point)
        {
            LastMovePoint = point;
        }

        /// <summary>Records a single-pointer move and accumulates its travel for tap detection.</summary>
        public void OnPointerMoved(Point point, double deltaX, double deltaY)
        {
            PointerMovedDistance += Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            LastMovePoint = point;
        }

        /// <summary>
        /// Ends the pinch once fewer than two pointers remain. If one finger is still down, the
        /// press origin moves to that finger and the accumulated movement is pushed past the tap
        /// tolerance: its eventual release must not be read as a tap or a swipe measured from the
        /// pre-pinch origin, while a fresh single-finger gesture afterwards still works normally.
        /// </summary>
        public void OnPinchEnded(Point? remainingPointer)
        {
            IsPinching = false;
            PinchStartDistance = 0.0;

            if (remainingPointer is Point remaining)
            {
                PressStartPoint = remaining;
                LastMovePoint = remaining;
                PointerMovedDistance = TapMovementTolerance + 0.001;
            }
        }
    }
}
