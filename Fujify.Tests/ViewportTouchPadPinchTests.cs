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
    /// The macOS trackpad magnify adapter. AppKit reports a two-finger pinch
    /// as incremental magnification deltas, so the adapter folds them into
    /// the cumulative scale the focal pinch session expects, drops jitter,
    /// clamps, and owns the gesture lifetime (begin/abort/end/reset).
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportTouchPadPinchTests
    {
        private static readonly TouchPadPinchBeginInput ValidBegin = new(
            IsMousePointer: true,
            TouchPinchActive: false,
            ToolGestureActive: false,
            PointerOverViewport: true,
            ViewportReady: true);

        private static ViewportTouchPadPinch Begun()
        {
            var pinch = new ViewportTouchPadPinch();
            Assert.True(pinch.Begin(ValidBegin));
            return pinch;
        }

        private static double Accumulated(ViewportTouchPadPinch pinch, double magnification)
        {
            Assert.True(pinch.Accumulate(magnification, out double cumulativeScale));
            Assert.Equal(cumulativeScale, pinch.CumulativeScale, 12);
            return cumulativeScale;
        }

        // ---- Begin --------------------------------------------------------

        [Theory]
        [InlineData(false, false, false, true, true)] // not a mouse pointer
        [InlineData(true, true, false, true, true)]   // a touch/pen pinch owns the gesture
        [InlineData(true, false, true, true, true)]   // a modal tool owns the gesture
        [InlineData(true, false, false, false, true)] // pointer outside the viewport
        [InlineData(true, false, false, true, false)] // no ready viewport
        public void Begin_WithARefusalReason_ShouldNotArm(
            bool isMousePointer, bool touchPinchActive, bool toolGestureActive,
            bool pointerOverViewport, bool viewportReady)
        {
            var pinch = new ViewportTouchPadPinch();

            bool began = pinch.Begin(new TouchPadPinchBeginInput(
                isMousePointer, touchPinchActive, toolGestureActive,
                pointerOverViewport, viewportReady));

            Assert.False(began);
            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        [Fact]
        public void Begin_WhenMouseOverAReadyViewport_ShouldArmAtIdentity()
        {
            var pinch = new ViewportTouchPadPinch();

            Assert.True(pinch.Begin(ValidBegin));

            Assert.True(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.True(pinch.ShouldSuppressWheel);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        [Fact]
        public void Begin_WhileActive_ShouldBeRefused_WithoutRelatchingTheScale()
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);

            Assert.False(pinch.Begin(ValidBegin));

            Assert.True(pinch.IsActive);
            Assert.Equal(1.5, pinch.CumulativeScale, 12);
        }

        // ---- Accumulation -------------------------------------------------

        [Fact]
        public void Accumulate_ShouldMultiplyOnePlusDeltaInOrder()
        {
            var pinch = Begun();

            Assert.Equal(1.1, Accumulated(pinch, 0.1), 12);
            // (1 + 0.1) * (1 + 0.2) = 1.32: deltas compose, they do not sum.
            Assert.Equal(1.32, Accumulated(pinch, 0.2), 12);
        }

        [Fact]
        public void Accumulate_WithASinglePositiveDelta_ShouldScaleUp()
        {
            var pinch = Begun();

            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);
        }

        [Fact]
        public void Accumulate_WithASingleNegativeDelta_ShouldScaleDown()
        {
            var pinch = Begun();

            Assert.Equal(0.75, Accumulated(pinch, -0.25), 12);
        }

        [Fact]
        public void Accumulate_WithZero_ShouldBeIdentity()
        {
            var pinch = Begun();

            // Zero is below the jitter threshold: it is dropped, leaving the
            // scale untouched.
            Assert.False(pinch.Accumulate(0.0, out double cumulativeScale));

            Assert.Equal(1.0, cumulativeScale, 12);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.True(pinch.IsActive);
        }

        // ---- Jitter -------------------------------------------------------

        [Theory]
        [InlineData(0.0009)]
        [InlineData(-0.0009)]
        public void Accumulate_WithJitter_ShouldBeSwallowedWhileActive(double jitter)
        {
            var pinch = Begun();
            Assert.Equal(1.2, Accumulated(pinch, 0.2), 12);

            Assert.False(pinch.Accumulate(jitter, out double cumulativeScale));

            Assert.Equal(1.2, cumulativeScale, 12);
            Assert.Equal(1.2, pinch.CumulativeScale, 12);
            Assert.True(pinch.IsActive);
        }

        [Fact]
        public void Accumulate_AtTheJitterThreshold_ShouldBeApplied()
        {
            var pinch = Begun();

            // Only |delta| < 0.001 is jitter; the threshold itself counts.
            Assert.Equal(1.001, Accumulated(pinch, ViewportTouchPadPinch.JitterThreshold), 12);
        }

        // ---- Residual -----------------------------------------------------
        //
        // A sub-threshold delta is carried until the running sum reaches the
        // jitter threshold: many tiny increments must add up to one pinch.

        [Fact]
        public void Accumulate_SubThresholdDeltas_ShouldComposeIntoOneAppliedScale()
        {
            var pinch = Begun();

            // The first delta is carried, not applied.
            Assert.False(pinch.Accumulate(0.0009, out double first));
            Assert.Equal(1.0, first, 12);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);

            // The carried sum crosses the threshold: the whole residual is
            // applied as one factor, not just the last delta.
            Assert.Equal(1.0018, Accumulated(pinch, 0.0009), 12);
        }

        [Fact]
        public void Accumulate_SubThresholdDeltasOfMixedSigns_ShouldCancel()
        {
            var pinch = Begun();

            Assert.False(pinch.Accumulate(0.0009, out _));
            Assert.False(pinch.Accumulate(-0.0009, out double cumulativeScale));

            Assert.Equal(1.0, cumulativeScale, 12);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.True(pinch.IsActive);
        }

        [Fact]
        public void Accumulate_ABigDeltaAfterAResidual_ShouldApplyTheWholeSum()
        {
            var pinch = Begun();
            Assert.False(pinch.Accumulate(0.0009, out _));

            // The residual is not rounded away: 0.1 + 0.0009 is the factor.
            Assert.Equal(1.1009, Accumulated(pinch, 0.1), 12);
        }

        [Fact]
        public void End_ShouldDiscardTheResidual()
        {
            var pinch = Begun();
            Assert.False(pinch.Accumulate(0.0009, out _));
            Assert.True(pinch.End());
            Assert.True(pinch.Begin(ValidBegin));

            // The new gesture starts clean: 0.0009 alone is below threshold.
            Assert.False(pinch.Accumulate(0.0009, out _));
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        [Fact]
        public void Reset_ShouldDiscardTheResidual()
        {
            var pinch = Begun();
            Assert.False(pinch.Accumulate(0.0009, out _));
            pinch.Reset();
            Assert.True(pinch.Begin(ValidBegin));

            Assert.False(pinch.Accumulate(0.0009, out _));
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Accumulate_WithANonFiniteDelta_ShouldNotPoisonTheResidual(double delta)
        {
            var pinch = Begun();
            Assert.False(pinch.Accumulate(0.0009, out _));

            Assert.False(pinch.Accumulate(delta, out _));

            // The carried 0.0009 survived: the next delta crosses the
            // threshold and applies both.
            Assert.Equal(1.0018, Accumulated(pinch, 0.0009), 12);
        }

        [Fact]
        public void Accumulate_WithAFactorAtOrBelowZero_ShouldKeepTheScaleAndTheGesture()
        {
            var pinch = Begun();
            Assert.False(pinch.Accumulate(0.0009, out _));

            Assert.False(pinch.Accumulate(-2.0, out double cumulativeScale));

            // Unlike a non-finite delta, this rejection consumes the carried
            // residual; the scale and the gesture itself are untouched.
            Assert.Equal(1.0, cumulativeScale, 12);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.True(pinch.IsActive);
            Assert.False(pinch.HasEnded);
        }

        [Fact]
        public void Accumulate_AtTheClampedMaximum_ShouldStayClamped()
        {
            var pinch = Begun();
            Assert.Equal(ViewportTouchPadPinch.MaxCumulativeScale, Accumulated(pinch, 1e9), 12);

            // A residual applies against the clamped scale, and the clamp
            // still wins.
            Assert.False(pinch.Accumulate(0.0009, out _));
            Assert.Equal(
                ViewportTouchPadPinch.MaxCumulativeScale,
                Accumulated(pinch, 0.0009),
                12);
        }

        // ---- Clamping -----------------------------------------------------

        [Fact]
        public void Accumulate_WithAnExtremeDelta_ShouldClampToTheMaximum()
        {
            var pinch = Begun();

            Assert.Equal(ViewportTouchPadPinch.MaxCumulativeScale, Accumulated(pinch, 1e9), 12);
            // Further growth cannot leave the clamp.
            Assert.Equal(ViewportTouchPadPinch.MaxCumulativeScale, Accumulated(pinch, 1e9), 12);
        }

        [Fact]
        public void Accumulate_WithAnExtremeNegativeDelta_ShouldClampToTheMinimum()
        {
            var pinch = Begun();

            // -1 (or less) is rejected, so the most negative accepted delta is
            // just above it and keeps the factor positive.
            Assert.Equal(ViewportTouchPadPinch.MinCumulativeScale, Accumulated(pinch, -0.999999), 12);
            Assert.Equal(ViewportTouchPadPinch.MinCumulativeScale, Accumulated(pinch, -0.999999), 12);
        }

        [Fact]
        public void Accumulate_AfterClampingAtTheMaximum_ShouldClampBackDown()
        {
            var pinch = Begun();
            Assert.Equal(ViewportTouchPadPinch.MaxCumulativeScale, Accumulated(pinch, 1e9), 12);

            Assert.Equal(ViewportTouchPadPinch.MinCumulativeScale, Accumulated(pinch, -0.999999), 12);
        }

        // ---- Rejected input -----------------------------------------------

        [Theory]
        [InlineData(-1.0)] // factor 0
        [InlineData(-2.0)] // factor negative
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Accumulate_WithAnUnusableDelta_ShouldKeepTheScaleAndStayActive(double delta)
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);

            // No throw: the rejection is a plain false.
            Assert.False(pinch.Accumulate(delta, out double cumulativeScale));

            Assert.Equal(1.5, cumulativeScale, 12);
            Assert.Equal(1.5, pinch.CumulativeScale, 12);
            Assert.True(pinch.IsActive);
            Assert.False(pinch.HasEnded);

            // The rejection does not poison the next usable delta.
            Assert.Equal(1.8, Accumulated(pinch, 0.2), 12);
        }

        // ---- Accumulate while inactive ------------------------------------

        [Fact]
        public void Accumulate_BeforeBegin_ShouldReturnFalseWithoutState()
        {
            var pinch = new ViewportTouchPadPinch();

            Assert.False(pinch.Accumulate(0.5, out double cumulativeScale));

            Assert.Equal(1.0, cumulativeScale, 12);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
        }

        [Fact]
        public void Accumulate_AfterARefusedBegin_ShouldNotArm()
        {
            var pinch = new ViewportTouchPadPinch();
            Assert.False(pinch.Begin(new TouchPadPinchBeginInput(
                IsMousePointer: false,
                TouchPinchActive: false,
                ToolGestureActive: false,
                PointerOverViewport: true,
                ViewportReady: true)));

            // Only a successful Begin (the MagnifyStarted event) arms.
            Assert.False(pinch.Accumulate(0.5, out _));

            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
        }

        [Fact]
        public void Accumulate_AfterEnd_ShouldNotRestartTheGesture()
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);
            Assert.True(pinch.End());

            Assert.False(pinch.Accumulate(0.5, out double cumulativeScale));

            Assert.Equal(1.5, cumulativeScale, 12);
            Assert.Equal(1.5, pinch.CumulativeScale, 12);
            Assert.False(pinch.IsActive);
            Assert.True(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);

            // A repeated late delta cannot reactivate or unlatch the end.
            Assert.False(pinch.Accumulate(0.5, out _));
            Assert.False(pinch.IsActive);
            Assert.True(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
        }

        // ---- ShouldAbort --------------------------------------------------

        [Fact]
        public void ShouldAbort_WhileInactive_ShouldBeFalse()
        {
            var pinch = new ViewportTouchPadPinch();

            Assert.False(pinch.ShouldAbort(toolGestureActive: true, pointerOverViewport: false));
            Assert.False(pinch.ShouldAbort(toolGestureActive: false, pointerOverViewport: false));
            Assert.False(pinch.ShouldAbort(toolGestureActive: true, pointerOverViewport: true));
        }

        [Theory]
        [InlineData(false, true, false)] // nothing changed
        [InlineData(true, true, true)]   // a modal tool took the gesture
        [InlineData(false, false, true)] // the pointer left the viewport
        [InlineData(true, false, true)]
        public void ShouldAbort_WhileActive_ShouldOnlyReactToAToolOrALeavingPointer(
            bool toolGestureActive, bool pointerOverViewport, bool expected)
        {
            var pinch = Begun();

            Assert.Equal(expected, pinch.ShouldAbort(toolGestureActive, pointerOverViewport));

            // Deciding is not ending: the caller owns the End.
            Assert.True(pinch.IsActive);
        }

        [Fact]
        public void ShouldAbort_AfterEnd_ShouldBeFalse()
        {
            var pinch = Begun();
            Assert.True(pinch.End());

            Assert.False(pinch.ShouldAbort(toolGestureActive: true, pointerOverViewport: false));
        }

        // ---- End ----------------------------------------------------------

        [Fact]
        public void End_ShouldSucceedOnce_AndLatchTheEndedState()
        {
            var pinch = Begun();
            Assert.Equal(1.25, Accumulated(pinch, 0.25), 12);

            Assert.True(pinch.End());

            Assert.False(pinch.IsActive);
            Assert.True(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
            // End keeps the last accumulated scale for the final flush; only
            // Reset returns to identity.
            Assert.Equal(1.25, pinch.CumulativeScale, 12);

            Assert.False(pinch.End());
            Assert.True(pinch.HasEnded);
            Assert.False(pinch.IsActive);
        }

        [Fact]
        public void End_WithoutABegin_ShouldBeFalse()
        {
            var pinch = new ViewportTouchPadPinch();

            Assert.False(pinch.End());

            Assert.False(pinch.HasEnded);
            Assert.False(pinch.IsActive);
        }

        [Fact]
        public void Begin_AfterEnd_ShouldStartAFreshGesture()
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);
            Assert.True(pinch.End());

            Assert.True(pinch.Begin(ValidBegin));

            Assert.True(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        // ---- Reset --------------------------------------------------------

        [Fact]
        public void Reset_AfterEnd_ShouldClearTheEndedLatchAndAllowANewBegin()
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);
            Assert.True(pinch.End());

            pinch.Reset();

            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.False(pinch.ShouldSuppressWheel);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.True(pinch.Begin(ValidBegin));
        }

        [Fact]
        public void Reset_WhileActive_ShouldDropTheGesture()
        {
            var pinch = Begun();
            Assert.Equal(1.5, Accumulated(pinch, 0.5), 12);

            pinch.Reset();

            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
            Assert.False(pinch.Accumulate(0.5, out _));
            Assert.True(pinch.Begin(ValidBegin));
        }

        [Fact]
        public void Reset_OnAFreshInstance_ShouldBeANoOp()
        {
            var pinch = new ViewportTouchPadPinch();

            pinch.Reset();

            Assert.False(pinch.IsActive);
            Assert.False(pinch.HasEnded);
            Assert.Equal(1.0, pinch.CumulativeScale, 12);
        }

        // ---- Independence -------------------------------------------------

        [Fact]
        public void TwoInstances_ShouldNotShareState()
        {
            var first = Begun();
            var second = Begun();

            Assert.Equal(1.5, Accumulated(first, 0.5), 12);
            Assert.Equal(0.5, Accumulated(second, -0.5), 12);

            Assert.True(first.End());

            Assert.False(first.IsActive);
            Assert.True(first.HasEnded);
            Assert.True(second.IsActive);
            Assert.False(second.HasEnded);
            Assert.True(second.ShouldSuppressWheel);
            Assert.Equal(1.5, first.CumulativeScale, 12);
            Assert.Equal(0.5, second.CumulativeScale, 12);

            second.Reset();

            Assert.True(first.HasEnded);
            Assert.False(second.HasEnded);
            Assert.Equal(1.0, second.CumulativeScale, 12);
        }
    }
}
