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
    public sealed partial class PhotoEditorViewModel
    {
        private GreyCardRenderEngine? _customLutErrorSource;

        /// <summary>The GreyCard engine falls back to no LUT instead of
        /// failing a render; its specific message lands on the editor's
        /// status line. Called from <see cref="RefreshLutStatus"/> so it
        /// follows an engine switch.</summary>
        private void HookCustomLutErrors()
        {
            if (RenderEngineSeam.GreyCardEngine(_renderEngineSeam) is { } grey)
            {
                if (ReferenceEquals(_customLutErrorSource, grey))
                {
                    return;
                }
                if (_customLutErrorSource != null)
                {
                    _customLutErrorSource.CustomLutError -= OnCustomLutError;
                    _customLutErrorSource.Notice -= OnCustomLutError;
                }
                _customLutErrorSource = grey;
                grey.CustomLutError += OnCustomLutError;
                grey.Notice += OnCustomLutError;
                return;
            }

            if (_customLutErrorSource != null)
            {
                _customLutErrorSource.CustomLutError -= OnCustomLutError;
                _customLutErrorSource.Notice -= OnCustomLutError;
                _customLutErrorSource = null;
            }
        }

        private void OnCustomLutError(string message) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = message);
    }
}