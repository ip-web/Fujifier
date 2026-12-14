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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S54: the shared right-drag brush resize session and the heal size
    /// mapping it feeds. Sensitivity, clamping and zoom scaling are the
    /// contract both the heal and the mask brush rely on.
    /// </summary>
    [Trait("Category", "Fast")]
    public class BrushSizeMathTests
    {
        [Fact]
        public void DragTo_MapsScreenTravelToSliderUnits()
        {
            var drag = new BrushSizeDrag(startScreenX: 100, startValue: 40f);

            Assert.Equal(40f, drag.DragTo(100, zoom: 1.0, 0f, 100f), 3);
            Assert.Equal(90f, drag.DragTo(200, zoom: 1.0, 0f, 100f), 3); // 100 px * 0.5
            Assert.Equal(15f, drag.DragTo(50, zoom: 1.0, 0f, 100f), 3);  // -50 px * 0.5
        }

        [Fact]
        public void DragTo_DividesTheTravelByTheViewportZoom()
        {
            var drag = new BrushSizeDrag(startScreenX: 0, startValue: 50f);

            // 100 screen px is 100 image px at 1x but 50 image px at 2x,
            // so the zoomed view grows the size half as fast.
            Assert.Equal(100f, drag.DragTo(100, zoom: 1.0, 0f, 100f), 3);
            Assert.Equal(75f, drag.DragTo(100, zoom: 2.0, 0f, 100f), 3);
            Assert.Equal(62.5f, drag.DragTo(100, zoom: 4.0, 0f, 100f), 3);
        }

        [Fact]
        public void DragTo_ClampsToTheBounds()
        {
            var drag = new BrushSizeDrag(startScreenX: 0, startValue: 50f);

            Assert.Equal(0f, drag.DragTo(-10000, zoom: 1.0, 0f, 100f), 3);
            Assert.Equal(100f, drag.DragTo(10000, zoom: 1.0, 0f, 100f), 3);
            Assert.Equal(4f, drag.DragTo(-10000, zoom: 1.0, 4f, 100f), 3);
        }

        [Fact]
        public void SliderToPixels_IsQuadraticBetweenTwoAndHundredFifty()
        {
            Assert.Equal(2f, BrushSizeMapping.SliderToPixels(0f), 3);
            Assert.Equal(150f, BrushSizeMapping.SliderToPixels(100f), 3);

            // Quadratic: the half-way position is well below the linear
            // mid-point so small radii get most of the travel.
            float middle = BrushSizeMapping.SliderToPixels(50f);
            Assert.True(middle < (BrushSizeMapping.MinPixels + BrushSizeMapping.MaxPixels) * 0.5f);

            for (float t = 0.1f; t <= 1.0f; t += 0.1f)
            {
                Assert.True(BrushSizeMapping.SliderToPixels(t * 100f) >
                            BrushSizeMapping.SliderToPixels((t - 0.1f) * 100f));
            }
        }

        [Fact]
        public void PixelsToSlider_InvertsTheMappingAndClamps()
        {
            Assert.Equal(BrushSizeMapping.DefaultSlider,
                BrushSizeMapping.PixelsToSlider(BrushSizeMapping.DefaultPixels), 3);
            Assert.Equal(0f, BrushSizeMapping.PixelsToSlider(1f), 3);
            Assert.Equal(100f, BrushSizeMapping.PixelsToSlider(400f), 3);

            for (float px = 2f; px <= 150f; px += 7f)
            {
                Assert.Equal(px,
                    BrushSizeMapping.SliderToPixels(BrushSizeMapping.PixelsToSlider(px)), 2);
            }
        }
    }
}
