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
using Fujify.Services;
using Fujify.Services.Camera.Spektrafilm;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class CameraRecipeRoundTripTests
    {
        [Fact]
        public void CameraRecipe_ShouldRoundTripThroughPhotoCatalogAfterClone()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"recipe_roundtrip_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string photoPath = Path.Combine(tempDir, "camera.raw");
                File.WriteAllBytes(photoPath, new byte[256]);
                string catalogPath = Path.Combine(tempDir, "editor-catalog.json");

                var recipe = BuildCameraRecipe();

                var cloned = recipe.Clone();
                AssertCameraRecipeEquals(recipe, cloned);

                var writer = new PhotoCatalogService(catalogPath);
                writer.UpsertEntry(photoPath, cloned);
                writer.FlushSave();
                Assert.True(File.Exists(catalogPath));

                var reader = new PhotoCatalogService(catalogPath);
                Assert.True(reader.TryGetParameters(photoPath, out var restored));
                Assert.NotNull(restored);
                AssertCameraRecipeEquals(recipe, restored!);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void SavedFilmRecipe_ShouldRoundTripThroughSettingsService()
      {
            string tempDir = Path.Combine(Path.GetTempPath(), $"recipe_settings_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string settingsPath = Path.Combine(tempDir, "settings.json");
                var recipe = BuildCameraRecipe();

                var service = new SettingsService(settingsPath);
                service.Settings.SavedRecipes.Add(new SavedFilmRecipe
                {
                    Name = "Camera Recipe",
                    FilmTag = "CC",
                    GroupName = "Camera",
                    Parameters = recipe.Clone()
                });
                service.Save();
                Assert.True(File.Exists(settingsPath));

                var reloaded = new SettingsService(settingsPath);
                var saved = Assert.Single(reloaded.Settings.SavedRecipes);
                Assert.Equal("Camera Recipe", saved.Name);
                Assert.Equal("CC", saved.FilmTag);
                Assert.Equal("Camera", saved.GroupName);
                AssertCameraRecipeEquals(recipe, saved.Parameters);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Fact]
        public void TunedSpektrafilmDocument_ShouldReDecodeEqualAfterJsonRoundTrip()
        {
            string document = SpektrafilmTuning.Decode(
                "{\"filmGamma\":1.8,\"printChemistryEnabled\":true,\"filmDyeOrder\":\"CYM\"}")
                .Encode()!;
            var recipe = new RawEditParameters
            {
                RenderingEngine = RenderingEngine.Spektrafilm,
                SpektrafilmFilm = "kodak_portra_400",
                SpektrafilmPaper = "kodak_portra_endura",
                SpektrafilmOptions = document
            };

            string json = JsonSerializer.Serialize(recipe);
            var restored = JsonSerializer.Deserialize<RawEditParameters>(json);
            Assert.NotNull(restored);
            Assert.Equal(document, restored!.SpektrafilmOptions);
            Assert.Equal(document, SpektrafilmTuning.Decode(restored.SpektrafilmOptions).Encode());
        }

        private static RawEditParameters BuildCameraRecipe()
        {
            return new RawEditParameters
            {
                FilmProfile = FilmProfileId.ClassicChrome,
                CustomLutId = "camera-lut-01",
                SpektrafilmFilm = "kodak_portra_400",
                SpektrafilmPaper = "kodak_portra_endura",
                SpektrafilmOptions = "{\"filmGamma\":2.2}",
                LutStrength = 80f,
                LutOverdrive = 40f,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 6300f,
                Tint = 12f,
                WbShiftRed = 3,
                WbShiftBlue = -2,
                ExposureEv = 0.7f,
                Contrast = 15f,
                Highlights = -20f,
                Shadows = 25f,
                Whites = 10f,
                Blacks = -5f,
                DynamicRange = DynamicRangeChoice.Dr200,
                Tonality = 42f,
                Saturation = 18f,
                Vibrance = -7f,
                ColorChrome = EffectStrength.Weak,
                ColorChromeBlue = EffectStrength.Strong,
                Clarity = 12f,
                Texture = 5f,
                Structure = -3f,
                Defringe = 8f,
                Dehaze = 9f,
                Sharpness = 25f,
                SharpenRadius = 1.7f,
                SharpenDetail = 45f,
                SharpenMasking = 30f,
                SrgbSharpness = -33f,
                NoiseReduction = 12f,
                ColorNoiseReduction = 20f,
                RemoveHotPixels = false,
                Grain = EffectStrength.Strong,
                GrainSize = GrainSizeOption.Large,
                GrainAmount = 35f,
                GrainSizeNumeric = 60f,
                GrainRoughness = 40f,
                HighlightDiffusion = 30f,
                Halation = 25f,
                BleachBypass = 10f,
                Fade = 15f,
                Flash = 20f,
                Bloom = 35f,
                SoftLight = 45f,
                Dispersion = 12f,
                AddedNoise = 8f,
                LowRes = 22f,
                ColorMixer = new ColorMixerSettings
                {
                    Red = new HslBandAdjustment(10f, -20f, 5f),
                    Orange = new HslBandAdjustment(-5f, 12f, 7f),
                    Yellow = new HslBandAdjustment(8f, 9f, -6f),
                    Green = new HslBandAdjustment(-3f, -15f, 10f),
                    Aqua = new HslBandAdjustment(4f, 5f, 6f),
                    Blue = new HslBandAdjustment(-7f, 8f, -9f),
                    Purple = new HslBandAdjustment(11f, -12f, 13f),
                    Magenta = new HslBandAdjustment(-14f, 15f, -16f)
                },
                SkinAdjustment = new HslBandAdjustment(5f, -10f, 3f),
                ColorGrading = new ColorGradingSettings
                {
                    Shadows = new GradingWheel(210f, 0.25f, 0.1f),
                    Midtones = new GradingWheel(45f, 0.15f, -0.05f),
                    Highlights = new GradingWheel(120f, 0.2f, 0.08f),
                    Global = new GradingWheel(300f, 0.1f, 0.02f),
                    Blending = 60f,
                    Balance = -15f
                },
                Calibration = new CameraCalibrationSettings
                {
                    ShadowTint = 4f,
                    RedHue = 3f,
                    RedSaturation = -6f,
                    GreenHue = 2f,
                    GreenSaturation = 7f,
                    BlueHue = -5f,
                    BlueSaturation = 9f
                },
                ParametricCurve = new ParametricCurveSettings
                {
                    Highlights = 5f,
                    Lights = -4f,
                    Darks = 6f,
                    Shadows = -7f,
                    ShadowSplit = 30f,
                    MidtoneSplit = 55f,
                    HighlightSplit = 80f
                },
                CurveRgb = [new(0f, 0f), new(0.25f, 0.18f), new(0.6f, 0.72f), new(1f, 1f)],
                CurveRed = [new(0f, 0f), new(0.5f, 0.55f), new(1f, 1f)],
                CurveBlue = [new(0f, 0f), new(0.4f, 0.35f), new(1f, 1f)]
            };
        }

        private static void AssertCameraRecipeEquals(RawEditParameters expected, RawEditParameters actual)
        {
            // Film / LUT
            Assert.Equal(expected.FilmProfile, actual.FilmProfile);
            Assert.Equal(expected.CustomLutId, actual.CustomLutId);
            Assert.Equal(expected.SpektrafilmFilm, actual.SpektrafilmFilm);
            Assert.Equal(expected.SpektrafilmPaper, actual.SpektrafilmPaper);
            Assert.Equal(expected.SpektrafilmOptions, actual.SpektrafilmOptions);
            Assert.Equal(expected.LutStrength, actual.LutStrength);
            Assert.Equal(expected.LutOverdrive, actual.LutOverdrive);

            // White balance
            Assert.Equal(expected.WhiteBalance, actual.WhiteBalance);
            Assert.Equal(expected.TemperatureKelvin, actual.TemperatureKelvin);
            Assert.Equal(expected.Tint, actual.Tint);
            Assert.Equal(expected.WbShiftRed, actual.WbShiftRed);
            Assert.Equal(expected.WbShiftBlue, actual.WbShiftBlue);

            // Tone
            Assert.Equal(expected.ExposureEv, actual.ExposureEv);
            Assert.Equal(expected.Contrast, actual.Contrast);
            Assert.Equal(expected.Highlights, actual.Highlights);
            Assert.Equal(expected.Shadows, actual.Shadows);
            Assert.Equal(expected.Whites, actual.Whites);
            Assert.Equal(expected.Blacks, actual.Blacks);
            Assert.Equal(expected.DynamicRange, actual.DynamicRange);
            Assert.Equal(expected.Tonality, actual.Tonality);

            // Color
            Assert.Equal(expected.Saturation, actual.Saturation);
            Assert.Equal(expected.Vibrance, actual.Vibrance);
            Assert.Equal(expected.ColorChrome, actual.ColorChrome);
            Assert.Equal(expected.ColorChromeBlue, actual.ColorChromeBlue);

            // Detail
            Assert.Equal(expected.Clarity, actual.Clarity);
            Assert.Equal(expected.Texture, actual.Texture);
            Assert.Equal(expected.Structure, actual.Structure);
            Assert.Equal(expected.Defringe, actual.Defringe);
            Assert.Equal(expected.Dehaze, actual.Dehaze);
            Assert.Equal(expected.Sharpness, actual.Sharpness);
            Assert.Equal(expected.SharpenRadius, actual.SharpenRadius);
            Assert.Equal(expected.SharpenDetail, actual.SharpenDetail);
            Assert.Equal(expected.SharpenMasking, actual.SharpenMasking);
            Assert.Equal(expected.SrgbSharpness, actual.SrgbSharpness);
            Assert.Equal(expected.NoiseReduction, actual.NoiseReduction);
            Assert.Equal(expected.ColorNoiseReduction, actual.ColorNoiseReduction);
            Assert.Equal(expected.RemoveHotPixels, actual.RemoveHotPixels);

            // Legacy grain
            Assert.Equal(expected.Grain, actual.Grain);
            Assert.Equal(expected.GrainSize, actual.GrainSize);
            Assert.Equal(expected.GrainAmount, actual.GrainAmount);
            Assert.Equal(expected.GrainSizeNumeric, actual.GrainSizeNumeric);
            Assert.Equal(expected.GrainRoughness, actual.GrainRoughness);

            // Optical FX (existing + additive camera fields)
            Assert.Equal(expected.HighlightDiffusion, actual.HighlightDiffusion);
            Assert.Equal(expected.Halation, actual.Halation);
            Assert.Equal(expected.BleachBypass, actual.BleachBypass);
            Assert.Equal(expected.Fade, actual.Fade);
            Assert.Equal(expected.Flash, actual.Flash);
            Assert.Equal(expected.Bloom, actual.Bloom);
            Assert.Equal(expected.SoftLight, actual.SoftLight);
            Assert.Equal(expected.Dispersion, actual.Dispersion);
            Assert.Equal(expected.AddedNoise, actual.AddedNoise);
            Assert.Equal(expected.LowRes, actual.LowRes);

            // Curves
            AssertCurveEquals(expected.CurveRgb, actual.CurveRgb);
            AssertCurveEquals(expected.CurveRed, actual.CurveRed);
            AssertCurveEquals(expected.CurveGreen, actual.CurveGreen);
            AssertCurveEquals(expected.CurveBlue, actual.CurveBlue);

            // Parametric curve
            Assert.Equal(expected.ParametricCurve.Highlights, actual.ParametricCurve.Highlights);
            Assert.Equal(expected.ParametricCurve.Lights, actual.ParametricCurve.Lights);
            Assert.Equal(expected.ParametricCurve.Darks, actual.ParametricCurve.Darks);
            Assert.Equal(expected.ParametricCurve.Shadows, actual.ParametricCurve.Shadows);
            Assert.Equal(expected.ParametricCurve.ShadowSplit, actual.ParametricCurve.ShadowSplit);
            Assert.Equal(expected.ParametricCurve.MidtoneSplit, actual.ParametricCurve.MidtoneSplit);
            Assert.Equal(expected.ParametricCurve.HighlightSplit, actual.ParametricCurve.HighlightSplit);

            // Color mixer bands + top-level skin band
            Assert.Equal(expected.ColorMixer.Red, actual.ColorMixer.Red);
            Assert.Equal(expected.ColorMixer.Orange, actual.ColorMixer.Orange);
            Assert.Equal(expected.ColorMixer.Yellow, actual.ColorMixer.Yellow);
            Assert.Equal(expected.ColorMixer.Green, actual.ColorMixer.Green);
            Assert.Equal(expected.ColorMixer.Aqua, actual.ColorMixer.Aqua);
            Assert.Equal(expected.ColorMixer.Blue, actual.ColorMixer.Blue);
            Assert.Equal(expected.ColorMixer.Purple, actual.ColorMixer.Purple);
            Assert.Equal(expected.ColorMixer.Magenta, actual.ColorMixer.Magenta);
            Assert.Equal(expected.SkinAdjustment, actual.SkinAdjustment);

            // Color grading
            Assert.Equal(expected.ColorGrading.Shadows, actual.ColorGrading.Shadows);
            Assert.Equal(expected.ColorGrading.Midtones, actual.ColorGrading.Midtones);
            Assert.Equal(expected.ColorGrading.Highlights, actual.ColorGrading.Highlights);
            Assert.Equal(expected.ColorGrading.Global, actual.ColorGrading.Global);
            Assert.Equal(expected.ColorGrading.Blending, actual.ColorGrading.Blending);
            Assert.Equal(expected.ColorGrading.Balance, actual.ColorGrading.Balance);

            // Camera calibration
            Assert.Equal(expected.Calibration.ShadowTint, actual.Calibration.ShadowTint);
            Assert.Equal(expected.Calibration.RedHue, actual.Calibration.RedHue);
            Assert.Equal(expected.Calibration.RedSaturation, actual.Calibration.RedSaturation);
            Assert.Equal(expected.Calibration.GreenHue, actual.Calibration.GreenHue);
            Assert.Equal(expected.Calibration.GreenSaturation, actual.Calibration.GreenSaturation);
            Assert.Equal(expected.Calibration.BlueHue, actual.Calibration.BlueHue);
            Assert.Equal(expected.Calibration.BlueSaturation, actual.Calibration.BlueSaturation);
        }

        private static void AssertCurveEquals(
            System.Collections.Generic.List<ToneCurvePoint> expected,
            System.Collections.Generic.List<ToneCurvePoint> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i], actual[i]);
            }
        }
    }
}
