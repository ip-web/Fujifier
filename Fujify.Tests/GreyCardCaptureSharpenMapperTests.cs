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

using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardCaptureSharpenMapperTests
    {
        [Fact]
        public void DefaultsWriteTheEnginesOwnCaptureStage()
        {
            string json = GreyCardEditMapper.ToJson(new RawEditParameters());
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement sharpen = document.RootElement.GetProperty("sharpen");

            Assert.True(sharpen.GetProperty("enabled").GetBoolean());
            Assert.True(sharpen.GetProperty("auto_radius").GetBoolean());
            Assert.Equal(0.75f, (float)sharpen.GetProperty("radius").GetDouble(), 3);
            Assert.Equal(10, sharpen.GetProperty("iterations").GetInt32());
            Assert.True(sharpen.GetProperty("auto_threshold").GetBoolean());
            Assert.Equal(0f, (float)sharpen.GetProperty("threshold").GetDouble(), 5);
        }

        [Fact]
        public void ValuesRoundTripThroughTheCaptureSection()
        {
            var edit = new RawEditParameters
            {
                GreyCardCaptureSharpenEnabled = false,
                GreyCardCaptureSharpenAutoRadius = false,
                GreyCardCaptureSharpenRadius = 1.35f,
                GreyCardCaptureSharpenIterations = 16,
                GreyCardCaptureSharpenAutoThreshold = false,
                GreyCardCaptureSharpenThreshold = 42f
            };

            string json = GreyCardEditMapper.ToJson(edit);
            var mapped = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(mapped);
            RawEditParameters back = mapped!.Edit;

            Assert.False(back.GreyCardCaptureSharpenEnabled);
            Assert.False(back.GreyCardCaptureSharpenAutoRadius);
            Assert.Equal(1.35f, back.GreyCardCaptureSharpenRadius, 3);
            Assert.Equal(16, back.GreyCardCaptureSharpenIterations);
            Assert.False(back.GreyCardCaptureSharpenAutoThreshold);
            Assert.Equal(42f, back.GreyCardCaptureSharpenThreshold, 3);
        }

        [Fact]
        public void OutputSharpenKeepsItsOwnSection()
        {
            var edit = new RawEditParameters { GreyCardSharpenAmount = 80f };
            string json = GreyCardEditMapper.ToJson(edit);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement output = document.RootElement.GetProperty("output_sharpen");

            Assert.True(output.GetProperty("enabled").GetBoolean());
            Assert.Equal(0.8f, (float)output.GetProperty("amount").GetDouble(), 3);
            // The capture section sits beside it, not in its place.
            Assert.True(document.RootElement.TryGetProperty("sharpen", out _));
        }

        [Fact]
        public void CaptureIsOffWhenTheEditSaysSo()
        {
            var edit = new RawEditParameters { GreyCardCaptureSharpenEnabled = false };
            string json = GreyCardEditMapper.ToJson(edit);
            using JsonDocument document = JsonDocument.Parse(json);
            Assert.False(
                document.RootElement.GetProperty("sharpen").GetProperty("enabled").GetBoolean());
        }
    }
}