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
using Fujify.Services.Camera;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Headless coverage for the rotate-layout landscape HUD: orientation detection, the portrait
    /// frame that covers a landscape window after rotation, the aspect-fit viewfinder rectangle,
    /// and the width cap that wraps film-simulation chips in the landscape rail.
    /// </summary>
    [Trait("Category", "Fast")]
    public sealed class CameraHudLayoutTests
    {
        [Theory]
        [InlineData(1920, 1080, true)]
        [InlineData(1080, 1920, false)]
        [InlineData(1440, 1080, true)]
        [InlineData(1200, 1080, false)]
        [InlineData(0, 1080, false)]
        [InlineData(1920, 0, false)]
        public void IsLandscape_UsesAspectThreshold_AndRejectsUnmeasuredBounds(double width, double height, bool expected)
        {
            Assert.Equal(expected, CameraHudLayout.IsLandscape(width, height));
        }

        [Fact]
        public void RotatedFrame_SwapsTheWindowSoThePortraitHudCoversIt()
        {
            Assert.Equal((1080d, 1920d), CameraHudLayout.ComputeRotatedFrameSize(1920, 1080));
            Assert.Equal((0d, 0d), CameraHudLayout.ComputeRotatedFrameSize(0, 1080));
        }

        [Fact]
        public void ViewfinderFit_Default43_IsLetterboxedInsideLandscapeWindow()
        {
            var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(1920, 1080, 1440, 1080, CameraAspectRatio.Standard43);
            Assert.Equal(1440d, w, 3);
            Assert.Equal(1080d, h, 3);
        }

        [Fact]
        public void ViewfinderFit_Widescreen_CropsThenFitsTheFullScreen()
        {
            var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(1920, 1080, 1440, 1080, CameraAspectRatio.Widescreen169);
            Assert.Equal(1920d, w, 3);
            Assert.Equal(1080d, h, 3);
        }

        [Fact]
        public void ViewfinderFit_Square_IsPillarboxed()
        {
            var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(1920, 1080, 1440, 1080, CameraAspectRatio.Square11);
            Assert.Equal(1080d, w, 3);
            Assert.Equal(1080d, h, 3);
        }

        [Fact]
        public void ViewfinderFit_PortraitFrame_InLandscapeWindow_IsNotStretched()
        {
            // A portrait frame shown on a landscape window keeps its ratio (pillarboxed).
            var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(1920, 1080, 1080, 1440, CameraAspectRatio.Standard43);
            Assert.Equal(810d, w, 3);
            Assert.Equal(1080d, h, 3);
        }

        [Fact]
        public void ViewfinderFit_PortraitWindow_MatchesTheCropAwareOverlay()
        {
            var (w, h) = CameraHudLayout.ComputeViewfinderFitSize(1080, 1920, 1080, 1440, CameraAspectRatio.Standard43);
            Assert.Equal(1080d, w, 3);
            Assert.Equal(1440d, h, 3);

            // 9:16 crop of a 3:4 portrait frame fills a 9:16 portrait window exactly.
            var (cw, ch) = CameraHudLayout.ComputeViewfinderFitSize(1080, 1920, 1080, 1440, CameraAspectRatio.Widescreen169);
            Assert.Equal(1080d, cw, 3);
            Assert.Equal(1920d, ch, 3);
        }

        [Fact]
        public void ViewfinderFit_UnmeasuredBounds_ReturnsContainer()
        {
            Assert.Equal((0d, 1080d), CameraHudLayout.ComputeViewfinderFitSize(0, 1080, 1440, 1080, "4:3"));
            Assert.Equal((1920d, 1080d), CameraHudLayout.ComputeViewfinderFitSize(1920, 1080, 0, 0, "4:3"));
        }

        [Fact]
        public void LutItemWidth_IsLimitedOnlyInLandscape()
        {
            Assert.True(double.IsNaN(CameraHudLayout.ComputeLutItemWidth(isLandscape: false)));
            double landscapeWidth = CameraHudLayout.ComputeLutItemWidth(isLandscape: true);
            Assert.Equal(CameraHudLayout.LandscapeLutItemWidth, landscapeWidth);
            Assert.InRange(landscapeWidth, 40, 160);
        }
    }
}