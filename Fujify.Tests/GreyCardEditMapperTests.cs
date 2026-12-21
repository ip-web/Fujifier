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
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Fujify.Services;
using Fujify.Services.PhotoEditor;
using Xunit.Abstractions;
using Xunit;

namespace Fujify.Tests
{
    [Trait("Category", "Fast")]
    public class GreyCardEditMapperTests
    {
        private readonly ITestOutputHelper _output;

        public GreyCardEditMapperTests(ITestOutputHelper output)
        {
            _output = output;
        }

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
        public void SixteenGeometriesCollapseToEightCanonicalJsonForms()
        {
            var canonical = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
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
                canonical.Add(once);
            }
            Assert.Equal(8, canonical.Count);
        }

        [Fact]
        public void ToneAndColorRoundTrip()
        {
            var edit = new RawEditParameters
            {
                Contrast = 37f,
                Highlights = -42f,
                Shadows = 55f,
                Whites = -18f,
                Blacks = 64f,
                Saturation = 33f,
                Vibrance = -21f
            };
            var bands = new (float Hue, float Sat, float Lum)[]
            {
                (12f, -8f, 40f), (-20f, 15f, -10f), (5f, 0f, 0f), (0f, 0f, 0f),
                (0f, 0f, 0f), (30f, -40f, 20f), (-5f, 5f, -5f), (0f, 0f, 0f)
            };
            for (int i = 0; i < bands.Length; i++)
            {
                edit.ColorMixer.SetBand(i, new HslBandAdjustment(
                    bands[i].Hue, bands[i].Sat, bands[i].Lum));
            }

            var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
            Assert.NotNull(back);
            var e = back!.Edit;
            Assert.Equal(edit.Contrast, e.Contrast, 2);
            Assert.Equal(edit.Highlights, e.Highlights, 2);
            Assert.Equal(edit.Shadows, e.Shadows, 2);
            Assert.Equal(edit.Whites, e.Whites, 2);
            Assert.Equal(edit.Blacks, e.Blacks, 2);
            Assert.Equal(edit.Saturation, e.Saturation, 2);
            Assert.Equal(edit.Vibrance, e.Vibrance, 2);
            for (int i = 0; i < bands.Length; i++)
            {
                var band = e.ColorMixer.GetBand(i);
                Assert.Equal(bands[i].Hue, band.Hue, 1);
                Assert.Equal(bands[i].Sat, band.Saturation, 1);
                Assert.Equal(bands[i].Lum, band.Luminance, 1);
            }
        }

        [Fact]
        public void ToneAndColorUnits()
        {
            var edit = new RawEditParameters
            {
                Contrast = 37f,
                Highlights = -42f,
                Shadows = 55f,
                Whites = -18f,
                Blacks = 64f,
                Saturation = 33f,
                Vibrance = -21f
            };
            edit.ColorMixer.SetBand(0, new HslBandAdjustment(50f, -25f, 40f));
            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement root = doc.RootElement;
            JsonElement tone = root.GetProperty("light").GetProperty("tone");
            Assert.Equal(1f + 0.20f * 0.37f, tone.GetProperty("contrast").GetSingle(), 4);
            Assert.Equal(-0.84f, tone.GetProperty("highlights").GetSingle(), 4);
            Assert.Equal(1.10f, tone.GetProperty("shadows").GetSingle(), 4);
            Assert.Equal(-0.36f, tone.GetProperty("whites").GetSingle(), 4);
            Assert.Equal(0.192f, tone.GetProperty("blacks").GetSingle(), 4);

            JsonElement color = root.GetProperty("color");
            Assert.True(color.GetProperty("enabled").GetBoolean());
            Assert.Equal(0.33f, color.GetProperty("saturation").GetSingle(), 4);
            Assert.Equal(-0.21f, color.GetProperty("vibrance").GetSingle(), 4);

            JsonElement mixer = root.GetProperty("mixer");
            Assert.True(mixer.GetProperty("enabled").GetBoolean());
            Assert.Equal(GreyCardEditMapper.MixerHueDegrees * 0.50f,
                mixer.GetProperty("hue").EnumerateArray().First().GetSingle(), 3);
            Assert.Equal(-0.25f, mixer.GetProperty("saturation").EnumerateArray().First().GetSingle(), 4);
            Assert.Equal(0.40f, mixer.GetProperty("luminance").EnumerateArray().First().GetSingle(), 4);
            Assert.Equal(0f, mixer.GetProperty("hue").EnumerateArray().ElementAt(1).GetSingle(), 4);
        }

        [Fact]
        public void DiscreteDynamicRangeMigratesAndRoundTrips()
        {
            static JsonElement Tone(string json)
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.GetProperty("light").GetProperty("tone").Clone();
            }

            // A neutral edit writes no shoulder, as before S45.
            Assert.False(Tone(GreyCardEditMapper.ToJson(new RawEditParameters()))
                .TryGetProperty("dynamic_range", out _));

