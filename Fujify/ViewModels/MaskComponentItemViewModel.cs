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

using CommunityToolkit.Mvvm.ComponentModel;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    public sealed class MaskComponentItemViewModel : ObservableObject
    {
        public MaskComponent Model { get; }
        public string Id => Model.Id;

        public string OpBadge => Model.Operation switch
        {
            MaskBooleanOp.Add => "+",
            MaskBooleanOp.Subtract => "−",
            MaskBooleanOp.Intersect => "∩",
            _ => "+"
        };

        public string TypeLabel => string.IsNullOrWhiteSpace(Model.Name)
            ? Model.Type switch
            {
                MaskComponentType.Brush => "Brush",
                MaskComponentType.LinearGradient => "Linear Gradient",
                MaskComponentType.RadialGradient => "Radial Gradient",
                MaskComponentType.LuminanceRange => "Luminance Range",
                MaskComponentType.ColorRange => "Color Range",
                MaskComponentType.Subject => "Select Subject",
                MaskComponentType.Sky => "Select Sky",
                MaskComponentType.Background => "Select Background",
                MaskComponentType.ObjectSelection => "Object Selection",
                _ => "Mask"
            }
            : Model.Name;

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

        public bool IsInverted
        {
            get => Model.IsInverted;
            set
            {
                if (Model.IsInverted != value)
                {
                    Model.IsInverted = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(InvertBadgeText));
                }
            }
        }

        public string InvertBadgeText => Model.IsInverted ? "Inv" : "";

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public MaskComponentItemViewModel(MaskComponent model)
        {
            Model = model;
        }

        public void RefreshLabels()
        {
            OnPropertyChanged(nameof(OpBadge));
            OnPropertyChanged(nameof(TypeLabel));
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(IsInverted));
            OnPropertyChanged(nameof(InvertBadgeText));
        }
    }
    }
