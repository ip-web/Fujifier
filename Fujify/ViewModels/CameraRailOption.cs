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

using Fujify.Services.PhotoEditor;

namespace Fujify.ViewModels
{
    /// <summary>
    /// One chip in the camera LUT rail. The rail shows either the Fujifier film
    /// simulations or the selected engine's stocks; a non-null
    /// <see cref="FotufilmStockId"/> marks a Fotufilm stock chip. Kept separate
    /// from the editor's film options so the editor view model stays untouched.
    /// </summary>
    public sealed class CameraRailOption : ViewModelBase
    {
        public CameraRailOption(
            FilmProfileId id,
            string displayName,
            string shortTag,
            bool isSelectable,
            bool isSelected,
            bool isSectionHeader = false,
            string? customLutId = null,
            string? fotufilmStockId = null,
            string? spektrafilmFilmId = null)
        {
            Id = id;
            DisplayName = displayName;
            ShortTag = shortTag;
            IsSelectable = isSelectable;
            IsSectionHeader = isSectionHeader;
            CustomLutId = customLutId;
            FotufilmStockId = fotufilmStockId;
            SpektrafilmFilmId = spektrafilmFilmId;
            _isSelected = isSelected;
        }

        public FilmProfileId Id { get; }
        public string? CustomLutId { get; }
        public string? FotufilmStockId { get; }
        public string? SpektrafilmFilmId { get; }
        public bool IsFotufilmStock => !string.IsNullOrEmpty(FotufilmStockId);
        public bool IsSpektrafilmFilm => !string.IsNullOrEmpty(SpektrafilmFilmId);
        public bool IsCustomLut =>
            Id == FilmProfileId.CustomLut && !string.IsNullOrWhiteSpace(CustomLutId);
        public bool IsSectionHeader { get; }
        public bool IsSelectable { get; }
        public string DisplayName { get; }
        public string ShortTag { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }
}