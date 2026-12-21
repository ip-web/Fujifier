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
using System.Threading.Tasks;

namespace Fujify.ViewModels
{
    /// <summary>
    /// Host-delegated viewer actions: delete with confirmation (no undo exists in the photo
    /// domain), share/export and open in editor.
    /// </summary>
    public sealed partial class PhotoViewerViewModel
    {
        private void OpenInEditor()
        {
            var item = _currentItem;
            if (item == null || !_host.CanOpenInEditor(item))
            {
                return;
            }

            Close();
            _host.OpenInEditor(item);
        }

        private void Share()
        {
            var item = _currentItem;
            if (item == null || !CanShare)
            {
                return;
            }

            _host.Share(new[] { item });
        }

        private async Task DeleteCurrentAsync()
        {
            var item = _currentItem;
            if (item == null)
            {
                return;
            }

            if (!await _host.ConfirmDeleteAsync(1))
            {
                return;
            }

            if (!_host.DeleteFile(item.FilePath))
            {
                await _host.ShowDeleteFailedAsync(new[] { item.FileName });
                return;
            }

            int removedIndex = _index;
            _host.RemoveViewerItem(item);

            int nextIndex = PhotoViewerNavigation.IndexAfterRemoval(removedIndex, _host.ViewerItems.Count);
            if (nextIndex < 0)
            {
                Close();
            }
            else
            {
                OpenAt(nextIndex);
            }
        }
    }
}
