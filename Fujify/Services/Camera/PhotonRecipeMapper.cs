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

// Recipe schema corresponds to Photon Camera's ColorRecipeParams and
// EffectParams (Apache-2.0, pinned v1.29.2.3 / commit 666fb29). This is an
// independent C# reimplementation against that schema; no upstream source
// code is copied. See docs/camera-photon/PORT_PLAN.md.

using System;
using System.Collections.Generic;
using Fujify.Services.PhotoEditor;

namespace Fujify.Services.Camera
{
    /// <summary>Photon ColorRecipeParams schema in Photon raw units.</summary>
    public sealed record PhotonRecipeValues
    {
        public float Exposure { get; set; }                  // -2..2 EV
        public float Contrast { get; set; } = 1f;            // 0.5..1.5
        public float Tonality { get; set; }                  // -1..1
        public float Saturation { get; set; } = 1f;          // 0..2
        public float Temperature { get; set; }               // -1..1
        public float Tint { get; set; }                      // -1..1
        public float Fade { get; set; }                      // 0..1
        public float Color { get; set; }                     // -1..1
        public float Highlights { get; set; }                // -1..1
        public float Shadows { get; set; }                   // -1..1
        public float FilmGrain { get; set; }                 // 0..1
        public float Vignette { get; set; }                  // -1..1
        public float Flash { get; set; }                     // 0..1
        public float BleachBypass { get; set; }              // 0..1
        public float Clarity { get; set; }                   // -1..1
        public float Sharpness { get; set; }                 // -1..1
        public float Bloom { get; set; }                     // 0..1
        public float SoftLight { get; set; }                 // 0..1
        public float Halation { get; set; }                  // legacy HDF slot, always 0 in current recipes
        public float RedHalation { get; set; }               // 0..1
        public float ChromaticAberration { get; set; }       // 0..1
        public float Noise { get; set; }                     // 0..1
        public float LowRes { get; set; }                    // 0..1
        public float SkinHue { get; set; }                   // -1..1
        public float SkinChroma { get; set; }                // -1..1
        public float SkinLightness { get; set; }             // -1..1
        public float RedHue { get; set; }
        public float RedChroma { get; set; }
        public float RedLightness { get; set; }
        public float OrangeHue { get; set; }
        public float OrangeChroma { get; set; }
        public float OrangeLightness { get; set; }
        public float YellowHue { get; set; }
        public float YellowChroma { get; set; }
        public float YellowLightness { get; set; }
        public float GreenHue { get; set; }
        public float GreenChroma { get; set; }
        public float GreenLightness { get; set; }
        public float CyanHue { get; set; }
        public float CyanChroma { get; set; }
        public float CyanLightness { get; set; }
        public float BlueHue { get; set; }
        public float BlueChroma { get; set; }
        public float BlueLightness { get; set; }
        public float PurpleHue { get; set; }
        public float PurpleChroma { get; set; }
        public float PurpleLightness { get; set; }
        public float MagentaHue { get; set; }
        public float MagentaChroma { get; set; }
        public float MagentaLightness { get; set; }
        public float PrimaryRedHue { get; set; }
        public float PrimaryRedSaturation { get; set; }
        public float PrimaryRedLightness { get; set; }
        public float PrimaryGreenHue { get; set; }
        public float PrimaryGreenSaturation { get; set; }
        public float PrimaryGreenLightness { get; set; }
        public float PrimaryBlueHue { get; set; }
        public float PrimaryBlueSaturation { get; set; }
        public float PrimaryBlueLightness { get; set; }
        public float GradingShadowHue { get; set; }           // 0..1
        public float GradingShadowAmount { get; set; }        // 0..1
        public float GradingShadowLuminance { get; set; }     // -1..1
        public float GradingMidtoneHue { get; set; }
        public float GradingMidtoneAmount { get; set; }
        public float GradingMidtoneLuminance { get; set; }
        public float GradingHighlightHue { get; set; }
        public float GradingHighlightAmount { get; set; }
        public float GradingHighlightLuminance { get; set; }
        public float GradingBalance { get; set; }             // -1..1
        public float GradingBlending { get; set; } = 0.5f;    // 0..1
        public float LutIntensity { get; set; } = 1f;         // 0..2
        public string? Remarks { get; set; } = "";
        public float[]? MasterCurvePoints { get; set; }       // [x0,y0,x1,y1,...]; null = identity
        public float[]? RedCurvePoints { get; set; }
        public float[]? GreenCurvePoints { get; set; }
        public float[]? BlueCurvePoints { get; set; }
    }

