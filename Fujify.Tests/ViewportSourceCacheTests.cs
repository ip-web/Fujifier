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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Stage 4c: the developed-source cache and the neighbour retention
    /// rules, without a GPU or a view model.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportSourceCacheTests
    {
        private static float[] Source(int floats) => new float[floats];

        [Fact]
        public void AStoredSourceIsFoundByItsKey()
        {
            var cache = new ViewportSourceCache(1024 * 1024);
            string key = ViewportSourceCache.KeyFor("a.ARW", 100, 80, 0.5f, "dev");
            float[] rgb = Source(100 * 80 * 3);

            Assert.True(cache.Store(key, "a.ARW", rgb, 100, 80));
            Assert.True(cache.TryGet(key, out float[] cached, out int width, out int height));
            Assert.Same(rgb, cached);
            Assert.Equal(100, width);
            Assert.Equal(80, height);
            Assert.Equal(1, cache.Hits);
            Assert.Equal((long)rgb.LongLength * sizeof(float), cache.Bytes);

            Assert.False(cache.TryGet(
                ViewportSourceCache.KeyFor("a.ARW", 100, 80, 0.5f, "other"), out _, out _, out _));
            Assert.Equal(1, cache.Misses);
        }

        [Fact]
        public void TheLeastRecentlyUsedSourceIsEvictedFirst()
        {
            // 4 floats = 16 bytes per source, room for two.
            var cache = new ViewportSourceCache(32);
            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            string b = ViewportSourceCache.KeyFor("b", 1, 1, 0f, "d");
            string c = ViewportSourceCache.KeyFor("c", 1, 1, 0f, "d");
            Assert.True(cache.Store(a, "a", Source(4), 1, 1));
            Assert.True(cache.Store(b, "b", Source(4), 1, 1));
            // Touch a: b becomes the least recently used.
            Assert.True(cache.TryGet(a, out _, out _, out _));
            Assert.True(cache.Store(c, "c", Source(4), 1, 1));

            Assert.Equal(2, cache.Count);
            Assert.False(cache.TryGet(b, out _, out _, out _));
            Assert.True(cache.TryGet(a, out _, out _, out _));
            Assert.True(cache.TryGet(c, out _, out _, out _));
            Assert.Equal(1, cache.Evictions);
        }

        [Fact]
        public void ASourceLargerThanTheWholeBudgetIsNotStored()
        {
            var cache = new ViewportSourceCache(16);
            Assert.False(cache.Store("big", "a", Source(8), 2, 1));
            Assert.Equal(0, cache.Count);
            Assert.Equal(1, cache.Rejected);
        }

        [Fact]
        public void ShrinkingTheBudgetEvictsToFit()
        {
            var cache = new ViewportSourceCache(1024);
            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            string b = ViewportSourceCache.KeyFor("b", 1, 1, 0f, "d");
            // 16 floats = 64 bytes each.
            Assert.True(cache.Store(a, "a", Source(16), 1, 1));
            Assert.True(cache.Store(b, "b", Source(16), 1, 1));
            Assert.Equal(2, cache.Count);

            cache.BudgetBytes = 64;
            Assert.Equal(1, cache.Count);
            // b was the most recent, so a went.
            Assert.True(cache.TryGet(b, out _, out _, out _));
        }

        [Fact]
        public void TouchingTheNeighboursKeepsThemOverTheCurrentImage()
        {
            var cache = new ViewportSourceCache(1024 * 1024);
            string previous = ViewportSourceCache.KeyFor("previous.ARW", 1, 1, 0f, "d");
            string next = ViewportSourceCache.KeyFor("next.ARW", 1, 1, 0f, "d");
            string current = ViewportSourceCache.KeyFor("current.ARW", 1, 1, 0f, "d");
            cache.Store(previous, "previous.ARW", Source(16), 1, 1);
            cache.Store(next, "next.ARW", Source(16), 1, 1);
            cache.Store(current, "current.ARW", Source(16), 1, 1);

            Assert.Equal(2, cache.TouchImages(new[] { "previous.ARW", "next.ARW" }));
            // current is now the least recently used (two 64-byte entries fit)...
            cache.BudgetBytes = 128;
            Assert.False(cache.TryGet(current, out _, out _, out _));
            Assert.True(cache.TryGet(previous, out _, out _, out _));
            Assert.True(cache.TryGet(next, out _, out _, out _));
        }

        [Fact]
        public void RemovingAnImageDropsOnlyItsSources()
        {
            var cache = new ViewportSourceCache(1024);
            string a = ViewportSourceCache.KeyFor("a", 1, 1, 0f, "d");
            string aRoi = ViewportSourceCache.KeyFor("a", 2, 2, 0f, "d");
            string b = ViewportSourceCache.KeyFor("b", 1, 1, 0f, "d");
            cache.Store(a, "a", Source(16), 1, 1);
            cache.Store(aRoi, "a", Source(16), 2, 2);
            cache.Store(b, "b", Source(16), 1, 1);

            Assert.Equal(128, cache.RemoveImage("a"));
            Assert.Equal(1, cache.Count);
            Assert.True(cache.TryGet(b, out _, out _, out _));
        }

        [Fact]
        public void TheDevelopKeyIsPartOfTheSourceIdentity()
        {
            string a = ViewportSourceCache.KeyFor("a.ARW", 100, 80, 1.25f, "wb=1");
            string b = ViewportSourceCache.KeyFor("a.ARW", 100, 80, 1.25f, "wb=2");
            string c = ViewportSourceCache.KeyFor("a.ARW", 100, 80, 1.5f, "wb=1");
            string d = ViewportSourceCache.KeyFor("b.ARW", 100, 80, 1.25f, "wb=1");
            Assert.NotEqual(a, b);
            Assert.NotEqual(a, c);
            Assert.NotEqual(a, d);
            Assert.Equal(a, ViewportSourceCache.KeyFor("a.ARW", 100, 80, 1.25f, "wb=1"));
        }

        [Fact]
        public void TheNeighbourKeysAreThePreviousAndNextImages()
        {
            var photos = new List<string> { "a", "b", "c", "d" };
            Assert.Equal(new[] { "a", "c" }, ViewportPrefetchPolicy.NeighborImageKeys(photos, 1));
            Assert.Equal(new[] { "b" }, ViewportPrefetchPolicy.NeighborImageKeys(photos, 0));
            Assert.Equal(new[] { "c" }, ViewportPrefetchPolicy.NeighborImageKeys(photos, 3));
            Assert.Empty(ViewportPrefetchPolicy.NeighborImageKeys(photos, -1));
            Assert.Empty(ViewportPrefetchPolicy.NeighborImageKeys(photos, 4));
            Assert.Equal(
                new[] { "b", "d", "a" },
                ViewportPrefetchPolicy.NeighborImageKeys(photos, 2, radius: 2));
        }

        [Fact]
        public void RetentionIsRefusedWhileAnythingInteracts()
        {
            Assert.True(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, false, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, dragging: true, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, suspended: true, true, false, false, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                hostAvailable: false, false, true, false, false, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, hasSelection: false, false, false, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, decoding: true, false, false, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, false, cropMode: true, false, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, false, false, comparing: true, false, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, false, false, false, beforeAfter: true, false));
            Assert.False(ViewportPrefetchPolicy.ShouldRetainNeighbors(
                true, false, true, false, false, false, false, false, disposed: true));
        }
    }
}
