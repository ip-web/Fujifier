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
using Fujify.Services.Camera;
using Fujify.Services.PhotoEditor;
using Xunit;

namespace Fujify.Tests
{
    [Collection("RecipeSchema")]
    [Trait("Category", "Fast")]
    public class PhotonRecipeMapperTests
    {
        [Fact]
        public void BasicToneFields_ShouldMapToSignedPercent()
        {
            Assert.Equal(-100f, PhotonRecipeMapper.ContrastFromPhoton(0.5f));
            Assert.Equal(0f, PhotonRecipeMapper.ContrastFromPhoton(1f));
            Assert.Equal(100f, PhotonRecipeMapper.ContrastFromPhoton(1.5f));
            Assert.Equal(-100f, PhotonRecipeMapper.SaturationFromPhoton(0f));
            Assert.Equal(0f, PhotonRecipeMapper.SaturationFromPhoton(1f));
            Assert.Equal(100f, PhotonRecipeMapper.SaturationFromPhoton(2f));

            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                Exposure = 0.7f,
                Contrast = 0.8f,
                Tonality = 0.42f,
                Saturation = 1.25f,
                Tint = -0.3f,
                Fade = 0.25f,
                Color = -0.4f,
                Highlights = 0.6f,
                Shadows = -0.5f
            });