    /// <summary>Photon EffectParams schema in Photon raw units.</summary>
    public sealed record PhotonEffectValues
    {
        public float Vignette { get; set; }              // -1..1
        public float Flash { get; set; }                 // 0..1
        public float FilmGrain { get; set; }             // 0..1
        public float Clarity { get; set; }               // -1..1
        public float Bloom { get; set; }                 // 0..1
        public float SoftLight { get; set; }             // 0..1
        public float Hdf { get; set; }                   // legacy HDF, ignored
        public float Halation { get; set; }              // 0..1, overrides recipe redHalation
        public float ChromaticAberration { get; set; }   // 0..1
        public float Noise { get; set; }                 // 0..1
        public float LowRes { get; set; }                // 0..1
    }

    /// <summary>
    /// Camera-side correspondence between the Photon recipe schema and the
    /// shared <see cref="RawEditParameters"/> model. Pure math; no rendering.
    /// </summary>
    public static class PhotonRecipeMapper
    {
        public const float TemperatureAnchorKelvin = 5500f;
        public const float TemperatureSpanKelvin = 2000f;
        public const float UnitToPercent = 100f;
        public const float HueTurnsToDegrees = 360f;

        public static float ContrastFromPhoton(float photon) =>
            (Math.Clamp(photon, 0.5f, 1.5f) - 1f) * (2f * UnitToPercent);

        public static float ContrastToPhoton(float contrast) =>
            1f + Math.Clamp(contrast, -100f, 100f) / (2f * UnitToPercent);

        public static float SaturationFromPhoton(float photon) =>
            (Math.Clamp(photon, 0f, 2f) - 1f) * UnitToPercent;

        public static float SaturationToPhoton(float saturation) =>
            1f + Math.Clamp(saturation, -100f, 100f) / UnitToPercent;

        public static float TemperatureToKelvin(float photon) =>
            TemperatureAnchorKelvin + TemperatureSpanKelvin * Math.Clamp(photon, -1f, 1f);

        public static float KelvinToPhoton(float kelvin) =>
            Math.Clamp((kelvin - TemperatureAnchorKelvin) / TemperatureSpanKelvin, -1f, 1f);

        public static HslBandAdjustment ToHslBand(float hue, float chroma, float lightness) =>
            new(
                Math.Clamp(Math.Clamp(hue, -1f, 1f) * UnitToPercent, -100f, 100f),
                Math.Clamp(Math.Clamp(chroma, -1f, 1f) * UnitToPercent, -100f, 100f),
                Math.Clamp(Math.Clamp(lightness, -1f, 1f) * UnitToPercent, -100f, 100f));

        public static (float Hue, float Chroma, float Lightness) FromHslBand(HslBandAdjustment band) =>
            (band.Hue / UnitToPercent, band.Saturation / UnitToPercent, band.Luminance / UnitToPercent);

        /// <summary>LCH band order shared with <see cref="ColorMixerSettings"/>:
        /// Red, Orange, Yellow, Green, Aqua (Photon Cyan), Blue, Purple, Magenta.</summary>
        public static (float Hue, float Chroma, float Lightness) GetLchBand(PhotonRecipeValues r, int index) =>
            index switch
            {
                0 => (r.RedHue, r.RedChroma, r.RedLightness),
                1 => (r.OrangeHue, r.OrangeChroma, r.OrangeLightness),
                2 => (r.YellowHue, r.YellowChroma, r.YellowLightness),
                3 => (r.GreenHue, r.GreenChroma, r.GreenLightness),
                4 => (r.CyanHue, r.CyanChroma, r.CyanLightness),
                5 => (r.BlueHue, r.BlueChroma, r.BlueLightness),
                6 => (r.PurpleHue, r.PurpleChroma, r.PurpleLightness),
                7 => (r.MagentaHue, r.MagentaChroma, r.MagentaLightness),
                _ => throw new ArgumentOutOfRangeException(nameof(index))
            };

