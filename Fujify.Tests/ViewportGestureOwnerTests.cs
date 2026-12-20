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

using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: one pointer owns the viewport gesture. Pan and the modal tools
    /// are mutually exclusive, so a second contact can neither start nor end
    /// the first contact's drag.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportGestureOwnerTests
    {
        [Fact]
        public void AClaimIsExclusive()
        {
            var owner = new ViewportGestureOwner();
            Assert.False(owner.IsOwned);
            Assert.Equal(ViewportGestureKind.None, owner.Kind);
            Assert.Equal(-1, owner.PointerId);

            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, 7));
            Assert.True(owner.IsOwned);
            Assert.True(owner.IsOwnedBy(7));
            Assert.True(owner.IsOwnedBy(7, ViewportGestureKind.Pan));
            Assert.False(owner.IsOwnedBy(7, ViewportGestureKind.Tool));
            Assert.False(owner.IsOwnedBy(8));

            // Neither another pointer nor the same one can claim again.
            Assert.False(owner.TryClaim(ViewportGestureKind.Tool, 8));
            Assert.False(owner.TryClaim(ViewportGestureKind.Pan, 7));
            Assert.Equal(7, owner.PointerId);
            Assert.Equal(ViewportGestureKind.Pan, owner.Kind);
        }

        [Fact]
        public void OnlyTheOwnerCanRelease()
        {
            var owner = new ViewportGestureOwner();
            Assert.True(owner.TryClaim(ViewportGestureKind.Tool, 3));

            Assert.False(owner.TryRelease(4));
            Assert.True(owner.IsOwnedBy(3));
            Assert.True(owner.TryRelease(3));
            Assert.False(owner.IsOwned);
            Assert.False(owner.TryRelease(3));

            // Freed, the gesture can be claimed by another pointer.
            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, 4));
            Assert.True(owner.IsOwnedBy(4, ViewportGestureKind.Pan));
        }

        [Fact]
        public void ClaimingNoneIsRejected()
        {
            var owner = new ViewportGestureOwner();
            Assert.False(owner.TryClaim(ViewportGestureKind.None, 1));
            Assert.False(owner.IsOwned);
        }

        [Fact]
        public void ResetClearsTheOwner()
        {
            var owner = new ViewportGestureOwner();
            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, 9));
            owner.Reset();
            Assert.False(owner.IsOwned);
            Assert.False(owner.IsOwnedBy(9));
            Assert.Equal(ViewportGestureKind.None, owner.Kind);
            Assert.Equal(-1, owner.PointerId);
            Assert.True(owner.TryClaim(ViewportGestureKind.Tool, 10));
        }

        [Fact]
        public void ReleaseRequiresTheOwningPointer_AndTheFreedGestureCanBeReclaimed()
        {
            var owner = new ViewportGestureOwner();
            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, 1));

            // A non-owner cannot release, even asking for the owner's kind.
            Assert.False(owner.TryRelease(2));
            Assert.True(owner.IsOwnedBy(1, ViewportGestureKind.Pan));
            Assert.Equal(1, owner.PointerId);

            Assert.True(owner.TryRelease(1));
            Assert.False(owner.IsOwned);
            Assert.Equal(-1, owner.PointerId);
            Assert.False(owner.IsOwnedBy(1));
            Assert.False(owner.IsOwnedBy(1, ViewportGestureKind.Pan));
            Assert.False(owner.TryRelease(1));

            // Re-claimed by the same pointer, now for a different kind.
            Assert.True(owner.TryClaim(ViewportGestureKind.Tool, 1));
            Assert.True(owner.IsOwnedBy(1, ViewportGestureKind.Tool));
            Assert.False(owner.IsOwnedBy(1, ViewportGestureKind.Pan));
        }
    }
}
