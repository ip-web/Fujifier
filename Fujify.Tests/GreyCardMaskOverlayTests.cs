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
    // The GreyCard preview's mask tint must land where the pointer paints:
    // the preview is the frame, the mask lives in the turned plane.
    [Trait("Category", "Fast")]
    public class GreyCardMaskOverlayTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void OverlayMapsThePreviewThroughTheWholeGeometry(bool withRoi)
        {
            const int sourceWidth = 3000;
            const int sourceHeight = 2000;
            var edit = new RawEditParameters
            {
                Rotation90Steps = 1,
                StraightenAngleDeg = 5f,
                CropLeft = 0.12f,
                CropTop = 0.18f,
                CropWidth = 0.62f,
                CropHeight = 0.55f
            };
            Assert.True(edit.HasCrop);
            var mask = new ImageMask { Id = "subject", Opacity = 100f };
            mask.Components.Add(new MaskComponent
            {
                Type = MaskComponentType.RadialGradient,
                CenterX = 0.35f,
                CenterY = 0.55f,
                RadiusX = 0.08f,
                RadiusY = 0.05f,
                AngleDeg = 20f,
                Feather = 60f
            });

            (int canvasW, int canvasH) = SpotCoordinateMapper.CanvasSize(
                edit, sourceWidth, sourceHeight);
            int roiX = withRoi ? canvasW / 4 : 0;
            int roiY = withRoi ? canvasH / 5 : 0;
            int roiW = withRoi ? canvasW / 2 : canvasW;
            int roiH = withRoi ? canvasH / 2 : canvasH;
            const int width = 96;
            const int height = 72;
            byte[] bgra = new byte[width * height * 4];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = 128;
                bgra[i + 1] = 128;
                bgra[i + 2] = 128;
                bgra[i + 3] = 255;
            }

            GreyCardMaskOverlay.Composite(
                bgra, width, height, new[] { mask }, "subject", MaskOverlayStyle.Tint,
                roiX, roiY, roiW, roiH, edit, sourceWidth, sourceHeight);

            (int planeW, int planeH) = SpotCoordinateMapper.PlaneSize(
                edit, sourceWidth, sourceHeight);
            float sourceAspect = sourceWidth / (float)sourceHeight;
            float aspectScaleX = planeW >= planeH ? planeW / (float)planeH : 1f;
            float aspectScaleY = planeH > planeW ? planeH / (float)planeW : 1f;
            const float grey = 128f / 255f;
            bool sawMask = false;
            bool sawBackground = false;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    float dx = (roiX + (x + 0.5f) * roiW / width) / canvasW;
                    float dy = (roiY + (y + 0.5f) * roiH / height) / canvasH;
                    (float ux, float uy) = SpotCoordinateMapper.DisplayedToPlane(
                        edit, dx, dy, sourceAspect);
                    float alpha = MaskEvaluator.EvaluateMask(
                        mask, ux, uy, grey, grey, grey, grey, aspectScaleX, aspectScaleY);
                    float ov = Math.Clamp(alpha * 0.50f, 0f, 0.55f);
                    double expected = Math.Clamp(grey * (1f - ov) + 0.96f * ov, 0.0, 1.0);
                    int expectedRed = (int)Math.Round(expected * 255.0);
                    int idx = (y * width + x) * 4;
                    Assert.InRange(bgra[idx + 2], expectedRed - 1, expectedRed + 1);
                    sawMask |= alpha > 0.5f;
                    sawBackground |= alpha <= 0.001f;
                }
            }

            Assert.True(sawMask, "the radial must cover part of the preview or the check is vacuous");
            Assert.True(sawBackground, "the radial must leave part of the preview alone");
        }
    }
}
