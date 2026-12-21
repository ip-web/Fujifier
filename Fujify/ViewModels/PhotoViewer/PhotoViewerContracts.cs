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
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace Fujify.ViewModels
{
    /// <summary>
    /// One photo the shared full-screen viewer can show. Both the camera gallery items and
    /// the Library catalog items implement it, so the viewer works against either data model
    /// without owning or duplicating it.
    /// </summary>
    public interface IPhotoViewerItem
    {
        string FilePath { get; }
        string FileName { get; }
        string DisplayName { get; }
        string KindLabel { get; }
        string SizeLabel { get; }
        string MimeType { get; }
        string TimestampLabel { get; }
        string FullPath { get; }
        bool HasPixelDimensions { get; }
        string PixelDimensionsLabel { get; }
        bool IsVideo { get; }
        bool IsDng { get; }
        bool IsPhoto { get; }
        bool IsSelected { get; set; }
        Bitmap? Thumbnail { get; }
        bool HasThumbnail { get; }
    }

    /// <summary>Direction of the viewer page slide; <see cref="None"/> means no animation.</summary>
    public enum PhotoViewerTransitionDirection
    {
        None,
        Next,
        Previous
    }

    /// <summary>
    /// What the shared viewer needs from the screen that hosts it. The host owns the ordered
    /// item list, the delete/share/editor policy and the dialogs; the viewer owns paging,
    /// zoom, preview decode and the info sheet.
    /// </summary>
    public interface IPhotoViewerHost
    {
        /// <summary>The host's current ordering (gallery order, or the Library's filtered order).</summary>
        IReadOnlyList<IPhotoViewerItem> ViewerItems { get; }

        /// <summary>Whether the platform share hook exists.</summary>
        bool CanShare { get; }

        bool CanOpenInEditor(IPhotoViewerItem item);
        void OpenInEditor(IPhotoViewerItem item);
        void Share(IReadOnlyList<IPhotoViewerItem> items);

        /// <summary>Asks the user before deleting; the host localizes the question.</summary>
        Task<bool> ConfirmDeleteAsync(int count);

        /// <summary>Deletes one file. The host decides trash vs delete and reports failures.</summary>
        bool DeleteFile(string filePath);

        Task ShowDeleteFailedAsync(IReadOnlyList<string> fileNames);

        /// <summary>Removes an already deleted item from the host's list and selection.</summary>
        void RemoveViewerItem(IPhotoViewerItem item);
    }

    /// <summary>
    /// Pure navigation bounds of the shared viewer. Kept separate from the view model so the
    /// clamping rules (no wrap at either end, index after a delete) are testable headlessly.
    /// </summary>
    public static class PhotoViewerNavigation
    {
        public static bool CanGoPrevious(int index, int count) => index > 0 && index < count;

        public static bool CanGoNext(int index, int count) => index >= 0 && index < count - 1;

        /// <summary>Clamps an index into the list, or -1 when the list is empty.</summary>
        public static int Clamp(int index, int count) =>
            count <= 0 ? -1 : Math.Clamp(index, 0, count - 1);

        /// <summary>
        /// Index the viewer should show after the item at <paramref name="removedIndex"/> left a
        /// list of <paramref name="newCount"/> items: the following item, or the previous one at
        /// the old tail. -1 closes the viewer.
        /// </summary>
        public static int IndexAfterRemoval(int removedIndex, int newCount)
        {
            if (newCount <= 0)
            {
                return -1;
            }

            return Clamp(removedIndex, newCount);
        }
    }
}
