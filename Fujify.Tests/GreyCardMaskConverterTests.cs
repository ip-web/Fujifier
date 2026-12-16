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
using System.Linq;
using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardMaskConverterTests
    {
        private static ImageMask Mask(float opacity = 100f)
        {
            var mask = new ImageMask { Id = "mask-a", Opacity = opacity };
            mask.Components.Add(new MaskComponent
            {
                Type = MaskComponentType.LinearGradient,
                StartX = 0.1f,
                StartY = 0.2f,
                EndX = 0.9f,
                EndY = 0.8f
            });
            return mask;
        }

        [Fact]
        public void LinearGradientScalesTheVerticalUnitByTheFrameAspect()
        {
            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { Mask() }, frameAspect: 2f);

            GreyCardMaskEntry entry = Assert.Single(set.Masks);
            var shape = Assert.IsType<GreyCardLinearMaskShape>(entry.Mask.Components.Single().Shape);
            Assert.Equal(0.1, shape.From.U, 6);
            Assert.Equal(0.1, shape.From.V, 6);
            Assert.Equal(0.9, shape.To.U, 6);
            Assert.Equal(0.4, shape.To.V, 6);
            Assert.Empty(unsupported);
        }

        [Fact]
        public void OpacityAndInvertMapToOneAndTheMaskBit()
        {
            var mask = Mask(opacity: 40f);
            mask.IsInverted = true;

            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);

            GreyCardMaskEntry entry = Assert.Single(set.Masks);
            Assert.Equal(0.4, entry.Opacity, 6);
            Assert.True(entry.Mask.Invert);
        }

        [Fact]
        public void RadialCenterAndRadiiUseWidthUnitsForAThreeByTwoFrame()
        {
            var mask = new ImageMask { Id = "radial" };
            mask.Components.Add(new MaskComponent
            {
                Type = MaskComponentType.RadialGradient,
                CenterX = 0.5f,
                CenterY = 0.5f,
                RadiusX = 0.28f,
                RadiusY = 0.28f,
                AngleDeg = 0f,
                Feather = 50f
            });

            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1.5f);

            var shape = Assert.IsType<GreyCardRadialMaskShape>(
                Assert.Single(Assert.Single(set.Masks).Mask.Components).Shape);
            Assert.Equal(0.5, shape.Center.U, 6);
            Assert.Equal(0.5 / 1.5, shape.Center.V, 6);
            // k = H/W = 2/3: the circular normalized ellipse is 0.28
            // wide and 0.28 * k = 0.186667 tall in width units, with the
            // eigen axis turned a quarter counter-clockwise.
            Assert.Equal(0.28 * (2.0 / 3.0), shape.Radius.U, 6);
            Assert.Equal(0.28, shape.Radius.V, 6);
            Assert.Equal(90.0, shape.Angle, 6);
            Assert.Equal(0.5, shape.Feather, 6);
        }

        [Fact]
        public void BrushStrokeMapsItsPointsRadiusFeatherFlowAndOperation()
        {
            var mask = new ImageMask { Id = "brush" };
            var component = new MaskComponent { Type = MaskComponentType.Brush };
            component.Strokes.Add(new MaskBrushStroke
            {
                RadiusNorm = 0.1f,
                Feather = 60f,
                Flow = 80f,
                IsEraser = true,
                Points = new List<MaskStrokePoint> { new(0.5f, 0.5f) }
            });
            mask.Components.Add(component);

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 2f);

            var shape = Assert.IsType<GreyCardBrushMaskShape>(
                Assert.Single(Assert.Single(set.Masks).Mask.Components).Shape);
            GreyCardMaskStroke stroke = Assert.Single(shape.Strokes);
            Assert.Equal(GreyCardMaskStrokeOp.Erase, stroke.Op);
            Assert.Equal(0.05, stroke.Radius, 6);
            Assert.Equal(0.6, stroke.Feather, 6);
            Assert.Equal(0.8, stroke.Flow, 6);
            Assert.Equal(0.25, Assert.Single(stroke.Points).V, 6);
            Assert.Empty(unsupported);
        }

        [Fact]
        public void UnsupportedComponentsAndFieldsAreReported()
        {
            var mask = new ImageMask { Id = "unsupported" };
            mask.Components.Add(new MaskComponent { Type = MaskComponentType.Subject });
            mask.Adjustments.TemperatureShift = 40f;
            mask.Adjustments.Moire = 30f;

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);

            Assert.Empty(set.Masks);
            Assert.Contains(unsupported, u => u.Field == "component.Subject");
            Assert.Contains(unsupported, u => u.Field == "adjustments.temperature/tint");
            Assert.Contains(unsupported, u => u.Field == "adjustments.moire");
        }

        [Fact]
        public void BrushPressuresAndDensityTravelOnlyWhenTheyChangeTheFootprint()
        {
            var mask = new ImageMask { Id = "brush" };
            var component = new MaskComponent { Type = MaskComponentType.Brush };
            var stroke = new MaskBrushStroke
            {
                RadiusNorm = 0.1f,
                Feather = 60f,
                Flow = 80f,
                Points = new List<MaskStrokePoint> { new(0.5f, 0.5f), new(0.6f, 0.5f) },
                Pressures = new List<float> { 1f, 1f }
            };
            component.Strokes.Add(stroke);
            mask.Components.Add(component);

            var (plain, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            GreyCardMaskStroke plainStroke = Assert.Single(
                Assert.IsType<GreyCardBrushMaskShape>(Assert.Single(Assert.Single(plain.Masks).Mask.Components).Shape).Strokes);
            Assert.Null(plainStroke.Pressures);
            Assert.Null(plainStroke.Density);
            string plainJson = plain.ToJson();
            Assert.DoesNotContain("\"pressures\"", plainJson, System.StringComparison.Ordinal);
            Assert.DoesNotContain("\"density\"", plainJson, System.StringComparison.Ordinal);

            stroke.Pressures = new List<float> { 0.4f, 1f };
            stroke.Density = 35f;
            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            GreyCardMaskStroke mapped = Assert.Single(
                Assert.IsType<GreyCardBrushMaskShape>(Assert.Single(Assert.Single(set.Masks).Mask.Components).Shape).Strokes);
            Assert.Equal(0.4, mapped.Pressures![0], 6);
            Assert.Equal(1.0, mapped.Pressures[1], 6);
            Assert.Equal(0.35, mapped.Density!.Value, 6);
            Assert.Empty(unsupported);

            string json = set.ToJson();
            GreyCardMaskSet back = GreyCardMaskSet.FromJson(json);
            GreyCardMaskStroke roundTrip = Assert.Single(
                Assert.IsType<GreyCardBrushMaskShape>(Assert.Single(Assert.Single(back.Masks).Mask.Components).Shape).Strokes);
            Assert.Equal(0.4, roundTrip.Pressures![0], 6);
            Assert.Equal(1.0, roundTrip.Pressures[1], 6);
            Assert.Equal(0.35, roundTrip.Density!.Value, 6);
        }

        [Fact]
        public void AutoMaskIsNamedAndDensityIsNoLongerDropped()
        {
            var mask = new ImageMask { Id = "brush" };
            var component = new MaskComponent { Type = MaskComponentType.Brush };
            component.Strokes.Add(new MaskBrushStroke
            {
                RadiusNorm = 0.1f,
                Flow = 80f,
                Density = 35f,
                AutoMask = true,
                Points = new List<MaskStrokePoint> { new(0.5f, 0.5f) }
            });
            mask.Components.Add(component);

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            GreyCardMaskStroke mapped = Assert.Single(
                Assert.IsType<GreyCardBrushMaskShape>(Assert.Single(Assert.Single(set.Masks).Mask.Components).Shape).Strokes);
            Assert.Equal(0.35, mapped.Density!.Value, 6);
            Assert.Single(unsupported);
            Assert.Equal("brush.stroke.automask", unsupported[0].Field);
            Assert.DoesNotContain(unsupported, u => u.Field.Contains("density", System.StringComparison.Ordinal));
        }

        [Fact]
        public void RefineEdgesMapsToTheNativeRefineAmountAndStaysOutOfTheJsonAtZero()
        {
            var mask = Mask();
            var (plain, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            string plainJson = plain.ToJson();
            Assert.Equal(0.0, Assert.Single(plain.Masks).Mask.Refine, 6);
            Assert.DoesNotContain("\"refine\"", plainJson, System.StringComparison.Ordinal);

            mask.RefineEdges = 60f;
            var (refined, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            Assert.Equal(0.6, Assert.Single(refined.Masks).Mask.Refine, 6);
            Assert.Contains("\"refine\":0.6", refined.ToJson(), System.StringComparison.Ordinal);
        }

        [Fact]
        public void ARotatedRadialKeepsItsShapeInWidthUnits()
        {
            var mask = new ImageMask { Id = "rotated" };
            var component = new MaskComponent
            {
                Type = MaskComponentType.RadialGradient,
                CenterX = 0.4f,
                CenterY = 0.55f,
                RadiusX = 0.3f,
                RadiusY = 0.12f,
                AngleDeg = 30f,
                Feather = 40f
            };
            mask.Components.Add(component);

            const float frameAspect = 1.5f;
            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect);
            var shape = Assert.IsType<GreyCardRadialMaskShape>(
                Assert.Single(Assert.Single(set.Masks).Mask.Components).Shape);
            Assert.Equal(0.4, shape.Center.U, 6);
            Assert.Equal(0.55 / frameAspect, shape.Center.V, 6);

            // The plane ellipse and the native one are the same set of
            // points: both weights agree where the same position is read.
            for (int i = 0; i < 32; i++)
            {
                float px = 0.1f + 0.8f * (i % 8) / 7f;
                float py = 0.1f + 0.8f * (i / 8) / 3f;
                float plane = MaskEvaluator.EvaluateRadialGradient(component, px, py);
                float native = NativeRadial(shape, px, py / frameAspect);
                Assert.Equal(plane, native, 4);
            }
        }

        private static float NativeRadial(
            GreyCardRadialMaskShape shape, float u, float v)
        {
            double rad = shape.Angle * (Math.PI / 180.0);
            double c = Math.Cos(rad), s = Math.Sin(rad);
            double dx = u - shape.Center.U, dy = v - shape.Center.V;
            double x = (c * dx + s * dy) / shape.Radius.U;
            double y = (-s * dx + c * dy) / shape.Radius.V;
            double e = Math.Sqrt(x * x + y * y);
            double feather = Math.Clamp(shape.Feather, 0.0, 1.0);
            double t = Math.Clamp(
                (e - (1.0 - feather)) / Math.Max(1e-9, feather), 0.0, 1.0);
            return (float)(1.0 - t * t * (3.0 - 2.0 * t));
        }

        [Fact]
        public void AZeroOpacityMaskIsNotALiveMask()
        {
            var mask = Mask(opacity: 0f);
            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1.5f);
            Assert.Empty(set.Masks);

            // Amount scales the weight too, so 0% is the same no-op.
            mask.Opacity = 100f;
            mask.Adjustments.Amount = 0f;
            var (zeroAmount, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1.5f);
            Assert.Empty(zeroAmount.Masks);
        }

        [Fact]
        public void LocalTintFollowsTheGlobalTintDirection()
        {
            var mask = Mask();
            mask.Adjustments.TintShift = 40f;

            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1.5f);
            GreyCardMaskLook look = Assert.Single(set.Masks).Look;
            Assert.Equal(-0.4 * 0.05, look.Tint, 6);

            var edit = new RawEditParameters
            {
                WhiteBalance = WhiteBalancePreset.Custom,
                Tint = 40f
            };
            using JsonDocument doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            double globalTint = doc.RootElement
                .GetProperty("white_balance").GetProperty("tint").GetDouble();
            Assert.Equal(-0.02, globalTint, 6);
            Assert.Equal(globalTint, look.Tint, 6);
            Assert.True(look.Tint < 0,
                "a positive Fujify tint must move the mask toward magenta (negative Duv), as the global slider does");
        }

        [Fact]
        public void HueShiftMapsToTheLookAndIsReportedAsApproximate()
        {
            var mask = Mask();
            mask.Adjustments.HueShiftDeg = 30f;

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);

            GreyCardMaskLook look = Assert.Single(set.Masks).Look;
            Assert.Equal(30.0, look.HueShift, 6);
            Assert.Contains("\"hue_shift\":30", set.ToJson(), System.StringComparison.Ordinal);
            Assert.Contains(unsupported, u => u.Field == "adjustments.hue");

            mask.Adjustments.HueShiftDeg = 0f;
            var (plain, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            Assert.DoesNotContain("\"hue_shift\"", plain.ToJson(), System.StringComparison.Ordinal);
        }

        [Fact]
        public void VibranceMapsToTheNativeLocalColor()
        {
            var mask = Mask();
            mask.Adjustments.Vibrance = 40f;

            var (set, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);

            GreyCardMaskLook look = Assert.Single(set.Masks).Look;
            Assert.Equal(0.4, look.Vibrance, 6);
            Assert.Contains("\"vibrance\":0.4", set.ToJson(), System.StringComparison.Ordinal);
        }

        [Fact]
        public void ColorizeMapsToTheNativeTintAndIsReportedAsApproximate()
        {
            var mask = Mask();
            mask.Adjustments.ColorHue = 210f;
            mask.Adjustments.ColorSat = 60f;

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);

            GreyCardMaskLook look = Assert.Single(set.Masks).Look;
            Assert.Equal(210.0, look.ColorizeHue, 6);
            Assert.Equal(0.6, look.ColorizeAmount, 6);
            string json = set.ToJson();
            Assert.Contains("\"colorize_hue\":210", json, System.StringComparison.Ordinal);
            Assert.Contains("\"colorize_amount\":0.6", json, System.StringComparison.Ordinal);
            Assert.Contains(unsupported, u => u.Field == "adjustments.colorize");

            mask.Adjustments.ColorSat = 0f;
            var (plain, _) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            string plainJson = plain.ToJson();
            Assert.DoesNotContain("\"colorize_hue\"", plainJson, System.StringComparison.Ordinal);
            Assert.DoesNotContain("\"colorize_amount\"", plainJson, System.StringComparison.Ordinal);
        }

        [Fact]
        public void AmountScalesTheMaskOpacityUpToOneHundredPercent()
        {
            var mask = Mask(opacity: 80f);
            mask.Adjustments.Amount = 50f;

            var (set, unsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            Assert.Equal(0.4, Assert.Single(set.Masks).Opacity, 6);
            Assert.DoesNotContain(unsupported, u => u.Field == "adjustments.amount");

            mask.Adjustments.Amount = 150f;
            var (over, overUnsupported) = GreyCardMaskConverter.Convert(
                new List<ImageMask> { mask }, frameAspect: 1f);
            Assert.Equal(0.8, Assert.Single(over.Masks).Opacity, 6);
            Assert.Contains(overUnsupported, u => u.Field == "adjustments.amount");
        }

        [Fact]
        public void TheSerializedSetIsStableForTheSameMasks()
        {
            var masks = new List<ImageMask> { Mask() };

            var first = GreyCardMaskConverter.Convert(masks, frameAspect: 2f).Set.ToJson();
            var second = GreyCardMaskConverter.Convert(masks, frameAspect: 2f).Set.ToJson();

            Assert.Equal(first, second);
            GreyCardMaskSet back = GreyCardMaskSet.FromJson(first);
            Assert.Equal(1, back.Version);
            Assert.Single(back.Masks);
        }
    }
}
