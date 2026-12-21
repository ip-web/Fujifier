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
using System.Reflection;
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
    /// section, keep a stable unique Id and name, survive the edit JSON, and
    /// be seeded exactly once per settings file.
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
        public void Presets_ShouldUseEveryFilmGroupWithinTheUiRanges()
        {
            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                FilmEffectsSettings f = preset.Parameters.Film;
                string n = preset.Name;

                // All three groups act, and their strengths are non-zero.
                Assert.True(f.HalationAmount > 0f, $"{n}: no halation");
                Assert.True(f.DiffusionAmount > 0f, $"{n}: no diffusion");
                Assert.True(f.WbAmount > 0f, $"{n}: no white-balance crossover");

                // Every value stays inside the editor slider ranges.
                AssertInRange(n, nameof(f.HalationAmount), f.HalationAmount, 0f, 100f);
                AssertInRange(n, nameof(f.HalationThreshold), f.HalationThreshold, 0f, 100f);
                AssertInRange(n, nameof(f.HalationRadius), f.HalationRadius, 0f, 100f);
                AssertInRange(n, nameof(f.HalationTint), f.HalationTint, 0f, 360f);
                AssertInRange(n, nameof(f.HalationCore), f.HalationCore, 0f, 100f);
                AssertInRange(n, nameof(f.DiffusionAmount), f.DiffusionAmount, 0f, 100f);
                AssertInRange(n, nameof(f.DiffusionThreshold), f.DiffusionThreshold, 0f, 100f);
                AssertInRange(n, nameof(f.DiffusionRadius), f.DiffusionRadius, 0f, 100f);
                AssertInRange(n, nameof(f.DiffusionRolloff), f.DiffusionRolloff, 0f, 100f);
                AssertInRange(n, nameof(f.DiffusionMidLift), f.DiffusionMidLift, 0f, 100f);
                AssertInRange(n, nameof(f.WbAmount), f.WbAmount, 0f, 100f);
                AssertInRange(n, nameof(f.WbShadow), f.WbShadow, -100f, 100f);
                AssertInRange(n, nameof(f.WbHighlight), f.WbHighlight, -100f, 100f);
            }
        }

        [Fact]
        public void Presets_ShouldHaveUniqueNamesAndStableNonGuidIds()
        {
            IReadOnlyList<SavedFilmRecipe> first = FilmStockPresets.Create();
            IReadOnlyList<SavedFilmRecipe> second = FilmStockPresets.Create();

            // The public constants are the stable Ids; reordering or
            // regenerating a preset must not silently change them.
            Assert.Equal(
                new[]
                {
                    FilmStockPresets.NightHalationId,
                    FilmStockPresets.SoftPortraitId,
                    FilmStockPresets.CinemaDiffuseId
                },
                first.Select(p => p.Id));

            Assert.Equal(3, first.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(
                3,
                first.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            Assert.All(first, p =>
            {
                Assert.False(
                    Guid.TryParse(p.Id, out _),
                    $"{p.Name}: the Id must be a stable string, not a GUID");
                Assert.Matches("^[a-z][a-z0-9]*(-[a-z0-9]+)+$", p.Id);
                Assert.False(string.IsNullOrWhiteSpace(p.Name));
            });

            // Stable across calls: a later launch sees the same Ids and names.
            Assert.Equal(
                first.Select(p => (p.Id, p.Name)),
                second.Select(p => (p.Id, p.Name)));

            // A later call is a fresh copy: editing one preset must not
            // change the defaults another launch seeds.
            first[0].Parameters.Film.HalationAmount = 0f;
            Assert.True(second[0].Parameters.Film.HalationAmount > 0f);
        }

        [Fact]
        public void Presets_ShouldMaskExactlyTheFilmEffects()
        {
            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                CopySettingsMask mask =
                    Assert.IsType<CopySettingsMask>(preset.SparseMask);
                AssertOnlyFilmEffects(mask);

                // Named explicitly so a failure reads as the rule it breaks.
                Assert.False(mask.FilmAndLut, $"{preset.Name}: must not copy the film simulation or LUT");
                Assert.False(mask.WhiteBalance, $"{preset.Name}: must not copy the white balance");
                Assert.False(mask.Tone, $"{preset.Name}: must not copy the tone");
                Assert.False(mask.ColorEffects);
                Assert.False(mask.HslMixer);
                Assert.False(mask.PointColor);
                Assert.False(mask.ColorGrading);
                Assert.False(mask.Calibration);
                Assert.False(mask.BlackAndWhiteMix);
                Assert.False(mask.DetailAndGrain);
                Assert.False(mask.ToneCurves);
                Assert.False(mask.Optics);
                Assert.False(mask.TransformAndCrop);
                Assert.False(mask.Masks);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MaskJson_WithoutFilmEffects_ShouldFollowFilmAndLut(bool filmAndLut)
        {
            string json =
                $"{{\"FilmAndLut\":{(filmAndLut ? "true" : "false")},\"WhiteBalance\":false}}";

            CopySettingsMask? mask = JsonSerializer.Deserialize<CopySettingsMask>(json);

            Assert.NotNull(mask);
            Assert.Equal(filmAndLut, mask!.FilmAndLut);
            // A mask written before the group existed behaves as before: the
            // film effects are copied exactly when Film & LUT is.
            Assert.Equal(filmAndLut, mask.FilmEffects);
            Assert.Null(mask.FilmEffectsSerialized);
            Assert.False(mask.WhiteBalance);
        }

        [Fact]
        public void MaskJson_WithExplicitFilmEffectsFalse_ShouldKeepFalseOverFilmAndLut()
        {
            // Legacy JSON: the group used to be a plain bool, so it was always
            // written, and an explicit false must keep winning over Film & LUT.
            const string json = "{\"FilmAndLut\":true,\"FilmEffects\":false}";
            CopySettingsMask? legacy = JsonSerializer.Deserialize<CopySettingsMask>(json);
            Assert.NotNull(legacy);
            Assert.True(legacy!.FilmAndLut);
            Assert.False(legacy.FilmEffects);

            // The live object writes the explicit choice back.
            var mask = new CopySettingsMask { FilmAndLut = true };
            mask.FilmEffects = false;
            string written = JsonSerializer.Serialize(mask);
            Assert.Contains("\"FilmEffects\":false", written);
            CopySettingsMask? restored =
                JsonSerializer.Deserialize<CopySettingsMask>(written);
            Assert.NotNull(restored);
            Assert.True(restored!.FilmAndLut);
            Assert.False(restored.FilmEffects);
        }

        [Fact]
        public void MaskJson_WithExplicitFilmEffectsTrue_ShouldKeepTrueOverFilmAndLutFalse()
        {
            const string json = "{\"FilmAndLut\":false,\"FilmEffects\":true}";
            CopySettingsMask? mask = JsonSerializer.Deserialize<CopySettingsMask>(json);
            Assert.NotNull(mask);
            Assert.False(mask!.FilmAndLut);
            Assert.True(mask.FilmEffects);
        }

        [Fact]
        public void MaskJson_ShouldOmitFilmEffects_WhenItWasNeverChosen()
        {
            var mask = new CopySettingsMask { FilmAndLut = true };
            string written = JsonSerializer.Serialize(mask);
            Assert.DoesNotContain("FilmEffects", written);

            CopySettingsMask? restored =
                JsonSerializer.Deserialize<CopySettingsMask>(written);
            Assert.NotNull(restored);
            Assert.True(restored!.FilmEffects);
            // Still following Film & LUT on the live object.
            restored.FilmAndLut = false;
            Assert.False(restored.FilmEffects);
        }

        [Fact]
        public void Presets_ShouldApplyOnlyTheFilmEffects()
        {
            RawEditParameters baseline = NonDefaultBaseline();

            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                RawEditParameters applied =
                    LightroomPresetImporter.ApplyRecipeWithAmount(preset, baseline, 100f);

                // The groups the preset must never write, named explicitly.
                Assert.Equal(baseline.FilmProfile, applied.FilmProfile);
                Assert.Equal(baseline.CustomLutId, applied.CustomLutId);
                Assert.Equal(baseline.LutStrength, applied.LutStrength);
                Assert.Equal(baseline.MonoFilter, applied.MonoFilter);
                Assert.Equal(baseline.WhiteBalance, applied.WhiteBalance);
                Assert.Equal(baseline.TemperatureKelvin, applied.TemperatureKelvin);
                Assert.Equal(baseline.Tint, applied.Tint);
                Assert.Equal(baseline.WbShiftRed, applied.WbShiftRed);
                Assert.Equal(baseline.WbShiftBlue, applied.WbShiftBlue);
                Assert.Equal(baseline.ExposureEv, applied.ExposureEv);
                Assert.Equal(baseline.Contrast, applied.Contrast);

                // Every public field outside Film, not just the ones above.
                AssertOnlyFilmChanged(baseline, applied);

                Assert.False(applied.Film.IsNeutral);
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
        public void Presets_ShouldKeepTheirFilmBlockThroughTheGreyCardEditJson()
        {
            foreach (SavedFilmRecipe preset in FilmStockPresets.Create())
            {
                string json = GreyCardEditMapper.ToJson(preset.Parameters);
                // A neutral film section is omitted, so its presence proves
                // the preset actually reaches the native document.
                Assert.Contains("\"film\"", json);

                GreyCardEditMapper.Mapped? mapped = GreyCardEditMapper.FromJson(json);
                Assert.NotNull(mapped);
                Assert.False(mapped!.Edit.Film.IsNeutral);
                AssertFilmEquals(preset.Parameters.Film, mapped.Edit.Film);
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
                AssertSeededMasks(second.Settings.SavedRecipes);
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

        [Fact]
        public void Seeding_ShouldNotDuplicate_WhenTheLoaderRunsTwiceWithoutTheMarker()
        {
            string tempDir = Path.Combine(
                Path.GetTempPath(), $"fujify_film_presets_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var settings = new SettingsService(settingsPath);

                var first = NewViewModel(settings);
                Assert.Equal(3, first.SavedRecipes.Count);

                // A settings file that already carries the presets but lost
                // the marker (an older file, or a crash between the list and
                // the flag): the seed path runs again and must recognise the
                // Ids instead of appending a second copy.
                settings.Settings.FilmPresetsSeeded = false;
                var second = NewViewModel(settings);

                Assert.Equal(3, second.SavedRecipes.Count);
                Assert.Equal(
                    3,
                    second.SavedRecipes.Select(r => r.Model.Id)
                        .Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(
                    FilmStockPresets.Create().Select(p => p.Id),
                    second.SavedRecipes.Select(r => r.Model.Id));
                Assert.True(settings.Settings.FilmPresetsSeeded);

                // The persisted file is the authority for the next launch.
                var reloaded = new SettingsService(settingsPath);
                Assert.Equal(3, reloaded.Settings.SavedRecipes.Count);
                Assert.True(reloaded.Settings.FilmPresetsSeeded);
                AssertSeededMasks(reloaded.Settings.SavedRecipes);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static PhotoEditorViewModel NewViewModel(ISettingsService settings) =>
            new(new NoopDialogService(), new ThumbnailService(), new NoopMetadataService(),
                settingsService: settings);

        /// <summary>A baseline with at least one non-default field in every
        /// copy group, so a leaked group would change something.</summary>
        private static RawEditParameters NonDefaultBaseline()
        {
            var baseline = new RawEditParameters
            {
                RenderingEngine = RenderingEngine.Fotufilm,
                FotufilmStock = "stock-x",
                FilmProfile = FilmProfileId.ClassicChrome,
                CustomLutId = "baseline-lut",
                LutStrength = 42f,
                MonoFilter = MonoColorFilter.Yellow,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 7000f,
                Tint = 23f,
                WbShiftRed = 4,
                WbShiftBlue = -3,
                ExposureEv = 0.7f,
                Contrast = 12f,
                Highlights = -13f,
                Shadows = 14f,
                Whites = 15f,
                Blacks = -16f,
                DynamicRange = DynamicRangeChoice.Dr200,
                Saturation = 17f,
                Vibrance = -18f,
                ColorChrome = EffectStrength.Strong,
                ColorChromeBlue = EffectStrength.Weak,
                Clarity = 19f,
                Texture = -20f,
                Structure = 21f,
                Defringe = 22f,
                Dehaze = -23f,
                Vignette = 24f,
                VignetteMidpoint = 25f,
                VignetteRoundness = -26f,
                VignetteFeather = 27f,
                VignetteHighlights = 28f,
                VignetteStyle = VignetteStyle.PaintOverlay,
                Sharpness = 30f,
                Grain = EffectStrength.Strong,
                GrainAmount = 40f,
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensProfileMaker = "Maker",
                LensProfileModel = "Model",
                LensFixDistortion = false,
                LensManualDistortion = 5f,
                Rotation90Steps = 1,
                FlipHorizontal = true,
                CropLeft = 0.1f,
                CropWidth = 0.8f
            };
            baseline.ColorMixer.SetBand(0, new HslBandAdjustment(10f, 20f, 30f));
            baseline.PointColors.Add(
                new PointColorTarget { SwatchHex = "#abcdef", HueShift = 5f });
            baseline.ColorGrading.Shadows = new GradingWheel(200f, 0.5f, 0.2f);
            baseline.ColorGrading.Balance = 12f;
            baseline.Calibration.RedHue = 5f;
            baseline.ConvertToGrayscale = true;
            baseline.GrayscaleMix.Red = 10f;
            baseline.CurveRgb = new List<ToneCurvePoint>
            {
                new(0f, 0f), new(0.5f, 0.6f), new(1f, 1f)
            };
            baseline.Masks.Add(new ImageMask
            {
                Name = "Baseline mask",
                Opacity = 80f,
                Adjustments = new MaskAdjustments { ExposureEv = 0.5f, Texture = -10f }
            });
            return baseline;
        }

        /// <summary>Compares every public property except Film through its
        /// JSON form (so nested objects and lists are compared by value),
        /// then requires Film itself to have changed.</summary>
        private static void AssertOnlyFilmChanged(
            RawEditParameters before, RawEditParameters after)
        {
            PropertyInfo[] properties = typeof(RawEditParameters)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance);
            Assert.NotEmpty(properties);

            foreach (PropertyInfo property in properties)
            {
                if (property.Name == nameof(RawEditParameters.Film)) continue;
                string expected = JsonSerializer.Serialize(
                    property.GetValue(before), property.PropertyType);
                string actual = JsonSerializer.Serialize(
                    property.GetValue(after), property.PropertyType);
                Assert.True(
                    expected == actual,
                    $"{property.Name} changed: {expected} -> {actual}");
            }

            Assert.NotEqual(
                JsonSerializer.Serialize(before.Film),
                JsonSerializer.Serialize(after.Film));
        }

        private static void AssertInRange(
            string presetName, string field, float value, float min, float max)
        {
            Assert.True(
                value >= min && value <= max,
                $"{presetName}.{field} = {value} is outside {min}..{max}");
        }

        private static readonly PropertyInfo[] MaskBoolGroups = typeof(CopySettingsMask)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(bool))
            .ToArray();

        /// <summary>Every copy group is enumerated: adding one must make this
        /// fail until the film presets' mask is reclassified.</summary>
        private static void AssertOnlyFilmEffects(CopySettingsMask mask)
        {
            Assert.Equal(15, MaskBoolGroups.Length);
            string[] enabled = MaskBoolGroups
                .Where(p => (bool)p.GetValue(mask)!)
                .Select(p => p.Name)
                .ToArray();
            Assert.Equal(new[] { nameof(CopySettingsMask.FilmEffects) }, enabled);
        }

        /// <summary>The masks as reloaded from the settings JSON: the explicit
        /// FilmEffects value survived instead of falling back to Film &amp; LUT.</summary>
        private static void AssertSeededMasks(IEnumerable<SavedFilmRecipe> recipes)
        {
            foreach (SavedFilmRecipe recipe in recipes)
            {
                CopySettingsMask mask =
                    Assert.IsType<CopySettingsMask>(recipe.SparseMask);
                Assert.True(
                    mask.FilmEffectsSerialized,
                    $"{recipe.Name}: the explicit FilmEffects value was lost in the JSON");
                AssertOnlyFilmEffects(mask);
            }
        }

        private static void AssertFilmEquals(
            FilmEffectsSettings expected, FilmEffectsSettings actual, int precision = 3)
        {
            Assert.Equal(expected.HalationAmount, actual.HalationAmount, precision);
            Assert.Equal(expected.HalationThreshold, actual.HalationThreshold, precision);
            Assert.Equal(expected.HalationRadius, actual.HalationRadius, precision);
            Assert.Equal(expected.HalationTint, actual.HalationTint, precision);
            Assert.Equal(expected.HalationCore, actual.HalationCore, precision);
            Assert.Equal(expected.DiffusionAmount, actual.DiffusionAmount, precision);
            Assert.Equal(expected.DiffusionThreshold, actual.DiffusionThreshold, precision);
            Assert.Equal(expected.DiffusionRadius, actual.DiffusionRadius, precision);
            Assert.Equal(expected.DiffusionRolloff, actual.DiffusionRolloff, precision);
            Assert.Equal(expected.DiffusionMidLift, actual.DiffusionMidLift, precision);
            Assert.Equal(expected.DiffusionReuseHalation, actual.DiffusionReuseHalation);
            Assert.Equal(expected.WbAmount, actual.WbAmount, precision);
            Assert.Equal(expected.WbShadow, actual.WbShadow, precision);
            Assert.Equal(expected.WbHighlight, actual.WbHighlight, precision);
        }
    }
}
