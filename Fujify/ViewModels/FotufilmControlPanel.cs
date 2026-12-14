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
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using Fujify.Services.Camera.Fotufilm;

namespace Fujify.ViewModels
{
    /// <summary>One titled block of Fotufilm catalogue controls shown in the camera recipe UI.</summary>
    public sealed class FotufilmControlGroup
    {
        public FotufilmControlGroup(string title, IReadOnlyList<FotufilmControlItem> items)
        {
            Title = title;
            Items = new ObservableCollection<FotufilmControlItem>(items);
        }

        public string Title { get; }
        public ObservableCollection<FotufilmControlItem> Items { get; }
    }

    /// <summary>
    /// One selectable pill (a chip, a push/pull stop or a menu choice). Selecting it reports the
    /// catalogue value back to its control, which owns the edit callback.
    /// </summary>
    public sealed class FotufilmControlOption : ViewModelBase
    {
        private bool _isSelected;
        private readonly Action _select;

        public FotufilmControlOption(
            string label, bool isSelected, Action select, double? number = null, string? choiceId = null)
        {
            Label = label;
            _isSelected = isSelected;
            _select = select;
            Number = number;
            ChoiceId = choiceId;
            SelectCommand = new RelayCommand(_select);
        }

        public string Label { get; }

        /// <summary>The catalogue value this pill selects, for number/chip controls.</summary>
        internal double? Number { get; }

        /// <summary>The catalogue choice id this pill selects, for menu controls.</summary>
        internal string? ChoiceId { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public RelayCommand SelectCommand { get; }
    }

    /// <summary>
    /// One catalogue control rendered as a slider, a row of discrete pills or a toggle. The
    /// control reports edits through the owner callbacks; the owner persists the document and
    /// schedules the live recompose.
    /// </summary>
    public sealed class FotufilmControlItem : ViewModelBase
    {
        private readonly FotufilmControl _control;
        private readonly Action<string, double> _onNumber;
        private readonly Action<string, bool> _onFlag;
        private readonly Action<string, string?> _onChoice;
        private readonly FotufilmScale? _scale;

        private double _sliderValue;
        private string _valueText = string.Empty;
        private bool _isOn;
        private bool _isVisible = true;

        private FotufilmControlItem(
            FotufilmControl control,
            Action<string, double> onNumber,
            Action<string, bool> onFlag,
            Action<string, string?> onChoice)
        {
            _control = control;
            _onNumber = onNumber;
            _onFlag = onFlag;
            _onChoice = onChoice;
            _scale = control.Scale;
            Options = Array.Empty<FotufilmControlOption>();
        }

        public string Field => _control.Field;
        public string Title => _control.Title;
        public string Detail => _control.Detail;
        public bool HasDetail => !string.IsNullOrEmpty(Detail);

        public bool IsSlider { get; private set; }
        public bool IsDiscrete { get; private set; }
        public bool IsToggle { get; private set; }

        public double Minimum => _scale?.Min ?? 0;
        public double Maximum => _scale?.Max ?? 1;

        public IReadOnlyList<FotufilmControlOption> Options { get; private set; }

        public bool IsVisible
        {
            get => _isVisible;
            set => SetProperty(ref _isVisible, value);
        }

        /// <summary>A slider position; each move commits the document and refreshes the readout.</summary>
        public double SliderValue
        {
            get => _sliderValue;
            set
            {
                double bounded = Math.Clamp(value, Minimum, Maximum);
                if (!SetProperty(ref _sliderValue, bounded)) return;
                if (_scale != null)
                {
                    ValueText = FotufilmControlFormatting.FormatValue(_scale, bounded);
                }
                _onNumber(Field, bounded);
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
                _onFlag(Field, value);
            }
        }

        internal static FotufilmControlItem Create(
            FotufilmControl control,
            FotufilmEditDocument document,
            Action<string, double> onNumber,
            Action<string, bool> onFlag,
            Action<string, string?> onChoice)
        {
            var item = new FotufilmControlItem(control, onNumber, onFlag, onChoice);
            switch (control.Kind)
            {
                case FotufilmControlKind.Slider when control.Scale != null:
                    if (control.Field == FotufilmRecipeController.PushField)
                    {
                        item.BuildPushOptions(control, document);
                    }
                    else
                    {
                        item.IsSlider = true;
                        double stored = document.Number(control.Field) ?? control.Scale.Neutral;
                        item._sliderValue = stored;
                        item._valueText = FotufilmControlFormatting.FormatValue(control.Scale, stored);
                    }
                    break;
                case FotufilmControlKind.Chips when control.Scale != null:
                    item.BuildChipOptions(control, document);
                    break;
                case FotufilmControlKind.Toggle:
                    item.IsToggle = true;
                    item._isOn = document.Flag(control.Field) ?? control.RestingOn;
                    break;
                case FotufilmControlKind.Menu:
                    item.BuildMenuOptions(control, document);
                    break;
            }
            return item;
        }

