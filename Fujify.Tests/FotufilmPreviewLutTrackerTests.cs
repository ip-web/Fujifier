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

using Fujify.Services.Camera.Fotufilm;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// The preview LUT tracker: a composed cube is reused for every frame while
    /// the (stock, document, expansion) key is unchanged, and a stale compose
    /// result cannot overwrite a newer selection.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class FotufilmPreviewLutTrackerTests
    {
        [Fact]
        public void CachedLookIsReusedUntilTheStockOrDocumentChanges()
        {
            var tracker = new FotufilmPreviewLutTracker();
            var lut = new FotufilmPreviewLut("astia100f", "{}", false, new float[2 * 2 * 2 * 3]);

            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out int generation));
            Assert.True(tracker.TryComplete(generation, lut));
            Assert.Same(lut, tracker.Current);

            // Frames read Current; same key means no recompose.
            Assert.False(tracker.TryBeginRequest("astia100f", "{}", false, out _));
            Assert.Same(lut, tracker.Current);

            Assert.True(tracker.TryBeginRequest("astia100f", "{\"paper\":\"glossy\"}", false, out _));
            Assert.True(tracker.TryBeginRequest("velvia50", "{}", false, out _));
        }

        [Fact]
        public void StaleComposeCannotOverwriteANewerSelection()
        {
            var tracker = new FotufilmPreviewLutTracker();
            var first = new FotufilmPreviewLut("astia100f", "{}", false, new float[2 * 2 * 2 * 3]);
            var second = new FotufilmPreviewLut("velvia50", "{}", false, new float[2 * 2 * 2 * 3]);

            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out int firstGeneration));
            Assert.True(tracker.TryBeginRequest("velvia50", "{}", false, out int secondGeneration));
            Assert.False(tracker.TryComplete(firstGeneration, first));
            Assert.True(tracker.TryComplete(secondGeneration, second));
            Assert.Same(second, tracker.Current);
        }

        [Fact]
        public void FailedComposeLeavesNoLookAndRetries()
        {
            var tracker = new FotufilmPreviewLutTracker();
            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out int generation));
            Assert.True(tracker.TryComplete(generation, null));
            Assert.Null(tracker.Current);

            // A null-look key is not treated as a cache hit.
            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out _));
        }

        [Fact]
        public void ResetForgetsTheLook()
        {
            var tracker = new FotufilmPreviewLutTracker();
            var lut = new FotufilmPreviewLut("astia100f", "{}", false, new float[2 * 2 * 2 * 3]);
            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out int generation));
            Assert.True(tracker.TryComplete(generation, lut));

            tracker.Reset();
            Assert.Null(tracker.Current);
            Assert.True(tracker.TryBeginRequest("astia100f", "{}", false, out _));
        }
    }
}