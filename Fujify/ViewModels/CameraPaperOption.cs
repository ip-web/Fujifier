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

namespace Fujify.ViewModels
{
    /// <summary>
    /// One print-paper chip in the Spektrafilm paper selector. Kept separate from
    /// <see cref="CameraRailOption"/> because the film rail and the paper row have
    /// distinct selection state and commands.
    /// </summary>
    public sealed class CameraPaperOption : ViewModelBase
    {
        public CameraPaperOption(string id, string displayName, bool isSelected)
        {
            Id = id;
            DisplayName = displayName;
            _isSelected = isSelected;
        }

        public string Id { get; }
        public string DisplayName { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }
}
