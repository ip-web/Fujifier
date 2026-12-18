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
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Thin forwarding surface for the mask controller. Mask list, selection,
    /// tool and overlay state, brush settings, per-mask adjustments and their
    /// commands live in <see cref="EditorMaskController"/>; the members stay on
    /// the view model so compiled AXAML bindings and tests keep their names.
    /// The mask render scheduler, native drag loop and coordinate mapping stay
    /// here because they are render-pipeline and pointer operations.
    /// </summary>
    public sealed partial class PhotoEditorViewModel : ViewModelBase, IEditorMaskHost
    {
        private readonly EditorMaskController _mask;

        public event Action? MaskOverlayInvalidated;

        private void OnMaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                OnPropertyChanged(e.PropertyName);
            }
        }

        private void InitializeMaskingCommands() => _mask.InitCommands();

        private void NotifyMaskCommandStates() => _mask.NotifyCommandStates();

        public ObservableCollection<MaskItemViewModel> Masks => _mask.Masks;
        public ObservableCollection<MaskComponentItemViewModel> ActiveMaskComponents => _mask.ActiveMaskComponents;

        public bool IsMaskMode
        {
            get => _mask.IsMaskMode;
            set => _mask.IsMaskMode = value;
        }

        public bool ShowMaskOverlay
        {
            get => _mask.ShowMaskOverlay;
            set => _mask.ShowMaskOverlay = value;
        }

        public bool IsShowingActiveMaskOverlay => _mask.IsShowingActiveMaskOverlay;

        public MaskComponentType ActiveMaskTool
        {
            get => _mask.ActiveMaskTool;
            set => _mask.ActiveMaskTool = value;
        }

        public bool IsMaskToolBrush => _mask.IsMaskToolBrush;
        public bool IsMaskToolLinear => _mask.IsMaskToolLinear;
        public bool IsMaskToolRadial => _mask.IsMaskToolRadial;
        public bool IsMaskToolLuma => _mask.IsMaskToolLuma;
        public bool IsMaskToolColor => _mask.IsMaskToolColor;

        public bool ShowAllMaskOverlays
        {
            get => _mask.ShowAllMaskOverlays;
            set => _mask.ShowAllMaskOverlays = value;
        }

        public MaskOverlayStyle MaskOverlayStyleMode
        {
            get => _mask.MaskOverlayStyleMode;
            set => _mask.MaskOverlayStyleMode = value;
        }

        public string MaskOverlayStyleLabel => _mask.MaskOverlayStyleLabel;

        public bool IsAppendingToSelectedMask
        {
            get => _mask.IsAppendingToSelectedMask;
            set => _mask.IsAppendingToSelectedMask = value;
        }

        public bool IsCreatingNewMaskMode => _mask.IsCreatingNewMaskMode;
        public bool IsMaskOpAdd => _mask.IsMaskOpAdd;
        public bool IsMaskOpSubtract => _mask.IsMaskOpSubtract;
        public bool IsMaskOpIntersect => _mask.IsMaskOpIntersect;

        public MaskItemViewModel? SelectedMask
        {
            get => _mask.SelectedMask;
            set => _mask.SelectedMask = value;
        }

        public MaskComponentItemViewModel? SelectedMaskComponent
        {
            get => _mask.SelectedMaskComponent;
            set => _mask.SelectedMaskComponent = value;
        }

        public bool HasMasks => _mask.HasMasks;
        public bool HasSelectedMask => _mask.HasSelectedMask;
        public string MasksCountLabel => _mask.MasksCountLabel;

        public float BrushSize
        {
            get => _mask.BrushSize;
            set => _mask.BrushSize = value;
        }

        public float BrushRadiusNorm => _mask.BrushRadiusNorm;

        public float BrushFeather
        {
            get => _mask.BrushFeather;
            set => _mask.BrushFeather = value;
        }

        public float BrushFlow
        {
            get => _mask.BrushFlow;
            set => _mask.BrushFlow = value;
        }

        public float BrushDensity
        {
            get => _mask.BrushDensity;
            set => _mask.BrushDensity = value;
        }

        public string SelectedMaskName
        {
            get => _mask.SelectedMaskName;
            set => _mask.SelectedMaskName = value;
        }

        public string SelectedComponentName
        {
            get => _mask.SelectedComponentName;
            set => _mask.SelectedComponentName = value;
        }

        public float SelectedMaskRefineEdges
        {
            get => _mask.SelectedMaskRefineEdges;
            set => _mask.SelectedMaskRefineEdges = value;
        }

        public float SelectedMaskOpacity
        {
            get => _mask.SelectedMaskOpacity;
            set => _mask.SelectedMaskOpacity = value;
        }

        public bool SelectedMaskInverted
        {
            get => _mask.SelectedMaskInverted;
            set => _mask.SelectedMaskInverted = value;
        }

        public float SelectedMaskExposureEv
        {
            get => _mask.SelectedMaskExposureEv;
            set => _mask.SelectedMaskExposureEv = value;
        }

        public float SelectedMaskContrast
        {
            get => _mask.SelectedMaskContrast;
            set => _mask.SelectedMaskContrast = value;
        }

        public float SelectedMaskHighlights
        {
            get => _mask.SelectedMaskHighlights;
            set => _mask.SelectedMaskHighlights = value;
        }

        public float SelectedMaskShadows
        {
            get => _mask.SelectedMaskShadows;
            set => _mask.SelectedMaskShadows = value;
        }

        public float SelectedMaskWhites
        {
            get => _mask.SelectedMaskWhites;
            set => _mask.SelectedMaskWhites = value;
        }

        public float SelectedMaskBlacks
        {
            get => _mask.SelectedMaskBlacks;
            set => _mask.SelectedMaskBlacks = value;
        }

        public float SelectedMaskTemperature
        {
            get => _mask.SelectedMaskTemperature;
            set => _mask.SelectedMaskTemperature = value;
        }

        public float SelectedMaskTint
        {
            get => _mask.SelectedMaskTint;
            set => _mask.SelectedMaskTint = value;
        }

        public float SelectedMaskHueShift
        {
            get => _mask.SelectedMaskHueShift;
            set => _mask.SelectedMaskHueShift = value;
        }

        public float SelectedMaskSaturation
        {
            get => _mask.SelectedMaskSaturation;
            set => _mask.SelectedMaskSaturation = value;
        }

        public float SelectedMaskVibrance
        {
            get => _mask.SelectedMaskVibrance;
            set => _mask.SelectedMaskVibrance = value;
        }

        public float SelectedMaskClarity
        {
            get => _mask.SelectedMaskClarity;
            set => _mask.SelectedMaskClarity = value;
        }

        public float SelectedMaskDehaze
        {
            get => _mask.SelectedMaskDehaze;
            set => _mask.SelectedMaskDehaze = value;
        }

        public float SelectedMaskSharpness
        {
            get => _mask.SelectedMaskSharpness;
            set => _mask.SelectedMaskSharpness = value;
        }

        public float SelectedMaskNoiseReduction
        {
            get => _mask.SelectedMaskNoiseReduction;
            set => _mask.SelectedMaskNoiseReduction = value;
        }

        public float SelectedMaskAmount
        {
            get => _mask.SelectedMaskAmount;
            set => _mask.SelectedMaskAmount = value;
        }

        public float SelectedMaskTexture
        {
            get => _mask.SelectedMaskTexture;
            set => _mask.SelectedMaskTexture = value;
        }

        public float SelectedMaskDefringe
        {
            get => _mask.SelectedMaskDefringe;
            set => _mask.SelectedMaskDefringe = value;
        }

        public float SelectedMaskColorHue
        {
            get => _mask.SelectedMaskColorHue;
            set => _mask.SelectedMaskColorHue = value;
        }

        public float SelectedMaskColorSat
        {
            get => _mask.SelectedMaskColorSat;
            set => _mask.SelectedMaskColorSat = value;
        }

        public IReadOnlyList<MaskEffectPreset> MaskPresets => _mask.MaskPresets;

        public bool IsSelectedComponentRadial => _mask.IsSelectedComponentRadial;
        public bool IsSelectedComponentLuma => _mask.IsSelectedComponentLuma;
        public bool IsSelectedComponentColor => _mask.IsSelectedComponentColor;
        public bool IsSelectedComponentBrush => _mask.IsSelectedComponentBrush;

        public float SelectedComponentFeather
        {
            get => _mask.SelectedComponentFeather;
            set => _mask.SelectedComponentFeather = value;
        }

        public float SelectedComponentLumaMin
        {
            get => _mask.SelectedComponentLumaMin;
            set => _mask.SelectedComponentLumaMin = value;
        }

        public float SelectedComponentLumaMax
        {
            get => _mask.SelectedComponentLumaMax;
            set => _mask.SelectedComponentLumaMax = value;
        }

        public float SelectedComponentLumaSmoothness
        {
            get => _mask.SelectedComponentLumaSmoothness;
            set => _mask.SelectedComponentLumaSmoothness = value;
        }

        public float SelectedComponentColorHueDeg
        {
            get => _mask.SelectedComponentColorHueDeg;
            set => _mask.SelectedComponentColorHueDeg = value;
        }

        public float SelectedComponentColorRange
        {
            get => _mask.SelectedComponentColorRange;
            set => _mask.SelectedComponentColorRange = value;
        }

        public ICommand ToggleMaskModeCommand => _mask.ToggleMaskModeCommand;
        public ICommand SelectMaskToolCommand => _mask.SelectMaskToolCommand;
        public ICommand CreateOrSelectMaskCommand => _mask.CreateOrSelectMaskCommand;
        public ICommand SelectMaskItemCommand => _mask.SelectMaskItemCommand;
        public ICommand SelectMaskComponentCommand => _mask.SelectMaskComponentCommand;
        public ICommand ToggleMaskEnabledCommand => _mask.ToggleMaskEnabledCommand;
        public ICommand ToggleComponentEnabledCommand => _mask.ToggleComponentEnabledCommand;
        public ICommand InvertSelectedMaskCommand => _mask.InvertSelectedMaskCommand;
        public ICommand InvertMaskComponentCommand => _mask.InvertMaskComponentCommand;
        public ICommand DeleteMaskCommand => _mask.DeleteMaskCommand;
        public ICommand DeleteMaskComponentCommand => _mask.DeleteMaskComponentCommand;
        public ICommand ClearAllMasksCommand => _mask.ClearAllMasksCommand;
        public ICommand ResetSelectedMaskAdjustmentsCommand => _mask.ResetSelectedMaskAdjustmentsCommand;
        public ICommand BeginAddComponentCommand => _mask.BeginAddComponentCommand;
        public ICommand CycleMaskOverlayStyleCommand => _mask.CycleMaskOverlayStyleCommand;
        public ICommand ApplyMaskPresetCommand => _mask.ApplyMaskPresetCommand;

        public void BeginMaskInteraction() => _mask.BeginMaskInteraction();

        public void CommitMaskInteraction() => _mask.CommitMaskInteraction();

        public MaskComponent CreateMaskWithComponent(MaskComponentType type, MaskBooleanOp op, bool initializeDefaults) =>
            _mask.CreateMaskWithComponent(type, op, initializeDefaults);

        public MaskBrushStroke StartNewBrushStroke(float ux, float uy, bool isEraser = false, float pressure = 1f) =>
            _mask.StartNewBrushStroke(ux, uy, isEraser, pressure);

        public void RefreshMasksFromParameters(string? selectMaskId = null, string? selectComponentId = null) =>
            _mask.RefreshMasksFromParameters(selectMaskId, selectComponentId);

        private string? GetActiveMaskOverlayId()
        {
            if (!IsMaskMode || !ShowMaskOverlay) return null;
            return ShowAllMaskOverlays ? LocalMaskEnhancements.AllMasksOverlayToken : SelectedMask?.Id;
        }

        public (double ScaleX, double ScaleY) GetMaskUncropDisplayScale()
        {
            if (IsCropMode) return (1.0, 1.0);
            int sourceWidth = SpotSourcePixelWidth;
            int sourceHeight = SpotSourcePixelHeight;
            if (sourceWidth <= 0 || sourceHeight <= 0) return (1.0, 1.0);

            // The overlay centre goes through PlaneToDisplayed, which uses the
            // frame the engine actually develops (crop plus the straighten /
            // keystone largest fit). Radii must use the same plane-to-frame
            // scale, not just the crop fraction.
            var (planeWidth, planeHeight) =
                SpotCoordinateMapper.PlaneSize(CurrentEdit, sourceWidth, sourceHeight);
            var frame = SpotCoordinateMapper.FramePixels(CurrentEdit, sourceWidth, sourceHeight);
            return (
                planeWidth / Math.Max(1.0, frame.Width),
                planeHeight / Math.Max(1.0, frame.Height));
        }

        public (float Ux, float Uy) DisplayedNormalizedToUncropped(float dx, float dy) =>
            IsCropMode
                ? (Math.Clamp(dx, 0f, 1f), Math.Clamp(dy, 0f, 1f))
                : SpotCoordinateMapper.DisplayedToPlane(CurrentEdit, dx, dy, SpotSourceAspect);

        public (float Dx, float Dy) UncroppedToDisplayedNormalized(float ux, float uy) =>
            IsCropMode
                ? (ux, uy)
                : SpotCoordinateMapper.PlaneToDisplayed(CurrentEdit, ux, uy, SpotSourceAspect);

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
                    comp = CreateMaskWithComponent(MaskComponentType.LuminanceRange, IsAppendingToSelectedMask ? _mask.PendingMaskBooleanOp : MaskBooleanOp.Add, initializeDefaults: false);
                }
                comp.MinLuma = Math.Clamp(lum - 0.14f, 0f, 1f);
                comp.MaxLuma = Math.Clamp(lum + 0.14f, 0f, 1f);
                comp.LumaSmoothness = 0.16f;
                _mask.RaiseSelectedComponentBindings();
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
                    comp = CreateMaskWithComponent(MaskComponentType.ColorRange, IsAppendingToSelectedMask ? _mask.PendingMaskBooleanOp : MaskBooleanOp.Add, initializeDefaults: false);
                }
                comp.TargetHue = hue;
                comp.HueRange = 0.09f;
                comp.ColorSmoothness = 0.08f;
                _mask.RaiseSelectedComponentBindings();
                ScheduleMaskRender();
                return true;
            }

            return false;
        }

        EditorControlAvailability IEditorMaskHost.Controls => Controls;

        EditorPhotoItem? IEditorMaskHost.SelectedPhoto => SelectedPhoto;

        RawEditParameters IEditorMaskHost.CurrentEdit => CurrentEdit;

        bool IEditorMaskHost.IsCropMode
        {
            get => IsCropMode;
            set => IsCropMode = value;
        }

        bool IEditorMaskHost.IsSpotMode
        {
            get => IsSpotMode;
            set => IsSpotMode = value;
        }

        bool IEditorMaskHost.IsRedEyeMode
        {
            get => IsRedEyeMode;
            set => IsRedEyeMode = value;
        }

        bool IEditorMaskHost.IsFilmRecipeMode => IsFilmRecipeMode;

        ICommand IEditorMaskHost.SetEditorModeCommand => SetEditorModeCommand;

        int IEditorMaskHost.SpotSourcePixelWidth => SpotSourcePixelWidth;

        int IEditorMaskHost.SpotSourcePixelHeight => SpotSourcePixelHeight;

        bool IEditorMaskHost.IsGreyCardRenderEngine =>
            _renderEngineSeam.Kind == RenderEngineKind.GreyCard;

        void IEditorMaskHost.NotifyToolModeActivatedForMobile(string tab) =>
            NotifyToolModeActivatedForMobile(tab);

        void IEditorMaskHost.RaiseMobileLayoutProperties() => RaiseMobileLayoutProperties();

        void IEditorMaskHost.RaiseToolVisibilityProperties() => RaiseToolVisibilityProperties();

        void IEditorMaskHost.ScheduleRender(bool immediate, bool skipDebounce, bool saveToCatalog) =>
            ScheduleRender(immediate, skipDebounce, saveToCatalog);

        void IEditorMaskHost.ScheduleMaskRender() => ScheduleMaskRender();
        void IEditorMaskHost.InvalidateViewportPresentation() => ResetViewportPresentationEpoch();

        void IEditorMaskHost.RecordUndoBeforeMutation(string groupKey, bool discrete) =>
            RecordUndoBeforeMutation(groupKey, discrete);

        void IEditorMaskHost.UpsertCatalogEntry()
        {
            if (SelectedPhoto != null)
            {
                _catalogService.UpsertEntry(SelectedPhoto.FilePath, SelectedPhoto.EditParameters, persistImmediately: false);
            }
        }

        void IEditorMaskHost.RaiseMaskOverlayInvalidated() => MaskOverlayInvalidated?.Invoke();
    }
}
