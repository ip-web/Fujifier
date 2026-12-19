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

namespace Fujify.ViewModels
{
    public sealed partial class PhotoEditorViewModel
    {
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
