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

namespace Fujify.Services.PhotoEditor
{
    /// <summary>
    /// Every editor control group, named once for the engine capability
    /// table, the view model and the tests. A group owns the
    /// RawEditParameters fields in <see cref="EditControlDefinition.Fields"/>.
    /// </summary>
    public enum EditControlGroup
    {
        Light,
        WhiteBalance,
        WbFineShift,
        DynamicRange,
        ColorGlobal,
        ColorMixer,
        Detail,
        Defringe,
        Sharpen,
        SharpenDetail,
        NoiseReduction,
        NoiseDetail,
        ColorNoise,
        HotPixels,
        Dehaze,
        ColorChrome,
        ToneCurve,
        PointColor,
        ColorGrading,
        Calibration,
        Grayscale,
        FilmSimulation,
        CustomLut,
        MonoFilter,
        Vignette,
        Grain,
        OpticalEffects,
        Geometry,
        GeometryFine,
        GeometryKeystone,
        LensCorrection,
        Masks,
        Retouch,
        LensBlur
    }

    public enum EditControlSupport
    {
        Supported,
        Approximate,
        Unsupported
    }

    public sealed record EditControlCapability(
        EditControlGroup Group,
        EditControlSupport Support,
        string? Reason = null);

    /// <summary>
    /// The edit groups an engine can honor, with a short reason for the
    /// ones it cannot. A preview engine reports this beside its render
    /// capabilities; views read it through the view model and never
    /// inspect the engine kind.
    /// </summary>
    public sealed class RenderEngineControls
    {
        private readonly IReadOnlyDictionary<EditControlGroup, EditControlCapability> _byGroup;

        private RenderEngineControls(
            IReadOnlyDictionary<EditControlGroup, EditControlCapability> byGroup)
        {
            _byGroup = byGroup;
        }

        public static RenderEngineControls AllSupported { get; } =
            Create(group => new EditControlCapability(group, EditControlSupport.Supported));

        /// <summary>Whether the engine exposes its own Detail controls
        /// instead of Fujify's sharpening, noise and grain rows. The view
        /// reads this beside the capability table; it never inspects the
        /// engine kind.</summary>
        public bool UsesNativeDetailControls { get; init; }

        public static RenderEngineControls Create(
            Func<EditControlGroup, EditControlCapability> factory,
            bool nativeDetailControls = false)
        {
            ArgumentNullException.ThrowIfNull(factory);
            var map = new Dictionary<EditControlGroup, EditControlCapability>();
            foreach (EditControlGroup group in Enum.GetValues<EditControlGroup>())
            {
                map[group] = factory(group);
            }
            return new RenderEngineControls(map)
            {
                UsesNativeDetailControls = nativeDetailControls
            };
        }

        public EditControlCapability Get(EditControlGroup group) =>
            _byGroup.TryGetValue(group, out var capability)
                ? capability
                : new EditControlCapability(
                    group, EditControlSupport.Unsupported, "No capability was reported.");

        public bool IsEnabled(EditControlGroup group) =>
            Get(group).Support != EditControlSupport.Unsupported;

        public bool IsApproximate(EditControlGroup group) =>
            Get(group).Support == EditControlSupport.Approximate;

        public IReadOnlyList<EditControlCapability> All =>
            _byGroup.Values.OrderBy(c => c.Group).ToList();

        public IReadOnlyList<EditControlCapability> Disabled =>
            All.Where(c => c.Support == EditControlSupport.Unsupported).ToList();

        public IReadOnlyList<EditControlCapability> Approximate =>
            All.Where(c => c.Support == EditControlSupport.Approximate).ToList();

        public bool HasDisabled => Disabled.Count > 0;
    }

    /// <summary>
    /// One row of the editor control table: the RawEditParameters fields
    /// the group owns, how to tell that they are set, and how to return
    /// them to their defaults before an engine that cannot honor them
    /// sees the edit.
    /// </summary>
    public sealed record EditControlDefinition(
        EditControlGroup Group,
        string DisplayName,
        string MapperNote,
        IReadOnlyList<string> Fields,
        Func<RawEditParameters, bool> IsModified,
        Action<RawEditParameters> Reset);

