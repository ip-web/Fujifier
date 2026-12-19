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
    /// <summary>
    /// Part 3: the edit-stage classifier the interactive routing reads.
    /// It must agree with the host's develop key exactly: a change the warm
    /// uploaded source already holds is finish-only and may be drawn by the
    /// host, everything else is develop-affecting and stays on the CPU
    /// draft (or a host warm). The routing rule then needs every condition.
    /// </summary>
    [Trait("Category", "Fast")]
    public class ViewportEditStageTests
    {
        private static void MutateFinish(RawEditParameters edit, string kind)
        {
            switch (kind)
            {
                case "exposure":
                    edit.ExposureEv = 0.8f;
                    break;
                case "contrast":
                    edit.Contrast = 25f;
                    break;
                case "highlights":
                    edit.Highlights = 30f;
                    break;
                case "shadows":
                    edit.Shadows = -20f;
                    break;
                case "whites":
                    edit.Whites = 15f;
                    break;
                case "blacks":
                    edit.Blacks = -15f;
                    break;
                case "saturation":
                    edit.Saturation = 20f;
                    break;
                case "vibrance":
                    edit.Vibrance = 20f;
                    break;
                case "vignette":
                    edit.Vignette = -30f;
                    break;
                case "parametric-curve":
                    edit.ParametricCurve.Highlights = 20f;
                    break;
                case "tone-curve":
                    edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.6f), new(1f, 1f)];
                    break;
                case "color-grading":
                    edit.ColorGrading.Shadows = new GradingWheel(210f, 20f, 0f);
                    break;
                case "film":
                    edit.Film.HalationAmount = 25f;
                    edit.Film.WbShadow = -10f;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static void MutateDevelop(RawEditParameters edit, string kind)
        {
            switch (kind)
            {
                case "white-balance":
                    edit.TemperatureKelvin = 4800f;
                    break;
                case "tint":
                    edit.Tint = 12f;
                    break;
                case "clarity":
                    edit.Clarity = 25f;
                    break;
                case "texture":
                    edit.Texture = 20f;
                    break;
                case "structure":
                    edit.Structure = 20f;
                    break;
                case "dehaze":
                    edit.Dehaze = 15f;
                    break;
                case "noise-reduction":
                    edit.NoiseReduction = 30f;
                    break;
                case "color-noise-reduction":
                    edit.ColorNoiseReduction = 40f;
                    break;
                case "sharpness":
                    edit.Sharpness = 25f;
                    break;
                case "defringe":
                    edit.Defringe = 20f;
                    break;
                case "mono":
                    edit.MonoFilter = MonoColorFilter.Red;
                    break;
                case "hot-pixels":
                    edit.RemoveHotPixels = false;
                    break;
                case "capture-sharpen":
                    edit.GreyCardCaptureSharpenAutoRadius = false;
                    edit.GreyCardCaptureSharpenRadius = 1.1f;
                    break;
                case "lens":
                    edit.LensManualDistortion = 20f;
                    break;
                case "crop":
                    edit.CropWidth = 0.8f;
                    edit.CropHeight = 0.8f;
                    break;
                case "spots":
                    edit.Spots.Add(new SpotAdjustment
                    {
                        Mode = SpotMode.Heal,
                        Size = 0.02f,
                        Feather = 35f,
                        Opacity = 100f,
                        Points = [new MaskStrokePoint(0.2f, 0.3f)]
                    });
                    break;
                case "lens-blur":
                    edit.LensBlur.Enabled = true;
                    edit.LensBlur.Amount = 60f;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        [Fact]
        public void AnUnchangedEditIsFinishOnly()
        {
            var edit = new RawEditParameters();
            RawEditParameters clone = edit.Clone();

            Assert.Equal(ViewportEditStage.FinishOnly,
                ViewportStageClassifier.Classify(edit, clone));
            Assert.Equal(ViewportEditStage.FinishOnly,
                ViewportStageClassifier.Classify(clone, edit));
            Assert.True(ViewportStageClassifier.IsFinishOnly(edit, clone));
        }

        [Theory]
        [InlineData("exposure")]
        [InlineData("contrast")]
        [InlineData("highlights")]
        [InlineData("shadows")]
        [InlineData("whites")]
        [InlineData("blacks")]
        [InlineData("saturation")]
        [InlineData("vibrance")]
        [InlineData("vignette")]
        [InlineData("parametric-curve")]
        [InlineData("tone-curve")]
        [InlineData("color-grading")]
        [InlineData("film")]
        public void FinishOnlyControlsClassifyAsFinishOnly(string kind)
        {
            var previous = new RawEditParameters();
            RawEditParameters next = previous.Clone();
            MutateFinish(next, kind);

            Assert.Equal(ViewportEditStage.FinishOnly,
                ViewportStageClassifier.Classify(previous, next));
            Assert.Equal(ViewportEditStage.FinishOnly,
                ViewportStageClassifier.Classify(next, previous));
            Assert.True(ViewportStageClassifier.IsFinishOnly(previous, next));
        }

        [Theory]
        [InlineData("white-balance")]
        [InlineData("tint")]
        [InlineData("clarity")]
        [InlineData("texture")]
        [InlineData("structure")]
        [InlineData("dehaze")]
        [InlineData("noise-reduction")]
        [InlineData("color-noise-reduction")]
        [InlineData("sharpness")]
        [InlineData("defringe")]
        [InlineData("mono")]
        [InlineData("hot-pixels")]
        [InlineData("capture-sharpen")]
        [InlineData("lens")]
        [InlineData("crop")]
        [InlineData("spots")]
        [InlineData("lens-blur")]
        public void DevelopAffectingControlsClassifyAsDevelopAffecting(string kind)
        {
            var previous = new RawEditParameters();
            RawEditParameters next = previous.Clone();
            MutateDevelop(next, kind);

            Assert.Equal(ViewportEditStage.DevelopAffecting,
                ViewportStageClassifier.Classify(previous, next));
            Assert.Equal(ViewportEditStage.DevelopAffecting,
                ViewportStageClassifier.Classify(next, previous));
            Assert.False(ViewportStageClassifier.IsFinishOnly(previous, next));
        }

        [Theory]
        [InlineData(0, true, true, null, true)]      // FinishOnly, every condition met
        [InlineData(0, false, true, null, false)]     // no host
        [InlineData(0, true, false, null, false)]     // finish stage not GPU compatible
        [InlineData(0, true, true, "crop active", false)]
        [InlineData(1, true, true, null, false)]      // DevelopAffecting
        [InlineData(1, true, true, "masks", false)]
        public void TheRoutingRuleNeedsEveryCondition(
            int stageCode,
            bool hostAvailable,
            bool finishCompatible,
            string? gateReason,
            bool expected)
        {
            Assert.Equal(expected, ViewportStageClassifier.ShouldRouteInteractiveFrameToHost(
                (ViewportEditStage)stageCode, hostAvailable, finishCompatible, gateReason));
        }
    }
}