            // DR200/DR400 write exactly the numbers the old slider wrote.
            Assert.Equal(200f, Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr200 }))
                .GetProperty("dynamic_range").GetSingle(), 3);
            Assert.Equal(400f, Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr400 }))
                .GetProperty("dynamic_range").GetSingle(), 3);

            // The legacy continuous values fold into the nearest step, ties
            // rounded down: 137 -> DR100 (omitted), 250/300 -> DR200, 999 -> DR400.
            Assert.Equal(DynamicRangeChoice.Dr100, new RawEditParameters
                { GreyCardDynamicRange = 137f }.EffectiveDynamicRange);
            Assert.False(Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardDynamicRange = 137f }))
                .TryGetProperty("dynamic_range", out _));
            Assert.Equal(200f, Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardDynamicRange = 250f }))
                .GetProperty("dynamic_range").GetSingle(), 3);
            Assert.Equal(200f, Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardDynamicRange = 300f }))
                .GetProperty("dynamic_range").GetSingle(), 3);
            Assert.Equal(400f, Tone(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardDynamicRange = 999f }))
                .GetProperty("dynamic_range").GetSingle(), 3);
            // 150 is the DR100/DR200 midpoint: the tie goes to the lower step.
            Assert.Equal(DynamicRangeChoice.Dr100, new RawEditParameters
                { GreyCardDynamicRange = 150f }.EffectiveDynamicRange);

            // An explicit 100 overrides an inherited DR400 step and is omitted.
            var off = new RawEditParameters
            {
                DynamicRange = DynamicRangeChoice.Dr400,
                GreyCardDynamicRange = 100f
            };
            Assert.False(Tone(GreyCardEditMapper.ToJson(off))
                .TryGetProperty("dynamic_range", out _));

            var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(
                new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr200 }));
            Assert.NotNull(back);
            Assert.Equal(DynamicRangeChoice.Dr200, back!.Edit.DynamicRange);
            Assert.Null(back.Edit.GreyCardDynamicRange);

            // Exact parity, not a tolerance: the legacy slider at 200 and the
            // discrete DR200 emit byte-identical engine JSON.
            Assert.Equal(
                GreyCardEditMapper.ToJson(
                    new RawEditParameters { DynamicRange = DynamicRangeChoice.Dr200 }),
                GreyCardEditMapper.ToJson(new RawEditParameters
                {
                    DynamicRange = DynamicRangeChoice.Dr400,
                    GreyCardDynamicRange = 200f
                }));
        }

        [Fact]
        public void CalibrationRoundTripsAndIsOmittedWhenNeutral()
        {
            using (var neutralDoc = JsonDocument.Parse(
                       GreyCardEditMapper.ToJson(new RawEditParameters())))
            {
                Assert.False(neutralDoc.RootElement.TryGetProperty("calibration", out _));
            }

            var edit = new RawEditParameters();
            edit.Calibration.ShadowTint = -20f;
            edit.Calibration.RedHue = 15f;
            edit.Calibration.RedSaturation = 30f;
            edit.Calibration.GreenHue = -10f;
            edit.Calibration.GreenSaturation = 40f;
            edit.Calibration.BlueHue = 5f;
            edit.Calibration.BlueSaturation = -25f;

            string json = GreyCardEditMapper.ToJson(edit);
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement cal = doc.RootElement.GetProperty("calibration");
                Assert.Equal(-20f, cal.GetProperty("shadow_tint").GetSingle(), 3);
                Assert.Equal(15f, cal.GetProperty("red_hue").GetSingle(), 3);
                Assert.Equal(30f, cal.GetProperty("red_saturation").GetSingle(), 3);
                Assert.Equal(-10f, cal.GetProperty("green_hue").GetSingle(), 3);
                Assert.Equal(40f, cal.GetProperty("green_saturation").GetSingle(), 3);
                Assert.Equal(5f, cal.GetProperty("blue_hue").GetSingle(), 3);
                Assert.Equal(-25f, cal.GetProperty("blue_saturation").GetSingle(), 3);
            }

            var back = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(back);
            Assert.Equal(-20f, back!.Edit.Calibration.ShadowTint, 3);
            Assert.Equal(15f, back.Edit.Calibration.RedHue, 3);
            Assert.Equal(30f, back.Edit.Calibration.RedSaturation, 3);
            Assert.Equal(-10f, back.Edit.Calibration.GreenHue, 3);
            Assert.Equal(40f, back.Edit.Calibration.GreenSaturation, 3);
            Assert.Equal(5f, back.Edit.Calibration.BlueHue, 3);
            Assert.Equal(-25f, back.Edit.Calibration.BlueSaturation, 3);
        }

        [Fact]
        public void PointColorRoundTripsAndIsOmittedWhenEmptyOrNeutral()
        {
            using (var empty = JsonDocument.Parse(
                       GreyCardEditMapper.ToJson(new RawEditParameters())))
            {
                Assert.False(empty.RootElement.TryGetProperty("point_color", out _));
            }

            var neutral = new RawEditParameters();
            neutral.PointColors.Add(new PointColorTarget
            {
                Lum = 0.6f,
                Chroma = 0.2f,
                HueDeg = 30f
            });
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(neutral)))
            {
                Assert.False(doc.RootElement.TryGetProperty("point_color", out _),
                    "a swatch with every shift at zero acts on no pixel");
            }

            var edit = new RawEditParameters();
            edit.PointColors.Add(new PointColorTarget
            {
                Lum = 0.62f,
                Chroma = 0.13f,
                HueDeg = 35f,
                HueShift = 15f,
                SatShift = -40f,
                LumShift = 10f,
                Variance = 20f,
                Range = 60f,
                HueRange = 45f,
                SatRange = 55f,
                LumRange = 65f
            });
            edit.PointColors.Add(new PointColorTarget
            {
                Lum = 0.3f,
                Chroma = 0.05f,
                HueDeg = 210f,
                HueShift = -25f,
                SatShift = 30f,
                Variance = -10f,
                Range = 40f
            });

            string json = GreyCardEditMapper.ToJson(edit);
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement swatches = doc.RootElement
                    .GetProperty("point_color").GetProperty("swatches");
                Assert.Equal(2, swatches.GetArrayLength());
                JsonElement first = swatches[0];
                Assert.Equal(0.62f, first.GetProperty("lum").GetSingle(), 4);
                Assert.Equal(0.13f, first.GetProperty("chroma").GetSingle(), 4);
                Assert.Equal(35f, first.GetProperty("hue").GetSingle(), 4);
                Assert.Equal(15f, first.GetProperty("hue_shift").GetSingle(), 4);
                Assert.Equal(-40f, first.GetProperty("sat_shift").GetSingle(), 4);
                Assert.Equal(10f, first.GetProperty("lum_shift").GetSingle(), 4);
                Assert.Equal(20f, first.GetProperty("variance").GetSingle(), 4);
                Assert.Equal(60f, first.GetProperty("range").GetSingle(), 4);
                Assert.Equal(45f, first.GetProperty("hue_range").GetSingle(), 4);
                Assert.Equal(55f, first.GetProperty("sat_range").GetSingle(), 4);
                Assert.Equal(65f, first.GetProperty("lum_range").GetSingle(), 4);
            }

            var back = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(back);
            Assert.Equal(2, back!.Edit.PointColors.Count);
            Assert.Equal(0.62f, back.Edit.PointColors[0].Lum, 4);
            Assert.Equal(0.13f, back.Edit.PointColors[0].Chroma, 4);
            Assert.Equal(35f, back.Edit.PointColors[0].HueDeg, 4);
            Assert.Equal(15f, back.Edit.PointColors[0].HueShift, 4);
            Assert.Equal(-40f, back.Edit.PointColors[0].SatShift, 4);
            Assert.Equal(10f, back.Edit.PointColors[0].LumShift, 4);
            Assert.Equal(20f, back.Edit.PointColors[0].Variance, 4);
            Assert.Equal(60f, back.Edit.PointColors[0].Range, 4);
            Assert.Equal(45f, back.Edit.PointColors[0].HueRange, 4);
            Assert.Equal(55f, back.Edit.PointColors[0].SatRange, 4);
            Assert.Equal(65f, back.Edit.PointColors[0].LumRange, 4);
            Assert.Equal(210f, back.Edit.PointColors[1].HueDeg, 4);
            Assert.Equal(-25f, back.Edit.PointColors[1].HueShift, 4);
        }

        [Fact]
        public void OpticalEffectsRoundTrip()
        {
            var edit = new RawEditParameters
            {
                BleachBypass = 25f,
                Fade = 40f,
                HighlightDiffusion = 55f,
                Halation = 70f
            };

            string json = GreyCardEditMapper.ToJson(edit);
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement root = doc.RootElement;
                Assert.Equal(0.25f, root.GetProperty("bleach_bypass").GetSingle(), 4);
                Assert.Equal(0.40f, root.GetProperty("fade").GetSingle(), 4);
                Assert.Equal(0.55f, root.GetProperty("highlight_diffusion").GetSingle(), 4);
                Assert.Equal(0.70f, root.GetProperty("halation").GetSingle(), 4);
            }

            var back = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(back);
            Assert.Equal(25f, back!.Edit.BleachBypass, 3);
            Assert.Equal(40f, back.Edit.Fade, 3);
            Assert.Equal(55f, back.Edit.HighlightDiffusion, 3);
            Assert.Equal(70f, back.Edit.Halation, 3);
        }

        private static FilmEffectsSettings NonNeutralFilm() => new()
        {
            HalationAmount = 40f,
            HalationThreshold = 60f,
            HalationRadius = 55f,
            HalationTint = 35f,
            HalationCore = 40f,
            DiffusionAmount = 30f,
            DiffusionThreshold = 45f,
            DiffusionRadius = 65f,
            DiffusionRolloff = 70f,
            DiffusionMidLift = 20f,
            DiffusionReuseHalation = true,
            WbAmount = 25f,
            WbShadow = -20f,
            WbHighlight = 15f
        };

        [Fact]
        public void FilmEffectsRoundTripFieldForField()
        {
            var edit = new RawEditParameters { Film = NonNeutralFilm() };

            string json = GreyCardEditMapper.ToJson(edit);
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement section = doc.RootElement.GetProperty("film");
                Assert.Equal(0.40f, section.GetProperty("halation_amount").GetSingle(), 4);
                Assert.Equal(0.60f, section.GetProperty("halation_threshold").GetSingle(), 4);
                Assert.Equal(0.55f, section.GetProperty("halation_radius").GetSingle(), 4);
                Assert.Equal(35f, section.GetProperty("halation_tint").GetSingle(), 4);
                Assert.Equal(0.40f, section.GetProperty("halation_core").GetSingle(), 4);
                Assert.Equal(0.30f, section.GetProperty("diffusion_amount").GetSingle(), 4);
                Assert.Equal(0.45f, section.GetProperty("diffusion_threshold").GetSingle(), 4);
                Assert.Equal(0.65f, section.GetProperty("diffusion_radius").GetSingle(), 4);
                Assert.Equal(0.70f, section.GetProperty("diffusion_rolloff").GetSingle(), 4);
                Assert.Equal(0.20f, section.GetProperty("diffusion_mid_lift").GetSingle(), 4);
                Assert.True(section.GetProperty("diffusion_reuse_halation").GetBoolean());
                Assert.Equal(0.25f, section.GetProperty("wb_amount").GetSingle(), 4);
                Assert.Equal(-0.20f, section.GetProperty("wb_shadow").GetSingle(), 4);
                Assert.Equal(0.15f, section.GetProperty("wb_highlight").GetSingle(), 4);
            }

            var back = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(back);
            FilmEffectsSettings film = back!.Edit.Film;
            Assert.Equal(40f, film.HalationAmount, 3);
            Assert.Equal(60f, film.HalationThreshold, 3);
            Assert.Equal(55f, film.HalationRadius, 3);
            Assert.Equal(35f, film.HalationTint, 3);
            Assert.Equal(40f, film.HalationCore, 3);
            Assert.Equal(30f, film.DiffusionAmount, 3);
            Assert.Equal(45f, film.DiffusionThreshold, 3);
            Assert.Equal(65f, film.DiffusionRadius, 3);
            Assert.Equal(70f, film.DiffusionRolloff, 3);
            Assert.Equal(20f, film.DiffusionMidLift, 3);
            Assert.True(film.DiffusionReuseHalation);
            Assert.Equal(25f, film.WbAmount, 3);
            Assert.Equal(-20f, film.WbShadow, 3);
            Assert.Equal(15f, film.WbHighlight, 3);
        }

        [Fact]
        public void NeutralFilmWritesNoFilmSection()
        {
            using var doc = JsonDocument.Parse(
                GreyCardEditMapper.ToJson(new RawEditParameters()));
            Assert.False(doc.RootElement.TryGetProperty("film", out _));

            // A default panel, field by field, is still neutral.
            var panel = new RawEditParameters { Film = new FilmEffectsSettings() };
            Assert.True(panel.Film.IsNeutral);
            using var again = JsonDocument.Parse(GreyCardEditMapper.ToJson(panel));
            Assert.False(again.RootElement.TryGetProperty("film", out _));
        }

        [Fact]
        public void ARoundTrippedNeutralFilmPanelIsStillNeutral()
        {
            // A non-neutral section read back, then put at the values the
            // mapper's defaults read back: fractions scaled to percent.
            string json = GreyCardEditMapper.ToJson(
                new RawEditParameters { Film = NonNeutralFilm() });
            var back = GreyCardEditMapper.FromJson(json);
            Assert.NotNull(back);
            Assert.False(back!.Edit.Film.IsNeutral);

            static float ReadBack(float fraction) => fraction * 100f;
            FilmEffectsSettings panel = back.Edit.Film;
            panel.HalationAmount = ReadBack(0f);
            panel.HalationThreshold = ReadBack(0.5f);
            panel.HalationRadius = ReadBack(0.5f);
            panel.HalationTint = 20f;
            panel.HalationCore = ReadBack(0.35f);
            panel.DiffusionAmount = ReadBack(0f);
            panel.DiffusionThreshold = ReadBack(0.5f);
            panel.DiffusionRadius = ReadBack(0.5f);
            panel.DiffusionRolloff = ReadBack(0.5f);
            panel.DiffusionMidLift = ReadBack(0f);
            panel.DiffusionReuseHalation = false;
            panel.WbAmount = ReadBack(0f);
            panel.WbShadow = ReadBack(0f);
            panel.WbHighlight = ReadBack(0f);

            // The tolerance keeps float noise from rewriting the section
            // forever, and a second write drops it.
            Assert.True(panel.IsNeutral);
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(back.Edit)))
            {
                Assert.False(doc.RootElement.TryGetProperty("film", out _));
            }

            // One value past the tolerance is not neutral again.
            panel.HalationCore = 35.02f;
            Assert.False(panel.IsNeutral);
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(back.Edit)))
            {
                Assert.True(doc.RootElement.TryGetProperty("film", out _));
            }
        }

        [Fact]
        public void JsonWithoutFilmReadsNeutralFilmDefaults()
        {
            var mapped = GreyCardEditMapper.FromJson(
                """{"version":10,"light":{"exposure":0.5}}""");
            Assert.NotNull(mapped);
            Assert.Equal(0.5f, mapped!.Edit.ExposureEv, 5);
            FilmEffectsSettings film = mapped.Edit.Film;
            Assert.True(film.IsNeutral);
            Assert.Equal(0f, film.HalationAmount);
            Assert.Equal(50f, film.HalationThreshold);
            Assert.Equal(50f, film.HalationRadius);
            Assert.Equal(20f, film.HalationTint);
            Assert.Equal(35f, film.HalationCore);
            Assert.Equal(0f, film.DiffusionAmount);
            Assert.Equal(50f, film.DiffusionThreshold);
            Assert.Equal(50f, film.DiffusionRadius);
            Assert.Equal(50f, film.DiffusionRolloff);
            Assert.Equal(0f, film.DiffusionMidLift);
            Assert.False(film.DiffusionReuseHalation);
            Assert.Equal(0f, film.WbAmount);
            Assert.Equal(0f, film.WbShadow);
            Assert.Equal(0f, film.WbHighlight);
        }

        [Fact]
        public void DetailUnitsAndRoundTrip()
        {
            var edit = new RawEditParameters
            {
                Texture = 50f,
                Clarity = -25f,
                Structure = 80f,
                Defringe = 40f,
                GreyCardSharpenAmount = 100f,
                GreyCardSharpenRadius = 2f,
                GreyCardSharpenThreshold = 5f,
                GreyCardNoiseEnabled = true,
                GreyCardNoiseStrength = 2.25f
            };

            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement root = doc.RootElement;
            JsonElement detail = root.GetProperty("detail");
            Assert.True(detail.GetProperty("enabled").GetBoolean());
            Assert.Equal(0.50f, detail.GetProperty("texture").GetSingle(), 4);
            Assert.Equal(-0.25f, detail.GetProperty("clarity").GetSingle(), 4);
            Assert.Equal(0.80f, detail.GetProperty("structure").GetSingle(), 4);

            JsonElement lens = root.GetProperty("lens");
            Assert.True(lens.GetProperty("defringe").GetBoolean());
            Assert.Equal(0.40f, lens.GetProperty("defringe_purple_amount").GetSingle(), 4);
            Assert.Equal(0.40f, lens.GetProperty("defringe_green_amount").GetSingle(), 4);

            // S38: the capture section is written beside the output one,
            // at the engine defaults for an edit that leaves it untouched.
            JsonElement capture = root.GetProperty("sharpen");
            Assert.True(capture.GetProperty("enabled").GetBoolean());
            Assert.True(capture.GetProperty("auto_radius").GetBoolean());
            Assert.Equal(0.75f, capture.GetProperty("radius").GetSingle(), 3);
            Assert.Equal(10, capture.GetProperty("iterations").GetInt32());
            Assert.True(capture.GetProperty("auto_threshold").GetBoolean());
            Assert.Equal(0f, capture.GetProperty("threshold").GetSingle(), 5);
            JsonElement sharp = root.GetProperty("output_sharpen");
            Assert.True(sharp.GetProperty("enabled").GetBoolean());
            Assert.Equal(1.00f, sharp.GetProperty("amount").GetSingle(), 4);
            Assert.Equal(2.00f, sharp.GetProperty("radius").GetSingle(), 4);
            Assert.Equal(0.05f, sharp.GetProperty("threshold").GetSingle(), 4);

            JsonElement noise = root.GetProperty("noise");
            Assert.True(noise.GetProperty("enabled").GetBoolean());
            Assert.True(noise.GetProperty("profiled").GetBoolean());
            Assert.Equal(2.25f, noise.GetProperty("strength").GetSingle(), 4);

            var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
            Assert.NotNull(back);
            Assert.Equal(50f, back!.Edit.Texture, 3);
            Assert.Equal(-25f, back.Edit.Clarity, 3);
            Assert.Equal(80f, back.Edit.Structure, 3);
            Assert.Equal(40f, back.Edit.Defringe, 3);
            Assert.Equal(100f, back.Edit.GreyCardSharpenAmount, 3);
            Assert.Equal(2f, back.Edit.GreyCardSharpenRadius, 3);
            Assert.Equal(5f, back.Edit.GreyCardSharpenThreshold, 3);
            Assert.True(back.Edit.GreyCardCaptureSharpenEnabled);
            Assert.True(back.Edit.GreyCardCaptureSharpenAutoRadius);
            Assert.Equal(10, back.Edit.GreyCardCaptureSharpenIterations);
            Assert.True(back.Edit.GreyCardCaptureSharpenAutoThreshold);
            Assert.True(back.Edit.GreyCardNoiseEnabled);
            Assert.Equal(2.25f, back.Edit.GreyCardNoiseStrength, 3);
            // The Fujify-only values are not carried by the GreyCard JSON.
            Assert.Equal(0f, back.Edit.Sharpness, 3);
            Assert.Equal(0f, back.Edit.NoiseReduction, 3);
        }

        [Fact]
        public void DetailControlsAreMonotonic()
        {
            float[] samples = { 0f, 25f, 50f, 75f, 100f };
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { Texture = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("detail").GetProperty("texture").GetSingle();
            });
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { Clarity = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("detail").GetProperty("clarity").GetSingle();
            });
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { Structure = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("detail").GetProperty("structure").GetSingle();
            });
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { Defringe = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("lens")
                    .GetProperty("defringe_purple_amount").GetSingle();
            });
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { GreyCardSharpenAmount = v * 2f };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("output_sharpen")
                    .GetProperty("amount").GetSingle();
            });
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { GreyCardSharpenRadius = 0.5f + v / 40f };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("output_sharpen")
                    .GetProperty("radius").GetSingle();
            });
            AssertMonotonic(new[] { 1f, 2f, 5f, 8f, 10f }, v =>
            {
                var e = new RawEditParameters { GreyCardSharpenThreshold = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("output_sharpen")
                    .GetProperty("threshold").GetSingle();
            });
            AssertMonotonic(new[] { 0.5f, 1f, 1.5f, 2f, 3f }, v =>
            {
                var e = new RawEditParameters
                {
                    GreyCardNoiseEnabled = true,
                    GreyCardNoiseStrength = v
                };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("noise")
                    .GetProperty("strength").GetSingle();
            });
        }

        [Fact]
        public void GreyCardDetailDefaultsReproduceTheEarlierJson()
        {
            string json = GreyCardEditMapper.ToJson(new RawEditParameters());
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            JsonElement sharp = root.GetProperty("output_sharpen");
            Assert.False(sharp.GetProperty("enabled").GetBoolean());
            Assert.Equal(0f, sharp.GetProperty("amount").GetSingle(), 4);
            Assert.Equal(1f, sharp.GetProperty("radius").GetSingle(), 4);
            Assert.Equal(0f, sharp.GetProperty("threshold").GetSingle(), 4);

            JsonElement noise = root.GetProperty("noise");
            Assert.False(noise.GetProperty("enabled").GetBoolean());
            Assert.False(noise.GetProperty("profiled").GetBoolean());
            Assert.Equal(0.1f, noise.GetProperty("strength").GetSingle(), 4);
            Assert.False(root.TryGetProperty("grain", out _));

            // The old detail fields at their engine defaults write the same JSON.
            var legacyDefaults = new RawEditParameters
            {
                Sharpness = 0f,
                SharpenRadius = 1f,
                SharpenMasking = 0f,
                NoiseReduction = 0f,
                Grain = EffectStrength.Off,
                GrainAmount = 0f,
                GrainSizeNumeric = 25f,
                GrainRoughness = 50f
            };
            Assert.Equal(json, GreyCardEditMapper.ToJson(legacyDefaults));
        }

        [Fact]
        public void FujifyDetailFieldsAreNotSentToGreyCard()
        {
            string baseline = GreyCardEditMapper.ToJson(new RawEditParameters());
            var edit = new RawEditParameters
            {
                Sharpness = 80f,
                SharpenRadius = 2.5f,
                SharpenMasking = 60f,
                NoiseReduction = 70f,
                Grain = EffectStrength.Strong,
                GrainAmount = 80f,
                GrainSizeNumeric = 70f,
                GrainRoughness = 90f
            };
            Assert.Equal(baseline, GreyCardEditMapper.ToJson(edit));
        }

        [Fact]
        public void OutputSharpenBoundariesAndJsonShape()
        {
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenAmount = 200f })))
            {
                JsonElement sharp = doc.RootElement.GetProperty("output_sharpen");
                Assert.True(sharp.GetProperty("enabled").GetBoolean());
                Assert.Equal(2f, sharp.GetProperty("amount").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenAmount = -10f })))
            {
                JsonElement sharp = doc.RootElement.GetProperty("output_sharpen");
                Assert.False(sharp.GetProperty("enabled").GetBoolean());
                Assert.Equal(0f, sharp.GetProperty("amount").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenRadius = 0.1f })))
            {
                Assert.Equal(0.5f,
                    doc.RootElement.GetProperty("output_sharpen")
                        .GetProperty("radius").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenRadius = 9f })))
            {
                Assert.Equal(3f,
                    doc.RootElement.GetProperty("output_sharpen")
                        .GetProperty("radius").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenThreshold = -5f })))
            {
                Assert.Equal(0f,
                    doc.RootElement.GetProperty("output_sharpen")
                        .GetProperty("threshold").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenThreshold = 5f })))
            {
                Assert.Equal(0.05f,
                    doc.RootElement.GetProperty("output_sharpen")
                        .GetProperty("threshold").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardSharpenThreshold = 50f })))
            {
                Assert.Equal(0.1f,
                    doc.RootElement.GetProperty("output_sharpen")
                        .GetProperty("threshold").GetSingle(), 4);
            }
        }

        [Fact]
        public void NoiseBoundariesAndJsonShape()
        {
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    GreyCardNoiseEnabled = true,
                    GreyCardNoiseStrength = 0.1f
                })))
            {
                JsonElement noise = doc.RootElement.GetProperty("noise");
                Assert.True(noise.GetProperty("enabled").GetBoolean());
                Assert.True(noise.GetProperty("profiled").GetBoolean());
                Assert.Equal(0.5f, noise.GetProperty("strength").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    GreyCardNoiseEnabled = true,
                    GreyCardNoiseStrength = 9f
                })))
            {
                Assert.Equal(3f,
                    doc.RootElement.GetProperty("noise")
                        .GetProperty("strength").GetSingle(), 4);
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters { GreyCardNoiseStrength = 3f })))
            {
                JsonElement noise = doc.RootElement.GetProperty("noise");
                Assert.False(noise.GetProperty("enabled").GetBoolean());
                Assert.Equal(0.1f, noise.GetProperty("strength").GetSingle(), 4);
            }
        }

        [Fact]
        public void GrainBoundariesAndKind()
        {
            foreach (float amount in new[] { -1f, 0f })
            {
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                    new RawEditParameters { GreyCardGrainAmount = amount }));
                Assert.False(doc.RootElement.TryGetProperty("grain", out _));
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    GreyCardGrainAmount = 3f,
                    GreyCardGrainSize = 0.1f,
                    GreyCardGrainRoughness = -1f,
                    GreyCardGrainKind = GrainKind.Cubic
                })))
            {
                JsonElement grain = doc.RootElement.GetProperty("grain");
                Assert.True(grain.GetProperty("enabled").GetBoolean());
                Assert.Equal(2f, grain.GetProperty("amount").GetSingle(), 4);
                Assert.Equal(0.5f, grain.GetProperty("size").GetSingle(), 4);
                Assert.Equal(0f, grain.GetProperty("roughness").GetSingle(), 4);
                Assert.Equal("cubic", grain.GetProperty("kind").GetString());
            }
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(
                new RawEditParameters
                {
                    GreyCardGrainAmount = 1f,
                    GreyCardGrainSize = 9f,
                    GreyCardGrainRoughness = 2f,
                    GreyCardGrainKind = GrainKind.Tabular
                })))
            {
                JsonElement grain = doc.RootElement.GetProperty("grain");
                Assert.Equal(2f, grain.GetProperty("size").GetSingle(), 4);
                Assert.Equal(1f, grain.GetProperty("roughness").GetSingle(), 4);
                Assert.Equal("tabular", grain.GetProperty("kind").GetString());
            }
        }

        [Fact]
        public void ToneAndColorControlsAreMonotonic()
        {
            float[] samples = { -100f, -50f, 0f, 50f, 100f };
            AssertMonotonic(samples, v =>
            {
                var e = new RawEditParameters { Contrast = v };
                return ToneField(e, "contrast");
            });
            foreach (string field in new[] { "highlights", "shadows", "whites", "blacks" })
            {
                AssertMonotonic(samples, v =>
                {
                    var e = new RawEditParameters();
                    SetTone(e, field, v);
                    return ToneField(e, field);
                });
            }
            AssertMonotonic(samples, v =>
                ColorField(new RawEditParameters { Saturation = v }, "saturation"));
            AssertMonotonic(samples, v =>
                ColorField(new RawEditParameters { Vibrance = v }, "vibrance"));

            foreach (string array in new[] { "hue", "saturation", "luminance" })
            {
                AssertMonotonic(samples, v =>
                {
                    var e = new RawEditParameters();
                    e.ColorMixer.SetBand(0, array switch
                    {
                        "hue" => new HslBandAdjustment(v, 0f, 0f),
                        "saturation" => new HslBandAdjustment(0f, v, 0f),
                        _ => new HslBandAdjustment(0f, 0f, v)
                    });
                    using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                    return doc.RootElement.GetProperty("mixer")
                        .GetProperty(array).EnumerateArray().First().GetSingle();
                });
            }
        }

        private static float ToneField(RawEditParameters edit, string name)
        {
            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            return doc.RootElement.GetProperty("light").GetProperty("tone")
                .GetProperty(name).GetSingle();
        }

        private static float ColorField(RawEditParameters edit, string name)
        {
            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            return doc.RootElement.GetProperty("color").GetProperty(name).GetSingle();
        }

        private static void SetTone(RawEditParameters edit, string name, float value)
        {
            switch (name)
            {
                case "highlights": edit.Highlights = value; break;
                case "shadows": edit.Shadows = value; break;
                case "whites": edit.Whites = value; break;
                case "blacks": edit.Blacks = value; break;
            }
        }

        private static void AssertMonotonic(float[] samples, Func<float, float> mapped)
        {
            float previous = mapped(samples[0]);
            for (int i = 1; i < samples.Length; i++)
            {
                float current = mapped(samples[i]);
                Assert.True(current > previous,
                    $"mapping is not strictly increasing at {samples[i]}: {previous} -> {current}");
                previous = current;
            }
        }

        [Fact]
        public void PostLutUnitsAndRoundTrip()
        {
            var edit = new RawEditParameters
            {
                Vignette = -50f,
                VignetteMidpoint = 50f,
                VignetteFeather = 50f,
                VignetteRoundness = 25f,
                GrainAmount = 50f,
                GrainSizeNumeric = 50f,
                GrainRoughness = 75f,
                GreyCardGrainAmount = 1f,
                GreyCardGrainSize = 1.2f,
                GreyCardGrainRoughness = 0.75f,
                GreyCardGrainKind = GrainKind.Tabular
            };
            edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.25f), new(1f, 1f)];
            edit.ParametricCurve.Highlights = 20f;
            edit.ParametricCurve.ShadowSplit = 20f;
            edit.ParametricCurve.MidtoneSplit = 50f;
            edit.ParametricCurve.HighlightSplit = 80f;

            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement root = doc.RootElement;

            JsonElement curves = root.GetProperty("curves");
            Assert.Equal(0.20f, curves.GetProperty("parametric").GetProperty("highlights").GetSingle(), 4);
            var splits = curves.GetProperty("parametric").GetProperty("splits");
            Assert.Equal(0.20f, splits[0].GetSingle(), 4);
            Assert.Equal(0.50f, splits[1].GetSingle(), 4);
            Assert.Equal(0.80f, splits[2].GetSingle(), 4);
            var rgb = curves.GetProperty("rgb");
            Assert.Equal(3, rgb.GetArrayLength());
            Assert.Equal(0.25f, rgb[1][1].GetSingle(), 4);

            JsonElement vig = root.GetProperty("vignette");
            Assert.True(vig.GetProperty("enabled").GetBoolean());
            Assert.Equal(-1f, vig.GetProperty("amount").GetSingle(), 4);
            Assert.Equal(0.625f / 1.41421356f, vig.GetProperty("midpoint").GetSingle(), 4);
            Assert.Equal(0.60f / 1.41421356f, vig.GetProperty("feather").GetSingle(), 4);
            Assert.Equal(0.25f, vig.GetProperty("roundness").GetSingle(), 4);
            Assert.Equal("display", vig.GetProperty("place").GetString());

            JsonElement grain = root.GetProperty("grain");
            Assert.True(grain.GetProperty("enabled").GetBoolean());
            Assert.Equal(1.00f, grain.GetProperty("amount").GetSingle(), 4);
            Assert.Equal(1.20f, grain.GetProperty("size").GetSingle(), 4);
            Assert.Equal(0.75f, grain.GetProperty("roughness").GetSingle(), 4);
            Assert.Equal("tabular", grain.GetProperty("kind").GetString());

            var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
            Assert.NotNull(back);
            var e = back!.Edit;
            Assert.Equal(0.25f, e.CurveRgb[1].Y, 4);
            Assert.Equal(20f, e.ParametricCurve.Highlights, 3);
            Assert.Equal(20f, e.ParametricCurve.ShadowSplit, 3);
            Assert.Equal(80f, e.ParametricCurve.HighlightSplit, 3);
            Assert.Equal(-50f, e.Vignette, 3);
            Assert.Equal(50f, e.VignetteMidpoint, 3);
            Assert.Equal(50f, e.VignetteFeather, 3);
            Assert.Equal(25f, e.VignetteRoundness, 3);
            Assert.Equal(1f, e.GreyCardGrainAmount, 3);
            Assert.Equal(1.2f, e.GreyCardGrainSize, 3);
            Assert.Equal(0.75f, e.GreyCardGrainRoughness, 3);
            Assert.Equal(GrainKind.Tabular, e.GreyCardGrainKind);
            // The Fujify grain fields are not carried by the GreyCard JSON.
            Assert.Equal(0f, e.GrainAmount, 3);
        }

        [Fact]
        public void PostLutControlsAreMonotonic()
        {
            float[] negative = { -100f, -75f, -50f, -25f, -10f };
            AssertMonotonic(negative, v => VignetteField(v, "amount"));
            float[] positive = { 10f, 25f, 50f, 75f, 100f };
            AssertMonotonic(positive, v => VignetteField(v, "amount"));

            float[] grain = { 0.25f, 0.5f, 1f, 1.5f, 2f };
            AssertMonotonic(grain, v =>
            {
                var e = new RawEditParameters { GreyCardGrainAmount = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("grain").GetProperty("amount").GetSingle();
            });
            AssertMonotonic(new[] { 0.5f, 0.75f, 1f, 1.5f, 2f }, v =>
            {
                var e = new RawEditParameters { GreyCardGrainAmount = 1f, GreyCardGrainSize = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("grain").GetProperty("size").GetSingle();
            });
            AssertMonotonic(new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }, v =>
            {
                var e = new RawEditParameters { GreyCardGrainAmount = 1f, GreyCardGrainRoughness = v };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("grain").GetProperty("roughness").GetSingle();
            });

            float[] curves = { -100f, -50f, 0f, 50f, 100f };
            AssertMonotonic(curves, v =>
            {
                var e = new RawEditParameters();
                e.CurveRgb = [new(0f, 0f), new(0.5f, 0.45f), new(1f, 1f)];
                e.ParametricCurve.Highlights = v;
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("curves").GetProperty("parametric")
                    .GetProperty("highlights").GetSingle();
            });
        }

        private static float VignetteField(float amount, string name)
        {
            var e = new RawEditParameters { Vignette = amount };
            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
            return doc.RootElement.GetProperty("vignette").GetProperty(name).GetSingle();
        }

        [Fact]
        public void GeometryKeystoneUnitsAndRoundTrip()
        {
            // A 3:2 landscape frame after a quarter turn: the plane is
            // portrait, so the vertical tilt is converted for 2:3.
            float frameAspect = 1.5f;
            float planeAspect = 1f / frameAspect;
            var edit = new RawEditParameters
            {
                StraightenAngleDeg = 5f,
                PerspectiveVertical = 50f,
                PerspectiveHorizontal = -40f,
                Rotation90Steps = 1,
                FlipHorizontal = true,
                CropLeft = 0.1f,
                CropTop = 0.2f,
                CropWidth = 0.5f,
                CropHeight = 0.4f
            };
            var (gv, gh) = GreyCardEditMapper.PerspectiveTilt(50f, -40f, planeAspect);

            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit, 0f, frameAspect));
            JsonElement geometry = doc.RootElement.GetProperty("geometry");
            Assert.Equal(-5f, geometry.GetProperty("angle").GetSingle(), 4);
            Assert.Equal(gv, geometry.GetProperty("vertical").GetSingle(), 4);
            Assert.Equal(gh, geometry.GetProperty("horizontal").GetSingle(), 4);
            Assert.Equal(1, geometry.GetProperty("turns").GetInt32());
            Assert.True(geometry.GetProperty("flip").GetBoolean());
            JsonElement crop = geometry.GetProperty("crop");
            Assert.Equal(0.1f, crop.GetProperty("x").GetSingle(), 4);
            Assert.Equal(0.4f, crop.GetProperty("h").GetSingle(), 4);

            var back = GreyCardEditMapper.FromJson(
                GreyCardEditMapper.ToJson(edit, 0f, frameAspect), frameAspect);
            Assert.NotNull(back);
            Assert.Equal(5f, back!.Edit.StraightenAngleDeg, 2);
            Assert.Equal(50f, back.Edit.PerspectiveVertical, 1);
            Assert.Equal(-40f, back.Edit.PerspectiveHorizontal, 1);
            Assert.Equal(1, back.Edit.Rotation90Steps);
            Assert.True(back.Edit.FlipHorizontal);
        }

        [Fact]
        public void RotateThenFlipPixelsMatchTheGreyCardGeometry()
        {
            const int sourceWidth = 3;
            const int sourceHeight = 2;
            var pixels = new float[sourceWidth * sourceHeight * 3];
            for (int i = 0; i < sourceWidth * sourceHeight; i++)
            {
                pixels[i * 3] = i;
                pixels[i * 3 + 1] = i + 10;
                pixels[i * 3 + 2] = i + 20;
            }
            var source = new DecodedLinearRaw(
                pixels, sourceWidth, sourceHeight,
                new[] { 1f, 1f, 1f },
                new[] { 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f },
                0f, 1, false);

            for (int steps = 0; steps < 4; steps++)
            foreach (bool flipHorizontal in new[] { false, true })
            foreach (bool flipVertical in new[] { false, true })
            {
                var edit = new RawEditParameters
                {
                    Rotation90Steps = steps,
                    FlipHorizontal = flipHorizontal,
                    FlipVertical = flipVertical
                };
                DecodedLinearRaw intended = ImageGeometryTransform.ApplyTransform(
                    source, edit, applyCrop: false, applyStraighten: false);

                using var doc = JsonDocument.Parse(
                    GreyCardEditMapper.ToJson(edit, frameAspect: 1.5f));
                JsonElement geometry = doc.RootElement.GetProperty("geometry");
                int turns = geometry.GetProperty("turns").GetInt32();
                bool flip = geometry.GetProperty("flip").GetBoolean();
                float[] native = MapThroughGreyCardGeometry(
                    source, turns, flip);

                Assert.Equal(intended.Width, turns % 2 == 1 ? sourceHeight : sourceWidth);
                Assert.Equal(intended.Height, turns % 2 == 1 ? sourceWidth : sourceHeight);
                Assert.True(
                    intended.Pixels.AsSpan().SequenceEqual(native),
                    $"steps {steps}, flipH {flipHorizontal}, flipV {flipVertical}");
            }
        }

        /// <summary>The vendored Geometry::to_source with no straighten or
        /// keystone, sampled at plane pixel centres.</summary>
        private static float[] MapThroughGreyCardGeometry(
            DecodedLinearRaw source, int turns, bool flip)
        {
            int w = source.Width;
            int h = source.Height;
            int planeWidth = turns % 2 == 1 ? h : w;
            int planeHeight = turns % 2 == 1 ? w : h;
            double[,] q = turns switch
            {
                1 => new double[,] { { 0, -1 }, { 1, 0 } },
                2 => new double[,] { { -1, 0 }, { 0, -1 } },
                3 => new double[,] { { 0, 1 }, { -1, 0 } },
                _ => new double[,] { { 1, 0 }, { 0, 1 } },
            };
            var mapped = new float[planeWidth * planeHeight * 3];
            for (int y = 0; y < planeHeight; y++)
            {
                for (int x = 0; x < planeWidth; x++)
                {
                    double dx = x + 0.5 - planeWidth / 2.0;
                    double dy = y + 0.5 - planeHeight / 2.0;
                    double mx = q[0, 0] * dx + q[0, 1] * dy;
                    double my = q[1, 0] * dx + q[1, 1] * dy;
                    double sx = w / 2.0 + (flip ? -mx : mx);
                    double sy = h / 2.0 + my;
                    int ix = Math.Clamp((int)Math.Floor(sx), 0, w - 1);
                    int iy = Math.Clamp((int)Math.Floor(sy), 0, h - 1);
                    int from = (iy * w + ix) * 3;
                    int to = (y * planeWidth + x) * 3;
                    mapped[to] = source.Pixels[from];
                    mapped[to + 1] = source.Pixels[from + 1];
                    mapped[to + 2] = source.Pixels[from + 2];
                }
            }
            return mapped;
        }

        [Theory]
        [InlineData(50f, 0f, 1.5f)]
        [InlineData(0f, 50f, 1.5f)]
        [InlineData(-30f, -40f, 1.5f)]
        [InlineData(70f, 30f, 4f / 3f)]
        [InlineData(40f, -60f, 2f / 3f)]
        [InlineData(100f, 0f, 1.5f)]
        [InlineData(0f, 100f, 1.5f)]
        [InlineData(100f, 100f, 1.5f)]
        [InlineData(-100f, 100f, 1.5f)]
        [InlineData(100f, -100f, 1.5f)]
        public void PerspectiveTiltMatchesFujifyHomographyRow(float v, float h, float aspect)
        {
            var edit = new RawEditParameters
            {
                PerspectiveVertical = v,
                PerspectiveHorizontal = h
            };
            double[] homography = PerspectiveSolver.BuildManualHomography(edit);
            double pw = aspect >= 1f ? aspect : 1f;
            double ph = aspect >= 1f ? 1f : 1f / aspect;
            double halfLong = Math.Max(pw, ph) / 2.0;

            var (gv, gh) = GreyCardEditMapper.PerspectiveTilt(v, h, aspect);
            double kx = Math.Tan(gh * Math.PI / 180.0) * halfLong / (pw / 2.0);
            double ky = -Math.Tan(gv * Math.PI / 180.0) * halfLong / (ph / 2.0);

            // Fujify recoordinates the homography about its centre and
            // scales it to unit centre scale; the mapper folds that
            // centre-scale normalisation into the tilt, so the row now
            // agrees to the float's precision, not to a tenth.
            double expectedX = homography[6] / homography[8];
            double expectedY = homography[7] / homography[8];
            Assert.True(Math.Abs(kx - expectedX) < 2e-5,
                $"v {v} h {h} aspect {aspect}: x {kx} vs {expectedX}");
            Assert.True(Math.Abs(ky - expectedY) < 2e-5,
                $"v {v} h {h} aspect {aspect}: y {ky} vs {expectedY}");
        }

        [Theory]
        [InlineData(100f, 0f, 1.5f)]
        [InlineData(0f, -100f, 1.5f)]
        [InlineData(100f, 100f, 1.5f)]
        [InlineData(-80f, 45f, 4f / 3f)]
        [InlineData(25f, -70f, 2f / 3f)]
        public void PerspectiveTiltRoundTripsThroughTheSliders(
            float v, float h, float aspect)
        {
            var (gv, gh) = GreyCardEditMapper.PerspectiveTilt(v, h, aspect);
            var (backV, backH) = GreyCardEditMapper.PerspectiveSliders(gv, gh, aspect);
            Assert.Equal(v, backV, 2);
            Assert.Equal(h, backH, 2);
        }

        [Fact]
        public void GeometryControlsAreMonotonic()
        {
            float[] angles = { -45f, -20f, 0f, 20f, 45f };
            AssertMonotonic(angles, v =>
            {
                var e = new RawEditParameters { StraightenAngleDeg = v };
                return -GeometryField(e, "angle");
            });

            float[] sliders = { -100f, -50f, -25f, 25f, 50f, 100f };
            AssertMonotonic(sliders, v =>
            {
                var e = new RawEditParameters { PerspectiveVertical = v };
                return GeometryField(e, "vertical");
            });
            AssertMonotonic(sliders, v =>
            {
                var e = new RawEditParameters { PerspectiveHorizontal = v };
                return -GeometryField(e, "horizontal");
            });
        }

        [Fact]
        public void GeometrySymmetriesShareOneCanonicalEdit()
        {
            var a = new RawEditParameters
            {
                Rotation90Steps = 2,
                FlipHorizontal = true,
                FlipVertical = false,
                CropLeft = 0.1f,
                CropTop = 0.1f,
                CropWidth = 0.4f,
                CropHeight = 0.3f,
                StraightenAngleDeg = 4f,
                PerspectiveVertical = 25f,
                PerspectiveHorizontal = -15f
            };
            var b = new RawEditParameters
            {
                Rotation90Steps = 0,
                FlipHorizontal = false,
                FlipVertical = true,
                CropLeft = 0.1f,
                CropTop = 0.1f,
                CropWidth = 0.4f,
                CropHeight = 0.3f,
                StraightenAngleDeg = 4f,
                PerspectiveVertical = 25f,
                PerspectiveHorizontal = -15f
            };
            Assert.Equal(GreyCardEditMapper.ToJson(a), GreyCardEditMapper.ToJson(b));
        }

        private static float GeometryField(RawEditParameters edit, string name)
        {
            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            return doc.RootElement.GetProperty("geometry").GetProperty(name).GetSingle();
        }

        [Fact]
        public void SceneControlUnitsAndRoundTrip()
        {
            var edit = new RawEditParameters
            {
                Dehaze = 40f,
                ConvertToGrayscale = true,
                ColorGrading =
                {
                    Shadows = new GradingWheel(0f, 50f, 0f),
                    Midtones = new GradingWheel(90f, 25f, 0f),
                    Highlights = new GradingWheel(210f, 75f, 0f),
                    Balance = 50f
                }
            };
            edit.GrayscaleMix.Red = 50f;
            edit.GrayscaleMix.Blue = -40f;

            using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
            JsonElement root = doc.RootElement;

            Assert.Equal(0.40f, root.GetProperty("detail").GetProperty("dehaze").GetSingle(), 4);

            JsonElement bw = root.GetProperty("bw");
            Assert.True(bw.GetProperty("enabled").GetBoolean());
            JsonElement weights = bw.GetProperty("weights");
            Assert.Equal(8, weights.GetArrayLength());
            Assert.Equal(0.50f, weights[0].GetSingle(), 4);
            Assert.Equal(-0.40f, weights[5].GetSingle(), 4);
            Assert.Equal(1f, bw.GetProperty("strength").GetSingle(), 4);

            JsonElement grading = root.GetProperty("grading");
            Assert.True(grading.GetProperty("enabled").GetBoolean());
            Assert.Equal(GreyCardEditMapper.SrgbHueToOklabDegrees(0f),
                grading.GetProperty("shadows").GetProperty("hue").GetSingle(), 3);
            Assert.True(grading.GetProperty("shadows").GetProperty("hue").GetSingle() is > 20f and < 40f,
                "sRGB red should sit near Oklab's 29 degrees");
            Assert.Equal(0.5f * GreyCardEditMapper.GradingSaturationScale,
                grading.GetProperty("shadows").GetProperty("saturation").GetSingle(), 4);
            Assert.Equal(0.50f, grading.GetProperty("balance").GetSingle(), 4);

            var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
            Assert.NotNull(back);
            var e = back!.Edit;
            Assert.Equal(40f, e.Dehaze, 3);
            Assert.True(e.ConvertToGrayscale);
            Assert.Equal(50f, e.GrayscaleMix.Red, 2);
            Assert.Equal(-40f, e.GrayscaleMix.Blue, 2);
            Assert.Equal(0f, e.ColorGrading.Shadows.Hue, 1);
            Assert.Equal(50f, e.ColorGrading.Shadows.Saturation, 1);
            Assert.Equal(90f, e.ColorGrading.Midtones.Hue, 1);
            Assert.Equal(210f, e.ColorGrading.Highlights.Hue, 1);
            Assert.Equal(50f, e.ColorGrading.Balance, 1);
        }

        [Fact]
        public void SceneControlsAreMonotonic()
        {
            float[] signed = { -100f, -50f, 0f, 50f, 100f };
            AssertMonotonic(signed, v =>
            {
                using var doc = JsonDocument.Parse(
                    GreyCardEditMapper.ToJson(new RawEditParameters { Dehaze = v }));
                return doc.RootElement.GetProperty("detail").GetProperty("dehaze").GetSingle();
            });

            float[] amounts = { 0f, 25f, 50f, 75f, 100f };
            AssertMonotonic(amounts, v =>
            {
                var e = new RawEditParameters { ConvertToGrayscale = true };
                e.GrayscaleMix.Red = v;
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("bw").GetProperty("weights")[0].GetSingle();
            });
            AssertMonotonic(amounts, v =>
            {
                var e = new RawEditParameters();
                e.ColorGrading.Shadows = new GradingWheel(30f, 10f + v * 0.9f, 0f);
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("grading")
                    .GetProperty("shadows").GetProperty("saturation").GetSingle();
            });
            AssertMonotonic(signed, v =>
            {
                var e = new RawEditParameters();
                e.ColorGrading.Shadows = new GradingWheel(30f, 50f, 0f);
                e.ColorGrading.Balance = v;
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(e));
                return doc.RootElement.GetProperty("grading").GetProperty("balance").GetSingle();
            });
        }

        [Fact]
        public void AcrosFilterUnitsAndRoundTrip()
        {
            var cases = new[]
            {
                (MonoColorFilter.Red, 1, 1.50f, 0.80f, 0.40f),
                (MonoColorFilter.Yellow, 2, 1.20f, 1.10f, 0.50f),
                (MonoColorFilter.Green, 3, 0.70f, 1.25f, 0.70f)
            };
            foreach (var (filter, code, r, g, b) in cases)
            {
                var edit = new RawEditParameters
                {
                    FilmProfile = FilmProfileId.Acros,
                    MonoFilter = filter
                };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
                JsonElement film = doc.RootElement.GetProperty("fujifilm");
                Assert.Equal(code, film.GetProperty("mono_filter").GetInt32());

                var gains = GreyCardEditMapper.AcrosFilterGains(filter);
                Assert.Equal(r, gains.R, 4);
                Assert.Equal(g, gains.G, 4);
                Assert.Equal(b, gains.B, 4);
                Assert.Equal(filter, GreyCardEditMapper.MonoFilterFromCode(code));

                var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
                Assert.NotNull(back);
                Assert.Equal(FilmProfileId.Acros, back!.Edit.FilmProfile);
                Assert.Equal(filter, back.Edit.MonoFilter);
            }
        }

        [Fact]
        public void AcrosFilterIsAbsentWithoutAcrosOrAFilter()
        {
            // No filter chosen: the field is absent, so an ACROS edit's
            // JSON is byte-identical to the one before the filter existed.
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(new RawEditParameters
                   {
                       FilmProfile = FilmProfileId.Acros,
                       MonoFilter = MonoColorFilter.None
                   })))
            {
                JsonElement film = doc.RootElement.GetProperty("fujifilm");
                Assert.False(film.TryGetProperty("mono_filter", out _));
                Assert.Equal(4, film.EnumerateObject().Count());
            }

            // Any other profile ignores the filter, as Fujify does.
            foreach (FilmProfileId profile in new[]
                     {
                         FilmProfileId.Neutral, FilmProfileId.Provia,
                         FilmProfileId.Velvia, FilmProfileId.FLog2Flat
                     })
            {
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(new RawEditParameters
                {
                    FilmProfile = profile,
                    MonoFilter = MonoColorFilter.Red
                }));
                Assert.False(doc.RootElement.GetProperty("fujifilm")
                    .TryGetProperty("mono_filter", out _));
            }
        }

        [Fact]
        public void ColorChromeUnitsAndRoundTrip()
        {
            var cases = new[]
            {
                (EffectStrength.Weak, EffectStrength.Weak,
                    0.5f * GreyCardEditMapper.ColorChromeScale, 0.5f),
                (EffectStrength.Strong, EffectStrength.Strong,
                    GreyCardEditMapper.ColorChromeScale, 1f),
                (EffectStrength.Strong, EffectStrength.Off,
                    GreyCardEditMapper.ColorChromeScale, 0f),
                (EffectStrength.Off, EffectStrength.Weak, 0f, 0.5f)
            };
            foreach (var (chrome, blue, expectedChrome, expectedBlue) in cases)
            {
                var edit = new RawEditParameters
                {
                    ColorChrome = chrome,
                    ColorChromeBlue = blue
                };
                using var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit));
                JsonElement block = doc.RootElement.GetProperty("fujifilm")
                    .GetProperty("color_chrome");
                Assert.Equal(expectedChrome, block.GetProperty("strength").GetSingle(), 5);
                Assert.Equal(expectedBlue, block.GetProperty("fx_blue").GetSingle(), 5);

                var back = GreyCardEditMapper.FromJson(GreyCardEditMapper.ToJson(edit));
                Assert.NotNull(back);
                Assert.Equal(chrome, back!.Edit.ColorChrome);
                Assert.Equal(blue, back.Edit.ColorChromeBlue);
            }

            // Both off: no block, so the fujifilm JSON is unchanged.
            using var offDoc = JsonDocument.Parse(GreyCardEditMapper.ToJson(new RawEditParameters()));
            JsonElement film = offDoc.RootElement.GetProperty("fujifilm");
            Assert.False(film.TryGetProperty("color_chrome", out _));
            Assert.Equal(4, film.EnumerateObject().Count());
        }

        [Fact]
        public async System.Threading.Tasks.Task JsonIsAcceptedByGreyCardItself()
        {
            if (!TestRequirements.Native(_output, "GreyCard", GreyCardNative.IsAvailable, GreyCardNative.LoadError)) return;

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
                StraightenAngleDeg = 3f,
                PerspectiveVertical = 20f,
                PerspectiveHorizontal = -10f,
                FilmProfile = FilmProfileId.Eterna,
                Contrast = 25f,
                Highlights = -30f,
                Shadows = 20f,
                Whites = 10f,
                Blacks = -15f,
                Saturation = 12f,
                Vibrance = -8f,
                Dehaze = 25f,
                ConvertToGrayscale = true,
                Vignette = -30f,
                GrainAmount = 40f,
                GrainSizeNumeric = 60f,
                GrainRoughness = 70f,
                GreyCardGrainAmount = 0.8f,
                GreyCardGrainSize = 1.4f,
                GreyCardGrainRoughness = 0.7f,
                GreyCardGrainKind = GrainKind.Tabular,
                GreyCardSharpenAmount = 120f,
                GreyCardSharpenRadius = 2f,
                GreyCardSharpenThreshold = 4f,
                GreyCardNoiseEnabled = true,
                GreyCardNoiseStrength = 2f,
                Film = NonNeutralFilm()
            };
            edit.GrayscaleMix.Red = 30f;
            edit.ColorGrading.Shadows = new GradingWheel(35f, 40f, 0f);
            edit.ColorGrading.Balance = -20f;
            edit.CurveRgb = [new(0f, 0f), new(0.5f, 0.4f), new(1f, 1f)];
            edit.ParametricCurve.Shadows = 15f;
            edit.ColorMixer.SetBand(0, new HslBandAdjustment(10f, -5f, 15f));
            edit.ColorMixer.SetBand(5, new HslBandAdjustment(-20f, 30f, -10f));
            byte[] json = Encoding.UTF8.GetBytes(GreyCardEditMapper.ToJson(edit, 0.2f));
            byte[] error = new byte[1024];
            await using var engine = new GreyCardRenderEngine();
            int code = GreyCardNative.gc_edit_set_json(
                engine.HandleForTests, json, (UIntPtr)json.Length, error, (UIntPtr)error.Length);
            Assert.Equal(GreyCardNative.Ok, code);
        }

        [Fact]
        public void LensControlsMapChoicesUnitsAndRoundTrip()
        {
            var edit = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Auto,
                LensFixDistortion = true,
                LensFixChromaticAberration = false,
                LensFixVignetting = true,
                LensManualDistortion = 50f,
                LensManualCaRed = 20f,
                LensManualCaBlue = -40f,
                Defringe = 30f
            };
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(edit)))
            {
                JsonElement lens = doc.RootElement.GetProperty("lens");
                Assert.True(lens.GetProperty("enabled").GetBoolean());
                Assert.False(lens.TryGetProperty("chosen", out _));
                Assert.True(lens.GetProperty("distortion").GetBoolean());
                Assert.False(lens.GetProperty("chromatic_aberration").GetBoolean());
                Assert.True(lens.GetProperty("vignetting").GetBoolean());
                Assert.Equal(0.25f, lens.GetProperty("manual").GetSingle(), 5);
                Assert.Equal(0.002f, lens.GetProperty("ca_red").GetSingle(), 6);
                Assert.Equal(-0.004f, lens.GetProperty("ca_blue").GetSingle(), 6);
                Assert.True(lens.GetProperty("auto_scale").GetBoolean());
            }

            var manual = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensProfileMaker = "Lensfun",
                LensProfileModel = "Canon RF 85mm F2 MACRO IS STM"
            };
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(manual)))
            {
                JsonElement chosen = doc.RootElement.GetProperty("lens").GetProperty("chosen");
                Assert.Equal("Canon RF 85mm F2 MACRO IS STM", chosen.GetProperty("database").GetString());
            }

            var lcp = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensProfileMaker = "Adobe",
                LensLcpFile = "Canon RF 85mm.lcp"
            };
            string lcpJson = GreyCardEditMapper.ToJson(lcp);
            using (var doc = JsonDocument.Parse(lcpJson))
            {
                JsonElement chosen = doc.RootElement.GetProperty("lens").GetProperty("chosen");
                Assert.Equal("Canon RF 85mm.lcp", chosen.GetProperty("lcp").GetString());
            }
            var back = GreyCardEditMapper.FromJson(lcpJson);
            Assert.NotNull(back);
            Assert.Equal(LensCorrectionMode.Manual, back!.Edit.LensCorrectionMode);
            Assert.Equal("Canon RF 85mm.lcp", back.Edit.LensLcpFile);
            Assert.Equal(GreyCardEditMapper.ToJson(back.Edit), lcpJson);

            var off = new RawEditParameters { LensCorrectionMode = LensCorrectionMode.Off };
            using (var doc = JsonDocument.Parse(GreyCardEditMapper.ToJson(off)))
            {
                JsonElement lens = doc.RootElement.GetProperty("lens");
                Assert.False(lens.GetProperty("enabled").GetBoolean());
                Assert.False(lens.GetProperty("distortion").GetBoolean());
            }
        }

        [Fact]
        public void ManagedSchemaSnapshotMatchesTheCheckedInShape()
        {
            string snapshotPath = Path.Combine(AppContext.BaseDirectory, "GreyCardEditSchema.json");
            Assert.True(File.Exists(snapshotPath), $"the edit schema snapshot is missing at {snapshotPath}");
            string expected = File.ReadAllText(snapshotPath).Replace("\r\n", "\n").TrimEnd('\n');
            string actual = ComputeSchemaSnapshot().Replace("\r\n", "\n").TrimEnd('\n');
            Assert.Equal(expected, actual);
        }

        /// <summary>
        /// The emitted edit JSON as a path -> JSON-kind schema. Checked into
        /// GreyCardEditSchema.json so schema drift is caught without the
        /// native library; JsonIsAcceptedByGreyCardItself remains the real
        /// acceptance gate.
        /// </summary>
        internal static string ComputeSchemaSnapshot()
        {
            var schema = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (RawEditParameters sample in SchemaSamples())
            {
                string json = GreyCardEditMapper.ToJson(sample, 0.2f);
                using var doc = JsonDocument.Parse(json);
                WalkSchema(doc.RootElement, "", schema);
            }
            return JsonSerializer.Serialize(schema, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }

        private static void WalkSchema(
            JsonElement element, string path, SortedDictionary<string, string> schema)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        WalkSchema(property.Value,
                            path.Length == 0 ? property.Name : path + "." + property.Name, schema);
                    }
                    break;
                case JsonValueKind.Array:
                    schema[path] = "array";
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        WalkSchema(item, path + "[]", schema);
                    }
                    break;
                default:
                    schema[path] = element.ValueKind switch
                    {
                        JsonValueKind.String => "string",
                        JsonValueKind.Number => "number",
                        JsonValueKind.True or JsonValueKind.False => "boolean",
                        JsonValueKind.Null => "null",
                        _ => element.ValueKind.ToString().ToLowerInvariant()
                    };
                    break;
            }
        }

        private static IEnumerable<RawEditParameters> SchemaSamples()
        {
            var full = new RawEditParameters
            {
                ExposureEv = 0.4f,
                WhiteBalance = WhiteBalancePreset.Custom,
                TemperatureKelvin = 6100f,
                Tint = 4f,
                WbShiftRed = 2,
                WbShiftBlue = -1,
                Rotation90Steps = 1,
                FlipHorizontal = true,
                CropLeft = 0.2f,
                CropTop = 0.1f,
                CropWidth = 0.6f,
                CropHeight = 0.5f,
                StraightenAngleDeg = 3f,
                PerspectiveVertical = 20f,
                PerspectiveHorizontal = -10f,
                FilmProfile = FilmProfileId.Acros,
                MonoFilter = MonoColorFilter.Red,
                Contrast = 25f,
                Highlights = -30f,
                Shadows = 20f,
                Whites = 10f,
                Blacks = -15f,
                Saturation = 12f,
                Vibrance = -8f,
                Dehaze = 25f,
                ConvertToGrayscale = true,
                Vignette = -30f,
                VignetteFeather = 40f,
                GrainAmount = 40f,
                GrainSizeNumeric = 60f,
                GrainRoughness = 70f,
                GreyCardGrainAmount = 0.8f,
                GreyCardGrainSize = 1.4f,
                GreyCardGrainRoughness = 0.7f,
                GreyCardGrainKind = GrainKind.Tabular,
                GreyCardSharpenAmount = 120f,
                GreyCardSharpenRadius = 2f,
                GreyCardSharpenThreshold = 4f,
                GreyCardNoiseEnabled = true,
                GreyCardNoiseStrength = 2f,
                DynamicRange = DynamicRangeChoice.Dr400,
                ColorChrome = EffectStrength.Strong,
                ColorChromeBlue = EffectStrength.Weak,
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensProfileMaker = "Lensfun",
                LensProfileModel = "Canon RF 85mm F2 MACRO IS STM",
                HighlightDiffusion = 10f,
                Halation = 10f,
                BleachBypass = 10f,
                Fade = 10f,
                Film = new FilmEffectsSettings
                {
                    HalationAmount = 40f,
                    HalationThreshold = 60f,
                    HalationRadius = 55f,
                    HalationTint = 35f,
                    HalationCore = 40f,
                    DiffusionAmount = 30f,
                    DiffusionThreshold = 45f,
                    DiffusionRadius = 65f,
                    DiffusionRolloff = 70f,
                    DiffusionMidLift = 20f,
                    DiffusionReuseHalation = true,
                    WbAmount = 25f,
                    WbShadow = -20f,
                    WbHighlight = 15f
                },
                Flash = 20f,
                Bloom = 10f,
                SoftLight = 10f,
                Dispersion = 10f,
                AddedNoise = 10f,
                LowRes = 10f
            };
            full.GrayscaleMix.Red = 30f;
            full.ColorGrading.Shadows = new GradingWheel(35f, 40f, 0f);
            full.ColorGrading.Balance = -20f;
            full.CurveRgb = [new(0f, 0f), new(0.5f, 0.4f), new(1f, 1f)];
            full.ParametricCurve.Shadows = 15f;
            full.ColorMixer.SetBand(0, new HslBandAdjustment(10f, -5f, 15f));
            full.ColorMixer.SetBand(5, new HslBandAdjustment(-20f, 30f, -10f));
            full.Calibration.ShadowTint = 5f;
            full.Calibration.RedHue = 5f;
            full.Calibration.RedSaturation = 5f;
            full.Calibration.GreenHue = 5f;
            full.Calibration.GreenSaturation = 5f;
            full.Calibration.BlueHue = 5f;
            full.Calibration.BlueSaturation = 5f;
            full.PointColors.Add(new PointColorTarget { HueShift = 12f, SatShift = -8f });
            full.Spots.Add(new SpotAdjustment
            {
                Mode = SpotMode.Heal,
                Size = 0.02f,
                Feather = 35f,
                Opacity = 100f,
                Points = [new MaskStrokePoint(0.5f, 0.5f)]
            });
            full.RedEyes.Add(new RedEyeCorrection { CenterX = 0.4f, CenterY = 0.4f });
            yield return full;

            var lcp = new RawEditParameters
            {
                LensCorrectionMode = LensCorrectionMode.Manual,
                LensProfileMaker = "Adobe",
                LensLcpFile = "Canon RF 85mm.lcp",
                FilmProfile = FilmProfileId.Provia
            };
            yield return lcp;

            var defaults = new RawEditParameters();
            yield return defaults;
        }
    }
}
