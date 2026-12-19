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
using System.Windows.Input;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The linear-light film effects: halation first, read on the developed
    /// picture before the display curve. Separate from the S41 optical
    /// finish, which is display-referred. GreyCard maps the section onto
    /// its native film stage.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public ICommand ResetFilmEffectsCommand { get; private set; } = null!;

        public float FilmHalationAmount
        {
            get => CurrentEdit.Film.HalationAmount;
            set => UpdateEditParam(
                p => p.Film.HalationAmount = Math.Clamp(value, 0f, 100f),
                nameof(FilmHalationAmount));
        }

        public float FilmHalationThreshold
        {
            get => CurrentEdit.Film.HalationThreshold;
            set => UpdateEditParam(
                p => p.Film.HalationThreshold = Math.Clamp(value, 0f, 100f),
                nameof(FilmHalationThreshold));
        }

        public float FilmHalationRadius
        {
            get => CurrentEdit.Film.HalationRadius;
            set => UpdateEditParam(
                p => p.Film.HalationRadius = Math.Clamp(value, 0f, 100f),
                nameof(FilmHalationRadius));
        }

        public float FilmHalationTint
        {
            get => CurrentEdit.Film.HalationTint;
            set => UpdateEditParam(
                p => p.Film.HalationTint = Math.Clamp(value, 0f, 360f),
                nameof(FilmHalationTint));
        }

        public float FilmHalationCore
        {
            get => CurrentEdit.Film.HalationCore;
            set => UpdateEditParam(
                p => p.Film.HalationCore = Math.Clamp(value, 0f, 100f),
                nameof(FilmHalationCore));
        }

        private void ExecuteResetFilmEffects()
        {
            if (SelectedPhoto == null) return;
            RecordUndoBeforeMutation(nameof(ExecuteResetFilmEffects), discrete: true);
            CurrentEdit.Film.Reset();
            RaiseFilmEffectsBindings();
            ScheduleRender(immediate: false, skipDebounce: true);
        }

        private void RaiseFilmEffectsBindings()
        {
            OnPropertyChanged(nameof(FilmHalationAmount));
            OnPropertyChanged(nameof(FilmHalationThreshold));
            OnPropertyChanged(nameof(FilmHalationRadius));
            OnPropertyChanged(nameof(FilmHalationTint));
            OnPropertyChanged(nameof(FilmHalationCore));
        }
    }
}
