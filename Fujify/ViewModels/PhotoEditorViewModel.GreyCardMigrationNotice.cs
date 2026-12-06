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

using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fujify.Localization;
using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// The GreyCard engine's one-time migration notice: it lists the
    /// Fujify-only fields the edit still carries, so the user knows
    /// which stored values the GreyCard engine does not render.
    /// </summary>
    public sealed partial class PhotoEditorViewModel
    {
        public IReadOnlyList<string> GreyCardMigrationNoticeFields =>
            GreyCardMigrationNotice.InertFieldNames(CurrentEdit, _controlSet);

        public bool IsGreyCardMigrationNoticeVisible =>
            _settingsService?.Settings.EditorGreyCardMigrationNoticeDismissed != true &&
            ActiveEngineKind == RenderEngineKind.GreyCard &&
            GreyCardMigrationNoticeFields.Count > 0;

        public string GreyCardMigrationNoticeText
        {
            get
            {
                var fields = GreyCardMigrationNoticeFields;
                return fields.Count == 0
                    ? string.Empty
                    : LocalizationManager.TrFormat(
                        "EditorGcNoticeMessage", string.Join(", ", fields));
            }
        }

        private ICommand? _dismissGreyCardMigrationNoticeCommand;
        public ICommand DismissGreyCardMigrationNoticeCommand =>
            _dismissGreyCardMigrationNoticeCommand ??= new RelayCommand(() =>
            {
                if (_settingsService == null) return;
                _settingsService.Settings.EditorGreyCardMigrationNoticeDismissed = true;
                _settingsService.Save();
                RefreshGreyCardMigrationNotice();
            });

        internal void RefreshGreyCardMigrationNotice()
        {
            OnPropertyChanged(nameof(GreyCardMigrationNoticeFields));
            OnPropertyChanged(nameof(IsGreyCardMigrationNoticeVisible));
            OnPropertyChanged(nameof(GreyCardMigrationNoticeText));
        }
    }
}