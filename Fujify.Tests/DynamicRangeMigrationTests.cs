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
using System.IO;
using System.Text.Json;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S5: the old continuous dynamic-range shoulder is stored as a number and
    /// migrates to the nearest discrete step on load, with ties rounded down.
    /// The migration is in memory only: loading a file never rewrites it.
    /// </summary>
    [Trait("Category", "Fast")]
    public class DynamicRangeMigrationTests
    {
        [Theory]
        [InlineData(-50d, DynamicRangeChoice.Dr100)]
        [InlineData(100d, DynamicRangeChoice.Dr100)]
        [InlineData(137d, DynamicRangeChoice.Dr100)]
        [InlineData(149.9d, DynamicRangeChoice.Dr100)]
        [InlineData(150d, DynamicRangeChoice.Dr100)] // DR100/DR200 midpoint: round down
        [InlineData(150.1d, DynamicRangeChoice.Dr200)]
        [InlineData(200d, DynamicRangeChoice.Dr200)]
        [InlineData(250d, DynamicRangeChoice.Dr200)]
        [InlineData(300d, DynamicRangeChoice.Dr200)] // DR200/DR400 midpoint: round down
        [InlineData(300.1d, DynamicRangeChoice.Dr400)]
        [InlineData(400d, DynamicRangeChoice.Dr400)]
        [InlineData(999d, DynamicRangeChoice.Dr400)]
        public void StoredNumbersMigrateToTheNearestStepRoundingTiesDown(
            double stored, DynamicRangeChoice expected)
        {
            Assert.Equal(expected, DynamicRangeChoices.FromStoredValue(stored));
        }

        [Theory]
        [InlineData(100d)]
        [InlineData(200d)]
        [InlineData(400d)]
        public void ValidStepsKeepTheirStoredNumber(double step)
        {
            var choice = (DynamicRangeChoice)(int)step;
            Assert.Equal(step, (double)DynamicRangeChoices.ToStoredStep(choice));
            Assert.Equal(choice, DynamicRangeChoices.Normalize(choice));
        }

        [Fact]
        public void EngineValueIsOmittedAtDr100AndExactAtDr200AndDr400()
        {
            Assert.Null(DynamicRangeChoices.ToEngineValue(DynamicRangeChoice.Dr100));
            Assert.Equal(200f, DynamicRangeChoices.ToEngineValue(DynamicRangeChoice.Dr200));
            Assert.Equal(400f, DynamicRangeChoices.ToEngineValue(DynamicRangeChoice.Dr400));

            using var doc = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(new RawEditParameters()));
            JsonElement tone = doc.RootElement.GetProperty("light").GetProperty("tone");
            Assert.False(tone.TryGetProperty("dynamic_range", out _));
        }

        [Fact]
        public void DeserializationMigratesOnceAndDoesNotRewriteTheStoredFile()
        {
            const string legacyJson =
                "{\"DynamicRange\":400,\"GreyCardDynamicRange\":250}";
            string path = Path.Combine(
                Path.GetTempPath(), $"drmigrate_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, legacyJson);
            try
            {
                var edit = JsonSerializer.Deserialize<RawEditParameters>(
                    File.ReadAllText(path))!;

                Assert.Equal(DynamicRangeChoice.Dr200, edit.DynamicRange);
                Assert.Null(edit.GreyCardDynamicRange);
                // Loading migrated in memory and did not touch the file.
                Assert.Equal(legacyJson, File.ReadAllText(path));

                // Idempotent: a second pass cannot move the step.
                edit.NormalizeDynamicRange();
                Assert.Equal(DynamicRangeChoice.Dr200, edit.DynamicRange);

                // The next save (only after an edit) writes the discrete value
                // under the same key and drops the legacy one.
                string saved = JsonSerializer.Serialize(edit);
                Assert.Contains("\"DynamicRange\":200", saved, StringComparison.Ordinal);
                Assert.DoesNotContain("GreyCardDynamicRange", saved, StringComparison.Ordinal);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void LegacyOverrideWinsOverTheStepOnLoad()
        {
            var edit = JsonSerializer.Deserialize<RawEditParameters>(
                "{\"DynamicRange\":400,\"GreyCardDynamicRange\":137}")!;

            Assert.Equal(DynamicRangeChoice.Dr100, edit.DynamicRange);
            Assert.Null(edit.GreyCardDynamicRange);
            Assert.Equal(DynamicRangeChoice.Dr100, edit.EffectiveDynamicRange);
        }
    }
}
