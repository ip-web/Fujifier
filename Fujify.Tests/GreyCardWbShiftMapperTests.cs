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

using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S48 Stage 0 Part B: the Fujifilm R/B fine shift is now a supported
    /// GreyCard control. With a known as-shot white balance it becomes a
    /// custom target; without one it must not invent a target.
    /// </summary>
    [Trait("Category", "Fast")]
    public class GreyCardWbShiftMapperTests
    {
        [Fact]
        public void KnownAsShotRedShiftBecomesWarmerCustomTarget()
        {
            var edit = new RawEditParameters { WhiteBalance = WhiteBalancePreset.AsShot };
            edit.WbShiftRed = 9;

            using JsonDocument doc = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, asShotKelvin: 5500f, asShotTint: 0f));
            JsonElement wb = doc.RootElement.GetProperty("white_balance");

            Assert.Equal("custom", wb.GetProperty("mode").GetString());
            Assert.True(wb.GetProperty("temperature").GetSingle() > 5500f,
                "the red shift must raise the target temperature (warmer)");
            Assert.True(wb.GetProperty("tint").GetSingle() < 0f,
                "the red shift must move the GreyCard tint toward magenta");
        }

        [Fact]
        public void KnownAsShotBlueShiftBecomesCoolerCustomTarget()
        {
            var edit = new RawEditParameters { WhiteBalance = WhiteBalancePreset.AsShot };
            edit.WbShiftBlue = 9;

            using JsonDocument doc = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(edit, asShotKelvin: 5500f, asShotTint: 0f));
            JsonElement wb = doc.RootElement.GetProperty("white_balance");

            Assert.Equal("custom", wb.GetProperty("mode").GetString());
            Assert.True(wb.GetProperty("temperature").GetSingle() < 5500f,
                "the blue shift must lower the target temperature (cooler)");
            Assert.True(wb.GetProperty("tint").GetSingle() > 0f,
                "the blue shift must move the GreyCard tint toward green");
        }

        [Fact]
        public void UnknownAsShotKeepsTheAsShotModeAndSkipsTheShift()
        {
            var edit = new RawEditParameters { WhiteBalance = WhiteBalancePreset.AsShot };
            edit.WbShiftRed = 9;

            using JsonDocument doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement wb = doc.RootElement.GetProperty("white_balance");

            Assert.Equal("as_shot", wb.GetProperty("mode").GetString());
            Assert.False(wb.TryGetProperty("temperature", out _));
        }
    }
}