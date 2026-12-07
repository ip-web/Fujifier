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

using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// V2: a viewport frame that times out or loses its device is a
    /// failed viewport, not a retryable frame: the C# side maps both
    /// statuses so the host keeps the CPU path.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardViewportStatusTests
    {
        [Fact]
        public void TheViewportFailureStatusesAreAdditiveAfterTheAbiSevenSet()
        {
            Assert.Equal(8, GreyCardNative.ErrViewportTimeout);
            Assert.Equal(9, GreyCardNative.ErrViewportDeviceLost);
            Assert.True(GreyCardNative.AbiVersion >= 8u,
                "the viewport statuses exist since ABI 8; later bumps must keep them");
        }

        [Fact]
        public void TimeoutAndDeviceLossAreViewportFailures()
        {
            Assert.True(GreyCardNative.IsViewportFailure(GreyCardNative.ErrViewportTimeout));
            Assert.True(GreyCardNative.IsViewportFailure(GreyCardNative.ErrViewportDeviceLost));
            Assert.False(GreyCardNative.IsViewportFailure(GreyCardNative.Ok));
            Assert.False(GreyCardNative.IsViewportFailure(GreyCardNative.ErrIo));
            Assert.False(GreyCardNative.IsViewportFailure(GreyCardNative.ErrPanic));
        }

        [Fact]
        public void EachFailureStatusHasAReason()
        {
            Assert.NotEmpty(GreyCardNative.ViewportFailureText(GreyCardNative.ErrViewportTimeout));
            Assert.NotEmpty(GreyCardNative.ViewportFailureText(GreyCardNative.ErrViewportDeviceLost));
            Assert.Empty(GreyCardNative.ViewportFailureText(GreyCardNative.Ok));
        }
    }
}