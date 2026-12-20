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

namespace Fujify.Views
{
    /// <summary>What a single pointer currently owns in the viewport.</summary>
    internal enum ViewportGestureKind
    {
        None,
        Pan,
        Tool
    }

    /// <summary>
    /// Stage 2: the one pointer that owns the viewport gesture. Pan and the
    /// modal tools (mask, spot, red-eye, crop, straighten, split wipe, brush
    /// resize) are mutually exclusive, so a second contact can never start,
    /// continue or end the first contact's gesture. Claims are exclusive by
    /// pointer id; only the owner can release.
    /// </summary>
    internal sealed class ViewportGestureOwner
    {
        public ViewportGestureKind Kind { get; private set; } = ViewportGestureKind.None;
        public int PointerId { get; private set; } = -1;

        public bool IsOwned => Kind != ViewportGestureKind.None;

        public bool IsOwnedBy(int pointerId) => IsOwned && PointerId == pointerId;

        public bool IsOwnedBy(int pointerId, ViewportGestureKind kind) =>
            IsOwnedBy(pointerId) && Kind == kind;

        /// <summary>Claims the gesture for one pointer. False when any pointer
        /// already owns it (even the same one: a claim is not a re-entry).</summary>
        public bool TryClaim(ViewportGestureKind kind, int pointerId)
        {
            if (kind == ViewportGestureKind.None) return false;
            if (IsOwned) return false;
            Kind = kind;
            PointerId = pointerId;
            return true;
        }

        /// <summary>Releases the gesture if <paramref name="pointerId"/> owns
        /// it. A non-owner cannot end the owner's gesture.</summary>
        public bool TryRelease(int pointerId)
        {
            if (!IsOwnedBy(pointerId)) return false;
            Reset();
            return true;
        }

        public void Reset()
        {
            Kind = ViewportGestureKind.None;
            PointerId = -1;
        }
    }
}
