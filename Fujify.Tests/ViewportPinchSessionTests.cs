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
    }
}
