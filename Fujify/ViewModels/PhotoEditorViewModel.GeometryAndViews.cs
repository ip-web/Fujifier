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
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public enum CropOverlayType
    {
        Thirds,
        Grid,
        GoldenRatio,
        Diagonal,
        GoldenSpiral
    }

    public enum BeforeAfterViewMode
    {
        Off,
        SplitWipe,
        SideBySide,
        TopBottom
    }

    public enum EditorViewportMode
    {
        Loupe,
        Compare,
        Reference,
        Survey
    }

    public sealed class CopySettingsMask : ObservableObject
    {
        private bool _whiteBalance = true;
        private bool _tone = true;
        private bool _filmAndLut = true;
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
        public bool FilmAndLut { get => _filmAndLut; set => SetProperty(ref _filmAndLut, value); }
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

    public sealed partial class PhotoEditorViewModel
    {
        private CopySettingsMask? _copiedMask;
        private bool _isAutoSyncPropagating;

        public CopySettingsMask CopySelection { get; } = new();

        public ICommand FlipHorizontalPixelsCommand { get; private set; } = null!;
        public ICommand FlipVerticalPixelsCommand { get; private set; } = null!;
        public ICommand ToggleStraightenLineToolCommand { get; private set; } = null!;
        public ICommand AutoStraightenCommand { get; private set; } = null!;
        public ICommand CycleCropOverlayCommand { get; private set; } = null!;
        public ICommand SetUprightModeCommand { get; private set; } = null!;
        public ICommand ClearPerspectiveGuidesCommand { get; private set; } = null!;
        public ICommand ResetPerspectiveCommand { get; private set; } = null!;

        public ICommand OpenCopySettingsModalCommand { get; private set; } = null!;
        public ICommand CloseCopySettingsModalCommand { get; private set; } = null!;
        public ICommand SelectAllCopyGroupsCommand { get; private set; } = null!;
        public ICommand SelectNoneCopyGroupsCommand { get; private set; } = null!;
        public ICommand ConfirmCopySettingsCommand { get; private set; } = null!;
        public ICommand SyncToBatchCommand { get; private set; } = null!;

        public ICommand CycleBeforeAfterModeCommand { get; private set; } = null!;
        public ICommand SetBeforeAfterModeCommand { get; private set; } = null!;
        public ICommand SetViewportModeCommand { get; private set; } = null!;
        public ICommand SwapComparePhotosCommand { get; private set; } = null!;
        public ICommand MakeSelectFromCandidateCommand { get; private set; } = null!;
        public ICommand SetActiveAsReferenceCommand { get; private set; } = null!;

        private void InitGeometryAndViewCommands()
        {
            FlipHorizontalPixelsCommand = new RelayCommand(ExecuteFlipHorizontal, () => SelectedPhoto != null);
            FlipVerticalPixelsCommand = new RelayCommand(ExecuteFlipVertical, () => SelectedPhoto != null);
            ToggleStraightenLineToolCommand = new RelayCommand(() => IsStraightenLineToolActive = !IsStraightenLineToolActive, () => SelectedPhoto != null);
            AutoStraightenCommand = new RelayCommand(ExecuteAutoStraighten, () => _activeDecodedRaw != null);
            CycleCropOverlayCommand = new RelayCommand(() =>
            {
                CropOverlay = CropOverlay switch
                {
                    CropOverlayType.Thirds => CropOverlayType.Grid,
                    CropOverlayType.Grid => CropOverlayType.GoldenRatio,
                    CropOverlayType.GoldenRatio => CropOverlayType.Diagonal,
                    CropOverlayType.Diagonal => CropOverlayType.GoldenSpiral,
                    _ => CropOverlayType.Thirds
                };
            });
            SetUprightModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<UprightMode>(val, true, out var mode))
                {
                    ApplyUprightMode(mode);
                }
            });
            ClearPerspectiveGuidesCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null) return;
                RecordUndoBeforeMutation(nameof(ClearPerspectiveGuidesCommand), discrete: true);
                CurrentEdit.PerspectiveGuides.Clear();
                if (CurrentEdit.UprightMode == UprightMode.Guided)
                {
                    CurrentEdit.UprightHomography = null;
                }
                OnPropertyChanged(nameof(PerspectiveGuidesCount));
                ScheduleRender(immediate: false, skipDebounce: true);
            });
            ResetPerspectiveCommand = new RelayCommand(ExecuteResetPerspective, () => SelectedPhoto != null);

            OpenCopySettingsModalCommand = new RelayCommand(() => IsCopySettingsModalOpen = true, () => SelectedPhoto != null);
            CloseCopySettingsModalCommand = new RelayCommand(() => IsCopySettingsModalOpen = false);
            SelectAllCopyGroupsCommand = new RelayCommand(() => CopySelection.SetAll(true));
            SelectNoneCopyGroupsCommand = new RelayCommand(() => CopySelection.SetAll(false));
            ConfirmCopySettingsCommand = new RelayCommand(ExecuteConfirmSelectiveCopy, () => SelectedPhoto != null);
            SyncToBatchCommand = new RelayCommand(() => ExecuteSyncSelectedToAllOpenPhotos(discreteUndo: true), () => HasMultiplePhotos && SelectedPhoto != null);

            CycleBeforeAfterModeCommand = new RelayCommand(() =>
            {
                BeforeAfterMode = BeforeAfterMode switch
                {
                    BeforeAfterViewMode.Off => BeforeAfterViewMode.SplitWipe,
                    BeforeAfterViewMode.SplitWipe => BeforeAfterViewMode.SideBySide,
                    BeforeAfterViewMode.SideBySide => BeforeAfterViewMode.TopBottom,
                    _ => BeforeAfterViewMode.Off
                };
            }, () => _activeDecodedRaw != null);

            SetBeforeAfterModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<BeforeAfterViewMode>(val, true, out var m))
                {
                    BeforeAfterMode = m;
                }
            }, _ => _activeDecodedRaw != null);

            SetViewportModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<EditorViewportMode>(val, true, out var m))
                {
                    ViewportMode = m;
                }
            }, _ => HasPhotos);

            SwapComparePhotosCommand = new RelayCommand(ExecuteSwapComparePhotos, () => HasMultiplePhotos);
            MakeSelectFromCandidateCommand = new RelayCommand(ExecuteMakeSelectFromCandidate, () => CompareCandidatePhoto != null);
            SetActiveAsReferenceCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null) return;
                ReferencePhoto = SelectedPhoto;
                _ = RenderSecondaryPaneAsync(SelectedPhoto, isReferencePane: true);
                StatusMessage = $"Pinned '{SelectedPhoto.FileName}' as Reference.";
            }, () => SelectedPhoto != null);
        }

        private void NotifyGeometryAndViewCommandStates()
        {
            (FlipHorizontalPixelsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (FlipVerticalPixelsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ToggleStraightenLineToolCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (AutoStraightenCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetPerspectiveCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (OpenCopySettingsModalCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ConfirmCopySettingsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SyncToBatchCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (CycleBeforeAfterModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SetBeforeAfterModeCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (SetViewportModeCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (SwapComparePhotosCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (MakeSelectFromCandidateCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SetActiveAsReferenceCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }

        // ---- Pixel Flip, Interactive Straighten Line Tool & Crop Overlay ----

        public bool FlipHorizontal => CurrentEdit.FlipHorizontal;
        public bool FlipVertical => CurrentEdit.FlipVertical;

        private void ExecuteFlipHorizontal()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteFlipHorizontal), discrete: true);
            CurrentEdit.FlipHorizontal = !CurrentEdit.FlipHorizontal;
            if (CurrentEdit.HasCrop)
            {
                CurrentEdit.CropLeft = Math.Clamp(1f - (CurrentEdit.CropLeft + CurrentEdit.CropWidth), 0f, 1f - CurrentEdit.CropWidth);
            }
            ClearLensRawCaches();
            OnPropertyChanged(nameof(FlipHorizontal));
            RaiseCropBindings();
            ScheduleRender(immediate: true, skipDebounce: true);
        }

        private void ExecuteFlipVertical()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteFlipVertical), discrete: true);
            CurrentEdit.FlipVertical = !CurrentEdit.FlipVertical;
            if (CurrentEdit.HasCrop)
            {
                CurrentEdit.CropTop = Math.Clamp(1f - (CurrentEdit.CropTop + CurrentEdit.CropHeight), 0f, 1f - CurrentEdit.CropHeight);
            }
            ClearLensRawCaches();
            OnPropertyChanged(nameof(FlipVertical));
            RaiseCropBindings();
            ScheduleRender(immediate: true, skipDebounce: true);
        }

        private CropOverlayType _cropOverlay = CropOverlayType.Thirds;
        public CropOverlayType CropOverlay
        {
            get => _cropOverlay;
            set
            {
                if (SetProperty(ref _cropOverlay, value))
                {
                    OnPropertyChanged(nameof(CropOverlayLabel));
                }
            }
        }
        public string CropOverlayLabel => CropOverlay switch
        {
            CropOverlayType.Grid => "Grid",
            CropOverlayType.GoldenRatio => "Phi",
            CropOverlayType.Diagonal => "Diag",
            CropOverlayType.GoldenSpiral => "Spiral",
            _ => "3x3"
        };

        private bool _isStraightenLineToolActive;
        public bool IsStraightenLineToolActive
        {
            get => _isStraightenLineToolActive;
            set => SetProperty(ref _isStraightenLineToolActive, value);
        }

        private void ExecuteAutoStraighten()
        {
            if (SelectedPhoto == null || _activeDecodedRaw == null) return;
            var src = GetOrComputeTransformedRaw(SelectedPhoto, _activeDecodedRaw, CurrentEdit, isFull: false, applyCrop: false, applyStraighten: false);
            float detected = PerspectiveSolver.EstimateAutoStraightenDeg(src);
            if (MathF.Abs(detected) < 0.05f)
            {
                StatusMessage = "Auto Straighten found the image already level.";
                return;
            }
            RecordUndoBeforeMutation(nameof(ExecuteAutoStraighten), discrete: true);
            CurrentEdit.StraightenAngleDeg = Math.Clamp(detected, -45f, 45f);
            ClearLensRawCaches();
            RaiseCropBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = $"Auto Straightened {detected:+0.0;-0.0;0.0}°.";
        }

        public void ApplyStraightenLineNormalized(float x1, float y1, float x2, float y2)
        {
            if (SelectedPhoto == null) return;
            double normLenSq = (x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1);
            if (normLenSq < 1e-4) return;
            int w = ReferencePixelWidth > 0 ? ReferencePixelWidth : 1000;
            int h = ReferencePixelHeight > 0 ? ReferencePixelHeight : 1000;
            double dx = (x2 - x1) * w;
            double dy = (y2 - y1) * h;
            if (ReferencePixelWidth > 0 && dx * dx + dy * dy < 16.0) return;

            double rawDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
            // Snap deviation relative to nearest horizontal (0 / ±180) or vertical (±90)
            double deltaDeg;
            double absDeg = Math.Abs(rawDeg);
            if (absDeg <= 45.0) deltaDeg = -rawDeg;
            else if (absDeg >= 135.0) deltaDeg = rawDeg > 0 ? (180.0 - rawDeg) : (-180.0 - rawDeg);
            else deltaDeg = rawDeg > 0 ? (90.0 - rawDeg) : (-90.0 - rawDeg);

            float next = Math.Clamp(CurrentEdit.StraightenAngleDeg + (float)deltaDeg, -45f, 45f);
            RecordUndoBeforeMutation(nameof(ApplyStraightenLineNormalized), discrete: true);
            CurrentEdit.StraightenAngleDeg = next;
            IsStraightenLineToolActive = false;
            ClearLensRawCaches();
            RaiseCropBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        // ---- Upright & Manual Perspective Transform ----

        public UprightMode UprightMode => CurrentEdit.UprightMode;
        public bool IsUprightOff => UprightMode == UprightMode.Off;
        public bool IsUprightAuto => UprightMode == UprightMode.Auto;
        public bool IsUprightLevel => UprightMode == UprightMode.Level;
        public bool IsUprightVertical => UprightMode == UprightMode.Vertical;
        public bool IsUprightFull => UprightMode == UprightMode.Full;
        public bool IsUprightGuided => UprightMode == UprightMode.Guided;
        public int PerspectiveGuidesCount => CurrentEdit.PerspectiveGuides.Count;

        public float PerspectiveVertical
        {
            get => CurrentEdit.PerspectiveVertical;
            set => UpdatePerspectiveParam(p => p.PerspectiveVertical = Math.Clamp(value, -100f, 100f), nameof(PerspectiveVertical));
        }

        public float PerspectiveHorizontal
        {
            get => CurrentEdit.PerspectiveHorizontal;
            set => UpdatePerspectiveParam(p => p.PerspectiveHorizontal = Math.Clamp(value, -100f, 100f), nameof(PerspectiveHorizontal));
        }

        public float PerspectiveRotate
        {
            get => CurrentEdit.PerspectiveRotate;
            set => UpdatePerspectiveParam(p => p.PerspectiveRotate = Math.Clamp(value, -45f, 45f), nameof(PerspectiveRotate));
        }

        public float PerspectiveAspect
        {
            get => CurrentEdit.PerspectiveAspect;
            set => UpdatePerspectiveParam(p => p.PerspectiveAspect = Math.Clamp(value, -100f, 100f), nameof(PerspectiveAspect));
        }

        public float PerspectiveScale
        {
            get => CurrentEdit.PerspectiveScale;
            set => UpdatePerspectiveParam(p => p.PerspectiveScale = Math.Clamp(value, 50f, 200f), nameof(PerspectiveScale));
        }

        public float PerspectiveOffsetX
        {
            get => CurrentEdit.PerspectiveOffsetX;
            set => UpdatePerspectiveParam(p => p.PerspectiveOffsetX = Math.Clamp(value, -100f, 100f), nameof(PerspectiveOffsetX));
        }

        public float PerspectiveOffsetY
        {
            get => CurrentEdit.PerspectiveOffsetY;
            set => UpdatePerspectiveParam(p => p.PerspectiveOffsetY = Math.Clamp(value, -100f, 100f), nameof(PerspectiveOffsetY));
        }

        public bool PerspectiveConstrainCrop
        {
            get => CurrentEdit.PerspectiveConstrainCrop;
            set => UpdatePerspectiveParam(p => p.PerspectiveConstrainCrop = value, nameof(PerspectiveConstrainCrop));
        }

        private void UpdatePerspectiveParam(Action<RawEditParameters> mutator, string propName)
        {
            if (SelectedPhoto == null) return;
            ClearLensRawCaches();
            UpdateEditParam(mutator, propName);
        }

        public void ApplyUprightMode(UprightMode mode)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ApplyUprightMode), discrete: true);
            CurrentEdit.UprightMode = mode;

            if (mode == UprightMode.Off)
            {
                CurrentEdit.UprightHomography = null;
            }
            else if (_activeDecodedRaw != null)
            {
                var optical = GetOrComputeLensCorrectedRaw(SelectedPhoto, _activePreviewRaw ?? _activeDecodedRaw, CurrentEdit, isFull: false);
                CurrentEdit.UprightHomography = PerspectiveSolver.SolveUprightHomography(optical, mode, CurrentEdit.PerspectiveGuides);
            }

            ClearLensRawCaches();
            RaisePerspectiveBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        public void AddPerspectiveGuideNormalized(float x1, float y1, float x2, float y2)
        {
            if (SelectedPhoto == null) return;
            if ((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1) < 0.0004f) return;

            RecordUndoBeforeMutation(nameof(AddPerspectiveGuideNormalized), discrete: true);
            if (CurrentEdit.PerspectiveGuides.Count >= 4)
            {
                CurrentEdit.PerspectiveGuides.RemoveAt(0);
            }
            CurrentEdit.PerspectiveGuides.Add(new PerspectiveGuide(
                Math.Clamp(x1, 0f, 1f), Math.Clamp(y1, 0f, 1f),
                Math.Clamp(x2, 0f, 1f), Math.Clamp(y2, 0f, 1f)));
            CurrentEdit.UprightMode = UprightMode.Guided;

            if (_activeDecodedRaw != null)
            {
                var optical = GetOrComputeLensCorrectedRaw(SelectedPhoto, _activePreviewRaw ?? _activeDecodedRaw, CurrentEdit, isFull: false);
                CurrentEdit.UprightHomography = PerspectiveSolver.SolveUprightHomography(optical, UprightMode.Guided, CurrentEdit.PerspectiveGuides);
            }

            ClearLensRawCaches();
            RaisePerspectiveBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void ExecuteResetPerspective()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetPerspective), discrete: true);
            CurrentEdit.UprightMode = UprightMode.Off;
            CurrentEdit.PerspectiveGuides.Clear();
            CurrentEdit.UprightHomography = null;
            CurrentEdit.PerspectiveVertical = 0f;
            CurrentEdit.PerspectiveHorizontal = 0f;
            CurrentEdit.PerspectiveRotate = 0f;
            CurrentEdit.PerspectiveAspect = 0f;
            CurrentEdit.PerspectiveScale = 100f;
            CurrentEdit.PerspectiveOffsetX = 0f;
            CurrentEdit.PerspectiveOffsetY = 0f;
            ClearLensRawCaches();
            RaisePerspectiveBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaisePerspectiveBindings()
        {
            OnPropertyChanged(nameof(FlipHorizontal));
            OnPropertyChanged(nameof(FlipVertical));
            OnPropertyChanged(nameof(UprightMode));
            OnPropertyChanged(nameof(IsUprightOff));
            OnPropertyChanged(nameof(IsUprightAuto));
            OnPropertyChanged(nameof(IsUprightLevel));
            OnPropertyChanged(nameof(IsUprightVertical));
            OnPropertyChanged(nameof(IsUprightFull));
            OnPropertyChanged(nameof(IsUprightGuided));
            OnPropertyChanged(nameof(PerspectiveGuidesCount));
            OnPropertyChanged(nameof(PerspectiveVertical));
            OnPropertyChanged(nameof(PerspectiveHorizontal));
            OnPropertyChanged(nameof(PerspectiveRotate));
            OnPropertyChanged(nameof(PerspectiveAspect));
            OnPropertyChanged(nameof(PerspectiveScale));
            OnPropertyChanged(nameof(PerspectiveOffsetX));
            OnPropertyChanged(nameof(PerspectiveOffsetY));
            OnPropertyChanged(nameof(PerspectiveConstrainCrop));
        }

        // ---- Selective Copy / Paste & Auto Sync ----

        private bool _isCopySettingsModalOpen;
        public bool IsCopySettingsModalOpen
        {
            get => _isCopySettingsModalOpen;
            set => SetProperty(ref _isCopySettingsModalOpen, value);
        }

        private bool _isAutoSyncEnabled;
        public bool IsAutoSyncEnabled
        {
            get => _isAutoSyncEnabled;
            set
            {
                if (SetProperty(ref _isAutoSyncEnabled, value) && value && SelectedPhoto != null && HasMultiplePhotos)
                {
                    ExecuteSyncSelectedToAllOpenPhotos(discreteUndo: true);
                }
            }
        }

        private void ExecuteConfirmSelectiveCopy()
        {
            if (SelectedPhoto == null) return;
            _copiedRecipe = SelectedPhoto.EditParameters.Clone();
            _copiedMask = CopySelection.Clone();
            IsCopySettingsModalOpen = false;
            StatusMessage = "Copied selected edit categories.";
        }

        public void ExecuteSyncSelectedToAllOpenPhotos(bool discreteUndo = false)
        {
            if (SelectedPhoto == null || _isSyncingEnabledGuard) return;
            _isSyncingEnabledGuard = true;
            try
            {
                var src = SelectedPhoto.EditParameters;
                var mask = _copiedMask ?? CopySelection;
                bool onlySelected = HasMultiSelection;
                var targets = onlySelected
                    ? Photos.Where(p => p.IsSelected && !ReferenceEquals(p, SelectedPhoto))
                    : Photos.Where(p => !ReferenceEquals(p, SelectedPhoto));
                int count = 0;
                foreach (var photo in targets)
                {
                    if (discreteUndo)
                    {
                        photo.UndoHistory.Push(photo.EditParameters.Clone());
                        photo.RedoHistory.Clear();
                    }
                    CopySettingsMask.ApplySelectedGroups(src, photo.EditParameters, mask, photo.AsShotKelvin, photo.AsShotTint);
                    _catalogService.UpsertEntry(photo.FilePath, photo.EditParameters);
                    count++;
                }
                if (discreteUndo)
                {
                    StatusMessage = onlySelected
                        ? $"Synced selected edits to {count} selected photo(s)."
                        : $"Synced selected edits to {count} other photo(s).";
                }
            }
            finally
            {
                _isSyncingEnabledGuard = false;
            }
        }

        private bool _isSyncingEnabledGuard;

        private void PropagateAutoSyncIfEnabled()
        {
            if (!IsAutoSyncEnabled || _isAutoSyncPropagating || SelectedPhoto == null || !HasMultiplePhotos) return;
            _isAutoSyncPropagating = true;
            try
            {
                ExecuteSyncSelectedToAllOpenPhotos(discreteUndo: false);
            }
            finally
            {
                _isAutoSyncPropagating = false;
            }
        }

        // ---- Before/After Split & Compare / Reference / Survey Viewport Modes ----

        private BeforeAfterViewMode _beforeAfterMode = BeforeAfterViewMode.Off;
        public BeforeAfterViewMode BeforeAfterMode
        {
            get => _beforeAfterMode;
            set
            {
                if (SetProperty(ref _beforeAfterMode, value))
                {
                    OnPropertyChanged(nameof(IsBeforeAfterActive));
                    OnPropertyChanged(nameof(IsBeforeAfterSplitWipe));
                    OnPropertyChanged(nameof(IsBeforeAfterSideBySide));
                    OnPropertyChanged(nameof(IsBeforeAfterTopBottom));
                    OnPropertyChanged(nameof(BeforeAfterButtonLabel));
                    if (value != BeforeAfterViewMode.Off)
                    {
                        _ = EnsureBeforeBitmapAsync();
                    }
                }
            }
        }

        public bool IsBeforeAfterActive => BeforeAfterMode != BeforeAfterViewMode.Off;
        public bool IsBeforeAfterSplitWipe => BeforeAfterMode == BeforeAfterViewMode.SplitWipe;
        public bool IsBeforeAfterSideBySide => BeforeAfterMode == BeforeAfterViewMode.SideBySide;
        public bool IsBeforeAfterTopBottom => BeforeAfterMode == BeforeAfterViewMode.TopBottom;
        public string BeforeAfterButtonLabel => BeforeAfterMode switch
        {
            BeforeAfterViewMode.SplitWipe => "Split ◧",
            BeforeAfterViewMode.SideBySide => "Before | After",
            BeforeAfterViewMode.TopBottom => "Before / After",
            _ => "Before/After"
        };

        private float _splitWipePosition = 0.5f;
        public float SplitWipePosition
        {
            get => _splitWipePosition;
            set => SetProperty(ref _splitWipePosition, Math.Clamp(value, 0.02f, 0.98f));
        }

        private WriteableBitmap? _beforePreviewBitmap;
        public WriteableBitmap? BeforePreviewBitmap
        {
            get => _beforePreviewBitmap;
            set => SetProperty(ref _beforePreviewBitmap, value);
        }

        private async Task EnsureBeforeBitmapAsync()
        {
            var photo = SelectedPhoto;
            var raw = _activePreviewRaw ?? _activeDecodedRaw;
            if (photo == null || raw == null) return;

            var snapshot = photo.EditParameters.Clone();
            bool applyCrop = !IsCropMode;
            bool applyStraighten = !IsCropMode;
            var frame = await AuxiliaryPreviewEngine.RenderPreviewAsync(
                FujifyOpenImage.Wrap(raw, raw, hasFullResolution: false, sourcePath: null),
                snapshot, photo.BaseLiftEv, photo.AsShotKelvin, photo.AsShotTint,
                ApplyPreviewCapabilities(new RenderPreviewRequest(
                    ForceNeutralCompare: true,
                    IsCroppedCanvas: applyCrop,
                    ApplyStraighten: applyStraighten,
                    ApplyLensCorrection: false))).ConfigureAwait(false);
            var rendered = frame.ToRenderedPhotoResult();

            Dispatcher.UIThread.Post(() => BeforePreviewBitmap = CreateWriteableBitmap(rendered));
        }

        private EditorViewportMode _viewportMode = EditorViewportMode.Loupe;
        public EditorViewportMode ViewportMode
        {
            get => _viewportMode;
            set
            {
                if (SetProperty(ref _viewportMode, value))
                {
                    OnPropertyChanged(nameof(IsLoupeViewMode));
                    OnPropertyChanged(nameof(IsCompareViewMode));
                    OnPropertyChanged(nameof(IsReferenceViewMode));
                    OnPropertyChanged(nameof(IsSurveyViewMode));
                    RefreshSecondaryViewportMode();
                }
            }
        }
        public bool IsLoupeViewMode => ViewportMode == EditorViewportMode.Loupe;
        public bool IsCompareViewMode => ViewportMode == EditorViewportMode.Compare;
        public bool IsReferenceViewMode => ViewportMode == EditorViewportMode.Reference;
        public bool IsSurveyViewMode => ViewportMode == EditorViewportMode.Survey;

        private EditorPhotoItem? _compareCandidatePhoto;
        public EditorPhotoItem? CompareCandidatePhoto
        {
            get => _compareCandidatePhoto;
            set
            {
                if (SetProperty(ref _compareCandidatePhoto, value))
                {
                    OnPropertyChanged(nameof(CompareCandidateTitle));
                    NotifyGeometryAndViewCommandStates();
                }
            }
        }
        public string CompareCandidateTitle => CompareCandidatePhoto?.FileName ?? "Select candidate in filmstrip";

        private WriteableBitmap? _compareCandidateBitmap;
        public WriteableBitmap? CompareCandidateBitmap
        {
            get => _compareCandidateBitmap;
            set => SetProperty(ref _compareCandidateBitmap, value);
        }

        private EditorPhotoItem? _referencePhoto;
        public EditorPhotoItem? ReferencePhoto
        {
            get => _referencePhoto;
            set
            {
                if (SetProperty(ref _referencePhoto, value))
                {
                    OnPropertyChanged(nameof(ReferencePhotoTitle));
                }
            }
        }
        public string ReferencePhotoTitle => ReferencePhoto?.FileName ?? "No reference pinned";

        private WriteableBitmap? _referenceBitmap;
        public WriteableBitmap? ReferenceBitmap
        {
            get => _referenceBitmap;
            set => SetProperty(ref _referenceBitmap, value);
        }

        private void RefreshSecondaryViewportMode()
        {
            if (SelectedPhoto == null) return;
            if (ViewportMode == EditorViewportMode.Compare)
            {
                if (CompareCandidatePhoto == null || ReferenceEquals(CompareCandidatePhoto, SelectedPhoto))
                {
                    CompareCandidatePhoto = Photos.FirstOrDefault(p => !ReferenceEquals(p, SelectedPhoto)) ?? SelectedPhoto;
                }
                if (CompareCandidatePhoto != null)
                {
                    _ = RenderSecondaryPaneAsync(CompareCandidatePhoto, isReferencePane: false);
                }
            }
            else if (ViewportMode == EditorViewportMode.Reference)
            {
                ReferencePhoto ??= SelectedPhoto;
                _ = RenderSecondaryPaneAsync(ReferencePhoto, isReferencePane: true);
            }
        }

        private async Task RenderSecondaryPaneAsync(EditorPhotoItem target, bool isReferencePane)
        {
            try
            {
                using var openImage = await _renderEngineSeam.OpenAsync(
                    target.FilePath, new RenderOpenOptions(MaxEdge: 1400), CancellationToken.None).ConfigureAwait(false);
                if (!TryGetFujifyPixels(openImage, out _, out var decoded)) return;

                var p = target.EditParameters.Clone();
                float lift = await _renderEngineSeam.ComputeBaseLiftAsync(
                    target.FilePath, openImage, target.FujiDevelopmentDr, CancellationToken.None).ConfigureAwait(false);
                var (k, t) = WhiteBalanceMath.EstimateAsShotTemperatureAndTint(decoded.WbCoeffs, decoded.CamToSrgb);
                var frame = await AuxiliaryPreviewEngine.RenderPreviewAsync(
                    openImage,
                    p, lift, k, t,
                    ApplyPreviewCapabilities(new RenderPreviewRequest(
                        IsCroppedCanvas: true,
                        ApplyLensCorrection: false))).ConfigureAwait(false);
                var rendered = frame.ToRenderedPhotoResult();

                Dispatcher.UIThread.Post(() =>
                {
                    var bmp = CreateWriteableBitmap(rendered);
                    if (isReferencePane) ReferenceBitmap = bmp;
                    else CompareCandidateBitmap = bmp;
                });
            }
            catch { }
        }

        private void ExecuteSwapComparePhotos()
        {
            if (SelectedPhoto == null || CompareCandidatePhoto == null || ReferenceEquals(SelectedPhoto, CompareCandidatePhoto)) return;
            var oldSelect = SelectedPhoto;
            var oldCand = CompareCandidatePhoto;
            CompareCandidatePhoto = oldSelect;
            SelectedPhoto = oldCand;
            _ = RenderSecondaryPaneAsync(oldSelect, isReferencePane: false);
        }

        private void ExecuteMakeSelectFromCandidate()
        {
            if (CompareCandidatePhoto == null) return;
            SelectedPhoto = CompareCandidatePhoto;
        }

        private void RaiseGeometryAndViewBindings()
        {
            RaisePerspectiveBindings();
            NotifyGeometryAndViewCommandStates();
        }
    }
}