        public static void SetLchBand(PhotonRecipeValues r, int index, float hue, float chroma, float lightness)
        {
            switch (index)
            {
                case 0: r.RedHue = hue; r.RedChroma = chroma; r.RedLightness = lightness; break;
                case 1: r.OrangeHue = hue; r.OrangeChroma = chroma; r.OrangeLightness = lightness; break;
                case 2: r.YellowHue = hue; r.YellowChroma = chroma; r.YellowLightness = lightness; break;
                case 3: r.GreenHue = hue; r.GreenChroma = chroma; r.GreenLightness = lightness; break;
                case 4: r.CyanHue = hue; r.CyanChroma = chroma; r.CyanLightness = lightness; break;
                case 5: r.BlueHue = hue; r.BlueChroma = chroma; r.BlueLightness = lightness; break;
                case 6: r.PurpleHue = hue; r.PurpleChroma = chroma; r.PurpleLightness = lightness; break;
                case 7: r.MagentaHue = hue; r.MagentaChroma = chroma; r.MagentaLightness = lightness; break;
                default: throw new ArgumentOutOfRangeException(nameof(index));
            }
        }

        public static GradingWheel ToGradingWheel(float hue, float amount, float luminance) =>
            new(
                Math.Clamp(hue, 0f, 1f) * HueTurnsToDegrees,
                Math.Clamp(amount, 0f, 1f) * UnitToPercent,
                Math.Clamp(luminance, -1f, 1f) * UnitToPercent);

        public static (float Hue, float Amount, float Luminance) FromGradingWheel(GradingWheel wheel) =>
            (wheel.Hue / HueTurnsToDegrees, wheel.Saturation / UnitToPercent, wheel.Luminance / UnitToPercent);

        public static float LutStrengthFromPhoton(float lutIntensity) =>
            MathF.Min(Math.Clamp(lutIntensity, 0f, 2f), 1f) * UnitToPercent;

        public static float LutOverdriveFromPhoton(float lutIntensity) =>
            MathF.Max(0f, Math.Clamp(lutIntensity, 0f, 2f) - 1f) * UnitToPercent;

        public static float LutIntensityFromEdit(float lutStrength, float lutOverdrive) =>
            Math.Clamp(lutStrength, 0f, 100f) / UnitToPercent +
            Math.Clamp(lutOverdrive, 0f, 100f) / UnitToPercent;

        public static List<ToneCurvePoint> CurvePointsToToneCurve(IReadOnlyList<float>? points)
        {
            var curve = new List<ToneCurvePoint>();
            if (points != null)
            {
                for (int i = 0; i + 1 < points.Count; i += 2)
                    curve.Add(new ToneCurvePoint(points[i], points[i + 1]));
            }
            if (curve.Count < 2)
                return [new(0f, 0f), new(1f, 1f)];
            return curve;
        }

        public static float[]? ToneCurveToCurvePoints(IReadOnlyList<ToneCurvePoint>? curve)
        {
            if (RawEditParameters.IsIdentityCurve(curve))
                return null;
            var points = new float[curve!.Count * 2];
            for (int i = 0; i < curve.Count; i++)
            {
                points[i * 2] = curve[i].X;
                points[i * 2 + 1] = curve[i].Y;
            }
            return points;
        }

