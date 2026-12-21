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
using System.Linq;
using System.Text.Json.Serialization;

namespace Fujify.Services.PhotoEditor
{
    public sealed class SavedFilmRecipe
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string FilmTag { get; set; } = "STD";
        public string SourceFormat { get; set; } = "Fujify";
        public string GroupName { get; set; } = string.Empty;
        public bool? PreservesWhiteBalance { get; set; }
        public bool? PreservesExposure { get; set; }
        public ViewModels.CopySettingsMask? SparseMask { get; set; }
        public RawEditParameters Parameters { get; set; } = new();
    }

    public enum WhiteBalancePreset
    {
        AsShot,
        Daylight,
        Cloudy,
        Shade,
        Tungsten,
        Fluorescent,
        Custom
    }

    public enum EffectStrength
    {
        Off,
        Weak,
        Strong
    }

    public enum GrainSizeOption
    {
        Small,
        Large
    }

    /// <summary>GreyCard's crystal shape: cubic is the classic coarse
    /// grain, tabular is finer and more even for its size.</summary>
    public enum GrainKind
    {
        Cubic,
        Tabular
    }

    public enum MonoColorFilter
    {
        None,
        Yellow,
        Red,
        Green
    }

    public enum ToneCurveChannel
    {
        Rgb,
        Red,
        Green,
        Blue
    }

    public enum LensCorrectionMode
    {
        Off,
        Auto,
        Manual
    }

    public enum CropAspectRatioPreset
    {
        Original,
        Free,
        Ratio1x1,
        Ratio4x5,
        Ratio5x7,
        Ratio4x3,
        Ratio3x2,
        Ratio16x9,
        Custom
    }

    public enum VignetteStyle
    {
        HighlightPriority,
        ColorPriority,
        PaintOverlay
    }

    public enum UprightMode
    {
        Off,
        Auto,
        Level,
        Vertical,
        Full,
        Guided
    }

    /// <summary>The camera rendering engine a recipe targets. Fujifier is the
    /// existing Fujifilm-simulation path and the default, so older recipes and
    /// the current look are unchanged. The engine is not wired into the
    /// renderer yet; switching engines only retargets the LUT rail.</summary>
    public enum RenderingEngine
    {
        Fujifier,
        Fotufilm,
        Spektrafilm
    }

    public record struct PerspectiveGuide(float X1, float Y1, float X2, float Y2);

    public record struct ToneCurvePoint(float X, float Y);

    public record struct HslBandAdjustment(float Hue, float Saturation, float Luminance)
    {
        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(Hue) < 0.01f && MathF.Abs(Saturation) < 0.01f && MathF.Abs(Luminance) < 0.01f;
    }

    public sealed class ColorMixerSettings
    {
        public HslBandAdjustment Red { get; set; }
        public HslBandAdjustment Orange { get; set; }
        public HslBandAdjustment Yellow { get; set; }
        public HslBandAdjustment Green { get; set; }
        public HslBandAdjustment Aqua { get; set; }
        public HslBandAdjustment Blue { get; set; }
        public HslBandAdjustment Purple { get; set; }
        public HslBandAdjustment Magenta { get; set; }

        public HslBandAdjustment GetBand(int index) => index switch
        {
            0 => Red,
            1 => Orange,
            2 => Yellow,
            3 => Green,
            4 => Aqua,
            5 => Blue,
            6 => Purple,
            7 => Magenta,
            _ => default
        };

        public void SetBand(int index, HslBandAdjustment value)
        {
            switch (index)
            {
                case 0: Red = value; break;
                case 1: Orange = value; break;
                case 2: Yellow = value; break;
                case 3: Green = value; break;
                case 4: Aqua = value; break;
                case 5: Blue = value; break;
                case 6: Purple = value; break;
                case 7: Magenta = value; break;
            }
        }

        [JsonIgnore]
        public bool IsNeutral =>
            Red.IsNeutral && Orange.IsNeutral && Yellow.IsNeutral && Green.IsNeutral &&
            Aqua.IsNeutral && Blue.IsNeutral && Purple.IsNeutral && Magenta.IsNeutral;

        public ColorMixerSettings Clone() => (ColorMixerSettings)MemberwiseClone();

        public void Reset()
        {
            Red = Orange = Yellow = Green = Aqua = Blue = Purple = Magenta = default;
        }
    }

    public sealed class PointColorTarget
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public float Lum { get; set; } = 0.5f;
        public float Chroma { get; set; } = 0.1f;
        public float HueDeg { get; set; } = 0f;
        public string SwatchHex { get; set; } = "#888888";

        public float HueShift { get; set; } = 0f;     // -100..100
        public float SatShift { get; set; } = 0f;     // -100..100
        public float LumShift { get; set; } = 0f;     // -100..100
        public float Variance { get; set; } = 0f;     // -100..100
        public float Range { get; set; } = 50f;       // 0..100
        public float HueRange { get; set; } = 50f;    // 0..100
        public float SatRange { get; set; } = 50f;    // 0..100
        public float LumRange { get; set; } = 50f;    // 0..100

        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(HueShift) < 0.05f &&
            MathF.Abs(SatShift) < 0.05f &&
            MathF.Abs(LumShift) < 0.05f &&
            MathF.Abs(Variance) < 0.05f;

        public PointColorTarget Clone() => (PointColorTarget)MemberwiseClone();
    }

    public record struct GradingWheel(float Hue, float Saturation, float Luminance)
    {
        [JsonIgnore]
        public bool IsNeutral => Saturation <= 0.05f && MathF.Abs(Luminance) <= 0.05f;
    }

    public sealed class ColorGradingSettings
    {
        public GradingWheel Shadows { get; set; }
        public GradingWheel Midtones { get; set; }
        public GradingWheel Highlights { get; set; }
        public GradingWheel Global { get; set; }
        public float Blending { get; set; } = 50f; // 0..100
        public float Balance { get; set; } = 0f;   // -100..100

        [JsonIgnore]
        public bool IsNeutral =>
            Shadows.IsNeutral && Midtones.IsNeutral && Highlights.IsNeutral && Global.IsNeutral;

        public ColorGradingSettings Clone() => (ColorGradingSettings)MemberwiseClone();

        public void Reset()
        {
            Shadows = Midtones = Highlights = Global = default;
            Blending = 50f;
            Balance = 0f;
        }
    }

    public sealed class CameraCalibrationSettings
    {
        public float ShadowTint { get; set; } = 0f;      // -100..100
        public float RedHue { get; set; } = 0f;          // -100..100
        public float RedSaturation { get; set; } = 0f;   // -100..100
        public float GreenHue { get; set; } = 0f;        // -100..100
        public float GreenSaturation { get; set; } = 0f; // -100..100
        public float BlueHue { get; set; } = 0f;         // -100..100
        public float BlueSaturation { get; set; } = 0f;  // -100..100

        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(ShadowTint) < 0.05f &&
            MathF.Abs(RedHue) < 0.05f && MathF.Abs(RedSaturation) < 0.05f &&
            MathF.Abs(GreenHue) < 0.05f && MathF.Abs(GreenSaturation) < 0.05f &&
            MathF.Abs(BlueHue) < 0.05f && MathF.Abs(BlueSaturation) < 0.05f;

        public CameraCalibrationSettings Clone() => (CameraCalibrationSettings)MemberwiseClone();

        public void Reset()
        {
            ShadowTint = 0f;
            RedHue = RedSaturation = 0f;
            GreenHue = GreenSaturation = 0f;
            BlueHue = BlueSaturation = 0f;
        }
    }

    /// <summary>
    /// Area 2: the linear-light film effects (halation, diffusion and the
    /// white-balance crossover), mapped to the GreyCard edit's
    /// <c>film</c> section. Separate from the S41 display-referred optical
    /// finish: these act on the exposure, before the look. The sliders are
    /// the UI's 0..100 (or -100..100, or hue degrees) and the mapper scales
    /// each to the native field's range.
    /// </summary>
    public sealed class FilmEffectsSettings
    {
        public float HalationAmount { get; set; } = 0f; // 0..100 (%)
        public float HalationThreshold { get; set; } = 50f; // 0..100 (%)
        public float HalationRadius { get; set; } = 50f; // 0..100 (%)
        public float HalationTint { get; set; } = 20f; // hue degrees, 0..360
        public float HalationCore { get; set; } = 35f; // 0..100 (%)
        public float DiffusionAmount { get; set; } = 0f; // 0..100 (%)
        public float DiffusionThreshold { get; set; } = 50f; // 0..100 (%)
        public float DiffusionRadius { get; set; } = 50f; // 0..100 (%)
        public float DiffusionRolloff { get; set; } = 50f; // 0..100 (%)
        public float DiffusionMidLift { get; set; } = 0f; // 0..100 (%)
        public bool DiffusionReuseHalation { get; set; }
        public float WbAmount { get; set; } = 0f; // 0..100 (%)
        public float WbShadow { get; set; } = 0f; // -100..100
        public float WbHighlight { get; set; } = 0f; // -100..100

        /// <summary>The neutral test's tolerance. A value round-tripped
        /// through the native fractions (percent -> 0..1 -> percent) is not
        /// exact in binary floating point: the error is about 4e-6, so a
        /// millesimal tolerance absorbs it without masking a fine slider
        /// step. An exact comparison would make a fully default panel
        /// non-neutral and rewrite the film section forever.</summary>
        private const float NeutralEpsilon = 1e-3f;

        /// <summary>All fields within <see cref="NeutralEpsilon"/> of the
        /// native neutral defaults: the mapper writes no <c>film</c>
        /// section then.</summary>
        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(HalationAmount - 0f) <= NeutralEpsilon &&
            MathF.Abs(HalationThreshold - 50f) <= NeutralEpsilon &&
            MathF.Abs(HalationRadius - 50f) <= NeutralEpsilon &&
            MathF.Abs(HalationTint - 20f) <= NeutralEpsilon &&
            MathF.Abs(HalationCore - 35f) <= NeutralEpsilon &&
            MathF.Abs(DiffusionAmount - 0f) <= NeutralEpsilon &&
            MathF.Abs(DiffusionThreshold - 50f) <= NeutralEpsilon &&
            MathF.Abs(DiffusionRadius - 50f) <= NeutralEpsilon &&
            MathF.Abs(DiffusionRolloff - 50f) <= NeutralEpsilon &&
            MathF.Abs(DiffusionMidLift - 0f) <= NeutralEpsilon &&
            !DiffusionReuseHalation &&
            MathF.Abs(WbAmount - 0f) <= NeutralEpsilon &&
            MathF.Abs(WbShadow - 0f) <= NeutralEpsilon &&
            MathF.Abs(WbHighlight - 0f) <= NeutralEpsilon;

        public FilmEffectsSettings Clone() => (FilmEffectsSettings)MemberwiseClone();

        public void Reset()
        {
            HalationAmount = 0f;
            HalationThreshold = 50f;
            HalationRadius = 50f;
            HalationTint = 20f;
            HalationCore = 35f;
            DiffusionAmount = 0f;
            DiffusionThreshold = 50f;
            DiffusionRadius = 50f;
            DiffusionRolloff = 50f;
            DiffusionMidLift = 0f;
            DiffusionReuseHalation = false;
            WbAmount = 0f;
            WbShadow = 0f;
            WbHighlight = 0f;
        }
    }

    public sealed class ParametricCurveSettings
    {
        public float Highlights { get; set; } = 0f;      // -100..100
        public float Lights { get; set; } = 0f;          // -100..100
        public float Darks { get; set; } = 0f;           // -100..100
        public float Shadows { get; set; } = 0f;         // -100..100
        public float ShadowSplit { get; set; } = 25f;    // 0..100
        public float MidtoneSplit { get; set; } = 50f;   // 0..100
        public float HighlightSplit { get; set; } = 75f; // 0..100

        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(Highlights) < 0.05f &&
            MathF.Abs(Lights) < 0.05f &&
            MathF.Abs(Darks) < 0.05f &&
            MathF.Abs(Shadows) < 0.05f;

        public ParametricCurveSettings Clone() => (ParametricCurveSettings)MemberwiseClone();

        public void Reset()
        {
            Highlights = Lights = Darks = Shadows = 0f;
            ShadowSplit = 25f;
            MidtoneSplit = 50f;
            HighlightSplit = 75f;
        }
    }

    public sealed class GrayscaleMixSettings
    {
        public float Red { get; set; } = 0f;     // -100..100
        public float Orange { get; set; } = 0f;  // -100..100
        public float Yellow { get; set; } = 0f;  // -100..100
        public float Green { get; set; } = 0f;   // -100..100
        public float Aqua { get; set; } = 0f;    // -100..100
        public float Blue { get; set; } = 0f;    // -100..100
        public float Purple { get; set; } = 0f;  // -100..100
        public float Magenta { get; set; } = 0f; // -100..100

        [JsonIgnore]
        public bool IsNeutral =>
            MathF.Abs(Red) < 0.05f && MathF.Abs(Orange) < 0.05f &&
            MathF.Abs(Yellow) < 0.05f && MathF.Abs(Green) < 0.05f &&
            MathF.Abs(Aqua) < 0.05f && MathF.Abs(Blue) < 0.05f &&
            MathF.Abs(Purple) < 0.05f && MathF.Abs(Magenta) < 0.05f;

        public GrayscaleMixSettings Clone() => (GrayscaleMixSettings)MemberwiseClone();

        public void Reset()
        {
            Red = Orange = Yellow = Green = Aqua = Blue = Purple = Magenta = 0f;
        }
    }

    /// <summary>
    /// Non-destructive RAW development &amp; Fujifilm F-Log2 LUT recipe parameters.
    /// </summary>
    public sealed class RawEditParameters : IJsonOnDeserialized
    {
        public FilmProfileId FilmProfile { get; set; } = FilmProfileId.Provia;
        // Camera rendering-engine selection. Fujifier (the enum default) is
        // written as the default so a Fujifier recipe keeps its existing JSON.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public RenderingEngine RenderingEngine { get; set; } = RenderingEngine.Fujifier;
        // Fotufilm stock id and document JSON; null means no stock / the
        // stock's default document. Omitted from the JSON while null so older
        // catalog entries keep their exact serialization.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FotufilmStock { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FotufilmDocument { get; set; }
        // Spektrafilm film, optional print paper (positive films scan directly,
        // so their paper is null) and the sparse tuning document. Omitted while
        // null so a Fujifier recipe keeps its exact serialization.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SpektrafilmFilm { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SpektrafilmPaper { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SpektrafilmOptions { get; set; }
        public string? CustomLutId { get; set; }
        public float LutStrength { get; set; } = 100f; // 0..100
        public float LutOverdrive { get; set; } = 0f; // 0..100; camera-only LUT extrapolation past 100% strength
        public MonoColorFilter MonoFilter { get; set; } = MonoColorFilter.None;

        public WhiteBalancePreset WhiteBalance { get; set; } = WhiteBalancePreset.AsShot;
        public float TemperatureKelvin { get; set; } = 5500f; // 2000..10000
        public float Tint { get; set; } = 0f; // -100..100
        public int WbShiftRed { get; set; } = 0; // -9..+9 (Fuji WB Shift R)
        public int WbShiftBlue { get; set; } = 0; // -9..+9 (Fuji WB Shift B)

        public float ExposureEv { get; set; } = 0f; // -5..5
        public float Contrast { get; set; } = 0f; // -100..100
        public float Highlights { get; set; } = 0f; // -100..100
        public float Shadows { get; set; } = 0f; // -100..100
        public float Whites { get; set; } = 0f; // -100..100
        public float Blacks { get; set; } = 0f; // -100..100
        // S5: the one dynamic-range source of truth. The enum values are the
        // historical 100/200/400 numbers, so the serialized key and values are
        // unchanged for existing recipes and edits.
        public DynamicRangeChoice DynamicRange { get; set; } = DynamicRangeChoice.Dr100;
        // S45/S5: the old continuous GreyCard shoulder (100..400), kept only so
        // pre-S5 recipes and edits still load. It is folded into DynamicRange on
        // deserialization (nearest step, ties round down) and cleared in memory;
        // loading never rewrites the file. Left out of the saved JSON at null.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? GreyCardDynamicRange { get; set; }
        public float Tonality { get; set; } = 0f; // -100..100; Photon BasicTone axis (rendering deferred)

        public float Saturation { get; set; } = 0f; // -100..100
        public float Vibrance { get; set; } = 0f; // -100..100
        public EffectStrength ColorChrome { get; set; } = EffectStrength.Off;
        public EffectStrength ColorChromeBlue { get; set; } = EffectStrength.Off;

        public float Clarity { get; set; } = 0f; // -100..100
        public float Texture { get; set; } = 0f; // -100..100
        public float Structure { get; set; } = 0f; // -100..100
        public float Defringe { get; set; } = 0f; // 0..100
        public float Dehaze { get; set; } = 0f; // -100..100

        // Granular Sharpening
        public float Sharpness { get; set; } = 0f; // 0..100 (Amount)
        public float SharpenRadius { get; set; } = 1.0f; // 0.5..3.0
        public float SharpenDetail { get; set; } = 25f; // 0..100
        public float SharpenMasking { get; set; } = 0f; // 0..100
        public float SrgbSharpness { get; set; } = 0f; // -100..100; signed display sharpen (+)/soften (-), distinct from Sharpness

        // Granular Noise Reduction (Luminance + Color + Hot Pixels)
        public float NoiseReduction { get; set; } = 0f; // 0..100 (Luminance Amount)
        public float NoiseReductionDetail { get; set; } = 50f; // 0..100
        public float NoiseReductionContrast { get; set; } = 0f; // 0..100
        public float ColorNoiseReduction { get; set; } = 25f; // 0..100
        public float ColorNoiseReductionDetail { get; set; } = 50f; // 0..100
        public float ColorNoiseReductionSmoothness { get; set; } = 50f; // 0..100
        public bool RemoveHotPixels { get; set; } = true;

        // Film Grain (legacy discrete Fuji switches + continuous Amount/Size/Roughness)
        public EffectStrength Grain { get; set; } = EffectStrength.Off;
        public GrainSizeOption GrainSize { get; set; } = GrainSizeOption.Small;
        public float GrainAmount { get; set; } = 0f; // 0..100
        public float GrainSizeNumeric { get; set; } = 25f; // 0..100
        public float GrainRoughness { get; set; } = 50f; // 0..100

        // GreyCard-native detail fields. The Fujify sharpening, NR and grain
        // fields above are kept but are not sent by the GreyCard mapper; the
        // defaults here reproduce the untouched GreyCard JSON exactly.
        public float GreyCardSharpenAmount { get; set; } = 0f; // 0..200 (%)
        public float GreyCardSharpenRadius { get; set; } = 1.0f; // 0.5..3 (px)
        public float GreyCardSharpenThreshold { get; set; } = 0f; // 0..10 (%); 0 is no threshold
        // Capture sharpening. The defaults reproduce the GreyCard engine's
        // own capture stage: enabled, auto radius, 0.75 px, 10 iterations,
        // auto threshold, no threshold.
        public bool GreyCardCaptureSharpenEnabled { get; set; } = true;
        public bool GreyCardCaptureSharpenAutoRadius { get; set; } = true;
        public float GreyCardCaptureSharpenRadius { get; set; } = 0.75f; // 0.5..3 (px)
        public int GreyCardCaptureSharpenIterations { get; set; } = 10; // 1..20
        public bool GreyCardCaptureSharpenAutoThreshold { get; set; } = true;
        public float GreyCardCaptureSharpenThreshold { get; set; } = 0f; // 0..10 (%); 0 is no threshold
        public bool GreyCardNoiseEnabled { get; set; } = false;
        public float GreyCardNoiseStrength { get; set; } = 1.5f; // 0.5..3
        public float GreyCardGrainAmount { get; set; } = 0f; // 0..2; 0 is off
        public float GreyCardGrainSize { get; set; } = 0.5f; // 0.5..2
        public float GreyCardGrainRoughness { get; set; } = 0.5f; // 0..1
        public GrainKind GreyCardGrainKind { get; set; } = GrainKind.Cubic;

        // Optical & Film Emulation Shaders (HDF mist, red halation, bleach bypass, fade)
        public float HighlightDiffusion { get; set; } = 0f; // 0..100
        public float Halation { get; set; } = 0f; // 0..100
        public float BleachBypass { get; set; } = 0f; // 0..100
        public float Fade { get; set; } = 0f; // 0..100
        // Area 2: the linear-light film effects (halation, diffusion, white
        // balance crossover), separate from the S41 optical finish above.
        public FilmEffectsSettings Film { get; set; } = new();

        // Camera optical FX (Photon recipe parity; existing engines ignore these)
        public float Flash { get; set; } = 0f; // 0..100; flash-light look
        public float Bloom { get; set; } = 0f; // 0..100; bloom glow, distinct from HighlightDiffusion
        public float SoftLight { get; set; } = 0f; // 0..100; screen-blend diffusion
        public float Dispersion { get; set; } = 0f; // 0..100; creative chromatic dispersion, not the lens CA fix
        public float AddedNoise { get; set; } = 0f; // 0..100; adds luma+chroma noise, distinct from NoiseReduction
        public float LowRes { get; set; } = 0f; // 0..100; block pixelation

        // Expanded Post-Crop Vignette
        public float Vignette { get; set; } = 0f; // -100..100
        public float VignetteMidpoint { get; set; } = 50f; // 0..100
        public float VignetteRoundness { get; set; } = 0f; // -100..100
        public float VignetteFeather { get; set; } = 50f; // 0..100
        public float VignetteHighlights { get; set; } = 0f; // 0..100
        public VignetteStyle VignetteStyle { get; set; } = VignetteStyle.HighlightPriority;

        // 8-Band HSL Color Mixer, Point Color & 3-Way + Global Color Grading
        public ColorMixerSettings ColorMixer { get; set; } = new();
        // Camera skin-tone band shift; top-level, not a ColorMixer band.
        public HslBandAdjustment SkinAdjustment { get; set; } = default; // (0,0,0); per-component -100..100
        public List<PointColorTarget> PointColors { get; set; } = [];
        public ColorGradingSettings ColorGrading { get; set; } = new();

        // Lightroom Camera Calibration (Shadow Tint & R/G/B Primary Hue/Saturation)
        public CameraCalibrationSettings Calibration { get; set; } = new();

        // Lightroom Black & White Treatment + 8-Channel Grayscale Mix
        public bool ConvertToGrayscale { get; set; } = false;
        public GrayscaleMixSettings GrayscaleMix { get; set; } = new();

        // Tone Curves (RGB Master + R/G/B + Lightroom Parametric Region Sliders)
        public ParametricCurveSettings ParametricCurve { get; set; } = new();
        public List<ToneCurvePoint> CurveRgb { get; set; } = [new(0f, 0f), new(1f, 1f)];
        public List<ToneCurvePoint> CurveRed { get; set; } = [new(0f, 0f), new(1f, 1f)];
        public List<ToneCurvePoint> CurveGreen { get; set; } = [new(0f, 0f), new(1f, 1f)];
        public List<ToneCurvePoint> CurveBlue { get; set; } = [new(0f, 0f), new(1f, 1f)];

        // Optical Lens Correction (Lensfun auto profile + manual distortion/TCA/vignette)
        public LensCorrectionMode LensCorrectionMode { get; set; } = LensCorrectionMode.Auto;
        public string? LensProfileMaker { get; set; }
        public string? LensProfileModel { get; set; }
        /// <summary>S-L4: an imported Adobe .lcp profile file name; when
        /// set, a manual lens choice uses it instead of the database.</summary>
        public string? LensLcpFile { get; set; }
        public float LensCropFactor { get; set; } = 1.0f;
        public float LensFocalLengthMm { get; set; } = 35.0f;
        public float LensAperture { get; set; } = 4.0f;
        public bool LensFixDistortion { get; set; } = true;
        public float LensDistortionAmount { get; set; } = 100f; // 0..200 (%)
        public bool LensFixChromaticAberration { get; set; } = true;
        public bool LensFixVignetting { get; set; } = true;
        public float LensVignetteAmount { get; set; } = 100f; // 0..200 (%)
        public float LensManualDistortion { get; set; } = 0f; // -100..100
        public float LensManualCaRed { get; set; } = 0f; // -50..50
        public float LensManualCaBlue { get; set; } = 0f; // -50..50
        public float LensManualVignette { get; set; } = 0f; // -100..100
        public bool LensConstrainCrop { get; set; } = true;

        // Crop & Rotate (non-destructive geometry)
        public int Rotation90Steps { get; set; } = 0; // 0, 1, 2, 3 (90 deg CW steps)
        public bool FlipHorizontal { get; set; } = false;
        public bool FlipVertical { get; set; } = false;
        public float StraightenAngleDeg { get; set; } = 0f; // -45..+45

        // Perspective / Upright & Manual Transform
        public UprightMode UprightMode { get; set; } = UprightMode.Off;
        public List<PerspectiveGuide> PerspectiveGuides { get; set; } = [];
        public float[]? UprightHomography { get; set; }
        public float PerspectiveVertical { get; set; } = 0f; // -100..100
        public float PerspectiveHorizontal { get; set; } = 0f; // -100..100
        public float PerspectiveRotate { get; set; } = 0f; // -45..45
        public float PerspectiveAspect { get; set; } = 0f; // -100..100
        public float PerspectiveScale { get; set; } = 100f; // 50..200
        public float PerspectiveOffsetX { get; set; } = 0f; // -100..100
        public float PerspectiveOffsetY { get; set; } = 0f; // -100..100
        public bool PerspectiveConstrainCrop { get; set; } = true;
        public float CropLeft { get; set; } = 0f; // 0..1 normalized in oriented canvas
        public float CropTop { get; set; } = 0f;
        public float CropWidth { get; set; } = 1f;
        public float CropHeight { get; set; } = 1f;
        public CropAspectRatioPreset CropAspectPreset { get; set; } = CropAspectRatioPreset.Original;
        public float CropCustomWidthRatio { get; set; } = 4f;
        public float CropCustomHeightRatio { get; set; } = 3f;
        public bool CropAspectPortrait { get; set; } = false;

        // Lightroom-style non-destructive local masks
        public List<ImageMask> Masks { get; set; } = [];

        // Spot Removal / Healing / Clone / Content-Aware Fill
        public List<SpotAdjustment> Spots { get; set; } = [];

        // Red-Eye / Pet-Eye Corrections
        public List<RedEyeCorrection> RedEyes { get; set; } = [];

        // Optical Disc Bokeh Lens Blur
        public LensBlurSettings LensBlur { get; set; } = new();

        public RawEditParameters Clone()
        {
            var copy = (RawEditParameters)MemberwiseClone();
            copy.CurveRgb = new List<ToneCurvePoint>(CurveRgb);
            copy.CurveRed = new List<ToneCurvePoint>(CurveRed);
            copy.CurveGreen = new List<ToneCurvePoint>(CurveGreen);
            copy.CurveBlue = new List<ToneCurvePoint>(CurveBlue);
            copy.ColorMixer = ColorMixer.Clone();
            copy.PointColors = PointColors.Select(pc => pc.Clone()).ToList();
            copy.ColorGrading = ColorGrading.Clone();
            copy.Calibration = Calibration.Clone();
            copy.GrayscaleMix = GrayscaleMix.Clone();
            copy.ParametricCurve = ParametricCurve.Clone();
            copy.Film = Film.Clone();
            copy.PerspectiveGuides = new List<PerspectiveGuide>(PerspectiveGuides);
            copy.UprightHomography = UprightHomography != null ? (float[])UprightHomography.Clone() : null;
            copy.Masks = Masks.Select(m => m.Clone()).ToList();
            copy.Spots = Spots.Select(s => s.Clone()).ToList();
            copy.RedEyes = RedEyes.Select(r => r.Clone()).ToList();
            copy.LensBlur = LensBlur.Clone();
            return copy;
        }

        /// <summary>
        /// S5 migration for the old continuous shoulder. The legacy value wins
        /// over the step, exactly as it did in the engine mapper, and is then
        /// cleared so there is a single source of truth in memory. Idempotent:
        /// after the first call the legacy value is null. Runs once per
        /// deserialization through <see cref="IJsonOnDeserialized"/>; it never
        /// writes to disk, so a stored file keeps its legacy key until the user
        /// edits and the document is saved again.
        /// </summary>
        public void NormalizeDynamicRange()
        {
            DynamicRange = DynamicRangeChoices.FromStoredValue(
                (double?)GreyCardDynamicRange ?? (double)DynamicRange);
            GreyCardDynamicRange = null;
        }

        void IJsonOnDeserialized.OnDeserialized() => NormalizeDynamicRange();

        /// <summary>The step the engine acts on: the migrated enum, or the
        /// legacy shoulder when an edit was built in code without migration.</summary>
        [JsonIgnore]
        public DynamicRangeChoice EffectiveDynamicRange =>
            DynamicRangeChoices.FromStoredValue(
                (double?)GreyCardDynamicRange ?? (double)DynamicRange);

        /// <summary>
        /// Resets the edit to its defaults. <paramref name="preserveRenderingEngine"/> keeps the
        /// selected engine (the camera recipe reset owns that choice); the engine's own selection
        /// fields are still cleared, so callers that preserve the engine restore their selection.
        /// </summary>
        public void ResetAdjustments(
            float asShotKelvin = 5500f, float asShotTint = 0f, bool preserveRenderingEngine = false)
        {
            if (FilmProfile == FilmProfileId.CustomLut)
            {
                CustomLutId = null;
            }
            LutStrength = 100f;
            LutOverdrive = 0f;
            if (!preserveRenderingEngine) RenderingEngine = RenderingEngine.Fujifier;
            FotufilmStock = null;
            FotufilmDocument = null;
            SpektrafilmFilm = null;
            SpektrafilmPaper = null;
            SpektrafilmOptions = null;
            MonoFilter = MonoColorFilter.None;
            WhiteBalance = WhiteBalancePreset.AsShot;
            TemperatureKelvin = asShotKelvin;
            Tint = asShotTint;
            WbShiftRed = 0;
            WbShiftBlue = 0;
            ExposureEv = 0f;
            Contrast = 0f;
            Highlights = 0f;
            Shadows = 0f;
            Whites = 0f;
            Blacks = 0f;
            DynamicRange = DynamicRangeChoice.Dr100;
            GreyCardDynamicRange = null;
            Tonality = 0f;
            Saturation = 0f;
            Vibrance = 0f;
            ColorChrome = EffectStrength.Off;
            ColorChromeBlue = EffectStrength.Off;
            Clarity = 0f;
            Texture = 0f;
            Structure = 0f;
            Defringe = 0f;
            Dehaze = 0f;
            Sharpness = 0f;
            SharpenRadius = 1.0f;
            SharpenDetail = 25f;
            SharpenMasking = 0f;
            SrgbSharpness = 0f;
            NoiseReduction = 0f;
            NoiseReductionDetail = 50f;
            NoiseReductionContrast = 0f;
            ColorNoiseReduction = 25f;
            ColorNoiseReductionDetail = 50f;
            ColorNoiseReductionSmoothness = 50f;
            RemoveHotPixels = true;
            Grain = EffectStrength.Off;
            GrainSize = GrainSizeOption.Small;
            GrainAmount = 0f;
            GrainSizeNumeric = 25f;
            GrainRoughness = 50f;
            GreyCardSharpenAmount = 0f;
            GreyCardSharpenRadius = 1.0f;
            GreyCardSharpenThreshold = 0f;
            GreyCardCaptureSharpenEnabled = true;
            GreyCardCaptureSharpenAutoRadius = true;
            GreyCardCaptureSharpenRadius = 0.75f;
            GreyCardCaptureSharpenIterations = 10;
            GreyCardCaptureSharpenAutoThreshold = true;
            GreyCardCaptureSharpenThreshold = 0f;
            GreyCardNoiseEnabled = false;
            GreyCardNoiseStrength = 1.5f;
            GreyCardGrainAmount = 0f;
            GreyCardGrainSize = 0.5f;
            GreyCardGrainRoughness = 0.5f;
            GreyCardGrainKind = GrainKind.Cubic;
            HighlightDiffusion = 0f;
            Halation = 0f;
            BleachBypass = 0f;
            Fade = 0f;
            Film.Reset();
            Flash = 0f;
            Bloom = 0f;
            SoftLight = 0f;
            Dispersion = 0f;
            AddedNoise = 0f;
            LowRes = 0f;
            Vignette = 0f;
            VignetteMidpoint = 50f;
            VignetteRoundness = 0f;
            VignetteFeather = 50f;
            VignetteHighlights = 0f;
            VignetteStyle = VignetteStyle.HighlightPriority;
            ColorMixer.Reset();
            SkinAdjustment = default;
            PointColors.Clear();
            ColorGrading.Reset();
            Calibration.Reset();
            ConvertToGrayscale = false;
            GrayscaleMix.Reset();
            ParametricCurve.Reset();
            CurveRgb = [new(0f, 0f), new(1f, 1f)];
            CurveRed = [new(0f, 0f), new(1f, 1f)];
            CurveGreen = [new(0f, 0f), new(1f, 1f)];
            CurveBlue = [new(0f, 0f), new(1f, 1f)];
            LensCorrectionMode = LensCorrectionMode.Auto;
            LensFixDistortion = true;
            LensDistortionAmount = 100f;
            LensFixChromaticAberration = true;
            LensFixVignetting = true;
            LensVignetteAmount = 100f;
            LensManualDistortion = 0f;
            LensManualCaRed = 0f;
            LensManualCaBlue = 0f;
            LensManualVignette = 0f;
            LensConstrainCrop = true;
            Rotation90Steps = 0;
            FlipHorizontal = false;
            FlipVertical = false;
            StraightenAngleDeg = 0f;
            UprightMode = UprightMode.Off;
            PerspectiveGuides.Clear();
            UprightHomography = null;
            PerspectiveVertical = 0f;
            PerspectiveHorizontal = 0f;
            PerspectiveRotate = 0f;
            PerspectiveAspect = 0f;
            PerspectiveScale = 100f;
            PerspectiveOffsetX = 0f;
            PerspectiveOffsetY = 0f;
            PerspectiveConstrainCrop = true;
            CropLeft = 0f;
            CropTop = 0f;
            CropWidth = 1f;
            CropHeight = 1f;
            CropAspectPreset = CropAspectRatioPreset.Original;
            CropCustomWidthRatio = 4f;
            CropCustomHeightRatio = 3f;
            CropAspectPortrait = false;
            Masks.Clear();
            Spots.Clear();
            RedEyes.Clear();
            LensBlur.Reset();
        }

        [JsonIgnore]
        public bool HasAnyMaskModifications => Masks.Any(m => m.IsEnabled && m.Components.Count > 0 && m.Adjustments.HasModifications);

        [JsonIgnore]
        public bool HasRetouchOrLensBlurModifications =>
            Spots.Count > 0 ||
            RedEyes.Count > 0 ||
            (LensBlur.Enabled && LensBlur.Amount > 0.1f) ||
            Masks.Any(m => m.IsEnabled && m.Components.Count > 0 && m.Adjustments.LensBlur > 0.1f);

        [JsonIgnore]
        public bool HasCrop =>
            CropLeft > 1e-4f || CropTop > 1e-4f || CropWidth < 0.9998f || CropHeight < 0.9998f;

        [JsonIgnore]
        public bool HasGeometryTransform =>
            (Rotation90Steps & 3) != 0 ||
            FlipHorizontal ||
            FlipVertical ||
            MathF.Abs(StraightenAngleDeg) > 0.05f ||
            UprightMode != UprightMode.Off ||
            MathF.Abs(PerspectiveVertical) > 0.05f ||
            MathF.Abs(PerspectiveHorizontal) > 0.05f ||
            MathF.Abs(PerspectiveRotate) > 0.05f ||
            MathF.Abs(PerspectiveAspect) > 0.05f ||
            MathF.Abs(PerspectiveScale - 100f) > 0.1f ||
            MathF.Abs(PerspectiveOffsetX) > 0.05f ||
            MathF.Abs(PerspectiveOffsetY) > 0.05f ||
            HasCrop;

        [JsonIgnore]
        public bool HasAnyCurveModifications =>
            !IsIdentityCurve(CurveRgb) || !IsIdentityCurve(CurveRed) || !IsIdentityCurve(CurveGreen) || !IsIdentityCurve(CurveBlue) ||
            !ParametricCurve.IsNeutral;

        [JsonIgnore]
        public bool HasAnyLensCorrection =>
            LensCorrectionMode switch
            {
                LensCorrectionMode.Auto => !string.IsNullOrWhiteSpace(LensProfileModel) && (LensFixDistortion || LensFixChromaticAberration || LensFixVignetting),
                LensCorrectionMode.Manual => (!string.IsNullOrWhiteSpace(LensProfileModel) && (LensFixDistortion || LensFixChromaticAberration || LensFixVignetting)) ||
                                             MathF.Abs(LensManualDistortion) > 0.05f ||
                                             MathF.Abs(LensManualCaRed) > 0.05f ||
                                             MathF.Abs(LensManualCaBlue) > 0.05f ||
                                             MathF.Abs(LensManualVignette) > 0.05f,
                _ => false
            };

        public static bool IsIdentityCurve(IReadOnlyList<ToneCurvePoint>? pts)
        {
            if (pts == null || pts.Count < 2) return true;
            return pts.Count == 2 &&
                   MathF.Abs(pts[0].X) < 1e-4f && MathF.Abs(pts[0].Y) < 1e-4f &&
                   MathF.Abs(pts[1].X - 1f) < 1e-4f && MathF.Abs(pts[1].Y - 1f) < 1e-4f;
        }

        [JsonIgnore]
        public bool HasToneModifications =>
            MathF.Abs(Highlights) > 0.01f ||
            MathF.Abs(Shadows) > 0.01f ||
            MathF.Abs(Whites) > 0.01f ||
            MathF.Abs(Blacks) > 0.01f ||
            EffectiveDynamicRange != DynamicRangeChoice.Dr100;
    }
}
