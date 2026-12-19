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
    /// The linear-light film effects: halation and diffusion, read on the
    /// developed picture before the display curve. Separate from the S41
    /// optical finish, which is display-referred. GreyCard maps the section
    /// onto its native film stage.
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

        public float FilmDiffusionAmount
        {
            get => CurrentEdit.Film.DiffusionAmount;
            set => UpdateEditParam(
                p => p.Film.DiffusionAmount = Math.Clamp(value, 0f, 100f),
                nameof(FilmDiffusionAmount));
        }

        public float FilmDiffusionThreshold
        {
            get => CurrentEdit.Film.DiffusionThreshold;
            set => UpdateEditParam(
                p => p.Film.DiffusionThreshold = Math.Clamp(value, 0f, 100f),
                nameof(FilmDiffusionThreshold));
        }

        public float FilmDiffusionRadius
        {
            get => CurrentEdit.Film.DiffusionRadius;
            set => UpdateEditParam(
                p => p.Film.DiffusionRadius = Math.Clamp(value, 0f, 100f),
                nameof(FilmDiffusionRadius));
        }

        public float FilmDiffusionRolloff
        {
            get => CurrentEdit.Film.DiffusionRolloff;
            set => UpdateEditParam(
                p => p.Film.DiffusionRolloff = Math.Clamp(value, 0f, 100f),
                nameof(FilmDiffusionRolloff));
        }

        public float FilmDiffusionMidLift
        {
            get => CurrentEdit.Film.DiffusionMidLift;
            set => UpdateEditParam(
                p => p.Film.DiffusionMidLift = Math.Clamp(value, 0f, 100f),
                nameof(FilmDiffusionMidLift));
        }

        public bool FilmDiffusionReuseHalation
        {
            get => CurrentEdit.Film.DiffusionReuseHalation;
            set => UpdateEditParam(
                p => p.Film.DiffusionReuseHalation = value,
                nameof(FilmDiffusionReuseHalation));
        }

        public float FilmWbAmount
        {
            get => CurrentEdit.Film.WbAmount;
            set => UpdateEditParam(
                p => p.Film.WbAmount = Math.Clamp(value, 0f, 100f),
                nameof(FilmWbAmount));
        }

        public float FilmWbShadow
        {
            get => CurrentEdit.Film.WbShadow;
            set => UpdateEditParam(
                p => p.Film.WbShadow = Math.Clamp(value, -100f, 100f),
                nameof(FilmWbShadow));
        }

        public float FilmWbHighlight
        {
            get => CurrentEdit.Film.WbHighlight;
            set => UpdateEditParam(
                p => p.Film.WbHighlight = Math.Clamp(value, -100f, 100f),
                nameof(FilmWbHighlight));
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
            OnPropertyChanged(nameof(FilmDiffusionAmount));
            OnPropertyChanged(nameof(FilmDiffusionThreshold));
            OnPropertyChanged(nameof(FilmDiffusionRadius));
            OnPropertyChanged(nameof(FilmDiffusionRolloff));
            OnPropertyChanged(nameof(FilmDiffusionMidLift));
            OnPropertyChanged(nameof(FilmDiffusionReuseHalation));
            OnPropertyChanged(nameof(FilmWbAmount));
            OnPropertyChanged(nameof(FilmWbShadow));
            OnPropertyChanged(nameof(FilmWbHighlight));
        }
    }
}