        public static RawEditParameters FromPhoton(
            PhotonRecipeValues r,
            PhotonEffectValues? e = null,
            RawEditParameters? target = null)
        {
            target ??= new RawEditParameters();

            target.ExposureEv = Math.Clamp(r.Exposure, -2f, 2f);
            target.Contrast = ContrastFromPhoton(r.Contrast);
            target.Tonality = SignedPercent(r.Tonality);
            target.Saturation = SaturationFromPhoton(r.Saturation);
            float temperature = Math.Clamp(r.Temperature, -1f, 1f);
            target.TemperatureKelvin = TemperatureToKelvin(temperature);
            target.WhiteBalance = temperature != 0f ? WhiteBalancePreset.Custom : WhiteBalancePreset.AsShot;
            target.Tint = SignedPercent(r.Tint);
            target.Fade = UnitPercent(r.Fade);
            target.Vibrance = SignedPercent(r.Color);
            target.Highlights = SignedPercent(r.Highlights);
            target.Shadows = SignedPercent(r.Shadows);
            float filmGrain = Math.Clamp(r.FilmGrain, 0f, 1f);
            target.GrainAmount = filmGrain * UnitToPercent;
            target.Grain = filmGrain > 0f ? EffectStrength.Weak : EffectStrength.Off;
            target.Vignette = SignedPercent(r.Vignette);
            target.Flash = UnitPercent(r.Flash);
            target.BleachBypass = UnitPercent(r.BleachBypass);
            target.Clarity = SignedPercent(r.Clarity);
            target.SrgbSharpness = SignedPercent(r.Sharpness);
            target.Bloom = UnitPercent(r.Bloom);
            target.SoftLight = UnitPercent(r.SoftLight);
            target.Halation = UnitPercent(r.RedHalation); // r.Halation is the legacy slot and is ignored
            target.Dispersion = UnitPercent(r.ChromaticAberration);
            target.AddedNoise = UnitPercent(r.Noise);
            target.LowRes = UnitPercent(r.LowRes);

            float lutIntensity = Math.Clamp(r.LutIntensity, 0f, 2f);
            target.LutStrength = LutStrengthFromPhoton(lutIntensity);
            target.LutOverdrive = LutOverdriveFromPhoton(lutIntensity);

            target.SkinAdjustment = ToHslBand(r.SkinHue, r.SkinChroma, r.SkinLightness);
            for (int band = 0; band < 8; band++)
            {
                var (hue, chroma, lightness) = GetLchBand(r, band);
                target.ColorMixer.SetBand(band, ToHslBand(hue, chroma, lightness));
            }

            target.Calibration.RedHue = SignedPercent(r.PrimaryRedHue);
            target.Calibration.RedSaturation = SignedPercent(r.PrimaryRedSaturation);
            target.Calibration.GreenHue = SignedPercent(r.PrimaryGreenHue);
            target.Calibration.GreenSaturation = SignedPercent(r.PrimaryGreenSaturation);
            target.Calibration.BlueHue = SignedPercent(r.PrimaryBlueHue);
            target.Calibration.BlueSaturation = SignedPercent(r.PrimaryBlueSaturation);

            target.ColorGrading.Shadows = ToGradingWheel(
                r.GradingShadowHue, r.GradingShadowAmount, r.GradingShadowLuminance);
            target.ColorGrading.Midtones = ToGradingWheel(
                r.GradingMidtoneHue, r.GradingMidtoneAmount, r.GradingMidtoneLuminance);
            target.ColorGrading.Highlights = ToGradingWheel(
                r.GradingHighlightHue, r.GradingHighlightAmount, r.GradingHighlightLuminance);
            target.ColorGrading.Balance = SignedPercent(r.GradingBalance);
            target.ColorGrading.Blending = UnitPercent(r.GradingBlending);

            target.CurveRgb = CurvePointsToToneCurve(r.MasterCurvePoints);
            target.CurveRed = CurvePointsToToneCurve(r.RedCurvePoints);
            target.CurveGreen = CurvePointsToToneCurve(r.GreenCurvePoints);
            target.CurveBlue = CurvePointsToToneCurve(r.BlueCurvePoints);

            if (e != null)
            {
                // EffectParams duplicates win over ColorRecipeParams; legacy Hdf is ignored.
                target.Vignette = SignedPercent(e.Vignette);
                target.Flash = UnitPercent(e.Flash);
                float effectGrain = Math.Clamp(e.FilmGrain, 0f, 1f);
                target.GrainAmount = effectGrain * UnitToPercent;
                target.Grain = effectGrain > 0f ? EffectStrength.Weak : EffectStrength.Off;
                target.Clarity = SignedPercent(e.Clarity);
                target.Bloom = UnitPercent(e.Bloom);
                target.SoftLight = UnitPercent(e.SoftLight);
                target.Halation = UnitPercent(e.Halation);
                target.Dispersion = UnitPercent(e.ChromaticAberration);
                target.AddedNoise = UnitPercent(e.Noise);
                target.LowRes = UnitPercent(e.LowRes);
            }

            return target;
        }

