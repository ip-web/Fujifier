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
using System.Collections.Generic;
using System.Threading.Tasks;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 2: the latest-wins viewport frame scheduler with a fake start
    /// callback and no real clock. There is at most one in-flight request and
    /// one pending target; several targets submitted while one is in flight
    /// collapse onto the newest; tick-gated mode starts nothing until
    /// <c>OnTick</c> and starts at most one request per tick; without a tick
    /// requester the scheduler pumps inline so headless tests stay
    /// deterministic. No sleeps and no timing assertions.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportFrameSchedulerTests
    {
        private static ViewportViewTag Tag(long requestSeq, long editSeq = 0, long epoch = 0) =>
            ViewportViewTag.Fit(
                targetW: 100, targetH: 80, viewportPhysW: 1600, viewportPhysH: 1000,
                zoom: 1.0, centerX: 50, centerY: 40,
                editSeq: editSeq, requestSeq: requestSeq, epoch: epoch);

        private sealed class StartLog
        {
            public readonly List<(ViewportViewTag Tag, bool Exact)> Starts = new();
        }

        private static ViewportFrameScheduler NewScheduler(
            StartLog log, bool tickGated = false) =>
            new((ViewportViewTag tag, bool exact) => log.Starts.Add((tag, exact)), tickGated);

        [Fact]
        public void InlineMode_StartsTheFirstTarget_AndCollapsesLaterTargetsToTheLatestPending()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log);
            ViewportViewTag t1 = Tag(1);
            ViewportViewTag t2 = Tag(2);
            ViewportViewTag t3 = Tag(3);

            Assert.False(scheduler.TickGated);
            Assert.False(scheduler.HasWork);
            Assert.False(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.False(scheduler.HasPendingExact);
            Assert.Null(scheduler.InFlight);
            Assert.Null(scheduler.Pending);

            scheduler.SetTarget(t1);

            Assert.Single(log.Starts);
            Assert.Equal(t1, log.Starts[0].Tag);
            Assert.False(log.Starts[0].Exact);
            Assert.True(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.True(scheduler.HasWork);
            Assert.Equal(t1, scheduler.InFlight!.Value);
            Assert.Null(scheduler.Pending);

            // Two targets arrive while the first is in flight: neither starts
            // a second request, and the pending one is the latest only.
            scheduler.SetTarget(t2, exact: true);
            scheduler.SetTarget(t3);

            Assert.Single(log.Starts);
            Assert.True(scheduler.HasInFlight);
            Assert.True(scheduler.HasPending);
            Assert.True(scheduler.HasWork);
            Assert.Equal(t3, scheduler.Pending!.Value);
            Assert.False(scheduler.HasPendingExact);

            // Completion starts the pending latest inline (no tick needed).
            Assert.True(scheduler.OnRequestCompleted());

            Assert.Equal(2, log.Starts.Count);
            Assert.Equal(t3, log.Starts[1].Tag);
            Assert.False(log.Starts[1].Exact);
            Assert.True(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.Equal(t3, scheduler.InFlight!.Value);
            Assert.Null(scheduler.Pending);

            // No pending target: completion is the end of the lane.
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasWork);
            Assert.False(scheduler.HasInFlight);
            Assert.Null(scheduler.InFlight);
            Assert.False(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);

            // The lane is reusable once idle.
            scheduler.SetTarget(Tag(4));
            Assert.Equal(3, log.Starts.Count);
            Assert.Equal(Tag(4), log.Starts[2].Tag);
        }

        [Fact]
        public void InlineMode_CarriesTheExactFlagThroughThePendingSlotAndTheInFlightState()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log);
            ViewportViewTag t1 = Tag(1);
            ViewportViewTag t2 = Tag(2);
            ViewportViewTag t3 = Tag(3);

            scheduler.SetTarget(t1, exact: true);
            Assert.True(scheduler.HasPendingExact);
            Assert.True(log.Starts[0].Exact);

            scheduler.SetTarget(t2);
            scheduler.SetTarget(t3, exact: true);
            Assert.True(scheduler.HasPendingExact);
            Assert.Equal(t3, scheduler.Pending!.Value);

            Assert.True(scheduler.OnRequestCompleted());
            Assert.Equal(t3, log.Starts[1].Tag);
            Assert.True(log.Starts[1].Exact);
            Assert.True(scheduler.HasPendingExact);

            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasPendingExact);

            // A newer non-exact target replaces an exact pending target.
            scheduler.SetTarget(t1);
            scheduler.SetTarget(t2, exact: true);
            Assert.True(scheduler.HasPendingExact);
            scheduler.SetTarget(t3, exact: false);
            Assert.False(scheduler.HasPendingExact);
            Assert.True(scheduler.OnRequestCompleted());
            Assert.Equal(t1, log.Starts[2].Tag);
            Assert.Equal(t3, log.Starts[3].Tag);
            Assert.False(log.Starts[3].Exact);
        }

        [Fact]
        public void TickGated_NoTickMeansNoStart_AndTicksStartAtMostOneRequest()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log, tickGated: true);
            ViewportViewTag t1 = Tag(1);
            ViewportViewTag t2 = Tag(2);
            ViewportViewTag t3 = Tag(3);

            Assert.True(scheduler.TickGated);

            scheduler.SetTarget(t1);
            scheduler.SetTarget(t2);
            scheduler.SetTarget(t3, exact: true);

            // No tick yet: nothing may start, however many targets arrived.
            Assert.Empty(log.Starts);
            Assert.False(scheduler.HasInFlight);
            Assert.True(scheduler.HasPending);
            Assert.Equal(t3, scheduler.Pending!.Value);
            Assert.True(scheduler.HasPendingExact);

            Assert.True(scheduler.OnTick());
            Assert.Single(log.Starts);
            Assert.Equal(t3, log.Starts[0].Tag);
            Assert.True(log.Starts[0].Exact);
            Assert.True(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.Null(scheduler.Pending);

            // A tick while the request is in flight starts nothing.
            scheduler.SetTarget(Tag(4));
            Assert.False(scheduler.OnTick());
            Assert.Single(log.Starts);
            Assert.Equal(Tag(4), scheduler.Pending!.Value);

            // Completion alone is not a tick: the pending target stays pending.
            Assert.False(scheduler.OnRequestCompleted());
            Assert.Single(log.Starts);
            Assert.False(scheduler.HasInFlight);
            Assert.True(scheduler.HasPending);
            Assert.Equal(Tag(4), scheduler.Pending!.Value);

            Assert.True(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);
            Assert.Equal(Tag(4), log.Starts[1].Tag);
            Assert.False(scheduler.HasPending);
            Assert.True(scheduler.HasInFlight);

            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasWork);
            Assert.False(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);
        }

        [Fact]
        public void TickGated_CompletionWithAPendingTargetNeedsTheNextTick()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log, tickGated: true);
            ViewportViewTag t1 = Tag(1);
            ViewportViewTag t2 = Tag(2);

            scheduler.SetTarget(t1);
            Assert.True(scheduler.OnTick());
            Assert.Single(log.Starts);

            scheduler.SetTarget(t2);
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasInFlight);
            Assert.True(scheduler.HasPending);
            Assert.Single(log.Starts);

            Assert.True(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);
            Assert.Equal(t2, log.Starts[1].Tag);
            Assert.False(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);
        }

        [Fact]
        public void TickGated_TogglingThePropertyToInlineStartsTheNextTargetImmediately()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log, tickGated: true);
            scheduler.SetTarget(Tag(1));
            Assert.Empty(log.Starts);

            scheduler.TickGated = false;
            Assert.False(scheduler.TickGated);

            // The already-pending target is still waiting; a fresh inline
            // target starts at once because the lane is idle.
            scheduler.SetTarget(Tag(2));
            Assert.Single(log.Starts);
            Assert.Equal(Tag(2), log.Starts[0].Tag);
            Assert.True(scheduler.HasInFlight);
        }

        [Fact]
        public void OnRequestCompleted_WithoutAnInFlightRequest_IsHarmless()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log);
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.OnTick());
            Assert.False(scheduler.HasWork);
            Assert.Empty(log.Starts);
        }

        [Fact]
        public async Task WaitForIdleAsync_CompletesOnlyWhenNeitherARequestNorAPendingTargetRemains()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log);

            Assert.True(scheduler.WaitForIdleAsync().IsCompleted);

            scheduler.SetTarget(Tag(1));
            Task idle = scheduler.WaitForIdleAsync();
            Assert.False(idle.IsCompleted);

            scheduler.SetTarget(Tag(2));
            Assert.False(idle.IsCompleted);

            // Completion starts the pending target inline: the lane is still
            // busy, so the waiter must stay pending.
            Assert.True(scheduler.OnRequestCompleted());
            Assert.False(idle.IsCompleted);

            Assert.False(scheduler.OnRequestCompleted());
            // The scheduler returns the waiter wrapped in Task.WaitAsync(10 s),
            // so completion is observed asynchronously; await it rather than
            // reading IsCompleted synchronously.
            await idle.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(idle.IsCompleted);
            Assert.True(scheduler.WaitForIdleAsync().IsCompleted);
        }

        [Fact]
        public async Task WaitForIdleAsync_TickGatedWaitsForThePendingTargetToBeTickedAndCompleted()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log, tickGated: true);
            scheduler.SetTarget(Tag(1));
            Assert.True(scheduler.OnTick());
            Task idle = scheduler.WaitForIdleAsync();
            Assert.False(idle.IsCompleted);

            scheduler.SetTarget(Tag(2));
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(idle.IsCompleted);
            Assert.True(scheduler.HasPending);

            Assert.True(scheduler.OnTick());
            Assert.False(idle.IsCompleted);

            Assert.False(scheduler.OnRequestCompleted());
            await idle.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(idle.IsCompleted);
        }

        [Fact]
        public async Task Reset_ClearsBothLanes_CompletesTheWaiter_AndIgnoresTheLateOldCompletion()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log, tickGated: true);
            scheduler.SetTarget(Tag(1));
            Assert.True(scheduler.OnTick());
            scheduler.SetTarget(Tag(2));
            Task idle = scheduler.WaitForIdleAsync();
            Assert.False(idle.IsCompleted);

            scheduler.Reset();

            await idle.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(idle.IsCompleted);
            Assert.False(scheduler.HasWork);
            Assert.False(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.False(scheduler.HasPendingExact);
            Assert.Null(scheduler.InFlight);
            Assert.Null(scheduler.Pending);
            Assert.Single(log.Starts);

            // The old request completing after the reset must not start the
            // pending target that was cleared with it.
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.OnTick());
            Assert.Single(log.Starts);

            // The lane is usable again.
            scheduler.SetTarget(Tag(3));
            Assert.True(scheduler.OnTick());
            Assert.Equal(2, log.Starts.Count);
            Assert.Equal(Tag(3), log.Starts[1].Tag);
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasWork);
        }

        [Fact]
        public void Reset_FromInline_ReleasesTheInFlightFlagAndStartsFreshTargetsImmediately()
        {
            var log = new StartLog();
            ViewportFrameScheduler scheduler = NewScheduler(log);
            scheduler.SetTarget(Tag(1));
            scheduler.SetTarget(Tag(2));
            Assert.True(scheduler.HasInFlight);
            Assert.True(scheduler.HasPending);

            scheduler.Reset();
            Assert.False(scheduler.HasWork);
            Assert.Single(log.Starts);

            scheduler.SetTarget(Tag(3));
            Assert.Equal(2, log.Starts.Count);
            Assert.Equal(Tag(3), log.Starts[1].Tag);
            Assert.True(scheduler.HasInFlight);
            Assert.False(scheduler.HasPending);
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasWork);
        }

        [Fact]
        public void SchedulerWithoutAStartCallback_StillTracksTheLane()
        {
            var scheduler = new ViewportFrameScheduler();
            ViewportViewTag t1 = Tag(1);

            scheduler.SetTarget(t1);
            Assert.True(scheduler.HasInFlight);
            Assert.Equal(t1, scheduler.InFlight!.Value);

            scheduler.SetTarget(Tag(2));
            Assert.True(scheduler.HasPending);
            Assert.Equal(Tag(2), scheduler.Pending!.Value);

            Assert.True(scheduler.OnRequestCompleted());
            Assert.True(scheduler.HasInFlight);
            Assert.Equal(Tag(2), scheduler.InFlight!.Value);
            Assert.False(scheduler.OnRequestCompleted());
            Assert.False(scheduler.HasWork);
        }
    }
}
