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
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Narrow host contract the retouch controller needs from
    /// <see cref="PhotoEditorViewModel"/>. It exposes only the editor state the
    /// heal/red-eye tools read or write, so the controller can be reasoned
    /// about without dragging the whole editor view model along.
    /// </summary>
    public interface IEditorRetouchHost
    {
        EditorControlAvailability Controls { get; }
        EditorPhotoItem? SelectedPhoto { get; }
        RawEditParameters CurrentEdit { get; }
        bool IsCropMode { get; set; }
        bool IsMaskMode { get; set; }
        bool IsFilmRecipeMode { get; }
        bool CanDetectSpots { get; }
        int SpotSourcePixelWidth { get; }
        int SpotSourcePixelHeight { get; }
        string StatusMessage { get; set; }
        ICommand SetEditorModeCommand { get; }
        void NotifyToolModeActivatedForMobile(string tab);
        void RaiseMobileLayoutProperties();
        void RaiseToolVisibilityProperties();
        void ScheduleRender(bool immediate, bool skipDebounce, bool saveToCatalog);
        void RecordUndoBeforeMutation(string groupKey, bool discrete);
        Task ExecuteAutoSpotDetectionAsync(bool detectBlemishes, CancellationToken ct);
    }

    /// <summary>
    /// Owns the heal/red-eye tool state: the tool mode toggles, the brush and
    /// pupil settings, the spot and red-eye list projections, and their
    /// commands. The view model keeps thin forwarding members so existing AXAML
    /// bindings and tests keep working while this class owns the behavior.
    /// </summary>
    public sealed class EditorRetouchController : ViewModelBase
    {
        private readonly IEditorRetouchHost _host;

        public EditorRetouchController(IEditorRetouchHost host)
        {
            _host = host;
        }

        private bool _isSpotMode;
        public bool IsSpotMode
        {
            get => _isSpotMode;
            set
            {
                if (value && !_host.Controls.RetouchEnabled) return;
                if (SetProperty(ref _isSpotMode, value))
                {
                    if (value)
                    {
                        if (_host.IsCropMode) _host.IsCropMode = false;
                        if (_host.IsMaskMode) _host.IsMaskMode = false;
                        if (IsRedEyeMode) IsRedEyeMode = false;
                        if (_host.IsFilmRecipeMode) _host.SetEditorModeCommand.Execute(EditorModeKeys.FullEditor);
                        _host.NotifyToolModeActivatedForMobile(EditorMobileTabs.Heal);
                    }
                    if (!value) _host.RaiseMobileLayoutProperties();
                    _host.RaiseToolVisibilityProperties();
                    _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
                }
            }
        }

        private bool _isRedEyeMode;
        public bool IsRedEyeMode
        {
            get => _isRedEyeMode;
            set
            {
                if (value && (!_host.Controls.RetouchEnabled || !SupportsRedEye)) return;
                if (SetProperty(ref _isRedEyeMode, value))
                {
                    if (value)
                    {
                        if (_host.IsCropMode) _host.IsCropMode = false;
                        if (_host.IsMaskMode) _host.IsMaskMode = false;
                        if (IsSpotMode) IsSpotMode = false;
                        if (_host.IsFilmRecipeMode) _host.SetEditorModeCommand.Execute(EditorModeKeys.FullEditor);
                        _host.NotifyToolModeActivatedForMobile(EditorMobileTabs.Heal);
                    }
                    else
                    {
                        _host.RaiseMobileLayoutProperties();
                    }
                    _host.RaiseToolVisibilityProperties();
                    _host.ScheduleRender(immediate: true, skipDebounce: true, saveToCatalog: false);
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
                float longEdge = Math.Max(_host.SpotSourcePixelWidth, _host.SpotSourcePixelHeight);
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

        public int SpotsCount => _host.CurrentEdit.Spots.Count;
        public string SpotsCountLabel => SpotsCount == 0 ? "No spots" : $"{SpotsCount} spot{(SpotsCount == 1 ? "" : "s")}";

        public bool SupportsRedEye => _host.Controls.RetouchEnabled;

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

        public int RedEyesCount => _host.CurrentEdit.RedEyes.Count;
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

        public void InitCommands()
        {
            ToggleSpotModeCommand = new RelayCommand(() => IsSpotMode = !IsSpotMode, () => _host.SelectedPhoto != null);
            ToggleRedEyeModeCommand = new RelayCommand(() => IsRedEyeMode = !IsRedEyeMode, () => _host.SelectedPhoto != null);
            SelectSpotModeCommand = new RelayCommand<string>(val =>
            {
                if (Enum.TryParse<SpotMode>(val, true, out var mode)) ActiveSpotMode = mode;
            });

            FindDustSpotsCommand = new AsyncRelayCommand(
                ct => _host.ExecuteAutoSpotDetectionAsync(detectBlemishes: false, ct),
                () => _host.CanDetectSpots);
            FindBlemishesCommand = new AsyncRelayCommand(
                ct => _host.ExecuteAutoSpotDetectionAsync(detectBlemishes: true, ct),
                () => _host.CanDetectSpots);
            UndoLastSpotCommand = new RelayCommand(() =>
            {
                if (_host.SelectedPhoto == null || _host.CurrentEdit.Spots.Count == 0) return;
                _host.RecordUndoBeforeMutation("UndoSpot", discrete: true);
                _host.CurrentEdit.Spots.RemoveAt(_host.CurrentEdit.Spots.Count - 1);
                RaiseBindings();
                _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
            }, () => _host.SelectedPhoto != null && SpotsCount > 0);
            ClearAllSpotsCommand = new RelayCommand(() =>
            {
                if (_host.SelectedPhoto == null || _host.CurrentEdit.Spots.Count == 0) return;
                _host.RecordUndoBeforeMutation("ClearSpots", discrete: true);
                _host.CurrentEdit.Spots.Clear();
                RaiseBindings();
                _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
            }, () => _host.SelectedPhoto != null && SpotsCount > 0);

            UndoLastRedEyeCommand = new RelayCommand(() =>
            {
                if (_host.SelectedPhoto == null || _host.CurrentEdit.RedEyes.Count == 0) return;
                _host.RecordUndoBeforeMutation("UndoRedEye", discrete: true);
                _host.CurrentEdit.RedEyes.RemoveAt(_host.CurrentEdit.RedEyes.Count - 1);
                RaiseBindings();
                _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
            }, () => _host.SelectedPhoto != null && RedEyesCount > 0);
            ClearAllRedEyesCommand = new RelayCommand(() =>
            {
                if (_host.SelectedPhoto == null || _host.CurrentEdit.RedEyes.Count == 0) return;
                _host.RecordUndoBeforeMutation("ClearRedEyes", discrete: true);
                _host.CurrentEdit.RedEyes.Clear();
                RaiseBindings();
                _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
            }, () => _host.SelectedPhoto != null && RedEyesCount > 0);
        }

        public SpotAdjustment StartSpotAtNormalized(float ux, float uy, float? sourceUx = null, float? sourceUy = null)
        {
            _host.RecordUndoBeforeMutation("AddSpot", discrete: true);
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
            _host.CurrentEdit.Spots.Add(spot);
            RaiseBindings();
            return spot;
        }

        public void AddRedEyeAtNormalized(float ux, float uy, float rx = 0.025f, float ry = 0.025f)
        {
            if (_host.SelectedPhoto == null || !SupportsRedEye) return;
            _host.RecordUndoBeforeMutation("AddRedEye", discrete: true);
            _host.CurrentEdit.RedEyes.Add(new RedEyeCorrection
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
            RaiseBindings();
            _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
        }

        public void NotifyRetouchSourcePicked()
        {
            _host.StatusMessage = "Heal/Clone source point picked. Click destination spot to retouch.";
        }

        public void CommitRetouchInteraction()
        {
            _host.ScheduleRender(immediate: false, skipDebounce: true, saveToCatalog: true);
        }

        public void RaiseBindings()
        {
            OnPropertyChanged(nameof(SpotsCount));
            OnPropertyChanged(nameof(SpotsCountLabel));
            OnPropertyChanged(nameof(SupportsRedEye));
            OnPropertyChanged(nameof(RedEyesCount));
            OnPropertyChanged(nameof(RedEyesCountLabel));
            NotifyCommandStates();
        }

        public void NotifyCommandStates()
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
