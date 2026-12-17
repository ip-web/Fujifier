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
    /// Part 4: the pure idle-warm rules. The delay is a constant, the start
    /// decision has no hidden state, and the cache keys cover the fields that
    /// must invalidate a cached frame. No clock, GPU or view model involved.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportWarmPolicyTests
    {
        [Fact]
        public void TheIdleDelayIsTheSettledRange()
        {
            // The brief's settle window is ~150-250 ms: long enough that a
            // slider still in motion never starts the warm, short enough that
            // it has finished by the time the user zooms or pans.
            Assert.InRange(ViewportWarmPolicy.IdleDelayMs, 150, 250);
        }

        [Fact]
        public void TheIdleWarmStartsOnlyWhenEverythingAllowsIt()
        {
            static bool Start(
                bool hostAvailable = true,
                bool suspended = false,
                bool hasPhoto = true,
                bool decoding = false,
                bool suppressed = false,
                bool dragging = false,
                bool cropMode = false,
                bool comparing = false,
                bool beforeAfter = false,
                bool disposed = false) =>
                ViewportWarmPolicy.ShouldStartIdleWarm(
                    hostAvailable, suspended, hasPhoto, decoding, suppressed,
                    dragging, cropMode, comparing, beforeAfter, disposed);

            Assert.True(Start(), "an idle editor with a host and a photo must warm");
            Assert.False(Start(hostAvailable: false), "no host");
            Assert.False(Start(suspended: true), "suspended host");
            Assert.False(Start(hasPhoto: false), "no photo");
            Assert.False(Start(decoding: true), "decoding");
            Assert.False(Start(suppressed: true), "render suppressed");
            Assert.False(Start(dragging: true), "slider drag");
            Assert.False(Start(cropMode: true), "crop mode");
            Assert.False(Start(comparing: true), "compare original");
            Assert.False(Start(beforeAfter: true), "before/after");
            Assert.False(Start(disposed: true), "disposed");
        }

        [Fact]
        public void TheFullEditKeyCoversFinishOnlyFields()
        {
            var baseEdit = new RawEditParameters();
            var contrast = new RawEditParameters { Contrast = 12f };
            var highlights = new RawEditParameters { Highlights = -20f };
            var vignette = new RawEditParameters { Vignette = 35f };

            Assert.NotEqual(
                ViewportWarmPolicy.FullEditKey(baseEdit),
                ViewportWarmPolicy.FullEditKey(contrast));
            Assert.NotEqual(
                ViewportWarmPolicy.FullEditKey(baseEdit),
                ViewportWarmPolicy.FullEditKey(highlights));
            Assert.NotEqual(
                ViewportWarmPolicy.FullEditKey(baseEdit),
                ViewportWarmPolicy.FullEditKey(vignette));
        }

        [Fact]
        public void TheFullEditKeyCoversDevelopFields()
        {
            var baseEdit = new RawEditParameters();
            var clarity = new RawEditParameters { Clarity = 20f };
            var whiteBalance = new RawEditParameters { TemperatureKelvin = 4800f };

            Assert.NotEqual(
                ViewportWarmPolicy.FullEditKey(baseEdit),
                ViewportWarmPolicy.FullEditKey(clarity));
            Assert.NotEqual(
                ViewportWarmPolicy.FullEditKey(baseEdit),
                ViewportWarmPolicy.FullEditKey(whiteBalance));
        }

        [Fact]
        public void TheSameEditContentHasTheSameFullEditKey()
        {
            var a = new RawEditParameters { Contrast = 8f, Saturation = 4f };
            var b = new RawEditParameters { Contrast = 8f, Saturation = 4f };

            Assert.Equal(
                ViewportWarmPolicy.FullEditKey(a),
                ViewportWarmPolicy.FullEditKey(b));
        }

        [Fact]
        public void TheFitFrameKeyCoversEveryComponent()
        {
            var edit = new RawEditParameters { Contrast = 8f };
            string reference = ViewportWarmPolicy.FitFrameKey("image-a", edit, 0.5f, 1600, 1000);

            Assert.Equal(
                reference,
                ViewportWarmPolicy.FitFrameKey("image-a", new RawEditParameters { Contrast = 8f }, 0.5f, 1600, 1000));
            Assert.NotEqual(
                reference,
                ViewportWarmPolicy.FitFrameKey("image-b", edit, 0.5f, 1600, 1000));
            Assert.NotEqual(
                reference,
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0.75f, 1600, 1000));
            Assert.NotEqual(
                reference,
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0.5f, 1601, 1000));
            Assert.NotEqual(
                reference,
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0.5f, 1600, 1001));
            // A finish-only change still changes the cached frame's identity.
            Assert.NotEqual(
                reference,
                ViewportWarmPolicy.FitFrameKey(
                    "image-a", new RawEditParameters { Contrast = 9f }, 0.5f, 1600, 1000));
        }

        [Fact]
        public void TheFitFrameKeyTreatsANonPositiveViewportAsOnePixel()
        {
            var edit = new RawEditParameters();
            Assert.Equal(
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0f, 1, 1),
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0f, 0, 0));
            Assert.Equal(
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0f, 1, 1),
                ViewportWarmPolicy.FitFrameKey("image-a", edit, 0f, -5, -7));
        }
    }
}
