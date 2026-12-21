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
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Settings navigation shared by the desktop sidebar and the mobile
    /// list/detail panel. The desktop window keeps its sidebar + IsVisible
    /// content panels; mobile swaps the section list for a filtered detail.
    /// </summary>
    public partial class PreferencesViewModel
    {
        private bool _isSectionDetailOpen;

        /// <summary>
        /// Single source of truth for the settings sections: desktop and mobile
        /// both bind to this list for titles, icons and order.
        /// </summary>
        public IReadOnlyList<PreferencesSection> SettingsSections { get; private set; } = Array.Empty<PreferencesSection>();

        /// <summary>Opens a section row on mobile; the row passes its descriptor.</summary>
        public ICommand OpenSectionCommand { get; private set; } = null!;

        /// <summary>Mobile Back: pops a section detail, otherwise closes settings like Close.</summary>
        public ICommand NavigateBackCommand { get; private set; } = null!;

        public bool IsSectionDetailOpen
        {
            get => _isSectionDetailOpen;
            private set
            {
                if (SetProperty(ref _isSectionDetailOpen, value))
                {
                    OnPropertyChanged(nameof(IsSectionListVisible));
                    OnPropertyChanged(nameof(IsSectionDetailVisible));
                    OnPropertyChanged(nameof(HeaderTitle));
                }
            }
        }

        public bool IsSectionListVisible => !_isSectionDetailOpen;

        public bool IsSectionDetailVisible => _isSectionDetailOpen;

        /// <summary>Mobile header title: the open section, otherwise the Settings title.</summary>
        public string HeaderTitle => _isSectionDetailOpen
            ? CurrentSectionTitle
            : LocalizationManager.Tr("Settings");

        /// <summary>Opens a section detail (deep links and the mobile section rows).</summary>
        public void OpenSection(PreferencesTab tab)
        {
            SelectedTab = tab;
            IsSectionDetailOpen = true;
        }

        /// <summary>
        /// Opens a section by id (the <see cref="PreferencesTab"/> name,
        /// case-insensitive). Unknown ids return false and leave the state alone.
        /// </summary>
        public bool TryOpenSection(string? sectionId)
        {
            if (!TryParseSectionId(sectionId, out PreferencesTab tab))
            {
                return false;
            }

            OpenSection(tab);
            return true;
        }

        public static bool TryParseSectionId(string? sectionId, out PreferencesTab tab)
        {
            if (!string.IsNullOrWhiteSpace(sectionId) &&
                Enum.TryParse(sectionId.Trim(), ignoreCase: true, out tab) &&
                Enum.IsDefined(tab))
            {
                return true;
            }

            tab = PreferencesTab.General;
            return false;
        }

        /// <summary>Returns to the section list without persisting or closing anything.</summary>
        public void ResetSectionNavigation() => IsSectionDetailOpen = false;

        /// <summary>
        /// One Back step: detail -> list, list -> close (which persists staged
        /// edits exactly like the Close button). Returns true when handled.
        /// </summary>
        public bool HandleBackNavigation()
        {
            if (_isSectionDetailOpen)
            {
                IsSectionDetailOpen = false;
                return true;
            }

            if (CloseCommand.CanExecute(null))
            {
                CloseCommand.Execute(null);
            }

            return true;
        }

        private void InitializeSectionNavigation()
        {
            SettingsSections = new[]
            {
                new PreferencesSection(this, PreferencesTab.General, "General",
                    "M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58c.18-.14.23-.41.12-.61l-1.92-3.32c-.12-.22-.37-.29-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54c-.04-.24-.24-.41-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58c-.18.14-.23.41-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z"),
                new PreferencesSection(this, PreferencesTab.Camera, "CameraTab",
                    "M9 2L7.17 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2h-3.17L15 2H9zm3 15c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5z"),
                new PreferencesSection(this, PreferencesTab.Editor, "EditorTab",
                    "M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z"),
                new PreferencesSection(this, PreferencesTab.Performance, "Performance",
                    "M7 2v11h3v9l7-12h-4l4-8z"),
                new PreferencesSection(this, PreferencesTab.FileHandling, "FileHandling",
                    "M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z"),
                new PreferencesSection(this, PreferencesTab.Experimental, "ExperimentalFeaturesTitle",
                    "M19 19H5l4-7V5h6v7l4 7m-1.7-9l-3.3-5.8V4h-4v.2L6.7 10h10.6M12 2a1 1 0 0 1 1 1v1h-2V3a1 1 0 0 1 1-1z",
                    isExperimentalBadge: true),
                new PreferencesSection(this, PreferencesTab.License, "LicenseAndPlan",
                    "M12.65 10C11.83 7.67 9.61 6 7 6c-3.31 0-6 2.69-6 6s2.69 6 6 6c2.61 0 4.83-1.67 5.65-4H17v4h4v-4h2v-4H12.65zM7 14c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z",
                    isProBadge: true),
                new PreferencesSection(this, PreferencesTab.Updates, "Updates",
                    "M21 10.12h-6.78l2.74-2.74c-.95-.95-2.26-1.54-3.69-1.54-2.87 0-5.2 2.33-5.2 5.2s2.33 5.2 5.2 5.2c2.19 0 4.07-1.36 4.83-3.28l2.02.73C19.14 16.35 16.4 18.25 13.27 18.25 9.25 18.25 6 15 6 11s3.25-7.25 7.27-7.25c2.01 0 3.84.82 5.17 2.15L21 3.12v7z")
            };

            OpenSectionCommand = new RelayCommand<PreferencesSection>(section =>
            {
                if (section != null)
                {
                    OpenSection(section.Tab);
                }
            });
            NavigateBackCommand = new RelayCommand(() => HandleBackNavigation());
        }

        internal void NotifySectionSelectionChanged()
        {
            foreach (PreferencesSection section in SettingsSections)
            {
                section.NotifySelectionChanged();
            }
        }

        internal void NotifySectionLocalizationChanged()
        {
            foreach (PreferencesSection section in SettingsSections)
            {
                section.NotifyTitleChanged();
            }
        }

        internal void NotifySectionLicenseChanged()
        {
            foreach (PreferencesSection section in SettingsSections)
            {
                section.NotifyLicenseChanged();
            }
        }
    }
}
