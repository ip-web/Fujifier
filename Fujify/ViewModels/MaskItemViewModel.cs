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
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class MaskItemViewModel : ObservableObject
    {
        public ImageMask Model { get; }
        public string Id => Model.Id;

        public string Name
        {
            get => Model.Name;
            set
            {
                if (!string.Equals(Model.Name, value, StringComparison.Ordinal))
                {
                    Model.Name = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SummaryText
        {
            get
            {
                if (Model.Components.Count == 0) return "Empty mask";
                string tools = string.Join(" · ", Model.Components.Select(c => c.Type switch
                {
                    MaskComponentType.Brush => "Brush",
                    MaskComponentType.LinearGradient => "Linear",
                    MaskComponentType.RadialGradient => "Radial",
                    MaskComponentType.LuminanceRange => "Luma",
                    MaskComponentType.ColorRange => "Color",
                    _ => "Mask"
                }).Distinct());
                string summary = Model.IsInverted ? $"{tools} (Inverted)" : tools;
                return UnsupportedNotice == null
                    ? summary
                    : $"{summary} · Not supported on this engine: {UnsupportedNotice}";
            }
        }

        private string? _unsupportedNotice;
        public string? UnsupportedNotice
        {
            get => _unsupportedNotice;
            set
            {
                if (SetProperty(ref _unsupportedNotice, value))
                {
                    OnPropertyChanged(nameof(SummaryText));
                }
            }
        }

        public bool IsEnabled
        {
            get => Model.IsEnabled;
            set
            {
                if (Model.IsEnabled != value)
                {
                    Model.IsEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public MaskItemViewModel(ImageMask model)
        {
            Model = model;
        }

        public void RefreshSummary()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(SummaryText));
            OnPropertyChanged(nameof(IsEnabled));
        }
    }
    }