        public static PhotonRecipeValues ToPhoton(RawEditParameters edit)
        {
            var r = new PhotonRecipeValues
            {
                Exposure = edit.ExposureEv,
                Contrast = ContrastToPhoton(edit.Contrast),
                Tonality = SignedUnit(edit.Tonality),
                Saturation = SaturationToPhoton(edit.Saturation),
                Temperature = KelvinToPhoton(edit.TemperatureKelvin),
                Tint = SignedUnit(edit.Tint),
                Fade = Unit(edit.Fade),
                Color = SignedUnit(edit.Vibrance),
                Highlights = SignedUnit(edit.Highlights),
                Shadows = SignedUnit(edit.Shadows),
                FilmGrain = Unit(edit.GrainAmount),
                Vignette = SignedUnit(edit.Vignette),
                Flash = Unit(edit.Flash),
                BleachBypass = Unit(edit.BleachBypass),
                Clarity = SignedUnit(edit.Clarity),
                Sharpness = SignedUnit(edit.SrgbSharpness),
                Bloom = Unit(edit.Bloom),
                SoftLight = Unit(edit.SoftLight),
                Halation = 0f, // legacy slot stays zeroed
                RedHalation = Unit(edit.Halation),
                ChromaticAberration = Unit(edit.Dispersion),
                Noise = Unit(edit.AddedNoise),
                LowRes = Unit(edit.LowRes),
                GradingBalance = SignedUnit(edit.ColorGrading.Balance),
                GradingBlending = Unit(edit.ColorGrading.Blending),
                LutIntensity = LutIntensityFromEdit(edit.LutStrength, edit.LutOverdrive)
            };

            var (skinHue, skinChroma, skinLightness) = FromHslBand(edit.SkinAdjustment);
            r.SkinHue = skinHue;
            r.SkinChroma = skinChroma;
            r.SkinLightness = skinLightness;

            for (int band = 0; band < 8; band++)
            {
                var (hue, chroma, lightness) = FromHslBand(edit.ColorMixer.GetBand(band));
                SetLchBand(r, band, hue, chroma, lightness);
            }

            r.PrimaryRedHue = SignedUnit(edit.Calibration.RedHue);
            r.PrimaryRedSaturation = SignedUnit(edit.Calibration.RedSaturation);
            r.PrimaryGreenHue = SignedUnit(edit.Calibration.GreenHue);
            r.PrimaryGreenSaturation = SignedUnit(edit.Calibration.GreenSaturation);
            r.PrimaryBlueHue = SignedUnit(edit.Calibration.BlueHue);
            r.PrimaryBlueSaturation = SignedUnit(edit.Calibration.BlueSaturation);
            // Primary Lightness has no upstream renderer and stays dropped.

            var (shadowHue, shadowAmount, shadowLuminance) = FromGradingWheel(edit.ColorGrading.Shadows);
            r.GradingShadowHue = shadowHue;
            r.GradingShadowAmount = shadowAmount;
            r.GradingShadowLuminance = shadowLuminance;
            var (midtoneHue, midtoneAmount, midtoneLuminance) = FromGradingWheel(edit.ColorGrading.Midtones);
            r.GradingMidtoneHue = midtoneHue;
            r.GradingMidtoneAmount = midtoneAmount;
            r.GradingMidtoneLuminance = midtoneLuminance;
            var (highlightHue, highlightAmount, highlightLuminance) = FromGradingWheel(edit.ColorGrading.Highlights);
            r.GradingHighlightHue = highlightHue;
            r.GradingHighlightAmount = highlightAmount;
            r.GradingHighlightLuminance = highlightLuminance;

            r.MasterCurvePoints = ToneCurveToCurvePoints(edit.CurveRgb);
            r.RedCurvePoints = ToneCurveToCurvePoints(edit.CurveRed);
            r.GreenCurvePoints = ToneCurveToCurvePoints(edit.CurveGreen);
            r.BlueCurvePoints = ToneCurveToCurvePoints(edit.CurveBlue);

            return r;
        }

        private static float SignedPercent(float photonUnit) =>
            Math.Clamp(Math.Clamp(photonUnit, -1f, 1f) * UnitToPercent, -100f, 100f);

        private static float UnitPercent(float photonUnit) =>
            Math.Clamp(Math.Clamp(photonUnit, 0f, 1f) * UnitToPercent, 0f, 100f);

        private static float SignedUnit(float percent) =>
            Math.Clamp(percent / UnitToPercent, -1f, 1f);

        private static float Unit(float percent) =>
            Math.Clamp(percent / UnitToPercent, 0f, 1f);
    }
}