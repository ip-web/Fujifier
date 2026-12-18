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
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public enum HslMixerChannel
    {
        Hue,
        Saturation,
        Luminance
    }

    public enum ColorGradingTab
    {
        ThreeWay,
        Shadows,
        Midtones,
        Highlights,
        Global
    }

    public sealed class PointColorSwatchViewModel : ObservableObject
    {
        public PointColorTarget Model { get; }
        public string Id => Model.Id;
        public string SwatchHex => Model.SwatchHex;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public PointColorSwatchViewModel(PointColorTarget model)
        {
            Model = model;
        }
    }

    public sealed partial class PhotoEditorViewModel
    {
        public ObservableCollection<PointColorSwatchViewModel> PointColorSwatches { get; } = new();

        public ICommand SetMixerChannelCommand { get; private set; } = null!;
        public ICommand ResetMixerCommand { get; private set; } = null!;
        public ICommand TogglePickPointColorCommand { get; private set; } = null!;
        public ICommand SelectPointColorSwatchCommand { get; private set; } = null!;
        public ICommand RemoveSelectedPointColorCommand { get; private set; } = null!;
        public ICommand ResetPointColorsCommand { get; private set; } = null!;
        public ICommand SetGradingTabCommand { get; private set; } = null!;
        public ICommand ResetGradingCommand { get; private set; } = null!;
        public ICommand SetVignetteStyleCommand { get; private set; } = null!;
        public ICommand ResetCalibrationCommand { get; private set; } = null!;
        public ICommand ResetGrayscaleMixCommand { get; private set; } = null!;

        private void InitColorAndDetailCommands()
        {
            SetMixerChannelCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<HslMixerChannel>(val, true, out var ch)) ActiveMixerChannel = ch;
            });
            ResetMixerCommand = new RelayCommand(ExecuteResetMixer, () => SelectedPhoto != null);
            TogglePickPointColorCommand = new RelayCommand(() =>
            {
                IsPickingPointColor = !IsPickingPointColor;
            }, () => SelectedPhoto != null);
            SelectPointColorSwatchCommand = new RelayCommand<PointColorSwatchViewModel>(sw =>
            {
                if (sw != null) SelectedPointColorSwatch = sw;
            });
            RemoveSelectedPointColorCommand = new RelayCommand(ExecuteRemoveSelectedPointColor, () => SelectedPointColorSwatch != null);
            ResetPointColorsCommand = new RelayCommand(ExecuteResetPointColors, () => PointColorSwatches.Count > 0);
            SetGradingTabCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<ColorGradingTab>(val, true, out var tab)) ActiveGradingTab = tab;
            });
            ResetGradingCommand = new RelayCommand(ExecuteResetGrading, () => SelectedPhoto != null);
            ResetCalibrationCommand = new RelayCommand(ExecuteResetCalibration, () => SelectedPhoto != null);
            ResetGrayscaleMixCommand = new RelayCommand(ExecuteResetGrayscaleMix, () => SelectedPhoto != null);
            SetVignetteStyleCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<VignetteStyle>(val, true, out var style)) VignetteStyle = style;
            });
        }

        private void NotifyColorAndDetailCommandStates()
        {
            (ResetMixerCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (TogglePickPointColorCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (RemoveSelectedPointColorCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetPointColorsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetGradingCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetCalibrationCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetGrayscaleMixCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }

        // ---- Texture & Expanded Vignette ----

        public float Texture
        {
            get => CurrentEdit.Texture;
            set => UpdateEditParam(p => p.Texture = Math.Clamp(value, -100f, 100f), nameof(Texture));
        }

        public float Structure
        {
            get => CurrentEdit.Structure;
            set => UpdateEditParam(p => p.Structure = Math.Clamp(value, -100f, 100f), nameof(Structure));
        }

        public float Defringe
        {
            get => CurrentEdit.Defringe;
            set => UpdateEditParam(p => p.Defringe = Math.Clamp(value, 0f, 100f), nameof(Defringe));
        }

        public float VignetteMidpoint
        {
            get => CurrentEdit.VignetteMidpoint;
            set => UpdateEditParam(p => p.VignetteMidpoint = Math.Clamp(value, 0f, 100f), nameof(VignetteMidpoint));
        }

        public float VignetteRoundness
        {
            get => CurrentEdit.VignetteRoundness;
            set => UpdateEditParam(p => p.VignetteRoundness = Math.Clamp(value, -100f, 100f), nameof(VignetteRoundness));
        }

        public float VignetteFeather
        {
            get => CurrentEdit.VignetteFeather;
            set => UpdateEditParam(p => p.VignetteFeather = Math.Clamp(value, 0f, 100f), nameof(VignetteFeather));
        }

        public float VignetteHighlights
        {
            get => CurrentEdit.VignetteHighlights;
            set => UpdateEditParam(p => p.VignetteHighlights = Math.Clamp(value, 0f, 100f), nameof(VignetteHighlights));
        }

        public VignetteStyle VignetteStyle
        {
            get => CurrentEdit.VignetteStyle;
            set
            {
                if (CurrentEdit.VignetteStyle != value)
                {
                    RecordUndoBeforeMutation(nameof(VignetteStyle), discrete: true);
                    CurrentEdit.VignetteStyle = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsVignetteHighlightPriority));
                    OnPropertyChanged(nameof(IsVignetteColorPriority));
                    OnPropertyChanged(nameof(IsVignettePaintOverlay));
                    ScheduleRender();
                }
            }
        }
        public bool IsVignetteHighlightPriority => VignetteStyle == VignetteStyle.HighlightPriority;
        public bool IsVignetteColorPriority => VignetteStyle == VignetteStyle.ColorPriority;
        public bool IsVignettePaintOverlay => VignetteStyle == VignetteStyle.PaintOverlay;
        public bool HasVignetteEnabled => MathF.Abs(Vignette) > 0.05f;

        // ---- Granular Sharpening, Noise Reduction & Grain ----

        public float SharpenRadius
        {
            get => CurrentEdit.SharpenRadius;
            set => UpdateEditParam(p => p.SharpenRadius = Math.Clamp(value, 0.5f, 3.0f), nameof(SharpenRadius));
        }

        public float SharpenDetail
        {
            get => CurrentEdit.SharpenDetail;
            set => UpdateEditParam(p => p.SharpenDetail = Math.Clamp(value, 0f, 100f), nameof(SharpenDetail));
        }

        public float SharpenMasking
        {
            get => CurrentEdit.SharpenMasking;
            set => UpdateEditParam(p => p.SharpenMasking = Math.Clamp(value, 0f, 100f), nameof(SharpenMasking));
        }

        public float NoiseReductionDetail
        {
            get => CurrentEdit.NoiseReductionDetail;
            set => UpdateEditParam(p => p.NoiseReductionDetail = Math.Clamp(value, 0f, 100f), nameof(NoiseReductionDetail));
        }

        public float NoiseReductionContrast
        {
            get => CurrentEdit.NoiseReductionContrast;
            set => UpdateEditParam(p => p.NoiseReductionContrast = Math.Clamp(value, 0f, 100f), nameof(NoiseReductionContrast));
        }

        public float ColorNoiseReduction
        {
            get => CurrentEdit.ColorNoiseReduction;
            set => UpdateEditParam(p => p.ColorNoiseReduction = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReduction));
        }

        public float ColorNoiseReductionDetail
        {
            get => CurrentEdit.ColorNoiseReductionDetail;
            set => UpdateEditParam(p => p.ColorNoiseReductionDetail = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReductionDetail));
        }

        public float ColorNoiseReductionSmoothness
        {
            get => CurrentEdit.ColorNoiseReductionSmoothness;
            set => UpdateEditParam(p => p.ColorNoiseReductionSmoothness = Math.Clamp(value, 0f, 100f), nameof(ColorNoiseReductionSmoothness));
        }

        public bool RemoveHotPixels
        {
            get => CurrentEdit.RemoveHotPixels;
            set => UpdateEditParam(p => p.RemoveHotPixels = value, nameof(RemoveHotPixels));
        }

        public float GrainAmount
        {
            get => CurrentEdit.GrainAmount;
            set => UpdateEditParam(p =>
            {
                float clamped = Math.Clamp(value, 0f, 100f);
                p.GrainAmount = clamped;
                p.Grain = clamped <= 0.5f ? EffectStrength.Off : clamped < 48f ? EffectStrength.Weak : EffectStrength.Strong;
            }, nameof(GrainAmount));
        }

        public float GrainSizeNumeric
        {
            get => CurrentEdit.GrainSizeNumeric;
            set => UpdateEditParam(p =>
            {
                float clamped = Math.Clamp(value, 0f, 100f);
                p.GrainSizeNumeric = clamped;
                p.GrainSize = clamped >= 50f ? GrainSizeOption.Large : GrainSizeOption.Small;
            }, nameof(GrainSizeNumeric));
        }

        public float GrainRoughness
        {
            get => CurrentEdit.GrainRoughness;
            set => UpdateEditParam(p => p.GrainRoughness = Math.Clamp(value, 0f, 100f), nameof(GrainRoughness));
        }

        // ---- 8-Band HSL Color Mixer ----

        private HslMixerChannel _activeMixerChannel = HslMixerChannel.Saturation;
        public HslMixerChannel ActiveMixerChannel
        {
            get => _activeMixerChannel;
            set
            {
                if (SetProperty(ref _activeMixerChannel, value))
                {
                    RaiseMixerBandBindings();
                    OnPropertyChanged(nameof(IsMixerHue));
                    OnPropertyChanged(nameof(IsMixerSat));
                    OnPropertyChanged(nameof(IsMixerLum));
                }
            }
        }
        public bool IsMixerHue => ActiveMixerChannel == HslMixerChannel.Hue;
        public bool IsMixerSat => ActiveMixerChannel == HslMixerChannel.Saturation;
        public bool IsMixerLum => ActiveMixerChannel == HslMixerChannel.Luminance;

        private float GetMixerBandValue(int idx)
        {
            var band = CurrentEdit.ColorMixer.GetBand(idx);
            return ActiveMixerChannel switch
            {
                HslMixerChannel.Hue => band.Hue,
                HslMixerChannel.Saturation => band.Saturation,
                _ => band.Luminance
            };
        }

        private void SetMixerBandValue(int idx, float val, string propName)
        {
            float clamped = Math.Clamp(val, -100f, 100f);
            UpdateEditParam(p =>
            {
                var band = p.ColorMixer.GetBand(idx);
                band = ActiveMixerChannel switch
                {
                    HslMixerChannel.Hue => band with { Hue = clamped },
                    HslMixerChannel.Saturation => band with { Saturation = clamped },
                    _ => band with { Luminance = clamped }
                };
                p.ColorMixer.SetBand(idx, band);
            }, propName);
        }

        public float MixerRed { get => GetMixerBandValue(0); set => SetMixerBandValue(0, value, nameof(MixerRed)); }
        public float MixerOrange { get => GetMixerBandValue(1); set => SetMixerBandValue(1, value, nameof(MixerOrange)); }
        public float MixerYellow { get => GetMixerBandValue(2); set => SetMixerBandValue(2, value, nameof(MixerYellow)); }
        public float MixerGreen { get => GetMixerBandValue(3); set => SetMixerBandValue(3, value, nameof(MixerGreen)); }
        public float MixerAqua { get => GetMixerBandValue(4); set => SetMixerBandValue(4, value, nameof(MixerAqua)); }
        public float MixerBlue { get => GetMixerBandValue(5); set => SetMixerBandValue(5, value, nameof(MixerBlue)); }
        public float MixerPurple { get => GetMixerBandValue(6); set => SetMixerBandValue(6, value, nameof(MixerPurple)); }
        public float MixerMagenta { get => GetMixerBandValue(7); set => SetMixerBandValue(7, value, nameof(MixerMagenta)); }

        private void ExecuteResetMixer()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetMixer), discrete: true);
            CurrentEdit.ColorMixer.Reset();
            RaiseMixerBandBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseMixerBandBindings()
        {
            OnPropertyChanged(nameof(MixerRed));
            OnPropertyChanged(nameof(MixerOrange));
            OnPropertyChanged(nameof(MixerYellow));
            OnPropertyChanged(nameof(MixerGreen));
            OnPropertyChanged(nameof(MixerAqua));
            OnPropertyChanged(nameof(MixerBlue));
            OnPropertyChanged(nameof(MixerPurple));
            OnPropertyChanged(nameof(MixerMagenta));
        }

        // ---- Point Color ----

        private bool _isPickingPointColor;
        public bool IsPickingPointColor
        {
            get => _isPickingPointColor;
            set => SetProperty(ref _isPickingPointColor, value);
        }

        private bool _visualizePointColorRange;
        public bool VisualizePointColorRange
        {
            get => _visualizePointColorRange;
            set
            {
                if (SetProperty(ref _visualizePointColorRange, value))
                {
                    // The point-colour preview changes what a frame shows.
                    ResetViewportPresentationEpoch();
                    ScheduleRender(immediate: false, skipDebounce: true);
                }
            }
        }

        private PointColorSwatchViewModel? _selectedPointColorSwatch;
        public PointColorSwatchViewModel? SelectedPointColorSwatch
        {
            get => _selectedPointColorSwatch;
            set
            {
                if (SetProperty(ref _selectedPointColorSwatch, value))
                {
                    if (VisualizePointColorRange)
                    {
                        ResetViewportPresentationEpoch();
                    }
                    foreach (var sw in PointColorSwatches)
                    {
                        sw.IsSelected = ReferenceEquals(sw, value);
                    }
                    OnPropertyChanged(nameof(HasSelectedPointColor));
                    RaiseSelectedPointColorBindings();
                    NotifyColorAndDetailCommandStates();
                    if (VisualizePointColorRange)
                    {
                        ScheduleRender(immediate: false, skipDebounce: true);
                    }
                }
            }
        }

        public bool HasPointColors => PointColorSwatches.Count > 0;
        public bool HasSelectedPointColor => SelectedPointColorSwatch != null;

        public float SelectedPointHueShift
        {
            get => SelectedPointColorSwatch?.Model.HueShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.HueShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointHueShift));
        }

        public float SelectedPointSatShift
        {
            get => SelectedPointColorSwatch?.Model.SatShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.SatShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointSatShift));
        }

        public float SelectedPointLumShift
        {
            get => SelectedPointColorSwatch?.Model.LumShift ?? 0f;
            set => UpdateSelectedPointColor(t => t.LumShift = Math.Clamp(value, -100f, 100f), nameof(SelectedPointLumShift));
        }

        public float SelectedPointVariance
        {
            get => SelectedPointColorSwatch?.Model.Variance ?? 0f;
            set => UpdateSelectedPointColor(t => t.Variance = Math.Clamp(value, -100f, 100f), nameof(SelectedPointVariance));
        }

        public float SelectedPointRange
        {
            get => SelectedPointColorSwatch?.Model.Range ?? 50f;
            set => UpdateSelectedPointColor(t => t.Range = Math.Clamp(value, 0f, 100f), nameof(SelectedPointRange));
        }

        public float SelectedPointHueRange
        {
            get => SelectedPointColorSwatch?.Model.HueRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.HueRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointHueRange));
        }

        public float SelectedPointSatRange
        {
            get => SelectedPointColorSwatch?.Model.SatRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.SatRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointSatRange));
        }

        public float SelectedPointLumRange
        {
            get => SelectedPointColorSwatch?.Model.LumRange ?? 50f;
            set => UpdateSelectedPointColor(t => t.LumRange = Math.Clamp(value, 0f, 100f), nameof(SelectedPointLumRange));
        }

        private void UpdateSelectedPointColor(Action<PointColorTarget> mutator, string propName)
        {
            if (SelectedPhoto == null || SelectedPointColorSwatch == null) return;
            RecordUndoBeforeMutation($"PointColor:{SelectedPointColorSwatch.Id}:{propName}");
            mutator(SelectedPointColorSwatch.Model);
            OnPropertyChanged(propName);
            ScheduleRender();
        }

        public bool TryPickPointColorAtNormalizedCanvas(float nx, float ny)
        {
            if (!IsPickingPointColor || SelectedPhoto == null) return false;
            var bmp = PreviewBitmap;
            if (bmp == null) return false;

            int px = Math.Clamp((int)(nx * bmp.PixelSize.Width), 0, Math.Max(0, bmp.PixelSize.Width - 1));
            int py = Math.Clamp((int)(ny * bmp.PixelSize.Height), 0, Math.Max(0, bmp.PixelSize.Height - 1));

            float sr = 0.5f, sg = 0.5f, sb = 0.5f;
            using (var fb = bmp.Lock())
            {
                byte[] pxBgRa = new byte[4];
                Marshal.Copy(fb.Address + py * fb.RowBytes + px * 4, pxBgRa, 0, 4);
                sb = pxBgRa[0] / 255f;
                sg = pxBgRa[1] / 255f;
                sr = pxBgRa[2] / 255f;
            }

            AddPointColorSample(sr, sg, sb);
            IsPickingPointColor = false;
            return true;
        }

        public void AddPointColorSample(float sr, float sg, float sb)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(AddPointColorSample), discrete: true);
            if (CurrentEdit.PointColors.Count >= 8)
            {
                CurrentEdit.PointColors.RemoveAt(0);
            }
            var target = OkLabColorMath.SampleSrgbToPointColorTarget(sr, sg, sb);
            CurrentEdit.PointColors.Add(target);
            RefreshPointColorSwatches(target.Id);
            StatusMessage = $"Sampled color {target.SwatchHex} ({target.HueDeg:F0}°).";
        }

        private void ExecuteRemoveSelectedPointColor()
        {
            if (SelectedPhoto == null || SelectedPointColorSwatch == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteRemoveSelectedPointColor), discrete: true);
            string id = SelectedPointColorSwatch.Id;
            CurrentEdit.PointColors.RemoveAll(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            RefreshPointColorSwatches();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void ExecuteResetPointColors()
        {
            if (SelectedPhoto == null || CurrentEdit.PointColors.Count == 0) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetPointColors), discrete: true);
            CurrentEdit.PointColors.Clear();
            RefreshPointColorSwatches();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RefreshPointColorSwatches(string? selectId = null)
        {
            string? targetId = selectId ?? SelectedPointColorSwatch?.Id;
            PointColorSwatches.Clear();
            foreach (var pc in CurrentEdit.PointColors)
            {
                PointColorSwatches.Add(new PointColorSwatchViewModel(pc));
            }
            SelectedPointColorSwatch = PointColorSwatches.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.Ordinal))
                                       ?? PointColorSwatches.LastOrDefault();
            OnPropertyChanged(nameof(HasPointColors));
            NotifyColorAndDetailCommandStates();
        }

        private void RaiseSelectedPointColorBindings()
        {
            OnPropertyChanged(nameof(SelectedPointHueShift));
            OnPropertyChanged(nameof(SelectedPointSatShift));
            OnPropertyChanged(nameof(SelectedPointLumShift));
            OnPropertyChanged(nameof(SelectedPointVariance));
            OnPropertyChanged(nameof(SelectedPointRange));
            OnPropertyChanged(nameof(SelectedPointHueRange));
            OnPropertyChanged(nameof(SelectedPointSatRange));
            OnPropertyChanged(nameof(SelectedPointLumRange));
        }

        internal PointColorTarget? GetVisualizePointColorTarget() =>
            VisualizePointColorRange ? SelectedPointColorSwatch?.Model : null;

        // ---- 3-Way + Global Color Grading Wheels ----

        private ColorGradingTab _activeGradingTab = ColorGradingTab.ThreeWay;
        public ColorGradingTab ActiveGradingTab
        {
            get => _activeGradingTab;
            set
            {
                if (SetProperty(ref _activeGradingTab, value))
                {
                    OnPropertyChanged(nameof(IsGradingThreeWay));
                    OnPropertyChanged(nameof(IsGradingShadows));
                    OnPropertyChanged(nameof(IsGradingMidtones));
                    OnPropertyChanged(nameof(IsGradingHighlights));
                    OnPropertyChanged(nameof(IsGradingGlobal));
                    OnPropertyChanged(nameof(IsGradingSingleWheel));
                    OnPropertyChanged(nameof(SingleGradingWheelHue));
                    OnPropertyChanged(nameof(SingleGradingWheelSat));
                    OnPropertyChanged(nameof(SingleGradingWheelLum));
                }
            }
        }
        public bool IsGradingThreeWay => ActiveGradingTab == ColorGradingTab.ThreeWay;
        public bool IsGradingShadows => ActiveGradingTab == ColorGradingTab.Shadows;
        public bool IsGradingMidtones => ActiveGradingTab == ColorGradingTab.Midtones;
        public bool IsGradingHighlights => ActiveGradingTab == ColorGradingTab.Highlights;
        public bool IsGradingGlobal => ActiveGradingTab == ColorGradingTab.Global;
        public bool IsGradingSingleWheel => ActiveGradingTab != ColorGradingTab.ThreeWay;

        public float ShadowsWheelHue
        {
            get => CurrentEdit.ColorGrading.Shadows.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelHue));
        }
        public float ShadowsWheelSat
        {
            get => CurrentEdit.ColorGrading.Shadows.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelSat));
        }
        public float ShadowsWheelLum
        {
            get => CurrentEdit.ColorGrading.Shadows.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Shadows = w, g => g.Shadows, nameof(ShadowsWheelLum));
        }

        public float MidtonesWheelHue
        {
            get => CurrentEdit.ColorGrading.Midtones.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelHue));
        }
        public float MidtonesWheelSat
        {
            get => CurrentEdit.ColorGrading.Midtones.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelSat));
        }
        public float MidtonesWheelLum
        {
            get => CurrentEdit.ColorGrading.Midtones.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Midtones = w, g => g.Midtones, nameof(MidtonesWheelLum));
        }

        public float HighlightsWheelHue
        {
            get => CurrentEdit.ColorGrading.Highlights.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelHue));
        }
        public float HighlightsWheelSat
        {
            get => CurrentEdit.ColorGrading.Highlights.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelSat));
        }
        public float HighlightsWheelLum
        {
            get => CurrentEdit.ColorGrading.Highlights.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Highlights = w, g => g.Highlights, nameof(HighlightsWheelLum));
        }

        public float GlobalWheelHue
        {
            get => CurrentEdit.ColorGrading.Global.Hue;
            set => UpdateWheel(w => w with { Hue = WrapHueDeg(value) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelHue));
        }
        public float GlobalWheelSat
        {
            get => CurrentEdit.ColorGrading.Global.Saturation;
            set => UpdateWheel(w => w with { Saturation = Math.Clamp(value, 0f, 100f) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelSat));
        }
        public float GlobalWheelLum
        {
            get => CurrentEdit.ColorGrading.Global.Luminance;
            set => UpdateWheel(w => w with { Luminance = Math.Clamp(value, -100f, 100f) }, (g, w) => g.Global = w, g => g.Global, nameof(GlobalWheelLum));
        }

        public float SingleGradingWheelHue
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelHue,
                ColorGradingTab.Midtones => MidtonesWheelHue,
                ColorGradingTab.Highlights => HighlightsWheelHue,
                _ => GlobalWheelHue
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelHue = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelHue = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelHue = value; break;
                    case ColorGradingTab.Global: GlobalWheelHue = value; break;
                }
            }
        }

        public float SingleGradingWheelSat
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelSat,
                ColorGradingTab.Midtones => MidtonesWheelSat,
                ColorGradingTab.Highlights => HighlightsWheelSat,
                _ => GlobalWheelSat
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelSat = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelSat = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelSat = value; break;
                    case ColorGradingTab.Global: GlobalWheelSat = value; break;
                }
            }
        }

        public float SingleGradingWheelLum
        {
            get => ActiveGradingTab switch
            {
                ColorGradingTab.Shadows => ShadowsWheelLum,
                ColorGradingTab.Midtones => MidtonesWheelLum,
                ColorGradingTab.Highlights => HighlightsWheelLum,
                _ => GlobalWheelLum
            };
            set
            {
                switch (ActiveGradingTab)
                {
                    case ColorGradingTab.Shadows: ShadowsWheelLum = value; break;
                    case ColorGradingTab.Midtones: MidtonesWheelLum = value; break;
                    case ColorGradingTab.Highlights: HighlightsWheelLum = value; break;
                    case ColorGradingTab.Global: GlobalWheelLum = value; break;
                }
            }
        }

        public float GradingBlending
        {
            get => CurrentEdit.ColorGrading.Blending;
            set => UpdateEditParam(p => p.ColorGrading.Blending = Math.Clamp(value, 0f, 100f), nameof(GradingBlending));
        }

        public float GradingBalance
        {
            get => CurrentEdit.ColorGrading.Balance;
            set => UpdateEditParam(p => p.ColorGrading.Balance = Math.Clamp(value, -100f, 100f), nameof(GradingBalance));
        }

        private static float WrapHueDeg(float h)
        {
            float m = h % 360f;
            return m < 0f ? m + 360f : m;
        }

        private void UpdateWheel(
            Func<GradingWheel, GradingWheel> transform,
            Action<ColorGradingSettings, GradingWheel> writeBack,
            Func<ColorGradingSettings, GradingWheel> read,
            string propName)
        {
            UpdateEditParam(p => writeBack(p.ColorGrading, transform(read(p.ColorGrading))), propName);
            OnPropertyChanged(nameof(SingleGradingWheelHue));
            OnPropertyChanged(nameof(SingleGradingWheelSat));
            OnPropertyChanged(nameof(SingleGradingWheelLum));
        }

        private void ExecuteResetGrading()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetGrading), discrete: true);
            CurrentEdit.ColorGrading.Reset();
            RaiseGradingBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseGradingBindings()
        {
            OnPropertyChanged(nameof(ShadowsWheelHue));
            OnPropertyChanged(nameof(ShadowsWheelSat));
            OnPropertyChanged(nameof(ShadowsWheelLum));
            OnPropertyChanged(nameof(MidtonesWheelHue));
            OnPropertyChanged(nameof(MidtonesWheelSat));
            OnPropertyChanged(nameof(MidtonesWheelLum));
            OnPropertyChanged(nameof(HighlightsWheelHue));
            OnPropertyChanged(nameof(HighlightsWheelSat));
            OnPropertyChanged(nameof(HighlightsWheelLum));
            OnPropertyChanged(nameof(GlobalWheelHue));
            OnPropertyChanged(nameof(GlobalWheelSat));
            OnPropertyChanged(nameof(GlobalWheelLum));
            OnPropertyChanged(nameof(SingleGradingWheelHue));
            OnPropertyChanged(nameof(SingleGradingWheelSat));
            OnPropertyChanged(nameof(SingleGradingWheelLum));
            OnPropertyChanged(nameof(GradingBlending));
            OnPropertyChanged(nameof(GradingBalance));
        }

        private void RaiseColorAndDetailBindings()
        {
            OnPropertyChanged(nameof(Texture));
            OnPropertyChanged(nameof(Structure));
            OnPropertyChanged(nameof(Defringe));
            OnPropertyChanged(nameof(VignetteMidpoint));
            OnPropertyChanged(nameof(VignetteRoundness));
            OnPropertyChanged(nameof(VignetteFeather));
            OnPropertyChanged(nameof(VignetteHighlights));
            OnPropertyChanged(nameof(VignetteStyle));
            OnPropertyChanged(nameof(IsVignetteHighlightPriority));
            OnPropertyChanged(nameof(IsVignetteColorPriority));
            OnPropertyChanged(nameof(IsVignettePaintOverlay));
            OnPropertyChanged(nameof(HasVignetteEnabled));
            OnPropertyChanged(nameof(SharpenRadius));
            OnPropertyChanged(nameof(SharpenDetail));
            OnPropertyChanged(nameof(SharpenMasking));
            OnPropertyChanged(nameof(NoiseReductionDetail));
            OnPropertyChanged(nameof(NoiseReductionContrast));
            OnPropertyChanged(nameof(ColorNoiseReduction));
            OnPropertyChanged(nameof(ColorNoiseReductionDetail));
            OnPropertyChanged(nameof(ColorNoiseReductionSmoothness));
            OnPropertyChanged(nameof(RemoveHotPixels));
            OnPropertyChanged(nameof(GrainAmount));
            OnPropertyChanged(nameof(GrainSizeNumeric));
            OnPropertyChanged(nameof(GrainRoughness));
            RaiseMixerBandBindings();
            RefreshPointColorSwatches();
            RaiseGradingBindings();
            RaiseParametricCurveBindings();
            RaiseCalibrationBindings();
            RaiseGrayscaleMixBindings();
            RaiseGreyCardDetailBindings();
        }

        // ---- Parametric Tone Curve ----

        public float ParametricHighlights
        {
            get => CurrentEdit.ParametricCurve.Highlights;
            set => UpdateEditParam(p => p.ParametricCurve.Highlights = Math.Clamp(value, -100f, 100f), nameof(ParametricHighlights));
        }

        public float ParametricLights
        {
            get => CurrentEdit.ParametricCurve.Lights;
            set => UpdateEditParam(p => p.ParametricCurve.Lights = Math.Clamp(value, -100f, 100f), nameof(ParametricLights));
        }

        public float ParametricDarks
        {
            get => CurrentEdit.ParametricCurve.Darks;
            set => UpdateEditParam(p => p.ParametricCurve.Darks = Math.Clamp(value, -100f, 100f), nameof(ParametricDarks));
        }

        public float ParametricShadows
        {
            get => CurrentEdit.ParametricCurve.Shadows;
            set => UpdateEditParam(p => p.ParametricCurve.Shadows = Math.Clamp(value, -100f, 100f), nameof(ParametricShadows));
        }

        private void RaiseParametricCurveBindings()
        {
            OnPropertyChanged(nameof(ParametricHighlights));
            OnPropertyChanged(nameof(ParametricLights));
            OnPropertyChanged(nameof(ParametricDarks));
            OnPropertyChanged(nameof(ParametricShadows));
        }

        // ---- Black & White Treatment & 8-Channel Grayscale Mix ----

        public bool ConvertToGrayscale
        {
            get => CurrentEdit.ConvertToGrayscale;
            set
            {
                if (CurrentEdit.ConvertToGrayscale != value)
                {
                    RecordUndoBeforeMutation(nameof(ConvertToGrayscale), discrete: true);
                    CurrentEdit.ConvertToGrayscale = value;
                    OnPropertyChanged();
                    ScheduleRender(immediate: false, skipDebounce: true);
                }
            }
        }

        public float GrayMixerRed { get => CurrentEdit.GrayscaleMix.Red; set => UpdateEditParam(p => p.GrayscaleMix.Red = Math.Clamp(value, -100f, 100f), nameof(GrayMixerRed)); }
        public float GrayMixerOrange { get => CurrentEdit.GrayscaleMix.Orange; set => UpdateEditParam(p => p.GrayscaleMix.Orange = Math.Clamp(value, -100f, 100f), nameof(GrayMixerOrange)); }
        public float GrayMixerYellow { get => CurrentEdit.GrayscaleMix.Yellow; set => UpdateEditParam(p => p.GrayscaleMix.Yellow = Math.Clamp(value, -100f, 100f), nameof(GrayMixerYellow)); }
        public float GrayMixerGreen { get => CurrentEdit.GrayscaleMix.Green; set => UpdateEditParam(p => p.GrayscaleMix.Green = Math.Clamp(value, -100f, 100f), nameof(GrayMixerGreen)); }
        public float GrayMixerAqua { get => CurrentEdit.GrayscaleMix.Aqua; set => UpdateEditParam(p => p.GrayscaleMix.Aqua = Math.Clamp(value, -100f, 100f), nameof(GrayMixerAqua)); }
        public float GrayMixerBlue { get => CurrentEdit.GrayscaleMix.Blue; set => UpdateEditParam(p => p.GrayscaleMix.Blue = Math.Clamp(value, -100f, 100f), nameof(GrayMixerBlue)); }
        public float GrayMixerPurple { get => CurrentEdit.GrayscaleMix.Purple; set => UpdateEditParam(p => p.GrayscaleMix.Purple = Math.Clamp(value, -100f, 100f), nameof(GrayMixerPurple)); }
        public float GrayMixerMagenta { get => CurrentEdit.GrayscaleMix.Magenta; set => UpdateEditParam(p => p.GrayscaleMix.Magenta = Math.Clamp(value, -100f, 100f), nameof(GrayMixerMagenta)); }

        private void ExecuteResetGrayscaleMix()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetGrayscaleMix), discrete: true);
            CurrentEdit.GrayscaleMix.Reset();
            RaiseGrayscaleMixBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseGrayscaleMixBindings()
        {
            OnPropertyChanged(nameof(ConvertToGrayscale));
            OnPropertyChanged(nameof(GrayMixerRed));
            OnPropertyChanged(nameof(GrayMixerOrange));
            OnPropertyChanged(nameof(GrayMixerYellow));
            OnPropertyChanged(nameof(GrayMixerGreen));
            OnPropertyChanged(nameof(GrayMixerAqua));
            OnPropertyChanged(nameof(GrayMixerBlue));
            OnPropertyChanged(nameof(GrayMixerPurple));
            OnPropertyChanged(nameof(GrayMixerMagenta));
        }

        // ---- Lightroom Camera Calibration ----

        public float CalShadowTint
        {
            get => CurrentEdit.Calibration.ShadowTint;
            set => UpdateEditParam(p => p.Calibration.ShadowTint = Math.Clamp(value, -100f, 100f), nameof(CalShadowTint));
        }
        public float CalRedHue { get => CurrentEdit.Calibration.RedHue; set => UpdateEditParam(p => p.Calibration.RedHue = Math.Clamp(value, -100f, 100f), nameof(CalRedHue)); }
        public float CalRedSaturation { get => CurrentEdit.Calibration.RedSaturation; set => UpdateEditParam(p => p.Calibration.RedSaturation = Math.Clamp(value, -100f, 100f), nameof(CalRedSaturation)); }
        public float CalGreenHue { get => CurrentEdit.Calibration.GreenHue; set => UpdateEditParam(p => p.Calibration.GreenHue = Math.Clamp(value, -100f, 100f), nameof(CalGreenHue)); }
        public float CalGreenSaturation { get => CurrentEdit.Calibration.GreenSaturation; set => UpdateEditParam(p => p.Calibration.GreenSaturation = Math.Clamp(value, -100f, 100f), nameof(CalGreenSaturation)); }
        public float CalBlueHue { get => CurrentEdit.Calibration.BlueHue; set => UpdateEditParam(p => p.Calibration.BlueHue = Math.Clamp(value, -100f, 100f), nameof(CalBlueHue)); }
        public float CalBlueSaturation { get => CurrentEdit.Calibration.BlueSaturation; set => UpdateEditParam(p => p.Calibration.BlueSaturation = Math.Clamp(value, -100f, 100f), nameof(CalBlueSaturation)); }

        private void ExecuteResetCalibration()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetCalibration), discrete: true);
            CurrentEdit.Calibration.Reset();
            RaiseCalibrationBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseCalibrationBindings()
        {
            OnPropertyChanged(nameof(CalShadowTint));
            OnPropertyChanged(nameof(CalRedHue));
            OnPropertyChanged(nameof(CalRedSaturation));
            OnPropertyChanged(nameof(CalGreenHue));
            OnPropertyChanged(nameof(CalGreenSaturation));
            OnPropertyChanged(nameof(CalBlueHue));
            OnPropertyChanged(nameof(CalBlueSaturation));
        }
    }
}
