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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// S5 contract for the discrete dynamic-range choice, written independently
    /// of the implementation: the three stored numbers, migration from the old
    /// continuous shoulder (nearest step, ties round down), numeric JSON
    /// persistence under the historical key, recipe import/export, engine JSON
    /// parity with the old slider, and the absence of a free-value API.
    /// </summary>
    [Trait("Category", "Fast")]
    public class DynamicRangeChoiceContractTests
    {
        /// <summary>The editor clipboard serializes a recipe with indentation
        /// only (PhotoEditorViewModel.RecipeJsonOptions), so these options
        /// reproduce the exact JSON shape that is copied and pasted.</summary>
        private static readonly JsonSerializerOptions RecipeClipboardJson = new()
        {
            WriteIndented = true
        };

        // ---------------------------------------------------------------
        // 1. The three steps and their stored/engine values.
        // ---------------------------------------------------------------

        [Fact]
        public void Steps_ShouldBeTheThreeStoredNumbersInDisplayOrder()
        {
            Assert.Equal(100, (int)DynamicRangeChoice.Dr100);
            Assert.Equal(200, (int)DynamicRangeChoice.Dr200);
            Assert.Equal(400, (int)DynamicRangeChoice.Dr400);

            Assert.Equal(
                new[]
                {
                    DynamicRangeChoice.Dr100,
                    DynamicRangeChoice.Dr200,
                    DynamicRangeChoice.Dr400
                },
                DynamicRangeChoices.All.ToArray());

            foreach (DynamicRangeChoice choice in DynamicRangeChoices.All)
            {
                Assert.Equal((int)choice, choice.ToStoredStep());
                Assert.Equal(choice, choice.Normalize());
            }
        }

        [Fact]
        public void FromStoredValue_ShouldParseEachStepFromIntAndDouble()
        {
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(100));
            Assert.Equal(DynamicRangeChoice.Dr200, DynamicRangeChoices.FromStoredValue(200));
            Assert.Equal(DynamicRangeChoice.Dr400, DynamicRangeChoices.FromStoredValue(400));

            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(100d));
            Assert.Equal(DynamicRangeChoice.Dr200, DynamicRangeChoices.FromStoredValue(200d));
            Assert.Equal(DynamicRangeChoice.Dr400, DynamicRangeChoices.FromStoredValue(400d));

            // The int overload is exactly the double one: no separate table.
            foreach (int value in new[] { 0, 99, 100, 137, 150, 151, 200, 250, 300, 301, 350, 400, 999 })
            {
                Assert.Equal(
                    DynamicRangeChoices.FromStoredValue((double)value),
                    DynamicRangeChoices.FromStoredValue(value));
            }
        }

        [Fact]
        public void FromStoredValue_ShouldFallBackToDr100ForNonFiniteAndNegativeValues()
        {
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(double.NaN));
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(double.PositiveInfinity));
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(double.NegativeInfinity));
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(-50d));
            Assert.Equal(DynamicRangeChoice.Dr100, DynamicRangeChoices.FromStoredValue(0d));
        }

        [Fact]
        public void ToEngineValue_ShouldOmitDr100AndEmitTheExactLegacyNumbers()
        {
            Assert.Null(DynamicRangeChoice.Dr100.ToEngineValue());
            Assert.Equal(200f, DynamicRangeChoice.Dr200.ToEngineValue());
            Assert.Equal(400f, DynamicRangeChoice.Dr400.ToEngineValue());

            // An undefined enum value is folded before it can reach the engine.
            Assert.Null(((DynamicRangeChoice)150).ToEngineValue());
            Assert.Equal(200f, ((DynamicRangeChoice)250).ToEngineValue());
            Assert.Equal(200f, ((DynamicRangeChoice)300).ToEngineValue());
            Assert.Equal(400f, ((DynamicRangeChoice)350).ToEngineValue());
            Assert.Equal(400f, ((DynamicRangeChoice)999).ToEngineValue());
        }

        [Theory]
        [InlineData(137, DynamicRangeChoice.Dr100)]
        [InlineData(150, DynamicRangeChoice.Dr100)]
        [InlineData(151, DynamicRangeChoice.Dr200)]
        [InlineData(250, DynamicRangeChoice.Dr200)]
        [InlineData(300, DynamicRangeChoice.Dr200)]
        [InlineData(301, DynamicRangeChoice.Dr400)]
        [InlineData(350, DynamicRangeChoice.Dr400)]
        [InlineData(999, DynamicRangeChoice.Dr400)]
        public void Normalize_ShouldFoldUndefinedEnumValuesToTheNearestStep(
            int stored, DynamicRangeChoice expected)
        {
            var free = (DynamicRangeChoice)stored;
            Assert.Equal(expected, free.Normalize());
            Assert.Equal((int)expected, free.ToStoredStep());
        }

        // ---------------------------------------------------------------
        // 2. Migration from real JSON fixtures (ties round down).
        // ---------------------------------------------------------------

        [Theory]
        [InlineData("{\"DynamicRange\":100}", DynamicRangeChoice.Dr100)]
        [InlineData("{\"DynamicRange\":200}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"DynamicRange\":400}", DynamicRangeChoice.Dr400)]
        [InlineData("{\"DynamicRange\":250}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"DynamicRange\":137}", DynamicRangeChoice.Dr100)]
        [InlineData("{\"DynamicRange\":999}", DynamicRangeChoice.Dr400)]
        [InlineData("{\"DynamicRange\":150}", DynamicRangeChoice.Dr100)] // 100/200 midpoint: round down
        [InlineData("{\"DynamicRange\":300}", DynamicRangeChoice.Dr200)] // 200/400 midpoint: round down
        [InlineData("{\"DynamicRange\":350}", DynamicRangeChoice.Dr400)]
        // The pre-S5 DynamicRange was an int, so only whole numbers can exist
        // under this key; the fractional migration cases live on the legacy
        // float key below.
        [InlineData("{\"DynamicRange\":299}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"DynamicRange\":301}", DynamicRangeChoice.Dr400)]
        public void StoredDynamicRangeJson_ShouldMigrateToTheNearestStep(
            string json, DynamicRangeChoice expected)
        {
            RawEditParameters edit = Load(json);

            Assert.Equal(expected, edit.DynamicRange);
            Assert.Equal(expected, edit.EffectiveDynamicRange);
            Assert.Null(edit.GreyCardDynamicRange);
        }

        [Theory]
        [InlineData("{\"GreyCardDynamicRange\":100}", DynamicRangeChoice.Dr100)]
        [InlineData("{\"GreyCardDynamicRange\":200}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"GreyCardDynamicRange\":400}", DynamicRangeChoice.Dr400)]
        [InlineData("{\"GreyCardDynamicRange\":250}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"GreyCardDynamicRange\":999}", DynamicRangeChoice.Dr400)]
        [InlineData("{\"GreyCardDynamicRange\":137}", DynamicRangeChoice.Dr100)]
        [InlineData("{\"GreyCardDynamicRange\":150}", DynamicRangeChoice.Dr100)]
        [InlineData("{\"GreyCardDynamicRange\":300}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"GreyCardDynamicRange\":350}", DynamicRangeChoice.Dr400)]
        [InlineData("{\"GreyCardDynamicRange\":299.9}", DynamicRangeChoice.Dr200)]
        [InlineData("{\"GreyCardDynamicRange\":300.1}", DynamicRangeChoice.Dr400)]
        public void LegacyGreyCardJson_ShouldMigrateAndClearTheOverride(
            string json, DynamicRangeChoice expected)
        {
            RawEditParameters edit = Load(json);

            Assert.Equal(expected, edit.DynamicRange);
            Assert.Equal(expected, edit.EffectiveDynamicRange);
            // Cleared in memory so there is one source of truth after load.
            Assert.Null(edit.GreyCardDynamicRange);
        }

        [Theory]
        [InlineData(400, 250, DynamicRangeChoice.Dr200)]
        [InlineData(100, 999, DynamicRangeChoice.Dr400)]
        [InlineData(400, 100, DynamicRangeChoice.Dr100)]
        public void LegacyGreyCardJson_ShouldWinOverTheStoredStep(
            int step, int legacy, DynamicRangeChoice expected)
        {
            RawEditParameters edit = Load(
                $"{{\"DynamicRange\":{step},\"GreyCardDynamicRange\":{legacy}}}");

            Assert.Equal(expected, edit.DynamicRange);
            Assert.Equal(expected, edit.EffectiveDynamicRange);
            Assert.Null(edit.GreyCardDynamicRange);
        }

        [Fact]
        public void MissingDynamicRangeJson_ShouldDefaultToDr100()
        {
            RawEditParameters edit = Load("{}");

            Assert.Equal(DynamicRangeChoice.Dr100, edit.DynamicRange);
            Assert.Equal(DynamicRangeChoice.Dr100, edit.EffectiveDynamicRange);
            Assert.Null(edit.GreyCardDynamicRange);
        }

        // ---------------------------------------------------------------
        // 3. Round-trip persistence under the same numeric key.
        // ---------------------------------------------------------------

        [Theory]
        [InlineData(DynamicRangeChoice.Dr100, 100)]
        [InlineData(DynamicRangeChoice.Dr200, 200)]
        [InlineData(DynamicRangeChoice.Dr400, 400)]
        public void EachStep_ShouldRoundTripUnderTheSameNumericDynamicRangeKey(
            DynamicRangeChoice choice, int step)
        {
            string json = JsonSerializer.Serialize(
                new RawEditParameters { DynamicRange = choice });

            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            JsonElement stored = root.GetProperty("DynamicRange");
            // Same key, still a number: STJ must not write the enum name.
            Assert.Equal(JsonValueKind.Number, stored.ValueKind);
            Assert.Equal(step, stored.GetInt32());
            Assert.False(root.TryGetProperty("GreyCardDynamicRange", out _));
            Assert.Equal(
                new[] { "DynamicRange" },
                root.EnumerateObject()
                    .Select(p => p.Name)
                    .Where(n => n.Contains("dynamic", StringComparison.OrdinalIgnoreCase))
                    .ToArray());

            RawEditParameters back = JsonSerializer.Deserialize<RawEditParameters>(json)!;
            Assert.Equal(choice, back.DynamicRange);
            Assert.Equal(choice, back.EffectiveDynamicRange);
            Assert.Null(back.GreyCardDynamicRange);
        }

        [Fact]
        public void MigratedEdit_ShouldSaveAsTheDiscreteStepOnly()
        {
            RawEditParameters edit = Load(
                "{\"DynamicRange\":400,\"GreyCardDynamicRange\":250}");
            Assert.Equal(DynamicRangeChoice.Dr200, edit.DynamicRange);

            string saved = JsonSerializer.Serialize(edit);
            using var doc = JsonDocument.Parse(saved);
            Assert.Equal(200, doc.RootElement.GetProperty("DynamicRange").GetInt32());
            Assert.False(doc.RootElement.TryGetProperty("GreyCardDynamicRange", out _));
        }

        [Fact]
        public void SavedRecipeJson_ShouldRoundTripTheDiscreteStep()
        {
            var recipe = new SavedFilmRecipe
            {
                Name = "DR contract",
                Parameters = new RawEditParameters
                {
                    DynamicRange = DynamicRangeChoice.Dr400
                }
            };

            string json = JsonSerializer.Serialize(recipe);
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement parameters = doc.RootElement.GetProperty("Parameters");
                Assert.Equal(
                    400, parameters.GetProperty("DynamicRange").GetInt32());
            }

            SavedFilmRecipe back = JsonSerializer.Deserialize<SavedFilmRecipe>(json)!;
            Assert.Equal(DynamicRangeChoice.Dr400, back.Parameters.DynamicRange);
            Assert.Null(back.Parameters.GreyCardDynamicRange);
        }

        // ---------------------------------------------------------------
        // 4. Recipe import/export with the discrete value.
        // ---------------------------------------------------------------

        [Theory]
        [InlineData("Dynamic Range: DR200", DynamicRangeChoice.Dr200)]
        [InlineData("Dynamic Range: DR400", DynamicRangeChoice.Dr400)]
        [InlineData("Dynamic Range: DR100", DynamicRangeChoice.Dr100)]
        [InlineData("Dynamic Range: Off", DynamicRangeChoice.Dr100)]
        public void FujifilmRecipeText_ShouldParseEveryDiscreteStep(
            string line, DynamicRangeChoice expected)
        {
            FujifilmRecipeParseResult result = FujifilmRecipeParser.Parse(line);

            Assert.True(result.Success);
            Assert.Equal(expected, result.Parameters.DynamicRange);
            Assert.Null(result.Parameters.GreyCardDynamicRange);
            Assert.Equal(
                RecipeFieldKey.DynamicRange,
                Assert.Single(result.MatchedFields).FieldKey);
        }

        [Theory]
        [InlineData("D Range Priority: Weak", DynamicRangeChoice.Dr200)]
        [InlineData("D Range Priority: Strong", DynamicRangeChoice.Dr400)]
        [InlineData("D Range Priority: Off", DynamicRangeChoice.Dr100)]
        public void FujifilmRecipeText_DRangePriority_ShouldMapWeakAndStrong(
            string line, DynamicRangeChoice expected)
        {
            FujifilmRecipeParseResult result = FujifilmRecipeParser.Parse(line);

            Assert.True(result.Success);
            Assert.Equal(expected, result.Parameters.DynamicRange);
            Assert.Equal(
                RecipeFieldKey.DRangePriority,
                Assert.Single(result.MatchedFields).FieldKey);
            Assert.Contains(
                result.Warnings,
                w => w.Contains($"DR{(int)expected}", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(DynamicRangeChoice.Dr100)]
        [InlineData(DynamicRangeChoice.Dr200)]
        [InlineData(DynamicRangeChoice.Dr400)]
        public void RecipeClipboardJson_ShouldCarryTheDiscreteStep(DynamicRangeChoice choice)
        {
            var edit = new RawEditParameters { DynamicRange = choice };

            string clipboard = JsonSerializer.Serialize(edit, RecipeClipboardJson);
            using (var doc = JsonDocument.Parse(clipboard))
            {
                JsonElement stored = doc.RootElement.GetProperty("DynamicRange");
                Assert.Equal(JsonValueKind.Number, stored.ValueKind);
                Assert.Equal((int)choice, stored.GetInt32());
            }

            RawEditParameters pasted =
                JsonSerializer.Deserialize<RawEditParameters>(clipboard)!;
            Assert.Equal(choice, pasted.DynamicRange);
            Assert.Null(pasted.GreyCardDynamicRange);
        }

        [Fact]
        public void RecipeClipboardJson_ShouldMigrateALegacyPastedRecipe()
        {
            // A pre-S5 recipe copied from another install carries the old key.
            const string legacyClipboard =
                "{\"DynamicRange\":400,\"GreyCardDynamicRange\":250}";

            RawEditParameters pasted =
                JsonSerializer.Deserialize<RawEditParameters>(legacyClipboard)!;

            Assert.Equal(DynamicRangeChoice.Dr200, pasted.DynamicRange);
            Assert.Null(pasted.GreyCardDynamicRange);
        }

        [Fact]
        public void RecipeCopyPasteCommands_ShouldCarryTheDiscreteStep()
        {
            string tempDir = Path.Combine(
                Path.GetTempPath(), $"fujify_dr_paste_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoEditorViewModel(
                    new NoopDialogService(),
                    new ThumbnailService(),
                    new MetadataService());
                string raw1 = Path.Combine(tempDir, "shot1.RAF");
                string raw2 = Path.Combine(tempDir, "shot2.RAF");
                File.WriteAllBytes(raw1, []);
                File.WriteAllBytes(raw2, []);
                vm.OpenPaths([raw1, raw2], selectFirst: true);

                vm.DynamicRange = DynamicRangeChoice.Dr400;
                Assert.True(vm.IsDr400);
                Assert.False(vm.IsDr100);

                vm.CopyRecipeCommand.Execute(null);
                vm.SelectedPhoto = vm.Photos[1];
                Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);

                vm.PasteRecipeCommand.Execute(null);

                Assert.Equal(DynamicRangeChoice.Dr400, vm.DynamicRange);
                Assert.True(vm.IsDr400);
                RawEditParameters pasted = vm.SelectedPhoto!.EditParameters;
                Assert.Equal(DynamicRangeChoice.Dr400, pasted.DynamicRange);
                Assert.Null(pasted.GreyCardDynamicRange);
                using var doc = JsonDocument.Parse(
                    JsonSerializer.Serialize(pasted));
                Assert.Equal(
                    400, doc.RootElement.GetProperty("DynamicRange").GetInt32());
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void LightroomPresetApplication_ShouldPreserveTheCurrentDynamicRange()
        {
            // A real XMP preset with tone edits but no exposure: the importer
            // marks it as preserving exposure, so applying it must not silently
            // move the dynamic range either.
            const string xmp = """
                <x:xmpmeta xmlns:x="adobe:ns:meta/">
                 <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                  <rdf:Description rdf:about=""
                    xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
                    crs:Contrast2012="20">
                   <crs:Name><rdf:Alt><rdf:li xml:lang="x-default">Tone Only</rdf:li></rdf:Alt></crs:Name>
                  </rdf:Description>
                 </rdf:RDF>
                </x:xmpmeta>
                """;
            LightroomPresetImportResult imported =
                LightroomPresetImporter.ImportFromText(xmp, "Fallback");
            Assert.True(imported.Success);
            SavedFilmRecipe preset = imported.Recipe!;
            Assert.True(preset.PreservesExposure);
            Assert.NotNull(preset.SparseMask);

            var baseline = new RawEditParameters
            {
                DynamicRange = DynamicRangeChoice.Dr400,
                GreyCardDynamicRange = 250f
            };
            RawEditParameters applied =
                LightroomPresetImporter.ApplyRecipeWithAmount(preset, baseline, 100f);

            Assert.Equal(DynamicRangeChoice.Dr400, applied.DynamicRange);
            Assert.Equal(250f, applied.GreyCardDynamicRange);
            Assert.Equal(DynamicRangeChoice.Dr200, applied.EffectiveDynamicRange);
            // The preset's contrast still landed.
            Assert.Equal(20f, applied.Contrast, 1);

            preset.PreservesExposure = false;
            RawEditParameters overwritten =
                LightroomPresetImporter.ApplyRecipeWithAmount(preset, baseline, 100f);
            Assert.Equal(preset.Parameters.DynamicRange, overwritten.DynamicRange);
            Assert.Equal(
                preset.Parameters.GreyCardDynamicRange,
                overwritten.GreyCardDynamicRange);
        }

        // ---------------------------------------------------------------
        // 5. Render parity: DR200/DR400 from the old slider are unchanged.
        // ---------------------------------------------------------------

        [Fact]
        public void MapperJson_ShouldBeStringIdenticalForTheStepAndTheLegacySlider()
        {
            string dr200 = GreyCardEditMapper.ToJson(
                new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr200 });
            string legacySlider200 = GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    // The pre-S5 shape: a DR400 step with the slider on top.
                    DynamicRange = DynamicRangeChoice.Dr400,
                    GreyCardDynamicRange = 200f
                });
            Assert.Equal(legacySlider200, dr200);
            Assert.Contains("\"dynamic_range\":200", dr200, StringComparison.Ordinal);

            string dr400 = GreyCardEditMapper.ToJson(
                new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr400 });
            string legacySlider400 = GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    DynamicRange = DynamicRangeChoice.Dr100,
                    GreyCardDynamicRange = 400f
                });
            Assert.Equal(legacySlider400, dr400);
            Assert.Contains("\"dynamic_range\":400", dr400, StringComparison.Ordinal);
        }

        [Fact]
        public void MapperJson_ShouldOmitDr100ForTheStepAndTheLegacyOverride()
        {
            RawEditParameters[] dr100Cases =
            [
                new RawEditParameters(),
                new RawEditParameters { GreyCardDynamicRange = 100f },
                new RawEditParameters
                {
                    DynamicRange = DynamicRangeChoice.Dr400,
                    GreyCardDynamicRange = 100f
                }
            ];

            foreach (RawEditParameters edit in dr100Cases)
            {
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
                JsonElement tone = doc.RootElement.GetProperty("light").GetProperty("tone");
                Assert.False(tone.TryGetProperty("dynamic_range", out _));
            }
        }

        [Theory]
        [InlineData(137f, DynamicRangeChoice.Dr100)]
        [InlineData(150f, DynamicRangeChoice.Dr100)]
        [InlineData(250f, DynamicRangeChoice.Dr200)]
        [InlineData(300f, DynamicRangeChoice.Dr200)]
        [InlineData(350f, DynamicRangeChoice.Dr400)]
        [InlineData(999f, DynamicRangeChoice.Dr400)]
        public void MapperReadBack_ShouldNormalizeTheEngineNumber(
            float engineValue, DynamicRangeChoice expected)
        {
            string json = GreyCardEditMapper
                .ToJson(new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr200 })
                .Replace(
                    "\"dynamic_range\":200",
                    $"\"dynamic_range\":{engineValue.ToString(CultureInfo.InvariantCulture)}",
                    StringComparison.Ordinal);

            var mapped = GreyCardEditMapper.FromJson(json);

            Assert.NotNull(mapped);
            Assert.Equal(expected, mapped!.Edit.DynamicRange);
            Assert.Null(mapped.Edit.GreyCardDynamicRange);
        }

        // ---------------------------------------------------------------
        // 6. No free values: only the enum is left on the edit and the VM.
        // ---------------------------------------------------------------

        [Fact]
        public void Edit_ShouldExposeTheEnumAsTheOnlyDynamicRangeValue()
        {
            PropertyInfo[] drProperties = typeof(RawEditParameters)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.Name.Contains("DynamicRange", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Assert.Equal(
                new[] { "DynamicRange", "EffectiveDynamicRange", "GreyCardDynamicRange" },
                drProperties.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

            PropertyInfo step = Assert.Single(
                drProperties, p => p.Name == "DynamicRange");
            Assert.Equal(typeof(DynamicRangeChoice), step.PropertyType);
            Assert.True(step.CanWrite);

            PropertyInfo effective = Assert.Single(
                drProperties, p => p.Name == "EffectiveDynamicRange");
            Assert.Equal(typeof(DynamicRangeChoice), effective.PropertyType);
            Assert.False(effective.CanWrite);
            Assert.NotNull(effective.GetCustomAttribute<JsonIgnoreAttribute>());

            // The only non-enum DR property is the legacy migration input.
            PropertyInfo legacy = Assert.Single(
                drProperties, p => p.Name == "GreyCardDynamicRange");
            Assert.Equal(typeof(float?), legacy.PropertyType);
            JsonIgnoreAttribute? ignore =
                legacy.GetCustomAttribute<JsonIgnoreAttribute>();
            Assert.NotNull(ignore);
            Assert.Equal(JsonIgnoreCondition.WhenWritingNull, ignore!.Condition);

            // No int/float/double DR property survives that could store an
            // arbitrary step on the edit.
            Assert.DoesNotContain(
                drProperties,
                p => p.PropertyType != typeof(DynamicRangeChoice) &&
                     p.PropertyType != typeof(float?));
        }

        [Fact]
        public void ViewModel_ShouldNotExposeTheContinuousDynamicRangeProperty()
        {
            Assert.Null(typeof(PhotoEditorViewModel).GetProperty("GreyCardDynamicRange"));

            PropertyInfo? step = typeof(PhotoEditorViewModel).GetProperty("DynamicRange");
            Assert.NotNull(step);
            Assert.Equal(typeof(DynamicRangeChoice), step!.PropertyType);

            foreach (string name in new[] { "IsDr100", "IsDr200", "IsDr400" })
            {
                PropertyInfo? flag = typeof(PhotoEditorViewModel).GetProperty(name);
                Assert.NotNull(flag);
                Assert.Equal(typeof(bool), flag!.PropertyType);
                Assert.False(flag.CanWrite);
            }
        }

        [Fact]
        public void SetDynamicRangeCommand_ShouldAcceptOnlyTheThreeSteps()
        {
            string tempDir = Path.Combine(
                Path.GetTempPath(), $"fujify_dr_command_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var vm = new PhotoEditorViewModel(
                    new NoopDialogService(),
                    new ThumbnailService(),
                    new MetadataService());
                string raw = Path.Combine(tempDir, "shot.RAF");
                File.WriteAllBytes(raw, []);
                vm.OpenPaths([raw], selectFirst: true);

                vm.SetDynamicRangeCommand.Execute("250");
                Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);

                vm.SetDynamicRangeCommand.Execute("not-a-step");
                Assert.Equal(DynamicRangeChoice.Dr100, vm.DynamicRange);

                vm.SetDynamicRangeCommand.Execute("400");
                Assert.Equal(DynamicRangeChoice.Dr400, vm.DynamicRange);
                Assert.True(vm.IsDr400);

                vm.SetDynamicRangeCommand.Execute("200");
                Assert.Equal(DynamicRangeChoice.Dr200, vm.DynamicRange);
                Assert.True(vm.IsDr200);

                // A cast value is folded by the property setter too.
                vm.DynamicRange = (DynamicRangeChoice)350;
                Assert.Equal(DynamicRangeChoice.Dr400, vm.DynamicRange);
                Assert.Null(vm.SelectedPhoto!.EditParameters.GreyCardDynamicRange);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void EditorXaml_ShouldExposeOnlyTheSegmentedDynamicRangeControl()
        {
            XDocument doc = LoadTestContent("PhotoEditorView.axaml");
            var buttons = doc.Descendants()
                .Where(e => (string?)e.Attribute("Command") ==
                            "{Binding SetDynamicRangeCommand}")
                .ToList();

            // Both places (recipe tone and full tone) show the three steps.
            Assert.Equal(6, buttons.Count);
            foreach (string step in new[] { "100", "200", "400" })
            {
                var forStep = buttons
                    .Where(b => (string?)b.Attribute("CommandParameter") == step)
                    .ToList();
                Assert.Equal(2, forStep.Count);
                Assert.All(forStep, b =>
                {
                    Assert.Equal($"DR{step}", (string?)b.Attribute("Content"));
                    Assert.Equal(
                        $"{{Binding IsDr{step}}}",
                        (string?)b.Attribute("Classes.active"));
                });
            }

            // The continuous slider binding is gone from the view entirely.
            string path = Path.Combine(
                AppContext.BaseDirectory, "TestContent", "PhotoEditorView.axaml");
            Assert.DoesNotContain(
                "GreyCardDynamicRange", File.ReadAllText(path), StringComparison.Ordinal);
        }

        // ---------------------------------------------------------------
        // Helpers.
        // ---------------------------------------------------------------

        private static RawEditParameters Load(string json)
        {
            RawEditParameters? edit = JsonSerializer.Deserialize<RawEditParameters>(json);
            Assert.NotNull(edit);
            return edit!;
        }

        private static XDocument LoadTestContent(string fileName)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestContent", fileName);
            Assert.True(File.Exists(path), $"TestContent/{fileName} is missing from the test output.");
            return XDocument.Load(path);
        }
    }
}
