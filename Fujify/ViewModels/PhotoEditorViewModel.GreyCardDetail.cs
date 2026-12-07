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
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The GreyCard engine's own Detail controls. The view shows these in
    /// place of the Fujify sharpening, noise and grain rows when the
    /// selected engine reports native detail controls; the Fujify values
    /// stay in the edit but are not sent by the GreyCard mapper.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public float GreyCardSharpenAmount
        {
            get => CurrentEdit.GreyCardSharpenAmount;
            set => UpdateEditParam(
                p => p.GreyCardSharpenAmount = Math.Clamp(value, 0f, 200f),
                nameof(GreyCardSharpenAmount));
        }

        public float GreyCardSharpenRadius
        {
            get => CurrentEdit.GreyCardSharpenRadius;
            set => UpdateEditParam(
                p => p.GreyCardSharpenRadius = Math.Clamp(value, 0.5f, 3f),
                nameof(GreyCardSharpenRadius));
        }

        public float GreyCardSharpenThreshold
        {
            get => CurrentEdit.GreyCardSharpenThreshold;
            set => UpdateEditParam(
                p => p.GreyCardSharpenThreshold = Math.Clamp(value, 0f, 10f),
                nameof(GreyCardSharpenThreshold));
        }

        public bool GreyCardNoiseEnabled
        {
            get => CurrentEdit.GreyCardNoiseEnabled;
            set => UpdateEditParam(
                p => p.GreyCardNoiseEnabled = value,
                nameof(GreyCardNoiseEnabled));
        }

        public float GreyCardNoiseStrength
        {
            get => CurrentEdit.GreyCardNoiseStrength;
            set => UpdateEditParam(
                p => p.GreyCardNoiseStrength = Math.Clamp(value, 0.5f, 3f),
                nameof(GreyCardNoiseStrength));
        }

        public float GreyCardGrainAmount
        {
            get => CurrentEdit.GreyCardGrainAmount;
            set => UpdateEditParam(
                p => p.GreyCardGrainAmount = Math.Clamp(value, 0f, 2f),
                nameof(GreyCardGrainAmount));
        }

        public float GreyCardGrainSize
        {
            get => CurrentEdit.GreyCardGrainSize;
            set => UpdateEditParam(
                p => p.GreyCardGrainSize = Math.Clamp(value, 0.5f, 2f),
                nameof(GreyCardGrainSize));
        }

        public float GreyCardGrainRoughness
        {
            get => CurrentEdit.GreyCardGrainRoughness;
            set => UpdateEditParam(
                p => p.GreyCardGrainRoughness = Math.Clamp(value, 0f, 1f),
                nameof(GreyCardGrainRoughness));
        }

        public bool IsGreyCardGrainCubic => CurrentEdit.GreyCardGrainKind == GrainKind.Cubic;
        public bool IsGreyCardGrainTabular => CurrentEdit.GreyCardGrainKind == GrainKind.Tabular;
        public GrainKind GreyCardGrainKind => CurrentEdit.GreyCardGrainKind;

        private ICommand? _setGreyCardGrainKindCommand;
        public ICommand SetGreyCardGrainKindCommand =>
            _setGreyCardGrainKindCommand ??= new RelayCommand<string>(value =>
            {
                if (!Enum.TryParse<GrainKind>(value, true, out GrainKind kind)) return;
                if (CurrentEdit.GreyCardGrainKind == kind) return;
                UpdateEditParam(p => p.GreyCardGrainKind = kind, nameof(GreyCardGrainKind));
                OnPropertyChanged(nameof(IsGreyCardGrainCubic));
                OnPropertyChanged(nameof(IsGreyCardGrainTabular));
            });

        private void RaiseGreyCardDetailBindings()
        {
            OnPropertyChanged(nameof(GreyCardSharpenAmount));
            OnPropertyChanged(nameof(GreyCardSharpenRadius));
            OnPropertyChanged(nameof(GreyCardSharpenThreshold));
            OnPropertyChanged(nameof(GreyCardNoiseEnabled));
            OnPropertyChanged(nameof(GreyCardNoiseStrength));
            OnPropertyChanged(nameof(GreyCardGrainAmount));
            OnPropertyChanged(nameof(GreyCardGrainSize));
            OnPropertyChanged(nameof(GreyCardGrainRoughness));
            OnPropertyChanged(nameof(GreyCardGrainKind));
            OnPropertyChanged(nameof(IsGreyCardGrainCubic));
            OnPropertyChanged(nameof(IsGreyCardGrainTabular));
            RaiseGreyCardCaptureSharpenBindings();
            RefreshGreyCardMigrationNotice();
        }
    }
}