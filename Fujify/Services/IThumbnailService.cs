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

using Avalonia.Media.Imaging;

namespace Fujify.Services
{
    public interface IThumbnailService
    {
        Bitmap? GenerateThumbnail(string filePath, int? orientation = null);

        /// <summary>
        /// Grid thumbnail that only uses the file's embedded/thumbnail stream. When the file has
        /// no embedded preview this returns the shared placeholder instead of decoding the full
        /// RAW, so a catalog of thousands of RAWs never pays a full-resolution decode per tile.
        /// The default keeps custom implementations on <see cref="GenerateThumbnail"/>.
        /// </summary>
        Bitmap? GenerateThumbnailEmbeddedOnly(string filePath, int? orientation = null) =>
            GenerateThumbnail(filePath, orientation);

        /// <summary>
        /// Decodes a viewer-sized preview (embedded JPEG when present, bounded to
        /// <paramref name="maxDimension"/>). Returns <c>null</c> when the file cannot be
        /// previewed so the gallery can fall back to its thumbnail instead of a placeholder.
        /// </summary>
        Bitmap? GeneratePreview(string filePath, int maxDimension = 2048);

        Bitmap? GetPlaceholderImage();
    }
}