            Assert.Equal(0.7f, edit.ExposureEv, 4);
            Assert.Equal(-40f, edit.Contrast, 3);
            Assert.Equal(42f, edit.Tonality, 3);
            Assert.Equal(25f, edit.Saturation, 3);
            Assert.Equal(-30f, edit.Tint, 3);
            Assert.Equal(25f, edit.Fade, 3);
            Assert.Equal(-40f, edit.Vibrance, 3);
            Assert.Equal(60f, edit.Highlights, 3);
            Assert.Equal(-50f, edit.Shadows, 3);
        }

        [Fact]
        public void Temperature_ShouldMapAroundAnchorAndSelectWhiteBalance()
        {
            Assert.Equal(5500f, PhotonRecipeMapper.TemperatureToKelvin(0f));
            Assert.Equal(7500f, PhotonRecipeMapper.TemperatureToKelvin(1f));
            Assert.Equal(3500f, PhotonRecipeMapper.TemperatureToKelvin(-1f));

            Assert.Equal(7500f, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = 1f }).TemperatureKelvin, 3);
            Assert.Equal(WhiteBalancePreset.Custom, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = 1f }).WhiteBalance);
            Assert.Equal(3500f, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = -1f }).TemperatureKelvin, 3);
            Assert.Equal(WhiteBalancePreset.Custom, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = -1f }).WhiteBalance);
            Assert.Equal(5500f, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = 0f }).TemperatureKelvin, 3);
            Assert.Equal(WhiteBalancePreset.AsShot, PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { Temperature = 0f }).WhiteBalance);
        }

        [Fact]
        public void OpticsAndEffects_ShouldMapToCameraFields()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                FilmGrain = 0.5f,
                Vignette = -0.6f,
                Flash = 0.3f,
                BleachBypass = 0.25f,
                Clarity = 0.4f,
                Sharpness = -0.2f,
                Bloom = 0.35f,
                SoftLight = 0.45f,
                RedHalation = 0.55f,
                ChromaticAberration = 0.65f,
                Noise = 0.75f,
                LowRes = 0.85f
            });

            Assert.Equal(50f, edit.GrainAmount, 3);
            Assert.Equal(EffectStrength.Weak, edit.Grain);
            Assert.Equal(-60f, edit.Vignette, 3);
            Assert.Equal(30f, edit.Flash, 3);
            Assert.Equal(25f, edit.BleachBypass, 3);
            Assert.Equal(40f, edit.Clarity, 3);
            Assert.Equal(-20f, edit.SrgbSharpness, 3);
            Assert.Equal(35f, edit.Bloom, 3);
            Assert.Equal(45f, edit.SoftLight, 3);
            Assert.Equal(55f, edit.Halation, 3);
            Assert.Equal(65f, edit.Dispersion, 3);
            Assert.Equal(75f, edit.AddedNoise, 3);
            Assert.Equal(85f, edit.LowRes, 3);

            var noGrain = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { FilmGrain = 0f });
            Assert.Equal(0f, noGrain.GrainAmount);
            Assert.Equal(EffectStrength.Off, noGrain.Grain);
        }

        [Fact]
        public void LutIntensity_ShouldSplitIntoStrengthAndOverdrive()
        {
            Assert.Equal(50f, PhotonRecipeMapper.LutStrengthFromPhoton(0.5f), 3);
            Assert.Equal(0f, PhotonRecipeMapper.LutOverdriveFromPhoton(0.5f), 3);
            Assert.Equal(100f, PhotonRecipeMapper.LutStrengthFromPhoton(1f), 3);
            Assert.Equal(0f, PhotonRecipeMapper.LutOverdriveFromPhoton(1f), 3);
            Assert.Equal(100f, PhotonRecipeMapper.LutStrengthFromPhoton(1.5f), 3);
            Assert.Equal(50f, PhotonRecipeMapper.LutOverdriveFromPhoton(1.5f), 3);

            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues { LutIntensity = 1.5f });
            Assert.Equal(100f, edit.LutStrength, 3);
            Assert.Equal(50f, edit.LutOverdrive, 3);
        }

        [Fact]
        public void ColorMixerBands_ShouldMapCyanToAqua()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                RedHue = 0.1f,
                RedChroma = -0.2f,
                RedLightness = 0.3f,
                CyanHue = 0.5f,
                CyanChroma = -0.25f,
                CyanLightness = 0.1f
            });

            Assert.Equal(10f, edit.ColorMixer.Red.Hue, 3);
            Assert.Equal(-20f, edit.ColorMixer.Red.Saturation, 3);
            Assert.Equal(30f, edit.ColorMixer.Red.Luminance, 3);
            Assert.Equal(50f, edit.ColorMixer.Aqua.Hue, 3);
            Assert.Equal(-25f, edit.ColorMixer.Aqua.Saturation, 3);
            Assert.Equal(10f, edit.ColorMixer.Aqua.Luminance, 3);
            Assert.Equal(default, edit.ColorMixer.Blue);
        }

        [Fact]
        public void SkinAdjustment_ShouldMapToTopLevelBand()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                SkinHue = 0.2f,
                SkinChroma = -0.1f,
                SkinLightness = 0.05f
            });

            Assert.Equal(20f, edit.SkinAdjustment.Hue, 3);
            Assert.Equal(-10f, edit.SkinAdjustment.Saturation, 3);
            Assert.Equal(5f, edit.SkinAdjustment.Luminance, 3);
        }

        [Fact]
        public void Calibration_ShouldMapHueAndSaturationAndSkipLightness()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                PrimaryRedHue = 0.1f,
                PrimaryRedSaturation = -0.2f,
                PrimaryRedLightness = 0.9f,
                PrimaryGreenHue = -0.3f,
                PrimaryGreenSaturation = 0.4f,
                PrimaryBlueHue = 0.5f,
                PrimaryBlueSaturation = -0.6f
            });

            Assert.Equal(10f, edit.Calibration.RedHue, 3);
            Assert.Equal(-20f, edit.Calibration.RedSaturation, 3);
            Assert.Equal(-30f, edit.Calibration.GreenHue, 3);
            Assert.Equal(40f, edit.Calibration.GreenSaturation, 3);
            Assert.Equal(50f, edit.Calibration.BlueHue, 3);
            Assert.Equal(-60f, edit.Calibration.BlueSaturation, 3);
        }

        [Fact]
        public void ColorGrading_ShouldMapWheelTriplesAndBlending()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                GradingShadowHue = 0.333f,
                GradingShadowAmount = 0.5f,
                GradingShadowLuminance = -0.25f,
                GradingMidtoneHue = 0.1f,
                GradingMidtoneAmount = 0.2f,
                GradingMidtoneLuminance = 0.3f,
                GradingHighlightHue = 0.9f,
                GradingHighlightAmount = 0.4f,
                GradingHighlightLuminance = 0.5f,
                GradingBalance = 0.3f,
                GradingBlending = 0.5f
            });

            Assert.Equal(119.88f, edit.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(50f, edit.ColorGrading.Shadows.Saturation, 3);
            Assert.Equal(-25f, edit.ColorGrading.Shadows.Luminance, 3);
            Assert.Equal(36f, edit.ColorGrading.Midtones.Hue, 1);
            Assert.Equal(20f, edit.ColorGrading.Midtones.Saturation, 3);
            Assert.Equal(30f, edit.ColorGrading.Midtones.Luminance, 3);
            Assert.Equal(324f, edit.ColorGrading.Highlights.Hue, 1);
            Assert.Equal(40f, edit.ColorGrading.Highlights.Saturation, 3);
            Assert.Equal(50f, edit.ColorGrading.Highlights.Luminance, 3);
            Assert.Equal(30f, edit.ColorGrading.Balance, 3);
            Assert.Equal(50f, edit.ColorGrading.Blending, 3);
        }

        [Fact]
        public void OutOfRangePhotonInputs_ShouldClampToOurRanges()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                Exposure = 9f,
                Contrast = 2f,
                Saturation = -1f,
                Temperature = 5f,
                Tint = -5f,
                FilmGrain = 2f,
                Vignette = 3f,
                LutIntensity = 5f
            });

            Assert.Equal(2f, edit.ExposureEv);
            Assert.Equal(100f, edit.Contrast);
            Assert.Equal(-100f, edit.Saturation);
            Assert.Equal(7500f, edit.TemperatureKelvin, 3);
            Assert.Equal(WhiteBalancePreset.Custom, edit.WhiteBalance);
            Assert.Equal(-100f, edit.Tint);
            Assert.Equal(100f, edit.GrainAmount, 3);
            Assert.Equal(100f, edit.Vignette, 3);
            Assert.Equal(100f, edit.LutStrength, 3);
            Assert.Equal(100f, edit.LutOverdrive, 3);
        }

        [Fact]
        public void EffectValues_ShouldOverrideRecipeDuplicates()
        {
            var recipe = new PhotonRecipeValues
            {
                Vignette = 0.2f,
                Flash = 0.1f,
                FilmGrain = 0.4f,
                Clarity = 0.2f,
                Bloom = 0.1f,
                SoftLight = 0.1f,
                RedHalation = 0.1f,
                ChromaticAberration = 0.1f,
                Noise = 0.2f,
                LowRes = 0.1f
            };
            var effects = new PhotonEffectValues
            {
                Vignette = 0.8f,
                Flash = 0.7f,
                FilmGrain = 0f,
                Clarity = 0.6f,
                Bloom = 0.5f,
                SoftLight = 0.4f,
                Halation = 0.9f,
                ChromaticAberration = 0.3f,
                Noise = 0.6f,
                LowRes = 0.2f
            };

            var edit = PhotonRecipeMapper.FromPhoton(recipe, effects);

            Assert.Equal(80f, edit.Vignette, 3);
            Assert.Equal(70f, edit.Flash, 3);
            Assert.Equal(0f, edit.GrainAmount);
            Assert.Equal(EffectStrength.Off, edit.Grain);
            Assert.Equal(60f, edit.Clarity, 3);
            Assert.Equal(50f, edit.Bloom, 3);
            Assert.Equal(40f, edit.SoftLight, 3);
            Assert.Equal(90f, edit.Halation, 3);
            Assert.Equal(30f, edit.Dispersion, 3);
            Assert.Equal(60f, edit.AddedNoise, 3);
            Assert.Equal(20f, edit.LowRes, 3);
        }

        [Fact]
        public void LegacyHalation_ShouldBeIgnored()
        {
            var withoutEffects = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                Halation = 1f,
                RedHalation = 0f
            });
            Assert.Equal(0f, withoutEffects.Halation);

            var withEffects = PhotonRecipeMapper.FromPhoton(
                new PhotonRecipeValues { Halation = 1f, RedHalation = 0.3f },
                new PhotonEffectValues { Hdf = 1f, Halation = 0f });
            Assert.Equal(0f, withEffects.Halation);
        }

        [Fact]
        public void NullCurves_ShouldMapToIdentityAndBack()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues());
            AssertIdentityCurve(edit.CurveRgb);
            AssertIdentityCurve(edit.CurveRed);
            AssertIdentityCurve(edit.CurveGreen);
            AssertIdentityCurve(edit.CurveBlue);

            var photon = PhotonRecipeMapper.ToPhoton(new RawEditParameters());
            Assert.Null(photon.MasterCurvePoints);
            Assert.Null(photon.RedCurvePoints);
            Assert.Null(photon.GreenCurvePoints);
            Assert.Null(photon.BlueCurvePoints);
        }

        [Fact]
        public void CurvePoints_ShouldConvertPairwiseAndDropOddTrailing()
        {
            var edit = PhotonRecipeMapper.FromPhoton(new PhotonRecipeValues
            {
                MasterCurvePoints = [0f, 0f, 0.5f, 0.4f, 1f, 1f]
            });
            Assert.Equal(3, edit.CurveRgb.Count);
            Assert.Equal(new ToneCurvePoint(0.5f, 0.4f), edit.CurveRgb[1]);

            var odd = PhotonRecipeMapper.CurvePointsToToneCurve([0f, 0f, 0.5f, 0.4f, 1f]);
            Assert.Equal(2, odd.Count);
            Assert.Equal(new ToneCurvePoint(0.5f, 0.4f), odd[1]);

            var flat = PhotonRecipeMapper.ToneCurveToCurvePoints(edit.CurveRgb);
            Assert.NotNull(flat);
            Assert.Equal(new float[] { 0f, 0f, 0.5f, 0.4f, 1f, 1f }, flat!);
        }

        [Fact]
        public void FromPhoton_ShouldLeaveUnrelatedTargetFieldsUntouched()
        {
            var target = new RawEditParameters
            {
                FilmProfile = FilmProfileId.ClassicChrome,
                Whites = 12f,
                Sharpness = 34f,
                ConvertToGrayscale = true
            };

            var edit = PhotonRecipeMapper.FromPhoton(
                new PhotonRecipeValues { Contrast = 1.2f }, null, target);

            Assert.Same(target, edit);
            Assert.Equal(FilmProfileId.ClassicChrome, edit.FilmProfile);
            Assert.Equal(12f, edit.Whites);
            Assert.Equal(34f, edit.Sharpness);
            Assert.True(edit.ConvertToGrayscale);
            Assert.Equal(40f, edit.Contrast, 3);
        }

        [Fact]
        public void ToPhoton_ShouldZeroLegacyHalationAndDropPrimaryLightness()
        {
            var edit = new RawEditParameters
            {
                Halation = 60f,
                TemperatureKelvin = 6500f,
                Calibration = new CameraCalibrationSettings { RedHue = 10f, RedSaturation = -20f }
            };

            var r = PhotonRecipeMapper.ToPhoton(edit);

            Assert.Equal(0f, r.Halation);
            Assert.Equal(0.6f, r.RedHalation, 3);
            Assert.Equal(0.5f, r.Temperature, 3);
            Assert.Equal(0.1f, r.PrimaryRedHue, 3);
            Assert.Equal(-0.2f, r.PrimaryRedSaturation, 3);
            Assert.Equal(0f, r.PrimaryRedLightness);
        }

        [Fact]
        public void ToPhoton_ShouldDropEditorOnlyExtras()
        {
            var edit = new RawEditParameters();
            edit.ColorGrading.Global = new GradingWheel(0.5f, 50f, 50f);
            edit.Calibration.ShadowTint = 40f;

            var r = PhotonRecipeMapper.ToPhoton(edit);

            Assert.Equal(0f, r.GradingShadowHue);
            Assert.Equal(0f, r.GradingShadowAmount);
            Assert.Equal(0f, r.GradingShadowLuminance);
            Assert.Equal(1f, r.LutIntensity, 3);
        }

        [Fact]
        public void ScalarHelpers_ShouldBeInverse()
        {
            foreach (float v in new[] { 0.5f, 0.75f, 1f, 1.25f, 1.5f })
                AssertNear(v, PhotonRecipeMapper.ContrastToPhoton(PhotonRecipeMapper.ContrastFromPhoton(v)));
            foreach (float v in new[] { 0f, 0.5f, 1f, 1.5f, 2f })
                AssertNear(v, PhotonRecipeMapper.SaturationToPhoton(PhotonRecipeMapper.SaturationFromPhoton(v)));
            foreach (float v in new[] { -1f, -0.5f, 0f, 0.25f, 1f })
                AssertNear(v, PhotonRecipeMapper.KelvinToPhoton(PhotonRecipeMapper.TemperatureToKelvin(v)));

            Assert.Equal(1f, PhotonRecipeMapper.ContrastToPhoton(0f), 4);
            Assert.Equal(1f, PhotonRecipeMapper.SaturationToPhoton(0f), 4);
            Assert.Equal(1f, PhotonRecipeMapper.LutIntensityFromEdit(100f, 0f), 4);
            Assert.Equal(1.6f, PhotonRecipeMapper.LutIntensityFromEdit(100f, 60f), 3);
        }

        [Fact]
        public void RoundTrip_ShouldPreservePhotonsWithinTolerance()
        {
            var source = new PhotonRecipeValues
            {
                Exposure = 0.4f, Contrast = 0.8f, Tonality = -0.35f, Saturation = 1.3f,
                Temperature = 0.3f, Tint = -0.2f, Fade = 0.4f, Color = -0.5f,
                Highlights = 0.6f, Shadows = -0.7f, FilmGrain = 0.45f, Vignette = -0.55f,
                Flash = 0.25f, BleachBypass = 0.35f, Clarity = -0.45f, Sharpness = 0.65f,
                Bloom = 0.15f, SoftLight = 0.05f, RedHalation = 0.75f, ChromaticAberration = 0.85f,
                Noise = 0.3f, LowRes = 0.2f,
                SkinHue = 0.1f, SkinChroma = -0.2f, SkinLightness = 0.3f,
                RedHue = 0.12f, RedChroma = -0.22f, RedLightness = 0.32f,
                CyanHue = -0.15f, CyanChroma = 0.25f, CyanLightness = -0.35f,
                PrimaryRedHue = 0.4f, PrimaryRedSaturation = -0.4f,
                GradingShadowHue = 0.25f, GradingShadowAmount = 0.5f, GradingShadowLuminance = -0.1f,
                GradingMidtoneHue = 0.6f, GradingMidtoneAmount = 0.3f, GradingMidtoneLuminance = 0.2f,
                GradingHighlightHue = 0.85f, GradingHighlightAmount = 0.45f, GradingHighlightLuminance = -0.3f,
                GradingBalance = -0.3f, GradingBlending = 0.4f, LutIntensity = 1.6f,
                MasterCurvePoints = new float[] { 0f, 0f, 0.5f, 0.4f, 1f, 1f }
            };

            var back = PhotonRecipeMapper.ToPhoton(PhotonRecipeMapper.FromPhoton(source));

            AssertNear(source.Exposure, back.Exposure);
            AssertNear(source.Contrast, back.Contrast);
            AssertNear(source.Tonality, back.Tonality);
            AssertNear(source.Saturation, back.Saturation);
            AssertNear(source.Temperature, back.Temperature);
            AssertNear(source.Tint, back.Tint);
            AssertNear(source.Fade, back.Fade);
            AssertNear(source.Color, back.Color);
            AssertNear(source.Highlights, back.Highlights);
            AssertNear(source.Shadows, back.Shadows);
            AssertNear(source.FilmGrain, back.FilmGrain);
            AssertNear(source.Vignette, back.Vignette);
            AssertNear(source.Flash, back.Flash);
            AssertNear(source.BleachBypass, back.BleachBypass);
            AssertNear(source.Clarity, back.Clarity);
            AssertNear(source.Sharpness, back.Sharpness);
            AssertNear(source.Bloom, back.Bloom);
            AssertNear(source.SoftLight, back.SoftLight);
            AssertNear(source.RedHalation, back.RedHalation);
            AssertNear(source.ChromaticAberration, back.ChromaticAberration);
            AssertNear(source.Noise, back.Noise);
            AssertNear(source.LowRes, back.LowRes);
            AssertNear(source.SkinHue, back.SkinHue);
            AssertNear(source.SkinChroma, back.SkinChroma);
            AssertNear(source.SkinLightness, back.SkinLightness);
            AssertNear(source.RedHue, back.RedHue);
            AssertNear(source.RedChroma, back.RedChroma);
            AssertNear(source.RedLightness, back.RedLightness);
            AssertNear(source.CyanHue, back.CyanHue);
            AssertNear(source.CyanChroma, back.CyanChroma);
            AssertNear(source.CyanLightness, back.CyanLightness);
            AssertNear(source.PrimaryRedHue, back.PrimaryRedHue);
            AssertNear(source.PrimaryRedSaturation, back.PrimaryRedSaturation);
            AssertNear(source.GradingShadowHue, back.GradingShadowHue);
            AssertNear(source.GradingShadowAmount, back.GradingShadowAmount);
            AssertNear(source.GradingShadowLuminance, back.GradingShadowLuminance);
            AssertNear(source.GradingMidtoneHue, back.GradingMidtoneHue);
            AssertNear(source.GradingMidtoneAmount, back.GradingMidtoneAmount);
            AssertNear(source.GradingMidtoneLuminance, back.GradingMidtoneLuminance);
            AssertNear(source.GradingHighlightHue, back.GradingHighlightHue);
            AssertNear(source.GradingHighlightAmount, back.GradingHighlightAmount);
            AssertNear(source.GradingHighlightLuminance, back.GradingHighlightLuminance);
            AssertNear(source.GradingBalance, back.GradingBalance);
            AssertNear(source.GradingBlending, back.GradingBlending);
            AssertNear(source.LutIntensity, back.LutIntensity);
            Assert.Equal(0f, back.Halation);
            Assert.Equal(source.MasterCurvePoints, back.MasterCurvePoints);
        }

        private static void AssertNear(float expected, float actual, float tolerance = 1e-4f) =>
            Assert.True(MathF.Abs(expected - actual) <= tolerance, $"Expected {expected}, got {actual}");

        private static void AssertIdentityCurve(System.Collections.Generic.IReadOnlyList<ToneCurvePoint> curve)
        {
            Assert.Equal(2, curve.Count);
            Assert.Equal(new ToneCurvePoint(0f, 0f), curve[0]);
            Assert.Equal(new ToneCurvePoint(1f, 1f), curve[1]);
        }
    }
}