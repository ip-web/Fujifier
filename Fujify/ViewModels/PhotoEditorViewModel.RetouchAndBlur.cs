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
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public enum LensBlurBrushMode
    {
        None,
        Focus,
        Blur
    }

    public sealed partial class PhotoEditorViewModel
    {
        private bool _isSpotMode;
        public bool IsSpotMode
        {
            get => _isSpotMode;
            set
            {
                if (value && !Controls.RetouchEnabled) return;
                if (SetProperty(ref _isSpotMode, value))
                {
                    if (value)
                    {
                        if (IsCropMode) IsCropMode = false;
                        if (IsMaskMode) IsMaskMode = false;
                        if (IsRedEyeMode) IsRedEyeMode = false;
                        if (IsFilmRecipeMode) SetEditorModeCommand.Execute("FullEditor");
                        LensBlurBrush = LensBlurBrushMode.None;
                        NotifyToolModeActivatedForMobile("Heal");
                    }
                    else if (VisualizeSpots)
                    {
                        _visualizeSpots = false;
                        OnPropertyChanged(nameof(VisualizeSpots));
                    }
                    if (!value) RaiseMobileLayoutProperties();
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        private bool _isRedEyeMode;
        public bool IsRedEyeMode
        {
            get => _isRedEyeMode;
            set
            {
                if (value && (!Controls.RetouchEnabled || !SupportsRedEye)) return;
                if (SetProperty(ref _isRedEyeMode, value))
                {
                    if (value)
                    {
                        if (IsCropMode) IsCropMode = false;
                        if (IsMaskMode) IsMaskMode = false;
                        if (IsSpotMode) IsSpotMode = false;
                        if (IsFilmRecipeMode) SetEditorModeCommand.Execute("FullEditor");
                        LensBlurBrush = LensBlurBrushMode.None;
                        NotifyToolModeActivatedForMobile("Heal");
                    }
                    else
                    {
                        RaiseMobileLayoutProperties();
                    }
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        private SpotMode _activeSpotMode = SpotMode.Remove;
        public SpotMode ActiveSpotMode
        {
            get => _activeSpotMode;
            set
            {
                if (SetProperty(ref _activeSpotMode, value))
                {
                    OnPropertyChanged(nameof(IsSpotRemove));
                    OnPropertyChanged(nameof(IsSpotHeal));
                    OnPropertyChanged(nameof(IsSpotClone));
                    OnPropertyChanged(nameof(IsSpotFill));
                }
            }
        }

        public bool IsSpotRemove => ActiveSpotMode == SpotMode.Remove;
        public bool IsSpotHeal => ActiveSpotMode == SpotMode.Heal;
        public bool IsSpotClone => ActiveSpotMode == SpotMode.Clone;
        public bool IsSpotFill => ActiveSpotMode == SpotMode.Fill;

        private float _spotSize = 22f; // mapped 2..150 -> 0.002..0.15 of long edge
        public float SpotSize
        {
            get => _spotSize;
            set => SetProperty(ref _spotSize, Math.Clamp(value, 2f, 150f));
        }

        private float _spotFeather = 35f;
        public float SpotFeather
        {
            get => _spotFeather;
            set => SetProperty(ref _spotFeather, Math.Clamp(value, 0f, 100f));
        }

        private float _spotOpacity = 100f;
        public float SpotOpacity
        {
            get => _spotOpacity;
            set => SetProperty(ref _spotOpacity, Math.Clamp(value, 1f, 100f));
        }

        private bool _visualizeSpots;
        public bool VisualizeSpots
        {
            get => _visualizeSpots;
            set
            {
                if (SetProperty(ref _visualizeSpots, value))
                {
                    ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        public int SpotsCount => CurrentEdit.Spots.Count;
        public string SpotsCountLabel => SpotsCount == 0 ? "No spots" : $"{SpotsCount} spot{(SpotsCount == 1 ? "" : "s")}";

        private bool IsGreyCardRetouchEngine =>
            _renderEngineSeam.Kind == RenderEngineKind.GreyCard &&
            !(_renderEngineSeam is FallbackRenderEngine { IsFallbackActive: true });

        public bool SupportsRedEye => Controls.RetouchEnabled;

        public string? RetouchUnsupportedNotice =>
            IsGreyCardRetouchEngine && GreyCardRetouch.Unsupported.Count > 0
                ? LocalizationManager.TrFormat(
                    "EditorGcRetouchUnsupported", GreyCardRetouch.UnsupportedNotice)
                : null;

        // ---- Red-Eye / Pet-Eye Tool ----
        private float _redEyePupilSize = 50f;
        public float RedEyePupilSize
        {
            get => _redEyePupilSize;
            set => SetProperty(ref _redEyePupilSize, Math.Clamp(value, 0f, 100f));
        }

        private float _redEyeDarken = 55f;
        public float RedEyeDarken
        {
            get => _redEyeDarken;
            set => SetProperty(ref _redEyeDarken, Math.Clamp(value, 0f, 100f));
        }

        private bool _isPetEyeMode;
        public bool IsPetEyeMode
        {
            get => _isPetEyeMode;
            set => SetProperty(ref _isPetEyeMode, value);
        }

        private bool _petEyeCatchlight = true;
        public bool PetEyeCatchlight
        {
            get => _petEyeCatchlight;
            set => SetProperty(ref _petEyeCatchlight, value);
        }

        public int RedEyesCount => CurrentEdit.RedEyes.Count;
        public string RedEyesCountLabel => RedEyesCount == 0 ? "No eyes" : $"{RedEyesCount} eye{(RedEyesCount == 1 ? "" : "s")}";

        // ---- Global Disc Bokeh Lens Blur ----
        public bool LensBlurEnabled
        {
            get => CurrentEdit.LensBlur.Enabled;
            set
            {
                if (CurrentEdit.LensBlur.Enabled != value)
                {
                    RecordUndoBeforeMutation(nameof(LensBlurEnabled), discrete: true);
                    CurrentEdit.LensBlur.Enabled = value;
                    OnPropertyChanged();
                    ScheduleRender(immediate: false, skipDebounce: true);
                    PropagateAutoSyncIfEnabled();
                }
            }
        }

        public float LensBlurAmount
        {
            get => CurrentEdit.LensBlur.Amount;
            set => UpdateLensBlurParam(lb => lb.Amount, (lb, v) => lb.Amount = Math.Clamp(v, 0f, 100f), value, nameof(LensBlurAmount));
        }

        public float LensBlurBoost
        {
            get => CurrentEdit.LensBlur.Boost;
            set => UpdateLensBlurParam(lb => lb.Boost, (lb, v) => lb.Boost = Math.Clamp(v, 0f, 100f), value, nameof(LensBlurBoost));
        }

        public float LensBlurTransition
        {
            get => CurrentEdit.LensBlur.Transition;
            set => UpdateLensBlurParam(lb => lb.Transition, (lb, v) => lb.Transition = Math.Clamp(v, 0f, 100f), value, nameof(LensBlurTransition));
        }

        public FocusShape LensBlurShape
        {
            get => CurrentEdit.LensBlur.Shape;
            set
            {
                if (CurrentEdit.LensBlur.Shape != value)
                {
                    RecordUndoBeforeMutation(nameof(LensBlurShape), discrete: true);
                    CurrentEdit.LensBlur.Shape = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsLensFocusAuto));
                    OnPropertyChanged(nameof(IsLensFocusRound));
                    OnPropertyChanged(nameof(IsLensFocusWide));
                    OnPropertyChanged(nameof(IsLensFocusTall));
                    ScheduleRender(immediate: false, skipDebounce: true);
                    PropagateAutoSyncIfEnabled();
                }
            }
        }

        public bool IsLensFocusAuto => LensBlurShape == FocusShape.Auto;
        public bool IsLensFocusRound => LensBlurShape == FocusShape.Round;
        public bool IsLensFocusWide => LensBlurShape == FocusShape.Wide;
        public bool IsLensFocusTall => LensBlurShape == FocusShape.Tall;

        private LensBlurBrushMode _lensBlurBrush = LensBlurBrushMode.None;
        public LensBlurBrushMode LensBlurBrush
        {
            get => _lensBlurBrush;
            set
            {
                if (SetProperty(ref _lensBlurBrush, value))
                {
                    if (value != LensBlurBrushMode.None)
                    {
                        if (IsCropMode) IsCropMode = false;
                        if (IsMaskMode) IsMaskMode = false;
                        if (IsSpotMode) IsSpotMode = false;
                        if (IsRedEyeMode) IsRedEyeMode = false;
                    }
                    OnPropertyChanged(nameof(IsLensBlurBrushFocus));
                    OnPropertyChanged(nameof(IsLensBlurBrushBlur));
                    OnPropertyChanged(nameof(IsLensBlurBrushActive));
                }
            }
        }

        public bool IsLensBlurBrushFocus => LensBlurBrush == LensBlurBrushMode.Focus;
        public bool IsLensBlurBrushBlur => LensBlurBrush == LensBlurBrushMode.Blur;
        public bool IsLensBlurBrushActive => LensBlurBrush != LensBlurBrushMode.None;

        public ICommand ToggleSpotModeCommand { get; private set; } = null!;
        public ICommand ToggleRedEyeModeCommand { get; private set; } = null!;
        public ICommand SelectSpotModeCommand { get; private set; } = null!;
        public ICommand FindDustSpotsCommand { get; private set; } = null!;
        public ICommand FindBlemishesCommand { get; private set; } = null!;
        public ICommand UndoLastSpotCommand { get; private set; } = null!;
        public ICommand ClearAllSpotsCommand { get; private set; } = null!;
        public ICommand UndoLastRedEyeCommand { get; private set; } = null!;
        public ICommand ClearAllRedEyesCommand { get; private set; } = null!;
        public ICommand SetLensBlurShapeCommand { get; private set; } = null!;
        public ICommand SetLensBlurBrushCommand { get; private set; } = null!;
        public ICommand ClearLensBlurBrushesCommand { get; private set; } = null!;
        public ICommand ResetLensBlurCommand { get; private set; } = null!;

        private void InitRetouchAndBlurCommands()
        {
            ToggleSpotModeCommand = new RelayCommand(() => IsSpotMode = !IsSpotMode, () => SelectedPhoto != null);
            ToggleRedEyeModeCommand = new RelayCommand(() => IsRedEyeMode = !IsRedEyeMode, () => SelectedPhoto != null);
            SelectSpotModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<SpotMode>(val, true, out var mode)) ActiveSpotMode = mode;
            });

            FindDustSpotsCommand = new RelayCommand(() => ExecuteAutoSpotDetection(detectBlemishes: false), () => SelectedPhoto != null && _activeDecodedRaw != null);
            FindBlemishesCommand = new RelayCommand(() => ExecuteAutoSpotDetection(detectBlemishes: true), () => SelectedPhoto != null && _activeDecodedRaw != null);
            UndoLastSpotCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null || CurrentEdit.Spots.Count == 0) return;
                RecordUndoBeforeMutation("UndoSpot", discrete: true);
                CurrentEdit.Spots.RemoveAt(CurrentEdit.Spots.Count - 1);
                RaiseRetouchAndBlurBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null && SpotsCount > 0);
            ClearAllSpotsCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null || CurrentEdit.Spots.Count == 0) return;
                RecordUndoBeforeMutation("ClearSpots", discrete: true);
                CurrentEdit.Spots.Clear();
                RaiseRetouchAndBlurBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null && SpotsCount > 0);

            UndoLastRedEyeCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null || CurrentEdit.RedEyes.Count == 0) return;
                RecordUndoBeforeMutation("UndoRedEye", discrete: true);
                CurrentEdit.RedEyes.RemoveAt(CurrentEdit.RedEyes.Count - 1);
                RaiseRetouchAndBlurBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null && RedEyesCount > 0);
            ClearAllRedEyesCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null || CurrentEdit.RedEyes.Count == 0) return;
                RecordUndoBeforeMutation("ClearRedEyes", discrete: true);
                CurrentEdit.RedEyes.Clear();
                RaiseRetouchAndBlurBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null && RedEyesCount > 0);

            SetLensBlurShapeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<FocusShape>(val, true, out var shape)) LensBlurShape = shape;
            }, _ => SelectedPhoto != null);

            SetLensBlurBrushCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<LensBlurBrushMode>(val, true, out var mode))
                {
                    LensBlurBrush = LensBlurBrush == mode ? LensBlurBrushMode.None : mode;
                }
            }, _ => SelectedPhoto != null);

            ClearLensBlurBrushesCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null) return;
                RecordUndoBeforeMutation("ClearLensBlurBrushes", discrete: true);
                CurrentEdit.LensBlur.FocusStrokes.Clear();
                CurrentEdit.LensBlur.BlurStrokes.Clear();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null);

            ResetLensBlurCommand = new RelayCommand(() =>
            {
                if (SelectedPhoto == null) return;
                RecordUndoBeforeMutation("ResetLensBlur", discrete: true);
                CurrentEdit.LensBlur.Reset();
                RaiseRetouchAndBlurBindings();
                ScheduleRender(immediate: false, skipDebounce: true);
            }, () => SelectedPhoto != null);
        }

        private void UpdateLensBlurParam(Func<LensBlurSettings, float> getter, Action<LensBlurSettings, float> setter, float value, string propName)
        {
            if (SelectedPhoto == null) return;
            if (MathF.Abs(getter(CurrentEdit.LensBlur) - value) > 0.01f)
            {
                RecordUndoBeforeMutation(propName);
                setter(CurrentEdit.LensBlur, value);
                if (!CurrentEdit.LensBlur.Enabled && value > 0.1f && propName == nameof(LensBlurAmount))
                {
                    CurrentEdit.LensBlur.Enabled = true;
                    OnPropertyChanged(nameof(LensBlurEnabled));
                }
                OnPropertyChanged(propName);
                ScheduleRender();
                PropagateAutoSyncIfEnabled();
            }
        }

        public SpotAdjustment StartSpotAtNormalized(float ux, float uy, float? sourceUx = null, float? sourceUy = null)
        {
            RecordUndoBeforeMutation("AddSpot", discrete: true);
            var spot = new SpotAdjustment
            {
                Mode = ActiveSpotMode,
                Size = SpotSize * 0.001f,
                Feather = SpotFeather,
                Opacity = SpotOpacity,
                Points = [new MaskStrokePoint(Math.Clamp(ux, 0f, 1f), Math.Clamp(uy, 0f, 1f))],
                SourceOffsetX = sourceUx.HasValue ? sourceUx.Value - ux : null,
                SourceOffsetY = sourceUy.HasValue ? sourceUy.Value - uy : null
            };
            CurrentEdit.Spots.Add(spot);
            RaiseRetouchAndBlurBindings();
            return spot;
        }

        public void AddRedEyeAtNormalized(float ux, float uy, float rx = 0.025f, float ry = 0.025f)
        {
            if (SelectedPhoto == null || !SupportsRedEye) return;
            RecordUndoBeforeMutation("AddRedEye", discrete: true);
            CurrentEdit.RedEyes.Add(new RedEyeCorrection
            {
                CenterX = Math.Clamp(ux, 0f, 1f),
                CenterY = Math.Clamp(uy, 0f, 1f),
                RadiusX = Math.Clamp(rx, 0.005f, 0.25f),
                RadiusY = Math.Clamp(ry, 0.005f, 0.25f),
                PupilSize = RedEyePupilSize,
                Darken = RedEyeDarken,
                IsPetEye = IsPetEyeMode,
                AddCatchlight = PetEyeCatchlight
            });
            RaiseRetouchAndBlurBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        public MaskBrushStroke StartLensBlurStrokeNormalized(float ux, float uy)
        {
            RecordUndoBeforeMutation("LensBlurBrush", discrete: true);
            if (!CurrentEdit.LensBlur.Enabled)
            {
                CurrentEdit.LensBlur.Enabled = true;
                OnPropertyChanged(nameof(LensBlurEnabled));
            }
            var stroke = new MaskBrushStroke
            {
                RadiusNorm = Math.Clamp(SpotSize * 0.0015f, 0.01f, 0.15f),
                Feather = 60f,
                Flow = 100f,
                Points = [new MaskStrokePoint(Math.Clamp(ux, 0f, 1f), Math.Clamp(uy, 0f, 1f))]
            };
            if (LensBlurBrush == LensBlurBrushMode.Blur)
                CurrentEdit.LensBlur.BlurStrokes.Add(stroke);
            else
                CurrentEdit.LensBlur.FocusStrokes.Add(stroke);
            return stroke;
        }

        public void NotifyRetouchSourcePicked()
        {
            StatusMessage = "Heal/Clone source point picked. Click destination spot to retouch.";
        }

        public void CommitRetouchInteraction()
        {
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        public void SetLensBlurFocusPointNormalized(float ux, float uy)
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation("LensFocusPoint", discrete: true);
            CurrentEdit.LensBlur.FocusX = Math.Clamp(ux, 0f, 1f);
            CurrentEdit.LensBlur.FocusY = Math.Clamp(uy, 0f, 1f);
            if (!CurrentEdit.LensBlur.Enabled)
            {
                CurrentEdit.LensBlur.Enabled = true;
                OnPropertyChanged(nameof(LensBlurEnabled));
            }
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        public void ExecuteAutoSpotDetection(bool detectBlemishes)
        {
            if (SelectedPhoto == null || (_activePreviewRaw ?? _activeDecodedRaw) == null) return;
            var raw = _activePreviewRaw ?? _activeDecodedRaw!;
            var snapshot = CurrentEdit.Clone();
            var image = _activeSeamDisplayImage
                ?? FujifyOpenImage.Wrap(raw, raw, hasFullResolution: false, sourcePath: null);
            var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                IsCroppedCanvas: !IsCropMode,
                ApplyStraighten: true,
                ApplyLensCorrection: false));
            var linear = _renderEngineSeam.RenderDisplayLinearAsync(
                image, snapshot, SelectedPhoto.BaseLiftEv, SelectedPhoto.AsShotKelvin,
                SelectedPhoto.AsShotTint, request, CancellationToken.None).GetAwaiter().GetResult();
            if (linear == null) return;
            float[] srgb = linear.Rgb;

            float cL = !IsCropMode && snapshot.HasCrop ? snapshot.CropLeft : 0f;
            float cT = !IsCropMode && snapshot.HasCrop ? snapshot.CropTop : 0f;
            float cW = !IsCropMode && snapshot.HasCrop ? snapshot.CropWidth : 1f;
            float cH = !IsCropMode && snapshot.HasCrop ? snapshot.CropHeight : 1f;

            var detected = detectBlemishes
                ? RetouchAndLensBlurEngine.DetectBlemishes(srgb, linear.Width, linear.Height, 60f, cL, cT, cW, cH)
                : RetouchAndLensBlurEngine.DetectDustSpots(srgb, linear.Width, linear.Height, 60f, cL, cT, cW, cH);

            if (detected.Count == 0)
            {
                StatusMessage = detectBlemishes ? "No blemishes detected." : "No sensor dust spots detected.";
                return;
            }

            RecordUndoBeforeMutation(detectBlemishes ? "FindBlemishes" : "FindDustSpots", discrete: true);
            CurrentEdit.Spots.AddRange(detected);
            RaiseRetouchAndBlurBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
            StatusMessage = $"Added {detected.Count} auto-detected {(detectBlemishes ? "blemish" : "dust")} spot(s).";
        }

        private void RaiseRetouchAndBlurBindings()
        {
            OnPropertyChanged(nameof(SpotsCount));
            OnPropertyChanged(nameof(SpotsCountLabel));
            OnPropertyChanged(nameof(RetouchUnsupportedNotice));
            OnPropertyChanged(nameof(SupportsRedEye));
            OnPropertyChanged(nameof(RedEyesCount));
            OnPropertyChanged(nameof(RedEyesCountLabel));
            OnPropertyChanged(nameof(LensBlurEnabled));
            OnPropertyChanged(nameof(LensBlurAmount));
            OnPropertyChanged(nameof(LensBlurBoost));
            OnPropertyChanged(nameof(LensBlurTransition));
            OnPropertyChanged(nameof(LensBlurShape));
            OnPropertyChanged(nameof(IsLensFocusAuto));
            OnPropertyChanged(nameof(IsLensFocusRound));
            OnPropertyChanged(nameof(IsLensFocusWide));
            OnPropertyChanged(nameof(IsLensFocusTall));
            NotifyRetouchAndBlurCommandStates();
        }

        private void NotifyRetouchAndBlurCommandStates()
        {
            (ToggleSpotModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ToggleRedEyeModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (FindDustSpotsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (FindBlemishesCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (UndoLastSpotCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearAllSpotsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (UndoLastRedEyeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearAllRedEyesCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (SetLensBlurShapeCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (SetLensBlurBrushCommand as RelayCommand<string>)?.NotifyCanExecuteChanged();
            (ClearLensBlurBrushesCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ResetLensBlurCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
