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
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    // Auto-detected dust spots are found on the canvas preview and stored
    // in the plane: the same map the pointer uses must place them.
    [Trait("Category", "Fast")]
    public class SpotDetectionTests
    {
        private const int W = 400;
        private const int H = 300;

        private static float[] UniformBackground()
        {
            var rgb = new float[W * H * 3];
            Array.Fill(rgb, 0.6f);
            return rgb;
        }

        private static void DrawDarkDisc(float[] rgb, int cx, int cy, int radius)
        {
            for (int y = cy - radius; y <= cy + radius; y++)
            {
                for (int x = cx - radius; x <= cx + radius; x++)
                {
                    if (x < 0 || y < 0 || x >= W || y >= H) continue;
                    int dx = x - cx, dy = y - cy;
                    if (dx * dx + dy * dy > radius * radius) continue;
                    int i = (y * W + x) * 3;
                    rgb[i] = 0.18f;
                    rgb[i + 1] = 0.18f;
                    rgb[i + 2] = 0.18f;
                }
            }
        }

        [Fact]
        public void ADetectedSpotIsStoredInThePlaneNotTheCrop()
        {
            float[] rgb = UniformBackground();
            DrawDarkDisc(rgb, 220, 140, 9);
            var edit = new RawEditParameters
            {
                Rotation90Steps = 1,
                StraightenAngleDeg = 4f,
                CropLeft = 0.1f,
                CropTop = 0.15f,
                CropWidth = 0.6f,
                CropHeight = 0.55f
            };

            var spots = SpotDetection.DetectDustSpots(rgb, W, H, 60f, edit, 3000, 2000);

            SpotAdjustment spot = Assert.Single(spots);
            MaskStrokePoint point = Assert.Single(spot.Points);
            (float ux, float uy) = SpotCoordinateMapper.DisplayedToPlane(
                edit, (220 + 0.5f) / W, (140 + 0.5f) / H, 3000f / 2000f);
            Assert.Equal(ux, point.X, 2);
            Assert.Equal(uy, point.Y, 2);
        }

        [Fact]
        public void ADetectedSpotSizeIsAFractionOfThePlaneLongEdge()
        {
            float[] rgb = UniformBackground();
            DrawDarkDisc(rgb, 200, 150, 9);
            var plain = new RawEditParameters();
            var cropped = new RawEditParameters
            {
                CropLeft = 0.2f,
                CropTop = 0.2f,
                CropWidth = 0.5f,
                CropHeight = 0.5f
            };

            float plainSize = Assert.Single(
                SpotDetection.DetectDustSpots(rgb, W, H, 60f, plain, 3000, 2000)).Size;
            float croppedSize = Assert.Single(
                SpotDetection.DetectDustSpots(rgb, W, H, 60f, cropped, 3000, 2000)).Size;

            Assert.InRange(plainSize, 0.0041f, 0.0449f);
            (int planeW, int planeH) = SpotCoordinateMapper.PlaneSize(cropped, 3000, 2000);
            SpotCoordinateMapper.FrameRect frame = SpotCoordinateMapper.FramePixels(
                cropped, 3000, 2000);
            float expected = plainSize
                * (float)(Math.Max(frame.Width, frame.Height) / Math.Max(planeW, planeH));
            Assert.Equal(expected, croppedSize, 5);
        }
    }
}
