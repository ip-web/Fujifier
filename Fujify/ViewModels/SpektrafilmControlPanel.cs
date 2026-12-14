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
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.Camera.Spektrafilm;

namespace Fujify.ViewModels
{
    /// <summary>One titled block of Spektrafilm controls shown in the camera options sheet.</summary>
    public sealed class SpektrafilmControlGroup
    {
        public SpektrafilmControlGroup(string title, IReadOnlyList<SpektrafilmControlItem> items)
        {
            Title = title;
            Items = new ObservableCollection<SpektrafilmControlItem>(items);
        }

        public string Title { get; }
        public ObservableCollection<SpektrafilmControlItem> Items { get; }
    }

    /// <summary>
    /// One pill of a Spektrafilm choice control (a dye order, an upsampling method
    /// or a gamut algorithm). Selecting it reports the catalogue id to its owner,
    /// which writes the code into the tuning document.
    /// </summary>
    public sealed class SpektrafilmControlOption : ViewModelBase
    {
        private bool _isSelected;
        private readonly Action _select;

        public SpektrafilmControlOption(string id, int code, string label, bool isSelected, Action select)
        {
            Id = id;
            Code = code;
            Label = label;
            _isSelected = isSelected;
            _select = select;
            SelectCommand = new RelayCommand(_select);
        }

        public string Id { get; }
        public int Code { get; }
        public string Label { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public RelayCommand SelectCommand { get; }
    }

    /// <summary>
    /// One Spektrafilm tuning control rendered as a slider, a row of choice pills or
    /// a toggle. Edits go through the owner callbacks, which clamp and persist the
    /// tuning document and schedule the debounced preview recompose. Unlike the
    /// Fotufilm item this one is never rebuilt while the panel is open: visibility
    /// hides the row in place, so a slider drag keeps its thumb.
    /// </summary>
    public sealed class SpektrafilmControlItem : ViewModelBase
    {
        private readonly SpektrafilmControl _control;
        private readonly SpektrafilmTuning _tuning;
        private readonly Func<SpektrafilmControl, double, double> _onNumber;
        private readonly Func<SpektrafilmControl, bool, bool> _onFlag;
        private readonly Action<SpektrafilmControl, string> _onChoice;

        private double _sliderValue;
        private string _valueText = string.Empty;
        private bool _isOn;
        private bool _isVisible = true;
        private bool _updating;

        private SpektrafilmControlItem(
            SpektrafilmControl control,
            SpektrafilmTuning tuning,
            Func<SpektrafilmControl, double, double> onNumber,
            Func<SpektrafilmControl, bool, bool> onFlag,
            Action<SpektrafilmControl, string> onChoice)
        {
            _control = control;
            _tuning = tuning;
            _onNumber = onNumber;
            _onFlag = onFlag;
            _onChoice = onChoice;
            Options = Array.Empty<SpektrafilmControlOption>();
        }

        public string Field => _control.Id;
        public string Title => _control.Label;
        public bool HasDetail => false;

        public bool IsSlider { get; private set; }
        public bool IsDiscrete { get; private set; }
        public bool IsToggle { get; private set; }

        public double Minimum => SpektrafilmCatalogue.MinimumFor(_control, _tuning);
        public double Maximum => _control.Bound.Max;

        public IReadOnlyList<SpektrafilmControlOption> Options { get; private set; }

        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        /// <summary>A slider position; each move commits the tuning and refreshes the readout.</summary>
        public double SliderValue
        {
            get => _sliderValue;
            set
            {
                if (_updating) return;
                double bounded = Math.Clamp(value, Minimum, Maximum);
                if (!SetProperty(ref _sliderValue, bounded)) return;
                double applied = _onNumber(_control, bounded);
                if (!double.IsFinite(applied)) applied = bounded;
                applied = Math.Clamp(applied, Minimum, Maximum);
                if (applied != _sliderValue)
                {
                    _sliderValue = applied;
                    OnPropertyChanged(nameof(SliderValue));
                }
                ValueText = SpektrafilmCatalogue.FormatValue(_control, _sliderValue);
            }
        }

