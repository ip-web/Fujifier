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
    /// Part 4: the CPU zoom/pan overscan window. Panning translates the last
    /// rendered frame while the visible ROI stays inside the overscanned
    /// region; leaving it is the only re-render. The pure seam decides that
    /// boundary, so no frame, clock or GPU is needed.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportOverscanTests
    {
        [Fact]
        public void TheOverscanIsOneAndAHalfViewports()
        {
            Assert.Equal(1.5, ViewportOverscan.Factor, 6);
        }

        [Fact]
        public void ExpandGrowsTheRoiAroundItsCentre()
        {
            var expanded = ViewportOverscan.Expand(100, 100, 200, 200, 1000, 1000);
            Assert.Equal((50, 50, 300, 300), expanded);
            Assert.Equal(100 + 200 / 2, expanded.X + expanded.Width / 2);
            Assert.Equal(100 + 200 / 2, expanded.Y + expanded.Height / 2);
        }

        [Fact]
        public void ExpandClampsToTheImageEdges()
        {
            // Against the top-left corner the window is clipped, not shifted.
            Assert.Equal((0, 0, 300, 300), ViewportOverscan.Expand(0, 0, 200, 200, 500, 500));
            // Against the bottom-right corner it is clipped to what remains.
            Assert.Equal((375, 375, 125, 125), ViewportOverscan.Expand(400, 400, 100, 100, 500, 500));
        }

        [Fact]
        public void ExpandOfAnEmptyRequestIsEmpty()
        {
            Assert.Equal((0, 0, 0, 0), ViewportOverscan.Expand(10, 10, 0, 10, 100, 100));
            Assert.Equal((0, 0, 0, 0), ViewportOverscan.Expand(10, 10, 10, 0, 100, 100));
            Assert.Equal((0, 0, 0, 0), ViewportOverscan.Expand(10, 10, 10, 10, 0, 100));
        }

        [Fact]
        public void ContainsIsThePanReRenderBoundary()
        {
            var outer = ViewportOverscan.Expand(500, 400, 200, 100, 2000, 1500);
            Assert.Equal((450, 375, 300, 150), outer);

            // The visible ROI and a small pan are covered: translate, do not render.
            Assert.True(ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, 500, 400, 200, 100));
            Assert.True(ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, outer.X + 1, outer.Y + 1, 200, 100));
            // A pan that leaves the overscanned region needs a new render.
            Assert.False(ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, outer.X + outer.Width - 100, outer.Y, 200, 100));
            // Exactly touching the far edge still counts as covered.
            Assert.True(ViewportOverscan.Contains(
                outer.X, outer.Y, outer.Width, outer.Height,
                outer.X + outer.Width - 200, outer.Y + outer.Height - 100, 200, 100));
            // An empty visible ROI is never covered.
            Assert.False(ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, outer.X, outer.Y, 0, 100));
        }

        [Fact]
        public void PanningInsideTheOverscanKeepsTheLastFrame()
        {
            var outer = ViewportOverscan.Expand(800, 600, 400, 300, 4000, 3000);
            Assert.Equal((700, 525, 600, 450), outer);
            foreach ((int x, int y) in new[] { (801, 601), (800, 550), (outer.X, outer.Y) })
            {
                Assert.True(
                    ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, x, y, 400, 300),
                    $"a pan to ({x},{y}) is inside the overscan window");
            }
            foreach ((int x, int y) in new[] { (outer.X - 1, outer.Y), (outer.X, outer.Y + 200) })
            {
                Assert.False(
                    ViewportOverscan.Contains(outer.X, outer.Y, outer.Width, outer.Height, x, y, 400, 300),
                    $"a pan to ({x},{y}) leaves the overscan window and must re-render");
            }
        }

        [Fact]
        public void ShouldExpandOnlyWhenTheRoiIsComparableToTheViewport()
        {
            // A 100 % ROI is exactly the viewport.
            Assert.True(ViewportOverscan.ShouldExpand(1600, 1000, 1600, 1000));
            // The documented boundary: ROI area >= viewport area / 8.
            Assert.True(ViewportOverscan.ShouldExpand(800, 250, 1600, 1000));
            Assert.False(ViewportOverscan.ShouldExpand(799, 250, 1600, 1000));
            // A deep zoom renders a small target already: no overscan.
            Assert.False(ViewportOverscan.ShouldExpand(400, 250, 1600, 1000));
            // Degenerate sizes never expand.
            Assert.False(ViewportOverscan.ShouldExpand(0, 100, 1600, 1000));
            Assert.False(ViewportOverscan.ShouldExpand(100, 100, 0, 1000));
        }
    }
}
