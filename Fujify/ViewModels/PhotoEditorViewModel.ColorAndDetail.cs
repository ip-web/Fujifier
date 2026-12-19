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
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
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
            ResetFilmEffectsCommand = new RelayCommand(ExecuteResetFilmEffects, () => SelectedPhoto != null);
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
            (ResetFilmEffectsCommand as RelayCommand)?.NotifyCanExecuteChanged();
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
            RaiseFilmEffectsBindings();
            RaiseGreyCardDetailBindings();
        }
    }
}
