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
using System.Linq;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4c independent tests of the developed-source cache: ownership of
    /// the cached arrays, accounting under replacement and eviction, and the
    /// boundary cases of the LRU budget.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportSourceCacheContractTests
    {
        private static float[] Source(int floats, float value = 1f)
        {
            var array = new float[floats];
            Array.Fill(array, value);
            return array;
        }

        [Fact]
        public void ReStoringTheSameKeyReplacesItWithoutDoubleCounting()
        {
            var cache = new ViewportSourceCache(1024);
            string key = ViewportSourceCache.KeyFor("a.ARW", 1, 1, 0f, "d");
            float[] first = Source(16, 1f);
            float[] second = Source(16, 2f);

            Assert.True(cache.Store(key, "a.ARW", first, 1, 1));
            Assert.True(cache.Store(key, "a.ARW", second, 2, 2));

            Assert.Equal(1, cache.Count);
            Assert.Equal(64, cache.Bytes);
            Assert.Equal(2, cache.Stores);
            Assert.True(cache.TryGet(key, out float[] cached, out int width, out int height));
            Assert.Same(second, cached);
            Assert.Equal(2, width);
            Assert.Equal(2, height);
        }

        [Fact]
        public void AnEmptySourceIsRejected()
        {
            var cache = new ViewportSourceCache(1024);
            Assert.False(cache.Store("k", "a", Array.Empty<float>(), 0, 0));
            Assert.Equal(1, cache.Rejected);
            Assert.Equal(0, cache.Count);
            Assert.Equal(0, cache.Bytes);
        }

        [Fact]
        public void AZeroBudgetRefusesEveryStore()
        {
            var cache = new ViewportSourceCache();
            Assert.Equal(0, cache.BudgetBytes);
            Assert.False(cache.Store("k", "a", Source(4), 1, 1));
            Assert.Equal(1, cache.Rejected);
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void AStoredArrayIsNeverCopiedOrMutated()
        {
            var cache = new ViewportSourceCache(1024);
            string key = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            float[] stored = { 0.25f, 0.5f, 0.75f, 1f };
            Assert.True(cache.Store(key, "a", stored, 1, 1));

            Assert.True(cache.TryGet(key, out float[] first, out _, out _));
            Assert.Same(stored, first);
            float[] contents = (float[])stored.Clone();

            // A second lookup returns the same instance, still with the
            // original contents: the LRU bookkeeping does not touch the data.
            Assert.True(cache.TryGet(key, out float[] second, out _, out _));
            Assert.Same(first, second);
            Assert.Equal(contents, second);
        }

        [Fact]
        public void AnEvictedArrayStaysUsableByItsHolder()
        {
            var cache = new ViewportSourceCache(1024);
            string key = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            Assert.True(cache.Store(key, "a", Source(16, 0.5f), 1, 1));
            Assert.True(cache.TryGet(key, out float[] held, out _, out _));

            cache.BudgetBytes = 0;

            Assert.Equal(0, cache.Count);
            Assert.Equal(0, cache.Bytes);
            // Eviction only drops the cache's reference: the caller's array is
            // intact and can be stored again.
            Assert.Equal(16, held.Length);
            Assert.All(held, value => Assert.Equal(0.5f, value));
            cache.BudgetBytes = 1024;
            Assert.True(cache.Store(key, "a", held, 1, 1));
        }

        [Fact]
        public void TheOldestEntryIsDroppedFirstAndItsBytesAreReturned()
        {
            var cache = new ViewportSourceCache(1024);
            Assert.Equal(0, cache.EvictOldest());

            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            string b = ViewportSourceCache.KeyFor("b", 1, 1, 0f, "d");
            cache.Store(a, "a", Source(16), 1, 1);
            cache.Store(b, "b", Source(16), 1, 1);
            Assert.True(cache.TryGet(a, out _, out _, out _)); // a is now the newest

            Assert.Equal(64, cache.EvictOldest());
            Assert.False(cache.TryGet(b, out _, out _, out _));
            Assert.True(cache.TryGet(a, out _, out _, out _));
        }

        [Fact]
        public void ABudgetExactlyTheEntrySizeKeepsIt()
        {
            var cache = new ViewportSourceCache(64);
            string key = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            Assert.True(cache.Store(key, "a", Source(16), 1, 1));

            cache.BudgetBytes = 64;
            Assert.Equal(1, cache.Count);

            cache.BudgetBytes = 63;
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void TouchingAMissingImageChangesNothing()
        {
            var cache = new ViewportSourceCache(1024);
            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            cache.Store(a, "a", Source(16), 1, 1);
            var before = cache.SnapshotForTests();

            Assert.Equal(0, cache.TouchImages(new[] { "missing" }));
            Assert.Equal(0, cache.TouchImages(Array.Empty<string>()));

            var after = cache.SnapshotForTests();
            Assert.Equal(before.Count, after.Count);
            for (int i = 0; i < before.Count; i++)
            {
                Assert.Equal(before[i].Key, after[i].Key);
                Assert.Equal(before[i].LastUsed, after[i].LastUsed);
            }
        }

        [Fact]
        public void TouchingOneImageDoesNotMarkAnother()
        {
            var cache = new ViewportSourceCache(1024 * 1024);
            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            string b = ViewportSourceCache.KeyFor("b", 1, 1, 0f, "d");
            cache.Store(a, "a", Source(16), 1, 1);
            cache.Store(b, "b", Source(16), 1, 1);
            long aBefore = cache.SnapshotForTests().Single(entry => entry.Key == a).LastUsed;

            Assert.Equal(1, cache.TouchImages(new[] { "b" }));

            Assert.Equal(aBefore, cache.SnapshotForTests().Single(entry => entry.Key == a).LastUsed);
            // b was touched: shrinking to one entry evicts a, not b.
            cache.BudgetBytes = 64;
            Assert.True(cache.TryGet(b, out _, out _, out _));
        }

        [Fact]
        public void ClearingDropsEverythingButKeepsTheCounters()
        {
            var cache = new ViewportSourceCache(1024);
            cache.Store("k", "a", Source(16), 1, 1);
            cache.TryGet("missing", out _, out _, out _);

            cache.Clear();

            Assert.Equal(0, cache.Count);
            Assert.Equal(0, cache.Bytes);
            Assert.Equal(1, cache.Stores);
            Assert.Equal(1, cache.Misses);
        }

        [Fact]
        public void RemovingAnUnknownImageChangesNothing()
        {
            var cache = new ViewportSourceCache(1024);
            cache.Store("k", "a", Source(16), 1, 1);
            Assert.Equal(0, cache.RemoveImage("missing"));
            Assert.Equal(1, cache.Count);
        }
    }

    /// <summary>
    /// Stage 4c independent tests of the neighbour-retention rules.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportPrefetchPolicyContractTests
    {
        [Fact]
        public void EveryRetentionConditionIsNecessary()
        {
            static bool Retain(bool[] flags) =>
                ViewportPrefetchPolicy.ShouldRetainNeighbors(
                    flags[0], flags[1], flags[2], flags[3], flags[4],
                    flags[5], flags[6], flags[7], flags[8]);

            bool[] allowed = { true, false, true, false, false, false, false, false, false };
            Assert.True(Retain(allowed), "the idle, selected, on-host state must be allowed");
            for (int i = 0; i < allowed.Length; i++)
            {
                bool[] flipped = (bool[])allowed.Clone();
                flipped[i] = !flipped[i];
                Assert.False(Retain(flipped), $"condition {i} did not disable the retention");
            }
        }

        [Fact]
        public void TheNeighbourRadiusIsOneOnEachSide()
        {
            Assert.Equal(1, ViewportPrefetchPolicy.NeighborRadius);
        }

        [Fact]
        public void ARadiusPastTheListEndsStopsAtTheEnds()
        {
            var photos = new[] { "a", "b", "c" };
            Assert.Equal(
                new[] { "a", "c" },
                ViewportPrefetchPolicy.NeighborImageKeys(photos, 1, radius: 5));
            Assert.Empty(ViewportPrefetchPolicy.NeighborImageKeys(photos, 0, radius: 0));
        }
    }
}
