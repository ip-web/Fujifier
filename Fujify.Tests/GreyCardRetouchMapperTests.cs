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

using System.Collections.Generic;
using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardRetouchMapperTests
    {
        [Fact]
        public void ZeroSpotsWriteNoRetouchSection()
        {
            string json = GreyCardEditMapper.ToJson(new RawEditParameters());
            using JsonDocument document = JsonDocument.Parse(json);
            Assert.False(document.RootElement.TryGetProperty("retouch", out _));
        }

        [Fact]
        public void ModesMapToHealCloneAndFillIsSkipped()
        {
            var edit = new RawEditParameters();
            edit.Spots.Add(Spot(SpotMode.Remove));
            edit.Spots.Add(Spot(SpotMode.Heal));
            edit.Spots.Add(Spot(SpotMode.Clone));
            edit.Spots.Add(Spot(SpotMode.Fill));

            using JsonDocument document = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement patches = document.RootElement.GetProperty("retouch").GetProperty("patches");
            Assert.Equal(3, patches.GetArrayLength());
            Assert.Equal("heal", patches[0].GetProperty("method").GetString());
            Assert.Equal("heal", patches[1].GetProperty("method").GetString());
            Assert.Equal("clone", patches[2].GetProperty("method").GetString());
        }

        [Fact]
        public void PointsRadiusFeatherOpacityAndSourceUseWidthUnits()
        {
            var edit = new RawEditParameters();
            var spot = Spot(SpotMode.Clone);
            spot.Points = [new MaskStrokePoint(0.2f, 0.3f), new MaskStrokePoint(0.25f, 0.35f)];
            spot.Size = 0.02f;
            spot.Feather = 35f;
            spot.Opacity = 80f;
            spot.SourceOffsetX = 0.1f;
            spot.SourceOffsetY = 0.15f;
            edit.Spots.Add(spot);

            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: 1.5f));
            JsonElement patch = document.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            JsonElement points = patch.GetProperty("points");
            Assert.Equal(2, points.GetArrayLength());
            Assert.Equal(0.2f, (float)points[0][0].GetDouble(), 5);
            Assert.Equal(0.3f, (float)points[0][1].GetDouble(), 5);
            Assert.Equal(0.02f, (float)patch.GetProperty("radius").GetDouble(), 5);
            Assert.Equal(0.35f, (float)patch.GetProperty("feather").GetDouble(), 5);
            Assert.Equal(0.8f, (float)patch.GetProperty("opacity").GetDouble(), 5);
            Assert.Equal(0.1f, (float)patch.GetProperty("source")[0].GetDouble(), 5);
            Assert.Equal(0.1f, (float)patch.GetProperty("source")[1].GetDouble(), 5);

            using JsonDocument portrait = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: 0.75f));
            JsonElement tallPatch = portrait.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            Assert.Equal(0.02f / 0.75f, (float)tallPatch.GetProperty("radius").GetDouble(), 5);
            Assert.Equal(0.15f / 0.75f, (float)tallPatch.GetProperty("source")[1].GetDouble(), 5);
        }

        [Fact]
        public void IdAndSeedAreDeterministicFromTheSpotId()
        {
            var edit = new RawEditParameters();
            var spot = Spot(SpotMode.Heal);
            spot.Id = "fixed-spot-id";
            edit.Spots.Add(spot);

            using JsonDocument first = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            using JsonDocument second = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement a = first.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            JsonElement b = second.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            Assert.Equal(a.GetProperty("id").GetInt64(), b.GetProperty("id").GetInt64());
            Assert.Equal(a.GetProperty("seed").GetUInt32(), b.GetProperty("seed").GetUInt32());
        }

        [Fact]
        public void WbShiftWritesTheShiftedAsShotTarget()
        {
            var edit = new RawEditParameters
            {
                WbShiftRed = 9,
                WbShiftBlue = -9
            };
            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, asShotKelvin: 6000f, asShotTint: 10f));
            JsonElement wb = document.RootElement.GetProperty("white_balance");
            Assert.Equal("custom", wb.GetProperty("mode").GetString());
            Assert.Equal(8025f, (float)wb.GetProperty("temperature").GetDouble(), 3);
            Assert.Equal(-0.02525f, (float)wb.GetProperty("tint").GetDouble(), 6);
        }

        [Fact]
        public void WbShiftClampsAtBothEnds()
        {
            var hot = new RawEditParameters { WbShiftRed = 9, WbShiftBlue = -9 };
            using JsonDocument high = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(hot, asShotKelvin: 9900f, asShotTint: 90f));
            JsonElement wbHigh = high.RootElement.GetProperty("white_balance");
            Assert.Equal(10000f, (float)wbHigh.GetProperty("temperature").GetDouble(), 3);
            Assert.Equal(-0.05f, (float)wbHigh.GetProperty("tint").GetDouble(), 6);

            var cold = new RawEditParameters { WbShiftRed = -9, WbShiftBlue = 9 };
            using JsonDocument low = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(cold, asShotKelvin: 2100f, asShotTint: -90f));
            JsonElement wbLow = low.RootElement.GetProperty("white_balance");
            Assert.Equal(2000f, (float)wbLow.GetProperty("temperature").GetDouble(), 3);
            Assert.Equal(0.05f, (float)wbLow.GetProperty("tint").GetDouble(), 6);
        }

        [Fact]
        public void ZeroShiftKeepsTodaysJsonExactly()
        {
            var edit = new RawEditParameters();
            string plain = GreyCardEditMapper.ToJson(edit);
            string withAsShot = GreyCardEditMapper.ToJson(
                edit, asShotKelvin: 6000f, asShotTint: 10f);
            Assert.Equal(plain, withAsShot);
        }

        [Fact]
        public void CustomPresetShiftResolvesFromPresetAndAsShot()
        {
            var edit = new RawEditParameters
            {
                WhiteBalance = WhiteBalancePreset.Daylight,
                WbShiftRed = 1
            };
            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, asShotKelvin: 6000f, asShotTint: 10f));
            JsonElement wb = document.RootElement.GetProperty("white_balance");
            Assert.Equal("custom", wb.GetProperty("mode").GetString());
            Assert.Equal("Daylight", wb.GetProperty("preset").GetString());
            Assert.Equal(5575f, (float)wb.GetProperty("temperature").GetDouble(), 3);
            Assert.Equal(-0.00175f, (float)wb.GetProperty("tint").GetDouble(), 6);
        }

        [Fact]
        public void UnsupportedItemsNameFillRedEyeAndLensBlur()
        {
            var fields = new List<string>();
            foreach (UnsupportedMask item in GreyCardRetouch.Unsupported)
            {
                fields.Add(item.Field);
            }
            Assert.Contains("Fill", fields);
            Assert.Contains("RedEye", fields);
            Assert.Contains("LensBlur", fields);
        }

        private static SpotAdjustment Spot(SpotMode mode) => new()
        {
            Mode = mode,
            Points = [new MaskStrokePoint(0.5f, 0.5f)],
            Size = 0.02f,
            Feather = 35f,
            Opacity = 100f
        };
    }
}