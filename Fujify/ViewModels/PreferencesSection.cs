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

using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;

namespace Fujify.ViewModels
{
    /// <summary>
    /// One entry of the shared settings navigation. The definitions live in
    /// <see cref="PreferencesViewModel.SettingsSections"/>; the desktop sidebar
    /// and the mobile section list both render this same list, so titles, icons
    /// and ordering cannot drift between the two layouts.
    /// </summary>
    public sealed class PreferencesSection : ObservableObject
    {
        private readonly PreferencesViewModel _owner;
        private readonly string _titleKey;
        private readonly bool _isExperimentalBadge;
        private readonly bool _isProBadge;

        internal PreferencesSection(
            PreferencesViewModel owner,
            PreferencesTab tab,
            string titleKey,
            string iconData,
            bool isExperimentalBadge = false,
            bool isProBadge = false)
        {
            _owner = owner;
            Tab = tab;
            _titleKey = titleKey;
            IconData = iconData;
            _isExperimentalBadge = isExperimentalBadge;
            _isProBadge = isProBadge;

            SelectCommand = new RelayCommand(() => _owner.SelectTab(Tab));
            OpenCommand = new RelayCommand(() => _owner.OpenSection(Tab));
        }

        public PreferencesTab Tab { get; }

        /// <summary>Stable section id used by deep links (the enum name).</summary>
        public string Id => Tab.ToString();

        public string Title => LocalizationManager.Tr(_titleKey);

        public string IconData { get; }

        public bool IsSelected => _owner.SelectedTab == Tab;

        public bool ShowExperimentalBadge => _isExperimentalBadge;

        public bool ShowProBadge => _isProBadge && _owner.IsPro;

        /// <summary>Selects the section without changing the mobile list/detail state.</summary>
        public ICommand SelectCommand { get; }

        /// <summary>Opens the section detail on mobile (and selects it).</summary>
        public ICommand OpenCommand { get; }

        internal void NotifyTitleChanged() => OnPropertyChanged(nameof(Title));

        internal void NotifySelectionChanged() => OnPropertyChanged(nameof(IsSelected));

        internal void NotifyLicenseChanged() => OnPropertyChanged(nameof(ShowProBadge));
    }
}