    public static class EditControlCatalog
    {
        private static List<ToneCurvePoint> IdentityCurve() =>
            [new(0f, 0f), new(1f, 1f)];

        public static IReadOnlyList<EditControlDefinition> All { get; } =
        [
            new(EditControlGroup.FilmSimulation, "Film simulation",
                "Official profile and LUT strength.",
                ["FilmProfile", "LutStrength"],
                e => e.FilmProfile != FilmProfileId.Neutral ||
                     MathF.Abs(e.LutStrength - 100f) > 0.01f,
                e =>
                {
                    e.FilmProfile = FilmProfileId.Neutral;
                    e.LutStrength = 100f;
                }),
            new(EditControlGroup.CustomLut, "Custom LUT",
                "A user LUT is resampled to the engine's film-LUT input and output spaces.",
                ["FilmProfile", "CustomLutId"],
                e => e.FilmProfile == FilmProfileId.CustomLut ||
                     !string.IsNullOrWhiteSpace(e.CustomLutId),
                e =>
                {
                    if (e.FilmProfile == FilmProfileId.CustomLut)
                    {
                        e.FilmProfile = FilmProfileId.Neutral;
                    }
                    e.CustomLutId = null;
                }),
            new(EditControlGroup.MonoFilter, "ACROS filter",
                "The ACROS colour filter is applied as a scene-linear gain before F-Log2, only with the ACROS LUT.",
                ["MonoFilter"],
                e => e.FilmProfile == FilmProfileId.Acros &&
                     e.MonoFilter != MonoColorFilter.None,
                e => e.MonoFilter = MonoColorFilter.None),
            new(EditControlGroup.WhiteBalance, "White balance",
                "As-shot and custom temperature/tint.",
                ["WhiteBalance", "TemperatureKelvin", "Tint"],
                e => e.WhiteBalance != WhiteBalancePreset.AsShot ||
                     MathF.Abs(e.Tint) > 0.01f,
                e =>
                {
                    e.WhiteBalance = WhiteBalancePreset.AsShot;
                    e.TemperatureKelvin = 5500f;
                    e.Tint = 0f;
                }),
            new(EditControlGroup.WbFineShift, "WB fine shift",
                "The Fujifilm R/B fine shift is a custom white balance target derived from the as-shot or preset temperature/tint.",
                ["WbShiftRed", "WbShiftBlue"],
                e => e.WbShiftRed != 0 || e.WbShiftBlue != 0,
                e =>
                {
                    e.WbShiftRed = 0;
                    e.WbShiftBlue = 0;
                }),
            new(EditControlGroup.Light, "Light",
                "Exposure and the scene tone sliders.",
                ["ExposureEv", "Contrast", "Highlights", "Shadows", "Whites", "Blacks"],
                e => MathF.Abs(e.ExposureEv) > 0.001f ||
                     MathF.Abs(e.Contrast) > 0.01f ||
                     MathF.Abs(e.Highlights) > 0.01f ||
                     MathF.Abs(e.Shadows) > 0.01f ||
                     MathF.Abs(e.Whites) > 0.01f ||
                     MathF.Abs(e.Blacks) > 0.01f,
                e =>
                {
                    e.ExposureEv = 0f;
                    e.Contrast = 0f;
                    e.Highlights = 0f;
                    e.Shadows = 0f;
                    e.Whites = 0f;
                    e.Blacks = 0f;
                }),
            new(EditControlGroup.DynamicRange, "Dynamic range",
                "Dynamic range maps to GreyCard's continuous scene-linear highlight shoulder; Fujify keeps DR100/200/400.",
                ["DynamicRange", "GreyCardDynamicRange"],
                e => e.DynamicRange != 100 || e.GreyCardDynamicRange != null,
                e =>
                {
                    e.DynamicRange = 100;
                    e.GreyCardDynamicRange = null;
                }),
            new(EditControlGroup.ColorGlobal, "Color",
                "Global saturation and vibrance.",
                ["Saturation", "Vibrance"],
                e => MathF.Abs(e.Saturation) > 0.01f || MathF.Abs(e.Vibrance) > 0.01f,
                e =>
                {
                    e.Saturation = 0f;
                    e.Vibrance = 0f;
                }),
            new(EditControlGroup.ColorMixer, "HSL mixer",
                "Eight bands of hue, saturation and luminance.",
                ["ColorMixer"],
                e => !e.ColorMixer.IsNeutral,
                e => e.ColorMixer.Reset()),
            new(EditControlGroup.Detail, "Texture, clarity & structure",
                "The three scene-linear local-contrast bands.",
                ["Clarity", "Texture", "Structure"],
                e => MathF.Abs(e.Clarity) > 0.01f ||
                     MathF.Abs(e.Texture) > 0.01f ||
                     MathF.Abs(e.Structure) > 0.01f,
                e =>
                {
                    e.Clarity = 0f;
                    e.Texture = 0f;
                    e.Structure = 0f;
                }),
            new(EditControlGroup.Defringe, "Defringe",
                "Axial fringe removal.",
                ["Defringe"],
                e => MathF.Abs(e.Defringe) > 0.01f,
                e => e.Defringe = 0f),
            new(EditControlGroup.Sharpen, "Sharpening",
                "Amount, radius and edge masking; GreyCard uses its own output-sharpening and capture-sharpening fields.",
                [
                    "Sharpness", "SharpenRadius", "SharpenMasking",
                    "GreyCardSharpenAmount", "GreyCardSharpenRadius",
                    "GreyCardSharpenThreshold",
                    "GreyCardCaptureSharpenEnabled", "GreyCardCaptureSharpenAutoRadius",
                    "GreyCardCaptureSharpenRadius", "GreyCardCaptureSharpenIterations",
                    "GreyCardCaptureSharpenAutoThreshold", "GreyCardCaptureSharpenThreshold"
                ],
                e => MathF.Abs(e.Sharpness) > 0.01f ||
                     MathF.Abs(e.SharpenRadius - 1f) > 0.001f ||
                     MathF.Abs(e.SharpenMasking) > 0.01f ||
                     MathF.Abs(e.GreyCardSharpenAmount) > 0.01f ||
                     MathF.Abs(e.GreyCardSharpenRadius - 1f) > 0.001f ||
                     MathF.Abs(e.GreyCardSharpenThreshold) > 0.01f ||
                     !e.GreyCardCaptureSharpenEnabled ||
                     !e.GreyCardCaptureSharpenAutoRadius ||
                     MathF.Abs(e.GreyCardCaptureSharpenRadius - 0.75f) > 0.001f ||
                     e.GreyCardCaptureSharpenIterations != 10 ||
                     !e.GreyCardCaptureSharpenAutoThreshold ||
                     MathF.Abs(e.GreyCardCaptureSharpenThreshold) > 0.01f,
                e =>
                {
                    e.Sharpness = 0f;
                    e.SharpenRadius = 1f;
                    e.SharpenMasking = 0f;
                    e.GreyCardSharpenAmount = 0f;
                    e.GreyCardSharpenRadius = 1f;
                    e.GreyCardSharpenThreshold = 0f;
                    e.GreyCardCaptureSharpenEnabled = true;
                    e.GreyCardCaptureSharpenAutoRadius = true;
                    e.GreyCardCaptureSharpenRadius = 0.75f;
                    e.GreyCardCaptureSharpenIterations = 10;
                    e.GreyCardCaptureSharpenAutoThreshold = true;
                    e.GreyCardCaptureSharpenThreshold = 0f;
                }),
            new(EditControlGroup.SharpenDetail, "Sharpen detail",
                "Sharpen detail is not available with the GreyCard engine.",
                ["SharpenDetail"],
                e => MathF.Abs(e.SharpenDetail - 25f) > 0.01f,
                e => e.SharpenDetail = 25f),
            new(EditControlGroup.NoiseReduction, "Luminance NR",
                "The profiled denoiser's strength; GreyCard uses its own noise fields.",
                ["NoiseReduction", "GreyCardNoiseEnabled", "GreyCardNoiseStrength"],
                e => MathF.Abs(e.NoiseReduction) > 0.01f ||
                     e.GreyCardNoiseEnabled ||
                     MathF.Abs(e.GreyCardNoiseStrength - 1.5f) > 0.001f,
                e =>
                {
                    e.NoiseReduction = 0f;
                    e.GreyCardNoiseEnabled = false;
                    e.GreyCardNoiseStrength = 1.5f;
                }),
            new(EditControlGroup.NoiseDetail, "NR detail & contrast",
                "Noise detail and contrast are not available with the GreyCard engine.",
                ["NoiseReductionDetail", "NoiseReductionContrast"],
                e => MathF.Abs(e.NoiseReductionDetail - 50f) > 0.01f ||
                     MathF.Abs(e.NoiseReductionContrast) > 0.01f,
                e =>
                {
                    e.NoiseReductionDetail = 50f;
                    e.NoiseReductionContrast = 0f;
                }),
            new(EditControlGroup.ColorNoise, "Colour NR",
                "Colour noise reduction is not available with the GreyCard engine; its profiled strength is one control.",
                [
                    "ColorNoiseReduction", "ColorNoiseReductionDetail",
                    "ColorNoiseReductionSmoothness"
                ],
                e => MathF.Abs(e.ColorNoiseReduction - 25f) > 0.01f ||
                     MathF.Abs(e.ColorNoiseReductionDetail - 50f) > 0.01f ||
                     MathF.Abs(e.ColorNoiseReductionSmoothness - 50f) > 0.01f,
                e =>
                {
                    e.ColorNoiseReduction = 25f;
                    e.ColorNoiseReductionDetail = 50f;
                    e.ColorNoiseReductionSmoothness = 50f;
                }),
            new(EditControlGroup.HotPixels, "Remove hot pixels",
                "Hot-pixel repair is always on in the GreyCard engine; the toggle is not available.",
                ["RemoveHotPixels"],
                e => !e.RemoveHotPixels,
                e => e.RemoveHotPixels = true),
            new(EditControlGroup.Dehaze, "Dehaze",
                "Dehaze is outside the current detail mapping.",
                ["Dehaze"],
                e => MathF.Abs(e.Dehaze) > 0.01f,
                e => e.Dehaze = 0f),
            new(EditControlGroup.ColorChrome, "Color Chrome",
                "Color Chrome and FX Blue are a chroma-density op on the display-encoded LUT output.",
                ["ColorChrome", "ColorChromeBlue"],
                e => e.ColorChrome != EffectStrength.Off ||
                     e.ColorChromeBlue != EffectStrength.Off,
                e =>
                {
                    e.ColorChrome = EffectStrength.Off;
                    e.ColorChromeBlue = EffectStrength.Off;
                }),
            new(EditControlGroup.ToneCurve, "Tone curve",
                "Point and parametric curves run after the LUT.",
                ["ParametricCurve", "CurveRgb", "CurveRed", "CurveGreen", "CurveBlue"],
                e => !e.ParametricCurve.IsNeutral ||
                     !RawEditParameters.IsIdentityCurve(e.CurveRgb) ||
                     !RawEditParameters.IsIdentityCurve(e.CurveRed) ||
                     !RawEditParameters.IsIdentityCurve(e.CurveGreen) ||
                     !RawEditParameters.IsIdentityCurve(e.CurveBlue),
                e =>
                {
                    e.ParametricCurve.Reset();
                    e.CurveRgb = IdentityCurve();
                    e.CurveRed = IdentityCurve();
                    e.CurveGreen = IdentityCurve();
                    e.CurveBlue = IdentityCurve();
                }),
            new(EditControlGroup.PointColor, "Point color",
                "Point color is not available with the GreyCard engine.",
                ["PointColors"],
                e => e.PointColors.Count > 0 && e.PointColors.Any(p => !p.IsNeutral),
                e => e.PointColors.Clear()),
            new(EditControlGroup.ColorGrading, "Color grading",
                "Three-way grading is not implemented.",
                ["ColorGrading"],
                e => !e.ColorGrading.IsNeutral,
                e => e.ColorGrading.Reset()),
            new(EditControlGroup.Calibration, "Calibration",
                "Camera calibration is not available with the GreyCard engine.",
                ["Calibration"],
                e => !e.Calibration.IsNeutral,
                e => e.Calibration.Reset()),
            new(EditControlGroup.Grayscale, "Black & white",
                "Conversion and the grayscale mixer are not mapped.",
                ["ConvertToGrayscale", "GrayscaleMix"],
                e => e.ConvertToGrayscale || !e.GrayscaleMix.IsNeutral,
                e =>
                {
                    e.ConvertToGrayscale = false;
                    e.GrayscaleMix.Reset();
                }),
            new(EditControlGroup.Vignette, "Vignette",
                "Vignette is a post-LUT effect.",
                [
                    "Vignette", "VignetteMidpoint", "VignetteRoundness",
                    "VignetteFeather", "VignetteHighlights", "VignetteStyle"
                ],
                e => MathF.Abs(e.Vignette) > 0.01f ||
                     MathF.Abs(e.VignetteMidpoint - 50f) > 0.01f ||
                     MathF.Abs(e.VignetteRoundness) > 0.01f ||
                     MathF.Abs(e.VignetteFeather - 50f) > 0.01f ||
                     MathF.Abs(e.VignetteHighlights) > 0.01f ||
                     e.VignetteStyle != VignetteStyle.HighlightPriority,
                e =>
                {
                    e.Vignette = 0f;
                    e.VignetteMidpoint = 50f;
                    e.VignetteRoundness = 0f;
                    e.VignetteFeather = 50f;
                    e.VignetteHighlights = 0f;
                    e.VignetteStyle = VignetteStyle.HighlightPriority;
                }),
            new(EditControlGroup.Grain, "Grain",
                "Grain is a post-LUT effect; GreyCard uses its own grain fields.",
                [
                    "Grain", "GrainSize", "GrainAmount", "GrainSizeNumeric", "GrainRoughness",
                    "GreyCardGrainAmount", "GreyCardGrainSize", "GreyCardGrainRoughness",
                    "GreyCardGrainKind"
                ],
                e => e.Grain != EffectStrength.Off ||
                     MathF.Abs(e.GrainAmount) > 0.01f ||
                     MathF.Abs(e.GrainSizeNumeric - 25f) > 0.01f ||
                     MathF.Abs(e.GrainRoughness - 50f) > 0.01f ||
                     e.GrainSize != GrainSizeOption.Small ||
                     MathF.Abs(e.GreyCardGrainAmount) > 0.01f ||
                     MathF.Abs(e.GreyCardGrainSize - 0.5f) > 0.001f ||
                     MathF.Abs(e.GreyCardGrainRoughness - 0.5f) > 0.001f ||
                     e.GreyCardGrainKind != GrainKind.Cubic,
                e =>
                {
                    e.Grain = EffectStrength.Off;
                    e.GrainSize = GrainSizeOption.Small;
                    e.GrainAmount = 0f;
                    e.GrainSizeNumeric = 25f;
                    e.GrainRoughness = 50f;
                    e.GreyCardGrainAmount = 0f;
                    e.GreyCardGrainSize = 0.5f;
                    e.GreyCardGrainRoughness = 0.5f;
                    e.GreyCardGrainKind = GrainKind.Cubic;
                }),
            new(EditControlGroup.OpticalEffects, "Optical effects",
                "Diffusion, halation, bleach bypass and fade are not available with the GreyCard engine.",
                ["HighlightDiffusion", "Halation", "BleachBypass", "Fade"],
                e => MathF.Abs(e.HighlightDiffusion) > 0.01f ||
                     MathF.Abs(e.Halation) > 0.01f ||
                     MathF.Abs(e.BleachBypass) > 0.01f ||
                     MathF.Abs(e.Fade) > 0.01f,
                e =>
                {
                    e.HighlightDiffusion = 0f;
                    e.Halation = 0f;
                    e.BleachBypass = 0f;
                    e.Fade = 0f;
                }),
            new(EditControlGroup.Geometry, "Geometry",
                "Crop, quarter turns and flips.",
                [
                    "Rotation90Steps", "FlipHorizontal", "FlipVertical",
                    "CropLeft", "CropTop", "CropWidth", "CropHeight",
                    "CropAspectPreset", "CropCustomWidthRatio",
                    "CropCustomHeightRatio", "CropAspectPortrait"
                ],
                e => e.HasGeometryTransform,
                e =>
                {
                    e.Rotation90Steps = 0;
                    e.FlipHorizontal = false;
                    e.FlipVertical = false;
                    e.CropLeft = 0f;
                    e.CropTop = 0f;
                    e.CropWidth = 1f;
                    e.CropHeight = 1f;
                    e.CropAspectPreset = CropAspectRatioPreset.Original;
                    e.CropCustomWidthRatio = 4f;
                    e.CropCustomHeightRatio = 3f;
                    e.CropAspectPortrait = false;
                }),
            new(EditControlGroup.GeometryFine, "Straighten & perspective",
                "Upright detection, guided lines, rotate, aspect, scale and offset are not mapped.",
                [
                    "UprightMode", "PerspectiveGuides",
                    "UprightHomography", "PerspectiveRotate", "PerspectiveAspect",
                    "PerspectiveScale", "PerspectiveOffsetX", "PerspectiveOffsetY",
                    "PerspectiveConstrainCrop"
                ],
                e => e.UprightMode != UprightMode.Off ||
                     e.PerspectiveGuides.Count > 0 ||
                     e.UprightHomography != null ||
                     MathF.Abs(e.PerspectiveRotate) > 0.05f ||
                     MathF.Abs(e.PerspectiveAspect) > 0.05f ||
                     MathF.Abs(e.PerspectiveScale - 100f) > 0.1f ||
                     MathF.Abs(e.PerspectiveOffsetX) > 0.05f ||
                     MathF.Abs(e.PerspectiveOffsetY) > 0.05f,
                e =>
                {
                    e.UprightMode = UprightMode.Off;
                    e.PerspectiveGuides.Clear();
                    e.UprightHomography = null;
                    e.PerspectiveRotate = 0f;
                    e.PerspectiveAspect = 0f;
                    e.PerspectiveScale = 100f;
                    e.PerspectiveOffsetX = 0f;
                    e.PerspectiveOffsetY = 0f;
                    e.PerspectiveConstrainCrop = true;
                }),
            new(EditControlGroup.GeometryKeystone, "Straighten & keystone",
                "Fine rotation and the vertical/horizontal keystone.",
                ["StraightenAngleDeg", "PerspectiveVertical", "PerspectiveHorizontal"],
                e => MathF.Abs(e.StraightenAngleDeg) > 0.05f ||
                     MathF.Abs(e.PerspectiveVertical) > 0.05f ||
                     MathF.Abs(e.PerspectiveHorizontal) > 0.05f,
                e =>
                {
                    e.StraightenAngleDeg = 0f;
                    e.PerspectiveVertical = 0f;
                    e.PerspectiveHorizontal = 0f;
                }),
            new(EditControlGroup.LensCorrection, "Lens correction",
                "Lens correction follows the GreyCard engine's own lens database.",
                [
                    "LensCorrectionMode", "LensProfileMaker", "LensProfileModel", "LensLcpFile",
                    "LensCropFactor", "LensFocalLengthMm", "LensAperture",
                    "LensFixDistortion", "LensDistortionAmount",
                    "LensFixChromaticAberration", "LensFixVignetting",
                    "LensVignetteAmount", "LensManualDistortion", "LensManualCaRed",
                    "LensManualCaBlue", "LensManualVignette", "LensConstrainCrop"
                ],
                e => e.HasAnyLensCorrection,
                e =>
                {
                    e.LensCorrectionMode = LensCorrectionMode.Auto;
                    e.LensProfileMaker = null;
                    e.LensProfileModel = null;
                    e.LensLcpFile = null;
                    e.LensCropFactor = 1f;
                    e.LensFocalLengthMm = 35f;
                    e.LensAperture = 4f;
                    e.LensFixDistortion = true;
                    e.LensDistortionAmount = 100f;
                    e.LensFixChromaticAberration = true;
                    e.LensFixVignetting = true;
                    e.LensVignetteAmount = 100f;
                    e.LensManualDistortion = 0f;
                    e.LensManualCaRed = 0f;
                    e.LensManualCaBlue = 0f;
                    e.LensManualVignette = 0f;
                    e.LensConstrainCrop = true;
                }),
            new(EditControlGroup.Masks, "Masks",
                "Local masks follow the engine's mask support.",
                ["Masks"],
                e => e.Masks.Count > 0,
                e => e.Masks.Clear()),
            new(EditControlGroup.Retouch, "Retouch",
                "Spot removal, healing, clone and red-eye follow the engine's retouch support.",
                ["Spots", "RedEyes"],
                e => e.Spots.Count > 0 || e.RedEyes.Count > 0,
                e =>
                {
                    e.Spots.Clear();
                    e.RedEyes.Clear();
                }),
            new(EditControlGroup.LensBlur, "Lens blur",
                "Disc bokeh lens blur is not available with the GreyCard engine.",
                ["LensBlur"],
                e => e.LensBlur.Enabled ||
                     e.LensBlur.FocusStrokes.Count > 0 ||
                     e.LensBlur.BlurStrokes.Count > 0,
                e => e.LensBlur = new LensBlurSettings())
        ];

