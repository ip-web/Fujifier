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

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class CopySettingsMask : ObservableObject
    {
        private bool _whiteBalance = true;
        private bool _tone = true;
        private bool _filmAndLut = true;
        private bool? _filmEffects;
        private bool _colorEffects = true;
        private bool _hslMixer = true;
        private bool _pointColor = true;
        private bool _colorGrading = true;
        private bool _calibration = true;
        private bool _blackAndWhiteMix = true;
        private bool _detailAndGrain = true;
        private bool _toneCurves = true;
        private bool _optics = false;
        private bool _transformAndCrop = false;
        private bool _masks = false;

        public bool WhiteBalance { get => _whiteBalance; set => SetProperty(ref _whiteBalance, value); }
        public bool Tone { get => _tone; set => SetProperty(ref _tone, value); }
        public bool FilmAndLut
        {
            get => _filmAndLut;
            set
            {
                // A mask that never chose a film-effects value follows this
                // one, so the checkbox must follow it on screen too.
                if (SetProperty(ref _filmAndLut, value) && _filmEffects == null)
                {
                    OnPropertyChanged(nameof(FilmEffects));
                }
            }
        }
        /// <summary>The linear-light film effects (halation, diffusion and
        /// the white-balance crossover). Its own group so a saved recipe can
        /// carry just them without the film simulation or the LUT.</summary>
        [JsonIgnore]
        public bool FilmEffects
        {
            get => _filmEffects ?? FilmAndLut;
            set
            {
                if ((_filmEffects ?? FilmAndLut) == value) return;
                _filmEffects = value;
                OnPropertyChanged();
            }
        }
        /// <summary>The persisted form of <see cref="FilmEffects"/>. Null
        /// means the mask predates the group: it keeps following
        /// <see cref="FilmAndLut"/>, so an old mask copies the film block
        /// exactly when it copied Film &amp; LUT. Omitted while null.</summary>
        [JsonPropertyName("FilmEffects")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? FilmEffectsSerialized
        {
            get => _filmEffects;
            set => _filmEffects = value;
        }
        public bool ColorEffects { get => _colorEffects; set => SetProperty(ref _colorEffects, value); }
        public bool HslMixer { get => _hslMixer; set => SetProperty(ref _hslMixer, value); }
        public bool PointColor { get => _pointColor; set => SetProperty(ref _pointColor, value); }
        public bool ColorGrading { get => _colorGrading; set => SetProperty(ref _colorGrading, value); }
        public bool Calibration { get => _calibration; set => SetProperty(ref _calibration, value); }
        public bool BlackAndWhiteMix { get => _blackAndWhiteMix; set => SetProperty(ref _blackAndWhiteMix, value); }
        public bool DetailAndGrain { get => _detailAndGrain; set => SetProperty(ref _detailAndGrain, value); }
        public bool ToneCurves { get => _toneCurves; set => SetProperty(ref _toneCurves, value); }
        public bool Optics { get => _optics; set => SetProperty(ref _optics, value); }
        public bool TransformAndCrop { get => _transformAndCrop; set => SetProperty(ref _transformAndCrop, value); }
        public bool Masks { get => _masks; set => SetProperty(ref _masks, value); }

        public CopySettingsMask Clone() => (CopySettingsMask)MemberwiseClone();

        public void SetAll(bool value)
        {
            WhiteBalance = value;
            Tone = value;
            FilmAndLut = value;
            FilmEffects = value;
            ColorEffects = value;
            HslMixer = value;
            PointColor = value;
            ColorGrading = value;
            Calibration = value;
            BlackAndWhiteMix = value;
            DetailAndGrain = value;
            ToneCurves = value;
            Optics = value;
            TransformAndCrop = value;
            Masks = value;
        }

        public static void ApplySelectedGroups(
            RawEditParameters src,
            RawEditParameters dst,
            CopySettingsMask mask,
            float targetAsShotKelvin = 5500f,
            float targetAsShotTint = 0f)
        {
            if (mask.FilmAndLut)
            {
                dst.FilmProfile = src.FilmProfile;
                dst.CustomLutId = src.CustomLutId;
                dst.LutStrength = src.LutStrength;
                dst.MonoFilter = src.MonoFilter;
            }
            if (mask.FilmEffects)
            {
                dst.Film = src.Film.Clone();
            }
            if (mask.WhiteBalance)
            {
                dst.WhiteBalance = src.WhiteBalance;
                if (src.WhiteBalance == WhiteBalancePreset.AsShot)
                {
                    dst.TemperatureKelvin = targetAsShotKelvin;
                    dst.Tint = targetAsShotTint;
                }
                else
                {
                    dst.TemperatureKelvin = src.TemperatureKelvin;
                    dst.Tint = src.Tint;
                }
                dst.WbShiftRed = src.WbShiftRed;
                dst.WbShiftBlue = src.WbShiftBlue;
            }
            if (mask.Tone)
            {
                dst.ExposureEv = src.ExposureEv;
                dst.Contrast = src.Contrast;
                dst.Highlights = src.Highlights;
                dst.Shadows = src.Shadows;
                dst.Whites = src.Whites;
                dst.Blacks = src.Blacks;
                dst.DynamicRange = src.DynamicRange;
                dst.GreyCardDynamicRange = src.GreyCardDynamicRange;
            }
            if (mask.ColorEffects)
            {
                dst.Saturation = src.Saturation;
                dst.Vibrance = src.Vibrance;
                dst.ColorChrome = src.ColorChrome;
                dst.ColorChromeBlue = src.ColorChromeBlue;
                dst.Clarity = src.Clarity;
                dst.Texture = src.Texture;
                dst.Structure = src.Structure;
                dst.Defringe = src.Defringe;
                dst.Dehaze = src.Dehaze;
                dst.Vignette = src.Vignette;
                dst.VignetteMidpoint = src.VignetteMidpoint;
                dst.VignetteRoundness = src.VignetteRoundness;
                dst.VignetteFeather = src.VignetteFeather;
                dst.VignetteHighlights = src.VignetteHighlights;
                dst.VignetteStyle = src.VignetteStyle;
            }
            if (mask.HslMixer)
            {
                dst.ColorMixer = src.ColorMixer.Clone();
            }
            if (mask.PointColor)
            {
                dst.PointColors = src.PointColors.Select(p => p.Clone()).ToList();
            }
            if (mask.ColorGrading)
            {
                dst.ColorGrading = src.ColorGrading.Clone();
            }
            if (mask.Calibration)
            {
                dst.Calibration = src.Calibration.Clone();
            }
            if (mask.BlackAndWhiteMix)
            {
                dst.ConvertToGrayscale = src.ConvertToGrayscale;
                dst.GrayscaleMix = src.GrayscaleMix.Clone();
            }
            if (mask.DetailAndGrain)
            {
                dst.Sharpness = src.Sharpness;
                dst.SharpenRadius = src.SharpenRadius;
                dst.SharpenDetail = src.SharpenDetail;
                dst.SharpenMasking = src.SharpenMasking;
                dst.NoiseReduction = src.NoiseReduction;
                dst.NoiseReductionDetail = src.NoiseReductionDetail;
                dst.NoiseReductionContrast = src.NoiseReductionContrast;
                dst.ColorNoiseReduction = src.ColorNoiseReduction;
                dst.ColorNoiseReductionDetail = src.ColorNoiseReductionDetail;
                dst.ColorNoiseReductionSmoothness = src.ColorNoiseReductionSmoothness;
                dst.RemoveHotPixels = src.RemoveHotPixels;
                dst.Grain = src.Grain;
                dst.GrainSize = src.GrainSize;
                dst.GrainAmount = src.GrainAmount;
                dst.GrainSizeNumeric = src.GrainSizeNumeric;
                dst.GrainRoughness = src.GrainRoughness;
                dst.GreyCardSharpenAmount = src.GreyCardSharpenAmount;
                dst.GreyCardSharpenRadius = src.GreyCardSharpenRadius;
                dst.GreyCardSharpenThreshold = src.GreyCardSharpenThreshold;
                dst.GreyCardCaptureSharpenEnabled = src.GreyCardCaptureSharpenEnabled;
                dst.GreyCardCaptureSharpenAutoRadius = src.GreyCardCaptureSharpenAutoRadius;
                dst.GreyCardCaptureSharpenRadius = src.GreyCardCaptureSharpenRadius;
                dst.GreyCardCaptureSharpenIterations = src.GreyCardCaptureSharpenIterations;
                dst.GreyCardCaptureSharpenAutoThreshold = src.GreyCardCaptureSharpenAutoThreshold;
                dst.GreyCardCaptureSharpenThreshold = src.GreyCardCaptureSharpenThreshold;
                dst.GreyCardNoiseEnabled = src.GreyCardNoiseEnabled;
                dst.GreyCardNoiseStrength = src.GreyCardNoiseStrength;
                dst.GreyCardGrainAmount = src.GreyCardGrainAmount;
                dst.GreyCardGrainSize = src.GreyCardGrainSize;
                dst.GreyCardGrainRoughness = src.GreyCardGrainRoughness;
                dst.GreyCardGrainKind = src.GreyCardGrainKind;
            }
            if (mask.ToneCurves)
            {
                dst.ParametricCurve = src.ParametricCurve.Clone();
                dst.CurveRgb = new List<ToneCurvePoint>(src.CurveRgb);
                dst.CurveRed = new List<ToneCurvePoint>(src.CurveRed);
                dst.CurveGreen = new List<ToneCurvePoint>(src.CurveGreen);
                dst.CurveBlue = new List<ToneCurvePoint>(src.CurveBlue);
            }
            if (mask.Optics)
            {
                dst.LensCorrectionMode = src.LensCorrectionMode;
                dst.LensFixDistortion = src.LensFixDistortion;
                dst.LensDistortionAmount = src.LensDistortionAmount;
                dst.LensFixChromaticAberration = src.LensFixChromaticAberration;
                dst.LensFixVignetting = src.LensFixVignetting;
                dst.LensVignetteAmount = src.LensVignetteAmount;
                dst.LensManualDistortion = src.LensManualDistortion;
                dst.LensManualCaRed = src.LensManualCaRed;
                dst.LensManualCaBlue = src.LensManualCaBlue;
                dst.LensManualVignette = src.LensManualVignette;
                dst.LensConstrainCrop = src.LensConstrainCrop;
            }
            if (mask.TransformAndCrop)
            {
                dst.Rotation90Steps = src.Rotation90Steps;
                dst.FlipHorizontal = src.FlipHorizontal;
                dst.FlipVertical = src.FlipVertical;
                dst.StraightenAngleDeg = src.StraightenAngleDeg;
                dst.UprightMode = src.UprightMode;
                dst.PerspectiveGuides = new List<PerspectiveGuide>(src.PerspectiveGuides);
                dst.UprightHomography = src.UprightHomography != null ? (float[])src.UprightHomography.Clone() : null;
                dst.PerspectiveVertical = src.PerspectiveVertical;
                dst.PerspectiveHorizontal = src.PerspectiveHorizontal;
                dst.PerspectiveRotate = src.PerspectiveRotate;
                dst.PerspectiveAspect = src.PerspectiveAspect;
                dst.PerspectiveScale = src.PerspectiveScale;
                dst.PerspectiveOffsetX = src.PerspectiveOffsetX;
                dst.PerspectiveOffsetY = src.PerspectiveOffsetY;
                dst.PerspectiveConstrainCrop = src.PerspectiveConstrainCrop;
                dst.CropLeft = src.CropLeft;
                dst.CropTop = src.CropTop;
                dst.CropWidth = src.CropWidth;
                dst.CropHeight = src.CropHeight;
                dst.CropAspectPreset = src.CropAspectPreset;
                dst.CropCustomWidthRatio = src.CropCustomWidthRatio;
                dst.CropCustomHeightRatio = src.CropCustomHeightRatio;
                dst.CropAspectPortrait = src.CropAspectPortrait;
            }
            if (mask.Masks)
            {
                dst.Masks = src.Masks.Select(m => m.Clone()).ToList();
            }
        }
    }
    }
