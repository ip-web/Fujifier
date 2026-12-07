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
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;
using Fujify.Services;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class MaskComponentItemViewModel : ObservableObject
    {
        public MaskComponent Model { get; }
        public string Id => Model.Id;

        public string OpBadge => Model.Operation switch
        {
            MaskBooleanOp.Add => "+",
            MaskBooleanOp.Subtract => "−",
            MaskBooleanOp.Intersect => "∩",
            _ => "+"
        };

        public string TypeLabel => string.IsNullOrWhiteSpace(Model.Name)
            ? Model.Type switch
            {
                MaskComponentType.Brush => "Brush",
                MaskComponentType.LinearGradient => "Linear Gradient",
                MaskComponentType.RadialGradient => "Radial Gradient",
                MaskComponentType.LuminanceRange => "Luminance Range",
                MaskComponentType.ColorRange => "Color Range",
                MaskComponentType.Subject => "Select Subject",
                MaskComponentType.Sky => "Select Sky",
                MaskComponentType.Background => "Select Background",
                MaskComponentType.ObjectSelection => "Object Selection",
                _ => "Mask"
            }
            : Model.Name;

        public bool IsEnabled
        {
            get => Model.IsEnabled;
            set
            {
                if (Model.IsEnabled != value)
                {
                    Model.IsEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsInverted
        {
            get => Model.IsInverted;
            set
            {
                if (Model.IsInverted != value)
                {
                    Model.IsInverted = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(InvertBadgeText));
                }
            }
        }

        public string InvertBadgeText => Model.IsInverted ? "Inv" : "";

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public MaskComponentItemViewModel(MaskComponent model)
        {
            Model = model;
        }

        public void RefreshLabels()
        {
            OnPropertyChanged(nameof(OpBadge));
            OnPropertyChanged(nameof(TypeLabel));
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(IsInverted));
            OnPropertyChanged(nameof(InvertBadgeText));
        }
    }

    public sealed class MaskItemViewModel : ObservableObject
    {
        public ImageMask Model { get; }
        public string Id => Model.Id;

        public string Name
        {
            get => Model.Name;
            set
            {
                if (!string.Equals(Model.Name, value, StringComparison.Ordinal))
                {
                    Model.Name = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SummaryText
        {
            get
            {
                if (Model.Components.Count == 0) return "Empty mask";
                string tools = string.Join(" · ", Model.Components.Select(c => c.Type switch
                {
                    MaskComponentType.Brush => "Brush",
                    MaskComponentType.LinearGradient => "Linear",
                    MaskComponentType.RadialGradient => "Radial",
                    MaskComponentType.LuminanceRange => "Luma",
                    MaskComponentType.ColorRange => "Color",
                    _ => "Mask"
                }).Distinct());
                string summary = Model.IsInverted ? $"{tools} (Inverted)" : tools;
                return UnsupportedNotice == null
                    ? summary
                    : $"{summary} · Not supported on this engine: {UnsupportedNotice}";
            }
        }

        private string? _unsupportedNotice;
        public string? UnsupportedNotice
        {
            get => _unsupportedNotice;
            set
            {
                if (SetProperty(ref _unsupportedNotice, value))
                {
                    OnPropertyChanged(nameof(SummaryText));
                }
            }
        }

        public bool IsEnabled
        {
            get => Model.IsEnabled;
            set
            {
                if (Model.IsEnabled != value)
                {
                    Model.IsEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public MaskItemViewModel(ImageMask model)
        {
            Model = model;
        }

        public void RefreshSummary()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsEnabled));
        }
    }

    public sealed partial class PhotoEditorViewModel
    {
        public ObservableCollection<MaskItemViewModel> Masks { get; } = new();
        public ObservableCollection<MaskComponentItemViewModel> ActiveMaskComponents { get; } = new();

        public event Action? MaskOverlayInvalidated;

        private bool _isMaskMode;
        public bool IsMaskMode
        {
            get => _isMaskMode;
            set
            {
                if (value && !Controls.MasksEnabled) return;
                if (SetProperty(ref _isMaskMode, value))
                {
                    if (value)
                    {
                        if (IsCropMode) IsCropMode = false;
                        if (IsSpotMode) IsSpotMode = false;
                        if (IsRedEyeMode) IsRedEyeMode = false;
                        if (IsFilmRecipeMode) SetEditorModeCommand.Execute("FullEditor");
                        LensBlurBrush = LensBlurBrushMode.None;
                        NotifyToolModeActivatedForMobile("Mask");
                    }
                    else
                    {
                        RaiseMobileLayoutProperties();
                    }
                    OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
                    MaskOverlayInvalidated?.Invoke();
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        private bool _showMaskOverlay = true;
        public bool ShowMaskOverlay
        {
            get => _showMaskOverlay;
            set
            {
                if (SetProperty(ref _showMaskOverlay, value))
                {
                    OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
                    if (IsMaskMode)
                    {
                        ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                    }
                }
            }
        }

        public bool IsShowingActiveMaskOverlay => IsMaskMode && ShowMaskOverlay && SelectedMask != null;

        private MaskComponentType _activeMaskTool = MaskComponentType.Brush;
        public MaskComponentType ActiveMaskTool
        {
            get => _activeMaskTool;
            set
            {
                if (SetProperty(ref _activeMaskTool, value))
                {
                    OnPropertyChanged(nameof(IsMaskToolBrush));
                    OnPropertyChanged(nameof(IsMaskToolLinear));
                    OnPropertyChanged(nameof(IsMaskToolRadial));
                    OnPropertyChanged(nameof(IsMaskToolLuma));
                    OnPropertyChanged(nameof(IsMaskToolColor));
                    OnPropertyChanged(nameof(IsMaskToolSubject));
                    OnPropertyChanged(nameof(IsMaskToolSky));
                    OnPropertyChanged(nameof(IsMaskToolBackground));
                    OnPropertyChanged(nameof(IsMaskToolObject));
                    MaskOverlayInvalidated?.Invoke();
                }
            }
        }

        public bool IsMaskToolBrush => ActiveMaskTool == MaskComponentType.Brush;
        public bool IsMaskToolLinear => ActiveMaskTool == MaskComponentType.LinearGradient;
        public bool IsMaskToolRadial => ActiveMaskTool == MaskComponentType.RadialGradient;
        public bool IsMaskToolLuma => ActiveMaskTool == MaskComponentType.LuminanceRange;
        public bool IsMaskToolColor => ActiveMaskTool == MaskComponentType.ColorRange;
        public bool IsMaskToolSubject => ActiveMaskTool == MaskComponentType.Subject;
        public bool IsMaskToolSky => ActiveMaskTool == MaskComponentType.Sky;
        public bool IsMaskToolBackground => ActiveMaskTool == MaskComponentType.Background;
        public bool IsMaskToolObject => ActiveMaskTool == MaskComponentType.ObjectSelection;

        private bool _showAllMaskOverlays;
        public bool ShowAllMaskOverlays
        {
            get => _showAllMaskOverlays;
            set
            {
                if (SetProperty(ref _showAllMaskOverlays, value))
                {
                    if (value && !ShowMaskOverlay) SetMaskOverlayVisibleSilently(true);
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        private MaskOverlayStyle _maskOverlayStyleMode = MaskOverlayStyle.Tint;
        public MaskOverlayStyle MaskOverlayStyleMode
        {
            get => _maskOverlayStyleMode;
            set
            {
                if (SetProperty(ref _maskOverlayStyleMode, value))
                {
                    OnPropertyChanged(nameof(MaskOverlayStyleLabel));
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                    }
                }
            }
        }

        public string MaskOverlayStyleLabel => MaskOverlayStyleMode switch
        {
            MaskOverlayStyle.Tint => "Tint",
            MaskOverlayStyle.TintOnBw => "Tint/B&W",
            MaskOverlayStyle.MaskOnWhiteBlack => "Alpha",
            _ => "Tint"
        };

        private MaskBooleanOp _pendingMaskBooleanOp = MaskBooleanOp.Add;
        private bool _appendToSelectedMask;
        public bool IsAppendingToSelectedMask
        {
            get => _appendToSelectedMask;
            set
            {
                if (SetProperty(ref _appendToSelectedMask, value))
                {
                    OnPropertyChanged(nameof(IsCreatingNewMaskMode));
                    OnPropertyChanged(nameof(IsMaskOpAdd));
                    OnPropertyChanged(nameof(IsMaskOpSubtract));
                    OnPropertyChanged(nameof(IsMaskOpIntersect));
                }
            }
        }

        public bool IsCreatingNewMaskMode => !IsAppendingToSelectedMask;
        public bool IsMaskOpAdd => IsAppendingToSelectedMask && _pendingMaskBooleanOp == MaskBooleanOp.Add;
        public bool IsMaskOpSubtract => IsAppendingToSelectedMask && _pendingMaskBooleanOp == MaskBooleanOp.Subtract;
        public bool IsMaskOpIntersect => IsAppendingToSelectedMask && _pendingMaskBooleanOp == MaskBooleanOp.Intersect;

        private MaskItemViewModel? _selectedMask;
        public MaskItemViewModel? SelectedMask
        {
            get => _selectedMask;
            set
            {
                var prev = _selectedMask;
                if (SetProperty(ref _selectedMask, value))
                {
                    if (prev != null) prev.IsSelected = false;
                    if (value != null) value.IsSelected = true;
                    RefreshActiveMaskComponents();
                    RaiseSelectedMaskBindings();
                    MaskOverlayInvalidated?.Invoke();
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                    }
                }
            }
        }

        private MaskComponentItemViewModel? _selectedMaskComponent;
        public MaskComponentItemViewModel? SelectedMaskComponent
        {
            get => _selectedMaskComponent;
            set
            {
                var prev = _selectedMaskComponent;
                if (SetProperty(ref _selectedMaskComponent, value))
                {
                    if (prev != null) prev.IsSelected = false;
                    if (value != null)
                    {
                        value.IsSelected = true;
                        ActiveMaskTool = value.Model.Type;
                    }
                    RaiseSelectedComponentBindings();
                    MaskOverlayInvalidated?.Invoke();
                }
            }
        }

        public bool HasMasks => Masks.Count > 0;
        public bool HasSelectedMask => SelectedMask != null;
        public string MasksCountLabel => Masks.Count == 0 ? "0" : Masks.Count.ToString();

        // Brush tool settings (relative to min(width, height))
        private float _brushSize = 36f; // UI 4..100 -> mapped to RadiusNorm 0.008..0.18
        public float BrushSize
        {
            get => _brushSize;
            set
            {
                float clamped = Math.Clamp(value, 4f, 100f);
                if (SetProperty(ref _brushSize, clamped))
                {
                    OnPropertyChanged(nameof(BrushRadiusNorm));
                    MaskOverlayInvalidated?.Invoke();
                }
            }
        }

        public float BrushRadiusNorm => 0.006f + (_brushSize / 100f) * 0.16f;

        private float _brushFeather = 60f;
        public float BrushFeather
        {
            get => _brushFeather;
            set => SetProperty(ref _brushFeather, Math.Clamp(value, 0f, 100f));
        }

        private float _brushFlow = 100f;
        public float BrushFlow
        {
            get => _brushFlow;
            set => SetProperty(ref _brushFlow, Math.Clamp(value, 5f, 100f));
        }

        private float _brushDensity = 100f;
        public float BrushDensity
        {
            get => _brushDensity;
            set => SetProperty(ref _brushDensity, Math.Clamp(value, 5f, 100f));
        }

        private bool _brushAutoMask;
        public bool BrushAutoMask
        {
            get => _brushAutoMask;
            set
            {
                if (SetProperty(ref _brushAutoMask, value))
                {
                    OnPropertyChanged(nameof(IsBrushAutoMaskDropped));
                }
            }
        }

        public string SelectedMaskName
        {
            get => SelectedMask?.Model.Name ?? string.Empty;
            set
            {
                if (SelectedMask != null && !string.IsNullOrWhiteSpace(value) && SelectedMask.Model.Name != value)
                {
                    SelectedMask.Model.Name = value.Trim();
                    SelectedMask.RefreshSummary();
                    OnPropertyChanged();
                }
            }
        }

        public string SelectedComponentName
        {
            get => SelectedMaskComponent?.TypeLabel ?? string.Empty;
            set
            {
                if (SelectedMaskComponent != null && SelectedMaskComponent.Model.Name != value)
                {
                    SelectedMaskComponent.Model.Name = value?.Trim() ?? string.Empty;
                    SelectedMaskComponent.RefreshLabels();
                    SelectedMask?.RefreshSummary();
                    OnPropertyChanged();
                }
            }
        }

        public float SelectedMaskRefineEdges
        {
            get => SelectedMask?.Model.RefineEdges ?? 0f;
            set
            {
                if (SelectedMask == null) return;
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(SelectedMask.Model.RefineEdges - c) > 0.1f)
                {
                    RecordUndoBeforeMutation("MaskRefineEdges");
                    SelectedMask.Model.RefineEdges = c;
                    OnPropertyChanged();
                    ScheduleMaskRender();
                }
            }
        }

        // Selected Mask Properties
        public float SelectedMaskOpacity
        {
            get => SelectedMask?.Model.Opacity ?? 100f;
            set
            {
                if (SelectedMask == null) return;
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(SelectedMask.Model.Opacity - c) > 0.1f)
                {
                    RecordUndoBeforeMutation("MaskOpacity");
                    SelectedMask.Model.Opacity = c;
                    OnPropertyChanged();
                    SetMaskOverlayVisibleSilently(false);
                    ScheduleMaskRender();
                }
            }
        }

        public bool SelectedMaskInverted
        {
            get => SelectedMask?.Model.IsInverted ?? false;
            set
            {
                if (SelectedMask == null || SelectedMask.Model.IsInverted == value) return;
                RecordUndoBeforeMutation("MaskInvert", discrete: true);
                SelectedMask.Model.IsInverted = value;
                SelectedMask.RefreshSummary();
                OnPropertyChanged();
                ScheduleMaskRender();
            }
        }

        // Selected Mask Adjustments (Lightroom local sliders)
        public float SelectedMaskExposureEv
        {
            get => SelectedMask?.Model.Adjustments.ExposureEv ?? 0f;
            set => SetMaskAdj(a => a.ExposureEv, (a, v) => a.ExposureEv = Math.Clamp(v, -4f, 4f), value, nameof(SelectedMaskExposureEv));
        }

        public float SelectedMaskContrast
        {
            get => SelectedMask?.Model.Adjustments.Contrast ?? 0f;
            set => SetMaskAdj(a => a.Contrast, (a, v) => a.Contrast = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskContrast));
        }

        public float SelectedMaskHighlights
        {
            get => SelectedMask?.Model.Adjustments.Highlights ?? 0f;
            set => SetMaskAdj(a => a.Highlights, (a, v) => a.Highlights = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskHighlights));
        }

        public float SelectedMaskShadows
        {
            get => SelectedMask?.Model.Adjustments.Shadows ?? 0f;
            set => SetMaskAdj(a => a.Shadows, (a, v) => a.Shadows = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskShadows));
        }

        public float SelectedMaskWhites
        {
            get => SelectedMask?.Model.Adjustments.Whites ?? 0f;
            set => SetMaskAdj(a => a.Whites, (a, v) => a.Whites = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskWhites));
        }

        public float SelectedMaskBlacks
        {
            get => SelectedMask?.Model.Adjustments.Blacks ?? 0f;
            set => SetMaskAdj(a => a.Blacks, (a, v) => a.Blacks = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskBlacks));
        }

        public float SelectedMaskTemperature
        {
            get => SelectedMask?.Model.Adjustments.TemperatureShift ?? 0f;
            set => SetMaskAdj(a => a.TemperatureShift, (a, v) => a.TemperatureShift = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskTemperature));
        }

        public float SelectedMaskTint
        {
            get => SelectedMask?.Model.Adjustments.TintShift ?? 0f;
            set => SetMaskAdj(a => a.TintShift, (a, v) => a.TintShift = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskTint));
        }

        public float SelectedMaskHueShift
        {
            get => SelectedMask?.Model.Adjustments.HueShiftDeg ?? 0f;
            set => SetMaskAdj(a => a.HueShiftDeg, (a, v) => a.HueShiftDeg = Math.Clamp(v, -180f, 180f), value, nameof(SelectedMaskHueShift));
        }

        public float SelectedMaskSaturation
        {
            get => SelectedMask?.Model.Adjustments.Saturation ?? 0f;
            set => SetMaskAdj(a => a.Saturation, (a, v) => a.Saturation = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskSaturation));
        }

        public float SelectedMaskVibrance
        {
            get => SelectedMask?.Model.Adjustments.Vibrance ?? 0f;
            set => SetMaskAdj(a => a.Vibrance, (a, v) => a.Vibrance = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskVibrance));
        }

        public float SelectedMaskClarity
        {
            get => SelectedMask?.Model.Adjustments.Clarity ?? 0f;
            set => SetMaskAdj(a => a.Clarity, (a, v) => a.Clarity = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskClarity));
        }

        public float SelectedMaskDehaze
        {
            get => SelectedMask?.Model.Adjustments.Dehaze ?? 0f;
            set => SetMaskAdj(a => a.Dehaze, (a, v) => a.Dehaze = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskDehaze));
        }

        public float SelectedMaskSharpness
        {
            get => SelectedMask?.Model.Adjustments.Sharpness ?? 0f;
            set => SetMaskAdj(a => a.Sharpness, (a, v) => a.Sharpness = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskSharpness));
        }

        public float SelectedMaskNoiseReduction
        {
            get => SelectedMask?.Model.Adjustments.NoiseReduction ?? 0f;
            set => SetMaskAdj(a => a.NoiseReduction, (a, v) => a.NoiseReduction = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskNoiseReduction));
        }

        public float SelectedMaskAmount
        {
            get => SelectedMask?.Model.Adjustments.Amount ?? 100f;
            set => SetMaskAdj(a => a.Amount, (a, v) => a.Amount = Math.Clamp(v, 0f, 200f), value, nameof(SelectedMaskAmount));
        }

        public float SelectedMaskTexture
        {
            get => SelectedMask?.Model.Adjustments.Texture ?? 0f;
            set => SetMaskAdj(a => a.Texture, (a, v) => a.Texture = Math.Clamp(v, -100f, 100f), value, nameof(SelectedMaskTexture));
        }

        public float SelectedMaskMoire
        {
            get => SelectedMask?.Model.Adjustments.Moire ?? 0f;
            set => SetMaskAdj(a => a.Moire, (a, v) => a.Moire = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskMoire));
        }

        public float SelectedMaskDefringe
        {
            get => SelectedMask?.Model.Adjustments.Defringe ?? 0f;
            set => SetMaskAdj(a => a.Defringe, (a, v) => a.Defringe = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskDefringe));
        }

        public float SelectedMaskColorHue
        {
            get => SelectedMask?.Model.Adjustments.ColorHue ?? 0f;
            set => SetMaskAdj(a => a.ColorHue, (a, v) => a.ColorHue = Math.Clamp(v, 0f, 360f), value, nameof(SelectedMaskColorHue));
        }

        public float SelectedMaskColorSat
        {
            get => SelectedMask?.Model.Adjustments.ColorSat ?? 0f;
            set => SetMaskAdj(a => a.ColorSat, (a, v) => a.ColorSat = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskColorSat));
        }

        public float SelectedMaskLensBlur
        {
            get => SelectedMask?.Model.Adjustments.LensBlur ?? 0f;
            set => SetMaskAdj(a => a.LensBlur, (a, v) => a.LensBlur = Math.Clamp(v, 0f, 100f), value, nameof(SelectedMaskLensBlur));
        }

        public bool SelectedMaskLensBlurOutside
        {
            get => SelectedMask?.Model.Adjustments.LensBlurOutside ?? false;
            set
            {
                if (SelectedMask == null || SelectedMask.Model.Adjustments.LensBlurOutside == value) return;
                RecordUndoBeforeMutation("MaskLensBlurOutside", discrete: true);
                SelectedMask.Model.Adjustments.LensBlurOutside = value;
                OnPropertyChanged();
                ScheduleMaskRender();
            }
        }

        public IReadOnlyList<MaskEffectPreset> MaskPresets => MaskEffectPreset.BuiltIns;

        // Selected Component Settings (Radial Feather / Luma Range / Color Range)
        public bool IsSelectedComponentRadial => SelectedMaskComponent?.Model.Type == MaskComponentType.RadialGradient;
        public bool IsSelectedComponentLuma => SelectedMaskComponent?.Model.Type == MaskComponentType.LuminanceRange;
        public bool IsSelectedComponentColor => SelectedMaskComponent?.Model.Type == MaskComponentType.ColorRange;
        public bool IsSelectedComponentBrush => SelectedMaskComponent?.Model.Type == MaskComponentType.Brush || ActiveMaskTool == MaskComponentType.Brush;

        public float SelectedComponentFeather
        {
            get => SelectedMaskComponent?.Model.Feather ?? 55f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value, 0f, 100f);
                if (MathF.Abs(SelectedMaskComponent.Model.Feather - c) > 0.1f)
                {
                    RecordUndoBeforeMutation("MaskCompFeather");
                    SelectedMaskComponent.Model.Feather = c;
                    OnPropertyChanged();
                    MaskOverlayInvalidated?.Invoke();
                    ScheduleMaskRender();
                }
            }
        }

        public float SelectedComponentLumaMin
        {
            get => (SelectedMaskComponent?.Model.MinLuma ?? 0.45f) * 100f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value / 100f, 0f, 1f);
                if (MathF.Abs(SelectedMaskComponent.Model.MinLuma - c) > 0.002f)
                {
                    RecordUndoBeforeMutation("MaskLumaMin");
                    SelectedMaskComponent.Model.MinLuma = c;
                    if (SelectedMaskComponent.Model.MaxLuma < c) SelectedMaskComponent.Model.MaxLuma = c;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedComponentLumaMax));
                    ScheduleMaskRender();
                }
            }
        }

        public float SelectedComponentLumaMax
        {
            get => (SelectedMaskComponent?.Model.MaxLuma ?? 1.0f) * 100f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value / 100f, 0f, 1f);
                if (MathF.Abs(SelectedMaskComponent.Model.MaxLuma - c) > 0.002f)
                {
                    RecordUndoBeforeMutation("MaskLumaMax");
                    SelectedMaskComponent.Model.MaxLuma = c;
                    if (SelectedMaskComponent.Model.MinLuma > c) SelectedMaskComponent.Model.MinLuma = c;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedComponentLumaMin));
                    ScheduleMaskRender();
                }
            }
        }

        public float SelectedComponentLumaSmoothness
        {
            get => (SelectedMaskComponent?.Model.LumaSmoothness ?? 0.18f) * 100f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value / 100f, 0.01f, 0.5f);
                if (MathF.Abs(SelectedMaskComponent.Model.LumaSmoothness - c) > 0.002f)
                {
                    RecordUndoBeforeMutation("MaskLumaSmooth");
                    SelectedMaskComponent.Model.LumaSmoothness = c;
                    OnPropertyChanged();
                    ScheduleMaskRender();
                }
            }
        }

        public float SelectedComponentColorHueDeg
        {
            get => (SelectedMaskComponent?.Model.TargetHue ?? 0.58f) * 360f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value / 360f, 0f, 1f);
                if (MathF.Abs(SelectedMaskComponent.Model.TargetHue - c) > 0.001f)
                {
                    RecordUndoBeforeMutation("MaskColorHue");
                    SelectedMaskComponent.Model.TargetHue = c;
                    OnPropertyChanged();
                    ScheduleMaskRender();
                }
            }
        }

        public float SelectedComponentColorRange
        {
            get => (SelectedMaskComponent?.Model.HueRange ?? 0.12f) * 200f;
            set
            {
                if (SelectedMaskComponent == null) return;
                float c = Math.Clamp(value / 200f, 0.01f, 0.5f);
                if (MathF.Abs(SelectedMaskComponent.Model.HueRange - c) > 0.001f)
                {
                    RecordUndoBeforeMutation("MaskColorRange");
                    SelectedMaskComponent.Model.HueRange = c;
                    OnPropertyChanged();
                    ScheduleMaskRender();
                }
            }
        }

        public ICommand ToggleMaskModeCommand { get; private set; } = null!;
        public ICommand SelectMaskToolCommand { get; private set; } = null!;
        public ICommand CreateOrSelectMaskCommand { get; private set; } = null!;
        public ICommand SelectMaskItemCommand { get; private set; } = null!;
        public ICommand SelectMaskComponentCommand { get; private set; } = null!;
        public ICommand ToggleMaskEnabledCommand { get; private set; } = null!;
        public ICommand ToggleComponentEnabledCommand { get; private set; } = null!;
        public ICommand InvertSelectedMaskCommand { get; private set; } = null!;
        public ICommand InvertMaskComponentCommand { get; private set; } = null!;
        public ICommand DeleteMaskCommand { get; private set; } = null!;
        public ICommand DeleteMaskComponentCommand { get; private set; } = null!;
        public ICommand ClearAllMasksCommand { get; private set; } = null!;
        public ICommand ResetSelectedMaskAdjustmentsCommand { get; private set; } = null!;
        public ICommand BeginAddComponentCommand { get; private set; } = null!;
        public ICommand CycleMaskOverlayStyleCommand { get; private set; } = null!;
        public ICommand ApplyMaskPresetCommand { get; private set; } = null!;

        private void InitializeMaskingCommands()
        {
            ToggleMaskModeCommand = new RelayCommand(() => IsMaskMode = !IsMaskMode, () => SelectedPhoto != null);

            CycleMaskOverlayStyleCommand = new RelayCommand(() =>
            {
                MaskOverlayStyleMode = MaskOverlayStyleMode switch
                {
                    MaskOverlayStyle.Tint => MaskOverlayStyle.TintOnBw,
                    MaskOverlayStyle.TintOnBw => MaskOverlayStyle.MaskOnWhiteBlack,
                    _ => MaskOverlayStyle.Tint
                };
            });

            ApplyMaskPresetCommand = new RelayCommand<MaskEffectPreset>(preset =>
            {
                if (preset == null || SelectedMask == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation($"MaskPreset_{preset.Id}", discrete: true);
                SelectedMask.Model.Adjustments = preset.Adjustments.Clone();
                RaiseSelectedMaskBindings();
                ScheduleMaskRender();
            }, _ => SelectedMask != null);

            SelectMaskToolCommand = new RelayCommand<string>(val =>
            {
                if (!Enum.TryParse<MaskComponentType>(val, true, out var tool)) return;
                if (IsAppendingToSelectedMask && SelectedMask != null)
                {
                    AddInstantOrArmedComponent(tool, _pendingMaskBooleanOp);
                    IsAppendingToSelectedMask = false;
                }
                else
                {
                    ActiveMaskTool = tool;
                    // Instant one-click masks for AI heuristic Subject / Sky / Background, and Luma / Color
                    if (tool is MaskComponentType.Subject or MaskComponentType.Sky or MaskComponentType.Background)
                    {
                        CreateMaskWithComponent(tool, MaskBooleanOp.Add, initializeDefaults: true);
                    }
                    else if (SelectedMask == null && (tool == MaskComponentType.LuminanceRange || tool == MaskComponentType.ColorRange))
                    {
                        CreateMaskWithComponent(tool, MaskBooleanOp.Add, initializeDefaults: true);
                    }
                }
            }, _ => SelectedPhoto != null);

            CreateOrSelectMaskCommand = new RelayCommand<string>(val =>
            {
                if (SelectedPhoto == null) return;
                MaskComponentType tool = Enum.TryParse<MaskComponentType>(val, true, out var parsed)
                    ? parsed
                    : ActiveMaskTool;
                IsAppendingToSelectedMask = false;
                CreateMaskWithComponent(tool, MaskBooleanOp.Add, initializeDefaults: true);
            }, _ => SelectedPhoto != null);

            BeginAddComponentCommand = new RelayCommand<string>(val =>
            {
                if (SelectedMask == null) return;
                if (Enum.TryParse<MaskBooleanOp>(val, true, out var op))
                {
                    if (IsAppendingToSelectedMask && _pendingMaskBooleanOp == op)
                    {
                        IsAppendingToSelectedMask = false;
                    }
                    else
                    {
                        _pendingMaskBooleanOp = op;
                        IsAppendingToSelectedMask = true;
                    }
                }
            }, _ => SelectedMask != null);

            SelectMaskItemCommand = new RelayCommand<MaskItemViewModel>(item =>
            {
                if (item != null) SelectedMask = item;
            });

            SelectMaskComponentCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item != null) SelectedMaskComponent = item;
            });

            ToggleMaskEnabledCommand = new RelayCommand<MaskItemViewModel>(item =>
            {
                if (item == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("MaskToggleEnabled", discrete: true);
                item.IsEnabled = !item.IsEnabled;
                ScheduleMaskRender();
            });

            ToggleComponentEnabledCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("MaskCompToggle", discrete: true);
                item.IsEnabled = !item.IsEnabled;
                SelectedMask?.RefreshSummary();
                MaskOverlayInvalidated?.Invoke();
                ScheduleMaskRender();
            });

            InvertSelectedMaskCommand = new RelayCommand(() =>
            {
                if (SelectedMask == null) return;
                SelectedMaskInverted = !SelectedMaskInverted;
            }, () => SelectedMask != null);

            InvertMaskComponentCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("MaskCompInvert", discrete: true);
                item.IsInverted = !item.IsInverted;
                MaskOverlayInvalidated?.Invoke();
                ScheduleMaskRender();
            });

            DeleteMaskCommand = new RelayCommand<MaskItemViewModel>(item =>
            {
                var target = item ?? SelectedMask;
                if (target == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("DeleteMask", discrete: true);
                CurrentEdit.Masks.RemoveAll(m => m.Id == target.Id);
                RefreshMasksFromParameters();
                ScheduleMaskRender();
            });

            DeleteMaskComponentCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || SelectedMask == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("DeleteMaskComp", discrete: true);
                SelectedMask.Model.Components.RemoveAll(c => c.Id == item.Id);
                if (SelectedMask.Model.Components.Count == 0)
                {
                    CurrentEdit.Masks.RemoveAll(m => m.Id == SelectedMask.Id);
                }
                RefreshMasksFromParameters();
                ScheduleMaskRender();
            });

            ClearAllMasksCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null || CurrentEdit.Masks.Count == 0) return;
                RecordUndoBeforeMutation("ClearMasks", discrete: true);
                CurrentEdit.Masks.Clear();
                RefreshMasksFromParameters();
                ScheduleMaskRender();
            }, () => SelectedPhoto != null && Masks.Count > 0);

            ResetSelectedMaskAdjustmentsCommand = new RelayCommand(() =>
            {
                if (SelectedMask == null || SelectedPhoto == null) return;
                RecordUndoBeforeMutation("ResetMaskAdj", discrete: true);
                SelectedMask.Model.Adjustments.Reset();
                RaiseSelectedMaskBindings();
                ScheduleMaskRender();
            }, () => SelectedMask != null);
        }

        private void SetMaskOverlayVisibleSilently(bool visible)
        {
            if (_showMaskOverlay == visible) return;
            _showMaskOverlay = visible;
            OnPropertyChanged(nameof(ShowMaskOverlay));
            OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
        }

        private void SetMaskAdj(Func<MaskAdjustments, float> getter, Action<MaskAdjustments, float> setter, float val, string propName)
        {
            if (SelectedMask == null || SelectedPhoto == null) return;
            if (MathF.Abs(getter(SelectedMask.Model.Adjustments) - val) > 0.004f)
            {
                RecordUndoBeforeMutation($"Mask_{SelectedMask.Id}_{propName}");
                setter(SelectedMask.Model.Adjustments, val);
                OnPropertyChanged(propName);
                SetMaskOverlayVisibleSilently(false);
                ScheduleMaskRender();
            }
        }

        private CancellationTokenSource? _maskRefineCts;
        private DecodedLinearRaw? _maskInteractiveSrcRaw;
        private DecodedLinearRaw? _maskInteractiveProxyRaw;

        private DecodedLinearRaw GetOrBuildMaskInteractiveRaw(DecodedLinearRaw effectivePreviewRaw)
        {
            int targetEdge = Math.Clamp(Math.Max(GetDisplayTargetLongEdge(), 1100), 960, 1440);
            if (Math.Max(effectivePreviewRaw.Width, effectivePreviewRaw.Height) <= targetEdge)
            {
                return effectivePreviewRaw;
            }
            if (ReferenceEquals(_maskInteractiveSrcRaw, effectivePreviewRaw) &&
                _maskInteractiveProxyRaw != null &&
                Math.Max(_maskInteractiveProxyRaw.Width, _maskInteractiveProxyRaw.Height) == targetEdge)
            {
                return _maskInteractiveProxyRaw;
            }
            var down = RenderSupport.DownsampleLinearRaw(effectivePreviewRaw, maxEdge: targetEdge);
            _maskInteractiveSrcRaw = effectivePreviewRaw;
            _maskInteractiveProxyRaw = down;
            return down;
        }

        private void ScheduleMaskRender()
        {
            if (!_suppressRender && SelectedPhoto != null)
            {
                _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            }

            if (_suppressRender || (_activePreviewRaw == null && _activeDecodedRaw == null) || SelectedPhoto == null)
            {
                return;
            }

            if (!IsComparingOriginal)
            {
                _cachedGradedBitmap = null;
            }

            // Instant coalesced ~680px proxy pass (pre-mask cache hit -> ~3-6ms) while dragging sliders
            ScheduleMaskDragPreviewRender();
            ScheduleDebouncedMaskRefine();
        }

        private void ScheduleDebouncedMaskRefine()
        {
            var nextCts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _maskRefineCts, nextCts);
            try { prev?.Cancel(); } catch { }
            var ct = nextCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || !IsMaskMode) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!ct.IsCancellationRequested && IsMaskMode)
                        {
                            ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                        }
                    });
                }
                catch (OperationCanceledException) { }
            }, ct);
        }

        private volatile bool _maskDragRenderRunning;
        private volatile bool _maskDragRenderDirty;

        /// <summary>
        /// Coalescing, non-cancelling proxy render for smooth live overlay/adjustment feedback
        /// while dragging linear/radial gradient handles, brushing, or sliding mask controls.
        /// </summary>
        public void ScheduleMaskDragPreviewRender()
        {
            if (_suppressRender || (_activePreviewRaw == null && _activeDecodedRaw == null) || SelectedPhoto == null)
            {
                return;
            }

            _maskDragRenderDirty = true;
            if (_maskDragRenderRunning)
            {
                return;
            }

            _maskDragRenderRunning = true;
            _ = Task.Run(RunMaskDragPreviewLoop);
        }

        private void RunMaskDragPreviewLoop()
        {
            try
            {
                while (_maskDragRenderDirty)
                {
                    _maskDragRenderDirty = false;

                    var raw = _activePreviewRaw ?? _activeDecodedRaw;
                    var photo = SelectedPhoto;
                    if (_suppressRender || raw == null || photo == null ||
                        !string.Equals(_activeDecodedPath, photo.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }

                    long gen = Volatile.Read(ref _renderGeneration);
                    var snapshot = photo.EditParameters.Clone();
                    bool compare = IsComparingOriginal;
                    string? overlayMaskId = !compare ? GetActiveMaskOverlayId() : null;
                    float baseLift = photo.BaseLiftEv;
                    float asShotK = photo.AsShotKelvin;
                    float asShotTint = photo.AsShotTint;
                    bool applyCrop = !IsCropMode;

                    // Mask components are stored in the framed (post-crop/rotate)
                    // canvas, so the geometry has to be applied before the mask
                    // proxy is built. The render itself still goes through the seam.
                    var effectivePreview = compare
                        ? ImageGeometryTransform.ApplyTransform(raw, snapshot, applyCrop, CancellationToken.None)
                        : GetOrComputeTransformedRaw(photo, raw, snapshot, isFull: false, applyCrop: applyCrop);
                    var fastMaskRaw = GetOrBuildMaskInteractiveRaw(effectivePreview);

                    var maskFrame = AuxiliaryPreviewEngine.RenderPreviewAsync(
                        FujifyOpenImage.Wrap(fastMaskRaw, fastMaskRaw, hasFullResolution: false, sourcePath: null),
                        snapshot, baseLift, asShotK, asShotTint,
                        ApplyPreviewCapabilities(new RenderPreviewRequest(
                            ForceNeutralCompare: compare,
                            IsCroppedCanvas: applyCrop,
                            OverlayMaskId: overlayMaskId,
                            OverlayStyle: MaskOverlayStyleMode,
                            ApplyStraighten: false,
                            ApplyLensCorrection: false,
                            ImageAlreadyTransformed: true)),
                        CancellationToken.None).GetAwaiter().GetResult();
                    var rendered = maskFrame.ToRenderedPhotoResult();

                    if (Volatile.Read(ref _renderGeneration) != gen)
                    {
                        break;
                    }

                    var histL = BuildHistogramPolygon(rendered.HistLuma);
                    var histR = BuildHistogramPolygon(rendered.HistR);
                    var histG = BuildHistogramPolygon(rendered.HistG);
                    var histB = BuildHistogramPolygon(rendered.HistB);

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!IsMaskMode || Volatile.Read(ref _renderGeneration) != gen || SelectedPhoto != photo) return;

                        var wb = CreateWriteableBitmap(rendered);
                        PreviewBitmap = wb;
                        RoiPreviewBitmap = null;
                        // Keep ReferencePixelWidth/Height untouched during low-res mask proxy frames
                        // so Stretch="Fill" maintains exact zoom & handle alignment without jumping.
                        if (ReferencePixelWidth <= 0 || ReferencePixelHeight <= 0)
                        {
                            ReferencePixelWidth = rendered.Width;
                            ReferencePixelHeight = rendered.Height;
                        }
                        HistLumaPoints = histL;
                        HistRedPoints = histR;
                        HistGreenPoints = histG;
                        HistBluePoints = histB;
                    });
                }
            }
            catch
            {
            }
            finally
            {
                _maskDragRenderRunning = false;
            }
        }

        public void BeginMaskInteraction()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation("MaskGeometry", discrete: true);
        }

        public void CommitMaskInteraction()
        {
            if (SelectedPhoto == null) return;
            SelectedMask?.RefreshSummary();
            SelectedMaskComponent?.RefreshLabels();
            _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
        }

        private string? GetActiveMaskOverlayId()
        {
            if (!IsMaskMode || !ShowMaskOverlay) return null;
            return ShowAllMaskOverlays ? LocalMaskEnhancements.AllMasksOverlayToken : SelectedMask?.Id;
        }

        public (double ScaleX, double ScaleY) GetMaskUncropDisplayScale()
        {
            if (!IsCropMode && CurrentEdit.HasCrop)
            {
                return (
                    1.0 / MathF.Max(0.01f, CurrentEdit.CropWidth),
                    1.0 / MathF.Max(0.01f, CurrentEdit.CropHeight));
            }
            return (1.0, 1.0);
        }

        public (float Ux, float Uy) DisplayedNormalizedToUncropped(float dx, float dy) =>
            IsCropMode
                ? (Math.Clamp(dx, 0f, 1f), Math.Clamp(dy, 0f, 1f))
                : SpotCoordinateMapper.DisplayedToPlane(CurrentEdit, dx, dy, SpotSourceAspect);

        public (float Dx, float Dy) UncroppedToDisplayedNormalized(float ux, float uy) =>
            IsCropMode
                ? (ux, uy)
                : SpotCoordinateMapper.PlaneToDisplayed(CurrentEdit, ux, uy, SpotSourceAspect);

        public MaskComponent CreateMaskWithComponent(MaskComponentType type, MaskBooleanOp op, bool initializeDefaults)
        {
            RecordUndoBeforeMutation("AddMask", discrete: true);
            ActiveMaskTool = type;

            var comp = CreateDefaultComponent(type, op, initializeDefaults);

            ImageMask targetMask;
            if (op != MaskBooleanOp.Add || (IsAppendingToSelectedMask && SelectedMask != null))
            {
                targetMask = SelectedMask?.Model ?? new ImageMask { Name = $"Mask {CurrentEdit.Masks.Count + 1}" };
                if (!CurrentEdit.Masks.Contains(targetMask))
                {
                    CurrentEdit.Masks.Add(targetMask);
                }
                targetMask.Components.Add(comp);
                IsAppendingToSelectedMask = false;
            }
            else
            {
                int idx = CurrentEdit.Masks.Count + 1;
                targetMask = new ImageMask
                {
                    Name = $"Mask {idx}",
                    Components = new() { comp }
                };
                CurrentEdit.Masks.Add(targetMask);
            }

            RefreshMasksFromParameters(selectMaskId: targetMask.Id, selectComponentId: comp.Id);
            SetMaskOverlayVisibleSilently(true);
            MaskOverlayInvalidated?.Invoke();
            if (initializeDefaults)
            {
                ScheduleMaskRender();
            }
            return comp;
        }

        private void AddInstantOrArmedComponent(MaskComponentType tool, MaskBooleanOp op)
        {
            if (SelectedMask == null) return;
            RecordUndoBeforeMutation("AddMaskComponent", discrete: true);
            ActiveMaskTool = tool;
            var comp = CreateDefaultComponent(tool, op, initializeDefaults: true);
            SelectedMask.Model.Components.Add(comp);
            RefreshMasksFromParameters(selectMaskId: SelectedMask.Id, selectComponentId: comp.Id);
            SetMaskOverlayVisibleSilently(true);
            MaskOverlayInvalidated?.Invoke();
            ScheduleMaskRender();
        }

        private static MaskComponent CreateDefaultComponent(MaskComponentType type, MaskBooleanOp op, bool initializeDefaults)
        {
            var comp = new MaskComponent
            {
                Type = type,
                Operation = op
            };
            if (!initializeDefaults)
            {
                if (type == MaskComponentType.RadialGradient)
                {
                    comp.RadiusX = 0.02f;
                    comp.RadiusY = 0.02f;
                }
            }
            return comp;
        }

        public MaskBrushStroke StartNewBrushStroke(float ux, float uy, bool isEraser = false, float pressure = 1f)
        {
            RecordUndoBeforeMutation("MaskBrush", discrete: true);

            MaskComponent? targetBrush = null;
            if (SelectedMaskComponent?.Model.Type == MaskComponentType.Brush && !IsAppendingToSelectedMask)
            {
                targetBrush = SelectedMaskComponent.Model;
            }
            else if (IsAppendingToSelectedMask && SelectedMask != null)
            {
                targetBrush = CreateDefaultComponent(MaskComponentType.Brush, _pendingMaskBooleanOp, initializeDefaults: false);
                SelectedMask.Model.Components.Add(targetBrush);
                IsAppendingToSelectedMask = false;
                RefreshMasksFromParameters(selectMaskId: SelectedMask.Id, selectComponentId: targetBrush.Id);
            }
            else
            {
                targetBrush = CreateMaskWithComponent(MaskComponentType.Brush, MaskBooleanOp.Add, initializeDefaults: false);
            }

            var stroke = new MaskBrushStroke
            {
                RadiusNorm = BrushRadiusNorm,
                Feather = BrushFeather,
                Flow = BrushFlow,
                Density = BrushDensity,
                IsEraser = isEraser,
                AutoMask = BrushAutoMask,
                Points = new() { new MaskStrokePoint(ux, uy) },
                Pressures = new() { Math.Clamp(pressure, 0.05f, 1f) }
            };
            targetBrush.Strokes.Add(stroke);
            return stroke;
        }

        public void AddObjectHintAt(float ux, float uy)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation("ObjectMaskHint", discrete: true);

            MaskComponent? comp = null;
            if (SelectedMaskComponent?.Model.Type == MaskComponentType.ObjectSelection && !IsAppendingToSelectedMask)
            {
                comp = SelectedMaskComponent.Model;
            }
            else
            {
                var op = IsAppendingToSelectedMask ? _pendingMaskBooleanOp : MaskBooleanOp.Add;
                if (IsAppendingToSelectedMask && SelectedMask != null)
                {
                    comp = CreateDefaultComponent(MaskComponentType.ObjectSelection, op, initializeDefaults: false);
                    SelectedMask.Model.Components.Add(comp);
                    IsAppendingToSelectedMask = false;
                    RefreshMasksFromParameters(selectMaskId: SelectedMask.Id, selectComponentId: comp.Id);
                }
                else
                {
                    comp = CreateMaskWithComponent(MaskComponentType.ObjectSelection, MaskBooleanOp.Add, initializeDefaults: false);
                }
            }

            comp.ObjectHints.Add(new MaskStrokePoint(Math.Clamp(ux, 0f, 1f), Math.Clamp(uy, 0f, 1f)));
            SetMaskOverlayVisibleSilently(true);
            ScheduleMaskRender();
        }

        public bool SampleAndApplyRangeAt(float ux, float uy)
        {
            var bmp = PreviewBitmap;
            if (bmp == null || SelectedPhoto == null) return false;

            var (dx, dy) = UncroppedToDisplayedNormalized(ux, uy);
            int px = Math.Clamp((int)MathF.Round(dx * (bmp.PixelSize.Width - 1)), 0, bmp.PixelSize.Width - 1);
            int py = Math.Clamp((int)MathF.Round(dy * (bmp.PixelSize.Height - 1)), 0, bmp.PixelSize.Height - 1);

            float r, g, b;
            try
            {
                using var fb = bmp.Lock();
                IntPtr ptr = fb.Address + py * fb.RowBytes + px * 4;
                byte[] bgra = new byte[4];
                Marshal.Copy(ptr, bgra, 0, 4);
                b = bgra[0] / 255f;
                g = bgra[1] / 255f;
                r = bgra[2] / 255f;
            }
            catch
            {
                return false;
            }

            float lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            MaskEvaluator.RgbToHsl(r, g, b, out float hue, out _, out _);

            if (ActiveMaskTool == MaskComponentType.LuminanceRange)
            {
                MaskComponent comp;
                if (SelectedMaskComponent?.Model.Type == MaskComponentType.LuminanceRange && !IsAppendingToSelectedMask)
                {
                    RecordUndoBeforeMutation("PickLumaRange");
                    comp = SelectedMaskComponent.Model;
                }
                else
                {
                    comp = CreateMaskWithComponent(MaskComponentType.LuminanceRange, IsAppendingToSelectedMask ? _pendingMaskBooleanOp : MaskBooleanOp.Add, initializeDefaults: false);
                }
                comp.MinLuma = Math.Clamp(lum - 0.14f, 0f, 1f);
                comp.MaxLuma = Math.Clamp(lum + 0.14f, 0f, 1f);
                comp.LumaSmoothness = 0.16f;
                RaiseSelectedComponentBindings();
                ScheduleMaskRender();
                return true;
            }
            if (ActiveMaskTool == MaskComponentType.ColorRange)
            {
                MaskComponent comp;
                if (SelectedMaskComponent?.Model.Type == MaskComponentType.ColorRange && !IsAppendingToSelectedMask)
                {
                    RecordUndoBeforeMutation("PickColorRange");
                    comp = SelectedMaskComponent.Model;
                }
                else
                {
                    comp = CreateMaskWithComponent(MaskComponentType.ColorRange, IsAppendingToSelectedMask ? _pendingMaskBooleanOp : MaskBooleanOp.Add, initializeDefaults: false);
                }
                comp.TargetHue = hue;
                comp.HueRange = 0.09f;
                comp.ColorSmoothness = 0.08f;
                RaiseSelectedComponentBindings();
                ScheduleMaskRender();
                return true;
            }

            return false;
        }

        public void RefreshMasksFromParameters(string? selectMaskId = null, string? selectComponentId = null)
        {
            string? targetMaskId = selectMaskId ?? SelectedMask?.Id;
            string? targetCompId = selectComponentId ?? SelectedMaskComponent?.Id;

            Masks.Clear();
            MaskItemViewModel? nextSelected = null;
            bool greyCardMasks = _renderEngineSeam.Kind == RenderEngineKind.GreyCard &&
                !(_renderEngineSeam is FallbackRenderEngine { IsFallbackActive: true });
            List<UnsupportedMask> unsupported = greyCardMasks
                ? GreyCardMaskConverter.Convert(
                    CurrentEdit.Masks, GreyCardEditMapper.DefaultFrameAspect).Unsupported
                : new List<UnsupportedMask>();
            foreach (var mask in CurrentEdit.Masks)
            {
                var vm = new MaskItemViewModel(mask);
                if (greyCardMasks)
                {
                    string[] fields = unsupported
                        .Where(u => string.Equals(u.MaskId, mask.Id, StringComparison.Ordinal))
                        .Select(u => string.Equals(u.Field, "brush.stroke.automask", StringComparison.Ordinal)
                            ? LocalizationManager.Tr("EditorGcBrushAutoMask")
                            : u.Field)
                        .Distinct()
                        .ToArray();
                    if (fields.Length > 0)
                    {
                        vm.UnsupportedNotice = string.Join(", ", fields);
                    }
                }
                Masks.Add(vm);
                if (nextSelected == null || string.Equals(mask.Id, targetMaskId, StringComparison.Ordinal))
                {
                    if (string.Equals(mask.Id, targetMaskId, StringComparison.Ordinal))
                    {
                        nextSelected = vm;
                    }
                }
            }
            nextSelected ??= Masks.FirstOrDefault();

            _selectedMask = null;
            SelectedMask = nextSelected;

            if (nextSelected != null && targetCompId != null)
            {
                var match = ActiveMaskComponents.FirstOrDefault(c => string.Equals(c.Id, targetCompId, StringComparison.Ordinal));
                if (match != null) SelectedMaskComponent = match;
            }

            OnPropertyChanged(nameof(HasMasks));
            OnPropertyChanged(nameof(MasksCountLabel));
            (ClearAllMasksCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }

        private void RefreshActiveMaskComponents()
        {
            ActiveMaskComponents.Clear();
            if (SelectedMask == null)
            {
                SelectedMaskComponent = null;
                return;
            }

            foreach (var comp in SelectedMask.Model.Components)
            {
                ActiveMaskComponents.Add(new MaskComponentItemViewModel(comp));
            }
            SelectedMaskComponent = ActiveMaskComponents.FirstOrDefault();
        }

        private void RaiseSelectedMaskBindings()
        {
            OnPropertyChanged(nameof(HasSelectedMask));
            OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
            OnPropertyChanged(nameof(SelectedMaskOpacity));
            OnPropertyChanged(nameof(SelectedMaskRefineEdges));
            OnPropertyChanged(nameof(SelectedMaskName));
            OnPropertyChanged(nameof(SelectedMaskInverted));
            OnPropertyChanged(nameof(SelectedMaskAmount));
            OnPropertyChanged(nameof(SelectedMaskExposureEv));
            OnPropertyChanged(nameof(SelectedMaskContrast));
            OnPropertyChanged(nameof(SelectedMaskHighlights));
            OnPropertyChanged(nameof(SelectedMaskShadows));
            OnPropertyChanged(nameof(SelectedMaskWhites));
            OnPropertyChanged(nameof(SelectedMaskBlacks));
            OnPropertyChanged(nameof(SelectedMaskTemperature));
            OnPropertyChanged(nameof(SelectedMaskTint));
            OnPropertyChanged(nameof(SelectedMaskHueShift));
            OnPropertyChanged(nameof(SelectedMaskSaturation));
            OnPropertyChanged(nameof(SelectedMaskVibrance));
            OnPropertyChanged(nameof(SelectedMaskTexture));
            OnPropertyChanged(nameof(SelectedMaskClarity));
            OnPropertyChanged(nameof(SelectedMaskDehaze));
            OnPropertyChanged(nameof(SelectedMaskSharpness));
            OnPropertyChanged(nameof(SelectedMaskNoiseReduction));
            OnPropertyChanged(nameof(SelectedMaskMoire));
            OnPropertyChanged(nameof(SelectedMaskDefringe));
            OnPropertyChanged(nameof(SelectedMaskColorHue));
            OnPropertyChanged(nameof(SelectedMaskColorSat));
            OnPropertyChanged(nameof(SelectedMaskLensBlur));
            OnPropertyChanged(nameof(SelectedMaskLensBlurOutside));
            (ApplyMaskPresetCommand as RelayCommand<MaskEffectPreset>)?.NotifyCanExecuteChanged();
            (InvertSelectedMaskCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetSelectedMaskAdjustmentsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (BeginAddComponentCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
        }

        private void RaiseSelectedComponentBindings()
        {
            OnPropertyChanged(nameof(IsSelectedComponentRadial));
            OnPropertyChanged(nameof(IsSelectedComponentLuma));
            OnPropertyChanged(nameof(IsSelectedComponentColor));
            OnPropertyChanged(nameof(IsSelectedComponentBrush));
            OnPropertyChanged(nameof(SelectedComponentName));
            OnPropertyChanged(nameof(SelectedComponentFeather));
            OnPropertyChanged(nameof(SelectedComponentLumaMin));
            OnPropertyChanged(nameof(SelectedComponentLumaMax));
            OnPropertyChanged(nameof(SelectedComponentLumaSmoothness));
            OnPropertyChanged(nameof(SelectedComponentColorHueDeg));
            OnPropertyChanged(nameof(SelectedComponentColorRange));
        }

        private void NotifyMaskCommandStates()
        {
            (ToggleMaskModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectMaskToolCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (CreateOrSelectMaskCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (ClearAllMasksCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
