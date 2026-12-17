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
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Thin forwarding surface for the retouch controller. Heal/red-eye tool
    /// state, brush settings and their commands live in
    /// <see cref="EditorRetouchController"/>; the members stay on the view model
    /// so compiled AXAML bindings and tests keep their names. Spot detection
    /// stays here because it is a render-pipeline operation, not tool state.
    /// </summary>
    public sealed partial class PhotoEditorViewModel : IEditorRetouchHost
    {
        private readonly EditorRetouchController _retouch;

        private void OnRetouchPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName))
            {
                OnPropertyChanged(e.PropertyName);
            }
        }

        private void InitRetouchAndBlurCommands() => _retouch.InitCommands();

        private void RaiseRetouchAndBlurBindings() => _retouch.RaiseBindings();

        private void NotifyRetouchAndBlurCommandStates() => _retouch.NotifyCommandStates();

        public bool IsSpotMode
        {
            get => _retouch.IsSpotMode;
            set => _retouch.IsSpotMode = value;
        }

        public bool IsRedEyeMode
        {
            get => _retouch.IsRedEyeMode;
            set => _retouch.IsRedEyeMode = value;
        }

        public SpotMode ActiveSpotMode
        {
            get => _retouch.ActiveSpotMode;
            set => _retouch.ActiveSpotMode = value;
        }

        public bool IsSpotRemove => _retouch.IsSpotRemove;
        public bool IsSpotHeal => _retouch.IsSpotHeal;
        public bool IsSpotClone => _retouch.IsSpotClone;
        public bool IsSpotFill => _retouch.IsSpotFill;

        public float SpotSizeSlider
        {
            get => _retouch.SpotSizeSlider;
            set => _retouch.SpotSizeSlider = value;
        }

        public float SpotSize => _retouch.SpotSize;
        public float SpotBrushWidthPx => _retouch.SpotBrushWidthPx;
        public float SpotRadiusNorm => _retouch.SpotRadiusNorm;

        public float SpotFeather
        {
            get => _retouch.SpotFeather;
            set => _retouch.SpotFeather = value;
        }

        public float SpotOpacity
        {
            get => _retouch.SpotOpacity;
            set => _retouch.SpotOpacity = value;
        }

        public int SpotsCount => _retouch.SpotsCount;
        public string SpotsCountLabel => _retouch.SpotsCountLabel;

        public bool SupportsRedEye => _retouch.SupportsRedEye;

        public float RedEyePupilSize
        {
            get => _retouch.RedEyePupilSize;
            set => _retouch.RedEyePupilSize = value;
        }

        public float RedEyeDarken
        {
            get => _retouch.RedEyeDarken;
            set => _retouch.RedEyeDarken = value;
        }

        public bool IsPetEyeMode
        {
            get => _retouch.IsPetEyeMode;
            set => _retouch.IsPetEyeMode = value;
        }

        public bool PetEyeCatchlight
        {
            get => _retouch.PetEyeCatchlight;
            set => _retouch.PetEyeCatchlight = value;
        }

        public int RedEyesCount => _retouch.RedEyesCount;
        public string RedEyesCountLabel => _retouch.RedEyesCountLabel;

        public ICommand ToggleSpotModeCommand => _retouch.ToggleSpotModeCommand;
        public ICommand ToggleRedEyeModeCommand => _retouch.ToggleRedEyeModeCommand;
        public ICommand SelectSpotModeCommand => _retouch.SelectSpotModeCommand;
        public ICommand FindDustSpotsCommand => _retouch.FindDustSpotsCommand;
        public ICommand FindBlemishesCommand => _retouch.FindBlemishesCommand;
        public ICommand UndoLastSpotCommand => _retouch.UndoLastSpotCommand;
        public ICommand ClearAllSpotsCommand => _retouch.ClearAllSpotsCommand;
        public ICommand UndoLastRedEyeCommand => _retouch.UndoLastRedEyeCommand;
        public ICommand ClearAllRedEyesCommand => _retouch.ClearAllRedEyesCommand;

        public SpotAdjustment StartSpotAtNormalized(
            float ux, float uy, float? sourceUx = null, float? sourceUy = null) =>
            _retouch.StartSpotAtNormalized(ux, uy, sourceUx, sourceUy);

        public void AddRedEyeAtNormalized(float ux, float uy, float rx = 0.025f, float ry = 0.025f) =>
            _retouch.AddRedEyeAtNormalized(ux, uy, rx, ry);

        public void NotifyRetouchSourcePicked() => _retouch.NotifyRetouchSourcePicked();

        public void CommitRetouchInteraction() => _retouch.CommitRetouchInteraction();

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
            var request = ApplyPreviewCapabilities(new RenderPreviewRequest());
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

        bool IEditorRetouchHost.CanDetectSpots => SelectedPhoto != null && _activeDecodedRaw != null;

        RawEditParameters IEditorRetouchHost.CurrentEdit => CurrentEdit;

        string IEditorRetouchHost.StatusMessage
        {
            get => StatusMessage;
            set => StatusMessage = value;
        }

        void IEditorRetouchHost.NotifyToolModeActivatedForMobile(string tab) =>
            NotifyToolModeActivatedForMobile(tab);

        void IEditorRetouchHost.RaiseMobileLayoutProperties() => RaiseMobileLayoutProperties();

        void IEditorRetouchHost.RaiseToolVisibilityProperties() => RaiseToolVisibilityProperties();

        void IEditorRetouchHost.ScheduleRender(bool immediate, bool skipDebounce, bool saveToCatalog) =>
            ScheduleRender(immediate, skipDebounce, saveToCatalog);

        void IEditorRetouchHost.RecordUndoBeforeMutation(string groupKey, bool discrete) =>
            RecordUndoBeforeMutation(groupKey, discrete);
    }
}
