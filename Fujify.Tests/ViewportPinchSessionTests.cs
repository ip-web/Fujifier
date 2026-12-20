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
using Fujify.Views;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the pinch session state machine. It latches the applied
    /// transform, recomputes every target from that latch (the platform scale
    /// is cumulative), and ends exactly once so a spurious PinchEnded cannot
    /// request a second exact frame.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportPinchSessionTests
    {
        private static ViewportPinchSession Begun(
            double startZoom = 2.0, double startPanX = -100.0, double startPanY = -50.0,
            double dpi = 2.0, double vpW = 1000.0, double vpH = 800.0,
            int refW = 4000, int refH = 2000)
        {
            var session = new ViewportPinchSession();
            Assert.True(session.TryBegin(startZoom, startPanX, startPanY, dpi, vpW, vpH, refW, refH));
            return session;
        }

        [Fact]
        public void TryBegin_LatchesTheAppliedView_AndTheFirstApplyIsIdentity()
        {
            var session = new ViewportPinchSession();
            Assert.False(session.IsActive);
            Assert.False(session.HasTarget);
            Assert.False(session.TryApply(1.0, 500, 400, out _));

            Assert.True(session.TryBegin(2.0, -100.0, -50.0, 2.0, 1000, 800, 4000, 2000));
            Assert.True(session.IsActive);
            Assert.False(session.HasEnded);
            Assert.False(session.HasTarget);

            Assert.True(session.TryApply(1.0, 500, 400, out ViewportPinchTarget target));
            Assert.True(session.HasTarget);
            Assert.Equal(2.0, target.Zoom, 12);
            Assert.Equal(1.0, target.DipScale, 12);
            Assert.Equal(-100.0, target.PanX, 12);
            Assert.Equal(-50.0, target.PanY, 12);
            Assert.Equal(target, session.Target);
        }

        [Fact]
        public void TryBegin_WhileActive_IsRejected_AndDoesNotRelatch()
        {
            var session = Begun(startZoom: 2.0, startPanX: -100.0, startPanY: -50.0);

            Assert.False(session.TryBegin(4.0, -400.0, -200.0, 1.0, 500, 400, 1000, 800));

            // The original latch is still the one every event recomputes from.
            Assert.True(session.TryApply(1.0, 500, 400, out ViewportPinchTarget target));
            Assert.Equal(2.0, target.Zoom, 12);
            Assert.Equal(-100.0, target.PanX, 12);
            Assert.Equal(-50.0, target.PanY, 12);
        }

        [Fact]
        public void TryApply_ZoomsAroundTheFocalOrigin()
        {
            var session = Begun();
            Assert.True(session.TryApply(1.5, 300, 200, out ViewportPinchTarget target));

            Assert.Equal(3.0, target.Zoom, 12);
            Assert.Equal(1.5, target.DipScale, 12);
            Assert.Equal(-300.0, target.PanX, 12);
            Assert.Equal(-175.0, target.PanY, 12);
        }

        [Fact]
        public void TryApply_RecomputesFromTheLatch_SoADroppedEventCannotDrift()
        {
            var direct = Begun();
            Assert.True(direct.TryApply(1.75, 250, 300, out ViewportPinchTarget expected));

            var stepped = Begun();
            Assert.True(stepped.TryApply(1.2, 100, 100, out _));
            Assert.True(stepped.TryApply(1.75, 250, 300, out ViewportPinchTarget actual));

            Assert.Equal(expected.Zoom, actual.Zoom, 12);
            Assert.Equal(expected.DipScale, actual.DipScale, 12);
            Assert.Equal(expected.PanX, actual.PanX, 12);
            Assert.Equal(expected.PanY, actual.PanY, 12);
        }

        [Fact]
        public void TryApply_WithInvalidInput_KeepsTheLastTarget()
        {
            var session = Begun();
            Assert.True(session.TryApply(1.5, 300, 200, out ViewportPinchTarget good));

            Assert.False(session.TryApply(double.NaN, 300, 200, out ViewportPinchTarget nan));
            Assert.Equal(good, nan);
            Assert.Equal(good, session.Target);

            Assert.False(session.TryApply(0.0, 300, 200, out _));
            Assert.False(session.TryApply(-1.0, 300, 200, out _));
            Assert.False(session.TryApply(1.5, double.NaN, 200, out _));
            Assert.Equal(good, session.Target);
        }

        [Fact]
        public void TryEnd_IsIdempotent_AndAFlushIsNeededOnlyOnce()
        {
            var session = Begun();
            Assert.True(session.TryApply(1.5, 300, 200, out _));

            Assert.True(session.TryEnd(out bool needsFinalFlush));
            Assert.True(needsFinalFlush);
            Assert.False(session.IsActive);
            Assert.True(session.HasEnded);

            // A second PinchEnded (capture transfer) requests nothing.
            Assert.False(session.TryEnd(out bool secondFlush));
            Assert.False(secondFlush);
            Assert.True(session.HasEnded);
        }

        [Fact]
        public void TryEnd_WithoutATarget_NeedsNoFlush()
        {
            var session = Begun();
            Assert.True(session.TryEnd(out bool needsFinalFlush));
            Assert.False(needsFinalFlush);
        }

        [Fact]
        public void TryEnd_BeforeBegin_IsFalse()
        {
            var session = new ViewportPinchSession();
            Assert.False(session.TryEnd(out bool needsFinalFlush));
            Assert.False(needsFinalFlush);
        }

        [Fact]
        public void AStalePinchAfterTheEnd_IsRejected()
        {
            var session = Begun();
            Assert.True(session.TryApply(1.5, 300, 200, out ViewportPinchTarget last));
            Assert.True(session.TryEnd(out _));

            Assert.False(session.TryApply(2.0, 400, 300, out ViewportPinchTarget stale));
            Assert.Equal(last, stale);
            Assert.Equal(last, session.Target);
            // The session is one-shot: a new gesture needs a new instance.
            Assert.False(session.TryBegin(2.0, -100.0, -50.0, 2.0, 1000, 800, 4000, 2000));
        }

        [Fact]
        public void LiftingOneFinger_ThenRestartingFromTheTarget_DoesNotJump()
        {
            // Pan -> pinch -> one finger lifted: the pinch target is the pan
            // origin the remaining contact resumes from.
            var pinch = Begun();
            Assert.True(pinch.TryApply(1.5, 300, 200, out ViewportPinchTarget target));
            Assert.True(pinch.TryEnd(out _));

            var pan = new ViewportPinchSession();
            Assert.True(pan.TryBegin(target.Zoom, target.PanX, target.PanY, 2.0, 1000, 800, 4000, 2000));
            Assert.True(pan.TryApply(1.0, 500, 400, out ViewportPinchTarget resumed));

            Assert.Equal(target.Zoom, resumed.Zoom, 12);
            Assert.Equal(target.PanX, resumed.PanX, 12);
            Assert.Equal(target.PanY, resumed.PanY, 12);
        }

        [Fact]
        public void TryBegin_RejectsDegenerateGeometry()
        {
            var session = new ViewportPinchSession();
            Assert.False(session.TryBegin(0.0, 0, 0, 1.0, 1000, 800, 4000, 2000));
            Assert.False(session.TryBegin(-1.0, 0, 0, 1.0, 1000, 800, 4000, 2000));
            Assert.False(session.TryBegin(double.NaN, 0, 0, 1.0, 1000, 800, 4000, 2000));
            Assert.False(session.TryBegin(1.0, double.NaN, 0, 1.0, 1000, 800, 4000, 2000));
            Assert.False(session.TryBegin(1.0, 0, double.PositiveInfinity, 1.0, 1000, 800, 4000, 2000));
            Assert.False(session.TryBegin(1.0, 0, 0, 1.0, 0, 800, 4000, 2000));
            Assert.False(session.TryBegin(1.0, 0, 0, 1.0, 1000, -1, 4000, 2000));
            Assert.False(session.TryBegin(1.0, 0, 0, 1.0, 1000, 800, 0, 2000));
            Assert.False(session.TryBegin(1.0, 0, 0, 1.0, 1000, 800, 4000, -1));
            Assert.False(session.IsActive);
            Assert.False(session.HasEnded);

            // The first failed attempt does not burn the session.
            Assert.True(session.TryBegin(1.0, 0, 0, 1.0, 1000, 800, 4000, 2000));
        }

        [Fact]
        public void TryApply_WithANaNEvent_DoesNotMoveTheState_AndTheEndStillFlushesTheLastTarget()
        {
            var session = new ViewportPinchSession();
            Assert.Equal(default(ViewportPinchTarget), session.Target);

            Assert.True(session.TryBegin(2.0, -100.0, -50.0, 2.0, 1000, 800, 4000, 2000));
            Assert.True(session.TryApply(1.5, 300, 200, out ViewportPinchTarget good));
            Assert.True(session.HasTarget);
            Assert.True(session.IsActive);

            Assert.False(session.TryApply(double.NaN, 400, 300, out ViewportPinchTarget rejected));
            Assert.Equal(good, rejected);
            Assert.Equal(good, session.Target);
            Assert.True(session.HasTarget);
            Assert.True(session.IsActive);
            Assert.False(session.HasEnded);

            Assert.True(session.TryEnd(out bool needsFinalFlush));
            Assert.True(needsFinalFlush);
        }

        [Fact]
        public void TryEnd_AfterOnlyRejectedEvents_NeedsNoFlush()
        {
            var session = Begun();
            Assert.False(session.TryApply(double.NaN, 500, 400, out _));
            Assert.False(session.HasTarget);

            Assert.True(session.TryEnd(out bool needsFinalFlush));
            Assert.False(needsFinalFlush);
        }

        [Fact]
        public void AnEndedSessionIsOneShot_ButAFreshInstanceStartsANewGestureCleanly()
        {
            var ended = Begun();
            Assert.True(ended.TryApply(1.5, 300, 200, out _));
            Assert.True(ended.TryEnd(out _));

            // Re-arming on the same instance is impossible: the ended session
            // stays ended so a late PinchEnded cannot request a second flush.
            Assert.False(ended.TryBegin(1.0, 0.0, 0.0, 1.0, 1000, 800, 4000, 2000));
            Assert.True(ended.HasEnded);

            // The view re-arms by creating a new session from the transform.
            var fresh = new ViewportPinchSession();
            Assert.True(fresh.TryBegin(1.0, -20.0, -10.0, 1.0, 1000, 800, 4000, 2000));
            Assert.True(fresh.TryApply(2.0, 500, 400, out ViewportPinchTarget target));
            Assert.Equal(2.0, target.Zoom, 12);
            Assert.Equal(-540.0, target.PanX, 12);
            Assert.Equal(-420.0, target.PanY, 12);
        }

        [Fact]
        public void PanPinchLiftThenPan_ResumesFromThePinchTarget_WithoutAccumulatingAJump()
        {
            const double dpi = 2.0;
            const double vpW = 1000.0, vpH = 800.0;
            const int refW = 4000, refH = 2000;
            const int firstPointer = 1;
            const int remainingPointer = 2;

            // One finger is panning at P.
            double panX = -100.0, panY = -50.0;
            var owner = new ViewportGestureOwner();
            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, firstPointer));
            Assert.False(owner.TryClaim(ViewportGestureKind.Pan, remainingPointer));

            // A second contact starts a pinch: the pan is dropped and the
            // session latches the applied transform P.
            var pinch = new ViewportPinchSession();
            Assert.True(pinch.TryBegin(2.0, panX, panY, dpi, vpW, vpH, refW, refH));
            Assert.Equal(ViewportGestureKind.Pan, owner.Kind);
            owner.Reset();
            Assert.False(owner.IsOwned);

            // The pinch moves the view.
            Assert.True(pinch.TryApply(1.5, 300, 200, out ViewportPinchTarget target));
            Assert.Equal(-300.0, target.PanX, 12);
            Assert.Equal(-175.0, target.PanY, 12);
            panX = target.PanX;
            panY = target.PanY;

            // One finger lifts: the session ends and the remaining contact
            // re-claims the gesture from the current transform.
            Assert.True(pinch.TryEnd(out bool needsFinalFlush));
            Assert.True(needsFinalFlush);
            Assert.False(pinch.TryEnd(out bool secondFlush));
            Assert.False(secondFlush);
            Assert.True(owner.TryClaim(ViewportGestureKind.Pan, remainingPointer));
            Assert.True(owner.IsOwnedBy(remainingPointer, ViewportGestureKind.Pan));

            // The resumed pan latches the pinch target, so the first move is a
            // delta on top of it - the pre-pinch pan is never added again.
            const double startPointX = 500.0, startPointY = 400.0;
            const double moveX = 12.5, moveY = -8.0;
            double resumedStartPanX = panX, resumedStartPanY = panY;
            panX = resumedStartPanX + ((startPointX + moveX) - startPointX);
            panY = resumedStartPanY + ((startPointY + moveY) - startPointY);

            Assert.Equal(-287.5, panX, 12);
            Assert.Equal(-183.0, panY, 12);
            Assert.Equal(target.PanX + moveX, panX, 12);
            Assert.Equal(target.PanY + moveY, panY, 12);
            // A restart from P instead of the target would land at -87.5.
            Assert.True(Math.Abs(panX - (-100.0 + moveX)) > 1.0);
        }

        // ---- post-pinch pan handoff ---------------------------------------

        [Theory]
        [InlineData((int)ViewportContactKind.Touch, true)]
        [InlineData((int)ViewportContactKind.Pen, true)]
        [InlineData((int)ViewportContactKind.Mouse, false)]
        [InlineData((int)ViewportContactKind.None, false)]
        public void IsPinchContact_AcceptsTouchAndPen_Only(int kind, bool expected)
        {
            Assert.Equal(expected, ViewportPanHandoff.IsPinchContact((ViewportContactKind)kind));
        }

        [Theory]
        // No contact remains: nothing can consume the handoff, so it is left
        // pending rather than cleared or turned into a pan.
        [InlineData(0, (int)ViewportContactKind.Touch, false, false, false, false, false)]
        [InlineData(-1, (int)ViewportContactKind.Touch, false, false, false, false, false)]
        // A pinch still owns the contacts: wait for its end (this wins over a
        // gesture that is also owned).
        [InlineData(1, (int)ViewportContactKind.Touch, false, false, true, false, false)]
        [InlineData(1, (int)ViewportContactKind.Touch, true, false, true, false, false)]
        [InlineData(1, (int)ViewportContactKind.Mouse, false, false, true, false, false)]
        // Another gesture took over, or the pan already resumed: no new pan.
        [InlineData(1, (int)ViewportContactKind.Touch, true, false, false, false, true)]
        [InlineData(1, (int)ViewportContactKind.Touch, false, true, false, false, true)]
        [InlineData(1, (int)ViewportContactKind.Touch, true, true, false, false, true)]
        // Only touch and pen can continue a pan.
        [InlineData(1, (int)ViewportContactKind.Mouse, false, false, false, false, true)]
        [InlineData(1, (int)ViewportContactKind.None, false, false, false, false, true)]
        // A free pinch-eligible contact starts the pan from the current view.
        [InlineData(1, (int)ViewportContactKind.Touch, false, false, false, true, true)]
        [InlineData(1, (int)ViewportContactKind.Pen, false, false, false, true, true)]
        [InlineData(2, (int)ViewportContactKind.Touch, false, false, false, true, true)]
        [InlineData(2, (int)ViewportContactKind.Pen, false, false, false, true, true)]
        public void Decide_MatchesTheDocumentedPriorityContract(
            int remainingContacts, int pointerKind,
            bool gestureOwned, bool panActive, bool pinchActive,
            bool expectedStartPan, bool expectedClearHandoff)
        {
            var input = new ViewportPanHandoffInput(
                remainingContacts, (ViewportContactKind)pointerKind,
                gestureOwned, panActive, pinchActive);

            ViewportPanHandoffDecision decision = ViewportPanHandoff.Decide(input);

            Assert.Equal(expectedStartPan, decision.StartPan);
            Assert.Equal(expectedClearHandoff, decision.ClearHandoff);
        }

        [Fact]
        public void ALiftedFingerAfterAPinch_PansFromThePinchTarget_ThroughTheHandoffDecision()
        {
            const double dpi = 2.0;
            const double vpW = 1000.0, vpH = 800.0;
            const int refW = 4000, refH = 2000;

            // A pan at P is interrupted by a second contact.
            double panX = -100.0, panY = -50.0;
            var pinch = new ViewportPinchSession();
            Assert.True(pinch.TryBegin(2.0, panX, panY, dpi, vpW, vpH, refW, refH));
            Assert.True(pinch.TryApply(1.5, 300, 200, out ViewportPinchTarget target));
            Assert.Equal(-300.0, target.PanX, 12);
            Assert.Equal(-175.0, target.PanY, 12);

            // While the pinch is active the handoff starts nothing and stays
            // pending.
            ViewportPanHandoffDecision during = ViewportPanHandoff.Decide(
                new ViewportPanHandoffInput(1, ViewportContactKind.Touch, false, false, true));
            Assert.False(during.StartPan);
            Assert.False(during.ClearHandoff);

            // One finger lifts: the session ends and one contact remains.
            Assert.True(pinch.TryEnd(out bool needsFinalFlush));
            Assert.True(needsFinalFlush);

            ViewportPanHandoffDecision afterLift = ViewportPanHandoff.Decide(
                new ViewportPanHandoffInput(1, ViewportContactKind.Touch, false, false, false));
            Assert.True(afterLift.StartPan);
            Assert.True(afterLift.ClearHandoff);

            // The resumed pan latches the pinch target, so its first move is a
            // delta on top of that target - never a jump back to P.
            const double moveX = 12.5, moveY = -8.0;
            double resumedPanX = target.PanX + moveX;
            double resumedPanY = target.PanY + moveY;
            Assert.Equal(-287.5, resumedPanX, 12);
            Assert.Equal(-183.0, resumedPanY, 12);
            Assert.NotEqual(-100.0 + moveX, resumedPanX);
            Assert.NotEqual(-50.0 + moveY, resumedPanY);

            // Once the pan runs, the handoff is consumed and cannot start a
            // second pan.
            ViewportPanHandoffDecision afterResume = ViewportPanHandoff.Decide(
                new ViewportPanHandoffInput(1, ViewportContactKind.Touch, true, true, false));
            Assert.False(afterResume.StartPan);
            Assert.True(afterResume.ClearHandoff);
        }
    }
}
