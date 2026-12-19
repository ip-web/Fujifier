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
    }
}
