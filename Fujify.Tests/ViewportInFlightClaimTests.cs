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
using System.Threading;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The single-winner in-flight claim behind the viewport host-drag lane and
    /// the pan/zoom ROI refresh lane. Acquisition is a compare-and-exchange and
    /// release is an exchange, so the tests drive real contenders through a
    /// barrier and assert exactly one winner per round, never a duration.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportInFlightClaimTests
    {
        [Fact]
        public void TryAcquire_AcrossConcurrentContenders_HasExactlyOneWinnerInEveryRound()
        {
            const int contenders = 24;
            const int rounds = 256;
            var claim = new ViewportInFlightClaim();
            var winners = new int[rounds];
            using var barrier = new Barrier(contenders);
            var threads = new Thread[contenders];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread(() =>
                {
                    for (int round = 0; round < rounds; round++)
                    {
                        // All contenders call TryAcquire in the same window;
                        // nobody releases until every attempt has happened.
                        barrier.SignalAndWait();
                        bool won = claim.TryAcquire();
                        if (won) Interlocked.Increment(ref winners[round]);
                        barrier.SignalAndWait();
                        if (won) claim.Release();
                        barrier.SignalAndWait();
                    }
                })
                {
                    IsBackground = true,
                    Name = $"viewport-claim-contender-{i}"
                };
                threads[i].Start();
            }

            foreach (Thread thread in threads)
            {
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)),
                    "a claim contender did not finish");
            }

            int totalWinners = 0;
            for (int round = 0; round < rounds; round++)
            {
                int count = winners[round];
                totalWinners += count;
                Assert.True(count == 1,
                    $"round {round}: {count} contenders acquired the same claim (expected exactly 1)");
            }
            Assert.Equal(rounds, totalWinners);
            Assert.False(claim.IsHeld);
        }

        [Fact]
        public void Release_AcquiredOnlyOnce_IsTrueForExactlyOneConcurrentReleaser()
        {
            const int releasers = 16;
            var claim = new ViewportInFlightClaim();
            Assert.True(claim.TryAcquire());
            using var barrier = new Barrier(releasers);
            int released = 0;
            var threads = new Thread[releasers];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread(() =>
                {
                    barrier.SignalAndWait();
                    if (claim.Release()) Interlocked.Increment(ref released);
                })
                {
                    IsBackground = true,
                    Name = $"viewport-claim-releaser-{i}"
                };
                threads[i].Start();
            }

            foreach (Thread thread in threads)
            {
                Assert.True(thread.Join(TimeSpan.FromSeconds(30)),
                    "a claim releaser did not finish");
            }

            Assert.Equal(1, released);
            Assert.False(claim.IsHeld);
            Assert.False(claim.Release());
        }

        [Fact]
        public void Release_IsIdempotent_AndTheClaimCanBeReacquiredAfterwards()
        {
            var claim = new ViewportInFlightClaim();

            Assert.False(claim.IsHeld);
            // Releasing a claim nobody holds is a harmless no-op.
            Assert.False(claim.Release());
            Assert.False(claim.Release());

            Assert.True(claim.TryAcquire());
            Assert.True(claim.IsHeld);
            Assert.False(claim.TryAcquire());

            Assert.True(claim.Release());
            Assert.False(claim.IsHeld);
            // Repeated releases neither throw nor report a second release.
            Assert.False(claim.Release());
            Assert.False(claim.Release());
            Assert.False(claim.IsHeld);

            Assert.True(claim.TryAcquire());
            Assert.True(claim.IsHeld);
            Assert.False(claim.TryAcquire());
            Assert.True(claim.Release());
            Assert.False(claim.IsHeld);
        }
    }
}