        private static readonly IReadOnlyDictionary<EditControlGroup, EditControlDefinition> _byGroup =
            All.ToDictionary(d => d.Group);

        public static EditControlDefinition Get(EditControlGroup group) =>
            _byGroup.TryGetValue(group, out var definition)
                ? definition
                : throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown control group.");

        public static string DisplayNames(IEnumerable<EditControlGroup> groups) =>
            string.Join(", ", groups.Select(g => Get(g).DisplayName));

        /// <summary>
        /// The copy an engine that cannot honor some groups may see: the
        /// unsupported fields are returned to their defaults, every
        /// supported field is untouched. The caller's edit is not
        /// modified, so switching back restores every value.
        /// </summary>
        public static RawEditParameters ClearUnsupported(
            RawEditParameters edit, RenderEngineControls controls)
        {
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(controls);
            if (!controls.HasDisabled)
            {
                return edit;
            }

            RawEditParameters copy = edit.Clone();
            foreach (EditControlDefinition definition in All)
            {
                if (!controls.IsEnabled(definition.Group))
                {
                    definition.Reset(copy);
                }
            }
            return copy;
        }

        /// <summary>The disabled groups whose fields this edit actually sets.</summary>
        public static IReadOnlyList<EditControlDefinition> Unapplied(
            RawEditParameters edit, RenderEngineControls controls)
        {
            ArgumentNullException.ThrowIfNull(edit);
            ArgumentNullException.ThrowIfNull(controls);
            return All
                .Where(d => !controls.IsEnabled(d.Group) && d.IsModified(edit))
                .ToList();
        }
    }
}