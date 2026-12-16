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
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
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
                        NotifyToolModeActivatedForMobile("Heal");
                    }
                    if (!value) RaiseMobileLayoutProperties();
                    RaiseToolVisibilityProperties();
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
                        NotifyToolModeActivatedForMobile("Heal");
                    }
                    else
                    {
                        RaiseMobileLayoutProperties();
                    }
                    RaiseToolVisibilityProperties();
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

        private float _spotSizeSlider = BrushSizeMapping.DefaultSlider;
        /// <summary>The heal brush size slider: 0..100 with a quadratic
        /// mapping onto a 2..500 image-pixel radius, i.e. up to a 1000 px
        /// wide brush (BrushSizeMapping).</summary>
        public float SpotSizeSlider
        {
            get => _spotSizeSlider;
            set
            {
                float clamped = Math.Clamp(value, BrushSizeMapping.MinSlider, BrushSizeMapping.MaxSlider);
                if (SetProperty(ref _spotSizeSlider, clamped))
                {
                    OnPropertyChanged(nameof(SpotSize));
                    OnPropertyChanged(nameof(SpotBrushWidthPx));
                    OnPropertyChanged(nameof(SpotRadiusNorm));
                }
            }
        }

        /// <summary>The heal brush radius in image pixels.</summary>
        public float SpotSize => BrushSizeMapping.SliderToPixels(_spotSizeSlider);

        /// <summary>The brush width the panel shows: the diameter in
        /// image pixels, up to 1000.</summary>
        public float SpotBrushWidthPx => SpotSize * 2f;

        /// <summary>The same radius as the plane fraction SpotCoordinateMapper
        /// stores: the brush is always this many source pixels across.</summary>
        public float SpotRadiusNorm
        {
            get
            {
                float longEdge = Math.Max(SpotSourcePixelWidth, SpotSourcePixelHeight);
                return longEdge > 0f ? SpotSize / longEdge : SpotSize * 0.001f;
            }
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

        public int SpotsCount => CurrentEdit.Spots.Count;
        public string SpotsCountLabel => SpotsCount == 0 ? "No spots" : $"{SpotsCount} spot{(SpotsCount == 1 ? "" : "s")}";

        public bool SupportsRedEye => Controls.RetouchEnabled;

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

        public ICommand ToggleSpotModeCommand { get; private set; } = null!;
        public ICommand ToggleRedEyeModeCommand { get; private set; } = null!;
        public ICommand SelectSpotModeCommand { get; private set; } = null!;
        public ICommand FindDustSpotsCommand { get; private set; } = null!;
        public ICommand FindBlemishesCommand { get; private set; } = null!;
        public ICommand UndoLastSpotCommand { get; private set; } = null!;
        public ICommand ClearAllSpotsCommand { get; private set; } = null!;
        public ICommand UndoLastRedEyeCommand { get; private set; } = null!;
        public ICommand ClearAllRedEyesCommand { get; private set; } = null!;

        private void InitRetouchAndBlurCommands()
        {
            ToggleSpotModeCommand = new RelayCommand(() => IsSpotMode = !IsSpotMode, () => SelectedPhoto != null);
            ToggleRedEyeModeCommand = new RelayCommand(() => IsRedEyeMode = !IsRedEyeMode, () => SelectedPhoto != null);
            SelectSpotModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<SpotMode>(val, true, out var mode)) ActiveSpotMode = mode;
            });

            FindDustSpotsCommand = new AsyncRelayCommand(
                ct => ExecuteAutoSpotDetectionAsync(detectBlemishes: false, ct),
                () => SelectedPhoto != null && _activeDecodedRaw != null);
            FindBlemishesCommand = new AsyncRelayCommand(
                ct => ExecuteAutoSpotDetectionAsync(detectBlemishes: true, ct),
                () => SelectedPhoto != null && _activeDecodedRaw != null);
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
        }

        public SpotAdjustment StartSpotAtNormalized(float ux, float uy, float? sourceUx = null, float? sourceUy = null)
        {
            RecordUndoBeforeMutation("AddSpot", discrete: true);
            var spot = new SpotAdjustment
            {
                Mode = ActiveSpotMode,
                Size = SpotRadiusNorm,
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

        public void NotifyRetouchSourcePicked()
        {
            StatusMessage = "Heal/Clone source point picked. Click destination spot to retouch.";
        }

        public void CommitRetouchInteraction()
        {
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        /// <summary>Runs the preview render and the pixel scan off the UI
        /// thread; the command's token cancels both, and a newer generation
        /// (an edit or photo switch while it ran) discards the result.</summary>
        public async Task ExecuteAutoSpotDetectionAsync(
            bool detectBlemishes, CancellationToken ct)
        {
            if (SelectedPhoto == null || (_activePreviewRaw ?? _activeDecodedRaw) == null) return;
            var photo = SelectedPhoto;
            var raw = _activePreviewRaw ?? _activeDecodedRaw!;
            var snapshot = CurrentEdit.Clone();
            var image = _activeSeamDisplayImage
                ?? MemoryOpenImage.Wrap(raw, raw, hasFullResolution: false, sourcePath: null);
            var request = ApplyPreviewCapabilities(new RenderPreviewRequest(
                IsCroppedCanvas: !IsCropMode,
                ApplyStraighten: true,
                ApplyLensCorrection: false));
            // Any edit or photo switch schedules a render and bumps this;
            // the detection must not land on a newer edit.
            long generation = Volatile.Read(ref _renderGeneration);
            bool wasRendering = IsRendering;
            IsRendering = true;
            try
            {
                var linear = await _renderEngineSeam.RenderDisplayLinearAsync(
                    image, snapshot, photo.BaseLiftEv, photo.AsShotKelvin,
                    photo.AsShotTint, request, ct);
                if (linear == null || ct.IsCancellationRequested) return;
                float[] srgb = linear.Rgb;
                int width = linear.Width;
                int height = linear.Height;

                // The linear preview is the canvas (the crop and the upright
                // fit applied); the detected blobs are mapped back to the
                // plane the spots are stored in. The scan is CPU work over
                // every pixel, so it runs on the pool with the same token.
                var detected = await Task.Run(() => detectBlemishes
                    ? SpotDetection.DetectBlemishes(
                        srgb, width, height, 60f, snapshot, raw.Width, raw.Height)
                    : SpotDetection.DetectDustSpots(
                        srgb, width, height, 60f, snapshot, raw.Width, raw.Height), ct);

                if (ct.IsCancellationRequested || SelectedPhoto != photo ||
                    Volatile.Read(ref _renderGeneration) != generation)
                {
                    return;
                }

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
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // The command is async and nobody awaits its task; surface
                // the failure in the editor instead of leaving it unobserved.
                StatusMessage = $"Spot detection failed: {ex.Message}";
            }
            finally
            {
                IsRendering = wasRendering;
            }
        }

        private void RaiseRetouchAndBlurBindings()
        {
            OnPropertyChanged(nameof(SpotsCount));
            OnPropertyChanged(nameof(SpotsCountLabel));
            OnPropertyChanged(nameof(SupportsRedEye));
            OnPropertyChanged(nameof(RedEyesCount));
            OnPropertyChanged(nameof(RedEyesCountLabel));
            NotifyRetouchAndBlurCommandStates();
        }

        private void NotifyRetouchAndBlurCommandStates()
        {
            (ToggleSpotModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ToggleRedEyeModeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (FindDustSpotsCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (FindBlemishesCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
            (UndoLastSpotCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearAllSpotsCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (UndoLastRedEyeCommand as RelayCommand)?.NotifyCanExecuteChanged();
            (ClearAllRedEyesCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }
}