        public string ValueText
        {
            get => _valueText;
            private set => SetProperty(ref _valueText, value);
        }

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (!SetProperty(ref _isOn, value)) return;
                if (_updating) return;
                _onFlag(_control, value);
            }
        }

        internal static SpektrafilmControlItem Create(
            SpektrafilmControl control,
            SpektrafilmTuning tuning,
            Func<SpektrafilmControl, double, double> onNumber,
            Func<SpektrafilmControl, bool, bool> onFlag,
            Action<SpektrafilmControl, string> onChoice)
        {
            var item = new SpektrafilmControlItem(control, tuning, onNumber, onFlag, onChoice);
            switch (control.Kind)
            {
                case SpektrafilmControlKind.Number:
                    item.IsSlider = true;
                    item._sliderValue = ClampNumber(control, tuning);
                    item._valueText = SpektrafilmCatalogue.FormatValue(control, item._sliderValue);
                    break;
                case SpektrafilmControlKind.Flag:
                    item.IsToggle = true;
                    item._isOn = tuning.Flag(control.Id);
                    break;
                case SpektrafilmControlKind.Choice:
                    item.IsDiscrete = true;
                    item.BuildChoiceOptions(control, tuning);
                    break;
            }
            return item;
        }

        /// <summary>
        /// Re-reads visibility-affected state from the live tuning after an edit:
        /// the slider bound (a knee limit follows its threshold), the readout, the
        /// toggle state and the selected choice. Never raises the edit callbacks.
        /// </summary>
        public void Refresh()
        {
            _updating = true;
            try
            {
                switch (_control.Kind)
                {
                    case SpektrafilmControlKind.Number:
                    {
                        double clamped = ClampNumber(_control, _tuning);
                        if (clamped != _sliderValue)
                        {
                            _sliderValue = clamped;
                            OnPropertyChanged(nameof(SliderValue));
                        }
                        string text = SpektrafilmCatalogue.FormatValue(_control, _sliderValue);
                        if (text != _valueText)
                        {
                            _valueText = text;
                            OnPropertyChanged(nameof(ValueText));
                        }
                        OnPropertyChanged(nameof(Minimum));
                        OnPropertyChanged(nameof(Maximum));
                        break;
                    }
                    case SpektrafilmControlKind.Flag:
                    {
                        bool on = _tuning.Flag(_control.Id);
                        if (on != _isOn)
                        {
                            _isOn = on;
                            OnPropertyChanged(nameof(IsOn));
                        }
                        break;
                    }
                    case SpektrafilmControlKind.Choice:
                    {
                        int code = _tuning.Choice(_control.Id);
                        foreach (SpektrafilmControlOption option in Options)
                        {
                            option.IsSelected = option.Code == code;
                        }
                        break;
                    }
                }
            }
            finally
            {
                _updating = false;
            }
        }

        private void BuildChoiceOptions(SpektrafilmControl control, SpektrafilmTuning tuning)
        {
            int selected = tuning.Choice(control.Id);
            var options = new List<SpektrafilmControlOption>(control.Choices.Count);
            foreach (SpektrafilmChoice choice in control.Choices)
            {
                string id = choice.Id;
                options.Add(new SpektrafilmControlOption(
                    id,
                    choice.Code,
                    choice.Label,
                    choice.Code == selected,
                    () => SelectChoice(id)));
            }
            Options = options;
        }

        private void SelectChoice(string id)
        {
            _onChoice(_control, id);
            // Paint the click from the tuning the callback just wrote: the owner's refresh runs
            // synchronously inside the callback and stays authoritative, this only guarantees the
            // pill row can never draw the previous choice for a frame.
            int code = _tuning.Choice(_control.Id);
            foreach (SpektrafilmControlOption option in Options)
            {
                option.IsSelected = option.Code == code;
            }
        }

        private static double ClampNumber(SpektrafilmControl control, SpektrafilmTuning tuning)
        {
            double value = tuning.Number(control.Id);
            if (!double.IsFinite(value)) value = control.Bound.Default;
            double min = SpektrafilmCatalogue.MinimumFor(control, tuning);
            return Math.Clamp(value, min, control.Bound.Max);
        }
    }
}
