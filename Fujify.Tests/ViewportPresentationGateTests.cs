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
    /// Stage 2: the presentation gate that orders completed viewport frames.
    /// A frame may lag the current target (an older ROI is still an exact
    /// image-space shift and a slider frame is the latest completed edit), but
    /// it must never replace an already-presented newer frame or cross a photo
    /// epoch. A settle or a cached fit frame marks its sequence through
    /// <c>MarkPresented</c> so an older in-flight frame is discarded.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportPresentationGateTests
    {
        [Fact]
        public void FreshGate_IsEpochZero_AndAcceptsTheFirstSequence()
        {
            var gate = new ViewportPresentationGate();

            Assert.Equal(0, gate.Epoch);
            Assert.Equal(0, gate.LastPresentedSeq);

            Assert.True(gate.TryAccept(0, 1));
            Assert.Equal(1, gate.LastPresentedSeq);
            Assert.Equal(0, gate.Epoch);
        }

        [Fact]
        public void TryAccept_RejectsAnythingNotNewerThanTheLastPresentedSequence()
        {
            var gate = new ViewportPresentationGate();

            Assert.True(gate.TryAccept(0, 5));
            Assert.Equal(5, gate.LastPresentedSeq);

            // Equal, older and non-positive sequences are all rejected.
            Assert.False(gate.TryAccept(0, 5));
            Assert.False(gate.TryAccept(0, 4));
            Assert.False(gate.TryAccept(0, 1));
            Assert.False(gate.TryAccept(0, 0));
            Assert.False(gate.TryAccept(0, -1));
            Assert.Equal(5, gate.LastPresentedSeq);

            Assert.True(gate.TryAccept(0, 6));
            Assert.False(gate.TryAccept(0, 5));
            Assert.Equal(6, gate.LastPresentedSeq);

            Assert.True(gate.TryAccept(0, 10));
            Assert.Equal(10, gate.LastPresentedSeq);
        }

        [Fact]
        public void TryAccept_RejectsAFrameFromAnotherEpoch()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 3));
            Assert.Equal(3, gate.LastPresentedSeq);

            // Epoch 1 has not begun: a frame carrying it is from the future.
            Assert.False(gate.TryAccept(1, 4));
            Assert.Equal(3, gate.LastPresentedSeq);

            gate.BeginEpoch(1);

            Assert.Equal(1, gate.Epoch);
            Assert.Equal(0, gate.LastPresentedSeq);
            // The old epoch is now closed and starts at sequence one again.
            Assert.False(gate.TryAccept(0, 5));
            Assert.True(gate.TryAccept(1, 1));
            Assert.Equal(1, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(0, 6));
            Assert.False(gate.TryAccept(1, 1));
            Assert.True(gate.TryAccept(1, 2));
            Assert.Equal(2, gate.LastPresentedSeq);
        }

        [Fact]
        public void BeginEpoch_WithTheSameEpoch_KeepsThePresentedSequence()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 4));
            gate.BeginEpoch(0);
            Assert.Equal(0, gate.Epoch);
            Assert.Equal(4, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(0, 4));
            Assert.False(gate.TryAccept(0, 1));
            Assert.True(gate.TryAccept(0, 5));

            gate.BeginEpoch(1);
            Assert.True(gate.TryAccept(1, 2));
            gate.BeginEpoch(1);
            Assert.Equal(1, gate.Epoch);
            Assert.Equal(2, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(1, 1));
            Assert.True(gate.TryAccept(1, 3));
        }

        [Fact]
        public void Reset_ClearsTheEpochAndThePresentedSequence()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 5));

            gate.Reset();
            Assert.Equal(0, gate.Epoch);
            Assert.Equal(0, gate.LastPresentedSeq);
            Assert.True(gate.TryAccept(0, 5));

            gate.BeginEpoch(2);
            Assert.True(gate.TryAccept(2, 3));
            gate.Reset(7);
            Assert.Equal(7, gate.Epoch);
            Assert.Equal(0, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(2, 1));
            Assert.True(gate.TryAccept(7, 1));

            // Reset is unconditional: resetting to the same epoch still drops
            // the presented sequence so sequence one is accepted again.
            gate.Reset(7);
            Assert.Equal(7, gate.Epoch);
            Assert.Equal(0, gate.LastPresentedSeq);
            Assert.True(gate.TryAccept(7, 1));
        }

        [Fact]
        public void MarkPresented_AdvancesOnlyForward_AndOnlyInsideTheCurrentEpoch()
        {
            var gate = new ViewportPresentationGate();

            gate.MarkPresented(0, 5);
            Assert.Equal(5, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(0, 5));
            Assert.False(gate.TryAccept(0, 4));
            Assert.True(gate.TryAccept(0, 6));
            Assert.Equal(6, gate.LastPresentedSeq);

            // A lower mark never moves the presented sequence backwards.
            gate.MarkPresented(0, 3);
            Assert.Equal(6, gate.LastPresentedSeq);

            // A mark from another epoch is ignored.
            gate.MarkPresented(1, 99);
            Assert.Equal(6, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(1, 1));
            Assert.True(gate.TryAccept(0, 7));

            gate.BeginEpoch(1);
            Assert.Equal(0, gate.LastPresentedSeq);
            gate.MarkPresented(0, 99);
            Assert.Equal(0, gate.LastPresentedSeq);
            gate.MarkPresented(1, 4);
            Assert.Equal(4, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(1, 4));
            Assert.True(gate.TryAccept(1, 5));
        }

        [Fact]
        public void NewestCompletedFrame_IsAcceptedEvenWhenTheTargetAlreadyAdvanced()
        {
            var gate = new ViewportPresentationGate();
            // The current target is at sequence 8, but the newest frame that
            // completed was requested at 5: it is still accepted, because no
            // newer frame has been presented yet.
            Assert.True(gate.TryAccept(0, 5));
            Assert.Equal(5, gate.LastPresentedSeq);

            // Now the target's current frame (8) and later frames win, while
            // older completions are rejected.
            Assert.True(gate.TryAccept(0, 8));
            Assert.False(gate.TryAccept(0, 5));
            Assert.False(gate.TryAccept(0, 6));
            Assert.False(gate.TryAccept(0, 7));
            Assert.False(gate.TryAccept(0, 8));
            Assert.True(gate.TryAccept(0, 9));
        }

        [Fact]
        public void AnOlderFrameCannotOverwriteANewerPresentedFrame()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 10));

            // A late completion from an earlier request is rejected, and stays
            // rejected however often it is retried.
            for (int i = 0; i < 3; i++)
            {
                Assert.False(gate.TryAccept(0, 9));
                Assert.False(gate.TryAccept(0, 10));
            }
            Assert.Equal(10, gate.LastPresentedSeq);

            Assert.True(gate.TryAccept(0, 11));
            Assert.Equal(11, gate.LastPresentedSeq);
        }

        [Fact]
        public void ASettleOrFitCacheMark_RejectsAnOlderInFlightFrame()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 10));

            // The settle (or cached fit frame) presents the current content
            // generation through MarkPresented without going through TryAccept.
            gate.MarkPresented(0, 12);
            Assert.Equal(12, gate.LastPresentedSeq);

            Assert.False(gate.TryAccept(0, 11));
            Assert.False(gate.TryAccept(0, 12));
            Assert.True(gate.TryAccept(0, 13));
            Assert.Equal(13, gate.LastPresentedSeq);
        }

        [Fact]
        public void EpochChange_RejectsAFrameRequestedInThePreviousEpoch()
        {
            var gate = new ViewportPresentationGate();
            Assert.True(gate.TryAccept(0, 9));

            // Same sequence numbers, new photo/mode epoch: the old request
            // cannot be presented even though it is above the reset sequence.
            gate.BeginEpoch(1);
            Assert.False(gate.TryAccept(0, 10));
            Assert.False(gate.TryAccept(0, 9));
            Assert.Equal(0, gate.LastPresentedSeq);

            Assert.True(gate.TryAccept(1, 1));
            Assert.Equal(1, gate.LastPresentedSeq);
            Assert.False(gate.TryAccept(0, 11));
            Assert.True(gate.TryAccept(1, 2));
        }

        [Fact]
        public void GateOrdering_CombinesWithTheFrameViewTags()
        {
            // A pan frame drawn for an older ROI is still an exact image-space
            // shift under the newer target: the view differs, so IsExact is
            // false, but the gate accepts it until a newer frame is presented.
            ViewportViewTag frame = ViewportViewTag.Roi(
                34, 22, 100, 80, 100, 80, 1600, 1000, 1.0, 84, 62, 7, 11, 0);
            ViewportViewTag target = ViewportViewTag.Roi(
                36, 24, 100, 80, 100, 80, 1600, 1000, 1.0, 86, 64, 7, 12, 0);

            var gate = new ViewportPresentationGate();
            Assert.False(ViewportFrameMath.IsExact(frame, target));
            Assert.True(gate.TryAccept(frame.Epoch, frame.RequestSeq));

            ViewportFramePlacement placement = ViewportFrameMath.PlaceFrame(frame, target, 1.0);
            Assert.Equal(34, placement.Left);
            Assert.Equal(22, placement.Top);
            Assert.Equal(-2.0, placement.ShiftSourceX);
            Assert.Equal(-2.0, placement.ShiftSourceY);
            Assert.Equal(-2, placement.ShiftDeviceX);
            Assert.Equal(-2, placement.ShiftDeviceY);

            // The exact frame (sequence 12) is accepted next; the older frame
            // that already got its slot cannot be accepted twice.
            Assert.True(gate.TryAccept(target.Epoch, target.RequestSeq));
            Assert.True(ViewportFrameMath.IsExact(target, target));
            Assert.False(gate.TryAccept(frame.Epoch, frame.RequestSeq));
        }
    }
}
