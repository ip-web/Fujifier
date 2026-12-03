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
using System.Text;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    public class GreyCardEditMapperTests
    {
        [Fact]
        public void RoundTripKeepsTheNeutralSubset()
        {
            var edit = new RawEditParameters
            {
                ExposureEv = -1.25f,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 4321f,
                Tint = 17f,
                Rotation90Steps = 3,
                FlipHorizontal = true,
                FlipVertical = false,
                CropLeft = 0.1f,
                CropTop = 0.05f,
                CropWidth = 0.8f,
                CropHeight = 0.75f,
                FilmProfile = FilmProfileId.ClassicNegative,
                LutStrength = 65f,
                Highlights = 20f
            };

            string json = GreyCardEditMapper.ToJson(edit, baseLiftEv: 0.7f);
            var mapped = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(mapped);
            var back = mapped!.Edit;

            Assert.Equal(0.7f, mapped.BaseLiftEv);
            Assert.Equal(edit.ExposureEv, back.ExposureEv, 5);
            Assert.Equal(WhiteBalancePreset.Custom, back.WhiteBalance);
            Assert.Equal(edit.TemperatureKelvin, back.TemperatureKelvin, 3);
            Assert.Equal(edit.Tint, back.Tint, 3);
            Assert.Equal(edit.Rotation90Steps, back.Rotation90Steps);
            Assert.Equal(edit.FlipHorizontal, back.FlipHorizontal);
            Assert.Equal(edit.CropLeft, back.CropLeft, 5);
            Assert.Equal(edit.CropWidth, back.CropWidth, 5);
            Assert.Equal(edit.FilmProfile, back.FilmProfile);
            Assert.Equal(edit.LutStrength, back.LutStrength, 3);
        }

        [Fact]
        public void WhiteBalancePresetsAndAsShotSurvive()
        {
            foreach (WhiteBalancePreset preset in new[]
                     {
                         WhiteBalancePreset.AsShot, WhiteBalancePreset.Daylight,
                         WhiteBalancePreset.Shade, WhiteBalancePreset.Custom
                     })
            {
                var edit = new RawEditParameters
                {
                    WhiteBalance = preset,
                    TemperatureKelvin = 5000f,
                    Tint = -10f
                };
                var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
                Assert.NotNull(back);
                Assert.Equal(preset, back!.Edit.WhiteBalance);
                if (preset != WhiteBalancePreset.AsShot)
                {
                    Assert.Equal(edit.TemperatureKelvin, back.Edit.TemperatureKelvin, 3);
                    Assert.Equal(edit.Tint, back.Edit.Tint, 3);
                }
            }
        }

        [Fact]
        public void TwelveGeometriesAreAllEightCanonicalSymmetries()
        {
            for (int steps = 0; steps < 4; steps++)
            foreach (bool h in new[] { false, true })
            foreach (bool v in new[] { false, true })
            {
                var edit = new RawEditParameters
                {
                    Rotation90Steps = steps,
                    FlipHorizontal = h,
                    FlipVertical = v
                };
                string once = GreyCardEditMapper.ToJson(edit);
                var back = GreyCardEditMapper.FromJson(once);
                Assert.NotNull(back);
                string twice = GreyCardEditMapper.ToJson(back!.Edit);
                Assert.Equal(once, twice);
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task JsonIsAcceptedByGreyCardItself()
        {
            if (!GreyCardNative.IsAvailable) return;

            var edit = new RawEditParameters
            {
                ExposureEv = 0.4f,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 6100f,
                Tint = 4f,
                Rotation90Steps = 1,
                FlipHorizontal = true,
                CropLeft = 0.2f,
                CropTop = 0.1f,
                CropWidth = 0.6f,
                CropHeight = 0.5f,
                FilmProfile = FilmProfileId.Eterna
            };
            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit, 0.2f));
            byte[] error = new byte[1024];
            await using var engine = new GreyCardRenderEngine();
            int code = GreyCardNative.gc_edit_set_json(
                engine.HandleForTests, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }
    }
}