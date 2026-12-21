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
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Narrow host contract the mask controller needs from
    /// <see cref="PhotoEditorViewModel"/>. It exposes only the editor state the
    /// mask list, selection and adjustment commands read or write, so the
    /// controller can be reasoned about without dragging the whole editor view
    /// model along.
    /// </summary>
    public interface IEditorMaskHost
    {
        EditorControlAvailability Controls { get; }
        EditorPhotoItem? SelectedPhoto { get; }
        RawEditParameters CurrentEdit { get; }
        bool IsCropMode { get; set; }
        bool IsSpotMode { get; set; }
        bool IsRedEyeMode { get; set; }
        bool IsFilmRecipeMode { get; }
        ICommand SetEditorModeCommand { get; }
        int SpotSourcePixelWidth { get; }
        int SpotSourcePixelHeight { get; }
        bool IsGreyCardRenderEngine { get; }
        void NotifyToolModeActivatedForMobile(string tab);
        void RaiseMobileLayoutProperties();
        void RaiseToolVisibilityProperties();
        void ScheduleRender(bool immediate, bool skipDebounce, bool saveToCatalog);
        void ScheduleMaskRender();
        void InvalidateViewportPresentation();
        void RecordUndoBeforeMutation(string groupKey, bool discrete);
        void UpsertCatalogEntry();
        void RaiseMaskOverlayInvalidated();
    }

    /// <summary>
    /// Owns the mask editing state: the mask and component projections,
    /// selection, tool and overlay settings, brush settings, per-mask and
    /// per-component adjustments, and their commands. The view model keeps thin
    /// forwarding members so existing AXAML bindings and tests keep working
    /// while this class owns the behavior. The mask render scheduler, native
    /// drag loop and coordinate mapping stay on the view model.
    /// </summary>
    public sealed class EditorMaskController : ViewModelBase
    {
        private readonly IEditorMaskHost _host;

        public EditorMaskController(IEditorMaskHost host)
        {
            _host = host;
        }

        public ObservableCollection<MaskItemViewModel> Masks { get; } = new();
        public ObservableCollection<MaskComponentItemViewModel> ActiveMaskComponents { get; } = new();

        private bool _isMaskMode;
        public bool IsMaskMode
        {
            get => _isMaskMode;
            set
            {
                if (value && !_host.Controls.MasksEnabled) return;
                if (SetProperty(ref _isMaskMode, value))
                {
                    _host.InvalidateViewportPresentation();
                    if (value)
                    {
                        if (_host.IsCropMode) _host.IsCropMode = false;
                        if (_host.IsSpotMode) _host.IsSpotMode = false;
                        if (_host.IsRedEyeMode) _host.IsRedEyeMode = false;
                        if (_host.IsFilmRecipeMode) _host.SetEditorModeCommand.Execute(EditorModeKeys.FullEditor);
                        _host.NotifyToolModeActivatedForMobile(EditorMobileTabs.Mask);
                    }
                    else
                    {
                        _host.RaiseMobileLayoutProperties();
                    }
                    _host.RaiseToolVisibilityProperties();
                    OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
                    _host.RaiseMaskOverlayInvalidated();
                    _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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
                    if (IsMaskMode)
                    {
                        // Host frames embed the mask overlay; a replacement
                        // render is scheduled just below for this state.
                        _host.InvalidateViewportPresentation();
                    }
                    OnPropertyChanged(nameof(IsShowingActiveMaskOverlay));
                    if (IsMaskMode)
                    {
                        _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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
                    _host.RaiseMaskOverlayInvalidated();
                }
            }
        }

        public bool IsMaskToolBrush => ActiveMaskTool == MaskComponentType.Brush;
        public bool IsMaskToolLinear => ActiveMaskTool == MaskComponentType.LinearGradient;
        public bool IsMaskToolRadial => ActiveMaskTool == MaskComponentType.RadialGradient;
        public bool IsMaskToolLuma => ActiveMaskTool == MaskComponentType.LuminanceRange;
        public bool IsMaskToolColor => ActiveMaskTool == MaskComponentType.ColorRange;

        private bool _showAllMaskOverlays;
        public bool ShowAllMaskOverlays
        {
            get => _showAllMaskOverlays;
            set
            {
                if (SetProperty(ref _showAllMaskOverlays, value))
                {
                    _host.InvalidateViewportPresentation();
                    if (value && !ShowMaskOverlay) SetMaskOverlayVisibleSilently(true);
                    _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        // Host frames embed the overlay style; a replacement
                        // render is scheduled just below for this state.
                        _host.InvalidateViewportPresentation();
                    }
                    OnPropertyChanged(nameof(MaskOverlayStyleLabel));
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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

        /// <summary>The armed boolean operation for the next component; the
        /// view model's sample-at-point path reads it.</summary>
        internal MaskBooleanOp PendingMaskBooleanOp => _pendingMaskBooleanOp;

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
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        // Host frames embed the selected mask overlay; a
                        // replacement render is scheduled just below.
                        _host.InvalidateViewportPresentation();
                    }
                    if (prev != null) prev.IsSelected = false;
                    if (value != null) value.IsSelected = true;
                    RefreshActiveMaskComponents();
                    RaiseSelectedMaskBindings();
                    _host.RaiseMaskOverlayInvalidated();
                    if (IsMaskMode && ShowMaskOverlay)
                    {
                        _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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
                    _host.RaiseMaskOverlayInvalidated();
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
                    _host.RaiseMaskOverlayInvalidated();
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

        public string SelectedMaskName
        {
            get => SelectedMask?.Model.Name ?? string.Empty;
            set
            {
                if (SelectedMask == null || string.IsNullOrWhiteSpace(value)) return;
                string trimmed = value.Trim();
                if (SelectedMask.Model.Name != trimmed)
                {
                    // Non-discrete: a typing burst coalesces into one undo step.
                    _host.RecordUndoBeforeMutation($"MaskRename_{SelectedMask.Id}", discrete: false);
                    SelectedMask.Model.Name = trimmed;
                    SelectedMask.RefreshSummary();
                    OnPropertyChanged();
                    _host.UpsertCatalogEntry();
                }
            }
        }

        public string SelectedComponentName
        {
            get => SelectedMaskComponent?.TypeLabel ?? string.Empty;
            set
            {
                if (SelectedMaskComponent == null) return;
                string trimmed = value?.Trim() ?? string.Empty;
                if (SelectedMaskComponent.Model.Name != trimmed)
                {
                    // Non-discrete: a typing burst coalesces into one undo step.
                    _host.RecordUndoBeforeMutation($"MaskCompRename_{SelectedMaskComponent.Id}", discrete: false);
                    SelectedMaskComponent.Model.Name = trimmed;
                    SelectedMaskComponent.RefreshLabels();
                    SelectedMask?.RefreshSummary();
                    OnPropertyChanged();
                    _host.UpsertCatalogEntry();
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
                    _host.RecordUndoBeforeMutation("MaskRefineEdges", discrete: false);
                    SelectedMask.Model.RefineEdges = c;
                    OnPropertyChanged();
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskOpacity", discrete: false);
                    SelectedMask.Model.Opacity = c;
                    OnPropertyChanged();
                    SetMaskOverlayVisibleSilently(false);
                    _host.ScheduleMaskRender();
                }
            }
        }

        public bool SelectedMaskInverted
        {
            get => SelectedMask?.Model.IsInverted ?? false;
            set
            {
                if (SelectedMask == null || SelectedMask.Model.IsInverted == value) return;
                _host.RecordUndoBeforeMutation("MaskInvert", discrete: true);
                SelectedMask.Model.IsInverted = value;
                SelectedMask.RefreshSummary();
                OnPropertyChanged();
                _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskCompFeather", discrete: false);
                    SelectedMaskComponent.Model.Feather = c;
                    OnPropertyChanged();
                    _host.RaiseMaskOverlayInvalidated();
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskLumaMin", discrete: false);
                    SelectedMaskComponent.Model.MinLuma = c;
                    if (SelectedMaskComponent.Model.MaxLuma < c) SelectedMaskComponent.Model.MaxLuma = c;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedComponentLumaMax));
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskLumaMax", discrete: false);
                    SelectedMaskComponent.Model.MaxLuma = c;
                    if (SelectedMaskComponent.Model.MinLuma > c) SelectedMaskComponent.Model.MinLuma = c;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SelectedComponentLumaMin));
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskLumaSmooth", discrete: false);
                    SelectedMaskComponent.Model.LumaSmoothness = c;
                    OnPropertyChanged();
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskColorHue", discrete: false);
                    SelectedMaskComponent.Model.TargetHue = c;
                    OnPropertyChanged();
                    _host.ScheduleMaskRender();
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
                    _host.RecordUndoBeforeMutation("MaskColorRange", discrete: false);
                    SelectedMaskComponent.Model.HueRange = c;
                    OnPropertyChanged();
                    _host.ScheduleMaskRender();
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

        public void InitCommands()
        {
            ToggleMaskModeCommand = new RelayCommand(() => IsMaskMode = !IsMaskMode, () => _host.SelectedPhoto != null);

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
                if (preset == null || SelectedMask == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation($"MaskPreset_{preset.Id}", discrete: true);
                SelectedMask.Model.Adjustments = preset.Adjustments.Clone();
                RaiseSelectedMaskBindings();
                _host.ScheduleMaskRender();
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
                    // Instant one-click masks for Luma / Color
                    if (SelectedMask == null && (tool == MaskComponentType.LuminanceRange || tool == MaskComponentType.ColorRange))
                    {
                        CreateMaskWithComponent(tool, MaskBooleanOp.Add, initializeDefaults: true);
                    }
                }
            }, _ => _host.SelectedPhoto != null);

            CreateOrSelectMaskCommand = new RelayCommand<string>(val =>
            {
                if (_host.SelectedPhoto == null) return;
                MaskComponentType tool = Enum.TryParse<MaskComponentType>(val, true, out var parsed)
                    ? parsed
                    : ActiveMaskTool;
                IsAppendingToSelectedMask = false;
                CreateMaskWithComponent(tool, MaskBooleanOp.Add, initializeDefaults: true);
            }, _ => _host.SelectedPhoto != null);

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
                if (item == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation("MaskToggleEnabled", discrete: true);
                item.IsEnabled = !item.IsEnabled;
                _host.ScheduleMaskRender();
            });

            ToggleComponentEnabledCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation("MaskCompToggle", discrete: true);
                item.IsEnabled = !item.IsEnabled;
                SelectedMask?.RefreshSummary();
                _host.RaiseMaskOverlayInvalidated();
                _host.ScheduleMaskRender();
            });

            InvertSelectedMaskCommand = new RelayCommand(() =>
            {
                if (SelectedMask == null) return;
                SelectedMaskInverted = !SelectedMaskInverted;
            }, () => SelectedMask != null);

            InvertMaskComponentCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation("MaskCompInvert", discrete: true);
                item.IsInverted = !item.IsInverted;
                _host.RaiseMaskOverlayInvalidated();
                _host.ScheduleMaskRender();
            });

            DeleteMaskCommand = new RelayCommand<MaskItemViewModel>(item =>
            {
                var target = item ?? SelectedMask;
                if (target == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation("DeleteMask", discrete: true);
                _host.CurrentEdit.Masks.RemoveAll(m => m.Id == target.Id);
                RefreshMasksFromParameters();
                _host.ScheduleMaskRender();
            });

            DeleteMaskComponentCommand = new RelayCommand<MaskComponentItemViewModel>(item =>
            {
                if (item == null || SelectedMask == null || _host.SelectedPhoto == null) return;
                var components = SelectedMask.Model.Components;
                int index = components.FindIndex(c => c.Id == item.Id);
                if (index < 0) return;
                _host.RecordUndoBeforeMutation("DeleteMaskComp", discrete: true);
                components.RemoveAt(index);
                if (components.Count == 0)
                {
                    _host.CurrentEdit.Masks.RemoveAll(m => m.Id == SelectedMask.Id);
                }
                else if (index == 0 && components[0].Operation != MaskBooleanOp.Add)
                {
                    // A leading Subtract/Intersect has no base to apply to: the
                    // surviving first component now starts the mask, so it is
                    // promoted to Add.
                    components[0].Operation = MaskBooleanOp.Add;
                }
                RefreshMasksFromParameters();
                _host.ScheduleMaskRender();
            });

            ClearAllMasksCommand = new RelayCommand(() =>
            {
                if (_host.SelectedPhoto == null || _host.CurrentEdit.Masks.Count == 0) return;
                _host.RecordUndoBeforeMutation("ClearMasks", discrete: true);
                _host.CurrentEdit.Masks.Clear();
                RefreshMasksFromParameters();
                _host.ScheduleMaskRender();
            }, () => _host.SelectedPhoto != null && Masks.Count > 0);

            ResetSelectedMaskAdjustmentsCommand = new RelayCommand(() =>
            {
                if (SelectedMask == null || _host.SelectedPhoto == null) return;
                _host.RecordUndoBeforeMutation("ResetMaskAdj", discrete: true);
                SelectedMask.Model.Adjustments.Reset();
                RaiseSelectedMaskBindings();
                _host.ScheduleMaskRender();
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
            if (SelectedMask == null || _host.SelectedPhoto == null) return;
            if (MathF.Abs(getter(SelectedMask.Model.Adjustments) - val) > 0.004f)
            {
                _host.RecordUndoBeforeMutation($"Mask_{SelectedMask.Id}_{propName}", discrete: false);
                setter(SelectedMask.Model.Adjustments, val);
                OnPropertyChanged(propName);
                SetMaskOverlayVisibleSilently(false);
                _host.ScheduleMaskRender();
            }
        }

        public void BeginMaskInteraction()
        {
            if (_host.SelectedPhoto == null) return;
            _host.RecordUndoBeforeMutation("MaskGeometry", discrete: true);
        }

        public void CommitMaskInteraction()
        {
            if (_host.SelectedPhoto == null) return;
            SelectedMask?.RefreshSummary();
            SelectedMaskComponent?.RefreshLabels();
            _host.UpsertCatalogEntry();
            _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
        }

        public MaskComponent CreateMaskWithComponent(MaskComponentType type, MaskBooleanOp op, bool initializeDefaults)
        {
            _host.RecordUndoBeforeMutation("AddMask", discrete: true);
            ActiveMaskTool = type;

            var comp = CreateDefaultComponent(type, op, initializeDefaults);

            ImageMask targetMask;
            if (op != MaskBooleanOp.Add || (IsAppendingToSelectedMask && SelectedMask != null))
            {
                targetMask = SelectedMask?.Model ?? new ImageMask { Name = $"Mask {_host.CurrentEdit.Masks.Count + 1}" };
                if (!_host.CurrentEdit.Masks.Contains(targetMask))
                {
                    _host.CurrentEdit.Masks.Add(targetMask);
                }
                targetMask.Components.Add(comp);
                IsAppendingToSelectedMask = false;
            }
            else
            {
                int idx = _host.CurrentEdit.Masks.Count + 1;
                targetMask = new ImageMask
                {
                    Name = $"Mask {idx}",
                    Components = new() { comp }
                };
                _host.CurrentEdit.Masks.Add(targetMask);
            }

            RefreshMasksFromParameters(selectMaskId: targetMask.Id, selectComponentId: comp.Id);
            SetMaskOverlayVisibleSilently(true);
            _host.RaiseMaskOverlayInvalidated();
            if (initializeDefaults)
            {
                _host.ScheduleMaskRender();
            }
            return comp;
        }

        private void AddInstantOrArmedComponent(MaskComponentType tool, MaskBooleanOp op)
        {
            if (SelectedMask == null) return;
            _host.RecordUndoBeforeMutation("AddMaskComponent", discrete: true);
            ActiveMaskTool = tool;
            var comp = CreateDefaultComponent(tool, op, initializeDefaults: true);
            SelectedMask.Model.Components.Add(comp);
            RefreshMasksFromParameters(selectMaskId: SelectedMask.Id, selectComponentId: comp.Id);
            SetMaskOverlayVisibleSilently(true);
            _host.RaiseMaskOverlayInvalidated();
            _host.ScheduleMaskRender();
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
            _host.RecordUndoBeforeMutation("MaskBrush", discrete: true);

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
                AutoMask = false,
                Points = new() { new MaskStrokePoint(ux, uy) },
                Pressures = new() { Math.Clamp(pressure, 0.05f, 1f) }
            };
            targetBrush.Strokes.Add(stroke);
            return stroke;
        }

        public void RefreshMasksFromParameters(string? selectMaskId = null, string? selectComponentId = null)
        {
            string? targetMaskId = selectMaskId ?? SelectedMask?.Id;
            string? targetCompId = selectComponentId ?? SelectedMaskComponent?.Id;

            Masks.Clear();
            MaskItemViewModel? nextSelected = null;
            bool greyCardMasks = _host.IsGreyCardRenderEngine;
            List<UnsupportedMask> unsupported = greyCardMasks
                ? GreyCardMaskConverter.Convert(
                    _host.CurrentEdit.Masks, _host.CurrentEdit,
                    _host.SpotSourcePixelWidth, _host.SpotSourcePixelHeight).Unsupported
                : new List<UnsupportedMask>();
            foreach (var mask in _host.CurrentEdit.Masks)
            {
                var vm = new MaskItemViewModel(mask);
                if (greyCardMasks)
                {
                    string[] fields = unsupported
                        .Where(u => string.Equals(u.MaskId, mask.Id, StringComparison.Ordinal))
                        .Select(u => u.Field)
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

            if (nextSelected == null)
            {
                // SetProperty sees null == null and skips the SelectedMask
                // setter's refresh. A deleted last mask must still drop its
                // component list, component selection and panel bindings.
                RefreshActiveMaskComponents();
                RaiseSelectedMaskBindings();
                _host.RaiseMaskOverlayInvalidated();
            }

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
            OnPropertyChanged(nameof(SelectedMaskDefringe));
            OnPropertyChanged(nameof(SelectedMaskColorHue));
            OnPropertyChanged(nameof(SelectedMaskColorSat));
            (ApplyMaskPresetCommand as RelayCommand<MaskEffectPreset>)?.NotifyCanExecuteChanged();
            (InvertSelectedMaskCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetSelectedMaskAdjustmentsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (BeginAddComponentCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
        }

        internal void RaiseSelectedComponentBindings()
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

        public void NotifyCommandStates()
        {
            (ToggleMaskModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SelectMaskToolCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (CreateOrSelectMaskCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (ClearAllMasksCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
