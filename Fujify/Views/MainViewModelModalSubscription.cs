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
using System.ComponentModel;
using Fujify.ViewModels;

namespace Fujify.Views
{
    /// <summary>
    /// Subscribes a view to the modal flags of the app-lifetime <see cref="MainViewModel"/> and
    /// detaches cleanly. Kept separate from the view so the attach/detach contract can be tested
    /// without constructing its Avalonia visual tree.
    /// </summary>
    internal sealed class MainViewModelModalSubscription
    {
        private readonly Action _onChanged;
        private MainViewModel? _source;
        private PropertyChangedEventHandler? _handler;

        public MainViewModelModalSubscription(Action onChanged)
        {
            _onChanged = onChanged;
        }

        public void Attach(MainViewModel source)
        {
            if (ReferenceEquals(_source, source) && _handler != null)
            {
                return;
            }

            Detach();
            _source = source;
            _handler = OnPropertyChanged;
            source.PropertyChanged += _handler;
        }

        public void Detach()
        {
            if (_source != null && _handler != null)
            {
                _source.PropertyChanged -= _handler;
            }

            _source = null;
            _handler = null;
        }

        private void OnPropertyChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainViewModel.IsPreferencesModal) ||
                args.PropertyName == nameof(MainViewModel.IsAboutModal))
            {
                _onChanged();
            }
        }
    }
}
