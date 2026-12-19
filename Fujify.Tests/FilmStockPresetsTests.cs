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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Fujify.ViewModels;
using Xunit;

namespace Fujify.Tests
{
    /// <summary>
    /// Area 2: the built-in film-stock presets. Each one must shape all
    /// three linear-light groups without touching anything outside the film
    /// section, keep a stable unique Id, survive the edit JSON, and be
    /// seeded exactly once per settings file.
    /// </summary>
    [Trait("Category", "Fast")]
    public class FilmStockPresetsTests
    {
        [Fact]
        public void Presets_ShouldBeNonNeutralAndUseEveryFilmGroup()
        {
            IReadOnlyList<SavedFilmRecipe> presets = FilmStockPresets.Create();
            Assert.Equal(3, presets.Count);

            foreach (SavedFilmRecipe preset in presets)
            {
                Assert.False(string.IsNullOrWhiteSpace(preset.Name));
                Assert.False(string.IsNullOrWhiteSpace(preset.Id));
                FilmEffectsSettings film = preset.Parameters.Film;
                Assert.False(film.IsNeutral);
                Assert.True(film.HalationAmount > 0f, $"{preset.Name}: no halation");
                Assert.True(film.DiffusionAmount > 0f, $"{preset.Name}: no diffusion");
                Assert.True(film.WbAmount > 0f, $"{preset.Name}: no white-balance crossover");
            }
        }

        [Fact]
        public void Presets_ShouldHaveUniqueStableIds()
        {
            var first = FilmStockPresets.Create();
            var second = FilmStockPresets.Create();

            Assert.Equal(
                3, first.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(first.Select(p => p.Id), second.Select(p => p.Id));
            Assert.All(first, p => Assert.DoesNotMatch("^[0-9a-f]{32}$", p.Id));

            // A later call is a fresh copy: editing one preset must not
            // change the defaults another launch seeds.
            first[0].Parameters.Film.HalationAmount = 0f;
            Assert.True(second[0].Parameters.Film.HalationAmount > 0f);
        }

        [Fact]
        public void Presets_ShouldApplyOnlyTheFilmEffects()
        {
            var baseline = new RawEditParameters
            {
                FilmProfile = FilmProfileId.ClassicChrome,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 7000f,
                ExposureEv = 0.7f,
                Contrast = 12f
            };

            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                CopySettingsMask mask = Assert.IsType<CopySettingsMask>(preset.SparseMask);
                Assert.True(mask.FilmEffects);
                Assert.False(mask.FilmAndLut);
                Assert.False(mask.WhiteBalance);
                Assert.False(mask.Tone);
                Assert.False(mask.ColorEffects);
                Assert.False(mask.Masks);

                RawEditParameters applied = LightroomPresetImporter.ApplyRecipeWithAmount(
                    preset, baseline, 100f);
                Assert.Equal(FilmProfileId.ClassicChrome, applied.FilmProfile);
                Assert.Equal(WhiteBalancePreset.Custom, applied.WhiteBalance);
                Assert.Equal(7000f, applied.TemperatureKelvin);
                Assert.Equal(0.7f, applied.ExposureEv);
                Assert.Equal(12f, applied.Contrast);
                AssertFilmEquals(preset.Parameters.Film, applied.Film);
            }
        }

        [Fact]
        public void Presets_ShouldScaleTheirStrengthsWithThePresetAmount()
        {
            SavedFilmRecipe preset = FilmStockPresets.Create()[0];
            RawEditParameters half = LightroomPresetImporter.ApplyRecipeWithAmount(
                preset, new RawEditParameters(), 50f);

            Assert.Equal(preset.Parameters.Film.HalationAmount / 2f, half.Film.HalationAmount, 3);
            Assert.Equal(preset.Parameters.Film.DiffusionAmount / 2f, half.Film.DiffusionAmount, 3);
            Assert.Equal(preset.Parameters.Film.WbAmount / 2f, half.Film.WbAmount, 3);
            // The shaping fields keep their preset values.
            Assert.Equal(preset.Parameters.Film.HalationRadius, half.Film.HalationRadius, 3);
            Assert.Equal(preset.Parameters.Film.DiffusionRadius, half.Film.DiffusionRadius, 3);
            Assert.Equal(preset.Parameters.Film.WbShadow, half.Film.WbShadow, 3);
        }

        [Fact]
        public void Presets_ShouldSurviveARawEditParametersJsonRoundTrip()
        {
            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                string json = JsonSerializer.Serialize(preset.Parameters);
                RawEditParameters? restored =
                    JsonSerializer.Deserialize<RawEditParameters>(json);
                Assert.NotNull(restored);
                AssertFilmEquals(preset.Parameters.Film, restored!.Film);
                Assert.Equal(
                    preset.Parameters.Film.IsNeutral, restored.Film.IsNeutral);
            }
        }

        [Fact]
        public void Seeding_ShouldHappenOncePerSettingsFile()
        {
            string tempDir = Path.Combine(
                Path.GetTempPath(), $"fujify_film_presets_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");

                var first = new SettingsService(settingsPath);
                var vm1 = NewViewModel(first);
                Assert.Equal(3, vm1.SavedRecipes.Count);
                Assert.Equal(3, vm1.EditorPresetsList.Count);
                Assert.True(first.Settings.FilmPresetsSeeded);
                Assert.Equal(3, first.Settings.SavedRecipes.Count);

                // A second load from the persisted file sees the marker and
                // adds nothing.
                var second = new SettingsService(settingsPath);
                var vm2 = NewViewModel(second);
                Assert.Equal(3, vm2.SavedRecipes.Count);
                Assert.Equal(3, second.Settings.SavedRecipes.Count);
                Assert.Equal(
                    3,
                    vm2.SavedRecipes.Select(r => r.Model.Id)
                        .Distinct(StringComparer.Ordinal).Count());

                // The marker also keeps a deleted preset deleted.
                vm2.DeleteSavedRecipeCommand.Execute(vm2.SavedRecipes[0]);
                Assert.Equal(2, vm2.SavedRecipes.Count);

                var third = new SettingsService(settingsPath);
                var vm3 = NewViewModel(third);
                Assert.Equal(2, vm3.SavedRecipes.Count);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static PhotoEditorViewModel NewViewModel(ISettingsService settings) =>
            new(new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                settingsService: settings);

        private static void AssertFilmEquals(FilmEffectsSettings expected, FilmEffectsSettings actual)
        {
            Assert.Equal(expected.HalationAmount, actual.HalationAmount, 3);
            Assert.Equal(expected.HalationThreshold, actual.HalationThreshold, 3);
            Assert.Equal(expected.HalationRadius, actual.HalationRadius, 3);
            Assert.Equal(expected.HalationTint, actual.HalationTint, 3);
            Assert.Equal(expected.HalationCore, actual.HalationCore, 3);
            Assert.Equal(expected.DiffusionAmount, actual.DiffusionAmount, 3);
            Assert.Equal(expected.DiffusionThreshold, actual.DiffusionThreshold, 3);
            Assert.Equal(expected.DiffusionRadius, actual.DiffusionRadius, 3);
            Assert.Equal(expected.DiffusionRolloff, actual.DiffusionRolloff, 3);
            Assert.Equal(expected.DiffusionMidLift, actual.DiffusionMidLift, 3);
            Assert.Equal(expected.DiffusionReuseHalation, actual.DiffusionReuseHalation);
            Assert.Equal(expected.WbAmount, actual.WbAmount, 3);
            Assert.Equal(expected.WbShadow, actual.WbShadow, 3);
            Assert.Equal(expected.WbHighlight, actual.WbHighlight, 3);
        }
    }
}
