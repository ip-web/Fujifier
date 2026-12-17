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

using Avalonia;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests;

[Trait("Category", "Fast")]
public sealed class CameraGalleryViewerGestureTests
{
    private const double SwipeDistance = 60.0;

    [Fact]
    public void PinchEnd_MovesPressOriginToRemainingPointer_AndSuppressesTapAndPageSwipe()
    {
        var gesture = new CameraGalleryViewerGestureState();
        var firstPress = new Point(400, 200);
        var remaining = new Point(200, 200);

        gesture.OnPointerPressed(1, firstPress);
        gesture.OnPointerPressed(2, new Point(480, 200));
        gesture.OnPinchStarted(80, 1.0);
        gesture.OnPinchMoved(remaining);
        gesture.OnPinchEnded(remaining);

        Assert.False(gesture.IsPinching);
        Assert.Equal(remaining, gesture.PressStartPoint);
        Assert.Equal(remaining, gesture.LastMovePoint);
        Assert.True(gesture.PointerMovedDistance > CameraGalleryViewerGestureState.TapMovementTolerance);

        // Lifting the last finger where the pinch left it must be neither a tap nor a swipe from
        // finger one's pre-pinch press (which would be a 200 px horizontal page swipe).
        double totalX = remaining.X - gesture.PressStartPoint.X;
        bool tap = gesture.PointerMovedDistance <= CameraGalleryViewerGestureState.TapMovementTolerance;
        Assert.False(tap);
        Assert.False(!gesture.IsPinching && tap);
        Assert.True(System.Math.Abs(totalX) < SwipeDistance);
    }

    [Fact]
    public void PinchEnd_WithoutRemainingPointer_DoesNotPoisonTheNextGesture()
    {
        var gesture = new CameraGalleryViewerGestureState();
        gesture.OnPointerPressed(1, new Point(100, 100));
        gesture.OnPointerPressed(2, new Point(180, 100));
        gesture.OnPinchStarted(80, 2.0);
        gesture.OnPinchEnded(null);

        Assert.False(gesture.IsPinching);
        Assert.Equal(0.0, gesture.PinchStartDistance);

        var freshPress = new Point(500, 300);
        gesture.OnPointerPressed(1, freshPress);
        Assert.Equal(freshPress, gesture.PressStartPoint);
        Assert.Equal(freshPress, gesture.LastMovePoint);
        Assert.Equal(0.0, gesture.PointerMovedDistance);

        gesture.OnPointerMoved(new Point(505, 300), 5, 0);
        Assert.True(gesture.PointerMovedDistance <= CameraGalleryViewerGestureState.TapMovementTolerance);
    }

    [Fact]
    public void NormalSingleFingerTapAndSwipe_AreStillRecognised()
    {
        var tapGesture = new CameraGalleryViewerGestureState();
        var tapStart = new Point(300, 400);
        tapGesture.OnPointerPressed(1, tapStart);
        tapGesture.OnPointerMoved(new Point(310, 400), 10, 0);

        Assert.Equal(tapStart, tapGesture.PressStartPoint);
        Assert.True(tapGesture.PointerMovedDistance <= CameraGalleryViewerGestureState.TapMovementTolerance);

        var swipeGesture = new CameraGalleryViewerGestureState();
        swipeGesture.OnPointerPressed(1, new Point(300, 400));
        swipeGesture.OnPointerMoved(new Point(220, 400), -80, 0);
        double totalX = 220 - swipeGesture.PressStartPoint.X;
        Assert.False(swipeGesture.IsPinching);
        Assert.True(System.Math.Abs(totalX) >= SwipeDistance);
        Assert.True(swipeGesture.PointerMovedDistance > CameraGalleryViewerGestureState.TapMovementTolerance);
    }

    [Fact]
    public void PinchEndedWithRemainingPointer_KeepsTheRemainingFingerUsableForAFollowUpDrag()
    {
        var gesture = new CameraGalleryViewerGestureState();
        gesture.OnPointerPressed(1, new Point(400, 100));
        gesture.OnPointerPressed(2, new Point(480, 100));
        gesture.OnPinchStarted(80, 1.0);
        gesture.OnPinchEnded(new Point(200, 100));

        // The remaining finger can still drag 80 px after the pinch; that is a deliberate swipe
        // from the pinch-end origin, not the stale pre-pinch press.
        gesture.OnPointerMoved(new Point(120, 100), -80, 0);
        double totalX = 120 - gesture.PressStartPoint.X;
        Assert.True(System.Math.Abs(totalX) >= SwipeDistance);
        Assert.True(gesture.PointerMovedDistance > CameraGalleryViewerGestureState.TapMovementTolerance);
    }
}