        private void BuildPushOptions(FotufilmControl control, FotufilmEditDocument document)
        {
            IsDiscrete = true;
            FotufilmScale scale = control.Scale!;
            double stored = document.Number(control.Field) ?? scale.Neutral;
            var options = new List<FotufilmControlOption>();
            foreach (double stop in DistinctStops(scale))
            {
                double value = stop;
                bool selected = FotufilmControlFormatting.MatchesDevelopmentStop(value, stored);
                options.Add(new FotufilmControlOption(
                    FotufilmControlFormatting.FormatValue(scale, value),
                    selected,
                    () => SelectNumber(value),
                    value));
            }
            Options = options;
        }

        private void BuildChipOptions(FotufilmControl control, FotufilmEditDocument document)
        {
            IsDiscrete = true;
            FotufilmScale scale = control.Scale!;
            double stored = document.Number(control.Field) ?? scale.Neutral;
            double? selectedValue = control.Chips
                .OrderBy(chip => Math.Abs(chip.Value - stored))
                .Select(chip => (double?)chip.Value)
                .FirstOrDefault();
            var options = new List<FotufilmControlOption>();
            foreach (FotufilmChip chip in control.Chips)
            {
                double value = chip.Value;
                options.Add(new FotufilmControlOption(
                    chip.Label,
                    selectedValue.HasValue && value == selectedValue.Value,
                    () => SelectNumber(value),
                    value));
            }
            Options = options;
        }

        private void BuildMenuOptions(FotufilmControl control, FotufilmEditDocument document)
        {
            IsDiscrete = true;
            string selected = document.Choice(control.Field) ?? control.DefaultChoice;
            var options = new List<FotufilmControlOption>();
            foreach (FotufilmMenuChoice choice in control.Choices)
            {
                string id = choice.Id;
                options.Add(new FotufilmControlOption(
                    choice.Label,
                    string.Equals(id, selected, StringComparison.Ordinal),
                    () => SelectChoice(id),
                    choiceId: id));
            }
            Options = options;
        }

        // The click must paint its own row before the owner rebuilds the groups: otherwise the
        // button keeps drawing the previous selection until an unrelated rebuild. The owner's
        // AfterFotufilmEdit(structural: true) rebuild stays the authoritative refresh, so these
        // flags only cover the frame between the click and that rebuild.
        private void SelectNumber(double value)
        {
            ApplyNumberSelection(value);
            _onNumber(Field, value);
        }

        private void SelectChoice(string id)
        {
            foreach (FotufilmControlOption option in Options)
            {
                option.IsSelected = string.Equals(option.ChoiceId, id, StringComparison.Ordinal);
            }
            _onChoice(Field, id);
        }

        private void ApplyNumberSelection(double value)
        {
            FotufilmScale? scale = _scale;
            if (scale == null) return;

            // Push/pull picks one published stop; chips select the nearest chip exactly as the
            // catalogue builder does, so the immediate state and the rebuild agree.
            bool exactStop = _control.Kind == FotufilmControlKind.Slider;
            double selected = exactStop
                ? value
                : _control.Chips
                    .OrderBy(chip => Math.Abs(chip.Value - value))
                    .Select(chip => chip.Value)
                    .FirstOrDefault(value);

            foreach (FotufilmControlOption option in Options)
            {
                if (option.Number is not double number)
                {
                    option.IsSelected = false;
                    continue;
                }
                option.IsSelected = exactStop
                    ? FotufilmControlFormatting.MatchesDevelopmentStop(number, selected)
                    : number == selected;
            }
            ValueText = FotufilmControlFormatting.FormatValue(scale, selected);
        }

        private static IEnumerable<double> DistinctStops(FotufilmScale scale)
        {
            var seen = new List<double>();
            foreach (double stop in scale.Stops)
            {
                if (seen.Any(existing => existing == stop)) continue;
                seen.Add(stop);
                yield return stop;
            }
            if (seen.Count == 0) yield return scale.Neutral;
        }
    }
}
