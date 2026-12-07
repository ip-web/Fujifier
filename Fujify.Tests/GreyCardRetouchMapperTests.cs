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
        public void ModesMapToHealCloneAndFill()
        {
            var edit = new RawEditParameters();
            edit.Spots.Add(Spot(SpotMode.Remove));
            edit.Spots.Add(Spot(SpotMode.Heal));
            edit.Spots.Add(Spot(SpotMode.Clone));
            edit.Spots.Add(Spot(SpotMode.Fill));

            using JsonDocument document = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement patches = document.RootElement.GetProperty("retouch").GetProperty("patches");
            Assert.Equal(4, patches.GetArrayLength());
            Assert.Equal("heal", patches[0].GetProperty("method").GetString());
            Assert.Equal("heal", patches[1].GetProperty("method").GetString());
            Assert.Equal("clone", patches[2].GetProperty("method").GetString());
            Assert.Equal("fill", patches[3].GetProperty("method").GetString());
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
            // The spot list's y is over the height; the patch's is over
            // the width, so a 0.3 down the frame is 0.3 / 1.5 of width.
            Assert.Equal(0.3f / 1.5f, (float)points[0][1].GetDouble(), 5);
            Assert.Equal(0.02f, (float)patch.GetProperty("radius").GetDouble(), 5);
            Assert.Equal(0.35f, (float)patch.GetProperty("feather").GetDouble(), 5);
            Assert.Equal(0.8f, (float)patch.GetProperty("opacity").GetDouble(), 5);
            Assert.Equal(0.1f, (float)patch.GetProperty("source")[0].GetDouble(), 5);
            Assert.Equal(0.1f, (float)patch.GetProperty("source")[1].GetDouble(), 5);

            using JsonDocument portrait = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: 0.75f));
            JsonElement tallPatch = portrait.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            Assert.Equal(0.3f / 0.75f, (float)tallPatch.GetProperty("points")[0][1].GetDouble(), 5);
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
        public void UnsupportedItemsNameLensBlurOnly()
        {
            var fields = new List<string>();
            foreach (UnsupportedMask item in GreyCardRetouch.Unsupported)
            {
                fields.Add(item.Field);
            }
            Assert.DoesNotContain("Fill", fields);
            Assert.DoesNotContain("RedEye", fields);
            Assert.Contains("LensBlur", fields);
        }

        [Fact]
        public void HashWithTheTopBitSetStillWritesAU64Id()
        {
            var edit = new RawEditParameters();
            var spot = Spot(SpotMode.Heal);
            // FNV-1a of this id sets the top bit: before the fix the JSON
            // id was negative and the native edit JSON rejected the u64.
            spot.Id = "fixed-spot-id";
            edit.Spots.Add(spot);

            using JsonDocument first = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            using JsonDocument second = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement a = first.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            JsonElement b = second.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            ulong id = a.GetProperty("id").GetUInt64();
            Assert.True(id <= (ulong)long.MaxValue);
            Assert.Equal(id, b.GetProperty("id").GetUInt64());
            Assert.Equal(a.GetProperty("seed").GetUInt32(), b.GetProperty("seed").GetUInt32());
        }

        [Fact]
        public void PositiveHashedIdsKeepTheirNumber()
        {
            var edit = new RawEditParameters();
            var spot = Spot(SpotMode.Heal);
            // FNV-1a's top bit is clear for this id: the fix leaves it
            // alone, so the JSON stays what it always was.
            spot.Id = "00000000-0000-0000-0000-000000000000";
            edit.Spots.Add(spot);

            using JsonDocument document = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement patch = document.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            Assert.Equal(8950988243607919089UL, patch.GetProperty("id").GetUInt64());
        }

        [Fact]
        public void RepeatedIdsInOneEditStayUnique()
        {
            var edit = new RawEditParameters();
            var heal = Spot(SpotMode.Heal);
            heal.Id = "fixed-spot-id";
            var clone = Spot(SpotMode.Clone);
            clone.Id = "fixed-spot-id";
            edit.Spots.Add(heal);
            edit.Spots.Add(clone);

            using JsonDocument document = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement patches = document.RootElement.GetProperty("retouch").GetProperty("patches");
            ulong first = patches[0].GetProperty("id").GetUInt64();
            ulong second = patches[1].GetProperty("id").GetUInt64();
            Assert.NotEqual(first, second);
            Assert.True(first <= (ulong)long.MaxValue);
            Assert.True(second <= (ulong)long.MaxValue);
        }

        [Fact]
        public void RedEyesWriteAWidthUnitBlockAndAreOmittedAtZero()
        {
            var edit = new RawEditParameters();
            using (JsonDocument zero = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit)))
            {
                Assert.False(zero.RootElement.TryGetProperty("red_eye", out _));
            }

            edit.RedEyes.Add(new RedEyeCorrection
            {
                Id = "eye-a",
                CenterX = 0.25f,
                CenterY = 0.5f,
                RadiusX = 0.03f,
                RadiusY = 0.02f,
                PupilSize = 60f,
                Darken = 70f,
                IsPetEye = true,
                AddCatchlight = true,
                CatchlightOffsetX = -0.3f,
                CatchlightOffsetY = -0.2f
            });
            string json = GreyCardEditMapper.ToJson(edit, frameAspect: 1.5f);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement eye = document.RootElement.GetProperty("red_eye").GetProperty("eyes")[0];
            Assert.Equal("eye-a", eye.GetProperty("id").GetString());
            Assert.Equal(0.25f, (float)eye.GetProperty("center")[0].GetDouble(), 5);
            Assert.Equal(0.5f / 1.5f, (float)eye.GetProperty("center")[1].GetDouble(), 5);
            Assert.Equal(0.03f, (float)eye.GetProperty("radius")[0].GetDouble(), 5);
            Assert.Equal(0.02f, (float)eye.GetProperty("radius")[1].GetDouble(), 5);
            Assert.Equal(0.6f, (float)eye.GetProperty("pupil").GetDouble(), 5);
            Assert.Equal(0.7f, (float)eye.GetProperty("darken").GetDouble(), 5);
            Assert.True(eye.GetProperty("pet").GetBoolean());
            Assert.True(eye.GetProperty("catchlight").GetBoolean());
            Assert.Equal(-0.3f, (float)eye.GetProperty("catchlight_offset")[0].GetDouble(), 5);
            Assert.Equal(-0.2f, (float)eye.GetProperty("catchlight_offset")[1].GetDouble(), 5);
            Assert.Equal(json, GreyCardEditMapper.ToJson(edit, frameAspect: 1.5f));
        }

        [Fact]
        public void FillPatchesCarryTheOldFeatherAndNoSource()
        {
            var edit = new RawEditParameters();
            var fill = Spot(SpotMode.Fill);
            fill.Feather = 35f;
            fill.SourceOffsetX = 0.1f;
            fill.SourceOffsetY = 0.1f;
            edit.Spots.Add(fill);

            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: 1.5f));
            JsonElement patch = document.RootElement.GetProperty("retouch").GetProperty("patches")[0];
            Assert.Equal("fill", patch.GetProperty("method").GetString());
            // The old fill's inner edge is r*(1 - 0.8f), so the native
            // cover takes 0.8 of the saved feather.
            Assert.Equal(0.28f, (float)patch.GetProperty("feather").GetDouble(), 5);
            Assert.False(patch.TryGetProperty("source", out _));
        }

        [Fact]
        public void RedEyeRadiiGrowWithAPortraitFrameLikeASpots()
        {
            var edit = new RawEditParameters();
            edit.RedEyes.Add(new RedEyeCorrection { RadiusX = 0.04f, RadiusY = 0.02f });
            using JsonDocument document = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, frameAspect: 0.75f));
            JsonElement radius = document.RootElement.GetProperty("red_eye").GetProperty("eyes")[0]
                .GetProperty("radius");
            Assert.Equal(0.04f / 0.75f, (float)radius[0].GetDouble(), 5);
            Assert.Equal(0.02f / 0.75f, (float)radius[1].GetDouble(), 5);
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